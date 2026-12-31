using System.Drawing;
using System.Globalization;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

public class ExcelFormatTests
{
    private static CultureInfo Culture(string name)
    {
        if (name != "era") return CultureInfo.GetCultureInfo(name);
        var era = new CultureInfo("ja-JP");
        era.DateTimeFormat.Calendar = new JapaneseCalendar();
        return era;
    }

    // Every one of these was compared with what Excel shows.
    [Theory]
    [InlineData("yyyy/MM/dd HH:mm", "ja-JP", "yyyy/mm/dd hh:mm")]
    [InlineData("yyyy年M月d日(ddd)", "ja-JP", "[$-411]yyyy\"年\"m\"月\"d\"日(\"ddd)")]
    [InlineData("D", "en-US", "[$-409]dddd, mmmm d, yyyy")]
    [InlineData("ddd, dd MMM yyyy", "ja-JP", "[$-411]ddd, dd m\"月 \"yyyy")]
    [InlineData("tt h:mm", "ja-JP", "[$-411]AM/PM h:mm")]
    [InlineData("HH:mm:ss.fff", "ja-JP", "hh:mm:ss.000")]
    [InlineData("s", "ja-JP", "yyyy-mm-dd\"T\"hh:mm:ss")]
    [InlineData("ggy年M月d日", "era", "[$-411]ggge\"年\"m\"月\"d\"日\"")]
    [InlineData("dd\\/MM", "de-DE", "dd/mm")]
    [InlineData("d", "de-DE", "dd.mm.yyyy")]
    public void Dates(string format, string culture, string expected)
    {
        Assert.Equal(expected, ExcelFormat.FromDotNet<DateTime>(format, Culture(culture)).Replace('\u202F', ' '));
        // What this library shows is the same, too.
        using var excel = new ExcelOperator();
        excel.Open();
        var cell = excel.GetSheet(1).GetRange("A1");
        foreach (var date in new[] { new DateTime(2026, 12, 25, 15, 4, 5, 320), new DateTime(2027, 1, 2, 0, 30, 0) })
        {
            cell.Value = date;
            cell.SetFormat<DateTime>(format, Culture(culture));
            Assert.Equal(date.ToString(format, Culture(culture)), cell.Text);
        }
    }

    [Theory]
    [InlineData("N2", "ja-JP", "#,##0.00")]
    [InlineData("C", "ja-JP", "\"￥\"#,##0")]
    [InlineData("C2", "", "\"¤\"#,##0.00;(\"¤\"#,##0.00)")]
    [InlineData("P1", "en-US", "#,##0.0%")]
    [InlineData("F3", "ja-JP", "0.000")]
    [InlineData("E2", "ja-JP", "0.00E+000")]
    [InlineData("G", "ja-JP", "General")]
    [InlineData("#,##0;△#,##0;-", "ja-JP", "#,##0;\"△\"#,##0;-")]
    [InlineData("#,##0.0;;zero", "ja-JP", "#,##0.0;-#,##0.0;\"zero\"")]
    [InlineData("0 円", "ja-JP", "0\" 円\"")]
    [InlineData("'n = '0.0", "ja-JP", "\"n = \"0.0")]
    [InlineData("0' \"x\"'", "ja-JP", "0\" \"\\\"\"x\"\\\"")]
    [InlineData("#,##0,,.00", "ja-JP", "#,##0,,.00")]
    [InlineData("000-0000", "ja-JP", "000-0000")]
    public void Numbers(string format, string culture, string expected)
    {
        Assert.Equal(expected, ExcelFormat.FromDotNet<double>(format, Culture(culture)));
        using var excel = new ExcelOperator();
        excel.Open();
        var cell = excel.GetSheet(1).GetRange("A1");
        foreach (var number in new[] { 1234567.891, -98765.432, 0 })
        {
            cell.Value = number;
            cell.SetFormat<double>(format, Culture(culture));
            Assert.Equal((number + 0.0).ToString(format, Culture(culture)), cell.Text);
        }
    }

    [Fact]
    public void OtherTypes()
    {
        var ja = Culture("ja-JP");
        Assert.Equal("00000", ExcelFormat.FromDotNet<int>("D5", ja));
        Assert.Equal("yyyy/mm/dd", ExcelFormat.FromDotNet<DateOnly?>("", ja));
        Assert.Equal("h:mm", ExcelFormat.FromDotNet<TimeOnly>("t", ja));
        Assert.Equal("hh:mm:ss.00", ExcelFormat.FromDotNet<TimeSpan>(@"hh\:mm\:ss\.ff", ja));
        Assert.Equal("hh\"時間\"mm\"分\"", ExcelFormat.FromDotNet<TimeSpan>("hh'時間'mm'分'", ja));
    }

