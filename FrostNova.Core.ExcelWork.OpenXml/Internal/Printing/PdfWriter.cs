using System.Drawing;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>Writes pages as a PDF file (version 1.7). The parts of the fonts that are used are put into the file.</summary>
    internal sealed class PdfWriter
    {
        private sealed class EmbeddedFont(string name, FontFace face)
        {
            public string Name => name;
            public FontFace Face => face;
            public Func<ushort, int> Code { get; } = face.Codes();
            public SortedDictionary<ushort, int> Glyphs { get; } = new();
        }

        private readonly Stream _output;
        private readonly List<long> _offsets = [0];
        private readonly Dictionary<FontFace, EmbeddedFont> _fonts = new();
        private readonly Dictionary<Bitmap, int> _images = new();
        private long _position;

        private PdfWriter(Stream output) => _output = output;

        public static void Write(Stream output, IReadOnlyList<PrintPage> pages, string? title, string? author, DateTime created) => new PdfWriter(output).Run(pages, title, author, created);

        private static string N(double value) => Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);

        private void Raw(byte[] bytes)
        {
            _output.Write(bytes);
            _position += bytes.Length;
        }

        private void Raw(string text) => Raw(Encoding.Latin1.GetBytes(text));

        private int Reserve()
        {
            _offsets.Add(0);
            return _offsets.Count - 1;
        }

        private int Put(string content, int? number = null)
        {
            int id = number ?? Reserve();
            _offsets[id] = _position;
            Raw($"{id} 0 obj\n{content}\nendobj\n");
            return id;
        }

        private int PutStream(byte[] data, string entries = "", bool isPacked = false)
        {
            if (!isPacked)
            {
                using var packed = new MemoryStream();
                using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, true)) zlib.Write(data);
                data = packed.ToArray();
                entries += " /Filter /FlateDecode";
            }
            int id = Reserve();
            _offsets[id] = _position;
            Raw($"{id} 0 obj\n<<{entries} /Length {data.Length}>>\nstream\n");
            Raw(data);
            Raw("\nendstream\nendobj\n");
            return id;
        }

        private void Run(IReadOnlyList<PrintPage> pages, string? title, string? author, DateTime created)
        {
            Raw("%PDF-1.7\n%\u00E2\u00E3\u00CF\u00D3\n");
            int catalog = Reserve(), tree = Reserve(), resources = Reserve();
            var numbers = new List<int>();
            foreach (var page in pages)
            {
                int content = PutStream(Encoding.Latin1.GetBytes(Content(page)));
                numbers.Add(Put($"<</Type /Page /Parent {tree} 0 R /MediaBox [0 0 {N(page.Width)} {N(page.Height)}] /Resources {resources} 0 R /Contents {content} 0 R>>"));
            }
            var fonts = _fonts.Values.Select(f => $"/{f.Name} {PutFont(f)} 0 R").ToList();
            Put($"<</Font <<{string.Join(' ', fonts)}>> /XObject <<{string.Join(' ', _images.Values.Select(i => $"/I{i} {i} 0 R"))}>>>>", resources);
            Put($"<</Type /Pages /Count {numbers.Count} /Kids [{string.Join(' ', numbers.Select(n => $"{n} 0 R"))}]>>", tree);
            Put($"<</Type /Catalog /Pages {tree} 0 R>>", catalog);
            var offset = TimeZoneInfo.Local.GetUtcOffset(created);
            var zone = (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString("hh\\'mm\\'", CultureInfo.InvariantCulture);
            int info = Put($"<<{Entry("Title", title)}{Entry("Author", author)} /Producer (FrostNova.Core.ExcelWork.OpenXml) /CreationDate (D:{created.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}{zone})>>");

            long start = _position;
            Raw($"xref\n0 {_offsets.Count}\n0000000000 65535 f \n");
            foreach (var place in _offsets.Skip(1)) Raw(place.ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n");
            Raw($"trailer\n<</Size {_offsets.Count} /Root {catalog} 0 R /Info {info} 0 R>>\nstartxref\n{start}\n%%EOF\n");
        }

        private static string Entry(string name, string? text) => string.IsNullOrEmpty(text) ? "" : $" /{name} <FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text))}>";

        #region page content

        private string Content(PrintPage page)
        {
            var s = new StringBuilder();
            string Y(double y) => N(page.Height - y);
            string Paint(Color c) => $"{N(c.R / 255.0)} {N(c.G / 255.0)} {N(c.B / 255.0)}";
            foreach (var item in page.Flat)
            {
                switch (item)
                {
                    case ClipItem c:
                        s.Append($"q {N(c.X)} {Y(c.Y + c.Height)} {N(c.Width)} {N(c.Height)} re W n\n");
                        break;
                    case TurnItem t:
                    {
                        double a = -t.Angle * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a), x = t.X, y = page.Height - t.Y;
                        s.Append($"q {F(cos)} {F(sin)} {F(-sin)} {F(cos)} {N(x - x * cos + y * sin)} {N(y - x * sin - y * cos)} cm\n");
                        break;
                    }
                    case UnclipItem: s.Append("Q\n"); break;
                    case PathItem p:
                        if (p.Fill is { } fill) s.Append(Paint(fill)).Append(" rg ");
                        if (p.Stroke is { } stroke) s.Append($"{Paint(stroke)} RG {N(p.Width)} w [{string.Join(' ', (p.Dashes ?? []).Select(N))}] 0 d ");
                        foreach (var step in p.Outline.Steps)
                        {
                            s.Append(step.Kind switch
                            {
                                'M' => $"{N(step.X)} {Y(step.Y)} m ",
                                'L' => $"{N(step.X)} {Y(step.Y)} l ",
                                'C' => $"{N(step.X1)} {Y(step.Y1)} {N(step.X2)} {Y(step.Y2)} {N(step.X)} {Y(step.Y)} c ",
                                _ => "h ",
                            });
                        }
                        s.Append(p.Fill == null ? "S\n" : p.Stroke == null ? "f\n" : "B\n");
                        break;
                    case ImageItem i:
                    {
                        // The whole image is placed so that the wanted part fills the frame.
                        double w = i.Width / Math.Max(0.001, 1 - i.CutLeft - i.CutRight), h = i.Height / Math.Max(0.001, 1 - i.CutTop - i.CutBottom);
                        s.Append($"q {N(i.X)} {Y(i.Y + i.Height)} {N(i.Width)} {N(i.Height)} re W n {N(w)} 0 0 {N(h)} {N(i.X - i.CutLeft * w)} {Y(i.Y - i.CutTop * h + h)} cm /I{ImageNumber(i.Image)} Do Q\n");
                        break;
                    }
                    case TextItem t: Text(s, t, page.Height); break;
                }
            }
            return s.ToString();
        }

        private static string F(double value) => Math.Round(value, 6).ToString("0.######", CultureInfo.InvariantCulture);

        private void Text(StringBuilder s, TextItem t, double height)
        {
            var face = t.Font.Face;
            if (!_fonts.TryGetValue(face, out var font)) _fonts[face] = font = new EmbeddedFont("F" + (_fonts.Count + 1), face);
            double a = t.Angle * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a), slant = t.Font.FakeItalic ? 0.33 : 0;
            var color = $"{N(t.Color.R / 255.0)} {N(t.Color.G / 255.0)} {N(t.Color.B / 255.0)}";
            s.Append($"BT /{font.Name} {N(t.Size)} Tf {color} rg ");
            // A missing bold face is imitated by an outline.
            s.Append(t.Font.FakeBold ? $"{color} RG {N(t.Size * 0.03)} w [] 0 d 2 Tr " : "0 Tr ");
            s.Append($"{F(cos)} {F(sin)} {F(slant * cos - sin)} {F(slant * sin + cos)} {N(t.X)} {N(height - t.Y)} Tm [<");
            double error = 0;
            for (int i = 0; i < t.Glyphs.Length; i++)
            {
                ushort glyph = t.Glyphs[i];
                font.Glyphs.TryAdd(glyph, t.Characters[i]);
                s.Append(font.Code(glyph).ToString("X4"));
                // Widths that differ from those of the font are corrected as soon as it shows.
                error += Math.Round(face.Advance(glyph) * 1000) - t.Advances[i] / t.Size * 1000;
                if (i + 1 == t.Glyphs.Length || Math.Abs(error) < 1) continue;
                s.Append($">{N(error)}<");
                error -= Math.Round(error, 3);
            }
            s.Append(">] TJ ET\n");
        }

        private int ImageNumber(Bitmap image)
        {
            if (_images.TryGetValue(image, out int known)) return known;
            var size = $" /Type /XObject /Subtype /Image /Width {image.Width} /Height {image.Height} /BitsPerComponent 8";
            if (image.Jpeg is { } jpeg)
            {
                var space = image.Components switch { 1 => "/DeviceGray", 4 => "/DeviceCMYK /Decode [1 0 1 0 1 0 1 0]", _ => "/DeviceRGB" };
                return _images[image] = PutStream(jpeg, size + $" /ColorSpace {space} /Filter /DCTDecode", isPacked: true);
            }
            var mask = image.Alpha == null ? "" : $" /SMask {PutStream(image.Alpha, size + " /ColorSpace /DeviceGray")} 0 R";
            return _images[image] = PutStream(image.Pixels!, size + " /ColorSpace /DeviceRGB" + mask);
        }

        #endregion

        #region fonts

        private int PutFont(EmbeddedFont font)
        {
            var face = font.Face;
            var program = face.Subset(font.Glyphs.Keys.ToHashSet());
            int file = PutStream(program, face.IsCff ? " /Subtype /CIDFontType0C" : $" /Length1 {program.Length}");
            string Units(double value) => N(Math.Round(value * 1000.0 / face.UnitsPerEm));
            // Subsets are marked by six letters.
            uint hash = 2166136261;
            foreach (var glyph in font.Glyphs.Keys) hash = (hash ^ glyph) * 16777619;
            var tag = new string(Enumerable.Range(0, 6).Select(i => (char)('A' + (hash >> i * 5) % 26)).ToArray());
            var name = $"{tag}+{face.PostScriptName}";
            int descriptor = Put($"<</Type /FontDescriptor /FontName /{name} /Flags {(face.ItalicAngle != 0 ? 68 : 4)} /FontBBox [{string.Join(' ', face.Box.Select(b => Units(b)))}] /ItalicAngle {N(face.ItalicAngle)} /Ascent {N(face.HheaAscent * 1000)} /Descent {N(-face.HheaDescent * 1000)} /CapHeight {Units(face.CapHeight)} /StemV {(face.IsBold ? 140 : 80)} /{(face.IsCff ? "FontFile3" : "FontFile2")} {file} 0 R>>");
            var widths = string.Join(' ', font.Glyphs.Keys.Select(g => (code: font.Code(g), width: face.Advance(g))).DistinctBy(g => g.code).OrderBy(g => g.code).Select(g => $"{g.code} [{N(Math.Round(g.width * 1000))}]"));
            int descendant = Put($"<</Type /Font /Subtype /{(face.IsCff ? "CIDFontType0" : "CIDFontType2")} /BaseFont /{name} /CIDSystemInfo <</Registry (Adobe) /Ordering (Identity) /Supplement 0>> /FontDescriptor {descriptor} 0 R /DW 1000 /W [{widths}]{(face.IsCff ? "" : " /CIDToGIDMap /Identity")}>>");
            int unicode = PutStream(Encoding.ASCII.GetBytes(UnicodeMap(font)));
            return Put($"<</Type /Font /Subtype /Type0 /BaseFont /{name} /Encoding /Identity-H /DescendantFonts [{descendant} 0 R] /ToUnicode {unicode} 0 R>>");
        }

        /// <summary>Which text the glyphs stand for, so that it can be searched and copied.</summary>
        private static string UnicodeMap(EmbeddedFont font)
        {
            var s = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo <</Registry (Adobe) /Ordering (UCS) /Supplement 0>> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
            foreach (var group in font.Glyphs.Where(g => g.Value > 0).Chunk(100))
            {
                s.Append($"{group.Length} beginbfchar\n");
                foreach (var (glyph, character) in group) s.Append($"<{font.Code(glyph):X4}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(char.ConvertFromUtf32(character is >= 0xD800 and <= 0xDFFF ? 0xFFFD : character)))}>\n");
                s.Append("endbfchar\n");
            }
            return s.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend").ToString();
        }

        #endregion
    }
}
