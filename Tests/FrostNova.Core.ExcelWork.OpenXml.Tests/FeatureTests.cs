using System.Data;
using System.Drawing;
using System.Text;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Formatting, views, protection, names, rules, tables and data, each saved, validated and read again.</summary>
public sealed class FeatureTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

    public void Dispose() => File.Delete(_path);

    /// <summary>Build a new workbook, save it, check it and open it again.</summary>
    private ExcelOperator Saved(Action<ExcelOperator, Sheet> build)
    {
        using (var x = new ExcelOperator())
        {
            x.Open();
            build(x, x.GetSheet(1));
            x.SaveAs(_path);
        }
        TemplateFile.AssertValid(_path);
        return new ExcelOperator(_path);
    }

    [Fact]
    public void Styles_AreReadAsWritten()
    {
        using var x = Saved((_, s) =>
        {
            var r = s.GetRange("B2");
            r.Value = 1234.5;
            r.SetFontFamily("Arial");
            r.SetFontSize(14);
            r.SetBold(true);
            r.SetItalic(true);
            r.SetUnderline(UnderlineStyle.Double);
            r.SetStrikethrough(true);
            r.SetForeground(Color.Red);
            r.SetBackground(Color.Yellow);
            r.SetHorizontalContentAlignment(HorizontalAlignment.Right);
            r.SetVerticalContentAlignment(VerticalAlignment.Center);
            r.SetWrapText(true);
            r.SetIndent(2);
            r.SetRotation(-45);
            r.SetFormat("#,##0.00");
            r.SetLocked(false);
            r.DrawBorder(Color.Blue, BorderPosition.Top, BorderStyle.Double);
            r.DrawDiagonal(Color.Green, DiagonalBorder.Both);
            s.GetRange("C3").SetVerticalText(true);
            s.GetRange("D4").SetBackground(Color.Red);
            s.GetRange("D4").ClearBackground();
            s.GetRange("B6:D8").DrawOutline(Color.Black, BorderStyle.Medium);
        });
        var s = x.GetSheet(1);
        var style = s.GetRange("B2").Style;
        Assert.Equal(("Arial", 14.0, true, true, true, UnderlineStyle.Double), (style.FontFamily, style.FontSize, style.IsBold, style.IsItalic, style.IsStrikethrough, style.Underline));
        Assert.Equal((Color.Red.ToArgb(), Color.Yellow.ToArgb()), (style.Foreground!.Value.ToArgb(), style.Background!.Value.ToArgb()));
        Assert.Equal((HorizontalAlignment.Right, VerticalAlignment.Center, true, 2, -45), (style.HorizontalAlignment, style.VerticalAlignment, style.IsWrapped, style.Indent, style.Rotation));
        Assert.Equal(("#,##0.00", false), (style.Format, style.IsLocked));
        Assert.Equal((BorderStyle.Double, Color.Blue.ToArgb(), BorderStyle.None), (style.TopBorder.Style, style.TopBorder.Color.ToArgb(), style.LeftBorder.Style));
        Assert.Equal((DiagonalBorder.Both, BorderStyle.Thin), (style.Diagonal, style.DiagonalBorder.Style));
        Assert.Equal("1,234.50", s.GetRange("B2").Text);
        Assert.True(s.GetRange("C3").Style.IsVerticalText);
        Assert.Null(s.GetRange("D4").Style.Background);
        Assert.Equal((BorderStyle.Medium, BorderStyle.None), (s.GetRange("B7").Style.LeftBorder.Style, s.GetRange("C7").Style.LeftBorder.Style));
    }

    [Theory]
    [InlineData("4472C4", 0.7999816888943144, "D9E1F2")]
    [InlineData("4472C4", -0.249977111117893, "2F5597")]
    [InlineData("FFFFFF", -0.14999847407452621, "D9D9D9")]
    public void ThemeTint_MatchesExcel(string color, double tint, string expected)
    {
        var result = Internal.StyleStore.Tint(Internal.StyleStore.Parse(color), tint);
        var wanted = Internal.StyleStore.Parse(expected);
        Assert.True(Math.Abs(result.R - wanted.R) <= 2 && Math.Abs(result.G - wanted.G) <= 2 && Math.Abs(result.B - wanted.B) <= 2, $"{result} {wanted}");
    }

    [Fact]
    public void Merge_KeepsTheFirstValue()
    {
        using var x = Saved((_, s) =>
        {
            s.SetValue("C2", "x");
            s.SetValue("B3", "y");
            s.GetRange("B2:C3").Merge();
            s.GetRange("E1:F1").Merge();
            s.GetRange("E1:F2").Merge();
            s.GetRange("H1:I1").Merge();
            s.GetRange("H1").Unmerge();
            Assert.Throws<InvalidOperationException>(() => s.GetRange("C3:D4").Merge());
        });
        var s = x.GetSheet(1);
        Assert.Equal("x", s.GetValue("B2"));
        Assert.Null(s.GetValue("B3"));
        Assert.Equal("B2:C3", s.GetRange("C3").MergedRange!.Address);
        Assert.Equal("E1:F2", s.GetRange("E1").MergedRange!.Address);
        Assert.False(s.GetRange("H1").IsMerged);
    }

    [Fact]
    public void View_VisibilityAndOutline()
    {
        using var x = Saved((x, s) =>
        {
            s.FreezePanes(2, 1);
            s.Zoom = 85;
            s.ShowsGridLines = false;
            s.TabColor = Color.Orange;
            s.HideRow(5, 2);
            s.HideColumn(4);
            s.HideColumn(6, 2);
            s.ShowColumn(6);
            s.GroupRows(10, 3, collapsed: true);
            s.GroupRows(11, 1);
            s.GroupColumns(9, 2);
            var second = x.AddSheet("b");
            var third = x.AddSheet("c");
            second.Visibility = SheetVisibility.VeryHidden;
            third.Index = 1;
        });
        var s = x.GetSheet("Sheet1");
        Assert.Equal(["c", "Sheet1", "b"], x.GetSheetNames());
        Assert.Equal(SheetVisibility.VeryHidden, x.GetSheet("b").Visibility);
        Assert.Equal((2, 1, 85, false), (s.FrozenRows, s.FrozenColumns, s.Zoom, s.ShowsGridLines));
        Assert.Equal(Color.Orange.ToArgb(), s.TabColor!.Value.ToArgb());
        Assert.True(s.IsRowHidden(6) && s.IsColumnHidden(4) && s.IsColumnHidden(7) && s.IsRowHidden(11));
        Assert.False(s.IsRowHidden(7) || s.IsColumnHidden(6) || s.IsColumnHidden(5));
        x.GetSheet("c").Visibility = SheetVisibility.Hidden;
        Assert.Throws<InvalidOperationException>(() => s.Visibility = SheetVisibility.Hidden);
    }

    [Fact]
    public void MovingASheet_KeepsItsNames()
    {
        using var file = new TemplateFile();
        file.Edit(x =>
        {
            var s = x.GetSheet("Report");
            var before = s.PageSetup.PrintArea;
            Assert.NotNull(before);
            s.Index = x.GetSheetNames().Length;
            Assert.Equal(before, s.PageSetup.PrintArea);
            Assert.Null(x.GetSheet(1).PageSetup.PrintArea);
        });
    }

    [Fact]
    public void Protection()
    {
        using var x = Saved((x, s) =>
        {
            s.Protect("秘密", SheetPermissions.Default | SheetPermissions.FormatCells);
            x.ProtectStructure("a");
        });
        Assert.True(x.GetSheet(1).IsProtected && x.IsStructureProtected);
        x.GetSheet(1).Unprotect();
        x.UnprotectStructure();
        Assert.False(x.GetSheet(1).IsProtected || x.IsStructureProtected);
    }

    [Fact]
    public void Names_AndProperties()
    {
        using var x = Saved((x, s) =>
        {
            s.SetValue("A1", 5);
            x.DefineName("税率", "0.1");
            x.DefineName("Base", s.GetRange("A1"));
            x.DefineName("Local", s.GetRange("A1:A2"), onlyOnItsSheet: true);
            s.GetRange("B1").Formula = "Base*税率";
            foreach (var bad in new[] { "A1", "R1C1", "a b", "1x", "c" }) Assert.Throws<ArgumentException>(() => x.DefineName(bad, "1"));
            x.Properties.Title = "請求書";
            x.Properties.Company = "FrostNova";
        });
        Assert.Equal(0.5, x.GetSheet(1).GetValue("B1"));
        Assert.Equal(["税率", "Base", "Local"], x.Names.Select(n => n.Name));
        Assert.Equal("Sheet1", x.Names[2].SheetName);
        Assert.Equal("A1", x.GetRange("base").Address);
        Assert.Equal("A1:A2", x.GetRange("'sheet1'!A1:A2").Address);
        Assert.Equal(("請求書", "FrostNova"), (x.Properties.Title, x.Properties.Company));
        Assert.True(x.RemoveName("Base"));
        Assert.False(x.RemoveName("Base"));
    }

    [Fact]
    public void RichText_AndReplace()
    {
        using var x = Saved((_, s) =>
        {
            s.GetRange("A1").SetRichText("H", new TextRun("2") { Position = FontPosition.Subscript }, new TextRun("O 水") { IsBold = true, Foreground = Color.Blue });
            s.SetValue("A2", "2 つ");
            s.SetValue("A3", 2);
            Assert.Equal(2, s.Replace("2", "<3>"));
            Assert.Equal(1, s.Replace("> O"[..1] + "O", "-"));
        });
        var s = x.GetSheet(1);
        Assert.Equal("H<3- 水", s.GetValue("A1"));
        var runs = s.GetRange("A1").GetRichText();
        Assert.Equal(["H", "<3-", " 水"], runs.Select(r => r.Text));
        Assert.Equal((FontPosition.Subscript, true), (runs[1].Position, runs[2].IsBold));
        Assert.Equal("<3> つ", s.GetValue("A2"));
        Assert.Equal(["A3"], s.Find("2", wholeCell: true).Select(r => r.Address));
    }

    [Fact]
    public void Hyperlinks_AndComments()
    {
        using var x = Saved((_, s) =>
        {
            s.GetRange("A1").SetHyperlink("https://example.com/a?b=1#top", "例", "説明");
            s.GetRange("A2").SetHyperlink("#sheet1!C5");
            s.GetRange("A3:A5").SetHyperlink("mailto:a@example.com");
            s.GetRange("A4").RemoveHyperlink();
            s.GetRange("B2").SetComment("一行目\n二行目", "作者");
            s.GetRange("B1").SetComment("先");
            s.GetRange("C9").SetComment("消す");
            s.GetRange("C9").RemoveComment();
            s.InsertRow(1);
        });
        var s = x.GetSheet(1);
        Assert.Equal(new CellHyperlink("https://example.com/a?b=1#top", "説明"), s.GetRange("A2").Hyperlink);
        Assert.Equal("例", s.GetValue("A2"));
        Assert.Equal("#sheet1!C5", s.GetRange("A3").Hyperlink!.Target);
        Assert.Null(s.GetRange("A5").Hyperlink);
        Assert.NotNull(s.GetRange("A6").Hyperlink);
        Assert.Equal(new CellComment("一行目\n二行目", "作者"), s.GetRange("B3").Comment);
        Assert.Equal("先", s.GetRange("B2").Comment!.Text);
        Assert.Null(s.GetRange("C10").Comment);
    }

    [Fact]
    public void Comments_OfATemplateStay()
    {
        using var file = new TemplateFile();
        file.EditReport(s =>
        {
            s.GetRange("H30").SetComment("追加");
            Assert.Equal("追加", s.GetRange("H30").Comment!.Text);
        });
        Assert.True(file.Xml("xl/comments1.xml").All("comment").Count() >= TemplateFile.OriginalXml("xl/comments1.xml").All("comment").Count() + 1);
    }

    [Fact]
    public void Validations_AndConditionalFormats()
    {
        using var x = Saved((_, s) =>
        {
            s.GetRange("A1:A9").AddWholeNumberValidation(ComparisonOperator.Between, 1, 10, new ValidationMessage { Error = "1～10", Prompt = "数", Action = ValidationAction.Warning });
            s.GetRange("A3").RemoveValidation();
            s.GetRange("B1").AddDateValidation(ComparisonOperator.GreaterThan, new DateTime(2026, 1, 1));
            s.GetRange("B2").AddTimeValidation(ComparisonOperator.LessThan, new TimeOnly(12, 0));
            s.GetRange("B3").AddTextLengthValidation(ComparisonOperator.LessThanOrEqual, 5);
            s.GetRange("B4").AddFormulaValidation("=LEN(B4)>2");
            s.GetRange("B5").AddNumberValidation(ComparisonOperator.NotEqual, 1.5);
            var red = new RuleStyle { Foreground = Color.Red, Background = Color.Pink, IsBold = true, BorderColor = Color.Gray, Format = "0.0" };
            var c = s.GetRange("D1:D9");
            c.AddCompareRule(ComparisonOperator.Between, 3, red, 5);
            c.AddCompareRule(ComparisonOperator.Equal, "=$A$1", red);
            c.AddFormulaRule("MOD(ROW(),2)=0", new RuleStyle { Background = Color.LightGray });
            c.AddTextRule("a\"b", red);
            c.AddDuplicateRule(red);
            c.AddUniqueRule(red);
            c.AddBlankRule(red);
            c.AddErrorRule(red);
            c.AddTopRule(3, red);
            c.AddAverageRule(red, isBelow: true);
            c.AddColorScale(Color.White, Color.Red, Color.Yellow);
            c.AddDataBar(Color.Blue);
            foreach (var icons in Enum.GetValues<IconSet>()) c.AddIconSet(icons);
            s.GetRange("D5").ClearConditionalFormats();
        });
        x.SaveAs(_path);
        var sheet = x.GetSheet(1);
        sheet.GetRange("D1:D9").ClearConditionalFormats();
        Assert.DoesNotContain("conditionalFormatting", sheet.WorksheetPart.Worksheet!.OuterXml);
    }

    [Fact]
    public void Filter_HidesRows()
    {
        using var x = Saved((_, s) =>
        {
            s.GetRange("A1:B6").Value = new object?[,] { { "名", "数" }, { "あ", 1 }, { "い", 2 }, { "あ", 3 }, { null, 4 }, { "アイ", 5 } };
            var f = s.GetRange("A1:B6").SetAutoFilter();
            f.Filter(1, "あ", "");
            Assert.Equal([3, 6], Enumerable.Range(1, 6).Where(s.IsRowHidden));
            f.Filter(2, ComparisonOperator.Between, 2, value2: 4);
            Assert.Equal([2, 3, 6], Enumerable.Range(1, 6).Where(s.IsRowHidden));
            f.Clear(1);
            Assert.Equal([2, 6], Enumerable.Range(1, 6).Where(s.IsRowHidden));
            f.Filter(1, ComparisonOperator.Equal, "*イ*");
            f.Clear(2);
            s.GetRange("D1").Formula = "SUBTOTAL(9,B2:B6)";
        });
        Assert.Equal([2, 3, 4, 5], Enumerable.Range(1, 6).Where(x.GetSheet(1).IsRowHidden));
        Assert.Equal(5.0, x.GetSheet(1).GetValue("D1"));
        x.GetSheet(1).RemoveAutoFilter();
        Assert.False(x.GetSheet(1).IsRowHidden(2));
    }

    [Fact]
    public void Sort_OrdersLikeExcelAndMovesFormulas()
    {
        using var x = Saved((_, s) =>
        {
            s.GetRange("A1:A8").Value = new object?[,] { { "h" }, { "b" }, { 10 }, { null }, { true }, { 2 }, { "A" }, { "ア" } };
            for (int r = 2; r <= 8; r++) s.GetRange(r, 2).Formula = $"A{r}&\"!\"";
            s.GetRange("A1:B8").Sort(1, hasHeader: true);
        });
        var s = x.GetSheet(1);
        Assert.Equal(["h", 2.0, 10.0, "A", "b", "ア", true, null], Enumerable.Range(1, 8).Select(r => s.GetValue(r, 1)));
        Assert.Equal("A4&\"!\"", s.GetRange("B4").Formula);
        Assert.Equal("A!", s.GetValue("B4"));
        s.GetRange("A2:B8").Sort(1, isDescending: true);
        Assert.Equal([true, "ア", "b", "A", 10.0, 2.0, null], Enumerable.Range(2, 7).Select(r => s.GetValue(r, 1)));
    }

    [Fact]
    public void Tables_GrowAndTotal()
    {
        using var x = Saved((_, s) =>
        {
            s.GetRange("A1:C3").Value = new object?[,] { { "品", "数", "数" }, { "x", 1, 10 }, { "y", 2, 20 } };
            s.SetValue("A5", "下");
            var t = s.GetRange("A1:C3").CreateTable("売上");
            Assert.Equal(["品", "数", "数2"], t.ColumnNames);
            t.AppendRows([["z", 3, 30], ["w", 4, 40]]);
            Assert.Equal("A1:C5", t.Range.Address);
            Assert.Equal("下", s.GetValue("A7"));
            t.SetTotalLabel("品", "計");
            t.SetTotal("数", TotalFunction.Sum);
            t.SetTotal("数2", TotalFunction.Average);
            t.AppendRows([["v", 5, 50]]);
            Assert.Equal("A1:C7", t.Range.Address);
            s.GetRange("E1").Formula = "SUM(売上[数2])";
            Assert.Throws<InvalidOperationException>(t.Delete);
            Assert.Throws<ArgumentException>(() => s.GetRange("H1:H2").CreateTable("売上"));
        });
        var s = x.GetSheet(1);
        Assert.Equal((15.0, 30.0, 150.0, "計"), (s.GetValue("B7"), s.GetValue("C7"), s.GetValue("E1"), s.GetValue("A7")));
        Assert.Equal("下", s.GetValue("A9") ?? s.GetValue("A8"));
        s.SetValue("E1", null);
        var t = s.Tables.Single();
        t.RemoveTotals();
        t.StyleName = "TableStyleLight9";
        t.Delete();
        x.SaveAs(_path);
        TemplateFile.AssertValid(_path);
        Assert.Empty(s.Tables);
    }

    private sealed record Item([property: System.ComponentModel.DisplayName("名前")] string Name, decimal Price, DateOnly Day);

    [Fact]
    public void Data_InAndOut()
    {
        using var x = Saved((_, s) =>
        {
            Assert.Equal("A1:C3", s.GetRange("A1").SetData([new Item("a,b", 1.5m, new DateOnly(2026, 1, 2)), new Item("q\"", 2, new DateOnly(2026, 1, 3))]).Address);
            var data = new DataTable();
            data.Columns.Add("X", typeof(int));
            data.Rows.Add(7);
            data.Rows.Add(DBNull.Value);
            Assert.Equal("E1:E3", s.GetRange("E1").SetData(data).Address);
        });
        var s = x.GetSheet(1);
        var csv = s.GetRange("A1:C3").ToCsv();
        Assert.Equal("名前,Price,Day\r\n\"a,b\",1.5,2026/1/2\r\n\"q\"\"\",2,2026/1/3\r\n", csv);
        var read = s.GetRange("H1").SetCsv("007,1.50,-3,\"4\",\"a\nb\"\r\n,x,\n");
        Assert.Equal("H1:L2", read.Address);
        Assert.Equal(["007", 1.5, -3.0, "4", "a\nb"], Enumerable.Range(8, 5).Select(c => s.GetValue(1, c)));
        Assert.Equal([null, "x", null], Enumerable.Range(8, 3).Select(c => s.GetValue(2, c)));
    }

    [Fact]
    public void ArrayFormula_AndSparklines()
    {
        using var x = Saved((_, s) =>
        {
            s.GetRange("A1:C2").Value = new object?[,] { { 1, 2, 3 }, { 4, 5, 6 } };
            s.GetRange("E1:F3").SetArrayFormula("TRANSPOSE(A1:C2)");
            s.GetRange("H1").SetArrayFormula("SUM(A1:C1*A2:C2)");
            s.GetRange("D1:D2").AddSparklines(s.GetRange("A1:C2"), SparklineType.Column, Color.Green);
        });
        var s = x.GetSheet(1);
        Assert.Equal((6.0, 32.0), (s.GetValue("F3"), s.GetValue("H1")));
        s.InsertRow(1);
        x.SaveAs(_path);
        Assert.Contains("D2", s.WorksheetPart.Worksheet!.Descendants().Where(e => e.LocalName == "sqref").Select(e => e.InnerText));
    }

    [Fact]
    public void Streams_AndPasswords()
    {
        using var stream = new MemoryStream();
        using (var x = new ExcelOperator())
        {
            x.Open();
            x.GetSheet(1).SetValue("A1", "秘");
            x.SaveAs(stream, "p");
        }
        stream.Position = 0;
        using var y = new ExcelOperator();
        Assert.Throws<ExcelPasswordException>(() => y.Open(new MemoryStream(stream.ToArray())));
        Assert.Throws<ExcelPasswordException>(() => y.Open(new MemoryStream(stream.ToArray()), "q"));
        y.Open(stream, "p");
        Assert.Equal("秘", y.GetSheet(1).GetValue("A1"));
        Assert.Throws<InvalidOperationException>(() => y.Save());
    }

    [Fact]
    public void SheetOfAnotherWorkbook_KeepsItsLook()
    {
        using var file = new TemplateFile();
        using var source = new ExcelOperator(file.Path);
        var original = source.GetSheet("Report");
        using var x = Saved((x, s) =>
        {
            s.SetValue("A1", "own");
            x.AddSheet(original);
            source.GetSheet(1).GetRange("A1").SetBold(true);
        });
        var copy = x.GetSheet("Report");
        for (int row = 1; row <= 20; row++)
        {
            for (int column = 1; column <= 10; column++)
            {
                Assert.Equal(original.GetValue(row, column), copy.GetValue(row, column));
                var (a, b) = (original.GetRange(row, column).Style, copy.GetRange(row, column).Style);
                if (copy.WorksheetPart.Worksheet!.OuterXml.Contains($"r=\"{copy.GetRange(row, column).Address}\"")) Assert.Equal(a, b);
            }
        }
    }

    /// <summary>Without a view Excel shows rows at half their height on a screen with 200 %.</summary>
    [Fact]
    public void NewSheets_HaveAView()
    {
        using var x = new ExcelOperator();
        x.Open();
        foreach (var sheet in new[] { x.GetSheet(1), x.AddSheet("Added") })
        {
            Assert.Single(sheet.WorksheetPart.Worksheet!.Descendants<DocumentFormat.OpenXml.Spreadsheet.SheetView>());
        }
    }
}
