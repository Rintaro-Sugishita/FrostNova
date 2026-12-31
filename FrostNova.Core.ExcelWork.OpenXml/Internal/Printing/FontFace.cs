using System.Buffers.Binary;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>
    /// One face of a TrueType or OpenType file: which glyph a character has, how wide it is, and the part of the file a
    /// document needs to show some glyphs.
    /// </summary>
    internal sealed partial class FontFace
    {
        private readonly Dictionary<string, (int offset, int length)> _tables = new();
        private readonly Lazy<byte[]> _data;
        private readonly int _start;
        private Dictionary<int, ushort>? _map;
        private int _metrics;

        public string Path { get; }
        public int Index { get; }
        public string Family { get; private set; } = "";
        /// <summary>All family names, in every language of the file.</summary>
        public HashSet<string> Families { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string PostScriptName { get; private set; } = "Font";
        public bool IsBold { get; private set; }
        public bool IsItalic { get; private set; }
        public int Weight { get; private set; } = 400;
        public int UnitsPerEm { get; private set; } = 1000;
        public int GlyphCount { get; private set; }
        /// <summary>The height above and the depth below the baseline Windows reserves, relative to the size.</summary>
        public double WinAscent { get; private set; }
        public double WinDescent { get; private set; }
        public double LineGap { get; private set; }
        public double HheaAscent { get; private set; }
        public double HheaDescent { get; private set; }
        public double HheaLineGap { get; private set; }
        public int[] Box { get; private set; } = [0, 0, 1000, 1000];
        public double ItalicAngle { get; private set; }
        public int CapHeight { get; private set; }
        /// <summary>Whether the outlines are in the PostScript format.</summary>
        public bool IsCff => _tables.ContainsKey("CFF ");
        /// <summary>Whether the license bits of the font forbid to put it into documents.</summary>
        public bool IsRestricted { get; private set; }

        private byte[] Data => _data.Value;

        private FontFace(string path, int index, int start, Lazy<byte[]> data)
        {
            Path = path;
            Index = index;
            _start = start;
            _data = data;
        }

        /// <summary>The faces of a file; several for a collection. Files that cannot be read are skipped.</summary>
        public static IEnumerable<FontFace> Load(string path)
        {
            var result = new List<FontFace>();
            try
            {
                // Only the tables with names are read at first: a system has hundreds of fonts, and some are very large.
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var data = new Lazy<byte[]>(() => File.ReadAllBytes(path));
                byte[] Read(long offset, int length)
                {
                    var buffer = new byte[length];
                    file.Position = offset;
                    file.ReadExactly(buffer);
                    return buffer;
                }
                var head = Read(0, 12);
                int[] starts = [0];
                if (Encoding.ASCII.GetString(head, 0, 4) == "ttcf")
                {
                    int count = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(8));
                    var offsets = Read(12, count * 4);
                    starts = Enumerable.Range(0, count).Select(i => BinaryPrimitives.ReadInt32BigEndian(offsets.AsSpan(i * 4))).ToArray();
                }
                for (int i = 0; i < starts.Length; i++)
                {
                    var face = new FontFace(path, i, starts[i], data);
                    if (!face.ReadHead(Read)) continue;
                    result.Add(face);
                    byte[] Table(string name) => Read(face._tables[name].offset, face._tables[name].length);
                    face._place = face.PlaceOf(Table, 400);
                    if (face._place == null) continue;
                    // The other weight a workbook can ask for comes from the same file.
                    var bold = new FontFace(path, i, starts[i], data);
                    bold.ReadHead(Read);
                    bold._place = bold.PlaceOf(Table, 700);
                    (face.Weight, face.IsBold, bold.Weight, bold.IsBold) = (400, false, 700, true);
                    bold.PostScriptName += "-Bold";
                    result.Add(bold);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException or OverflowException)
            {
            }
            return result;
        }

        private static int U16(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadUInt16BigEndian(d[at..]);
        private static int I16(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadInt16BigEndian(d[at..]);
        private static int I32(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadInt32BigEndian(d[at..]);

        private bool ReadHead(Func<long, int, byte[]> read)
        {
            var header = read(_start, 12);
            if (I32(header, 0) is not (0x00010000 or 0x4F54544F or 0x74727565)) return false;
            int count = U16(header, 4);
            var directory = read(_start + 12, count * 16);
            for (int i = 0; i < count; i++) _tables[Encoding.ASCII.GetString(directory, i * 16, 4)] = (I32(directory, i * 16 + 8), I32(directory, i * 16 + 12));
            if (!_tables.ContainsKey("name") || !_tables.ContainsKey("head") || !_tables.ContainsKey("hhea") || !_tables.ContainsKey("maxp") || !_tables.ContainsKey("cmap")) return false;
            byte[] Table(string name) => read(_tables[name].offset, _tables[name].length);

            var names = Table("name");
            int storage = U16(names, 4);
            string preferred = "";
            for (int i = 0; i < U16(names, 2); i++)
            {
                var record = names.AsSpan(6 + i * 12, 12);
                int platform = U16(record, 0), language = U16(record, 4), id = U16(record, 6), length = U16(record, 8), offset = storage + U16(record, 10);
                if (platform is not (0 or 3) || offset + length > names.Length) continue;
                var text = Encoding.BigEndianUnicode.GetString(names, offset, length);
                if (id is 1 or 16)
                {
                    Families.Add(text);
                    if (id == 1 && (language == 0x409 || Family.Length == 0)) Family = text;
                    if (id == 16 && language == 0x409) preferred = text;
                }
                if (id == 6) PostScriptName = new string(text.Where(c => c is > ' ' and < '\x7F' && !"[](){}<>/%#".Contains(c)).ToArray());
                // "Yu Gothic Light" and the like are families of their own for Windows, found by their full name elsewhere.
                if (id == 4) Families.Add(text);
            }
            if (Family.Length == 0) Family = preferred;

            var head = Table("head");
            UnitsPerEm = Math.Max(1, U16(head, 18));
            Box = [I16(head, 36), I16(head, 38), I16(head, 40), I16(head, 42)];
            int style = U16(head, 44);
            IsBold = (style & 1) != 0;
            IsItalic = (style & 2) != 0;
            GlyphCount = U16(Table("maxp"), 4);
            var hhea = Table("hhea");
            HheaAscent = I16(hhea, 4) / (double)UnitsPerEm;
            HheaDescent = -I16(hhea, 6) / (double)UnitsPerEm;
            HheaLineGap = I16(hhea, 8) / (double)UnitsPerEm;
            _metrics = U16(hhea, 34);
            (WinAscent, WinDescent) = (HheaAscent, HheaDescent);
            if (_tables.ContainsKey("OS/2") && Table("OS/2") is { Length: >= 78 } os)
            {
                Weight = U16(os, 4);
                int selection = U16(os, 62);
                IsBold |= (selection & 0x20) != 0;
                IsItalic |= (selection & 1) != 0;
                WinAscent = U16(os, 74) / (double)UnitsPerEm;
                WinDescent = U16(os, 76) / (double)UnitsPerEm;
                IsRestricted = (U16(os, 8) & 0xF) == 2;
                CapHeight = os.Length >= 90 && U16(os, 0) >= 2 ? I16(os, 88) : 0;
            }
            LineGap = Math.Max(0, HheaLineGap - (WinAscent + WinDescent - HheaAscent - HheaDescent));
            if (CapHeight == 0) CapHeight = (int)(HheaAscent * UnitsPerEm * 0.8);
            if (_tables.ContainsKey("post")) ItalicAngle = I32(Table("post"), 4) / 65536.0;
            return true;
        }

        private ReadOnlySpan<byte> Table(string name) => _tables.TryGetValue(name, out var t) ? Data.AsSpan(t.offset, Math.Min(t.length, Data.Length - t.offset)) : default;

        /// <summary>The glyph of a character, or 0 when the font has none.</summary>
        public ushort Glyph(int character) => (_map ??= ReadMap()).GetValueOrDefault(character);

        private Dictionary<int, ushort> ReadMap()
        {
            var map = new Dictionary<int, ushort>();
            var table = Table("cmap");
            int best = -1, rank = 0;
            for (int i = 0; i < U16(table, 2); i++)
            {
                int platform = U16(table, 4 + i * 8), encoding = U16(table, 6 + i * 8), offset = I32(table, 8 + i * 8), format = U16(table, offset);
                int value = (platform, encoding, format) switch { (3, 10, 12) => 5, (0, _, 12) => 4, (3, 1, 4) => 3, (0, _, 4) => 2, (3, 0, 4) => 1, _ => 0 };
                if (value > rank) (best, rank) = (offset, value);
            }
            if (best < 0) return map;
            var t = table[best..];
            if (U16(t, 0) == 12)
            {
                for (int i = 0; i < I32(t, 12); i++)
                {
                    int first = I32(t, 16 + i * 12), last = I32(t, 20 + i * 12), glyph = I32(t, 24 + i * 12);
                    for (int c = first; c <= last && c - first < 0x110000; c++) map[c] = (ushort)(glyph + c - first);
                }
                return map;
            }
            int segments = U16(t, 6) / 2;
            for (int i = 0; i < segments; i++)
            {
                int last = U16(t, 14 + i * 2), first = U16(t, 16 + (segments + i) * 2), delta = U16(t, 16 + (segments * 2 + i) * 2), at = 16 + (segments * 3 + i) * 2, range = U16(t, at);
                for (int c = first; c <= last && c != 0xFFFF; c++)
                {
                    int glyph = c;
                    if (range != 0)
                    {
                        int place = at + range + (c - first) * 2;
                        if (place + 2 > t.Length) continue;
                        glyph = U16(t, place);
                        if (glyph == 0) continue;
                    }
                    glyph = (glyph + delta) & 0xFFFF;
                    if (glyph == 0) continue;
                    map[c] = (ushort)glyph;
                    // Symbol fonts keep their characters in a private area.
                    if (rank == 1 && c >= 0xF000) map.TryAdd(c - 0xF000, (ushort)glyph);
                }
            }
            return map;
        }

        private readonly Dictionary<ushort, double> _advances = new();

        /// <summary>The width of a glyph relative to the size.</summary>
        public double Advance(ushort glyph)
        {
            var table = Table("hmtx");
            int at = Math.Min((int)glyph, _metrics - 1) * 4;
            if (at < 0 || at + 2 > table.Length) return 1;
            if (!IsVariable) return U16(table, at) / (double)UnitsPerEm;
            lock (_advances) return _advances.TryGetValue(glyph, out double known) ? known : _advances[glyph] = (U16(table, at) + Math.Round(AdvanceChange(glyph))) / UnitsPerEm;
        }

        /// <summary>The width of a glyph in pixels when letters are so many pixels high, as Windows spaces text in cells.</summary>
        public int PixelAdvance(ushort glyph, int height)
        {
            // Many fonts list the widths their hints lead to at common sizes.
            var table = Table("hdmx");
            if (table.Length > 8 && !IsVariable)
            {
                int count = U16(table, 2), size = I32(table, 4);
                for (int i = 0, at = 8; i < count && size > 2 && at + size <= table.Length; i++, at += size)
                    if (table[at] == height && glyph + 2 < size) return table[at + 2 + glyph];
            }
            if (BitmapWidths(height).TryGetValue(glyph, out int drawn)) return drawn;
            // Wide characters of these fonts always take twice a narrow one.
            double width = Advance(glyph) * height;
            bool isDouble = (Family is "MS Gothic" or "MS Mincho") && Advance(glyph) > 0.75;
            return isDouble ? 2 * (int)Math.Round(width / 2, MidpointRounding.AwayFromZero) : (int)Math.Round(width, MidpointRounding.AwayFromZero);
        }

        private readonly Dictionary<int, Dictionary<ushort, int>> _bitmapWidths = new();

        /// <summary>The widths of letters a font has hand-drawn pictures of for small sizes, as Calibri does; Windows uses those.</summary>
        private Dictionary<ushort, int> BitmapWidths(int height)
        {
            lock (_bitmapWidths)
            {
                if (_bitmapWidths.TryGetValue(height, out var known)) return known;
                var result = _bitmapWidths[height] = new();
                ReadOnlySpan<byte> index = Table("EBLC"), data = Table("EBDT");
                // The MS fonts have them too, but spaced as their outlines.
                if (index.Length < 8 || data.IsEmpty || Family.StartsWith("MS ")) return result;
                try
                {
                    for (int i = 0, strike = 8; i < I32(index, 4); i++, strike += 48)
                    {
                        if (index[strike + 45] != height) continue;
                        int array = I32(index, strike), count = I32(index, strike + 8);
                        for (int part = array; part < array + 8 * count; part += 8)
                        {
                            int first = U16(index, part), last = U16(index, part + 2), at = array + I32(index, part + 4), kind = U16(index, at), start = I32(index, at + 4);
                            // Every picture starts with its measures: height, width, the place on the line and the advance.
                            if (kind is 1 or 3)
                            {
                                int Offset(ReadOnlySpan<byte> table, int n) => kind == 1 ? I32(table, at + 8 + 4 * n) : U16(table, at + 8 + 2 * n);
                                for (int g = first; g <= last; g++) if (Offset(index, g - first + 1) > Offset(index, g - first)) result[(ushort)g] = data[start + Offset(index, g - first) + 4];
                            }
                            else if (kind == 4)
                            {
                                for (int n = 0, pair = at + 12; n < I32(index, at + 8); n++, pair += 4) result[(ushort)U16(index, pair)] = data[start + U16(index, pair + 2) + 4];
                            }
                        }
                    }
                }
                catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException) { result.Clear(); }
                return result;
            }
        }

        /// <summary>
        /// The number PDF text uses for a glyph. It is the glyph's position, except in PostScript fonts that number their
        /// characters themselves.
        /// </summary>
        public Func<ushort, int> Codes()
        {
            if (!IsCff) return g => g;
            var charset = CharsetOf(Table("CFF ").ToArray());
            return charset == null ? g => g : g => g < charset.Length ? charset[g] : 0;
        }

        /// <summary>A font program with the given glyphs only. The glyphs keep their positions.</summary>
        public byte[] Subset(IReadOnlySet<ushort> glyphs) => IsCff ? SubsetCff(glyphs) : SubsetTrueType(glyphs);

        private byte[] SubsetTrueType(IReadOnlySet<ushort> wanted)
        {
            var glyf = Table("glyf");
            var loca = Table("loca");
            bool isLong = U16(Table("head"), 50) != 0;
            int available = loca.Length / (isLong ? 4 : 2) - 1;
            var offsets = new int[available + 1];
            for (int i = 0; i <= available; i++) offsets[i] = isLong ? I32(loca, i * 4) : U16(loca, i * 2) * 2;

            // Accented letters and the like are put together from other glyphs.
            var used = new SortedSet<ushort> { 0 };
            var open = new Stack<ushort>(wanted);
            while (open.TryPop(out var g))
            {
                if (g >= available || !used.Add(g) && g != 0) continue;
                int from = offsets[g], length = offsets[g + 1] - from;
                if (length < 10 || from + length > glyf.Length || I16(glyf, from) >= 0) continue;
                for (int at = from + 10; ;)
                {
                    int flags = U16(glyf, at);
                    open.Push((ushort)U16(glyf, at + 2));
                    at += 4 + ((flags & 1) != 0 ? 4 : 2) + ((flags & 8) != 0 ? 2 : (flags & 0x40) != 0 ? 4 : (flags & 0x80) != 0 ? 8 : 0);
                    if ((flags & 0x20) == 0) break;
                }
            }

            int count = Math.Min(available, used.Max + 1);
            using var outlines = new MemoryStream();
            var newLoca = new byte[(count + 1) * 4];
            var starts = new Dictionary<int, int>();
            for (int g = 0; g < count; g++)
            {
                BinaryPrimitives.WriteInt32BigEndian(newLoca.AsSpan(g * 4), (int)outlines.Length);
                int from = offsets[g], length = offsets[g + 1] - from;
                if (!used.Contains((ushort)g) || length <= 0 || from + length > glyf.Length) continue;
                if (IsVariable)
                {
                    var (moved, start) = Moved(g);
                    starts[g] = start;
                    outlines.Write(moved);
                }
                else outlines.Write(glyf.Slice(from, length));
                while (outlines.Length % 4 != 0) outlines.WriteByte(0);
            }
            BinaryPrimitives.WriteInt32BigEndian(newLoca.AsSpan(count * 4), (int)outlines.Length);

            var head = Table("head").ToArray();
            BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1);
            BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(8), 0);
            var maxp = Table("maxp").ToArray();
            BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(4), (ushort)count);
            int metrics = Math.Min(_metrics, count);
            var hhea = Table("hhea").ToArray();
            BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(34), (ushort)metrics);
            var hmtx = new byte[metrics * 4 + (count - metrics) * 2];
            Table("hmtx")[..Math.Min(hmtx.Length, Table("hmtx").Length)].CopyTo(hmtx);
            if (IsVariable)
            {
                // Every glyph gets a width of its own.
                BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(34), (ushort)count);
                hmtx = new byte[count * 4];
                foreach (int g in used.Where(g => g < count))
                {
                    BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(g * 4), (ushort)Math.Round(Advance((ushort)g) * UnitsPerEm));
                    BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan(g * 4 + 2), (short)starts.GetValueOrDefault(g));
                }
            }
            var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["glyf"] = outlines.ToArray(), ["head"] = head, ["hhea"] = hhea, ["hmtx"] = hmtx, ["loca"] = newLoca, ["maxp"] = maxp,
            };
            foreach (var name in new[] { "cvt ", "fpgm", "prep" }) if (!IsVariable && _tables.ContainsKey(name)) tables[name] = Table(name).ToArray();
            return Assemble(tables);
        }

        private static byte[] Assemble(SortedDictionary<string, byte[]> tables)
        {
            static uint Sum(ReadOnlySpan<byte> data)
            {
                uint sum = 0;
                for (int i = 0; i < data.Length; i += 4)
                {
                    uint word = 0;
                    for (int k = 0; k < 4; k++) word = word << 8 | (i + k < data.Length ? data[i + k] : 0u);
                    sum += word;
                }
                return sum;
            }
            int power = (int)Math.Log2(tables.Count), headAt = 0;
            var header = new byte[12 + tables.Count * 16];
            BinaryPrimitives.WriteInt32BigEndian(header, 0x00010000);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), (ushort)tables.Count);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), (ushort)(16 << power));
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8), (ushort)power);
            BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(10), (ushort)(tables.Count * 16 - (16 << power)));
            using var file = new MemoryStream();
            file.Write(header);
            int entry = 12;
            foreach (var (name, data) in tables)
            {
                if (name == "head") headAt = (int)file.Length;
                Encoding.ASCII.GetBytes(name, header.AsSpan(entry));
                BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(entry + 4), Sum(data));
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(entry + 8), (int)file.Length);
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(entry + 12), data.Length);
                entry += 16;
                file.Write(data);
                while (file.Length % 4 != 0) file.WriteByte(0);
            }
            var result = file.ToArray();
            header.CopyTo(result, 0);
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(headAt + 8), 0xB1B0AFBA - Sum(result));
            return result;
        }

        #region PostScript outlines

        private static int IndexEnd(ReadOnlySpan<byte> d, int at, out int count, out int size)
        {
            count = U16(d, at);
            size = 0;
            if (count == 0) return at + 2;
            size = d[at + 2];
            return at + 2 + (count + 1) * size + Offset(d, at, size, count);
        }

        /// <summary>The start of an item of an index, counted from the byte before its data.</summary>
        private static int Offset(ReadOnlySpan<byte> d, int at, int size, int item)
        {
            int value = 0;
            for (int i = 0; i < size; i++) value = value << 8 | d[at + 3 + item * size + i];
            return value;
        }

        private static Dictionary<int, double[]> TopDict(ReadOnlySpan<byte> d)
        {
            int names = d[2], at = IndexEnd(d, names, out _, out _);
            IndexEnd(d, at, out int count, out int size);
            int data = at + 2 + (count + 1) * size;
            return ReadDict(d[(data + Offset(d, at, size, 0))..(data + Offset(d, at, size, 1))]);
        }

        private static Dictionary<int, double[]> ReadDict(ReadOnlySpan<byte> dict)
        {
            var result = new Dictionary<int, double[]>();
            var operands = new List<double>();
            for (int i = 0; i < dict.Length;)
            {
                int b = dict[i++];
                if (b <= 21)
                {
                    if (b == 12) b = 1200 + dict[i++];
                    result[b] = operands.ToArray();
                    operands.Clear();
                }
                else if (b == 28) { operands.Add(I16(dict, i)); i += 2; }
                else if (b == 29) { operands.Add(I32(dict, i)); i += 4; }
                else if (b == 30) { while ((dict[i] & 0xF) != 0xF && dict[i] >> 4 != 0xF) i++; i++; operands.Add(0); }
                else if (b <= 246) operands.Add(b - 139);
                else if (b <= 250) operands.Add((b - 247) * 256 + dict[i++] + 108);
                else operands.Add(-(b - 251) * 256 - dict[i++] - 108);
            }
            return result;
        }

        /// <summary>The character numbers of the glyphs of a font that has its own; null for others.</summary>
        private int[]? CharsetOf(byte[] cff)
        {
            var top = TopDict(cff);
            if (!top.ContainsKey(1230) || !top.TryGetValue(15, out var charset) || charset[0] <= 2) return null;
            int at = (int)charset[0], format = cff[at++];
            var result = new int[GlyphCount];
            for (int g = 1; g < GlyphCount;)
            {
                int first = U16(cff, at), left = 0;
                at += 2;
                if (format == 1) left = cff[at++];
                else if (format == 2) { left = U16(cff, at); at += 2; }
                for (int i = 0; i <= left && g < GlyphCount; i++) result[g++] = first + i;
            }
            return result;
        }

        /// <summary>
        /// Blank out the outlines of the glyphs that are not needed. Everything stays in its place, so that no offset
        /// changes, and the blanks compress to almost nothing.
        /// </summary>
        private byte[] SubsetCff(IReadOnlySet<ushort> glyphs)
        {
            var cff = Table("CFF ").ToArray();
            int at = (int)TopDict(cff)[17][0];
            IndexEnd(cff, at, out int count, out int size);
            int data = at + 2 + (count + 1) * size;
            for (int g = 1; g < count; g++)
            {
                if (!glyphs.Contains((ushort)g)) cff.AsSpan((data + Offset(cff, at, size, g))..(data + Offset(cff, at, size, g + 1))).Fill(14); // endchar
            }
            return cff;
        }

        #endregion
    }
}
