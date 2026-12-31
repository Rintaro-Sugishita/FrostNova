using System.Drawing;
using System.Globalization;
using DocumentFormat.OpenXml;
using FrostNova.Core.ExcelWork.Internal;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;

namespace FrostNova.Core.ExcelWork
{
    public enum LegendPosition { None, Bottom, Top, Left, Right, TopRight }

    /// <summary>What the labels at the points of a chart show.</summary>
    [Flags]
    public enum ChartLabels { None = 0, Value = 1, CategoryName = 2, SeriesName = 4, Percentage = 8 }

    /// <summary>An axis of a chart. Only what is set here changes; null stands for automatic.</summary>
    public class ChartAxis
    {
        private readonly OpenXmlCompositeElement _axis;

        internal ChartAxis(OpenXmlCompositeElement axis) => _axis = axis;

        /// <summary>The axis' XML, for settings this library does not wrap.</summary>
        public OpenXmlCompositeElement Element => _axis;

        private C.Scaling Scaling => _axis.GetFirstChild<C.Scaling>() ?? Add(new C.Scaling(new C.Orientation { Val = C.OrientationValues.MinMax }));

        private T Add<T>(T element) where T : OpenXmlElement
        {
            _axis.AddChild(element);
            return element;
        }

        private static void Set<T>(OpenXmlCompositeElement parent, T? element) where T : OpenXmlElement
        {
            parent.RemoveAllChildren<T>();
            if (element != null) parent.AddChild(element);
        }

        public virtual string Title
        {
            get => ExcelDrawingChart.ReadTitle(_axis.GetFirstChild<C.Title>());
            set
            {
                if (value.Length == 0) _axis.RemoveAllChildren<C.Title>();
                else ExcelDrawingChart.WriteTitle(_axis.GetFirstChild<C.Title>() ?? Add(new C.Title(new C.Overlay { Val = false })), value);
            }
        }

        public virtual double? Minimum { get => Scaling.GetFirstChild<C.MinAxisValue>()?.Val?.Value; set => Set(Scaling, value is { } v ? new C.MinAxisValue { Val = v } : null); }
        public virtual double? Maximum { get => Scaling.GetFirstChild<C.MaxAxisValue>()?.Val?.Value; set => Set(Scaling, value is { } v ? new C.MaxAxisValue { Val = v } : null); }

        /// <summary>The base of a logarithmic scale, such as 10.</summary>
        public virtual double? LogBase { get => Scaling.GetFirstChild<C.LogBase>()?.Val?.Value; set => Set(Scaling, value is { } v ? new C.LogBase { Val = v } : null); }

        /// <summary>Run from right to left, or from top to bottom.</summary>
        public virtual bool IsReversed { get => Scaling.Orientation?.Val?.Value == C.OrientationValues.MaxMin; set => Scaling.Orientation = new C.Orientation { Val = value ? C.OrientationValues.MaxMin : C.OrientationValues.MinMax }; }

        /// <summary>The distance of the numbers. Axes with categories have none.</summary>
        public virtual double? MajorUnit
        {
            get => _axis.GetFirstChild<C.MajorUnit>()?.Val?.Value;
            set
            {
                if (_axis is not (C.ValueAxis or C.DateAxis)) throw new InvalidOperationException("Only axes with numbers have units.");
                Set(_axis, value is { } v ? new C.MajorUnit { Val = v } : null);
            }
        }

        /// <summary>The number format, such as "#,##0". Null takes that of the source cells.</summary>
        public virtual string? Format
        {
            get => _axis.GetFirstChild<C.NumberingFormat>() is { } f && f.SourceLinked?.Value != true ? f.FormatCode?.Value : null;
            set => Set(_axis, new C.NumberingFormat { FormatCode = value ?? "General", SourceLinked = value == null });
        }

        public virtual bool HasGridLines
        {
            get => _axis.GetFirstChild<C.MajorGridlines>() != null;
            set { if (value != HasGridLines) Set(_axis, value ? new C.MajorGridlines() : null); }
        }

        public virtual bool IsVisible { get => _axis.GetFirstChild<C.Delete>()?.Val?.Value == false; set => Set(_axis, new C.Delete { Val = !value }); }
    }

