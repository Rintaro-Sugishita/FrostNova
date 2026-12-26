using System.Globalization;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

public sealed class SlicerTests : IDisposable
{
    private static readonly PivotOptions Options = new() { Rows = ["Region"], Values = ["Sales"], Culture = CultureInfo.GetCultureInfo("en-US") };
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
    private readonly ExcelOperator _x = new();
    private readonly ExcelTable _table;

    public SlicerTests()
    {
        _x.Open();
        var sheet = _x.GetSheet(1);
        sheet.Name = "Data";
        object?[][] data = [["Region", "Product", "Date", "Sales"], ["East", "Apple", new DateTime(2026, 1, 5), 100], ["East", "Pear", new DateTime(2026, 2, 6), 50], ["West", "Apple", new DateTime(2026, 1, 7), 70], ["West", null, new DateTime(2025, 3, 8), 90], ["North", "Pear", new DateTime(2026, 2, 2), 20]];
        for (int r = 0; r < data.Length; r++) for (int c = 0; c < 4; c++) sheet.GetRange(r + 1, c + 1).Value = data[r][c];
        _table = sheet.GetRange("A1:D6").CreateTable("Orders");
    }

    public void Dispose()
    {
        _x.Dispose();
        File.Delete(_path);
    }

    /// <summary>The buttons: * stands for selected, ~ for without data.</summary>
    private static string Buttons(Slicer slicer) => string.Join(" ", slicer.Items.Select(i => (i.IsSelected ? "*" : "") + i.Text + (i.HasData ? "" : "~")));

    private string Cells(PivotTable table, Sheet? sheet = null)
    {
        var area = table.Range;
        return string.Join(" ", Enumerable.Range(area.Row + 1, area.RowCount - 1).Select(r => $"{(sheet ?? _x.GetSheet("P")).GetRange(r, 1).Text}={(sheet ?? _x.GetSheet("P")).GetRange(r, 2).Text}"));
    }

    private ExcelOperator Reopen()
    {
        _x.SaveAs(_path);
        TemplateFile.AssertValid(_path);
        return new ExcelOperator(_path);
    }

    private PivotTable Pivot(string sheet = "P", string cell = "A1") => _table.CreatePivotTable((_x.GetSheetNames().Contains(sheet) ? _x.GetSheet(sheet) : _x.AddSheet(sheet)).GetRange(cell), Options);

    [Fact]
    public void FiltersByAColumnTheTableDoesNotShow()
    {
        var table = Pivot();
        var slicer = table.AddSlicer("product");
        Assert.Equal(("Product", "Product", "Product"), (slicer.Name, slicer.Field, slicer.Caption));
        Assert.Equal("*Apple *Pear *(blank)", Buttons(slicer));
        slicer.Select("apple", null);
        Assert.Equal("East=100 West=160 Grand Total=260", Cells(table));
        using var y = Reopen();
        slicer = y.GetSheet("P").GetSlicer("Product");
        Assert.Equal("*Apple Pear *(blank)", Buttons(slicer));
        Assert.Null(slicer.Table);
        var read = slicer.PivotTables.Single();
        y.GetSheet("Data").GetRange("D2").Value = 1000;
        read.Refresh();
        Assert.Equal("East=1000 West=160 Grand Total=1160", Cells(read, y.GetSheet("P")));
        slicer.SelectAll();
        Assert.Equal("East=1050 North=20 West=160 Grand Total=1230", Cells(read, y.GetSheet("P")));
    }

    [Fact]
    public void SlicersOfOneTableNarrowEachOther()
    {
        var table = Pivot();
        var (product, region, month) = (table.AddSlicer("Product"), table.AddSlicer("Region"), table.AddSlicer(new PivotField("Date") { GroupBy = PivotGrouping.Years }));
        region.Select("North");
        Assert.Equal("*Pear *Apple~ *(blank)~", Buttons(product));
        Assert.Equal("East *North West", Buttons(region));
        Assert.Equal("Years (Date)", month.Field);
        month.Select("2025");
        Assert.Equal("*Pear~ *Apple~ *(blank)~".Split(' ').Order(), Buttons(product).Split(' ').Order());
        Assert.Equal(3, table.Slicers.Count);
        Reopen().Dispose();
    }

    [Fact]
    public void ConnectedTablesFollowTogether()
    {
        var (one, two) = (Pivot(), Pivot(cell: "A20"));
        var slicer = one.AddSlicer("Product");
        slicer.Select("Pear");
        slicer.Connect(two);
        Assert.Equal("East=50 North=20 Grand Total=70", Cells(two));
        slicer.Select("Apple");
        Assert.Equal("East=100 West=70 Grand Total=170", Cells(one));
        Assert.Equal(Cells(one), Cells(two));
        Assert.Single(_x.Document.WorkbookPart!.PivotTableCacheDefinitionParts);
        using var y = Reopen();
        Assert.Equal(2, y.GetSheet("P").GetSlicer("Product").PivotTables.Count);
        // It lives as long as one of its tables.
        y.GetSheet("P").PivotTables[0].Delete();
        Assert.Single(y.GetSheet("P").GetSlicers());
        y.GetSheet("P").PivotTables[0].Delete();
        Assert.Empty(y.GetSheet("P").GetSlicers());
        Assert.Empty(y.Document.WorkbookPart!.SlicerCacheParts);
        y.SaveAs(_path);
        TemplateFile.AssertValid(_path);
    }

