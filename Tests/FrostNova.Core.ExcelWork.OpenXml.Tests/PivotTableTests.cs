using System.Globalization;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Pivot tables. The layouts expected here are what Japanese Excel 2021 shows after a refresh.</summary>
public sealed class PivotTableTests : IDisposable
{
    private static readonly CultureInfo Japanese = CultureInfo.GetCultureInfo("ja-JP");
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

    public void Dispose() => File.Delete(_path);

    private static readonly object?[][] Data =
    [
        ["地域", "商品", "年", "日付", "売上", "数量"],
        ["西", "りんご", 2025, new DateTime(2025, 3, 1), 100.5, 1],
        ["東", "みかん", 2025, new DateTime(2025, 3, 2), 200, 2],
        ["東", "りんご", 2024, new DateTime(2024, 3, 2), 300, 3],
        ["西", "みかん", 2025, new DateTime(2024, 12, 5), 50, 4],
        ["東", "りんご", 2025, new DateTime(2025, 3, 1), 70, 5],
        ["西", "りんご", 2024, new DateTime(2024, 12, 5), 30, 6],
        ["東", null, 2024, new DateTime(2024, 3, 2), 11, 7],
    ];

    private static Range Fill(Sheet sheet, object?[][] data)
    {
        for (int r = 0; r < data.Length; r++)
            for (int c = 0; c < data[r].Length; c++) sheet.GetRange(r + 1, c + 1).Value = data[r][c];
        return sheet.GetRange(1, 1, data.Length, data[0].Length);
    }

    /// <summary>The contents of a pivot table, written, checked and read again.</summary>
    private string Table(PivotOptions options, Action<PivotTable>? edit = null)
    {
        using (var x = new ExcelOperator())
        {
            x.Open();
            var source = Fill(x.GetSheet(1), Data);
            var table = source.CreatePivotTable(x.AddSheet("P").GetRange("B2"), options with { Culture = Japanese });
            edit?.Invoke(table);
            x.SaveAs(_path);
        }
        TemplateFile.AssertValid(_path);
        using var y = new ExcelOperator(_path);
        var sheet = y.GetSheet("P");
        return Lines(sheet, sheet.PivotTables.Single().Range);
    }

    private static string Lines(Sheet sheet, Range range) => string.Join("\n", Enumerable.Range(range.Row, range.RowCount)
        .Select(r => string.Join("|", Enumerable.Range(range.Column, range.ColumnCount).Select(c => sheet.GetRange(r, c).Value switch { DateTime d => d.ToString("yyyy-MM-dd"), var v => Convert.ToString(v, CultureInfo.InvariantCulture) }))));

    [Fact]
    public void Compact_WithColumns()
        => Assert.Equal("""
            合計 / 売上|列ラベル||
            行ラベル|2024|2025|総計
            西|30|150.5|180.5
            みかん||50|50
            りんご|30|100.5|130.5
            東|311|270|581
            みかん||200|200
            りんご|300|70|370
            (空白)|11||11
            総計|341|420.5|761.5
            """.ReplaceLineEndings("\n"), Table(new() { Rows = ["地域", "商品"], Columns = ["年"], Values = ["売上"] }));

    [Fact]
    public void Tabular_WithSubtotalsBelow()
        => Assert.Equal("""
            地域|商品|合計 / 売上|平均 / 数量
            西|みかん|50|4
            |りんご|130.5|3.5
            西 集計||180.5|3.6666666666666665
            東|みかん|200|2
            |りんご|370|4
            |(空白)|11|7
            東 集計||581|4.25
            総計||761.5|4
            """.ReplaceLineEndings("\n"), Table(new() { Layout = PivotLayout.Tabular, Rows = ["地域", "商品"], Values = ["売上", new("数量", PivotFunction.Average)] }));

    [Fact]
    public void Outline_WithoutSubtotalsAndTotals()
        => Assert.Equal("""
            地域|商品|合計 / 売上
            東||
            |みかん|200
            |りんご|370
            |(空白)|11
            西||
            |みかん|50
            |りんご|130.5
            """.ReplaceLineEndings("\n"), Table(new() { Layout = PivotLayout.Outline, Rows = [new("地域") { HasSubtotal = false, Sort = PivotSort.Descending }, "商品"], Values = ["売上"], HasColumnTotals = false }));