    [Theory]
    [InlineData("HH MM")] // would be taken for minutes
    [InlineData("mm")]
    [InlineData("h:mm")]
    [InlineData("HH:mm tt")]
    [InlineData("o")]
    [InlineData("HH:mm:ss.FF")]
    [InlineData("yyyy-MM-ddTHH:mm:ssK")]
    [InlineData("ggyy")]
    public void Dates_ExcelCannotShow_AreRefused(string format) => Assert.Throws<NotSupportedException>(() => ExcelFormat.FromDotNet<DateTime>(format, Culture("ja-JP")));

    [Fact]
    public void Others_ExcelCannotShow_AreRefused()
    {
        var ja = Culture("ja-JP");
        foreach (var format in new[] { "G3", "e2", "0.0‰", "0.0e0" }) Assert.Throws<NotSupportedException>(() => ExcelFormat.FromDotNet<double>(format, ja));
        Assert.Throws<NotSupportedException>(() => ExcelFormat.FromDotNet<double>("#,##0", Culture("hi-IN")));
        Assert.Throws<NotSupportedException>(() => ExcelFormat.FromDotNet<int>("X4", ja));
        foreach (var format in new[] { "c", @"d\.hh\:mm" }) Assert.Throws<NotSupportedException>(() => ExcelFormat.FromDotNet<TimeSpan>(format, ja));
        Assert.Throws<NotSupportedException>(() => ExcelFormat.FromDotNet<string>("x", ja));
        Assert.Throws<FormatException>(() => ExcelFormat.FromDotNet<DateTime>("q", ja));
        Assert.Throws<FormatException>(() => ExcelFormat.FromDotNet<double>("D2", ja));
    }

    [Fact]
    public void WholeColumnsAndRows_GetTheFormatThemselves()
    {
        using var file = new TemplateFile();
        file.Edit(x =>
        {
            var s = x.AddSheet("Bands");
            s.SetValue("C5", 1);
            s.GetRange("B:D").SetFormat("0.00");
            s.GetRange("5:6").SetBackground(Color.Yellow);
            s.GetRange("C:C").SetBold(true);
            Assert.True(s.Context.StoredCells(Internal.SheetContext.Everything).Count < 20);
            foreach (var (address, format, color, bold) in new[] { ("C5", "0.00", Color.Yellow, true), ("C6", "0.00", Color.Yellow, true), ("B6", "0.00", Color.Yellow, false), ("C9", "0.00", (Color?)null, true), ("Z6", "General", Color.Yellow, false), ("Z9", "General", null, false) })
            {
                var style = s.GetRange(address).Style;
                Assert.Equal((address, format, color?.ToArgb(), bold), (address, style.Format, style.Background?.ToArgb(), style.IsBold));
            }
            s.SetValue("C100", 2);
            Assert.Equal("2.00", s.GetRange("C100").Text);
            s.GetRange("B:D").ClearFormats();
            Assert.Equal("General", s.GetRange("C100").Style.Format);
            Assert.Equal("General", s.GetRange("C9").Style.Format);
        });
    }

    [Fact]
    public void FormattingLargeData_KeepsItCompact()
    {
        using var file = new TemplateFile();
        file.Edit(x =>
        {
            var s = x.AddSheet("Large");
            var range = s.GetRange("A1").SetData(Enumerable.Range(1, 3000).Select(i => new { A = i, B = i % 2 == 0 ? i : (int?)null, C = new DateOnly(2026, 1, 1) }));
            s.GetRange("B2:B3001").SetFormat<int>("N1", CultureInfo.InvariantCulture);
            s.GetRange("A1:C3001").DrawBorder(Color.Red);
            s.GetRange("C:C").SetFormat<DateOnly>("yyyy.MM.dd", CultureInfo.InvariantCulture);
            Assert.Single(s.Context.Blocks);
            Assert.Equal(("1000.0", "2026.01.01"), (s.GetRange("B1001").Text.Replace(",", ""), s.GetRange("C3001").Text));
        });
        using var excel = new ExcelOperator(file.Path);
        var sheet = excel.GetSheet("Large");
        Assert.Equal(BorderStyle.Thin, sheet.GetRange("B3000").Style.LeftBorder.Style);
        Assert.Equal(("#,##0.0", "yyyy.mm.dd"), (sheet.GetRange("B3000").Style.Format, sheet.GetRange("C3000").Style.Format));
    }
}
