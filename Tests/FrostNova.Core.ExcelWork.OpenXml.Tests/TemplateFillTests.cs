using System.Data;
using System.Globalization;
using System.Text.Json;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Filling a template with data: repetition, groups, sheets, and everything that has to follow.</summary>
public sealed class TemplateFillTests : IDisposable
{
    private static readonly CultureInfo Japanese = CultureInfo.GetCultureInfo("ja-JP");
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    private sealed record Item(string Name, string Group, int Quantity, decimal Price, DateTime? Date = null);

    private static readonly Item[] Items =
    [
        new("Apple", "Fruit", 3, 120.5m, new DateTime(2026, 4, 1)), new("Carrot", "Vegetable", 10, 30, new DateTime(2026, 4, 2)),
        new("Banana", "Fruit", 5, 80, new DateTime(2026, 4, 3)), new("Leek", "Vegetable", 2, 95, null),
    ];

    /// <summary>Write a template onto a new sheet, fill it, and look at it before and after saving.</summary>
    private void Fill(object data, Action<Sheet> template, Action<Sheet> check)
    {
        _file.Edit(excel =>
        {
            var sheet = excel.AddSheet("T");
            template(sheet);
            sheet.Fill(data, Japanese);
            excel.Calculate();
            check(sheet);
        });
        using var saved = new ExcelOperator(_file.Path);
        check(saved.GetSheet("T"));
    }

    private static void Put(Sheet sheet, params string[] cells)
    {
        foreach (var cell in cells)
        {
            var (address, text) = (cell[..cell.IndexOf(' ')], cell[(cell.IndexOf(' ') + 1)..]);
            if (text.StartsWith('=')) sheet.GetRange(address).SetFormula(text); else sheet.SetValue(address, text);
        }
    }

    private static string Row(Sheet sheet, int row, int columns)
        => string.Join("|", Enumerable.Range(1, columns).Select(c => Convert.ToString(sheet.GetValue(row, c), CultureInfo.InvariantCulture)));

    [Fact]
    public void Values_KeepTheirTypes()
        => Fill(new { Customer = new { Name = "A社" }, Date = new DateTime(2026, 4, 1), Total = 1234.5m, Paid = true, Tags = new Dictionary<string, object?> { ["x y"] = 7 }, None = (string?)null }, s =>
        {
            Put(s, "A1 {{Customer.Name}} 御中", "A2 {{Date:yyyy年M月d日}}", "A3 {{Total;format=#,##0.0}}", "A4 {{Paid}}", "A5 {{Tags['x y']}}", "A6 {{None}}", "A7 計 {{Total:N0}} 円 ({{Date:d}})", "A8 {{customer.name}}");
        }, s =>
        {
            Assert.Equal("A社 御中", s.GetValue("A1"));
            Assert.Equal(new DateTime(2026, 4, 1), s.GetValue<DateTime>("A2"));
            Assert.Equal("2026年4月1日", s.GetRange("A2").Text);
            Assert.Equal(1234.5, s.GetValue<double>("A3"));
            Assert.Equal("1,234.5", s.GetRange("A3").Text);
            Assert.Equal(true, s.GetValue("A4"));
            Assert.Equal(7.0, s.GetValue<double>("A5"));
            Assert.Null(s.GetValue("A6"));
            Assert.Equal("計 1,235 円 (2026/04/01)", s.GetValue("A7"));
            Assert.Equal("A社", s.GetValue("A8"));
        });

