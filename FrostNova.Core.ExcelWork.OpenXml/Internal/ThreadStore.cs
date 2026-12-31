using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;
using T = DocumentFormat.OpenXml.Office2019.Excel.ThreadedComments;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Comments with replies. They have a part of their own, their authors are listed in the workbook, and every thread
    /// also has a note for programs that do not know threads.
    /// </summary>
    internal static class ThreadStore
    {
        private const int MaxLength = 32767;

        private static IEnumerable<T.ThreadedComment> All(SheetContext sheet) => sheet.Part.WorksheetThreadedCommentsParts.SelectMany(p => p.ThreadedComments?.Elements<T.ThreadedComment>() ?? []);

        public static IEnumerable<T.ThreadedComment> Roots(SheetContext sheet) => All(sheet).Where(c => c.ParentId?.Value == null);

        public static IEnumerable<T.ThreadedComment> Replies(SheetContext sheet, T.ThreadedComment root)
            => All(sheet).Where(c => c.ParentId?.Value != null && string.Equals(c.ParentId.Value, root.Id?.Value, StringComparison.OrdinalIgnoreCase));

        public static (int row, int column) PositionOf(T.ThreadedComment comment) => CellArea.Parse(comment.Ref!.Value!) is var a ? (a.Row1, a.Column1) : default;

        public static string TextOf(T.ThreadedComment comment) => comment.GetFirstChild<T.ThreadedCommentText>()?.Text ?? "";

        // The time is written in UTC without saying so.
        public static DateTimeOffset? TimeOf(T.ThreadedComment comment)
            => DateTimeOffset.TryParse(comment.DT?.InnerText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;

        private static string NewId() => Guid.NewGuid().ToString("B").ToUpperInvariant();

        #region people

        public static CommentPerson PersonOf(WorkbookContext book, string? id)
            => People(book).FirstOrDefault(p => string.Equals(p.Id?.Value, id, StringComparison.OrdinalIgnoreCase)) is { } person ? Describe(person) : new CommentPerson("");

        private static CommentPerson Describe(T.Person person) => new(person.DisplayName?.Value ?? "", person.UserId?.Value ?? "", person.ProviderId?.Value ?? "None");

        private static IEnumerable<T.Person> People(WorkbookContext book) => book.Part.WorkbookPersonParts.SelectMany(p => p.PersonList?.Elements<T.Person>() ?? []);

        private static string IdOf(WorkbookContext book, CommentPerson person)
        {
            if (person.UserId.Length == 0) person = person with { UserId = person.Name };
            if (People(book).FirstOrDefault(p => Describe(p) == person) is { Id.Value: { } known }) return known;
            var part = book.Part.WorkbookPersonParts.FirstOrDefault() ?? book.Part.AddNewPart<WorkbookPersonPart>();
            var id = NewId();
            (part.PersonList ??= new T.PersonList()).AppendChild(new T.Person { DisplayName = person.Name, Id = id, UserId = person.UserId, ProviderId = person.ProviderId });
            return id;
        }

        #endregion

        #region change

        private static void Check(string text, CommentPerson author)
        {
            ArgumentNullException.ThrowIfNull(author);
            if (author.Name.Length == 0) throw new ArgumentException("A comment needs the name of its author.", nameof(author));
            if (text.Length == 0) throw new ArgumentException("A comment needs a text.", nameof(text));
            if (text.Length > MaxLength) throw new ArgumentException("A comment holds at most 32,767 characters.", nameof(text));
        }

        private static List<T.Mention> Find(WorkbookContext book, string text, IEnumerable<CommentPerson>? mentions, bool mustStand)
        {
            var found = new List<(int at, int length, CommentPerson person)>();
            // Longer names first, as one name can start with another.
            foreach (var person in (mentions ?? []).Distinct().OrderByDescending(p => p.Name.Length))
            {
                bool any = false;
                var name = "@" + person.Name;
                for (int at = -1; person.Name.Length > 0 && (at = text.IndexOf(name, at + 1, StringComparison.Ordinal)) >= 0;)
                {
                    if (found.Any(f => at < f.at + f.length && f.at < at + name.Length)) continue;
                    found.Add((at, name.Length, person));
                    any = true;
                }
                if (!any && mustStand) throw new ArgumentException($"The text does not contain '{name}'.", nameof(mentions));
            }
            return found.OrderBy(f => f.at).Select(f => new T.Mention { MentionpersonId = IdOf(book, f.person), MentionId = NewId(), StartIndex = (uint)f.at, Length = (uint)f.length }).ToList();
        }

        private static void Write(T.ThreadedComment comment, string text, List<T.Mention> mentions)
        {
            comment.RemoveAllChildren<T.ThreadedCommentText>();
            comment.RemoveAllChildren<T.ThreadedCommentMentions>();
            if (mentions.Count > 0) comment.PrependChild(new T.ThreadedCommentMentions(mentions));
            comment.PrependChild(new T.ThreadedCommentText(text));
        }

        private static T.ThreadedComment Create(SheetContext sheet, int row, int column, string text, CommentPerson author, DateTimeOffset? time, IEnumerable<CommentPerson>? mentions)
        {
            text = text.Replace("\r\n", "\n");
            Check(text, author);
            var marks = Find(sheet.Book, text, mentions, mustStand: true);
            var comment = new T.ThreadedComment { Ref = new CellArea(row, column, row, column).ToString(), PersonId = IdOf(sheet.Book, author), Id = NewId() };
            comment.SetAttribute(new DocumentFormat.OpenXml.OpenXmlAttribute("dT", "", (time ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.ff", CultureInfo.InvariantCulture)));
            Write(comment, text, marks);
            return comment;
        }

        public static T.ThreadedComment Add(SheetContext sheet, int row, int column, string text, CommentPerson author, DateTimeOffset? time, IEnumerable<CommentPerson>? mentions)
        {
            if (CommentStore.Positions(sheet).Contains((row, column)) || Roots(sheet).Any(r => PositionOf(r) == (row, column)))
            {
                throw new InvalidOperationException($"Cell {new CellArea(row, column, row, column)} has a note or comment already. Reply to the comment, or remove it first.");
            }
            var comment = Create(sheet, row, column, text, author, time, mentions);
            var part = sheet.Part.WorksheetThreadedCommentsParts.FirstOrDefault() ?? sheet.Part.AddNewPart<WorksheetThreadedCommentsPart>();
            (part.ThreadedComments ??= new T.ThreadedComments()).AppendChild(comment);
            UpdateNote(sheet, comment);
            return comment;
        }

        public static T.ThreadedComment Reply(SheetContext sheet, T.ThreadedComment root, string text, CommentPerson author, DateTimeOffset? time, IEnumerable<CommentPerson>? mentions)
        {
            CheckExists(root);
            var (row, column) = PositionOf(root);
            var reply = Create(sheet, row, column, text, author, time, mentions);
            reply.ParentId = root.Id;
            (Replies(sheet, root).LastOrDefault() ?? root).InsertAfterSelf(reply);
            UpdateNote(sheet, root);
            return reply;
        }

        public static void SetText(SheetContext sheet, T.ThreadedComment comment, string text, IReadOnlyList<CommentPerson> mentions)
        {
            CheckExists(comment);
            text = text.Replace("\r\n", "\n");
            Check(text, "-");
            Write(comment, text, Find(sheet.Book, text, mentions, mustStand: false));
            UpdateNote(sheet, RootOf(sheet, comment));
        }

        private static void CheckExists(T.ThreadedComment comment)
        {
            if (comment.Parent == null) throw new InvalidOperationException("The comment was removed.");
        }

        private static T.ThreadedComment RootOf(SheetContext sheet, T.ThreadedComment comment)
            => comment.ParentId?.Value is { } id ? Roots(sheet).FirstOrDefault(r => string.Equals(r.Id?.Value, id, StringComparison.OrdinalIgnoreCase)) ?? comment : comment;

        public static void Remove(SheetContext sheet, T.ThreadedComment comment)
        {
            if (comment.Parent == null) return;
            var root = RootOf(sheet, comment);
            if (root != comment)
            {
                comment.Remove();
                UpdateNote(sheet, root);
                return;
            }
            // The note goes together with everything on the cell.
            var (row, column) = PositionOf(root);
            CommentStore.Remove(sheet, row, column);
            foreach (var part in Replies(sheet, root).Append(root).Where(c => c.Parent != null).ToList()) part.Remove();
        }

        private static void UpdateNote(SheetContext sheet, T.ThreadedComment root)
        {
            var (row, column) = PositionOf(root);
            bool isJapanese = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";
            var text = isJapanese
                ? "[スレッド化されたコメント]\n\n使用している Excel のバージョンでは、このスレッド化されたコメントを表示できますが、新しいバージョンの Excel でファイルを開いた場合はコメントに対する編集がすべて削除されます。詳細: https://go.microsoft.com/fwlink/?linkid=870924\n\nコメント:\n    "
                : "[Threaded comment]\n\nYour version of Excel allows you to read this threaded comment; however, any edits to it will get removed if the file is opened in a newer version of Excel. Learn more: https://go.microsoft.com/fwlink/?linkid=870924\n\nComment:\n    ";
            text += TextOf(root) + string.Concat(Replies(sheet, root).Select(r => (isJapanese ? "\n返信:\n    " : "\nReply:\n    ") + TextOf(r)));
            CommentStore.SetForThread(sheet, row, column, text.Length > MaxLength ? text[..MaxLength] : text, root.Id!.Value!);
        }

        #endregion

        /// <summary>
        /// The threads on a copied sheet are other ones than those of the original.
        /// </summary>
        /// <param name="source">The workbook the sheet comes from, if it is another one.</param>
        public static void Renew(SheetContext copy, WorkbookContext? source = null)
        {
            var comments = All(copy).ToList();
            if (comments.Count == 0) return;
            var ids = comments.Where(c => c.Id?.Value != null).Select(c => c.Id!.Value!).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(id => id, _ => NewId(), StringComparer.OrdinalIgnoreCase);
            foreach (var comment in comments)
            {
                if (comment.Id?.Value is { } id) comment.Id = ids[id];
                if (comment.ParentId?.Value is { } parent && ids.TryGetValue(parent, out var known)) comment.ParentId = known;
                foreach (var mention in comment.Descendants<T.Mention>())
                {
                    mention.MentionId = NewId();
                    if (source != null) mention.MentionpersonId = IdOf(copy.Book, PersonOf(source, mention.MentionpersonId?.Value));
                }
                if (source != null) comment.PersonId = IdOf(copy.Book, PersonOf(source, comment.PersonId?.Value));
            }
            CommentStore.RenameThreads(copy, ids);
        }
    }
}
