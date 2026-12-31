using System.Drawing;
using FrostNova.Core.ExcelWork.Internal;
using FrostNova.Core.ExcelWork.Internal.Printing;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Pages that look like Excel's window instead of Excel's print.</summary>
public sealed class ScreenLayoutTests
{
    private const string Long = "本契約の履行に関して生じた損害については、甲乙協議のうえ誠意をもって解決に当たるものとし、ABC-123 の単価は1,234円とする。";

    private static List<PrintPage> Pages(Action<Sheet> build, PrintLayout layout, int? dpi = null)
    {
        using var x = new ExcelOperator();
        x.Open();
        var s = x.GetSheet(1);
        build(s);
        return PrintJob.Layout(s.Context.Book, [s.Context], new PrintOptions { Layout = layout, ScreenDpi = dpi }).pages;
    }

    private static List<TextItem> Texts(PrintPage page) => page.Items.OfType<TextItem>().ToList();
    private static List<string> Lines(PrintPage page) => Texts(page).Select(t => string.Concat(t.Characters.Select(char.ConvertFromUtf32))).ToList();

    private static void Wrapped(Sheet s)
    {
        for (int c = 1; c <= 4; c++)
        {
            s.SetColumnWidth(c, 9.3 + 3.1 * c);
            s.GetRange(1, c).Value = Long;
            s.GetRange(1, c).SetFontSize(8 + c);
            s.GetRange(1, c).SetWrapText(true);
        }
        s.SetRowHeight(1, 300);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(73)]
    [InlineData(150)]
    public void Scale_ChangesNoLineBreak(int percent)
    {
        var full = Pages(Wrapped, PrintLayout.Screen)[0];
        var scaled = Pages(s => { Wrapped(s); s.PageSetup.Scale = percent; }, PrintLayout.Screen);
        Assert.Equal(Lines(full), scaled.SelectMany(Lines));
        Assert.Equal(Texts(full)[0].Size * percent / 100, Texts(scaled[0])[0].Size, 0.35);
    }

    [Fact]
    public void Cells_AreSetInWholePixels()
    {
        foreach (int dpi in new[] { 96, 192 })
        {
            double pixel = 72.0 / dpi;
            var texts = Texts(Pages(Wrapped, PrintLayout.Screen, dpi)[0]);
            Assert.All(texts, t => Assert.Equal(Math.Round(t.Size / pixel), t.Size / pixel, 6));
            Assert.All(texts.SelectMany(t => t.Advances), a => Assert.Equal(Math.Round(a / pixel), a / pixel, 6));
        }
    }

    [Fact]
    public void Pages_BreakWhereExcelPrintsThem_AndEverythingFits()
    {
        void Build(Sheet s)
        {
            for (int r = 1; r <= 120; r++) for (int c = 1; c <= 9; c++) s.GetRange(r, c).Value = $"r{r}c{c}";
            s.PageSetup.TitleRows = "1:1";
            s.PageSetup.PrintsHeadings = true;
            s.PageSetup.PrintsGridLines = true;
        }
        foreach (int dpi in new[] { 96, 120, 192 })
        {
            var print = Pages(Build, PrintLayout.Excel, dpi);
            var screen = Pages(Build, PrintLayout.Screen, dpi);
            Assert.Equal(print.Select(Lines).Select(l => string.Join(' ', l.Order())), screen.Select(Lines).Select(l => string.Join(' ', l.Order())));
            using var x = new ExcelOperator();
            x.Open();
            var setup = x.GetSheet(1).PageSetup;
            double right = screen[0].Width - setup.RightMargin * 72 / 2.54, bottom = screen[0].Height - setup.BottomMargin * 72 / 2.54;
            Assert.All(screen, p => Assert.True(p.Bounds() is var b && b.right <= right + 1.5 && b.bottom <= bottom + 1.5));
        }
    }

    // Rows get whole dots when they are scaled, which must not push the last ones onto another page.
    [Theory]
    [InlineData(PrintLayout.Excel)]
    [InlineData(PrintLayout.Screen)]
    public void FitToOnePage_StaysOnePage(PrintLayout layout)
    {
        foreach (double height in new[] { 0, 13.5, 18.75 })
        {
            foreach (int rows in new[] { 55, 85, 90, 120, 220 })
            {
                var pages = Pages(s =>
                {
                    for (int r = 1; r <= rows; r++)
                    {
                        s.GetRange(r, 1).Value = r;
                        if (height > 0) s.SetRowHeight(r, height);
                    }
                    s.PageSetup.FitToPages(1, 1);
                }, layout, 192);
                Assert.Equal(rows, Texts(Assert.Single(pages)).Count);
            }
        }
    }

