using System.Globalization;
using System.IO.Packaging;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;

namespace FrostNova.Core.ExcelWork.Internal.Signing
{
    /// <summary>Signature lines are pictures in the older drawing part of a sheet, next to the boxes of notes.</summary>
    internal static class SignatureLineStore
    {
        /// <param name="Width">In points, like the height.</param>
        internal sealed record Entry(Guid Id, SignatureLineOptions Options, int Row, int RowOffset, int Column, int ColumnOffset, double Width, double Height, bool IsPrinted);

        private static readonly XNamespace V = LegacyDrawing.V, O = LegacyDrawing.O, X = LegacyDrawing.X;

        private static IEnumerable<(XElement shape, XElement line, Guid id)> Shapes(XDocument document)
        {
            foreach (var line in document.Descendants(O + "signatureline"))
            {
                if (line.Parent is { } shape && Guid.TryParse((string?)line.Attribute("id"), out var id)) yield return (shape, line, id);
            }
        }

        private static SignatureLineOptions OptionsOf(XElement line)
        {
            // Other programs leave out the prefix.
            string text(string name) => (string?)line.Attribute(O + name) ?? (string?)line.Attribute(name) ?? "";
            bool isOn(string name, bool otherwise) => text(name) is { Length: > 0 } t ? t is "t" or "true" or "1" : otherwise;
            return new SignatureLineOptions
            {
                SignerName = text("suggestedsigner"), SignerTitle = text("suggestedsigner2"), SignerEmail = text("suggestedsigneremail"), Instructions = text("signinginstructions"),
                AllowsComments = isOn("allowcomments", false), ShowsDate = isOn("showsigndate", true),
            };
        }