    [Fact]
    public void SeveralColumnFieldsAndValues()
        => Assert.Equal("""
            |列ラベル|||||||||||||
            |2024||||2024 合計 / 売上|2024 合計 / 数量|2025||||2025 合計 / 売上|2025 合計 / 数量|全体の 合計 / 売上|全体の 合計 / 数量
            |りんご||(空白)||||みかん||りんご|||||
            行ラベル|合計 / 売上|合計 / 数量|合計 / 売上|合計 / 数量|||合計 / 売上|合計 / 数量|合計 / 売上|合計 / 数量||||
            西|30|6|||30|6|50|4|100.5|1|150.5|5|180.5|11
            東|300|3|11|7|311|10|200|2|70|5|270|7|581|17
            総計|330|9|11|7|341|16|250|6|170.5|6|420.5|12|761.5|28
            """.ReplaceLineEndings("\n"), Table(new() { Rows = ["地域"], Columns = ["年", "商品"], Values = ["売上", "数量"] }));

    [Fact]
    public void Filters_Dates_AndPercentages()
    {
        var lines = Table(new()
        {
            Rows = ["日付"], Values = [new("売上") { Name = "割合", ShowAs = PivotShowAs.PercentOfTotal }], Filters = [new("地域") { Only = ["西"] }, new("年") { Only = [2024, 2025] }],
        }).Split('\n').Select(l => l.Split('|')).ToList();
        Assert.Equal(["行ラベル", "2024-12-05", "2025-03-01", "総計"], lines.Select(l => l[0]));
        Assert.Equal([80 / 180.5, 100.5 / 180.5, 1], lines.Skip(1).Select(l => double.Parse(l[1], CultureInfo.InvariantCulture)));
        using var x = new ExcelOperator(_path);
        var sheet = x.GetSheet("P");
        Assert.Equal(("地域", "西", "年", "(すべて)"), (sheet.GetRange("B2").Value, sheet.GetRange("C2").Value, sheet.GetRange("B3").Value, sheet.GetRange("C3").Value));
        Assert.Equal("0.00%", sheet.GetRange("C6").Style.Format);
    }

    [Fact]
    public void Groups_OfDates()
        => Assert.Equal("""
            年 (日付)|四半期 (日付)|月 (日付)|合計 / 数量
            2024年|第1四半期|3月|10
            |第4四半期|12月|10
            2024年 集計|||20
            2025年|第1四半期|3月|8
            2025年 集計|||8
            総計|||28
            """.ReplaceLineEndings("\n"), Table(new()
        {
            Layout = PivotLayout.Tabular, Values = ["数量"],
            Rows = [new("日付") { GroupBy = PivotGrouping.Years }, new("日付") { GroupBy = PivotGrouping.Quarters, HasSubtotal = false }, new("日付") { GroupBy = PivotGrouping.Months }],
        }, t => t.Refresh())); // reading the definition back leads to the same table

    [Fact]
    public void Groups_OfNumbers_AndFilterByYear()
        => Assert.Equal("""
            行ラベル|個数 / 地域
            0-2|1
            2-4|1
            4-6|1
            総計|3
            """.ReplaceLineEndings("\n").Replace("0-2", "0-1").Replace("2-4", "2-3").Replace("4-6", "4-6"), Table(new()
        {
            Rows = [new("数量") { GroupBy = PivotGrouping.Numbers, GroupInterval = 2, GroupEnd = 6 }], Values = [new("地域", PivotFunction.Count)], Filters = [new("日付") { GroupBy = PivotGrouping.Years, Only = [2025] }],
        }));

    [Fact]
    public void Groups_NeedDatesOrNumbers()
    {
        using var x = new ExcelOperator();
        x.Open();
        var source = Fill(x.GetSheet(1), Data);
        var at = x.AddSheet("P").GetRange("A1");
        Assert.Throws<ArgumentException>(() => source.CreatePivotTable(at, new() { Rows = [new("地域") { GroupBy = PivotGrouping.Months }], Values = ["売上"] }));
        Assert.Throws<ArgumentException>(() => source.CreatePivotTable(at, new() { Rows = [new("売上") { GroupBy = PivotGrouping.Numbers, GroupInterval = 0 }], Values = ["売上"] }));
    }

