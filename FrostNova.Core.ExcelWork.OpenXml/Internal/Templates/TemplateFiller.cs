using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Templates
{
    /// <summary>
    /// Fills one sheet. First everything is looked up and laid out, so that a mistake in the template is found before
    /// the sheet changes. Then room is made for the copies, and what belongs to the cells is spread over it.
    /// </summary>
    internal sealed partial class TemplateFiller(SheetContext sheet, Scope root, CultureInfo culture)
    {
        /// <summary>A cell of the template that is not a constant.</summary>
        private sealed record Field(List<Tag> Tags, Tag? Single, string Place);

        /// <summary>A cell of the result.</summary>
        private sealed class Output(int row, int column, Copy? rowCopy, Copy? columnCopy, S.Cell source, Field? field)
        {
            public int Row { get; } = row;
            public int Column { get; } = column;
            public Copy? RowCopy { get; } = rowCopy;
            public Copy? ColumnCopy { get; } = columnCopy;
            public S.Cell Source { get; } = source;
            public Field? Field { get; } = field;
            public object? Value { get; set; }

            /// <summary>The formula of the template, referring to the copies.</summary>
            public string? Formula { get; set; }
            public string? Format { get; set; }
            public string? Link { get; set; }
            public S.SharedStringItem? Rich { get; set; }
        }

        private readonly TemplateAxis _rows = new("row"), _columns = new("column");
        private readonly List<string> _errors = new();
        private readonly HashSet<string> _known = new();
        private readonly Dictionary<(int row, int column), Field> _fields = new();
        private readonly SortedDictionary<int, List<(int column, S.Cell cell)>> _cells = new();
        private readonly List<(int row, int template, List<Output> cells)> _output = new();
        private readonly List<LargeBand> _large = new();
        private readonly List<CellArea> _merged = new();

        private sealed record LargeBand(Band Band, int Column, List<object?[]> Rows, uint[] Styles);

        public void Fill()
        {
            sheet.Unshare();
            sheet.Book.Spills.WithdrawAll(sheet);
            sheet.Anchors.Settle();
            Read();
            _rows.Close(_errors);
            _columns.Close(_errors);
            Check();
            CheckTables();
            _rows.Build(Expand, root);
            _columns.Build(Expand, root);
            Check();
            Evaluate();
            EvaluateDrawings();
            CheckFormulas();
            Check();
            if (_fields.Count == 0 && _rows.Bands.Count + _columns.Bands.Count == 0 && !_hasTexts) return;
            Write();
        }

        private void Check()
        {
            if (_errors.Count > 0) throw new TemplateException(_errors);
        }

        private void Error(string place, Exception e)
        {
            var text = $"{sheet.Name}!{place}: {e.Message}";
            if (_known.Add(text)) _errors.Add(text);
        }

        private T? Try<T>(string place, Func<T?> action)
        {
            try
            {
                return action();
            }
            catch (Exception e) when (e is FormatException or UnknownNameException or NotSupportedException)
            {
                Error(place, e);
                return default;
            }
        }

        private List<Scope> Expand(Band band, Scope scope) => Try(band.Place, () => Tag.Expand(band.Tag, new Scopes(scope), band.KeepsOne)) ?? [];

        #region reading

        private void Read()
        {
            var open = new Stack<(Band band, bool isRow)>();
            foreach (var (row, column, cell) in sheet.StoredCells(SheetContext.Everything))
            {
                if (!_cells.TryGetValue(row, out var cells)) _cells[row] = cells = new();
                cells.Add((column, cell));
                if (cell.CellFormula != null || sheet.RawValue(cell) is not string text || !Tag.AreIn(text)) continue;
                var place = new CellArea(row, column, row, column).ToString();
                if (Try(place, () => Tag.Parse(text)) is not { } tags) continue;
                for (int i = 0; i < tags.Count; i++)
                {
                    var tag = tags[i];
                    if (tag.Kind is Tag.TagKind.Text or Tag.TagKind.Value) continue;
                    if (tag.End >= 0) { i = tag.End; continue; }
                    // A mark for whole rows or columns does not show.
                    tags[i] = Tag.Nothing;
                    if (tag.Kind == Tag.TagKind.Close)
                    {
                        if (open.Count == 0 || !Tag.Closes(tag, open.Peek().band.Tag))
                        {
                            _errors.Add($"{sheet.Name}!{place}: '{{{{/{tag.Text}}}}}' closes nothing" + (open.Count > 0 ? $"; '{open.Peek().band.Tag.Expression!.Text}' from {open.Peek().band.Place} is still open" : ""));
                            continue;
                        }
                        var (closed, isRow) = open.Pop();
                        closed.To = isRow ? row : column;
                        if (closed.To < closed.From) _errors.Add($"{sheet.Name}!{place}: '{closed.Tag.Expression!.Text}' ends to the left of its beginning");
                        continue;
                    }
                    bool repeatsRows = !tag.Has("right");
                    var band = new Band(tag, place, repeatsRows ? row : column) { Parent = open.FirstOrDefault(o => o.isRow == repeatsRows).band };
                    (band.Parent?.Children ?? (repeatsRows ? _rows : _columns).Bands).Add(band);
                    open.Push((band, repeatsRows));
                }
                var values = tags.Where(t => t.Kind != Tag.TagKind.Text || t.Text.Trim().Length > 0).ToList();
                _fields[(row, column)] = new Field(tags, values is [{ Kind: Tag.TagKind.Value } single] ? single : null, place);
            }
            foreach (var (band, _) in open) _errors.Add($"{sheet.Name}!{band.Place}: '{{{{#{band.Tag.Expression!.Text}}}}}' is not closed; put {{{{/{band.Tag.Expression.Text}}}}} into the last cell of what is repeated");
        }

        /// <summary>A table keeps at least one row, and its columns are fixed.</summary>
        private void CheckTables()
        {
            foreach (var table in sheet.Part.TableDefinitionParts.Select(p => p.Table!))
            {
                var area = CellArea.Parse(table.Reference!.Value!);
                int first = area.Row1 + (int)(table.HeaderRowCount?.Value ?? 1), last = area.Row2 - (int)(table.TotalsRowCount?.Value ?? 0);
                foreach (var band in _rows.Bands)
                {
                    if (band.From <= area.Row1 && band.To >= area.Row1) _errors.Add($"{sheet.Name}!{band.Place}: the table '{table.DisplayName}' cannot be repeated as a whole; repeat its rows, or use a range");
                    else if (band.From <= first && band.To >= last) band.KeepsOne = true;
                }
                if (_columns.Bands.Find(b => b.From <= area.Column2 && b.To >= area.Column1) is { } columns) _errors.Add($"{sheet.Name}!{columns.Place}: the columns of the table '{table.DisplayName}' cannot be repeated");
            }
            Check();
        }

        #endregion

        #region evaluating

        private IEnumerable<(int line, Copy? copy)> ColumnsOf(int template)
            => _columns.BandAt(template) == null ? [(_columns.Place(template), null)] : _columns.CopiesOf(template).Select(c => (c.line, (Copy?)c.copy));

        private Scopes ScopesOf(Copy? row, Copy? column) => new(row?.Scope ?? root, column?.Scope);

        private void Evaluate()
        {
            foreach (var band in _rows.Bands)
            {
                if (Large(band) is { } large) { _large.Add(large); continue; }
                int row = _rows.Place(band.From);
                foreach (var (template, copy) in _rows.LinesOf(band)) Evaluate(row++, template, copy);
            }
            foreach (var template in _cells.Keys.ToList())
            {
                if (_rows.BandAt(template) != null) continue;
                if (_columns.Bands.Count > 0 || _cells[template].Any(c => _fields.ContainsKey((template, c.column)))) Evaluate(_rows.Place(template), template, null);
            }
            MergeEqual();
        }

        private void Evaluate(int row, int template, Copy? copy)
        {
            var cells = new List<Output>();
            foreach (var (column, cell) in _cells.GetValueOrDefault(template) ?? [])
            {
                var field = _fields.GetValueOrDefault((template, column));
                foreach (var (line, columnCopy) in ColumnsOf(column))
                {
                    var output = new Output(row, line, copy, columnCopy, cell, field);
                    if (cell.CellFormula is { Text.Length: > 0 } formula)
                    {
                        output.Formula = Try(new CellArea(template, column, template, column).ToString(), () => Map(formula.Text, sheet.Name, copy, columnCopy, isTemplate: true));
                    }
                    if (field != null) Try(field.Place, () => { Evaluate(output, field, ScopesOf(copy, columnCopy)); return ""; });
                    cells.Add(output);
                }
            }
            _output.Add((row, template, cells));
        }

        private void Evaluate(Output output, Field field, Scopes scopes)
        {
            if (field.Single is { } single)
            {
                output.Value = single.Get(scopes);
                if (output.Value is Stream stream)
                {
                    using var copy = new MemoryStream();
                    if (stream.CanSeek) stream.Position = 0;
                    stream.CopyTo(copy);
                    output.Value = copy.ToArray();
                }
                output.Format = FormatOf(single, output.Value);
                if (single.Options.TryGetValue("link", out var link) && new Expression(link) is var target)
                {
                    if (!target.TryGet(scopes, out var address)) throw new UnknownNameException(target.Text);
                    output.Link = address?.ToString();
                }
                return;
            }
            if (sheet.RunsOf(output.Source) is { } runs && runs.All(r => IsWhole(SharedStringStore.TextOf(new S.InlineString(r.CloneNode(true))))))
            {
                output.Rich = new S.SharedStringItem();
                foreach (var run in runs)
                {
                    var filled = (S.Run)run.CloneNode(true);
                    var text = Tag.Render(WithoutMarks(SharedStringStore.TextOf(new S.InlineString(run.CloneNode(true)))), scopes, culture);
                    if (text.Length == 0) continue;
                    filled.Text = new S.Text(SharedStringStore.Encode(text)) { Space = SpaceProcessingModeValues.Preserve };
                    output.Rich.AppendChild(filled);
                }
                if (output.Rich.HasChildren) return;
                output.Rich = null;
            }
            var result = Tag.Render(field.Tags, scopes, culture);
            output.Value = result.Trim().Length == 0 ? null : result;
        }

        /// <summary>Whether tags begin and end within a text.</summary>
        private static bool IsWhole(string text) => Regex.Matches(text, @"\{\{").Count == Regex.Matches(text, @"\{\{.*?\}\}", RegexOptions.Singleline).Count;

        private static List<Tag> WithoutMarks(string text)
        {
            var tags = Tag.Parse(text);
            for (int i = 0; i < tags.Count; i++)
            {
                if (tags[i].End >= 0) i = tags[i].End;
                else if (tags[i].Kind is not (Tag.TagKind.Text or Tag.TagKind.Value)) tags[i] = Tag.Nothing;
            }
            return tags;
        }

        private readonly Dictionary<(Type, string), string> _formats = new();

        /// <summary>The number format a tag asks for, in the way of .NET or of Excel.</summary>
        private string? FormatOf(Tag tag, object? value)
        {
            if (tag.Options.TryGetValue("format", out var excel) && excel.Length > 0) return excel;
            if (tag.NetFormat is not { } net || value == null) return null;
            if (value is string) throw new FormatException($"'{value}' is a text, which the format '{net}' does not work with");
            if (_formats.TryGetValue((value.GetType(), net), out var known)) return known;
            return _formats[(value.GetType(), net)] = ExcelFormat.FromDotNet(value.GetType(), net, culture);
        }

        /// <summary>Many plain rows are written in one go. Null when the band is not as simple as that.</summary>
        private LargeBand? Large(Band band)
        {
            var lines = _rows.LinesOf(band);
            if (lines.Count < SheetContext.BlockThreshold || band.From != band.To || band.Children.Count > 0 || _columns.Bands.Count > 0 || band.Tag.Has("page")) return null;
            if (_cells.GetValueOrDefault(band.From) is not { Count: > 0 } cells) return null;
            if (sheet.FindRow(band.From) is { } look && (look.CustomHeight?.Value == true || look.CustomFormat?.Value == true || look.Hidden?.Value == true || look.OutlineLevel?.Value > 0
                || look.Height?.Value is { } height && Math.Abs(height - sheet.DefaultRowHeight) > 0.01)) return null;
            if (sheet.Xml.Descendants<S.MergeCell>().Any(m => CellArea.Parse(m.Reference!.Value!) is var a && a.Row1 <= band.To && a.Row2 >= band.From)) return null;
            Field? FieldAt(int column) => _fields.GetValueOrDefault((band.From, column));
            foreach (var (column, cell) in cells)
            {
                if (cell.CellFormula != null || sheet.RawValue(cell) is Calculation.ExcelError) return null;
                if (FieldAt(column)?.Single is not { } tag ? sheet.RunsOf(cell) != null : tag.Has("merge") || tag.Has("once") || tag.Has("link")) return null;
            }
            int first = cells[0].column, count = cells[^1].column - first + 1;
            var styles = new uint[count];
            var formats = new string?[count];
            for (int c = 0; c < count; c++) styles[c] = sheet.StyleAt(band.From, first + c);
            var rows = new List<object?[]>(lines.Count);
            foreach (var (_, copy) in lines)
            {
                var values = new object?[count];
                foreach (var (column, cell) in cells)
                {
                    int i = column - first;
                    if (FieldAt(column) is not { } field) { values[i] = sheet.RawValue(cell); continue; }
                    var output = new Output(0, column, copy, null, cell, field);
                    Try(field.Place, () => { Evaluate(output, field, ScopesOf(copy, null)); return ""; });
                    if (output.Value is byte[] || output.Format != null && formats[i] != null && formats[i] != output.Format) return null;
                    formats[i] ??= output.Format;
                    values[i] = output.Value;
                }
                rows.Add(values);
            }
            for (int c = 0; c < count; c++) if (formats[c] is { } format) styles[c] = sheet.Book.Styles.Derive(styles[c], new StyleChange { Format = format });
            return new LargeBand(band, first, rows, styles);
        }

        /// <summary>Cells with the same value below each other become one, or only the first one shows it.</summary>
        private void MergeEqual()
        {
            var merges = sheet.Xml.Descendants<S.MergeCell>().Select(m => CellArea.Parse(m.Reference!.Value!)).ToList();
            foreach (var column in _output.SelectMany(o => o.cells).Where(c => c.Field?.Single is { } t && (t.Has("merge") || t.Has("once")) && c.RowCopy != null).GroupBy(c => (c.Field, c.Column)))
            {
                bool merge = column.Key.Field!.Single!.Has("merge");
                var place = CellArea.Parse(column.Key.Field.Place);
                var own = merges.Where(m => m.Contains(place)).DefaultIfEmpty(place).First();
                int height = own.Row2 - own.Row1 + 1, width = own.Column2 - own.Column1 + 1;
                Output? start = null, last = null;
                void Finish()
                {
                    if (merge && start != last) _merged.Add(new CellArea(start!.Row, start.Column, last!.Row + height - 1, start.Column + width - 1));
                }
                foreach (var cell in column)
                {
                    if (start != null && cell.Value != null && Equals(cell.Value, start.Value) && cell.RowCopy!.Parent == start.RowCopy!.Parent && (!merge || cell.Row == last!.Row + height))
                    {
                        last = cell;
                        continue;
                    }
                    if (start != null) Finish();
                    start = last = cell;
                }
                if (start != null) Finish();
                // Only the first of a run keeps its value.
                start = null;
                foreach (var cell in column)
                {
                    bool repeats = start != null && cell.Value != null && Equals(cell.Value, start.Value) && cell.RowCopy!.Parent == start.RowCopy!.Parent && (!merge || _merged.Any(m => m.Row1 == start.Row && m.Column1 == start.Column && m.Row2 >= cell.Row));
                    if (repeats) { cell.Value = null; cell.Format = null; } else start = cell;
                }
            }
        }

        #endregion

        #region formulas

        /// <summary>Functions that take any number of ranges, so that scattered copies can be listed.</summary>
        private static readonly HashSet<string> TakesMany = new(StringComparer.OrdinalIgnoreCase)
        {
            "SUM", "COUNT", "COUNTA", "AVERAGE", "AVERAGEA", "MIN", "MINA", "MAX", "MAXA", "PRODUCT", "SUMSQ", "MEDIAN", "STDEV", "STDEVP", "STDEV.S", "STDEV.P",
            "VAR", "VARP", "VAR.S", "VAR.P", "GEOMEAN", "HARMEAN", "AND", "OR", "XOR", "CONCAT", "GCD", "LCM",
        };

        /// <summary>The name of the innermost function around a position.</summary>
        private static string FunctionAt(string formula, int position)
        {
            var open = new Stack<int>();
            for (int i = 0; i < position; i++)
            {
                if (formula[i] is '"' or '\'')
                {
                    int end = formula.IndexOf(formula[i], i + 1);
                    if (end < 0 || end >= position) break;
                    i = end;
                }
                else if (formula[i] == '(') open.Push(i);
                else if (formula[i] == ')' && open.Count > 0) open.Pop();
            }
            if (open.Count == 0) return "";
            int stop = open.Peek(), start = stop;
            while (start > 0 && (char.IsLetterOrDigit(formula[start - 1]) || formula[start - 1] is '.' or '_')) start--;
            return Regex.Replace(formula[start..stop], @"^_xlfn\.(_xlws\.)?", "");
        }

        /// <summary>Make a formula refer to the copies of the cells it was written for.</summary>
        /// <param name="host">The sheet of the formula.</param>
        /// <param name="isDrawing">Whether the formula belongs to a chart or shape on the copy.</param>
        /// <param name="isTemplate">Whether the formula still has the positions of the template, not those after making room.</param>
        /// <param name="listsAreas">Whether scattered cells may be listed; otherwise the range around them is taken.</param>
        private string Map(string formula, string? host, Copy? row, Copy? column, bool isTemplate, bool listsAreas = true, bool isName = false, bool isDrawing = false)
        {
            bool isGone = false;
            var result = FormulaRewriter.RewriteText(formula, (target, r, position) =>
            {
                if (!string.Equals(target ?? host, sheet.Name, StringComparison.OrdinalIgnoreCase)) return null;
                var a = r.Area;
                bool hasRows = r.Kind != FormulaRef.Notation.Columns, hasColumns = r.Kind != FormulaRef.Notation.Rows;
                if (!isTemplate)
                {
                    if (hasRows) a = a with { Row1 = _rows.Original(a.Row1), Row2 = _rows.Original(a.Row2) };
                    if (hasColumns) a = a with { Column1 = _columns.Original(a.Column1), Column2 = _columns.Original(a.Column2) };
                    if (!(hasRows && _rows.Touches(a.Row1, a.Row2)) && !(hasColumns && _columns.Touches(a.Column1, a.Column2))) return null;
                }
                var rows = hasRows ? _rows.Resolve(a.Row1, a.Row2, r.AbsRow1, r.AbsRow2, row, isDrawing) : [(a.Row1, a.Row2)];
                var columns = hasColumns ? _columns.Resolve(a.Column1, a.Column2, r.AbsCol1, r.AbsCol2, column, isDrawing) : [(a.Column1, a.Column2)];
                if (rows.Count == 0 || columns.Count == 0)
                {
                    isGone = true;
                    return "#REF!";
                }
                var areas = (from y in rows from x in columns select new CellArea(y.Item1, x.Item1, y.Item2, x.Item2)).ToList();
                bool isRunning = hasRows && r.AbsRow1 != r.AbsRow2 && !isDrawing && row != null && _rows.Touches(a.Row1, a.Row2);
                var function = areas.Count == 1 && !isRunning ? "" : FunctionAt(formula, position);
                bool isSubtotal = function.ToUpperInvariant() is "SUBTOTAL" or "AGGREGATE", takesMany = isSubtotal || TakesMany.Contains(function);
                if (isRunning && takesMany && RowBetween(a, isSubtotal) is { } between)
                {
                    throw new NotSupportedException($"the running range in '{formula}' would also count row {between} of the template; use SUBTOTAL(9,...) both here and there");
                }
                if (areas.Count > 250 && isSubtotal && RowBetween(a, isSubtotal: true) == null) takesMany = false;
                if (areas.Count > 1 && !(isName || listsAreas && (takesMany || function == "")))
                {
                    areas = [new CellArea(areas.Min(x => x.Row1), areas.Min(x => x.Column1), areas.Max(x => x.Row2), areas.Max(x => x.Column2))];
                }
                if (areas.Count > 250) throw new NotSupportedException($"the formula '{formula}' would need more than 250 separate ranges; use SUBTOTAL(9,...) both here and for the subtotals, or let the template calculate it, as in {{{{sum(Items.Amount)}}}}");
                var text = string.Join(",", areas.Select(x => (target != null ? FormulaRewriter.QuoteSheet(target) + "!" : "")
                    + (r with { Area = x, Kind = r.Kind == FormulaRef.Notation.Cell && !x.IsSingleCell ? FormulaRef.Notation.Range : r.Kind })));
                return areas.Count > 1 && function == "" && !isName ? $"({text})" : text;
            });
            if (!isGone) return result;
            // Without any rows there is nothing to add up or to count.
            result = Regex.Replace(result, @"\b(SUM|COUNT|COUNTA|MIN|MAX|PRODUCT|SUBTOTAL)\((\d+,)?#REF!\)", "0", RegexOptions.IgnoreCase);
            return Regex.Replace(result, @"\bAVERAGE\(#REF!\)", "(0/0)", RegexOptions.IgnoreCase);
        }

        /// <summary>A row that is repeated along with those of an area and has numbers in the same columns, or null.</summary>
        /// <param name="isSubtotal">Whether other subtotals are passed over.</param>
        private int? RowBetween(CellArea area, bool isSubtotal)
        {
            if (_rows.BandAt(area.Row1)?.Upwards().Last() is not { } band) return null;
            for (int row = band.From; row <= band.To; row++)
            {
                if (row >= area.Row1 && row <= area.Row2) continue;
                foreach (var (column, cell) in _cells.GetValueOrDefault(row) ?? [])
                {
                    if (column < area.Column1 || column > area.Column2) continue;
                    if (cell.CellFormula is { } formula ? !(isSubtotal && Regex.IsMatch(formula.Text, @"^\s*(SUBTOTAL|AGGREGATE)\(", RegexOptions.IgnoreCase))
                        : _fields.TryGetValue((row, column), out var field) ? field.Single != null : sheet.RawValue(cell) is not (null or string)) return row;
                }
            }
            return null;
        }

        /// <summary>Find formulas elsewhere that cannot follow, before anything changes.</summary>
        private void CheckFormulas()
        {
            int most = new[] { _rows, _columns }.Aggregate(1, (n, axis) => n * axis.MostCopies);
            if (most <= 250) return;
            foreach (var (row, cells) in _cells)
            {
                if (_rows.BandAt(row) != null) continue;
                foreach (var (column, cell) in cells)
                {
                    if (_columns.BandAt(column) == null && cell.CellFormula is { Text.Length: > 0 } formula) Try(new CellArea(row, column, row, column).ToString(), () => Map(formula.Text, sheet.Name, null, null, isTemplate: true));
                }
            }
            sheet.Book.RewriteFormulas((host, formula) =>
            {
                if (host != sheet.Name && MayRefer(host, formula)) Try(host == null ? "" : $"{host}!", () => Map(formula, host, null, null, isTemplate: true, isName: host == null));
                return formula;
            });
        }

        #endregion
    }
}
