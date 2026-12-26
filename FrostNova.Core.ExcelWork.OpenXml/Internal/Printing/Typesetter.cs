using System.Drawing;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    internal sealed record TextFormat(string Family, double Size, bool Bold, bool Italic, Color Color, UnderlineStyle Underline = UnderlineStyle.None, bool Strike = false, FontPosition Position = FontPosition.Normal);

    internal sealed record StyledText(string Text, TextFormat Format);

    internal readonly record struct Glyph(ushort Id, int Character, double Width, FontChoice Font, double Size, TextFormat Format);

    /// <summary>A line of glyphs with the space it takes above and below its baseline.</summary>
    internal sealed class TextLine
    {
        public List<Glyph> Glyphs { get; } = new();
        public double Width { get; set; }
        public double Above { get; set; }
        public double Below { get; set; }
        public double Height => Above + Below;
        /// <summary>Whether the text goes on in the next line, so that it can be spread to the full width.</summary>
        public bool IsBroken { get; set; }
    }

    /// <summary>Turns text into lines of glyphs and draws them.</summary>
    internal sealed class Typesetter(FontCatalog fonts, LayoutRules rules, double scale)
    {
        /// <summary>Marks in a displayed text: the next character is repeated to fill the cell, or only takes its space.</summary>
        public const char Filler = '\uE000', Gap = '\uE001';

        // Characters that may not start or end a line.
        private const string NoStart = "、。，．,.・：；:;？！?!ー”’）)〕］]｝}〉》」』】々ゝゞぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮヵヶ％%", NoEnd = "（(〔［[｛{〈《「『【“‘￥¥＄$";

        public double Scale => scale;

        private Glyph Shape(int character, TextFormat format)
        {
            var wanted = fonts.Find(format.Family, format.Bold, format.Italic);
            var font = fonts.For(wanted, character, rules.Fallbacks);
            double size = rules.DeviceSize(format.Size * scale * (format.Position == FontPosition.Normal ? 1 : rules.RaisedSize));
            ushort id = font.Face.Glyph(character);
            return new Glyph(id, character, character is '\t' ? size * 2 : rules.GlyphWidth(font.Face, id, size, font.Face != wanted.Face), font, size, format);
        }

        private void Add(TextLine line, Glyph glyph)
        {
            line.Glyphs.Add(glyph);
            line.Width += glyph.Width;
            double full = rules.DeviceSize(glyph.Format.Size * scale);
            var face = rules.IgnoresFallbackHeight ? fonts.Find(glyph.Format.Family, glyph.Format.Bold, glyph.Format.Italic).Face : glyph.Font.Face;
            line.Above = Math.Max(line.Above, rules.Above(face, full));
            line.Below = Math.Max(line.Below, rules.Below(face, full));
            if (glyph.Format.Position == FontPosition.Superscript) line.Above = Math.Max(line.Above, rules.Above(face, glyph.Size) + full * rules.RaisedBy);
        }

        /// <summary>Set text in lines, broken where it says and, if a width is given, where it gets too long.</summary>
        public List<TextLine> Lines(IReadOnlyList<StyledText> texts, double? width = null)
        {
            var result = new List<TextLine>();
            var line = new TextLine();
            TextFormat last = texts.Count > 0 ? texts[0].Format : new TextFormat("", 11, false, false, Color.Black);
            void End(bool isBroken)
            {
                if (line.Glyphs.Count == 0) (line.Above, line.Below) = Heights(last);
                line.IsBroken = isBroken;
                result.Add(line);
                line = new TextLine();
            }
            foreach (var text in texts)
            {
                last = text.Format;
                bool isGap = false;
                foreach (var rune in text.Text.EnumerateRunes())
                {
                    if (rune.Value == '\n') { End(false); continue; }
                    if (rune.Value == Gap) { isGap = true; continue; }
                    if (rune.Value < 32 && rune.Value != '\t') continue;
                    var glyph = Shape(rune.Value, text.Format);
                    if (isGap) glyph = glyph with { Id = Shape(' ', text.Format).Id, Character = ' ' };
                    isGap = false;
                    if (width is { } end && rules.HangsPunctuation && line.Glyphs.Count > 0 && line.Width <= end && line.Width + glyph.Width > end && (glyph.Character is '、' or '。' or '，' or '．'))
                    {
                        Add(line, glyph);
                        line.Width = end;
                        continue;
                    }
                    if (width is { } limit && line.Width + glyph.Width > limit + 0.01 && line.Glyphs.Count > 0 && glyph.Character != ' ')
                    {
                        int at = BreakPosition(line.Glyphs, glyph.Character);
                        var rest = line.Glyphs.Skip(at).ToList();
                        var kept = line.Glyphs.Take(at).ToList();
                        line = new TextLine();
                        foreach (var g in kept) Add(line, g);
                        // Spaces at the end of a line do not count.
                        for (int i = kept.Count - 1; i > 0 && kept[i].Character == ' '; i--)
                        {
                            line.Width -= kept[i].Width;
                            line.Glyphs.RemoveAt(i);
                        }
                        End(true);
                        foreach (var g in rest) Add(line, g);
                    }
                    Add(line, glyph);
                }
            }
            End(false);
            return result;
        }

        /// <summary>The line height of a format, for lines without text.</summary>
        public (double above, double below) Heights(TextFormat format)
        {
            var face = fonts.Find(format.Family, format.Bold, format.Italic).Face;
            double size = rules.DeviceSize(format.Size * scale);
            return (rules.Above(face, size), rules.Below(face, size));
        }

        public double WidthOf(string text, TextFormat format) => text.EnumerateRunes().Sum(r => Shape(r.Value, format).Width);

        private static bool IsWide(int c) => c >= 0x2E80 && c is not (>= 0xFF61 and <= 0xFF9F) || c is >= 0x3000 and <= 0x30FF;

        private bool CanBreak(int before, int after)
        {
            if (after < 0x10000 && NoStart.Contains((char)after) || before < 0x10000 && NoEnd.Contains((char)before)) return false;
            return before is ' ' or '\t' || IsWide(before) || IsWide(after) || before == '-' && (rules.BreaksBeforeDigits || after is not (>= '0' and <= '9'));
        }

        /// <summary>How many glyphs stay in a line that the next character does not fit into.</summary>
        private int BreakPosition(List<Glyph> glyphs, int next)
        {
            for (int i = glyphs.Count; i > 0; i--)
            {
                if (CanBreak(glyphs[i - 1].Character, i == glyphs.Count ? next : glyphs[i].Character)) return i;
            }
            return glyphs.Count; // a word longer than the line
        }

        /// <summary>Draw a line from a point on its baseline, optionally spread to a width.</summary>
        public void Draw(PrintPage page, TextLine line, double x, double y, double angle = 0, double spreadTo = 0, bool spreadsAll = false)
        {
            double extra = 0;
            var glyphs = line.Glyphs;
            var gaps = new bool[glyphs.Count];
            if (spreadTo > line.Width && glyphs.Count > 1)
            {
                for (int i = 0; i + 1 < glyphs.Count; i++) gaps[i] = spreadsAll || CanBreak(glyphs[i].Character, glyphs[i + 1].Character);
                int count = gaps.Count(g => g);
                if (count > 0) extra = (spreadTo - line.Width) / count;
            }
            double cos = Math.Cos(angle * Math.PI / 180), sin = Math.Sin(angle * Math.PI / 180), along = 0;
            for (int from = 0; from < glyphs.Count;)
            {
                var first = glyphs[from];
                int to = from + 1;
                while (to < glyphs.Count && glyphs[to].Format == first.Format && glyphs[to].Font == first.Font && glyphs[to].Size == first.Size) to++;
                double full = rules.DeviceSize(first.Format.Size * scale);
                double up = first.Format.Position switch { FontPosition.Superscript => full * rules.RaisedBy, FontPosition.Subscript => -full * rules.LoweredBy, _ => 0 };
                var advances = new double[to - from];
                double width = 0;
                for (int i = from; i < to; i++) width += advances[i - from] = glyphs[i].Width + (gaps[i] ? extra : 0);
                var (px, py) = (x + along * cos - up * sin, y - along * sin - up * cos);
                if (glyphs.Skip(from).Take(to - from).Any(g => g.Character is not (' ' or '\t')))
                {
                    page.Items.Add(new TextItem(first.Font, first.Size, px, py, angle, glyphs.GetRange(from, to - from).Select(g => g.Id).ToArray(), advances, glyphs.GetRange(from, to - from).Select(g => g.Character).ToArray(), first.Format.Color));
                }
                void Rule(double below, double thickness)
                {
                    double ax = px + below * sin, ay = py + below * cos;
                    page.Line(ax, ay, ax + width * cos, ay - width * sin, thickness, first.Format.Color);
                }
                if (first.Format.Underline != UnderlineStyle.None)
                {
                    foreach (var (below, thickness) in rules.Underline(first.Format.Underline == UnderlineStyle.Double)) Rule(below * full, thickness * full);
                }
                if (first.Format.Strike) Rule(-rules.Strike.height * first.Size, rules.Strike.thickness * first.Size);
                along += width;
                from = to;
            }
        }
    }
}