    [Fact]
    public void Rows_AreRepeated_AndFormulasFollow()
        => Fill(new { Items }, s =>
        {
            Put(s, "A1 No", "A2 {{#Items}}{{$no}}", "B2 {{Name}}", "C2 {{Quantity}}", "D2 {{Price}}", "E2 =C2*D2", "F2 =SUM(E$2:E2)", "G2 =1", "A3 Total", "E3 =SUM(E2:E2)", "F3 =COUNT(C2)");
            s.GetRange("G2").SetFormula("=E2/$E$3");
            s.SetValue("H2", "{{/Items}}");
            s.SetRowHeight(2, 33);
        }, s =>
        {
            Assert.Equal("1|Apple|3|120.5|361.5|361.5", Row(s, 2, 6));
            Assert.Equal("4|Leek|2|95|190|1251.5", Row(s, 5, 6));
            Assert.Equal("Total||||1251.5|4", Row(s, 6, 6));
            Assert.Equal("SUM(E$2:E5)", s.GetRange("F5").Formula?.TrimStart('='));
            Assert.Equal("E5/$E$6", s.GetRange("G5").Formula?.TrimStart('='));
            Assert.Equal("SUM(E2:E5)", s.GetRange("E6").Formula?.TrimStart('='));
            Assert.Equal(33, s.GetRowHeight(4));
            Assert.Null(s.GetValue("H2"));
        });

    [Fact]
    public void EmptyList_RemovesTheRows()
        => Fill(new { Items = Array.Empty<Item>() }, s => Put(s, "A1 Head", "A2 {{#Items}}{{Name}}", "B2 {{Quantity}}{{/Items}}", "A3 {{^Items}}nothing{{/Items}}", "A4 Total", "B4 =SUM(B2)", "C4 =SUM(B1:B2)"), s =>
        {
            Assert.Equal("nothing", s.GetValue("A2"));
            Assert.Equal("Total|0|0", Row(s, 3, 3));
        });

    [Fact]
    public void Groups_HaveSubtotals()
        => Fill(new { Items }, s => Put(s,
            "A1 {{#Items;group=Group;sort=Group}}{{Group}} ({{count(Items)}})", "A2 {{#Items;sort=Quantity desc}}{{Name}}", "B2 {{Quantity}}{{/Items}}",
            "A3 Sub", "B3 =SUM(B2)", "C3 {{sum(Items.Quantity)}}{{/Items}}", "A4 All", "B4 =SUM(B3)", "C4 {{sum(Items.Quantity)}}", "D4 =SUBTOTAL(9,B2)"), s =>
        {
            Assert.Equal("Fruit (2)", s.GetValue("A1"));
            Assert.Equal("Banana|5", Row(s, 2, 2));
            Assert.Equal("Sub|8|8", Row(s, 4, 3));
            Assert.Equal("Vegetable (2)", s.GetValue("A5"));
            Assert.Equal("Carrot|10", Row(s, 6, 2));
            Assert.Equal("Sub|12|12", Row(s, 8, 3));
            Assert.Equal("SUM(B6:B7)", s.GetRange("B8").Formula?.TrimStart('='));
            Assert.Equal("SUM(B4,B8)", s.GetRange("B9").Formula?.TrimStart('='));
            Assert.Equal("All|20|20", Row(s, 9, 3));
        });

    [Fact]
    public void Nested_ListsOfObjects()
    {
        var data = new { Orders = new[] { new { Id = 1, Lines = new[] { new { Text = "a", N = 1 }, new { Text = "b", N = 2 } } }, new { Id = 2, Lines = new[] { new { Text = "c", N = 3 } } } }, Company = "X" };
        Fill(data, s => Put(s, "A1 {{#Orders}}Order {{Id}}", "A2 {{#Lines}}{{Id}}-{{no}} {{Text}} {{Company}}", "B2 {{N}}{{/Lines}}", "A3 {{/Orders}}", "A4 {{sum(Orders.Lines.N)}}", "B4 =SUM(B2)"), s =>
        {
            Assert.Equal(["Order 1", "1-1 a X", "1-2 b X", null, "Order 2", "2-1 c X", null], Enumerable.Range(1, 7).Select(r => s.GetValue(r, 1)));
            Assert.Equal("6|6", Row(s, 8, 2));
        });
    }