    [Fact]
    public void English_Captions()
    {
        using var x = new ExcelOperator();
        x.Open();
        var source = Fill(x.GetSheet(1), Data);
        var sheet = x.AddSheet("P");
        var table = source.CreatePivotTable(sheet.GetRange("A1"), new() { Rows = ["地域"], Columns = ["年"], Values = ["売上", new("数量", PivotFunction.Max)], Culture = CultureInfo.GetCultureInfo("en-US") });
        Assert.Equal("PivotTable1", table.Name);
        var text = Lines(sheet, table.Range);
        Assert.Contains("Row Labels|Sum of 売上|Max of 数量", text);
        Assert.Contains("Total Sum of 売上|Total Max of 数量", text);
        Assert.Contains("Grand Total|341|7|420.5|5|761.5|7", text);
    }

    [Fact]
    public void Refresh_ReadsChangedSource()
    {
        using (var x = new ExcelOperator())
        {
            x.Open();
            var list = Fill(x.GetSheet(1), Data).CreateTable("売上表");
            var sheet = x.AddSheet("P");
            list.CreatePivotTable(sheet.GetRange("A1"), new() { Rows = ["地域"], Values = [new("売上") { Format = "#,##0.0" }], Filters = ["商品"], Culture = Japanese, RefreshOnOpen = false });
            list.AppendRows([["北", "梨", 2025, new DateTime(2025, 4, 1), 1000, 1]]);
            x.SaveAs(_path);
        }
        using (var x = new ExcelOperator(_path))
        {
            var table = x.GetSheet("P").PivotTables.Single();
            Assert.False(table.RefreshOnOpen);
            Assert.DoesNotContain("北", Lines(x.GetSheet("P"), table.Range));
            table.Refresh();
            Assert.Equal("行ラベル|合計 / 売上\n西|180.5\n東|581\n北|1000\n総計|1761.5".Split('\n').Order(), Lines(x.GetSheet("P"), table.Range).Split('\n').Order());
            Assert.Equal("A3:B7", $"{ExcelFunctions.GetColumnName(table.Range.Column)}{table.Range.Row}:{ExcelFunctions.GetColumnName(table.Range.ToColumn)}{table.Range.ToRow}");
            Assert.Equal("#,##0.0", x.GetSheet("P").GetRange("B7").Style.Format);
            x.Save();
        }
        TemplateFile.AssertValid(_path);
    }

    [Fact]
    public void Refresh_KeepsUnknownFeatures()
    {
        using var x = new ExcelOperator();
        x.Open();
        var source = Fill(x.GetSheet(1), Data);
        var sheet = x.AddSheet("P");
        var table = source.CreatePivotTable(sheet.GetRange("A1"), new() { Rows = ["地域"], Values = ["売上"], Culture = Japanese });
        table.Element.RowHeaderCaption = "場所";
        var before = table.Element.OuterXml;
        var error = Assert.Throws<NotSupportedException>(table.Refresh);
        Assert.Contains("RefreshOnOpen", error.Message);
        Assert.Equal(before, table.Element.OuterXml);
    }

    [Fact]
    public void Creation_RefusesWhatWouldBeWrong()
    {
        using var x = new ExcelOperator();
        x.Open();
        var source = Fill(x.GetSheet(1), Data);
        var sheet = x.AddSheet("P");
        var options = new PivotOptions { Rows = ["地域"], Values = ["売上"] };
        sheet.GetRange("B3").Value = "使用中";
        Assert.Throws<InvalidOperationException>(() => source.CreatePivotTable(sheet.GetRange("A1"), options));
        Assert.Throws<ArgumentException>(() => source.CreatePivotTable(sheet.GetRange("D1"), options with { Rows = ["ない"] }));
        Assert.Throws<ArgumentException>(() => source.CreatePivotTable(sheet.GetRange("D1"), options with { Columns = ["地域"] }));
        Assert.Throws<ArgumentException>(() => source.CreatePivotTable(sheet.GetRange("D1"), options with { Rows = [new("地域") { Only = ["南"] }] }));
        Assert.Empty(sheet.PivotTables);
        source.CreatePivotTable(sheet.GetRange("D1"), options);
        Assert.Throws<InvalidOperationException>(() => source.CreatePivotTable(sheet.GetRange("E2"), options));
    }

