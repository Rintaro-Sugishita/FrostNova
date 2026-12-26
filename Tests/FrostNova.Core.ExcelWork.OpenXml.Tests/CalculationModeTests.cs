using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

public class CalculationModeTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

    public void Dispose() => File.Delete(_path);

    private static ExcelOperator Book(CalculationMode mode)
    {
        var x = new ExcelOperator();
        x.Open();
        x.CalculationMode = mode;
        var s = x.GetSheet(1);
        for (int row = 1; row <= 5; row++) s.SetValue(row, 1, row);
        s.GetRange("A6").SetFormula("SUM(A1:A5)");
        s.GetRange("B1").SetFormula("A6*2");
        return x;
    }

    private (string? text, bool? recalculates) Stored(string address)
    {
        using var document = SpreadsheetDocument.Open(_path, false);
        var cell = document.WorkbookPart!.WorksheetParts.First().Worksheet!.Descendants<Cell>().Single(c => c.CellReference == address);
        return (cell.CellValue?.Text, document.WorkbookPart.Workbook!.CalculationProperties?.FullCalculationOnLoad?.Value);
    }

    [Fact]
    public void Always_GivesCurrentResultsAfterEveryChange()
    {
        using var x = Book(CalculationMode.Always);
        var s = x.GetSheet(1);
        Assert.Equal(30.0, s.GetValue("B1"));
        s.SetValue("A5", 10);
        Assert.Equal(40.0, s.GetValue<double>("B1"));

        // The formula moves with the inserted rows and still sums the same cells, plus the new ones between them.
        s.InsertRow(3, 2);
        Assert.Equal(20.0, s.GetValue("A8"));
        s.SetValue("A3", 100);
        Assert.Equal(120.0, s.GetValue("A8"));
        Assert.Equal(240.0, s.GetRange("B1").Value);
        Assert.Equal(240.0, ((object?[,])s.GetRange("A1:B8").Value!)[0, 1]);
        s.DeleteRow(3, 1);
        Assert.Equal(20.0, s.GetValue("A7"));
    }

    [Fact]
    public void Always_FollowsOtherSheetsAndReportsWhatItCannotCalculate()
    {
        using var x = Book(CalculationMode.Always);
        var other = x.AddSheet("他");
        other.GetRange("A1").SetFormula("sheet1!B1+1");
        Assert.Equal(31.0, other.GetValue("A1"));
        x.GetSheet(1).SetValue("A1", 11);
        Assert.Equal(51.0, other.GetValue("A1"));
        other.GetRange("A2").SetFormula("INFO(\"release\")&A1");
        Assert.Null(other.GetValue("A2"));
        Assert.Equal("A2", Assert.Single(x.UncalculatedCells).Address);
        x.SaveAs(_path);
        Assert.Equal("50", Stored("B1").text);
    }

    [Fact]
    public void OnSave_ReadsOldResultsUntilCalculated()
    {
        using var x = Book(CalculationMode.OnSave);
        var s = x.GetSheet(1);
        x.Calculate();
        s.SetValue("A1", 11);
        Assert.Equal(30.0, s.GetValue("B1"));
        x.SaveAs(_path);
        Assert.Equal(50.0, s.GetValue("B1"));
        Assert.Equal(("50", (bool?)null), Stored("B1"));
    }

    [Fact]
    public void OnOpen_LeavesTheResultsToExcel()
    {
        using var x = Book(CalculationMode.OnOpen);
        x.GetSheet(1).InsertRow(3, 2);
        x.SaveAs(_path);
        Assert.Equal(((string?)null, (bool?)true), Stored("B1"));
        using (var document = SpreadsheetDocument.Open(_path, false))
        {
            Assert.Equal(["A8*2", "SUM(A1:A7)"], document.WorkbookPart!.WorksheetParts.First().Worksheet!.Descendants<CellFormula>().Select(f => f.Text));
        }
        // Calculating by hand still stores results.
        x.Calculate();
        x.SaveAs(_path);
        Assert.Equal("30", Stored("B1").text);
    }

    [Fact]
    public void Never_KeepsTheResultsOfTheFile()
    {
        using var x = Book(CalculationMode.OnSave);
        x.SaveAs(_path);
        x.IsAutoCalculate = false;
        Assert.Equal(CalculationMode.Never, x.CalculationMode);
        x.GetSheet(1).SetValue("A1", 11);
        x.SaveAs(_path);
        Assert.Equal("30", Stored("B1").text);
        x.IsAutoCalculate = true;
        Assert.Equal(CalculationMode.OnSave, x.CalculationMode);
    }
}
