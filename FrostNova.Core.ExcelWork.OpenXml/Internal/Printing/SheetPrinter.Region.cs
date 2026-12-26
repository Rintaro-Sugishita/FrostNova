using System.Drawing;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    internal sealed partial class SheetPrinter
    {
        /// <summary>A block of cells on a page: the body or a part of the repeated rows and columns.</summary>
        private sealed class Region(SheetPrinter owner, PrintPage page, CellArea area, double left, double top)
        {
            // Grid lines that text runs across.
            private readonly HashSet<(int row, int column)> _crossed = new();
            private readonly double _scale = owner._scale;
            private bool _isTooWide;

            private double X(int column) => left + (owner._columns[column] - owner._columns[area.Column1]) * _scale;
            private double Y(int row) => top + (owner._rows[row] - owner._rows[area.Row1]) * _scale;

            private double Right => X(area.Column2 + 1);
            private double Bottom => Y(area.Row2 + 1);

            /// <summary>The cells of the block that have a style or content, and those merged areas reach in from outside.</summary>
            private IEnumerable<(int row, int column)> Cells()
            {
                foreach (var (row, column) in owner.StyledCells(area))
                {
                    if (!owner.IsHidden(row, column)) yield return (row, column);
                }
            }

            private void Clip() => page.Clip(left, top, Right + owner._rules.LineOffset * 2, Bottom + owner._rules.LineOffset * 2);

            #region fills

            public void DrawFills()
            {
                Clip();
                double shift = owner._rules.LineOffset;
                foreach (var (row, column) in Cells())
                {
                    var effect = owner.Look(row, column);
                    if (owner._merged.TryGetValue((row, column), out var merge))
                    {
                        // Merged cells show the fill of the first one.
                        if (row != Math.Max(merge.Row1, area.Row1) || column != Math.Max(merge.Column1, area.Column1)) continue;
                        effect = owner.Look(merge.Row1, merge.Column1);
                    }
                    else merge = new CellArea(row, column, row, column);
                    if (owner._isMonochrome) continue;
                    double x1 = X(merge.Column1), y1 = Y(merge.Row1), x2 = X(merge.Column2 + 1), y2 = Y(merge.Row2 + 1);
                    if (effect.Style.Background is { } leaning && Slant(effect.Style, y2 - y1) is var slant && slant != 0) page.Items.Add(new PathItem(Outline.Polygon((x1 + slant, y1), (x2 + slant, y1), (x2, y2), (x1, y2)), leaning, null, 0, null));
                    // On the screen a fill covers the lines on all sides.
                    else if (effect.Style.Background is { } color) page.Fill(x1 - owner.Pixel, y1 - owner.Pixel, x2 + shift / 4, y2 + shift / 4, color);
                    if (effect.Bar is { } bar)
                    {
                        double inset = 1.5 * _scale, width = x2 - x1 - 2 * inset - shift;
                        double from = x1 + shift + inset + width * bar.From, to = x1 + shift + inset + width * bar.To, high = y1 + shift + inset;
                        if (bar.IsPlain) page.Fill(from, high, to, y2 - inset, bar.Color);
                        else if (to > from && y2 - inset > high) owner.Paint(page, Outline.Rectangle(from, high, to - from, y2 - inset - high), ([(0, bar.Color), (1, Mix(bar.Color, Color.White, 0.85))], 0), null, from, high, to - from, y2 - inset - high);
                    }
                    if (effect.Icon is { } icon) DrawIcon(icon.Set, icon.Index, x1 + 2.4 * _scale, y2, Math.Min(y2 - y1, 12 * _scale));
                }
                page.Unclip();
            }

            private void DrawIcon(string set, int index, double x, double bottom, double size)
            {
                int count = set[0] - '0';
                Color red = Color.FromArgb(0xF8, 0x69, 0x6B), yellow = Color.FromArgb(0xFF, 0xC0, 0x00), green = Color.FromArgb(0x63, 0xBE, 0x7B), gray = Color.FromArgb(0x80, 0x80, 0x80);
                double share = count > 1 ? index / (count - 1.0) : 1, y = bottom - size, s = size * 0.8;
                (x, y) = (x + size * 0.1, y + size * 0.1);
                var color = set.Contains("Gray") ? gray : share < 0.34 ? red : share > 0.66 ? green : yellow;
                void Shape(Outline outline, Color fill) => page.Items.Add(new PathItem(outline, fill, null, 0, null));
                if (set.Contains("Arrow"))
                {
                    double angle = 180 * (0.5 - share);
                    page.Turn(angle, x + s / 2, y + s / 2);
                    Shape(Outline.Polygon((x, y + s * 0.35), (x + s * 0.5, y + s * 0.35), (x + s * 0.5, y), (x + s, y + s / 2), (x + s * 0.5, y + s), (x + s * 0.5, y + s * 0.65), (x, y + s * 0.65)), color);
                    page.Unclip();
                }
                else if (set.Contains("Flags"))
                {
                    Shape(Outline.Polygon((x + s * 0.25, y), (x + s, y + s * 0.3), (x + s * 0.25, y + s * 0.6)), color);
                    page.Line(x + s * 0.2, y, x + s * 0.2, y + s, s * 0.08, gray);
                }
                else if (set.Contains("Rating"))
                {
                    int bars = count == 5 ? 4 : count;
                    int filled = count == 5 ? index : index + 1;
                    for (int i = 0; i < bars; i++) Shape(Outline.Rectangle(x + s * i / bars, y + s * (bars - 1 - i) / bars, s / bars * 0.8, s * (i + 1) / bars), i < filled ? Color.FromArgb(0x44, 0x72, 0xC4) : Color.FromArgb(0xD0, 0xD0, 0xD0));
                }
                else if (set.Contains("Quarters"))
                {
                    page.Items.Add(new PathItem(Outline.Ellipse(x, y, s, s), Color.White, gray, s * 0.06, null));
                    if (index == 0) Shape(Outline.Ellipse(x, y, s, s), gray);
                    else if (index < 4) Shape(new Outline().Move(x + s / 2, y + s / 2).Line(x + s / 2, y).Arc(x + s / 2, y + s / 2, s / 2, s / 2, -90, 90 * (4 - index)).Close(), gray);
                }
                else if (set.Contains("Signs") && index < 2)
                {
                    Shape(index == 0 ? Outline.Polygon((x + s / 2, y), (x + s, y + s / 2), (x + s / 2, y + s), (x, y + s / 2)) : Outline.Polygon((x + s / 2, y), (x + s, y + s), (x, y + s)), color);
                }
                else if (set.Contains("Symbols"))
                {
                    bool isPlain = set.EndsWith('2');
                    if (!isPlain) Shape(Outline.Ellipse(x, y, s, s), color);
                    var pen = isPlain ? color : Color.White;
                    if (index == 0) { page.Line(x + s * 0.28, y + s * 0.28, x + s * 0.72, y + s * 0.72, s * 0.14, pen); page.Line(x + s * 0.72, y + s * 0.28, x + s * 0.28, y + s * 0.72, s * 0.14, pen); }
                    else if (index == 1) { page.Line(x + s * 0.5, y + s * 0.2, x + s * 0.5, y + s * 0.6, s * 0.16, pen); page.Line(x + s * 0.5, y + s * 0.68, x + s * 0.5, y + s * 0.82, s * 0.16, pen); }
                    else { page.Line(x + s * 0.22, y + s * 0.5, x + s * 0.43, y + s * 0.72, s * 0.14, pen); page.Line(x + s * 0.4, y + s * 0.72, x + s * 0.78, y + s * 0.3, s * 0.14, pen); }
                }
                else
                {
                    if (set.EndsWith("Lights2")) Shape(Outline.RoundRectangle(x - s * 0.08, y - s * 0.08, s * 1.16, s * 1.16, s * 0.15, s * 0.15), Color.FromArgb(0x40, 0x40, 0x40));
                    if (count == 4 && set.Contains("Red")) color = new[] { Color.FromArgb(0x30, 0x30, 0x30), Color.FromArgb(0xB0, 0xB0, 0xB0), Color.FromArgb(0xF4, 0xB0, 0xA0), red }[index];
                    if (count == 4 && set.Contains("TrafficLights") && index == 0) color = Color.FromArgb(0x30, 0x30, 0x30);
                    Shape(Outline.Ellipse(x, y, s, s), color);
                }
            }

            #endregion

            #region contents

            public void DrawContents()
            {
                // Text may come in from the neighbors of the block.
                const int around = 60;
                var wide = new CellArea(area.Row1, Math.Max(1, area.Column1 - around), area.Row2, Math.Min(owner._columns.Length - 2, area.Column2 + around));
                var done = new HashSet<CellArea>();
                foreach (var (row, column, cell) in owner._sheet.CellsIn(wide))
                {
                    if (cell.CellValue == null && cell.InlineString == null && cell.CellFormula == null) continue;
                    if (owner.IsHidden(row, 0)) continue;
                    if (owner._merged.TryGetValue((row, column), out var merge))
                    {
                        if (row == merge.Row1 && column == merge.Column1 && done.Add(merge)) DrawText(merge, true);
                    }
                    else if (!owner.IsHidden(0, column)) DrawText(new CellArea(row, column, row, column), false);
                }
                foreach (var merge in owner._merges)
                {
                    if (merge.Intersects(area) && !done.Contains(merge) && owner._sheet.FindCell(merge.Row1, merge.Column1) != null) DrawText(merge, true);
                }
            }

            private bool IsFree(int row, int column)
                => !owner._merged.ContainsKey((row, column)) && (owner._sheet.FindCell(row, column) is not { } cell || cell.CellValue == null && cell.InlineString == null);

            private void DrawText(CellArea cell, bool isMerged)
            {
                var effect = owner.Look(cell.Row1, cell.Column1);
                if (effect.HidesValue) return;
                var style = effect.Style;
                var texts = owner.Texts(cell.Row1, cell.Column1, style, out var value);
                if (texts.Count == 0 || texts.All(t => t.Text.Length == 0)) return;
                var rules = owner._rules;
                var type = owner._type;
                double x1 = X(cell.Column1), x2 = X(cell.Column2 + 1), y1 = Y(cell.Row1), y2 = Y(cell.Row2 + 1);
                var font = owner._fonts.Find(texts[0].Format.Family, false, false).Face;
                double size = rules.DeviceSize(texts[0].Format.Size * _scale);
                double insetLeft = rules.InsetLeft(font, size, _scale), insetRight = rules.InsetRight(font, size, _scale);

                var horizontal = style.HorizontalAlignment;
                if (horizontal == HorizontalAlignment.General) horizontal = style.Rotation != 0 ? rules.Upright(style.Rotation) : value switch { double => HorizontalAlignment.Right, string => HorizontalAlignment.Left, _ => rules.KeepsFittedHeights ? HorizontalAlignment.Center : HorizontalAlignment.Right };
                if (style.Indent > 0)
                {
                    double indent = 3 * style.Indent * font.Advance(font.Glyph(' ')) * size;
                    if (horizontal is HorizontalAlignment.Left or HorizontalAlignment.Distributed) insetLeft += indent;
                    if (horizontal is HorizontalAlignment.Right or HorizontalAlignment.Distributed) insetRight += indent;
                }
                if (rules.KeepsFittedHeights && horizontal == HorizontalAlignment.Left) insetLeft += owner._tables.ButtonSpace(cell.Row1, cell.Column1) * _scale;
                if (effect.Icon != null && horizontal == HorizontalAlignment.Left) insetLeft += 12 * _scale;
                double available = Math.Max(0, x2 - x1 - insetLeft - insetRight);
                bool isText = value is string;

                if (style.IsVerticalText) { DrawStacked(cell, texts, style, horizontal, x1, y1, x2, y2, insetLeft, insetRight); return; }
                bool isWrapped = style.IsWrapped || horizontal is HorizontalAlignment.Justify or HorizontalAlignment.Distributed || style.VerticalAlignment is VerticalAlignment.Justify or VerticalAlignment.Distributed;
                if (style.Rotation != 0) { DrawTurned(cell, type.Lines(texts, isWrapped ? Math.Max(1, y2 - y1 - 2 * _scale) : null), style, horizontal, x1, y1, x2, y2, insetLeft, insetRight); return; }

                _isTooWide = false;
                if (!isText) texts = FitNumber(texts, value, style, available + (rules.KeepsFittedHeights && !owner._isScreen ? insetRight * 0.5 : 0), x2 - x1 - insetLeft - insetRight);
                if (_isTooWide && rules.KeepsFittedHeights) horizontal = HorizontalAlignment.Center;
                if (texts.Any(t => t.Text.Contains(Typesetter.Filler))) texts = Fill(texts, available);
                if (horizontal == HorizontalAlignment.Fill && texts.Count == 1)
                {
                    double one = type.WidthOf(texts[0].Text, texts[0].Format);
                    if (one > 0) texts = [texts[0] with { Text = string.Concat(Enumerable.Repeat(texts[0].Text, Math.Clamp((int)(available / one), 1, 1000))) }];
                    horizontal = HorizontalAlignment.Left;
                }

                // Without wrapping, line breaks in a text are not shown.
                if (!isWrapped && isText && texts.Any(t => t.Text.Contains('\n'))) texts = texts.Select(t => t with { Text = t.Text.Replace("\n", "") }).ToList();
                // Excel's print lets a line be a dot too long.
                double dot = rules.KeepsFittedHeights && !owner._isScreen ? 0.12 : 0;
                var lines = type.Lines(texts, isWrapped && isText ? Math.Max(1, available + dot) : null);
                if (style.IsShrunkToFit && !isWrapped && lines[0].Width > available && available > 0)
                {
                    double factor = available / lines[0].Width;
                    lines = type.Lines(texts.Select(t => t with { Format = t.Format with { Size = Math.Max(1 / _scale, t.Format.Size * factor) } }).ToList());
                    // Rounding to dots may have made it a little too wide.
                    for (int i = 0; i < 8 && lines[0].Width > available; i++) lines = type.Lines(texts.Select(t => t with { Format = t.Format with { Size = Math.Max(1 / _scale, t.Format.Size * factor - 0.12 * (i + 1) / _scale) } }).ToList());
                }

                double height = lines.Sum(l => l.Height), room = y2 - y1 - height;
                double y = y1 + style.VerticalAlignment switch
                {
                    VerticalAlignment.Top or VerticalAlignment.Justify => rules.InsetTop(_scale),
                    VerticalAlignment.Center => room / 2,
                    VerticalAlignment.Distributed => lines.Count > 1 ? rules.InsetTop(_scale) : room / 2,
                    _ => room - rules.InsetBottom(_scale),
                };
                // What does not fit is cut off at the bottom.
                if (y < y1 && lines.Count > 1) y = y1 + rules.InsetTop(_scale);
                else if (room <= 0 && rules.KeepsFittedHeights) y = style.VerticalAlignment == VerticalAlignment.Bottom ? y1 + room : Math.Max(y, y1 + room / 2);
                else if (rules.KeepsFittedHeights) y = Math.Max(y, y1);
                double spread = style.VerticalAlignment is VerticalAlignment.Distributed or VerticalAlignment.Justify && lines.Count > 1 && room > 0 ? (room - rules.InsetTop(_scale) - rules.InsetBottom(_scale)) / (lines.Count - 1) : 0;

                // A text may run into empty neighbors; anything else ends with its cell.
                double from = x1, to = x2 + rules.LineOffset * 2;
                double width = lines.Max(l => l.Width);
                if (horizontal == HorizontalAlignment.CenterContinuous)
                {
                    int end = cell.Column2;
                    while (end + 2 < owner._columns.Length && IsFree(cell.Row1, end + 1) && owner._sheet.FindCell(cell.Row1, end + 1) != null && owner.Look(cell.Row1, end + 1).Style.HorizontalAlignment == HorizontalAlignment.CenterContinuous) _crossed.Add((cell.Row1, ++end));
                    x2 = to = X(end + 1);
                    horizontal = HorizontalAlignment.Center;
                }
                else if (isText && !isWrapped && !isMerged && width > available)
                {
                    double needRight = horizontal == HorizontalAlignment.Left ? width - available : horizontal == HorizontalAlignment.Center ? (width - available) / 2 : 0;
                    double needLeft = horizontal == HorizontalAlignment.Right ? width - available : horizontal == HorizontalAlignment.Center ? (width - available) / 2 : 0;
                    for (int c = cell.Column2 + 1; needRight > 0 && c + 1 < owner._columns.Length && IsFree(cell.Row1, c); c++)
                    {
                        _crossed.Add((cell.Row1, c));
                        needRight -= X(c + 1) - X(c);
                        to = X(c + 1);
                    }
                    for (int c = cell.Column1 - 1; needLeft > 0 && c >= 1 && IsFree(cell.Row1, c); c--)
                    {
                        _crossed.Add((cell.Row1, c + 1));
                        needLeft -= X(c + 1) - X(c);
                        from = X(c);
                    }
                }
                double clipLeft = Math.Max(from, left), clipRight = Math.Min(to, Right + rules.LineOffset * 2), clipTop = Math.Max(y1, top), clipBottom = Math.Min(y2, Bottom) + rules.LineOffset;
                if (clipRight <= clipLeft || clipBottom <= clipTop || Math.Min(to - 2 * rules.LineOffset, Right) - Math.Max(from, left) < 0.05) return;
                bool isClipped = clipLeft > from || clipRight < to || from + (width + insetLeft + insetRight) > to || width > to - from - insetLeft || height > y2 - y1 + 0.5 || horizontal != HorizontalAlignment.Left && width > available;
                if (isClipped) page.Clip(clipLeft, clipTop, clipRight, clipBottom);
                foreach (var line in lines)
                {
                    double x = horizontal switch
                    {
                        HorizontalAlignment.Right => x2 - insetRight - line.Width,
                        HorizontalAlignment.Center => (x1 + insetLeft + x2 - insetRight - line.Width) / 2 + rules.LineOffset,
                        HorizontalAlignment.Distributed when line.Glyphs.Count == 1 => (x1 + x2 - line.Width) / 2,
                        _ => x1 + insetLeft,
                    };
                    double fullWidth = horizontal == HorizontalAlignment.Distributed || horizontal == HorizontalAlignment.Justify && line.IsBroken ? available : 0;
                    type.Draw(page, line, x, y + line.Above, 0, fullWidth, horizontal == HorizontalAlignment.Distributed);
                    y += line.Height + spread;
                }
                if (isClipped) page.Unclip();
            }

            /// <summary>Numbers that do not fit lose decimals if they have no format, or are replaced by "#".</summary>
            private List<StyledText> FitNumber(List<StyledText> texts, object? value, CellStyle style, double available, double inner)
            {
                var type = owner._type;
                var format = texts[0].Format;
                double Width(string text) => type.Lines([new StyledText(text.Replace(Typesetter.Filler.ToString(), ""), format)])[0].Width;
                // Excel gives the point of a plain number the room of a digit.
                bool isPlain = style.Format == "General" && owner._rules.KeepsFittedHeights;
                double Room(string text) => Width(text) + (isPlain && text.Contains('.') ? Width("0") - Width(".") : 0);
                if (value is not double number || style.IsShrunkToFit || Room(texts[0].Text) <= available + 0.001) return texts;
                if (style.Format == "General")
                {
                    // LibreOffice uses the space at the sides, too.
                    double general = available + (owner._rules.KeepsFittedHeights ? 0 : 2 * owner._rules.InsetLeft(owner._fonts.Find(format.Family, false, false).Face, format.Size, _scale));
                    for (int digits = 9; digits >= 0; digits--)
                    {
                        // Very small and very large numbers go to the scientific form.
                        if (Math.Abs(number) is >= 1e11 or > 0 and < 1e-4) break;
                        var text = Math.Round(number, digits).ToString("0.#########", System.Globalization.CultureInfo.InvariantCulture);
                        if (Room(text) <= general + 0.001) return [texts[0] with { Text = text }];
                    }
                    for (int digits = 5; digits >= 0; digits--)
                    {
                        var text = number.ToString("0." + new string('#', digits) + "E+00", System.Globalization.CultureInfo.InvariantCulture);
                        if (Room(text) <= available + 0.001) return [texts[0] with { Text = text }];
                    }
                    if (isPlain && Math.Abs(number) < 1e-4 && Room(number < 0 ? "-0" : "0") <= available) return [texts[0] with { Text = number < 0 ? "-0" : "0" }];
                }
                _isTooWide = true;
                return [texts[0] with { Text = owner._rules.TooWide(inner, Width("#")) }];
            }

            /// <summary>Repeat the character a number format fills the cell with, as in the accounting formats.</summary>
            private List<StyledText> Fill(List<StyledText> texts, double available)
            {
                var type = owner._type;
                var text = texts[0].Text;
                int at = text.IndexOf(Typesetter.Filler);
                if (at + 1 >= text.Length) return [texts[0] with { Text = text.Replace(Typesetter.Filler.ToString(), "") }];
                string before = text[..at], fill = text[at + 1].ToString(), after = text[(at + 2)..];
                double rest = available - type.Lines([texts[0] with { Text = before + after }])[0].Width, one = type.WidthOf(fill, texts[0].Format);
                int count = one > 0 ? Math.Clamp((int)(rest / one), 0, 2000) : 0;
                // The gap left over is smaller than a character; it goes to the right of the symbol.
                return [texts[0] with { Text = before + string.Concat(Enumerable.Repeat(fill, count)) + after }];
            }

            private void DrawStacked(CellArea cell, List<StyledText> texts, CellStyle style, HorizontalAlignment horizontal, double x1, double y1, double x2, double y2, double insetLeft, double insetRight)
            {
                var type = owner._type;
                var rules = owner._rules;
                var columns = type.Lines(texts);
                page.Clip(Math.Max(x1, left), Math.Max(y1, top), Math.Min(x2, Right) + rules.LineOffset, Math.Min(y2, Bottom) + rules.LineOffset);
                double total = columns.Sum(l => l.Glyphs.Count == 0 ? l.Height : l.Glyphs.Max(g => g.Width));
                double x = horizontal switch { HorizontalAlignment.Left when style.HorizontalAlignment != HorizontalAlignment.General => x1 + insetLeft, HorizontalAlignment.Right => x2 - insetRight - total, _ when !rules.KeepsFittedHeights && style.HorizontalAlignment == HorizontalAlignment.General => x2 - insetRight - total - 2.6 * _scale, _ => (x1 + x2 - total) / 2 + rules.LineOffset };
                foreach (var column in columns)
                {
                    double wide = column.Glyphs.Count == 0 ? column.Height : column.Glyphs.Max(g => g.Width), height = column.Glyphs.Count * column.Height;
                    double y = style.VerticalAlignment switch { VerticalAlignment.Top => y1 + rules.InsetTop(_scale), VerticalAlignment.Center => (y1 + y2 - height) / 2, _ => y2 - height - rules.InsetBottom(_scale) };
                    y = Math.Max(y, y1);
                    foreach (var glyph in column.Glyphs)
                    {
                        page.Items.Add(new TextItem(glyph.Font, glyph.Size, x + (wide - glyph.Width) / 2, y + column.Above, 0, [glyph.Id], [glyph.Width], [glyph.Character], glyph.Format.Color));
                        y += column.Height;
                    }
                    x += wide;
                }
                page.Unclip();
            }

            private void DrawTurned(CellArea cell, List<TextLine> lines, CellStyle style, HorizontalAlignment horizontal, double x1, double y1, double x2, double y2, double insetLeft, double insetRight)
            {
                var type = owner._type;
                var rules = owner._rules;
                double angle = style.Rotation * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
                double width = lines.Max(l => l.Width), height = lines.Sum(l => l.Height);
                var place = rules.Turned(owner._fonts.Find(lines[0].Glyphs[0].Format.Family, false, false).Face, rules.DeviceSize(lines[0].Glyphs[0].Format.Size * _scale), width, lines.Count, style.Rotation, insetLeft);
                double slant = Slant(style, y2 - y1), lead = 0;
                double startY = style.VerticalAlignment switch
                {
                    VerticalAlignment.Top or VerticalAlignment.Justify => y1 + place.Top,
                    VerticalAlignment.Center or VerticalAlignment.Distributed => (y1 + place.Top + y2 - place.Bottom) / 2,
                    _ => y2 - place.Bottom,
                };
                // In a slanted cell the text starts further to the side the higher it is.
                if (slant != 0) lead = slant * (y2 - (style.Rotation < 0 ? startY + width * -sin : startY)) / (y2 - y1);
                double fromLeft = x1 + (slant != 0 ? place.SlantedLeft : place.Left), fromRight = x2 - (slant != 0 ? place.SlantedRight : place.Right);
                double startX = lead + horizontal switch { HorizontalAlignment.Right => fromRight, HorizontalAlignment.Center or HorizontalAlignment.Distributed => (fromLeft + fromRight) / 2, _ => fromLeft };
                bool isUpright = Math.Abs(style.Rotation) == 90, isClipped = height > 0 && (isUpright || slant == 0) && (width * Math.Abs(sin) + height * cos > y2 - y1 + 4 || isUpright && height > x2 - x1);
                if (isClipped) page.Clip(isUpright ? Math.Max(x1, left) : left, Math.Max(y1, top), (isUpright ? Math.Min(x2, Right) : Right) + rules.LineOffset * 2, Math.Min(y2, Bottom) + rules.LineOffset);
                double down = 0;
                foreach (var line in lines)
                {
                    double along = style.VerticalAlignment == VerticalAlignment.Center || horizontal == HorizontalAlignment.Center ? (width - line.Width) / 2 : 0;
                    type.Draw(page, line, startX + along * cos + down * sin, startY - along * sin + down * cos, style.Rotation);
                    down += line.Height;
                }
                if (isClipped) page.Unclip();
            }

            /// <summary>How far the top of a cell is moved to the side: cells with borders lean with their text.</summary>
            private static double Slant(CellStyle style, double height)
                => style.Rotation == 0 || Math.Abs(style.Rotation) == 90 || style.IsVerticalText || style is { LeftBorder.Style: 0, RightBorder.Style: 0, TopBorder.Style: 0, BottomBorder.Style: 0 } ? 0
                    : height / Math.Tan(style.Rotation * Math.PI / 180);

            #endregion

            #region borders

            private static int Rank(BorderStyle style) => style switch
            {
                BorderStyle.None => 0, BorderStyle.Hair => 1, BorderStyle.Dotted => 2, BorderStyle.DashDotDot => 3, BorderStyle.DashDot => 4, BorderStyle.Dashed => 5, BorderStyle.Thin => 6,
                BorderStyle.MediumDashDotDot => 7, BorderStyle.MediumDashDot => 8, BorderStyle.MediumDashed => 9, BorderStyle.Medium => 10, BorderStyle.Thick => 11, _ => 12,
            };

            public void DrawBorders()
            {
                // The edges by their position: above a row and left of a column.
                var horizontal = new Dictionary<(int row, int column), BorderLine>();
                var vertical = new Dictionary<(int column, int row), BorderLine>();
                static void Put(Dictionary<(int, int), BorderLine> edges, (int, int) key, BorderLine line)
                {
                    if (line.Style != BorderStyle.None && (!edges.TryGetValue(key, out var other) || Rank(line.Style) >= Rank(other.Style))) edges[key] = line;
                }
                var around = new CellArea(Math.Max(1, area.Row1 - 1), Math.Max(1, area.Column1 - 1), Math.Min(area.Row2 + 1, owner._rows.Length - 2), Math.Min(area.Column2 + 1, owner._columns.Length - 2));
                foreach (var (row, column) in owner.StyledCells(around))
                {
                    if (owner.IsHidden(row, column)) continue;
                    var style = owner.Look(row, column).Style;
                    bool isMerged = owner._merged.TryGetValue((row, column), out var merge);
                    int nextRow = NextRow(row), nextColumn = NextColumn(column);
                    if (!isMerged && area.Contains(new CellArea(row, column, row, column)) && Slant(style, Y(row + 1) - Y(row)) is var slant && slant != 0)
                    {
                        double x1 = X(column), x2 = X(column + 1), y1 = Y(row), y2 = Y(row + 1);
                        page.Clip(left, top, page.Width, page.Height);
                        if (style.TopBorder.Style != BorderStyle.None) DrawEdge(style.TopBorder, x1 + slant, y1, x2 + slant, y1);
                        if (style.LeftBorder.Style != BorderStyle.None) DrawEdge(style.LeftBorder, x1, y2, x1 + slant, y1);
                        if (style.RightBorder.Style != BorderStyle.None) DrawEdge(style.RightBorder, x2, y2, x2 + slant, y1);
                        page.Unclip();
                        Put(horizontal, (nextRow, column), style.BottomBorder);
                        continue;
                    }
                    if (!isMerged || row == merge.Row1) Put(horizontal, (row, column), style.TopBorder);
                    if (!isMerged || row == merge.Row2) Put(horizontal, (nextRow, column), style.BottomBorder);
                    if (!isMerged || column == merge.Column1) Put(vertical, (column, row), style.LeftBorder);
                    if (!isMerged || column == merge.Column2) Put(vertical, (nextColumn, row), style.RightBorder);
                    if (style.Diagonal != DiagonalBorder.None && style.DiagonalBorder.Style != BorderStyle.None && area.Contains(new CellArea(row, column, row, column)) && (!isMerged || row == merge.Row1 && column == merge.Column1))
                    {
                        if (!isMerged) merge = new CellArea(row, column, row, column);
                        double x1 = X(merge.Column1) + owner._rules.LineOffset, y1 = Y(merge.Row1) + owner._rules.LineOffset, x2 = X(merge.Column2 + 1), y2 = Y(merge.Row2 + 1);
                        var (thickness, dashes) = owner._rules.Border(style.DiagonalBorder.Style);
                        if (style.Diagonal.HasFlag(DiagonalBorder.Down)) page.Line(x1, y1, x2, y2, thickness * _scale, owner.Shade(style.DiagonalBorder.Color), dashes?.Select(d => d * _scale).ToArray());
                        if (style.Diagonal.HasFlag(DiagonalBorder.Up)) page.Line(x1, y2, x2, y1, thickness * _scale, owner.Shade(style.DiagonalBorder.Color), dashes?.Select(d => d * _scale).ToArray());
                    }
                }
                if (owner._showsGridLines) DrawGridLines(horizontal, vertical);
                // Text that runs over the edge of its cell covers the lines there.
                if (owner._rules.KeepsFittedHeights) foreach (var (row, column) in _crossed) vertical.Remove((column, row));

                double half = owner._rules.Border(BorderStyle.Thin).thickness * _scale / 2;
                // Neighboring edges with the same line are drawn in one go, so that dashes run through.
                void Draw(Dictionary<(int, int), BorderLine> edges, bool isHorizontal)
                {
                    int limit = isHorizontal ? area.Row2 + 1 : area.Column2 + 1, first = isHorizontal ? area.Row1 : area.Column1, from = isHorizontal ? area.Column1 : area.Row1, until = isHorizontal ? area.Column2 : area.Row2;
                    foreach (var group in edges.Where(e => e.Key.Item1 >= first && e.Key.Item1 <= limit && e.Key.Item2 >= from && e.Key.Item2 <= until).GroupBy(e => e.Key.Item1).OrderBy(g => g.Key))
                    {
                        var items = group.OrderBy(e => e.Key.Item2).ToList();
                        for (int i = 0; i < items.Count;)
                        {
                            int j = i;
                            while (j + 1 < items.Count && items[j + 1].Value == items[i].Value && (isHorizontal ? NextColumn(items[j].Key.Item2) : NextRow(items[j].Key.Item2)) == items[j + 1].Key.Item2) j++;
                            int start = items[i].Key.Item2, end = items[j].Key.Item2 + 1;
                            var line = items[i].Value;
                            if (isHorizontal) DrawEdge(line, X(start) - half, Y(group.Key), X(end) + half, Y(group.Key));
                            else DrawEdge(line, X(group.Key), Y(start) - half, X(group.Key), Y(end) + half);
                            i = j + 1;
                        }
                    }
                }
                Draw(horizontal, true);
                Draw(vertical, false);
            }

            private int NextRow(int row)
            {
                do row++; while (row <= area.Row2 && owner.IsHidden(row, 0));
                return row;
            }

            private int NextColumn(int column)
            {
                do column++; while (column <= area.Column2 && owner.IsHidden(0, column));
                return column;
            }

            private void DrawEdge(BorderLine line, double x1, double y1, double x2, double y2)
            {
                double shift = owner._rules.LineOffset;
                (x1, y1, x2, y2) = (x1 + shift, y1 + shift, x2 + shift, y2 + shift);
                var (thickness, dashes) = owner._rules.Border(line.Style);
                thickness = Math.Max(thickness * _scale, 0.12);
                var color = owner.Shade(line.Color);
                if (line.Style == BorderStyle.Double)
                {
                    double third = thickness / 3;
                    var (dx, dy) = y1 == y2 ? (0.0, third) : (third, 0.0);
                    page.Line(x1 - dx, y1 - dy, x2 - dx, y2 - dy, third, color);
                    page.Line(x1 + dx, y1 + dy, x2 + dx, y2 + dy, third, color);
                    return;
                }
                page.Line(x1, y1, x2, y2, thickness, color, dashes?.Select(d => d * _scale).ToArray());
            }

            private void DrawGridLines(Dictionary<(int row, int column), BorderLine> horizontal, Dictionary<(int column, int row), BorderLine> vertical)
            {
                double shift = owner._rules.LineOffset, width = owner._rules.GridLine;
                var color = owner._isScreen ? GridLineColor : Color.Black;
                // On the screen a filled cell covers the lines around it.
                bool IsFilled(int row, int column) => owner._isScreen && row >= area.Row1 && column >= area.Column1 && row <= area.Row2 && column <= area.Column2 && owner.Look(owner._merged.TryGetValue((row, column), out var m) ? m.Row1 : row, m.Row1 > 0 ? m.Column1 : column).Style.Background != null;
                // Cells whose sides lean have no upright lines.
                bool Leans(int row, int column) => owner._isScreen && row >= area.Row1 && column >= area.Column1 && row <= area.Row2 && column <= area.Column2 && owner._sheet.FindCell(row, column) != null && Slant(owner.Look(row, column).Style, 1) != 0;
                bool IsInside(int row, int column, bool isRow)
                    => owner._merged.TryGetValue((row, column), out var m) && (isRow ? row > m.Row1 : column > m.Column1);
                void Runs(int from, int to, Func<int, bool> isDrawn, Action<int, int> draw)
                {
                    int start = -1;
                    for (int i = from; i <= to + 1; i++)
                    {
                        bool on = i <= to && isDrawn(i);
                        if (on && start < 0) start = i;
                        if (!on && start >= 0) { draw(start, i); start = -1; }
                    }
                }
                for (int r = area.Row1; r <= area.Row2 + 1; r++)
                {
                    if (r <= area.Row2 && owner.IsHidden(r, 0)) continue;
                    double y = Y(r) + shift;
                    Runs(area.Column1, area.Column2, c => !horizontal.ContainsKey((r, c)) && !(r <= area.Row2 && IsInside(r, c, true)) && !IsFilled(r, c) && !IsFilled(r - 1, c), (a, b) => page.Line(X(a) + shift, y, X(b) + shift, y, width, color));
                }
                for (int c = area.Column1; c <= area.Column2 + 1; c++)
                {
                    if (c <= area.Column2 && owner.IsHidden(0, c)) continue;
                    double x = X(c) + shift;
                    Runs(area.Row1, area.Row2, r => !vertical.ContainsKey((c, r)) && !_crossed.Contains((r, c)) && !(c <= area.Column2 && IsInside(r, c, false)) && !IsFilled(r, c) && !IsFilled(r, c - 1) && !Leans(r, c) && !Leans(r, c - 1), (a, b) => page.Line(x, Y(a) + shift, x, Y(b) + shift, width, color));
                }
            }

            #endregion

            public void DrawDrawings()
            {
                bool isClipped = false;
                foreach (var drawing in owner.Drawings())
                {
                    double x = left + (drawing.X - owner._columns[area.Column1]) * _scale, y = top + (drawing.Y - owner._rows[area.Row1]) * _scale;
                    if (x > Right || y > Bottom || x + drawing.Width * _scale < left || y + drawing.Height * _scale < top) continue;
                    if (!isClipped) Clip();
                    isClipped = true;
                    owner.DrawDrawing(page, drawing, x, y, drawing.Width * _scale, drawing.Height * _scale);
                }
                if (isClipped) page.Unclip();
            }
        }
    }
}
