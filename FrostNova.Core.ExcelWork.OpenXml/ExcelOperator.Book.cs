using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal;
using E = DocumentFormat.OpenXml.ExtendedProperties;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>A defined name.</summary>
    /// <param name="RefersTo">The cells or the formula the name stands for, without "=".</param>
    /// <param name="SheetName">The sheet the name is limited to, or null when it is valid in the whole workbook.</param>
    public sealed record NameDefinition(string Name, string RefersTo, string? SheetName, bool IsHidden, string Comment);

    public partial class ExcelOperator
    {
        #region streams

        /// <summary>Open a workbook from a stream, which is read to its end and left open.</summary>
        public void Open(Stream stream, string password = "")
        {
            using var content = new MemoryStream();
            stream.CopyTo(content);
            Use(WorkbookContext.Load(content.ToArray(), password, null), null);
        }

        /// <summary>Write the workbook to a stream, which is left open. See <see cref="SaveAs(string, string)"/> for the password.</summary>
        public void SaveAs(Stream stream, string password = "")
        {
            CheckPassword(password);
            Book.Mode = _mode;
            stream.Write(Book.Content(password));
        }

        #endregion

        #region names

        /// <summary>All names, except those Excel uses itself for print areas and filters.</summary>
        public IReadOnlyList<NameDefinition> Names
        {
            get
            {
                var sheets = Book.Xml.Sheets!.Elements<S.Sheet>().ToList();
                return (Book.Xml.DefinedNames?.Elements<S.DefinedName>() ?? []).Where(n => n.Name?.Value is { } name && !name.StartsWith("_xlnm.", StringComparison.Ordinal))
                    .Select(n => new NameDefinition(n.Name!.Value!, FormulaRewriter.RemoveFunctionPrefixes(n.Text), n.LocalSheetId?.Value is { } id ? sheets.ElementAtOrDefault((int)id)?.Name?.Value : null, n.Hidden?.Value == true, n.Comment?.Value ?? ""))
                    .ToList();
            }
        }

        /// <summary>Give cells a name, replacing an earlier definition.</summary>
        public void DefineName(string name, Range range, bool onlyOnItsSheet = false)
            => DefineName(name, range.QualifiedAddress, onlyOnItsSheet ? range.SheetContext.Name : null);

        /// <summary>
        /// Define a name for a constant or a formula. Write cells with their sheet and with $ markers ("Sheet1!$A$1"),
        /// because other references move with the cell that uses the name.
        /// </summary>
        public void DefineName(string name, string refersTo, string? sheetName = null)
        {
            if (name.Length > 255 || !Regex.IsMatch(name, @"^[\p{L}_\\][\p{L}\p{N}\p{M}_.\\?]*$") || CellArea.TryParse(name, out _) || Regex.IsMatch(name, @"^([rc]|r\d*c\d*)$", RegexOptions.IgnoreCase))
            {
                throw new ArgumentException($"'{name}' cannot be used as a name. It must start with a letter or _, hold no spaces, and not look like a cell address.", nameof(name));
            }
            if (Book.TableNames().Contains(name, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException($"There is a table with the name '{name}'.", nameof(name));
            refersTo = refersTo.StartsWith('=') ? refersTo[1..] : refersTo;
            if (refersTo.Length == 0) throw new ArgumentException("The definition is empty.", nameof(refersTo));
            if (FormulaRewriter.FaultIn(refersTo) is { } fault) throw new ArgumentException($"Excel could not open a file with the definition '{refersTo}': {fault}.", nameof(refersTo));
            Book.SetName(sheetName == null ? null : Find(sheetName), name, FormulaRewriter.AddFunctionPrefixes(refersTo));
            Book.Touch();
        }

        /// <summary>Remove a name. Formulas that use it show #NAME? afterwards.</summary>
        public bool RemoveName(string name, string? sheetName = null)
        {
            if (!Book.SetName(sheetName == null ? null : Find(sheetName), name, null)) return false;
            Book.Touch();
            return true;
        }

        /// <summary>The cells of a name ("Total"), or of an address with its sheet ("Sheet1!A1:B2").</summary>
        public Range GetRange(string nameOrAddress)
        {
            var text = Names.FirstOrDefault(n => n.SheetName == null && string.Equals(n.Name, nameOrAddress, StringComparison.OrdinalIgnoreCase))?.RefersTo ?? nameOrAddress;
            int mark = text.LastIndexOf('!');
            if (mark > 0 && CellArea.TryParse(text[(mark + 1)..], out var area))
            {
                var sheet = text[..mark];
                if (sheet.StartsWith('\'') && sheet.EndsWith('\'')) sheet = sheet[1..^1].Replace("''", "'");
                return new Range(Find(sheet), area.Row1, area.Column1, area.Row2, area.Column2);
            }
            throw new ArgumentException($"'{nameOrAddress}' is not a name or an address of cells with a sheet.", nameof(nameOrAddress));
        }

        #endregion

        #region protection and properties

        public bool IsStructureProtected => Book.Xml.WorkbookProtection?.LockStructure?.Value == true;

        /// <summary>Keep users from adding, removing, renaming, moving or showing sheets.</summary>
        public void ProtectStructure(string password = "")
        {
            var protection = new S.WorkbookProtection { LockStructure = true };
            if (!string.IsNullOrEmpty(password))
            {
                var (salt, hash) = Sheet.HashPassword(password);
                protection.WorkbookAlgorithmName = "SHA-512";
                protection.WorkbookSaltValue = salt;
                protection.WorkbookHashValue = hash;
                protection.WorkbookSpinCount = Sheet.SpinCount;
            }
            Book.Xml.WorkbookProtection = protection;
        }

        public void UnprotectStructure() => Book.Xml.WorkbookProtection = null;

        /// <summary>Title, author and other details of the file.</summary>
        public BookProperties Properties => new(Book.Document);

        #endregion

        private static void CheckPassword(string? password)
        {
            if (password?.Length > PackageEncryption.MaxPasswordLength) throw new ArgumentException($"Excel accepts passwords of up to {PackageEncryption.MaxPasswordLength} characters.", nameof(password));
        }
    }

    /// <summary>The details shown under File &gt; Info. Null or an empty text removes one.</summary>
    public sealed class BookProperties
    {
        private readonly SpreadsheetDocument _document;

        internal BookProperties(SpreadsheetDocument document) => _document = document;

        public string? Title { get => _document.PackageProperties.Title; set => _document.PackageProperties.Title = value; }
        public string? Subject { get => _document.PackageProperties.Subject; set => _document.PackageProperties.Subject = value; }
        public string? Author { get => _document.PackageProperties.Creator; set => _document.PackageProperties.Creator = value; }
        public string? LastModifiedBy { get => _document.PackageProperties.LastModifiedBy; set => _document.PackageProperties.LastModifiedBy = value; }
        public string? Keywords { get => _document.PackageProperties.Keywords; set => _document.PackageProperties.Keywords = value; }
        public string? Category { get => _document.PackageProperties.Category; set => _document.PackageProperties.Category = value; }
        public string? Comments { get => _document.PackageProperties.Description; set => _document.PackageProperties.Description = value; }
        public DateTime? Created { get => _document.PackageProperties.Created; set => _document.PackageProperties.Created = value; }
        public DateTime? Modified { get => _document.PackageProperties.Modified; set => _document.PackageProperties.Modified = value; }

        public string? Company
        {
            get => Extended?.Company?.Text;
            set => Writable.Company = string.IsNullOrEmpty(value) ? null : new E.Company(value);
        }

        public string? Manager
        {
            get => Extended?.Manager?.Text;
            set => Writable.Manager = string.IsNullOrEmpty(value) ? null : new E.Manager(value);
        }

        private E.Properties? Extended => _document.ExtendedFilePropertiesPart?.Properties;

        private E.Properties Writable => (_document.ExtendedFilePropertiesPart ?? _document.AddExtendedFilePropertiesPart()).Properties ??= new E.Properties();
    }
}