    [Fact]
    public void PreviousRow_RunsAsBalance()
        => Fill(new { Items }, s => { Put(s, "A2 {{#Items}}{{Quantity}}", "B2 =B1+A2", "C2 {{/Items}}"); s.SetValue("B1", 100); }, s =>
        {
            Assert.Equal([100.0, 103.0, 113.0, 118.0, 120.0], Enumerable.Range(1, 5).Select(r => s.GetValue<double>(r, 2)));
            Assert.Equal("B4+A5", s.GetRange("B5").Formula?.TrimStart('='));
        });

    [Fact]
    public void Columns_AreRepeated_ForACrossTable()
    {
        var data = new
        {
            Months = new[] { "Apr", "May", "Jun" },
            Shops = new[] { new { Name = "Tokyo", Sales = new Dictionary<string, int> { ["Apr"] = 1, ["May"] = 2, ["Jun"] = 3 } }, new { Name = "Osaka", Sales = new Dictionary<string, int> { ["Apr"] = 10, ["Jun"] = 30 } } },
        };
        Fill(data, s =>
        {
            Put(s, "A1 Shop", "B1 {{#Months;right}}{{.}}{{/Months}}", "C1 Total", "A2 {{#Shops}}{{Name}}", "B2 {{Sales[.]}}", "C2 =SUM(B2)", "D2 {{/Shops}}", "A3 Sum", "B3 =SUM(B2)", "C3 =SUM(C2)");
            s.SetColumnWidth(2, 20);
        }, s =>
        {
            Assert.Equal("Shop|Apr|May|Jun|Total", Row(s, 1, 5));
            Assert.Equal("Tokyo|1|2|3|6", Row(s, 2, 5));
            Assert.Equal("Osaka|10||30|40", Row(s, 3, 5));
            Assert.Equal("Sum|11|2|33|46", Row(s, 4, 5));
            Assert.Equal("SUM(D2:D3)", s.GetRange("D4").Formula?.TrimStart('='));
            Assert.Equal(20, s.GetColumnWidth(4), 1);
        });
    }

    [Fact]
    public void Pages_OfFixedLength()
        => Fill(new { Items, Title = "T" }, s => Put(s, "A1 {{#Items;chunk=3;page}}{{Title}} {{$no}}/{{$count}}", "A2 {{#Items;min=3}}{{Name}}", "B2 {{Quantity}}", "C2 =B2*2", "D2 {{/Items}}", "A3 Sum", "B3 =SUM(B2)", "C3 {{/Items}}"), s =>
        {
            Assert.Equal("T 1/2", s.GetValue("A1"));
            Assert.Equal(18.0, s.GetValue<double>("B5"));
            Assert.Equal("T 2/2", s.GetValue("A6"));
            Assert.Equal("Leek|2|4", Row(s, 7, 3));
            Assert.Equal("||", Row(s, 8, 3));
            Assert.Equal("", s.GetRange("C8").Formula);
            Assert.Equal("Sum|2", Row(s, 10, 2));
            Assert.Equal([6], s.PageSetup.RowBreaks);
        });

    [Fact]
    public void Merges_RulesAndLinks_FollowEachCopy()
    {
        Fill(new { Items }, s =>
        {
            Put(s, "A1 {{#Items;sort=Group}}{{Group;merge}}", "B1 x", "D1 {{Quantity}}", "A2 x", "D2 {{/Items}}", "A3 end");
            s.SetValue("B1", "{{Name}}");
            s.GetRange("B1:C1").Merge();
        }, s =>
        {
            Assert.Equal("Apple", s.GetValue("B1"));
            Assert.True(s.GetRange("C7").IsMerged);
            Assert.Equal("end", s.GetValue("A9"));
        });
    }

