using System.Text;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>Estimates the space cell contents need, in pixels at 100 %, following Excel's own rules for fitting.</summary>
    internal sealed class SizeEstimator
    {
        /// <summary>The space left and right of the text, including the grid line. It grows with the font.</summary>
        private static double Padding(CellLook look) => 6 + Math.Max(0, look.FontSize - 11) * 0.5;

        private const double MaxColumnWidth = 255, MaxRowHeight = 409.5;

        // Rather a little too wide than a number shown as ####.
        private const double Reserve = 2;

        private readonly SheetContext _sheet;
        private readonly StyleStore _styles;
        private readonly Dictionary<uint, CellLook> _looks = new();
        private readonly List<CellArea> _merges;
        private readonly double _digit;

        public SizeEstimator(SheetContext sheet)
        {
            _sheet = sheet;
            _styles = sheet.Book.Styles;
            _merges = sheet.Xml.GetFirstChild<S.MergeCells>()?.Elements<S.MergeCell>().Select(m => CellArea.Parse(m.Reference!.Value!)).ToList() ?? [];
            var normal = _styles.NormalFont;
            // Excel uses whole pixels, which are finer on high-resolution screens; the smaller value is safe on both.
            double digit = FontMetrics.Of(normal.Name).Digit * normal.Size * 96 / 72;
            _digit = Math.Max(1, Math.Min(digit, Math.Round(digit)));
        }

        private CellLook Look(S.Cell cell)
        {
            uint style = _sheet.StyleOf(cell);
            return _looks.TryGetValue(style, out var look) ? look : _looks[style] = _styles.LookOf(style);
        }

        private string Text(int row, int column, S.Cell cell, CellLook look)
        {
            if (cell.DataType?.Value == S.CellValues.Error) return cell.CellValue?.Text ?? "";
            return _sheet.RawValue(cell) switch
            {
                string s => s.Replace("\r\n", "\n"),
                bool b => b ? "TRUE" : "FALSE",
                double d => DisplayText.Of(d, look.Format, _sheet.Book.Uses1904),
                _ => "",
            };
        }

        /// <summary>The width of each line of a text, wrapped to the available width if there is one.</summary>
        private static List<double> Lines(string text, CellLook look, double available)
        {
            var metrics = FontMetrics.Of(look.FontName);
            double scale = look.FontSize * 96 / 72 * (look.Bold ? metrics.Bold : 1);
            var result = new List<double>();
            foreach (var paragraph in text.Split('\n'))
            {
                double line = 0, visible = 0, word = 0;
                void EndWord()
                {
                    if (word == 0) return;
                    if (line > 0 && line + word > available)
                    {
                        result.Add(visible);
                        line = 0;
                    }
                    // A word longer than the line is broken anywhere.
                    for (; word > available; word -= available) result.Add(available);
                    visible = line += word;
                    word = 0;
                }
                foreach (var c in paragraph.EnumerateRunes())
                {
                    double width = metrics.Width(c) * scale;
                    if (c.Value == ' ')
                    {
                        EndWord();
                        line += width;
                    }
                    else if (FontMetrics.IsWide(c))
                    {
                        EndWord();
                        word = width;
                        EndWord();
                    }
                    else
                    {
                        word += width;
                    }
                }
                EndWord();
                // Without wrapping, spaces at the end take space too.
                result.Add(double.IsPositiveInfinity(available) ? line : visible);
            }
            return result;
        }

        private double Pixels(int fromColumn, int toColumn)
        {
            double sum = 0;
            for (int c = fromColumn; c <= toColumn; c++) if (_sheet.FindColumn(c)?.Hidden?.Value != true) sum += _sheet.ColumnWidth(c) * _digit;
            return sum;
        }

        private double Indent(CellLook look) => look.Indent * _digit * 1.5;

        private static double LineHeight(CellLook look) => FontMetrics.Of(look.FontName).Line * look.FontSize;

        /// <summary>The width and height of rotated text; null for ordinary text.</summary>
        private static (double width, double height)? Rotated(string text, CellLook look)
        {
            if (look.Rotation == 0) return null;
            var lines = Lines(text, look, double.PositiveInfinity);
            double length = lines.Max(), thickness = lines.Count * LineHeight(look) * 96 / 72;
            if (look.Rotation == 255) return (look.FontSize * 96 / 72 * lines.Count, text.Split('\n').Max(l => l.EnumerateRunes().Count()) * LineHeight(look) * 96 / 72);
            double angle = (look.Rotation > 90 ? look.Rotation - 90 : look.Rotation) * Math.PI / 180;
            return (length * Math.Cos(angle) + thickness * Math.Sin(angle), length * Math.Sin(angle) + thickness * Math.Cos(angle));
        }

        /// <summary>Fit columns to their contents. Merged cells do not count, and wrapped text never widens a column.</summary>
        public void FitColumns(int from, int to)
        {
            var widths = new Dictionary<int, double>();
            var available = new Dictionary<int, double>();
            // Values that occur again need no new measurement.
            var seen = new HashSet<(int, uint, string)>();
            foreach (var (row, column, cell) in _sheet.ReadCells(new CellArea(1, from, ExcelOperator.MAX_ROW_COUNT, to)))
            {
                if (cell.CellValue == null && cell.InlineString == null) continue;
                if (_merges.Any(m => m.Contains(new CellArea(row, column, row, column)))) continue;
                var look = Look(cell);
                var text = Text(row, column, cell, look);
                if (text.Length == 0 || !seen.Add((column, _sheet.StyleOf(cell), text))) continue;
                if (seen.Count > 10000) seen.Clear();
                if (!available.TryGetValue(column, out double current)) current = available[column] = Pixels(column, column);
                double frame = Padding(look) + Indent(look);
                double width = Rotated(text, look)?.width
                    ?? Lines(look.Wrap ? text : text.Replace("\n", ""), look, look.Wrap && current > 0 ? Math.Max(1, current - frame) : double.PositiveInfinity).Max();
                // Excel reserves one more digit for decimals without a format.
                if (look.Format == "General" && text.Contains('.') && _sheet.RawValue(cell) is double) width += FontMetrics.Of(look.FontName).Digit * look.FontSize * 96 / 72;
                widths[column] = Math.Max(widths.GetValueOrDefault(column), width + frame + Reserve);
            }
            foreach (var (column, pixels) in widths) _sheet.SetColumnWidth(column, Math.Min(Math.Ceiling(pixels) / _digit, MaxColumnWidth), fitted: true);
        }

        /// <summary>Fit rows to their contents. Unlike in Excel, cells merged within one row count as well.</summary>
        public void FitRows(int from, int to)
        {
            var heights = new SortedDictionary<int, (double height, bool merged)>();
            foreach (var (row, column, cell) in _sheet.CellsIn(new CellArea(from, 1, to, ExcelOperator.MAX_COLUMN)))
            {
                var (height, wasMerged) = heights.GetValueOrDefault(row);
                heights[row] = (height, wasMerged);
                if (cell.CellValue == null && cell.InlineString == null) continue;
                var area = new CellArea(row, column, row, column);
                bool merged = false;
                foreach (var m in _merges) if (m.Contains(area)) { area = m; merged = true; break; }
                if (area.Row1 != area.Row2 || area.Column1 != column) continue;
                var look = Look(cell);
                var text = Text(row, column, cell, look);
                if (text.Length == 0) continue;
                double available = Math.Max(1, Pixels(area.Column1, area.Column2) - Padding(look) - Indent(look));
                double needed = Rotated(text, look)?.height * 72 / 96
                    ?? (look.Wrap && Pixels(area.Column1, area.Column2) > 0 ? Lines(text, look, available).Count : 1) * LineHeight(look);
                if (needed > height) heights[row] = (needed, merged);
            }
            foreach (var (row, (height, merged)) in heights)
            {
                // Heights are multiples of 0.75 points, a pixel; one more keeps descenders from being cut off.
                double fitted = Math.Min(Math.Ceiling(height / 0.75 - 0.01) * 0.75 + 0.75, MaxRowHeight);
                _sheet.FitRowHeight(row, fitted <= _sheet.DefaultRowHeight + 1 ? null : fitted, merged);
            }
        }
    }

    /// <summary>What decides the size of a cell's content.</summary>
    internal sealed record CellLook(string? FontName, double FontSize, bool Bold, bool Wrap, uint Rotation, uint Indent, string Format);
}
