using System.Drawing;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>
    /// One page as a list of things to draw, in points from the top left corner. The same page goes to a PDF file, a
    /// printer or an image.
    /// </summary>
    internal sealed class PrintPage(double width, double height)
    {
        public double Width => width;
        public double Height => height;
        /// <summary>The number Windows and Excel have for the paper.</summary>
        public int Paper { get; init; } = 9;
        public bool IsLandscape { get; init; }
        public List<PageItem> Items { get; } = new();
        /// <summary>The items without gradients, which are taken apart into bands.</summary>
        public IEnumerable<PageItem> Flat => Items.SelectMany(i => i is GradientItem g ? g.Bands : Enumerable.Repeat(i, 1));

        /// <summary>The smallest box around everything drawn.</summary>
        public (double left, double top, double right, double bottom) Bounds()
        {
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            var turns = new Stack<Func<double, double, (double x, double y)>>();
            Func<double, double, (double x, double y)> place = (x, y) => (x, y);
            void Include(double x, double y, double around)
            {
                var (px, py) = place(x, y);
                (left, top, right, bottom) = (Math.Min(left, px - around), Math.Min(top, py - around), Math.Max(right, px + around), Math.Max(bottom, py + around));
            }
            foreach (var item in Items)
            {
                switch (item)
                {
                    case ClipItem: turns.Push(place); break;
                    case UnclipItem: place = turns.Pop(); break;
                    case TurnItem t:
                        turns.Push(place);
                        var outer = place;
                        double cos = Math.Cos(t.Angle * Math.PI / 180), sin = Math.Sin(t.Angle * Math.PI / 180);
                        place = (x, y) => outer(t.X + (x - t.X) * cos - (y - t.Y) * sin, t.Y + (x - t.X) * sin + (y - t.Y) * cos);
                        break;
                    case PathItem p: foreach (var s in p.Outline.Steps) if (s.Kind != 'Z') Include(s.X, s.Y, p.Stroke == null ? 0 : p.Width / 2); break;
                    case GradientItem g: foreach (var s in g.Outline.Steps) if (s.Kind != 'Z') Include(s.X, s.Y, 0); break;
                    case ImageItem i:
                        foreach (var (x, y) in new[] { (i.X, i.Y), (i.X + i.Width, i.Y), (i.X, i.Y + i.Height), (i.X + i.Width, i.Y + i.Height) }) Include(x, y, 0);
                        break;
                    case TextItem t:
                        double c = Math.Cos(t.Angle * Math.PI / 180), n = Math.Sin(t.Angle * Math.PI / 180), length = t.Advances.Sum();
                        foreach (var (along, up) in new[] { (0, -0.25), (length, -0.25), (0, 0.9), (length, 0.9) }) Include(t.X + along * c - up * t.Size * n, t.Y - along * n - up * t.Size * c, 0);
                        break;
                }
            }
            return left > right ? (0, 0, Width, Height) : (left, top, right, bottom);
        }

        /// <summary>Add everything another page shows, at a different size and place.</summary>
        public void Add(PrintPage other, double scale, double left, double top)
        {
            double X(double x) => left + x * scale;
            double Y(double y) => top + y * scale;
            Outline Move(Outline outline)
            {
                var result = new Outline();
                result.Steps.AddRange(outline.Steps.Select(s => new Outline.Step(s.Kind, X(s.X), Y(s.Y), X(s.X1), Y(s.Y1), X(s.X2), Y(s.Y2))));
                return result;
            }
            PathItem Path(PathItem p) => p with { Outline = Move(p.Outline), Width = p.Width * scale, Dashes = p.Dashes?.Select(d => d * scale).ToArray() };
            foreach (var item in other.Items)
            {
                Items.Add(item switch
                {
                    PathItem p => Path(p),
                    GradientItem g => g with { Outline = Move(g.Outline), X1 = X(g.X1), Y1 = Y(g.Y1), X2 = X(g.X2), Y2 = Y(g.Y2), Bands = g.Bands.Select(Path).ToList() },
                    TextItem t => t with { Size = t.Size * scale, X = X(t.X), Y = Y(t.Y), Advances = t.Advances.Select(a => a * scale).ToArray() },
                    ImageItem i => i with { X = X(i.X), Y = Y(i.Y), Width = i.Width * scale, Height = i.Height * scale },
                    ClipItem c => new ClipItem(X(c.X), Y(c.Y), c.Width * scale, c.Height * scale),
                    TurnItem t => t with { X = X(t.X), Y = Y(t.Y) },
                    _ => item,
                });
            }
        }

        public void Fill(double x1, double y1, double x2, double y2, Color color)
        {
            if (x2 > x1 && y2 > y1) Items.Add(new PathItem(Outline.Rectangle(x1, y1, x2 - x1, y2 - y1), color, null, 0, null));
        }

        public void Line(double x1, double y1, double x2, double y2, double width, Color color, double[]? dashes = null)
            => Items.Add(new PathItem(new Outline().Move(x1, y1).Line(x2, y2), null, color, width, dashes));

        public void Clip(double x1, double y1, double x2, double y2) => Items.Add(new ClipItem(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1)));
        public void Unclip() => Items.Add(new UnclipItem());

        public void Turn(double angle, double x, double y) => Items.Add(new TurnItem(angle, x, y));
    }

    internal abstract record PageItem;

    internal sealed record PathItem(Outline Outline, Color? Fill, Color? Stroke, double Width, double[]? Dashes) : PageItem;

    /// <summary>A shape whose color changes evenly from one point to another.</summary>
    /// <param name="Bands">The same as narrow bands of one color each, for PDF files and printers.</param>
    internal sealed record GradientItem(Outline Outline, List<(double at, Color color)> Stops, double X1, double Y1, double X2, double Y2, List<PathItem> Bands) : PageItem
    {
        public Color ColorAt(double share)
        {
            int next = Stops.FindIndex(s => s.at >= share);
            return next < 0 ? Stops[^1].color : next == 0 ? Stops[0].color
                : SheetPrinter.Mix(Stops[next - 1].color, Stops[next].color, (share - Stops[next - 1].at) / Math.Max(1e-9, Stops[next].at - Stops[next - 1].at));
        }
    }

    /// <summary>Glyphs on a baseline that starts at a point and may be turned counterclockwise, in degrees.</summary>
    /// <param name="Advances">The width of each glyph in points.</param>
    /// <param name="Characters">The character each glyph stands for.</param>
    internal sealed record TextItem(FontChoice Font, double Size, double X, double Y, double Angle, ushort[] Glyphs, double[] Advances, int[] Characters, Color Color) : PageItem;

    /// <summary>An image and the part of it that is shown, as fractions cut off at the sides.</summary>
    internal sealed record ImageItem(Bitmap Image, double X, double Y, double Width, double Height, double CutLeft = 0, double CutTop = 0, double CutRight = 0, double CutBottom = 0) : PageItem;

    /// <summary>Limits what follows to a rectangle, up to the matching <see cref="UnclipItem"/>.</summary>
    internal sealed record ClipItem(double X, double Y, double Width, double Height) : PageItem;

    /// <summary>Turns what follows clockwise around a point, up to the matching <see cref="UnclipItem"/>.</summary>
    internal sealed record TurnItem(double Angle, double X, double Y) : PageItem;

    internal sealed record UnclipItem : PageItem;

    /// <summary>A shape made of lines and Bézier curves.</summary>
    internal sealed class Outline
    {
        public readonly record struct Step(char Kind, double X, double Y, double X1 = 0, double Y1 = 0, double X2 = 0, double Y2 = 0);

        // The distance of the control points that makes four curves a circle.
        private const double Round = 0.5522847498;

        public List<Step> Steps { get; } = new();

        public Outline Move(double x, double y) { Steps.Add(new('M', x, y)); return this; }
        public Outline Line(double x, double y) { Steps.Add(new('L', x, y)); return this; }
        public Outline Curve(double x1, double y1, double x2, double y2, double x, double y) { Steps.Add(new('C', x, y, x1, y1, x2, y2)); return this; }
        public Outline Close() { Steps.Add(new('Z', 0, 0)); return this; }

        public static Outline Rectangle(double x, double y, double w, double h) => new Outline().Move(x, y).Line(x + w, y).Line(x + w, y + h).Line(x, y + h).Close();

        public static Outline Polygon(params (double x, double y)[] points)
        {
            var result = new Outline().Move(points[0].x, points[0].y);
            foreach (var (x, y) in points.Skip(1)) result.Line(x, y);
            return result.Close();
        }

        public static Outline Ellipse(double x, double y, double w, double h) => RoundRectangle(x, y, w, h, w / 2, h / 2);

        public static Outline RoundRectangle(double x, double y, double w, double h, double rx, double ry)
        {
            double cx = rx * (1 - Round), cy = ry * (1 - Round), r = x + w, b = y + h;
            return new Outline().Move(x + rx, y).Line(r - rx, y).Curve(r - cx, y, r, y + cy, r, y + ry).Line(r, b - ry).Curve(r, b - cy, r - cx, b, r - rx, b)
                .Line(x + rx, b).Curve(x + cx, b, x, b - cy, x, b - ry).Line(x, y + ry).Curve(x, y + cy, x + cx, y, x + rx, y).Close();
        }

        /// <summary>Add an arc around a center, with angles in degrees clockwise from the right.</summary>
        public Outline Arc(double cx, double cy, double rx, double ry, double from, double sweep)
        {
            int parts = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / 90));
            double step = sweep / parts * Math.PI / 180, a = from * Math.PI / 180, k = 4 / 3.0 * Math.Tan(step / 4);
            for (int i = 0; i < parts; i++, a += step)
            {
                double c1 = Math.Cos(a), s1 = Math.Sin(a), c2 = Math.Cos(a + step), s2 = Math.Sin(a + step);
                Curve(cx + rx * (c1 - k * s1), cy + ry * (s1 + k * c1), cx + rx * (c2 + k * s2), cy + ry * (s2 - k * c2), cx + rx * c2, cy + ry * s2);
            }
            return this;
        }
    }
}
