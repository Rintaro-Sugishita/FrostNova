using System.Globalization;
using C = FrostNova.Core.ExcelWork.ComparisonOperator;
using F = FrostNova.Core.ExcelWork.PivotFilter;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Filters by values, labels and dates, sorting by values, calculated items, timelines and GETPIVOTDATA. The expected results are those of Excel.</summary>
public sealed class PivotAnalysisTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
    private readonly ExcelOperator _x = new();
    private readonly ExcelTable _table;

    public PivotAnalysisTests()
    {
        _x.Open();
        var sheet = _x.GetSheet(1);
        sheet.Name = "Data";
        var rows = "Reg,Prod,Day,Sales,Qty|A,p,2026-01-05,10,1|A,q,2026-01-06,20,2|B,p,2026-02-01,30,1|B,r,2026-02-02,5,9|C,q,2026-03-03,30,4|C,q,2026-03-04,5,1|D,p,2026-04-01,30,2|D,r,2027-01-01,40,7|E,r,2027-02-02,,3|F,s,2027-03-03,-10,5".Split('|').Select(r => r.Split(',')).ToArray();
        for (int r = 0; r < rows.Length; r++)
            for (int c = 0; c < 5; c++) sheet.GetRange(r + 1, c + 1).Value = rows[r][c] == "" ? null : r == 0 || c < 2 ? rows[r][c] : c == 2 ? DateTime.Parse(rows[r][c], CultureInfo.InvariantCulture) : double.Parse(rows[r][c], CultureInfo.InvariantCulture);
        _table = sheet.GetRange("A1:E11").CreateTable("Orders");
    }

    public void Dispose()
    {
        _x.Dispose();
        File.Delete(_path);
    }

    private PivotTable Pivot(PivotOptions options, string sheet = "P")
        => _table.CreatePivotTable(_x.AddSheet(sheet).GetRange("A3"), options with { Values = options.Values.Count > 0 ? options.Values : [new PivotValue("Sales") { Name = "S" }], Culture = CultureInfo.GetCultureInfo("en-US") });

    /// <summary>The first and the last column of the rows below the header.</summary>
    private static string Rows(Sheet sheet, PivotTable table)
    {
        var area = table.Range;
        return string.Join(" ", Enumerable.Range(area.Row + 1, area.RowCount - 1).Select(r => $"{sheet.GetRange(r, area.Column).Text}={sheet.GetRange(r, area.ToColumn).Text}"));
    }

    private string Rows(PivotTable table, string sheet = "P") => Rows(_x.GetSheet(sheet), table);

    private ExcelOperator Reopen()
    {
        _x.SaveAs(_path);
        TemplateFile.AssertValid(_path);
        return new ExcelOperator(_path);
    }

    public static TheoryData<string, string> Filters => new()
    {
        { "top 1", "D=70 Grand Total=70" },
        // Both of the second place stay.
        { "top 2", "B=35 C=35 D=70 Grand Total=140" },
        { "bottom 1", "F=-10 Grand Total=-10" },
        // Here only as many as are needed for the sum.
        { "sum 71", "B=35 D=70 Grand Total=105" },
        { ">32", "B=35 C=35 D=70 Grand Total=140" },
        { "between 30 35", "A=30 B=35 C=35 Grand Total=100" },
        { "label A-C", "A=30 B=35 C=35 Grand Total=100" },
        { "label not c", "A=30 B=35 D=70 E= F=-10 Grand Total=125" },
    };

    [Theory, MemberData(nameof(Filters))]
    public void FiltersItems(string name, string expected)
    {
        var filter = name switch
        {
            "top 1" => F.Top(1), "top 2" => F.Top(2), "bottom 1" => F.Bottom(1), "sum 71" => F.Top(71, PivotRank.Sum), ">32" => F.ByValue(C.GreaterThan, 32),
            "between 30 35" => F.ByValue(C.Between, 30, 35), "label A-C" => F.ByLabel(C.Between, "A", "C"), _ => F.ByLabel(C.NotEqual, "c"),
        };
        var table = Pivot(new() { Rows = [new("Reg") { Conditions = [filter] }] });
        Assert.Equal(expected, Rows(table));
        using var y = Reopen();
        var read = y.GetSheet("P").PivotTables[0];
        read.Refresh();
        Assert.Equal(expected, Rows(y.GetSheet("P"), read));
    }

    [Fact]
    public void FiltersDatesAndInnerFields()
    {
        var days = Pivot(new() { Rows = [new("Day") { Conditions = [F.ByDate(C.GreaterThan, new(2026, 4, 1))] }] });
        Assert.EndsWith("Grand Total=30", Rows(days));
        Assert.Equal(5, days.Range.RowCount);
        var inner = Pivot(new() { Rows = ["Reg", new("Prod") { Conditions = [F.ByValue(C.GreaterThan, 25)] }] }, "Q");
        Assert.Equal("B=30 p=30 C=35 q=35 D=70 p=30 r=40 Grand Total=135", Rows(inner, "Q"));
    }

    [Fact]
    public void ARefreshAppliesFiltersToNewValues()
    {
        var table = Pivot(new() { Rows = [new("Reg") { Conditions = [F.Top(1)] }] });
        _x.GetSheet("Data").GetRange("D2").Value = 500;
        table.Refresh();
        Assert.Equal("A=520 Grand Total=520", Rows(table));
    }

    [Fact]
    public void SortsByValues()
    {
        // The order of equal values is that of Excel's own sorting.
        var up = Pivot(new() { Rows = [new("Reg") { SortBy = "S", Sort = PivotSort.Ascending }] });
        Assert.StartsWith("F=-10 E= A=30 ", Rows(up));
        Assert.EndsWith(" D=70 Grand Total=160", Rows(up));
        var down = Pivot(new() { Rows = [new("Prod") { SortBy = "S", Sort = PivotSort.Descending }] }, "Q");
        Assert.Equal("p=70 q=55 r=45 s=-10 Grand Total=160", Rows(down, "Q"));
        using var y = Reopen();
        var read = y.GetSheet("Q").PivotTables[0];
        y.GetSheet("Data").GetRange("D11").Value = 1000;
        read.Refresh();
        Assert.Equal("s=1000 p=70 q=55 r=45 Grand Total=1170", Rows(y.GetSheet("Q"), read));
    }

    [Fact]
    public void AddsCalculatedItems()
    {
        var table = Pivot(new() { Rows = ["Reg"], Columns = ["Prod"], HasRowTotals = false, CalculatedItems = [new("Reg", "Coast", "=A+B*2")] });
        var sheet = _x.GetSheet("P");
        var area = table.Range;
        int row = Enumerable.Range(area.Row, area.RowCount).Single(r => sheet.GetRange(r, 1).Text == "Coast");
        Assert.Equal("70 20 10", string.Join(" ", Enumerable.Range(2, 3).Select(c => sheet.GetRange(row, c).Text)));
        using var y = Reopen();
        var read = y.GetSheet("P").PivotTables[0];
        y.GetSheet("Data").GetRange("D2").Value = 11;
        read.Refresh();
        Assert.Equal("71", y.GetSheet("P").GetRange(row, 2).Text);
    }

    [Fact]
    public void RefusesCalculatedItemsExcelDoesNotAllow()
    {
        PivotCalculatedItem[] items = [new("Reg", "X", "=A+B")];
        Assert.ThrowsAny<Exception>(() => Pivot(new() { Rows = ["Reg", new("Day") { GroupBy = PivotGrouping.Months }], CalculatedItems = items }));
        Assert.ThrowsAny<Exception>(() => Pivot(new() { Rows = ["Reg"], Values = [new("Sales", PivotFunction.Average)], CalculatedItems = items }, "Q"));
        Assert.ThrowsAny<Exception>(() => Pivot(new() { Rows = ["Prod"], Filters = ["Reg"], CalculatedItems = items }, "R"));
    }

    [Fact]
    public void TimelinesFilterByDays()
    {
        var table = Pivot(new() { Rows = ["Reg"] });
        var timeline = table.AddTimeline("Day");
        timeline.Level = TimelineLevel.Quarters;
        timeline.Select(new DateTime(2026, 2, 1), new DateTime(2026, 3, 31));
        Assert.Equal("B=35 C=35 Grand Total=70", Rows(table));
        using var y = Reopen();
        var read = y.GetSheet("P").GetTimeline("Day");
        Assert.Equal(("Day", TimelineLevel.Quarters, new DateTime(2026, 2, 1), new DateTime(2026, 3, 31)), (read.Field, read.Level, read.StartDate, read.EndDate));
        read.PivotTables.Single().Refresh();
        Assert.Equal("B=35 C=35 Grand Total=70", Rows(y.GetSheet("P"), read.PivotTables[0]));
        read.SelectAll();
        Assert.EndsWith("Grand Total=160", Rows(y.GetSheet("P"), read.PivotTables[0]));
        read.Delete();
        Assert.Empty(y.GetSheet("P").GetTimelines());
        y.SaveAs(_path);
        TemplateFile.AssertValid(_path);
    }

    [Fact]
    public void ATimelineServesSeveralTablesAndCopies()
    {
        var (one, two) = (Pivot(new() { Rows = ["Reg"] }), Pivot(new() { Rows = ["Prod"] }, "Q"));
        var timeline = one.AddTimeline("Day");
        timeline.Connect(two);
        timeline.Select(new DateTime(2027, 1, 1), new DateTime(2027, 12, 31));
        Assert.Equal("r=40 s=-10 Grand Total=30", Rows(two, "Q"));
        // Another view of the same field shares the filter, and no two of them have the same name.
        var slicer = one.AddSlicer("Prod");
        slicer.Select("r");
        Assert.Equal("D=40 E= Grand Total=40", Rows(one));
        Assert.NotEqual(timeline.Name, one.AddTimeline("Day").Name);
        _x.CopySheets("P");
        using var y = Reopen();
        var names = y.GetSheetNames().SelectMany(n => y.GetSheet(n).GetTimelines().Select(t => t.Name).Concat(y.GetSheet(n).GetSlicers().Select(s => s.Name))).ToList();
        Assert.Equal(6, names.Count);
        Assert.Equal(6, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Empty(y.GetSheet("P").SavePdf(new MemoryStream()).Omissions);
    }

    [Fact]
    public void TimelinesNeedDates()
    {
        var table = Pivot(new() { Rows = ["Reg"] });
        Assert.ThrowsAny<Exception>(() => table.AddTimeline("Prod"));
        Assert.Empty(table.Timelines);
    }

    [Theory]
    [InlineData("\"S\",P!A3", "160")]
    [InlineData("\"S\",P!A3,\"Reg\",\"A\"", "30")]
    [InlineData("\"S\",P!A3,\"Reg\",\"D\",\"Prod\",\"r\"", "40")]
    [InlineData("\"Sales\",P!B5,\"Prod\",\"q\"", "55")]
    [InlineData("\"S\",P!A3,\"Reg\",\"D\",\"Prod\",\"q\"", "0")]
    [InlineData("\"S\",P!A3,\"Reg\",\"Nowhere\"", "#REF!")]
    [InlineData("\"S\",Data!A1", "#REF!")]
    public void GetPivotData(string arguments, string expected)
    {
        Pivot(new() { Rows = ["Reg"], Columns = ["Prod"] });
        var cell = _x.GetSheet("Data").GetRange("H1");
        cell.SetFormula($"=GETPIVOTDATA({arguments})");
        _x.Calculate();
        Assert.Equal(expected, cell.Text);
    }

    [Theory]
    // Values belong to an item of a filter only when it is the only one selected.
    [InlineData("one", "\"Prod\",\"p\"", "70")]
    [InlineData("one", "\"Prod\",\"p\",\"Reg\",\"A\"", "10")]
    [InlineData("one", "\"Prod\",\"q\"", "#REF!")]
    [InlineData("one", "\"Prod\",\"q\",\"Prod\",\"p\"", "70")]
    [InlineData("one", "\"Prod\",\"p\",\"Prod\",\"none\"", "#REF!")]
    [InlineData("all", "\"Prod\",\"p\"", "#REF!")]
    [InlineData("two", "\"Prod\",\"p\"", "#REF!")]
    // Ranges go by their lower bound.
    [InlineData("numbers", "\"Qty\",3", "30")]
    [InlineData("numbers", "\"Qty\",4", "#REF!")]
    [InlineData("numbers", "\"Qty\",\"3-4\"", "30")]
    [InlineData("numbers", "\"Qty\",7", "40")]
    [InlineData("numbers", "\"Qty\",2.5", "30")]
    [InlineData("numbers", "\"Qty\",1", "95")]
    [InlineData("tenths", "\"Qty\",0.3", "30")]
    [InlineData("tenths", "\"Qty\",0.35", "#REF!")]
    [InlineData("months", "\"Months (Day)\",2", "35")]
    [InlineData("months", "\"Months (Day)\",2.9", "35")]
    [InlineData("months", "\"Months (Day)\",5", "#REF!")]
    [InlineData("years", "\"Years (Day)\",2027", "30")]
    [InlineData("years", "\"Years (Day)\",1", "#REF!")]
    [InlineData("weeks", "\"Days (Day)\",DATE(2026,1,8)", "30")]
    [InlineData("weeks", "\"Days (Day)\",DATE(2026,1,12)", "#REF!")]
    // An outer field may be left out when only one line has the items.
    [InlineData("nested", "\"Prod\",\"s\"", "-10")]
    [InlineData("nested", "\"Prod\",\"p\"", "#REF!")]
    [InlineData("nested", "\"Reg\",\"D\",\"Prod\",\"r\"", "40")]
    public void GetPivotDataOfFiltersAndGroups(string kind, string pairs, string expected)
    {
        PivotField Group(string column, PivotGrouping by, double width = 1, double? from = null) => new(column) { GroupBy = by, GroupInterval = width, GroupStart = from };
        if (kind == "tenths") for (int r = 2; r <= 11; r++) _x.GetSheet("Data").GetRange(r, 5).Value = (r - 1) / 10d;
        Pivot(kind switch
        {
            "one" => new() { Rows = ["Reg"], Filters = [new("Prod") { Only = ["p"] }] },
            "two" => new() { Rows = ["Reg"], Filters = [new("Prod") { Only = ["p", "q"] }] },
            "all" => new() { Rows = ["Reg"], Filters = ["Prod"] },
            "numbers" => new() { Rows = [Group("Qty", PivotGrouping.Numbers, 2, 3)] },
            "tenths" => new() { Rows = [Group("Qty", PivotGrouping.Numbers, 0.1, 0)] },
            "months" => new() { Rows = [Group("Day", PivotGrouping.Months)] },
            "years" => new() { Rows = [Group("Day", PivotGrouping.Years)] },
            "weeks" => new() { Rows = [Group("Day", PivotGrouping.Days, 7)] },
            _ => new() { Rows = ["Reg", "Prod"] },
        });
        var cell = _x.GetSheet("Data").GetRange("H1");
        // Below the filters.
        cell.SetFormula($"=GETPIVOTDATA(\"S\",P!A{_x.GetSheet("P").PivotTables[0].Range.Row},{pairs})");
        _x.Calculate();
        Assert.Equal(expected, cell.Text);
    }

    [Theory]
    [InlineData(8, "<3=95 3-4=30 5-6=-10 7-8=40 >9=5 Grand Total=160")]
    [InlineData(9, "<3=95 3-4=30 5-6=-10 7-9=45 Grand Total=160")]
    public void TheLastRangeOfNumbersEndsLikeInExcel(double end, string expected)
        => Assert.Equal(expected, Rows(Pivot(new() { Rows = [new("Qty") { GroupBy = PivotGrouping.Numbers, GroupInterval = 2, GroupStart = 3, GroupEnd = end }] })));
}