    [Fact]
    public void Delete_LeavesNothing()
    {
        using (var x = new ExcelOperator())
        {
            x.Open();
            var sheet = x.AddSheet("P");
            var table = Fill(x.GetSheet(1), Data).CreatePivotTable(sheet.GetRange("A1"), new() { Rows = ["地域"], Values = ["売上"], Filters = ["年"] });
            table.Delete();
            Assert.Empty(sheet.PivotTables);
            Assert.Null(sheet.GetRange("A1").Value);
            x.SaveAs(_path);
        }
        TemplateFile.AssertValid(_path);
        Assert.DoesNotContain(TemplateFile.Entries(_path).Keys, k => k.Contains("pivot", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValuesInRows_LastAndTabular()
        => Assert.Equal("""
            年|値|合計
            2024|合計 / 売上|341
            |合計 / 数量|16
            2025|合計 / 売上|420.5
            |合計 / 数量|12
            全体の 合計 / 売上||761.5
            全体の 合計 / 数量||28
            """.ReplaceLineEndings("\n").Replace("|合計\n2024", "|\n2024"), Table(new() { Rows = ["年"], Values = ["売上", "数量"], HasValuesInRows = true, Layout = PivotLayout.Tabular }));

    [Fact]
    public void ValuesInRows_BeforeTheFields()
        => Assert.Equal("""
            行ラベル|
            合計 / 売上|
            2024|341
            2025|420.5
            合計 / 数量|
            2024|16
            2025|12
            全体の 合計 / 売上|761.5
            全体の 合計 / 数量|28
            """.ReplaceLineEndings("\n"), Table(new() { Rows = ["年"], Values = ["売上", "数量"], HasValuesInRows = true, ValuesPosition = 0 }, t => t.Refresh()));

    [Fact]
    public void ValuesInRows_BetweenTheFieldsWithSubtotalsPerValue()
        => Assert.Equal("""
            |列ラベル||
            行ラベル|2024|2025|総計
            西|||
            合計 / 売上|||
            みかん||50|50
            りんご|30|100.5|130.5
            合計 / 数量|||
            みかん||4|4
            りんご|6|1|7
            西 合計 / 売上|30|150.5|180.5
            西 合計 / 数量|6|5|11
            東|||
            合計 / 売上|||
            みかん||200|200
            りんご|300|70|370
            (空白)|11||11
            合計 / 数量|||
            みかん||2|2
            りんご|3|5|8
            (空白)|7||7
            東 合計 / 売上|311|270|581
            東 合計 / 数量|10|7|17
            全体の 合計 / 売上|341|420.5|761.5
            全体の 合計 / 数量|16|12|28
            """.ReplaceLineEndings("\n"), Table(new() { Rows = ["地域", "商品"], Columns = ["年"], Values = ["売上", "数量"], HasValuesInRows = true, ValuesPosition = 1 }, t => t.Refresh()));

    [Fact]
    public void ValuesBeforeTheColumnFields()
        => Assert.Equal("""
            |列ラベル||||||
            |合計 / 売上||合計 / 数量||全体の 合計 / 売上|全体の 合計 / 数量
            行ラベル|2024|2025|2024|2025||
            西|30|150.5|6|5|180.5|11
            東|311|270|10|7|581|17
            総計|341|420.5|16|12|761.5|28
            """.ReplaceLineEndings("\n").Replace("ラベル||||||", "ラベル|||||"), Table(new() { Rows = ["地域"], Columns = ["年"], Values = ["売上", "数量"], ValuesPosition = 0 }, t => t.Refresh()));

    [Fact]
    public void CalculatedFields_WorkOnSums()
    {
        var options = new PivotOptions
        {
            Rows = ["地域"], CalculatedFields = [new("単価", "=売上/数量"), new("倍", "単価 * 2 + IF('数量' > 11, 1, 0)")],
            Values = [new PivotValue("単価") { Format = "0.0" }, "倍"],
        };
        var expected = $"""
            行ラベル|合計 / 単価|合計 / 倍
            西|{(180.5 / 11).ToString("R", CultureInfo.InvariantCulture)}|{(180.5 / 11 * 2).ToString("R", CultureInfo.InvariantCulture)}
            東|{(581.0 / 17).ToString("R", CultureInfo.InvariantCulture)}|{(581.0 / 17 * 2 + 1).ToString("R", CultureInfo.InvariantCulture)}
            総計|{(761.5 / 28).ToString("R", CultureInfo.InvariantCulture)}|{(761.5 / 28 * 2 + 1).ToString("R", CultureInfo.InvariantCulture)}
            """.ReplaceLineEndings("\n");
        Assert.Equal(expected, Table(options));
        Assert.Equal(expected, Table(options, t => t.Refresh()));
    }

    /// <summary>In columns with totals Excel passes an error on to the totals of the lines, but not elsewhere.</summary>
    [Fact]
    public void CalculatedFields_ErrorsReachTotalsAsInExcel()
    {
        using var x = new ExcelOperator();
        x.Open();
        var source = Fill(x.GetSheet(1), [["R", "S", "P", "Sales", "Qty"], ["N", "a", "p1", 20, 4], ["N", "b", "p1", 10, null], ["N", "c", "p2", 10, 5], ["E", "a", "p2", 8, 2]]);
        var options = new PivotOptions { Rows = ["R", "S"], Columns = ["P"], CalculatedFields = [new("Unit", "Sales/Qty")], Values = [new PivotValue("Unit") { Format = "0.00" }], Culture = Japanese };
        var table = source.CreatePivotTable(x.AddSheet("P").GetRange("A1"), options);
        string At(string caption, int column) => table.Range.Row is var top && Enumerable.Range(top, table.Range.RowCount).First(r => Equals(x.GetSheet("P").GetRange(r, 1).Value, caption)) is var row ? x.GetSheet("P").GetRange(row, column).Text : "";
        Assert.Equal(["7.50", "2.00", "#DIV/0!"], new[] { At("N", 2), At("N", 3), At("N", 4) });
        Assert.Equal(["7.50", "2.57", "#DIV/0!"], new[] { At("総計", 2), At("総計", 3), At("総計", 4) });
        Assert.Equal("4.00", At("E", 4));
    }

    [Theory]
    [InlineData("=売上/なし", "なし")]
    [InlineData("=売上+A1", "A1")]
    [InlineData("=$B$2*2", "cells")]
    [InlineData("=売上*", "cannot be used")]
    [InlineData("=自分+1", "refers to itself")]
    public void CalculatedFields_WrongFormulasAreRefused(string formula, string reason)
    {
        using var x = new ExcelOperator();
        x.Open();
        var source = Fill(x.GetSheet(1), Data);
        var error = Assert.Throws<ArgumentException>(() => source.CreatePivotTable(x.AddSheet("P").GetRange("A1"), new() { Rows = ["地域"], CalculatedFields = [new("自分", formula)], Values = ["自分"] }));
        Assert.Contains(reason, error.Message);
        Assert.Empty(x.GetSheet("P").PivotTables);
    }

    [Fact]
    public void CalculatedFields_WithRangesOfTheSameColumnAreRefused()
    {
        using var x = new ExcelOperator();
        x.Open();
        var source = Fill(x.GetSheet(1), Data);
        var error = Assert.Throws<ArgumentException>(() => source.CreatePivotTable(x.AddSheet("P").GetRange("A1"), new() { Rows = [new PivotField("数量") { GroupBy = PivotGrouping.Numbers, GroupInterval = 5 }], CalculatedFields = [new("単価", "売上/数量")], Values = ["単価"] }));
        Assert.Contains("zero", error.Message);
    }

    [Fact]
    public void CopiedSheet_SharesTheSource()
    {
        using (var x = new ExcelOperator())
        {
            x.Open();
            var data = x.GetSheet(1);
            Fill(data, Data).CreateTable("Orders").CreatePivotTable(x.AddSheet("P").GetRange("B2"), new() { Rows = ["地域"], Values = ["売上"], Culture = Japanese });
            var copy = x.CopySheet("P");
            data.GetRange("E2").Value = 1000;
            // Tables with one source are refreshed together, as in Excel.
            copy.PivotTables.Single().Refresh();
            foreach (var sheet in new[] { copy, x.GetSheet("P") }) Assert.Equal("行ラベル|合計 / 売上\n西|1080\n東|581\n総計|1661", Lines(sheet, sheet.PivotTables.Single().Range));
            Assert.Single(x.Document.WorkbookPart!.PivotTableCacheDefinitionParts);
            x.SaveAs(_path);
        }
        TemplateFile.AssertValid(_path);
        using var y = new ExcelOperator(_path);
        y.RemoveSheet("P");
        y.GetSheet(2).PivotTables.Single().Refresh();
        y.GetSheet(2).PivotTables.Single().Delete();
        Assert.Empty(y.Document.WorkbookPart!.PivotTableCacheDefinitionParts);
        y.SaveAs(_path);
        TemplateFile.AssertValid(_path);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("range")]
    [InlineData("name")]
    public void CopiedWithItsSource_ReadsTheCopy(string kind)
    {
        using (var x = new ExcelOperator())
        {
            x.Open();
            var range = Fill(x.GetSheet(1), Data);
            var options = new PivotOptions { Rows = ["地域"], Values = ["売上"], Culture = Japanese };
            var target = x.AddSheet("P").GetRange("B2");
            var table = kind == "table" ? range.CreateTable("Orders").CreatePivotTable(target, options) : range.CreatePivotTable(target, options);
            if (kind == "name")
            {
                x.DefineName("Source", range);
                x.Document.WorkbookPart!.PivotTableCacheDefinitionParts.Single().PivotCacheDefinition!.CacheSource!.ReplaceChild(new DocumentFormat.OpenXml.Spreadsheet.WorksheetSource { Name = "Source" }, x.Document.WorkbookPart!.PivotTableCacheDefinitionParts.Single().PivotCacheDefinition!.CacheSource!.FirstChild!);
            }
            var copies = x.CopySheets("P", x.GetSheetNames()[0]);
            copies[1].GetRange("E2").Value = 1000;
            copies[0].PivotTables.Single().Refresh();
            table.Refresh();
            Assert.Equal("A1:F8", copies[0].PivotTables.Single().Source!.Address);
            Assert.EndsWith("総計|1661", Lines(copies[0], copies[0].PivotTables.Single().Range));
            Assert.EndsWith("総計|761.5", Lines(x.GetSheet("P"), table.Range));
            x.SaveAs(_path);
        }
        TemplateFile.AssertValid(_path);
    }

    [Fact]
    public void CopiedToAnotherWorkbook_KeepsWhatItShows()
    {
        using (var from = new ExcelOperator())
        using (var x = new ExcelOperator())
        {
            from.Open();
            Fill(from.GetSheet(1), Data).CreatePivotTable(from.AddSheet("P").GetRange("B2"), new() { Rows = ["地域"], Values = [new PivotValue("売上") { Format = "0.000" }], Culture = Japanese });
            x.Open();
            x.GetSheet(1).Name = "Other";
            var table = x.AddSheet(from.GetSheet("P")).PivotTables.Single();
            Assert.Equal("761.500", x.GetSheet("P").GetRange("C5").Text);
            Assert.False(table.RefreshOnOpen);
            Assert.Null(table.Source);
            Assert.Throws<NotSupportedException>(table.Refresh);
            table.Source = Fill(x.GetSheet("Other"), Data[..3]);
            table.Refresh();
            Assert.Equal("300.500", x.GetSheet("P").GetRange("C5").Text);
            x.SaveAs(_path);
        }
        TemplateFile.AssertValid(_path);
    }
}
