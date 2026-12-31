using System.Drawing;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Editing charts, shapes and pictures that were designed in Excel, and sheet-level operations.</summary>
public sealed class DrawingTests : IDisposable
{
    private const string Chart = "xl/charts/chart1.xml", Drawing = "xl/drawings/drawing1.xml";
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    /// <summary>Pointing a series at new cells changes its data and nothing about its look.</summary>
    [Fact]
    public void SetSeriesRange_KeepsDesign()
    {
        _file.EditReport(s =>
        {
            var chart = s.GetChart("SalesChart");
            Assert.Equal(2, chart.SeriesCount);
            chart.SetSeriesRange(0, s.GetRange("C4:C6"), s.GetRange("A4:A6"));
            Assert.Equal("Report!$C$4:$C$6", chart.GetSeriesFormula(0));
        });
        var before = TemplateFile.OriginalXml(Chart);
        var after = _file.Xml(Chart);
        var series = after.All("ser").First();
        Assert.Equal(["10", "20", "30"], series.All("val").Single().All("v").Select(v => v.Value));
        Assert.Equal(["item1", "item2", "item3"], series.All("cat").Single().All("v").Select(v => v.Value));
        foreach (var chart in new[] { before, after }) chart.All("ser").First().Elements().Where(e => e.Name.LocalName is "val" or "cat").ToList().ForEach(e => e.Remove());
        Assert.Equal(before.Normalize(), after.Normalize());
    }

    [Fact]
    public void Title_KeepsFormat()
    {
        _file.EditReport(s =>
        {
            Assert.Equal("Sales", s.GetChart("saleschart").Title);
            s.GetChart("SalesChart").Title = "売上 2026";
        });
        var title = _file.Xml(Chart).All("title").First();
        Assert.Equal("売上 2026", title.Value);
        Assert.Equal("2000", (string?)title.All("rPr").Single().Attribute("sz"));
        Assert.Contains("00AA00", title.All("srgbClr").Select(c => (string?)c.Attribute("val")));
    }

    [Fact]
    public void AddAndRemoveSeries_OnExistingChart()
    {
        _file.EditReport(s =>
        {
            var chart = s.GetChart("SalesChart");
            chart.AddSeries(s.GetRange("D4:D8"), s.GetRange("A4:A8"), s.GetRange("D3"));
            Assert.Equal(3, chart.SeriesCount);
            chart.RemoveSeries(0);
        });
        var series = _file.Xml(Chart).All("ser").ToList();
        Assert.Equal(2, series.Count);
        Assert.Equal("Amount", series[1].All("tx").Single().All("v").Single().Value);
        Assert.Equal(["1", "2"], series.Select(x => (string?)x.All("idx").Single().Attribute("val")));
    }

    [Theory]
    [InlineData(ChartType.Line)]
    [InlineData(ChartType.Bar)]
    [InlineData(ChartType.Column)]
    [InlineData(ChartType.Scatter)]
    public void AddChart_IsValid(ChartType type)
    {
        _file.EditReport(s =>
        {
            var chart = s.AddChart(type);
            chart.Name = "New";
            chart.Title = "New chart";
            chart.AddSeries(type == ChartType.Scatter ? s.GetRange("B4:B8") : s.GetRange("A4:A8"), [s.GetRange("C4:C8"), s.GetRange("D4:D8")]);
        });
        using var excel = new ExcelOperator(_file.Path);
        var reopened = excel.GetSheet("Report").GetChart("New");
        Assert.Equal(("New chart", 2), (reopened.Title, reopened.SeriesCount));
    }

    /// <summary>Changing a shape's text and fill keeps its font.</summary>
    [Fact]
    public void Shape_KeepsTextFormat()
    {
        _file.EditReport(s =>
        {
            var shape = s.GetShape("Message");
            Assert.Equal("hello", shape.Text);
            shape.Text = "一行目\n二行目";
            shape.SetBackground(Color.Aqua);
            shape.SetBorder(Color.Red);
            shape.SetBorderWidth(2);
            shape.Rotation = 30;
        });
        var body = _file.Xml(Drawing).All("txBody").Single();
        Assert.Equal(["一行目", "二行目"], body.All("t").Select(t => t.Value));
        Assert.All(body.All("rPr"), r => Assert.Equal(("1800", "1"), ((string?)r.Attribute("sz"), (string?)r.Attribute("b"))));
        Assert.Empty(_file.Xml(Drawing).All("gradFill"));
    }

