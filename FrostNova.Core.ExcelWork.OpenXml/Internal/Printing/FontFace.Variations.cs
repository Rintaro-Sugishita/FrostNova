using System.Buffers.Binary;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>
    /// Variable fonts hold all weights in one file: outlines for one of them, often the thinnest, and how every point moves
    /// for the others. PDF knows only fixed fonts, so the outlines for the weight wanted are worked out here.
    /// </summary>
    internal sealed partial class FontFace
    {
        // The place of this face on every axis, -1 to 1, where 0 is the outline in the file. Null for a fixed font.
        private double[]? _place;

        private bool IsVariable => _place != null;

        /// <summary>Whether the file has several weights, and which place on its axes a weight has.</summary>
        private double[]? PlaceOf(Func<string, byte[]> table, int weight)
        {
            if (!_tables.ContainsKey("fvar") || !_tables.ContainsKey("gvar") || !_tables.ContainsKey("glyf")) return null;
            var fvar = table("fvar");
            int start = U16(fvar, 4), count = U16(fvar, 8), size = U16(fvar, 10);
            var place = new double[count];
            bool hasWeight = false;
            for (int i = 0; i < count; i++)
            {
                int at = start + i * size;
                if (Encoding.ASCII.GetString(fvar, at, 4) != "wght") continue;
                double min = I32(fvar, at + 4) / 65536.0, normal = I32(fvar, at + 8) / 65536.0, max = I32(fvar, at + 12) / 65536.0, value = Math.Clamp(weight, min, max);
                place[i] = value < normal ? (value - normal) / (normal - min) : value > normal ? (value - normal) / (max - normal) : 0;
                hasWeight = min < max;
            }
            if (!hasWeight) return null;
            if (_tables.ContainsKey("avar"))
            {
                // The way along an axis need not be even.
                var avar = table("avar");
                int at = 8;
                for (int i = 0; i < count && i < U16(avar, 6); i++)
                {
                    int pairs = U16(avar, at);
                    for (int k = 1; k < pairs; k++)
                    {
                        double a = F2(avar, at + 4 * k - 2), b = F2(avar, at + 4 * k + 2), x = place[i];
                        if (x < a || x > b || a >= b) continue;
                        double from = F2(avar, at + 4 * k), to = F2(avar, at + 4 * k + 4);
                        place[i] = from + (to - from) * (x - a) / (b - a);
                        break;
                    }
                    at += 2 + pairs * 4;
                }
            }
            return place;
        }

        private static double F2(ReadOnlySpan<byte> d, int at) => I16(d, at) / 16384.0;

        /// <summary>How much of a change applies here: all at its peak, less towards the ends of its region.</summary>
        private static double Share(double place, double peak, double start, double end)
        {
            if (peak == 0 || place == peak) return 1;
            if (place <= start || place >= end) return 0;
            return place < peak ? (place - start) / (peak - start) : (end - place) / (end - peak);
        }

        #region widths

        private double AdvanceChange(ushort glyph)
        {
            var hvar = Table("HVAR");
            if (hvar.IsEmpty) return Changes(glyph, 0) is { } moves && moves.Length >= 4 ? moves[^3].x - moves[^4].x : 0;
            int store = I32(hvar, 4), map = I32(hvar, 8), outer = 0, inner = glyph;
            if (map != 0)
            {
                bool isLong = hvar[map] == 1;
                int format = hvar[map + 1], count = isLong ? I32(hvar, map + 2) : U16(hvar, map + 2), bytes = ((format >> 4) & 3) + 1, bits = (format & 0xF) + 1, value = 0;
                if (count == 0) return 0;
                int at = map + (isLong ? 6 : 4) + Math.Min(glyph, count - 1) * bytes;
                for (int i = 0; i < bytes; i++) value = value << 8 | hvar[at + i];
                (outer, inner) = (value >> bits, value & ((1 << bits) - 1));
            }
            var data = hvar[store..];
            if (outer >= U16(data, 6)) return 0;
            var regions = data[I32(data, 2)..];
            var part = data[I32(data, 8 + outer * 4)..];
            int items = U16(part, 0), words = U16(part, 2), used = U16(part, 4), axes = U16(regions, 0);
            if (inner >= items) return 0;
            bool isWide = (words & 0x8000) != 0;
            words &= 0x7FFF;
            int large = isWide ? 4 : 2, small = isWide ? 2 : 1, row = 6 + used * 2 + inner * (words * large + (used - words) * small);
            double change = 0;
            for (int i = 0; i < used; i++)
            {
                double share = 1;
                int region = 4 + U16(part, 6 + i * 2) * axes * 6;
                for (int a = 0; a < axes; a++) share *= Share(_place![a], F2(regions, region + a * 6 + 2), F2(regions, region + a * 6), F2(regions, region + a * 6 + 4));
                int at = row + Math.Min(i, words) * large + Math.Max(0, i - words) * small, size = i < words ? large : small;
                change += share * (size == 4 ? I32(part, at) : size == 2 ? I16(part, at) : (sbyte)part[at]);
            }
            return change;
        }

        #endregion

        #region outlines

        private (int from, int length) Place(int glyph)
        {
            var loca = Table("loca");
            bool isLong = U16(Table("head"), 50) != 0;
            int from = isLong ? I32(loca, glyph * 4) : U16(loca, glyph * 2) * 2, to = isLong ? I32(loca, glyph * 4 + 4) : U16(loca, glyph * 2 + 2) * 2;
            return (from, to - from);
        }

        private sealed record Shape(List<(double x, double y)> Points, List<byte> Flags, List<int> Ends);

        private static Shape ReadShape(ReadOnlySpan<byte> d)
        {
            int contours = I16(d, 0), at = 10;
            var ends = new List<int>();
            for (int i = 0; i < contours; i++, at += 2) ends.Add(U16(d, at));
            at += 2 + U16(d, at);
            int count = contours == 0 ? 0 : ends[^1] + 1;
            var flags = new List<byte>(count);
            while (flags.Count < count)
            {
                byte flag = d[at++];
                int times = (flag & 8) != 0 ? d[at++] + 1 : 1;
                for (int k = 0; k < times; k++) flags.Add(flag);
            }
            var xs = new int[count];
            var ys = new int[count];
            Read(d, xs, 2, 16);
            Read(d, ys, 4, 32);
            void Read(ReadOnlySpan<byte> d, int[] result, int isShort, int isSame)
            {
                int value = 0;
                for (int i = 0; i < count; i++)
                {
                    if ((flags[i] & isShort) != 0) value += (flags[i] & isSame) != 0 ? d[at++] : -d[at++];
                    else if ((flags[i] & isSame) == 0) { value += I16(d, at); at += 2; }
                    result[i] = value;
                }
            }
            return new Shape(xs.Zip(ys, (px, py) => ((double)px, (double)py)).ToList(), flags, ends);
        }

        /// <summary>The changes of all points of a glyph, and of the four points after them that stand for its width and height.</summary>
        private (double x, double y)[]? Changes(int glyph, int points, Shape? shape = null)
        {
            var gvar = Table("gvar");
            int axes = U16(gvar, 4), count = U16(gvar, 12);
            if (points == 0 && shape == null)
            {
                var (from, length) = Place(glyph);
                if (length > 0)
                {
                    var outline = Table("glyf").Slice(from, length);
                    if (I16(outline, 0) >= 0) { shape = ReadShape(outline); points = shape.Points.Count; }
                    else points = Components(outline.ToArray()).Count;
                }
            }
            var result = new (double x, double y)[points + 4];
            if (glyph >= count) return result;
            bool isLong = (U16(gvar, 14) & 1) != 0;
            int begin = isLong ? I32(gvar, 20 + glyph * 4) : U16(gvar, 20 + glyph * 2) * 2, end = isLong ? I32(gvar, 24 + glyph * 4) : U16(gvar, 22 + glyph * 2) * 2;
            if (end <= begin) return result;
            var d = gvar[(I32(gvar, 16) + begin)..(I32(gvar, 16) + end)];
            int tuples = U16(d, 0), data = U16(d, 2), header = 4;
            int[]? common = null;
            if ((tuples & 0x8000) != 0) common = Numbers(d, ref data);
            for (int t = 0; t < (tuples & 0xFFF); t++)
            {
                int size = U16(d, header), index = U16(d, header + 2);
                header += 4;
                ReadOnlySpan<byte> peak = (index & 0x8000) != 0 ? d[header..] : gvar[(I32(gvar, 8) + (index & 0xFFF) * axes * 2)..];
                if ((index & 0x8000) != 0) header += axes * 2;
                double share = 1;
                for (int a = 0; a < axes; a++)
                {
                    double p = F2(peak, a * 2), from = Math.Min(p, 0), to = Math.Max(p, 0);
                    if ((index & 0x4000) != 0) (from, to) = (F2(d, header + a * 2), F2(d, header + axes * 2 + a * 2));
                    share *= Share(_place![a], p, from, to);
                }
                if ((index & 0x4000) != 0) header += axes * 4;
                int at = data;
                data += size;
                if (share == 0) continue;
                var chosen = (index & 0x2000) != 0 ? Numbers(d, ref at) : common;
                int amount = chosen?.Length ?? result.Length;
                var dx = Deltas(d, ref at, amount);
                var dy = Deltas(d, ref at, amount);
                if (chosen == null)
                {
                    for (int i = 0; i < amount; i++) result[i] = (result[i].x + dx[i] * share, result[i].y + dy[i] * share);
                    continue;
                }
                var moves = new (double x, double y)?[result.Length];
                for (int i = 0; i < amount; i++) if (chosen[i] < moves.Length) moves[chosen[i]] = (dx[i], dy[i]);
                if (shape != null) Spread(shape, moves);
                for (int i = 0; i < moves.Length; i++) if (moves[i] is { } m) result[i] = (result[i].x + m.x * share, result[i].y + m.y * share);
            }
            return result;
        }

        /// <summary>The numbers of the points a change is given for; null for all.</summary>
        private static int[]? Numbers(ReadOnlySpan<byte> d, ref int at)
        {
            int count = d[at++];
            if ((count & 0x80) != 0) count = (count & 0x7F) << 8 | d[at++];
            if (count == 0) return null;
            var result = new int[count];
            int last = 0;
            for (int i = 0; i < count;)
            {
                int control = d[at++];
                for (int k = (control & 0x7F) + 1; k > 0 && i < count; k--)
                {
                    if ((control & 0x80) != 0) { last += U16(d, at); at += 2; } else last += d[at++];
                    result[i++] = last;
                }
            }
            return result;
        }

        private static int[] Deltas(ReadOnlySpan<byte> d, ref int at, int count)
        {
            var result = new int[count];
            for (int i = 0; i < count;)
            {
                int control = d[at++];
                for (int k = (control & 0x3F) + 1; k > 0 && i < count; k--)
                {
                    if ((control & 0x80) != 0) i++;
                    else if ((control & 0x40) != 0) { result[i++] = I16(d, at); at += 2; }
                    else result[i++] = (sbyte)d[at++];
                }
            }
            return result;
        }

        /// <summary>Points without a change of their own follow their neighbors on the contour.</summary>
        private static void Spread(Shape shape, (double x, double y)?[] moves)
        {
            int first = 0;
            foreach (int last in shape.Ends)
            {
                var given = Enumerable.Range(first, last - first + 1).Where(i => moves[i] != null).ToList();
                if (given.Count > 0)
                {
                    for (int k = 0; k < given.Count; k++)
                    {
                        int a = given[k], b = given[(k + 1) % given.Count];
                        for (int i = a == last ? first : a + 1; i != b && moves[i] == null; i = i == last ? first : i + 1)
                        {
                            var (p, pa, pb, ma, mb) = (shape.Points[i], shape.Points[a], shape.Points[b], moves[a]!.Value, moves[b]!.Value);
                            moves[i] = (Between(p.x, pa.x, pb.x, ma.x, mb.x), Between(p.y, pa.y, pb.y, ma.y, mb.y));
                        }
                    }
                }
                first = last + 1;
            }
        }

        private static double Between(double p, double a, double b, double moveA, double moveB)
        {
            if (a == b) return moveA == moveB ? moveA : 0;
            if (a > b) (a, b, moveA, moveB) = (b, a, moveB, moveA);
            return p <= a ? moveA : p >= b ? moveB : moveA + (moveB - moveA) * (p - a) / (b - a);
        }

        /// <summary>The parts of a glyph that is put together from others: where their numbers start, and their flags.</summary>
        private static List<(int at, int flags)> Components(byte[] d)
        {
            var result = new List<(int, int)>();
            for (int at = 10; ;)
            {
                int flags = U16(d, at);
                result.Add((at, flags));
                at += 4 + ((flags & 1) != 0 ? 4 : 2) + ((flags & 8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0);
                if ((flags & 0x20) == 0) return result;
            }
        }

        /// <summary>The outline of a glyph at the place of this face, and where it starts.</summary>
        private (byte[] outline, int left) Moved(int glyph)
        {
            var (from, length) = Place(glyph);
            if (length <= 0) return ([], 0);
            var d = Table("glyf").Slice(from, length);
            using var stream = new MemoryStream();
            void Write(int value) { stream.WriteByte((byte)(value >> 8)); stream.WriteByte((byte)value); }
            if (I16(d, 0) < 0)
            {
                var data = d.ToArray();
                var parts = Components(data);
                var changes = Changes(glyph, parts.Count)!;
                stream.Write(data, 0, 10);
                for (int i = 0; i < parts.Count; i++)
                {
                    var (at, flags) = parts[i];
                    bool isWide = (flags & 1) != 0, isOffset = (flags & 2) != 0;
                    int a = isWide ? I16(data, at + 4) : isOffset ? (sbyte)data[at + 4] : data[at + 4], b = isWide ? I16(data, at + 6) : isOffset ? (sbyte)data[at + 5] : data[at + 5];
                    if (isOffset) (a, b) = (a + (int)Math.Round(changes[i].x), b + (int)Math.Round(changes[i].y));
                    // Instructions no longer fit the outline.
                    Write(flags & ~0x100 | 1);
                    Write(U16(data, at + 2));
                    Write(a);
                    Write(b);
                    int rest = at + (isWide ? 8 : 6), more = (flags & 8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0;
                    stream.Write(data, rest, more);
                }
                return (stream.ToArray(), I16(d, 2) + (int)Math.Round(parts.Count > 0 ? changes[0].x : 0));
            }
            var shape = ReadShape(d);
            if (shape.Points.Count == 0) return ([], 0);
            var moves = Changes(glyph, shape.Points.Count, shape)!;
            var points = shape.Points.Select((p, i) => (x: (int)Math.Round(p.x + moves[i].x), y: (int)Math.Round(p.y + moves[i].y))).ToList();
            Write(shape.Ends.Count);
            foreach (int v in new[] { points.Min(p => p.x), points.Min(p => p.y), points.Max(p => p.x), points.Max(p => p.y) }) Write(v);
            foreach (int e in shape.Ends) Write(e);
            Write(0);
            foreach (byte f in shape.Flags) stream.WriteByte((byte)(f & 0x41));
            for (int i = 0; i < points.Count; i++) Write(points[i].x - (i > 0 ? points[i - 1].x : 0));
            for (int i = 0; i < points.Count; i++) Write(points[i].y - (i > 0 ? points[i - 1].y : 0));
            return (stream.ToArray(), points.Min(p => p.x));
        }

        #endregion
    }
}