    [Fact]
    public void EqualNeighbors_BecomeOneCell_OrShowOnce()
    {
        Fill(new { Items }, s => Put(s, "A1 {{#Items;sort=Group}}{{Group;merge}}", "B1 {{Group;once}}", "C1 {{Name}}{{/Items}}"), s =>
        {
            Assert.Equal(["Fruit", null, "Vegetable", null], Enumerable.Range(1, 4).Select(r => s.GetValue(r, 1)));
            Assert.Equal(["Fruit", null, "Vegetable", null], Enumerable.Range(1, 4).Select(r => s.GetValue(r, 2)));
            Assert.True(s.GetRange("A2").IsMerged);
            Assert.True(s.GetRange("A4").IsMerged);
            Assert.False(s.GetRange("B2").IsMerged);
        });
    }

    [Fact]
    public void Conditions_KeepOrDropRows_AndText()
        => Fill(new { Vip = true, Late = false, Note = "", Items }, s => Put(s, "A1 {{#Vip}}vip{{/Vip}}", "A2 {{#Late}}", "B2 late", "A3 {{/Late}}", "A4 {{#Note}}{{.}}", "B4 {{/Note}}", "A5 {{^Late}}in time", "B5 {{/Late}}", "A6 {{#Items}}{{Name}} {{/Items}}"), s =>
        {
            Assert.Equal("vip", s.GetValue("A1"));
            Assert.Equal("in time", s.GetValue("A2"));
            Assert.Equal("Apple Carrot Banana Leek ", s.GetValue("A3"));
        });

    [Fact]
    public void DataTables_AndJson()
    {
        var table = new DataTable("Items");
        table.Columns.Add("Name");
        table.Columns.Add("N", typeof(int));
        table.Rows.Add("a", 1);
        table.Rows.Add("b", DBNull.Value);
        var set = new DataSet();
        set.Tables.Add(table);
        static void Template(Sheet s) => Put(s, "A1 {{#Items}}{{Name}}", "B1 {{N}}{{/Items}}", "A2 {{sum(Items.N)}}");
        static void Check(Sheet s)
        {
            Assert.Equal("a|1", Row(s, 1, 2));
            Assert.Equal("b|", Row(s, 2, 2));
            Assert.Equal("1", Row(s, 3, 1));
        }
        Fill(set, Template, Check);
        using var file = new TemplateFile();
        file.Edit(excel =>
        {
            var s = excel.AddSheet("J");
            Template(s);
            s.Fill(JsonDocument.Parse("""{"items":[{"name":"a","n":1},{"name":"b","n":null}]}"""));
            Check(s);
        });
    }

    [Fact]
    public void Mistakes_AreReportedTogether_AndChangeNothing()
        => _file.Edit(excel =>
        {
            var s = excel.AddSheet("T");
            Put(s, "A1 {{Nmae}}", "A2 {{#Items}}{{Naem}}{{/Items}}", "B2 {{/Other}}", "A3 {{#Items}}{{Quantity:N0;fromat=0}}");
            var error = Assert.Throws<TemplateException>(() => s.Fill(new { Items, Name = "x" }));
            Assert.Contains(error.Errors, e => e.Contains("T!A3") && e.Contains("fromat"));
            Assert.Contains(error.Errors, e => e.Contains("T!B2") && e.Contains("Other"));
            Put(s, "B2 -", "A3 {{#Items}}{{Quantity}}{{/Items}}");
            error = Assert.Throws<TemplateException>(() => s.Fill(new { Items, Name = "x" }));
            Assert.Equal(["T!A1: 'Nmae' is not in the data", "T!A2: 'Naem' is not in the data"], error.Errors.Order());
            Assert.Equal("{{Nmae}}", s.GetValue("A1"));
        });

