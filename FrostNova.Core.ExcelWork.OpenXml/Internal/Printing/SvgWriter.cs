using System.Drawing;
using System.Globalization;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>Writes a part of a page as an SVG image. Text becomes shapes, so that it looks the same without its fonts.</summary>
    internal sealed class SvgWriter
    {
        private readonly StringBuilder _body = new(), _shared = new();
        private readonly Dictionary<(FontFace, ushort), string> _glyphs = new();
        private readonly Dictionary<Bitmap, string> _images = new();
        private int _count;

        public static void Write(Stream output, PrintPage page, double left, double top, double width, double height, double scale, Color background, string? title, Action<string> omit)
        {
            var writer = new SvgWriter();
            writer.Run(page, omit);
            var s = new StringBuilder();
            // CSS counts 96 pixels per inch, the page 72 points.
            s.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{N(width * scale)}\" height=\"{N(height * scale)}\" viewBox=\"{N(left)} {N(top)} {N(width)} {N(height)}\">\n");
            if (!string.IsNullOrEmpty(title)) s.Append($"<title>{Escape(title)}</title>\n");
            if (writer._shared.Length > 0) s.Append("<defs>\n").Append(writer._shared).Append("</defs>\n");
            if (background.A > 0) s.Append($"<rect x=\"{N(left)}\" y=\"{N(top)}\" width=\"{N(width)}\" height=\"{N(height)}\"{Paint("fill", background)}/>\n");
            s.Append(writer._body).Append("</svg>\n");
            output.Write(new UTF8Encoding(false).GetBytes(s.ToString()));
        }

        private static string N(double value) => Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);
        private static string Escape(string text) => string.Concat(text.Where(c => c >= ' ')).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        private static string Paint(string name, Color c) => $" {name}=\"{Hex(c)}\"" + (c.A < 255 ? $" {name}-opacity=\"{N(c.A / 255.0)}\"" : "");

        private string Share(string element, string rest)
        {
            var id = "s" + ++_count;
            _shared.Append($"<{element} id=\"{id}\"{rest}\n");
            return id;
        }

        private static string Data(Outline outline, Func<double, string> n)
        {
            var s = new StringBuilder();
            foreach (var step in outline.Steps)
            {
                s.Append(step.Kind switch
                {
                    'M' => $"M{n(step.X)} {n(step.Y)}",
                    'L' => $"L{n(step.X)} {n(step.Y)}",
                    'C' => $"C{n(step.X1)} {n(step.Y1)} {n(step.X2)} {n(step.Y2)} {n(step.X)} {n(step.Y)}",
                    _ => "Z",
                });
            }
            return s.ToString();
        }

        private static bool IsStraight(Outline outline)
        {
            for (int i = 1; i < outline.Steps.Count; i++)
            {
                var (a, b) = (outline.Steps[i - 1], outline.Steps[i]);
                if (b.Kind == 'C' || b.Kind == 'L' && Math.Abs(a.X - b.X) > 0.001 && Math.Abs(a.Y - b.Y) > 0.001) return false;
            }
            return true;
        }

        private void Run(PrintPage page, Action<string> omit)
        {
            // Whether what is drawn now was turned, for each group that is open.
            var turned = new Stack<bool>([false]);
            foreach (var item in page.Items)
            {
                switch (item)
                {
                    case ClipItem c:
                        var clip = Share("clipPath", $"><rect x=\"{N(c.X)}\" y=\"{N(c.Y)}\" width=\"{N(c.Width)}\" height=\"{N(c.Height)}\"/></clipPath>");
                        _body.Append($"<g clip-path=\"url(#{clip})\">\n");
                        turned.Push(turned.Peek());
                        break;
                    case TurnItem t:
                        _body.Append($"<g transform=\"rotate({N(t.Angle)} {N(t.X)} {N(t.Y)})\">\n");
                        turned.Push(true);
                        break;
                    case UnclipItem:
                        _body.Append("</g>\n");
                        turned.Pop();
                        break;
                    case PathItem p:
                        _body.Append($"<path d=\"{Data(p.Outline, N)}\"").Append(p.Fill is { } fill ? Paint("fill", fill) : " fill=\"none\"");
                        if (p.Stroke is { } stroke && p.Width > 0) _body.Append(Paint("stroke", stroke)).Append($" stroke-width=\"{N(p.Width)}\"").Append(p.Dashes is { Length: > 0 } dashes ? $" stroke-dasharray=\"{string.Join(' ', dashes.Select(N))}\"" : "");
                        // Cells and their borders stay sharp.
                        _body.Append(!turned.Peek() && IsStraight(p.Outline) ? " shape-rendering=\"crispEdges\"/>\n" : "/>\n");
                        break;
                    case GradientItem g:
                        var gradient = Share("linearGradient", $" gradientUnits=\"userSpaceOnUse\" x1=\"{N(g.X1)}\" y1=\"{N(g.Y1)}\" x2=\"{N(g.X2)}\" y2=\"{N(g.Y2)}\">{string.Concat(g.Stops.Select(s => $"<stop offset=\"{N(s.at)}\" stop-color=\"{Hex(s.color)}\"/>"))}</linearGradient>");
                        _body.Append($"<path d=\"{Data(g.Outline, N)}\" fill=\"url(#{gradient})\"/>\n");
                        break;
                    case TextItem t: Text(t); break;
                    case ImageItem i:
                        try { Image(i); }
                        catch (NotSupportedException e) { omit($"A picture is left out: {e.Message}"); }
                        break;
                }
            }
        }

        private void Text(TextItem t)
        {
            double cos = Math.Cos(t.Angle * Math.PI / 180), sin = Math.Sin(t.Angle * Math.PI / 180), slant = t.Font.FakeItalic ? 0.33 : 0, along = 0;
            // Glyphs are kept a thousand times larger, so that rounding does not show.
            string M(double value) => Math.Round(value * t.Size / 1000, 6).ToString("0.######", CultureInfo.InvariantCulture);
            var matrix = $"{M(cos)} {M(-sin)} {M(sin - slant * cos)} {M(cos + slant * sin)}";
            var text = string.Concat(t.Characters.Where(c => c is not (>= 0xD800 and <= 0xDFFF)).Select(c => char.ConvertFromUtf32(c)));
            _body.Append($"<g{Paint("fill", t.Color)}{(t.Font.FakeBold ? Paint("stroke", t.Color) + " stroke-width=\"30\"" : "")} aria-label=\"{Escape(text).Replace("\"", "&quot;")}\">");
            for (int i = 0; i < t.Glyphs.Length; along += t.Advances[i++])
            {
                if (t.Characters[i] is ' ' or '\t' or 0x3000) continue;
                if (!_glyphs.TryGetValue((t.Font.Face, t.Glyphs[i]), out var id)) _glyphs[(t.Font.Face, t.Glyphs[i])] = id = Share("path", $" d=\"{Data(t.Font.Face.OutlineOf(t.Glyphs[i]), v => Math.Round(v * 1000).ToString(CultureInfo.InvariantCulture))}\"/>");
                _body.Append($"<use xlink:href=\"#{id}\" transform=\"matrix({matrix} {N(t.X + along * cos)} {N(t.Y - along * sin)})\"/>");
            }
            _body.Append("</g>\n");
        }

        private void Image(ImageItem i)
        {
            if (!_images.TryGetValue(i.Image, out var id))
            {
                string type = "jpeg";
                byte[] data;
                if (i.Image.Jpeg is { } jpeg && i.Image.Components != 4) data = jpeg;
                else
                {
                    type = "png";
                    var (rgb, pixels) = (i.Image.Rgb(), new byte[i.Image.Width * i.Image.Height * 4]);
                    for (int n = 0; n < pixels.Length / 4; n++) (pixels[n * 4], pixels[n * 4 + 1], pixels[n * 4 + 2], pixels[n * 4 + 3]) = (rgb[n * 3], rgb[n * 3 + 1], rgb[n * 3 + 2], i.Image.Alpha?[n] ?? 255);
                    using var file = new MemoryStream();
                    ImageWriter.WritePng(file, pixels, i.Image.Width, i.Image.Height, 96);
                    data = file.ToArray();
                }
                _images[i.Image] = id = Share("image", $" width=\"1\" height=\"1\" preserveAspectRatio=\"none\" xlink:href=\"data:image/{type};base64,{Convert.ToBase64String(data)}\"/>");
            }
            double w = i.Width / Math.Max(0.001, 1 - i.CutLeft - i.CutRight), h = i.Height / Math.Max(0.001, 1 - i.CutTop - i.CutBottom);
            bool isCut = i.CutLeft + i.CutTop + i.CutRight + i.CutBottom != 0;
            if (isCut) _body.Append($"<g clip-path=\"url(#{Share("clipPath", $"><rect x=\"{N(i.X)}\" y=\"{N(i.Y)}\" width=\"{N(i.Width)}\" height=\"{N(i.Height)}\"/></clipPath>")})\">");
            _body.Append($"<use xlink:href=\"#{id}\" transform=\"matrix({N(w)} 0 0 {N(h)} {N(i.X - i.CutLeft * w)} {N(i.Y - i.CutTop * h)})\"/>").Append(isCut ? "</g>\n" : "\n");
        }
    }
}
