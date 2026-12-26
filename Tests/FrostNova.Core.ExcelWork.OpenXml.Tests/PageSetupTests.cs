using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

public class PageSetupTests
{
    [Fact]
    public void Settings_SurviveSaving()
    {
        using var file = new TemplateFile();
        file.EditReport(s =>
        {
            var p = s.PageSetup;
            p.PrintArea = "A1:H40, J1:K5";
            p.TitleRows = "1:3";
            p.TitleColumns = "A";
            p.Orientation = PageOrientation.Landscape;
            p.PaperSize = PaperSize.A3;
            p.Scale = 85;
            p.FirstPageNumber = 3;
            p.SetMargins(1.5, 1, 2, 2.5);
            p.IsCenteredHorizontally = p.PrintsGridLines = p.IsBlackAndWhite = true;
        });
        using var x = new ExcelOperator(file.Path);
        var r = x.GetSheet("Report").PageSetup;
        Assert.Equal(("A1:H40,J1:K5", "1:3", "A:A"), (r.PrintArea, r.TitleRows, r.TitleColumns));
        Assert.Equal((PageOrientation.Landscape, PaperSize.A3, 85, 3), (r.Orientation, r.PaperSize, r.Scale, r.FirstPageNumber));
        Assert.Equal((1.5, 1.0, 2.0, 2.5), (r.TopMargin, r.BottomMargin, r.LeftMargin, r.RightMargin));
        Assert.True(r is { IsCenteredHorizontally: true, IsCenteredVertically: false, PrintsGridLines: true, PrintsHeadings: false, IsBlackAndWhite: true, IsFitToPages: false });
    }

    [Fact]
    public void Settings_CanBeRemoved()
    {
        using var file = new TemplateFile();
        file.EditReport(s =>
        {
            var p = s.PageSetup;
            (p.PrintArea, p.TitleRows, p.TitleColumns) = ("A1:B2", "1", "A:B");
            p.TitleRows = null;
            Assert.Equal("A:B", p.TitleColumns);
            (p.PrintArea, p.TitleColumns) = (null, null);
            Assert.Null(p.PrintArea);
            Assert.Null(p.TitleColumns);
            p.Header.Set("a", "b", "c");
            p.Header.Set();
            Assert.Equal("", p.Header.Center);
        });
    }

    [Fact]
    public void PrintArea_FollowsRowsAndNames()
    {
        using var file = new TemplateFile();
        file.EditReport(s =>
        {
            s.PageSetup.PrintArea = "A1:H40";
            s.PageSetup.TitleRows = "2:3";
            s.PageSetup.ClearBreaks();
            s.PageSetup.AddRowBreak(20);
            s.InsertRow(1, 2);
            s.Name = "It's new";
            Assert.Equal("A3:H42", s.PageSetup.PrintArea);
            Assert.Equal("4:5", s.PageSetup.TitleRows);
            Assert.Equal([22], s.PageSetup.RowBreaks);
        });
    }

    [Theory]
    [InlineData("A1:")]
    [InlineData("Other!A1")]
    [InlineData("A1;B2")]
    public void PrintArea_RefusesOtherTexts(string address)
    {
        using var x = new ExcelOperator();
        x.Open();
        Assert.Throws<ArgumentException>(() => x.GetSheet(1).PageSetup.PrintArea = address);
        Assert.Throws<ArgumentException>(() => x.GetSheet(1).PageSetup.TitleRows = "A:B");
    }

    [Fact]
    public void FitToPages_AndScale_ReplaceEachOther()
    {
        using var file = new TemplateFile();
        file.EditReport(s =>
        {
            s.PageSetup.FitToPages(1, null);
            Assert.True(s.PageSetup.IsFitToPages);
        });
        using (var document = SpreadsheetDocument.Open(file.Path, false))
        {
            var setup = document.WorkbookPart!.WorksheetParts.Select(p => p.Worksheet!.GetFirstChild<DocumentFormat.OpenXml.Spreadsheet.PageSetup>()).Single(p => p?.FitToHeight?.Value == 0);
            Assert.Equal(1u, setup!.FitToWidth!.Value);
        }
        file.EditReport(s =>
        {
            s.PageSetup.Scale = 70;
            Assert.False(s.PageSetup.IsFitToPages);
        });
    }

