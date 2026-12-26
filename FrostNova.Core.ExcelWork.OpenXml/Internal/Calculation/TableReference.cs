using System.Text.RegularExpressions;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    /// <summary>Resolves structured references such as Items[Value] or Items[[#This Row],[Value]].</summary>
    internal static class TableReference
    {
        private static IEnumerable<(SheetContext sheet, S.Table table)> Tables(WorkbookContext book)
            => book.Sheets.SelectMany(s => s.Part.TableDefinitionParts.Select(p => (s, p.Table!)));

        public static object? TryResolve(WorkbookContext book, string name, Scope scope)
            => Tables(book).Any(t => string.Equals(t.table.DisplayName?.Value, name, StringComparison.OrdinalIgnoreCase)) ? Resolve(book, new TableNode(name, ""), scope) : null;

        public static object Resolve(WorkbookContext book, TableNode node, Scope scope)
        {
            var (sheet, table) = Tables(book).FirstOrDefault(t => node.Table != null
                ? string.Equals(t.table.DisplayName?.Value, node.Table, StringComparison.OrdinalIgnoreCase)
                : t.sheet == scope.Sheet && CellArea.Parse(t.table.Reference!.Value!).Contains(new CellArea(scope.Row, scope.Column, scope.Row, scope.Column)));
            if (table == null) throw new UnsupportedFormulaException($"Table '{node.Table}' was not found.");

            var area = CellArea.Parse(table.Reference!.Value!);
            int header = (int)(table.HeaderRowCount?.Value ?? 1), totals = (int)(table.TotalsRowCount?.Value ?? 0);
            var data = area with { Row1 = area.Row1 + header, Row2 = area.Row2 - totals };
            var columns = table.TableColumns!.Elements<S.TableColumn>().Select(c => SharedStringStore.Decode(c.Name!.Value!)).ToList();

            // Either one bare item, or a list of bracketed ones; two columns joined by ":" form a span.
            var specifier = node.Specifier.Trim();
            var items = specifier.StartsWith('[') ? Regex.Matches(specifier, @"\[((?:[^\[\]']|'.)*)\]").Select(m => m.Groups[1].Value).ToList()
                : specifier == "" ? [] : [specifier];

            CellArea? rows = null;
            var picked = new List<int>();
            foreach (var item in items)
            {
                string kind = item.ToUpperInvariant();
                // Outside the data rows there is no "this row".
                if (kind == "#THIS ROW" && !(scope.Sheet == sheet && scope.Row >= data.Row1 && scope.Row <= data.Row2)) return ExcelError.Value;
                if (kind == "#HEADERS" && header == 0 || kind == "#TOTALS" && totals == 0) return ExcelError.Ref;
                CellArea? part = kind switch
                {
                    "#ALL" => area,
                    "#DATA" => data,
                    "#HEADERS" => area with { Row2 = area.Row1 },
                    "#TOTALS" => area with { Row1 = area.Row2 },
                    "#THIS ROW" => area with { Row1 = scope.Row, Row2 = scope.Row },
                    _ => null,
                };
                if (part is { } p)
                {
                    rows = rows is { } r ? r with { Row1 = Math.Min(r.Row1, p.Row1), Row2 = Math.Max(r.Row2, p.Row2) } : p;
                    continue;
                }
                int index = columns.FindIndex(c => string.Equals(c, Regex.Replace(item, "'(.)", "$1"), StringComparison.OrdinalIgnoreCase));
                if (index < 0) throw new UnsupportedFormulaException($"Table item '{item}' was not found.");
                picked.Add(index);
            }
            var result = rows ?? data;
            if (picked.Count > 0) result = result with { Column1 = area.Column1 + picked.Min(), Column2 = area.Column1 + picked.Max() };
            return new CellRange(sheet, result);
        }
    }
}
