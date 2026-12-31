using System.Drawing;
using System.Text;
using System.Xml.Linq;
using FrostNova.Core.ExcelWork.Internal.Printing;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Images of cells, charts and pages. The PNG files are read back, so that the tests see what a viewer sees.</summary>
public sealed class ImageTests
{
    private sealed record Picture(int Width, int Height, byte[] Rgb, byte[]? Alpha)
    {
        public int At(int x, int y) => Rgb[(y * Width + x) * 3] << 16 | Rgb[(y * Width + x) * 3 + 1] << 8 | Rgb[(y * Width + x) * 3 + 2];
        public int Opacity(int x, int y) => Alpha?[y * Width + x] ?? 255;
        public int Count(Func<int, bool> isMeant) => Enumerable.Range(0, Width * Height).Count(i => isMeant(At(i % Width, i / Width)));
    }

    private static Picture Read(byte[] file)
    {
        var image = Bitmap.Read(file);
        return new Picture(image.Width, image.Height, image.Rgb(), image.Alpha);
    }

    private static Picture Draw(Action<Sheet> build, Func<Sheet, Stream, ImageResult> save)
    {
        using var x = new ExcelOperator();
        x.Open();
        var s = x.GetSheet(1);
        build(s);
        using var stream = new MemoryStream();
        var result = save(s, stream);
        Assert.Empty(result.Omissions);
        var picture = Read(stream.ToArray());
        Assert.Equal((result.Width, result.Height), (picture.Width, picture.Height));
        return picture;
    }