    [Fact]
    public void Sheets_AreRepeated_TogetherWithTheirNeighbor()
    {
        var data = new { Year = 2026, Customers = new[] { new { Name = "A/B", Items = Items[..2] }, new { Name = "a_b", Items = Items[2..] } } };
        _file.Edit(excel =>
        {
            var detail = excel.AddSheet("{{#Customers}}{{Name}}");
            Put(detail, "A1 {{Name}}", "A2 {{#Items}}{{Name}}", "B2 {{Quantity}}{{/Items}}", "B3 =SUM(B2)");
            var cover = excel.AddSheet("{{#Customers}}{{Name}} 表紙");
            cover.GetRange("A1").SetFormula("='{{#Customers}}{{Name}}'!B3");
            excel.AddSheet("{{Year}}年");
            excel.Fill(data, Japanese);
            excel.Calculate();
            Assert.Equal(["A_B", "A_B 表紙", "a_b (2)", "a_b 表紙 (2)", "2026年"], excel.GetSheetNames().TakeLast(5));
            Assert.Equal(13.0, excel.GetSheet("A_B 表紙").GetValue<double>("A1"));
            Assert.Equal(7.0, excel.GetSheet("a_b 表紙 (2)").GetValue<double>("A1"));
            Assert.Equal("Leek", excel.GetSheet("a_b (2)").GetValue("A3"));
        });
    }

    [Fact]
    public void ManyRows_TakeTheFastPath_WithTheSameResult()
    {
        var many = Enumerable.Range(1, 5000).Select(i => new { Id = i, Text = "t" + i % 7, Day = new DateTime(2026, 1, 1).AddDays(i % 300) }).ToList();
        Fill(new { many }, s =>
        {
            Put(s, "A1 Id", "A2 {{#many}}{{Id:N0}}", "B2 {{Text}}", "C2 {{Day:yyyy/MM/dd}}", "D2 fixed{{/many}}", "A3 =SUM(A2)");
            s.GetRange("B2").SetBold(true);
        }, s =>
        {
            Assert.Equal("5,000", s.GetRange("A5001").Text);
            Assert.Equal("t2", s.GetValue("B5001"));
            Assert.True(s.GetRange("B5001").Style.IsBold);
            Assert.Equal("2026/07/20", s.GetRange("C5001").Text);
            Assert.Equal("fixed", s.GetValue("D5001"));
            Assert.Equal(12502500.0, s.GetValue<double>("A5002"));
        });
    }

    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    /// <summary>The table "Items" in D1:E4 grows with its rows, and shrinks to one that is blank.</summary>
    [Theory]
    [InlineData(4), InlineData(0)]
    public void Table_KeepsItsSize(int count)
    {
        _file.Edit(excel =>
        {
            var s = excel.GetSheet("Other Sheet");
            s.DeleteRow(3, 2);
            Put(s, "D2 {{#Items}}{{Name}}", "E2 {{Quantity}}{{/Items}}");
            s.GetRange("G1").SetFormula("=SUM(Items[Value])");
            s.Fill(new { Items = Items[..count] });
            excel.Calculate();
            Assert.Equal(count == 0 ? 0.0 : 20.0, s.GetValue<double>("G1"));
        });
        var table = _file.Xml("xl/tables/table1.xml");
        Assert.Equal($"D1:E{Math.Max(count, 1) + 1}", (string?)table.Attribute("ref"));
        Assert.Equal($"D1:E{Math.Max(count, 1) + 1}", (string?)table.All("autoFilter").Single().Attribute("ref"));
    }

