using System.Buffers.Binary;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal
{
    internal static partial class CompoundFile
    {
        /// <summary>The streams of a compound file by name, wherever they are stored in it.</summary>
        public static Dictionary<string, byte[]> Read(byte[] file)
        {
            uint At(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(offset));
            int size = 1 << BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(30)), miniSize = 1 << BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(32));
            InvalidDataException Damaged() => new("The file is damaged.");
            int Offset(uint sector) => ((long)sector + 1) * size is var offset && offset + 1 <= file.Length ? (int)offset : throw Damaged();

            var fatSectors = new List<uint>();
            for (int i = 0; i < HeaderDifatCount; i++) if (At(76 + i * 4) < DifatSector) fatSectors.Add(At(76 + i * 4));
            uint next = At(68);
            for (uint count = At(72); count > 0 && next < DifatSector; count--)
            {
                int offset = Offset(next);
                for (int i = 0; i < size / 4 - 1; i++) if (At(offset + i * 4) < DifatSector) fatSectors.Add(At(offset + i * 4));
                next = At(offset + size - 4);
            }
            var fat = fatSectors.SelectMany(s => Enumerable.Range(0, size / 4).Select(i => At(Offset(s) + i * 4))).ToArray();

            byte[] Follow(uint start, uint[] table, int unit, Func<uint, ReadOnlyMemory<byte>> read)
            {
                using var result = new MemoryStream();
                int left = table.Length;
                for (uint s = start; s < DifatSector; s = s < table.Length ? table[s] : throw Damaged())
                {
                    if (left-- <= 0) throw Damaged();
                    result.Write(read(s).Span);
                }
                return result.ToArray();
            }
            // The last sector of a file may be cut off.
            byte[] Stream(uint start) => Follow(start, fat, size, s => file.AsMemory(Offset(s), Math.Min(size, file.Length - Offset(s))));

            var directory = Stream(At(48));
            var miniFatBytes = Stream(At(60));
            var miniFat = Enumerable.Range(0, miniFatBytes.Length / 4).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(miniFatBytes.AsSpan(i * 4))).ToArray();
            var streams = new Dictionary<string, byte[]>();
            byte[] mini = [];
            for (int i = 0; i + EntrySize <= directory.Length; i += EntrySize)
            {
                var entry = directory.AsSpan(i, EntrySize);
                int type = entry[66], nameLength = BinaryPrimitives.ReadUInt16LittleEndian(entry[64..]);
                uint start = BinaryPrimitives.ReadUInt32LittleEndian(entry[116..]);
                long length = BinaryPrimitives.ReadUInt32LittleEndian(entry[120..]);
                if (type == 5) mini = Stream(start);
                if (type != 2 || nameLength is < 2 or > 64) continue;
                var data = length >= MiniStreamCutoff ? Stream(start)
                    : length == 0 ? [] : Follow(start, miniFat, miniSize, s => mini.AsMemory((int)s * miniSize, Math.Min(miniSize, mini.Length - (int)s * miniSize)));
                if (data.Length < length) throw Damaged();
                streams.TryAdd(Encoding.Unicode.GetString(entry[..(nameLength - 2)]), data[..(int)length]);
            }
            return streams;
        }
    }
}
