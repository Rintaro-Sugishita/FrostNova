using System.Text;
using FrostNova.Core.ExcelWork.Internal;
using FrostNova.Core.ExcelWork.Internal.Printing;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>Settings for HTML.</summary>
    public sealed record HtmlOptions
    {
        /// <summary>The title of the page. By default the name of the sheet or file.</summary>
        public string? Title { get; init; }
        /// <summary>The language of the page, such as "ja". By default none is given.</summary>
        public string? Language { get; init; }
        /// <summary>Show the pale lines between cells, as Excel's window does.</summary>
        public bool ShowsGridLines { get; init; }
        /// <summary>Include charts, pictures, shapes and slicers.</summary>
        public bool IncludesDrawings { get; init; } = true;
        /// <summary>The kind of image that charts and shapes become. Few mail programs show SVG; use <see cref="ImageFileFormat.Png"/> there.</summary>
        public ImageFileFormat DrawingFormat { get; init; } = ImageFileFormat.Svg;
        /// <summary>
        /// Store the images somewhere else than in the HTML: called for each one, it returns the address to use, such as the
        /// name of a file you wrote or "cid:…" for an attachment. Many mail programs do not show images inside the HTML.
        /// </summary>
        public Func<HtmlImage, string>? ImageSource { get; init; }
        /// <summary>Show the notes of cells when the mouse is over them.</summary>
        public bool IncludesComments { get; init; } = true;
        /// <summary>Write the look of each cell to the cell itself instead of a style sheet, as mail programs need it.</summary>
        public bool UsesInlineStyles { get; init; }
        /// <summary>Folders with fonts, searched before those of the system. They are only used to measure; the page names the fonts of the workbook.</summary>
        public IReadOnlyList<string> FontDirectories { get; init; } = [];
    }

    /// <summary>An image of a page.</summary>
    /// <param name="Name">The name of the drawing or, for turned text and symbols, the address of the cell. Not always unique.</param>
    /// <param name="ContentType">"image/svg+xml" or "image/png".</param>
    public sealed record HtmlImage(string Name, string ContentType, byte[] Content);

    /// <summary>What became of a page.</summary>
    /// <param name="Omissions">What could not be shown or only in a simpler way, with the reason. Empty when nothing is missing.</param>
    public sealed record HtmlResult(IReadOnlyList<string> Omissions);

    internal static class HtmlFile
    {
        public static HtmlResult Save(Stream stream, string html, List<string> omissions)
        {
            stream.Write(new UTF8Encoding(false).GetBytes(html));
            return new HtmlResult(omissions);
        }
    }

    public partial class ExcelOperator
    {
        /// <summary>
        /// Save all visible sheets as one HTML file that needs no other files. Cells become tables with their look, merged
        /// cells and links; charts and shapes become images.
        /// </summary>
        public HtmlResult SaveHtml(string fileName, HtmlOptions? options = null) => ImageOptions.ToFile(fileName, s => SaveHtml(s, (options ?? new()) with { Title = options?.Title ?? Path.GetFileNameWithoutExtension(fileName) }));

        public HtmlResult SaveHtml(Stream stream, HtmlOptions? options = null)
        {
            Book.Mode = _mode;
            var html = HtmlJob.Page(VisibleSheets().Select(n => (Find(n), (CellArea?)null)).ToList(), options ?? new(), out var omissions);
            return HtmlFile.Save(stream, html, omissions);
        }
    }

    public partial class Sheet
    {
        /// <summary>
        /// Save the sheet as an HTML file that needs no other files: its print area if it has one, otherwise everything from A1
        /// to the last cell or drawing.
        /// </summary>
        public HtmlResult SaveHtml(string fileName, HtmlOptions? options = null) => ImageOptions.ToFile(fileName, s => SaveHtml(s, options));

        public HtmlResult SaveHtml(Stream stream, HtmlOptions? options = null) => HtmlFile.Save(stream, HtmlJob.Page([(_sheet, null)], options ?? new(), out var omissions), omissions);

        /// <summary>The sheet as a piece of HTML to put into a page or a mail. By default every cell carries its own look and drawings are PNG images; for a mail, attach them with <see cref="HtmlOptions.ImageSource"/>.</summary>
        public string ToHtml(HtmlOptions? options = null) => HtmlJob.Fragment(_sheet, null, options ?? HtmlJob.ForMail);
    }

    public partial class Range
    {
        /// <summary>Save these cells as an HTML file, with the drawings on them.</summary>
        public HtmlResult SaveHtml(string fileName, HtmlOptions? options = null) => ImageOptions.ToFile(fileName, s => SaveHtml(s, options));

        public HtmlResult SaveHtml(Stream stream, HtmlOptions? options = null) => HtmlFile.Save(stream, HtmlJob.Page([(_sheet, Area)], options ?? new(), out var omissions), omissions);

        /// <summary>These cells as a piece of HTML to put into a page or a mail. By default every cell carries its own look and drawings are PNG images; for a mail, attach them with <see cref="HtmlOptions.ImageSource"/>.</summary>
        public string ToHtml(HtmlOptions? options = null) => HtmlJob.Fragment(_sheet, Area, options ?? HtmlJob.ForMail);
    }
}
