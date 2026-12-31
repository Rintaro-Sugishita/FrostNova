using System.Drawing;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal.Printing;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Waterfall and treemap charts, which Excel stores apart from the older kinds.</summary>
public sealed class ModernChartTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
    private readonly string _filled = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

    public void Dispose()
    {
        File.Delete(_path);
        File.Delete(_filled);
    }

    private static readonly (string name, int value)[] Steps = [("期首", 1200), ("売上", 850), ("値引", -120), ("粗利", 1930), ("経費", -310), ("期末", 1620)];
    private static readonly (string group, string item, int value)[] Items = [("果物", "りんご", 50), ("", "みかん", 30), ("野菜", "人参", 40), ("", "大根", 10), ("魚", "鮭", 25)];

    private static ExcelDrawingChart Waterfall(Sheet s)
    {
        for (int i = 0; i < Steps.Length; i++) (s.GetRange(i + 2, 1).Value, s.GetRange(i + 2, 2).Value) = (Steps[i].name, Steps[i].value);
        s.GetRange("B1").Value = "金額";
        var chart = s.AddChart(ChartType.Waterfall);
        chart.AddSeries(s.GetRange("B2:B7"), s.GetRange("A2:A7"), s.GetRange("B1"));
        chart.TotalPoints = [0, 3, 5];
        (chart.RowIndex, chart.ColumnIndex) = (1, 6);
        return chart;
    }

    private static ExcelDrawingChart Treemap(Sheet s)
    {
        for (int i = 0; i < Items.Length; i++)
        {
            if (Items[i].group != "") s.GetRange(i + 2, 1).Value = Items[i].group;
            (s.GetRange(i + 2, 2).Value, s.GetRange(i + 2, 3).Value) = (Items[i].item, Items[i].value);
        }
        var chart = s.AddChart(ChartType.Treemap);
        chart.AddSeries(s.GetRange("C2:C6"), s.GetRange("A2:B6"));
        (chart.RowIndex, chart.ColumnIndex) = (1, 6);
        return chart;
    }

    private void Create(Action<Sheet> build) => Create((_, s) => build(s));

    private void Create(Action<ExcelOperator, Sheet> build)
    {
        using (var x = new ExcelOperator())
        {
            x.Open();
            build(x, x.GetSheet(1));
            x.SaveAs(_path);
        }
        TemplateFile.AssertValid(_path);
    }

    private static List<int> Colored(ExcelDrawingChart chart)
        => chart.Part.RootElement!.Descendants().Where(e => e.LocalName is "dataPt" or "dPt").Select(e => int.Parse(e.LocalName == "dataPt" ? e.GetAttribute("idx", "").Value! : e.ChildElements.First(c => c.LocalName == "idx").GetAttribute("val", "").Value!)).ToList();

    [Fact]
    public void Waterfall_IsReadBack()
    {
        Create(s =>
        {
            var chart = Waterfall(s);
            chart.Title = "損益";
            chart.LegendPosition = LegendPosition.Bottom;
            chart.HasConnectorLines = false;
            chart.ValueAxis!.Maximum = 2500;
            chart.ValueAxis.Title = "千円";
            chart.ValueAxis.Format = "#,##0";
            chart.SetPointColor(0, 2, Color.Red);
            chart.SetDataLabels(0, ChartLabels.Value, "0.0");
        });
        using var x = new ExcelOperator(_path);
        var read = x.GetSheet(1).GetCharts().Single();
        Assert.Equal(("損益", LegendPosition.Bottom, false, 1), (read.Title, read.LegendPosition, read.HasConnectorLines, read.SeriesCount));
        Assert.Equal((2500.0, "千円", "#,##0"), (read.ValueAxis!.Maximum, read.ValueAxis.Title, read.ValueAxis.Format));
        Assert.Equal([0, 3, 5], read.TotalPoints);
        Assert.EndsWith("$B$2:$B$7", read.GetSeriesFormula(0));
        Assert.Equal([2], Colored(read));
        read.SetSeriesRange(0, x.GetSheet(1).GetRange("B2:B4"), x.GetSheet(1).GetRange("A2:A4"));
        Assert.EndsWith("$B$2:$B$4", read.GetSeriesFormula(0));
    }

    /// <summary>Excel refuses to open a whole workbook when the chart comes without these.</summary>
    [Fact]
    public void Chart_HasItsStyleParts_AndAFallback()
    {
        Create(s => Waterfall(s));
        using var file = SpreadsheetDocument.Open(_path, false);
        var drawing = file.WorkbookPart!.WorksheetParts.Single().DrawingsPart!;
        var part = Assert.Single(drawing.ExtendedChartParts);
        Assert.Single(part.GetPartsOfType<ChartStylePart>());
        Assert.Single(part.GetPartsOfType<ChartColorStylePart>());
        Assert.Contains(drawing.WorksheetDrawing!.Descendants(), e => e.LocalName == "Fallback");
    }

    [Fact]
    public void Treemap_GroupsAreColored_ByName()
    {
        Create(s =>
        {
            var chart = Treemap(s);
            Assert.Equal(TreemapGroupLabels.Overlapping, chart.GroupLabels);
            chart.GroupLabels = TreemapGroupLabels.Banner;
            chart.SetGroupColor("野菜", Color.Green);
            Assert.Throws<ArgumentException>(() => chart.SetGroupColor("肉", Color.Green));
        });
        using var x = new ExcelOperator(_path);
        var read = x.GetSheet(1).GetCharts().Single();
        Assert.Equal(TreemapGroupLabels.Banner, read.GroupLabels);
        Assert.Equal([3], Colored(read)); // 果物, りんご, みかん, 野菜
    }

    [Fact]
    public void UnsuitableSettings_AreRefused()
    {
        using var x = new ExcelOperator();
        x.Open();
        var s = x.GetSheet(1);
        var (fall, map, column) = (Waterfall(s), Treemap(x.AddSheet("M")), s.AddChart(ChartType.Column));
        Assert.Throws<NotSupportedException>(() => fall.AddSeries(s.GetRange("B2:B7"), s.GetRange("A2:A7")));
        Assert.Throws<NotSupportedException>(() => fall.AddSeries(ChartType.Line, s.GetRange("B2:B7"), s.GetRange("A2:A7")));
        Assert.Throws<InvalidOperationException>(() => fall.GroupLabels);
        Assert.Throws<InvalidOperationException>(() => fall.ChartPart);
        Assert.Throws<InvalidOperationException>(() => map.TotalPoints = [1]);
        Assert.Throws<InvalidOperationException>(() => column.TotalPoints);
        Assert.Throws<InvalidOperationException>(() => column.SetGroupColor("a", Color.Red));
        Assert.Null(map.ValueAxis);
    }

    [Fact]
    public void InsertedAndDeletedRows_MoveThePoints()
    {
        Create(s =>
        {
            var chart = Waterfall(s);
            chart.SetPointColor(0, 1, Color.Red);
            var old = s.AddChart(ChartType.Column);
            old.AddSeries(s.GetRange("B2:B7"), s.GetRange("A2:A7"));
            old.SetPointColor(0, 1, Color.Red);
            old.SetPointColor(0, 4, Color.Blue);
            s.InsertRow(4, 2);
            Assert.EndsWith("$B$2:$B$9", chart.GetSeriesFormula(0));
            Assert.Equal([0, 5, 7], chart.TotalPoints);
            Assert.Equal([1, 6], Colored(old));
            s.DeleteRow(3);
            Assert.Equal([0, 4, 6], chart.TotalPoints);
            Assert.Empty(Colored(chart));
            Assert.Equal([5], Colored(old));
            s.InsertRow(1);
            s.InsertColumn(1);
            Assert.EndsWith("$C$3:$C$9", chart.GetSeriesFormula(0));
            Assert.Equal([0, 4, 6], chart.TotalPoints);
        });
    }

    [Fact]
    public void InsertedAndDeletedRows_MoveTheGroups()
    {
        Create(s =>
        {
            var chart = Treemap(s);
            chart.SetGroupColor("野菜", Color.Green);
            chart.SetGroupColor("魚", Color.Blue);
            Assert.Equal([3, 6], Colored(chart));
            s.DeleteRow(3);
            Assert.Equal([2, 5], Colored(chart));
            s.DeleteRow(5);
            Assert.Equal([2], Colored(chart));
        });
    }

    [Fact]
    public void CopiedSheet_ShowsItsOwnCells()
    {
        Create((x, s) =>
        {
            Waterfall(s);
            var copy = x.CopySheet(s.Name);
            copy.Name = "Copy";
        });
        using var x = new ExcelOperator(_path);
        Assert.Equal("Copy!$B$2:$B$7", x.GetSheet("Copy").GetCharts().Single().GetSeriesFormula(0));
        Assert.Equal([0, 3, 5], x.GetSheet("Copy").GetCharts().Single().TotalPoints);
        Assert.DoesNotContain("Copy", x.GetSheet(1).GetCharts().Single().GetSeriesFormula(0));
    }

    /// <summary>Excel itself refers to the cells through hidden names, which a copy must not share.</summary>
    [Fact]
    public void HiddenNamesOfExcel_AreFollowed()
    {
        Create(s => Waterfall(s));
        using (var file = SpreadsheetDocument.Open(_path, true))
        {
            var part = file.WorkbookPart!.WorksheetParts.Single().DrawingsPart!.ExtendedChartParts.Single();
            var names = new DocumentFormat.OpenXml.Spreadsheet.DefinedNames();
            foreach (var formula in part.RootElement!.Descendants().Where(e => e.LocalName == "f").Cast<DocumentFormat.OpenXml.OpenXmlLeafTextElement>())
            {
                var name = $"_xlchart.v1.{names.ChildElements.Count}";
                names.AppendChild(new DocumentFormat.OpenXml.Spreadsheet.DefinedName(formula.Text) { Name = name, Hidden = true });
                formula.Text = name;
            }
            file.WorkbookPart.Workbook!.Sheets!.InsertAfterSelf(names);
        }
        using (var x = new ExcelOperator(_path))
        {
            var s = x.GetSheet(1);
            var copy = x.CopySheet(s.Name);
            copy.Name = "Copy";
            s.InsertRow(3);
            Assert.EndsWith("$B$2:$B$8", s.GetCharts().Single().GetSeriesFormula(0));
            Assert.Equal([0, 4, 6], s.GetCharts().Single().TotalPoints);
            Assert.Equal("Copy!$B$2:$B$7", copy.GetCharts().Single().GetSeriesFormula(0));
            Assert.Equal([0, 3, 5], copy.GetCharts().Single().TotalPoints);
            x.SaveAs(_filled);
        }
        TemplateFile.AssertValid(_filled);
    }

    private void Fill(object data, Action<Sheet> build, Action<Sheet> check)
    {
        Create(build);
        using (var x = new ExcelOperator(_path))
        {
            x.GetSheet(1).Fill(data);
            x.SaveAs(_filled);
        }
        TemplateFile.AssertValid(_filled);
        using var y = new ExcelOperator(_filled);
        check(y.GetSheet(1));
    }

    private static void Put(Sheet s, params string[] cells)
    {
        foreach (var cell in cells) s.GetRange(cell[..cell.IndexOf(' ')]).Value = cell[(cell.IndexOf(' ') + 1)..];
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void Template_KeepsTotalsAtTheirRows(int count)
    {
        Fill(new { Start = 100, Items = Enumerable.Range(1, count).Select(i => new { Name = $"項目{i}", Amount = i * 10 }), End = 200 }, s =>
        {
            Put(s, "A1 期首", "B1 {{Start}}", "A2 {{#Items}}{{Name}}", "B2 {{Amount}}{{/Items}}", "A3 期末", "B3 {{End}}");
            foreach (var type in new[] { ChartType.Waterfall, ChartType.Column })
            {
                var chart = s.AddChart(type);
                chart.AddSeries(s.GetRange("B1:B3"), s.GetRange("A1:A3"));
                chart.SetPointColor(0, 1, Color.Orange);
                chart.SetPointColor(0, 2, Color.Gray);
                if (type == ChartType.Waterfall) chart.TotalPoints = [0, 2];
                chart.AnchorTo(s.GetRange("D8:J20"), DrawingPlacement.MoveOnly);
            }
        }, s =>
        {
            var charts = s.GetCharts();
            Assert.Equal([0, count + 1], charts[0].TotalPoints);
            Assert.All(charts, c => Assert.EndsWith($"$B$1:$B${count + 2}", c.GetSeriesFormula(0)));
            Assert.All(charts, c => Assert.Equal(Enumerable.Range(1, count + 1), Colored(c)));
        });
    }

    [Fact]
    public void Template_RepeatsTheChart_WithItsOwnPoints()
    {
        var shops = new[] { new { Name = "東京", Items = new[] { 1, 2, 3 } }, new { Name = "大阪", Items = new[] { 4 } } };
        Fill(new { Shops = shops }, s =>
        {
            Put(s, "A1 {{#Shops}}{{Name}}", "B1 10", "A2 {{#Items}}x", "B2 {{.}}{{/Items}}", "A3 計", "B3 50", "C3 {{/Shops}}");
            var chart = s.AddChart(ChartType.Waterfall);
            chart.Title = "{{Name}}店";
            chart.AddSeries(s.GetRange("B1:B3"), s.GetRange("A1:A3"));
            chart.TotalPoints = [0, 2];
            chart.AnchorTo(s.GetRange("E1:J3"), DrawingPlacement.MoveOnly);
        }, s =>
        {
            var charts = s.GetCharts().OrderBy(c => c.RowIndex).ToList();
            Assert.Equal(["東京店", "大阪店"], charts.Select(c => c.Title));
            Assert.Equal([[0, 4], [0, 2]], charts.Select(c => c.TotalPoints));
            Assert.Equal(["$B$1:$B$5", "$B$6:$B$8"], charts.Select(c => c.GetSeriesFormula(0).Split('!')[1]));
            Assert.All(charts, c => Assert.Single(c.Part.GetPartsOfType<ChartStylePart>()));
        });
    }

    [Fact]
    public void Template_FillsTreemap_AndKeepsTheColorOfAFixedGroup()
    {
        Fill(new { Items = Enumerable.Range(1, 4).Select(i => new { Name = $"品{i}", Amount = i }) }, s =>
        {
            Put(s, "A1 商品", "B1 {{#Items}}{{Name}}", "C1 {{Amount}}{{/Items}}", "A2 その他", "B2 雑", "C2 3");
            var chart = s.AddChart(ChartType.Treemap);
            chart.AddSeries(s.GetRange("C1:C2"), s.GetRange("A1:B2"));
            chart.SetGroupColor("その他", Color.Gray);
            chart.AnchorTo(s.GetRange("E10:J20"), DrawingPlacement.MoveOnly);
        }, s =>
        {
            var chart = s.GetCharts().Single();
            Assert.EndsWith("$C$1:$C$5", chart.GetSeriesFormula(0));
            var expected = Colored(chart);
            chart.SetGroupColor("その他", Color.Gray);
            Assert.Equal(expected, Colored(chart));
            Assert.Single(expected);
        });
    }

    [Theory]
    [InlineData(PrintLayout.Excel)]
    [InlineData(PrintLayout.LibreOffice)]
    public void Charts_ArePrinted(PrintLayout layout)
    {
        using var x = new ExcelOperator();
        x.Open();
        Waterfall(x.GetSheet(1));
        Treemap(x.AddSheet("M")).SetGroupColor("魚", Color.FromArgb(1, 2, 3));
        using var stream = new MemoryStream();
        Assert.Empty(x.SavePdf(stream, new PrintOptions { Layout = layout }).Omissions);
        Assert.True(stream.Length > 1000);
    }

    /// <summary>The areas of a treemap are as large as the values, in the colors of the groups.</summary>
    [Fact]
    public void Treemap_IsDrawn_InProportion()
    {
        using var x = new ExcelOperator();
        x.Open();
        var chart = Treemap(x.GetSheet(1));
        chart.LegendPosition = LegendPosition.None;
        chart.SetDataLabels(0, ChartLabels.None);
        var colors = new[] { ("果物", Color.FromArgb(250, 0, 0)), ("野菜", Color.FromArgb(0, 250, 0)), ("魚", Color.FromArgb(0, 0, 250)) };
        foreach (var (name, color) in colors) chart.SetGroupColor(name, color);
        using var stream = new MemoryStream();
        chart.SaveImage(stream);
        var pixels = Bitmap.Read(stream.ToArray()).Rgb().Chunk(3).Select(p => (p[0], p[1], p[2])).ToList();
        int Count(Color c) => pixels.Count(p => p == (c.R, c.G, c.B));
        double Share(Color c) => Count(c) / (double)colors.Sum(o => Count(o.Item2));
        Assert.Equal(80 / 155.0, Share(colors[0].Item2), 0.02);
        Assert.Equal(50 / 155.0, Share(colors[1].Item2), 0.02);
        Assert.Equal(25 / 155.0, Share(colors[2].Item2), 0.02);
    }
}