    public partial class ExcelDrawingChart
    {
        private static bool IsHorizontal(ChartType type) => type is ChartType.Bar or ChartType.StackedBar or ChartType.StackedBar100;

        /// <summary>The XML of a plot without series.</summary>
        private static string PlotXml(ChartType type, string firstAxis, string secondAxis)
        {
            string axes = $"<c:axId val=\"{firstAxis}\"/><c:axId val=\"{secondAxis}\"/>";
            string grouping = type switch { ChartType.StackedColumn100 or ChartType.StackedBar100 or ChartType.StackedArea100 => "percentStacked", ChartType.StackedColumn or ChartType.StackedBar or ChartType.StackedArea or ChartType.StackedLine => "stacked", ChartType.Bar or ChartType.Column => "clustered", _ => "standard" };
            string group = $"<c:grouping val=\"{grouping}\"/><c:varyColors val=\"0\"/>";
            return type switch
            {
                ChartType.Bar or ChartType.Column or ChartType.StackedBar or ChartType.StackedColumn or ChartType.StackedBar100 or ChartType.StackedColumn100
                    => $"<c:barChart><c:barDir val=\"{(IsHorizontal(type) ? "bar" : "col")}\"/>{group}<c:gapWidth val=\"150\"/>{(grouping == "clustered" ? "" : "<c:overlap val=\"100\"/>")}{axes}</c:barChart>",
                ChartType.Scatter => $"<c:scatterChart><c:scatterStyle val=\"lineMarker\"/><c:varyColors val=\"0\"/>{axes}</c:scatterChart>",
                ChartType.Pie => "<c:pieChart><c:varyColors val=\"1\"/><c:firstSliceAng val=\"0\"/></c:pieChart>",
                ChartType.Doughnut => "<c:doughnutChart><c:varyColors val=\"1\"/><c:firstSliceAng val=\"0\"/><c:holeSize val=\"50\"/></c:doughnutChart>",
                ChartType.Area or ChartType.StackedArea or ChartType.StackedArea100 => $"<c:areaChart>{group}{axes}</c:areaChart>",
                ChartType.Radar => $"<c:radarChart><c:radarStyle val=\"marker\"/><c:varyColors val=\"0\"/>{axes}</c:radarChart>",
                _ => $"<c:lineChart>{group}<c:marker val=\"1\"/>{axes}</c:lineChart>",
            };
        }

        private static OpenXmlCompositeElement NewSeries(OpenXmlCompositeElement plot, uint index, uint order)
        {
            OpenXmlCompositeElement series = plot switch
            {
                C.LineChart => new C.LineChartSeries(),
                C.ScatterChart => new C.ScatterChartSeries(),
                C.BarChart => new C.BarChartSeries(),
                C.PieChart or C.DoughnutChart => new C.PieChartSeries(),
                C.AreaChart => new C.AreaChartSeries(),
                C.RadarChart => new C.RadarChartSeries(),
                _ => throw new NotSupportedException($"Adding the first series to a {plot.LocalName} is not supported."),
            };
            series.AddChild(new C.Index { Val = index });
            series.AddChild(new C.Order { Val = order });
            // Excel draws curves when nothing is said.
            if (series is C.LineChartSeries or C.ScatterChartSeries) series.AddChild(new C.Smooth { Val = false });
            // Series come before the settings of the plot that follow them.
            if (plot.ChildElements.LastOrDefault(e => e.LocalName == "ser") is { } last) last.InsertAfterSelf(series);
            else plot.AddChild(series);
            return series;
        }

        #region combined charts

        private List<OpenXmlCompositeElement> Plots
            => Chart.PlotArea!.ChildElements.OfType<OpenXmlCompositeElement>().Where(e => e.NamespaceUri == ChartNamespace && e.LocalName.EndsWith("Chart", StringComparison.Ordinal)).ToList();

        private static string[] AxesOf(OpenXmlCompositeElement plot) => plot.Elements<C.AxisId>().Select(a => a.Val!.Value.ToString(CultureInfo.InvariantCulture)).ToArray();

        private OpenXmlCompositeElement? AxisAt(string id)
            => Chart.PlotArea!.ChildElements.OfType<OpenXmlCompositeElement>().FirstOrDefault(e => e.GetFirstChild<C.AxisId>()?.Val?.Value.ToString(CultureInfo.InvariantCulture) == id && e.LocalName.EndsWith("Ax", StringComparison.Ordinal));

        /// <summary>The pairs of axes in use, the primary one first.</summary>
        private List<string[]> AxisPairs()
        {
            var result = new List<string[]>();
            foreach (var pair in Plots.Select(AxesOf).Where(a => a.Length >= 2)) if (!result.Any(r => r.SequenceEqual(pair))) result.Add(pair);
            return result;
        }

        /// <summary>
        /// Add a series of its own type, which makes a combined chart, such as lines over columns. Columns, lines and areas can
        /// be combined.
        /// </summary>
        /// <param name="onSecondaryAxis">Measure the series on an axis at the right with a scale of its own.</param>
        public virtual void AddSeries(ChartType type, Range values, Range categories, Range? nameCell = null, bool onSecondaryAxis = false)
        {
            static bool CanCombine(string kind) => kind is "barChart" or "lineChart" or "areaChart";
            var pairs = AxisPairs();
            var sample = (OpenXmlCompositeElement)new C.PlotArea($"<c:plotArea xmlns:c=\"{ChartNamespace}\">{PlotXml(type, "1", "2")}</c:plotArea>").FirstChild!;
            static string Setting(OpenXmlElement plot, string name) => plot.ChildElements.FirstOrDefault(e => e.LocalName == name)?.GetAttributes().FirstOrDefault(a => a.LocalName == "val").Value ?? "";
            bool IsLike(OpenXmlCompositeElement plot) => plot.LocalName == sample.LocalName && Setting(plot, "barDir") == Setting(sample, "barDir") && Setting(plot, "grouping") == Setting(sample, "grouping");
            bool fits = Plots.All(p => CanCombine(p.LocalName) && Setting(p, "barDir") != "bar") && CanCombine(sample.LocalName) && !IsHorizontal(type);
            if (!fits && (onSecondaryAxis || !Plots.All(IsLike))) throw new ArgumentException("Only columns, lines and areas can be combined in a chart.", nameof(type));

            string[]? axes = onSecondaryAxis ? pairs.ElementAtOrDefault(1) : pairs.FirstOrDefault();
            if (onSecondaryAxis && axes == null)
            {
                if (pairs.Count == 0) throw new InvalidOperationException("The chart has no axes.");
                axes = AddSecondaryAxes(pairs[0]);
            }
            var plot = Plots.FirstOrDefault(p => IsLike(p) && (axes == null || AxesOf(p).SequenceEqual(axes)));
            if (plot == null)
            {
                plot = (OpenXmlCompositeElement)new C.PlotArea($"<c:plotArea xmlns:c=\"{ChartNamespace}\">{PlotXml(type, axes![0], axes[1])}</c:plotArea>").FirstChild!.CloneNode(true);
                // An empty plot of the primary axes gives way to the first series.
                var all = Plots;
                all[^1].InsertAfterSelf(plot);
                foreach (var empty in all.Where(p => p.ChildElements.All(e => e.LocalName != "ser"))) empty.Remove();
            }
            var numbers = Series.Select(s => (index: uint.Parse(Setting(s, "idx")), order: uint.Parse(Setting(s, "order")))).ToList();
            var series = NewSeries(plot, numbers.Select(n => n.index + 1).DefaultIfEmpty(0u).Max(), numbers.Select(n => n.order + 1).DefaultIfEmpty(0u).Max());
            SetSource(series, values, categories);
            if (nameCell != null) SetSeriesName(Series.IndexOf(series), nameCell);
        }

        private string[] AddSecondaryAxes(string[] primary)
        {
            uint free = Chart.PlotArea!.Descendants<C.AxisId>().Max(a => a.Val!.Value) + 1;
            var ids = new[] { free.ToString(CultureInfo.InvariantCulture), (free + 1).ToString(CultureInfo.InvariantCulture) };
            string Common(string id, bool isHidden, string position) => $"<c:axId val=\"{id}\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"{(isHidden ? 1 : 0)}\"/><c:axPos val=\"{position}\"/><c:numFmt formatCode=\"General\" sourceLinked=\"1\"/><c:majorTickMark val=\"none\"/><c:minorTickMark val=\"none\"/><c:tickLblPos val=\"nextTo\"/><c:spPr><a:ln><a:noFill/></a:ln></c:spPr>";
            var area = new C.PlotArea($"""
                <c:plotArea xmlns:c="{ChartNamespace}" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><c:valAx>{Common(ids[1], false, "r")}<c:crossAx val="{ids[0]}"/><c:crosses val="max"/><c:crossBetween val="between"/></c:valAx><c:catAx>{Common(ids[0], true, "b")}<c:crossAx val="{ids[1]}"/><c:crosses val="autoZero"/><c:auto val="1"/><c:lblAlgn val="ctr"/><c:lblOffset val="100"/><c:noMultiLvlLbl val="0"/></c:catAx></c:plotArea>
                """);
            var last = primary.Select(AxisAt).OfType<OpenXmlElement>().OrderBy(e => Chart.PlotArea.ChildElements.ToList().IndexOf(e)).Last();
            foreach (var axis in area.ChildElements.Reverse()) last.InsertAfterSelf(axis.CloneNode(true));
            return ids;
        }

        #endregion

        #region axes and legend

        private ChartAxis? Axis(int pair, int place) => AxisPairs().ElementAtOrDefault(pair) is { } ids && AxisAt(ids[place]) is { } axis ? new ChartAxis(axis) : null;

        /// <summary>The axis of the categories, or of the x values. Null for charts without axes, such as pies.</summary>
        public virtual ChartAxis? CategoryAxis => Axis(0, 0);

        public virtual ChartAxis? ValueAxis => Axis(0, 1);

        /// <summary>The axis at the right, or null when there is none.</summary>
        public virtual ChartAxis? SecondaryValueAxis => Axis(1, 1);

        public virtual LegendPosition LegendPosition
        {
            get => Chart.Legend is not { } legend ? LegendPosition.None : (legend.LegendPosition?.Val?.InnerText ?? "r") switch { "b" => LegendPosition.Bottom, "t" => LegendPosition.Top, "l" => LegendPosition.Left, "tr" => LegendPosition.TopRight, _ => LegendPosition.Right };
            set
            {
                if (value == LegendPosition.None) { Chart.Legend = null; return; }
                var legend = Chart.Legend ??= new C.Legend(new C.Overlay { Val = false });
                legend.LegendPosition = new C.LegendPosition
                {
                    Val = value switch { LegendPosition.Bottom => C.LegendPositionValues.Bottom, LegendPosition.Top => C.LegendPositionValues.Top, LegendPosition.Left => C.LegendPositionValues.Left, LegendPosition.TopRight => C.LegendPositionValues.TopRight, _ => C.LegendPositionValues.Right },
                };
                // A place set by hand would win over the position.
                legend.RemoveAllChildren<C.Layout>();
            }
        }

        #endregion

        #region look of a series

        private static bool IsLine(OpenXmlElement series) => series is C.LineChartSeries or C.ScatterChartSeries or C.RadarChartSeries;

        private static C.ChartShapeProperties ShapeOf(OpenXmlCompositeElement series)
        {
            if (series.GetFirstChild<C.ChartShapeProperties>() is { } shape) return shape;
            series.AddChild(shape = new C.ChartShapeProperties());
            return shape;
        }

        private static A.Outline OutlineOf(C.ChartShapeProperties shape)
        {
            if (shape.GetFirstChild<A.Outline>() is { } line) return line;
            shape.AddChild(line = new A.Outline());
            return line;
        }

        private static void Fill(OpenXmlCompositeElement parent, Color color)
        {
            foreach (var old in parent.ChildElements.Where(e => e.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill" or "grpFill").ToList()) old.Remove();
            parent.AddChild(new A.SolidFill(new A.RgbColorModelHex { Val = StyleStore.Argb(color).Value![2..] }));
        }

        /// <summary>The color of a series (0-based): of its line and markers, or of its columns and areas.</summary>
        public virtual void SetSeriesColor(int index, Color color)
        {
            var series = SeriesAt(index);
            var shape = ShapeOf(series);
            if (!IsLine(series)) { Fill(shape, color); return; }
            Fill(OutlineOf(shape), color);
            var marker = series.GetFirstChild<C.Marker>();
            if (marker?.Symbol?.Val?.Value == C.MarkerStyleValues.None) return;
            if (marker == null) series.AddChild(marker = new C.Marker());
            if (marker.GetFirstChild<C.ChartShapeProperties>() is not { } points) marker.AddChild(points = new C.ChartShapeProperties());
            Fill(points, color);
            Fill(OutlineOf(points), color);
        }

        /// <summary>The color of one point (0-based), such as a slice of a pie.</summary>
        public virtual void SetPointColor(int index, int point, Color color)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(point);
            var series = SeriesAt(index);
            var points = series.Elements<C.DataPoint>().ToList();
            var element = points.FirstOrDefault(p => p.Index?.Val?.Value == point);
            if (element == null)
            {
                element = new C.DataPoint { Index = new C.Index { Val = (uint)point } };
                if (points.LastOrDefault(p => p.Index?.Val?.Value < point) is { } before) before.InsertAfterSelf(element);
                else if (points.Count > 0) points[0].InsertBeforeSelf(element);
                else series.AddChild(element);
            }
            if (element.GetFirstChild<C.ChartShapeProperties>() is not { } shape) element.AddChild(shape = new C.ChartShapeProperties());
            Fill(shape, color);
        }

        /// <summary>Set how a series (0-based) of a line, scatter or radar chart is drawn. What is null stays as it is.</summary>
        /// <param name="width">In points; 0 leaves only the markers.</param>
        public virtual void SetSeriesLine(int index, double? width = null, bool? hasMarkers = null, bool? isSmooth = null)
        {
            var series = SeriesAt(index);
            if (!IsLine(series)) throw new InvalidOperationException("The series has no line.");
            if (width is { } w)
            {
                var line = OutlineOf(ShapeOf(series));
                foreach (var none in line.Elements<A.NoFill>().ToList()) none.Remove();
                if (w > 0) line.Width = (int)Math.Round(w * 12700);
                else
                {
                    foreach (var old in line.ChildElements.Where(e => e.LocalName is "solidFill" or "gradFill" or "pattFill").ToList()) old.Remove();
                    line.AddChild(new A.NoFill());
                }
            }
            if (hasMarkers is { } markers)
            {
                var marker = series.GetFirstChild<C.Marker>();
                if (marker == null) series.AddChild(marker = new C.Marker());
                if (!markers) marker.Symbol = new C.Symbol { Val = C.MarkerStyleValues.None };
                else if (marker.Symbol?.Val?.Value == C.MarkerStyleValues.None) marker.Symbol = null;
                if (!marker.HasChildren) marker.Remove();
            }
            if (isSmooth is { } smooth)
            {
                if (series is C.RadarChartSeries) throw new InvalidOperationException("A radar chart has straight lines.");
                series.RemoveAllChildren<C.Smooth>();
                series.AddChild(new C.Smooth { Val = smooth });
            }
        }

        /// <summary>Show labels at the points of a series (0-based), or remove them.</summary>
        public virtual void SetDataLabels(int index, ChartLabels labels, string? format = null)
        {
            var series = SeriesAt(index);
            series.RemoveAllChildren<C.DataLabels>();
            if (labels == ChartLabels.None) return;
            var element = new C.DataLabels();
            if (format != null) element.AppendChild(new C.NumberingFormat { FormatCode = format, SourceLinked = false });
            element.Append(new C.ShowLegendKey { Val = false }, new C.ShowValue { Val = labels.HasFlag(ChartLabels.Value) }, new C.ShowCategoryName { Val = labels.HasFlag(ChartLabels.CategoryName) },
                new C.ShowSeriesName { Val = labels.HasFlag(ChartLabels.SeriesName) }, new C.ShowPercent { Val = labels.HasFlag(ChartLabels.Percentage) }, new C.ShowBubbleSize { Val = false });
            series.AddChild(element);
        }

        #endregion
    }
}
