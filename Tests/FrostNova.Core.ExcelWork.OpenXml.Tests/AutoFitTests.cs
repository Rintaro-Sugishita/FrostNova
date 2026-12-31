using DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Columns and rows are fitted to the text as displayed.</summary>
public sealed class AutoFitTests : IDisposable
{
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    private const string LongText = "これは折り返して表示する長めの日本語の文章です。複数の行に分かれます。";

    private static double Width(object value, Action<Range>? style = null)
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        sheet.SetValue("B2", value);
        style?.Invoke(sheet.GetRange("B2"));
        sheet.AutoFit(2);
        return sheet.GetColumnWidth(2);
    }

    /// <summary>Turn on wrapping, for which the library has no function of its own.</summary>
    private static void Wrap(ExcelOperator excel, Sheet sheet, string address)
    {
        sheet.GetRange(address).SetVerticalContentAlignment(VerticalAlignment.Top);
        var cell = sheet.WorksheetPart.Worksheet!.Descendants<Cell>().Single(c => c.CellReference == address);
        var format = excel.Document.WorkbookPart!.WorkbookStylesPart!.Stylesheet!.CellFormats!.Elements<CellFormat>().ElementAt((int)cell.StyleIndex!.Value);
        format.Alignment!.WrapText = true;
        format.Alignment.TextRotation = null; // the title of the template is rotated
    }

    [Fact]
    public void AutoFit_UsesDisplayedText()
    {
        var date = new DateTime(2026, 12, 24, 8, 30, 0);
        Assert.True(Width(date, r => r.SetFormat("m/d")) < Width(date, r => r.SetFormat("yyyy/m/d")));
        Assert.True(Width(date, r => r.SetFormat("yyyy/m/d")) < Width(date));
        Assert.True(Width(1234567, r => r.SetFormat("#,##0")) > Width(1234567));
        Assert.True(Width(0.5, r => r.SetFormat("0.000%")) > Width(0.5));
        Assert.InRange(Width(0.1 + 0.2, r => r.SetFormat("0.0")), 1, 6);
        Assert.InRange(Width(1.0 / 3), 10, 15);
    }

    [Fact]
    public void AutoFit_UsesFont()
    {
        double normal = Width("Total amount");
        Assert.True(Width("Total amount", r => r.SetBold(true)) > normal);
        Assert.InRange(Width("Total amount", r => r.SetFontSize(22)) / normal, 1.7, 2.2);
        Assert.True(Width("漢字漢字") > Width("abcd") * 1.5);
        Assert.Equal(255, Width(new string('W', 2000)));
    }

    /// <summary>A formula is calculated before its result is measured.</summary>
    [Fact]
    public void AutoFit_CalculatesFormulas()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        sheet.GetRange("A1").SetFormula("REPT(\"W\",B1)");
        sheet.SetValue("B1", 5);
        sheet.AutoFit(1);
        double few = sheet.GetColumnWidth(1);
        sheet.SetValue("B1", 30);
        sheet.AutoFit(1);
        Assert.True(sheet.GetColumnWidth(1) > few * 4);
    }

    /// <summary>The merged title does not widen its first column, and other columns stay as they are.</summary>
    [Fact]
    public void AutoFit_IgnoresMergedCellsAndOtherColumns()
    {
        double before = 0, after = 0, other = 0;
        _file.EditReport(s =>
        {
            s.AutoFit(1);
            before = s.GetColumnWidth(1);
            other = s.GetColumnWidth(2);
            s.SetValue("A1", LongText);
            s.AutoFit(1);
            after = s.GetColumnWidth(1);
            Assert.Equal(other, s.GetColumnWidth(2));
        });
        Assert.Equal(before, after);
    }

    [Fact]
    public void AutoFitRow_FollowsWrappingAndFontSize()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        for (int r = 1; r <= 5; r++) sheet.SetValue(r, 1, r == 4 ? "a\nb\nc" : LongText);
        foreach (var cell in new[] { "A1", "A4" }) Wrap(excel, sheet, cell);
        sheet.GetRange("A3").SetFontSize(24);
        sheet.SetRowHeight(5, 90);

        sheet.SetColumnWidth(1, 20);
        sheet.AutoFitRow();
        double narrow = sheet.GetRowHeight(1), standard = sheet.GetRowHeight(2);
        Assert.InRange(narrow / standard, 3, 6);
        Assert.InRange(sheet.GetRowHeight(3), 26, 45);
        Assert.InRange(sheet.GetRowHeight(4) / standard, 2, 3.5);
        Assert.Equal(standard, sheet.GetRowHeight(5));

        sheet.SetColumnWidth(1, 40);
        sheet.AutoFitRow(1);
        Assert.True(sheet.GetRowHeight(1) < narrow);
    }

    /// <summary>Text wrapped in cells merged across columns uses their whole width.</summary>
    [Fact]
    public void AutoFitRow_CountsCellsMergedInOneRow()
    {
        double single = 0, merged = 0;
        _file.Edit(excel =>
        {
            var s = excel.GetSheet("Report");
            s.SetValue("A1", LongText);
            Wrap(excel, s, "A1");
            s.AutoFitRow(1);
            merged = s.GetRowHeight(1);
            var merges = s.WorksheetPart.Worksheet!.GetFirstChild<MergeCells>()!;
            var title = merges.Elements<MergeCell>().Single(m => m.Reference == "A1:D1");
            title.Remove();
            s.AutoFitRow(1);
            single = s.GetRowHeight(1);
            merges.PrependChild(title);
            s.AutoFitRow(1);
        });
        Assert.True(merged > 20, $"{merged}");
        Assert.True(single > merged * 1.5, $"{single} {merged}");
        Assert.Equal("1", (string?)_file.Xml("xl/worksheets/sheet1.xml").All("row").First().Attribute("customHeight"));
    }
}