    [Fact]
    public void Rules_CoverAllCopies()
    {
        _file.Edit(excel =>
        {
            var s = excel.AddSheet("T");
            Put(s, "A1 {{#Items}}{{Name}}", "B1 {{Quantity}}", "C1 {{/Items}}", "A2 {{#Items}}{{Name}}", "A3 -", "B3 {{Quantity}}{{/Items}}");
            s.GetRange("A1:B1").AddFormulaRule("=$B1>4", new RuleStyle { IsBold = true });
            s.GetRange("B3").AddFormulaRule("=$B3>4", new RuleStyle { IsBold = true });
            s.GetRange("B1").AddWholeNumberValidation(ComparisonOperator.GreaterThan, 0);
            s.GetRange("C3").AddSparklines(s.GetRange("A3:B3"));
            s.GetRange("A3").SetHyperlink("https://example.com/", applyFormat: false);
            s.GetRange("A2:B2").Merge();
            s.Fill(new { Items });
        });
        var xml = _file.Entries().Where(e => e.Key.StartsWith("xl/worksheets/sheet")).Select(e => System.Xml.Linq.XElement.Parse(new StreamReader(new MemoryStream(e.Value)).ReadToEnd())).Last();
        Assert.Equal(["A1:B4", "B6 B8 B10 B12"], xml.All("conditionalFormatting").Select(e => (string?)e.Attribute("sqref")).Order());
        Assert.Equal(["$B1>4", "$B6>4"], xml.All("cfRule").Select(e => e.All("formula").Single().Value).Order());
        Assert.Equal("B1:B4", (string?)xml.All("dataValidation").Single().Attribute("sqref"));
        Assert.Equal(["T!A6:B6", "T!A8:B8", "T!A10:B10", "T!A12:B12"], xml.All("sparkline").Select(e => e.All("f").Single().Value));
        Assert.Equal(["C6", "C8", "C10", "C12"], xml.All("sparkline").Select(e => e.All("sqref").Single().Value));
        Assert.Equal(["A6", "A8", "A10", "A12"], xml.All("hyperlink").Select(e => (string?)e.Attribute("ref")));
        Assert.Equal(["A5:B5", "A7:B7", "A9:B9", "A11:B11"], xml.All("mergeCell").Select(e => (string?)e.Attribute("ref")));
    }

    [Fact]
    public void Charts_FollowTheirCells_AndAreRepeated()
    {
        var data = new { Title = "All", Shops = new[] { new { Name = "Tokyo", Items = Items[..3] }, new { Name = "Osaka", Items = Items[2..] } } };
        Fill(data, s =>
        {
            Put(s, "A1 {{#Shops}}{{Name}}", "A2 {{#Items}}{{Name}}", "B2 {{Quantity}}{{/Items}}", "A3 -", "A4 {{/Shops}}", "A6 {{#Shops}}{{Name}}", "B6 {{sum(Items.Quantity)}}{{/Shops}}");
            var own = s.AddChart(ChartType.Column);
            own.AddSeries(s.GetRange("B2"), s.GetRange("A2"));
            own.Title = "{{Name}} {{Title}}";
            own.AnchorTo(s.GetRange("D1:H3"), DrawingPlacement.MoveOnly);
            var all = s.AddChart(ChartType.Pie);
            all.AddSeries(s.GetRange("B6"), s.GetRange("A6"));
            all.Title = "{{Title}}";
            all.AnchorTo(s.GetRange("D8:H20"), DrawingPlacement.MoveOnly);
            var shape = s.AddShape(ShapeStyle.Rectangle);
            shape.Text = "{{Name}}!";
            shape.AnchorTo(s.GetRange("I1"), DrawingPlacement.MoveOnly);
        }, s =>
        {
            var charts = s.GetCharts().OrderBy(c => c.RowIndex).ToList();
            Assert.Equal(["Tokyo All", "Osaka All", "All"], charts.Select(c => c.Title));
            Assert.Equal(["T!$B$2:$B$4", "T!$B$8:$B$9", "T!$B$13:$B$14"], charts.Select(c => c.GetSeriesFormula(0)));
            Assert.Equal([0, 6, 15], charts.Select(c => c.RowIndex));
            Assert.Equal(["Tokyo!", "Osaka!"], s.GetShapes().Select(x => x.Text));
            Assert.Equal(charts.Count, charts.Select(c => c.Name).Distinct().Count());
        });
    }

