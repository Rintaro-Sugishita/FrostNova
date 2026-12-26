using System.Drawing;
using System.Globalization;
using System.Security;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal;
using A = DocumentFormat.OpenXml.Drawing;
using Cs = DocumentFormat.OpenXml.Office2013.Drawing.ChartStyle;
using Cx = DocumentFormat.OpenXml.Office2016.Drawing.ChartDrawing;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>How a treemap names its groups.</summary>
    public enum TreemapGroupLabels { None, Banner, Overlapping }

    public partial class ExcelDrawingChart
    {
        private static InvalidOperationException NoSuch(string what) => new($"This kind of chart has no {what}.");

        /// <summary>
        /// The points (0-based) of a waterfall chart that are totals: their column starts at zero, and the next ones go on
        /// from there. Their cells hold the total itself.
        /// </summary>
        public virtual IReadOnlyList<int> TotalPoints { get => throw NoSuch("totals"); set => throw NoSuch("totals"); }

        /// <summary>Whether a waterfall chart joins its columns with lines.</summary>
        public virtual bool HasConnectorLines { get => throw NoSuch("connector lines"); set => throw NoSuch("connector lines"); }

        /// <summary>How a treemap names its groups.</summary>
        public virtual TreemapGroupLabels GroupLabels { get => throw NoSuch("groups"); set => throw NoSuch("groups"); }

        /// <summary>The color of a group or item of a treemap, found by its name; what is inside takes it over.</summary>
        public virtual void SetGroupColor(string name, Color color) => throw NoSuch("groups");
    }

    /// <summary>A chart of a kind introduced with Excel 2016. It holds one series.</summary>
    internal sealed class ModernDrawingChart : ExcelDrawingChart
    {
        private const string DrawingNamespace = "http://schemas.openxmlformats.org/drawingml/2006/main";
        private static readonly string[] ChartOrder = ["title", "plotArea", "legend"], TitleOrder = ["tx", "spPr", "txPr"];
        private static readonly string[] SeriesOrder = ["tx", "spPr", "valueColors", "valueColorPositions", "dataPt", "dataLabels", "dataId", "layoutPr", "axisId", "extLst"];
        private static readonly string[] LayoutOrder = ["parentLabelLayout", "regionLabelLayout", "visibility", "aggregation", "binning", "geography", "statistics", "subtotals", "extLst"];

        private readonly ExtendedChartPart _part;

        internal ModernDrawingChart(SheetContext sheet, X.GraphicFrame frame, ExtendedChartPart part) : base(sheet, frame) => _part = part;

        public override OpenXmlPart Part => _part;

        private OpenXmlElement Space => _part.ChartSpace!;
        private OpenXmlElement ChartElement => Space.Child("chart")!;
        private OpenXmlElement Region => ChartElement.Child("plotArea").Child("plotAreaRegion")!;
        private List<OpenXmlElement> All => Region.ChildElements.Where(e => e.LocalName == "series").ToList();

        private OpenXmlElement At(int index)
        {
            var all = All;
            if (index < 0 || index >= all.Count) throw new ArgumentOutOfRangeException(nameof(index), index, $"The chart has {all.Count} series.");
            return all[index];
        }

        private OpenXmlElement Only(string layout, string what) => ChartKind == layout ? All[0] : Pending == layout ? throw new InvalidOperationException("Add the series first.") : throw new InvalidOperationException($"This kind of chart has no {what}.");

        private string ChartKind => All.FirstOrDefault().Get("layoutId") ?? "";

        /// <summary>The kind a chart without series is going to have: only waterfalls have axes.</summary>
        private string Pending => All.Count > 0 ? "" : ChartElement.Child("plotArea").Child("axis") != null ? "waterfall" : "treemap";

        /// <summary>Parse an element of these charts. The parser needs the namespaces on the element.</summary>
        private static OpenXmlElement Parse(string xml)
            => new Cx.ChartSpace($"<cx:chartSpace xmlns:cx=\"{ModernChart.Namespace}\" xmlns:a=\"{DrawingNamespace}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">{xml}</cx:chartSpace>").FirstChild!.CloneNode(true);

        // An element is known to the SDK only in its place, so it is parsed there.
        private static OpenXmlElement Parse(string xml, params string[] path)
        {
            var element = Parse(string.Concat(path.Select(p => $"<cx:{p}>")) + xml + string.Concat(Enumerable.Reverse(path).Select(p => $"</cx:{p}>")));
            foreach (var _ in path) element = element.FirstChild!;
            return element.CloneNode(true);
        }

        private static readonly string[] InSeries = ["chart", "plotArea", "plotAreaRegion", "series"], InAxis = ["chart", "plotArea", "axis"];

        private static string Escape(string text) => SecurityElement.Escape(text)!;

        #region title and legend

        internal static string TitleOf(OpenXmlElement? title)
            => title.Child("tx").Child("rich") is { } rich ? string.Join("\n", rich.Elements<A.Paragraph>().Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text)))) : title.Child("tx").Child("txData").Child("v")?.InnerText ?? "";

        internal static void SetTitle(OpenXmlElement title, string value)
        {
            if (title.Child("tx").Child("rich") is { } rich) { ReplaceText((OpenXmlCompositeElement)rich, value); return; }
            title.Child("tx")?.Remove();
            ModernChart.Insert(title, Parse($"<cx:tx><cx:txData><cx:v>{Escape(value)}</cx:v></cx:txData></cx:tx>", "chart", "title"), TitleOrder);
        }

        public override string Title
        {
            get => TitleOf(ChartElement.Child("title"));
            set => SetTitle(ChartElement.Child("title") ?? ModernChart.Insert(ChartElement, Parse("<cx:title pos=\"t\" align=\"ctr\" overlay=\"0\"/>", "chart"), ChartOrder), value);
        }

        public override LegendPosition LegendPosition
        {
            get => ChartElement.Child("legend") is not { } legend ? LegendPosition.None : (legend.Get("pos"), legend.Get("align")) switch { ("b", _) => LegendPosition.Bottom, ("l", _) => LegendPosition.Left, ("r", "min") => LegendPosition.TopRight, ("t", _) => LegendPosition.Top, _ => LegendPosition.Right };
            set
            {
                var legend = ChartElement.Child("legend");
                if (value == LegendPosition.None) { legend?.Remove(); return; }
                legend ??= ModernChart.Insert(ChartElement, Parse("<cx:legend overlay=\"0\"/>", "chart"), ChartOrder);
                legend.SetAttribute(new OpenXmlAttribute("pos", "", value switch { LegendPosition.Bottom => "b", LegendPosition.Top => "t", LegendPosition.Left => "l", _ => "r" }));
                legend.SetAttribute(new OpenXmlAttribute("align", "", value == LegendPosition.TopRight ? "min" : "ctr"));
            }
        }

        #endregion

        #region series

        public override int SeriesCount => All.Count;

        private OpenXmlElement? DataOf(OpenXmlElement series) => ModernChart.DataOf(Space, series);

        public override string GetSeriesFormula(int index)
            => ModernChart.Resolve(Sheet.Book, DataOf(At(index)).Child("numDim").Child("f")?.InnerText ?? "");

        public override void SetSeriesRange(int index, Range values, Range? categories = null)
        {
            var data = DataOf(At(index)) ?? throw new NotSupportedException("The chart does not say where its data is.");
            var old = data.Child("numDim");
            var numbers = Dimension("numDim", old.Get("type") ?? "val", values);
            if (old != null) { old.InsertAfterSelf(numbers); old.Remove(); }
            else data.AppendChild(numbers);
            if (categories == null) return;
            data.Child("strDim")?.Remove();
            data.PrependChild(Dimension("strDim", "cat", categories));
        }

        /// <summary>A reference to cells with a copy of their values, for programs that do not read the cells.</summary>
        private static OpenXmlElement Dimension(string name, string type, Range range)
        {
            var sheet = range.SheetContext;
            bool isRow = range.RowCount == 1 && range.ColumnCount > 1 || name == "strDim" && range.ColumnCount > range.RowCount;
            var (count, levels) = isRow ? (range.ColumnCount, range.RowCount) : (range.RowCount, range.ColumnCount);
            var text = new System.Text.StringBuilder($"<cx:{name} type=\"{type}\"><cx:f{(isRow ? " dir=\"row\"" : "")}>{Escape(range.QualifiedAddress)}</cx:f>");
            // The innermost level comes first.
            for (int level = levels - 1; level >= 0; level--)
            {
                var format = name == "numDim" ? $" formatCode=\"{Escape(sheet.Book.Styles.FormatCode(sheet.StyleOf(sheet.FindCell(range.Row, range.Column))))}\"" : "";
                text.Append($"<cx:lvl ptCount=\"{count}\"{format}>");
                for (int i = 0; i < count; i++)
                {
                    var value = isRow ? sheet.GetValue(range.Row + level, range.Column + i) : sheet.GetValue(range.Row + i, range.Column + level);
                    var shown = value switch
                    {
                        null => null,
                        DateTime d when name == "numDim" => (d.ToOADate() - (sheet.Book.Uses1904 ? 1462 : 0)).ToString(CultureInfo.InvariantCulture),
                        double d => d.ToString(CultureInfo.InvariantCulture),
                        _ => name == "numDim" ? null : value.ToString(),
                    };
                    if (shown != null) text.Append($"<cx:pt idx=\"{i}\">{Escape(SharedStringStore.Encode(shown))}</cx:pt>");
                }
                text.Append("</cx:lvl>");
            }
            return Parse(text.Append($"</cx:{name}>").ToString(), "chartData", "data");
        }

        public override void SetSeriesName(int index, Range nameCell)
        {
            var series = At(index);
            series.Child("tx")?.Remove();
            var name = nameCell.SheetContext.GetValue(nameCell.Row, nameCell.Column)?.ToString() ?? "";
            ModernChart.Insert(series, Parse($"<cx:tx><cx:txData><cx:f>{Escape(nameCell.QualifiedAddress)}</cx:f><cx:v>{Escape(name)}</cx:v></cx:txData></cx:tx>", InSeries), SeriesOrder);
        }

        public override void AddSeries(Range values, Range categories, Range? nameCell = null)
        {
            if (All.Count > 0) throw new NotSupportedException("This kind of chart shows one series. Use SetSeriesRange to change its data.");
            if (values.RowCount > 1 && values.ColumnCount > 1) throw new ArgumentException("The values must be in one row or column.", nameof(values));
            var kind = Pending;
            bool isMap = kind == "treemap";
            var data = Space.Child("chartData")!;
            data.AppendChild(Parse("<cx:data id=\"0\"/>", "chartData"));
            data.LastChild!.AppendChild(Dimension("numDim", isMap ? "size" : "val", values));
            var series = Parse($"<cx:series layoutId=\"{kind}\" uniqueId=\"{{{Guid.NewGuid().ToString().ToUpperInvariant()}}}\"><cx:dataLabels pos=\"{(isMap ? "inEnd" : "outEnd")}\"><cx:visibility seriesName=\"0\" categoryName=\"{(isMap ? 1 : 0)}\" value=\"{(isMap ? 0 : 1)}\"/></cx:dataLabels><cx:dataId val=\"0\"/><cx:layoutPr>{(isMap ? "<cx:parentLabelLayout val=\"overlapping\"/>" : "<cx:subtotals/>")}</cx:layoutPr></cx:series>", "chart", "plotArea", "plotAreaRegion");
            Region.AppendChild(series);
            SetSeriesRange(0, values, categories);
            if (nameCell != null) SetSeriesName(0, nameCell);
        }

        public override void AddSeries(ChartType type, Range values, Range categories, Range? nameCell = null, bool onSecondaryAxis = false)
            => throw new NotSupportedException("This kind of chart cannot be combined with others.");

        public override void RemoveSeries(int index)
        {
            var series = At(index);
            DataOf(series)?.Remove();
            series.Remove();
        }

        #endregion

        #region look

        private static OpenXmlElement Shape(Color color) => Parse($"<cx:spPr><a:solidFill><a:srgbClr val=\"{StyleStore.Argb(color).Value![2..]}\"/></a:solidFill></cx:spPr>", InSeries);

        private static void Fill(OpenXmlElement parent, Color color, params string[] order)
        {
            if (parent.Child("spPr") is not { } shape) { ModernChart.Insert(parent, Shape(color), order); return; }
            foreach (var old in shape.ChildElements.Where(e => e.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill" or "grpFill").ToList()) old.Remove();
            var fill = new A.SolidFill(new A.RgbColorModelHex { Val = StyleStore.Argb(color).Value![2..] });
            if (shape.ChildElements.LastOrDefault(e => e.LocalName is "xfrm" or "custGeom" or "prstGeom") is { } before) before.InsertAfterSelf(fill);
            else shape.PrependChild(fill);
        }

        public override void SetSeriesColor(int index, Color color) => Fill(At(index), color, SeriesOrder);

        public override void SetPointColor(int index, int point, Color color)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(point);
            var series = At(index);
            var points = series.ChildElements.Where(e => e.LocalName == "dataPt").ToList();
            static int IndexOf(OpenXmlElement e) => int.Parse(e.Get("idx") ?? "0", CultureInfo.InvariantCulture);
            var element = points.FirstOrDefault(p => IndexOf(p) == point);
            if (element == null)
            {
                element = Parse($"<cx:dataPt idx=\"{point}\"/>", InSeries);
                if (points.LastOrDefault(p => IndexOf(p) < point) is { } before) before.InsertAfterSelf(element);
                else if (points.Count > 0) points[0].InsertBeforeSelf(element);
                else ModernChart.Insert(series, element, SeriesOrder);
            }
            Fill(element, color);
        }

        public override void SetGroupColor(string name, Color color)
        {
            Only("treemap", "groups");
            var data = DataOf(All[0]);
            if (ModernChart.AreaOf(Sheet.Book, data.Child("strDim").Child("f")?.InnerText) is not var (sheet, area)) throw new NotSupportedException("The groups of the chart are not in cells.");
            bool isRow = data.Child("strDim").Child("f").Get("dir") == "row";
            // Groups come before the items inside of others.
            var level = ModernChart.Tree(ModernChart.LevelsOf(sheet, area, isRow), []);
            while (level.Count > 0)
            {
                if (level.FirstOrDefault(n => n.Name == name) is { } node) { SetPointColor(0, node.Index, color); return; }
                level = level.SelectMany(n => n.Children).ToList();
            }
            throw new ArgumentException($"The chart has no group '{name}'.", nameof(name));
        }

        public override void SetSeriesLine(int index, double? width = null, bool? hasMarkers = null, bool? isSmooth = null) => throw new InvalidOperationException("The series has no line.");

        public override void SetDataLabels(int index, ChartLabels labels, string? format = null)
        {
            var series = At(index);
            if (labels.HasFlag(ChartLabels.Percentage)) throw new NotSupportedException("This kind of chart has no percentages.");
            var position = series.Child("dataLabels").Get("pos") ?? (ChartKind == "waterfall" ? "outEnd" : "inEnd");
            series.Child("dataLabels")?.Remove();
            if (labels == ChartLabels.None) return;
            string On(ChartLabels label) => labels.HasFlag(label) ? "1" : "0";
            ModernChart.Insert(series, Parse($"<cx:dataLabels pos=\"{position}\">{(format == null ? "" : $"<cx:numFmt formatCode=\"{Escape(format)}\" sourceLinked=\"0\"/>")}<cx:visibility seriesName=\"{On(ChartLabels.SeriesName)}\" categoryName=\"{On(ChartLabels.CategoryName)}\" value=\"{On(ChartLabels.Value)}\"/></cx:dataLabels>", InSeries), SeriesOrder);
        }

        private OpenXmlElement LayoutOf(OpenXmlElement series) => series.Child("layoutPr") ?? ModernChart.Insert(series, Parse("<cx:layoutPr/>", InSeries), SeriesOrder);

        public override IReadOnlyList<int> TotalPoints
        {
            get => Only("waterfall", "totals").Child("layoutPr").Child("subtotals")?.ChildElements.Select(e => int.Parse(e.Get("val") ?? "0", CultureInfo.InvariantCulture)).ToList() ?? [];
            set
            {
                foreach (int point in value) ArgumentOutOfRangeException.ThrowIfNegative(point, nameof(value));
                var layout = LayoutOf(Only("waterfall", "totals"));
                layout.Child("subtotals")?.Remove();
                ModernChart.Insert(layout, Parse($"<cx:subtotals>{string.Concat(value.Distinct().Order().Select(p => $"<cx:idx val=\"{p}\"/>"))}</cx:subtotals>", [.. InSeries, "layoutPr"]), LayoutOrder);
            }
        }

        public override bool HasConnectorLines
        {
            get => Only("waterfall", "connector lines").Child("layoutPr").Child("visibility").Get("connectorLines") is not ("0" or "false");
            set
            {
                var layout = LayoutOf(Only("waterfall", "connector lines"));
                var visibility = layout.Child("visibility") ?? ModernChart.Insert(layout, Parse("<cx:visibility/>", [.. InSeries, "layoutPr"]), LayoutOrder);
                visibility.SetAttribute(new OpenXmlAttribute("connectorLines", "", value ? "1" : "0"));
            }
        }

        public override TreemapGroupLabels GroupLabels
        {
            get => Only("treemap", "groups").Child("layoutPr").Child("parentLabelLayout").Get("val") switch { "banner" => TreemapGroupLabels.Banner, "overlapping" => TreemapGroupLabels.Overlapping, _ => TreemapGroupLabels.None };
            set
            {
                var layout = LayoutOf(Only("treemap", "groups"));
                layout.Child("parentLabelLayout")?.Remove();
                ModernChart.Insert(layout, Parse($"<cx:parentLabelLayout val=\"{value.ToString().ToLowerInvariant()}\"/>", [.. InSeries, "layoutPr"]), LayoutOrder);
            }
        }

        private ChartAxis? AxisWith(string scaling) => ChartElement.Child("plotArea")!.ChildElements.FirstOrDefault(e => e.LocalName == "axis" && e.Child(scaling) != null) is OpenXmlCompositeElement axis ? new ModernAxis(axis) : null;

        public override ChartAxis? CategoryAxis => AxisWith("catScaling");
        public override ChartAxis? ValueAxis => AxisWith("valScaling");
        public override ChartAxis? SecondaryValueAxis => null;

        private sealed class ModernAxis(OpenXmlCompositeElement axis) : ChartAxis(axis)
        {
            private static readonly string[] Order = ["catScaling", "valScaling", "title", "units", "majorGridlines", "minorGridlines", "majorTickMarks", "minorTickMarks", "tickLabels", "numFmt", "spPr", "txPr", "extLst"];

            public override string Title
            {
                get => TitleOf(Element.Child("title"));
                set
                {
                    if (value.Length == 0) Element.Child("title")?.Remove();
                    else SetTitle(Element.Child("title") ?? ModernChart.Insert(Element, Parse("<cx:title/>", InAxis), Order), value);
                }
            }

            private double? Read(string name) => double.TryParse(Element.Child("valScaling").Get(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

            private void Write(string name, double? value)
            {
                var scaling = Element.Child("valScaling") ?? throw new InvalidOperationException("Only axes with numbers have a scale.");
                if (value is { } v) scaling.SetAttribute(new OpenXmlAttribute(name, "", v.ToString(CultureInfo.InvariantCulture)));
                else scaling.RemoveAttribute(name, "");
            }

            public override double? Minimum { get => Read("min"); set => Write("min", value); }
            public override double? Maximum { get => Read("max"); set => Write("max", value); }
            public override double? MajorUnit { get => Read("majorUnit"); set => Write("majorUnit", value); }
            public override double? LogBase { get => null; set => throw new NotSupportedException("This kind of chart has no logarithmic scale."); }
            public override bool IsReversed { get => false; set => throw new NotSupportedException("The axes of this kind of chart cannot be reversed."); }

            public override string? Format
            {
                get => Element.Child("numFmt") is { } f && f.Get("sourceLinked") is not ("1" or "true") ? f.Get("formatCode") : null;
                set
                {
                    Element.Child("numFmt")?.Remove();
                    if (value != null) ModernChart.Insert(Element, Parse($"<cx:numFmt formatCode=\"{Escape(value)}\" sourceLinked=\"0\"/>", InAxis), Order);
                }
            }

            public override bool HasGridLines
            {
                get => Element.Child("majorGridlines") != null;
                set
                {
                    if (value == HasGridLines) return;
                    if (value) ModernChart.Insert(Element, Parse("<cx:majorGridlines/>", InAxis), Order);
                    else Element.Child("majorGridlines")!.Remove();
                }
            }

            public override bool IsVisible
            {
                get => Element.Get("hidden") is not ("1" or "true");
                set { if (value) Element.RemoveAttribute("hidden", ""); else Element.SetAttribute(new OpenXmlAttribute("hidden", "", "1")); }
            }
        }

        #endregion

        /// <summary>
        /// Add the parts with the look of a chart. Excel refuses to open a file with one of these charts that lacks them.
        /// </summary>
        internal static void AddLook(ExtendedChartPart part, string layout)
        {
            const string space = "xmlns:cs=\"http://schemas.microsoft.com/office/drawing/2012/chartStyle\" xmlns:a=\"" + DrawingNamespace + "\"";
            bool isMap = layout == "treemap";
            static string Scheme(string name, int share = 0) => share == 0 ? $"<a:schemeClr val=\"{name}\"/>" : $"<a:schemeClr val=\"{name}\"><a:lumMod val=\"{share}000\"/><a:lumOff val=\"{100 - share}000\"/></a:schemeClr>";
            static string Fill(string color) => $"<a:solidFill>{color}</a:solidFill>";
            static string Line(string color, int width = 9525) => $"<a:ln w=\"{width}\">{Fill(color)}</a:ln>";
            string text = Scheme("tx1", 65), line = Line(Scheme("tx1", 15)), own = Scheme("phClr"), white = Line(Scheme("lt1"), 19050);

            // What each part of a chart looks like: its text, the size of the text and its shape. The schema asks for all of them.
            (string name, string text, int size, string shape)[] parts =
            [
                ("axisTitle", text, 900, isMap ? Fill("<a:schemeClr val=\"bg1\"><a:lumMod val=\"65000\"/></a:schemeClr>") + white : ""), ("categoryAxis", text, 900, line),
                ("chartArea", Scheme("tx1"), 1000, Fill(Scheme("bg1")) + line), ("dataLabel", isMap ? Scheme("lt1") : text, 900, ""), ("dataLabelCallout", text, 900, Fill(Scheme("lt1")) + line),
                ("dataPoint", "", 0, Fill(own) + (isMap ? white : "")), ("dataPoint3D", "", 0, Fill(own)), ("dataPointLine", "", 0, Line(own, 28575)), ("dataPointMarker", "", 0, Fill(own)), ("dataPointMarkerLayout", "", 0, ""),
                ("dataPointWireframe", "", 0, Line(own, 28575)), ("dataTable", text, 900, line), ("downBar", "", 0, Fill(Scheme("tx1", 65))), ("dropLine", "", 0, line), ("errorBar", "", 0, line), ("floor", "", 0, ""),
                ("gridlineMajor", "", 0, line), ("gridlineMinor", "", 0, line), ("hiLoLine", "", 0, line), ("leaderLine", "", 0, line), ("legend", text, 900, ""), ("plotArea", "", 0, ""), ("plotArea3D", "", 0, ""), ("seriesAxis", text, 900, line),
                ("seriesLine", "", 0, line), ("title", text, 1400, ""), ("trendline", "", 0, Line(own, 19050)), ("trendlineLabel", text, 900, ""), ("upBar", "", 0, Fill(Scheme("lt1")) + line), ("valueAxis", text, 900, ""), ("wall", "", 0, ""),
            ];
            string Part((string name, string text, int size, string shape) p)
            {
                if (p.name == "dataPointMarkerLayout") return "<cs:dataPointMarkerLayout symbol=\"circle\" size=\"5\"/>";
                string Reference(string kind, bool isAutomatic) => isAutomatic ? $"<cs:{kind} idx=\"0\"><cs:styleClr val=\"auto\"/></cs:{kind}>" : $"<cs:{kind} idx=\"0\"/>";
                bool isPoint = p.shape.Contains("phClr"), isLine = isPoint && !p.shape.StartsWith("<a:solidFill>", StringComparison.Ordinal);
                return $"<cs:{p.name}>{Reference("lnRef", isLine)}{Reference("fillRef", isPoint && !isLine)}<cs:effectRef idx=\"0\"/><cs:fontRef idx=\"minor\">{(p.text.Length > 0 ? p.text : Scheme("tx1"))}</cs:fontRef>{(p.shape.Length > 0 ? $"<cs:spPr>{p.shape}</cs:spPr>" : "")}{(p.size > 0 ? $"<cs:defRPr sz=\"{p.size}\"/>" : "")}</cs:{p.name}>";
            }
            part.AddNewPart<ChartStylePart>().ChartStyle = new Cs.ChartStyle($"<cs:chartStyle {space} id=\"{(isMap ? 410 : 395)}\">{string.Concat(parts.Select(Part))}</cs:chartStyle>");
            part.AddNewPart<ChartColorStylePart>().ColorStyle = new Cs.ColorStyle($"<cs:colorStyle {space} meth=\"cycle\" id=\"10\">{string.Concat(Enumerable.Range(1, 6).Select(i => Scheme($"accent{i}")))}{string.Concat(new[] { (100, 0), (60, 0), (80, 20), (80, 0), (60, 40), (50, 0), (70, 30), (70, 0), (50, 50) }.Select(v => $"<cs:variation><a:lumMod val=\"{v.Item1}000\"/>{(v.Item2 > 0 ? $"<a:lumOff val=\"{v.Item2}000\"/>" : "")}</cs:variation>"))}</cs:colorStyle>");
        }

        /// <summary>The XML of a chart without its series.</summary>
        internal static Cx.ChartSpace CreateSpace(string layout)
        {
            var axes = layout == "waterfall" ? "<cx:axis id=\"0\"><cx:catScaling gapWidth=\"0.5\"/><cx:tickLabels/></cx:axis><cx:axis id=\"1\"><cx:valScaling/><cx:majorGridlines/><cx:tickLabels/></cx:axis>" : "";
            return new Cx.ChartSpace($"<cx:chartSpace xmlns:cx=\"{ModernChart.Namespace}\" xmlns:a=\"{DrawingNamespace}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><cx:chartData/><cx:chart><cx:plotArea><cx:plotAreaRegion/>{axes}</cx:plotArea><cx:legend pos=\"t\" align=\"ctr\" overlay=\"0\"/></cx:chart></cx:chartSpace>");
        }
    }
}