    [Fact]
    public void Drawing_CanBeMovedAndResized()
    {
        _file.EditReport(s =>
        {
            var chart = s.GetChart("SalesChart");
            var size = chart.GetSize();
            Assert.InRange(size.width, 475, 485);
            Assert.InRange(size.height, 285, 291);
            chart.RowIndex += 2;
            Assert.Equal(size.height, chart.GetSize().height);
            chart.SetSize(600, 400);
            Assert.Equal((600, 400), chart.GetSize());
        });
    }

    [Fact]
    public void Image_CanBeReplacedAndAdded()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        _file.EditReport(s =>
        {
            s.GetImage("Logo").Replace(new MemoryStream(png));
            Assert.Equal((1, 1), s.AddImage(new MemoryStream(png)).GetSize());
            Assert.Equal(2, s.GetImages().Count);
        });
        Assert.Contains(_file.Entries(), e => e.Key.StartsWith("xl/media/") && e.Value.AsSpan().SequenceEqual(png));
    }

    [Fact]
    public void GetShape_UnknownName_ListsNames()
        => Assert.Contains("Message", Assert.Throws<ArgumentException>(() => _file.EditReport(s => s.GetShape("nope"))).Message);

    /// <summary>A copied sheet has its own chart, showing the data of the copy.</summary>
    [Fact]
    public void CopySheet_CopiesDrawings()
    {
        _file.Edit(x =>
        {
            var copy = x.CopySheet("Report");
            Assert.Equal("Report1", copy.Name);
            Assert.Equal("Report1!$B$4:$B$8", copy.GetChart("SalesChart").GetSeriesFormula(0));
            Assert.Equal("Report!$B$4:$B$8", x.GetSheet("Report").GetChart("SalesChart").GetSeriesFormula(0));
            copy.GetChart("SalesChart").Title = "Copy";
            Assert.Equal("Sales", x.GetSheet("Report").GetChart("SalesChart").Title);
            x.CopySheet("Other Sheet");
        });
        using var excel = new ExcelOperator(_file.Path);
        Assert.Equal(["Report", "Other Sheet", "Report1", "Other Sheet1"], excel.GetSheetNames());
        Assert.Single(excel.GetSheet("Report1").GetImages());
    }

    [Fact]
    public void RenameSheet_UpdatesReferences()
    {
        _file.EditReport(s => s.Name = "売上 (12月)");
        Assert.Equal("SUM('売上 (12月)'!B4:B8)", _file.Xml("xl/worksheets/sheet2.xml").Formula("B1"));
        Assert.Contains("'売上 (12月)'!$B$4:$B$8", _file.Xml(Chart).All("f").Select(f => f.Value));
        Assert.Contains("'売上 (12月)'!$B$4:$B$8", _file.Xml("xl/workbook.xml").All("definedName").Select(n => n.Value));
    }

    [Fact]
    public void RemoveSheet_BreaksReferencesCleanly()
    {
        _file.Edit(x => x.RemoveSheet("Report"));
        Assert.Contains(_file.Xml("xl/workbook.xml").All("definedName"), n => n.Value == "#REF!");
        using var excel = new ExcelOperator(_file.Path);
        Assert.Equal(["Other Sheet"], excel.GetSheetNames());
        Assert.Throws<InvalidOperationException>(() => excel.RemoveSheet("Other Sheet"));
    }

    /// <summary>The main use: fill a template row repeatedly; totals, charts and shapes below follow.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(5)]
    public void RangeTemplate_MovesDrawingsBelow(int reserve)
    {
        _file.EditReport(s =>
        {
            int chartRow = s.GetChart("SalesChart").RowIndex;
            s.SetValue("A5", "{{Name}}");
            s.SetValue("B5", "{{Qty}}");
            using (var t = TemplateFramework.SheetExtensions.GetTemplate(s, 5, "A", 5, "D", InsertShiftType.EntireRow, reserve))
            {
                for (int i = 0; i < 3; i++) t.Flush(new { Name = $"n{i}", Qty = i }, t.FromRow + i + 1);
            }
            Assert.Equal(["n0", "n1", "n2", "item3"], Enumerable.Range(5, 4).Select(r => (string?)s.GetValue(r, 1)));
            Assert.Equal(chartRow + 2, s.GetChart("SalesChart").RowIndex);
            Assert.Equal("Report!$B$4:$B$10", s.GetChart("SalesChart").GetSeriesFormula(0));
        });
        var sheet = _file.Xml("xl/worksheets/sheet1.xml");
        Assert.Equal("B7*C7", sheet.Formula("D7"));
        Assert.Equal("SUM(D4:D10)", sheet.Formula("D11"));
    }

    /// <summary>What each kind of placement means when rows and columns change under the drawing.</summary>
    [Theory]
    [InlineData(DrawingPlacement.MoveAndSize, 11, 1, 384, 180)]
    [InlineData(DrawingPlacement.MoveOnly, 11, 1, 128, 60)]
    [InlineData(DrawingPlacement.FreeFloating, 9, 0, 128, 60)]
    public void Placement_DecidesWhatHappensToDrawing(DrawingPlacement placement, int row, int column, int width, int height)
    {
        _file.Edit(x =>
        {
            var s = x.AddSheet("P");
            for (int c = 1; c <= 6; c++) s.SetColumnWidth(c, 64 / 7.0);
            for (int r = 1; r <= 20; r++) s.SetRowHeight(r, 15);
            var shape = s.AddShape(ShapeStyle.Rectangle);
            shape.Name = "Box";
            Assert.Equal(DrawingPlacement.MoveOnly, shape.Placement);
            shape.AnchorTo(s.GetRange("B10:C12"), placement);
            Assert.Equal((placement, 9, 1, (128, 60)), (shape.Placement, shape.RowIndex, shape.ColumnIndex, shape.GetSize()));
            Assert.Equal("B10:C12", shape.GetAnchorRange().Address);

            s.InsertRow(3, 2);
            s.SetRowHeight(3, 15);
            s.SetRowHeight(4, 15);
            for (int c = 1; c <= 3; c++) s.SetColumnWidth(c, 192 / 7.0);
            for (int r = 12; r <= 14; r++) s.SetRowHeight(r, 45);
        });
        using var excel = new ExcelOperator(_file.Path);
        var saved = excel.GetSheet("P").GetShape("Box");
        Assert.Equal((placement, row, column, (width, height)), (saved.Placement, saved.RowIndex, saved.ColumnIndex, saved.GetSize()));
        Assert.Equal(placement == DrawingPlacement.FreeFloating ? 64 : 0, saved.Left);
    }

    /// <summary>Changing the setting alone moves nothing, whichever way the file states the position.</summary>
    [Fact]
    public void Placement_CanBeChanged_WithoutMoving()
    {
        _file.EditReport(s =>
        {
            foreach (var drawing in new ExcelDrawing[] { s.GetChart("SalesChart"), s.GetShape("Message"), s.GetImage("Logo"), s.AddShape(ShapeStyle.Ellipse) })
            {
                var before = (drawing.RowIndex, drawing.ColumnIndex, drawing.Left, drawing.Top, drawing.GetSize());
                foreach (var placement in new[] { DrawingPlacement.FreeFloating, DrawingPlacement.MoveOnly, DrawingPlacement.MoveAndSize, DrawingPlacement.FreeFloating })
                {
                    drawing.Placement = placement;
                    Assert.Equal(placement, drawing.Placement);
                    Assert.Equal(before, (drawing.RowIndex, drawing.ColumnIndex, drawing.Left, drawing.Top, drawing.GetSize()));
                }
                drawing.SetSize(210, 90);
                Assert.Equal((DrawingPlacement.FreeFloating, (210, 90)), (drawing.Placement, drawing.GetSize()));
            }
        });
    }

    [Fact]
    public void AnchorTo_LastCellOfSheet_AndOtherSheet()
    {
        _file.Edit(x =>
        {
            var s = x.GetSheet("Report");
            var shape = s.AddShape(ShapeStyle.Rectangle);
            shape.AnchorTo(s.GetRange("XFC1048575:XFD1048576"));
            Assert.Equal("XFC1048575:XFD1048576", shape.GetAnchorRange().Address);
            Assert.Throws<ArgumentException>(() => shape.AnchorTo(x.AddSheet("Other").GetRange("A1")));
        });
    }

    [Theory]
    [InlineData(DrawingPlacement.MoveAndSize)]
    [InlineData(DrawingPlacement.MoveOnly)]
    [InlineData(DrawingPlacement.FreeFloating)]
    public void AnchorTo_WithMargin(DrawingPlacement placement)
    {
        _file.Edit(x =>
        {
            var s = x.AddSheet("Margin");
            var cells = s.GetRange("B3:D6");
            var shape = s.AddShape(ShapeStyle.Rectangle);
            shape.AnchorTo(cells, placement);
            var full = shape.GetSize();

            shape.AnchorTo(cells, placement, 4);
            Assert.Equal((2, 1, 4, 4), (shape.RowIndex, shape.ColumnIndex, shape.Left, shape.Top));
            Assert.Equal((full.width - 8, full.height - 8), shape.GetSize());
            Assert.Equal((placement, "B3:D6"), (shape.Placement, shape.GetAnchorRange().Address));

            shape.AnchorTo(cells, placement, new DrawingMargin(1, 2, 3, 0));
            Assert.Equal((1, 2), (shape.Left, shape.Top));
            Assert.Equal((full.width - 4, full.height - 2), shape.GetSize());

            // Wider than the first column and the first row
            shape.AnchorTo(cells, placement, new DrawingMargin(full.width / 2, full.height / 2, 1, 1));
            Assert.Equal((4, 2), (shape.RowIndex, shape.ColumnIndex));
            Assert.Equal((full.width - full.width / 2 - 1, full.height - full.height / 2 - 1), shape.GetSize());
        });
    }

    [Fact]
    public void AnchorTo_WithMargin_ThatCannotBe_ChangesNothing()
    {
        _file.Edit(x =>
        {
            var s = x.AddSheet("Margin");
            var shape = s.AddShape(ShapeStyle.Rectangle);
            string before = shape.Element.OuterXml;
            Assert.Throws<ArgumentException>(() => shape.AnchorTo(s.GetRange("B3"), margin: 500));
            Assert.Throws<ArgumentOutOfRangeException>(() => shape.AnchorTo(s.GetRange("B3"), margin: -1));
            Assert.Equal(before, shape.Element.OuterXml);

            shape.AnchorTo(s.GetRange("XFD1048576"), margin: 2);
            Assert.Equal("XFD1048576", shape.GetAnchorRange().Address);
        });
    }

    [Fact]
    public void Shape_TextAlignment()
    {
        _file.EditReport(s =>
        {
            var shape = s.GetShape("Message");
            shape.Text = "a\nb";
            (shape.VerticalAlignment, shape.HorizontalAlignment) = (VerticalAlignment.Bottom, HorizontalAlignment.Right);
            Assert.Equal((VerticalAlignment.Bottom, HorizontalAlignment.Right), (shape.VerticalAlignment, shape.HorizontalAlignment));
            Assert.Throws<ArgumentOutOfRangeException>(() => shape.VerticalAlignment = VerticalAlignment.Justify);
        });
        var body = _file.Xml(Drawing).All("txBody").Single();
        Assert.Equal("b", (string?)body.All("bodyPr").Single().Attribute("anchor"));
        Assert.All(body.All("pPr"), p => Assert.Equal("r", (string?)p.Attribute("algn")));
        Assert.Equal(2, body.All("pPr").Count());
    }
}
