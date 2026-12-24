using System.Drawing;
using System.IO.Compression;
using FrostNova.Core.ExcelWork;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace FrostNova.Core.ExcelWork.Npoi.Tests;

/// <summary>
/// Styling a cell that came from a template must change only what the caller asked for.
/// </summary>
public sealed class StylePreservationTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

    public StylePreservationTests() => WriteTemplate(_path);

    public void Dispose() => File.Delete(_path);

    /// <summary>
    /// Writes a workbook whose A1 and B1 share one richly formatted style: theme font and colors, wrapping,
    /// indent, unlocked, a colored diagonal/left border, and a named style ("Good") as its parent.
    /// </summary>
    private static void WriteTemplate(string path)
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string ct = "application/vnd.openxmlformats-officedocument.spreadsheetml";
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string xml)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(xml);
        }

        Add("[Content_Types].xml", $"""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Override PartName="/xl/workbook.xml" ContentType="{ct}.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="{ct}.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="{ct}.styles+xml"/></Types>""");
        Add("_rels/.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
        Add("xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{rel}/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="{rel}/styles" Target="styles.xml"/></Relationships>""");
        Add("xl/workbook.xml", $"""<workbook xmlns="{main}" xmlns:r="{rel}"><sheets><sheet name="Report" sheetId="1" r:id="rId1"/></sheets></workbook>""");
        Add("xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{main}"><sheetData><row r="1"><c r="A1" s="1"><v>1234</v></c><c r="B1" s="1"><v>5678</v></c></row></sheetData></worksheet>""");
        Add("xl/styles.xml", $"""
            <styleSheet xmlns="{main}">
              <fonts count="2">
                <font><sz val="11"/><color theme="1"/><name val="Yu Gothic"/><family val="2"/><scheme val="minor"/></font>
                <font><b/><sz val="14"/><color theme="4"/><name val="Yu Gothic"/><family val="2"/><scheme val="minor"/></font>
              </fonts>
              <fills count="3">
                <fill><patternFill patternType="none"/></fill>
                <fill><patternFill patternType="gray125"/></fill>
                <fill><patternFill patternType="solid"><fgColor theme="5" tint="0.5"/><bgColor indexed="64"/></patternFill></fill>
              </fills>
              <borders count="2">
                <border><left/><right/><top/><bottom/><diagonal/></border>
                <border diagonalUp="1"><left style="thin"><color rgb="FF0000FF"/></left><right/><top/><bottom/><diagonal style="thin"><color rgb="FF00FF00"/></diagonal></border>
              </borders>
              <cellStyleXfs count="2">
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0"/>
                <xf numFmtId="0" fontId="1" fillId="2" borderId="0"/>
              </cellStyleXfs>
              <cellXfs count="2">
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                <xf numFmtId="0" fontId="1" fillId="2" borderId="1" xfId="1" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1" applyProtection="1"><alignment horizontal="left" vertical="top" wrapText="1" indent="2" textRotation="45"/><protection locked="0"/></xf>
              </cellXfs>
              <cellStyles count="2"><cellStyle name="Normal" xfId="0" builtinId="0"/><cellStyle name="Good" xfId="1" builtinId="26"/></cellStyles>
            </styleSheet>
            """);
    }

    /// <summary>Runs <paramref name="edit"/> on A1 through the wrapper, saves, and reopens with plain NPOI.</summary>
    private XSSFWorkbook Edit(Action<Range> edit)
    {
        using (var excel = new ExcelOperator(_path))
        {
            edit(excel.GetSheet(1).GetRange("A1"));
            excel.Save();
        }
        using var stream = File.OpenRead(_path);
        return new XSSFWorkbook(stream);
    }

    private static XSSFCellStyle StyleOf(XSSFWorkbook book, int column)
        => (XSSFCellStyle)book.GetSheetAt(0).GetRow(0).GetCell(column).CellStyle;

    private static string Rgb(XSSFColor color) => Convert.ToHexString(color.RGB);

    /// <summary>Asserts every template property except the ones named in <paramref name="changed"/>.</summary>
    private static void AssertTemplateStyle(XSSFCellStyle style, params string[] changed)
    {
        void Check(string name, object? expected, object? actual)
        {
            if (!changed.Contains(name)) Assert.True(Equals(expected, actual), $"{name}: expected {expected}, got {actual}");
        }

        var font = style.GetFont().GetCTFont();
        Check("bold", true, style.GetFont().IsBold);
        Check("fontColor", 4u, font.GetColorArray(0)?.theme);
        Check("fontName", "Yu Gothic", style.GetFont().FontName);
        Check("scheme", NPOI.SS.UserModel.FontScheme.MINOR, style.GetFont().GetScheme());
        Check("fontSize", 14d, style.GetFont().FontHeightInPoints);
        Check("fill", FillPattern.SolidForeground, style.FillPattern);
        Check("fillColor", 5, (int?)style.FillForegroundXSSFColor?.Theme);
        Check("fillTint", 0.5, style.FillForegroundXSSFColor?.Tint);
        Check("leftBorder", NPOI.SS.UserModel.BorderStyle.Thin, style.BorderLeft);
        Check("leftBorderColor", "0000FF", style.LeftBorderXSSFColor is { } c ? Rgb(c) : null);
        Check("hAlign", NPOI.SS.UserModel.HorizontalAlignment.Left, style.Alignment);
        Check("vAlign", NPOI.SS.UserModel.VerticalAlignment.Top, style.VerticalAlignment);
        Check("wrap", true, style.WrapText);
        Check("indent", 2, (int)style.Indention);
        Check("rotation", 45, (int)style.Rotation);
        Check("locked", false, style.IsLocked);
        Check("format", "General", style.GetDataFormatString());
        Check("namedStyle", 1u, style.GetCoreXf().xfId);
    }

    public static TheoryData<string> Setters => new(
        "SetFormat", "SetBackground", "SetForeground", "SetFontFamily", "SetFontSize",
        "SetFontStyle", "DrawBorder", "ClearBorder", "SetHorizontal", "SetVertical");

    /// <summary>Each setter keeps all the properties it is not about, and leaves the neighbor cell alone.</summary>
    [Theory]
    [MemberData(nameof(Setters))]
    public void Setter_KeepsUnrelatedTemplateStyle(string setter)
    {
        (Action<Range> edit, string[] changed) = setter switch
        {
            "SetFormat" => ((Action<Range>)(r => r.SetFormat("#,##0")), new[] { "format" }),
            "SetBackground" => (r => r.SetBackground(Color.Red), ["fillColor", "fillTint"]),
            "SetForeground" => (r => r.SetForeground(Color.Red), ["fontColor"]),
            "SetFontFamily" => (r => r.SetFontFamily("Arial"), ["fontName", "scheme"]),
            "SetFontSize" => (r => r.SetFontSize(20), ["fontSize"]),
            "SetFontStyle" => (r => r.SetFontStyle(FontStyle.Italic), ["bold"]),
            "DrawBorder" => (r => r.DrawBorder(Color.Red, BorderPosition.Bottom), []),
            "ClearBorder" => (r => r.ClearBorder(BorderPosition.Left), ["leftBorder", "leftBorderColor"]),
            "SetHorizontal" => (r => r.SetHorizontalContentAlignment(HorizontalAlignment.Center), ["hAlign"]),
            "SetVertical" => (r => r.SetVerticalContentAlignment(VerticalAlignment.Bottom), ["vAlign"]),
            _ => throw new ArgumentOutOfRangeException(nameof(setter)),
        };

        var book = Edit(edit);

        AssertTemplateStyle(StyleOf(book, 0), changed);
        AssertTemplateStyle(StyleOf(book, 1));
    }

    /// <summary>The requested values themselves are written, including when several calls accumulate.</summary>
    [Fact]
    public void Setters_ApplyAndAccumulate()
    {
        var style = StyleOf(Edit(r =>
        {
            r.SetFormat("#,##0");
            r.SetBackground(Color.Yellow);
            r.SetForeground(Color.Red);
            r.SetFontFamily("Arial");
            r.DrawBorder(Color.Lime, BorderPosition.Bottom, BorderStyle.Double);
        }), 0);

        Assert.Equal("#,##0", style.GetDataFormatString());
        Assert.Equal("FFFF00", Rgb(style.FillForegroundXSSFColor));
        Assert.Equal("FF0000", Rgb(style.GetFont().GetXSSFColor()));
        Assert.Equal("Arial", style.GetFont().FontName);
        Assert.Equal(NPOI.SS.UserModel.FontScheme.NONE, style.GetFont().GetScheme());
        Assert.Equal(NPOI.SS.UserModel.BorderStyle.Double, style.BorderBottom);
        Assert.Equal("00FF00", Rgb(style.BottomBorderXSSFColor));
        AssertTemplateStyle(style, "format", "fillColor", "fillTint", "fontColor", "fontName", "scheme");
    }

    /// <summary>Editing a cell must not rewrite the named styles ("Normal", "Good") of the template.</summary>
    [Fact]
    public void Setter_DoesNotTouchNamedStyles()
    {
        static string NamedStyles(string path)
        {
            using var zip = ZipFile.OpenRead(path);
            using var stream = zip.GetEntry("xl/styles.xml")!.Open();
            var root = System.Xml.Linq.XDocument.Load(stream).Root!;
            return string.Join("\n", root.Elements().Single(e => e.Name.LocalName == "cellStyleXfs").Elements()
                .Select(e => $"{(int)e.Attribute("fontId")!},{(int)e.Attribute("fillId")!},{(int)e.Attribute("borderId")!}"));
        }

        var before = NamedStyles(_path);
        Edit(r => r.SetBackground(Color.Red));
        Assert.Equal(before, NamedStyles(_path));
    }

    /// <summary>The diagonal border, which the wrapper has no setter for, survives a border change.</summary>
    [Fact]
    public void DrawBorder_KeepsDiagonalBorder()
    {
        Edit(r => r.DrawBorder(Color.Red, BorderPosition.Bottom));
        using var zip = ZipFile.OpenRead(_path);
        using var reader = new StreamReader(zip.GetEntry("xl/styles.xml")!.Open());
        var root = System.Xml.Linq.XDocument.Load(reader).Root!;
        var ns = root.Name.Namespace;
        var border = root.Element(ns + "borders")!.Elements().Last();
        Assert.Equal("thin", (string?)border.Element(ns + "diagonal")!.Attribute("style"));
        Assert.Contains((string?)border.Attribute("diagonalUp"), new[] { "1", "true" });
    }

    /// <summary>Styling many cells the same way reuses one style instead of creating one per cell.</summary>
    [Fact]
    public void RepeatedStyling_ReusesStyles()
    {
        using var excel = new ExcelOperator(_path);
        var sheet = excel.GetSheet(1);
        for (int row = 2; row <= 200; row++)
        {
            var range = sheet.GetRange(row, 1);
            range.SetBackground(Color.Red);
            range.SetFormat("0.00");
        }
        excel.Save();

        using var stream = File.OpenRead(_path);
        Assert.Equal(4, new XSSFWorkbook(stream).NumCellStyles);
    }

    /// <summary>SetFont applies the bold flag in both directions.</summary>
    [Theory]
    [InlineData(FontStyle.Bold, true)]
    [InlineData(FontStyle.Regular, false)]
    public void SetFont_AppliesBold(FontStyle fontStyle, bool expected)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "System.Drawing.Font requires Windows.");
        using var font = new Font("Arial", 12, fontStyle);
        Assert.Equal(expected, StyleOf(Edit(r => r.SetFont(font)), 0).GetFont().IsBold);
    }
}
