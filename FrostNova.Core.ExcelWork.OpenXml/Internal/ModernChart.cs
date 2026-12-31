using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// The charts introduced with Excel 2016, such as waterfalls and treemaps. They are stored in parts and elements of
    /// their own, and Excel refers to their cells through hidden names ("_xlchart.v1.0").
    /// </summary>
    internal static class ModernChart
    {
        public const string Namespace = "http://schemas.microsoft.com/office/drawing/2014/chartex";
        private const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        /// <summary>The elements below a drawing that refer to charts, old and new ones.</summary>
        public static IEnumerable<OpenXmlElement> References(OpenXmlElement drawing)
            => drawing.Descendants().Where(e => e is C.ChartReference || e.LocalName == "chart" && e.NamespaceUri == Namespace);

        public static string? RelationOf(OpenXmlElement reference) => reference.GetAttributes().FirstOrDefault(a => a.LocalName == "id" && a.NamespaceUri == Relationships).Value;

        public static void SetRelation(OpenXmlElement reference, string id) => reference.SetAttribute(new OpenXmlAttribute("r", "id", Relationships, id));

        /// <summary>The elements of a chart, old or new, that hold formulas.</summary>
        public static IEnumerable<OpenXmlLeafTextElement> Formulas(OpenXmlElement chart)
            => chart.Descendants().OfType<OpenXmlLeafTextElement>().Where(e => e is C.Formula || e.LocalName == "f" && e.NamespaceUri == Namespace);

        public static OpenXmlElement? Child(this OpenXmlElement? parent, string name) => parent?.ChildElements.FirstOrDefault(e => e.LocalName == name);

        public static string? Get(this OpenXmlElement? element, string attribute) => element?.GetAttributes().FirstOrDefault(a => a.LocalName == attribute).Value;

        /// <summary>The cells a formula of a chart stands for, looking up a hidden name.</summary>
        public static string Resolve(WorkbookContext book, string formula)
            => formula.StartsWith("_xlchart.", StringComparison.OrdinalIgnoreCase)
                && book.Xml.DefinedNames?.Elements<S.DefinedName>().FirstOrDefault(d => string.Equals(d.Name?.Value, formula, StringComparison.OrdinalIgnoreCase)) is { } name ? name.Text : formula;

        /// <summary>Let the charts of a sheet refer to their cells directly, because a copy shares the names with the original.</summary>
        public static void Resolve(WorkbookContext book, SheetContext sheet)
        {
            foreach (var part in sheet.Part.DrawingsPart?.ExtendedChartParts ?? [])
            {
                foreach (var formula in Formulas(part.RootElement!).ToList()) formula.Text = Resolve(book, formula.Text);
            }
        }

        /// <summary>Where a series of a newer chart has its data.</summary>
        public static OpenXmlElement? DataOf(OpenXmlElement space, OpenXmlElement series)
            => space.Child("chartData")?.ChildElements.FirstOrDefault(d => d.LocalName == "data" && d.Get("id") == series.Child("dataId").Get("val"));

        /// <summary>The names of the levels in each row (or column) of the categories.</summary>
        public static List<string[]> LevelsOf(SheetContext sheet, CellArea area, bool isRow)
        {
            var (count, levels) = isRow ? (area.Column2 - area.Column1 + 1, area.Row2 - area.Row1 + 1) : (area.Row2 - area.Row1 + 1, area.Column2 - area.Column1 + 1);
            return Enumerable.Range(0, count).Select(i => Enumerable.Range(0, levels).Select(l => (isRow ? sheet.GetValue(area.Row1 + l, area.Column1 + i) : sheet.GetValue(area.Row1 + i, area.Column1 + l))?.ToString() ?? "").ToArray()).ToList();
        }

        /// <summary>The single area a formula of a chart refers to.</summary>
        public static (SheetContext sheet, CellArea area)? AreaOf(WorkbookContext book, string? formula)
        {
            if (string.IsNullOrEmpty(formula)) return null;
            formula = Resolve(book, formula);
            int split = formula.LastIndexOf('!');
            return split > 0 && !formula.Contains(',') && book.Find(formula.Substring(0, split).Trim('\'').Replace("''", "'")) is { } sheet && FormulaRef.TryParse(formula.Substring(split + 1), out var reference) ? (sheet, reference.Area) : null;
        }

        /// <summary>Insert an element at the place the format asks for.</summary>
        public static T Insert<T>(OpenXmlElement parent, T child, params string[] order) where T : OpenXmlElement
        {
            int rank = Array.IndexOf(order, child.LocalName);
            var after = parent.ChildElements.LastOrDefault(e => Array.IndexOf(order, e.LocalName) is var r && r >= 0 && r <= rank);
            if (after != null) after.InsertAfterSelf(child);
            else parent.PrependChild(child);
            return child;
        }

        /// <summary>A node of a treemap. The levels are the columns of the categories.</summary>
        public sealed class Node(string name, int index)
        {
            public string Name => name;
            /// <summary>The number Excel gives the node: parents before their children, in the order of the data.</summary>
            public int Index { get; set; } = index;
            public double Value;
            public string Text = "";
            public List<Node> Children { get; } = [];
            /// <summary>The rows of the data the node stands for, counted from 0.</summary>
            public List<int> Rows { get; } = [];
            public int Level;
        }

        /// <summary>
        /// Build the tree of a treemap. An empty cell continues the group above it; a row that ends early is a leaf there.
        /// </summary>
        public static List<Node> Tree(IReadOnlyList<string[]> rows, IReadOnlyList<double?> values, IReadOnlyList<string>? texts = null)
        {
            var root = new Node("", -1);
            var last = new string[rows.Count == 0 ? 0 : rows.Max(r => r.Length)];
            for (int i = 0; i < rows.Count; i++)
            {
                var path = rows[i].ToArray();
                int depth = Array.FindLastIndex(path, p => p.Length > 0) + 1;
                if (depth == 0) (path, depth) = ([.. path.Take(0), ""], 1);
                bool continues = true;
                for (int k = 0; k < depth; k++)
                {
                    if (path[k].Length == 0 && continues && k < depth - 1) path[k] = last.ElementAtOrDefault(k) ?? "";
                    else if (path[k].Length > 0) continues = path[k] == last.ElementAtOrDefault(k);
                }
                for (int k = 0; k < last.Length; k++) last[k] = k < depth ? path[k] : "";
                if (i >= values.Count || values[i] is not { } value || value <= 0) value = 0;
                var node = root;
                for (int k = 0; k < depth; k++)
                {
                    // The innermost level holds the values; equal names there stay apart.
                    var next = k < depth - 1 ? node.Children.FirstOrDefault(c => c.Name == path[k] && c.Children.Count > 0) : null;
                    if (next == null) node.Children.Add(next = new Node(path[k], 0));
                    node = next;
                    node.Value += value;
                    node.Level = k;
                    node.Rows.Add(i);
                }
                node.Text = texts != null && i < texts.Count ? texts[i] : "";
            }
            int number = 0;
            void Count(Node node) { foreach (var child in node.Children) { child.Index = number++; Count(child); } }
            Count(root);
            return root.Children;
        }

        /// <summary>
        /// Divide a rectangle into parts of a pleasant shape, the largest first ("squarified treemap" of Bruls, Huizing and
        /// van Wijk). Like Excel, prefer parts that are a little higher than wide.
        /// </summary>
        public static List<(Node node, double x, double y, double width, double height)> Squarify(IEnumerable<Node> nodes, double x, double y, double width, double height)
        {
            const double shape = 1.27;
            var rest = nodes.Where(n => n.Value > 0).OrderByDescending(n => n.Value).ToList();
            var result = new List<(Node, double, double, double, double)>();
            double total = rest.Sum(n => n.Value);
            int start = 0;
            while (start < rest.Count && width > 0 && height > 0)
            {
                // A square counts as wide, also when it is not quite one.
                bool isWide = width * 1.003 >= height;
                double side = isWide ? height : width, area = width * height / total, sum = 0, worst = double.PositiveInfinity;
                int end = start;
                while (end < rest.Count)
                {
                    double next = sum + rest[end].Value * area, thick = next / side;
                    double ratio = Enumerable.Range(start, end - start + 1).Select(i => rest[i].Value * area / thick).Max(length => (isWide ? length / thick : thick / length) is var s ? Math.Max(s / shape, shape / s) : 0);
                    if (ratio > worst) break;
                    (sum, worst) = (next, ratio);
                    end++;
                }
                double depth = sum / side, at = 0;
                for (int i = start; i < end; i++)
                {
                    double length = rest[i].Value * area / depth;
                    result.Add(isWide ? (rest[i], x, y + at, depth, length) : (rest[i], x + at, y, length, depth));
                    at += length;
                    total -= rest[i].Value;
                }
                if (isWide) (x, width) = (x + depth, width - depth);
                else (y, height) = (y + depth, height - depth);
                start = end;
            }
            return result;
        }
    }
}
