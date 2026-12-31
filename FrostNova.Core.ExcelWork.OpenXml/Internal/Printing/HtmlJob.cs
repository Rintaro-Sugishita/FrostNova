using System.Globalization;
using System.Text;
using FrostNova.Core.ExcelWork.Internal.Calculation;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>Puts sheets together as HTML.</summary>
    internal sealed class HtmlJob
    {
        public static readonly HtmlOptions ForMail = new() { UsesInlineStyles = true, DrawingFormat = ImageFileFormat.Png };

        private readonly Dictionary<string, string> _classes = [];
        private readonly List<SheetContext> _sheets;
        /// <summary>The cells that links lead to.</summary>
        private readonly HashSet<string> _targets = [];

        public HtmlOptions Options { get; }

        private HtmlJob(List<SheetContext> sheets, HtmlOptions options) => (_sheets, Options) = (sheets, options);

        public static string N(double value) => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>Text for an element or an attribute. Characters that HTML does not allow are left out.</summary>
        public static string Escape(string text) => new StringBuilder(string.Concat(text.Where(c => c is >= ' ' and not '\x7F' or '\n' or '\t'))).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").ToString();

        public string SourceOf(HtmlImage image) => Options.ImageSource?.Invoke(image) ?? $"data:{image.ContentType};base64,{Convert.ToBase64String(image.Content)}";

        /// <summary>The attributes that give an element a look.</summary>
        public string Look(string css, string? own = null)
        {
            if (css.Length == 0) return own == null ? "" : $" style=\"{Escape(own)}\"";
            if (Options.UsesInlineStyles) return $" style=\"{Escape(own == null ? css : $"{css};{own}")}\"";
            if (!_classes.TryGetValue(css, out var name)) _classes[css] = name = "x" + (_classes.Count + 1);
            return $" class=\"{name}\"" + (own == null ? "" : $" style=\"{Escape(own)}\"");
        }

        public string IdOf(SheetContext sheet, int row, int column) => $"s{_sheets.IndexOf(sheet) + 1}-{ExcelFunctions.GetColumnName(column)}{row}";

        /// <summary>The id a cell needs because a link leads to it.</summary>
        public string? NeededId(SheetContext sheet, int row, int column) => _targets.Contains(IdOf(sheet, row, column)) ? IdOf(sheet, row, column) : null;

        /// <summary>The cells an address or a name stands for.</summary>
        private static ReferenceNode? PlaceOf(string text, WorkbookContext book)
        {
            try
            {
                var node = FormulaParser.Parse(text);
                if (node is NameNode { Name: var name }) node = book.Xml.DefinedNames?.Elements<DocumentFormat.OpenXml.Spreadsheet.DefinedName>().FirstOrDefault(d => string.Equals(d.Name?.Value, name, StringComparison.OrdinalIgnoreCase)) is { } defined ? FormulaParser.Parse(defined.Text) : null;
                return node as ReferenceNode;
            }
            catch (UnsupportedFormulaException) { return null; }
        }

        /// <summary>The address for a link in a page, or null when it leads nowhere or could run a script.</summary>
        public string? AddressOf(SheetContext sheet, string target)
        {
            if (target.StartsWith('#'))
            {
                if (PlaceOf(target[1..], sheet.Book) is not { } place) return null;
                var other = place.Sheet == null ? sheet : _sheets.FirstOrDefault(s => string.Equals(s.Name, place.Sheet, StringComparison.OrdinalIgnoreCase));
                return other == null || !_sheets.Contains(other) ? null : "#" + IdOf(other, place.Area.Row1, place.Area.Column1);
            }
            var trimmed = string.Concat(target.Where(c => c > ' '));
            int colon = trimmed.IndexOf(':'), end = trimmed.IndexOfAny(['/', '?', '#', '\\']);
            bool hasScheme = colon > 0 && (end < 0 || colon < end);
            if (hasScheme && trimmed.AsSpan(0, colon).ToString().ToLowerInvariant() is not ("http" or "https" or "mailto" or "tel" or "ftp" or "file")) return null;
            return trimmed.Length == 0 ? null : target.Trim();
        }

        private static string Render(List<(SheetContext sheet, CellArea? area)> parts, HtmlOptions options, out List<string> omissions, out HtmlJob job)
        {
            if (parts.Count == 0) throw new ArgumentException("There is no sheet to save.");
            if (options.DrawingFormat == ImageFileFormat.Jpeg) throw new ArgumentException("Drawings can be SVG or PNG images.", nameof(options));
            var missing = new List<string>();
            void Omit(string text) { if (!missing.Contains(text) && missing.Count < 1000) missing.Add(text); }
            var book = parts[0].sheet.Book;
            book.CalculateIfNeeded();
            var work = new HtmlJob(parts.Select(p => p.sheet).ToList(), options);
            var result = new StringBuilder();
            Calculator.OnLargeStack(book, () =>
            {
                var fonts = new FontCatalog(options.FontDirectories);
                var calculator = Calculator.Start(book);
                var printers = parts.Select(p => (p.sheet, printer: new SheetPrinter(p.sheet, fonts, new PrintOptions(), calculator, Omit, new ImageOptions(), p.area))).ToList();
                foreach (var (sheet, printer) in printers)
                    foreach (var target in printer.LinkTargets()) if (work.AddressOf(sheet, target) is ['#', .. var id]) work._targets.Add(id);
                if (parts.Count > 1)
                {
                    result.Append("<nav>");
                    foreach (var (sheet, _) in parts) result.Append($"<a href=\"#s{work._sheets.IndexOf(sheet) + 1}\">{Escape(sheet.Name)}</a>\n");
                    result.Append("</nav>\n");
                }
                foreach (var (sheet, printer) in printers)
                {
                    if (parts.Count > 1) result.Append($"<section id=\"s{work._sheets.IndexOf(sheet) + 1}\">\n<h2>{Escape(sheet.Name)}</h2>\n");
                    printer.WriteHtml(result, work);
                    if (parts.Count > 1) result.Append("</section>\n");
                }
            });
            (omissions, job) = (missing, work);
            return result.ToString();
        }

        private string Rules => string.Concat(_classes.Select(c => $".{c.Value}{{{c.Key}}}\n"));

        public static string Page(List<(SheetContext sheet, CellArea? area)> parts, HtmlOptions options, out List<string> omissions)
        {
            var body = Render(parts, options, out omissions, out var job);
            var language = string.IsNullOrEmpty(options.Language) ? "" : $" lang=\"{Escape(options.Language)}\"";
            return $$"""
                <!DOCTYPE html>
                <html{{language}}>
                <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>{{Escape(options.Title ?? parts[0].sheet.Name)}}</title>
                <style>
                body{margin:16px;background:#fff;color:#000;color-scheme:light;-webkit-print-color-adjust:exact;print-color-adjust:exact}
                nav a{margin-right:16px}
                h2,nav{font-family:sans-serif}
                {{job.Rules}}</style>
                </head>
                <body>
                {{body}}</body>
                </html>

                """.ReplaceLineEndings("\n");
        }

        public static string Fragment(SheetContext sheet, CellArea? area, HtmlOptions options)
        {
            var body = Render([(sheet, area)], options, out _, out var job);
            return job._classes.Count == 0 ? body : $"<style>\n{job.Rules}</style>\n{body}";
        }
    }
}
