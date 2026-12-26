using FrostNova.Core.ExcelWork.Internal;
using T = DocumentFormat.OpenXml.Office2019.Excel.ThreadedComments;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>Someone who writes comments or is mentioned in them. A string stands for a person without an account.</summary>
    /// <param name="UserId">The id of the account at the provider. The name when empty.</param>
    /// <param name="ProviderId">Where the account is, as Excel writes it: "AD" for Microsoft Entra ID, "Windows Live", or "None".</param>
    public sealed record CommentPerson(string Name, string UserId = "", string ProviderId = "None")
    {
        public static implicit operator CommentPerson(string name) => new(name);
    }

    /// <summary>A comment with its replies, which Excel shows beside the sheet. Notes are something else; see <see cref="Range.Comment"/>.</summary>
    public sealed class CommentThread
    {
        private readonly SheetContext _sheet;
        private readonly T.ThreadedComment _root;

        internal CommentThread(SheetContext sheet, T.ThreadedComment root) => (_sheet, _root) = (sheet, root);

        /// <summary>The cell the thread belongs to.</summary>
        public Range Cell
        {
            get
            {
                var (row, column) = ThreadStore.PositionOf(_root);
                return new Range(_sheet, row, column, row, column);
            }
        }

        /// <summary>The first comment and the replies to it.</summary>
        public IReadOnlyList<ThreadComment> Comments => ThreadStore.Replies(_sheet, _root).Prepend(_root).Select(c => new ThreadComment(_sheet, c)).ToList();

        /// <summary>Whether the discussion is over. Excel shows it in gray then and accepts replies only after reopening it.</summary>
        public bool IsResolved
        {
            get => _root.Done?.Value == true;
            set => _root.Done = value ? true : null;
        }

        /// <summary>Add a reply at the end.</summary>
        /// <param name="time">Now when null.</param>
        /// <param name="mentions">People whose names stand in the text after an @. Excel marks them; it sends no mail for a saved file.</param>
        public ThreadComment Reply(string text, CommentPerson author, DateTimeOffset? time = null, IEnumerable<CommentPerson>? mentions = null)
            => new(_sheet, ThreadStore.Reply(_sheet, _root, text, author, time, mentions));

        /// <summary>Remove the comment with all replies.</summary>
        public void Remove() => ThreadStore.Remove(_sheet, _root);
    }

    /// <summary>One comment or reply of a thread.</summary>
    public sealed class ThreadComment
    {
        private readonly SheetContext _sheet;
        private readonly T.ThreadedComment _comment;

        internal ThreadComment(SheetContext sheet, T.ThreadedComment comment) => (_sheet, _comment) = (sheet, comment);

        /// <summary>Setting the text keeps the mentions whose names still stand in it.</summary>
        public string Text
        {
            get => ThreadStore.TextOf(_comment);
            set => ThreadStore.SetText(_sheet, _comment, value, Mentions);
        }

        public CommentPerson Author => ThreadStore.PersonOf(_sheet.Book, _comment.PersonId?.Value);

        public DateTimeOffset? Time => ThreadStore.TimeOf(_comment);

        public IReadOnlyList<CommentPerson> Mentions => _comment.Descendants<T.Mention>().Select(m => ThreadStore.PersonOf(_sheet.Book, m.MentionpersonId?.Value)).ToList();

        public bool IsReply => _comment.ParentId?.Value != null;

        /// <summary>Remove the reply. Removing the first comment removes the whole thread.</summary>
        public void Remove() => ThreadStore.Remove(_sheet, _comment);
    }

    public partial class Sheet
    {
        /// <summary>All comment threads of the sheet, in the order of their cells.</summary>
        public IReadOnlyList<CommentThread> GetCommentThreads() => ThreadStore.Roots(_sheet).OrderBy(ThreadStore.PositionOf).Select(r => new CommentThread(_sheet, r)).ToList();
    }

    public partial class Range
    {
        /// <summary>The comment thread of the first cell, or null.</summary>
        public CommentThread? CommentThread => ThreadStore.Roots(_sheet).FirstOrDefault(r => ThreadStore.PositionOf(r) == (Row, Column)) is { } root ? new CommentThread(_sheet, root) : null;

        /// <summary>
        /// Start a comment thread on the first cell. A cell has either a note or a thread; if there is one already, this throws
        /// and changes nothing.
        /// </summary>
        /// <param name="time">Now when null.</param>
        /// <param name="mentions">People whose names stand in the text after an @. Excel marks them; it sends no mail for a saved file.</param>
        public CommentThread AddCommentThread(string text, CommentPerson author, DateTimeOffset? time = null, IEnumerable<CommentPerson>? mentions = null)
            => new(_sheet, ThreadStore.Add(_sheet, Row, Column, text, author, time, mentions));
    }
}
