using System.Xml.Linq;
using FrostNova.Core.ExcelWork.Internal;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Inserting and deleting must move everything that is tied to a position.</summary>
public sealed class ShiftTests : IDisposable
{
    private const string Sheet1 = "xl/worksheets/sheet1.xml", Sheet2 = "xl/worksheets/sheet2.xml";
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    private static string[] Attributes(XElement root, string element, string attribute)
        => root.All(element).Select(e => (string?)e.Attribute(attribute)).OfType<string>().ToArray();

    private string[] Anchors() => _file.Xml("xl/drawings/drawing1.xml").Elements()
        .Select(a => string.Join('-', a.Elements().Where(e => e.Name.LocalName is "from" or "to").Select(m => m.All("row").Single().Value))).ToArray();

    private static readonly string[] OriginalAnchors = TemplateFile.OriginalXml("xl/drawings/drawing1.xml").Elements()
        .Select(a => string.Join('-', a.Elements().Where(e => e.Name.LocalName is "from" or "to").Select(m => m.All("row").Single().Value))).ToArray();

    private static string[] Moved(int by) => OriginalAnchors.Select(a => string.Join('-', a.Split('-').Select(r => int.Parse(r) + by))).ToArray();

    /// <summary>Rows inserted inside the data: every reference to the data grows, everything below moves.</summary>
    [Fact]
    public void InsertRow_MovesEverything()
    {
        _file.EditReport(s => s.InsertRow(6, 3));

        var sheet = _file.Xml(Sheet1);
        Assert.Equal("SUM(D4:D11)", sheet.Formula("D12"));
        Assert.Equal("B5*C5", sheet.Formula("D5"));
        Assert.Equal("B9*C9", sheet.Formula("D9"));
        Assert.Equal(["A1:D1", "A14:B15"], Attributes(sheet, "mergeCell", "ref"));
        Assert.Contains("A4:A11", Attributes(sheet, "dataValidation", "sqref"));
        Assert.Equal(["B4:B11", "C4:C11"], Attributes(sheet, "conditionalFormatting", "sqref").Order());
        Assert.Contains("$C4>$D$12", sheet.All("formula").Select(e => e.Value));
        Assert.Equal(["Report!B4:B11"], sheet.All("sparkline").Elements().Where(e => e.Name.LocalName == "f").Select(e => e.Value));
        Assert.Contains("B4:B11", sheet.All("sqref").Select(e => e.Value));
        Assert.Equal(["A17"], Attributes(sheet, "hyperlink", "ref"));
        Assert.Equal(["13"], Attributes(sheet, "brk", "id"));
        Assert.Equal("30", (string?)sheet.All("row").Single(r => (string?)r.Attribute("r") == "12").Attribute("ht"));

        var other = _file.Xml(Sheet2);
        Assert.Equal("SUM(Report!B4:B11)", other.Formula("B1"));
        Assert.Equal("Report!D12&\"Report!D9\"", other.Formula("B2"));
        Assert.Contains("Report!$B$4:$B$11", _file.Xml("xl/workbook.xml").All("definedName").Select(n => n.Value));
        Assert.Contains("Report!$A$1:$H$43", _file.Xml("xl/workbook.xml").All("definedName").Select(n => n.Value));

        var ranges = _file.Xml("xl/charts/chart1.xml").All("f").Select(f => f.Value).ToHashSet();
        Assert.Subset(ranges, new HashSet<string> { "Report!$A$4:$A$11", "Report!$B$4:$B$11", "Report!$C$4:$C$11", "Report!$B$3" });
        Assert.DoesNotContain(ranges, r => r.EndsWith("$8"));
        Assert.Equal(Moved(3), Anchors());

        Assert.Equal(["B12"], Attributes(_file.Xml("xl/comments1.xml"), "comment", "ref"));
        Assert.Equal("11", _file.Xml("xl/drawings/vmlDrawing1.vml").All("Row").Single().Value);
    }

    /// <summary>Deleting the same rows again restores the original positions and references.</summary>
    [Fact]
    public void InsertThenDelete_RestoresReferences()
    {
        _file.EditReport(s => { s.InsertRow(6, 3); s.DeleteRow(6, 3); });
        var before = TemplateFile.OriginalXml(Sheet1);
        var after = _file.Xml(Sheet1);
        foreach (var (element, attribute) in new[] { ("c", "r"), ("row", "r"), ("mergeCell", "ref"), ("dataValidation", "sqref"), ("conditionalFormatting", "sqref"), ("hyperlink", "ref"), ("brk", "id") })
        {
            Assert.Equal(Attributes(before, element, attribute), Attributes(after, element, attribute));
        }
        Assert.Equal(TemplateFile.OriginalXml("xl/charts/chart1.xml").All("f").Select(f => f.Value), _file.Xml("xl/charts/chart1.xml").All("f").Select(f => f.Value));
        Assert.Equal(OriginalAnchors, Anchors());
        Assert.Equal("SUM(D4:D8)", after.Formula("D9"));
    }

    [Fact]
    public void DeleteRow_ShrinksAndBreaksReferences()
    {
        _file.EditReport(s => s.DeleteRow(8, 2));
        Assert.Equal("SUM(Report!B4:B7)", _file.Xml(Sheet2).Formula("B1"));
        Assert.Equal("#REF!&\"Report!D9\"", _file.Xml(Sheet2).Formula("B2"));
        Assert.Empty(Attributes(_file.Xml("xl/comments1.xml"), "comment", "ref"));
        Assert.Empty(_file.Xml("xl/drawings/vmlDrawing1.vml").All("Row"));
    }

