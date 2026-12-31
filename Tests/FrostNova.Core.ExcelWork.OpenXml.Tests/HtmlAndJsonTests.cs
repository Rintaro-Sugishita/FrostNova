using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

public sealed class HtmlAndJsonTests : IDisposable
{
    private readonly ExcelOperator _x = new();
    private readonly Sheet _sheet;

    public HtmlAndJsonTests()
    {
        _x.Open();
        _sheet = _x.GetSheet(1);
    }

    public void Dispose() => _x.Dispose();

    private string Html(HtmlOptions? options = null) => Html(s => _x.SaveHtml(s, options));

    private static string Html(Func<Stream, HtmlResult> save)
    {
        using var stream = new MemoryStream();
        Assert.Empty(save(stream).Omissions);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Cell(string html, string text) => Regex.Matches(html, "<td[^>]*>(?:(?!</td>).)*</td>").Select(m => m.Value).Single(c => c.Contains(text));

    /// <summary>The style of a cell, from the style sheet of its page.</summary>
    private static string LookOf(string html, string text) => Regex.Match(html, $@"^\.{Regex.Match(Cell(html, text), "<td[^>]* class=\"(x\\d+)\"").Groups[1].Value}\{{(.*)\}}$", RegexOptions.Multiline).Groups[1].Value;

