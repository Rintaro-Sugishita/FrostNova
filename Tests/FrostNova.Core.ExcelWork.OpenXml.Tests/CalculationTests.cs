using System.Globalization;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Formula results: correct where supported, and absent rather than wrong elsewhere.</summary>
public sealed class CalculationTests : IDisposable
{
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    /// <summary>Calculate one formula on a sheet with a small list in A1:C5 and return the stored result.</summary>
    private static (string? type, string? value, int uncalculated) Calculate(string formula)
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        (double, double, string)[] rows = [(1, 10.5, "apple"), (2, 20.5, "banana"), (3, 30.5, "cherry"), (4, 40.5, "apple"), (6, 60.5, "りんご")];
        for (int i = 0; i < rows.Length; i++)
        {
            sheet.SetValue(i + 1, 1, rows[i].Item1);
            sheet.SetValue(i + 1, 2, rows[i].Item2);
            sheet.SetValue(i + 1, 3, rows[i].Item3);
        }
        sheet.SetValue(1, 5, new DateTime(2026, 12, 24));
        sheet.GetRange("H1").SetFormula(formula);
        excel.Calculate();
        var cell = sheet.WorksheetPart.Worksheet!.Descendants<DocumentFormat.OpenXml.Spreadsheet.Cell>().Single(c => c.CellReference == "H1");
        return (cell.DataType?.InnerText, cell.CellValue?.Text, excel.UncalculatedCells.Count);
    }

    [Theory]
    [InlineData("SUM(A:A)", null, "16")]
    [InlineData("SUM(A1:A3,10,\"5\",TRUE)", null, "22")]
    [InlineData("SUMIFS(B1:B5,C1:C5,\"apple\",A1:A5,\">1\")", null, "40.5")]
    [InlineData("SUMPRODUCT((C1:C5=\"apple\")*B1:B5)", null, "51")]
    [InlineData("COUNTIF(C1:C5,\"り*\")", null, "1")]
    [InlineData("VLOOKUP(5,A1:B5,2)", null, "40.5")]
    [InlineData("VLOOKUP(9,A1:B5,2,FALSE)", "e", "#N/A")]
    [InlineData("INDEX(B1:B5,MATCH(\"cherry\",C1:C5,0))", null, "30.5")]
    [InlineData("XLOOKUP(\"りんご\",C1:C5,B1:B5)", null, "60.5")]
    [InlineData("XLOOKUP(5,A1:A5,B1:B5,,1)", null, "60.5")]
    [InlineData("XLOOKUP(\"none\",C1:C5,B1:B5,\"-\")", "str", "-")]
    [InlineData("IF(A1=1,\"yes\",UNKNOWN(1))", "str", "yes")]
    [InlineData("IFERROR(1/0,\"err\")", "str", "err")]
    [InlineData("A1/0", "e", "#DIV/0!")]
    [InlineData("SQRT(-1)", "e", "#NUM!")]
    [InlineData("ROUND(2.675,2)", null, "2.68")]
    [InlineData("-2^2", null, "4")]
    [InlineData("0.1+0.2=0.3", "b", "1")]
    [InlineData("A1=TRUE", "b", "0")]
    [InlineData("\"x\"&A1&TRUE&1.5", "str", "x1TRUE1.5")]
    [InlineData("LEN(\"日本語\")", null, "3")]
    [InlineData("TEXT(E1,\"yyyy年m月d日\")", "str", "2026年12月24日")]
    [InlineData("TEXT(1234567.891,\"#,##0.0\")", "str", "1,234,567.9")]
    [InlineData("EOMONTH(E1,2)", null, "46446")]
    [InlineData("Z99", null, "0")]
    public void Result(string formula, string? type, string value)
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            // The result must not depend on the culture of the machine.
            foreach (var name in new[] { "ja-JP", "de-DE" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Assert.Equal((type, value, 0), Calculate(formula));
            }
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    /// <summary>Unknown functions, circular references and locale-dependent conversions yield no result.</summary>
    [Theory]
    [InlineData("UNKNOWN(1)")]
    [InlineData("H1+1")]
    [InlineData("\"2026/12/24\"+1")]
    [InlineData("IFERROR(UNKNOWN(1),0)")]
    [InlineData("VLOOKUP(20,B1:C5,1)+[1]Other!A1")]
    public void Unsupported_HasNoResult(string formula) => Assert.Equal((null, null, 1), Calculate(formula));

    /// <summary>Cells depending on an unsupported one lose their outdated result too, and Excel is asked to calculate.</summary>
    [Fact]
    public void Unsupported_LeavesDependentsToExcel()
    {
        _file.Edit(x =>
        {
            x.GetSheet("Report").GetRange("B4").SetFormula("UNKNOWN(1)");
            x.Calculate();
            Assert.Contains(x.UncalculatedCells, c => c is { SheetName: "Report", Address: "D9" });
        });
        var sheet = _file.Xml("xl/worksheets/sheet1.xml");
        Assert.Empty(sheet.Cell("D9").All("v"));
        Assert.Equal("40", sheet.Cell("D5").All("v").Single().Value);
        Assert.Equal("1", (string?)_file.Xml("xl/workbook.xml").All("calcPr").Single().Attribute("fullCalcOnLoad"));
    }

    /// <summary>A running total over many rows is a chain as long as the list.</summary>
    [Fact]
    public void LongChain_IsCalculated()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        const int rows = 20000;
        // Written upside down, so that the first formula depends on all others.
        sheet.SetValue(rows, 1, 1);
        for (int i = 1; i < rows; i++) sheet.GetRange(i, 1).SetFormula($"A{i + 1}+1");
        excel.Calculate();
        Assert.Empty(excel.UncalculatedCells);
        Assert.Equal((double)rows, Convert.ToDouble(sheet.GetValue(1, 1)));
    }

    /// <summary>A circle longer than the recursion limit is recognized instead of running forever.</summary>
    [Fact]
    public void LongCircle_HasNoResult()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        for (int i = 1; i <= 9000; i++) sheet.GetRange(i, 1).SetFormula($"A{i % 9000 + 1}+1");
        excel.Calculate();
        Assert.Equal(9000, excel.UncalculatedCells.Count);
    }

    [Fact]
    public void GetValue_AfterCalculate_ReturnsNewResult()
    {
        _file.EditReport(s => s.SetValue("B4", 5));
        using var excel = new ExcelOperator(_file.Path);
        Assert.Equal(590d, Convert.ToDouble(excel.GetSheet("Report").GetValue(9, 4)));
    }
}
