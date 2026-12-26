using System.Drawing;

namespace FrostNova.Core.ExcelWork
{
    public enum UnderlineStyle { None, Single, Double }

    public enum FontPosition { Normal, Superscript, Subscript }

    /// <summary>Lines across a cell. Up runs from the bottom left to the top right.</summary>
    [Flags]
    public enum DiagonalBorder { None = 0, Up = 1, Down = 2, Both = 3 }

    /// <summary>One side of a cell's border; the style is None when there is no line.</summary>
    public readonly record struct BorderLine(BorderStyle Style, Color Color);

    /// <summary>
    /// How a cell is formatted. Colors of the workbook's theme are given as the color they show; null means automatic
    /// (black text, no background). Conditional formats are not included.
    /// </summary>
    public sealed record CellStyle
    {
        public string FontFamily { get; init; } = "";
        public double FontSize { get; init; }
        public bool IsBold { get; init; }
        public bool IsItalic { get; init; }
        public bool IsStrikethrough { get; init; }
        public UnderlineStyle Underline { get; init; }
        public FontPosition FontPosition { get; init; }
        public Color? Foreground { get; init; }
        public Color? Background { get; init; }
        public HorizontalAlignment HorizontalAlignment { get; init; }
        public VerticalAlignment VerticalAlignment { get; init; }
        public bool IsWrapped { get; init; }
        public bool IsShrunkToFit { get; init; }
        public int Indent { get; init; }

        /// <summary>The angle in degrees, from -90 (downwards) to 90 (upwards).</summary>
        public int Rotation { get; init; }

        /// <summary>Whether the characters are stacked from top to bottom.</summary>
        public bool IsVerticalText { get; init; }

        /// <summary>The number format; "General" when the cell has none.</summary>
        public string Format { get; init; } = "General";
        public bool IsLocked { get; init; }
        public bool IsFormulaHidden { get; init; }
        public BorderLine LeftBorder { get; init; }
        public BorderLine RightBorder { get; init; }
        public BorderLine TopBorder { get; init; }
        public BorderLine BottomBorder { get; init; }
        public BorderLine DiagonalBorder { get; init; }
        public DiagonalBorder Diagonal { get; init; }
    }
}