    [Fact]
    public void Series_AreRepeated_WithTheirNames()
    {
        var shops = new[] { new { Name = "Tokyo", Sales = new[] { 1, 2, 3 } }, new { Name = "Osaka", Sales = new[] { 4, 5, 6 } } };
        Fill(new { Months = new[] { "Apr", "May", "Jun" }, Shops = shops }, s =>
        {
            Put(s, "B1 {{#Months;right}}{{.}}{{/Months}}", "A2 {{#Shops}}{{Name}}", "B2 {{Sales[$index]}}", "C2 {{/Shops}}");
            for (int i = 0; i < 2; i++) s.AddChart(ChartType.Column).AnchorTo(s.GetRange("H8:J12"), DrawingPlacement.MoveOnly);
            s.GetCharts()[0].AddSeries(s.GetRange("B2"), s.GetRange("A2"), s.GetRange("B1"));
            s.GetCharts()[1].AddSeries(s.GetRange("B2"), s.GetRange("B1"), s.GetRange("A2"));
        }, s =>
        {
            Assert.Equal("Osaka|4|5|6", Row(s, 3, 4));
            string[] Of(ExcelDrawingChart c) => Enumerable.Range(0, c.SeriesCount).Select(c.GetSeriesFormula).ToArray();
            Assert.Equal(["T!$B$2:$B$3", "T!$C$2:$C$3", "T!$D$2:$D$3"], Of(s.GetCharts()[0]));
            Assert.Equal(["T!$B$2:$D$2", "T!$B$3:$D$3"], Of(s.GetCharts()[1]));
        });
    }

    [Fact]
    public void Pictures_FitTheirCells()
        => Fill(new { Items = new[] { new { Name = "a", Photo = Png }, new { Name = "b", Photo = Png } } }, s =>
        {
            Put(s, "A1 {{#Items}}{{Name}}", "B1 {{Photo}}{{/Items}}");
            s.SetRowHeight(1, 60);
        }, s =>
        {
            Assert.Equal(["a", "b"], Enumerable.Range(1, 2).Select(r => s.GetValue(r, 1)));
            Assert.Null(s.GetValue("B1"));
            var pictures = s.GetImages();
            Assert.Equal([(0, 1), (1, 1)], pictures.Select(p => (p.RowIndex, p.ColumnIndex)));
            var (width, height) = pictures[0].GetSize();
            Assert.Equal(width, height);
            Assert.InRange(height, 60, 80);
        });

    [Fact]
    public void Links_PointToTheirOwnTarget()
        => Fill(new { Sites = new[] { new { Name = "a", Url = "https://example.com/a" }, new { Name = "b", Url = "" }, new { Name = "c", Url = "https://example.com/c" } } }, s => Put(s, "A1 {{#Sites}}{{Name;link=Url}}", "B1 {{/Sites}}"), s =>
        {
            Assert.Equal(["https://example.com/a", null, "https://example.com/c"], Enumerable.Range(1, 3).Select(r => s.GetRange(r, 1).Hyperlink?.Target));
            Assert.Equal("c", s.GetValue("A3"));
        });

    [Fact]
    public void Names_HeadersAndRichText_AreFilled()
    {
        Fill(new { Items, Title = "A&B" }, s =>
        {
            Put(s, "A1 {{#Items}}x", "B1 {{Quantity}}{{/Items}}");
            s.GetRange("A1").SetRichText("{{#Items}}", new TextRun("{{Name}}") { IsBold = true }, " / {{Group}}");
            s.PageSetup.Header.Center = "{{Title}} &P";
        }, s =>
        {
            Assert.Equal("Leek / Vegetable", s.GetValue("A4"));
            Assert.Equal([true, false], s.GetRange("A4").GetRichText().Select(r => r.IsBold == true));
            Assert.Equal("A&&B &P", s.PageSetup.Header.Center);
        });
        _file.Edit(excel =>
        {
            var s = excel.AddSheet("N");
            Put(s, "A1 {{#Items}}{{Quantity}}{{/Items;}}", "A1 {{#Items;down}}{{Quantity}}{{/Items}}");
            excel.DefineName("Amounts", s.GetRange("A1"));
            Assert.Null(s.GetValue("B1"));
            s.GetRange("C1").SetFormula("=SUM(Amounts)");
            s.Fill(new { Items });
            excel.Calculate();
            Assert.Equal(20.0, s.GetValue<double>("C1"));
        });
    }

