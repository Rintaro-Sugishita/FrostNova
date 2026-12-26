using DocumentFormat.OpenXml;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Templates
{
    internal sealed partial class TemplateFiller
    {
        /// <summary>Something of the sheet that belongs to cells, as it was in the template.</summary>
        private sealed record Tied(OpenXmlElement Element, List<CellArea> Areas, List<(OpenXmlElement element, string formula)> Formulas);

        private void Write()
        {
            sheet.Book.Touch();
            var looks = _output.Select(o => o.template).Distinct().ToDictionary(r => r, r => (S.Row?)sheet.FindRow(r)?.CloneNode(false));
            // The cells of the template are copied from; the sheet's own ones change.
            var sources = _output.SelectMany(o => o.cells).Select(c => c.Source).Distinct().ToDictionary(c => c, c => (S.Cell)c.CloneNode(true));
            var tied = FindTied();
            var tables = sheet.Part.TableDefinitionParts.Select(p => (part: p, area: CellArea.Parse(p.Table!.Reference!.Value!))).ToList();
            var breaks = Breaks<S.RowBreaks>().Select(b => (item: b, isRow: true)).Concat(Breaks<S.ColumnBreaks>().Select(b => (item: b, isRow: false))).Select(b => (b.item, b.isRow, line: (int)b.item.Id!.Value)).ToList();
            var definitions = _columns.Bands.SelectMany(b => Enumerable.Range(b.From, TemplateAxis.Size(b))).ToDictionary(c => c, c => (S.Column?)sheet.FindColumn(c)?.CloneNode(true));

            // The charts on the copies are done already, except for the originals, which go.
            var originals = _drawings.SelectMany(d => ModernChart.References(d.original)).Select(r => sheet.Part.DrawingsPart!.GetPartById(ModernChart.RelationOf(r)!)).ToHashSet();
            var charts = ChartPoints.PartsOf(sheet.Book).Where(p => !originals.Contains(p)).Select(p => p.RootElement!).ToList();
            foreach (var chart in charts) MovePoints(chart, null, null, isDrawing: true, isTree: true);

            foreach (var band in Enumerable.Reverse(_rows.Bands)) MakeRoom(band, _rows, isRow: true);
            foreach (var band in Enumerable.Reverse(_columns.Bands)) MakeRoom(band, _columns, isRow: false);

            foreach (var chart in charts) MovePoints(chart, null, null, isDrawing: false, isTree: false);
            sheet.Book.RewriteFormulas((host, formula) => MayRefer(host, formula) ? Rewritten(host, formula) : formula);
            foreach (var (series, copies) in _series) Replace(series, copies);
            foreach (var item in tied) Spread(item);
            foreach (var (part, area) in tables) Spread(part.Table!, area);
            foreach (var column in definitions) foreach (var (line, _) in _columns.CopiesOf(column.Key)) Define(line, column.Value);

            foreach (var large in _large)
            {
                int row = _rows.Place(large.Band.From);
                sheet.RemoveRow(row);
                sheet.WriteRows(row, large.Column, large.Styles.Length, large.Rows, large.Styles);
            }
            foreach (var (row, template, cells) in _output) Write(row, template, cells, looks[template], sources);
            foreach (var area in _merged)
            {
                foreach (var merge in sheet.Xml.Descendants<S.MergeCell>().Where(m => CellArea.Parse(m.Reference!.Value!).Intersects(area)).ToList()) merge.Remove();
                AddMerge(area);
            }
            CountMerges();

            foreach (var (item, isRow, line) in breaks)
            {
                var axis = isRow ? _rows : _columns;
                if (axis.BandAt(line) == null) continue;
                item.Remove();
                foreach (var (copy, _) in axis.CopiesOf(line)) AddBreak(isRow, copy + 1);
            }
            BreakPages(_rows, isRow: true);
            BreakPages(_columns, isRow: false);
            foreach (OpenXmlCompositeElement? list in new OpenXmlCompositeElement?[] { sheet.Xml.GetFirstChild<S.RowBreaks>(), sheet.Xml.GetFirstChild<S.ColumnBreaks>() }) if (list != null) PageSetup.Count(list);

            sheet.Anchors.Settle();
            WriteDrawings();
            foreach (var cell in _output.SelectMany(o => o.cells)) if (cell.Value is byte[] picture) AddPicture(cell, picture);

            foreach (var (spot, branches) in _branches) ChartPoints.Attach(sheet.Book, spot, branches);

            // Rows and columns nobody needs go last, as everything else counts with them.
            foreach (var band in Enumerable.Reverse(_rows.Bands)) TakeAway(band, _rows, isRow: true);
            foreach (var band in Enumerable.Reverse(_columns.Bands)) TakeAway(band, _columns, isRow: false);
            sheet.Anchors.Settle();
            sheet.Book.FormulasChanged = true;
        }

        private void MakeRoom(Band band, TemplateAxis axis, bool isRow)
        {
            int extra = axis.LinesOf(band).Count - TemplateAxis.Size(band);
            if (extra > 0) SheetShifter.Run(sheet, isRow ? ShiftOperation.Rows(band.To + 1, extra, insert: true) : ShiftOperation.Columns(band.To + 1, extra, insert: true), withTrees: false);
        }

        private void TakeAway(Band band, TemplateAxis axis, bool isRow)
        {
            int count = axis.LinesOf(band).Count, surplus = TemplateAxis.Size(band) - count, at = axis.Place(band.From) + count;
            if (surplus > 0) SheetShifter.Run(sheet, isRow ? ShiftOperation.Rows(at, surplus, insert: false) : ShiftOperation.Columns(at, surplus, insert: false));
        }

        private string Rewritten(string? host, string formula)
        {
            try
            {
                return Map(formula, host, null, null, isTemplate: false, isName: host == null);
            }
            catch (NotSupportedException)
            {
                // What is left are formulas on the copies themselves, which are written anew, and charts beside them.
                return Map(formula, host, null, null, isTemplate: false, listsAreas: false);
            }
        }

        private bool MayRefer(string? host, string formula)
            => string.Equals(host, sheet.Name, StringComparison.OrdinalIgnoreCase) || formula.Contains(sheet.Name.Replace("'", "''"), StringComparison.OrdinalIgnoreCase);

        #region cells

        private void Write(int row, int template, List<Output> cells, S.Row? look, Dictionary<S.Cell, S.Cell> sources)
        {
            if (_rows.BandAt(template) != null || _columns.Bands.Count > 0) sheet.ReplaceRow(row, look, cells.Select(c => (c.Column, Copied(c, sources[c.Source]))));
            foreach (var cell in cells)
            {
                if (cell.Field == null) continue;
                if (cell.Rich != null)
                {
                    sheet.SetValue(row, cell.Column, "x");
                    sheet.FindCell(row, cell.Column)!.CellValue = new S.CellValue(sheet.Book.Strings.Add(cell.Rich).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    continue;
                }
                sheet.SetValue(row, cell.Column, cell.Value is byte[] ? null : cell.Value);
                if (cell.Format != null && sheet.FindCell(row, cell.Column) is { } formatted) formatted.StyleIndex = StyleWith(cell.Source, sources, cell.Format);
                if (!string.IsNullOrEmpty(cell.Link)) At(row, cell.Column).SetHyperlink(cell.Link, applyFormat: false);
            }
        }

        private readonly Dictionary<(uint, string), uint> _styles = new();

        private uint StyleWith(S.Cell source, Dictionary<S.Cell, S.Cell> sources, string format)
        {
            uint style = sheet.StyleOf(sources[source]);
            return _styles.TryGetValue((style, format), out uint known) ? known : _styles[(style, format)] = sheet.Book.Styles.Derive(style, new StyleChange { Format = format });
        }

        private S.Cell Copied(Output output, S.Cell source)
        {
            var cell = (S.Cell)source.CloneNode(true);
            if (output.Field != null || ScopesOf(output.RowCopy, output.ColumnCopy).IsBlank && cell.CellFormula != null)
            {
                // The value comes later; a row that only fills up the space calculates nothing.
                cell.RemoveAllChildren();
                (cell.DataType, cell.CellMetaIndex, cell.ValueMetaIndex) = (null, null, null);
                return cell;
            }
            if (cell.CellFormula is not { } formula) return cell;
            (cell.CellValue, cell.DataType) = (null, null);
            if (output.Formula != null) formula.Text = output.Formula;
            if (SpillStore.IsDynamic(cell)) formula.Reference = new CellArea(output.Row, output.Column, output.Row, output.Column).ToString();
            else if (CellArea.TryParse(formula.Reference?.Value, out var area))
            {
                formula.Reference = new CellArea(output.Row, output.Column, output.Row + area.Row2 - area.Row1, output.Column + area.Column2 - area.Column1).ToString();
            }
            return cell;
        }

        private Range At(int row, int column) => new(sheet, row, column, row, column);

        /// <summary>Lay a picture into its cell as large as it fits, keeping its proportions.</summary>
        private void AddPicture(Output cell, byte[] content)
        {
            var area = sheet.Xml.Descendants<S.MergeCell>().Select(m => CellArea.Parse(m.Reference!.Value!)).Where(m => m.Row1 == cell.Row && m.Column1 == cell.Column).DefaultIfEmpty(new CellArea(cell.Row, cell.Column, cell.Row, cell.Column)).First();
            int width = 0, height = 0;
            for (int c = area.Column1; c <= area.Column2; c++) width += sheet.ColumnPixels(c);
            for (int r = area.Row1; r <= area.Row2; r++) height += sheet.RowPixels(r);
            const int gap = 1;
            if (width <= 2 * gap || height <= 2 * gap) return;
            using var stream = new MemoryStream(content);
            var picture = new Sheet(sheet).AddImage(stream);
            var (w, h) = picture.GetSize();
            double scale = Math.Min((width - 2.0 * gap) / w, (height - 2.0 * gap) / h);
            int x = Math.Max(gap, (int)((width - w * scale) / 2)), y = Math.Max(gap, (int)((height - h * scale) / 2));
            picture.AnchorTo(new Range(sheet, area.Row1, area.Column1, area.Row2, area.Column2), DrawingPlacement.MoveOnly, new DrawingMargin(x, y));
        }

        private void Define(int column, S.Column? definition)
        {
            if (definition == null) return;
            var own = sheet.GetOrCreateColumn(column);
            var copy = (S.Column)definition.CloneNode(true);
            (copy.Min, copy.Max) = ((uint)column, (uint)column);
            own.InsertAfterSelf(copy);
            own.Remove();
        }

        #endregion

        #region what belongs to cells

        private IEnumerable<S.Break> Breaks<T>() where T : OpenXmlElement => sheet.Xml.GetFirstChild<T>()?.Elements<S.Break>().Where(b => b.Id?.Value > 0) ?? [];

        private void AddBreak(bool isRow, int position)
        {
            var setup = new Sheet(sheet).PageSetup;
            if (isRow) setup.AddRowBreak(position); else setup.AddColumnBreak(position);
        }

        /// <summary>Copies marked with "page" each begin a new page.</summary>
        private void BreakPages(TemplateAxis axis, bool isRow)
        {
            void Visit(List<Band> bands)
            {
                foreach (var band in bands)
                {
                    if (band.Tag.Has("page")) foreach (var copy in axis.InstancesOf(band)) if (copy.Index > 0 && copy.First <= copy.Last) AddBreak(isRow, copy.First);
                    Visit(band.Children);
                }
            }
            Visit(axis.Bands);
        }

        private bool Touches(CellArea a)
            => !(a.Row1 == 1 && a.Row2 == ExcelOperator.MAX_ROW_COUNT) && _rows.Touches(a.Row1, a.Row2) || !(a.Column1 == 1 && a.Column2 == ExcelOperator.MAX_COLUMN) && _columns.Touches(a.Column1, a.Column2);

        /// <summary>Merged cells, links, rules, sparklines and the like that lie on repeated rows or columns.</summary>
        private List<Tied> FindTied()
        {
            var result = new List<Tied>();
            foreach (var child in sheet.Xml.ChildElements)
            {
                if (child is S.SheetData or S.SheetViews or S.SheetDimension or S.Columns) continue;
                foreach (var element in child.Descendants().Prepend(child))
                {
                    var text = element.GetAttributes().FirstOrDefault(a => a.LocalName is "ref" or "sqref" && a.NamespaceUri == "").Value
                        ?? element.ChildElements.FirstOrDefault(e => e.LocalName == "sqref")?.InnerText;
                    if (text == null) continue;
                    var areas = new List<CellArea>();
                    foreach (var item in text.Split(' ', StringSplitOptions.RemoveEmptyEntries)) if (CellArea.TryParse(item, out var area)) areas.Add(area);
                    if (!areas.Any(Touches)) continue;
                    var formulas = element.Descendants().Where(e => e.LocalName is "formula" or "formula1" or "formula2" or "f" && e.InnerText.Length > 0).Select(e => (e, e.InnerText)).ToList();
                    result.Add(new Tied(element, areas, formulas));
                }
            }
            return result;
        }

        private List<(int from, int to, Copy? copy)> RowsOf(CellArea a) => a.Row1 == 1 && a.Row2 == ExcelOperator.MAX_ROW_COUNT ? [(a.Row1, a.Row2, null)] : _rows.Spread(a.Row1, a.Row2);
        private List<(int from, int to, Copy? copy)> ColumnsOf(CellArea a) => a.Column1 == 1 && a.Column2 == ExcelOperator.MAX_COLUMN ? [(a.Column1, a.Column2, null)] : _columns.Spread(a.Column1, a.Column2);

        private static List<(int from, int to)> Joined(List<(int from, int to, Copy? copy)> spans)
        {
            var result = new List<(int from, int to)>();
            foreach (var (from, to, _) in spans)
            {
                if (result.Count > 0 && result[^1].to + 1 == from) result[^1] = (result[^1].from, to); else result.Add((from, to));
            }
            return result;
        }

        private void Spread(Tied item)
        {
            var element = item.Element;
            // Each of these stands for one place, so every copy has its own.
            if (element is S.MergeCell or S.Hyperlink || element.LocalName == "sparkline")
            {
                var last = element;
                foreach (var (from, to, row) in RowsOf(item.Areas[0]))
                {
                    foreach (var (left, right, column) in ColumnsOf(item.Areas[0]))
                    {
                        var copy = element.CloneNode(true);
                        SetArea(copy, new CellArea(from, left, to, right).ToString());
                        foreach (var (formula, i) in copy.Descendants().Where(e => e.LocalName == "f" && e.InnerText.Length > 0).Select((f, i) => (f, i)))
                        {
                            SetText(formula, Map(item.Formulas[i].formula, sheet.Name, row, column, isTemplate: true, listsAreas: false));
                        }
                        last.InsertAfterSelf(copy);
                        last = copy;
                    }
                }
                Remove(element);
                return;
            }

            if (element is S.AutoFilter or S.SortState or S.SortCondition)
            {
                SetArea(element, Grown(item.Areas[0]).ToString());
                return;
            }

            var areas = new List<CellArea>();
            Copy? firstRow = null, firstColumn = null;
            foreach (var area in item.Areas)
            {
                var (rows, columns) = (RowsOf(area), ColumnsOf(area));
                if (areas.Count == 0 && rows.Count > 0 && columns.Count > 0)
                {
                    // The formulas of a rule are written for its first cell.
                    firstRow = CopyAt(_rows, area.Row1, rows[0].from);
                    firstColumn = CopyAt(_columns, area.Column1, columns[0].from);
                }
                areas.AddRange(Joined(rows).SelectMany(r => Joined(columns).Select(c => new CellArea(r.from, c.from, r.to, c.to))));
            }
            if (areas.Count == 0) { Remove(element); return; }
            SetArea(element, string.Join(' ', areas));
            foreach (var (formula, text) in item.Formulas) SetText(formula, Map(text, sheet.Name, firstRow, firstColumn, isTemplate: true, listsAreas: false));
        }

        private static Copy? CopyAt(TemplateAxis axis, int template, int line) => axis.CopiesOf(template).Find(c => c.line == line).copy;

        /// <summary>An area from the first copy of its beginning to the last one of its end.</summary>
        private CellArea Grown(CellArea a)
        {
            var (rows, columns) = (RowsOf(a), ColumnsOf(a));
            if (rows.Count == 0) rows = [(_rows.Place(a.Row1), _rows.Place(a.Row1), null)];
            if (columns.Count == 0) columns = [(_columns.Place(a.Column1), _columns.Place(a.Column1), null)];
            return new CellArea(rows[0].from, columns[0].from, rows[^1].to, columns[^1].to);
        }

        private void Spread(S.Table table, CellArea area)
        {
            if (!Touches(area)) return;
            var grown = Grown(area);
            table.Reference = grown.ToString();
            int totals = (int)(table.TotalsRowCount?.Value ?? 0);
            foreach (var element in table.Descendants().Where(e => e is S.AutoFilter or S.SortState or S.SortCondition))
            {
                if (element.GetAttributes().FirstOrDefault(a => a.LocalName == "ref").Value is { } text && CellArea.TryParse(text, out var own)) SetArea(element, (own with { Row1 = element is S.AutoFilter ? grown.Row1 : own.Row1, Row2 = grown.Row2 - totals }).ToString());
            }
        }

        private static void SetArea(OpenXmlElement element, string text)
        {
            if (element.GetAttributes().FirstOrDefault(a => a.LocalName is "ref" or "sqref" && a.NamespaceUri == "") is { Value: not null } attribute) element.SetAttribute(new OpenXmlAttribute(attribute.LocalName, "", text));
            else SetText(element.ChildElements.First(e => e.LocalName == "sqref"), text);
        }

        private static void SetText(OpenXmlElement element, string text)
        {
            if (element is OpenXmlLeafTextElement leaf) leaf.Text = text; else element.InnerXml = System.Security.SecurityElement.Escape(text);
        }

        /// <summary>Remove an element, and a list that has become empty.</summary>
        private static void Remove(OpenXmlElement element)
        {
            var parent = element.Parent;
            element.Remove();
            if (parent is null or S.Worksheet) return;
            if (!parent.HasChildren || parent.LocalName is "sparklineGroup" && !parent.Descendants().Any(e => e.LocalName == "sparkline") || parent is S.Extension) Remove(parent);
            else if (parent.GetAttributes().Any(a => a.LocalName == "count")) parent.SetAttribute(new OpenXmlAttribute("count", "", parent.ChildElements.Count.ToString()));
        }

        private void AddMerge(CellArea area)
            => (sheet.Xml.GetFirstChild<S.MergeCells>() ?? sheet.AddElement(new S.MergeCells())).AppendChild(new S.MergeCell { Reference = area.ToString() });

        private void CountMerges()
        {
            if (sheet.Xml.GetFirstChild<S.MergeCells>() is not { } list) return;
            if (list.HasChildren) list.Count = (uint)list.ChildElements.Count; else list.Remove();
        }

        #endregion
    }
}
