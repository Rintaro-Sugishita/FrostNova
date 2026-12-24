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
        private readonly List<SheetContext> _sheets = new();
        private StyleStore? _styles;
        private SharedStringStore? _strings;
        private bool _touched;

        public SpreadsheetDocument Document { get; }
        public WorkbookPart Part => Document.WorkbookPart!;
        public S.Workbook Xml => Part.Workbook!;

        /// <summary>Set when formulas were added, removed or moved, which outdates the calculation chain.</summary>
        public bool FormulasChanged { get; set; }

        /// <summary>True when Excel is to recalculate the workbook when it opens the saved file.</summary>
        public bool Recalculate { get; set; } = true;

        private WorkbookContext(byte[] content)
        {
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

        public static WorkbookContext Load(string path)
        {
            var content = File.ReadAllBytes(path);
            if (PackageEncryption.IsCompoundFile(content)) throw new NotSupportedException("Password-protected files and the old .xls format cannot be opened.");
            return new WorkbookContext(content);
        }

        public static WorkbookContext Create()
        {
            var stream = new MemoryStream();
            using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
            {
                document.AddWorkbookPart().Workbook = new S.Workbook(new S.Sheets());
            }
            return new WorkbookContext(stream.ToArray());
        }

        public StyleStore Styles => _styles ??= new StyleStore(Part);
        public SharedStringStore Strings => _strings ??= new SharedStringStore(Part);
        public IReadOnlyList<SheetContext> Sheets => _sheets;
        public bool Uses1904 => Xml.WorkbookProperties?.Date1904?.Value == true;

        /// <summary>Record that cell content changed, so cached formula results can no longer be trusted.</summary>
        public void Touch() => _touched = true;

        public SheetContext? Find(string name)
            => _sheets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Formulas whose result was left to Excel by the last calculation.</summary>
        public IReadOnlyList<UncalculatedCell> Uncalculated { get; private set; } = [];

        /// <summary>Calculate all formulas and store their results.</summary>
        public void Calculate() => Uncalculated = Calculation.Calculator.Run(this);

        #region save

        public void Save(string path, string? password = null)
        {
            // Check before anything is written, so that an unusable name cannot damage an existing file.
            var mainType = MainContentType(path);

            foreach (var sheet in _sheets) sheet.PrepareSave();
            if (_touched && Recalculate)
            {
                Calculate();
                var calculation = Xml.CalculationProperties ??= new S.CalculationProperties();
                // With every result in place Excel has nothing to recalculate, and so nothing to ask about on closing.
                calculation.FullCalculationOnLoad = Uncalculated.Count > 0 ? true : null;
                // Excel also recalculates files marked as calculated by an older version than itself.
                if (Uncalculated.Count == 0 && (calculation.CalculationId?.Value ?? 0) < 191029) calculation.CalculationId = 191029;
            }
            if (FormulasChanged && Part.CalculationChainPart is { } chain) Part.DeletePart(chain);
            Document.Save();

            // The open package is only complete once disposed, so copy it part by part instead.
            using var output = new MemoryStream();
            using (var target = Package.Open(output, FileMode.Create, FileAccess.ReadWrite))
            {
                CopyRelationships(_package.GetRelationships(), target.CreateRelationship);
                foreach (var part in _package.GetParts())
                {
                    if (part.ContentType == "application/vnd.openxmlformats-package.relationships+xml") continue;
                    var type = part.Uri == Part.Uri ? mainType : part.ContentType;
                    var copy = target.CreatePart(part.Uri, type, CompressionOption.Normal);
                    using (var from = part.GetStream(FileMode.Open, FileAccess.Read))
                    using (var to = copy.GetStream(FileMode.Create, FileAccess.Write))
                    {
                        from.CopyTo(to);
                    }
                    CopyRelationships(part.GetRelationships(), copy.CreateRelationship);
                }
            }
            var content = output.ToArray();
            File.WriteAllBytes(path, string.IsNullOrEmpty(password) ? content : PackageEncryption.Encrypt(content, password));
        }

        private static void CopyRelationships(PackageRelationshipCollection source, Func<Uri, TargetMode, string, string, PackageRelationship> create)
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
            part.Worksheet = new S.Worksheet(new S.SheetData());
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

        public SheetContext CopySheet(SheetContext source, string name)
        {
            CheckName(name);
            if (source.Part.PivotTableParts.Any() || source.Part.GetPartsOfType<SlicersPart>().Any())
            {
                throw new NotSupportedException($"Sheet '{source.Name}' contains a pivot table or slicer and cannot be copied.");
            }
            source.Part.Worksheet!.Save();

            // Adding a part to another document copies it with everything it refers to, so go there and back.
            WorksheetPart part;
            using (var temporary = SpreadsheetDocument.Create(new MemoryStream(), SpreadsheetDocumentType.Workbook))
            {
                foreach (var p in Reachable(source.Part)) if (p.IsRootElementLoaded) p.RootElement!.Save();
                part = Part.AddPart(temporary.AddWorkbookPart().AddPart(source.Part));
            }

            var copy = Register(part, name);
            foreach (var view in copy.Xml.Descendants<S.SheetView>()) view.TabSelected = null;
            UniquifyTables(copy);

            // The copied charts and links should show the copy's own data.
            var visitor = RenameVisitor(source.Name, name);
            RewriteSheetExtras(copy, f => FormulaRewriter.Rewrite(f, visitor));

            // Sheet-level names such as the print area belong to the sheet and are copied with it.
            int from = PositionOf(source), to = PositionOf(copy);
            foreach (var defined in Xml.DefinedNames?.Elements<S.DefinedName>().Where(d => d.LocalSheetId?.Value == from).ToList() ?? [])
            {
                var clone = (S.DefinedName)defined.CloneNode(true);
                clone.LocalSheetId = (uint)to;
                clone.Text = FormulaRewriter.Rewrite(defined.Text, visitor);
                Xml.DefinedNames!.AppendChild(clone);
            }
            FormulasChanged = true;
            return copy;
        }

        /// <summary>Table ids and names must be unique in the workbook.</summary>
        private void UniquifyTables(SheetContext copy)
        {
            var others = _sheets.Where(s => s != copy).SelectMany(s => s.Part.TableDefinitionParts).Select(p => p.Table!).ToList();
            uint id = others.Select(t => t.Id?.Value ?? 0).DefaultIfEmpty(0u).Max();
            var names = new HashSet<string>(others.Select(t => t.DisplayName?.Value ?? ""), StringComparer.OrdinalIgnoreCase);
            foreach (var table in copy.Part.TableDefinitionParts.Select(p => p.Table!))
            {
                string original = table.DisplayName?.Value ?? "Table", name = original;
                for (int n = 2; !names.Add(name); n++) name = $"{original}_{n}";
                table.Id = ++id;
                table.Name = table.DisplayName = name;
                foreach (var (_, _, cell) in copy.CellsIn(SheetContext.Everything))
                {
                    if (cell.CellFormula is { Text.Length: > 0 } formula) formula.Text = RenameTable(formula.Text, original, name);
                }
                foreach (var formula in table.Descendants<OpenXmlLeafTextElement>()) formula.Text = RenameTable(formula.Text, original, name);
            }
        }

        private static string RenameTable(string formula, string from, string to)
            => Regex.Replace(formula, "\"(?:[^\"]|\"\")*\"|(?<![\\p{L}\\p{N}_.])" + Regex.Escape(from) + @"(?=\[)",
                m => m.Value[0] == '"' ? m.Value : to, RegexOptions.IgnoreCase);

        public void RemoveSheet(SheetContext sheet)
        {
            var visible = Xml.Sheets!.Elements<S.Sheet>().Where(s => s.State == null || s.State.Value == S.SheetStateValues.Visible).ToList();
            if (visible.Count == 1 && visible[0] == sheet.Entry) throw new InvalidOperationException("A workbook must keep at least one visible sheet.");

            int position = PositionOf(sheet);
            string removed = sheet.Name;
            _sheets.Remove(sheet);
            sheet.Entry.Remove();
            Part.DeletePart(sheet.Part);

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

        public void RenameSheet(SheetContext sheet, string name)
        {
            CheckName(name, sheet.Entry);
            var old = sheet.Name;
            if (old == name) return;
            sheet.Entry.Name = name;
            var visitor = RenameVisitor(old, name);
            RewriteFormulas((_, f) => FormulaRewriter.Rewrite(f, visitor));
            foreach (var source in PivotSources().Where(s => Same(s.Sheet?.Value, old))) source.Sheet = name;
        }

        private static FormulaRewriter.Visitor RenameVisitor(string from, string to)
            => (sheet, reference) => (Same(sheet, from) ? to : sheet, reference);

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
                foreach (var (_, _, cell) in sheet.CellsIn(SheetContext.Everything))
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