    [Fact]
    public void TextIsNeverMarkup()
    {
        _sheet.Name = "<b>&";
        _sheet.GetRange("A1").Value = "<script>alert(1)</script> \"&\" 日本";
        _sheet.GetRange("A1").SetComment("\" onclick=\"x");
        var html = Html();
        Assert.DoesNotContain("<script", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; &quot;&amp;&quot; 日本", html);
        Assert.Contains("title=\"&quot; onclick=&quot;x\"", html);
        Assert.Contains("<title>&lt;b&gt;&amp;</title>", html);
    }

    [Fact]
    public void KeepsTheLookOfCells()
    {
        var cell = _sheet.GetRange("B2");
        cell.Value = 1234.5;
        cell.SetFormat("#,##0.00");
        cell.SetBold(true);
        cell.SetForeground(Color.Red);
        cell.SetBackground(Color.FromArgb(0xFF, 0xEE, 0xDD));
        cell.DrawBorder(Color.Blue, BorderPosition.Bottom, BorderStyle.Double);
        var html = Html();
        var look = LookOf(html, "1,234.50");
        foreach (var part in new[] { "font-weight:bold", "color:#ff0000", "background-color:#ffeedd", "border-bottom:3px double #0000ff", "text-align:right" }) Assert.Contains(part, look);
        Assert.Contains("style=", Cell(_sheet.ToHtml(), "1,234.50"));
        Assert.DoesNotContain("<style>", _sheet.ToHtml());
    }

    [Fact]
    public void MergedAndHiddenCells()
    {
        _sheet.GetRange("A1").Value = "merged";
        _sheet.GetRange("A1:C3").Merge();
        _sheet.GetRange("D4").Value = "last";
        _sheet.HideColumn(2);
        _sheet.HideRow(1);
        var html = Html();
        Assert.Contains("rowspan=\"2\" colspan=\"2\"", Cell(html, "merged"));
        Assert.Equal(3, Regex.Count(html, "<tr"));
        Assert.Equal(3, Regex.Count(html, "<col "));
        Assert.Equal(6, Regex.Count(html, "<td"));
    }

    [Fact]
    public void LinksLeadWithinThePageOrToSafePlaces()
    {
        var other = _x.AddSheet("Other sheet");
        other.GetRange("B3").Value = "here";
        _sheet.GetRange("A1").SetHyperlink("#'Other sheet'!B3", "inside");
        _sheet.GetRange("A2").SetHyperlink("https://example.com/?a=1&b=2", "outside");
        _sheet.GetRange("A3").SetFormula("=HYPERLINK(\"https://example.com/\"&\"x\",\"made\")");
        var html = Html();
        Assert.Contains("href=\"#s2-B3\"", Cell(html, "inside"));
        Assert.Contains("id=\"s2-B3\"", Cell(html, "here"));
        Assert.Contains("href=\"https://example.com/?a=1&amp;b=2\"", Cell(html, "outside"));
        Assert.Contains("href=\"https://example.com/x\"", Cell(html, "made"));
        _sheet.GetRange("A4").SetFormula("=HYPERLINK(\"java\"&\"script:alert(1)\",\"bad\")");
        using var stream = new MemoryStream();
        Assert.Contains("A4", Assert.Single(_x.SaveHtml(stream).Omissions));
        Assert.DoesNotContain("script:", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void DrawingsBecomeImages()
    {
        _sheet.GetRange("A1").SetJson("""[{"a":"x","b":1},{"a":"y","b":2}]""");
        var chart = _sheet.AddChart(ChartType.Column);
        chart.Name = "Sales chart";
        chart.AddSeries(_sheet.GetRange("B2:B3"), _sheet.GetRange("A2:A3"));
        chart.AnchorTo(_sheet.GetRange("D2:H12"));
        Assert.Contains("<img src=\"data:image/svg+xml;base64,", Html());
        Assert.DoesNotContain("<img", Html(new HtmlOptions { IncludesDrawings = false }));
        var images = new List<HtmlImage>();
        var html = _sheet.ToHtml(new HtmlOptions { DrawingFormat = ImageFileFormat.Png, ImageSource = i => { images.Add(i); return $"cid:{images.Count}"; } });
        Assert.Contains("<img src=\"cid:1\"", html);
        var image = Assert.Single(images);
        Assert.Equal(("Sales chart", "image/png"), (image.Name, image.ContentType));
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], image.Content[..4]);
    }

    [Fact]
    public void HidesTheMarksOfNumberFormats()
    {
        _sheet.GetRange("A1").Value = 98765;
        _sheet.GetRange("A1").SetFormat("_ ¥* #,##0_ ;_ ¥* -#,##0_ ");
        Assert.DoesNotMatch("[\uE000-\uF8FF]", Html());
        Assert.Contains("float:left", Html());
    }

    [Fact]
    public void JsonKeepsTypes()
    {
        const string json = """[{"名前":"りんご <A>","数":3,"単価":0.1,"日":"2026-12-26","時":"2026-12-26T09:30:15","刻":"08:05:00","済":true,"空":null},{"名前":"2","数":-1.5E+20,"済":false}]""";
        var range = _sheet.GetRange("B2").SetJson(json);
        Assert.Equal("B2:I4", range.Address);
        Assert.Equal(new DateTime(2026, 12, 26), _sheet.GetValue("E3"));
        Assert.Equal("2", _sheet.GetValue("B4"));
        using var document = JsonDocument.Parse(range.ToJson());
        var first = document.RootElement[0];
        Assert.Equal("りんご <A>", first.GetProperty("名前").GetString());
        Assert.Equal((3, 0.1, true), (first.GetProperty("数").GetInt32(), first.GetProperty("単価").GetDouble(), first.GetProperty("済").GetBoolean()));
        Assert.Equal("2026-12-26 2026-12-26T09:30:15 08:05:00", $"{first.GetProperty("日")} {first.GetProperty("時")} {first.GetProperty("刻")}");
        Assert.Equal(JsonValueKind.Null, first.GetProperty("空").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.RootElement[1].GetProperty("日").ValueKind);
        Assert.Contains("名前", range.ToJson());
        Assert.DoesNotContain("<A>", range.ToJson());
    }

    [Fact]
    public void JsonDoesNotLoseDigitsOrMakeThingsUp()
    {
        _sheet.GetRange("A1").SetJson("""[{"a":12345678901234567890,"b":"007","c":"2026-13-40","d":"2026-12-26T09:00:00+09:00"}]""");
        Assert.Equal(("12345678901234567890", "007", "2026-13-40", new DateTime(2026, 12, 26, 9, 0, 0)), (_sheet.GetValue("A2"), _sheet.GetValue("B2"), _sheet.GetValue("C2"), _sheet.GetValue("D2")));
        Assert.Throws<NotSupportedException>(() => _sheet.GetRange("A1").SetJson("""[{"a":[1]}]"""));
        Assert.Throws<ArgumentException>(() => _sheet.GetRange("A1").SetJson("{}"));
        _sheet.GetRange("A5").Value = "x";
        _sheet.GetRange("B5").Value = "x";
        Assert.Throws<InvalidOperationException>(() => _sheet.GetRange("A5:B6").ToJson());
    }

    [Fact]
    public void TablesExchangeJson()
    {
        _sheet.GetRange("A1").SetJson("""[{"Item":"a","Price":10,"Tax":null}]""");
        var table = _sheet.GetRange("A1:C2").CreateTable("Items");
        table.AppendJson("""[{"price":20,"item":"b"}]""");
        Assert.Equal("""[{"Item":"a","Price":10,"Tax":null},{"Item":"b","Price":20,"Tax":null}]""", table.ToJson());
        Assert.Throws<ArgumentException>(() => table.AppendJson("""[{"Weight":1}]"""));
        table.SetTotal("Price", TotalFunction.Sum);
        Assert.Equal(2, JsonDocument.Parse(table.ToJson()).RootElement.GetArrayLength());
        Assert.Equal(3, table.ToJson(isIndented: true).Split("Item").Length);
    }
}
