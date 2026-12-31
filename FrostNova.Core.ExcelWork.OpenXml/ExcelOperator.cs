using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>
    /// Entry point for editing Excel (.xlsx) files directly through the Open XML SDK (MIT).
    /// Only what you change is changed: charts, shapes and formatting this library does not know about stay in the file.
    /// Formula results are calculated on save; formulas beyond the supported functions are left to Excel.
    /// Implements <see cref="IDisposable"/>; use in a <c>using</c> statement.
    /// </summary>
    public partial class ExcelOperator : IDisposable
    {
        // Excel 2007+ limits. Kept as literals so they can be used as default parameter values.
        public const int MAX_COLUMN = 16384;
        public const int MAX_ROW_COUNT = 1048576;

        private WorkbookContext? _book;
        private CalculationMode _mode;

        public string? FileName { get; private set; }

        private WorkbookContext Book => _book ?? throw new InvalidOperationException("The book is not opened.");

        /// <summary>
        /// The underlying Open XML SDK document, for features this library does not wrap. Changes are saved with
        /// the workbook. After adding or moving cells this way, call <see cref="Sheet.Refresh"/> on the sheet.
        /// </summary>
        public SpreadsheetDocument Document
        {
            get { Book.Expose(); return Book.Document; }
        }

        #region excel app

        public static bool IsExcelInstalled()
        {
            // COM/ProgID probing is only meaningful on Windows; elsewhere assume not installed.
            if (!OperatingSystem.IsWindows()) return false;
            return Type.GetTypeFromProgID("Excel.Application") != null;
        }

        public static void OpenExcel(string fileName)
        {
            // Delegate to the OS. On Windows this opens Excel (or Explorer); on other platforms
            // it hands the file to the default handler without throwing.
            try
            {
                var processStartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    UseShellExecute = true,
                };

                if (OperatingSystem.IsWindows() && IsExcelInstalled())
                {
                    processStartInfo.FileName = "EXCEL.exe";
                    processStartInfo.Arguments = fileName;
                }
                else
                {
                    processStartInfo.FileName = fileName;
                }
                System.Diagnostics.Process.Start(processStartInfo);
            }
            catch
            {
                // Opening in an external viewer is best-effort; never fault the caller.
            }
        }

        #endregion

        #region open and save

        public ExcelOperator()
        {
        }

        public ExcelOperator(string fileName)
        {
            Open(fileName);
        }

        /// <summary>Open a file, or start a new workbook when no name is given. The file is not kept locked. The
        /// password is for files encrypted with one; without the right one <see cref="ExcelPasswordException"/> is thrown.</summary>
        public void Open(string fileName = "", string password = "")
        {
            WorkbookContext book;
            string? path = null;
            if (string.IsNullOrEmpty(fileName))
            {
                book = WorkbookContext.Create();
                book.AddSheet("Sheet1");
            }
            else
            {
                path = Path.GetFullPath(fileName);
                if (!File.Exists(path)) throw new FileNotFoundException($"{path} is not found.");
                book = WorkbookContext.Load(path, password);
            }
            Use(book, path);
        }

        private void Use(WorkbookContext book, string? path)
        {
            _book?.Dispose();
            _book = book;
            _book.Mode = _mode;
            FileName = path;
        }

        /// <summary>Save to the file it was opened from. See <see cref="SaveAs"/> for the password.</summary>
        public void Save(string password = "")
        {
            if (FileName == null)
            {
                throw new InvalidOperationException("This workbook was not opened from a file. Use SaveAs(fileName).");
            }
            SaveAs(FileName, password);
        }

        /// <summary>
        /// Save to a file. With a password the file is encrypted (AES-256) and Excel asks for it on opening. The
        /// password is not remembered: saving again without one writes an unprotected file.
        /// </summary>
        public void SaveAs(string fileName, string password = "")
        {
            CheckPassword(password);
            Book.Mode = _mode;
            Book.Save(fileName, password);
        }

        public void Dispose()
        {
            _book?.Dispose();
            _book = null;
        }

        #endregion

        #region sheet

        public Sheet AddSheet(string sheetName = "")
            => new Sheet(Book.AddSheet(string.IsNullOrEmpty(sheetName) ? GenerateNewSheetName() : sheetName));

        /// <summary>
        /// Add a copy of a sheet, including its charts, shapes, images, tables and pivot tables. It may belong to another workbook; formulas
        /// that use sheets or names which this workbook does not have are then replaced by their results.
        /// </summary>
        public Sheet AddSheet(Sheet sheet)
        {
            if (sheet.Context.Book == Book) return CopySheet(sheet.Name);
            return new Sheet(Book.Import(sheet.Context, Book.Find(sheet.Name) == null ? sheet.Name : GenerateNewSheetName(sheet.Name, [])));
        }

        /// <summary>Copy a sheet, including its charts, shapes, images, tables, pivot tables and slicers. Copied charts show the copy's data.</summary>
        public Sheet CopySheet(string srcSheet)
            => CopySheets(srcSheet)[0];

        /// <summary>
        /// Copy several sheets together. Where they refer to each other, the copies refer to the copies; references to
        /// other sheets stay. The copies are returned in the order of the names given.
        /// </summary>
        public Sheet[] CopySheets(params string[] srcSheets)
        {
            var sources = srcSheets.Select(Find).ToList();
            if (sources.Distinct().Count() != sources.Count) throw new ArgumentException("A sheet is given twice.", nameof(srcSheets));
            var names = new List<string>();
            foreach (var source in srcSheets) names.Add(GenerateNewSheetName(source, names));
            return Book.CopySheets(sources, names).Select(s => new Sheet(s)).ToArray();
        }

        public void RemoveSheet(string sheetName)
        {
            if (Book.Find(sheetName) is { } sheet) Book.RemoveSheet(sheet);
        }

        public string[] GetSheetNames() => Book.Sheets.Select(s => s.Name).ToArray();

        public Sheet GetSheet(string sheetName) => new Sheet(Find(sheetName));

        /// <summary>Get sheet by 1-based index. Chart sheets are not counted.</summary>
        public Sheet GetSheet(int sheetIndex) => new Sheet(Book.Sheets[sheetIndex - 1]);

        private SheetContext Find(string name)
            => Book.Find(name) ?? throw new ArgumentException($"Sheet '{name}' was not found.", nameof(name));

        private string GenerateNewSheetName(string baseName = "", List<string>? taken = null)
        {
            if (baseName == "") baseName = "sheet";
            for (int n = 1; ; n++)
            {
                // Sheet names are limited to 31 characters.
                var number = n.ToString();
                var name = baseName[..Math.Min(baseName.Length, 31 - number.Length)] + number;
                if (Book.Find(name) == null && taken?.Contains(name, StringComparer.OrdinalIgnoreCase) != true) return name;
            }
        }

        #endregion

        #region book

        /// <summary>
        /// When formulas are calculated. This is only about results: the references of formulas always follow inserted
        /// and deleted rows and columns.
        /// </summary>
        public CalculationMode CalculationMode
        {
            get => _mode;
            set
            {
                _mode = value;
                if (_book != null) _book.Mode = value;
            }
        }

        /// <summary>False stands for <see cref="CalculationMode.Never"/>, true for any other mode.</summary>
        public bool IsAutoCalculate
        {
            get => _mode != CalculationMode.Never;
            set
            {
                if (value != IsAutoCalculate) CalculationMode = value ? CalculationMode.OnSave : CalculationMode.Never;
            }
        }

        /// <summary>
        /// Calculate all formulas now, so that <see cref="Sheet.GetValue(int, int)"/> returns current results.
        /// See <see cref="UncalculatedCells"/> for formulas that could not be calculated.
        /// </summary>
        public void Calculate() => Book.Calculate();

        /// <summary>
        /// Formulas the last calculation (or save) left without a result, because they use something not supported or
        /// depend on such a cell. Excel calculates them when it opens the file. Empty when every result was stored.
        /// </summary>
        public IReadOnlyList<UncalculatedCell> UncalculatedCells
        {
            get
            {
                if (_mode == CalculationMode.Always) Book.CalculateIfNeeded();
                return Book.Uncalculated;
            }
        }

        #endregion
    }

    /// <summary>When formulas are calculated.</summary>
    public enum CalculationMode
    {
        /// <summary>
        /// When the workbook is saved, or by <see cref="ExcelOperator.Calculate"/>. Until then reading a formula gives its
        /// last result. This is the default.
        /// </summary>
        OnSave,

        /// <summary>
        /// Reading a formula always gives its current result. Only the cells it depends on are calculated for that, and
        /// only when something changed; everything else follows on saving.
        /// </summary>
        Always,

        /// <summary>
        /// Left to Excel, which calculates everything when it opens the file. This saves fastest, but until then the
        /// formulas of an edited workbook have no results, which other programs and previews show as blanks.
        /// </summary>
        OnOpen,

        /// <summary>Not at all. The results in the file stay as they are, even where they are outdated.</summary>
        Never,
    }

    /// <summary>A formula without a stored result, and why.</summary>
    public sealed record UncalculatedCell(string SheetName, string Address, string Formula, string Reason);
}