    [Fact]
    public void OtherSourcesAreRefused()
    {
        var slicer = Pivot().AddSlicer("Product");
        var other = _x.GetSheet("Data").GetRange("A1:D4").CreatePivotTable(_x.GetSheet("P").GetRange("A30"), Options);
        Assert.Contains("same source", Assert.Throws<ArgumentException>(() => slicer.Connect(other)).Message);
        Assert.Contains("Available: Apple", Assert.Throws<ArgumentException>(() => slicer.Select("Plum")).Message);
        Assert.Throws<ArgumentException>(() => slicer.Select());
        Assert.Throws<ArgumentException>(() => other.AddSlicer("Color"));
    }

    [Fact]
    public void TableRowsAreHidden()
    {
        var data = _x.GetSheet("Data");
        var (region, date) = (_table.AddSlicer("Region"), _table.AddSlicer("Date"));
        bool[] Shown() => Enumerable.Range(2, 5).Select(r => !data.IsRowHidden(r)).ToArray();
        region.Select("East", "North");
        date.Select(new DateTime(2026, 2, 2), new DateTime(2026, 1, 5), new DateTime(2026, 1, 7));
        Assert.Equal([true, false, false, false, true], Shown());
        using (var y = Reopen())
        {
            var again = y.GetSheet("Data").GetSlicers();
            Assert.Equal("*East *North West", Buttons(again[0]));
            Assert.Equal(["East", "North"], again[0].Items.Where(i => i.IsSelected).Select(i => i.Value));
            Assert.Equal(3, again[1].Items.Count(i => i.IsSelected));
            Assert.Equal("Orders", again[0].Table!.Name);
        }
        date.SelectAll();
        region.SelectAll();
        Assert.All(Shown(), Assert.True);
        // A new name of the column reaches the slicer.
        data.GetRange("A1").Value = "Area";
        using (var y = Reopen()) Assert.Equal("Area", y.GetSheet("Data").GetSlicers()[0].Field);
        _table.Delete();
        Assert.Empty(data.GetSlicers());
    }

    [Fact]
    public void LookAndPlace()
    {
        var other = _x.AddSheet("Board");
        var slicer = _table.AddSlicer("Region", other);
        (slicer.Name, slicer.Caption, slicer.ColumnCount, slicer.StyleName, slicer.HasHeader, slicer.ButtonHeight) = ("Areas", "Pick <one>", 3, "SlicerStyleDark2", false, 24);
        slicer.AnchorTo(other.GetRange("B2:F8"));
        using var y = Reopen();
        var read = y.GetSheet("Board").GetSlicer("Areas");
        Assert.Equal(("Pick <one>", 3, "SlicerStyleDark2", false, 24.0), (read.Caption, read.ColumnCount, read.StyleName, read.HasHeader, read.ButtonHeight));
        Assert.Equal("B2:F8", read.GetAnchorRange().Address);
        Assert.Throws<ArgumentException>(() => _table.AddSlicer("Product", other).Name = "areas");
        read.Delete();
        Assert.Empty(y.Document.WorkbookPart!.SlicerCacheParts);
        Assert.Empty(y.GetSheet("Board").GetSlicers());
        y.SaveAs(_path);
        TemplateFile.AssertValid(_path);
    }

    [Fact]
    public void CopiedSheets_HaveSlicersOfTheirOwn()
    {
        var table = Pivot();
        table.AddSlicer("Product").Select("Pear");
        _table.AddSlicer("Region").Select("East");
        var alone = _x.CopySheet("P");
        var both = _x.CopySheets("P", "Data");
        alone.GetSlicers().Single().Select("Apple");
        both[1].GetSlicers().Single().Select("West");
        Assert.Equal("East=50 North=20 Grand Total=70", Cells(table));
        Assert.Equal("East=100 West=70 Grand Total=170", Cells(alone.PivotTables.Single(), alone));
        using var y = Reopen();
        Assert.Equal(["Product", "Product 1", "Product 2", "Region", "Region 1"], y.GetSheetNames().SelectMany(s => y.GetSheet(s).GetSlicers()).Select(s => s.Name).Order());
        Assert.Equal("*East North West", Buttons(y.GetSheet("Data").GetSlicers().Single()));
        Assert.Equal("*West East North", string.Join(" ", y.GetSheet(both[1].Name).GetSlicers().Single().Items.OrderBy(i => !i.IsSelected).Select(i => (i.IsSelected ? "*" : "") + i.Text)));
        Assert.Equal("Orders_2", y.GetSheet(both[1].Name).GetSlicers().Single().Table!.Name);
        y.RemoveSheet("P");
        Assert.Equal(4, y.Document.WorkbookPart!.SlicerCacheParts.Count());
        y.SaveAs(_path);
        TemplateFile.AssertValid(_path);
    }

    [Fact]
    public void CopiedToAnotherWorkbook()
    {
        Pivot().AddSlicer("Product").Select("Pear");
        // Its table stays behind, so this one cannot come along.
        _table.AddSlicer("Region", _x.GetSheet("P"));
        using (var y = new ExcelOperator())
        {
            y.Open();
            var sheet = y.AddSheet(_x.GetSheet("P"));
            Assert.Equal("Apple *Pear (blank)", Buttons(sheet.GetSlicers().Single()));
            y.AddSheet(_x.GetSheet("Data"));
            y.SaveAs(_path);
        }
        TemplateFile.AssertValid(_path);
    }

    [Fact]
    public void IsDrawn()
    {
        var slicer = _table.AddSlicer("Region");
        slicer.Select("East");
        slicer.StyleName = "SlicerStyleDark1";
        using var stream = new MemoryStream();
        var result = slicer.SaveImage(stream, new ImageOptions { Format = ImageFileFormat.Svg });
        var svg = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Assert.Empty(result.Omissions);
        Assert.Contains("#4472C4", svg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#C0C0C0", svg, StringComparison.OrdinalIgnoreCase);
        using var pdf = new MemoryStream();
        Assert.Empty(_x.SavePdf(pdf).Omissions);
    }
}
