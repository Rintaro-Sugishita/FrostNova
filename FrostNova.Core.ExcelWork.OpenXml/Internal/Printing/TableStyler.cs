using System.Drawing;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>
    /// The look tables and pivot tables take from their style. It is not part of the format of the cells; only its name is in
    /// the file. The built-in styles come from TableStyles.xml, which was written by Excel.
    /// </summary>
    internal sealed class TableStyler
    {
        private static readonly Lazy<(Dictionary<string, S.TableStyle> styles, List<S.DifferentialFormat> formats)> BuiltIn = new(() =>
        {
            using var stream = typeof(TableStyler).Assembly.GetManifestResourceStream("FrostNova.TableStyles.xml")!;
            using var reader = new StreamReader(stream);
            var sheet = new S.Stylesheet(reader.ReadToEnd());
            return (sheet.TableStyles!.Elements<S.TableStyle>().ToDictionary(s => s.Name!.Value!, StringComparer.OrdinalIgnoreCase), sheet.DifferentialFormats!.Elements<S.DifferentialFormat>().ToList());
        });

        /// <summary>A part of a table with a format. The inner lines of the format apply within <paramref name="Area"/>, the others to its edge.</summary>
        private sealed record Piece(CellArea Area, S.DifferentialFormat Format);

        private readonly StyleStore _styles;
        private readonly List<(CellArea area, List<Piece> pieces)> _tables = [];
        private readonly CellStyle _normal;
        private readonly Dictionary<(int, int), double> _buttons = [];

        public TableStyler(SheetContext sheet, Action<string> omit)
        {
            _styles = sheet.Book.Styles;
            _normal = _styles.Read(0);
            foreach (var part in sheet.Part.TableDefinitionParts)
            {
                var table = part.Table!;
                if (table.TableStyleInfo?.Name?.Value is { } name && Find(name, omit) is { } style) _tables.Add((CellArea.Parse(table.Reference!.Value!), Pieces(table, style)));
            }
            foreach (var part in sheet.Part.PivotTableParts)
            {
                var pivot = part.PivotTableDefinition!;
                AddButtons(pivot, CellArea.Parse(pivot.Location!.Reference!.Value!));
                if (pivot.PivotTableStyle?.Name?.Value is not { } name || Find(name, omit) is not { } style) continue;
                var area = CellArea.Parse(pivot.Location!.Reference!.Value!);
                _tables.Add((area, Pieces(pivot, area, style)));
                int filters = pivot.PageFields?.ChildElements.Count ?? 0;
                if (filters == 0 || area.Row1 - filters - 1 < 1) continue;
                var labels = new CellArea(area.Row1 - filters - 1, area.Column1, area.Row1 - 2, area.Column1);
                var values = labels with { Column1 = area.Column1 + 1, Column2 = area.Column1 + 1 };
                var pieces = new List<Piece>();
                Add(pieces, style, S.TableStyleValues.PageFieldLabels, labels);
                Add(pieces, style, S.TableStyleValues.PageFieldValues, values);
                _tables.Add((labels with { Column2 = values.Column2 }, pieces));
            }
        }

        /// <summary>The space Excel leaves in front of pivot items for the buttons that fold them, in points, even when they are not printed.</summary>
        public double ButtonSpace(int row, int column) => _buttons.GetValueOrDefault((row, column));

        private void AddButtons(S.PivotTableDefinition pivot, CellArea all)
        {
            int fields = pivot.RowFields?.ChildElements.Count ?? 0, row = all.Row1 + (int)(pivot.Location!.FirstDataRow?.Value ?? 1);
            if (fields < 2 || pivot.ShowDrill?.Value == false) return;
            bool isCompact = pivot.Compact?.Value != false;
            foreach (var item in pivot.RowItems?.Elements<S.RowItem>() ?? [])
            {
                int level = (int)(item.RepeatedItemCount?.Value ?? 0), shown = item.Elements<S.MemberPropertyIndex>().Count();
                if (item.ItemType == null)
                {
                    if (isCompact) _buttons[(row, all.Column1)] = 10.08 + 3.6 * level;
                    else for (int i = level; i < level + shown && i < fields - 1; i++) _buttons[(row, all.Column1 + i)] = 10.08;
                }
                row++;
            }
        }

        public bool HasTables => _tables.Count > 0;

        private delegate (S.DifferentialFormat? format, int size) Style(S.TableStyleValues element);

        private Style? Find(string name, Action<string> omit)
        {
            var own = _styles.TableStyle(name);
            var style = own ?? BuiltIn.Value.styles.GetValueOrDefault(name);
            if (style == null)
            {
                omit($"The table style '{name}' is not known.");
                return null;
            }
            return element =>
            {
                if (style.Elements<S.TableStyleElement>().FirstOrDefault(e => e.Type?.Value == element) is not { } e) return (null, 1);
                var format = e.FormatId?.Value is { } id ? own != null ? _styles.DifferentialAt(id) : BuiltIn.Value.formats[(int)id] : null;
                return (format, (int)(e.Size?.Value ?? 1));
            };
        }

        private static void Add(List<Piece> pieces, Style style, S.TableStyleValues element, CellArea area)
        {
            if (area.Row1 <= area.Row2 && area.Column1 <= area.Column2 && style(element).format is { } format) pieces.Add(new Piece(area, format));
        }

        private static void AddStripes(List<Piece> pieces, Style style, CellArea area, bool isRows)
        {
            var kinds = isRows ? new[] { S.TableStyleValues.FirstRowStripe, S.TableStyleValues.SecondRowStripe } : [S.TableStyleValues.FirstColumnStripe, S.TableStyleValues.SecondColumnStripe];
            var stripes = kinds.Select(k => style(k)).ToArray();
            if (stripes.All(s => s.format == null)) return;
            int end = isRows ? area.Row2 : area.Column2;
            for (int at = isRows ? area.Row1 : area.Column1, i = 0; at <= end; i++)
            {
                var (format, size) = stripes[i % 2];
                int last = Math.Min(end, at + size - 1);
                if (format != null) pieces.Add(new Piece(isRows ? area with { Row1 = at, Row2 = last } : area with { Column1 = at, Column2 = last }, format));
                at = last + 1;
            }
        }

        /// <summary>The pieces of a table, those that win last.</summary>
        private static List<Piece> Pieces(S.Table table, Style style)
        {
            var pieces = new List<Piece>();
            var all = CellArea.Parse(table.Reference!.Value!);
            int header = (int)(table.HeaderRowCount?.Value ?? 1), totals = (int)(table.TotalsRowCount?.Value ?? 0);
            var data = all with { Row1 = all.Row1 + header, Row2 = all.Row2 - totals };
            var info = table.TableStyleInfo!;
            Add(pieces, style, S.TableStyleValues.WholeTable, all);
            if (info.ShowColumnStripes?.Value == true) AddStripes(pieces, style, data, false);
            if (info.ShowRowStripes?.Value == true) AddStripes(pieces, style, data, true);
            var last = all with { Column1 = all.Column2 };
            var first = all with { Column2 = all.Column1 };
            if (info.ShowLastColumn?.Value == true) Add(pieces, style, S.TableStyleValues.LastColumn, last);
            if (info.ShowFirstColumn?.Value == true) Add(pieces, style, S.TableStyleValues.FirstColumn, first);
            if (header > 0)
            {
                var row = all with { Row2 = all.Row1 };
                Add(pieces, style, S.TableStyleValues.HeaderRow, row);
                if (info.ShowFirstColumn?.Value == true) Add(pieces, style, S.TableStyleValues.FirstHeaderCell, row with { Column2 = row.Column1 });
                if (info.ShowLastColumn?.Value == true) Add(pieces, style, S.TableStyleValues.LastHeaderCell, row with { Column1 = row.Column2 });
            }
            if (totals > 0)
            {
                var row = all with { Row1 = all.Row2 };
                Add(pieces, style, S.TableStyleValues.TotalRow, row);
                if (info.ShowFirstColumn?.Value == true) Add(pieces, style, S.TableStyleValues.FirstTotalCell, row with { Column2 = row.Column1 });
                if (info.ShowLastColumn?.Value == true) Add(pieces, style, S.TableStyleValues.LastTotalCell, row with { Column1 = row.Column2 });
            }
            return pieces;
        }

        private static List<Piece> Pieces(S.PivotTableDefinition pivot, CellArea all, Style style)
        {
            var pieces = new List<Piece>();
            var info = pivot.PivotTableStyle!;
            int header = (int)(pivot.Location!.FirstDataRow?.Value ?? 1), labels = (int)(pivot.Location.FirstDataColumn?.Value ?? 1);
            var data = all with { Row1 = Math.Min(all.Row2, all.Row1 + header), Column1 = Math.Min(all.Column2, all.Column1 + labels) };
            var body = data with { Column1 = all.Column1 };
            Add(pieces, style, S.TableStyleValues.WholeTable, all);
            if (info.ShowColumnStripes?.Value == true) AddStripes(pieces, style, data, false);
            if (info.ShowRowStripes?.Value == true) AddStripes(pieces, style, body, true);
            if (info.ShowRowHeaders?.Value != false) Add(pieces, style, S.TableStyleValues.FirstColumn, body with { Column2 = all.Column1 + labels - 1 });
            var head = all with { Row2 = all.Row1 + header - 1 };
            if (info.ShowColumnHeaders?.Value != false)
            {
                Add(pieces, style, S.TableStyleValues.HeaderRow, head);
                Add(pieces, style, S.TableStyleValues.FirstHeaderCell, head with { Column2 = all.Column1 + labels - 1 });
            }
            S.TableStyleValues Of(int level, S.TableStyleValues first, S.TableStyleValues second, S.TableStyleValues third) => level == 0 ? first : level == 1 ? second : third;

            int rowFields = pivot.RowFields?.ChildElements.Count ?? 0, columnFields = pivot.ColumnFields?.Elements<S.Field>().Count(f => f.Index?.Value != -2) ?? 0;
            int c = data.Column1;
            foreach (var item in pivot.ColumnItems?.Elements<S.RowItem>() ?? [])
            {
                var column = all with { Column1 = c, Column2 = c };
                int level = (int)(item.RepeatedItemCount?.Value ?? 0);
                if (item.ItemType?.Value is { } type)
                {
                    if (type != S.ItemValues.Grand) Add(pieces, style, Of(level, S.TableStyleValues.FirstSubtotalColumn, S.TableStyleValues.SecondSubtotalColumn, S.TableStyleValues.ThirdSubtotalColumn), column with { Row1 = all.Row1 + 1 + level });
                    else if (info.ShowLastColumn?.Value == true) Add(pieces, style, S.TableStyleValues.LastColumn, column);
                }
                if (++c > all.Column2) break;
            }
            // Headings of columns with further ones below.
            if (info.ShowColumnHeaders?.Value != false)
                for (int level = 0; level < columnFields - 1; level++) Add(pieces, style, Of(level, S.TableStyleValues.FirstColumnSubheading, S.TableStyleValues.SecondColumnSubheading, S.TableStyleValues.ThirdColumnSubheading), data with { Row1 = all.Row1 + 1 + level, Row2 = all.Row1 + 1 + level });
            int r = data.Row1;
            foreach (var item in pivot.RowItems?.Elements<S.RowItem>() ?? [])
            {
                var row = all with { Row1 = r, Row2 = r };
                int level = (int)(item.RepeatedItemCount?.Value ?? 0), shown = item.Elements<S.MemberPropertyIndex>().Count();
                if (item.ItemType?.Value is { } type)
                {
                    if (type == S.ItemValues.Grand) Add(pieces, style, S.TableStyleValues.TotalRow, row);
                    else Add(pieces, style, Of(level, S.TableStyleValues.FirstSubtotalRow, S.TableStyleValues.SecondSubtotalRow, S.TableStyleValues.ThirdSubtotalRow), row with { Column1 = Math.Min(all.Column2, all.Column1 + level) });
                }
                else if (level + shown < rowFields && info.ShowRowHeaders?.Value != false)
                {
                    int from = pivot.Compact?.Value == false ? Math.Min(all.Column2, all.Column1 + level) : all.Column1;
                    Add(pieces, style, Of(level, S.TableStyleValues.FirstRowSubheading, S.TableStyleValues.SecondRowSubheading, S.TableStyleValues.ThirdRowSubheading), row with { Column1 = from });
                }
                if (++r > all.Row2) break;
            }
            return pieces;
        }

        /// <summary>The format of a cell on top of the style of its table.</summary>
        public CellStyle Apply(int row, int column, CellStyle cell)
        {
            var at = new CellArea(row, column, row, column);
            foreach (var (area, pieces) in _tables)
            {
                if (!area.Contains(at)) continue;
                var s = cell with { Background = null, LeftBorder = default, RightBorder = default, TopBorder = default, BottomBorder = default };
                bool isPlain = cell.Foreground == _normal.Foreground;
                foreach (var (part, format) in pieces)
                {
                    if (!part.Contains(at)) continue;
                    if (format.Font is { } font)
                    {
                        if (font.Bold != null) s = s with { IsBold = cell.IsBold || StyleStore.IsOn(font.Bold) };
                        if (font.Italic != null) s = s with { IsItalic = cell.IsItalic || StyleStore.IsOn(font.Italic) };
                        if (isPlain && _styles.Resolve(font.Color) is { } color) s = s with { Foreground = color };
                    }
                    if (format.Fill != null && _styles.BackgroundOf(format.Fill, isRule: true) is { } fill) s = s with { Background = fill };
                    if (format.Border is { } b)
                    {
                        s = s with
                        {
                            LeftBorder = Line(column == part.Column1 ? b.LeftBorder ?? (S.BorderPropertiesType?)b.StartBorder : b.VerticalBorder) ?? s.LeftBorder,
                            RightBorder = Line(column == part.Column2 ? b.RightBorder ?? (S.BorderPropertiesType?)b.EndBorder : b.VerticalBorder) ?? s.RightBorder,
                            TopBorder = Line(row == part.Row1 ? b.TopBorder : b.HorizontalBorder) ?? s.TopBorder,
                            BottomBorder = Line(row == part.Row2 ? b.BottomBorder : b.HorizontalBorder) ?? s.BottomBorder,
                        };
                    }
                }
                // What the cell says itself comes first.
                return s with
                {
                    Background = cell.Background ?? s.Background,
                    LeftBorder = cell.LeftBorder.Style != BorderStyle.None ? cell.LeftBorder : s.LeftBorder, RightBorder = cell.RightBorder.Style != BorderStyle.None ? cell.RightBorder : s.RightBorder,
                    TopBorder = cell.TopBorder.Style != BorderStyle.None ? cell.TopBorder : s.TopBorder, BottomBorder = cell.BottomBorder.Style != BorderStyle.None ? cell.BottomBorder : s.BottomBorder,
                };
            }
            return cell;
        }

        private BorderLine? Line(S.BorderPropertiesType? side)
            => side?.Style?.InnerText is { } name && Enum.TryParse<BorderStyle>(name, true, out var kind) && kind != BorderStyle.None ? new BorderLine(kind, _styles.Resolve(side.Color) ?? Color.Black) : null;

        public IEnumerable<CellArea> Areas => _tables.Select(t => t.area);
    }
}
