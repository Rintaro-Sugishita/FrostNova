using FrostNova.Core.ExcelWork.Internal.Calculation;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>Lays out sheets and hands the pages on.</summary>
    internal static class PrintJob
    {
        public static PrintResult SavePdf(WorkbookContext book, IReadOnlyList<SheetContext> sheets, Stream stream, PrintOptions options)
        {
            var (pages, omissions) = Layout(book, sheets, options);
            var properties = book.Document.PackageProperties;
            PdfWriter.Write(stream, pages, properties.Title, properties.Creator, options.Now ?? DateTime.Now);
            return new PrintResult(pages.Count, omissions);
        }

        public static PrintResult Print(WorkbookContext book, IReadOnlyList<SheetContext> sheets, PrinterOptions printer, PrintOptions options)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(printer.Copies, 1, nameof(printer.Copies));
            var (pages, omissions) = Layout(book, sheets, options);
            var title = printer.DocumentName ?? (book.Location == null ? sheets[0].Name : Path.GetFileName(book.Location));
            if (OperatingSystem.IsWindows())
            {
                var name = printer.PrinterName ?? WindowsPrinter.Default() ?? throw new InvalidOperationException("There is no default printer. Name one in PrinterName.");
                WindowsPrinter.Print(pages, name, printer, title, text => { if (!omissions.Contains(text)) omissions.Add(text); });
                return new PrintResult(pages.Count, omissions);
            }
            if (printer.OutputFile != null) throw new PlatformNotSupportedException("Printing to a file is a function of Windows printers. Use SavePdf instead.");
            // CUPS, the print system of Linux and macOS, takes PDF files.
            var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pdf");
            try
            {
                using (var stream = File.Create(file)) PdfWriter.Write(stream, pages, title, null, options.Now ?? DateTime.Now);
                var arguments = new List<string> { "-n", printer.Copies.ToString(System.Globalization.CultureInfo.InvariantCulture), "-t", title };
                if (printer.PrinterName != null) arguments.AddRange(["-d", printer.PrinterName]);
                if (printer.Collate) arguments.AddRange(["-o", "collate=true"]);
                if (printer.Duplex != PrinterDuplex.PrinterDefault) arguments.AddRange(["-o", "sides=" + printer.Duplex switch { PrinterDuplex.LongEdge => "two-sided-long-edge", PrinterDuplex.ShortEdge => "two-sided-short-edge", _ => "one-sided" }]);
                if (printer.Color is { } color) arguments.AddRange(["-o", "print-color-mode=" + (color ? "color" : "monochrome")]);
                arguments.AddRange(["--", file]);
                Run("lp", arguments);
            }
            finally { File.Delete(file); }
            return new PrintResult(pages.Count, omissions);
        }

        public static List<string> Printers()
            => OperatingSystem.IsWindows() ? WindowsPrinter.Names() : Run("lpstat", ["-e"]).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        private static string Run(string program, IEnumerable<string> arguments)
        {
            var start = new System.Diagnostics.ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            System.Diagnostics.Process? process;
            try { process = System.Diagnostics.Process.Start(start); }
            catch (System.ComponentModel.Win32Exception e) { throw new PlatformNotSupportedException($"Printing needs CUPS; its program '{program}' was not found.", e); }
            using (process)
            {
                var errors = process!.StandardError.ReadToEndAsync();
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new InvalidOperationException($"{program}: {errors.Result.Trim()}");
                return output;
            }
        }

        /// <summary>Draw cells, or one drawing, as an image.</summary>
        public static ImageResult SaveImage(SheetContext sheet, CellArea? area, DocumentFormat.OpenXml.OpenXmlElement? drawing, Stream stream, ImageOptions options, ImageFileFormat format)
        {
            var omissions = new List<string>();
            void Omit(string text) { if (!omissions.Contains(text) && omissions.Count < 1000) omissions.Add(text); }
            sheet.Book.CalculateIfNeeded();
            var size = (0, 0);
            Calculator.OnLargeStack(sheet.Book, () =>
            {
                var printer = new SheetPrinter(sheet, new FontCatalog(options.FontDirectories), new PrintOptions(), Calculator.Start(sheet.Book), Omit, options, area);
                if (drawing != null)
                {
                    var (page, left, top, width, height) = printer.RenderDrawing(drawing);
                    size = Write(page, left, top, width, height, stream, options, format, Omit);
                    return;
                }
                var cells = printer.RenderCells();
                // The lines at the edges take one more pixel on each side.
                const double edge = 0.75;
                size = Write(cells, -edge, -edge, cells.Width + 2 * edge, cells.Height + 2 * edge, stream, options, format, Omit);
            });
            return new ImageResult(size.Item1, size.Item2, omissions);
        }

        /// <summary>Draw the pages of a print as one image each.</summary>
        public static PrintResult SavePageImages(WorkbookContext book, IReadOnlyList<SheetContext> sheets, Func<int, Stream> open, ImageOptions image, ImageFileFormat format, PrintOptions options)
        {
            Check(image);
            if (image.FontDirectories.Count > 0) options = options with { FontDirectories = [.. image.FontDirectories, .. options.FontDirectories] };
            var (pages, omissions) = Layout(book, sheets, options);
            for (int i = 0; i < pages.Count; i++)
            {
                using var stream = open(i + 1);
                Write(pages[i], 0, 0, pages[i].Width, pages[i].Height, stream, image, format, text => { if (!omissions.Contains(text)) omissions.Add(text); });
            }
            return new PrintResult(pages.Count, omissions);
        }

        private static void Check(ImageOptions options)
        {
            if (!(options.Scale is > 0 and <= 100)) throw new ArgumentOutOfRangeException(nameof(options), options.Scale, "The scale must be greater than 0 and at most 100.");
            if (options.JpegQuality is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(options), options.JpegQuality, "The quality must be between 1 and 100.");
        }

        internal static (int width, int height) WriteDrawing(PrintPage page, double left, double top, double width, double height, Stream stream, ImageOptions options, ImageFileFormat format, Action<string> omit) => Write(page, left, top, width, height, stream, options, format, omit);

        private static (int width, int height) Write(PrintPage page, double left, double top, double width, double height, Stream stream, ImageOptions options, ImageFileFormat format, Action<string> omit)
        {
            Check(options);
            double scale = options.Scale * 96 / 72;
            double wide = Math.Max(1, Math.Ceiling(width * scale - 0.01)), high = Math.Max(1, Math.Ceiling(height * scale - 0.01));
            if (format == ImageFileFormat.Svg)
            {
                SvgWriter.Write(stream, page, left, top, wide / scale, high / scale, scale, options.Background, null, omit);
                return ((int)Math.Min(wide, int.MaxValue), (int)Math.Min(high, int.MaxValue));
            }
            if (wide * high > 250_000_000) throw new ArgumentException($"The image would have {wide:0} x {high:0} pixels, which is too large. Use a smaller scale, fewer cells, or SVG.");
            var background = format == ImageFileFormat.Jpeg && options.Background.A < 255 ? System.Drawing.Color.White : options.Background;
            var pixels = Raster.Draw(page, left, top, (int)wide, (int)high, scale, background, omit);
            if (format == ImageFileFormat.Jpeg) ImageWriter.WriteJpeg(stream, pixels, (int)wide, (int)high, 96 * options.Scale, options.JpegQuality);
            else ImageWriter.WritePng(stream, pixels, (int)wide, (int)high, 96 * options.Scale);
            return ((int)wide, (int)high);
        }

        public static (List<PrintPage> pages, List<string> omissions) Layout(WorkbookContext book, IReadOnlyList<SheetContext> sheets, PrintOptions options)
        {
            if (sheets.Count == 0) throw new ArgumentException("There is no sheet to print.", nameof(sheets));
            if (options.FirstPage < 1 || options.LastPage < options.FirstPage) throw new ArgumentException("The range of pages is not valid.", nameof(options));
            var fonts = new FontCatalog(options.FontDirectories);
            var omissions = new List<string>();
            void Omit(string text) { if (!omissions.Contains(text) && omissions.Count < 1000) omissions.Add(text); }
            var pages = new List<PrintPage>();
            book.CalculateIfNeeded();
            Calculator.OnLargeStack(book, () =>
            {
                var calculator = Calculator.Start(book);
                var printers = sheets.Select(s => (sheet: s, printer: new SheetPrinter(s, fonts, options, calculator, Omit))).ToList();
                var info = new PrintInfo(printers.Sum(p => p.printer.PageCount), options.Now ?? DateTime.Now, book.Location);
                int number = 1, position = 0;
                foreach (var (sheet, printer) in printers)
                {
                    number = new PageSetup(sheet).FirstPageNumber ?? number;
                    for (int i = 0; i < printer.PageCount; i++, number++)
                    {
                        if (++position >= options.FirstPage && position <= options.LastPage) pages.Add(printer.Render(i, number, info));
                    }
                }
            });
            if (pages.Count == 0) throw new InvalidOperationException("There is nothing to print.");
            return (pages, omissions);
        }
    }
}
