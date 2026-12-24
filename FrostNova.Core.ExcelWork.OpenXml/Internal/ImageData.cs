using System.Buffers.Binary;
using DocumentFormat.OpenXml.Packaging;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>An image with its type and pixel size, read from the file header without decoding it.</summary>
    internal sealed record ImageData(byte[] Bytes, PartTypeInfo Type, int Width, int Height)
    {
        public static ImageData Read(Stream stream)
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            var bytes = copy.ToArray();
            ReadOnlySpan<byte> b = bytes;

            if (b.Length > 24 && b.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 }))
            {
                return new ImageData(bytes, ImagePartType.Png, BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..]));
            }
            if (b.Length > 10 && b.StartsWith("GIF8"u8))
            {
                return new ImageData(bytes, ImagePartType.Gif, BinaryPrimitives.ReadUInt16LittleEndian(b[6..]), BinaryPrimitives.ReadUInt16LittleEndian(b[8..]));
            }
            if (b.Length > 26 && b.StartsWith("BM"u8))
            {
                return new ImageData(bytes, ImagePartType.Bmp, BinaryPrimitives.ReadInt32LittleEndian(b[18..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(b[22..])));
            }
            if (b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8)
            {
                // Walk the segments up to the frame header, which holds the size.
                for (int i = 2; i + 9 < b.Length && b[i] == 0xFF;)
                {
                    byte marker = b[i + 1];
                    if (marker == 0xFF) { i++; continue; }
                    if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                    {
                        return new ImageData(bytes, ImagePartType.Jpeg, BinaryPrimitives.ReadUInt16BigEndian(b[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(b[(i + 5)..]));
                    }
                    i += 2 + BinaryPrimitives.ReadUInt16BigEndian(b[(i + 2)..]);
                }
            }
            throw new NotSupportedException("The image is not a readable PNG, JPEG, GIF or BMP file.");
        }

        /// <summary>Store the image in a drawing part and return its relationship id.</summary>
        public string AddTo(DrawingsPart part)
        {
            var image = part.AddImagePart(Type);
            using var stream = new MemoryStream(Bytes);
            image.FeedData(stream);
            return part.GetIdOfPart(image);
        }
    }
}
