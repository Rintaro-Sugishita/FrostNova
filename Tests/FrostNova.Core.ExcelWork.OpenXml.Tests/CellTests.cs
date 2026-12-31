using FrostNova.Core.ExcelWork.Internal;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Values, formulas and copying.</summary>
public sealed class CellTests : IDisposable
{
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    public static TheoryData<object, object> Values => new()
    {
        { "text", "text" }, { " a\n b ", " a\n b " }, { "日本語 & <tag> 😀", "日本語 & <tag> 😀" }, { "a\u0001b_x0041_", "a\u0001b_x0041_" },
        { 12, 12d }, { 1.5m, 1.5 }, { 1e-7, 1e-7 }, { true, true },
        { new DateTime(2026, 12, 24), new DateTime(2026, 12, 24) }, { new DateTime(2026, 12, 24, 13, 30, 0), new DateTime(2026, 12, 24, 13, 30, 0) },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void Value_SurvivesSaveAndLoad(object value, object expected)
    {
        _file.EditReport(s => s.SetValue("Z50", value));
        using var excel = new ExcelOperator(_file.Path);
        Assert.Equal(expected, excel.GetSheet("Report").GetValue("Z50"));
    }

    /// <summary>The reading of a Japanese string is not part of its value.</summary>
    [Fact]
    public void GetValue_IgnoresPhoneticText()
    {
        using var excel = new ExcelOperator(_file.Path);
        Assert.Equal("合計", excel.GetSheet("Report").GetValue("A9"));
    }

    /// <summary>NaN cannot be written as a number; it becomes an Excel error value.</summary>
    [Fact]
    public void SetValue_NaN_BecomesError()
    {
        _file.EditReport(s => s.SetValue("Z1", double.NaN));
        Assert.Equal("#NUM!", _file.Xml("xl/worksheets/sheet1.xml").Cell("Z1").Value);
    }

    /// <summary>Overwriting the cell that defines a shared formula keeps the formulas of the others.</summary>
    [Fact]
    public void SetValue_OnSharedFormulaMaster_KeepsOtherFormulas()
    {
        _file.EditReport(s => s.SetValue("D4", 0));
        var sheet = _file.Xml("xl/worksheets/sheet1.xml");
        Assert.Null(sheet.Formula("D4"));
        Assert.Equal("B5*C5", sheet.Formula("D5"));
        Assert.Equal("B8*C8", sheet.Formula("D8"));
    }

    /// <summary>After an edit all results are current, and Excel has no reason to recalculate.</summary>
    [Fact]
    public void Edit_StoresNewResults()
    {
        _file.EditReport(s => s.SetValue("B4", 5));
        var report = _file.Xml("xl/worksheets/sheet1.xml");
        Assert.Equal("50", report.Cell("D4").All("v").Single().Value);
        Assert.Equal("590", report.Cell("D9").All("v").Single().Value);
        var other = _file.Xml("xl/worksheets/sheet2.xml");
        Assert.Equal("19", other.Cell("B1").All("v").Single().Value);
        Assert.Equal("590Report!D9", other.Cell("B2").All("v").Single().Value);
        Assert.Equal("6", other.Cell("G1").All("v").Single().Value);
        var calculation = _file.Xml("xl/workbook.xml").All("calcPr").Single();
        Assert.Null(calculation.Attribute("fullCalcOnLoad"));
        Assert.Equal("191029", (string?)calculation.Attribute("calcId"));
    }

    [Fact]
    public void SetFormula_AddsPrefixOfNewFunctions()
    {
        _file.EditReport(s => s.GetRange("Z1").SetFormula("=XLOOKUP(\"XLOOKUP(\",A4:A8,B4:B8)+SUM(B4:B8)"));
        Assert.Equal("_xlfn.XLOOKUP(\"XLOOKUP(\",A4:A8,B4:B8)+SUM(B4:B8)", _file.Xml("xl/worksheets/sheet1.xml").Formula("Z1"));
    }

    [Fact]
    public void SetFormulaR1C1_ConvertsReferences()
    {
        _file.EditReport(s => s.GetRange("Z5:Z6").SetFormulaR1C1("=RC[-1]+R1C2+R[-1]C&\"RC\""));
        var sheet = _file.Xml("xl/worksheets/sheet1.xml");
        Assert.Equal("Y5+$B$1+Z4&\"RC\"", sheet.Formula("Z5"));
        Assert.Equal("Y6+$B$1+Z5&\"RC\"", sheet.Formula("Z6"));
    }

    /// <summary>Copying carries formats, merges and formulas with relative references.</summary>
    [Fact]
    public void CopyToRange_CopiesFormulasStylesAndMerges()
    {
        _file.EditReport(s =>
        {
            s.GetRange("A8:D8").CopyToRange(s.GetRange("A50"));
            s.GetRange("A11:B12").CopyToRange(s.GetRange("D11"));
        });
        var sheet = _file.Xml("xl/worksheets/sheet1.xml");
        Assert.Equal("B50*C50", sheet.Formula("D50"));
        Assert.Equal((string?)sheet.Cell("A11").Attribute("s"), (string?)sheet.Cell("D11").Attribute("s"));
        Assert.Contains("D11:E12", sheet.All("mergeCell").Select(m => (string?)m.Attribute("ref")));
    }

    /// <summary>Renaming a header cell keeps the table definition consistent.</summary>
    [Fact]
    public void TableHeader_FollowsCell()
    {
        _file.Edit(x => x.GetSheet("Other Sheet").SetValue("D1", "Renamed"));
        Assert.Equal(["Renamed", "Value"], _file.Xml("xl/tables/table1.xml").All("tableColumn").Select(c => (string)c.Attribute("name")!));
    }

    /// <summary>A new list rule replaces the old one on its cells only.</summary>
    [Fact]
    public void AddListValidation_ReplacesOverlappingRule()
    {
        _file.EditReport(s => s.GetRange("A6").AddListValidation(["a", "b"]));
        Assert.Equal(["A4:A5 A7:A8", "A6"], _file.Xml("xl/worksheets/sheet1.xml").All("dataValidation").Select(v => (string)v.Attribute("sqref")!));
    }

    [Theory]
    [InlineData("yyyy/m/d", true)]
    [InlineData("[$-411]ggge\"年\"m\"月\"d\"日\"", true)]
    [InlineData("[h]:mm", true)]
    [InlineData("#,##0;[Red]-#,##0", false)]
    [InlineData("0.00E+00", false)]
    [InlineData("0\"day\"", false)]
    [InlineData("General", false)]
    [InlineData("_($* #,##0_)", false)]
    public void IsDateCode_RecognizesDates(string code, bool expected) => Assert.Equal(expected, StyleStore.IsDateCode(code));
}
