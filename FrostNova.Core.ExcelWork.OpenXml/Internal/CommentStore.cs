using System.Globalization;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Reads and writes the notes of cells. A note consists of its text in one part and of a box in a second part, which
    /// is written in an older drawing language and also holds form controls.
    /// </summary>
    internal static class CommentStore
    {
        private static readonly XNamespace V = LegacyDrawing.V, O = LegacyDrawing.O, X = LegacyDrawing.X;

        private static S.Comment? Find(SheetContext sheet, int row, int column)
            => sheet.Part.WorksheetCommentsPart?.Comments?.CommentList?.Elements<S.Comment>().FirstOrDefault(c => CellArea.Parse(c.Reference!.Value!) is { } a && (a.Row1, a.Column1) == (row, column));

        public static IEnumerable<(int row, int column)> Positions(SheetContext sheet)
            => (sheet.Part.WorksheetCommentsPart?.Comments?.CommentList?.Elements<S.Comment>() ?? []).Select(c => CellArea.Parse(c.Reference!.Value!)).Select(a => (a.Row1, a.Column1));

        public static CellComment? Get(SheetContext sheet, int row, int column)
        {
            if (Find(sheet, row, column) is not { } comment) return null;
            var author = sheet.Part.WorksheetCommentsPart!.Comments!.Authors?.Elements<S.Author>().ElementAtOrDefault((int)(comment.AuthorId?.Value ?? 0))?.Text ?? "";
            var text = comment.CommentText is { } t ? SharedStringStore.TextOf(t) : "";
            if (author.StartsWith("tc=", StringComparison.Ordinal))
            {
                // Threaded comments are kept in a part of their own; the note only says so.
                var threads = sheet.Part.WorksheetThreadedCommentsParts.SelectMany(p => p.RootElement!.ChildElements)
                    .Where(c => c.GetAttributes().Any(a => a.LocalName == "ref" && CellArea.TryParse(a.Value, out var at) && (at.Row1, at.Column1) == (row, column)));
                text = string.Join("\n", threads.Select(c => c.ChildElements.FirstOrDefault(e => e.LocalName == "text")?.InnerText));
                author = "";
            }
            return new CellComment(text, author);
        }

        public static void Set(SheetContext sheet, int row, int column, string text, string author, int? width, int? height, bool isVisible)
        {
            if (text.Length > 32767) throw new ArgumentException("A comment holds at most 32,767 characters.", nameof(text));
            Remove(sheet, row, column);
            text = text.Replace("\r\n", "\n");
            Insert(sheet, row, column, author, new S.CommentText(new S.Run(
                new S.RunProperties(new S.FontSize { Val = 9 }, new S.Color { Indexed = 81 }, new S.RunFont { Val = "MS P Gothic" }, new S.FontFamily { Val = 3 }),
                new S.Text(SharedStringStore.Encode(text)) { Space = SpaceProcessingModeValues.Preserve })));

            var metrics = FontMetrics.Of("MS PGothic");
            var lines = text.Split('\n').Select(l => l.EnumerateRunes().Sum(r => metrics.Width(r)) * 12).ToList();
            int boxWidth = width ?? (int)Math.Clamp(lines.Max() + 20, 108, 320);
            int boxHeight = height ?? (int)Math.Clamp(lines.Sum(l => Math.Max(1, Math.Ceiling(l / (boxWidth - 14)))) * 16 + 12, 50, 600);
            AddBox(sheet, row, column, boxWidth, boxHeight, isVisible);
        }

        private static S.Comment Insert(SheetContext sheet, int row, int column, string author, S.CommentText text)
        {
            var part = sheet.Part.WorksheetCommentsPart ?? sheet.Part.AddNewPart<WorksheetCommentsPart>();
            var comments = part.Comments ??= new S.Comments();
            var authors = comments.Authors ??= new S.Authors();
            var list = comments.CommentList ??= new S.CommentList();
            int id = authors.Elements<S.Author>().ToList().FindIndex(a => a.Text == author);
            if (id < 0)
            {
                id = authors.ChildElements.Count;
                authors.AppendChild(new S.Author(author));
            }
            var comment = new S.Comment(text)
            {
                Reference = new CellArea(row, column, row, column).ToString(),
                AuthorId = (uint)id,
                ShapeId = 0,
            };
            // Excel keeps notes in the order of their cells.
            var next = list.Elements<S.Comment>().FirstOrDefault(c => CellArea.Parse(c.Reference!.Value!) is var a && (a.Row1, a.Column1).CompareTo((row, column)) > 0);
            if (next == null) list.AppendChild(comment); else list.InsertBefore(comment, next);
            return comment;
        }

        #region threads

        private const string Revision = "http://schemas.microsoft.com/office/spreadsheetml/2014/revision";

        /// <summary>Write the note that stands for a thread where threads are not known. Its author is the id of the thread.</summary>
        public static void SetForThread(SheetContext sheet, int row, int column, string text, string id)
        {
            var content = new S.CommentText(new S.Text(SharedStringStore.Encode(text)) { Space = SpaceProcessingModeValues.Preserve });
            if (Find(sheet, row, column) is { } existing)
            {
                existing.CommentText = content;
                return;
            }
            var comment = Insert(sheet, row, column, "tc=" + id, content);
            var root = sheet.Part.WorksheetCommentsPart!.Comments!;
            var prefix = root.LookupPrefix(Revision);
            if (prefix == null) root.AddNamespaceDeclaration(prefix = "xr", Revision);
            var ignored = (root.MCAttributes ??= new MarkupCompatibilityAttributes()).Ignorable?.Value ?? "";
            if (!ignored.Split(' ').Contains(prefix)) root.MCAttributes.Ignorable = $"{ignored} {prefix}".Trim();
            comment.SetAttribute(new OpenXmlAttribute(prefix, "uid", Revision, id));
            AddBox(sheet, row, column, 144, 80, false);
        }

        /// <summary>Let the notes stand for threads whose ids have changed.</summary>
        public static void RenameThreads(SheetContext sheet, IReadOnlyDictionary<string, string> ids)
        {
            if (sheet.Part.WorksheetCommentsPart?.Comments is not { } comments) return;
            foreach (var author in comments.Descendants<S.Author>())
            {
                if (author.Text.StartsWith("tc=", StringComparison.Ordinal) && ids.TryGetValue(author.Text[3..], out var id)) author.Text = "tc=" + id;
            }
            foreach (var comment in comments.Descendants<S.Comment>())
            {
                var uid = comment.GetAttributes().FirstOrDefault(a => a.LocalName == "uid" && a.NamespaceUri == Revision);
                if (uid.Value is { } old && ids.TryGetValue(old, out var id)) comment.SetAttribute(new OpenXmlAttribute(uid.Prefix, "uid", Revision, id));
            }
        }

        #endregion

        public static void Remove(SheetContext sheet, int row, int column)
        {
            if (Find(sheet, row, column) is not { } comment) return;
            comment.Remove();
            foreach (var threaded in sheet.Part.WorksheetThreadedCommentsParts.SelectMany(p => p.RootElement!.ChildElements)
                .Where(c => c.GetAttributes().Any(a => a.LocalName == "ref" && CellArea.TryParse(a.Value, out var at) && (at.Row1, at.Column1) == (row, column))).ToList()) threaded.Remove();
            foreach (var part in sheet.Part.VmlDrawingParts)
            {
                var document = LegacyDrawing.Load(part);
                var boxes = document.Descendants(V + "shape").Where(s => s.Element(X + "ClientData") is { } data
                    && (string?)data.Attribute("ObjectType") == "Note" && (int?)data.Element(X + "Row") == row - 1 && (int?)data.Element(X + "Column") == column - 1).ToList();
                if (boxes.Count == 0) continue;
                boxes.Remove();
                LegacyDrawing.Store(part, document);
            }
        }

        private static void AddBox(SheetContext sheet, int row, int column, int width, int height, bool isVisible)
        {
            var (part, document) = LegacyDrawing.Open(sheet);
            var root = document.Root!;
            if (!root.Elements(V + "shapetype").Any(t => (string?)t.Attribute("id") == "_x0000_t202"))
            {
                root.Add(new XElement(V + "shapetype", new XAttribute("id", "_x0000_t202"), new XAttribute("coordsize", "21600,21600"), new XAttribute(O + "spt", 202), new XAttribute("path", "m,l,21600r21600,l21600,xe"),
                    new XElement(V + "stroke", new XAttribute("joinstyle", "miter")), new XElement(V + "path", new XAttribute("gradientshapeok", "t"), new XAttribute(O + "connecttype", "rect"))));
            }

            // To the right of the cell and a little higher, as Excel does it.
            int left = column + 1, top = Math.Max(1, row - 1), leftOffset = 15, topOffset = row == 1 ? 2 : 10;
            var (right, rightOffset) = LegacyDrawing.Reach(left, leftOffset + width, sheet.ColumnPixels, ExcelOperator.MAX_COLUMN);
            var (bottom, bottomOffset) = LegacyDrawing.Reach(top, topOffset + height, sheet.RowPixels, ExcelOperator.MAX_ROW_COUNT);
            var data = new XElement(X + "ClientData", new XAttribute("ObjectType", "Note"), new XElement(X + "MoveWithCells"), new XElement(X + "SizeWithCells"),
                new XElement(X + "Anchor", string.Join(", ", left - 1, leftOffset, top - 1, topOffset, right - 1, rightOffset, bottom - 1, bottomOffset)),
                new XElement(X + "AutoFill", "False"), new XElement(X + "Row", row - 1), new XElement(X + "Column", column - 1));
            if (isVisible) data.Add(new XElement(X + "Visible"));
            string points(int pixels) => (pixels * 0.75).ToString("0.##", CultureInfo.InvariantCulture) + "pt";
            root.Add(new XElement(V + "shape", new XAttribute("id", LegacyDrawing.NextId(sheet, root)), new XAttribute("type", "#_x0000_t202"),
                new XAttribute("style", $"position:absolute;margin-left:0;margin-top:0;width:{points(width)};height:{points(height)};z-index:1;visibility:{(isVisible ? "visible" : "hidden")}"),
                new XAttribute("fillcolor", "infoBackground [80]"), new XAttribute("strokecolor", "none [81]"), new XAttribute(O + "insetmode", "auto"),
                new XElement(V + "fill", new XAttribute("color2", "infoBackground [80]")), new XElement(V + "shadow", new XAttribute("color", "none [81]"), new XAttribute("obscured", "t")),
                new XElement(V + "path", new XAttribute(O + "connecttype", "none")),
                new XElement(V + "textbox", new XAttribute("style", "mso-direction-alt:auto"), new XElement("div", new XAttribute("style", "text-align:left"))), data));
            LegacyDrawing.Store(part, document);
        }
    }
}
