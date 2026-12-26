using System.Globalization;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Formula results: correct where supported, and absent rather than wrong elsewhere.</summary>
public sealed class CalculationTests : IDisposable
{
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    /// <summary>Calculate one formula on a sheet with a small list in A1:C5 and texts in D1:D5, and return the stored result.</summary>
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
        string[] texts = ["5", "５", "1,000", "1001-1", "2026/12/24"];
        for (int i = 0; i < texts.Length; i++) sheet.SetValue(i + 1, 4, texts[i]);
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
    // Dates in the order year, month, day mean the same everywhere.
    [InlineData("\"2026/12/24\"+1", null, "46381")]
    [InlineData("COUNTIF(D5,46380)", null, "1")]
    // A rounding remainder is dropped only by the last operation and by SUM and AVERAGE.
    [InlineData("0.1+0.2-0.3", null, "0")]
    [InlineData("(0.1+0.2-0.3)", null, "5.551115123125783E-17")]
    [InlineData("0.1+0.2-0.3=0", "b", "0")]
    [InlineData("IF(0.1+0.2-0.3,\"rest\",\"zero\")", "str", "rest")]
    [InlineData("(1+2^-49)-1", null, "1.7763568394002505E-15")]
    [InlineData("(1+2^-50)-1", null, "0")]
    [InlineData("SUM(0.1,0.2,-0.3)=0", "b", "1")]
    [InlineData("SUM(0.1,0.2,-0.3,0)", null, "5.551115123125783E-17")]
    [InlineData("SUM(3,14*2^-52,-3)", null, "0")]
    [InlineData("SUM(3,16*2^-52,-3)", null, "3.552713678800501E-15")]
    [InlineData("AVERAGE(0.1,0.2,-0.3)", null, "0")]
    [InlineData("-Z99", null, "0")]
    // Blank cells are day 0 of January 1900, and Excel's calendar has a February 29 in that year.
    [InlineData("YEAR(Z99)", null, "1900")]
    [InlineData("MONTH(Z99)", null, "1")]
    [InlineData("DAY(Z99)", null, "0")]
    [InlineData("DAY(60)", null, "29")]
    [InlineData("MONTH(61)", null, "3")]
    [InlineData("YEAR(-1)", "e", "#NUM!")]
    [InlineData("DAY(0.999995)", null, "1")]
    [InlineData("WEEKDAY(Z99)", null, "7")]
    [InlineData("WEEKDAY(E1)", null, "5")]
    [InlineData("EDATE(Z99,2)", null, "60")]
    [InlineData("EDATE(60,12)", null, "425")]
    [InlineData("EDATE(61,-1)", null, "32")]
    [InlineData("EDATE(Z99,-1)", "e", "#NUM!")]
    [InlineData("EOMONTH(Z99,0)", null, "31")]
    [InlineData("DATE(1900,3,0)", null, "60")]
    [InlineData("DATE(9999,12,32)", "e", "#NUM!")]
    [InlineData("TEXT(Z99,\"yyyy/mm/dd\")", "str", "1900/01/00")]
    // Numbers stored as text equal a number, but are not equal to "<>" of it either.
    [InlineData("COUNTIF(D1,5)", null, "1")]
    [InlineData("COUNTIF(D1,\"5\")", null, "1")]
    [InlineData("COUNTIF(D1,\"<>5\")", null, "1")]
    [InlineData("SUMIF(D1:D1,A1+4,B1:B1)", null, "10.5")]
    [InlineData("COUNTIF(D1:D5,6)", null, "0")]
    [InlineData("COUNTIF(D4,1001)", null, "0")]
    [InlineData("TRIM(\"　山田　　太郎 　\")", "str", "山田　太郎")]
    [InlineData("TRIM(\"a 　b\")", "str", "a b")]
    // Times: rounding to a step must not slip to the step below. All results are those of Excel.
    [InlineData("FLOOR(TIME(8,45,0),\"0:15\")=TIME(8,45,0)", "b", "1")]
    [InlineData("FLOOR(TIME(8,52,0),\"0:15\")=TIME(8,45,0)", "b", "1")]
    [InlineData("CEILING(TIME(8,30,0),\"0:15\")=TIME(8,30,0)", "b", "1")]
    [InlineData("MROUND(TIME(8,53,0),\"0:15\")=TIME(9,0,0)", "b", "1")]
    [InlineData("INT(TIME(8,1,0)*1440)", null, "481")]
    [InlineData("FLOOR(MOD(TIME(6,30,0)-TIME(22,0,0),1)-TIME(1,0,0),\"0:15\")*24", null, "7.5")]
    [InlineData("SMALL(A1:A5,5.5)", "e", "#NUM!")]
    [InlineData("INT(1000-3*2^-52*1000)", null, "999")]
    [InlineData("MOD(TIME(6,30,0)-TIME(22,0,0),1)*24", null, "8.500000000000002")]
    [InlineData("MOD(-3,2)", null, "1")]
    [InlineData("MOD(5.5,2.1)", null, "1.2999999999999998")]
    [InlineData("MROUND(1.25,0.1)", null, "1.3")]
    [InlineData("DAY(DATE(2026,1,0.7/0.05))", null, "14")]
    [InlineData("LEN(REPT(\"a\",0.7/0.05))", null, "13")]
    [InlineData("MROUND(-10,-3)", null, "-9")]
    [InlineData("CEILING(-2.1,-1)", null, "-3")]
    [InlineData("\"25:30\"+0", null, "1.0625")]
    [InlineData("TIMEVALUE(\"25:30\")", null, "0.0625")]
    [InlineData("TIMEVALUE(\"abc\")", "e", "#VALUE!")]
    [InlineData("TIME(0,0,86399)", "e", "#NUM!")]
    [InlineData("COUNTIF(E1,\">=9:00\")", null, "1")]
    [InlineData("TEXT(1.5,\"[h]:mm\")", "str", "36:00")]
    [InlineData("TEXT(0.05,\"[mm]\")", "str", "72")]
    [InlineData("TEXT(0.001,\"[m]:ss\")", "str", "1:26")]
    [InlineData("TEXT(1.5,\"[h]時間mm分\")", "str", "36時間00分")]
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
    [InlineData("\"24-Dec-2026\"+1")]
    [InlineData("IFERROR(UNKNOWN(1),0)")]
    [InlineData("VLOOKUP(20,B1:C5,1)+[1]Other!A1")]
    [InlineData("COUNTIF(D2,5)")]
    [InlineData("COUNTIF(D3,1000)")]
    [InlineData("D2+1")]
    [InlineData("\" 8:30\"+0")]
    [InlineData("\"8:75\"+0")]
    [InlineData("MROUND(3.15,0.1)")]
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

