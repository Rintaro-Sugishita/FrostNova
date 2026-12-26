namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Dates and times keep their type, the format of the template, and work in formulas.</summary>
public sealed class DateTimeTests : IDisposable
{
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    public static TheoryData<object> Values => new()
    {
        new DateTime(2026, 12, 24, 13, 30, 15, 250), new DateOnly(2026, 12, 24), new TimeOnly(8, 30, 15), new TimeOnly(23, 59, 59, 999),
        new TimeSpan(36, 15, 0), new TimeSpan(0, 0, 1), TimeSpan.Zero, new TimeSpan(-1, -30, 0),
    };

    private static object? Read(Sheet sheet, string address, Type type)
        => typeof(Sheet).GetMethods().Single(m => m.Name == "GetValue" && m.IsGenericMethod && m.GetParameters() is [var p] && p.ParameterType == typeof(string)).MakeGenericMethod(type).Invoke(sheet, [address]);

    /// <summary>The value comes back in its own type, with and without a format in the template.</summary>
    [Theory]
    [MemberData(nameof(Values))]
    public void Value_KeepsType(object value)
    {
        _file.EditReport(s =>
        {
            s.GetRange("Z51").SetFormat("0.0");
            s.SetValue("Z50", value);
            s.SetValue("Z51", value);
        });
        using var excel = new ExcelOperator(_file.Path);
        var sheet = excel.GetSheet("Report");
        Assert.Equal(value, Read(sheet, "Z50", value.GetType()));
        Assert.Equal(value, Read(sheet, "Z51", value.GetType()));
        Assert.Equal(value, Read(sheet, "Z50", value is DateTime ? typeof(DateTime?) : typeof(Nullable<>).MakeGenericType(value.GetType())));
    }

    /// <summary>A number format of the template stays; only cells without one get a default.</summary>
    [Theory]
    [InlineData("h:mm")]
    [InlineData("[h]:mm")]
    [InlineData("ggge\"年\"m\"月\"d\"日\"")]
    public void SetValue_KeepsTemplateFormat(string format)
    {
        _file.EditReport(s => s.GetRange("Z50:Z53").SetFormat(format));
        var before = _file.Xml("xl/worksheets/sheet1.xml");
        _file.EditReport(s =>
        {
            s.SetValue("Z50", new DateTime(2026, 12, 24));
            s.SetValue("Z51", new DateOnly(2026, 12, 24));
            s.SetValue("Z52", new TimeOnly(8, 30));
            s.SetValue("Z53", TimeSpan.FromHours(30));
        });
        var after = _file.Xml("xl/worksheets/sheet1.xml");
        foreach (var cell in new[] { "Z50", "Z51", "Z52", "Z53" }) Assert.Equal((string?)before.Cell(cell).Attribute("s"), (string?)after.Cell(cell).Attribute("s"));
    }

    [Fact]
    public void Formula_CalculatesWithTimes()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        sheet.SetValue("A1", new TimeOnly(22, 0));
        sheet.SetValue("B1", new TimeOnly(6, 30));
        sheet.SetValue("C1", TimeSpan.FromHours(1));
        sheet.SetValue("D1", new DateTime(2026, 12, 24, 9, 0, 0));
        sheet.SetValue("E1", new DateTime(2026, 12, 25, 18, 45, 0));
        sheet.GetRange("F1").SetFormula("MOD(B1-A1,1)-C1");
        sheet.GetRange("G1").SetFormula("E1-D1");
        sheet.GetRange("H1").SetFormula("F1*24*1000");
        sheet.GetRange("I1").SetFormula("D1+C1");
        sheet.GetRange("J1").SetFormula("TEXT(G1,\"[h]:mm\")");
        excel.Calculate();
        Assert.Empty(excel.UncalculatedCells);
        Assert.Equal(new TimeSpan(7, 30, 0), sheet.GetValue<TimeSpan>("F1"));
        Assert.Equal(new TimeSpan(33, 45, 0), sheet.GetRange("G1").GetValue<TimeSpan>());
        Assert.Equal(7500, sheet.GetValue<double>("H1"), 6);
        Assert.Equal(new DateTime(2026, 12, 24, 10, 0, 0), sheet.GetValue<DateTime>("I1"));
        Assert.Equal("33:45", sheet.GetValue("J1"));
        // The number behind a formatted cell, and a snapshot of a range.
        Assert.Equal(1 / 24d, sheet.GetValue<double>("C1"), 12);
        Assert.Equal(TimeSpan.FromHours(1), sheet.GetRange("A1:C1").GetRangeValue().GetValue<TimeSpan>("C1"));
    }

    [Fact]
    public void GetValue_WithoutDate_ReturnsDefault()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        sheet.SetValue("A1", "text");
        sheet.SetValue("A2", "8:30");
        sheet.SetValue("A3", 1e300);
        sheet.SetValue("A4", -1);
        Assert.Null(sheet.GetValue<TimeSpan?>("Z99"));
        Assert.Null(sheet.GetValue<DateOnly?>("A1"));
        Assert.Equal(new TimeSpan(8, 30, 0), sheet.GetValue<TimeSpan?>("A2"));
        Assert.Equal(new TimeOnly(8, 30), sheet.GetValue<TimeOnly?>("A2"));
        Assert.Null(sheet.GetValue<DateTime?>("A3"));
        Assert.Null(sheet.GetValue<TimeSpan?>("A3"));
        Assert.Null(sheet.GetValue<DateTime?>("A4"));
    }

    /// <summary>With the 1904 calendar dates have other numbers, but durations do not.</summary>
    [Fact]
    public void Calendar1904_KeepsValues()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var workbook = excel.Document.WorkbookPart!.Workbook!;
        (workbook.WorkbookProperties ??= new()).Date1904 = true;
        var sheet = excel.GetSheet(1);
        sheet.SetValue("A1", new DateOnly(2026, 12, 24));
        sheet.SetValue("A2", new TimeSpan(30, 0, 0));
        sheet.SetValue("A3", new TimeOnly(8, 30));
        Assert.Equal(new DateOnly(2026, 12, 24), sheet.GetValue<DateOnly>("A1"));
        Assert.Equal(new TimeSpan(30, 0, 0), sheet.GetValue<TimeSpan>("A2"));
        Assert.Equal(new TimeOnly(8, 30), sheet.GetValue<TimeOnly>("A3"));
    }
}