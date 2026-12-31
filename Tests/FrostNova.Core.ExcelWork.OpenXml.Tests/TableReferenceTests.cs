namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Formulas that refer to the columns of a table by name. The template has the table Items in D1:E4 of "Other Sheet".</summary>
public sealed class TableReferenceTests : IDisposable
{
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    private (string stored, string? value) Set(string address, string formula)
    {
        _file.Edit(x => x.GetSheet("Other Sheet").GetRange(address).SetFormula(formula));
        var cell = _file.Xml("xl/worksheets/sheet2.xml").Cell(address);
        return (cell.All("f").Single().Value, cell.All("v").SingleOrDefault()?.Value);
    }

    [Theory]
    [InlineData("SUM(Items[Value])", "SUM(Items[Value])")]
    [InlineData("SUM(items[value])", "SUM(items[value])")]
    [InlineData("SUM(Items[@Value])", "SUM(Items[[#This Row],[Value]])")]
    [InlineData("SUM(Items[@[Name]:[Value]])", "SUM(Items[[#This Row],[Name]:[Value]])")]
    [InlineData("COUNTA(Items[#Headers])", "COUNTA(Items[#Headers])")]
    // Without the brackets Excel shows #NAME?.
    [InlineData("COUNTA(Items)", "COUNTA(Items[])")]
    [InlineData("COUNTA(items,\"Items\")", "COUNTA(Items[],\"Items\")")]
    public void Formula_IsStoredLikeExcel(string formula, string stored)
    {
        var result = Set("G2", formula);
        Assert.Equal(stored, result.stored);
        Assert.NotNull(result.value);
    }

    [Fact]
    public void Results()
    {
        _file.Edit(x =>
        {
            var s = x.GetSheet("Other Sheet");
            for (int r = 2; r <= 4; r++) { s.SetValue(r, 4, "item" + r); s.SetValue(r, 5, r * 10); }
            (string address, string formula, object expected)[] cases =
            [
                ("G1", "SUM(Items[Value])", 90d), ("G2", "Items[@Value]*2", 40d), ("G3", "XLOOKUP(\"item4\",Items[Name],Items[Value])", 40d),
                ("G4", "VLOOKUP(\"item2\",Items,2,FALSE)", 20d), ("G5", "SUMIFS(Items[Value],Items[Name],\"item3\")", 30d),
                ("G6", "INDEX(Items,2,MATCH(\"Value\",Items[#Headers],0))", 30d), ("G7", "COUNTA(Items[#All])", 8d), ("G8", "Items[[#Headers],[Value]]", "Value"),
            ];
            foreach (var c in cases) s.GetRange(c.address).SetFormula(c.formula);
            x.Calculate();
            Assert.Empty(x.UncalculatedCells);
            foreach (var c in cases) Assert.Equal(c.expected, s.GetValue(c.address) is string t ? t : Convert.ToDouble(s.GetValue(c.address)));
        });
    }

    /// <summary>A table's own cells may leave out its name; elsewhere it is unclear which table is meant.</summary>
    [Fact]
    public void ThisRow_NeedsATable()
    {
        Assert.Equal("Items[[#This Row],[Value]]*2", Set("D3", "[@Value]*2").stored);
        Assert.Throws<ArgumentException>(() => Set("G3", "[@Value]*2"));
    }

    /// <summary>Formulas follow a renamed column, as in Excel; characters with a meaning are escaped.</summary>
    [Fact]
    public void RenamedColumn_IsFollowed()
    {
        _file.Edit(x =>
        {
            x.GetSheet("Report").GetRange("H1").SetFormula("SUM(Items[Value])&\"Items[Value]\"");
            x.GetSheet("Other Sheet").GetRange("G2").SetFormula("SUM(Items[[#Headers],[Name]:[Value]])");
            x.GetSheet("Other Sheet").SetValue("E1", "金額[円]");
        });
        Assert.Equal("SUM(Items[金額'[円']])&\"Items[Value]\"", _file.Xml("xl/worksheets/sheet1.xml").Cell("H1").All("f").Single().Value);
        Assert.Equal("SUM(Items[[#Headers],[Name]:[金額'[円']]])", _file.Xml("xl/worksheets/sheet2.xml").Cell("G2").All("f").Single().Value);
        Assert.NotEmpty(_file.Xml("xl/worksheets/sheet1.xml").Cell("H1").All("v"));
    }

    /// <summary>An unknown column gets no result instead of a wrong one.</summary>
    [Fact]
    public void UnknownColumn_HasNoResult() => Assert.Null(Set("G2", "SUM(Items[None])").value);

    /// <summary>Excel refuses to open a file with such a formula.</summary>
    [Theory]
    [InlineData("SUM(A1:A3")]
    [InlineData("SUM(A1))")]
    [InlineData("SUM(Items[Value)")]
    [InlineData("\"abc")]
    [InlineData("IF(A1=1;2;3)")]
    [InlineData("1+*2")]
    [InlineData("SUM(1,A1-)")]
    [InlineData("A1&")]
    [InlineData("(=A1)")]
    [InlineData("SUM(Items[[Name],[Value]])")]
    public void BrokenFormula_IsRejected(string formula) => Assert.Throws<ArgumentException>(() => Set("G2", formula));

    [Theory]
    [InlineData("1<>2")]
    [InlineData("IF(A1>=-1,,-+1)")]
    [InlineData("SUM(Items[[a'@b,c]:[d, e]])")]
    [InlineData("50%*2 >= 1")]
    [InlineData("COUNTA(Items[[#Headers],[#Data],[Name]:[Value]])")]
    [InlineData("\"1+*2\"&'It''s'!A1")]
    public void UnusualFormula_IsAccepted(string formula) => Set("G2", formula);

    [Theory]
    [InlineData("SUM({1,2;3,4})&\")\"")]
    [InlineData("SUM('a(b'!A1)")]
    [InlineData("LET(x,1,FILTER(A1:A2,A1:A2=x))")]
    [InlineData("\"a\"\"b\"")]
    public void ValidFormula_IsAccepted(string formula) => Set("G2", formula);

    /// <summary>Newer functions and the names of LET are stored with prefixes.</summary>
    [Theory]
    [InlineData("LET(x,A1,x+SUM(x)&\"x\")", "_xlfn.LET(_xlpm.x,A1,_xlpm.x+SUM(_xlpm.x)&\"x\")")]
    [InlineData("SORT(FILTER(A1:A3,A1:A3>1))", "_xlfn._xlws.SORT(_xlfn._xlws.FILTER(A1:A3,A1:A3>1))")]
    [InlineData("JIS(\"a\")", "DBCS(\"a\")")]
    public void NewerFunctions_ArePrefixed(string formula, string stored) => Assert.Equal(stored, Set("G2", formula).stored);
}