    private static byte[] Png(int width, int height, Func<int, int, Color> color)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            var c = color(i % width, i / width);
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (c.R, c.G, c.B, c.A);
        }
        using var stream = new MemoryStream();
        ImageWriter.WritePng(stream, pixels, width, height, 96);
        return stream.ToArray();
    }

    private const int White = 0xFFFFFF, Black = 0, Red = 0xFF0000;

    [Fact]
    public void FillAndBorder_AreExactPixels()
    {
        var p = Draw(s =>
        {
            s.GetRange("B2").SetBackground(Color.Red);
            s.GetRange("B2").DrawOutline(Color.Black, BorderStyle.Thin);
        }, (s, stream) => s.GetRange("A1:C3").SaveImage(stream));
        // No mixed colors: the box and its lines lie on whole pixels.
        Assert.Equal(p.Width * p.Height, p.Count(c => c is White or Black or Red));
        var red = Enumerable.Range(0, p.Width * p.Height).Where(i => p.Rgb[i * 3 + 1] == 0 && p.Rgb[i * 3] == 255).ToList();
        int left = red.Min(i => i % p.Width), right = red.Max(i => i % p.Width), top = red.Min(i => i / p.Width), bottom = red.Max(i => i / p.Width);
        Assert.Equal(red.Count, (right - left + 1) * (bottom - top + 1));
        Assert.Equal((Black, Black, Black, Black), (p.At(left - 1, top), p.At(right + 1, top), p.At(left, top - 1), p.At(left, bottom + 1)));
        Assert.Equal((White, White, White, White), (p.At(left - 2, top), p.At(right + 2, top), p.At(left, top - 2), p.At(left, bottom + 2)));
    }

    [Fact]
    public void Scale_MultipliesTheSize_AndTextIsDrawn()
    {
        void Build(Sheet s) => s.GetRange("A1").Value = "Total 合計";
        var one = Draw(Build, (s, stream) => s.GetRange("A1:C2").SaveImage(stream));
        var two = Draw(Build, (s, stream) => s.GetRange("A1:C2").SaveImage(stream, new ImageOptions { Scale = 2 }));
        Assert.Equal((one.Width * 2, one.Height * 2), (two.Width, two.Height));
        double dark = one.Count(c => (c & 0xFF) < 128) / (double)(one.Width * one.Height), darkToo = two.Count(c => (c & 0xFF) < 128) / (double)(two.Width * two.Height);
        Assert.InRange(dark, 0.005, 0.2);
        Assert.InRange(darkToo / dark, 0.6, 1.6);
    }

    [Fact]
    public void Range_EndsWhereItIsAsked_AndHiddenRowsAreLeftOut()
    {
        void Build(Sheet s)
        {
            s.GetRange("A1:E5").SetBackground(Color.Lime);
            s.GetRange("B2:B3").SetBackground(Color.Red);
        }
        var all = Draw(Build, (s, stream) => s.GetRange("B2:B3").SaveImage(stream));
        Assert.Equal(0, all.Count(c => c == 0x00FF00));
        var less = Draw(s => { Build(s); s.HideRow(3); }, (s, stream) => s.GetRange("B2:B3").SaveImage(stream));
        Assert.Equal((all.Height - 2) / 2, less.Height - 2);
    }

    [Fact]
    public void Sheet_IsShownUpToItsLastCell_OrItsPrintArea()
    {
        void Build(Sheet s) { s.GetRange("A1").Value = 1; s.GetRange("F20").Value = 2; }
        var whole = Draw(Build, (s, stream) => s.SaveImage(stream));
        var same = Draw(Build, (s, stream) => s.GetRange("A1:F20").SaveImage(stream));
        Assert.Equal((same.Width, same.Height), (whole.Width, whole.Height));
        var part = Draw(s => { Build(s); s.PageSetup.PrintArea = "A1:B2"; }, (s, stream) => s.SaveImage(stream));
        Assert.True(part.Width < whole.Width / 2 && part.Height < whole.Height / 5);
        var columns = Draw(Build, (s, stream) => s.GetRange("A:B").SaveImage(stream));
        Assert.Equal((part.Width, whole.Height), (columns.Width, columns.Height));
    }

    [Fact]
    public void Background_CanBeTransparent()
    {
        var p = Draw(s => s.GetRange("A1").SetBackground(Color.Blue), (s, stream) => s.GetRange("A1:B1").SaveImage(stream, new ImageOptions { Background = Color.Transparent }));
        Assert.Equal((255, 0x0000FF), (p.Opacity(5, 5), p.At(5, 5)));
        Assert.Equal(0, p.Opacity(p.Width - 5, 5));
    }

    [Fact]
    public void GridLinesAndHeadings_AreAddedOnRequest()
    {
        void Build(Sheet s) => s.GetRange("A1").Value = "x";
        var plain = Draw(Build, (s, stream) => s.GetRange("A1:C5").SaveImage(stream));
        var lines = Draw(Build, (s, stream) => s.GetRange("A1:C5").SaveImage(stream, new ImageOptions { ShowsGridLines = true }));
        var heads = Draw(Build, (s, stream) => s.GetRange("A1:C5").SaveImage(stream, new ImageOptions { ShowsHeadings = true }));
        Assert.True(plain.Count(c => c == 0xD4D4D4) < 5); // the edges of letters may have that gray, too
        Assert.True(lines.Count(c => c == 0xD4D4D4) > lines.Width * 5);
        Assert.Equal((plain.Width, plain.Height), (lines.Width, lines.Height));
        Assert.True(heads.Width > plain.Width && heads.Height > plain.Height);
    }

    [Fact]
    public void Picture_KeepsItsColors_AndItsTransparency()
    {
        var file = Png(40, 20, (x, _) => x < 20 ? Color.Red : Color.Transparent);
        var p = Draw(s =>
        {
            s.GetRange("A1:F10").SetBackground(Color.Lime);
            s.AddImage(new MemoryStream(file));
        }, (s, stream) => s.GetRange("A1:F10").SaveImage(stream));
        Assert.Equal(400, p.Count(c => c == Red));
        Assert.Equal(0x00FF00, p.At(35, 10));

        var alone = Draw(s => s.AddImage(new MemoryStream(file)), (s, stream) => s.GetImages().Single().SaveImage(stream, new ImageOptions { Background = Color.Transparent }));
        Assert.Equal((40, 20), (alone.Width, alone.Height));
        Assert.Equal((255, 0), (alone.Opacity(5, 5), alone.Opacity(30, 5)));
    }

    [Fact]
    public void Jpeg_IsWritten_AndReadBack()
    {
        // Smooth colors, which JPEG keeps well.
        static Color At(int x, int y) => Color.FromArgb(x * 2, y * 3, 200 - x);
        var pixels = new byte[101 * 67 * 4];
        for (int i = 0; i < 101 * 67; i++) { var c = At(i % 101, i / 101); (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (c.R, c.G, c.B, 255); }
        using var stream = new MemoryStream();
        ImageWriter.WriteJpeg(stream, pixels, 101, 67, 96, 95);
        var image = Bitmap.Read(stream.ToArray());
        Assert.Equal((101, 67), (image.Width, image.Height));
        var rgb = image.Rgb();
        Assert.True(Enumerable.Range(0, 101 * 67 * 3).Average(i => Math.Abs(rgb[i] - pixels[i / 3 * 4 + i % 3])) < 1.5);

        // A sheet with a JPEG photo becomes a PNG.
        var p = Draw(s => s.AddImage(new MemoryStream(stream.ToArray())), (s, target) => s.GetImages().Single().SaveImage(target));
        Assert.Equal((101, 67), (p.Width, p.Height));
        Assert.InRange(p.At(50, 30) >> 16, 94, 106);
    }

    [Fact]
    public void ProgressiveJpeg_IsRead()
    {
        // 24 x 16 pixels: red on the left, blue on the right, saved in several passes.
        var file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "progressive.jpg"));
        var image = Bitmap.Read(file);
        var rgb = image.Rgb();
        Assert.Equal((24, 16), (image.Width, image.Height));
        Assert.True(rgb[3 * 2] > 240 && rgb[3 * 2 + 2] < 15);
        Assert.True(rgb[3 * 21] < 15 && rgb[3 * 21 + 2] > 240);
        Assert.Throws<NotSupportedException>(() => JpegReader.Pixels(file[..60]));
    }

    [Fact]
    public void Chart_IsSavedAlone()
    {
        var p = Draw(s =>
        {
            s.GetRange("A1:B4").SetData(new[] { new { N = "a", V = 1 }, new { N = "b", V = 2 }, new { N = "c", V = 3 } });
            s.GetRange("A1:B4").SetBackground(Color.Red);
            var chart = s.AddChart(ChartType.Column);
            chart.AddSeries(s.GetRange("B2:B4"), s.GetRange("A2:A4"));
            chart.SetSize(400, 240);
        }, (s, stream) => s.GetCharts().Single().SaveImage(stream));
        Assert.InRange(p.Width, 399, 401);
        Assert.InRange(p.Height, 239, 241);
        Assert.Equal(0, p.Count(c => c == Red));
        Assert.True(p.Count(c => c != White) > 5000);
    }

    [Fact]
    public void TurnedShape_IsShownCompletely()
    {
        var p = Draw(s =>
        {
            var shape = s.AddShape(ShapeStyle.Rectangle);
            shape.SetSize(100, 100);
            shape.SetBackground(Color.Red);
            shape.Element.Descendants<DocumentFormat.OpenXml.Drawing.Transform2D>().First().Rotation = 30 * 60000;
        }, (s, stream) => s.GetShapes().Single().SaveImage(stream));
        // A square turned by 30 degrees needs 1.366 times the room, plus its line.
        Assert.InRange(p.Width, 136, 141);
        Assert.InRange(p.Height, 136, 141);
        Assert.InRange(p.Count(c => c == Red), 9000, 10000);
    }

    [Fact]
    public void Svg_IsValid_AndNeedsNoFonts()
    {
        using var x = new ExcelOperator();
        x.Open();
        var s = x.GetSheet(1);
        s.GetRange("A1").Value = "A & \"B\" <C>";
        s.GetRange("B2").SetBackground(Color.Red);
        s.AddImage(new MemoryStream(Png(4, 4, (_, _) => Color.Blue)));
        using var stream = new MemoryStream();
        var result = s.GetRange("A1:C3").SaveImage(stream, new ImageOptions { Format = ImageFileFormat.Svg, Scale = 2 });
        var root = XDocument.Parse(Encoding.UTF8.GetString(stream.ToArray())).Root!;
        XNamespace svg = "http://www.w3.org/2000/svg", link = "http://www.w3.org/1999/xlink";
        Assert.Equal(result.Width.ToString(), root.Attribute("width")!.Value);
        Assert.Contains(root.Descendants(svg + "path"), p => p.Attribute("fill")?.Value == "#FF0000");
        Assert.Contains(root.Descendants(svg + "g"), g => g.Attribute("aria-label")?.Value.StartsWith("A & \"B\" <C>") == true);
        Assert.Empty(root.Descendants(svg + "text"));
        var ids = root.Descendants().Select(e => e.Attribute("id")?.Value).OfType<string>().ToHashSet();
        Assert.All(root.Descendants(svg + "use"), u => Assert.Contains(u.Attribute(link + "href")!.Value[1..], ids));
    }

    [Fact]
    public void Pages_BecomeNumberedFiles()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var x = new ExcelOperator();
            x.Open();
            var s = x.GetSheet(1);
            s.GetRange("A1").Value = "one";
            s.GetRange("A2").Value = "two";
            s.PageSetup.AddRowBreak(2);
            var result = x.SavePageImages(Path.Combine(folder.FullName, "page.png"), new ImageOptions { Scale = 0.5 });
            Assert.Equal(2, result.PageCount);
            Assert.Equal(["page-1.png", "page-2.png"], folder.GetFiles().Select(f => f.Name).Order());
            var first = Read(File.ReadAllBytes(Path.Combine(folder.FullName, "page-1.png")));
            // A4 at 48 dots per inch.
            Assert.InRange(first.Width, 396, 398);
            Assert.InRange(first.Height, 561, 563);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void WrongRequests_AreRefused_AndLeaveNoFile()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".bmp");
        using var x = new ExcelOperator();
        x.Open();
        var s = x.GetSheet(1);
        s.GetRange("A1").Value = 1;
        Assert.Contains(".bmp", Assert.Throws<ArgumentException>(() => s.SaveImage(file)).Message);
        Assert.False(File.Exists(file));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.SaveImage(new MemoryStream(), new ImageOptions { Scale = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.SaveImage(new MemoryStream(), new ImageOptions { JpegQuality = 0 }));
        Assert.Contains("too large", Assert.Throws<ArgumentException>(() => s.GetRange("A1:Z2000").SaveImage(new MemoryStream(), new ImageOptions { Scale = 10 })).Message);
    }

    [Fact]
    public void DataBar_FadesOut_InImagesAndPrint()
    {
        void Build(Sheet s)
        {
            s.GetRange("A1").Value = 1;
            s.GetRange("A2").Value = 10;
            s.GetRange("A1:A2").AddDataBar(Color.Red);
        }
        var p = Draw(Build, (s, stream) => s.GetRange("A1:A2").SaveImage(stream));
        int y = p.Height * 3 / 4, row = Enumerable.Range(0, p.Height).First(r => (p.At(8, r) & 0xFF) is > 0 and < 60 || p.At(8, r) == Red);
        Assert.True((p.At(8, y) & 0xFF) < (p.At(25, y) & 0xFF));
        Assert.True((p.At(25, y) & 0xFF) < 200 && row >= 0);
    }
}
