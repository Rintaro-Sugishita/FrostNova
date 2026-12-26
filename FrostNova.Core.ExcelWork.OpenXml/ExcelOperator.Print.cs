using FrostNova.Core.ExcelWork.Internal.Printing;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>Whose page layout is followed. Each places cells slightly differently.</summary>
    public enum PrintLayout
    {
        /// <summary>As Excel on Windows prints it.</summary>
        Excel,
        /// <summary>As LibreOffice Calc prints it.</summary>
        LibreOffice,
        /// <summary>
        /// As Excel shows it in its window. Excel itself cannot print this: its columns, rows and line breaks change a little
        /// on paper. Pages still break where Excel breaks them, and are made slightly smaller where they would not fit.
        /// </summary>
        Screen,
    }

    /// <summary>Settings for PDF files and printing that are not part of the workbook.</summary>
    public record PrintOptions
    {
        public PrintLayout Layout { get; init; }

        /// <summary>Folders with fonts, searched before those of the system.</summary>
        public IReadOnlyList<string> FontDirectories { get; init; } = [];

        /// <summary>The paper for sheets that do not say which one they need.</summary>
        public PaperSize DefaultPaperSize { get; init; } = PaperSize.A4;

        /// <summary>The first and last page to print, counted from 1.</summary>
        public int FirstPage { get; init; } = 1;
        public int LastPage { get; init; } = int.MaxValue;

        /// <summary>The time shown by date and time codes in headers and footers; null means now.</summary>
        public DateTime? Now { get; init; }

        /// <summary>
        /// The resolution of the screen Excel would run on: 96 at 100 %, 192 at 200 %. Excel's row heights in print depend
        /// on it, and with <see cref="PrintLayout.Screen"/> the widths of columns too. Null takes what the workbook was made with.
        /// </summary>
        public int? ScreenDpi { get; init; }
    }

    /// <summary>Printing on both sides of the paper.</summary>
    public enum PrinterDuplex
    {
        /// <summary>As the printer is set.</summary>
        PrinterDefault,
        OneSided,
        /// <summary>Pages are turned like those of a book.</summary>
        LongEdge,
        /// <summary>Pages are turned like those of a calendar.</summary>
        ShortEdge,
    }

    /// <summary>Which printer to use, and how.</summary>
    public record PrinterOptions
    {
        /// <summary>One of <see cref="ExcelOperator.GetPrinters"/>; null means the default printer.</summary>
        public string? PrinterName { get; init; }
        public int Copies { get; init; } = 1;
        /// <summary>Print the whole document before the next copy starts.</summary>
        public bool Collate { get; init; } = true;
        public PrinterDuplex Duplex { get; init; }
        /// <summary>Print in color or in shades of gray; null leaves it to the printer.</summary>
        public bool? Color { get; init; }
        /// <summary>The name shown in the print queue. Null takes the file name.</summary>
        public string? DocumentName { get; init; }
        /// <summary>Print to a file, for printers such as "Microsoft Print to PDF". Windows only.</summary>
        public string? OutputFile { get; init; }
    }

    /// <summary>What was printed.</summary>
    /// <param name="PageCount">The number of pages written.</param>
    /// <param name="Omissions">What could not be drawn or only in a simpler way, with the reason. Empty when nothing is missing.</param>
    public sealed record PrintResult(int PageCount, IReadOnlyList<string> Omissions);

    public partial class ExcelOperator
    {
        /// <summary>
        /// Save all visible sheets as a PDF file, following their print settings. Neither Excel nor Windows is needed; the
        /// fonts come from the system or <see cref="PrintOptions.FontDirectories"/>.
        /// </summary>
        public PrintResult SavePdf(string fileName, PrintOptions? options = null) => SavePdf(fileName, VisibleSheets(), options);

        /// <summary>Save some sheets as one PDF file, in the given order.</summary>
        public PrintResult SavePdf(string fileName, IEnumerable<string> sheetNames, PrintOptions? options = null)
        {
            // The file is only replaced once everything worked.
            using var content = new MemoryStream();
            var result = SavePdf(content, sheetNames, options);
            File.WriteAllBytes(fileName, content.ToArray());
            return result;
        }

        public PrintResult SavePdf(Stream stream, PrintOptions? options = null) => SavePdf(stream, VisibleSheets(), options);

        public PrintResult SavePdf(Stream stream, IEnumerable<string> sheetNames, PrintOptions? options = null)
        {
            Book.Mode = _mode;
            return PrintJob.SavePdf(Book, sheetNames.Select(Find).ToList(), stream, options ?? new PrintOptions());
        }

        /// <summary>The names of the printers of this computer.</summary>
        public static IReadOnlyList<string> GetPrinters() => PrintJob.Printers();

        /// <summary>
        /// Print all visible sheets with the same layout as <see cref="SavePdf(string, PrintOptions?)"/>. Excel is not needed.
        /// Windows prints directly; Linux and macOS print through CUPS.
        /// </summary>
        public PrintResult Print(PrinterOptions? printer = null, PrintOptions? options = null) => Print(VisibleSheets(), printer, options);

        /// <summary>Print some sheets in the given order.</summary>
        public PrintResult Print(IEnumerable<string> sheetNames, PrinterOptions? printer = null, PrintOptions? options = null)
        {
            Book.Mode = _mode;
            return PrintJob.Print(Book, sheetNames.Select(Find).ToList(), printer ?? new PrinterOptions(), options ?? new PrintOptions());
        }

        private List<string> VisibleSheets() => Book.Sheets.Where(s => s.Entry.State == null || s.Entry.State.InnerText == "visible").Select(s => s.Name).ToList();
    }

    public partial class Sheet
    {
        /// <summary>Save this sheet as a PDF file. See <see cref="ExcelOperator.SavePdf(string, PrintOptions?)"/>.</summary>
        public PrintResult SavePdf(string fileName, PrintOptions? options = null)
        {
            using var content = new MemoryStream();
            var result = SavePdf(content, options);
            File.WriteAllBytes(fileName, content.ToArray());
            return result;
        }

        public PrintResult SavePdf(Stream stream, PrintOptions? options = null) => PrintJob.SavePdf(_sheet.Book, [_sheet], stream, options ?? new PrintOptions());

        /// <summary>Print this sheet. See <see cref="ExcelOperator.Print(PrinterOptions?, PrintOptions?)"/>.</summary>
        public PrintResult Print(PrinterOptions? printer = null, PrintOptions? options = null) => PrintJob.Print(_sheet.Book, [_sheet], printer ?? new PrinterOptions(), options ?? new PrintOptions());
    }
}
