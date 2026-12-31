using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>The older drawing part of a sheet, with the boxes of notes, form controls and signature lines.</summary>
    internal static class LegacyDrawing
    {
        public static readonly XNamespace V = "urn:schemas-microsoft-com:vml", O = "urn:schemas-microsoft-com:office:office", X = "urn:schemas-microsoft-com:office:excel";

        public static XDocument Load(VmlDrawingPart part)
        {
            using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
            return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        }

        public static void Store(VmlDrawingPart part, XDocument document)
        {
            using var stream = part.GetStream(FileMode.Create, FileAccess.Write);
            document.Save(stream, SaveOptions.DisableFormatting);
        }

        /// <summary>The part of the sheet, which is added if there is none. Store the document after changing it.</summary>
        public static (VmlDrawingPart part, XDocument document) Open(SheetContext sheet)
        {
            // Another part of the same kind may hold the pictures of headers and footers.
            if (sheet.Xml.GetFirstChild<S.LegacyDrawing>()?.Id?.Value is { } id)
            {
                var known = (VmlDrawingPart)sheet.Part.GetPartById(id);
                return (known, Load(known));
            }
            var part = sheet.Part.AddNewPart<VmlDrawingPart>();
            sheet.AddElement(new S.LegacyDrawing { Id = sheet.Part.GetIdOfPart(part) });
            int number = FreeBlock(sheet, sheet.Book.Sheets.ToList().IndexOf(sheet) + 1);
            return (part, new XDocument(new XElement("xml", new XAttribute(XNamespace.Xmlns + "v", V), new XAttribute(XNamespace.Xmlns + "o", O), new XAttribute(XNamespace.Xmlns + "x", X),
                new XElement(O + "shapelayout", new XAttribute(V + "ext", "edit"), new XElement(O + "idmap", new XAttribute(V + "ext", "edit"), new XAttribute("data", number))))));
        }

        private const string Prefix = "_x0000_s";
        public const int BlockSize = 1024;

        /// <summary>The number in the id of a shape, or 0.</summary>
        public static int NumberOf(string? id) => id?.StartsWith(Prefix, StringComparison.Ordinal) == true && int.TryParse(id[Prefix.Length..], out int number) ? number : 0;

        public static string IdOf(int number) => Prefix + number;

        /// <summary>The blocks of 1024 numbers a drawing uses. Excel mixes up form controls whose numbers occur on two sheets.</summary>
        public static List<int> BlocksOf(XElement root)
            => root.Descendants(O + "idmap").SelectMany(m => ((string?)m.Attribute("data") ?? "").Split(',')).Select(t => int.TryParse(t, out int b) ? b : 0).Where(b => b > 0).ToList();

        /// <summary>A block no sheet of the workbook uses.</summary>
        public static int FreeBlock(SheetContext sheet, int wanted = 1)
        {
            var used = sheet.Book.Sheets.SelectMany(s => s.Part.VmlDrawingParts).Where(HasContent).SelectMany(p => BlocksOf(Load(p).Root!)).ToHashSet();
            while (used.Contains(wanted)) wanted++;
            return wanted;
        }

        private static bool HasContent(VmlDrawingPart part)
        {
            using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
            return stream.Length > 0;
        }

        public static void SetBlocks(XElement root, IEnumerable<int> blocks)
        {
            var layout = root.Element(O + "shapelayout");
            if (layout == null) root.AddFirst(layout = new XElement(O + "shapelayout", new XAttribute(V + "ext", "edit")));
            var map = layout.Element(O + "idmap");
            if (map == null) layout.Add(map = new XElement(O + "idmap", new XAttribute(V + "ext", "edit")));
            map.SetAttributeValue("data", string.Join(",", blocks));
        }

        /// <summary>An unused id for a shape.</summary>
        public static string NextId(SheetContext sheet, XElement root) => IdOf(NextNumber(sheet, root, root.Elements(V + "shape").Select(s => NumberOf((string?)s.Attribute("id")))));

        public static int NextNumber(SheetContext sheet, XElement root, IEnumerable<int> used)
        {
            var blocks = BlocksOf(root);
            if (blocks.Count == 0) SetBlocks(root, blocks = [FreeBlock(sheet)]);
            var taken = used.ToList();
            int Next(int block) => taken.Where(n => n / BlockSize == block).Append(block * BlockSize).Max() + 1;
            int next = Next(blocks[^1]);
            if (next / BlockSize == blocks[^1]) return next;
            // The numbers up to the next block belong to other sheets.
            int added = blocks.Max();
            do added = FreeBlock(sheet, added + 1); while (Next(added) / BlockSize != added);
            SetBlocks(root, blocks.Append(added));
            return Next(added);
        }

        /// <summary>The cell and the place in it that lie this many pixels after the start of a cell.</summary>
        public static (int position, int offset) Reach(int position, int distance, Func<int, int> size, int last)
        {
            while (position < last && distance > size(position)) distance -= size(position++);
            return (position, distance);
        }
    }
}