    [Fact]
    public void Drawings_KeepTheirPlaceOnTheCells()
    {
        var page = Pages(s =>
        {
            s.GetRange("C4").SetBackground(Color.Red);
            s.PageSetup.Scale = 50;
            var shape = s.AddShape(ShapeStyle.Rectangle);
            shape.SetBackground(Color.Blue);
            shape.AnchorTo(s.GetRange("C4"));
        }, PrintLayout.Screen)[0];
        (double x1, double y1, double x2, double y2) Box(Color color)
        {
            var steps = page.Items.OfType<PathItem>().First(p => p.Fill?.ToArgb() == color.ToArgb()).Outline.Steps.Where(s => s.Kind != 'Z').ToList();
            return (steps.Min(s => s.X), steps.Min(s => s.Y), steps.Max(s => s.X), steps.Max(s => s.Y));
        }
        var (cell, shape) = (Box(Color.Red), Box(Color.Blue));
        Assert.True(Math.Abs(cell.x1 - shape.x1) < 0.6 && Math.Abs(cell.y1 - shape.y1) < 0.6 && Math.Abs(cell.x2 - shape.x2) < 0.6 && Math.Abs(cell.y2 - shape.y2) < 0.6);
    }

    [Fact]
    public void Pdf_IsWritten_FromTheOption()
    {
        using var x = new ExcelOperator();
        x.Open();
        Wrapped(x.GetSheet(1));
        using MemoryStream screen = new(), print = new();
        Assert.Equal(1, x.SavePdf(screen, new PrintOptions { Layout = PrintLayout.Screen }).PageCount);
        Assert.Equal(1, x.SavePdf(print).PageCount);
        Assert.Equal("%PDF"u8.ToArray(), screen.ToArray()[..4]);
        Assert.NotEqual(print.ToArray(), screen.ToArray());
    }

    [Theory]
    [InlineData(PrintLayout.Excel)]
    [InlineData(PrintLayout.Screen)]
    public void Lines_MayEndAfterAHyphen_AlsoBeforeADigit(PrintLayout layout)
    {
        var lines = Lines(Pages(s =>
        {
            s.SetColumnWidth(1, 9);
            s.GetRange(1, 1).Value = "03-12345678-9";
            s.GetRange(1, 1).SetWrapText(true);
            s.SetRowHeight(1, 60);
        }, layout)[0]);
        Assert.Equal("03-", lines[0]);
    }

    // What Excel 2021 shows in a wide cell without a format.
    [Theory]
    [InlineData(0.00001, "0.00001")]
    [InlineData(0.000012345, "0.000012345")]
    [InlineData(0.0000123456, "1.23456E-05")]
    [InlineData(-0.0000123456, "-1.23456E-05")]
    [InlineData(0.000123456789, "0.000123457")]
    [InlineData(0.000099999999999, "1E-04")]
    [InlineData(0.00000001, "0.00000001")]
    [InlineData(12345678901, "12345678901")]
    [InlineData(99999999999.5, "1E+11")]
    [InlineData(123456789012, "1.23457E+11")]
    public void PlainNumbers_AreShownAsInExcel(double value, string expected) => Assert.Equal(expected, DisplayText.General(value));

    // Excel 2021 on a screen of 192 dots per inch, for columns of 100, 124, 148 and 172 pixels.
    [Theory]
    [InlineData(1234.56789, "1234.6", "1234.57", "1234.5679", "1234.56789")]
    [InlineData(1234567.891, "1E+06", "1234568", "1234567.9", "1234567.89")]
    [InlineData(-0.333333333333, "-0.333", "-0.33333", "-0.333333", "-0.33333333")]
    public void PlainNumbers_LoseDecimals_AsOnTheScreen(double value, params string[] expected)
    {
        var fonts = new FontCatalog([]);
        Assert.SkipUnless(fonts.Find("Calibri", false, false).Face.Family == "Calibri", "The numbers were measured with Calibri.");
        var lines = Lines(Pages(s =>
        {
            for (int c = 0; c < 4; c++)
            {
                s.SetColumnWidth(c + 1, (100 + 24 * c) / 15.0);
                s.GetRange(1, c + 1).Value = value;
            }
        }, PrintLayout.Screen, 192)[0]);
        Assert.Equal(expected, lines);
    }
}