    [Fact]
    public void HeaderAndFooter_HaveThreeSections()
    {
        using var file = new TemplateFile();
        file.EditReport(s =>
        {
            var p = s.PageSetup;
            p.Header.Set("左", "&\"ＭＳ ゴシック,太字\"&14" + HeaderFooter.Escape("R&D") + " <報告>", HeaderFooter.Date);
            p.Footer.Center = $"{HeaderFooter.PageNumber} / {HeaderFooter.PageCount}\nページ";
            p.FirstPageHeader.Center = "表紙";
            p.EvenPageFooter.Right = "偶数";
        });
        file.EditReport(s =>
        {
            var p = s.PageSetup;
            Assert.Equal(("左", "&\"ＭＳ ゴシック,太字\"&14R&&D <報告>", "&D"), (p.Header.Left, p.Header.Center, p.Header.Right));
            Assert.Equal("&P / &N\nページ", p.Footer.Center);
            Assert.True(p.IsFirstPageDifferent && p.IsEvenPageDifferent);
            // One section does not disturb the others.
            p.Header.Left = "";
            Assert.Equal(("", "&D", "表紙", "偶数"), (p.Header.Left, p.Header.Right, p.FirstPageHeader.Center, p.EvenPageFooter.Right));
        });
    }

    [Fact]
    public void Header_ReadsUnusualTexts()
    {
        using var x = new ExcelOperator();
        x.Open();
        var sheet = x.GetSheet(1);
        sheet.WorksheetPart.Worksheet!.AppendChild(new DocumentFormat.OpenXml.Spreadsheet.HeaderFooter(new OddHeader("center &&L&R&\"A &C,Bold\"right&Lleft")));
        var header = sheet.PageSetup.Header;
        Assert.Equal(("left", "center &&L", "&\"A &C,Bold\"right"), (header.Left, header.Center, header.Right));
        Assert.Throws<ArgumentException>(() => header.Center = new string('x', 254));
    }

    [Fact]
    public void Breaks_AreSortedAndCounted()
    {
        using var file = new TemplateFile();
        file.EditReport(s =>
        {
            var p = s.PageSetup;
            p.ClearBreaks();
            foreach (int row in new[] { 41, 21, 21, 61 }) p.AddRowBreak(row);
            p.AddColumnBreak(5);
            p.RemoveRowBreak(41);
            p.RemoveRowBreak(99);
            Assert.Equal([21, 61], p.RowBreaks);
            Assert.Equal([5], p.ColumnBreaks);
            Assert.Throws<ArgumentOutOfRangeException>(() => p.AddRowBreak(1));
            var breaks = s.WorksheetPart.Worksheet!.GetFirstChild<RowBreaks>()!;
            Assert.Equal((2u, 2u), (breaks.Count!.Value, breaks.ManualBreakCount!.Value));
        });
        file.EditReport(s =>
        {
            s.PageSetup.ClearBreaks();
            Assert.Null(s.WorksheetPart.Worksheet!.GetFirstChild<RowBreaks>());
        });
    }

    [Fact]
    public void CopySheet_CopiesPrintSettings()
    {
        using var file = new TemplateFile();
        file.Edit(x =>
        {
            var s = x.GetSheet("Report");
            s.PageSetup.PrintArea = "A1:C5";
            s.PageSetup.Footer.Right = "&P";
            s.PageSetup.AddRowBreak(4);
            var copy = x.CopySheet("Report").PageSetup;
            copy.PrintArea = "A1:C9";
            Assert.Equal(("A1:C5", "&P"), (s.PageSetup.PrintArea, copy.Footer.Right));
            Assert.Contains(4, copy.RowBreaks);
        });
    }
}
