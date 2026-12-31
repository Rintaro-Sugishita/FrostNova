namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>The shapes of the glyphs, for images. PDF files and printers take the font as it is.</summary>
    internal sealed partial class FontFace
    {
        /// <summary>The outline of a glyph at size 1, from its place on the baseline, with y pointing down.</summary>
        public Outline OutlineOf(ushort glyph)
        {
            var result = new Outline();
            try
            {
                if (IsCff) new CharString(this, result).Run(glyph);
                else if (_tables.ContainsKey("glyf")) AddTrueType(result, glyph, 1, 0, 0, 1, 0, 0, 0);
            }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or InvalidOperationException) { } // a damaged glyph shows what was read
            double unit = 1.0 / UnitsPerEm;
            for (int i = 0; i < result.Steps.Count; i++)
            {
                var s = result.Steps[i];
                result.Steps[i] = new(s.Kind, s.X * unit, -s.Y * unit, s.X1 * unit, -s.Y1 * unit, s.X2 * unit, -s.Y2 * unit);
            }
            return result;
        }

        #region TrueType

        private void AddTrueType(Outline result, int glyph, double a, double b, double c, double d, double e, double f, int depth)
        {
            if (depth > 8 || glyph >= GlyphCount) return;
            ReadOnlySpan<byte> data;
            if (IsVariable) data = Moved(glyph).outline;
            else
            {
                var (from, length) = Place(glyph);
                data = length > 0 ? Table("glyf").Slice(from, length) : default;
            }
            if (data.Length < 10) return;
            if (I16(data, 0) < 0)
            {
                foreach (var (at, flags) in Components(data.ToArray()))
                {
                    bool isWide = (flags & 1) != 0;
                    double dx = 0, dy = 0, p = 1, q = 0, r = 0, s = 1;
                    // Parts that are joined at points instead of being moved are practically unknown.
                    if ((flags & 2) != 0) (dx, dy) = isWide ? (I16(data, at + 4), I16(data, at + 6)) : ((sbyte)data[at + 4], (sbyte)data[at + 5]);
                    int rest = at + (isWide ? 8 : 6);
                    if ((flags & 8) != 0) p = s = F2(data, rest);
                    else if ((flags & 0x40) != 0) (p, s) = (F2(data, rest), F2(data, rest + 2));
                    else if ((flags & 0x80) != 0) (p, q, r, s) = (F2(data, rest), F2(data, rest + 2), F2(data, rest + 4), F2(data, rest + 6));
                    AddTrueType(result, U16(data, at + 2), a * p + c * q, b * p + d * q, a * r + c * s, b * r + d * s, a * dx + c * dy + e, b * dx + d * dy + f, depth + 1);
                }
                return;
            }
            var shape = ReadShape(data);
            int first = 0;
            foreach (int last in shape.Ends)
            {
                int count = last - first + 1, start = first;
                first = last + 1;
                if (count < 2) continue;
                (double x, double y) At(int i)
                {
                    var (x, y) = shape.Points[start + i % count];
                    return (a * x + c * y + e, b * x + d * y + f);
                }
                bool IsOn(int i) => (shape.Flags[start + i % count] & 1) != 0;
                static (double x, double y) Middle((double x, double y) p, (double x, double y) q) => ((p.x + q.x) / 2, (p.y + q.y) / 2);
                int begin = Enumerable.Range(0, count).FirstOrDefault(IsOn, -1);
                // Between two control points lies a point of the curve that the file leaves out.
                var current = begin >= 0 ? At(begin) : Middle(At(count - 1), At(0));
                if (begin < 0) begin = count - 1;
                result.Move(current.x, current.y);
                for (int i = 1; i <= count; i++)
                {
                    var point = At(begin + i);
                    if (IsOn(begin + i)) { result.Line(point.x, point.y); current = point; continue; }
                    var next = IsOn(begin + i + 1) ? At(begin + i + 1) : Middle(point, At(begin + i + 1));
                    result.Curve(current.x + (point.x - current.x) * 2 / 3, current.y + (point.y - current.y) * 2 / 3, next.x + (point.x - next.x) * 2 / 3, next.y + (point.y - next.y) * 2 / 3, next.x, next.y);
                    current = next;
                    if (IsOn(begin + i + 1)) i++;
                }
                result.Close();
            }
        }

        #endregion

        #region PostScript

        private sealed class CffTables
        {
            public required byte[] Data;
            public required (int from, int to)[] Glyphs, Common;
            // The routines of each part of the font, and which part a glyph belongs to.
            public required (int from, int to)[][] Own;
            public Func<int, int> PartOf = _ => 0;
        }

        private CffTables? _cff;

        private static (int from, int to)[] Items(byte[] d, int at)
        {
            IndexEnd(d, at, out int count, out int size);
            int data = at + 2 + (count + 1) * size;
            return Enumerable.Range(0, count).Select(i => (data + Offset(d, at, size, i), data + Offset(d, at, size, i + 1))).ToArray();
        }

        private CffTables ReadCff()
        {
            var d = Table("CFF ").ToArray();
            int at = IndexEnd(d, IndexEnd(d, d[2], out _, out _), out _, out _);
            at = IndexEnd(d, at, out _, out _); // names, settings and texts come before the common routines
            var top = TopDict(d);
            (int, int)[] Routines(Dictionary<int, double[]> settings)
            {
                if (!settings.TryGetValue(18, out var place) || place.Length < 2) return [];
                int from = (int)place[1];
                return ReadDict(d.AsSpan(from, (int)place[0])).TryGetValue(19, out var offset) && offset.Length > 0 ? Items(d, from + (int)offset[0]) : [];
            }
            var result = new CffTables { Data = d, Glyphs = Items(d, (int)top[17][0]), Common = Items(d, at), Own = [Routines(top)] };
            if (!top.TryGetValue(1236, out var parts) || !top.TryGetValue(1237, out var choice)) return result;
            result.Own = Items(d, (int)parts[0]).Select(p => Routines(ReadDict(d.AsSpan(p.from, p.to - p.from)))).ToArray();
            int select = (int)choice[0];
            var part = new byte[result.Glyphs.Length];
            if (d[select] == 0) d.AsSpan(select + 1, part.Length).CopyTo(part);
            else
            {
                for (int i = 0; i < U16(d, select + 1); i++)
                {
                    int range = select + 3 + i * 3;
                    for (int g = U16(d, range); g < U16(d, range + 3) && g < part.Length; g++) part[g] = d[range + 2];
                }
            }
            result.PartOf = g => part[g];
            return result;
        }

        /// <summary>Follows the little program a PostScript outline is.</summary>
        private sealed class CharString(FontFace face, Outline result)
        {
            private readonly CffTables _cff = face._cff ??= face.ReadCff();
            private readonly List<double> _stack = new();
            private double _x, _y;
            private int _hints;
            private bool _hasWidth, _isOpen;

            public void Run(int glyph)
            {
                if (glyph >= _cff.Glyphs.Length) return;
                Run(_cff.Glyphs[glyph], _cff.Own.ElementAtOrDefault(_cff.PartOf(glyph)) ?? [], 0);
                if (_isOpen) result.Close();
            }

            private void Line(double dx, double dy) => result.Line(_x += dx, _y += dy);

            private void Curve(double dx1, double dy1, double dx2, double dy2, double dx3, double dy3)
            {
                double x1 = _x + dx1, y1 = _y + dy1, x2 = x1 + dx2, y2 = y1 + dy2;
                result.Curve(x1, y1, x2, y2, _x = x2 + dx3, _y = y2 + dy3);
            }

            private void Move(double dx, double dy)
            {
                if (_isOpen) result.Close();
                _isOpen = true;
                result.Move(_x += dx, _y += dy);
            }

            /// <summary>The first instruction may carry the width in front.</summary>
            private void DropWidth(bool isThere)
            {
                if (!_hasWidth && isThere) _stack.RemoveAt(0);
                _hasWidth = true;
            }

            private bool Run((int from, int to) code, (int from, int to)[] own, int depth)
            {
                if (depth > 10) return true;
                var d = _cff.Data;
                var s = _stack;
                for (int i = code.from; i < code.to;)
                {
                    int b = d[i++];
                    if (b >= 32 || b == 28)
                    {
                        if (b == 28) { s.Add(I16(d, i)); i += 2; }
                        else if (b <= 246) s.Add(b - 139);
                        else if (b <= 250) s.Add((b - 247) * 256 + d[i++] + 108);
                        else if (b <= 254) s.Add(-(b - 251) * 256 - d[i++] - 108);
                        else { s.Add(I32(d, i) / 65536.0); i += 4; }
                        continue;
                    }
                    int n = s.Count, k = 0;
                    switch (b)
                    {
                        case 1 or 3 or 18 or 23: // stems
                            DropWidth(n % 2 != 0);
                            _hints += s.Count / 2;
                            break;
                        case 19 or 20: // masks
                            DropWidth(n % 2 != 0);
                            _hints += s.Count / 2;
                            i += (_hints + 7) / 8;
                            break;
                        case 21: DropWidth(n > 2); Move(s[0], s[1]); break;
                        case 22: DropWidth(n > 1); Move(s[0], 0); break;
                        case 4: DropWidth(n > 1); Move(0, s[0]); break;
                        case 5: for (; k + 1 < n; k += 2) Line(s[k], s[k + 1]); break;
                        case 6 or 7: for (bool isAcross = b == 6; k < n; k++, isAcross = !isAcross) Line(isAcross ? s[k] : 0, isAcross ? 0 : s[k]); break;
                        case 8: for (; k + 5 < n; k += 6) Curve(s[k], s[k + 1], s[k + 2], s[k + 3], s[k + 4], s[k + 5]); break;
                        case 24: for (; k + 7 < n; k += 6) Curve(s[k], s[k + 1], s[k + 2], s[k + 3], s[k + 4], s[k + 5]); Line(s[k], s[k + 1]); break;
                        case 25: for (; k + 7 < n; k += 2) Line(s[k], s[k + 1]); Curve(s[k], s[k + 1], s[k + 2], s[k + 3], s[k + 4], s[k + 5]); break;
                        case 26:
                        {
                            double side = n % 4 != 0 ? s[k++] : 0;
                            for (; k + 3 < n; k += 4, side = 0) Curve(side, s[k], s[k + 1], s[k + 2], 0, s[k + 3]);
                            break;
                        }
                        case 27:
                        {
                            double side = n % 4 != 0 ? s[k++] : 0;
                            for (; k + 3 < n; k += 4, side = 0) Curve(s[k], side, s[k + 1], s[k + 2], s[k + 3], 0);
                            break;
                        }
                        case 30 or 31:
                            for (bool isAcross = b == 31; k + 3 < n; k += 4, isAcross = !isAcross)
                            {
                                double last = n - k == 5 ? s[k + 4] : 0;
                                if (isAcross) Curve(s[k], 0, s[k + 1], s[k + 2], last, s[k + 3]);
                                else Curve(0, s[k], s[k + 1], s[k + 2], s[k + 3], last);
                            }
                            break;
                        case 10 or 29:
                        {
                            var routines = b == 10 ? own : _cff.Common;
                            int number = (int)s[^1] + (routines.Length < 1240 ? 107 : routines.Length < 33900 ? 1131 : 32768);
                            s.RemoveAt(n - 1);
                            if (Run(routines[number], own, depth + 1)) return true;
                            continue;
                        }
                        case 11: return false;
                        case 14: DropWidth(n is 1 or 5); return true;
                        case 12:
                            switch (d[i++])
                            {
                                case 34: Curve(s[0], 0, s[1], s[2], s[3], 0); Curve(s[4], 0, s[5], -s[2], s[6], 0); break;
                                case 35: Curve(s[0], s[1], s[2], s[3], s[4], s[5]); Curve(s[6], s[7], s[8], s[9], s[10], s[11]); break;
                                case 36: Curve(s[0], s[1], s[2], s[3], s[4], 0); Curve(s[5], 0, s[6], s[7], s[8], -(s[1] + s[3] + s[7])); break;
                                case 37:
                                {
                                    double dx = s[0] + s[2] + s[4] + s[6] + s[8], dy = s[1] + s[3] + s[5] + s[7] + s[9];
                                    bool isAcross = Math.Abs(dx) > Math.Abs(dy);
                                    Curve(s[0], s[1], s[2], s[3], s[4], s[5]);
                                    Curve(s[6], s[7], s[8], s[9], isAcross ? s[10] : -dx, isAcross ? -dy : s[10]);
                                    break;
                                }
                            }
                            break;
                    }
                    s.Clear();
                }
                return false;
            }
        }

        #endregion
    }
}
