using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Inserts and deletes rows, columns and cells, and carries along everything in the workbook that is
    /// tied to a position: formulas, names, merges, rules, tables, comments, charts and drawings.
    /// </summary>
    internal static class SheetShifter
    {
        public static void Run(SheetContext sheet, ShiftOperation op, bool withTrees = true)
        {
            if (op.Count <= 0) return;
            if (op.At < 1) throw new ArgumentOutOfRangeException(nameof(op), op.At, "Position is outside the sheet.");
            if (op is { IsRow: true, IsInsert: false } && KeepTableRow(sheet, op)) return;

            sheet.ExpandFor(op);
            // Every check comes first: a refused operation must leave the workbook as it was.
            Check(sheet, op);
            sheet.Book.Touch();
            sheet.Anchors.Settle();
            sheet.Anchors.Remember();

            var finishCharts = ChartPoints.Follow(sheet, op, withTrees);

            var name = sheet.Name;
            var written = name.Replace("'", "''");
            sheet.Book.RewriteFormulas((host, formula) => host != null && !string.Equals(host, name, StringComparison.OrdinalIgnoreCase) && !formula.Contains(written, StringComparison.OrdinalIgnoreCase) ? formula : FormulaRewriter.Rewrite(formula, (target, reference) =>
            {
                if (!string.Equals(target ?? host, name, StringComparison.OrdinalIgnoreCase)) return (target, reference);
                return op.Map(reference.Area) is { } area ? (target, reference with { Area = area }) : null;
            }));

            ShiftArrays(sheet, op);
            sheet.ShiftCells(op);
            ShiftAreas(sheet, op);
            if (!op.IsRow && op.IsFullBand) ShiftColumnDefinitions(sheet, op);
            if (op.IsFullBand) ShiftBreaks(sheet, op);
            ShiftTables(sheet, op);
            ShiftPivots(sheet, op);
            // Columns with slicers may be gone.
            SlicerStore.Clean(sheet.Book);
            TimelineStore.Clean(sheet.Book);
            ShiftComments(sheet, op);
            ShiftAnchors(sheet.Xml, op);
            if (sheet.Part.DrawingsPart is { } drawings) ShiftAnchors(drawings.WorksheetDrawing!, op);
            finishCharts();
            sheet.Anchors.Settle();
        }

        /// <summary>
        /// A table needs at least one data row. When all of them are to be deleted, one is emptied and kept,
        /// as Excel does.
        /// </summary>
        private static bool KeepTableRow(SheetContext sheet, ShiftOperation op)
        {
            foreach (var table in sheet.Part.TableDefinitionParts.Select(p => p.Table!))
            {
                var area = CellArea.Parse(table.Reference!.Value!);
                int first = area.Row1 + (int)(table.HeaderRowCount?.Value ?? 1), last = area.Row2 - (int)(table.TotalsRowCount?.Value ?? 0);
                if (!op.InBand(area) || op.At > first || op.LastDeleted < last || op.At <= area.Row1) continue;

                Run(sheet, op with { At = first + 1, Count = op.LastDeleted - first });
                foreach (var (_, _, cell) in sheet.CellsIn(new CellArea(first, op.BandFrom, first, op.BandTo))) sheet.Clear(cell);
                Run(sheet, op with { Count = first - op.At });
                return true;
            }
            return false;
        }

        private static void Check(SheetContext sheet, ShiftOperation op)
        {
            void Refuse(string what, CellArea area)
                => throw new NotSupportedException($"The operation would break the {what} at {area} on sheet '{sheet.Name}'.");

            if (op.IsInsert && sheet.StoredCells(SheetContext.Everything) is var cells && cells.Count + sheet.Blocks.Count > 0)
            {
                int max = op.IsRow ? ExcelOperator.MAX_ROW_COUNT : ExcelOperator.MAX_COLUMN;
                if (cells.Any(c => op.InBand(new CellArea(c.row, c.column, c.row, c.column)) && (op.IsRow ? c.row : c.column) is var i && i >= op.At && i > max - op.Count)
                    || sheet.Blocks.Any(b => op.Along(b.Area).to >= op.At && op.Along(b.Area).to > max - op.Count))
                {
                    throw new InvalidOperationException("Inserting would push cells off the sheet.");
                }
            }

            foreach (var merge in sheet.Xml.Descendants<S.MergeCell>().Select(m => CellArea.Parse(m.Reference!.Value!)))
            {
                if (op.Tears(merge)) Refuse("merged cell", merge);
            }

            foreach (var (row, column, cell) in sheet.StoredCells(SheetContext.Everything))
            {
                if (cell.CellFormula?.FormulaType?.Value != S.CellFormulaValues.Array || cell.CellMetaIndex != null) continue;
                var area = CellArea.TryParse(cell.CellFormula.Reference?.Value, out var a) ? a : new CellArea(row, column, row, column);
                if (!area.IsSingleCell && (op.Tears(area) || op.CutsInto(area))) Refuse("array formula", area);
            }

            foreach (var table in sheet.Part.TableDefinitionParts.Select(p => p.Table!))
            {
                var area = CellArea.Parse(table.Reference!.Value!);
                if (op.Tears(area)) Refuse("table", area);
                if (op.Map(area) is null) continue;
                if (!op.IsRow && op.CutsInto(area)) Refuse("table", area);
                if (op is { IsRow: true, IsInsert: false } && op.CutsInto(area)
                    && (op.At <= area.Row1 || (table.TotalsRowCount?.Value > 0 && op.LastDeleted >= area.Row2))) Refuse("table", area);
            }

            foreach (var pivot in sheet.Part.PivotTableParts)
            {
                var area = CellArea.Parse(pivot.PivotTableDefinition!.Location!.Reference!.Value!);
                if (op.Tears(area) || op.CutsInto(area) || op.Map(area) is null) Refuse("pivot table", area);
            }

            if (!op.IsRow && sheet.Xml.GetFirstChild<S.AutoFilter>() is { HasChildren: true } filter
                && CellArea.Parse(filter.Reference!.Value!) is var filtered && op.CutsInto(filtered)) Refuse("filter", filtered);
        }

        private static void ShiftArrays(SheetContext sheet, ShiftOperation op)
        {
            foreach (var (row, column, cell) in sheet.StoredCells(SheetContext.Everything))
            {
                var formula = cell.CellFormula;
                if (formula?.Reference?.Value == null) continue;
                var area = CellArea.Parse(formula.Reference.Value);
                if (cell.CellMetaIndex != null && !area.IsSingleCell && (op.Tears(area) || op.CutsInto(area)))
                {
                    // Results spilled by a dynamic array are recomputed on load; left behind, they would block it.
                    sheet.Book.Spills.Withdraw(sheet, cell);
                    area = new CellArea(row, column, row, column);
                }
                if (op.Map(area) is { } mapped) formula.Reference = mapped.ToString();
            }
        }

        /// <summary>Merges, filters, hyperlinks, conditional formats, validations and other cell lists.</summary>
        private static void ShiftAreas(SheetContext sheet, ShiftOperation op)
        {
            foreach (var child in sheet.Xml.ChildElements.ToList())
            {
                if (child is S.SheetData or S.SheetViews or S.SheetDimension or S.Columns) continue;
                foreach (var element in child.Descendants().Prepend(child).ToList())
                {
                    if (element.Parent == null) continue; // removed together with its parent
                    foreach (var attribute in element.GetAttributes().Where(a => a.LocalName is "ref" or "sqref" && a.NamespaceUri == "").ToList())
                    {
                        var value = MapList(attribute.Value!, op, single: attribute.LocalName == "ref");
                        if (value == null) { RemoveWithEmptyParent(element); break; }
                        if (value != attribute.Value) element.SetAttribute(new OpenXmlAttribute(attribute.LocalName, "", value));
                    }
                    if (element.LocalName == "sqref" && element.InnerText.Length > 0)
                    {
                        // Extension rules and sparklines keep their cells in an element.
                        var value = MapList(element.InnerText, op, single: false);
                        if (value == null) RemoveWithEmptyParent(element.Parent!);
                        else if (element is OpenXmlLeafTextElement leaf) leaf.Text = value;
                        else element.InnerXml = value;
                    }
                }
            }

            // A merge reduced to one cell is invalid.
            foreach (var merge in sheet.Xml.Descendants<S.MergeCell>().Where(m => CellArea.Parse(m.Reference!.Value!).IsSingleCell).ToList()) RemoveWithEmptyParent(merge);
        }

        private static string? MapList(string value, ShiftOperation op, bool single)
        {
            var mapped = new List<CellArea>();
            foreach (var item in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!CellArea.TryParse(item, out var area)) return value;
                if (single) { if (op.Map(area) is { } m) mapped.Add(m); }
                else mapped.AddRange(op.MapSplit(area));
            }
            return mapped.Count == 0 ? null : string.Join(' ', mapped);
        }

        /// <summary>Remove an element, its container when that becomes empty, and keep the container's count right.</summary>
        private static void RemoveWithEmptyParent(OpenXmlElement element)
        {
            var parent = element.Parent;
            element.Remove();
            if (parent is null or S.Worksheet) return;
            if (!parent.HasChildren) { RemoveWithEmptyParent(parent); return; }
            if (parent.GetAttributes().Any(a => a.LocalName == "count")) parent.SetAttribute(new OpenXmlAttribute("count", "", parent.ChildElements.Count.ToString()));
        }

        private static void ShiftColumnDefinitions(SheetContext sheet, ShiftOperation op)
        {
            if (sheet.Xml.GetFirstChild<S.Columns>() is not { } columns) return;
            foreach (var column in columns.Elements<S.Column>().ToList())
            {
                int min = (int)column.Min!.Value, max = (int)column.Max!.Value;
                if (op.IsInsert && min < op.At && op.At <= max)
                {
                    // The inserted columns take the format of the column group they are inserted into.
                    column.Max = (uint)Math.Min(max + op.Count, ExcelOperator.MAX_COLUMN);
                    continue;
                }
                var mapped = min == 1 && max == ExcelOperator.MAX_COLUMN ? (min, max) : op.MapSpan(min, max);
                if (mapped is not { } m) { column.Remove(); continue; }
                column.Min = (uint)m.Item1;
                column.Max = (uint)m.Item2;
            }
            if (!columns.HasChildren) columns.Remove();
        }

        private static void ShiftBreaks(SheetContext sheet, ShiftOperation op)
        {
            OpenXmlCompositeElement? breaks = op.IsRow ? sheet.Xml.GetFirstChild<S.RowBreaks>() : sheet.Xml.GetFirstChild<S.ColumnBreaks>();
            if (breaks == null) return;
            foreach (var item in breaks.Elements<S.Break>().ToList())
            {
                if (op.MapIndex((int)(item.Id?.Value ?? 0)) is { } id) item.Id = (uint)id;
                else item.Remove();
            }
            PageSetup.Count(breaks);
        }

        private static void ShiftTables(SheetContext sheet, ShiftOperation op)
        {
            foreach (var part in sheet.Part.TableDefinitionParts.ToList())
            {
                var table = part.Table!;
                if (op.Map(CellArea.Parse(table.Reference!.Value!)) is not { } area)
                {
                    var id = sheet.Part.GetIdOfPart(part);
                    foreach (var reference in sheet.Xml.Descendants<S.TablePart>().Where(t => t.Id?.Value == id).ToList()) RemoveWithEmptyParent(reference);
                    sheet.Part.DeletePart(part);
                    continue;
                }
                table.Reference = area.ToString();
                foreach (var element in table.Descendants().ToList())
                {
                    foreach (var attribute in element.GetAttributes().Where(a => a.LocalName == "ref" && a.NamespaceUri == "").ToList())
                    {
                        if (MapList(attribute.Value!, op, single: true) is { } value) element.SetAttribute(new OpenXmlAttribute("ref", "", value));
                        else element.Remove();
                    }
                }
            }
        }

        private static void ShiftPivots(SheetContext sheet, ShiftOperation op)
        {
            foreach (var pivot in sheet.Part.PivotTableParts)
            {
                var location = pivot.PivotTableDefinition!.Location!;
                location.Reference = op.Map(CellArea.Parse(location.Reference!.Value!))!.Value.ToString();
            }
            foreach (var source in sheet.Book.PivotSources())
            {
                if (string.Equals(source.Sheet?.Value, sheet.Name, StringComparison.OrdinalIgnoreCase) && CellArea.TryParse(source.Reference?.Value, out var area)
                    && op.Map(area) is { } mapped) source.Reference = mapped.ToString();
            }
        }

        #region comments

        private static readonly XNamespace Vml = "urn:schemas-microsoft-com:vml";
        private static readonly XNamespace Excel = "urn:schemas-microsoft-com:office:excel";

        private static void ShiftComments(SheetContext sheet, ShiftOperation op)
        {
            if (sheet.Part.WorksheetCommentsPart?.Comments is { } comments)
            {
                foreach (var comment in comments.Descendants<S.Comment>().ToList())
                {
                    if (op.Map(CellArea.Parse(comment.Reference!.Value!)) is { } area) comment.Reference = area.ToString();
                    else comment.Remove();
                }
            }
            foreach (var threaded in sheet.Part.WorksheetThreadedCommentsParts.SelectMany(p => p.RootElement!.ChildElements).ToList())
            {
                var reference = threaded.GetAttributes().First(a => a.LocalName == "ref");
                if (op.Map(CellArea.Parse(reference.Value!)) is { } area) threaded.SetAttribute(new OpenXmlAttribute("ref", "", area.ToString()));
                else threaded.Remove();
            }

            // Comment boxes and form controls are drawn by a legacy part with its own coordinates.
            foreach (var part in sheet.Part.VmlDrawingParts)
            {
                XDocument document;
                using (var stream = part.GetStream(FileMode.Open, FileAccess.Read)) document = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
                foreach (var shape in document.Descendants(Vml + "shape").ToList()) ShiftVmlShape(shape, op);
                using (var stream = part.GetStream(FileMode.Create, FileAccess.Write)) document.Save(stream, SaveOptions.DisableFormatting);
            }
        }

        private static void ShiftVmlShape(XElement shape, ShiftOperation op)
        {
            if (shape.Element(Excel + "ClientData") is not { } data) return;
            var row = data.Element(Excel + "Row");
            var column = data.Element(Excel + "Column");
            if (row != null && column != null)
            {
                int r = (int)row + 1, c = (int)column + 1;
                if (op.Map(new CellArea(r, c, r, c)) is not { } cell) { shape.Remove(); return; }
                row.Value = (cell.Row1 - 1).ToString();
                column.Value = (cell.Column1 - 1).ToString();
            }
            // Left column, offset, top row, offset, right column, offset, bottom row, offset.
            var anchor = data.Element(Excel + "Anchor");
            var v = anchor?.Value.Split(',').Select(s => int.TryParse(s, out int n) ? n : -1).ToArray();
            if (v is not { Length: 8 } || v.Any(n => n < 0) || !op.InBand(new CellArea(v[2] + 1, v[0] + 1, v[6] + 1, v[4] + 1))) return;
            int from = op.IsRow ? 2 : 0;
            var m = op.MapAnchor(v[from] + 1, v[from + 1], v[from + 4] + 1, v[from + 5], resizes: false);
            (v[from], v[from + 1], v[from + 4], v[from + 5]) = (m.from - 1, (int)m.fromOffset, m.to - 1, (int)m.toOffset);
            anchor!.Value = string.Join(", ", v);
        }

        #endregion

        /// <summary>Move the from/to markers of drawings, honoring the "move and size with cells" setting.</summary>
        private static void ShiftAnchors(OpenXmlElement root, ShiftOperation op)
        {
            foreach (var from in root.Descendants().Where(e => e.LocalName == "from" && e.Parent != null).ToList())
            {
                static OpenXmlLeafTextElement? Field(OpenXmlElement? marker, string name)
                    => marker?.ChildElements.OfType<OpenXmlLeafTextElement>().FirstOrDefault(e => e.LocalName == name);

                var to = from.Parent!.ChildElements.FirstOrDefault(e => e.LocalName == "to");
                if (Field(from, "row") is not { } fromRow || Field(from, "col") is not { } fromColumn) continue;
                var behavior = from.Parent.GetAttributes().FirstOrDefault(a => a.LocalName == "editAs").Value ?? "twoCell";
                if (behavior == "absolute") continue;

                int row = int.Parse(fromRow.Text) + 1, column = int.Parse(fromColumn.Text) + 1;
                int lastRow = Field(to, "row") is { } tr ? int.Parse(tr.Text) + 1 : row, lastColumn = Field(to, "col") is { } tc ? int.Parse(tc.Text) + 1 : column;
                if (!op.InBand(new CellArea(row, column, lastRow, lastColumn))) continue;

                string axis = op.IsRow ? "row" : "col";
                var start = Field(from, axis)!;
                var startOffset = Field(from, axis + "Off");
                var end = Field(to, axis);
                var endOffset = Field(to, axis + "Off");
                static long Number(OpenXmlLeafTextElement? e) => e != null && long.TryParse(e.Text, out long n) ? n : 0;

                var m = op.MapAnchor(op.IsRow ? row : column, Number(startOffset), op.IsRow ? lastRow : lastColumn, Number(endOffset), to != null && behavior == "twoCell");
                start.Text = (m.from - 1).ToString();
                if (startOffset != null) startOffset.Text = m.fromOffset.ToString();
                if (end != null) end.Text = (m.to - 1).ToString();
                if (endOffset != null) endOffset.Text = m.toOffset.ToString();
            }
        }
    }
}
