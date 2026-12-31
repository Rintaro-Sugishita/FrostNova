using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Reads and writes OLE compound files (MS-CFB, version 3), the container Office uses for encrypted documents.
    /// </summary>
    internal static partial class CompoundFile
    {
        private const int SectorSize = 512, MiniSectorSize = 64, MiniStreamCutoff = 4096, EntrySize = 128;
        private const int IdsPerSector = SectorSize / 4, HeaderDifatCount = 109;
        private const uint EndOfChain = 0xFFFFFFFE, Free = 0xFFFFFFFF, FatSector = 0xFFFFFFFD, DifatSector = 0xFFFFFFFC;

        /// <summary>The first bytes of every compound file.</summary>
        public static ReadOnlySpan<byte> Signature => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

        /// <summary>A stream (with data) or a storage (with children).</summary>
        internal sealed record Entry(string Name, byte[]? Data, params Entry[] Children);

        /// <summary>A directory entry with its links to others, which are positions in the directory.</summary>
        private sealed class Node(Entry entry)
        {
            public Entry Entry => entry;
            public uint Left = Free, Right = Free, Child = Free, Start;
            public long Size;
            public bool Red;
        }

        public static byte[] Write(params Entry[] entries)
        {
            var nodes = new List<Node>();
            AddNode(nodes, new Entry("Root Entry", null, entries));

            // Small streams share the mini stream, which belongs to the root entry.
            using var mini = new MemoryStream();
            var miniFat = new List<uint>();
            foreach (var node in nodes.Where(n => n.Entry.Data is { Length: < MiniStreamCutoff }))
            {
                var data = node.Entry.Data!;
                node.Size = data.Length;
                node.Start = data.Length == 0 ? EndOfChain : Chain(miniFat, Count(data.Length, MiniSectorSize));
                mini.Write(data);
                Pad(mini, MiniSectorSize);
            }

            using var body = new MemoryStream();
            var fat = new List<uint>();
            uint Append(ReadOnlySpan<byte> data)
            {
                if (data.Length == 0) return EndOfChain;
                body.Write(data);
                Pad(body, SectorSize);
                return Chain(fat, Count(data.Length, SectorSize));
            }

            foreach (var node in nodes.Where(n => n.Entry.Data is { Length: >= MiniStreamCutoff }))
            {
                node.Size = node.Entry.Data!.Length;
                node.Start = Append(node.Entry.Data);
            }
            nodes[0].Size = mini.Length;
            nodes[0].Start = Append(mini.ToArray());
            int miniFatSectors = Count(miniFat.Count, IdsPerSector);
            uint miniFatStart = Append(Ids(miniFat, miniFatSectors));
            uint directoryStart = Append(Directory(nodes));

            // The allocation table also covers its own sectors and those of the table listing them.
            int dataSectors = fat.Count, fatSectors = 0, difatSectors = 0;
            while (true)
            {
                int neededFat = Count(dataSectors + fatSectors + difatSectors, IdsPerSector);
                int neededDifat = Count(Math.Max(0, neededFat - HeaderDifatCount), IdsPerSector - 1);
                if (neededFat == fatSectors && neededDifat == difatSectors) break;
                (fatSectors, difatSectors) = (neededFat, neededDifat);
            }
            fat.AddRange(Enumerable.Repeat(FatSector, fatSectors));
            fat.AddRange(Enumerable.Repeat(DifatSector, difatSectors));
            body.Write(Ids(fat, fatSectors));

            var fatPositions = Enumerable.Range(dataSectors, fatSectors).Select(i => (uint)i).ToList();
            uint firstDifat = (uint)(dataSectors + fatSectors);
            for (int i = 0; i < difatSectors; i++)
            {
                var ids = fatPositions.Skip(HeaderDifatCount + i * (IdsPerSector - 1)).Take(IdsPerSector - 1).ToList();
                while (ids.Count < IdsPerSector - 1) ids.Add(Free);
                ids.Add(i == difatSectors - 1 ? EndOfChain : firstDifat + (uint)i + 1);
                body.Write(Ids(ids, 1));
            }

            var header = new byte[SectorSize];
            void UInt16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(offset), value);
            void UInt32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(offset), value);
            Signature.CopyTo(header);
            UInt16(24, 0x3E);   // minor version
            UInt16(26, 3);      // major version
            UInt16(28, 0xFFFE); // byte order
            UInt16(30, 9);      // sector size, as a power of two
            UInt16(32, 6);      // mini sector size, as a power of two
            UInt32(44, (uint)fatSectors);
            UInt32(48, directoryStart);
            UInt32(56, MiniStreamCutoff);
            UInt32(60, miniFatStart);
            UInt32(64, (uint)miniFatSectors);
            UInt32(68, difatSectors == 0 ? EndOfChain : firstDifat);
            UInt32(72, (uint)difatSectors);
            for (int i = 0; i < HeaderDifatCount; i++) UInt32(76 + i * 4, i < fatSectors ? fatPositions[i] : Free);

            var file = new byte[SectorSize + body.Length];
            header.CopyTo(file, 0);
            body.GetBuffer().AsSpan(0, (int)body.Length).CopyTo(file.AsSpan(SectorSize));
            return file;
        }

        private static int Count(int length, int size) => (length + size - 1) / size;

        /// <summary>Append a chain of consecutive sectors to an allocation table and return its first sector.</summary>
        private static uint Chain(List<uint> table, int sectors)
        {
            uint start = (uint)table.Count;
            for (int i = 1; i < sectors; i++) table.Add(start + (uint)i);
            table.Add(EndOfChain);
            return start;
        }

        private static void Pad(MemoryStream stream, int size)
        {
            while (stream.Length % size != 0) stream.WriteByte(0);
        }

        private static byte[] Ids(List<uint> ids, int sectors)
        {
            var data = new byte[sectors * SectorSize];
            for (int i = 0; i < data.Length / 4; i++) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4), i < ids.Count ? ids[i] : Free);
            return data;
        }

        private static uint AddNode(List<Node> nodes, Entry entry)
        {
            uint id = (uint)nodes.Count;
            var node = new Node(entry);
            nodes.Add(node);
            // Siblings form a search tree ordered by the length of the name first.
            var children = entry.Children.OrderBy(c => c.Name.Length).ThenBy(c => c.Name.ToUpperInvariant(), StringComparer.Ordinal)
                .Select(c => AddNode(nodes, c)).ToArray();
            node.Child = Link(nodes, children, 0);
            return id;
        }

        /// <summary>
        /// Build a balanced red-black tree from sorted siblings. All levels but the last are full, so making an
        /// incomplete last level red gives every path the same number of black nodes.
        /// </summary>
        private static uint Link(List<Node> nodes, ReadOnlySpan<uint> sorted, int depth, int total = 0)
        {
            if (sorted.Length == 0) return Free;
            if (total == 0) total = sorted.Length;
            int middle = sorted.Length / 2;
            var node = nodes[(int)sorted[middle]];
            node.Red = depth == BitOperations.Log2((uint)total) && !BitOperations.IsPow2(total + 1);
            node.Left = Link(nodes, sorted[..middle], depth + 1, total);
            node.Right = Link(nodes, sorted[(middle + 1)..], depth + 1, total);
            return sorted[middle];
        }

        private static byte[] Directory(List<Node> nodes)
        {
            var data = new byte[Count(nodes.Count * EntrySize, SectorSize) * SectorSize];
            for (int i = 0; i < data.Length / EntrySize; i++)
            {
                var entry = data.AsSpan(i * EntrySize, EntrySize);
                var node = i < nodes.Count ? nodes[i] : null;
                if (node != null)
                {
                    int length = Encoding.Unicode.GetBytes(node.Entry.Name, entry);
                    BinaryPrimitives.WriteUInt16LittleEndian(entry[64..], (ushort)(length + 2));
                    entry[66] = (byte)(i == 0 ? 5 : node.Entry.Data != null ? 2 : 1); // root, stream or storage
                    entry[67] = (byte)(node.Red ? 0 : 1);
                }
                BinaryPrimitives.WriteUInt32LittleEndian(entry[68..], node?.Left ?? Free);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[72..], node?.Right ?? Free);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[76..], node?.Child ?? Free);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[116..], node?.Start ?? 0);
                BinaryPrimitives.WriteInt64LittleEndian(entry[120..], node?.Size ?? 0);
            }
            return data;
        }
    }
}
