using System.Drawing;
using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal.Calculation;
using A = DocumentFormat.OpenXml.Drawing;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>The charts introduced with Excel 2016: waterfalls and treemaps. The distances were measured in PDF files of Excel.</summary>
    internal sealed partial class ChartPainter
    {
        private static readonly Color _modernText = Color.FromArgb(0x59, 0x59, 0x59), _modernLine = Color.FromArgb(0xD9, 0xD9, 0xD9);
        private const double KeySize = 7.2, KeyGap = 3.77, RowPitch = 0.918;

        /// <summary>Whether a chart is of a kind that can be drawn.</summary>
        public static bool CanDraw(OpenXmlElement space) => SeriesOf(space).Get("layoutId") is "waterfall" or "treemap";

        private static OpenXmlElement? SeriesOf(OpenXmlElement space) => space.Child("chart").Child("plotArea").Child("plotAreaRegion")?.ChildElements.FirstOrDefault(e => e.LocalName == "series" && e.Get("hidden") is not ("1" or "true"));

        private void DrawModern(OpenXmlElement space)
        {
            var chart = space.Child("chart")!;
            var series = SeriesOf(space)!;
            var root = Style(space.Child("txPr"), Themed("legend", new TextStyle("+mn-lt", "+mn-ea", 9, false, false, _modernText)));
            var frame = Outline.Rectangle(x, y, width, height);
            Shape(space.Child("spPr") ?? Look("chartArea").Child("spPr"), frame, x, y, width, height, Color.White, (_modernLine, 0.75, null));

            var data = ModernChart.DataOf(space, series);
            var numbers = ReadLevels(data.Child("numDim"), out var format);
            var labels = ReadLevels(data.Child("strDim"), out var labelFormat);
            var values = numbers.Select(l => l.LastOrDefault() as double?).ToArray();
            string Text(object? value) => value switch { null => "", double d => Shown(d, labelFormat), _ => value.ToString()! };
            var rows = Enumerable.Range(0, Math.Max(values.Length, labels.Count)).Select(i => i < labels.Count ? labels[i].Select(Text).ToArray() : []).ToList();

            bool isMap = series.Get("layoutId") == "treemap";
            double left = x + L(5.76), top = y + L(4.95), right = x + width - L(5.88), bottom = y + height - L(5.92);
            if (chart.Child("title") is { } title)
            {
                var text = ModernDrawingChart.TitleOf(title);
                var style = Style(title, Own(root, "title", root with { Size = root.Size * 14 / 9 }));
                // A title without a text says that it is one.
                if (text.Length == 0) text = "グラフ タイトル";
                double at = y + L(4.36);
                foreach (var line in text.Split('\n')) 
                {
                    // East Asian fonts take a little more room than in cells.
                    double more = line.Any(c => c >= 0x2E80) ? L(style.Size) : 0;
                    PutOn(line, style, x + width / 2, at + AscentOf(line, style) + 0.037 * more, 0.5);
                    at += HeightOf(style, line) + 0.103 * more;
                }
                if (title.Get("overlay") is not ("1" or "true")) top = at + L(4.04);
            }
            if (isMap) DrawTreemap(chart, series, ModernChart.Tree(rows, values, values.Select(v => v is { } d ? Shown(d, LabelFormat(series, format)) : "").ToList()), root, left, top, right, bottom);
            else DrawWaterfall(chart, series, values, rows.Select(r => r.LastOrDefault() ?? "").ToArray(), format, root, left, top, right, bottom);
        }

        #region parts

        /// <summary>What the style of the chart says about a part.</summary>
        private OpenXmlElement? Look(string name) => (part as ExtendedChartPart)?.GetPartsOfType<ChartStylePart>().FirstOrDefault()?.ChartStyle.Child(name);

        private TextStyle Themed(string name, TextStyle fallback)
        {
            if (Look(name) is not { } look) return fallback;
            var own = look.Child("defRPr");
            var style = fallback with { Color = owner.ColorOf(look.Child("fontRef")) ?? fallback.Color };
            if (own == null) return style;
            return style with { Size = double.TryParse(own.Get("sz"), NumberStyles.Float, CultureInfo.InvariantCulture, out double size) ? size / 100 : style.Size, Bold = own.Get("b") is { } b ? b is "1" or "true" : style.Bold, Italic = own.Get("i") is { } i ? i is "1" or "true" : style.Italic, Color = owner.ColorOf(own.GetFirstChild<A.SolidFill>()) ?? style.Color };
        }

        /// <summary>The text format of a part: the one of the whole chart goes before the one of the style.</summary>
        private TextStyle Own(TextStyle root, string name, TextStyle fallback) => part.RootElement.Child("txPr") != null ? fallback : Themed(name, fallback);

        private static string LabelFormat(OpenXmlElement series, string format)
            => series.Child("dataLabels").Child("numFmt") is { } own && own.Get("sourceLinked") is not ("1" or "true") ? own.Get("formatCode") ?? format : format;

        /// <summary>The levels of each point, from the outermost to the innermost.</summary>
        private List<object?[]> ReadLevels(OpenXmlElement? dimension, out string format)
        {
            format = dimension.Child("lvl").Get("formatCode") ?? "General";
            var result = new List<object?[]>();
            bool isNumber = dimension?.LocalName == "numDim";
            if (ModernChart.AreaOf(owner.Sheet.Book, dimension.Child("f")?.InnerText) is var (sheet, area) && area.Row2 - area.Row1 < 100_000 && area.Column2 - area.Column1 < 20_000)
            {
                bool isKnown = false, isRow = dimension.Child("f").Get("dir") == "row";
                var levels = isRow ? Enumerable.Range(area.Row1, area.Row2 - area.Row1 + 1).ToList() : Enumerable.Range(area.Column1, area.Column2 - area.Column1 + 1).ToList();
                for (int i = isRow ? area.Column1 : area.Row1; i <= (isRow ? area.Column2 : area.Row2); i++)
                {
                    if ((isRow ? sheet.FindColumn(i)?.Hidden : sheet.FindRow(i)?.Hidden)?.Value == true) continue;
                    var point = new object?[levels.Count];
                    for (int l = 0; l < point.Length; l++) point[l] = isRow ? ValueAt(sheet, levels[l], i, ref format, ref isKnown) : ValueAt(sheet, i, levels[l], ref format, ref isKnown);
                    result.Add(point);
                }
                return result;
            }
            var stored = dimension?.ChildElements.Where(e => e.LocalName == "lvl").Reverse().ToList() ?? [];
            int count = stored.Count == 0 ? 0 : Math.Min(1_000_000, stored.Max(l => int.TryParse(l.Get("ptCount"), out int n) ? n : 0));
            for (int i = 0; i < count; i++) result.Add(new object?[stored.Count]);
            for (int l = 0; l < stored.Count; l++)
            {
                foreach (var p in stored[l].ChildElements)
                {
                    if (!int.TryParse(p.Get("idx"), out int i) || i < 0 || i >= count) continue;
                    result[i][l] = isNumber && double.TryParse(p.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : p.InnerText;
                }
            }
            return result;
        }

        private double AscentOf(string text, TextStyle style) => owner.Type.Lines(Split(text.Length == 0 ? "0" : text, style))[0].Above;

        /// <summary>Write a line on a baseline.</summary>
        private void PutOn(string text, TextStyle style, double at, double baseline, double share, double angle = 0)
        {
            if (text.Length == 0) return;
            var line = Compose(text, style);
            double radians = angle * Math.PI / 180, along = line.Width * share;
            owner.Type.Draw(page, line, at - along * Math.Cos(radians), baseline + along * Math.Sin(radians), angle);
        }

        /// <summary>Paint a shape of the chart, whose own properties go before the automatic ones.</summary>
        private void Shape(OpenXmlElement? properties, Outline outline, double left, double top, double w, double h, Color automatic, (Color color, double width, double[]? dashes)? edge)
        {
            (List<(double at, Color color)> stops, double angle)? fill = properties?.GetFirstChild<A.NoFill>() != null ? null : owner.FillOf(properties) ?? ([(0, automatic)], 0);
            owner.Paint(page, outline, fill, properties?.GetFirstChild<A.Outline>() is { } own ? owner.LineOf(own) : edge, left, top, w, h);
        }

        /// <summary>The color of the next series or group: those of the theme in turn, then the variations of them the chart lists.</summary>
        private Color ModernColor(int index)
        {
            if ((part as ExtendedChartPart)?.GetPartsOfType<ChartColorStylePart>().FirstOrDefault()?.ColorStyle is not { } look) return ColorOf(index);
            var colors = look.ChildElements.Where(e => e.LocalName is "schemeClr" or "srgbClr" or "sysClr" or "prstClr").ToList();
            var variations = look.ChildElements.Where(e => e.LocalName == "variation").ToList();
            if (colors.Count == 0 || look.Get("meth") is { } method && method != "cycle") return ColorOf(index);
            var color = colors[index % colors.Count].CloneNode(true);
            if (variations.Count > 0) foreach (var change in variations[index / colors.Count % variations.Count].ChildElements) color.AppendChild(change.CloneNode(true));
            return owner.ColorOf(new A.SolidFill(color)) ?? ColorOf(index);
        }

        private static OpenXmlElement? PointShape(OpenXmlElement series, int point) => series.ChildElements.FirstOrDefault(e => e.LocalName == "dataPt" && e.Get("idx") == point.ToString(CultureInfo.InvariantCulture)).Child("spPr");

        private void ModernLegend(OpenXmlElement chart, List<(string text, OpenXmlElement? shape, Color color)> entries, TextStyle root, bool hasEdge, ref double left, ref double top, ref double right, ref double bottom)
        {
            if (chart.Child("legend") is not { } legend || entries.Count == 0) return;
            var style = Style(legend.Child("txPr"), Own(root, "legend", root));
            double line = entries.Max(e => HeightOf(style, e.text)), wide = entries.Max(e => WidthOf(e.text, style)) + L(KeySize + KeyGap);
            double outerTop = top, outerBottom = bottom, outerLeft = left, outerRight = right;
            var position = legend.Get("pos") ?? "r";
            bool overlays = legend.Get("overlay") is "1" or "true";
            void Entry(int i, double at, double middle)
            {
                double size = L(KeySize);
                Shape(entries[i].shape, Outline.Rectangle(at, middle - size / 2, size, size), at, middle - size / 2, size, size, entries[i].color, hasEdge ? (Color.White, 1.5, null) : null);
                PutOn(entries[i].text, style, at + L(KeySize + KeyGap), middle + L(0.337 * style.Size), 0);
            }
            if (position is "l" or "r")
            {
                double pitch = L(14.88) + 0.26 * line, at = position == "r" ? x + width - L(10.8) - wide : x + L(13.9);
                double middle = legend.Get("align") switch { "min" => outerTop + pitch / 2, "max" => outerBottom - pitch * (entries.Count - 0.5), _ => (position == "r" && outerTop - y < L(10) ? y + y + height : outerTop + outerBottom) / 2 - pitch * (entries.Count - 1) / 2 };
                for (int i = 0; i < entries.Count; i++) Entry(i, at, middle + i * pitch);
                if (!overlays && position == "r") right = outerRight - wide - L(17.95);
                else if (!overlays) left = outerLeft + wide + L(17.95);
                return;
            }
            var widths = entries.Select(e => WidthOf(e.text, style) + L(KeySize + KeyGap + 7.25)).ToList();
            var rows = new List<List<int>> { Enumerable.Range(0, entries.Count).ToList() };
            if (widths.Sum() > width * 0.8)
            {
                // Several rows form a table.
                widths = widths.Select(_ => widths.Max()).ToList();
                rows = Enumerable.Range(0, entries.Count).Chunk(Math.Max(1, (int)(width * 0.8 / widths[0]))).Select(c => c.ToList()).ToList();
            }
            double step = L(14.88) + 0.26 * line, first = position == "t" ? outerTop + L(12.24) + 0.11 * (line - L(12)) : outerBottom - L(12.09) - step * (rows.Count - 1), space = L(28.8) + step * (rows.Count - 1);
            for (int r = 0; r < rows.Count; r++)
            {
                double at = x + width / 2 - (rows[0].Sum(i => widths[i]) - L(7.25)) / 2 + L(1.73);
                foreach (int i in rows[r]) { Entry(i, at, first + r * step); at += widths[i]; }
            }
            if (overlays) return;
            if (position == "t") top += space; else bottom -= space;
        }

        #endregion

        private void DrawWaterfall(OpenXmlElement chart, OpenXmlElement series, double?[] values, string[] categories, string format, TextStyle root, double left, double top, double right, double bottom)
        {
            var layout = series.Child("layoutPr");
            var totals = layout.Child("subtotals")?.ChildElements.Select(e => int.TryParse(e.Get("val"), out int n) ? n : -1).ToHashSet() ?? [];
            bool joins = layout.Child("visibility").Get("connectorLines") is not ("0" or "false");
            int count = Math.Max(values.Length, 1);
            double[] from = new double[count], to = new double[count];
            double sum = 0;
            for (int i = 0; i < values.Length; i++)
            {
                (from[i], to[i]) = totals.Contains(i) && values[i] != null ? (0, values[i]!.Value) : (sum, sum + (values[i] ?? 0));
                sum = to[i];
            }
            var own = series.Child("spPr");
            Color ColorOfPoint(int kind) => ModernColor(kind);
            int KindOf(int i) => totals.Contains(i) ? 2 : values[i] < 0 ? 1 : 0;
            ModernLegend(chart, new[] { "増加", "減少", "合計" }.Select((t, i) => (t, own, ColorOfPoint(i))).ToList(), root, false, ref left, ref top, ref right, ref bottom);

            var axes = chart.Child("plotArea")!.ChildElements.Where(e => e.LocalName == "axis").OfType<OpenXmlCompositeElement>().ToList();
            var category = axes.FirstOrDefault(a => a.Child("catScaling") != null);
            var value = axes.FirstOrDefault(a => a.Child("valScaling") != null);
            static bool Shows(OpenXmlElement? axis) => axis != null && axis.Get("hidden") is not ("1" or "true");
            bool hasCategories = Shows(category) && category.Child("tickLabels") != null, hasValues = Shows(value) && value.Child("tickLabels") != null;
            TextStyle categoryStyle = Style(category.Child("txPr"), Own(root, "categoryAxis", root)), valueStyle = Style(value.Child("txPr"), Own(root, "valueAxis", root));
            var names = Enumerable.Range(0, count).Select(i => i < categories.Length && categories[i].Length > 0 ? categories[i] : categories.Length == 0 ? (i + 1).ToString(CultureInfo.InvariantCulture) : "").ToArray();

            // Titles of the axes are outside of the labels.
            double line = HeightOf(categoryStyle, string.Concat(names) is { Length: > 0 } all ? all : "0"), titleLeft = left, titleBottom = bottom;
            string valueTitle = Shows(value) ? ModernDrawingChart.TitleOf(value.Child("title")) : "", categoryTitle = Shows(category) ? ModernDrawingChart.TitleOf(category.Child("title")) : "";
            TextStyle valueTitleStyle = Style(value.Child("title"), Own(root, "axisTitle", root)), categoryTitleStyle = Style(category.Child("title"), Own(root, "axisTitle", root));
            if (valueTitle.Length > 0) left += HeightOf(valueTitleStyle, valueTitle) + L(5.54);
            if (categoryTitle.Length > 0) bottom -= HeightOf(categoryTitleStyle, categoryTitle) + L(5.54);
            top += L(6);
            right -= L(0.72);

            // The width of the labels depends on the scale, and the room for the scale on the rows of the categories.
            var scaling = value.Child("valScaling");
            double? Limit(string name) => double.TryParse(scaling.Get(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
            var axis = new Axis { Element = value ?? (OpenXmlCompositeElement)chart.Child("plotArea")!, IsVertical = true };
            axis.Format = value.Child("numFmt") is { } number && number.Get("sourceLinked") is not ("1" or "true") ? number.Get("formatCode") ?? format : format;
            // Next to a legend there is no other space.
            double edge = chart.Child("legend") is { } key && key.Get("pos") == "b" ? 0 : L(5.92);
            double plotLeft = left, plotBottom = bottom, slot = 0;
            int lines = 1, angle = 0;
            var shown = names;
            double widest = names.Max(n => WidthOf(n, categoryStyle));
            for (int pass = 0; pass < 3; pass++)
            {
                plotBottom = !hasCategories ? bottom - L(0.7)
                    : bottom + edge - L(2 * 5.52) - (angle == 0 ? line + line * RowPitch * (lines - 1) : shown.Max(n => Tall(WidthOf(n, categoryStyle))));
                double low = from.Concat(to).Min(), high = from.Concat(to).Max();
                ScaleModern(axis, low, high, Limit("min"), Limit("max"), Limit("majorUnit"), (plotBottom - top) / scale / 1.22 / valueStyle.Size);
                plotLeft = hasValues ? left - L(0.25) + Ticks(axis).Max(t => WidthOf(Label(axis, t), valueStyle)) + L(6.48) : left + L(0.7);
                slot = (right - plotLeft) / count;
                if (!hasCategories) continue;
                // Labels that do not fit side by side take turns in two rows, or else are turned as little as possible.
                (lines, angle, shown) = (1, 0, names);
                if (widest <= 0.93 * slot) continue;
                shown = names.Select(n => Shorten(n, categoryStyle, wide => wide <= L(60 * categoryStyle.Size / 9))).ToArray();
                double longest = shown.Max(n => WidthOf(n, categoryStyle));
                if (longest <= 1.33 * slot) lines = 2;
                else angle = slot < line * 1.15 ? 90 : longest <= 1.65 * slot && slot * 0.5 >= line * 0.65 ? 30 : 60;
            }
            double Tall(double wide) => angle switch { 30 => wide * 0.5 + line * 0.92, 60 => wide * 0.866 + L(edge > 0 ? 7 : 3), _ => wide };
            if (right - plotLeft < L(5) || plotBottom - top < L(5)) return;
            Shape(chart.Child("plotArea").Child("plotAreaRegion").Child("plotSurface").Child("spPr"), Outline.Rectangle(plotLeft, top, right - plotLeft, plotBottom - top), plotLeft, top, right - plotLeft, plotBottom - top, Color.White, null);

            double At(double v) => Position(axis, Math.Clamp(v, axis.Min, axis.Max), plotLeft, top, right, plotBottom);
            (Color color, double width, double[]? dashes)? LineOfPart(OpenXmlElement? part)
                => (part.Child("spPr")?.GetFirstChild<A.Outline>() ?? Look(part?.LocalName == "axis" ? "categoryAxis" : "gridlineMajor").Child("spPr")?.GetFirstChild<A.Outline>()) is { } outline ? owner.LineOf(outline) : (_modernLine, 0.75, null);
            void Rule(OpenXmlElement? part, double x1, double y1, double x2, double y2)
            {
                if (LineOfPart(part) is { } l) page.Line(x1, y1, x2, y2, L(l.width), Tone(l.color), l.dashes?.Select(L).ToArray());
            }
            if (Shows(value) && value.Child("majorGridlines") is { } grid) foreach (double tick in Ticks(axis)) Rule(grid, plotLeft, At(tick), right, At(tick));
            if (category.Child("majorGridlines") is { } across) for (int i = 0; i <= count; i++) Rule(across, plotLeft + i * slot, top, plotLeft + i * slot, plotBottom);

            double gap = double.TryParse(category.Child("catScaling").Get("gapWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out double g) ? g : 0.5, bar = slot / (1 + gap);
            double Start(int i) => plotLeft + slot * i + (slot - bar) / 2;
            int last = -1;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] == null) continue;
                double a = At(from[i]), b = At(to[i]);
                // The line starts at the end of the last column, and gets to where this one starts or, for a total, ends.
                if (joins && last >= 0) page.Line(Start(last) + bar, At(to[last]), Start(i), totals.Contains(i) ? b : a, L(0.75), Tone(_modernLine));
                Shape(PointShape(series, i) ?? own, Outline.Rectangle(Start(i), Math.Min(a, b), bar, Math.Abs(b - a)), Start(i), Math.Min(a, b), bar, Math.Abs(b - a), ColorOfPoint(KindOf(i)), null);
                last = i;
            }
            if (Shows(category)) Rule(category, plotLeft, plotBottom, right, plotBottom);
            if (Shows(value)) Rule(value, plotLeft, top, plotLeft, plotBottom);

            if (series.Child("dataLabels") is { } marks)
            {
                var style = Style(marks.Child("txPr"), Own(root, "dataLabel", root));
                var visibility = marks.Child("visibility");
                bool On(string part, bool otherwise) => visibility.Get(part) is { } v ? v is "1" or "true" : otherwise;
                var hidden = marks.ChildElements.Where(e => e.LocalName == "dataLabelHidden").Select(e => e.Get("idx")).ToHashSet();
                var name = series.Child("tx").Child("txData").Child("v")?.InnerText ?? "";
                for (int i = 0; i < values.Length; i++)
                {
                    if (values[i] is not { } v || hidden.Contains(i.ToString(CultureInfo.InvariantCulture))) continue;
                    var text = string.Join(marks.Child("separator")?.InnerText ?? ", ", new[] { On("seriesName", false) ? name : "", On("categoryName", false) ? names[i] : "", On("value", true) ? Shown(v, LabelFormat(series, format)) : "" }.Where(t => t.Length > 0));
                    double upper = Math.Min(At(from[i]), At(to[i])), lower = Math.Max(At(from[i]), At(to[i])), ascent = AscentOf(text, style), high = HeightOf(style, text);
                    double baseline = marks.Get("pos") switch
                    {
                        "ctr" => (upper + lower) / 2 + ascent - high / 2,
                        "inEnd" => v < 0 ? lower - (high - ascent) : upper + ascent,
                        "inBase" => v < 0 ? upper + ascent : lower - (high - ascent),
                        _ => v < 0 ? lower + ascent - L(0.95) : Math.Max(upper - (high - ascent) - L(0.1), top + ascent - L(2.17)),
                    };
                    double half = WidthOf(text, style) / 2;
                    PutOn(text, style, Math.Max(plotLeft - L(0.75) + half, Math.Min(right + L(1.5) - half, Start(i) + bar / 2)), baseline, 0.5);
                }
            }
            if (hasCategories)
            {
                double ascent = AscentOf(string.Concat(names), categoryStyle);
                int every = angle == 90 ? Math.Max(1, (int)Math.Ceiling(line * 0.6 / slot)) : 1;
                for (int i = 0; i < count; i += every)
                {
                    double middle = plotLeft + slot * (i + 0.5);
                    if (angle == 0) PutOn(shown[i], categoryStyle, middle, plotBottom + L(5.52) + ascent + (lines == 2 && i % 2 == 0 ? line * RowPitch : 0), 0.5);
                    else if (angle == 90) PutOn(shown[i], categoryStyle, middle + L(0.334 * categoryStyle.Size), plotBottom + L(5.52), 1, 90);
                    else if (angle == 30) PutOn(shown[i], categoryStyle, middle, plotBottom + L(10.5), 1, 30);
                    else PutOn(shown[i], categoryStyle, middle + L(0.3 * categoryStyle.Size), plotBottom + L(8.5), 1, 60);
                }
            }
            if (hasValues) foreach (double tick in Ticks(axis)) PutOn(Label(axis, tick), valueStyle, plotLeft - L(6.48), At(tick) + L(0.334 * valueStyle.Size), 1);
            if (valueTitle.Length > 0) PutOn(valueTitle, valueTitleStyle, titleLeft - L(1.4) + AscentOf(valueTitle, valueTitleStyle), (top + plotBottom) / 2, 0.5, 90);
            if (categoryTitle.Length > 0) PutOn(categoryTitle, categoryTitleStyle, (plotLeft + right) / 2, titleBottom + L(0.45) - HeightOf(categoryTitleStyle, categoryTitle) + AscentOf(categoryTitle, categoryTitleStyle), 0.5);
        }

        /// <summary>Choose the scale: up to ten steps between the ends of the values, as long as the labels have room.</summary>
        private static void ScaleModern(Axis axis, double low, double high, double? min, double? max, double? step, double most)
        {
            double from = low >= 0 ? 0 : low - (high - low) * 0.05, to = high <= 0 ? 0 : high + (high - Math.Min(0, low)) * 0.05;
            double span = (max ?? to) - (min ?? from);
            Choose(axis, from, to, min, max, step ?? (span > 0 ? Steps().First(s => span / s <= 10 && Math.Ceiling((max ?? to) / s - 1e-9) - Math.Floor((min ?? from) / s + 1e-9) <= Math.Max(1, most)) : null), 10);

            IEnumerable<double> Steps()
            {
                for (int power = (int)Math.Floor(Math.Log10(span / 10)); ; power++) foreach (int factor in new[] { 1, 2, 5 }) yield return factor * Math.Pow(10, power);
            }
        }

        private void DrawTreemap(OpenXmlElement chart, OpenXmlElement series, List<ModernChart.Node> groups, TextStyle root, double left, double top, double right, double bottom)
        {
            var own = series.Child("spPr");
            // A color of a group is the one of everything inside of it.
            var shapes = new Dictionary<ModernChart.Node, OpenXmlElement?>();
            void Assign(IEnumerable<ModernChart.Node> nodes, OpenXmlElement? shape) { foreach (var n in nodes) Assign(n.Children, shapes[n] = PointShape(series, n.Index) ?? shape); }
            Assign(groups, own);
            ModernLegend(chart, groups.Select((n, i) => (n.Name, shapes[n], ModernColor(i))).ToList(), root, true, ref left, ref top, ref right, ref bottom);
            if (right - left < L(5) || bottom - top < L(5)) return;

            var marks = series.Child("dataLabels");
            var style = Style(marks.Child("txPr"), Own(root, "dataLabel", root with { Color = Color.White }));
            var visibility = marks.Child("visibility");
            bool On(string part, bool otherwise) => marks != null && (visibility.Get(part) is { } v ? v is "1" or "true" : otherwise);
            var kind = series.Child("layoutPr").Child("parentLabelLayout").Get("val") ?? "none";
            var seriesName = series.Child("tx").Child("txData").Child("v")?.InnerText ?? "";
            var white = Color.White;
            Action? group = null;
            const double margin = 3.8;

            void Place(ModernChart.Node node, int color, bool isTop, double l, double t, double w, double h)
            {
                var edge = (white, 1.5, (double[]?)null);
                if (node.Children.Count > 0)
                {
                    double head = HeightOf(style, node.Name) + L(6.6);
                    if (isTop && marks != null && kind == "banner" && head < h)
                    {
                        Shape(null, Outline.Rectangle(l, t, w, head), l, t, w, head, Color.FromArgb(0xA6, 0xA6, 0xA6), edge);
                        PutOn(Shorten(node.Name, style, wide => wide <= w - L(2 * margin)), style, l + L(margin), t + L(2.74) + AscentOf(node.Name, style), 0);
                        (t, h) = (t + head, h - head);
                    }
                    else if (isTop && marks != null && kind == "overlapping" && h >= L(37.6)) group = () => Group(node.Name, l, t, w);
                    foreach (var (child, cl, ct, cw, ch) in ModernChart.Squarify(node.Children, l, t, w, h)) Place(child, color, false, cl, ct, cw, ch);
                    return;
                }
                Shape(shapes[node], Outline.Rectangle(l, t, w, h), l, t, w, h, ModernColor(color), edge);
                var text = string.Join(marks.Child("separator")?.InnerText ?? ", ", new[] { On("seriesName", false) ? seriesName : "", On("categoryName", true) ? node.Name : "", On("value", false) ? node.Text : "" }.Where(p => p.Length > 0));
                // The next cells cover what does not fit into this one.
                group?.Invoke();
                group = null;
                if (text.Length > 0) Leaf(text, l, t, w, h);
            }
            void Lines(List<string> lines, double l, double w, double first, bool isLeft = false)
            {
                double widest = lines.Max(p => WidthOf(p, style)), from = lines.Count == 1 && widest <= w - L(2 * margin) + L(0.1) ? l + L(margin) : l + Math.Min(L(margin), (w - widest) / 2);
                for (int i = 0; i < lines.Count; i++) PutOn(lines[i], style, isLeft ? from : from + widest / 2, first + i * HeightOf(style, lines[0]) * RowPitch, isLeft ? 0 : 0.5);
            }
            void Group(string text, double l, double t, double w) => Lines(Wrap(text, style, w - L(2 * margin)), l, w, t + L(2.74) + AscentOf(text, style));
            void Leaf(string text, double l, double t, double w, double h)
            {
                double room = w - L(2 * margin), line = HeightOf(style, text), pitch = line * RowPitch, below = line - AscentOf(text, style);
                if (h < L(9.5)) return;
                var lines = Wrap(text, style, room);
                int fitting = Math.Max(1, (int)Math.Floor((h - L(2 * margin - 0.8)) / pitch));
                bool isCut = lines.Count > fitting;
                if (isCut)
                {
                    // What does not fit is left out, with a mark if that fits.
                    var rest = string.Concat(lines.Skip(fitting - 1).Select((p, i) => i == 0 ? p : " " + p));
                    var marked = Shorten(rest, style, wide => wide <= room + L(0.4), isCut: true);
                    if (marked.Length > 1) lines[fitting - 1] = marked;
                    lines.RemoveRange(fitting, lines.Count - fitting);
                }
                double last = Math.Min(L(margin) + below, h / 2 - pitch * lines.Count / 2 + below);
                if (isCut) last = h / 2 - pitch * lines.Count / 2 + below;
                double wide = lines.Max(p => WidthOf(p, style));
                Lines(lines, isCut ? l + (w - wide) / 2 - L(margin) : l, isCut ? wide + L(2 * margin) : w, t + h - last - (lines.Count - 1) * pitch, isCut);
            }
            foreach (var (node, l, t, w, h) in ModernChart.Squarify(groups, left, top, right - left, bottom - top)) Place(node, groups.IndexOf(node), true, l, t, w, h);
        }

        /// <summary>Cut a text off, with a mark at the end, until it fits.</summary>
        private string Shorten(string text, TextStyle style, Func<double, bool> fits, bool isCut = false)
        {
            if (!isCut && fits(WidthOf(text, style))) return text;
            for (int length = text.Length; length > 0; length--) if (fits(WidthOf(text[..length].TrimEnd() + "…", style))) return text[..length].TrimEnd() + "…";
            return isCut ? "" : "…";
        }

        /// <summary>Break a text at spaces, and inside of words that are too long.</summary>
        private List<string> Wrap(string text, TextStyle style, double room)
        {
            var result = new List<string>();
            var line = "";
            foreach (var word in text.Split(' '))
            {
                var next = line.Length == 0 ? word : line + " " + word;
                if (WidthOf(next, style) <= room) { line = next; continue; }
                if (line.Length > 0) result.Add(line);
                line = "";
                foreach (char c in word)
                {
                    if (line.Length > 0 && c is not (',' or '.' or '、' or '。') && !char.IsLowSurrogate(c) && WidthOf(line + c, style) > room) { result.Add(line); line = ""; }
                    line += c;
                }
            }
            if (line.Length > 0) result.Add(line);
            return result;
        }
    }
}
