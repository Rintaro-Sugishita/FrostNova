using System.Globalization;
using System.IO.Compression;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Formulas that fill as many cells as their results need.</summary>
public sealed class SpillTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xlsx");
    private readonly ExcelOperator _excel = new();
    private readonly Sheet _sheet;

    public SpillTests()
    {
        _excel.Open();
        _sheet = _excel.GetSheet(1);
        _sheet.Name = "Data";
        _sheet.GetRange("A1:C5").Value = new object?[,] { { "Apple", "Fruit", 120 }, { "Leek", "Veg", 80 }, { "Pear", "Fruit", 150 }, { "Kale", "Veg", 95 }, { "Plum", "Fruit", 60 } };
    }

    public void Dispose()
    {
        _excel.Dispose();
        File.Delete(_path);
    }

    private static string Text(Sheet s, string range)
    {
        var r = s.GetRange(range);
        return string.Join("/", Enumerable.Range(r.Row, r.RowCount).Select(i => string.Join(",", Enumerable.Range(r.Column, r.ColumnCount).Select(c => Convert.ToString(s.GetValue(i, c), CultureInfo.InvariantCulture)))));
    }

    private ExcelOperator Reopened()
    {
        _excel.SaveAs(_path);
        var x = new ExcelOperator(_path);
        Assert.Empty(new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(x.GetSheet(1).WorksheetPart).Select(e => e.Description));
        return x;
    }

    private string Part(string name)
    {
        using var zip = ZipFile.OpenRead(_path);
        using var reader = new StreamReader(zip.Entries.Single(e => e.FullName.StartsWith("xl/") && e.Name.EndsWith(".xml") && (e.Name == name || Path.GetFileNameWithoutExtension(e.Name).TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9') == name)).Open());
        return reader.ReadToEnd();
    }

    // What Excel 2021 shows for the same formulas.
    [Theory]
    [InlineData("=FILTER(A1:C5,C1:C5>90)", "E1:G3", "Apple,Fruit,120/Pear,Fruit,150/Kale,Veg,95")]
    [InlineData("SORT(UNIQUE(B1:B5))", "E1:E2", "Fruit/Veg")]
    [InlineData("SEQUENCE(3,2)", "E1:F3", "1,2/3,4/5,6")]
    [InlineData("C1:C5*2", "E1:E5", "240/160/300/190/120")]
    [InlineData("A1:A2&\"-\"&B1:B2", "E1:E2", "Apple-Fruit/Leek-Veg")]
    [InlineData("SORTBY(A1:A5,C1:C5,-1)", "E1:E5", "Pear/Apple/Kale/Leek/Plum")]
    [InlineData("XLOOKUP(\"Pear\",A1:A5,B1:C5)", "E1:F1", "Fruit,150")]
    [InlineData("VLOOKUP(A1:A3,A1:C5,3,FALSE)", "E1:E3", "120/80/150")]
    [InlineData("TRANSPOSE(A1:C2)", "E1:F3", "Apple,Leek/Fruit,Veg/120,80")]
    [InlineData("LET(x,C1:C5,FILTER(x,x>70))", "E1:E4", "120/80/150/95")]
    [InlineData("A4:A7", "E1:E4", "Kale/Plum/0/0")]
    [InlineData("SUM(C1:C5*2)", "E1:E1", "1010")]
    [InlineData("@C1:C5", "E1:E1", "120")]
    [InlineData("@SEQUENCE(3)+1", "E1:E1", "2")]
    [InlineData("{1,2;3,4}", "E1:F2", "1,2/3,4")]
    public void Result_FillsTheCellsItNeeds(string formula, string range, string expected)
    {
        _sheet.GetRange("E1").SetDynamicFormula(formula);
        using var x = Reopened();
        Assert.Equal(expected, Text(x.GetSheet(1), range));
        Assert.Equal(range == "E1:E1" ? "E1" : range, x.GetSheet(1).GetRange("E1").SpillRange!.Address);
        Assert.Equal(formula.TrimStart('='), x.GetSheet(1).GetRange("E1").Formula);
        Assert.Contains("XLDAPR", Part("metadata"));
        Assert.Equal(15 + x.GetSheet(1).GetRange(range).RowCount * x.GetSheet(1).GetRange(range).ColumnCount, x.GetSheet(1).WorksheetPart.Worksheet!.Descendants<Cell>().Count(c => c.CellValue != null));
    }

    [Fact]
    public void Unique_OfALongList()
    {
        using var x = new ExcelOperator();
        x.Open();
        var s = x.GetSheet(1);
        var values = new object[60000, 1];
        for (int i = 0; i < 60000; i++) values[i, 0] = i % 2 == 0 ? $"item{i % 30000}" : i % 4 == 1 ? $"ITEM{i % 30000 - 1}" : 0.1 * (i % 7) + 0.2;
        s.GetRange("A1:A60000").Value = values;
        s.GetRange("C1").SetFormula("UNIQUE(A1:A60000)");
        x.Calculate();
        Assert.Empty(x.UncalculatedCells);
        Assert.Equal("C1:C15007", s.GetRange("C1").SpillRange!.Address);
    }

    [Fact]
    public void SetFormula_SpillsFunctionsThatReturnLists_Only()
    {
        _sheet.GetRange("E1").SetFormula("FILTER(A1:A5,C1:C5>90)");
        _sheet.GetRange("F1").SetFormula("C1:C5*2");
        _sheet.GetRange("G1").SetFormula("\"SORT(\"&A1");
        _sheet.GetRange("H2").SetFormula("SUM(E1#)+COUNTA(Data!$E$1#)");
        using var x = Reopened();
        var s = x.GetSheet(1);
        Assert.Equal("Apple/Pear/Kale", Text(s, "E1:E3"));
        Assert.Equal("240,SORT(Apple", Text(s, "F1:G1"));
        Assert.Equal((null, null, 3.0), (s.GetRange("F1").SpillRange, s.GetRange("G1").SpillRange, s.GetValue("H2")));
        Assert.Equal("SUM(E1#)+COUNTA(Data!$E$1#)", s.GetRange("H2").Formula);
        Assert.Contains("_xlfn.ANCHORARRAY(Data!$E$1)", s.WorksheetPart.Worksheet!.OuterXml);
    }

    [Fact]
    public void Results_GrowAndShrink_WithTheData()
    {
        _sheet.GetRange("E1").SetFormula("FILTER(A1:A5,C1:C5>90)");
        _sheet.GetRange("F1").SetFormula("SEQUENCE(ROWS(E1#))");
        _sheet.GetRange("G1").SetDynamicFormula("F1#*10");
        _sheet.GetRange("H1").SetFormula("COUNTA(E1:E9)&\" \"&SUM(G1:G9)");
        using var x = Reopened();
        var s = x.GetSheet(1);
        Assert.Equal("Apple,1,10,3 60/Pear,2,20,/Kale,3,30,/,,,", Text(s, "E1:H4"));
        s.SetValue("C2", 500);
        s.SetValue("C5", 500);
        x.Calculate();
        Assert.Equal("Apple,1,10,5 150/Leek,2,20,/Pear,3,30,/Kale,4,40,/Plum,5,50,", Text(s, "E1:H5"));
        s.GetRange("C1:C4").Value = new object?[,] { { 1 }, { 1 }, { 1 }, { 1 } };
        x.Calculate();
        Assert.Equal("Plum,1,10,1 10/,,,/,,,", Text(s, "E1:H3"));
        Assert.Empty(x.UncalculatedCells);
    }

    [Fact]
    public void AnythingInTheWay_BlocksTheResult()
    {
        _sheet.GetRange("E1").SetFormula("SEQUENCE(3)");
        _sheet.GetRange("F1").SetFormula("ERROR.TYPE(E1)");
        _sheet.GetRange("G1").SetFormula("IFERROR(E1#,\"blocked\")");
        _excel.Calculate();
        Assert.Equal("1/2/3", Text(_sheet, "E1:E3"));
        _sheet.SetValue("E3", "mine");
        using (var x = Reopened())
        {
            var s = x.GetSheet(1);
            Assert.Equal(",9,blocked/,,/mine,,", Text(s, "E1:G3"));
            // Excel cannot open a file with #SPILL! in a cell.
            Assert.Equal("#VALUE!", s.WorksheetPart.Worksheet!.Descendants<Cell>().Single(c => c.CellReference == "E1").CellValue!.Text);
            Assert.Contains("fullCalcOnLoad=\"1\"", Part("workbook.xml"));
            s.SetValue("E3", null);
            x.Calculate();
            Assert.Equal("1/2/3", Text(s, "E1:E3"));
        }
        _sheet.SetValue("E3", null);
        _sheet.GetRange("E2:F2").Merge();
        _excel.Calculate();
        Assert.Equal("//", Text(_sheet, "E1:E3"));
        Assert.Equal("E1", _sheet.GetRange("E1").SpillRange!.Address);
    }

    [Fact]
    public void NothingFound_IsAnErrorFormulasCanHandle()
    {
        _sheet.GetRange("E1").SetFormula("FILTER(A1:A5,C1:C5>999)");
        _sheet.GetRange("F1").SetFormula("ERROR.TYPE(E1)");
        _sheet.GetRange("G1").SetFormula("IFERROR(FILTER(A1:A5,C1:C5>999),\"none\")");
        _sheet.GetRange("H1").SetFormula("FILTER(A1:A5,C1:C5>999,\"-\")");
        using var x = Reopened();
        Assert.Equal(",14,none,-", Text(x.GetSheet(1), "E1:H1"));
        Assert.Empty(x.UncalculatedCells);
    }

    [Fact]
    public void TwoResultsForOneCell_AreLeftToExcel_UnlessOneHadIt()
    {
        _sheet.GetRange("E1").SetFormula("SEQUENCE(3)");
        _excel.Calculate();
        _sheet.GetRange("D2").SetFormula("SEQUENCE(1,3)");
        _excel.Calculate();
        Assert.Empty(_excel.UncalculatedCells);
        Assert.Equal(",1,/,2,/,3,", Text(_sheet, "D1:F3"));
        _sheet.GetRange("H1").SetFormula("SEQUENCE(3)");
        _sheet.GetRange("G2").SetFormula("SEQUENCE(1,3)");
        _excel.Calculate();
        Assert.Equal(["H1", "G2"], _excel.UncalculatedCells.Select(c => c.Address));
    }

    [Fact]
    public void ReplacedOrMoved_LeavesNothingBehind()
    {
        _sheet.GetRange("E1").SetFormula("SEQUENCE(4)");
        _excel.Calculate();
        _sheet.InsertRow(3);
        _excel.Calculate();
        Assert.Equal("1/2/3/4/", Text(_sheet, "E1:E5"));
        _sheet.InsertRow(1);
        _excel.Calculate();
        Assert.Equal("/1/2/3/4/", Text(_sheet, "E1:E6"));
        _sheet.GetRange("E2").Value = "text";
        Assert.Equal("/text////", Text(_sheet, "E1:E6"));
    }

    [Fact]
    public void Copies_FillTheirOwnCells()
    {
        _sheet.GetRange("E1").SetFormula("SEQUENCE(3)*C1");
        _excel.Calculate();
        _sheet.GetRange("E1:E3").CopyToRange(_sheet.GetRange("G2"));
        _sheet.GetRange("E2:E3").CopyToRange(_sheet.GetRange("I1")); // only results: they stay as values
        _sheet.SetValue("E2", 7);
        _excel.CopySheet("Data").Name = "Copy";
        using var other = new ExcelOperator();
        other.Open();
        other.AddSheet(_sheet).Name = "Imported";
        _sheet.SetValue("E2", null);
        _excel.GetSheet("Copy").SetValue("E2", null);
        _excel.Calculate();
        foreach (var s in new[] { _sheet, _excel.GetSheet("Copy") }) Assert.Equal("120,,,,240/240,,240,,360/360,,480,,/,,720,,", Text(s, "E1:I4"));
        other.GetSheet("Imported").SetValue("E2", null);
        other.SaveAs(_path);
        using var x = new ExcelOperator(_path);
        Assert.Equal("120/240/360", Text(x.GetSheet("Imported"), "E1:E3"));
        Assert.Contains("XLDAPR", Part("metadata"));
    }

    [Fact]
    public void AlwaysCurrent_AndLeftToExcel()
    {
        _excel.CalculationMode = CalculationMode.Always;
        _sheet.GetRange("E1").SetFormula("FILTER(A1:A5,C1:C5>90)");
        Assert.Equal("Apple/Pear/Kale/", Text(_sheet, "E1:E4"));
        _sheet.SetValue("C1", 0);
        Assert.Equal("Pear/Kale//", Text(_sheet, "E1:E4"));
        Assert.Equal("E1:E2", _sheet.GetRange("E1").SpillRange!.Address);
        _excel.CalculationMode = CalculationMode.OnOpen;
        _sheet.SetValue("C1", 100);
        using var x = Reopened();
        Assert.Equal("///", Text(x.GetSheet(1), "E1:E4"));
        Assert.Equal("E1", x.GetSheet(1).GetRange("E1").SpillRange!.Address);
    }

    [Fact]
    public void EndlessChange_IsLeftToExcel()
    {
        // Each result makes the other one longer.
        _sheet.GetRange("E1").SetFormula("SEQUENCE(COUNT(F2:F900)+3)");
        _sheet.GetRange("F1").SetFormula("SEQUENCE(COUNT(E2:E900)+3)");
        _excel.Calculate();
        Assert.Equal(["E1", "F1"], _excel.UncalculatedCells.Select(c => c.Address));
    }

    [Fact]
    public void FilledTemplate_AndPdf_ShowTheResults()
    {
        _sheet.GetRange("A7").Value = "{{Title}}";
        _sheet.GetRange("E1").SetFormula("SORT(A1:A5)");
        _excel.Calculate();
        _sheet.Fill(new { Title = "Done" });
        _excel.Calculate();
        Assert.Equal("Apple/Kale/Leek/Pear/Plum/", Text(_sheet, "E1:E6"));
        _sheet.SetValue("E4", "x");
        using var pdf = new MemoryStream();
        Assert.Empty(_sheet.SavePdf(pdf).Omissions);
        Assert.Equal("#SPILL!", _sheet.GetRange("E1").Text);
    }
}
