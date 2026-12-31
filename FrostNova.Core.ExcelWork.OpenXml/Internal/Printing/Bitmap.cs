using System.Buffers.Binary;
using System.IO.Compression;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>An image ready to be drawn: a JPEG file as it is, or pixels with an optional transparency.</summary>
    internal sealed class Bitmap
    {
        public int Width { get; private init; }
        public int Height { get; private init; }
        /// <summary>The file, when it is a JPEG. Its color components are 1, 3 or 4.</summary>
        public byte[]? Jpeg { get; private init; }
        public int Components { get; private init; } = 3;
        /// <summary>Red, green and blue of every pixel, from the top.</summary>
        public byte[]? Pixels { get; private init; }
        public byte[]? Alpha { get; private init; }

        private byte[]? _unpacked;

        /// <summary>Red, green and blue of every pixel, also of a JPEG.</summary>
        public byte[] Rgb() => Pixels ?? (_unpacked ??= JpegReader.Pixels(Jpeg!));

        /// <summary>Read a PNG, JPEG, GIF or BMP file.</summary>
        public static Bitmap Read(byte[] file)
        {
            try
            {
                if (file.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 })) return ReadPng(file);
                if (file.AsSpan().StartsWith("GIF8"u8)) return ReadGif(file);
                if (file.AsSpan().StartsWith("BM"u8)) return ReadBmp(file);
                if (file.Length > 4 && file[0] == 0xFF && file[1] == 0xD8) return ReadJpeg(file);
            }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or InvalidDataException or IOException or OverflowException)
            {
                throw new NotSupportedException("The image is damaged.", e);
            }
            throw new NotSupportedException("The image is not a PNG, JPEG, GIF or BMP file.");
        }

        private static Bitmap ReadJpeg(byte[] b)
        {
            for (int i = 2; i + 9 < b.Length && b[i] == 0xFF;)
            {
                int marker = b[i + 1];
                if (marker == 0xFF) { i++; continue; }
                if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC)) return new Bitmap { Height = b[i + 5] << 8 | b[i + 6], Width = b[i + 7] << 8 | b[i + 8], Components = b[i + 9], Jpeg = b };
                i += 2 + (b[i + 2] << 8 | b[i + 3]);
            }
            throw new InvalidDataException();
        }

        private static Bitmap ReadPng(byte[] file)
        {
            int width = 0, height = 0, depth = 0, type = 0;
            bool interlaced = false;
            byte[] palette = [], transparency = [];
            using var packed = new MemoryStream();
            for (int at = 8; at + 8 <= file.Length;)
            {
                int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
                var name = System.Text.Encoding.ASCII.GetString(file, at + 4, 4);
                var data = file.AsSpan(at + 8, length);
                switch (name)
                {
                    case "IHDR": (width, height, depth, type, interlaced) = (BinaryPrimitives.ReadInt32BigEndian(data), BinaryPrimitives.ReadInt32BigEndian(data[4..]), data[8], data[9], data[12] != 0); break;
                    case "PLTE": palette = data.ToArray(); break;
                    case "tRNS": transparency = data.ToArray(); break;
                    case "IDAT": packed.Write(data); break;
                }
                if (name == "IEND") break;
                at += length + 12;
            }
            CheckSize(width, height);
            packed.Position = 0;
            using var unpacked = new MemoryStream();
            using (var zlib = new ZLibStream(packed, CompressionMode.Decompress)) zlib.CopyTo(unpacked);
            var raw = unpacked.GetBuffer();
            int channels = type switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => throw new InvalidDataException() };
            var pixels = new byte[width * height * 3];
            var alpha = new byte[width * height];
            int position = 0;
            // An interlaced file holds seven coarser images that complete each other.
            (int x, int y, int dx, int dy)[] passes = interlaced ? [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)] : [(0, 0, 1, 1)];
            foreach (var (startX, startY, stepX, stepY) in passes)
            {
                int columns = (width - startX + stepX - 1) / stepX, rows = (height - startY + stepY - 1) / stepY;
                if (columns <= 0 || rows <= 0) continue;
                int line = (columns * channels * depth + 7) / 8, unit = Math.Max(1, channels * depth / 8);
                byte[] current = new byte[line], previous = new byte[line];
                for (int r = 0; r < rows; r++)
                {
                    int filter = raw[position++];
                    for (int i = 0; i < line; i++)
                    {
                        int a = i >= unit ? current[i - unit] : 0, b = previous[i], c = i >= unit ? previous[i - unit] : 0;
                        current[i] = (byte)(raw[position++] + filter switch { 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(a, b, c), _ => 0 });
                    }
                    int Sample(int index) => depth switch { 8 => current[index], 16 => current[index * 2], _ => current[index * depth / 8] >> (8 - depth - index * depth % 8) & (1 << depth) - 1 };
                    for (int c = 0; c < columns; c++)
                    {
                        int target = (startY + r * stepY) * width + startX + c * stepX;
                        int red, green, blue, opacity = 255;
                        if (type == 3)
                        {
                            int index = Sample(c);
                            (red, green, blue) = (palette[index * 3], palette[index * 3 + 1], palette[index * 3 + 2]);
                            if (index < transparency.Length) opacity = transparency[index];
                        }
                        else if (channels < 3)
                        {
                            int value = Sample(c * channels);
                            red = green = blue = depth < 8 ? value * 255 / ((1 << depth) - 1) : value;
                            if (channels == 2) opacity = Sample(c * 2 + 1);
                            else if (transparency.Length >= 2 && value == (depth == 16 ? transparency[0] : transparency[1])) opacity = 0;
                        }
                        else
                        {
                            (red, green, blue) = (Sample(c * channels), Sample(c * channels + 1), Sample(c * channels + 2));
                            if (channels == 4) opacity = Sample(c * 4 + 3);
                            else if (transparency.Length >= 6 && depth == 8 && red == transparency[1] && green == transparency[3] && blue == transparency[5]) opacity = 0;
                        }
                        (pixels[target * 3], pixels[target * 3 + 1], pixels[target * 3 + 2], alpha[target]) = ((byte)red, (byte)green, (byte)blue, (byte)opacity);
                    }
                    (current, previous) = (previous, current);
                }
            }
            return Of(width, height, pixels, alpha);
        }

        private static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, x = Math.Abs(p - a), y = Math.Abs(p - b), z = Math.Abs(p - c);
            return x <= y && x <= z ? a : y <= z ? b : c;
        }

        private static Bitmap Of(int width, int height, byte[] pixels, byte[] alpha)
            => new() { Width = width, Height = height, Pixels = pixels, Alpha = alpha.AsSpan().ContainsAnyExcept((byte)255) ? alpha : null };

        private static void CheckSize(int width, int height)
        {
            if (width <= 0 || height <= 0 || (long)width * height > 200_000_000) throw new InvalidDataException();
        }

        private static Bitmap ReadBmp(byte[] b)
        {
            int I32(int at) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at));
            int offset = I32(10), header = I32(14), width = I32(18), height = I32(22), bits = b[28], compression = header >= 40 ? I32(30) : 0;
            if (header < 40 || compression is not (0 or 3) || compression == 3 && bits != 32) throw new NotSupportedException("The image uses a kind of BMP that is not supported.");
            bool fromTop = height < 0;
            height = Math.Abs(height);
            CheckSize(width, height);
            int line = (width * bits + 31) / 32 * 4, palette = 14 + header;
            var pixels = new byte[width * height * 3];
            var alpha = new byte[width * height];
            Array.Fill(alpha, (byte)255);
            for (int y = 0; y < height; y++)
            {
                int row = offset + (fromTop ? y : height - 1 - y) * line;
                for (int x = 0; x < width; x++)
                {
                    int at = bits switch
                    {
                        24 => row + x * 3,
                        32 => row + x * 4,
                        8 => palette + b[row + x] * 4,
                        4 => palette + (b[row + x / 2] >> (x % 2 == 0 ? 4 : 0) & 15) * 4,
                        1 => palette + (b[row + x / 8] >> (7 - x % 8) & 1) * 4,
                        _ => throw new NotSupportedException("The image uses a kind of BMP that is not supported."),
                    };
                    int target = (y * width + x) * 3;
                    (pixels[target], pixels[target + 1], pixels[target + 2]) = (b[at + 2], b[at + 1], b[at]);
                }
            }
            return Of(width, height, pixels, alpha);
        }

        /// <summary>The first picture of a GIF file.</summary>
        private static Bitmap ReadGif(byte[] b)
        {
            int U16(int at) => b[at] | b[at + 1] << 8;
            int width = U16(6), height = U16(8), at = 13, global = 13, transparent = -1;
            CheckSize(width, height);
            if ((b[10] & 0x80) != 0) at += 3 << (b[10] & 7) + 1;
            var pixels = new byte[width * height * 3];
            var alpha = new byte[width * height];
            while (true)
            {
                if (b[at] == 0x21)
                {
                    if (b[at + 1] == 0xF9 && (b[at + 3] & 1) != 0) transparent = b[at + 6];
                    for (at += 2; b[at] != 0; at += b[at] + 1) { }
                    at++;
                    continue;
                }
                if (b[at] != 0x2C) throw new InvalidDataException();
                int left = U16(at + 1), top = U16(at + 3), w = U16(at + 5), h = U16(at + 7), flags = b[at + 9], colors = global;
                at += 10;
                if ((flags & 0x80) != 0) { colors = at; at += 3 << (flags & 7) + 1; }
                int root = b[at++];
                using var data = new MemoryStream();
                for (; b[at] != 0; at += b[at] + 1) data.Write(b, at + 1, b[at]);
                var indexes = Unpack(data.ToArray(), root, w * h);
                var rows = (flags & 0x40) == 0 ? Enumerable.Range(0, h) : new[] { (0, 8), (4, 8), (2, 4), (1, 2) }.SelectMany(p => Enumerable.Range(0, h).Where(y => y >= p.Item1 && (y - p.Item1) % p.Item2 == 0));
                int n = 0;
                foreach (int y in rows)
                {
                    for (int x = 0; x < w; x++, n++)
                    {
                        if (n >= indexes.Count || indexes[n] == transparent || left + x >= width || top + y >= height) continue;
                        int target = (top + y) * width + left + x;
                        b.AsSpan(colors + indexes[n] * 3, 3).CopyTo(pixels.AsSpan(target * 3));
                        alpha[target] = 255;
                    }
                }
                return Of(width, height, pixels, alpha);
            }
        }

        private static List<byte> Unpack(byte[] data, int root, int count)
        {
            var result = new List<byte>(count);
            int clear = 1 << root, size = root + 1, buffer = 0, bits = 0;
            var table = new List<byte[]>();
            byte[]? last = null;
            void Reset()
            {
                table.Clear();
                for (int i = 0; i < clear + 2; i++) table.Add([(byte)i]);
                (size, last) = (root + 1, null);
            }
            Reset();
            foreach (var next in data)
            {
                buffer |= next << bits;
                bits += 8;
                while (bits >= size)
                {
                    int code = buffer & (1 << size) - 1;
                    buffer >>= size;
                    bits -= size;
                    if (code == clear) { Reset(); continue; }
                    if (code == clear + 1) return result;
                    if (code > table.Count || code == table.Count && last == null) throw new InvalidDataException();
                    var entry = code < table.Count ? table[code] : [.. last!, last![0]];
                    result.AddRange(entry);
                    if (last != null && table.Count < 4096) table.Add([.. last, entry[0]]);
                    if (table.Count == 1 << size && size < 12) size++;
                    last = entry;
                }
            }
            return result;
        }
    }
}
