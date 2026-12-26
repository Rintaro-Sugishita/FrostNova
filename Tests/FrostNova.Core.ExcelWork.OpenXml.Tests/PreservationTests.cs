using System.Drawing;
using System.Xml.Linq;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Editing one thing must leave everything else in the file alone.</summary>
public sealed class PreservationTests : IDisposable
{
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    /// <summary>Changing a cell value leaves every unrelated part byte-for-byte identical.</summary>
    [Fact]
    public void SetValue_LeavesOtherPartsUntouched()
    {
        _file.EditReport(s => s.SetValue("B4", 99));

        var before = TemplateFile.OriginalEntries();
        var after = _file.Entries();
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach (var name in before.Keys.Where(n => n.StartsWith("xl/charts/") || n.StartsWith("xl/drawings/") || n.StartsWith("xl/media/") || n.StartsWith("xl/theme/") || n == "xl/comments1.xml").Where(n => !n.EndsWith(".rels")))
        {
            Assert.True(before[name].AsSpan().SequenceEqual(after[name]), name);
        }
        Assert.Equal("99", _file.Xml("xl/worksheets/sheet1.xml").Cell("B4").Value);
    }

    /// <summary>Within the edited sheet, only the edited cell and the outdated formula results differ.</summary>
    [Fact]
    public void SetValue_ChangesOnlyThatCellInTheSheet()
    {
        _file.EditReport(s => s.SetValue("B4", 99));

        var before = TemplateFile.OriginalXml("xl/worksheets/sheet1.xml");
        var after = _file.Xml("xl/worksheets/sheet1.xml");
        foreach (var sheet in new[] { before, after })
        {
            sheet.Cell("B4").Remove();
            sheet.All("dimension").Remove();
            foreach (var cell in sheet.All("c").Where(c => c.All("f").Any())) cell.All("v").Remove();
        }
        Assert.Equal(before.Normalize(), after.Normalize());
    }

    public static TheoryData<string> StyleSetters => new("SetFormat", "SetBackground", "SetForeground", "SetFontFamily", "SetFontSize", "SetBold", "DrawBorder", "SetHorizontal");

    /// <summary>A style setter keeps the other style properties, the neighbors, and all existing style records.</summary>
    [Theory]
    [MemberData(nameof(StyleSetters))]
    public void StyleSetter_KeepsUnrelatedStyle(string setter)
    {
        (Action<Range> edit, string[] changed) = setter switch
        {
            "SetFormat" => ((Action<Range>)(r => r.SetFormat("#,##0")), new[] { "format" }),
            "SetBackground" => (r => r.SetBackground(Color.Aqua), ["fill"]),
            "SetForeground" => (r => r.SetForeground(Color.Aqua), ["fontColor"]),
            "SetFontFamily" => (r => r.SetFontFamily("Arial"), ["fontName", "scheme"]),
            "SetFontSize" => (r => r.SetFontSize(20), ["fontSize"]),
            "SetBold" => (r => r.SetBold(false), ["bold"]),
            "DrawBorder" => (r => r.DrawBorder(Color.Red, BorderPosition.Bottom), ["bottom"]),
            _ => (r => r.SetHorizontalContentAlignment(HorizontalAlignment.Center), ["horizontal"]),
        };
        _file.EditReport(s => edit(s.GetRange("A1")));

        var before = StyleOf(TemplateFile.OriginalXml("xl/styles.xml"), TemplateFile.OriginalXml("xl/worksheets/sheet1.xml").Cell("A1"));
        var after = StyleOf(_file.Xml("xl/styles.xml"), _file.Xml("xl/worksheets/sheet1.xml").Cell("A1"));
        Assert.Equal(changed.Order(), before.Keys.Where(k => before[k] != after[k]).Order());

        // Records other cells refer to are appended to, never modified or reordered.
        foreach (var list in new[] { "fonts", "fills", "borders", "cellStyleXfs", "cellXfs" })
        {
            var old = TemplateFile.OriginalXml("xl/styles.xml").All(list).Single().Elements().Select(e => e.Normalize()).ToList();
            Assert.Equal(old, _file.Xml("xl/styles.xml").All(list).Single().Elements().Take(old.Count).Select(e => e.Normalize()));
        }
    }

    private static Dictionary<string, string?> StyleOf(XElement styles, XElement cell)
    {
        var xf = styles.All("cellXfs").Single().Elements().ElementAt((int)cell.Attribute("s")!);
        XElement Record(string list, string id) => styles.All(list).Single().Elements().ElementAt((int)xf.Attribute(id)!);
        var font = Record("fonts", "fontId");
        var border = Record("borders", "borderId");
        var alignment = xf.All("alignment").Single();
        return new Dictionary<string, string?>
        {
            ["bold"] = font.All("b").Any().ToString(),
            ["fontSize"] = font.All("sz").Single().Normalize(),
            ["fontColor"] = font.All("color").Single().Normalize(),
            ["fontName"] = font.All("name").Single().Normalize(),
            ["scheme"] = font.All("scheme").SingleOrDefault()?.Normalize(),
            ["fill"] = Record("fills", "fillId").Normalize(),
            ["left"] = border.All("left").Single().Normalize(),
            ["bottom"] = border.All("bottom").Single().Normalize(),
            ["horizontal"] = (string?)alignment.Attribute("horizontal"),
            ["alignment"] = $"{(string?)alignment.Attribute("vertical")} {(string?)alignment.Attribute("wrapText")} {(string?)alignment.Attribute("textRotation")}",
            ["protection"] = xf.All("protection").Single().Normalize(),
            ["format"] = (string?)xf.Attribute("numFmtId"),
        };
    }

    /// <summary>Styling many cells alike does not grow the style tables.</summary>
    [Fact]
    public void RepeatedStyling_ReusesRecords()
    {
        int before = TemplateFile.OriginalXml("xl/styles.xml").All("cellXfs").Single().Elements().Count();
        _file.EditReport(s =>
        {
            for (int row = 50; row < 250; row++) s.GetRange(row, 1).SetBackground(Color.Aqua);
        });
        Assert.Equal(before + 1, _file.Xml("xl/styles.xml").All("cellXfs").Single().Elements().Count());
    }

    /// <summary>A workbook can be saved repeatedly while it stays open.</summary>
    [Fact]
    public void Save_CanBeRepeated()
    {
        using var excel = new ExcelOperator(_file.Path);
        excel.GetSheet("Report").SetValue("B4", 1);
        excel.Save();
        excel.GetSheet("Report").SetValue("B5", 77);
        excel.Save();
        TemplateFile.AssertValid(_file.Path);
        using var reopened = new ExcelOperator(_file.Path);
        Assert.Equal(77d, reopened.GetSheet("Report").GetValue("B5"));
    }

    /// <summary>A new workbook is valid and usable without a template.</summary>
    [Fact]
    public void NewWorkbook_IsValid()
    {
        using (var excel = new ExcelOperator())
        {
            excel.Open();
            var sheet = excel.GetSheet(1);
            sheet.SetValue("A1", "x");
            sheet.GetRange("A1").DrawBorder(Color.Red);
            sheet.SetColumnWidth(2, 20);
            sheet.GetRange("B1").AddListValidation(["a", "b"]);
            sheet.AddShape(ShapeStyle.RoundRectangle).Text = "box";
            sheet.Select("B2");
            excel.AddSheet("second");
            excel.SaveAs(_file.Path);
        }
        TemplateFile.AssertValid(_file.Path);
        using var reopened = new ExcelOperator(_file.Path);
        Assert.Equal(["Sheet1", "second"], reopened.GetSheetNames());
    }
}
