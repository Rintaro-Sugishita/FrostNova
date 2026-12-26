using System.Drawing;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>
    /// Turns a part of a page into pixels, without any function of the operating system. Edges are smoothed; lines and boxes
    /// that run along the pixels are put exactly on them, as a screen shows them.
    /// </summary>
    internal sealed class Raster
    {
        /// <summary>Where a point of the page goes: x' = A x + C y + E, y' = B x + D y + F.</summary>
        private readonly record struct Place(double A, double B, double C, double D, double E, double F)
        {
            public (double x, double y) Of(double x, double y) => (A * x + C * y + E, B * x + D * y + F);
            /// <summary>This place for something that was turned clockwise around a point before.</summary>
            public Place Turned(double degrees, double x, double y)
            {
                double cos = Math.Cos(degrees * Math.PI / 180), sin = Math.Sin(degrees * Math.PI / 180);
                return After(cos, sin, -sin, cos, x - x * cos + y * sin, y - x * sin - y * cos);
            }
            public Place After(double a, double b, double c, double d, double e, double f)
                => new(A * a + C * b, B * a + D * b, A * c + C * d, B * c + D * d, A * e + C * f + E, B * e + D * f + F);
            public double Size => Math.Sqrt(Math.Abs(A * D - B * C));
        }

        private readonly record struct Box(int Left, int Top, int Right, int Bottom)
        {
            public Box Cut(Box other) => new(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Max(Math.Max(Left, other.Left), Math.Min(Right, other.Right)), Math.Max(Math.Max(Top, other.Top), Math.Min(Bottom, other.Bottom)));
        }

        private sealed record State(Place Place, Box Clip, float[]? Mask);

        /// <summary>Points of a line that is closed or not.</summary>
        private sealed record Path(List<(double x, double y)> Points, bool IsClosed);

        /// <summary>The coverage of a small area, from 0 to 1.</summary>
        private sealed record Stamp(int Left, int Top, int Width, int Height, float[] Cover);

        private const double Near = 1e-6;

        private readonly int _width, _height;
        private readonly double _scale;
        private readonly byte[] _pixels;
        private readonly Dictionary<(FontChoice, ushort), Outline> _outlines = new();
        private readonly Dictionary<(FontChoice, ushort, double, int), Stamp> _stamps = new();
        private readonly Dictionary<(Bitmap, int, int), (float[] pixels, int width, int height)> _images = new();
        private State _state;

        private Raster(double left, double top, int width, int height, double scale, Color background)
        {
            (_width, _height, _scale) = (width, height, scale);
            _pixels = new byte[width * height * 4];
            if (background.A > 0) for (int i = 0; i < _pixels.Length; i += 4) (_pixels[i], _pixels[i + 1], _pixels[i + 2], _pixels[i + 3]) = (background.R, background.G, background.B, background.A);
            _state = new State(new Place(scale, 0, 0, scale, -left * scale, -top * scale), new Box(0, 0, width, height), null);
        }

        /// <summary>Red, green, blue and opacity of every pixel of a part of a page that starts at a point.</summary>
        public static byte[] Draw(PrintPage page, double left, double top, int width, int height, double scale, Color background, Action<string> omit)
        {
            var raster = new Raster(left, top, width, height, scale, background);
            var saved = new Stack<State>();
            foreach (var item in page.Items)
            {
                switch (item)
                {
                    case PathItem path: raster.Draw(path); break;
                    case GradientItem gradient: raster.Draw(gradient); break;
                    case TextItem text: raster.Draw(text); break;
                    case ImageItem image:
                        try { raster.Draw(image); }
                        catch (NotSupportedException e) { omit($"A picture is left out: {e.Message}"); }
                        break;
                    case ClipItem clip:
                        saved.Push(raster._state);
                        raster.Clip(clip);
                        break;
                    case TurnItem turn:
                        saved.Push(raster._state);
                        raster._state = raster._state with { Place = raster._state.Place.Turned(turn.Angle, turn.X, turn.Y) };
                        break;
                    case UnclipItem: if (saved.TryPop(out var last)) raster._state = last; break;
                }
            }
            return raster._pixels;
        }

        #region paths

        /// <summary>The pixel an edge falls on. An edge in the middle of a pixel goes to the left, as in Excel.</summary>
        private static int Snap(double value) => (int)Math.Ceiling(Math.Clamp(value, -1e6, 1e6) - 0.5 - Near);

        private static List<Path> Flatten(Outline outline, Place place)
        {
            var result = new List<Path>();
            var points = new List<(double x, double y)>();
            void End(bool isClosed)
            {
                if (points.Count > 1 || points.Count == 1 && isClosed) result.Add(new Path(points, isClosed));
                points = [];
            }
            foreach (var s in outline.Steps)
            {
                if (s.Kind == 'M') End(false);
                if (s.Kind is 'M' or 'L') { points.Add(place.Of(s.X, s.Y)); continue; }
                if (s.Kind == 'Z')
                {
                    var first = points.Count > 0 ? points[0] : default;
                    End(true);
                    points.Add(first); // what follows without a new start goes on from here
                    continue;
                }
                if (points.Count == 0) continue;
                var (p0, p1, p2, p3) = (points[^1], place.Of(s.X1, s.Y1), place.Of(s.X2, s.Y2), place.Of(s.X, s.Y));
                double bend = Math.Max(Math.Abs(p0.x - 2 * p1.x + p2.x) + Math.Abs(p0.y - 2 * p1.y + p2.y), Math.Abs(p1.x - 2 * p2.x + p3.x) + Math.Abs(p1.y - 2 * p2.y + p3.y));
                int parts = Math.Clamp((int)Math.Ceiling(Math.Sqrt(bend * 7.5)), 1, 200);
                for (int i = 1; i <= parts; i++)
                {
                    double t = i / (double)parts, u = 1 - t, a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
                    points.Add((a * p0.x + b * p1.x + c * p2.x + d * p3.x, a * p0.y + b * p1.y + c * p2.y + d * p3.y));
                }
            }
            End(false);
            return result;
        }

        /// <summary>The edges of a path that is a box along the pixels.</summary>
        private static (double left, double top, double right, double bottom)? BoxOf(List<Path> paths)
        {
            if (paths.Count != 1 || !paths[0].IsClosed || paths[0].Points is not { Count: 4 } p) return null;
            for (int i = 0; i < 4; i++)
            {
                var (a, b) = (p[i], p[(i + 1) % 4]);
                bool isAcross = i % 2 == 0 == Math.Abs(p[0].y - p[1].y) < Near;
                if (Math.Abs(isAcross ? a.y - b.y : a.x - b.x) >= Near) return null;
            }
            return (Math.Min(p[0].x, p[2].x), Math.Min(p[0].y, p[2].y), Math.Max(p[0].x, p[2].x), Math.Max(p[0].y, p[2].y));
        }

        private void Draw(PathItem item)
        {
            var paths = Flatten(item.Outline, _state.Place);
            var box = BoxOf(paths);
            if (item.Fill is { } fill)
            {
                if (box is { } b) FillBox(b, fill);
                else Fill(paths, fill);
            }
            if (item.Stroke is not { } stroke || item.Width <= 0) return;
            double size = _state.Place.Size, width = item.Width * size;
            var dashes = item.Dashes?.Select(d => Math.Max(0.5, d * size)).ToArray();
            if (dashes is { Length: 0 }) dashes = null;
            if (box is { } frame && dashes == null)
            {
                double half = width / 2;
                Straight(true, frame.top, frame.left - half, frame.right + half, width, stroke, null);
                Straight(true, frame.bottom, frame.left - half, frame.right + half, width, stroke, null);
                Straight(false, frame.left, frame.top + half, frame.bottom - half, width, stroke, null);
                Straight(false, frame.right, frame.top + half, frame.bottom - half, width, stroke, null);
                return;
            }
            if (paths is [{ IsClosed: false, Points: [var from, var to] }])
            {
                if (Math.Abs(from.y - to.y) < Near) { Straight(true, from.y, Math.Min(from.x, to.x), Math.Max(from.x, to.x), width, stroke, dashes); return; }
                if (Math.Abs(from.x - to.x) < Near) { Straight(false, from.x, Math.Min(from.y, to.y), Math.Max(from.y, to.y), width, stroke, dashes); return; }
            }
            // Lines thinner than a pixel are drawn paler instead.
            if (width < 1) stroke = Paler(stroke, width);
            Fill(Stroke(dashes == null ? paths : paths.SelectMany(p => Dash(p, dashes)).ToList(), Math.Max(1, width)), stroke);
        }

        private static Color Paler(Color color, double width) => Color.FromArgb((int)Math.Round(color.A * Math.Clamp(width, 0.35, 1)), color);

        private void FillBox((double left, double top, double right, double bottom) b, Color color)
        {
            var box = new Box(Snap(b.left), Snap(b.top), Snap(b.right), Snap(b.bottom));
            // Something narrow stays visible.
            if (box.Right == box.Left && b.right - b.left > 0.2) box = box with { Right = box.Left + 1 };
            if (box.Bottom == box.Top && b.bottom - b.top > 0.2) box = box with { Bottom = box.Top + 1 };
            Fill(box, color);
        }

        private void Fill(Box box, Color color)
        {
            box = box.Cut(_state.Clip);
            for (int y = box.Top; y < box.Bottom; y++)
                for (int x = box.Left, at = (y * _width + x) * 4; x < box.Right; x++, at += 4) Blend(at, color, _state.Mask?[y * _width + x] ?? 1);
        }

        private void Straight(bool isAcross, double at, double from, double to, double width, Color color, double[]? dashes)
        {
            int thickness = Math.Max(1, (int)Math.Round(width)), start = Snap(at - thickness / 2.0);
            if (width < 1) color = Paler(color, width);
            void Part(double a, double b)
            {
                int first = Snap(a), last = Math.Max(Snap(b), first + (dashes == null ? 0 : 1));
                Fill(isAcross ? new Box(first, start, last, start + thickness) : new Box(start, first, start + thickness, last), color);
            }
            if (dashes == null) { Part(from, to); return; }
            double position = from;
            for (int i = 0; position < to && i < 100000; i++)
            {
                double end = Math.Min(to, position + dashes[i % dashes.Length]);
                if (i % 2 == 0) Part(position, end);
                position = end;
            }
        }

        private static IEnumerable<Path> Dash(Path path, double[] dashes)
        {
            var points = path.IsClosed ? [.. path.Points, path.Points[0]] : path.Points;
            int index = 0;
            double left = dashes[0];
            var current = new List<(double x, double y)> { points[0] };
            var result = new List<Path>();
            for (int i = 1; i < points.Count; i++)
            {
                var (a, b) = (points[i - 1], points[i]);
                double length = Math.Sqrt((b.x - a.x) * (b.x - a.x) + (b.y - a.y) * (b.y - a.y)), done = 0;
                while (length - done > left && result.Count < 100000)
                {
                    done += left;
                    var p = (a.x + (b.x - a.x) * done / length, a.y + (b.y - a.y) * done / length);
                    current.Add(p);
                    if (index % 2 == 0) result.Add(new Path(current, false));
                    current = [p];
                    left = dashes[++index % dashes.Length];
                }
                left -= length - done;
                current.Add(b);
            }
            if (index % 2 == 0 && current.Count > 1) result.Add(new Path(current, false));
            return result;
        }

        /// <summary>The area a pen covers, as pieces that overlap: one for each line and one for each corner.</summary>
        private static List<Path> Stroke(List<Path> paths, double width)
        {
            var result = new List<Path>();
            double half = width / 2;
            void Piece(params (double x, double y)[] points)
            {
                double area = 0;
                for (int i = 0; i < points.Length; i++) { var (a, b) = (points[i], points[(i + 1) % points.Length]); area += a.x * b.y - b.x * a.y; }
                // Pieces that run the other way round would cut holes into each other.
                if (area < 0) Array.Reverse(points);
                result.Add(new Path(points.ToList(), true));
            }
            foreach (var path in paths)
            {
                var points = new List<(double x, double y)>();
                foreach (var p in path.Points) if (points.Count == 0 || Math.Abs(p.x - points[^1].x) + Math.Abs(p.y - points[^1].y) > 1e-4) points.Add(p);
                bool isClosed = path.IsClosed && points.Count > 2;
                if (isClosed && Math.Abs(points[0].x - points[^1].x) + Math.Abs(points[0].y - points[^1].y) < 1e-4) points.RemoveAt(points.Count - 1);
                if (points.Count < 2) continue;
                int lines = isClosed ? points.Count : points.Count - 1;
                (double x, double y) Side(int i)
                {
                    var (a, b) = (points[i], points[(i + 1) % points.Count]);
                    double length = Math.Sqrt((b.x - a.x) * (b.x - a.x) + (b.y - a.y) * (b.y - a.y));
                    return (-(b.y - a.y) / length * half, (b.x - a.x) / length * half);
                }
                for (int i = 0; i < lines; i++)
                {
                    var (a, b, s) = (points[i], points[(i + 1) % points.Count], Side(i));
                    Piece((a.x + s.x, a.y + s.y), (b.x + s.x, b.y + s.y), (b.x - s.x, b.y - s.y), (a.x - s.x, a.y - s.y));
                    if (i + 1 == lines && !isClosed) continue;
                    var n = Side((i + 1) % lines);
                    double cross = s.x * n.y - s.y * n.x, dot = (s.x * n.x + s.y * n.y) / (half * half);
                    if (Math.Abs(cross) < 1e-9) continue;
                    // The gap is on the outer side of the bend.
                    if (cross > 0) (s, n) = ((-s.x, -s.y), (-n.x, -n.y));
                    var (p, q) = ((b.x + s.x, b.y + s.y), (b.x + n.x, b.y + n.y));
                    // Very sharp corners are cut off.
                    if (dot < -0.9) Piece(b, p, q);
                    else Piece(b, p, (b.x + (s.x + n.x) / (1 + dot), b.y + (s.y + n.y) / (1 + dot)), q);
                }
            }
            return result;
        }

        #endregion

        #region coverage

        private const int Lines = 16;

        /// <summary>
        /// Work out how much of each pixel an area covers, where parts that overlap count once. Every row of pixels is cut
        /// into thin lines; along those the coverage is exact.
        /// </summary>
        private static void Scan(List<Path> paths, Box clip, Action<int, int, float[], int> row)
        {
            var edges = new List<(double top, double bottom, double x, double slope, int turn)>();
            double left = double.MaxValue, right = double.MinValue, highest = double.MaxValue, lowest = double.MinValue;
            foreach (var path in paths)
            {
                var p = path.Points;
                for (int i = 0; i < p.Count; i++)
                {
                    var (a, b) = (p[i], p[(i + 1) % p.Count]);
                    (left, right) = (Math.Min(left, a.x), Math.Max(right, a.x));
                    (highest, lowest) = (Math.Min(highest, a.y), Math.Max(lowest, a.y));
                    if (a.y == b.y) continue;
                    int turn = a.y < b.y ? 1 : -1;
                    if (turn < 0) (a, b) = (b, a);
                    edges.Add((a.y, b.y, a.x, (b.x - a.x) / (b.y - a.y), turn));
                }
            }
            if (edges.Count == 0) return;
            int from = (int)Math.Max(clip.Left, Math.Floor(left)), to = (int)Math.Min(clip.Right, Math.Ceiling(right)), first = (int)Math.Max(clip.Top, Math.Floor(highest)), last = (int)Math.Min(clip.Bottom, Math.Ceiling(lowest));
            if (to <= from || last <= first) return;
            edges.Sort((a, b) => a.top.CompareTo(b.top));
            int width = to - from, next = 0;
            var cover = new float[width + 1];
            var change = new float[width + 2];
            var active = new List<int>();
            var hits = new List<(double x, int turn)>();
            for (int y = first; y < last; y++)
            {
                while (next < edges.Count && edges[next].top < y + 1) active.Add(next++);
                active.RemoveAll(e => edges[e].bottom <= y);
                if (active.Count == 0) continue;
                Array.Clear(cover);
                Array.Clear(change);
                for (int k = 0; k < Lines; k++)
                {
                    double at = y + (k + 0.5) / Lines;
                    hits.Clear();
                    foreach (int e in active)
                    {
                        var edge = edges[e];
                        if (edge.top <= at && edge.bottom > at) hits.Add((edge.x + (at - edge.top) * edge.slope - from, edge.turn));
                    }
                    hits.Sort((a, b) => a.x.CompareTo(b.x));
                    int turns = 0;
                    double start = 0;
                    foreach (var (x, turn) in hits)
                    {
                        if (turns == 0) start = x;
                        turns += turn;
                        if (turns != 0) continue;
                        double a = Math.Clamp(start, 0, width), b = Math.Clamp(x, 0, width);
                        if (b <= a) continue;
                        int i = (int)a, j = (int)b;
                        if (i == j) { cover[i] += (float)(b - a); continue; }
                        cover[i] += (float)(i + 1 - a);
                        cover[j] += (float)(b - j);
                        change[i + 1]++;
                        change[j]--;
                    }
                }
                float full = 0;
                for (int i = 0; i < width; i++)
                {
                    full += change[i];
                    cover[i] = Math.Min(1, (cover[i] + full) / Lines);
                }
                row(y, from, cover, width);
            }
        }

        private void Fill(List<Path> paths, Color color) => Fill(paths, (_, _) => color);

        private void Fill(List<Path> paths, Func<int, int, Color> paint)
        {
            Scan(paths, _state.Clip, (y, from, cover, width) =>
            {
                for (int i = 0, at = (y * _width + from) * 4; i < width; i++, at += 4)
                {
                    float share = cover[i] * (_state.Mask?[y * _width + from + i] ?? 1);
                    if (share > 0.002f) Blend(at, paint(from + i, y), share);
                }
            });
        }

        private void Blend(int at, Color color, float share)
        {
            share *= color.A / 255f;
            if (share >= 0.999f) { (_pixels[at], _pixels[at + 1], _pixels[at + 2], _pixels[at + 3]) = (color.R, color.G, color.B, 255); return; }
            if (share <= 0) return;
            float below = _pixels[at + 3] / 255f, all = share + below * (1 - share), weight = share / all;
            _pixels[at] = (byte)(_pixels[at] + (color.R - _pixels[at]) * weight + 0.5f);
            _pixels[at + 1] = (byte)(_pixels[at + 1] + (color.G - _pixels[at + 1]) * weight + 0.5f);
            _pixels[at + 2] = (byte)(_pixels[at + 2] + (color.B - _pixels[at + 2]) * weight + 0.5f);
            _pixels[at + 3] = (byte)(all * 255 + 0.5f);
        }

        private void Clip(ClipItem item)
        {
            var paths = Flatten(Outline.Rectangle(item.X, item.Y, item.Width, item.Height), _state.Place);
            if (BoxOf(paths) is { } box) { _state = _state with { Clip = _state.Clip.Cut(new Box(Snap(box.left), Snap(box.top), Snap(box.right), Snap(box.bottom))) }; return; }
            var mask = new float[_width * _height];
            Scan(paths, _state.Clip, (y, from, cover, width) => { for (int i = 0; i < width; i++) mask[y * _width + from + i] = cover[i] * (_state.Mask?[y * _width + from + i] ?? 1); });
            _state = _state with { Mask = mask };
        }

        #endregion

        #region gradients, text and images

        private void Draw(GradientItem item)
        {
            var paths = Flatten(item.Outline, _state.Place);
            // Points along the way of the colors, as seen from a pixel.
            var (x0, y0) = _state.Place.Of(item.X1, item.Y1);
            var (x1, y1) = _state.Place.Of(item.X2, item.Y2);
            double dx = x1 - x0, dy = y1 - y0, length = Math.Max(1e-9, dx * dx + dy * dy);
            var colors = Enumerable.Range(0, 257).Select(i => item.ColorAt(i / 256.0)).ToArray();
            Color At(int x, int y) => colors[(int)Math.Round(Math.Clamp(((x + 0.5 - x0) * dx + (y + 0.5 - y0) * dy) / length, 0, 1) * 256)];
            if (BoxOf(paths) is { } b)
            {
                var (left, top, right, bottom) = (Snap(b.left), Snap(b.top), Snap(b.right), Snap(b.bottom));
                paths = [new Path([(left, top), (right, top), (right, bottom), (left, bottom)], true)];
            }
            Fill(paths, At);
        }

        private List<Path> GlyphPaths(FontChoice font, ushort glyph, Place place, double size)
        {
            if (!_outlines.TryGetValue((font, glyph), out var outline)) _outlines[(font, glyph)] = outline = font.Face.OutlineOf(glyph);
            var paths = Flatten(outline, place);
            if (!font.FakeBold) return paths;
            // A missing bold face is imitated by an outline, whose pieces must run the way the glyph does.
            var pen = Stroke(paths, size * 0.03);
            double area = paths.Sum(p => { double sum = 0; for (int i = 0; i < p.Points.Count; i++) { var (a, b) = (p.Points[i], p.Points[(i + 1) % p.Points.Count]); sum += a.x * b.y - b.x * a.y; } return sum; });
            if (area < 0) foreach (var piece in pen) piece.Points.Reverse();
            return [.. paths, .. pen];
        }

        private void Draw(TextItem item)
        {
            double cos = Math.Cos(item.Angle * Math.PI / 180), sin = Math.Sin(item.Angle * Math.PI / 180), slant = item.Font.FakeItalic ? 0.33 : 0, along = 0;
            // From the outline at size 1, where y points down, to the page.
            var turned = _state.Place.After(item.Size * cos, -item.Size * sin, item.Size * (sin - slant * cos), item.Size * (cos + slant * sin), 0, 0);
            double size = item.Size * _state.Place.Size;
            if (size < 0.3) return;
            bool isPlain = Math.Abs(turned.B) < Near && turned.A > 0 && turned.D > 0 && size < 200;
            for (int i = 0; i < item.Glyphs.Length; along += item.Advances[i++])
            {
                if (item.Characters[i] is ' ' or '\t' or 0x3000) continue;
                var (x, y) = _state.Place.Of(item.X + along * cos, item.Y - along * sin);
                var clip = _state.Clip;
                if (x < clip.Left - 3 * size || x > clip.Right + 3 * size || y < clip.Top - 3 * size || y > clip.Bottom + 3 * size) continue;
                if (!isPlain)
                {
                    Fill(GlyphPaths(item.Font, item.Glyphs[i], turned with { E = x, F = y }, size), item.Color);
                    continue;
                }
                // Straight text stands on a row of pixels, and in steps of a quarter pixel across.
                int column = (int)Math.Floor(x), step = (int)((x - column) * 4), line = (int)Math.Round(y);
                var key = (item.Font, item.Glyphs[i], size, step);
                if (!_stamps.TryGetValue(key, out var stamp)) _stamps[key] = stamp = MakeStamp(GlyphPaths(item.Font, item.Glyphs[i], turned with { E = step / 4.0 + 0.125, F = 0 }, size));
                for (int row = 0; row < stamp.Height; row++)
                {
                    int py = line + stamp.Top + row;
                    if (py < clip.Top || py >= clip.Bottom) continue;
                    for (int c = Math.Max(0, clip.Left - column - stamp.Left); c < stamp.Width && column + stamp.Left + c < clip.Right; c++)
                    {
                        float cover = stamp.Cover[row * stamp.Width + c];
                        if (cover <= 0) continue;
                        int pixel = py * _width + column + stamp.Left + c;
                        Blend(pixel * 4, item.Color, cover * (_state.Mask?[pixel] ?? 1));
                    }
                }
            }
        }

        private static Stamp MakeStamp(List<Path> paths)
        {
            var points = paths.SelectMany(p => p.Points).ToList();
            if (points.Count == 0) return new Stamp(0, 0, 0, 0, []);
            int left = (int)Math.Floor(points.Min(p => p.x)), top = (int)Math.Floor(points.Min(p => p.y)), width = (int)Math.Ceiling(points.Max(p => p.x)) - left + 1, height = (int)Math.Ceiling(points.Max(p => p.y)) - top + 1;
            var cover = new float[width * height];
            Scan(paths, new Box(left, top, left + width, top + height), (y, from, row, count) =>
            {
                // Small dark text looks thinner than it is when its edges are mixed evenly.
                for (int i = 0; i < count; i++) cover[(y - top) * width + from - left + i] = MathF.Pow(row[i], 0.8f);
            });
            return new Stamp(left, top, width, height, cover);
        }

        private void Draw(ImageItem item)
        {
            var frame = Flatten(Outline.Rectangle(item.X, item.Y, item.Width, item.Height), _state.Place);
            if (item.Width <= 0 || item.Height <= 0) return;
            double fullWidth = item.Width / Math.Max(0.001, 1 - item.CutLeft - item.CutRight), fullHeight = item.Height / Math.Max(0.001, 1 - item.CutTop - item.CutBottom), size = _state.Place.Size;
            var (pixels, w, h) = Sized(item.Image, (int)Math.Ceiling(fullWidth * size), (int)Math.Ceiling(fullHeight * size));
            // The way back: from a pixel to a place in the image.
            var place = _state.Place.After(fullWidth / w, 0, 0, fullHeight / h, item.X - item.CutLeft * fullWidth, item.Y - item.CutTop * fullHeight);
            double turn = place.A * place.D - place.B * place.C;
            if (Math.Abs(turn) < 1e-12) return;
            if (BoxOf(frame) is { } b)
            {
                var (left, top, right, bottom) = (Snap(b.left), Snap(b.top), Snap(b.right), Snap(b.bottom));
                frame = [new Path([(left, top), (right, top), (right, bottom), (left, bottom)], true)];
            }
            Fill(frame, (px, py) =>
            {
                double dx = px + 0.5 - place.E, dy = py + 0.5 - place.F, x = (place.D * dx - place.C * dy) / turn - 0.5, y = (place.A * dy - place.B * dx) / turn - 0.5;
                int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
                float fx = (float)(x - x0), fy = (float)(y - y0), r = 0, g = 0, b = 0, a = 0;
                for (int k = 0; k < 4; k++)
                {
                    float weight = ((k & 1) == 0 ? 1 - fx : fx) * (k < 2 ? 1 - fy : fy);
                    if (weight <= 0) continue;
                    int at = (Math.Clamp(y0 + (k >> 1), 0, h - 1) * w + Math.Clamp(x0 + (k & 1), 0, w - 1)) * 4;
                    r += pixels[at] * weight; g += pixels[at + 1] * weight; b += pixels[at + 2] * weight; a += pixels[at + 3] * weight;
                }
                return a <= 0 ? Color.Transparent : Color.FromArgb((int)(a * 255 + 0.5f), (int)Math.Min(255, r / a + 0.5f), (int)Math.Min(255, g / a + 0.5f), (int)Math.Min(255, b / a + 0.5f));
            });
        }

        /// <summary>An image with its colors weighted by their opacity, made smaller if there are more pixels than needed.</summary>
        private (float[] pixels, int width, int height) Sized(Bitmap image, int width, int height)
        {
            width = Math.Clamp(width, 1, image.Width);
            height = Math.Clamp(height, 1, image.Height);
            if (_images.TryGetValue((image, width, height), out var known)) return known;
            var source = image.Rgb();
            var result = new float[width * height * 4];
            var sums = new double[width * 4];
            // Every pixel is the mean of those it stands for.
            var spans = Enumerable.Range(0, width).Select(x => (from: x * (double)image.Width / width, to: (x + 1) * (double)image.Width / width)).ToArray();
            double area = (double)image.Width / width * image.Height / height;
            for (int y = 0; y < height; y++)
            {
                double top = y * (double)image.Height / height, bottom = (y + 1) * (double)image.Height / height;
                Array.Clear(sums);
                for (int sy = (int)top; sy < bottom && sy < image.Height; sy++)
                {
                    double high = Math.Min(bottom, sy + 1) - Math.Max(top, sy);
                    if (high <= 1e-9) continue;
                    for (int x = 0; x < width; x++)
                    {
                        var (from, to) = spans[x];
                        for (int sx = (int)from; sx < to && sx < image.Width; sx++)
                        {
                            int at = sy * image.Width + sx;
                            double weight = (Math.Min(to, sx + 1) - Math.Max(from, sx)) * high * ((image.Alpha?[at] ?? 255) / 255.0);
                            sums[x * 4] += source[at * 3] * weight; sums[x * 4 + 1] += source[at * 3 + 1] * weight; sums[x * 4 + 2] += source[at * 3 + 2] * weight; sums[x * 4 + 3] += weight;
                        }
                    }
                }
                for (int i = 0; i < sums.Length; i++) result[y * width * 4 + i] = (float)(sums[i] / area);
            }
            return _images[(image, width, height)] = (result, width, height);
        }

        #endregion
    }
}
