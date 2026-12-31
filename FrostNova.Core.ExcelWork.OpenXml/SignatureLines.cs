using FrostNova.Core.ExcelWork.Internal;
using FrostNova.Core.ExcelWork.Internal.Signing;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>What a signature line says before it is signed.</summary>
    public sealed record SignatureLineOptions
    {
        /// <summary>Who should sign. It stands below the line.</summary>
        public string SignerName { get; init; } = "";

        public string SignerTitle { get; init; } = "";

        public string SignerEmail { get; init; } = "";

        /// <summary>What Excel tells the signer when they sign.</summary>
        public string Instructions { get; init; } = "";

        /// <summary>Whether Excel lets the signer enter a purpose.</summary>
        public bool AllowsComments { get; init; } = true;

        /// <summary>Whether the signed line shows the date.</summary>
        public bool ShowsDate { get; init; } = true;
    }

    /// <summary>A line on a sheet to sign on. Excel asks for a certificate when the user double-clicks it.</summary>
    public sealed class SignatureLine
    {
        private readonly SheetContext _sheet;

        internal SignatureLine(SheetContext sheet, SignatureLineStore.Entry entry) => (_sheet, Id, Options, Cell) = (sheet, entry.Id, entry.Options, new Range(sheet, entry.Row, entry.Column, entry.Row, entry.Column));

        /// <summary>For <see cref="SignatureOptions.Line"/>, to sign on this line.</summary>
        public Guid Id { get; }

        public SignatureLineOptions Options { get; }

        /// <summary>The cell with the upper left corner.</summary>
        public Range Cell { get; }

        public void Remove() => SignatureLineStore.Remove(_sheet, Id);
    }

    public partial class Sheet
    {
        /// <summary>All signature lines of the sheet, signed or not.</summary>
        public IReadOnlyList<SignatureLine> GetSignatureLines() => SignatureLineStore.All(_sheet).Select(e => new SignatureLine(_sheet, e)).ToList();
    }

    public partial class Range
    {
        /// <summary>
        /// Add a signature line at the upper left cell. Save the workbook, then sign it with
        /// <see cref="ExcelSignatures.Sign(string, System.Security.Cryptography.X509Certificates.X509Certificate2, SignatureOptions?, string)"/> or in Excel.
        /// </summary>
        /// <param name="width">In pixels, as for other drawings.</param>
        /// <param name="height">In pixels, as for other drawings.</param>
        public SignatureLine AddSignatureLine(SignatureLineOptions? options = null, int width = 256, int height = 128)
        {
            if (width < 1) throw new ArgumentOutOfRangeException(nameof(width));
            if (height < 1) throw new ArgumentOutOfRangeException(nameof(height));
            return new SignatureLine(_sheet, SignatureLineStore.Add(_sheet, Row, Column, width, height, options ?? new SignatureLineOptions()));
        }
    }
}
