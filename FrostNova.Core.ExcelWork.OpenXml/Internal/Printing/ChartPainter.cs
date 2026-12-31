using System.Drawing;
using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal.Calculation;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>Draws a chart: columns, bars, lines, areas, pies, rings, points, bubbles and radars, alone or combined.</summary>
    internal sealed partial class ChartPainter(SheetPrinter owner, PrintPage page, OpenXmlPart part, double x, double y, double width, double height, double scale, string name)
    {
        // Files of Excel 2010 and later carry a second style, with other defaults for lines and titles.
        private readonly bool _isModern = part.RootElement?.ChildElements.Any(e => e is AlternateContent && e.Descendants().Any(d => d.LocalName == "style")) == true;

        private Color Automatic => owner.IsLibreOffice ? Color.FromArgb(0x8B, 0x8B, 0x8B) : _isModern ? Color.FromArgb(0x89, 0x89, 0x89) : Color.Black;

        private sealed class Series
        {
            public required OpenXmlCompositeElement Element;
            public required OpenXmlCompositeElement Group;
            public int Index;
            public string Name = "";
            public string[] Categories = [];
            public double?[] X = [], Values = [], Sizes = [];
            public string Format = "General";
            public Color Color;
            public (Color color, double width, double[]? dashes)? Line;
            public bool HasFill = true;
            public string Kind = "";
            public Axis? Category, Value;
            // Where the bars or areas of a stack begin.
            public double[] From = [], To = [];
        }

        private sealed class Axis
        {
            public required OpenXmlCompositeElement Element;
            public bool IsCategory, IsHidden, IsReversed, IsVertical, IsOpposite, IsLogarithmic;
            public double Min, Max, Step;
            public string Format = "General";
            public string[] Labels = [];
            public bool IsBetween = true;
            public double Size, TitleAt;
        }

        private readonly record struct TextStyle(string? Latin, string? EastAsian, double Size, bool Bold, bool Italic, Color Color);

        private double L(double points) => points * scale;

        public void Draw()
        {
            if (part is ExtendedChartPart { ChartSpace: { } newer }) { DrawModern(newer); return; }
            var space = part.RootElement as C.ChartSpace;
            var chart = space?.GetFirstChild<C.Chart>();
            if (space == null || chart?.PlotArea is not { } plot) return;
            var root = Style(space.GetFirstChild<C.TextProperties>(), new TextStyle("+mn-lt", "+mn-ea", 10, false, false, Color.Black));

            var frame = Outline.Rectangle(x, y, width, height);
            if (space.GetFirstChild<C.RoundedCorners>()?.Val?.Value == true) frame = Outline.RoundRectangle(x, y, width, height, L(8), L(8));
            var properties = space.GetFirstChild<C.ShapeProperties>();
            if (properties == null) owner.Paint(page, frame, ([(0, Color.White)], 0), _isLibre ? (Color.FromArgb(0xD9, 0xD9, 0xD9), 0.75, null) : (Color.Black, 0.14, null), x, y, width, height);
            else Paint(properties, frame, x, y, width, height);

            var groups = plot.ChildElements.OfType<OpenXmlCompositeElement>().Where(e => e.LocalName.EndsWith("Chart")).ToList();
            var axes = plot.ChildElements.OfType<OpenXmlCompositeElement>().Where(e => e.LocalName is "catAx" or "valAx" or "dateAx" or "serAx").ToDictionary(e => Attribute(e, "axId") ?? "", MakeAxis);
            var all = new List<Series>();
            foreach (var group in groups)
            {
                var kind = group.LocalName switch
                {
                    "barChart" or "bar3DChart" => Attribute(group, "barDir") == "bar" ? "bar" : "col",
                    "lineChart" or "line3DChart" or "stockChart" => "line", "areaChart" or "area3DChart" => "area", "pieChart" or "pie3DChart" or "ofPieChart" => "pie",
                    "doughnutChart" => "ring", "scatterChart" => "scatter", "bubbleChart" => "bubble", "radarChart" => "radar", _ => "",
                };
                if (kind == "") { owner.Omit($"The chart '{name}' contains a part of a kind that is not printed ({group.LocalName})."); continue; }
                if (group.LocalName.Contains("3D")) owner.Omit($"The chart '{name}' is drawn flat instead of three-dimensional.");
                if (group.LocalName is "stockChart" or "ofPieChart") owner.Omit($"The chart '{name}' is drawn in a simpler way ({group.LocalName}).");
                var own = group.Elements<C.AxisId>().Select(a => axes.GetValueOrDefault(a.Val?.Value.ToString(CultureInfo.InvariantCulture) ?? "")).OfType<Axis>().ToList();
                var added = group.ChildElements.OfType<OpenXmlCompositeElement>().Where(e => e.LocalName == "ser").Select(e => MakeSeries(e, group, kind)).ToList();
                foreach (var s in added)
                {
                    s.Category = own.FirstOrDefault(a => a.IsCategory) ?? own.FirstOrDefault();
                    s.Value = own.LastOrDefault(a => !a.IsCategory);
                }
                Stack(added, Attribute(group, "grouping") ?? "standard");
                all.AddRange(added);
            }
            if (all.Count == 0) return;

            // From the outside to the inside: title, legend, axes, plot.
            double left = x + L(6.6), top = y + L(11), right = x + width - L(10.6), bottom = y + height - L(8);
            if (_isLibre) (left, top, right, bottom) = (x + EdgeX, y + EdgeY, x + width - EdgeX, y + height - EdgeY);
            DrawTitle(chart, all, root, ref top);
            DrawLegend(chart, all, root, ref left, ref top, ref right, ref bottom);
            bool isRound = all.All(s => s.Kind is "pie" or "ring");
            var inner = plot.GetFirstChild<C.Layout>()?.GetFirstChild<C.ManualLayout>();
            if (isRound)
            {
                if (inner != null) (left, top, right, bottom) = Place(inner, left, top, right, bottom);
                double size = Math.Min(right - left, bottom - top) - (inner != null ? 0 : L(_isLibre ? 13.2 : 4));
                DrawRound(all, (left + right) / 2, (top + bottom) / 2, size / 2, root);
                return;
            }
            var used = axes.Values.Where(a => all.Any(s => s.Category == a || s.Value == a)).ToList();
            if (all.All(s => s.Kind == "radar"))
            {
                DrawRadar(all, root, left, top, right, bottom);
                return;
            }
            // The scale depends on the length of the axis, and the length on the labels of the scale.
            var edges = (left, top, right, bottom);
            var (wide, high) = (width * 0.8, height * 0.75);
            for (int i = 0; i < 3; i++)
            {
                foreach (var axis in used) Scale(axis, all, (axis.IsVertical ? high : wide) / scale, Style(axis.Element.GetFirstChild<C.TextProperties>(), root));
                (left, top, right, bottom) = edges;
                if (_isLibre) LibreLayOut(used, root, inner, ref left, ref top, ref right, ref bottom);
                else LayOut(used, all, root, inner, ref left, ref top, ref right, ref bottom);
                (wide, high) = (right - left, bottom - top);
            }
            if (right - left < L(5) || bottom - top < L(5)) return;
            if (plot.GetFirstChild<C.ShapeProperties>() is { } background) Paint(background, Outline.Rectangle(left, top, right - left, bottom - top), left, top, right - left, bottom - top);
            foreach (var axis in used) DrawGrid(axis, left, top, right, bottom);
            foreach (var kind in new[] { "area", "col", "bar", "line", "scatter", "bubble" })
            {
                foreach (var set in all.Where(s => s.Kind == kind).GroupBy(s => s.Group)) DrawSeries(kind, set.ToList(), left, top, right, bottom);
            }
            foreach (var axis in used) DrawAxis(axis, used, root, left, top, right, bottom);
            foreach (var s in all) DrawLabels(s, all, root, left, top, right, bottom);
        }

        #region reading

        private static string? Attribute(OpenXmlElement? element, string child)
            => element?.ChildElements.FirstOrDefault(e => e.LocalName == child)?.GetAttributes().FirstOrDefault(a => a.LocalName == "val").Value;

        private static double? Number(OpenXmlElement? element, string child)
            => double.TryParse(Attribute(element, child), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

        // An element without a value means yes.
        private static bool IsOn(OpenXmlElement? element, string child)
            => element?.ChildElements.FirstOrDefault(e => e.LocalName == child) is { } e && (e.GetAttributes().FirstOrDefault(a => a.LocalName == "val").Value ?? "1") is "1" or "true";

        // Excel draws curves when a line does not say otherwise.
        private static bool IsSmooth(OpenXmlElement series) => series.ChildElements.All(e => e.LocalName != "smooth") ? series is C.LineChartSeries or C.ScatterChartSeries : IsOn(series, "smooth");

        private Axis MakeAxis(OpenXmlCompositeElement element) => new()
        {
            Element = element,
            IsCategory = element.LocalName is "catAx" or "dateAx" or "serAx",
            IsHidden = IsOn(element, "delete"),
            IsReversed = Attribute(element.GetFirstChild<C.Scaling>(), "orientation") == "maxMin",
            IsVertical = Attribute(element, "axPos") is "l" or "r",
            IsOpposite = Attribute(element, "axPos") is "r" or "t",
            IsLogarithmic = Number(element.GetFirstChild<C.Scaling>(), "logBase") != null,
        };

        private Series MakeSeries(OpenXmlCompositeElement e, OpenXmlCompositeElement group, string kind)
        {
            var s = new Series { Element = e, Group = group, Kind = kind, Index = (int)(Number(e, "idx") ?? 0) };
            OpenXmlElement? Child(string child) => e.ChildElements.FirstOrDefault(c => c.LocalName == child);
            s.Name = string.Join(" ", Read(Child("tx"), out _).Select(v => v?.ToString() ?? ""));
            var categories = Read(Child("cat") ?? Child("xVal"), out var format);
            s.Categories = categories.Select(v => v switch { double d => DisplayText.Shown(d, format, owner.Sheet.Book.Uses1904).text.Replace(Typesetter.Filler.ToString(), "").Replace(Typesetter.Gap, ' ').Trim(), null => "", _ => v.ToString()! }).ToArray();
            s.X = categories.Select(v => v as double?).ToArray();
            s.Values = Read(Child("val") ?? Child("yVal"), out s.Format).Select(v => v as double?).ToArray();
            s.Sizes = Read(Child("bubbleSize"), out _).Select(v => v as double?).ToArray();
            if (s.X.All(v => v == null)) s.X = Enumerable.Range(1, s.Values.Length).Select(i => (double?)i).ToArray();
            var properties = e.GetFirstChild<C.ChartShapeProperties>() as OpenXmlCompositeElement;
            s.Color = ColorOf(s.Index);
            var fill = owner.FillOf(properties);
            bool isLine = kind is "line" or "scatter" or "radar";
            if (!isLine && fill is { } f) s.Color = f.stops[0].color;
            if (!isLine && properties?.GetFirstChild<A.NoFill>() != null) s.HasFill = false;
            var outline = properties?.GetFirstChild<A.Outline>();
            if (isLine)
            {
                s.Line = outline?.GetFirstChild<A.NoFill>() != null ? null : outline == null ? (s.Color, 1.5, null) : owner.LineOf(outline) ?? (s.Color, (outline.Width?.Value ?? 19050) / 12700.0, null);
                if (s.Line is { } l) s.Color = l.color;
            }
            else s.Line = owner.LineOf(outline);
            return s;
        }

        /// <summary>The colors of the theme in turn, then darker and lighter ones.</summary>
        private Color ColorOf(int index)
        {
            var color = owner.Sheet.Book.Styles.Theme.ElementAtOrDefault(4 + index % 6);
            return (index / 6 % 4) switch { 1 => StyleStore.Tint(color, -0.4), 2 => StyleStore.Tint(color, 0.4), 3 => StyleStore.Tint(color, -0.2), _ => color };
        }

        private object? ValueAt(SheetContext sheet, int row, int column, ref string format, ref bool isFormatKnown)
        {
            if (sheet.FindCell(row, column) is not { } cell) return null;
            object? value = null;
            try { value = cell.CellFormula == null || cell.CellValue != null ? sheet.RawValue(cell) : owner.Calculator.CellValue(sheet, row, column, 0); }
            catch (UnsupportedFormulaException e) { owner.Omit($"The chart '{name}' lacks a value: {e.Message}"); }
            if (value is double && !isFormatKnown) (format, isFormatKnown) = (sheet.Book.Styles.Read(sheet.StyleOf(cell)).Format, true);
            return value is ExcelError ? null : value;
        }

        /// <summary>The values a part of a series refers to: the current ones of the cells, or else those stored in the chart.</summary>
        private List<object?> Read(OpenXmlElement? element, out string format)
        {
            format = element?.Descendants<C.FormatCode>().FirstOrDefault()?.Text ?? "General";
            var result = new List<object?>();
            if (element == null) return result;
            var formula = element.Descendants<C.Formula>().FirstOrDefault()?.Text;
            int split = formula?.LastIndexOf('!') ?? -1;
            if (split > 0 && !formula!.Contains(',') && owner.Sheet.Book.Find(formula[..split].Trim('\'').Replace("''", "'")) is { } sheet && FormulaRef.TryParse(formula.Substring(split + 1), out var reference) && reference.Area.Row2 - reference.Area.Row1 < 100_000 && reference.Area.Column2 - reference.Area.Column1 < 20_000)
            {
                var area = reference.Area;
                // Several rows of categories are levels; the innermost one is shown.
                if (element.LocalName is "cat" && area.Row2 > area.Row1 && area.Column2 > area.Column1) area = area.Row2 - area.Row1 >= area.Column2 - area.Column1 ? area with { Column1 = area.Column2 } : area with { Row1 = area.Row2 };
                bool showsHidden = part.RootElement?.GetFirstChild<C.Chart>()?.PlotVisibleOnly?.Val?.Value == false;
                bool isFormatKnown = false;
                for (int r = area.Row1; r <= area.Row2; r++)
                {
                    if (!showsHidden && sheet.FindRow(r)?.Hidden?.Value == true) continue;
                    for (int c = area.Column1; c <= area.Column2; c++)
                    {
                        if (!showsHidden && sheet.FindColumn(c)?.Hidden?.Value == true) continue;
                        result.Add(ValueAt(sheet, r, c, ref format, ref isFormatKnown));
                    }
                }
                return result;
            }
            if (element.Descendants<C.PointCount>().FirstOrDefault()?.Val?.Value is { } count)
            {
                result.AddRange(new object?[Math.Min(count, 1_000_000)]);
                var points = (element.Descendants<C.Level>().FirstOrDefault() as OpenXmlElement ?? element).Descendants().Where(p => p is C.StringPoint or C.NumericPoint);
                foreach (var p in points)
                {
                    int i = int.TryParse(p.GetAttributes().FirstOrDefault(a => a.LocalName == "idx").Value, out int n) ? n : 0;
                    var text = p.GetFirstChild<C.NumericValue>()?.Text;
                    if (i < result.Count) result[i] = p is C.NumericPoint && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : text;
                }
            }
            else if (element.GetFirstChild<C.NumericValue>()?.Text is { } plain) result.Add(plain);
            return result;
        }

        private TextStyle Style(OpenXmlElement? text, TextStyle fallback)
        {
            var run = text?.Descendants<A.RunProperties>().FirstOrDefault() as A.TextCharacterPropertiesType;
            foreach (var p in new[] { text?.Descendants<A.DefaultRunProperties>().FirstOrDefault(), run })
            {
                if (p == null) continue;
                fallback = new(p.GetFirstChild<A.LatinFont>()?.Typeface?.Value ?? fallback.Latin, p.GetFirstChild<A.EastAsianFont>()?.Typeface?.Value ?? fallback.EastAsian, p.FontSize?.Value / 100.0 ?? fallback.Size, p.Bold?.Value ?? fallback.Bold, p.Italic?.Value ?? fallback.Italic, owner.ColorOf(p.GetFirstChild<A.SolidFill>()) ?? fallback.Color);
            }
            return fallback;
        }

        /// <summary>The format of a title. A text without any defaults of its own does not take over those of the chart.</summary>
        private TextStyle TitleStyle(C.Title? title, TextStyle root, TextStyle style)
            => title?.ChartText?.RichText is not { } rich ? style
                : Style(rich, rich.Descendants<A.DefaultRunProperties>().Any() ? _isModern ? style : root with { Bold = true } : new TextStyle("Arial", "MS Gothic", 18, false, false, Color.Black));

        #endregion

        #region scale

        private static void Stack(List<Series> series, string grouping)
        {
            int count = series.Count == 0 ? 0 : series.Max(s => s.Values.Length);
            double[] up = new double[count], down = new double[count], total = new double[count];
            foreach (var s in series) for (int i = 0; i < s.Values.Length; i++) total[i] += Math.Abs(s.Values[i] ?? 0);
            foreach (var s in series)
            {
                (s.From, s.To) = (new double[s.Values.Length], new double[s.Values.Length]);
                for (int i = 0; i < s.Values.Length; i++)
                {
                    double value = s.Values[i] ?? 0;
                    if (grouping == "percentStacked") value = total[i] > 0 ? value / total[i] : 0;
                    if (grouping is "stacked" or "percentStacked")
                    {
                        var sums = value < 0 ? down : up;
                        s.From[i] = sums[i];
                        sums[i] += value;
                        s.To[i] = sums[i];
                    }
                    else s.To[i] = value;
                }
            }
        }

        private void Scale(Axis axis, List<Series> all, double length, TextStyle style)
        {
            double size = style.Size;
            var own = all.Where(s => s.Category == axis || s.Value == axis).ToList();
            var format = axis.Element.GetFirstChild<C.NumberingFormat>();
            if (axis.IsCategory)
            {
                axis.Labels = own.Select(s => s.Categories).OrderByDescending(c => c.Length).First();
                int count = own.Max(s => s.Values.Length);
                if (axis.Labels.Length < count) axis.Labels = axis.Labels.Concat(Enumerable.Range(axis.Labels.Length + 1, count - axis.Labels.Length).Select(i => i.ToString(CultureInfo.InvariantCulture))).ToArray();
                // Whether the points are in the middle of their section or on the ticks is a setting of the other axis.
                axis.IsBetween = !own.Any(s => Attribute(s.Value?.Element, "crossBetween") == "midCat") || own.Any(s => s.Kind is "col" or "bar");
                (axis.Min, axis.Max, axis.Step) = (0, Math.Max(1, axis.IsBetween ? count : count - 1), 1);
                return;
            }
            bool isX = own.Any(s => s.Category == axis);
            var values = own.SelectMany(s => isX ? s.X.OfType<double>() : s.Kind is "scatter" or "bubble" ? s.Values.OfType<double>() : s.Values.Select((v, i) => (v, i)).Where(p => p.v != null).Select(p => s.To[p.i])).ToList();
            bool isPercent = own.Any(s => Attribute(s.Group, "grouping") == "percentStacked");
            axis.Format = format?.SourceLinked?.Value != true && format?.FormatCode?.Value is { } code ? code : isPercent ? "0%" : isX ? "General" : own[0].Format;
            double low = values.Count > 0 ? values.Min() : 0, high = values.Count > 0 ? values.Max() : 1;
            var scaling = axis.Element.GetFirstChild<C.Scaling>();
            double? min = Number(scaling, "min"), max = Number(scaling, "max"), step = Number(axis.Element, "majorUnit");
            if (axis.IsLogarithmic)
            {
                (axis.Min, axis.Max, axis.Step) = (min is > 0 ? Math.Floor(Math.Log10(min.Value)) : Math.Floor(Math.Log10(Math.Max(1e-9, Math.Min(1, low)))), max is > 0 ? Math.Ceiling(Math.Log10(max.Value)) : Math.Ceiling(Math.Log10(Math.Max(10, high))), 1);
                return;
            }
            if (_isLibre)
            {
                if (isPercent && format?.FormatCode?.Value is { } shown) axis.Format = shown;
                if (isPercent) (min, max) = (min ?? (low < 0 ? -1 : 0), max ?? 1);
                LibreScale(axis, low, high, min, max, step, !isX, own.Any(s => s.Kind is "col" or "bar" or "area"), own.All(s => s.Kind == "radar"), LibreSteps(axis, style, length));
                return;
            }
            // The scale starts at zero unless all values are close together far away from it.
            double from = low >= 0 ? high > 0 && (high - low) / high < 0.16667 && !own.Any(s => s.Kind is "col" or "bar" or "area") ? low - (high - low) / 2 : 0 : low - (high - low) * 0.05;
            double to = high <= 0 ? low < 0 && (high - low) / -low < 0.16667 ? high + (high - low) / 2 : 0 : isPercent ? 1 : own.All(s => s.Kind == "radar") ? high : high + (high - Math.Min(from, low)) * 0.05;
            if (isPercent && low < 0) from = -1;
            // The smallest round step that leaves enough room for the labels, and at most ten steps.
            Choose(axis, from, to, min, max, step, Math.Clamp(length / (axis.IsVertical ? Math.Max(size, 1.9 * size - 5.5) : 3.33 * size), 1, 10));
        }

        /// <summary>Choose round ends and steps for a scale.</summary>
        private static void Choose(Axis axis, double from, double to, double? min, double? max, double? step, double count)
        {
            from = min ?? from;
            to = max ?? to;
            if (to <= from) to = from + 1;
            if (step is not > 0)
            {
                double power = Math.Pow(10, Math.Floor(Math.Log10((to - from) / count)));
                double Steps(double s) => (max ?? Math.Ceiling(to / s - 1e-9) * s) / s - (min ?? Math.Floor(from / s + 1e-9) * s) / s;
                step = new[] { 1.0, 2, 5, 10, 20, 50 }.Select(m => m * power).FirstOrDefault(s => Steps(s) <= count + 1e-9, 100 * power);
            }
            axis.Step = step.Value;
            axis.Min = min ?? Math.Floor(from / axis.Step + 1e-9) * axis.Step;
            axis.Max = max ?? Math.Ceiling(to / axis.Step - 1e-9) * axis.Step;
            if ((axis.Max - axis.Min) / axis.Step > 1000) axis.Step = (axis.Max - axis.Min) / 10;
        }

        private double Position(Axis axis, double value, double left, double top, double right, double bottom)
        {
            if (axis.IsLogarithmic) value = Math.Log10(Math.Max(1e-300, value));
            double share = (value - axis.Min) / (axis.Max - axis.Min);
            if (axis.IsReversed) share = 1 - share;
            return axis.IsVertical ? bottom - (bottom - top) * share : left + (right - left) * share;
        }

        /// <summary>The numbers at the ticks of a value axis.</summary>
        private static IEnumerable<double> Ticks(Axis axis)
        {
            int count = (int)Math.Floor((axis.Max - axis.Min) / axis.Step + 1e-6);
            for (int i = 0; i <= count; i++) yield return axis.IsLogarithmic ? Math.Pow(10, axis.Min + i) : Math.Round(axis.Min + i * axis.Step, 12);
        }

        private string Label(Axis axis, double value) => Shown(value, axis.Format);

        private string Shown(double value, string format) => DisplayText.Shown(value, format, owner.Sheet.Book.Uses1904).text.Replace(Typesetter.Filler.ToString(), "").Replace(Typesetter.Gap, ' ').Trim();

        #endregion

        #region layout

        private (double left, double top, double right, double bottom) Place(C.ManualLayout layout, double left, double top, double right, double bottom)
        {
            double l = Number(layout, "x") is { } lx ? x + width * lx : left, t = Number(layout, "y") is { } ly ? y + height * ly : top;
            double r = Number(layout, "w") is { } lw ? l + width * lw : right, b = Number(layout, "h") is { } lh ? t + height * lh : bottom;
            return (l, t, r, b);
        }

        private void DrawTitle(C.Chart chart, List<Series> all, TextStyle root, ref double top)
        {
            var title = chart.Title;
            if (title == null && (chart.AutoTitleDeleted?.Val?.Value == true || all.Count != 1 || all[0].Name.Length == 0)) return;
            var style = Style(title?.GetFirstChild<C.TextProperties>(), root with { Size = root.Size * 1.8, Bold = true });
            var paragraphs = title?.ChartText?.RichText?.Elements<A.Paragraph>().ToList();
            style = TitleStyle(title, root, style);
            var lines = paragraphs?.Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text))).ToList() ?? [.. Read(title?.ChartText, out _).Select(v => v?.ToString() ?? "")];
            if (lines.Count == 0 || lines.All(l => l.Length == 0)) lines = [all[0].Name];
            if (_isLibre && title?.GetFirstChild<C.Layout>()?.GetFirstChild<C.ManualLayout>() == null) { LibreTitle(lines, style, IsOn(title, "overlay"), ref top); return; }
            double line = lines.Max(l => HeightOf(style, l)), at = y + L(8.2), left = x + width / 2;
            if (title?.GetFirstChild<C.Layout>()?.GetFirstChild<C.ManualLayout>() is { } layout)
            {
                double wide = lines.Max(l => WidthOf(l, style));
                (left, at) = (x + width * (Number(layout, "x") ?? 0.5) + wide / 2 + L(7), y + height * (Number(layout, "y") ?? 0) + L(3.6));
            }
            foreach (var text in lines) { Put(text, style, left, at + line / 2, 0.5); at += line; }
            if (!IsOn(title, "overlay")) top = Math.Max(top, y + L(20.1) + line * lines.Count);
        }

        private void DrawLegend(C.Chart chart, List<Series> all, TextStyle root, ref double left, ref double top, ref double right, ref double bottom)
        {
            if (chart.Legend is not { } legend) return;
            var style = Style(legend.GetFirstChild<C.TextProperties>(), root);
            var hidden = legend.Elements<C.LegendEntry>().Where(e => IsOn(e, "delete")).Select(e => (int)(Number(e, "idx") ?? -1)).ToHashSet();
            var entries = new List<(string text, Series series, int point)>();
            if (all[0].Kind is "pie" or "ring") for (int i = 0; i < all[0].Values.Length; i++) entries.Add((i < all[0].Categories.Length ? all[0].Categories[i] : (i + 1).ToString(CultureInfo.InvariantCulture), all[0], i));
            else foreach (var s in all) entries.Add((s.Name.Length > 0 ? s.Name : _isLibre ? LibreName(s) : $"系列{s.Index + 1}", s, -1));
            entries = entries.Where((_, i) => !hidden.Contains(i)).ToList();
            if (entries.Count == 0) return;
            var position = Attribute(legend, "legendPos") ?? "r";
            bool isSide = position is "r" or "l" or "tr";
            // Stacks are listed as they are seen, from the top.
            if (all.All(s => s.Kind == "bar" && Attribute(s.Group, "grouping") is not ("stacked" or "percentStacked"))) entries.Reverse();
            if (isSide && all.All(s => s.Kind is "col" && Attribute(s.Group, "grouping") is "stacked" or "percentStacked")) entries.Reverse();
            bool hasLines = entries.Any(e => e.series.Kind is "line" or "radar" || e.series.Kind == "scatter" && e.series.Line != null);
            double line = HeightOf(style), key = hasLines ? L(19.2) : L(5.5), gap = L(2.2);
            double wide = entries.Max(e => WidthOf(e.text, style)) + key + gap;
            var manual = legend.GetFirstChild<C.Layout>()?.GetFirstChild<C.ManualLayout>();
            bool overlays = IsOn(legend, "overlay");
            if (_isLibre) { LibreLegend(entries, style, position, manual, overlays, ref left, ref top, ref right, ref bottom); return; }
            if (isSide)
            {
                double step = line * 1.08, total = step * entries.Count, lx = position == "l" ? left : right - wide, ly = position == "tr" ? top : (y + (top - L(11) > y ? top - L(11) : y) + y + height) / 2;
                ly = position == "tr" ? top : ((top > y + L(12) ? top - L(11.9) : y) + y + height) / 2 - total / 2;
                if (manual != null) (lx, ly, _, _) = Place(manual, lx, ly, 0, 0);
                foreach (var (text, series, point) in entries)
                {
                    Key(series, point, lx, ly + step / 2, key);
                    Put(text, style, lx + key + gap, ly + step / 2, 0);
                    ly += step;
                }
                if (!overlays && position == "l") left += wide + L(12);
                else if (!overlays) right -= wide + L(15.7);
                return;
            }
            var widths = entries.Select(e => WidthOf(e.text, style) + key + gap + L(8.5)).ToList();
            var rows = new List<List<int>> { new() };
            double used = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                if (used + widths[i] > width * 0.9 && rows[^1].Count > 0) { rows.Add(new()); used = 0; }
                rows[^1].Add(i);
                used += widths[i];
            }
            double at = position == "t" ? top : bottom - line * rows.Count - L(1.5);
            if (manual != null) at = y + height * (Number(manual, "y") ?? 0);
            if (!overlays && position == "t") top += line * rows.Count + L(6);
            else if (!overlays) bottom -= line * rows.Count + L(7.4);
            foreach (var row in rows)
            {
                double px = x + (width - row.Sum(i => widths[i]) + L(8.5)) / 2;
                if (manual != null) px = x + width * (Number(manual, "x") ?? 0);
                foreach (int i in row)
                {
                    Key(entries[i].series, entries[i].point, px, at + line / 2, key);
                    Put(entries[i].text, style, px + key + gap, at + line / 2 + L(0.26 * style.Size), 0);
                    px += widths[i];
                }
                at += line;
            }
        }

        private void Key(Series series, int point, double left, double middle, double wide)
        {
            if (series.Kind is "line" or "scatter" or "radar")
            {
                if (series.Line is { } line) page.Line(left, middle, left + wide, middle, L(line.width), Tone(line.color), line.dashes?.Select(L).ToArray());
                Marker(series, left + wide / 2, middle, isKey: true);
                return;
            }
            double size = _isLibre ? Math.Min(wide, L(6)) : L(5.5);
            Paint(PointProperties(series, point), Outline.Rectangle(left, middle - size / 2, wide, size), left, middle, size, size, point < 0 ? series.Color : PointColor(series, point), series);
        }

        private void LayOut(List<Axis> axes, List<Series> all, TextStyle root, C.ManualLayout? manual, ref double left, ref double top, ref double right, ref double bottom)
        {
            bool isInner = manual != null && Attribute(manual, "layoutTarget") == "inner";
            if (manual != null) (left, top, right, bottom) = Place(manual, left, top, right, bottom);
            foreach (var axis in axes)
            {
                var style = Style(axis.Element.GetFirstChild<C.TextProperties>(), root);
                bool hasLabels = !axis.IsHidden && Attribute(axis.Element, "tickLblPos") != "none";
                double size = 0;
                if (hasLabels) size = axis.IsVertical ? (axis.IsCategory ? axis.Labels.DefaultIfEmpty("").Max(l => WidthOf(l, style)) : Ticks(axis).Max(t => WidthOf(Label(axis, t), style))) + L(9.5) : (axis.IsCategory ? axis.Labels.DefaultIfEmpty("0").Max(l => HeightOf(style, l)) : HeightOf(style, "0")) + L(4.8);
                if (hasLabels && axis.IsCategory && !axis.IsVertical && IsTilted(axis, style, right - left - L(25))) size = Math.Min(height * 0.4, axis.Labels.Max(l => WidthOf(l, style)) * 0.7071 + HeightOf(style));
                axis.Size = size;
                if (axis.Element.GetFirstChild<C.Title>() is { } title && !axis.IsHidden) size += HeightOf(TitleStyle(title, root, Style(title.GetFirstChild<C.TextProperties>(), root with { Bold = true }))) * 1.3;
                if (isInner) continue;
                if (axis.IsVertical && axis.IsOpposite) right -= size;
                else if (axis.IsVertical) left += size;
                else if (axis.IsOpposite) top += size;
                else bottom -= size;
            }
            if (isInner) return;
            // Half a label stands out at the ends.
            if (axes.FirstOrDefault(a => !a.IsVertical && !a.IsCategory && !a.IsHidden) is { } across) right -= L(7.5);
            if (axes.FirstOrDefault(a => a.IsVertical && !a.IsHidden) is null) left += L(4);
        }

        private bool IsTilted(Axis axis, TextStyle style, double wide)
            => axis.Labels.Length > 1 && axis.Labels.Max(l => WidthOf(l, style)) > wide / axis.Labels.Length * 1.9 && axis.Labels.Length <= 60;

        #endregion

        #region drawing

        private Color Tone(Color color) => owner.IsMonochrome ? Color.Black : color;

        private void Paint(OpenXmlElement? properties, Outline outline, double left, double top, double w, double h, Color? automatic = null, Series? series = null)
        {
            var fill = properties?.GetFirstChild<A.NoFill>() != null || series is { HasFill: false } && properties?.GetFirstChild<A.SolidFill>() == null ? null : owner.FillOf(properties) ?? (automatic is { } c ? ([(0, c)], 0) : null);
            var line = owner.LineOf(properties?.GetFirstChild<A.Outline>()) ?? (properties?.GetFirstChild<A.Outline>() == null ? series?.Line : null);
            owner.Paint(page, outline, fill, line, left, top, w, h);
        }

        private static OpenXmlElement? PointProperties(Series series, int point)
            => series.Element.ChildElements.FirstOrDefault(e => e.LocalName == "dPt" && Number(e, "idx") == point)?.GetFirstChild<C.ChartShapeProperties>() ?? series.Element.GetFirstChild<C.ChartShapeProperties>() as OpenXmlElement;

        private Color PointColor(Series series, int point)
        {
            var own = series.Element.ChildElements.FirstOrDefault(e => e.LocalName == "dPt" && Number(e, "idx") == point)?.GetFirstChild<C.ChartShapeProperties>();
            if (owner.FillOf(own) is { } fill) return fill.stops[0].color;
            return IsOn(series.Group, "varyColors") && series.Kind is "pie" or "ring" ? ColorOf(point) : series.Color;
        }

        // In the newer charts the mark of a cut text belongs to the western font.
        private List<StyledText> Split(string text, TextStyle style) => owner.Split(text, style.Latin, part is ExtendedChartPart && text.EndsWith('…') && !text.Any(c => c >= 0x2E80) ? style.Latin ?? "+mn-lt" : style.EastAsian, new TextFormat("", style.Size, style.Bold, style.Italic, Tone(style.Color)));

        private double WidthOf(string text, TextStyle style) => text.Length == 0 ? 0 : text.Split('\n').Max(l => Compose(l, style).Width);
        private double HeightOf(TextStyle style, string text = "0あ") => owner.Type.Lines(Split(text.Length == 0 ? "0" : text, style))[0].Height;

        /// <summary>Write a line around a height, starting, centered or ending at a position.</summary>
        private void Put(string text, TextStyle style, double at, double middle, double share, double angle = 0)
        {
            if (text.Length == 0) return;
            if (text.Contains('\n') && angle == 0)
            {
                var rows = text.Split('\n');
                double each = rows.Max(r => HeightOf(style, r));
                for (int i = 0; i < rows.Length; i++) Put(rows[i], style, at, middle + (i - (rows.Length - 1) / 2.0) * each, share);
                return;
            }
            var line = Compose(text.Replace("\n", " "), style);
            if (angle == 0 && !_isLibre) middle -= L(0.11 * style.Size);
            double cos = Math.Cos(angle * Math.PI / 180), sin = Math.Sin(angle * Math.PI / 180), along = -line.Width * share, down = line.Above - line.Height / 2;
            owner.Type.Draw(page, line, at + along * cos + down * sin, middle - along * sin + down * cos, angle);
        }

        private void DrawGrid(Axis axis, double left, double top, double right, double bottom)
        {
            if (axis.Element.ChildElements.FirstOrDefault(e => e.LocalName == "majorGridlines") is not { } grid) return;
            var outline = grid.GetFirstChild<C.ChartShapeProperties>()?.GetFirstChild<A.Outline>();
            var line = outline == null ? (Automatic, 0.5, null) : owner.LineOf(outline);
            if (line is not { } l) return;
            foreach (double at in axis.IsCategory ? Enumerable.Range(0, (int)axis.Max + 1).Select(i => (double)i) : Ticks(axis))
            {
                double p = Position(axis, at, left, top, right, bottom);
                if (axis.IsVertical) page.Line(left, p, right, p, L(l.width), Tone(l.color), l.dashes?.Select(L).ToArray());
                else page.Line(p, top, p, bottom, L(l.width), Tone(l.color), l.dashes?.Select(L).ToArray());
            }
        }

        private void DrawAxis(Axis axis, List<Axis> all, TextStyle root, double left, double top, double right, double bottom)
        {
            if (axis.IsHidden) return;
            var style = Style(axis.Element.GetFirstChild<C.TextProperties>(), root);
            var outline = axis.Element.GetFirstChild<C.ChartShapeProperties>()?.GetFirstChild<A.Outline>();
            var line = outline == null ? (Automatic, 0.5, null) : owner.LineOf(outline);
            // The line is where the other axis has its zero, the labels are there too or at the edge.
            double edge = axis.IsVertical ? axis.IsOpposite ? right : left : axis.IsOpposite ? top : bottom, at = edge;
            var other = all.FirstOrDefault(a => Attribute(a.Element, "axId") == Attribute(axis.Element, "crossAx"));
            if (other is { IsCategory: false, IsLogarithmic: false } && Attribute(axis.Element, "crosses") != "max" && Attribute(axis.Element, "crosses") != "min")
            {
                at = Position(other, Math.Clamp(Number(axis.Element, "crossesAt") ?? 0, other.Min, other.Max), left, top, right, bottom);
            }
            double text = Attribute(axis.Element, "tickLblPos") is "low" ? axis.IsVertical ? left : bottom : Attribute(axis.Element, "tickLblPos") is "high" ? axis.IsVertical ? right : top : at;
            int side = axis.IsVertical ? axis.IsOpposite ? 1 : -1 : axis.IsOpposite ? -1 : 1;
            var tick = Attribute(axis.Element, "majorTickMark") ?? "cross";
            double length = L(_isLibre ? TickLength : 3), outer = tick is "out" or "cross" ? length * side : 0, inside = tick is "in" or "cross" ? -length * side : 0;
            double away = _isLibre ? L(LabelGap) + Math.Abs(outer) : 0;
            var positions = (axis.IsCategory ? Enumerable.Range(0, (int)axis.Max + 1).Select(i => (double)i) : Ticks(axis)).ToList();
            if (line is { } l)
            {
                if (axis.IsVertical) page.Line(at, top, at, bottom, L(l.width), Tone(l.color));
                else page.Line(left, at, right, at, L(l.width), Tone(l.color));
                if (tick != "none" && positions.Count < 400)
                {
                    foreach (double p in positions.Select(p => Position(axis, p, left, top, right, bottom)))
                    {
                        if (axis.IsVertical) page.Line(at + inside, p, at + outer, p, L(l.width), Tone(l.color));
                        else page.Line(p, at + inside, p, at + outer, L(l.width), Tone(l.color));
                    }
                }
            }
            if (Attribute(axis.Element, "tickLblPos") != "none")
            {
                double turned = -(axis.Element.GetFirstChild<C.TextProperties>()?.GetFirstChild<A.BodyProperties>()?.Rotation?.Value ?? 0) / 60000.0;
                if (Math.Abs(turned) > 90) turned = 0; // the value for "automatic"
                bool isTilted = axis.IsCategory && !axis.IsVertical && turned == 0 && IsTilted(axis, style, right - left);
                if (isTilted) turned = 45;
                double line2 = HeightOf(style);
                int count = axis.IsCategory ? axis.Labels.Length : positions.Count;
                // Labels that would run into each other are left out.
                double room = (axis.IsVertical ? bottom - top : right - left) / Math.Max(1, count), need = axis.IsVertical || turned != 0 ? line2 * 0.9 : axis.IsCategory ? axis.Labels.DefaultIfEmpty("").Max(s => WidthOf(s, style)) : 0;
                int step = (int)(Number(axis.Element, "tickLblSkip") ?? Math.Max(1, Math.Ceiling(need / Math.Max(room, 0.01) - 0.3)));
                for (int i = 0; i < count; i += Math.Max(1, step))
                {
                    var label = axis.IsCategory ? axis.Labels[i] : Label(axis, positions[i]);
                    double p = Position(axis, axis.IsCategory ? i + (axis.IsBetween ? 0.5 : 0) : positions[i], left, top, right, bottom);
                    if (axis.IsVertical) Put(label, style, text + side * (_isLibre ? away : L(9)), p, side < 0 ? 1 : 0);
                    else if (turned != 0) Put(label, style, p, text + side * L(6), turned > 0 ? 1 : 0, turned);
                    else if (_isLibre) Put(label, style, p, text + side * (away + HeightOf(style, label) / 2), 0.5);
                    else Put(label, style, p, text + side * (L(5.5) + line2 / 2) + L(0.11 * style.Size), 0.5);
                }
            }
            if (axis.Element.GetFirstChild<C.Title>() is { } title)
            {
                var format = TitleStyle(title, root, Style(title.GetFirstChild<C.TextProperties>(), root with { Bold = true }));
                var words = string.Join(" ", title.ChartText?.RichText?.Elements<A.Paragraph>().Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text))) ?? Read(title.ChartText, out _).Select(v => v?.ToString() ?? ""));
                double far = axis.Size + HeightOf(format) * 0.65;
                bool isUpright = title.ChartText?.RichText?.BodyProperties is { Rotation.Value: 0 } or { Vertical.InnerText: "eaVert" or "wordArtVertRtl" };
                if (_isLibre) LibreAxisTitle(axis, words, format, isUpright, left, top, right, bottom);
                else if (axis.IsVertical) Put(words, format, edge + side * far, (top + bottom) / 2, 0.5, isUpright ? 0 : 90);
                else Put(words, format, (left + right) / 2, edge + side * far, 0.5);
            }
        }

        private void DrawSeries(string kind, List<Series> set, double left, double top, double right, double bottom)
        {
            if (set[0].Value is not { } valueAxis || set[0].Category is not { } categoryAxis) return;
            page.Clip(left - L(1), top - L(kind is "col" or "bar" or "area" ? 0 : 6), right + L(kind is "col" or "bar" or "area" ? 0 : 6), bottom + L(1));
            double X(Series s, int i) => Position(categoryAxis, categoryAxis.IsCategory ? i + (categoryAxis.IsBetween ? 0.5 : 0) : (i < s.X.Length ? s.X[i] : null) ?? 0, left, top, right, bottom);
            double Y(double value) => Position(valueAxis, value, left, top, right, bottom);
            var group = set[0].Group;
            switch (kind)
            {
                case "col" or "bar":
                    bool isStacked = Attribute(group, "grouping") is "stacked" or "percentStacked";
                    double gap = (Number(group, "gapWidth") ?? 150) / 100, overlap = isStacked ? 1 : (Number(group, "overlap") ?? 0) / 100;
                    double slots = isStacked ? 1 : set.Count - (set.Count - 1) * overlap;
                    for (int k = 0; k < set.Count; k++)
                    {
                        var s = set[k];
                        for (int i = 0; i < s.Values.Length; i++)
                        {
                            if (s.Values[i] == null) continue;
                            double unit = 1 / (slots + gap), start = i + unit * gap / 2 + (isStacked ? 0 : k * unit * (1 - overlap));
                            double a = Position(categoryAxis, start, left, top, right, bottom), b = Position(categoryAxis, start + unit, left, top, right, bottom);
                            double low = valueAxis.IsLogarithmic ? Math.Pow(10, valueAxis.Min) : Math.Clamp(s.From[i], valueAxis.Min, valueAxis.Max), v1 = Y(low), v2 = Y(s.To[i]);
                            var (x1, y1, x2, y2) = kind == "col" ? (a, v1, b, v2) : (v1, a, v2, b);
                            (x1, x2, y1, y2) = (Math.Min(x1, x2), Math.Max(x1, x2), Math.Min(y1, y2), Math.Max(y1, y2));
                            if (y2 > y1 && x2 > x1) Paint(PointProperties(s, i), Outline.Rectangle(x1, y1, x2 - x1, y2 - y1), x1, y1, x2 - x1, y2 - y1, PointColor(s, i), s);
                        }
                    }
                    break;
                case "area":
                    // LibreOffice puts the first area in front.
                    foreach (var s in _isLibre ? Enumerable.Reverse(set) : set)
                    {
                        if (s.Values.Length < 2) continue;
                        var points = Enumerable.Range(0, s.Values.Length).Select(i => (X(s, i), Y(s.To[i]))).Concat(Enumerable.Range(0, s.Values.Length).Reverse().Select(i => (X(s, i), Y(Math.Clamp(s.From[i], valueAxis.Min, valueAxis.Max))))).ToArray();
                        Paint(s.Element.GetFirstChild<C.ChartShapeProperties>(), Outline.Polygon(points), left, top, right - left, bottom - top, s.Color, s);
                    }
                    break;
                case "bubble":
                    double largest = set.SelectMany(s => s.Sizes).Max() ?? 1, full = Math.Min(right - left, bottom - top) * 0.25 * (Number(group, "bubbleScale") ?? 100) / 100;
                    foreach (var s in set)
                    {
                        for (int i = 0; i < s.Values.Length; i++)
                        {
                            if (s.Values[i] is not { } v || (i < s.Sizes.Length ? s.Sizes[i] : 1) is not > 0) continue;
                            double d = full * Math.Sqrt((i < s.Sizes.Length ? s.Sizes[i]!.Value : largest) / largest), cx = X(s, i), cy = Y(v);
                            Paint(PointProperties(s, i), Outline.Ellipse(cx - d / 2, cy - d / 2, d, d), cx - d / 2, cy - d / 2, d, d, PointColor(s, i), s);
                        }
                    }
                    break;
                default:
                    foreach (var s in set)
                    {
                        bool connects = Attribute(part.RootElement?.GetFirstChild<C.Chart>(), "dispBlanksAs") == "span", isZero = Attribute(part.RootElement?.GetFirstChild<C.Chart>(), "dispBlanksAs") == "zero";
                        var run = new List<(double x, double y)>();
                        void End()
                        {
                            if (run.Count > 1 && s.Line is { } line) page.Items.Add(new PathItem(Path(run, IsSmooth(s.Element)), null, Tone(line.color), L(line.width), line.dashes?.Select(L).ToArray()));
                            run.Clear();
                        }
                        for (int i = 0; i < s.Values.Length; i++)
                        {
                            if (s.Values[i] == null && !isZero) { if (!connects) End(); continue; }
                            run.Add((X(s, i), Y(kind == "scatter" ? s.Values[i] ?? 0 : s.To[i])));
                        }
                        End();
                        for (int i = 0; i < s.Values.Length; i++) if (s.Values[i] != null) Marker(s, X(s, i), Y(kind == "scatter" ? s.Values[i]!.Value : s.To[i]));
                    }
                    break;
            }
            page.Unclip();
        }

        private static Outline Path(List<(double x, double y)> points, bool isSmooth)
        {
            var path = new Outline().Move(points[0].x, points[0].y);
            for (int i = 1; i < points.Count; i++)
            {
                if (!isSmooth || points.Count < 3) { path.Line(points[i].x, points[i].y); continue; }
                var (a, b, c, d) = (points[Math.Max(0, i - 2)], points[i - 1], points[i], points[Math.Min(points.Count - 1, i + 1)]);
                path.Curve(b.x + (c.x - a.x) / 6, b.y + (c.y - a.y) / 6, c.x - (d.x - b.x) / 6, c.y - (d.y - b.y) / 6, c.x, c.y);
            }
            return path;
        }

        private void Marker(Series series, double cx, double cy, bool isKey = false)
        {
            var marker = series.Element.ChildElements.FirstOrDefault(e => e.LocalName == "marker");
            var symbol = Attribute(marker, "symbol");
            // Without any setting, lines get markers only if the whole chart shows them.
            if (symbol == "none" || symbol == null && (series.Kind == "line" && !IsOn(series.Group, "marker") || series.Kind == "radar" && Attribute(series.Group, "radarStyle") != "marker")) return;
            if (_isLibre) symbol ??= _libreSymbols[(series.Index + (series.Kind == "scatter" ? 1 : 0)) % 15];
            symbol ??= new[] { "diamond", "square", "triangle", "x", "star", "circle", "plus", "dot", "dash" }[series.Index % 9];
            double r = L((Number(marker, "size") ?? (_isLibre ? isKey ? 6 : 5 : 7)) / 2);
            var properties = marker?.GetFirstChild<C.ChartShapeProperties>();
            var color = owner.FillOf(properties) is { } fill ? fill.stops[0].color : series.Kind == "scatter" && series.Line == null ? _isLibre ? Color.FromArgb(0x99, 0xCC, 0xFF) : ColorOf(series.Index) : series.Color;
            var edge = owner.LineOf(properties?.GetFirstChild<A.Outline>());
            void Shape(Outline outline) => owner.Paint(page, outline, properties?.GetFirstChild<A.NoFill>() != null ? null : ([(0, color)], 0), edge, cx - r, cy - r, 2 * r, 2 * r);
            void Stroke(params (double x1, double y1, double x2, double y2)[] lines)
            {
                foreach (var (x1, y1, x2, y2) in lines) page.Line(cx + x1 * r, cy + y1 * r, cx + x2 * r, cy + y2 * r, L(edge?.width ?? 0.5), Tone(edge?.color ?? color));
            }
            switch (symbol)
            {
                case "diamond": Shape(Outline.Polygon((cx, cy - r), (cx + r, cy), (cx, cy + r), (cx - r, cy))); break;
                case "triangle": Shape(Outline.Polygon((cx, cy - r), (cx + r, cy + r), (cx - r, cy + r))); break;
                case "down": Shape(Outline.Polygon((cx - r, cy - r), (cx + r, cy - r), (cx, cy + r))); break;
                case "right": Shape(Outline.Polygon((cx - r, cy - r), (cx + r, cy), (cx - r, cy + r))); break;
                case "left": Shape(Outline.Polygon((cx + r, cy - r), (cx - r, cy), (cx + r, cy + r))); break;
                case "bowtie": Shape(Outline.Polygon((cx - r, cy - r), (cx + r, cy + r), (cx + r, cy - r), (cx - r, cy + r))); break;
                case "sandglass": Shape(Outline.Polygon((cx - r, cy - r), (cx + r, cy - r), (cx - r, cy + r), (cx + r, cy + r))); break;
                case "bar": Shape(Outline.Rectangle(cx - r / 5, cy - r, r / 2.5, 2 * r)); break;
                case "circle": Shape(Outline.Ellipse(cx - r, cy - r, 2 * r, 2 * r)); break;
                case "x": Stroke((-1, -1, 1, 1), (-1, 1, 1, -1)); break;
                case "star": Stroke((-1, -1, 1, 1), (-1, 1, 1, -1), (0, -1, 0, 1)); break;
                case "plus": Stroke((-1, 0, 1, 0), (0, -1, 0, 1)); break;
                case "dot": Shape(Outline.Rectangle(cx, cy - r / 5, r, r / 2.5)); break;
                case "dash": Shape(Outline.Rectangle(cx - r, cy - r / 5, 2 * r, r / 2.5)); break;
                default: Shape(Outline.Rectangle(cx - r, cy - r, 2 * r, 2 * r)); break;
            }
        }

        private void DrawRound(List<Series> all, double cx, double cy, double radius, TextStyle root)
        {
            bool isRing = all[0].Kind == "ring";
            // LibreOffice makes the hole as wide as a ring.
            double hole = !isRing ? 0 : _isLibre ? 1.0 / (all.Count + 1) : (Number(all[0].Group, "holeSize") ?? 50) / 100;
            for (int k = 0; k < (isRing ? all.Count : 1); k++)
            {
                var s = all[k];
                double total = s.Values.Sum(v => Math.Abs(v ?? 0)), angle = (Number(s.Group, "firstSliceAng") ?? 0) - 90;
                if (total <= 0) continue;
                double band = radius * (1 - hole) / all.Count, inner = isRing ? radius * hole + band * k : 0, outer = isRing ? inner + band : radius;
                var labels = new List<Action>();
                for (int i = 0; i < s.Values.Length; i++)
                {
                    double sweep = Math.Abs(s.Values[i] ?? 0) / total * 360;
                    if (sweep <= 0) continue;
                    double middle = (angle + sweep / 2) * Math.PI / 180, a1 = angle * Math.PI / 180, a2 = (angle + sweep) * Math.PI / 180;
                    double away = (Number(s.Element.ChildElements.FirstOrDefault(e => e.LocalName == "dPt" && Number(e, "idx") == i), "explosion") ?? Number(s.Element, "explosion") ?? 0) / 100 * radius;
                    double ox = cx + away * Math.Cos(middle), oy = cy + away * Math.Sin(middle);
                    var slice = new Outline();
                    if (inner > 0) slice.Move(ox + inner * Math.Cos(a1), oy + inner * Math.Sin(a1)); else slice.Move(ox, oy);
                    slice.Line(ox + outer * Math.Cos(a1), oy + outer * Math.Sin(a1)).Arc(ox, oy, outer, outer, angle, sweep);
                    if (inner > 0) slice.Line(ox + inner * Math.Cos(a2), oy + inner * Math.Sin(a2)).Arc(ox, oy, inner, inner, angle + sweep, -sweep);
                    Paint(PointProperties(s, i), slice.Close(), ox - outer, oy - outer, 2 * outer, 2 * outer, PointColor(s, i), s);
                    int point = i;
                    if (LabelOf(s, i, total, root) is var (text, style, position))
                    {
                        double far = isRing ? (inner + outer) / 2 : position is "outEnd" ? outer + HeightOf(style) * 0.7 : position is "inEnd" ? outer * 0.85 : outer * (_isLibre ? 0.72 : 0.6);
                        labels.Add(() => Put(text, style, ox + far * Math.Cos(middle), oy + far * Math.Sin(middle), position == "outEnd" ? 0.5 - 0.5 * Math.Cos(middle) : 0.5));
                    }
                    angle += sweep;
                }
                foreach (var label in labels) label();
            }
        }

        private void DrawRadar(List<Series> all, TextStyle root, double left, double top, double right, double bottom)
        {
            if (all[0].Value is not { } axis || all[0].Category is not { } category) return;
            var labels = all.Select(s => s.Categories).OrderByDescending(c => c.Length).First();
            int count = Math.Max(labels.Length, all.Max(s => s.Values.Length));
            if (count == 0) return;
            var style = Style(category.Element.GetFirstChild<C.TextProperties>(), root);
            var valueStyle = Style(axis.Element.GetFirstChild<C.TextProperties>(), root);
            double line = labels.DefaultIfEmpty("0").Max(l => HeightOf(style, l)), wide = labels.DefaultIfEmpty("").Max(l => WidthOf(l, style));
            double cx = (left + right) / 2, cy = (top + bottom) / 2 - (_isLibre ? 0 : L(1.6)), away = L(_isLibre ? 9.87 : 2.2), radius = Math.Min((right - left) / 2 - wide - away, (bottom - top) / 2 - line + (_isLibre ? -away : L(0.6)));
            if (radius < L(5)) return;
            Scale(axis, all, radius / scale / (_isLibre ? 2 : 1), valueStyle);
            (double x, double y) At(int i, double share)
            {
                double angle = (360.0 * i / count - 90) * Math.PI / 180;
                return (cx + radius * share * Math.Cos(angle), cy + radius * share * Math.Sin(angle));
            }
            double Share(double value) => Math.Clamp(((axis.IsLogarithmic ? Math.Log10(Math.Max(1e-300, value)) : value) - axis.Min) / (axis.Max - axis.Min), 0, 1);

            if (axis.Element.ChildElements.FirstOrDefault(e => e.LocalName == "majorGridlines") is { } grid)
            {
                var outline = grid.GetFirstChild<C.ChartShapeProperties>()?.GetFirstChild<A.Outline>();
                if ((outline == null ? (Automatic, 0.5, null) : owner.LineOf(outline)) is { } l)
                {
                    foreach (double tick in Ticks(axis).Where(t => Share(t) > 0)) page.Items.Add(new PathItem(Outline.Polygon(Enumerable.Range(0, count).Select(i => At(i, Share(tick))).ToArray()), null, Tone(l.color), L(l.width), l.dashes?.Select(L).ToArray()));
                }
            }
            bool isFilled = Attribute(all[0].Group, "radarStyle") == "filled";
            foreach (var s in all)
            {
                var points = Enumerable.Range(0, s.Values.Length).Where(i => s.Values[i] != null).Select(i => At(i, Share(s.Values[i]!.Value))).ToArray();
                if (points.Length < 2) continue;
                if (isFilled) { Paint(s.Element.GetFirstChild<C.ChartShapeProperties>(), Outline.Polygon(points), cx - radius, cy - radius, 2 * radius, 2 * radius, s.Color, s); continue; }
                if (s.Line is { } l) page.Items.Add(new PathItem(Outline.Polygon(points), null, Tone(l.color), L(l.width), l.dashes?.Select(L).ToArray()));
                foreach (var (px, py) in points) Marker(s, px, py);
            }
            if (!axis.IsHidden && Attribute(axis.Element, "tickLblPos") != "none")
            {
                foreach (double tick in Ticks(axis)) Put(Label(axis, tick), valueStyle, _isLibre ? cx + L(LabelGap) : cx - L(10.2), cy - radius * Share(tick), _isLibre ? 0 : 1);
            }
            if (category.IsHidden) return;
            for (int i = 0; i < labels.Length; i++)
            {
                var (px, py) = At(i, 1);
                Put(labels[i], style, px + (px - cx) / radius * (WidthOf(labels[i], style) / 2 + away), py + (py - cy) / radius * (line / 2 + away), 0.5);
            }
        }

        /// <summary>The text at a point, or null when it has none.</summary>
        private (string text, TextStyle style, string? position)? LabelOf(Series s, int point, double total, TextStyle root)
        {
            var general = s.Element.ChildElements.FirstOrDefault(e => e.LocalName == "dLbls") ?? s.Group.ChildElements.FirstOrDefault(e => e.LocalName == "dLbls");
            var own = general?.ChildElements.FirstOrDefault(e => e.LocalName == "dLbl" && Number(e, "idx") == point);
            var labels = own ?? general;
            if (labels == null || IsOn(labels, "delete") || s.Values[point] is not { } value) return null;
            var style = Style(labels.GetFirstChild<C.TextProperties>() ?? general?.GetFirstChild<C.TextProperties>(), root);
            var position = Attribute(labels, "dLblPos") ?? Attribute(general, "dLblPos");
            if (labels.GetFirstChild<C.ChartText>()?.RichText is { } rich && !rich.Descendants<A.Field>().Any()) return (string.Concat(rich.Descendants<A.Text>().Select(t => t.Text)), Style(rich, style), position);
            var format = (labels.GetFirstChild<C.NumberingFormat>() ?? general?.GetFirstChild<C.NumberingFormat>()) is { SourceLinked.Value: not true } f ? f.FormatCode?.Value : null;
            var parts = new List<string>();
            if (IsOn(labels, "showSerName")) parts.Add(s.Name);
            if (IsOn(labels, "showCatName") && point < s.Categories.Length) parts.Add(s.Categories[point]);
            if (IsOn(labels, "showVal")) parts.Add(Shown(value, format ?? s.Format));
            if (IsOn(labels, "showPercent") && total > 0) parts.Add(Shown(Math.Abs(value) / total, format ?? "0%"));
            if (parts.Count == 0) return null;
            var separator = labels.GetFirstChild<C.Separator>()?.Text ?? general?.GetFirstChild<C.Separator>()?.Text ?? (s.Kind is "pie" or "ring" ? "\n" : ", ");
            return (string.Join(separator, parts), style, position);
        }

        private void DrawLabels(Series s, List<Series> all, TextStyle root, double left, double top, double right, double bottom)
        {
            if (s.Category is not { } category || s.Value is not { } valueAxis) return;
            bool isBar = s.Kind == "bar", isColumn = s.Kind is "col" or "bar", isStacked = Attribute(s.Group, "grouping") is "stacked" or "percentStacked";
            var set = all.Where(o => o.Group == s.Group).ToList();
            for (int i = 0; i < s.Values.Length; i++)
            {
                if (LabelOf(s, i, 0, root) is not var (text, style, position)) continue;
                double at = category.IsCategory ? i + (category.IsBetween ? 0.5 : 0) : (i < s.X.Length ? s.X[i] : null) ?? 0;
                if (isColumn && !isStacked)
                {
                    double overlap = (Number(s.Group, "overlap") ?? 0) / 100, unit = 1 / (set.Count - (set.Count - 1) * overlap + (Number(s.Group, "gapWidth") ?? 150) / 100);
                    at = i + unit * (Number(s.Group, "gapWidth") ?? 150) / 200 + set.IndexOf(s) * unit * (1 - overlap) + unit / 2;
                }
                double p = Position(category, at, left, top, right, bottom), low = Position(valueAxis, s.From.Length > i ? s.From[i] : 0, left, top, right, bottom);
                double high = Position(valueAxis, s.Kind is "scatter" or "bubble" ? s.Values[i]!.Value : s.To[i], left, top, right, bottom), half = HeightOf(style) / 2 + L(1);
                position ??= isColumn ? isStacked ? "ctr" : "outEnd" : s.Kind == "area" ? "ctr" : "r";
                double sign = high <= low == !isBar ? 1 : -1;
                if (isBar)
                {
                    sign = high >= low ? 1 : -1;
                    var (h, share) = position switch { "ctr" => ((low + high) / 2, 0.5), "inEnd" => (high - sign * L(3), sign > 0 ? 1.0 : 0), "inBase" => (low + sign * L(3), sign > 0 ? 0.0 : 1), _ => (high + sign * L(3), sign > 0 ? 0.0 : 1) };
                    Put(text, style, h, p, share);
                    continue;
                }
                switch (position)
                {
                    case "ctr": Put(text, style, p, isColumn || s.Kind == "area" ? (low + high) / 2 : high, 0.5); break;
                    case "inEnd": Put(text, style, p, high + sign * half, 0.5); break;
                    case "inBase": Put(text, style, p, low - sign * half, 0.5); break;
                    case "l": Put(text, style, p - L(5), high, 1); break;
                    case "r": Put(text, style, p + L(5), high, 0); break;
                    case "b": Put(text, style, p, high + half + L(3), 0.5); break;
                    case "t": Put(text, style, p, high - half - L(3), 0.5); break;
                    default: Put(text, style, p, high - sign * half, 0.5); break;
                }
            }
        }

        #endregion
    }
}
