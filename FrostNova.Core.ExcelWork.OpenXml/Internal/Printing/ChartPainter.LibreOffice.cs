using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>
    /// Where LibreOffice puts the parts of a chart. The numbers were measured in PDF files of LibreOffice 26.8.
    /// It keeps two hundredths of the size free between the parts and gives the axes exactly the space of their labels.
    /// </summary>
    internal sealed partial class ChartPainter
    {
        private const double TickLength = 4.25, LabelGap = 2.83, TitleInset = 3.54;

        private readonly bool _isLibre = owner.IsLibreOffice;

        private double EdgeX => width * 0.02;
        private double EdgeY => height * 0.02;

        private static readonly string[] _libreSymbols = ["square", "diamond", "down", "triangle", "right", "left", "bowtie", "sandglass", "circle", "star", "x", "plus", "star", "dash", "bar"];

        /// <summary>A line of text with the space LibreOffice leaves between western and East Asian characters.</summary>
        private TextLine Compose(string text, TextStyle style)
        {
            var line = owner.Type.Lines(Split(text, style))[0];
            if (!_isLibre) return line;
            static bool IsEastern(int c) => c is >= 0x3040 and <= 0x30FF or >= 0x3400 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF;
            static bool IsWestern(int c) => c < 0x250 && char.IsLetterOrDigit((char)c);
            for (int i = 0; i + 1 < line.Glyphs.Count; i++)
            {
                int a = line.Glyphs[i].Character, b = line.Glyphs[i + 1].Character;
                if (!(IsEastern(a) && IsWestern(b) || IsWestern(a) && IsEastern(b))) continue;
                line.Glyphs[i] = line.Glyphs[i] with { Width = line.Glyphs[i].Width + L(2) };
                line.Width += L(2);
            }
            return line;
        }

        /// <summary>Choose the ends and the step of an automatic scale.</summary>
        private static void LibreScale(Axis axis, double low, double high, double? min, double? max, double? step, bool startsAtZero, bool isBar, bool isExact, int most)
        {
            double from = low, to = high;
            if (from == to) { if (from > 0) from = 0; else if (to < 0) to = 0; else to = 1; }
            else if (from > 0 && startsAtZero) from = from / to < 5.0 / 6 ? 0 : isBar ? from - (to - from) : from;
            else if (to < 0 && startsAtZero) to = to / from < 5.0 / 6 ? 0 : isBar ? to + (to - from) : to;
            (from, to) = (min ?? from, max ?? to);
            if (to <= from) to = from + 1;

            double first = (to - from) / most, power = Math.Pow(10, Math.Floor(Math.Log10(first) + 1e-9));
            foreach (double factor in new[] { 1.0, 2, 5, 10, 20, 50, 100, 200, 500 })
            {
                double by = step is > 0 ? step.Value : factor * power;
                if (step is not > 0 && by < first * (1 - 1e-9)) continue;
                double a = min ?? Math.Floor(from / by + 1e-9) * by, b = max ?? Math.Ceiling(to / by - 1e-9) * by;
                // A value close to the end gets one more step.
                if (!isExact && min == null && a != 0 && (b - low) / (b - a) > 20.0 / 21) a -= by;
                if (!isExact && max == null && b != 0 && (high - a) / (b - a) > 20.0 / 21) b += by;
                (axis.Min, axis.Max, axis.Step) = (a, b, by);
                if (step is > 0 || (b - a) / by <= most + 1e-6) break;
            }
            if ((axis.Max - axis.Min) / axis.Step > 1000) axis.Step = (axis.Max - axis.Min) / 10;
        }

        /// <summary>How many steps have room on an axis: as many as labels, up to ten.</summary>
        private int LibreSteps(Axis axis, TextStyle style, double length)
        {
            double need = axis.IsVertical || axis.Step == 0 ? HeightOf(style, "0") : Ticks(axis).Max(t => WidthOf(Label(axis, t), style));
            return Math.Clamp((int)(length * scale / Math.Max(need, 0.01)), 2, 10);
        }

        private void LibreTitle(List<string> lines, TextStyle style, bool overlays, ref double top)
        {
            double line = lines.Max(l => HeightOf(style, l)), at = y + EdgeY + L(2 * TitleInset);
            foreach (var text in lines) { Put(text, style, x + width / 2, at + line / 2, 0.5); at += line; }
            if (!overlays) top = at + L(TitleInset) + EdgeY;
        }

        private void LibreLegend(List<(string text, Series series, int point)> entries, TextStyle style, string position, C.ManualLayout? manual, bool overlays, ref double left, ref double top, ref double right, ref double bottom)
        {
            double pad = Math.Max(L(LabelGap), L(style.Size * 0.33)), between = Math.Max(L(LabelGap), L(style.Size * 0.66)), gap = L(LabelGap);
            double line = entries.Max(e => HeightOf(style, e.text)), key = entries.Any(e => e.series.Kind is "line" or "scatter" or "radar" && e.series.Line != null) ? L(22.65) : L(0.6 * style.Size);
            void Entry(int i, double at, double above)
            {
                Key(entries[i].series, entries[i].point, at, above + line / 2, key);
                Put(entries[i].text, style, at + key + gap, above + line / 2, 0);
            }
            if (position is "r" or "l" or "tr")
            {
                double wide = entries.Max(e => WidthOf(e.text, style)) + key + gap + 2 * pad, high = entries.Count * (line + gap) + gap;
                double lx = position == "l" ? x + L(6) : x + width - L(6) - wide, ly = position == "tr" ? top : y + (height - high) / 2;
                if (manual != null) (lx, ly, _, _) = Place(manual, lx, ly, 0, 0);
                for (int i = 0; i < entries.Count; i++) Entry(i, lx + pad, ly + gap + i * (line + gap));
                if (!overlays && position == "l") left = lx + wide + EdgeX;
                else if (!overlays) right = lx - EdgeX;
                return;
            }
            var widths = entries.Select(e => key + gap + WidthOf(e.text, style)).ToList();
            var rows = new List<List<int>> { new() };
            double used = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                if (rows[^1].Count > 0 && used + widths[i] > width * 0.9) { rows.Add(new()); used = 0; }
                rows[^1].Add(i);
                used += widths[i] + between;
            }
            double tall = rows.Count * (line + gap) + gap, at = position == "t" ? top : y + height - tall;
            if (manual != null) at = y + height * (Number(manual, "y") ?? 0);
            if (!overlays && position == "t") top = at + tall + EdgeY;
            else if (!overlays) bottom = at - EdgeY - L(5);
            foreach (var row in rows)
            {
                double px = manual != null ? x + width * (Number(manual, "x") ?? 0) + pad : x + (width - row.Sum(i => widths[i]) - (row.Count - 1) * between) / 2;
                foreach (int i in row) { Entry(i, px, at + gap); px += widths[i] + between; }
                at += line + gap;
            }
        }

        private void LibreLayOut(List<Axis> axes, TextStyle root, C.ManualLayout? manual, ref double left, ref double top, ref double right, ref double bottom)
        {
            bool isInner = manual != null && Attribute(manual, "layoutTarget") == "inner";
            if (manual != null) (left, top, right, bottom) = Place(manual, left, top, right, bottom);
            foreach (var axis in axes.Where(a => !a.IsHidden))
            {
                if (axis.Element.GetFirstChild<C.Title>() is not { } title) continue;
                double line = HeightOf(TitleStyle(title, root, Style(title.GetFirstChild<C.TextProperties>(), root with { Bold = true })));
                if (axis.IsVertical)
                {
                    axis.TitleAt = axis.IsOpposite ? right - L(7.85) - line / 2 : left + L(7.85) + line / 2;
                    if (isInner) continue;
                    if (axis.IsOpposite) right = axis.TitleAt - line / 2 - L(TitleInset) - EdgeX; else left = axis.TitleAt + line / 2 + L(TitleInset) + EdgeX;
                }
                else
                {
                    axis.TitleAt = axis.IsOpposite ? top + L(2 * TitleInset) + line / 2 : bottom - L(10.8) - line / 2;
                    if (isInner) continue;
                    if (axis.IsOpposite) top = axis.TitleAt + line / 2 + L(TitleInset) + EdgeY; else bottom = axis.TitleAt - line / 2 - L(TitleInset) - EdgeY;
                }
            }
            if (isInner) return;
            var edges = (left, top, right, bottom);
            var (overLeft, overTop, overRight, overBottom) = (0.0, 0.0, 0.0, 0.0);
            foreach (var axis in axes.Where(a => !a.IsHidden))
            {
                bool hasLabels = Attribute(axis.Element, "tickLblPos") != "none";
                double size = Attribute(axis.Element, "majorTickMark") is "none" or "in" ? 0 : L(TickLength);
                if (hasLabels)
                {
                    var style = Style(axis.Element.GetFirstChild<C.TextProperties>(), root);
                    var labels = (axis.IsCategory ? axis.Labels : Ticks(axis).Select(t => Label(axis, t))).DefaultIfEmpty("0").ToList();
                    bool isTilted = axis.IsCategory && !axis.IsVertical && IsTilted(axis, style, right - left - L(25));
                    size += L(LabelGap) + (axis.IsVertical ? labels.Max(l => WidthOf(l, style)) : isTilted ? Math.Min(height * 0.4, labels.Max(l => WidthOf(l, style)) * 0.7071 + HeightOf(style)) : labels.Max(l => HeightOf(style, l)));
                    // Labels at the ends stand out by half their size.
                    if (!axis.IsCategory || !axis.IsBetween)
                    {
                        if (axis.IsVertical) overTop = overBottom = Math.Max(overTop, HeightOf(style, labels[^1]) / 2);
                        else if (!isTilted) (overLeft, overRight) = (Math.Max(overLeft, WidthOf(labels[0], style) / 2), Math.Max(overRight, WidthOf(labels[^1], style) / 2));
                    }
                }
                axis.Size = size;
                if (axis.IsVertical && axis.IsOpposite) right -= size;
                else if (axis.IsVertical) left += size;
                else if (axis.IsOpposite) top += size;
                else bottom -= size;
            }
            (left, top, right, bottom) = (Math.Max(left, edges.left + overLeft), Math.Max(top, edges.top + overTop), Math.Min(right, edges.right - overRight), Math.Min(bottom, edges.bottom - overBottom));
        }

        private void LibreAxisTitle(Axis axis, string words, TextStyle style, bool isUpright, double left, double top, double right, double bottom)
        {
            if (axis.IsVertical) Put(words, style, axis.TitleAt, (top + bottom) / 2, 0.5, isUpright ? 0 : 90);
            else Put(words, style, (left + right) / 2, axis.TitleAt, 0.5);
        }

        /// <summary>The name of a series without one: the column its values are in.</summary>
        private static string LibreName(Series series)
        {
            var formula = series.Element.Descendants<C.Values>().Cast<DocumentFormat.OpenXml.OpenXmlElement>().Concat(series.Element.Descendants<C.YValues>()).FirstOrDefault()?.Descendants<C.Formula>().FirstOrDefault()?.Text;
            var column = System.Text.RegularExpressions.Regex.Match(formula ?? "", @"!\$?([A-Z]+)\$?[0-9]+").Groups[1].Value;
            return column.Length > 0 ? $"列 {column}" : $"系列{series.Index + 1}";
        }
    }
}
