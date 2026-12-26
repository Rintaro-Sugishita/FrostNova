using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>
    /// A chart. Editing one that was designed in Excel changes only its data and title; colors, axes, labels and
    /// everything else stay as designed.
    /// </summary>
    public partial class ExcelDrawingChart : ExcelDrawing
    {
        private const string ChartNamespace = "http://schemas.openxmlformats.org/drawingml/2006/chart";

        /// <summary>The underlying part, for settings this library does not wrap.</summary>
        public virtual OpenXmlPart Part => ChartPart;

        /// <summary>The part of a chart of the older kinds. Waterfall charts and treemaps have only <see cref="Part"/>.</summary>
        public ChartPart ChartPart => _chartPart ?? throw new InvalidOperationException("The chart is of a newer kind; use Part.");

        private readonly ChartPart? _chartPart;

        private protected ExcelDrawingChart(SheetContext sheet, X.GraphicFrame frame) : base(sheet, frame)
        {
        }

        internal ExcelDrawingChart(SheetContext sheet, X.GraphicFrame frame, ChartPart part) : base(sheet, frame)
        {
            _chartPart = part;
        }

        private C.Chart Chart => ChartPart.ChartSpace!.GetFirstChild<C.Chart>()!;

        /// <summary>The chart title. Setting it keeps the format of the existing title.</summary>
        public virtual string Title
        {
            get => ReadTitle(Chart.Title);
            set
            {
                var title = Chart.Title;
                if (title == null) Chart.PrependChild(title = new C.Title(new C.Overlay { Val = false }));
                WriteTitle(title, value);
                if (Chart.AutoTitleDeleted is { } deleted) deleted.Val = false;
            }
        }

        internal static string ReadTitle(C.Title? title)
        {
            var text = title?.ChartText;
            return text?.RichText != null ? ReadText(text.RichText)
                : string.Concat(text?.StringReference?.StringCache?.Descendants<C.NumericValue>().Select(v => v.Text) ?? []);
        }

        internal static void WriteTitle(C.Title title, string value)
        {
            if (title.ChartText?.RichText is not { } rich)
            {
                // Without defaults Excel would show a new title in an unrelated font.
                bool isAxis = title.Parent is not C.Chart;
                rich = new C.RichText($"<c:rich xmlns:c=\"{ChartNamespace}\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr sz=\"{(isAxis ? 1000 : 1400)}\" b=\"0\">{SoftText}</a:defRPr></a:pPr></a:p></c:rich>");
                // An automatic title keeps its format in separate text properties.
                if (title.GetFirstChild<C.TextProperties>() is { } format)
                {
                    rich = new C.RichText(format.ChildElements.Select(e => e.CloneNode(true)));
                    if (rich.GetFirstChild<A.Paragraph>() is { } p && p.ParagraphProperties?.GetFirstChild<A.DefaultRunProperties>() is { } run && p.GetFirstChild<A.EndParagraphRunProperties>() == null)
                    {
                        p.AppendChild(new A.EndParagraphRunProperties(run.OuterXml.Replace("defRPr", "endParaRPr")));
                    }
                    format.Remove();
                }
                title.ChartText?.Remove();
                title.PrependChild(new C.ChartText(rich));
            }
            ReplaceText(rich, value);
        }

        #region series

        private List<OpenXmlCompositeElement> Series
            => Chart.PlotArea!.Descendants().Where(e => e.LocalName == "ser" && e.NamespaceUri == ChartNamespace).Cast<OpenXmlCompositeElement>().ToList();

        /// <summary>Number of series, counting all chart types of a combined chart.</summary>
        public virtual int SeriesCount => Series.Count;

        private OpenXmlCompositeElement SeriesAt(int index)
        {
            var all = Series;
            if (index < 0 || index >= all.Count) throw new ArgumentOutOfRangeException(nameof(index), index, $"The chart has {all.Count} series.");
            return all[index];
        }

        /// <summary>The formula of a series' values, e.g. <c>Report!$B$2:$B$10</c>.</summary>
        public virtual string GetSeriesFormula(int index)
            => SeriesAt(index).ChildElements.FirstOrDefault(e => e.LocalName is "val" or "yVal")?.Descendants<C.Formula>().FirstOrDefault()?.Text ?? "";

        /// <summary>
        /// Point an existing series (0-based) at other cells, keeping its look.
        /// Without <paramref name="categories"/> the categories (or x values) stay as they are.
        /// </summary>
        public virtual void SetSeriesRange(int index, Range values, Range? categories = null) => SetSource(SeriesAt(index), values, categories);

        /// <summary>Take the name of a series from a cell.</summary>
        public virtual void SetSeriesName(int index, Range nameCell)
        {
            var series = SeriesAt(index);
            foreach (var old in series.ChildElements.Where(e => e.LocalName == "tx").ToList()) old.Remove();
            series.AddChild(new C.SeriesText(TextReference(nameCell)));
        }

        /// <summary>Add one series per range in <paramref name="yRanges"/>, all sharing the categories (or x values).</summary>
        public void AddSeries(Range xRange, IEnumerable<Range> yRanges)
        {
            foreach (var values in yRanges) AddSeries(values, xRange);
        }

        /// <summary>Add a series, optionally named after a cell. In a combined chart it joins the last chart type.</summary>
        public virtual void AddSeries(Range values, Range categories, Range? nameCell = null)
        {
            var all = Series;
            uint Next(string name) => all.Select(s => s.ChildElements.First(e => e.LocalName == name).GetAttributes().First(a => a.LocalName == "val").Value)
                .Select(v => uint.Parse(v!) + 1).DefaultIfEmpty(0u).Max();
            uint index = Next("idx"), order = Next("order");

            OpenXmlCompositeElement series;
            if (all.LastOrDefault() is { } last)
            {
                // Take over chart-type settings, but not the color, labels or identity of the other series.
                series = (OpenXmlCompositeElement)last.CloneNode(true);
                foreach (var child in series.ChildElements.Where(e => e.LocalName is "tx" or "spPr" or "dPt" or "dLbls" or "trendline" or "errBars" or "extLst" or "marker").ToList()) child.Remove();
                last.InsertAfterSelf(series);
                foreach (var child in series.ChildElements.Where(e => e.LocalName is "idx" or "order").ToList())
                {
                    child.SetAttribute(new OpenXmlAttribute("val", "", (child.LocalName == "idx" ? index : order).ToString()));
                }
            }
            else
            {
                var plot = Chart.PlotArea!.ChildElements.OfType<OpenXmlCompositeElement>().First(e => e.LocalName.EndsWith("Chart", StringComparison.Ordinal));
                series = NewSeries(plot, index, order);
            }
            SetSource(series, values, categories);
            if (nameCell != null) SetSeriesName(Series.IndexOf(series), nameCell);
        }

        /// <summary>Remove a series (0-based).</summary>
        public virtual void RemoveSeries(int index) => SeriesAt(index).Remove();

        private static void SetSource(OpenXmlCompositeElement series, Range values, Range? categories)
        {
            bool scatter = series is C.ScatterChartSeries or C.BubbleChartSeries;
            Replace(series, scatter ? new C.YValues(NumberReference(values)) : new C.Values(NumberReference(values)));
            if (categories == null) return;

            OpenXmlElement source;
            if (categories.RowCount > 1 && categories.ColumnCount > 1) source = new C.MultiLevelStringReference(new C.Formula(categories.QualifiedAddress));
            else source = Values(categories).All(v => v is null or double or DateTime) && Values(categories).Any(v => v != null) ? NumberReference(categories) : TextReference(categories);
            Replace(series, scatter ? new C.XValues(source) : new C.CategoryAxisData(source));
        }

        private static void Replace(OpenXmlCompositeElement series, OpenXmlElement element)
        {
            if (series.ChildElements.FirstOrDefault(e => e.LocalName == element.LocalName) is { } old)
            {
                old.InsertAfterSelf(element);
                old.Remove();
            }
            else
            {
                series.AddChild(element);
            }
        }

        private static List<object?> Values(Range range)
        {
            var values = new List<object?>();
            for (int r = range.Row; r <= range.ToRow; r++)
            {
                for (int c = range.Column; c <= range.ToColumn; c++) values.Add(range.SheetContext.GetValue(r, c));
            }
            return values;
        }

        // The cached values let viewers that do not recalculate show the chart; Excel refreshes them itself.
        private static C.NumberReference NumberReference(Range range)
        {
            var sheet = range.SheetContext;
            var values = Values(range);
            var cache = new C.NumberingCache(new C.FormatCode(sheet.Book.Styles.FormatCode(sheet.StyleOf(sheet.FindCell(range.Row, range.Column)))), new C.PointCount { Val = (uint)values.Count });
            for (int i = 0; i < values.Count; i++)
            {
                double? number = values[i] switch { double d => d, DateTime d => d.ToOADate() - (sheet.Book.Uses1904 ? 1462 : 0), _ => null };
                if (number is { } n) cache.AppendChild(new C.NumericPoint(new C.NumericValue(n.ToString(CultureInfo.InvariantCulture))) { Index = (uint)i });
            }
            return new C.NumberReference(new C.Formula(range.QualifiedAddress), cache);
        }

        private static C.StringReference TextReference(Range range)
        {
            var values = Values(range);
            var cache = new C.StringCache(new C.PointCount { Val = (uint)values.Count });
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i] != null) cache.AppendChild(new C.StringPoint(new C.NumericValue(SharedStringStore.Encode(values[i]!.ToString() ?? ""))) { Index = (uint)i });
            }
            return new C.StringReference(new C.Formula(range.QualifiedAddress), cache);
        }

        #endregion

        private const string SoftText = "<a:solidFill><a:schemeClr val=\"tx1\"><a:lumMod val=\"65000\"/><a:lumOff val=\"35000\"/></a:schemeClr></a:solidFill>";
        private const string SoftLine = "<a:ln w=\"9525\"><a:solidFill><a:schemeClr val=\"tx1\"><a:lumMod val=\"15000\"/><a:lumOff val=\"85000\"/></a:schemeClr></a:solidFill></a:ln>";

        /// <summary>The XML of an empty chart with a legend at the bottom, in the plain look of current Excel versions.</summary>
        internal static C.ChartSpace CreateSpace(ChartType type)
        {
            string plot = PlotXml(type, "111111111", "222222222");
            // A horizontal bar chart has its categories on the left.
            var (first, second) = IsHorizontal(type) ? ("l", "b") : ("b", "l");
            // The names of these chart types end with 100.
            string number = type.ToString().EndsWith("100") ? "0%" : "General";
            string Common(string id, string position, string extra, bool hasLine = true) => $"<c:axId val=\"{id}\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"{position}\"/>{extra}<c:numFmt formatCode=\"{(id == "222222222" ? number : "General")}\" sourceLinked=\"1\"/><c:majorTickMark val=\"none\"/><c:minorTickMark val=\"none\"/><c:tickLblPos val=\"nextTo\"/><c:spPr>{(hasLine ? SoftLine : "<a:ln><a:noFill/></a:ln>")}</c:spPr>";
            string category = type == ChartType.Scatter
                ? $"<c:valAx>{Common("111111111", first, "")}<c:crossAx val=\"222222222\"/><c:crosses val=\"autoZero\"/><c:crossBetween val=\"midCat\"/></c:valAx>"
                : $"<c:catAx>{Common("111111111", first, "")}<c:crossAx val=\"222222222\"/><c:crosses val=\"autoZero\"/><c:auto val=\"1\"/><c:lblAlgn val=\"ctr\"/><c:lblOffset val=\"100\"/><c:noMultiLvlLbl val=\"0\"/></c:catAx>";
            string value = $"<c:valAx>{Common("222222222", second, $"<c:majorGridlines><c:spPr>{SoftLine}</c:spPr></c:majorGridlines>", hasLine: type == ChartType.Scatter)}<c:crossAx val=\"111111111\"/><c:crosses val=\"autoZero\"/><c:crossBetween val=\"{(type == ChartType.Scatter ? "midCat" : "between")}\"/></c:valAx>";
            if (type is ChartType.Pie or ChartType.Doughnut) category = value = "";
            return new C.ChartSpace($"""
                <c:chartSpace xmlns:c="{ChartNamespace}" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><c:date1904 val="0"/><c:roundedCorners val="0"/><mc:AlternateContent xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"><mc:Choice Requires="c14" xmlns:c14="http://schemas.microsoft.com/office/drawing/2007/8/2/chart"><c14:style val="102"/></mc:Choice><mc:Fallback><c:style val="2"/></mc:Fallback></mc:AlternateContent><c:chart><c:autoTitleDeleted val="0"/><c:plotArea><c:layout/>{plot}{category}{value}</c:plotArea><c:legend><c:legendPos val="b"/><c:overlay val="0"/></c:legend><c:plotVisOnly val="1"/><c:dispBlanksAs val="gap"/></c:chart><c:spPr><a:solidFill><a:schemeClr val="bg1"/></a:solidFill>{SoftLine}</c:spPr><c:txPr><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr sz="900">{SoftText}</a:defRPr></a:pPr><a:endParaRPr lang="en-US"/></a:p></c:txPr></c:chartSpace>
                """);
        }
    }
}