        private static (double width, double height) SizeOf(XElement shape)
        {
            double of(string name, double otherwise)
            {
                foreach (var part in ((string?)shape.Attribute("style") ?? "").Split(';'))
                {
                    var pair = part.Split(':');
                    if (pair.Length != 2 || pair[0].Trim() != name) continue;
                    var value = pair[1].Trim();
                    var (unit, points) = new[] { ("pt", 1.0), ("px", 0.75), ("in", 72.0), ("cm", 72 / 2.54), ("mm", 72 / 25.4) }.FirstOrDefault(u => value.EndsWith(u.Item1, StringComparison.Ordinal));
                    if (unit != null && double.TryParse(value[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) return n * points;
                }
                return otherwise;
            }
            return (of("width", 192), of("height", 96));
        }

        public static IEnumerable<Entry> All(SheetContext sheet)
        {
            foreach (var part in sheet.Part.VmlDrawingParts)
            {
                foreach (var (shape, line, id) in Shapes(LegacyDrawing.Load(part)).ToList())
                {
                    var data = shape.Element(X + "ClientData");
                    var anchor = data?.Element(X + "Anchor")?.Value.Split(',').Select(s => int.TryParse(s, out int n) ? Math.Max(0, n) : 0).ToArray();
                    if (anchor is not { Length: 8 }) anchor = new int[8];
                    var (width, height) = SizeOf(shape);
                    yield return new Entry(id, OptionsOf(line), anchor[2] + 1, anchor[3], anchor[0] + 1, anchor[1], width, height, !string.Equals(data?.Element(X + "PrintObject")?.Value.Trim(), "False", StringComparison.OrdinalIgnoreCase));
                }
            }
        }

        public static Entry Add(SheetContext sheet, int row, int column, int width, int height, SignatureLineOptions options)
        {
            var id = Guid.NewGuid();
            var (part, document) = LegacyDrawing.Open(sheet);
            var root = document.Root!;
            if (!root.Elements(V + "shapetype").Any(t => (string?)t.Attribute("id") == "_x0000_t75"))
            {
                root.Add(new XElement(V + "shapetype", new XAttribute("id", "_x0000_t75"), new XAttribute("coordsize", "21600,21600"), new XAttribute(O + "spt", 75), new XAttribute(O + "preferrelative", "t"), new XAttribute("path", "m@4@5l@4@11@9@11@9@5xe"), new XAttribute("filled", "f"), new XAttribute("stroked", "f"),
                    new XElement(V + "stroke", new XAttribute("joinstyle", "miter")),
                    new XElement(V + "formulas", new[] { "if lineDrawn pixelLineWidth 0", "sum @0 1 0", "sum 0 0 @1", "prod @2 1 2", "prod @3 21600 pixelWidth", "prod @3 21600 pixelHeight", "sum @0 0 1", "prod @6 1 2", "prod @7 21600 pixelWidth", "sum @8 21600 0", "prod @7 21600 pixelHeight", "sum @10 21600 0" }
                        .Select(f => new XElement(V + "f", new XAttribute("eqn", f)))),
                    new XElement(V + "path", new XAttribute(O + "extrusionok", "f"), new XAttribute("gradientshapeok", "t"), new XAttribute(O + "connecttype", "rect")),
                    new XElement(O + "lock", new XAttribute(V + "ext", "edit"), new XAttribute("aspectratio", "t"))));
            }
            var image = part.AddImagePart(ImagePartType.Png);
            using (var stream = new MemoryStream(SignatureLinePainter.ToPng(new SignatureLinePainter.Content(options), width * 0.75, height * 0.75))) image.FeedData(stream);

            var (right, rightOffset) = LegacyDrawing.Reach(column, width, sheet.ColumnPixels, ExcelOperator.MAX_COLUMN);
            var (bottom, bottomOffset) = LegacyDrawing.Reach(row, height, sheet.RowPixels, ExcelOperator.MAX_ROW_COUNT);
            var line = new XElement(O + "signatureline", new XAttribute(V + "ext", "edit"), new XAttribute("id", id.ToString("B").ToUpperInvariant()), new XAttribute("provid", Guid.Empty.ToString("B")));
            void Note(string name, string text) { if (text.Length > 0) line.Add(new XAttribute(O + name, text)); }
            Note("suggestedsigner", options.SignerName);
            Note("suggestedsigner2", options.SignerTitle);
            Note("suggestedsigneremail", options.SignerEmail);
            Note("signinginstructions", options.Instructions);
            if (options.AllowsComments) line.Add(new XAttribute("allowcomments", "t"));
            if (!options.ShowsDate) line.Add(new XAttribute("showsigndate", "f"));
            if (options.Instructions.Length > 0) line.Add(new XAttribute("signinginstructionsset", "t"));
            line.Add(new XAttribute("issignatureline", "t"));
            // As "Pict", Excel would ignore the size.
            root.Add(new XElement(V + "shape", new XAttribute("id", LegacyDrawing.NextId(sheet, root)), new XAttribute("type", "#_x0000_t75"), new XAttribute("alt", "Signature line"),
                new XAttribute("style", FormattableString.Invariant($"position:absolute;margin-left:0;margin-top:0;width:{width * 0.75:0.##}pt;height:{height * 0.75:0.##}pt;z-index:1")),
                new XElement(V + "imagedata", new XAttribute(O + "relid", part.GetIdOfPart(image)), new XAttribute(O + "title", "")),
                new XElement(O + "lock", new XAttribute(V + "ext", "edit"), new[] { "ungrouping", "rotation", "cropping", "verticies", "text", "grouping" }.Select(n => new XAttribute(n, "t"))),
                line,
                new XElement(X + "ClientData", new XAttribute("ObjectType", "Pict"), new XElement(X + "SizeWithCells"),
                    new XElement(X + "Anchor", string.Join(", ", column - 1, 0, row - 1, 0, right - 1, rightOffset, bottom - 1, bottomOffset)), new XElement(X + "CF", "Bitmap"), new XElement(X + "AutoPict"))));
            LegacyDrawing.Store(part, document);
            return new Entry(id, options, row, 0, column, 0, width * 0.75, height * 0.75, true);
        }

        public static void Remove(SheetContext sheet, Guid id)
        {
            foreach (var part in sheet.Part.VmlDrawingParts)
            {
                var document = LegacyDrawing.Load(part);
                var found = Shapes(document).Where(s => s.id == id).ToList();
                if (found.Count == 0) continue;
                foreach (var (shape, _, _) in found)
                {
                    var image = (string?)shape.Element(V + "imagedata")?.Attribute(O + "relid");
                    shape.Remove();
                    if (image != null && !document.Descendants(V + "imagedata").Any(i => (string?)i.Attribute(O + "relid") == image)) part.DeletePart(image);
                }
                LegacyDrawing.Store(part, document);
            }
        }

        /// <summary>The lines on a copied sheet are other ones: signing one must not sign both.</summary>
        public static void Renew(SheetContext copy)
        {
            foreach (var part in copy.Part.VmlDrawingParts)
            {
                var document = LegacyDrawing.Load(part);
                var lines = Shapes(document).ToList();
                foreach (var (_, line, _) in lines) line.SetAttributeValue("id", Guid.NewGuid().ToString("B").ToUpperInvariant());
                if (lines.Count > 0) LegacyDrawing.Store(part, document);
            }
        }

        /// <summary>Find a line in a saved file.</summary>
        public static (SignatureLineOptions options, double width, double height)? Find(Package package, Guid id)
        {
            foreach (var part in package.GetParts().Where(p => p.ContentType == "application/vnd.openxmlformats-officedocument.vmlDrawing"))
            {
                using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
                foreach (var (shape, line, known) in Shapes(XDocument.Load(stream)))
                {
                    if (known == id) return (OptionsOf(line), SizeOf(shape).width, SizeOf(shape).height);
                }
            }
            return null;
        }
    }
}