    /// <summary>Saving takes over results that are up to date, and calculates again after any change.</summary>
    [Fact]
    public void Save_FollowsLateChanges()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        sheet.SetValue("A1", 1);
        sheet.GetRange("B1").SetFormula("A1*10");
        excel.Calculate();
        sheet.AutoFit();
        sheet.SetValue("A1", 2);
        excel.SaveAs(_file.Path);
        Assert.Equal("20", _file.Xml("xl/worksheets/sheet1.xml").Cell("B1").All("v").Single().Value);

        // Changes through the Open XML SDK go unnoticed, so results are not trusted once its objects were handed out.
        var part = sheet.WorksheetPart;
        excel.Calculate();
        part.Worksheet!.Descendants<DocumentFormat.OpenXml.Spreadsheet.Cell>().Single(c => c.CellReference == "A1").CellValue = new("3");
        excel.SaveAs(_file.Path);
        Assert.Equal("30", _file.Xml("xl/worksheets/sheet1.xml").Cell("B1").All("v").Single().Value);
    }

    /// <summary>The usual way to show the sheet name; the answer names the file that is saved, not the template.</summary>
    [Fact]
    public void CellFileName_FollowsTheSavedFile()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        sheet.GetRange("A1").SetFormula("CELL(\"filename\",A1)");
        sheet.GetRange("A2").SetFormula("MID(A1,FIND(\"]\",A1)+1,31)");
        excel.Calculate();
        Assert.Equal(2, excel.UncalculatedCells.Count);

        excel.SaveAs(_file.Path);
        string folder = Path.GetDirectoryName(_file.Path)! + Path.DirectorySeparatorChar;
        Assert.Equal($"{folder}[{Path.GetFileName(_file.Path)}]{sheet.Name}", sheet.GetValue("A1"));
        Assert.Equal(sheet.Name, sheet.GetValue("A2"));

        var copy = folder + "copy-" + Path.GetFileName(_file.Path);
        try
        {
            excel.SaveAs(copy);
            Assert.Contains("[copy-", (string)sheet.GetValue("A1")!);
        }
        finally { File.Delete(copy); }
    }

    /// <summary>Readings as Excel stores them, with the results of Excel's PHONETIC.</summary>
    [Theory]
    [InlineData("山田ABC", 0, 2, "ヤマダ", null, "ヤマダABC")]
    [InlineData("山田ABC", 0, 2, "ヤマダ", "Hiragana", "やまだABC")]
    [InlineData("山田ABC", 0, 2, "ヤマダ", "halfwidthKatakana", "ﾔﾏﾀﾞABC")]
    [InlineData("ﾔﾏﾀﾞ商店", 4, 6, "ショウテン", null, "ヤマダショウテン")]
    [InlineData("りんご", 0, 0, null, null, "リンゴ")]
    public void Phonetic_UsesTheStoredReading(string text, int start, int end, string? reading, string? type, string expected)
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        var item = new DocumentFormat.OpenXml.Spreadsheet.InlineString(new DocumentFormat.OpenXml.Spreadsheet.Text(text));
        if (reading != null) item.Append(new DocumentFormat.OpenXml.Spreadsheet.PhoneticRun(new DocumentFormat.OpenXml.Spreadsheet.Text(reading)) { BaseTextStartIndex = (uint)start, EndingBaseIndex = (uint)end });
        if (type != null) item.Append(new DocumentFormat.OpenXml.Spreadsheet.PhoneticProperties { FontId = 0, Type = new() { InnerText = type } });
        sheet.SetValue("A1", "x");
        var cell = sheet.WorksheetPart.Worksheet!.Descendants<DocumentFormat.OpenXml.Spreadsheet.Cell>().Single();
        cell.CellValue = null;
        cell.DataType = DocumentFormat.OpenXml.Spreadsheet.CellValues.InlineString;
        cell.InlineString = item;
        sheet.GetRange("B1").SetFormula("PHONETIC(A1)");
        excel.Calculate();
        Assert.Equal(expected, sheet.GetValue("B1"));
    }

    /// <summary>Lookups in long lists use an index, which must find the same as a search from top to bottom.</summary>
    [Fact]
    public void RepeatedLookups_FindTheFirstMatch()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        for (int i = 1; i <= 500; i++)
        {
            sheet.SetValue(i, 1, "Code" + (i - 1) % 100);
            sheet.SetValue(i, 2, i);
            sheet.GetRange(i, 4).SetFormula($"VLOOKUP(\"CODE{i % 120}\",A:B,2,FALSE)");
            sheet.GetRange(i, 5).SetFormula($"XLOOKUP(\"code{i % 100}\",A$1:A$500,B$1:B$500,,0,-1)");
            sheet.GetRange(i, 6).SetFormula($"MATCH({i}+0.5,B$1:B$500,1)");
            sheet.GetRange(i, 7).SetFormula($"MATCH({i},B$1:B$500,0)");
        }
        excel.Calculate();
        Assert.Empty(excel.UncalculatedCells);
        for (int i = 1; i <= 500; i++)
        {
            Assert.Equal(i % 120 < 100 ? i % 120 + 1d : null, sheet.GetValue(i, 4));
            Assert.Equal(401d + i % 100, sheet.GetValue(i, 5));
            Assert.Equal((double)i, sheet.GetValue(i, 6));
            Assert.Equal((double)i, sheet.GetValue(i, 7));
        }
    }

    [Theory]
    [InlineData("SUM('1月:Mar'!B2:B3)", "66")]
    [InlineData("MAX('Mar:1月'!B2,7)*2", "60")]
    [InlineData("COUNTA('1月:Mar'!B:B)", "6")]
    [InlineData("SUM(VSTACK('1月'!B2:B3,'2月'!B2:B3))", "33")]
    [InlineData("SUMPRODUCT(TAKE('1月'!B2:B3,-1)*3)", "3")]
    [InlineData("TEXTJOIN(\"/\",FALSE,TEXTSPLIT(\"a,b;c\",\",\",\";\",,,\"-\"))", "a/b/c/-")]
    [InlineData("TEXTJOIN(\"/\",TRUE,WRAPROWS(SEQUENCE(5),3,\"\"))", "1/2/3/4/5")]
    [InlineData("TEXTJOIN(\"/\",TRUE,CHOOSECOLS({1,2,3},-1,1))", "3/1")]
    [InlineData("TEXTJOIN(\"/\",TRUE,DROP(EXPAND({1,2},2,3,0),1,1))", "0/0")]
    [InlineData("TEXTBEFORE(\"a-b-c\",\"-\",-1)&TEXTAFTER(\"a-b-c\",\"-\",2)", "a-bc")]
    [InlineData("TEXT(3.14159265,\"# ??/??\")", "3  1/7 ")] // the approximations Excel makes
    [InlineData("TEXT(1250,\"[>=1000]#,##0.0,\"\"K\"\";0\")", "1.3K")]
    [InlineData("TEXT(-50,\"[>=1000]#,##0;0\")", "-50")]
    public void SheetSpans_ArrayFunctions_AndFormats(string formula, string expected)
    {
        using var excel = new ExcelOperator();
        excel.Open();
        foreach (var (name, value) in new[] { ("1月", 1), ("2月", 2), ("Mar", 3) })
        {
            var sheet = excel.AddSheet(name);
            sheet.SetValue("B2", value * 10);
            sheet.SetValue("B3", value);
        }
        var cell = excel.GetSheet(1).GetRange("A1");
        cell.SetFormula(formula);
        excel.Calculate();
        Assert.Empty(excel.UncalculatedCells);
        Assert.Equal(expected, Convert.ToString(excel.GetSheet(1).GetValue("A1"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void GetValue_AfterCalculate_ReturnsNewResult()
    {
        _file.EditReport(s => s.SetValue("B4", 5));
        using var excel = new ExcelOperator(_file.Path);
        Assert.Equal(590d, Convert.ToDouble(excel.GetSheet("Report").GetValue(9, 4)));
    }
}
