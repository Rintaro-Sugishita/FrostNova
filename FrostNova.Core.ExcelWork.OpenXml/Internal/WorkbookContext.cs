using System.IO.Packaging;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// An open workbook. The file is held in memory and edited in place, so parts nobody edits are written
    /// back as they were read.
    /// </summary>
    internal sealed class WorkbookContext : IDisposable
    {
        private readonly MemoryStream _stream;
        private readonly Package _package;

        /// <summary>Whether the file had signatures when it was opened. They are not saved again.</summary>
        public bool WasSigned => _package.GetRelationshipsByType(Signing.PackageSignature.OriginRelation).Any();

        private readonly List<SheetContext> _sheets = new();
        private StyleStore? _styles;
        private SharedStringStore? _strings;
        private bool _touched;

        public SpreadsheetDocument Document { get; }
        public WorkbookPart Part => Document.WorkbookPart!;
        public S.Workbook Xml => Part.Workbook!;

        private bool _outdated;
        private bool _calculated;
        private bool _exposed;
        private bool _locationUsed;

        /// <summary>Set when formulas were added, removed or moved, which outdates the calculation chain.</summary>
        public bool FormulasChanged { get; set; }

        public CalculationMode Mode { get; set; }

        /// <summary>Whether this library calculates, and so stores results in the file.</summary>
        private bool Recalculate => Mode is CalculationMode.OnSave or CalculationMode.Always;

        // Holds what was calculated since the last change, when results are always to be current.
        private Calculation.Calculator? _live;

        private WorkbookContext(byte[] content)
        {
            _content = content;
            _stream = new MemoryStream();
            _stream.Write(content);
            _stream.Position = 0;
            _package = Package.Open(_stream, FileMode.Open, FileAccess.ReadWrite);
            Document = SpreadsheetDocument.Open(_package);
            foreach (var entry in Xml.Sheets!.Elements<S.Sheet>())
            {
                if (Part.GetPartById(entry.Id!.Value!) is WorksheetPart part) _sheets.Add(new SheetContext(this, entry, part));
            }
        }

        private SpillStore? _spills;

        /// <summary>What formulas with results of variable size have filled.</summary>
        public SpillStore Spills => _spills ??= new SpillStore(this);

        public static WorkbookContext Load(string path, string? password = null) => Load(File.ReadAllBytes(path), password, Path.GetFullPath(path));

        public static WorkbookContext Load(byte[] content, string? password, string? location)
        {
            if (PackageEncryption.IsCompoundFile(content)) content = PackageEncryption.Decrypt(content, password ?? "");
            return new WorkbookContext(content) { Location = location };
        }

        public static WorkbookContext Create()
        {
            var stream = new MemoryStream();
            using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
            {
                document.AddWorkbookPart().Workbook = new S.Workbook(new S.Sheets());
                AddTheme(document.WorkbookPart!);
                _ = new StyleStore(document.WorkbookPart!);
            }
            return new WorkbookContext(stream.ToArray());
        }

        /// <summary>
        /// Drawings refer to the colors and fonts of the theme. Excel has a theme of its own when the file has none, but
        /// other programs draw nothing then.
        /// </summary>
        public static void AddTheme(WorkbookPart workbook)
        {
            if (workbook.ThemePart != null) return;
            using var theme = typeof(WorkbookContext).Assembly.GetManifestResourceStream("FrostNova.Theme.xml")!;
            workbook.AddNewPart<ThemePart>().FeedData(theme);
        }

        public StyleStore Styles => _styles ??= new StyleStore(Part);
        public SharedStringStore Strings => _strings ??= new SharedStringStore(Part);
        public IReadOnlyList<SheetContext> Sheets => _sheets;
        public bool Uses1904 => Xml.WorkbookProperties?.Date1904?.Value == true;

        /// <summary>Record that cell content changed, so cached formula results can no longer be trusted.</summary>
        public void Touch()
        {
            _ = Spills.Cells;
            _touched = _outdated = true;
            _live = null;
        }

        /// <summary>The user has access to the file's parts, whose changes go unnoticed.</summary>
        public void Expose()
        {
            foreach (var sheet in _sheets) sheet.ExpandAll();
            _exposed = true;
        }

        // The file as it was opened, to read parts from that nobody has changed.
        private readonly byte[] _content;
        private List<string>? _texts;

        /// <summary>The rows of a sheet that nobody has touched since the file was opened, read directly from the file.</summary>
        public IEnumerable<SheetRow>? RowsInFile(SheetContext sheet, int fromRow)
        {
            if (sheet.Part.IsRootElementLoaded || sheet.Blocks.Count > 0) return null;
            var texts = _texts;
            if (texts == null)
            {
                if (Part.SharedStringTablePart is not { } part) texts = [];
                else if (_strings != null || part.IsRootElementLoaded) return null;
                else texts = SheetReader.Texts(Open(part));
                _texts = texts;
            }
            return Read();

            IEnumerable<SheetRow> Read()
            {
                using var stream = Open(sheet.Part);
                foreach (var row in SheetReader.Rows(stream, texts, this, fromRow)) yield return row;
            }

            Stream Open(OpenXmlPart part)
            {
                // The package would first unpack all of it into memory.
                if (!_exposed && new System.IO.Compression.ZipArchive(new MemoryStream(_content, false)).GetEntry(part.Uri.OriginalString.TrimStart('/')) is { } entry) return entry.Open();
                return part.GetStream(FileMode.Open, FileAccess.Read);
            }
        }

        public SheetContext? Find(string name)
            => _sheets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Formulas whose result was left to Excel by the last calculation.</summary>
        public IReadOnlyList<UncalculatedCell> Uncalculated { get; private set; } = [];

        /// <summary>Calculate all formulas and store their results.</summary>
        public void Calculate()
        {
            foreach (var sheet in _sheets) sheet.SyncTableHeaders();
            Spills.Errors.Clear();
            Uncalculated = Calculation.Calculator.Run(this);
            _live = null;
            _outdated = false;
            _calculated = true;
        }

        /// <summary>
        /// What CELL("filename") shows: folder, file and sheet, or null when not known. The answer is that of the file
        /// opened or last saved; saving elsewhere calculates again.
        /// </summary>
        public string? LocationOf(SheetContext sheet)
        {
            _locationUsed = true;
            if (Location == null || _sheets.Count == 1 && string.Equals(sheet.Name, Path.GetFileNameWithoutExtension(Location), StringComparison.OrdinalIgnoreCase)) return null;
            var folder = Path.GetDirectoryName(Location)!;
            return (Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar) + $"[{Path.GetFileName(Location)}]{sheet.Name}";
        }

        /// <summary>The full path of the file.</summary>
        public string? Location { get; private set; }

        /// <summary>The names of all tables.</summary>
        public IEnumerable<string> TableNames() => Sheets.SelectMany(s => s.Part.TableDefinitionParts).Select(p => p.Table?.DisplayName?.Value).OfType<string>();

        /// <summary>Bring the result of one cell up to date, if the user wants results to be always current.</summary>
        public void Update(SheetContext sheet, int row, int column)
        {
            if (Mode != CalculationMode.Always || !_outdated) return;
            if (_live == null)
            {
                foreach (var s in _sheets) s.SyncTableHeaders();
                _live = Calculation.Calculator.StartCurrent(this);
            }
            _live.Update(sheet, row, column);
        }

        /// <summary>Remove all results, for Excel to calculate them.</summary>
        private void ClearResults()
        {
            foreach (var sheet in _sheets)
            {
                Spills.WithdrawAll(sheet);
                foreach (var (_, _, cell) in sheet.StoredCells(SheetContext.Everything))
                {
                    if (cell.CellFormula == null) continue;
                    cell.CellValue = null;
                    cell.DataType = null;
                }
            }
            Uncalculated = [];
            (Xml.CalculationProperties ??= new S.CalculationProperties()).FullCalculationOnLoad = true;
        }

        /// <summary>Bring formula results up to date after edits, unless the user turned that off.</summary>
        public void CalculateIfNeeded()
        {
            if (_outdated && Recalculate) Calculate();
        }

        #region save

        public void Save(string path, string? password = null)
        {
            // Check before anything is written, so that an unusable name cannot damage an existing file.
            var mainType = MainContentType(path);
            File.WriteAllBytes(path, Content(Path.GetFullPath(path), mainType, password));
        }

        /// <summary>The file in memory, for a workbook that is not saved to a path.</summary>
        public byte[] Content(string? password) => Content(Location, MainContentType(Location ?? ""), password);

        private byte[] Content(string? location, string mainType, string? password)
        {
            foreach (var sheet in _sheets)
            {
                sheet.PrepareSave();
                sheet.Anchors.Settle();
            }
            if (Location != location)
            {
                Location = location;
                _outdated |= _locationUsed;
            }
            // Results that are already up to date are not calculated again.
            if (_touched && Recalculate && (_outdated || _exposed)) Calculate();
            if (_touched && Mode == CalculationMode.OnOpen && (_outdated || _exposed)) ClearResults();
            else if (_touched && Mode != CalculationMode.Never && _calculated)
            {
                var calculation = Xml.CalculationProperties ??= new S.CalculationProperties();
                // With every result in place Excel has nothing to recalculate, and so nothing to ask about on closing.
                calculation.FullCalculationOnLoad = Uncalculated.Count > 0 || Spills.Errors.Count > 0 ? true : null;
                // Excel also recalculates files marked as calculated by an older version than itself.
                if (Uncalculated.Count == 0 && (calculation.CalculationId?.Value ?? 0) < 191029) calculation.CalculationId = 191029;
            }
            // After the calculation, as controls show the values of their cells.
            foreach (var sheet in _sheets) sheet.FormControls.Sync();
            if (FormulasChanged && Part.CalculationChainPart is { } chain) Part.DeletePart(chain);
            var unmark = _sheets.Select(s => s.MarkBlocks()).ToList();
            try
            {
                Document.Save();
            }
            finally
            {
                unmark.ForEach(u => u());
            }
            _package.Flush();
            var large = _sheets.Where(s => s.Blocks.Count > 0).ToDictionary(s => s.Part.Uri);

            // The open package is only complete once disposed, so copy it part by part instead.
            using var output = new MemoryStream();
            using (var target = Package.Open(output, FileMode.Create, FileAccess.Write))
            {
                // Signatures end with any change, and Excel would warn of them.
                CopyRelationships(_package.GetRelationships().Where(r => r.RelationshipType != Signing.PackageSignature.OriginRelation), target.CreateRelationship);
                foreach (var part in _package.GetParts())
                {
                    if (part.ContentType == "application/vnd.openxmlformats-package.relationships+xml" || Signing.PackageSignature.IsPart(part.ContentType)) continue;
                    var type = part.Uri == Part.Uri ? mainType : part.ContentType;
                    var copy = target.CreatePart(part.Uri, type, CompressionOption.Normal);
                    using (var from = part.GetStream(FileMode.Open, FileAccess.Read))
                    using (var to = copy.GetStream(FileMode.Create, FileAccess.Write))
                    {
                        if (large.TryGetValue(part.Uri, out var sheet)) sheet.WriteWithBlocks(from, to); else from.CopyTo(to);
                    }
                    CopyRelationships(part.GetRelationships(), copy.CreateRelationship);
                }
            }
            var content = output.ToArray();
            return string.IsNullOrEmpty(password) ? content : PackageEncryption.Encrypt(content, password);
        }

        private static void CopyRelationships(IEnumerable<PackageRelationship> source, Func<Uri, TargetMode, string, string, PackageRelationship> create)
        {
            foreach (var r in source) create(r.TargetUri, r.TargetMode, r.RelationshipType, r.Id);
        }

        /// <summary>The content type matching the file extension; a template opened as .xltx may be saved as .xlsx.</summary>
        private string MainContentType(string path)
        {
            const string plain = "application/vnd.openxmlformats-officedocument.spreadsheetml.", macro = "application/vnd.ms-excel.";
            var current = _package.GetPart(Part.Uri).ContentType;
            bool hasMacro = current.StartsWith(macro, StringComparison.Ordinal);
            var (wanted, wantsMacro) = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".xlsx" => (plain + "sheet.main+xml", false),
                ".xltx" => (plain + "template.main+xml", false),
                ".xlsm" => (macro + "sheet.macroEnabled.main+xml", true),
                ".xltm" => (macro + "template.macroEnabled.main+xml", true),
                _ => (current, hasMacro),
            };
            if (hasMacro && !wantsMacro) throw new NotSupportedException("A macro-enabled workbook must be saved as .xlsm or .xltm.");
            return wanted;
        }

        public void Dispose()
        {
            Document.Dispose();
            ((IDisposable)_package).Dispose();
            _stream.Dispose();
        }

        #endregion

        #region sheets

        /// <summary>Throws when a sheet name breaks Excel's rules or is taken by another sheet.</summary>
        public void CheckName(string name, S.Sheet? except = null)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 31 || Regex.IsMatch(name, @"[\\/?*\[\]:]|^'|'$"))
            {
                throw new ArgumentException($"'{name}' is not a valid sheet name.", nameof(name));
            }
            if (Xml.Sheets!.Elements<S.Sheet>().Any(s => s != except && string.Equals(s.Name?.Value, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"The sheet name '{name}' is duplicated.");
            }
        }

        public SheetContext AddSheet(string name)
        {
            CheckName(name);
            var part = Part.AddNewPart<WorksheetPart>();
            // Excel on a screen with 200 % shows rows at half their height when the view is missing.
            part.Worksheet = new S.Worksheet(new S.SheetViews(new S.SheetView { WorkbookViewId = 0 }), new S.SheetData());
            // Without a height for empty rows each program would choose its own.
            var format = _sheets.FirstOrDefault()?.Xml.SheetFormatProperties;
            if (format != null) part.Worksheet.SheetFormatProperties = new S.SheetFormatProperties { DefaultRowHeight = format.DefaultRowHeight, DefaultColumnWidth = format.DefaultColumnWidth, BaseColumnWidth = format.BaseColumnWidth };
            else if (_sheets.Count == 0) part.Worksheet.SheetFormatProperties = new S.SheetFormatProperties { DefaultRowHeight = 15 };
            return Register(part, name);
        }

        private SheetContext Register(WorksheetPart part, string name)
        {
            uint id = Xml.Sheets!.Elements<S.Sheet>().Select(s => s.SheetId?.Value ?? 0).DefaultIfEmpty(0u).Max() + 1;
            var entry = new S.Sheet { Name = name, SheetId = id, Id = Part.GetIdOfPart(part) };
            Xml.Sheets!.AppendChild(entry);
            var sheet = new SheetContext(this, entry, part);
            _sheets.Add(sheet);
            Touch();
            return sheet;
        }

        /// <summary>Copy sheets together: what refers from one of them to another does so among the copies as well.</summary>
        public List<SheetContext> CopySheets(IReadOnlyList<SheetContext> sources, IReadOnlyList<string> names)
        {
            foreach (var name in names) CheckName(name);
            foreach (var source in sources) source.Anchors.Settle();
            var copies = sources.Select((s, i) => CopyParts(s, names[i])).ToList();
            var renamed = sources.Select((s, i) => (s.Name, names[i])).ToDictionary(p => p.Name, p => p.Item2, StringComparer.OrdinalIgnoreCase);
            var tables = UniquifyTables(copies, out var tableIds);
            PivotStore.FollowCopies(this, sources.Zip(copies).ToList(), tables, tableIds);
            string Follow(string formula) => RenameTables(FormulaRewriter.RenameSheets(formula, renamed, bothEnds: true), tables);

            foreach (var copy in copies)
            {
                foreach (var (_, _, cell) in copy.StoredCells(SheetContext.Everything))
                {
                    if (cell.CellFormula is not { Text.Length: > 0 } formula) continue;
                    var text = Follow(formula.Text);
                    if (text != formula.Text) formula.Text = text;
                }
                ModernChart.Resolve(this, copy);
                RewriteSheetExtras(copy, Follow);
                Spills.Include(copy);
            }

            // Sheet-level names such as the print area belong to the sheet and are copied with it. A name for the whole
            // workbook that refers to a copied sheet gets a sheet-level twin, so that the copies use their own data.
            var defined = Xml.DefinedNames?.Elements<S.DefinedName>().ToList() ?? [];
            for (int i = 0; i < copies.Count; i++)
            {
                int from = PositionOf(sources[i]), to = PositionOf(copies[i]);
                var own = defined.Where(d => d.LocalSheetId?.Value == from).ToList();
                var shared = defined.Where(d => d.LocalSheetId == null && d.Function?.Value != true && d.Name?.Value?.StartsWith("_xlchart.", StringComparison.Ordinal) != true && Follow(d.Text) != d.Text
                    && !own.Any(o => string.Equals(o.Name?.Value, d.Name?.Value, StringComparison.OrdinalIgnoreCase)));
                foreach (var name in own.Concat(shared).ToList())
                {
                    var clone = (S.DefinedName)name.CloneNode(true);
                    clone.LocalSheetId = (uint)to;
                    clone.Text = Follow(name.Text);
                    Xml.DefinedNames!.AppendChild(clone);
                }
            }
            FormulasChanged = true;
            return copies;
        }

        /// <summary>
        /// Copy a sheet of another workbook with its formats, texts, drawings and tables. Formulas and rules keep referring
        /// to other sheets by name, if there are such sheets here; otherwise the formulas are replaced by their results.
        /// </summary>
        public SheetContext Import(SheetContext source, string name)
        {
            CheckName(name);
            source.Anchors.Settle();
            // The formats of this workbook have other numbers.
            source.ExpandAll();
            source.Unshare();
            if (source.Book.Mode != CalculationMode.Never) source.Book.CalculateIfNeeded();
            source.FormControls.Sync();
            foreach (var p in Reachable(source.Part)) if (p.IsRootElementLoaded) p.RootElement!.Save();
            var copy = Register(Part.AddPart(source.Part), name);
            copy.FormControls.Renew();
            Signing.SignatureLineStore.Renew(copy);
            ThreadStore.Renew(copy, source.Book);
            foreach (var view in copy.Xml.Descendants<S.SheetView>()) view.TabSelected = null;

            var styles = new Dictionary<uint, uint>();
            // The default format differs too when the workbooks use different fonts.
            uint Style(uint index) => styles.TryGetValue(index, out uint known) ? known : styles[index] = Styles.Import(source.Book.Styles, index);
            foreach (var row in copy.Data.Elements<S.Row>()) if (row.StyleIndex?.Value is { } style) row.StyleIndex = Style(style);
            foreach (var column in copy.Xml.Descendants<S.Column>()) if (column.Style?.Value is { } style) column.Style = Style(style);
            foreach (var rule in copy.Xml.Descendants<S.ConditionalFormattingRule>())
            {
                if (rule.FormatId?.Value is { } id && source.Book.Styles.DifferentialAt(id) is { } format) rule.FormatId = Styles.AddDifferential((S.DifferentialFormat)format.CloneNode(true));
            }

            var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [source.Name] = name };
            var tables = UniquifyTables([copy], out var tableIds);
            PivotStore.FollowCopies(source.Book, [(source, copy)], tables, tableIds);
            string Follow(string formula) => RenameTables(FormulaRewriter.RenameSheets(formula, renamed, bothEnds: true), tables);
            var foreign = source.Book.TableNames().Except(source.Part.TableDefinitionParts.Select(p => p.Table!.DisplayName?.Value ?? "")).ToList();
            var names = (source.Book.Xml.DefinedNames?.Elements<S.DefinedName>() ?? []).Where(d => d.Name?.Value?.StartsWith("_xlnm.", StringComparison.Ordinal) == false).ToList();
            bool Resolves(string formula)
            {
                bool result = true;
                FormulaRewriter.Rewrite(formula, (sheet, reference) =>
                {
                    if (sheet != null && Find(sheet) == null) result = false;
                    return (sheet, reference);
                });
                var plain = System.Text.RegularExpressions.Regex.Replace(formula, "\"[^\"]*\"", "");
                bool Uses(string word) => System.Text.RegularExpressions.Regex.IsMatch(plain, $@"(?<![\p{{L}}\p{{N}}_.\\]){System.Text.RegularExpressions.Regex.Escape(word)}(?![\p{{L}}\p{{N}}_.\\(])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                return result && !foreign.Any(Uses) && !names.Any(n => Uses(n.Name!.Value!));
            }
            foreach (var (row, column, cell) in copy.CellsIn(SheetContext.Everything))
            {
                cell.StyleIndex = Style(copy.StyleOf(cell));
                if (cell.DataType?.Value == S.CellValues.SharedString && int.TryParse(cell.CellValue?.Text, out int index) && source.Book.Strings.ItemAt(index) is { } item)
                {
                    int own = item.ChildElements.Count == 1 && item.Text != null ? Strings.Add(source.Book.Strings[index]) : Strings.Add((S.SharedStringItem)item.CloneNode(true));
                    cell.CellValue = new S.CellValue(own.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                // The marks of cells are listed in the workbook, too.
                bool isDynamic = SpillStore.IsDynamic(cell);
                (cell.CellMetaIndex, cell.ValueMetaIndex) = (null, null);
                if (cell.CellFormula is not { Text.Length: > 0 } formula) continue;
                var text = Follow(formula.Text);
                if (Resolves(text))
                {
                    formula.Text = text;
                    if (isDynamic) cell.CellMetaIndex = Spills.Index();
                }
                else cell.CellFormula = null;
            }
            Spills.Include(copy);
            ModernChart.Resolve(source.Book, copy);
            RewriteSheetExtras(copy, Follow);
            int from = source.Book.PositionOf(source);
            foreach (var own in source.Book.Xml.DefinedNames?.Elements<S.DefinedName>().Where(d => d.LocalSheetId?.Value == from).ToList() ?? [])
            {
                var clone = (S.DefinedName)own.CloneNode(true);
                clone.LocalSheetId = (uint)PositionOf(copy);
                clone.Text = Follow(own.Text);
                (Xml.DefinedNames ??= new S.DefinedNames()).AppendChild(clone);
            }
            FormulasChanged = true;
            return copy;
        }

        private SheetContext CopyParts(SheetContext source, string name)
        {
            source.FormControls.Sync();
            source.Part.Worksheet!.Save();

            // Adding a part to another document copies it with everything it refers to, so go there and back.
            WorksheetPart part;
            using (var temporary = SpreadsheetDocument.Create(new MemoryStream(), SpreadsheetDocumentType.Workbook))
            {
                foreach (var p in Reachable(source.Part)) if (p.IsRootElementLoaded) p.RootElement!.Save();
                part = Part.AddPart(temporary.AddWorkbookPart().AddPart(source.Part));
            }

            var copy = Register(part, name);
            copy.CopyBlocksFrom(source);
            copy.FormControls.Renew();
            Signing.SignatureLineStore.Renew(copy);
            ThreadStore.Renew(copy);
            foreach (var view in copy.Xml.Descendants<S.SheetView>()) view.TabSelected = null;
            return copy;
        }

        /// <summary>Table ids and names must be unique in the workbook. Returns the new names of the tables on the copies.</summary>
        private Dictionary<string, string> UniquifyTables(List<SheetContext> copies, out Dictionary<uint, uint> ids)
        {
            ids = [];
            var others = _sheets.Except(copies).SelectMany(s => s.Part.TableDefinitionParts).Select(p => p.Table!).ToList();
            uint id = others.Select(t => t.Id?.Value ?? 0).DefaultIfEmpty(0u).Max();
            var names = new HashSet<string>(others.Select(t => t.DisplayName?.Value ?? ""), StringComparer.OrdinalIgnoreCase);
            var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in copies.SelectMany(c => c.Part.TableDefinitionParts).Select(p => p.Table!))
            {
                string original = table.DisplayName?.Value ?? "Table", name = original;
                for (int n = 2; !names.Add(name); n++) name = $"{original}_{n}";
                if (table.Id?.Value is { } old) ids[old] = id + 1;
                table.Id = ++id;
                table.Name = table.DisplayName = name;
                renamed[original] = name;
            }
            return renamed;
        }

        private static string RenameTables(string formula, Dictionary<string, string> names)
            => names.Count == 0 ? formula : Regex.Replace(formula, "\"(?:[^\"]|\"\")*\"|'(?:[^']|'')*'|(?<![\\p{L}\\p{N}_.])(?<name>[\\p{L}_\\\\][\\p{L}\\p{N}_.\\\\]*)(?=\\[)",
                m => m.Groups["name"].Success && names.TryGetValue(m.Value, out var name) ? name : m.Value);

        /// <summary>The text of a name that belongs to a sheet, or null.</summary>
        public string? LocalName(SheetContext sheet, string name) => FindLocalName(sheet, name)?.Text;

        private S.DefinedName? FindLocalName(SheetContext sheet, string name)
        {
            int position = PositionOf(sheet);
            return Xml.DefinedNames?.Elements<S.DefinedName>().FirstOrDefault(d => d.LocalSheetId?.Value == position && Same(d.Name?.Value, name));
        }

        /// <summary>Set or, with null, remove a name that belongs to a sheet.</summary>
        public void SetLocalName(SheetContext sheet, string name, string? text) => SetName(sheet, name, text);

        /// <summary>Set or remove a name of a sheet or, with null, of the workbook. False when there was none to remove.</summary>
        public bool SetName(SheetContext? sheet, string name, string? text)
        {
            var known = sheet != null ? FindLocalName(sheet, name) : Xml.DefinedNames?.Elements<S.DefinedName>().FirstOrDefault(d => d.LocalSheetId == null && Same(d.Name?.Value, name));
            if (text == null)
            {
                known?.Remove();
                if (Xml.DefinedNames is { HasChildren: false } empty) empty.Remove();
            }
            else if (known != null) known.Text = text;
            else (Xml.DefinedNames ??= new S.DefinedNames()).AppendChild(new S.DefinedName(text) { Name = name, LocalSheetId = sheet == null ? null : (uint)PositionOf(sheet) });
            return known != null || text != null;
        }

        public void RemoveSheet(SheetContext sheet)
        {
            var visible = Xml.Sheets!.Elements<S.Sheet>().Where(s => s.State == null || s.State.Value == S.SheetStateValues.Visible).ToList();
            if (visible.Count == 1 && visible[0] == sheet.Entry) throw new InvalidOperationException("A workbook must keep at least one visible sheet.");

            int position = PositionOf(sheet);
            string removed = sheet.Name;
            _sheets.Remove(sheet);
            sheet.Entry.Remove();
            var caches = sheet.Part.PivotTableParts.Select(p => p.PivotTableCacheDefinitionPart).OfType<PivotTableCacheDefinitionPart>().ToList();
            Part.DeletePart(sheet.Part);
            PivotStore.DropUnused(this, caches);
            SlicerStore.Clean(this);
            TimelineStore.Clean(this);

            foreach (var name in Xml.DefinedNames?.Elements<S.DefinedName>().ToList() ?? [])
            {
                if (name.LocalSheetId?.Value is not { } local) continue;
                if (local == position) name.Remove();
                else if (local > position) name.LocalSheetId = local - 1;
            }
            if (Xml.DefinedNames is { HasChildren: false } empty) empty.Remove();
            foreach (var view in Xml.Descendants<S.WorkbookView>())
            {
                if (view.ActiveTab?.Value is { } tab && tab >= position) view.ActiveTab = tab > position ? tab - 1 : 0;
                if (view.FirstSheet?.Value is { } first && first >= position) view.FirstSheet = first > position ? first - 1 : 0;
            }

            RewriteFormulas((_, f) => FormulaRewriter.Rewrite(f, (s, r) => Same(s, removed) ? null : (s, r)));
            Touch();
        }

        /// <summary>Move a sheet to a 0-based position among all sheets.</summary>
        public void MoveSheet(SheetContext sheet, int position)
        {
            var before = Xml.Sheets!.Elements<S.Sheet>().ToList();
            int from = PositionOf(sheet);
            if (from == position) return;
            sheet.Entry.Remove();
            Xml.Sheets.InsertAt(sheet.Entry, position);
            var after = Xml.Sheets.Elements<S.Sheet>().ToList();
            _sheets.Sort((a, b) => after.IndexOf(a.Entry).CompareTo(after.IndexOf(b.Entry)));
            uint Moved(uint old) => old < before.Count ? (uint)after.IndexOf(before[(int)old]) : old;
            foreach (var name in Xml.DefinedNames?.Elements<S.DefinedName>() ?? []) if (name.LocalSheetId?.Value is { } id) name.LocalSheetId = Moved(id);
            foreach (var view in Xml.Descendants<S.WorkbookView>())
            {
                view.ActiveTab = Moved(view.ActiveTab?.Value ?? 0);
                view.FirstSheet = null;
            }
            // Spans such as Sheet1:Sheet3 now hold other sheets, and SHEET() gives another number.
            Touch();
        }

        public void RenameSheet(SheetContext sheet, string name)
        {
            CheckName(name, sheet.Entry);
            var old = sheet.Name;
            if (old == name) return;
            sheet.Entry.Name = name;
            var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [old] = name };
            RewriteFormulas((_, f) => FormulaRewriter.RenameSheets(f, renamed));
            foreach (var source in PivotSources().Where(s => Same(s.Sheet?.Value, old))) source.Sheet = name;
        }

        private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>Position among all sheets, chart sheets included, as used by local names and tabs.</summary>
        public int PositionOf(SheetContext sheet) => Xml.Sheets!.Elements<S.Sheet>().ToList().IndexOf(sheet.Entry);

        /// <summary>Make a sheet the only selected tab. Several selected tabs would be edited together in Excel.</summary>
        public void Activate(SheetContext sheet)
        {
            foreach (var other in _sheets) foreach (var view in other.Xml.Descendants<S.SheetView>()) view.TabSelected = null;
            sheet.View.TabSelected = true;
            var views = Xml.BookViews ??= new S.BookViews();
            var book = views.GetFirstChild<S.WorkbookView>() ?? views.AppendChild(new S.WorkbookView());
            book.ActiveTab = (uint)PositionOf(sheet);
        }

        #endregion

        #region formulas

        /// <summary>A part and everything reachable from it.</summary>
        public static IEnumerable<OpenXmlPart> Reachable(OpenXmlPart root)
        {
            var seen = new HashSet<OpenXmlPart> { root };
            var queue = new Queue<OpenXmlPart>(seen);
            while (queue.TryDequeue(out var part))
            {
                yield return part;
                foreach (var child in part.Parts) if (seen.Add(child.OpenXmlPart)) queue.Enqueue(child.OpenXmlPart);
            }
        }

        public IEnumerable<S.WorksheetSource> PivotSources()
            => Part.PivotTableCacheDefinitionParts.SelectMany(p => p.PivotCacheDefinition!.Descendants<S.WorksheetSource>());

        /// <summary>Rewrite every formula of the workbook. The callback receives the sheet a formula lives on, or null.</summary>
        public void RewriteFormulas(Func<string?, string, string> rewrite)
        {
            FormulasChanged = true;
            foreach (var sheet in _sheets)
            {
                sheet.Unshare();
                foreach (var (_, _, cell) in sheet.StoredCells(SheetContext.Everything))
                {
                    if (cell.CellFormula is not { Text.Length: > 0 } formula) continue;
                    var text = rewrite(sheet.Name, formula.Text);
                    if (text != formula.Text) formula.Text = text;
                }
                RewriteSheetExtras(sheet, f => rewrite(sheet.Name, f));
            }
            foreach (var name in Xml.DefinedNames?.Elements<S.DefinedName>() ?? []) name.Text = rewrite(null, name.Text);
            foreach (var chartsheet in Part.ChartsheetParts) RewriteDrawings(chartsheet, f => rewrite(null, f));
        }

        /// <summary>Rewrite the formulas of a sheet that are not in cells: rules, tables, drawings, charts and controls.</summary>
        private static void RewriteSheetExtras(SheetContext sheet, Func<string, string> rewrite)
        {
            foreach (var child in sheet.Xml.ChildElements)
            {
                if (child is not S.SheetData) RewriteText(child, rewrite, "formula", "formula1", "formula2", "f");
            }
            foreach (var table in sheet.Part.TableDefinitionParts) RewriteText(table.Table!, rewrite, "calculatedColumnFormula", "totalsRowFormula");
            foreach (var control in sheet.Part.ControlPropertiesParts)
            {
                RewriteAttributes(control.RootElement!, rewrite, "fmlaLink", "fmlaRange", "fmlaTxbx", "fmlaGroup");
            }
            RewriteDrawings(sheet.Part, rewrite);
        }

        private static void RewriteDrawings(OpenXmlPart owner, Func<string, string> rewrite)
        {
            foreach (var part in Reachable(owner))
            {
                if (part is DrawingsPart drawing) RewriteAttributes(drawing.WorksheetDrawing!, rewrite, "textlink", "cellRange");
                else if (part is ChartPart or ExtendedChartPart) RewriteText(part.RootElement!, rewrite, "f", "sqref");
            }
        }

        private static void RewriteText(OpenXmlElement root, Func<string, string> rewrite, params string[] names)
        {
            foreach (var element in root.Descendants().Where(e => names.Contains(e.LocalName) && e.InnerText.Length > 0).ToList())
            {
                var old = element.InnerText;
                var text = rewrite(old);
                if (text == old) continue;
                if (element is OpenXmlLeafTextElement leaf) leaf.Text = text;
                else if (element is OpenXmlUnknownElement) element.InnerXml = System.Security.SecurityElement.Escape(text);
            }
        }

        private static void RewriteAttributes(OpenXmlElement root, Func<string, string> rewrite, params string[] names)
        {
            foreach (var element in root.Descendants().Prepend(root).ToList())
            {
                foreach (var attribute in element.GetAttributes().Where(a => names.Contains(a.LocalName) && !string.IsNullOrEmpty(a.Value)).ToList())
                {
                    var text = rewrite(attribute.Value!);
                    if (text != attribute.Value) element.SetAttribute(new OpenXmlAttribute(attribute.Prefix, attribute.LocalName, attribute.NamespaceUri, text));
                }
            }
        }

        #endregion
    }
}
