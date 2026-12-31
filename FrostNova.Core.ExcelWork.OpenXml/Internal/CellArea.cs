namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>A rectangle of cells with 1-based inclusive bounds.</summary>
    internal readonly record struct CellArea(int Row1, int Column1, int Row2, int Column2)
    {
        public bool IsSingleCell => Row1 == Row2 && Column1 == Column2;

        public bool Intersects(CellArea o)
            => Row1 <= o.Row2 && o.Row1 <= Row2 && Column1 <= o.Column2 && o.Column1 <= Column2;

        public bool Contains(CellArea o)
            => Row1 <= o.Row1 && o.Row2 <= Row2 && Column1 <= o.Column1 && o.Column2 <= Column2;

        /// <summary>The parts of this area that lie outside <paramref name="hole"/>.</summary>
        public IEnumerable<CellArea> Subtract(CellArea hole)
        {
            if (!Intersects(hole)) { yield return this; yield break; }
            if (Row1 < hole.Row1) yield return this with { Row2 = hole.Row1 - 1 };
            if (Row2 > hole.Row2) yield return this with { Row1 = hole.Row2 + 1 };
            int top = Math.Max(Row1, hole.Row1), bottom = Math.Min(Row2, hole.Row2);
            if (Column1 < hole.Column1) yield return new CellArea(top, Column1, bottom, hole.Column1 - 1);
            if (Column2 > hole.Column2) yield return new CellArea(top, hole.Column2 + 1, bottom, Column2);
        }

        /// <summary>Parses "A1", "A1:B2", "A:B" or "1:2"; "$" markers are ignored.</summary>
        public static bool TryParse(string? text, out CellArea area)
        {
            area = default;
            if (string.IsNullOrEmpty(text) || !FormulaRef.TryParse(text, out var reference)) return false;
            area = reference.Area;
            return true;
        }

        public static CellArea Parse(string text)
            => TryParse(text, out var area) ? area : throw new FormatException($"'{text}' is not a cell reference.");

        public override string ToString()
        {
            string first = ExcelFunctions.GetColumnName(Column1) + Row1;
            return IsSingleCell ? first : first + ":" + ExcelFunctions.GetColumnName(Column2) + Row2;
        }
    }

    /// <summary>A reference as written in a formula: an area plus its notation and "$" markers.</summary>
    internal readonly record struct FormulaRef(CellArea Area, FormulaRef.Notation Kind, bool AbsRow1, bool AbsCol1, bool AbsRow2, bool AbsCol2)
    {
        internal enum Notation { Cell, Range, Columns, Rows }

        /// <summary>One side of a reference; a missing row or column is 0.</summary>
        private readonly record struct Corner(int Row, int Column, bool AbsRow, bool AbsColumn);

        private static bool TryCorner(ReadOnlySpan<char> s, out Corner corner)
        {
            corner = default;
            int i = 0, column = 0, row = 0;
            bool absColumn = false, absRow = false;
            if (i < s.Length && s[i] == '$') { absColumn = true; i++; }
            int start = i;
            while (i < s.Length && char.IsAsciiLetter(s[i]))
            {
                if (i - start == 3) return false;
                column = column * 26 + (char.ToUpperInvariant(s[i++]) - 'A' + 1);
            }
            if (column == 0) { absRow = absColumn; absColumn = false; }
            else if (i < s.Length && s[i] == '$') { absRow = true; i++; if (i == s.Length) return false; }

            start = i;
            while (i < s.Length && char.IsAsciiDigit(s[i]))
            {
                if (i - start == 7) return false;
                row = row * 10 + (s[i++] - '0');
            }
            if (i != s.Length || (i > start && (row == 0 || s[start] == '0'))) return false;
            if (row == 0 && column == 0) return false;
            if (row > ExcelOperator.MAX_ROW_COUNT || column > ExcelOperator.MAX_COLUMN) return false;
            corner = new Corner(row, column, absRow, absColumn);
            return true;
        }

        public static bool TryParse(ReadOnlySpan<char> text, out FormulaRef reference)
        {
            reference = default;
            int colon = text.IndexOf(':');
            if (!TryCorner(colon < 0 ? text : text[..colon], out var a)) return false;
            if (colon < 0)
            {
                if (a.Row == 0 || a.Column == 0) return false;
                reference = new FormulaRef(new CellArea(a.Row, a.Column, a.Row, a.Column), Notation.Cell, a.AbsRow, a.AbsColumn, a.AbsRow, a.AbsColumn);
                return true;
            }
            if (!TryCorner(text[(colon + 1)..], out var b)) return false;
            if ((a.Row == 0) != (b.Row == 0) || (a.Column == 0) != (b.Column == 0)) return false;

            var kind = a.Row == 0 ? Notation.Columns : a.Column == 0 ? Notation.Rows : Notation.Range;
            if (kind == Notation.Columns) { a = a with { Row = 1 }; b = b with { Row = ExcelOperator.MAX_ROW_COUNT }; }
            if (kind == Notation.Rows) { a = a with { Column = 1 }; b = b with { Column = ExcelOperator.MAX_COLUMN }; }

            // Normalize reversed corners; each "$" stays with the coordinate it was written on.
            if (a.Row > b.Row) (a, b) = (a with { Row = b.Row, AbsRow = b.AbsRow }, b with { Row = a.Row, AbsRow = a.AbsRow });
            if (a.Column > b.Column) (a, b) = (a with { Column = b.Column, AbsColumn = b.AbsColumn }, b with { Column = a.Column, AbsColumn = a.AbsColumn });
            reference = new FormulaRef(new CellArea(a.Row, a.Column, b.Row, b.Column), kind, a.AbsRow, a.AbsColumn, b.AbsRow, b.AbsColumn);
            return true;
        }

        public override string ToString()
        {
            string Col(int c, bool abs) => (abs ? "$" : "") + ExcelFunctions.GetColumnName(c);
            string Row(int r, bool abs) => (abs ? "$" : "") + r;
            return Kind switch
            {
                Notation.Cell => Col(Area.Column1, AbsCol1) + Row(Area.Row1, AbsRow1),
                Notation.Columns => Col(Area.Column1, AbsCol1) + ":" + Col(Area.Column2, AbsCol2),
                Notation.Rows => Row(Area.Row1, AbsRow1) + ":" + Row(Area.Row2, AbsRow2),
                _ => Col(Area.Column1, AbsCol1) + Row(Area.Row1, AbsRow1) + ":" + Col(Area.Column2, AbsCol2) + Row(Area.Row2, AbsRow2),
            };
        }
    }
}
