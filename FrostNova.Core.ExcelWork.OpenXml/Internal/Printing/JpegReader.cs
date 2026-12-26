namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>Unpacks JPEG files, sequential and progressive ones with 8 bits. Images need the pixels; PDF files take a JPEG as it is.</summary>
    internal sealed class JpegReader
    {
        private sealed class Component
        {
            public int Id, H, V, Table, Dc, Ac, Last;
            // Blocks in the file, including those that only fill up the last unit, and those of the picture itself.
            public int Stride, Rows, Columns, Lines;
            public short[] Values = [];
            public byte[] Samples = [];
        }

        /// <summary>The order of the frequencies in the file.</summary>
        internal static readonly byte[] ZigZag =
        [
            0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
            35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
        ];

        /// <summary>Row k holds the values of the k-th wave at the eight places.</summary>
        internal static readonly float[] Waves = Enumerable.Range(0, 64).Select(i => (float)(Math.Cos((2 * (i % 8) + 1) * (i / 8) * Math.PI / 16) * (i / 8 == 0 ? Math.Sqrt(0.125) : 0.5))).ToArray();

        private readonly byte[] _d;
        private readonly int[][] _quantities = new int[4][];
        // For the next 16 bits: the length of the code times 256, plus what it stands for.
        private readonly ushort[][] _codes = new ushort[8][];
        private List<Component> _components = [];
        private int _width, _height, _restart, _transform = -1;
        private bool _isProgressive;

        private int _at, _bits, _count, _run;

        private JpegReader(byte[] file) => _d = file;

        /// <summary>Red, green and blue of every pixel.</summary>
        public static byte[] Pixels(byte[] file)
        {
            try { return new JpegReader(file).Read(); }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or NullReferenceException or InvalidOperationException) { throw new NotSupportedException("The JPEG image is damaged.", e); }
        }

        private int U16(int at) => _d[at] << 8 | _d[at + 1];

        private byte[] Read()
        {
            for (_at = 2; _at + 4 <= _d.Length;)
            {
                if (_d[_at] != 0xFF) { _at++; continue; }
                int marker = _d[_at + 1];
                if (marker is 0xFF or 0 or 1 or >= 0xD0 and <= 0xD8) { _at += marker == 0xFF ? 1 : 2; continue; }
                if (marker == 0xD9) break;
                int start = _at + 4, end = _at + 2 + U16(_at + 2);
                _at = end;
                switch (marker)
                {
                    case 0xDB:
                        while (start < end)
                        {
                            int kind = _d[start++];
                            var table = _quantities[kind & 3] = new int[64];
                            for (int i = 0; i < 64; i++) { table[ZigZag[i]] = kind >> 4 == 0 ? _d[start] : U16(start); start += kind >> 4 == 0 ? 1 : 2; }
                        }
                        break;
                    case 0xC4:
                        while (start < end) ReadCodes(ref start);
                        break;
                    case 0xDD: _restart = U16(start); break;
                    case 0xEE:
                        if (end - start >= 12 && _d.AsSpan(start).StartsWith("Adobe"u8)) _transform = _d[start + 11];
                        break;
                    case 0xC0 or 0xC1 or 0xC2:
                        _isProgressive = marker == 0xC2;
                        ReadFrame(start);
                        break;
                    case 0xC3 or 0xC5 or 0xC6 or 0xC7 or >= 0xC9 and <= 0xCF: throw new NotSupportedException("The image uses a kind of JPEG that is not supported.");
                    case 0xDA: ReadScan(start); break;
                }
            }
            if (_components.Count == 0) throw new InvalidOperationException();
            foreach (var c in _components) Unpack(c);
            return Colors();
        }

        private void ReadCodes(ref int at)
        {
            int kind = _d[at], values = at + 17, code = 0;
            var table = _codes[(kind >> 4 & 1) * 4 + (kind & 3)] = new ushort[65536];
            for (int length = 1; length <= 16; length++)
            {
                for (int i = _d[at + length]; i > 0; i--, code++) table.AsSpan(code << 16 - length, 1 << 16 - length).Fill((ushort)(length << 8 | _d[values++]));
                code <<= 1;
            }
            at = values;
        }

        private void ReadFrame(int at)
        {
            if (_d[at] != 8) throw new NotSupportedException("The image uses a kind of JPEG that is not supported.");
            (_height, _width) = (U16(at + 1), U16(at + 3));
            if (_width == 0 || _height == 0 || (long)_width * _height > 200_000_000) throw new InvalidOperationException();
            _components = Enumerable.Range(0, _d[at + 5]).Select(i => at + 6 + i * 3).Select(p => new Component { Id = _d[p], H = _d[p + 1] >> 4, V = _d[p + 1] & 15, Table = _d[p + 2] & 3 }).ToList();
            int h = _components.Max(c => c.H), v = _components.Max(c => c.V), across = (_width + 8 * h - 1) / (8 * h), down = (_height + 8 * v - 1) / (8 * v);
            foreach (var c in _components)
            {
                (c.Stride, c.Rows) = (across * c.H, down * c.V);
                (c.Columns, c.Lines) = (((_width * c.H + h - 1) / h + 7) / 8, ((_height * c.V + v - 1) / v + 7) / 8);
                c.Values = new short[c.Stride * c.Rows * 64];
            }
        }

        #region bits

        private void Need(int count)
        {
            while (_count < count)
            {
                int next = 0;
                if (_at < _d.Length && (_d[_at] != 0xFF || _at + 1 < _d.Length && _d[_at + 1] == 0))
                {
                    next = _d[_at];
                    _at += next == 0xFF ? 2 : 1;
                }
                // At a marker the data ends; what is missing counts as zero.
                _bits = _bits << 8 | next;
                _count += 8;
            }
        }

        private int Bits(int count)
        {
            if (count == 0) return 0;
            Need(count);
            _count -= count;
            return _bits >> _count & (1 << count) - 1;
        }

        private int Code(ushort[] table)
        {
            Need(16);
            int entry = table[_bits >> _count - 16 & 0xFFFF];
            if (entry == 0) throw new InvalidOperationException();
            _count -= entry >> 8;
            return entry & 0xFF;
        }

        private int Signed(int count)
        {
            if (count == 0) return 0;
            int value = Bits(count);
            return value < 1 << count - 1 ? value - (1 << count) + 1 : value;
        }

        #endregion

        private void ReadScan(int at)
        {
            var parts = new List<Component>();
            int count = _d[at++];
            for (int i = 0; i < count; i++, at += 2)
            {
                var c = _components.First(c => c.Id == _d[at]);
                (c.Dc, c.Ac) = (_d[at + 1] >> 4 & 3, 4 + (_d[at + 1] & 3));
                parts.Add(c);
            }
            int first = _d[at], last = _d[at + 1], high = _d[at + 2] >> 4, low = _d[at + 2] & 15;
            bool isSingle = count == 1;
            var one = parts[0];
            int h = _components.Max(c => c.H), v = _components.Max(c => c.V);
            int across = isSingle ? one.Columns : (_width + 8 * h - 1) / (8 * h), units = across * (isSingle ? one.Lines : (_height + 8 * v - 1) / (8 * v));
            void Restart()
            {
                (_bits, _count, _run) = (0, 0, 0);
                foreach (var c in parts) c.Last = 0;
            }
            Restart();
            for (int unit = 0; unit < units; unit++)
            {
                if (_restart > 0 && unit > 0 && unit % _restart == 0)
                {
                    while (_at + 1 < _d.Length && !(_d[_at] == 0xFF && _d[_at + 1] is >= 0xD0 and <= 0xD9)) _at++;
                    if (_at + 1 >= _d.Length || _d[_at + 1] == 0xD9) return;
                    _at += 2;
                    Restart();
                }
                int x = unit % across, y = unit / across;
                if (isSingle) ReadBlock(one, one.Values.AsSpan((y * one.Stride + x) * 64, 64), first, last, high, low);
                else foreach (var c in parts)
                    for (int j = 0; j < c.V; j++)
                        for (int i = 0; i < c.H; i++) ReadBlock(c, c.Values.AsSpan(((y * c.V + j) * c.Stride + x * c.H + i) * 64, 64), first, last, high, low);
            }
        }

        private void ReadBlock(Component c, Span<short> block, int first, int last, int high, int low)
        {
            if (!_isProgressive) (first, last, high, low) = (0, 63, 0, 0);
            if (first == 0)
            {
                if (high > 0) { if (Bits(1) != 0) block[0] |= (short)(1 << low); }
                else block[0] = (short)((c.Last += Signed(Code(_codes[c.Dc]))) << low);
                if (last == 0) return;
                first = 1;
            }
            var codes = _codes[c.Ac];
            if (high > 0) { Refine(codes, block, first, last, low); return; }
            if (_run > 0) { _run--; return; }
            for (int k = first; k <= last; k++)
            {
                int code = Code(codes), zeros = code >> 4, size = code & 15;
                if (size == 0)
                {
                    if (zeros == 15) { k += 15; continue; }
                    // The rest of this block and of some more is empty.
                    _run = (1 << zeros) - 1 + Bits(zeros);
                    return;
                }
                k += zeros;
                block[ZigZag[k]] = (short)(Signed(size) << low);
            }
        }

        /// <summary>Add one more bit to the frequencies of a block.</summary>
        private void Refine(ushort[] codes, Span<short> block, int first, int last, int low)
        {
            short plus = (short)(1 << low);
            void More(ref short value)
            {
                if (Bits(1) != 0 && (value & plus) == 0) value += value > 0 ? plus : (short)-plus;
            }
            int k = first;
            if (_run == 0)
            {
                for (; k <= last; k++)
                {
                    int code = Code(codes), zeros = code >> 4, value = 0;
                    if ((code & 15) != 0) value = Bits(1) != 0 ? plus : -plus;
                    else if (zeros < 15) { _run = (1 << zeros) + Bits(zeros); break; }
                    for (; k <= last; k++)
                    {
                        ref short place = ref block[ZigZag[k]];
                        if (place != 0) More(ref place);
                        else if (zeros-- == 0) { place = (short)value; break; }
                    }
                }
            }
            if (_run == 0) return;
            for (; k <= last; k++) if (block[ZigZag[k]] != 0) More(ref block[ZigZag[k]]);
            _run--;
        }

        private void Unpack(Component c)
        {
            var quantities = _quantities[c.Table];
            c.Samples = new byte[c.Stride * c.Rows * 64];
            Span<float> half = stackalloc float[64];
            for (int b = 0; b < c.Stride * c.Rows; b++)
            {
                var block = c.Values.AsSpan(b * 64, 64);
                half.Clear();
                // First along the rows of frequencies, then down the columns.
                for (int v = 0; v < 8; v++)
                    for (int u = 0; u < 8; u++)
                    {
                        if (block[v * 8 + u] == 0) continue;
                        float value = block[v * 8 + u] * quantities[v * 8 + u];
                        for (int x = 0; x < 8; x++) half[v * 8 + x] += value * Waves[u * 8 + x];
                    }
                int target = b / c.Stride * c.Stride * 64 + b % c.Stride * 8;
                for (int y = 0; y < 8; y++)
                    for (int x = 0; x < 8; x++)
                    {
                        float sum = 128.5f;
                        for (int v = 0; v < 8; v++) sum += half[v * 8 + x] * Waves[v * 8 + y];
                        c.Samples[target + y * c.Stride * 8 + x] = (byte)Math.Clamp((int)sum, 0, 255);
                    }
            }
            c.Values = [];
        }

        private byte[] Colors()
        {
            var result = new byte[_width * _height * 3];
            int h = _components.Max(c => c.H), v = _components.Max(c => c.V), n = _components.Count;
            bool isPlain = _transform == 0 || _transform < 0 && (n == 4 || n == 3 && _components[0].Id == 'R' && _components[1].Id == 'G');
            var s = new int[4];
            for (int y = 0, at = 0; y < _height; y++)
            {
                for (int x = 0; x < _width; x++, at += 3)
                {
                    for (int i = 0; i < n && i < 4; i++) { var c = _components[i]; s[i] = c.Samples[y * c.V / v * c.Stride * 8 + x * c.H / h]; }
                    if (n < 3) { result[at] = result[at + 1] = result[at + 2] = (byte)s[0]; continue; }
                    if (!isPlain)
                    {
                        double light = s[0], blue = s[1] - 128, red = s[2] - 128;
                        s[0] = Math.Clamp((int)(light + 1.402 * red + 0.5), 0, 255);
                        s[1] = Math.Clamp((int)(light - 0.344136 * blue - 0.714136 * red + 0.5), 0, 255);
                        s[2] = Math.Clamp((int)(light + 1.772 * blue + 0.5), 0, 255);
                    }
                    // Files with four inks hold how much of the paper stays free.
                    for (int i = 0; i < 3; i++) result[at + i] = (byte)(n == 4 ? s[i] * s[3] / 255 : s[i]);
                }
            }
            return result;
        }
    }
}
