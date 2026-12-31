using System.Drawing;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Charts created from scratch.</summary>
public sealed class ChartDesignTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

    public void Dispose() => File.Delete(_path);

    internal static void Build(ExcelOperator x)
    {
        var s = x.GetSheet(1);
        object[][] data = [["", "売上", "原価", "率"], ["1月", 120, 80, 0.33], ["2月", 150, 90, 0.4], ["3月", 90, 70, 0.22], ["4月", 200, 110, 0.45]];
        for (int r = 0; r < 5; r++) for (int c = 0; c < 4; c++) s.GetRange(r + 1, c + 1).Value = data[r][c];
        int n = 0;
        foreach (var type in Enum.GetValues<ChartType>())
        {
            var chart = s.AddChart(type);
            (chart.RowIndex, chart.ColumnIndex) = (7 + n / 3 * 16, 1 + n++ % 3 * 7);
            chart.SetSize(400, 280);
            chart.Title = type.ToString();
            chart.AddSeries(s.GetRange("B2:B5"), s.GetRange("A2:A5"), s.GetRange("B1"));
            if (type is not (ChartType.Pie or ChartType.Waterfall or ChartType.Treemap)) chart.AddSeries(s.GetRange("C2:C5"), s.GetRange("A2:A5"), s.GetRange("C1"));
        }
        var combined = s.AddChart(ChartType.Column);
        (combined.RowIndex, combined.ColumnIndex) = (90, 1);
        combined.Title = "複合";
        combined.AddSeries(s.GetRange("B2:B5"), s.GetRange("A2:A5"), s.GetRange("B1"));
        combined.AddSeries(ChartType.Column, s.GetRange("C2:C5"), s.GetRange("A2:A5"), s.GetRange("C1"));
        combined.AddSeries(ChartType.Line, s.GetRange("D2:D5"), s.GetRange("A2:A5"), s.GetRange("D1"), onSecondaryAxis: true);
        combined.ValueAxis!.Title = "千円";
        combined.ValueAxis.Maximum = 300;
        combined.ValueAxis.MajorUnit = 100;
        combined.ValueAxis.Format = "#,##0";
        combined.SecondaryValueAxis!.Format = "0%";
        combined.SecondaryValueAxis.Minimum = 0;
        combined.CategoryAxis!.Title = "月";
        combined.LegendPosition = LegendPosition.Right;
        combined.SetSeriesColor(0, Color.SteelBlue);
        combined.SetSeriesColor(2, Color.Red);
        combined.SetSeriesLine(2, width: 1.5, isSmooth: true);
        combined.SetDataLabels(2, ChartLabels.Value, "0%");
        var pie = s.GetCharts().First(c => c.Title == "Pie");
        pie.SetDataLabels(0, ChartLabels.Percentage | ChartLabels.CategoryName);
        pie.SetPointColor(0, 2, Color.Gold);
        pie.LegendPosition = LegendPosition.None;
    }

    [Fact]
    public void AllTypes_AreValid_AndReadBack()
    {
        using (var x = new ExcelOperator())
        {
            x.Open();
            Build(x);
            x.SaveAs(_path);
        }
        TemplateFile.AssertValid(_path);
        using var y = new ExcelOperator(_path);
        var charts = y.GetSheet(1).GetCharts().ToList();
        Assert.Equal(Enum.GetValues<ChartType>().Length + 1, charts.Count);
        var combined = charts[^1];
        Assert.Equal(3, combined.SeriesCount);
        Assert.Equal(("千円", 300.0, 100.0, "#,##0", true), (combined.ValueAxis!.Title, combined.ValueAxis.Maximum, combined.ValueAxis.MajorUnit, combined.ValueAxis.Format, combined.ValueAxis.HasGridLines));
        Assert.Equal(("0%", 0.0, null), (combined.SecondaryValueAxis!.Format, combined.SecondaryValueAxis.Minimum, combined.SecondaryValueAxis.Maximum));
        Assert.Equal(LegendPosition.Right, combined.LegendPosition);
        Assert.Null(charts.First(c => c.Title == "Pie").ValueAxis);
        Assert.EndsWith("$D$2:$D$5", combined.GetSeriesFormula(2));
        // Excel draws curves when a line does not say otherwise.
        Assert.All(charts.SelectMany(c => c.Part.RootElement!.Descendants()).Where(e => e.LocalName == "ser" && e.Parent!.LocalName is "lineChart" or "scatterChart"), s => Assert.Contains(s.ChildElements, e => e.LocalName == "smooth"));
    }

    [Fact]
    public void AllTypes_ArePrinted()
    {
        using var x = new ExcelOperator();
        x.Open();
        Build(x);
        using var pdf = new MemoryStream();
        Assert.Empty(x.SavePdf(pdf).Omissions);
    }

    [Fact]
    public void UnsuitableCombinations_AreRefused()
    {
        using var x = new ExcelOperator();
        x.Open();
        var s = x.GetSheet(1);
        var (values, names) = (s.GetRange("B1:B3"), s.GetRange("A1:A3"));
        Assert.Throws<ArgumentException>(() => s.AddChart(ChartType.Pie).AddSeries(ChartType.Line, values, names));
        Assert.Throws<ArgumentException>(() => s.AddChart(ChartType.Bar).AddSeries(ChartType.Line, values, names));
        var chart = s.AddChart(ChartType.Column);
        chart.AddSeries(ChartType.Line, values, names); // the empty columns make way
        Assert.Equal(1, chart.SeriesCount);
        Assert.Single(chart.ChartPart.ChartSpace!.Descendants(), e => e.LocalName.EndsWith("Chart") && e.LocalName != "chart");
        Assert.Throws<InvalidOperationException>(() => chart.CategoryAxis!.MajorUnit = 1);
    }

    /// <summary>Other programs than Excel draw charts without colors and lines when the file has no theme.</summary>
    [Fact]
    public void NewWorkbook_HasTheme_AndPercentAxis()
    {
        using var x = new ExcelOperator();
        x.Open();
        Build(x);
        Assert.NotNull(x.Document.WorkbookPart!.ThemePart?.Theme?.ThemeElements?.ColorScheme);
        Assert.Contains(x.GetSheet(1).GetCharts().First(c => c.Title == "StackedColumn100").ChartPart.ChartSpace!.Descendants<DocumentFormat.OpenXml.Drawing.Charts.NumberingFormat>(), f => f.FormatCode == "0%");
    }

    [Fact]
    public void AllTypes_ArePrinted_AsLibreOfficeDoes()
    {
        using var x = new ExcelOperator();
        x.Open();
        Build(x);
        using var stream = new MemoryStream();
        var result = x.SavePdf(stream, new PrintOptions { Layout = PrintLayout.LibreOffice });
        Assert.Empty(result.Omissions);
        Assert.True(stream.Length > 10_000);
    }
}
