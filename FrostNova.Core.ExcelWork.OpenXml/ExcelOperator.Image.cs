using System.Drawing;
using System.Globalization;
using FrostNova.Core.ExcelWork.Internal.Printing;

namespace FrostNova.Core.ExcelWork
{
    public enum ImageFileFormat
    {
        Png,
        Jpeg,
        /// <summary>Lines and shapes instead of pixels, sharp at every size. Text is stored as shapes, too.</summary>
        Svg,
    }

    /// <summary>Settings for images of cells, charts and pages.</summary>
    public record ImageOptions
    {
        /// <summary>The kind of file. Null goes by the end of the file name, and takes PNG for streams.</summary>
        public ImageFileFormat? Format { get; init; }

        /// <summary>1 gives the size on a screen at 100 % (96 pixels per inch), 2 twice as many pixels each way.</summary>
        public double Scale { get; init; } = 1;

        /// <summary>What shows where a cell has no fill. <see cref="Color.Transparent"/> works for PNG and SVG.</summary>
        public Color Background { get; init; } = Color.White;

        /// <summary>Show the pale lines between cells, as Excel's window does.</summary>
        public bool ShowsGridLines { get; init; }

        /// <summary>Show the letters of the columns and the numbers of the rows.</summary>
        public bool ShowsHeadings { get; init; }

        /// <summary>From 1 to 100, for JPEG only.</summary>
        public int JpegQuality { get; init; } = 90;

        /// <summary>Folders with fonts, searched before those of the system.</summary>
        public IReadOnlyList<string> FontDirectories { get; init; } = [];

        internal ImageFileFormat FormatFor(string? fileName) => Format ?? (fileName == null ? ImageFileFormat.Png : Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".png" => ImageFileFormat.Png,
            ".jpg" or ".jpeg" => ImageFileFormat.Jpeg,
            ".svg" => ImageFileFormat.Svg,
            var other => throw new ArgumentException($"'{other}' is not a known kind of image. Use .png, .jpg or .svg, or set Format.", nameof(fileName)),
        });

        /// <summary>Write a file only once everything worked.</summary>
        internal static T ToFile<T>(string fileName, Func<Stream, T> save)
        {
            using var content = new MemoryStream();
            var result = save(content);
            using var file = File.Create(fileName);
            content.WriteTo(file);
            return result;
        }
    }

    /// <summary>The image that was made.</summary>
    /// <param name="Width">In pixels.</param>
    /// <param name="Height">In pixels.</param>
    /// <param name="Omissions">What could not be drawn or only in a simpler way, with the reason. Empty when nothing is missing.</param>
    public sealed record ImageResult(int Width, int Height, IReadOnlyList<string> Omissions);

    public partial class ExcelOperator
    {
        /// <summary>
        /// Save every page of a PDF as an image of its own. The files are numbered: "report.png" gives "report-1.png",
        /// "report-2.png" and so on.
        /// </summary>
        public PrintResult SavePageImages(string fileName, ImageOptions? options = null, PrintOptions? print = null)
            => SavePages(n => File.Create(Path.Combine(Path.GetDirectoryName(fileName) ?? "", $"{Path.GetFileNameWithoutExtension(fileName)}-{n.ToString(CultureInfo.InvariantCulture)}{Path.GetExtension(fileName)}")), options, print, fileName);

        /// <summary>Save every page as an image to a stream that is asked for by the number of the page, and closed afterwards.</summary>
        public PrintResult SavePageImages(Func<int, Stream> open, ImageOptions? options = null, PrintOptions? print = null) => SavePages(open, options, print, null);

        private PrintResult SavePages(Func<int, Stream> open, ImageOptions? options, PrintOptions? print, string? fileName)
        {
            options ??= new ImageOptions();
            Book.Mode = _mode;
            return PrintJob.SavePageImages(Book, VisibleSheets().Select(Find).ToList(), open, options, options.FormatFor(fileName), print ?? new PrintOptions());
        }
    }

    public partial class Sheet
    {
        /// <summary>
        /// Save the sheet as one image, as Excel shows it on the screen: its print area if it has one, otherwise everything
        /// from A1 to the last cell or drawing.
        /// </summary>
        public ImageResult SaveImage(string fileName, ImageOptions? options = null) => ImageOptions.ToFile(fileName, s => PrintJob.SaveImage(_sheet, null, null, s, options ??= new ImageOptions(), options.FormatFor(fileName)));

        public ImageResult SaveImage(Stream stream, ImageOptions? options = null) => PrintJob.SaveImage(_sheet, null, null, stream, options ??= new ImageOptions(), options.FormatFor(null));
    }

    public partial class Range
    {
        /// <summary>Save these cells as an image, with the drawings on them.</summary>
        public ImageResult SaveImage(string fileName, ImageOptions? options = null) => ImageOptions.ToFile(fileName, s => PrintJob.SaveImage(_sheet, Area, null, s, options ??= new ImageOptions(), options.FormatFor(fileName)));

        public ImageResult SaveImage(Stream stream, ImageOptions? options = null) => PrintJob.SaveImage(_sheet, Area, null, stream, options ??= new ImageOptions(), options.FormatFor(null));
    }
}
