using System.Drawing;
using System.Text;
using DocumentFormat.OpenXml;
using FrostNova.Core.ExcelWork.Internal.Calculation;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    internal sealed partial class SheetPrinter
    {
        #region links

        private Dictionary<(int row, int column), (string target, string tooltip)>? _links;

        /// <summary>The links of the cells, those of the HYPERLINK function included.</summary>
        private Dictionary<(int row, int column), (string target, string tooltip)> Links()
        {
            if (_links != null) return _links;
            _links = [];
            var shown = PrintAreas()[0];
            foreach (var link in _sheet.Xml.GetFirstChild<S.Hyperlinks>()?.Elements<S.Hyperlink>() ?? [])
            {
                if (!CellArea.TryParse(link.Reference?.Value, out var area)) continue;
                var target = link.Id?.Value is { } id ? _sheet.Part.HyperlinkRelationships.FirstOrDefault(r => r.Id == id)?.Uri.OriginalString ?? "" : "";
                if (link.Location?.Value is { Length: > 0 } location) target += "#" + location;
                for (int r = Math.Max(area.Row1, shown.Row1); r <= Math.Min(area.Row2, shown.Row2); r++)
                    for (int c = Math.Max(area.Column1, shown.Column1); c <= Math.Min(area.Column2, shown.Column2); c++) _links[(r, c)] = (target, link.Tooltip?.Value ?? "");
            }
            foreach (var (row, column, cell) in _sheet.CellsIn(shown))
            {
                if (cell.CellFormula?.Text is not { } text || !text.StartsWith("HYPERLINK(", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (FormulaParser.Parse(text) is not CallNode { Arguments.Count: > 0 } call) continue;
                    var scope = new Scope(_sheet, row, column, false, 1);
                    if (_calculator.Scalar(_calculator.Evaluate(call.Arguments[0], scope), scope) is string target) _links[(row, column)] = (target, "");
                }
                catch (UnsupportedFormulaException e) { _omit($"The link of {new CellArea(row, column, row, column)} could not be calculated: {e.Message}"); }
            }
            return _links;
        }

        public IEnumerable<string> LinkTargets() => Links().Values.Select(l => l.target);

        #endregion

        private static string Css(Color color) => color.A < 255 ? $"rgba({color.R},{color.G},{color.B},{HtmlJob.N(color.A / 255.0)})" : $"#{color.R:x2}{color.G:x2}{color.B:x2}";

        /// <summary>Points as CSS pixels.</summary>
        private static double Px(double points) => points * 96 / 72;

        private static string? Css(BorderLine line) => line.Style switch
        {
            BorderStyle.None => null, BorderStyle.Thin => "1px solid ", BorderStyle.Hair or BorderStyle.Dotted => "1px dotted ", BorderStyle.Dashed or BorderStyle.DashDot or BorderStyle.DashDotDot => "1px dashed ",
            BorderStyle.Medium => "2px solid ", BorderStyle.Thick => "3px solid ", BorderStyle.Double => "3px double ", _ => "2px dashed ",
        } is { } css ? css + Css(line.Color) : null;

        private static int Thickness(BorderLine line) => line.Style switch { BorderStyle.None => 0, BorderStyle.Medium or BorderStyle.MediumDashed or BorderStyle.MediumDashDot or BorderStyle.MediumDashDotDot => 2, BorderStyle.Thick or BorderStyle.Double => 3, BorderStyle.Thin or BorderStyle.Hair or BorderStyle.Dotted or BorderStyle.Dashed or BorderStyle.DashDot or BorderStyle.DashDotDot => 1, _ => 2 };

        /// <summary>The text of a cell without the marks for the layout; what stands for a gap takes its room but is not seen.</summary>
        private static string Escape(string text, HtmlJob job)
        {
            var result = new StringBuilder();
            int start = 0;
            for (int i = 0; i + 1 < text.Length; i++)
            {
                if (text[i] != Typesetter.Gap) continue;
                result.Append(HtmlJob.Escape(text[start..i])).Append(text[i + 1] == ' ' ? " " : $"<span{job.Look("visibility:hidden")}>{HtmlJob.Escape(text[i + 1].ToString())}</span>");
                start = i + 2;
                i++;
            }
            return result.Append(HtmlJob.Escape(text[start..])).ToString();
        }

        /// <summary>The look of a text in the usual font of its cell, which is left out where it is the same.</summary>
        private static string Css(TextFormat format, TextFormat? usual = null)
        {
            var css = new List<string>();
            void Add(string name, string value) => css.Add($"{name}:{value}");
            var family = string.Concat(format.Family.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '+'));
            if (usual?.Family != format.Family) Add("font-family", $"'{family}',sans-serif");
            if (usual?.Size != format.Size || format.Position != FontPosition.Normal) Add("font-size", HtmlJob.N(format.Size * (format.Position == FontPosition.Normal ? 1 : 0.65)) + "pt");
            if (format.Bold != (usual?.Bold ?? false)) Add("font-weight", format.Bold ? "bold" : "normal");
            if (format.Italic != (usual?.Italic ?? false)) Add("font-style", format.Italic ? "italic" : "normal");
            if (usual == null ? format.Color.ToArgb() != Color.Black.ToArgb() : usual.Color.ToArgb() != format.Color.ToArgb()) Add("color", Css(format.Color));
            if (format.Underline != UnderlineStyle.None || format.Strike) Add("text-decoration", $"{(format.Underline != UnderlineStyle.None ? "underline" : "")}{(format.Strike ? " line-through" : "")}{(format.Underline == UnderlineStyle.Double ? " double" : "")}".Trim());
            if (format.Position != FontPosition.Normal) Add("vertical-align", (format.Position == FontPosition.Superscript ? "super" : "sub") + ";line-height:0");
            return string.Join(";", css);
        }

        /// <summary>A part of a page as an image that stands at a place, all in points.</summary>
        private string Image(PrintPage page, double left, double top, double width, double height, double x, double y, string name, string description, HtmlJob job)
        {
            using var content = new MemoryStream();
            bool isVector = job.Options.DrawingFormat == ImageFileFormat.Svg;
            // Twice as many pixels, for sharp screens.
            PrintJob.WriteDrawing(page, left, top, width, height, content, new ImageOptions { Background = Color.Transparent, Scale = isVector ? 1 : 2 }, job.Options.DrawingFormat, _omit);
            return $"<img src=\"{HtmlJob.Escape(job.SourceOf(new HtmlImage(name, isVector ? "image/svg+xml" : "image/png", content.ToArray())))}\" alt=\"{HtmlJob.Escape(description)}\"{job.Look("position:absolute;max-width:none", $"left:{HtmlJob.N(Px(x))}px;top:{HtmlJob.N(Px(y))}px;width:{HtmlJob.N(Px(width))}px;height:{HtmlJob.N(Px(height))}px")}>";
        }

        /// <summary>Write the cells as a table, with the drawings above it.</summary>
        public void WriteHtml(StringBuilder html, HtmlJob job)
        {
            var area = PrintAreas()[0];
            if (_wanted == null && PrintAreas().Count > 1) _omit("Only the first of the print areas is shown.");
            var rows = Enumerable.Range(area.Row1, area.Row2 - area.Row1 + 1).Where(r => !IsHidden(r, 0)).ToList();
            var columns = Enumerable.Range(area.Column1, area.Column2 - area.Column1 + 1).Where(c => !IsHidden(0, c)).ToList();
            double width = _columns[area.Column2 + 1] - _columns[area.Column1], height = _rows[area.Row2 + 1] - _rows[area.Row1];
            html.Append($"<div{job.Look("position:relative", $"width:{HtmlJob.N(Px(width))}px")}>\n");
            html.Append($"<table{job.Look("border-collapse:collapse;border-spacing:0;table-layout:fixed", $"width:{HtmlJob.N(Px(width))}px")}>\n<colgroup>");
            foreach (int c in columns) html.Append($"<col style=\"width:{HtmlJob.N(Px(_columns[c + 1] - _columns[c]))}px\">");
            html.Append("</colgroup>\n");
            var edges = EdgesOf(area);
            var region = new Region(this, new PrintPage(width, height), area, 0, 0);
            foreach (int r in rows)
            {
                html.Append($"<tr style=\"height:{HtmlJob.N(Px(_rows[r + 1] - _rows[r]))}px\">");
                foreach (int c in columns)
                {
                    var cell = new CellArea(r, c, r, c);
                    var source = cell;
                    if (_merged.TryGetValue((r, c), out var merge))
                    {
                        source = merge;
                        cell = new CellArea(Math.Max(merge.Row1, area.Row1), Math.Max(merge.Column1, area.Column1), Math.Min(merge.Row2, area.Row2), Math.Min(merge.Column2, area.Column2));
                        // The cell stands where the first row and column that are not hidden meet.
                        if (r != Enumerable.Range(cell.Row1, cell.Row2 - cell.Row1 + 1).First(i => !IsHidden(i, 0)) || c != Enumerable.Range(cell.Column1, cell.Column2 - cell.Column1 + 1).First(i => !IsHidden(0, i))) continue;
                    }
                    WriteCell(html, job, region, edges, source, cell, cell != source || cell.Row1 != cell.Row2 || cell.Column1 != cell.Column2);
                }
                html.Append("</tr>\n");
            }
            html.Append("</table>\n");
            if (job.Options.IncludesDrawings)
            {
                foreach (var drawing in Drawings())
                {
                    double x = drawing.X - _columns[area.Column1], y = drawing.Y - _rows[area.Row1];
                    if (x >= width || y >= height || x + drawing.Width <= 0 || y + drawing.Height <= 0) continue;
                    var page = new PrintPage(drawing.X + drawing.Width, drawing.Y + drawing.Height);
                    DrawDrawing(page, drawing, drawing.X, drawing.Y, drawing.Width, drawing.Height);
                    if (page.Items.Count == 0) continue;
                    var (left, top, right, bottom) = drawing.Element is X.GraphicFrame ? (drawing.X, drawing.Y, drawing.X + drawing.Width, drawing.Y + drawing.Height) : page.Bounds();
                    const double edge = 0.75;
                    var properties = drawing.Element.Descendants<X.NonVisualDrawingProperties>().FirstOrDefault();
                    var name = properties?.Name?.Value ?? "";
                    var description = properties?.Description?.Value is { Length: > 0 } given ? given : name;
                    html.Append(Image(page, left - edge, top - edge, right - left + 2 * edge, bottom - top + 2 * edge, left - edge - _columns[area.Column1], top - edge - _rows[area.Row1], name, description, job)).Append('\n');
                }
            }
            html.Append("</div>\n");
        }

        private sealed record Edges(Dictionary<(int row, int column), BorderLine> Above, Dictionary<(int row, int column), BorderLine> Left);

        /// <summary>The lines above rows and left of columns. The stronger one of two neighbors counts.</summary>
        private Edges EdgesOf(CellArea area)
        {
            var result = new Edges([], []);
            static void Put(Dictionary<(int, int), BorderLine> edges, (int, int) key, BorderLine line)
            {
                if (line.Style != BorderStyle.None && (!edges.TryGetValue(key, out var other) || Region.Rank(line.Style) >= Region.Rank(other.Style))) edges[key] = line;
            }
            int Below(int row) { do row++; while (row < _rows.Length - 1 && IsHidden(row, 0)); return row; }
            int Beside(int column) { do column++; while (column < _columns.Length - 1 && IsHidden(0, column)); return column; }
            var around = new CellArea(Math.Max(1, area.Row1 - 1), Math.Max(1, area.Column1 - 1), Math.Min(area.Row2 + 1, _rows.Length - 2), Math.Min(area.Column2 + 1, _columns.Length - 2));
            foreach (var (row, column) in StyledCells(around))
            {
                if (IsHidden(row, column)) continue;
                var style = Look(row, column).Style;
                bool isMerged = _merged.TryGetValue((row, column), out var merge);
                if (!isMerged || row == merge.Row1) Put(result.Above, (row, column), style.TopBorder);
                if (!isMerged || row == merge.Row2) Put(result.Above, (Below(row), column), style.BottomBorder);
                if (!isMerged || column == merge.Column1) Put(result.Left, (row, column), style.LeftBorder);
                if (!isMerged || column == merge.Column2) Put(result.Left, (row, Beside(column)), style.RightBorder);
            }
            return result;
        }

        /// <param name="source">The whole merged area, whose first cell has the content.</param>
        /// <param name="cell">The part of it that is shown.</param>
        private void WriteCell(StringBuilder html, HtmlJob job, Region region, Edges edges, CellArea source, CellArea cell, bool isMerged)
        {
            var effect = Look(source.Row1, source.Column1);
            var style = effect.Style;
            double wide = _columns[cell.Column2 + 1] - _columns[cell.Column1], high = _rows[cell.Row2 + 1] - _rows[cell.Row1];
            var css = new List<string> { "padding:0" };

            // Lines and fills.
            int below = cell.Row2 + 1, beside = cell.Column2 + 1;
            while (below < _rows.Length - 1 && IsHidden(below, 0)) below++;
            while (beside < _columns.Length - 1 && IsHidden(0, beside)) beside++;
            bool IsFilled(int row, int column) => row >= 1 && column >= 1 && Look(_merged.TryGetValue((row, column), out var m) ? m.Row1 : row, m.Row1 > 0 ? m.Column1 : column).Style.Background != null;
            // Half of each line lies in the cell. What is higher than the rest would make the row higher.
            double lines = 0;
            void Edge(string side, Dictionary<(int, int), BorderLine> edge, (int row, int column) key, (int row, int column) neighbor)
            {
                int thickness = 0;
                if (edge.TryGetValue(key, out var line)) { css.Add($"border-{side}:{Css(line)}"); thickness = Thickness(line); }
                else if (job.Options.ShowsGridLines && style.Background == null && !IsFilled(neighbor.row, neighbor.column)) { css.Add($"border-{side}:1px solid {Css(GridLineColor)}"); thickness = 1; }
                if (side is "top" or "bottom") lines += thickness / 2.0;
            }
            Edge("top", edges.Above, (cell.Row1, cell.Column1), (cell.Row1 - 1, cell.Column1));
            Edge("bottom", edges.Above, (below, cell.Column1), (below, cell.Column1));
            Edge("left", edges.Left, (cell.Row1, cell.Column1), (cell.Row1, cell.Column1 - 1));
            Edge("right", edges.Left, (cell.Row1, beside), (cell.Row1, beside));
            if (style.Background is { } fill) css.Add("background-color:" + Css(fill));
            var own = new List<string>();
            if (effect.Bar is { } bar)
            {
                double inset = 2, room = Px(wide) - 2 * inset - 1;
                own.Add($"background-image:linear-gradient(to right,{Css(bar.Color)},{Css(bar.IsPlain ? bar.Color : Mix(bar.Color, Color.White, 0.85))});background-repeat:no-repeat;background-position:{HtmlJob.N(inset + room * bar.From)}px {inset}px;background-size:{HtmlJob.N(room * (bar.To - bar.From))}px {HtmlJob.N(Math.Max(0, Px(high) - 2 * inset - 1))}px");
            }

            var inside = new StringBuilder();
            object? value = null;
            var texts = effect.HidesValue ? [] : Texts(source.Row1, source.Column1, style, out value);
            if (texts.All(t => t.Text.Length == 0)) texts = [];
            bool isDrawn = texts.Count > 0 && (style.Rotation != 0 || style.IsVerticalText);
            bool hasDiagonal = style.Diagonal != DiagonalBorder.None && style.DiagonalBorder.Style != BorderStyle.None;
            if (effect.Icon != null || isDrawn || hasDiagonal)
            {
                css.Add("position:relative");
                var page = new PrintPage(wide, high);
                var alone = new Region(this, page, cell, 0, 0);
                if (effect.Icon is { } icon) alone.DrawIcon(icon.Set, icon.Index, 2.4, high, Math.Min(high, 12));
                if (hasDiagonal)
                {
                    var (thickness, dashes) = _rules.Border(style.DiagonalBorder.Style);
                    if (style.Diagonal.HasFlag(DiagonalBorder.Down)) page.Line(0, 0, wide, high, thickness, Shade(style.DiagonalBorder.Color), dashes);
                    if (style.Diagonal.HasFlag(DiagonalBorder.Up)) page.Line(0, high, wide, 0, thickness, Shade(style.DiagonalBorder.Color), dashes);
                }
                // Turned text is a picture that says what it shows.
                if (isDrawn) alone.DrawText(source, isMerged);
                if (page.Items.Count > 0)
                {
                    var (left, top, right, bottom) = page.Bounds();
                    if (isDrawn) (top, bottom) = (Math.Max(top, 0), Math.Min(bottom, high));
                    if (right > left && bottom > top) inside.Append(Image(page, left, top, right - left, bottom - top, left, top, new CellArea(source.Row1, source.Column1, source.Row1, source.Column1).ToString(), isDrawn ? string.Concat(texts.Select(t => t.Text)) : "", job));
                }
            }
            if (texts.Count > 0 && !isDrawn) WriteText(inside, css, own, job, region, source, cell, isMerged, effect, texts, value, wide, Math.Floor(Px(high) - lines) * 72 / 96);

            var attributes = new StringBuilder();
            if (job.NeededId(_sheet, source.Row1, source.Column1) is { } id) attributes.Append($" id=\"{id}\"");
            int rows = Enumerable.Range(cell.Row1, cell.Row2 - cell.Row1 + 1).Count(r => !IsHidden(r, 0)), columns = Enumerable.Range(cell.Column1, cell.Column2 - cell.Column1 + 1).Count(c => !IsHidden(0, c));
            if (rows > 1) attributes.Append($" rowspan=\"{rows}\"");
            if (columns > 1) attributes.Append($" colspan=\"{columns}\"");
            var link = Links().TryGetValue((source.Row1, source.Column1), out var found) ? found : default;
            var title = link.tooltip;
            if (string.IsNullOrEmpty(title) && job.Options.IncludesComments && Commented.Contains((source.Row1, source.Column1))) title = CommentStore.Get(_sheet, source.Row1, source.Column1)?.Text;
            if (!string.IsNullOrEmpty(title)) attributes.Append($" title=\"{HtmlJob.Escape(title)}\"");
            attributes.Append(job.Look(string.Join(";", css), own.Count > 0 ? string.Join(";", own) : null));
            var content = inside.ToString();
            if (content.Length > 0 && link.target != null)
            {
                if (job.AddressOf(_sheet, link.target) is { } address) content = $"<a href=\"{HtmlJob.Escape(address)}\"{job.Look("color:inherit;text-decoration:inherit")}>{content}</a>";
                else _omit($"The link of {new CellArea(source.Row1, source.Column1, source.Row1, source.Column1)} was left out: it leads to something the page does not have, or is not safe in one.");
            }
            html.Append("<td").Append(attributes).Append('>').Append(content).Append("</td>");
        }

        private HashSet<(int row, int column)>? _commented;
        private HashSet<(int row, int column)> Commented => _commented ??= CommentStore.Positions(_sheet).ToHashSet();

        private void WriteText(StringBuilder inside, List<string> css, List<string> own, HtmlJob job, Region region, CellArea source, CellArea cell, bool isMerged, RuleEffect effect, List<StyledText> texts, object? value, double wide, double high)
        {
            var style = effect.Style;
            var format = Format(style);
            var font = _fonts.Find(format.Family, false, false).Face;
            double size = _rules.DeviceSize(format.Size), left = _rules.InsetLeft(font, size, 1), right = _rules.InsetRight(font, size, 1);
            bool isText = value is string;
            var horizontal = style.HorizontalAlignment;
            if (horizontal == HorizontalAlignment.General) horizontal = value switch { double => HorizontalAlignment.Right, string => HorizontalAlignment.Left, _ => HorizontalAlignment.Center };
            double indent = 3 * style.Indent * font.Advance(font.Glyph(' ')) * size;
            if (horizontal is HorizontalAlignment.Left or HorizontalAlignment.Distributed) left += indent;
            if (horizontal is HorizontalAlignment.Right or HorizontalAlignment.Distributed) right += indent;
            if (effect.Icon != null && horizontal == HorizontalAlignment.Left) left += 12;
            double available = Math.Max(0, wide - left - right);
            bool isWrapped = isText && (style.IsWrapped || horizontal is HorizontalAlignment.Justify or HorizontalAlignment.Distributed || style.VerticalAlignment is VerticalAlignment.Justify or VerticalAlignment.Distributed);

            if (!isText) texts = region.FitNumber(texts, value, style, available, available);
            // Between a currency sign and a number there are mostly spaces, for which nothing needs to be measured.
            int filler = texts.Count == 1 ? texts[0].Text.IndexOf(Typesetter.Filler) : -1;
            string? lead = filler >= 0 && filler + 1 < texts[0].Text.Length && texts[0].Text[filler + 1] == ' ' ? texts[0].Text[..filler] : null;
            if (lead != null) (texts, horizontal) = ([texts[0] with { Text = texts[0].Text[(filler + 2)..] }], HorizontalAlignment.Right);
            else if (texts.Any(t => t.Text.Contains(Typesetter.Filler))) texts = region.Fill(texts, available);
            if (horizontal == HorizontalAlignment.Fill)
            {
                double one = _type.WidthOf(texts[0].Text, texts[0].Format);
                if (texts.Count == 1 && one > 0) texts = [texts[0] with { Text = string.Concat(Enumerable.Repeat(texts[0].Text, Math.Clamp((int)(available / one), 1, 1000))) }];
                horizontal = HorizontalAlignment.Left;
            }
            if (!isWrapped && isText) texts = texts.Select(t => t with { Text = t.Text.Replace("\n", "") }).ToList();
            var lines = _type.Lines(texts, isWrapped ? Math.Max(1, available) : null);
            double width = lines.Max(l => l.Width);
            if (style.IsShrunkToFit && !isWrapped && width > available && available > 0)
            {
                double factor = available / width;
                texts = texts.Select(t => t with { Format = t.Format with { Size = Math.Max(1, Math.Floor(t.Format.Size * factor * 10) / 10) } }).ToList();
                format = format with { Size = Math.Max(1, Math.Floor(format.Size * factor * 10) / 10) };
                width = available;
            }

            // The number may have got a color from its format.
            if (texts.Count == 1) format = texts[0].Format;
            css.Add(Css(format));
            css.Add($"line-height:{HtmlJob.N(Px(Math.Min(high, _type.Lines([new StyledText("0", format)])[0].Height)))}px");
            css.Add($"white-space:{(isWrapped ? "pre-wrap;overflow-wrap:anywhere" : "pre")}");
            css.Add("vertical-align:" + style.VerticalAlignment switch { VerticalAlignment.Top or VerticalAlignment.Justify => "top", VerticalAlignment.Center or VerticalAlignment.Distributed => "middle", _ => "bottom" });
            var align = horizontal switch { HorizontalAlignment.Right => "right", HorizontalAlignment.Center or HorizontalAlignment.CenterContinuous => "center", HorizontalAlignment.Justify or HorizontalAlignment.Distributed => "justify", _ => "left" };
            css.Add("text-align:" + align);
            css[0] = $"padding:0 {HtmlJob.N(Px(right))}px 0 {HtmlJob.N(Px(left))}px";

            var content = new StringBuilder();
            if (!string.IsNullOrEmpty(lead)) content.Append($"<span{job.Look("float:left")}>{Escape(lead, job)}</span>");
            foreach (var text in texts)
            {
                var look = texts.Count == 1 ? "" : Css(text.Format, format);
                var part = Escape(text.Text, job);
                content.Append(look.Length == 0 ? part : $"<span{job.Look(look)}>{part}</span>");
            }

            // Text may run into empty neighbors; anything else ends with its cell.
            double before = 0, after = 0;
            if (horizontal == HorizontalAlignment.CenterContinuous)
            {
                for (int c = cell.Column2 + 1; c < _columns.Length - 1 && region.IsFree(source.Row1, c) && _sheet.FindCell(source.Row1, c) != null && Look(source.Row1, c).Style.HorizontalAlignment == HorizontalAlignment.CenterContinuous; c++) after += _columns[c + 1] - _columns[c];
            }
            else if (isText && !isWrapped && !isMerged && width > available)
            {
                double missing = width - available, toRight = align == "left" ? missing : align == "center" ? missing / 2 : 0, toLeft = missing - toRight;
                for (int c = cell.Column2 + 1; toRight > after && c < _columns.Length - 1 && region.IsFree(source.Row1, c); c++) after += _columns[c + 1] - _columns[c];
                for (int c = cell.Column1 - 1; toLeft > before && c >= 1 && region.IsFree(source.Row1, c); c--) before += _columns[c + 1] - _columns[c];
            }
            bool isTooHigh = isWrapped;
            // The reader's browser may use a wider font than the one that was measured.
            if (before + after == 0) css.Add("overflow:hidden");
            if (before + after == 0 && (width <= available || align == "left") && !isTooHigh) { inside.Append(content); return; }
            var box = new List<string> { "overflow:hidden" };
            if (isTooHigh) box.Add($"max-height:{HtmlJob.N(Math.Max(1, Px(high)))}px");
            if (before + after > 0) box.Add($"box-sizing:border-box;margin-left:{HtmlJob.N(-Px(before + left))}px;width:{HtmlJob.N(Px(wide + before + after))}px;padding:0 {HtmlJob.N(Px(right))}px 0 {HtmlJob.N(Px(left))}px");
            if (!isWrapped && align != "left")
            {
                // So that what does not fit is cut off on the right side.
                box.Add($"display:flex;justify-content:{(align == "right" ? "flex-end" : "center")}");
                inside.Append($"<div{job.Look("", string.Join(";", box))}><span{job.Look("flex:none")}>{content}</span></div>");
            }
            else inside.Append($"<div{job.Look("", string.Join(";", box))}>{content}</div>");
        }
    }
}
