using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// What charts say about single points: colors, labels and totals. Points are only numbered in the file, so they have
    /// to follow when rows or columns of the data move, as they do in Excel.
    /// </summary>
    internal static class ChartPoints
    {
        /// <summary>A series with points of its own, and the cells that count them.</summary>
        public sealed record Spot(OpenXmlElement Root, OpenXmlElement Series, SheetContext Sheet, CellArea Area)
        {
            /// <summary>Whether the points are numbered through the tree of a treemap instead of the cells.</summary>
            public bool IsTree => Series.Get("layoutId") is "treemap" or "sunburst";

            public bool IsRow => IsTree ? ModernChart.DataOf(Root, Series).Child("strDim").Child("f").Get("dir") == "row" : Area.Row1 == Area.Row2 && Area.Column1 != Area.Column2;

            public int First => IsRow ? Area.Column1 : Area.Row1;
        }

        /// <summary>A point of a treemap by the row or column it begins in.</summary>
        public sealed record Branch(OpenXmlElement Point, int Line, int Level);

        public static IEnumerable<OpenXmlPart> PartsOf(WorkbookContext book)
            => book.Sheets.Select(s => s.Part.DrawingsPart).Concat(book.Part.ChartsheetParts.Select(c => c.DrawingsPart)).OfType<DrawingsPart>().SelectMany(d => d.ChartParts.Concat<OpenXmlPart>(d.ExtendedChartParts));

        private static List<OpenXmlElement> PointsOf(OpenXmlElement series)
        {
            IEnumerable<OpenXmlElement> In(OpenXmlElement? parent, params string[] names) => parent?.ChildElements.Where(e => names.Contains(e.LocalName)) ?? [];
            return [.. In(series, "dPt", "dataPt"), .. In(series.Child("dLbls"), "dLbl"), .. In(series.Child("dataLabels"), "dataLabel", "dataLabelHidden"), .. In(series.Child("layoutPr").Child("subtotals"), "idx")];
        }

        private static (OpenXmlElement? element, string attribute) NumberOf(OpenXmlElement point)
            => point.LocalName is "dPt" or "dLbl" ? (point.Child("idx"), "val") : (point, point.LocalName == "idx" ? "val" : "idx");

        private static int IndexOf(OpenXmlElement point) => NumberOf(point) is var (element, attribute) && int.TryParse(element.Get(attribute), NumberStyles.None, CultureInfo.InvariantCulture, out int index) ? index : -1;

        private static void SetIndex(OpenXmlElement point, int index)
        {
            var (element, attribute) = NumberOf(point);
            element?.SetAttribute(new OpenXmlAttribute(attribute, "", index.ToString(CultureInfo.InvariantCulture)));
        }

        /// <summary>The series of a chart that have points of their own and take their data from cells.</summary>
        public static List<Spot> Of(WorkbookContext book, OpenXmlElement root)
        {
            var result = new List<Spot>();
            foreach (var series in root.Descendants().Where(e => e.LocalName is "ser" or "series" && PointsOf(e).Count > 0))
            {
                var data = ModernChart.DataOf(root, series);
                bool isTree = series.Get("layoutId") is "treemap" or "sunburst";
                var formula = series.LocalName == "series" ? data.Child(isTree ? "strDim" : "numDim").Child("f")?.InnerText
                    : ModernChart.Formulas(series.Child("val") ?? series.Child("yVal") ?? series).FirstOrDefault()?.Text;
                if (ModernChart.AreaOf(book, formula) is var (sheet, area)) result.Add(new Spot(root, series, sheet, area));
            }
            return result;
        }

        /// <summary>Give every point its new numbers. Without any it is removed, and with several it is repeated.</summary>
        public static void Move(Spot spot, Func<int, IEnumerable<int>> numbers)
        {
            foreach (var group in PointsOf(spot.Series).GroupBy(p => p.Parent!).ToList())
            {
                var moved = group.SelectMany(p => numbers(IndexOf(p)).Distinct().Select((n, i) => (n, point: i == 0 ? p : p.CloneNode(true))).ToList()).OrderBy(p => p.n).ToList();
                Place(group.Key, group.ToList(), moved);
            }
        }

        private static void Place(OpenXmlElement parent, List<OpenXmlElement> old, List<(int number, OpenXmlElement point)> points)
        {
            // Different kinds of points have places of their own.
            foreach (var kind in old.GroupBy(p => p.LocalName))
            {
                var mark = kind.First().InsertBeforeSelf(new OpenXmlUnknownElement("mark"));
                foreach (var point in kind) point.Remove();
                foreach (var (number, point) in points.Where(p => p.point.LocalName == kind.Key))
                {
                    SetIndex(point, number);
                    mark.InsertBeforeSelf(point);
                }
                mark.Remove();
            }
        }

        #region treemaps

        /// <summary>The points of a treemap by their cells.</summary>
        public static List<Branch> BranchesOf(Spot spot)
        {
            var nodes = NodesOf(spot).ToDictionary(n => n.Index);
            return PointsOf(spot.Series).Where(p => nodes.ContainsKey(IndexOf(p))).Select(p => new Branch(p, spot.First + nodes[IndexOf(p)].Rows[0], nodes[IndexOf(p)].Level)).ToList();
        }

        /// <summary>Number the points of a treemap by the cells they belong to now.</summary>
        public static void Attach(WorkbookContext book, Spot old, IEnumerable<(Branch branch, IEnumerable<int> lines)> branches)
        {
            var spot = ModernChart.AreaOf(book, ModernChart.DataOf(old.Root, old.Series).Child("strDim").Child("f")?.InnerText) is var (sheet, area) ? old with { Sheet = sheet, Area = area } : null;
            var nodes = spot == null ? [] : NodesOf(spot).SelectMany(n => n.Rows.Select(r => (key: (r, n.Level), n.Index))).ToDictionary(n => n.key, n => n.Index);
            var numbers = branches.Select(b => (b.branch.Point, numbers: b.lines.Select(l => nodes.GetValueOrDefault((l - (spot?.First ?? 0), b.branch.Level), -1)).Where(n => n >= 0).ToHashSet())).ToList();
            foreach (var group in numbers.GroupBy(n => n.Point.Parent!).ToList())
            {
                // Two groups may have become one.
                var points = group.SelectMany(p => p.numbers.Select((n, i) => (n, point: i == 0 ? p.Point : p.Point.CloneNode(true)))).DistinctBy(p => (p.n, p.point.LocalName)).OrderBy(p => p.n).ToList();
                Place(group.Key, group.Select(g => g.Point).ToList(), points);
            }
        }

        private static IEnumerable<ModernChart.Node> NodesOf(Spot spot)
        {
            IEnumerable<ModernChart.Node> All(IEnumerable<ModernChart.Node> nodes) => nodes.SelectMany(n => All(n.Children).Prepend(n));
            return All(ModernChart.Tree(ModernChart.LevelsOf(spot.Sheet, spot.Area, spot.IsRow), []));
        }

        #endregion

        /// <summary>Let the points follow an operation on a sheet. The result finishes the work once the cells have moved.</summary>
        /// <param name="withTrees">Whether to number the points of treemaps, which depends on the names in the cells.</param>
        public static Action Follow(SheetContext sheet, ShiftOperation op, bool withTrees)
        {
            var trees = new List<(Spot spot, List<(Branch, IEnumerable<int>)> branches)>();
            foreach (var part in PartsOf(sheet.Book))
            {
                foreach (var spot in Of(sheet.Book, part.RootElement!).Where(s => s.Sheet == sheet && (withTrees || !s.IsTree)))
                {
                    if (op.Map(spot.Area) is not { } area) continue;
                    IEnumerable<int> Lines(int line)
                    {
                        var cell = spot.IsRow ? new CellArea(spot.Area.Row1, line, spot.Area.Row1, line) : new CellArea(line, spot.Area.Column1, line, spot.Area.Column1);
                        return op.Map(cell) is { } moved ? [spot.IsRow ? moved.Column1 : moved.Row1] : [];
                    }
                    if (spot.IsTree) trees.Add((spot, BranchesOf(spot).Select(b => (b, (IEnumerable<int>)Lines(b.Line).ToList())).ToList()));
                    else Move(spot, i => i < 0 ? [] : Lines(spot.First + i).Select(l => l - (spot.IsRow ? area.Column1 : area.Row1)));
                }
            }
            return () => { foreach (var (spot, branches) in trees) Attach(sheet.Book, spot, branches); };
        }
    }
}
