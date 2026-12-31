using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Templates
{
    internal sealed partial class TemplateFiller
    {
        /// <summary>A copy of a drawing on repeated rows or columns.</summary>
        private sealed record DrawingCopy(OpenXmlCompositeElement Anchor, Dictionary<string, OpenXmlPartRootElement> Charts, Dictionary<string, string> Settings);

        private readonly List<(OpenXmlCompositeElement original, List<DrawingCopy> copies)> _drawings = new();
        private readonly Dictionary<OpenXmlCompositeElement, FormControlStore.Entry> _controls = new();
        private bool _hasTexts;

        private void EvaluateDrawings()
        {
            if (sheet.Part.DrawingsPart is { WorksheetDrawing: { } drawing } part)
            {
                foreach (var control in sheet.FormControls.All()) if (control.Shape.Ancestors<AlternateContent>().LastOrDefault() is { } whole) _controls[whole] = control;
                foreach (var anchor in drawing.ChildElements.OfType<OpenXmlCompositeElement>().ToList())
                {
                    var name = anchor.Descendants<X.NonVisualDrawingProperties>().FirstOrDefault()?.Name?.Value ?? "drawing";
                    var charts = ModernChart.References(anchor).Select(ModernChart.RelationOf).OfType<string>().Distinct().Where(id => part.GetPartById(id) is ChartPart or ExtendedChartPart).ToDictionary(id => id, id => part.GetPartById(id).RootElement!);
                    var from = AnchorStore.Unwrap(anchor).GetFirstChild<X.FromMarker>();
                    int row = from == null ? 0 : int.Parse(from.RowId!.Text) + 1, column = from == null ? 0 : int.Parse(from.ColumnId!.Text) + 1;
                    if (from == null || _rows.BandAt(row) == null && _columns.BandAt(column) == null)
                    {
                        // It stays where it is, and only its texts are filled in.
                        foreach (var root in charts.Values.Prepend<OpenXmlElement>(anchor)) FillTexts(root.CloneNode(true), name, ScopesOf(null, null));
                        continue;
                    }
                    var copies = new List<DrawingCopy>();
                    foreach (var (line, rowCopy) in _rows.BandAt(row) == null ? [(_rows.Place(row), null)] : _rows.CopiesOf(row).Select(c => (c.line, (Copy?)c.copy)))
                    {
                        foreach (var (left, columnCopy) in ColumnsOf(column))
                        {
                            var scopes = ScopesOf(rowCopy, columnCopy);
                            var copy = (OpenXmlCompositeElement)anchor.CloneNode(true);
                            FillTexts(copy, name, scopes);
                            foreach (var marker in AnchorStore.Unwrap(copy).ChildElements.OfType<X.MarkerType>())
                            {
                                marker.RowId!.Text = (int.Parse(marker.RowId.Text) + line - row).ToString();
                                marker.ColumnId!.Text = (int.Parse(marker.ColumnId.Text) + left - column).ToString();
                            }
                            foreach (var shape in copy.Descendants<X.Shape>()) if (shape.TextLink?.Value is { Length: > 0 } link) shape.TextLink = Map(link, sheet.Name, rowCopy, columnCopy, isTemplate: true, isDrawing: true);
                            var spaces = new Dictionary<string, OpenXmlPartRootElement>();
                            foreach (var (id, space) in charts)
                            {
                                var chart = (OpenXmlPartRootElement)space.CloneNode(true);
                                FillTexts(chart, name, scopes);
                                MovePoints(chart, rowCopy, columnCopy, isDrawing: true);
                                foreach (var series in SeriesOf(chart).ToList()) if (Repeated(series, sheet.Name, name, rowCopy, columnCopy) is { } several) Replace(series, several);
                                foreach (var formula in ModernChart.Formulas(chart).Where(f => !_mapped.Contains(f))) formula.Text = Try(name, () => Map(formula.Text, sheet.Name, rowCopy, columnCopy, isTemplate: true, isDrawing: true)) ?? "";
                                Forget(chart);
                                spaces[id] = chart;
                            }
                            var settings = new Dictionary<string, string>();
                            if (_controls.TryGetValue(anchor, out var control))
                            {
                                foreach (var setting in new[] { "fmlaLink", "fmlaRange" })
                                {
                                    if (control[setting] is { Length: > 0 } formula) settings[setting] = Try(name, () => Map(formula, sheet.Name, rowCopy, columnCopy, isTemplate: true, isDrawing: true)) ?? "";
                                }
                            }
                            copies.Add(new DrawingCopy(copy, spaces, settings));
                        }
                    }
                    _drawings.Add((anchor, copies));
                }
            }
            FindRepeatedSeries();
            foreach (var text in HeaderTexts()) if (Tag.AreIn(text.Text)) { _hasTexts = true; Try("header", () => Tag.Render(Tag.Parse(text.Text), ScopesOf(null, null), culture)); }
        }

        private IEnumerable<OpenXmlLeafTextElement> HeaderTexts() => sheet.Xml.GetFirstChild<S.HeaderFooter>()?.ChildElements.OfType<OpenXmlLeafTextElement>() ?? [];

        #region series

        private readonly List<(OpenXmlElement series, List<OpenXmlElement> copies)> _series = new();
        private readonly HashSet<OpenXmlElement> _mapped = new();

        private static IEnumerable<OpenXmlElement> SeriesOf(OpenXmlElement chart) => chart.Descendants().Where(e => e.LocalName == "ser");

        /// <summary>Charts that stay as one, on any sheet.</summary>
        private void FindRepeatedSeries()
        {
            if (_rows.Bands.Count + _columns.Bands.Count == 0) return;
            var own = _drawings.SelectMany(d => ModernChart.References(d.original)).Select(r => sheet.Part.DrawingsPart!.GetPartById(ModernChart.RelationOf(r)!)).ToHashSet();
            foreach (var other in sheet.Book.Sheets)
            {
                foreach (var part in other.Part.DrawingsPart?.ChartParts.Where(p => !own.Contains(p)) ?? [])
                {
                    foreach (var series in SeriesOf(part.ChartSpace!)) if (Repeated(series, other.Name, "chart", null, null) is { } copies) _series.Add((series, copies));
                }
            }
        }

        /// <summary>
        /// A series for each copy of the row or column that holds its name. Values that grow in both directions need
        /// one for each column in any case. Null when the one series just grows.
        /// </summary>
        private List<OpenXmlElement>? Repeated(OpenXmlElement series, string host, string place, Copy? row, Copy? column)
        {
            CellArea? Area(params string[] parts)
            {
                CellArea? area = null;
                if (series.ChildElements.FirstOrDefault(e => parts.Contains(e.LocalName))?.Descendants<C.Formula>().FirstOrDefault() is not { } formula) return null;
                FormulaRewriter.RewriteText(formula.Text, (target, r, _) => { if (string.Equals(target ?? host, sheet.Name, StringComparison.OrdinalIgnoreCase)) area ??= r.Area; return null; });
                return area;
            }
            if (Area("val", "yVal") is not { } values) return null;
            var (name, labels) = (Area("tx"), Area("cat", "xVal"));
            bool growsDown = _rows.Touches(values.Row1, values.Row2), growsRight = _columns.Touches(values.Column1, values.Column2);
            bool byRow = growsDown && name is { } n && _rows.BandAt(n.Row1) != null && !(labels is { } l && _rows.Touches(l.Row1, l.Row2));
            bool byColumn = !byRow && growsRight && (growsDown || name is { } m && _columns.BandAt(m.Column1) != null && !(labels is { } k && _columns.Touches(k.Column1, k.Column2)));
            if (!byRow && !byColumn) return null;

            var axis = byRow ? _rows : _columns;
            int line = byRow ? values.Row1 : values.Column1;
            if (axis.BandAt(line) == null) return null;
            var within = byRow ? row : column;
            var result = new List<OpenXmlElement>();
            foreach (var (position, copy) in axis.CopiesOf(line))
            {
                if (within != null && (position < within.First || position > within.Last)) continue;
                var root = series.Ancestors().Last().CloneNode(true);
                var one = SeriesOf(root).ElementAt(SeriesOf(series.Ancestors().Last()).TakeWhile(s => s != series).Count());
                MovePoints(root, byRow ? copy : row, byRow ? column : copy, isDrawing: true);
                one.Remove();
                foreach (var formula in one.Descendants<C.Formula>())
                {
                    formula.Text = Try(place, () => Map(formula.Text, host, byRow ? copy : row, byRow ? column : copy, isTemplate: true, isDrawing: true)) ?? "";
                    _mapped.Add(formula);
                }
                if (result.Count > 0)
                {
                    // The next colors of the theme, as when a series is added in Excel.
                    foreach (var color in one.Descendants<A.SchemeColor>().Where(c => c.Val?.InnerText is { Length: 7 } v && v.StartsWith("accent")))
                    {
                        color.SetAttribute(new OpenXmlAttribute("val", "", $"accent{(color.Val!.InnerText![6] - '1' + result.Count) % 6 + 1}"));
                    }
                    foreach (var extension in one.ChildElements.Where(e => e.LocalName == "extLst").ToList()) extension.Remove();
                }
                result.Add(one);
            }
            if (result.Count > 255) Try<string>(place, () => throw new NotSupportedException($"a chart can have up to 255 series, but the data makes {result.Count}"));
            return result;
        }

        private static void Replace(OpenXmlElement series, List<OpenXmlElement> copies)
        {
            var chart = series.Ancestors().Last();
            foreach (var copy in copies) series.InsertBeforeSelf(copy);
            // A chart without any series would lose its kind.
            if (copies.Count > 0) series.Remove();
            uint number = 0;
            foreach (var one in SeriesOf(chart))
            {
                foreach (var name in new[] { "idx", "order" }) one.ChildElements.FirstOrDefault(e => e.LocalName == name)?.SetAttribute(new OpenXmlAttribute("val", "", number.ToString()));
                number++;
            }
        }

        #endregion

        /// <summary>Points of treemaps, which are counted once the names are filled in.</summary>
        private readonly List<(ChartPoints.Spot spot, List<(ChartPoints.Branch, IEnumerable<int>)> branches)> _branches = new();

        /// <summary>Repeat colors, labels and totals of points along with their cells, before the formulas of the chart change.</summary>
        /// <param name="isDrawing">Whether the chart still has the positions of the template, not those after making room.</param>
        /// <param name="isTree">Whether to look only at treemaps or only at others.</param>
        private void MovePoints(OpenXmlElement chart, Copy? row, Copy? column, bool isDrawing, bool? isTree = null)
        {
            foreach (var spot in ChartPoints.Of(sheet.Book, chart).Where(s => s.Sheet == sheet && s.IsTree == (isTree ?? s.IsTree)))
            {
                var (axis, host) = spot.IsRow ? (_columns, column) : (_rows, row);
                int Original(int line) => isDrawing ? line : axis.Original(line);
                List<int> Lines(int from, int to) => axis.Resolve(from, to, true, true, host, isDrawing).SelectMany(s => Enumerable.Range(s.from, Math.Max(0, s.to - s.from + 1))).ToList();
                if (spot.IsTree)
                {
                    _branches.Add((spot, ChartPoints.BranchesOf(spot).Select(b => (b, (IEnumerable<int>)Lines(b.Line, b.Line))).ToList()));
                    continue;
                }
                var all = Lines(Original(spot.First), Original(spot.IsRow ? spot.Area.Column2 : spot.Area.Row2)).Select((line, i) => (line, i)).DistinctBy(l => l.line).ToDictionary(l => l.line, l => l.i);
                ChartPoints.Move(spot, i => i < 0 ? [] : Lines(Original(spot.First + i), Original(spot.First + i)).Where(all.ContainsKey).Select(l => all[l]));
            }
        }

        /// <summary>Remove the values a chart keeps of its cells, which the program that shows it reads anew.</summary>
        private static void Forget(OpenXmlElement chart)
        {
            foreach (var cache in chart.Descendants().Where(e => e is C.NumberingCache or C.StringCache or C.MultiLevelStringCache || e.LocalName == "lvl" && e.NamespaceUri == ModernChart.Namespace).ToList()) cache.Remove();
        }

        /// <summary>Fill in the texts of shapes and charts, keeping the format of each part.</summary>
        private void FillTexts(OpenXmlElement root, string place, Scopes scopes)
        {
            foreach (var paragraph in root.Descendants<A.Paragraph>())
            {
                var texts = paragraph.Descendants<A.Text>().ToList();
                var all = string.Concat(texts.Select(t => t.Text));
                if (!Tag.AreIn(all)) continue;
                _hasTexts = true;
                if (!texts.All(t => IsWhole(t.Text) && Tag.Parse(t.Text).Where((x, i) => x.Kind is not (Tag.TagKind.Text or Tag.TagKind.Value)).All(x => x.End >= 0 || x.Kind == Tag.TagKind.Close)))
                {
                    // A tag that is spread over several parts takes the format of the first one.
                    texts[0].Text = all;
                    foreach (var rest in texts.Skip(1)) rest.Text = "";
                }
                foreach (var text in texts) if (Tag.AreIn(text.Text)) text.Text = Try(place, () => Tag.Render(Tag.Parse(text.Text), scopes, culture)) ?? "";
            }
            // The newer charts keep titles without a format of their own as plain texts.
            foreach (var text in root.Descendants().OfType<OpenXmlLeafTextElement>().Where(e => e.LocalName == "v" && e.NamespaceUri == ModernChart.Namespace && e.Ancestors().Any(a => a.LocalName == "title") && Tag.AreIn(e.Text)).ToList())
            {
                _hasTexts = true;
                text.Text = Try(place, () => Tag.Render(Tag.Parse(text.Text), scopes, culture)) ?? "";
            }
        }

        private void WriteDrawings()
        {
            if (sheet.Part.DrawingsPart is { WorksheetDrawing: { } drawing } part)
            {
                var repeated = _drawings.Select(d => d.original).ToHashSet();
                foreach (var anchor in drawing.ChildElements.Where(a => !repeated.Contains(a)).ToList()) FillTexts(anchor, "", ScopesOf(null, null));
                foreach (var chart in part.ChartParts.Concat<OpenXmlPart>(part.ExtendedChartParts).ToList()) if (!_drawings.Any(d => ModernChart.References(d.original).Any(r => ModernChart.RelationOf(r) == part.GetIdOfPart(chart)))) FillTexts(chart.RootElement!, "", ScopesOf(null, null));

                uint id = drawing.Descendants<X.NonVisualDrawingProperties>().Select(p => p.Id?.Value ?? 0).DefaultIfEmpty(1u).Max();
                foreach (var (original, copies) in _drawings)
                {
                    OpenXmlElement last = original;
                    foreach (var ((anchor, charts, settings), index) in copies.Select((c, i) => (c, i)))
                    {
                        foreach (var properties in anchor.Descendants<X.NonVisualDrawingProperties>())
                        {
                            if (index == 0) continue;
                            properties.Id = ++id;
                            properties.Name = $"{properties.Name?.Value} ({index + 1})";
                        }
                        foreach (var (relation, space) in charts)
                        {
                            var source = part.GetPartById(relation);
                            OpenXmlPart chart = source is ChartPart ? part.AddNewPart<ChartPart>() : part.AddNewPart<ExtendedChartPart>();
                            foreach (var child in source.Parts) chart.AddPart(child.OpenXmlPart, child.RelationshipId);
                            if (chart is ChartPart old) old.ChartSpace = (C.ChartSpace)space;
                            else ((ExtendedChartPart)chart).ChartSpace = (DocumentFormat.OpenXml.Office2016.Drawing.ChartDrawing.ChartSpace)space;
                            foreach (var reference in ModernChart.References(anchor).Where(r => ModernChart.RelationOf(r) == relation).ToList()) ModernChart.SetRelation(reference, part.GetIdOfPart(chart));
                        }
                        last.InsertAfterSelf(anchor);
                        last = anchor;
                        if (!_controls.TryGetValue(original, out var control)) continue;
                        var own = index == 0 ? control : sheet.FormControls.Copy(control, anchor.Descendants<X.Shape>().First());
                        foreach (var (setting, value) in settings) own[setting] = value;
                    }
                    if (copies.Count == 0 && _controls.TryGetValue(original, out var gone)) sheet.FormControls.Remove(gone);
                    var replaced = ModernChart.References(original).Select(ModernChart.RelationOf).OfType<string>().Distinct().ToList();
                    original.Remove();
                    foreach (var chart in replaced) if (part.GetPartById(chart) is ChartPart or ExtendedChartPart) part.DeletePart(chart);
                }
            }
            // Charts anywhere may show the rows that were added.
            foreach (var chart in sheet.Book.Sheets.SelectMany(s => s.Part.DrawingsPart is { } p ? p.ChartParts.Concat<OpenXmlPart>(p.ExtendedChartParts) : []))
            {
                if (ModernChart.Formulas(chart.RootElement!).Any(f => MayRefer(null, f.Text))) Forget(chart.RootElement!);
            }
            foreach (var text in HeaderTexts())
            {
                if (!Tag.AreIn(text.Text)) continue;
                var filled = Tag.Parse(text.Text);
                text.Text = Tag.Render(filled, ScopesOf(null, null), culture, HeaderFooter.Escape);
                if (text.Text.Length > 255) throw new TemplateException([$"{sheet.Name}: a header or footer can have up to 255 characters, but '{text.Text}' has more"]);
            }
        }
    }
}
