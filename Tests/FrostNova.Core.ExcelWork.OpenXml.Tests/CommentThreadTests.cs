namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Comments with replies. The files were also opened in Excel.</summary>
public sealed class CommentThreadTests : IDisposable
{
    private static readonly DateTimeOffset Time = new(2026, 4, 1, 9, 30, 15, 120, TimeSpan.FromHours(9));
    private static readonly CommentPerson Hanako = new("佐藤 花子", "S::hanako@example.com::1", "AD");

    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    private ExcelOperator Reopen() => new(_file.Path);

    [Fact]
    public void Thread_IsStoredWithEverything()
    {
        _file.EditReport(sheet =>
        {
            var thread = sheet.GetRange("B4").AddCommentThread("Line 1\r\nline 2 & <x> @佐藤 花子", "Taro", Time, [Hanako]);
            thread.Reply("Done", Hanako, Time.AddHours(1));
            thread.IsResolved = true;
            sheet.GetRange("A2").AddCommentThread("Earlier cell", "Taro");
            Assert.Throws<InvalidOperationException>(() => sheet.GetRange("B4").AddCommentThread("again", "Taro"));
        });
        using var excel = Reopen();
        var sheet = excel.GetSheet("Report");
        Assert.Equal(["A2", "B4"], sheet.GetCommentThreads().Select(t => t.Cell.Address));
        var thread = sheet.GetRange("B4").CommentThread!;
        Assert.True(thread.IsResolved);
        Assert.False(sheet.GetRange("A2").CommentThread!.IsResolved);
        Assert.Equal([("Line 1\nline 2 & <x> @佐藤 花子", new CommentPerson("Taro", "Taro"), Time, false), ("Done", Hanako, Time.AddHours(1), true)],
            thread.Comments.Select(c => (c.Text, c.Author, c.Time!.Value, c.IsReply)));
        Assert.Equal([Hanako], thread.Comments[0].Mentions);
        // Programs without threads get a note, which is not taken for one here.
        Assert.Contains("Done", sheet.GetRange("B4").Comment!.Text);
        Assert.Null(sheet.GetRange("C9").CommentThread);
        // Each person is listed once.
        Assert.Equal(2, excel.Document.WorkbookPart!.WorkbookPersonParts.Single().PersonList!.ChildElements.Count);
    }

    [Fact]
    public void Threads_CanBeChanged()
    {
        _file.EditReport(sheet =>
        {
            var thread = sheet.GetRange("B4").AddCommentThread("@Taro and @Taro Ito", "Jiro", mentions: ["Taro", "Taro Ito"]);
            Assert.Equal(["Taro", "Taro Ito"], thread.Comments[0].Mentions.Select(m => m.Name));
            thread.Comments[0].Text = "only @Taro Ito";
            Assert.Equal(["Taro Ito"], thread.Comments[0].Mentions.Select(m => m.Name));
            thread.Reply("one", "A");
            var second = thread.Reply("two", "B");
            thread.Reply("three", "C");
            second.Remove();
            sheet.GetRange("C4").AddCommentThread("gone", "A").Remove();
            sheet.GetRange("D4").AddCommentThread("gone too", "A").Reply("x", "B");
            sheet.GetRange("D4").RemoveComment();
            sheet.GetRange("E4").AddCommentThread("replaced", "A");
            sheet.GetRange("E4").SetComment("a note");
        });
        using var excel = Reopen();
        var sheet = excel.GetSheet("Report");
        var thread = Assert.Single(sheet.GetCommentThreads());
        Assert.Equal(["only @Taro Ito", "one", "three"], thread.Comments.Select(c => c.Text));
        Assert.Equal("a note", sheet.GetRange("E4").Comment!.Text);
        Assert.Null(sheet.GetRange("C4").Comment);
        Assert.Throws<InvalidOperationException>(() => sheet.GetRange("E4").AddCommentThread("x", "A"));
    }

    [Fact]
    public void WrongText_IsRejectedAndChangesNothing()
    {
        using var excel = Reopen();
        var cell = excel.GetSheet("Report").GetRange("B4");
        Assert.Throws<ArgumentException>(() => cell.AddCommentThread("", "A"));
        Assert.Throws<ArgumentException>(() => cell.AddCommentThread("text", ""));
        Assert.Throws<ArgumentException>(() => cell.AddCommentThread(new string('x', 32768), "A"));
        Assert.Throws<ArgumentException>(() => cell.AddCommentThread("no name", "A", mentions: ["Taro"]));
        Assert.Null(cell.CommentThread);
        Assert.Empty(excel.Document.WorkbookPart!.WorkbookPersonParts);
        var thread = cell.AddCommentThread("text", "A");
        thread.Remove();
        Assert.Throws<InvalidOperationException>(() => thread.Reply("late", "A"));
    }

    [Fact]
    public void Threads_FollowRowsAndCopies()
    {
        _file.Edit(excel =>
        {
            var sheet = excel.GetSheet("Report");
            sheet.GetRange("B30").AddCommentThread("stays", "Taro").Reply("reply", Hanako);
            sheet.GetRange("B31").AddCommentThread("deleted", "Taro");
            sheet.InsertRow(5, 2);
            sheet.DeleteRow(33);
            excel.CopySheet("Report").Name = "Copy";
            Assert.Single(excel.GetSheet("Copy").GetCommentThreads()).Reply("only here", "Jiro");
        });
        using var excel = Reopen();
        var original = Assert.Single(excel.GetSheet("Report").GetCommentThreads());
        var copy = Assert.Single(excel.GetSheet("Copy").GetCommentThreads());
        Assert.Equal(("B32", "B32"), (original.Cell.Address, copy.Cell.Address));
        Assert.Equal(["stays", "reply"], original.Comments.Select(c => c.Text));
        Assert.Equal(["stays", "reply", "only here"], copy.Comments.Select(c => c.Text));
        // Every comment of the workbook has an id of its own, which the note repeats.
        var ids = excel.Document.WorkbookPart!.WorksheetParts.SelectMany(p => p.WorksheetThreadedCommentsParts).SelectMany(p => p.ThreadedComments!.ChildElements).Select(c => c.GetAttribute("id", "").Value).ToList();
        Assert.Equal(5, ids.Distinct().Count());
        Assert.All(excel.Document.WorkbookPart!.WorksheetParts.Where(p => p.WorksheetCommentsPart != null), p => Assert.Contains(p.WorksheetCommentsPart!.Comments!.Authors!.ChildElements, a => ids.Contains(a.InnerText.Replace("tc=", ""))));
    }

    [Fact]
    public void People_ComeAlongToOtherWorkbooks()
    {
        using var source = new ExcelOperator();
        source.Open();
        source.GetSheet(1).GetRange("A1").AddCommentThread("@Taro look", Hanako, mentions: ["Taro"]);
        using var target = new ExcelOperator();
        target.Open();
        target.GetSheet(1).GetRange("A1").AddCommentThread("own", "Taro");
        var comment = target.AddSheet(source.GetSheet(1)).GetRange("A1").CommentThread!.Comments[0];
        Assert.Equal((Hanako, "Taro"), (comment.Author, comment.Mentions[0].Name));
        Assert.Equal(2, target.Document.WorkbookPart!.WorkbookPersonParts.Single().PersonList!.ChildElements.Count);
    }
}
