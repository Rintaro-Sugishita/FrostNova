using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>Writes pixels as image files. The pixels are red, green, blue and opacity, from the top.</summary>
    internal static class ImageWriter
    {
        #region PNG

        private static readonly uint[] Remainders = Enumerable.Range(0, 256).Select(n =>
        {
            uint c = (uint)n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
            return c;
        }).ToArray();

        /// <param name="resolution">Dots per inch, from which other programs take the size of the image.</param>
        public static void WritePng(Stream output, byte[] pixels, int width, int height, double resolution)
        {
            void Put(string name, ReadOnlySpan<byte> data)
            {
                Span<byte> number = stackalloc byte[4];
                BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
                output.Write(number);
                var type = Encoding.ASCII.GetBytes(name);
                uint sum = uint.MaxValue;
                foreach (var b in type) sum = Remainders[(sum ^ b) & 0xFF] ^ sum >> 8;
                foreach (var b in data) sum = Remainders[(sum ^ b) & 0xFF] ^ sum >> 8;
                output.Write(type);
                output.Write(data);
                BinaryPrimitives.WriteUInt32BigEndian(number, ~sum);
                output.Write(number);
            }
            bool isOpaque = true;
            for (int i = 3; i < pixels.Length && isOpaque; i += 4) isOpaque = pixels[i] == 255;
            int unit = isOpaque ? 3 : 4;
            output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            var header = new byte[13];
            BinaryPrimitives.WriteInt32BigEndian(header, width);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
            (header[8], header[9]) = (8, (byte)(isOpaque ? 2 : 6));
            Put("IHDR", header);
            var density = new byte[9];
            BinaryPrimitives.WriteInt32BigEndian(density, (int)Math.Round(resolution / 0.0254));
            BinaryPrimitives.WriteInt32BigEndian(density.AsSpan(4), (int)Math.Round(resolution / 0.0254));
            density[8] = 1;
            Put("pHYs", density);

            using var packed = new MemoryStream();
            using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, true))
            {
                byte[] row = new byte[width * unit], above = new byte[row.Length];
                var tries = new[] { new byte[row.Length + 1], new byte[row.Length + 1], new byte[row.Length + 1] };
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0, from = y * width * 4, to = 0; x < width; x++, from += 4, to += unit) pixels.AsSpan(from, unit).CopyTo(row.AsSpan(to));
                    // As they are, as differences to the left, or as differences to the row above: whatever leaves the least.
                    var sums = new long[3];
                    for (int f = 0; f < 3; f++)
                    {
                        tries[f][0] = (byte)f;
                        for (int i = 0; i < row.Length; i++)
                        {
                            byte value = tries[f][i + 1] = (byte)(row[i] - (f == 0 ? 0 : f == 2 ? above[i] : i >= unit ? row[i - unit] : 0));
                            sums[f] += value < 128 ? value : 256 - value;
                        }
                    }
                    zlib.Write(tries[Array.IndexOf(sums, sums.Min())]);
                    (row, above) = (above, row);
                }
            }
            Put("IDAT", packed.GetBuffer().AsSpan(0, (int)packed.Length));
            Put("IEND", []);
        }

        #endregion

        #region JPEG

        private static readonly byte[] LightQuantities =
        [
            16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62,
            18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99,
        ];

        private static readonly byte[] ColorQuantities =
        [
            17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 24, 26, 56, 99, 99, 99, 99, 99, 47, 66, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
        ];

        // How many codes there are of each length, and what they stand for, from the example tables of the standard.
        private static readonly byte[] DcLengths = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0], AcLengths = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D];
        private static readonly byte[] DcValues = Enumerable.Range(0, 12).Select(i => (byte)i).ToArray();
        private static readonly byte[] AcValues = AllAcValues();

        private static byte[] AllAcValues()
        {
            byte[] common =
            [
                0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07, 0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xA1, 0x08,
                0x23, 0x42, 0xB1, 0xC1, 0x15, 0x52, 0xD1, 0xF0, 0x24, 0x33, 0x62, 0x72, 0x82,
            ];
            // The rest follows in order: up to 15 zeros, then a number of 1 to 10 bits.
            return common.Concat(Enumerable.Range(0, 16).SelectMany(zeros => Enumerable.Range(1, 10).Select(size => (byte)(zeros << 4 | size))).Where(v => !common.Contains(v))).ToArray();
        }

        private static (int code, int length)[] Codes(byte[] lengths, byte[] values)
        {
            var result = new (int, int)[256];
            int code = 0, next = 0;
            for (int length = 1; length <= 16; length++, code <<= 1)
                for (int i = 0; i < lengths[length - 1]; i++) result[values[next++]] = (code++, length);
            return result;
        }

        public static void WriteJpeg(Stream output, byte[] pixels, int width, int height, double resolution, int quality)
        {
            if (width > 65500 || height > 65500) throw new ArgumentException("JPEG images are limited to 65500 pixels. Use a smaller scale or PNG.");
            using var file = new MemoryStream();
            void Put(int marker, params byte[] data)
            {
                file.Write([0xFF, (byte)marker, (byte)(data.Length + 2 >> 8), (byte)(data.Length + 2)]);
                file.Write(data);
            }
            int dots = (int)Math.Round(resolution);
            file.Write([0xFF, 0xD8]);
            Put(0xE0, [.. "JFIF\0"u8, 1, 1, 1, (byte)(dots >> 8), (byte)dots, (byte)(dots >> 8), (byte)dots, 0, 0]);
            int percent = quality < 50 ? 5000 / quality : 200 - 2 * quality;
            var tables = new[] { LightQuantities, ColorQuantities }.Select(t => t.Select(q => Math.Clamp((q * percent + 50) / 100, 1, 255)).ToArray()).ToArray();
            for (int t = 0; t < 2; t++) Put(0xDB, [(byte)t, .. JpegReader.ZigZag.Select(z => (byte)tables[t][z])]);
            // Colors are kept at full resolution: thin colored text would suffer otherwise.
            Put(0xC0, [8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x11, 0, 2, 0x11, 1, 3, 0x11, 1]);
            Put(0xC4, [0x00, .. DcLengths, .. DcValues]);
            Put(0xC4, [0x10, .. AcLengths, .. AcValues]);
            Put(0xDA, [3, 1, 0, 2, 0, 3, 0, 0, 63, 0]);

            var (dc, ac) = (Codes(DcLengths, DcValues), Codes(AcLengths, AcValues));
            int bits = 0, count = 0;
            void Write(int value, int length)
            {
                bits = bits << length | value & (1 << length) - 1;
                for (count += length; count >= 8; count -= 8)
                {
                    byte b = (byte)(bits >> count - 8);
                    file.WriteByte(b);
                    if (b == 0xFF) file.WriteByte(0);
                }
            }
            static int Size(int value) => value == 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Abs(value));
            void Number(int value, int size) { if (size > 0) Write(value < 0 ? value - 1 : value, size); }
            var last = new int[3];
            float[] samples = new float[64], half = new float[64];
            var block = new int[64];
            for (int y = 0; y < height; y += 8)
            {
                for (int x = 0; x < width; x += 8)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        for (int j = 0; j < 8; j++)
                            for (int i = 0; i < 8; i++)
                            {
                                int at = (Math.Min(y + j, height - 1) * width + Math.Min(x + i, width - 1)) * 4;
                                float a = pixels[at + 3] / 255f, r = pixels[at] * a + 255 * (1 - a), g = pixels[at + 1] * a + 255 * (1 - a), b = pixels[at + 2] * a + 255 * (1 - a);
                                samples[j * 8 + i] = c switch { 0 => 0.299f * r + 0.587f * g + 0.114f * b - 128, 1 => -0.168736f * r - 0.331264f * g + 0.5f * b, _ => 0.5f * r - 0.418688f * g - 0.081312f * b };
                            }
                        for (int j = 0; j < 8; j++)
                            for (int u = 0; u < 8; u++)
                            {
                                float sum = 0;
                                for (int i = 0; i < 8; i++) sum += samples[j * 8 + i] * JpegReader.Waves[u * 8 + i];
                                half[j * 8 + u] = sum;
                            }
                        for (int v = 0; v < 8; v++)
                            for (int u = 0; u < 8; u++)
                            {
                                float sum = 0;
                                for (int j = 0; j < 8; j++) sum += half[j * 8 + u] * JpegReader.Waves[v * 8 + j];
                                block[v * 8 + u] = (int)MathF.Round(sum / tables[c == 0 ? 0 : 1][v * 8 + u]);
                            }
                        int change = block[0] - last[c], size = Size(change), zeros = 0;
                        last[c] = block[0];
                        Write(dc[size].code, dc[size].length);
                        Number(change, size);
                        for (int k = 1; k < 64; k++)
                        {
                            int value = Math.Clamp(block[JpegReader.ZigZag[k]], -1023, 1023);
                            if (value == 0) { zeros++; continue; }
                            for (; zeros > 15; zeros -= 16) Write(ac[0xF0].code, ac[0xF0].length);
                            size = Size(value);
                            Write(ac[zeros << 4 | size].code, ac[zeros << 4 | size].length);
                            Number(value, size);
                            zeros = 0;
                        }
                        if (zeros > 0) Write(ac[0].code, ac[0].length);
                    }
                }
            }
            if (count > 0) Write(0x7F, 8 - count);
            file.Write([0xFF, 0xD9]);
            file.WriteTo(output);
        }

        #endregion
    }
}
