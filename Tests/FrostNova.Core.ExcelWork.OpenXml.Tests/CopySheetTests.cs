using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>What formulas refer to after sheets were copied, as in Excel when several selected sheets are copied together.</summary>
public class CopySheetTests
{
    /// <summary>入力 holds data, 集計 calculates with it, and 他 is a third sheet.</summary>
    private static ExcelOperator Book()
    {
        var x = new ExcelOperator();
        x.Open();
        x.CalculationMode = CalculationMode.Always;
        x.GetSheet(1).Name = "入力";
        var input = x.GetSheet("入力");
        input.SetValue("A1", 10);
        input.SetValue("A2", 20);
        x.AddSheet("集計").SetValue("A1", 5);
        x.AddSheet("他").SetValue("A1", 1000);
        return x;
    }

    private static string Formula(Sheet sheet, string address) => sheet.GetRange(address).Formula;

    [Theory]
    [InlineData("SUM(入力!A1:A2)", "SUM(入力1!A1:A2)", 31.0)]
    [InlineData("入力!$A$1+他!A1", "入力1!$A$1+他!A1", 1011.0)]
    [InlineData("集計!A1*2", "集計1!A1*2", 10.0)]
    [InlineData("INDEX(入力!A:A,2)&\"入力!A1\"", "INDEX(入力1!A:A,2)&\"入力!A1\"", "20入力!A1")]
    [InlineData("他!A1", "他!A1", 1000.0)]
    public void Together_CopiesReferToEachOther(string formula, string copied, object result)
    {
        using var x = Book();
        x.GetSheet("集計").GetRange("B1").SetFormula(formula);
        var copies = x.CopySheets("入力", "集計");
        Assert.Equal(["入力1", "集計1"], copies.Select(c => c.Name));
        Assert.Equal(copied, Formula(copies[1], "B1"));
        Assert.Equal(formula, Formula(x.GetSheet("集計"), "B1"));

        // New data in the copy reaches the copy only.
        copies[0].SetValue("A1", 11);
        Assert.Equal(result, copies[1].GetValue("B1"));
        Assert.NotEqual(11.0, x.GetSheet("入力").GetValue("A1"));
    }

    [Fact]
    public void Together_InBothDirectionsAndAnyOrder()
    {
        using var x = Book();
        x.GetSheet("入力").GetRange("B1").SetFormula("集計!A1+1");
        x.GetSheet("集計").GetRange("B1").SetFormula("入力!B1*10");
        var copies = x.CopySheets("集計", "入力");
        copies[0].SetValue("A1", 7);
        Assert.Equal(80.0, copies[0].GetValue("B1"));
        Assert.Equal(60.0, x.GetSheet("集計").GetValue("B1"));

        // Copies of copies, and names that need quoting.
        copies[1].Name = "入力 2月";
        Assert.Equal("'入力 2月'!B1*10", Formula(copies[0], "B1"));
        var again = x.CopySheets("集計1", "入力 2月");
        Assert.Equal("'入力 2月1'!B1*10", Formula(again[0], "B1"));
    }

    [Fact]
    public void Alone_KeepsReferencesToOtherSheets()
    {
        using var x = Book();
        x.GetSheet("集計").GetRange("B1").SetFormula("入力!A1+集計!A1");
        var copy = x.CopySheet("集計");
        copy.SetValue("A1", 6);
        Assert.Equal("入力!A1+集計1!A1", Formula(copy, "B1"));
        Assert.Equal(16.0, copy.GetValue("B1"));
        Assert.Equal(15.0, x.GetSheet("集計").GetValue("B1"));
    }

    [Fact]
    public void Names_BelongToTheCopies()
    {
        using var x = Book();
        var names = x.Document.WorkbookPart!.Workbook!.DefinedNames = new DefinedNames(
            new DefinedName("入力!$A$1") { Name = "単価" }, new DefinedName("他!$A$1") { Name = "外" }, new DefinedName("入力!$A$2") { Name = "局所", LocalSheetId = 0 });
        x.GetSheet("集計").GetRange("B1").SetFormula("単価+外");
        x.GetSheet("集計").GetRange("B2").SetFormula("入力!局所");
        var copies = x.CopySheets("入力", "集計");
        copies[0].SetValue("A1", 11);
        copies[0].SetValue("A2", 22);
        Assert.Equal("入力1!局所", Formula(copies[1], "B2"));
        Assert.Equal((1011.0, 22.0), (copies[1].GetValue("B1"), copies[1].GetValue("B2")));
        Assert.Equal((1010.0, 20.0), (x.GetSheet("集計").GetValue("B1"), x.GetSheet("集計").GetValue("B2")));
        Assert.Single(names.Elements<DefinedName>(), n => n.Name == "外");
    }

    [Fact]
    public void TablesAndRules_BelongToTheCopies()
    {
        using var file = new TemplateFile();
        file.Edit(x =>
        {
            var table = x.Document.WorkbookPart!.WorksheetParts.SelectMany(p => p.TableDefinitionParts).First();
            var owner = Enumerable.Range(1, x.GetSheetNames().Length).Select(x.GetSheet).First(s => s.WorksheetPart.TableDefinitionParts.Contains(table));
            string name = table.Table!.DisplayName!.Value!, column = table.Table.TableColumns!.Elements<TableColumn>().First().Name!.Value!;
            var user = x.AddSheet("集計");
            user.GetRange("A1").SetFormula($"COUNTA({name}[{column}])");
            user.GetRange("A2").AddListValidation(owner.GetRange("A1:A3"));
            var copies = x.CopySheets(owner.Name, "集計");
            var copied = copies[0].WorksheetPart.TableDefinitionParts.Select(p => p.Table!.DisplayName!.Value!).ToList();
            Assert.Contains(Formula(copies[1], "A1"), copied.Select(t => $"COUNTA({t}[{column}])"));
            Assert.DoesNotContain(name, copied);
            Assert.Contains(copies[0].Name, copies[1].WorksheetPart.Worksheet!.Descendants<Formula1>().Single().Text);
        });
    }

    [Fact]
    public void Spans_ChangeWhenBothEndsAreCopied()
    {
        using var x = Book();
        x.GetSheet("他").GetRange("B1").SetFormula("SUM(入力:集計!A1)");
        Assert.Equal("SUM(入力1:集計1!A1)", Formula(x.CopySheets("入力", "集計", "他")[2], "B1"));
        Assert.Equal("SUM(入力:集計!A1)", Formula(x.CopySheets("入力", "他")[1], "B1"));
        x.GetSheet("入力").Name = "入 力";
        Assert.Equal("SUM('入 力:集計'!A1)", Formula(x.GetSheet("他"), "B1"));
    }

    [Fact]
    public void InvalidLists_ChangeNothing()
    {
        using var x = Book();
        Assert.Throws<ArgumentException>(() => x.CopySheets("入力", "入力"));
        Assert.Throws<ArgumentException>(() => x.CopySheets("入力", "ない"));
        Assert.Empty(x.CopySheets());
        Assert.Equal(["入力", "集計", "他"], x.GetSheetNames());
    }
}