    [Fact]
    public void InsertColumn_MovesEverything()
    {
        _file.EditReport(s => s.InsertColumn(3));
        var sheet = _file.Xml(Sheet1);
        Assert.Equal("B5*D5", sheet.Formula("E5"));
        Assert.Contains("A1:E1", Attributes(sheet, "mergeCell", "ref"));
        Assert.Equal(["2", "4"], new[] { Attributes(sheet, "col", "min")[0], Attributes(sheet, "col", "max")[^1] });
        Assert.Contains("Report!$D$4:$D$8", _file.Xml("xl/charts/chart1.xml").All("f").Select(f => f.Value));
    }

    /// <summary>Shifting only some columns moves only those cells and the references to them.</summary>
    [Fact]
    public void InsertRange_Down_MovesOnlyItsColumns()
    {
        _file.EditReport(s => s.InsertRange(5, 3, 5, 3, InsertShiftType.Down));
        var sheet = _file.Xml(Sheet1);
        Assert.Equal("30", sheet.Cell("C7").Value);
        Assert.Equal("3", sheet.Cell("B6").Value);
        Assert.Equal("B6*C7", sheet.Formula("D6"));
        Assert.Equal("SUM(D4:D8)", sheet.Formula("D9"));
        Assert.Equal("SUM(Report!B4:B8)", _file.Xml(Sheet2).Formula("B1"));
        Assert.Contains("Report!$C$4:$C$9", _file.Xml("xl/charts/chart1.xml").All("f").Select(f => f.Value));
        Assert.Equal(OriginalAnchors, Anchors());
    }

    /// <summary>An operation that would tear a merged cell apart is refused and changes nothing.</summary>
    [Fact]
    public void InsertRange_ThroughMerge_IsRefused()
    {
        using var excel = new ExcelOperator(_file.Path);
        var sheet = excel.GetSheet("Report");
        Assert.Throws<NotSupportedException>(() => sheet.InsertRange(5, 1, 5, 1, InsertShiftType.Down));
        Assert.Equal("item5", sheet.GetValue("A8"));
    }

    /// <summary>Tables grow, shrink, keep one row, and disappear with their cells.</summary>
    [Fact]
    public void Table_FollowsRows()
    {
        const string table = "xl/tables/table1.xml";
        _file.Edit(x => x.GetSheet("Other Sheet").InsertRow(3, 2));
        Assert.Equal("D1:E6", (string?)_file.Xml(table).Attribute("ref"));
        Assert.Equal("D1:E6", (string?)_file.Xml(table).All("autoFilter").Single().Attribute("ref"));

        _file.Edit(x => x.GetSheet("Other Sheet").DeleteRow(2, 5));
        Assert.Equal("D1:E2", (string?)_file.Xml(table).Attribute("ref"));
        using (var excel = new ExcelOperator(_file.Path)) Assert.Null(excel.GetSheet("Other Sheet").GetValue("D2"));

        _file.Edit(x => x.GetSheet("Other Sheet").DeleteRow(1, 2));
        Assert.DoesNotContain(table, _file.Entries().Keys);
    }

    [Theory]
    [InlineData("A5+$A$5+A$4", "A7+$A$7+A$4")]
    [InlineData("SUM(A1:A10)", "SUM(A1:A12)")]
    [InlineData("SUM(A:A,1:1,5:6)", "SUM(A:A,1:1,7:8)")]
    [InlineData("\"A5\"&A5", "\"A5\"&A7")]
    [InlineData("LOG10(A5)+A5B+ATAN2(1,A5)", "LOG10(A7)+A5B+ATAN2(1,A7)")]
    [InlineData("Table1[A5]+[1]S!A5+'[b.xlsx]S'!A5", "Table1[A5]+[1]S!A5+'[b.xlsx]S'!A5")]
    [InlineData("S!A5+'S'!A5+T!A5+'O''Brien'!A5", "S!A7+S!A7+T!A5+'O''Brien'!A5")]
    [InlineData("S:T!A5+A5", "S:T!A5+A7")]
    [InlineData("#REF!+A5+S!#REF!", "#REF!+A7+S!#REF!")]
    [InlineData("SUM(A5#)+1E+5", "SUM(A7#)+1E+5")]
    [InlineData("OFFSET(A5,1,1):A6", "OFFSET(A7,1,1):A8")]
    [InlineData("売上!A5+A5", "売上!A5+A7")]
    public void FormulaRewriter_ShiftsOnlyRealReferences(string formula, string expected)
    {
        var op = ShiftOperation.Rows(5, 2, insert: true);
        Assert.Equal(expected, FormulaRewriter.Rewrite(formula, (sheet, r) =>
            (sheet ?? "S") != "S" ? (sheet, r) : op.Map(r.Area) is { } area ? (sheet, r with { Area = area }) : null));
    }

    [Theory]
    [InlineData("A1+$A1+A$1+$A$1", 2, 1, "B3+$A3+B$1+$A$1")]
    [InlineData("A1", -1, 0, "#REF!")]
    [InlineData("SUM(A:A)+SUM(1:1)", 1, 1, "SUM(B:B)+SUM(2:2)")]
    public void FormulaRewriter_Translate(string formula, int rows, int columns, string expected)
        => Assert.Equal(expected, FormulaRewriter.Translate(formula, rows, columns));
}