    [Fact]
    public void ScatteredCopies_AreListed_OrTheRangeAroundThemIsTaken()
        => Fill(new { Items }, s => Put(s, "A1 {{#Items}}{{Name}}", "A2 {{Quantity}}", "B2 {{/Items}}", "A3 =SUM(A2)", "B3 =SUBTOTAL(9,A2)", "C3 =SUMIF(A2,\">4\")", "D3 =A2"), s =>
        {
            Assert.Equal("SUM(A2,A4,A6,A8)", s.GetRange("A9").Formula?.TrimStart('='));
            Assert.Equal("SUBTOTAL(9,A2,A4,A6,A8)", s.GetRange("B9").Formula?.TrimStart('='));
            Assert.Equal("SUMIF(A2:A8,\">4\")", s.GetRange("C9").Formula?.TrimStart('='));
            Assert.Equal("20|20|15", Row(s, 9, 3));
        });

    /// <summary>Subtotals must not be counted twice, whichever way they are written.</summary>
    [Fact]
    public void RunningTotals_PassOverSubtotals_OrAreRefused()
    {
        static void Template(Sheet s, string subtotal, string running) => Put(s, "A1 {{#Items;group=Group}}{{Group}}", "A2 {{#Items}}{{Name}}", "B2 {{Quantity}}", $"C2 {running}", "D2 {{/Items}}", $"B3 {subtotal}", "D3 {{/Items}}", "B4 =SUBTOTAL(9,B2)");
        Fill(new { Items }, s => Template(s, "=SUBTOTAL(9,B2)", "=SUBTOTAL(9,B$2:B2)"), s =>
        {
            Assert.Equal([3.0, 8.0, 18.0, 20.0], new[] { 2, 3, 6, 7 }.Select(r => s.GetValue<double>(r, 3)));
            Assert.Equal(20.0, s.GetValue<double>("B9"));
        });
        _file.Edit(excel =>
        {
            var s = excel.AddSheet("R");
            Template(s, "=SUM(B2)", "=SUM(B$2:B2)");
            Assert.Contains("row 3", Assert.Throws<TemplateException>(() => s.Fill(new { Items })).Errors.Single());
            var many = new { Items = Enumerable.Range(0, 600).Select(i => new Item("x", "g" + i / 2, 1, 1)).ToArray() };
            Put(s, "C2 -");
            Assert.Contains("SUBTOTAL", Assert.Throws<TemplateException>(() => s.Fill(many)).Errors.Single());
            Put(s, "B3 =SUBTOTAL(9,B2)");
            s.Fill(many);
            excel.Calculate();
            Assert.Equal(600.0, s.GetValue<double>("B1201"));
        });
    }

    [Fact]
    public void ManyScatteredCopies_AdviseAnotherWay()
        => _file.Edit(excel =>
        {
            var s = excel.AddSheet("T");
            Put(s, "A1 {{#Items}}x", "A2 {{Quantity}}{{/Items}}", "A3 =SUM(A2)");
            var error = Assert.Throws<TemplateException>(() => s.Fill(new { Items = Enumerable.Repeat(Items[0], 300) }));
            Assert.Contains("sum(", error.Message);
            Assert.Equal("{{#Items}}x", s.GetValue("A1"));
        });

    [Fact]
    public void FormerTemplates_WorkAsBefore()
        => _file.Edit(excel =>
        {
            var s = excel.AddSheet("T");
            Put(s, "A1 {{Name}}", "B1 {{no}}");
            Assert.NotNull(TemplateFramework.SheetExtensions.GetTemplate(s, "A1", "B1"));
        });
}
