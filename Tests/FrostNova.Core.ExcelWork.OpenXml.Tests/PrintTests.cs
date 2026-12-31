using System.Drawing;
using System.Text;
using FrostNova.Core.ExcelWork.Internal.Printing;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>
/// Pages as they are handed to a PDF file or a printer. Positions are not compared to a tenth of a point here, because the
/// fonts differ from machine to machine; that is done against Excel and LibreOffice.
/// </summary>
public sealed class PrintTests
{
    private static (List<PrintPage> pages, List<string> omissions) Layout(Action<ExcelOperator, Sheet> build, PrintOptions? options = null)
    {
        using var x = new ExcelOperator();
        x.Open();
        build(x, x.GetSheet(1));
        var (pages, omissions) = PrintJob.Layout(x.GetSheet(1).Context.Book, [x.GetSheet(1).Context], options ?? new PrintOptions());
        return (pages.ToList(), omissions.ToList());
    }

    private static string TextOf(PrintPage page) => string.Concat(page.Items.OfType<TextItem>().SelectMany(t => t.Characters.Select(c => new Rune(c).ToString()).Append("\n")));

    [Fact]
    public void Pages_FollowBreaksTitlesAndHeader()
    {
        var (pages, omissions) = Layout((_, s) =>
        {
            for (int r = 1; r <= 40; r++) s.GetRange(r, 1).Value = "row" + r;
            s.PageSetup.AddRowBreak(11);
            s.PageSetup.TitleRows = "1:2";
            s.PageSetup.Header.Center = "p &P/&N";
            s.PageSetup.Orientation = PageOrientation.Landscape;
        });
        Assert.Empty(omissions);
        Assert.Equal(2, pages.Count);
        Assert.True(pages[0].Width > pages[0].Height);
        Assert.Contains("row10\n", TextOf(pages[0]));
        Assert.DoesNotContain("row11\n", TextOf(pages[0]));
        Assert.Contains("row1\n", TextOf(pages[1]));
        Assert.Contains("row11\n", TextOf(pages[1]));
        Assert.Contains("p 2/2", TextOf(pages[1]));
    }

    [Theory]
    [InlineData(PrintLayout.Excel)]
    [InlineData(PrintLayout.LibreOffice)]
    public void Pdf_IsWritten(PrintLayout layout)
    {
        using var x = new ExcelOperator();
        x.Open();
        var s = x.GetSheet(1);
        s.GetRange("A1").Value = "Total";
        s.GetRange("B1").Formula = "=1+2";
        s.GetRange("A1:B1").DrawOutline(Color.Black, BorderStyle.Medium);
        using var stream = new MemoryStream();
        var result = s.SavePdf(stream, new PrintOptions { Layout = layout });
        Assert.Equal(1, result.PageCount);
        var text = Encoding.Latin1.GetString(stream.ToArray());
        Assert.StartsWith("%PDF-", text);
        Assert.EndsWith("%%EOF", text.TrimEnd());
        // The table of offsets leads to the objects.
        int table = int.Parse(text[(text.LastIndexOf("startxref", StringComparison.Ordinal) + 9)..].Trim().Split('\n')[0]);
        Assert.StartsWith("xref", text[table..]);
        var entries = text[table..].Split('\n').Skip(2).TakeWhile(l => !l.StartsWith("trailer")).Where(l => l.Contains(" n")).ToList();
        for (int i = 0; i < entries.Count; i++) Assert.StartsWith($"{i + 1} 0 obj", text[int.Parse(entries[i][..10])..]);
    }

    [Fact]
    public void TableStyle_IsPrinted_BelowTheFormatOfTheCells()
    {
        var (pages, _) = Layout((_, s) =>
        {
            for (int r = 1; r <= 4; r++) for (int c = 1; c <= 2; c++) s.GetRange(r, c).Value = r * c;
            s.GetRange("A1:B4").CreateTable(null, "TableStyleMedium2");
            s.GetRange("B2").SetBackground(Color.Yellow);
        });
        var fills = pages.Single().Items.OfType<PathItem>().Where(p => p.Fill != null).Select(p => p.Fill!.Value.ToArgb()).ToList();
        Assert.Contains(Color.Yellow.ToArgb(), fills);
        Assert.True(fills.Distinct().Count() >= 3); // the header, a stripe and the cell of its own
        var header = pages[0].Items.OfType<TextItem>().First();
        Assert.Equal(Color.White.ToArgb(), header.Color.ToArgb());
    }

    [Fact]
    public void UnknownTableStyle_IsReported()
    {
        var (_, omissions) = Layout((_, s) =>
        {
            s.GetRange("A1:A2").Value = 1;
            s.GetRange("A1:A2").CreateTable(null, "Mine");
        });
        Assert.Contains(omissions, o => o.Contains("Mine"));
    }

    [Fact]
    public void EmptySheet_AndMissingPages()
    {
        using var x = new ExcelOperator();
        x.Open();
        Assert.ThrowsAny<Exception>(() => x.GetSheet(1).SavePdf(new MemoryStream()));
        Assert.Throws<ArgumentOutOfRangeException>(() => x.GetSheet(1).Print(new PrinterOptions { Copies = 0 }));
    }

    [Fact]
    public void Print_ToFile()
    {
        const string printer = "Microsoft Print to PDF";
        if (!OperatingSystem.IsWindows() || !ExcelOperator.GetPrinters().Contains(printer)) Assert.Skip("There is no printer that writes files.");
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
        try
        {
            using var x = new ExcelOperator();
            x.Open();
            var s = x.GetSheet(1);
            s.GetRange("A1").Value = "印刷 print";
            s.PageSetup.AddRowBreak(2);
            s.GetRange("A2").Value = 2;
            var result = x.Print(new PrinterOptions { PrinterName = printer, OutputFile = path });
            Assert.Equal(2, result.PageCount);
            // The spooler finishes the file on its own.
            for (int i = 0; i < 100 && !(File.Exists(path) && new FileInfo(path).Length > 0); i++) Thread.Sleep(100);
            Assert.True(new FileInfo(path).Length > 0);
        }
        finally
        {
            for (int i = 0; i < 50 && File.Exists(path); i++)
            {
                try { File.Delete(path); }
                catch (IOException) { Thread.Sleep(100); }
            }
        }
    }
}
