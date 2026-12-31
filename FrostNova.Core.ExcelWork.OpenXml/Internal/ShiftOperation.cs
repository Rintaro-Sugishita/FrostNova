namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Describes inserting or deleting rows (or columns) and maps coordinates across it.
    /// The band limits a "shift cells" operation to some columns (or rows); a full band moves entire rows or columns.
    /// </summary>
    internal sealed record ShiftOperation(bool IsRow, int At, int Count, bool IsInsert, int BandFrom, int BandTo)
    {
        public static ShiftOperation Rows(int at, int count, bool insert) => new(true, at, count, insert, 1, ExcelOperator.MAX_COLUMN);
        public static ShiftOperation Columns(int at, int count, bool insert) => new(false, at, count, insert, 1, ExcelOperator.MAX_ROW_COUNT);

        private int Max => IsRow ? ExcelOperator.MAX_ROW_COUNT : ExcelOperator.MAX_COLUMN;
        public bool IsFullBand => BandFrom == 1 && BandTo == (IsRow ? ExcelOperator.MAX_COLUMN : ExcelOperator.MAX_ROW_COUNT);
        public int LastDeleted => At + Count - 1;

        public (int from, int to) Along(CellArea a) => IsRow ? (a.Row1, a.Row2) : (a.Column1, a.Column2);
        public (int from, int to) Across(CellArea a) => IsRow ? (a.Column1, a.Column2) : (a.Row1, a.Row2);

        private CellArea With(CellArea a, int from, int to)
            => IsRow ? a with { Row1 = from, Row2 = to } : a with { Column1 = from, Column2 = to };

        private CellArea WithAcross(CellArea a, int from, int to)
            => IsRow ? a with { Column1 = from, Column2 = to } : a with { Row1 = from, Row2 = to };

        public bool InBand(CellArea a)
        {
            var (from, to) = Across(a);
            return from >= BandFrom && to <= BandTo;
        }

        /// <summary>Map an index span; null when it is deleted entirely.</summary>
        public (int from, int to)? MapSpan(int from, int to)
        {
            // A whole row/column span has nowhere to grow and nothing to lose.
            if (from == 1 && to == Max) return (from, to);
            if (IsInsert)
            {
                if (from >= At) from += Count;
                if (to >= At) to += Count;
                return from > Max ? null : (from, Math.Min(to, Max));
            }
            if (from >= At && to <= LastDeleted) return null;
            if (from > LastDeleted) from -= Count;
            else if (from >= At) from = At;
            if (to > LastDeleted) to -= Count;
            else if (to >= At) to = At - 1;
            return (from, to);
        }

        /// <summary>Map a reference. Areas that stick out of the band stay where they are, as in Excel.</summary>
        public CellArea? Map(CellArea a)
        {
            if (!InBand(a)) return a;
            var (from, to) = Along(a);
            return MapSpan(from, to) is { } m ? With(a, m.from, m.to) : null;
        }

        /// <summary>Map a formatting area, splitting it when only a part lies in the band.</summary>
        public IEnumerable<CellArea> MapSplit(CellArea a)
        {
            var (from, to) = Across(a);
            int inFrom = Math.Max(from, BandFrom), inTo = Math.Min(to, BandTo);
            if (inFrom > inTo || Along(a).to < At) { yield return a; yield break; }
            if (from < inFrom) yield return WithAcross(a, from, inFrom - 1);
            if (Map(WithAcross(a, inFrom, inTo)) is { } mapped) yield return mapped;
            if (to > inTo) yield return WithAcross(a, inTo + 1, to);
        }

        /// <summary>True when the operation would tear an indivisible area apart (part moves, part stays).</summary>
        public bool Tears(CellArea a)
        {
            var (from, to) = Across(a);
            return Along(a).to >= At && from <= BandTo && to >= BandFrom && !InBand(a);
        }

        /// <summary>True when cells are inserted into, or deleted from, the inside of an area that survives.</summary>
        public bool CutsInto(CellArea a)
        {
            if (!InBand(a)) return false;
            var (from, to) = Along(a);
            if (IsInsert) return from < At && At <= to;
            return MapSpan(from, to) is { } m && m.to - m.from != to - from;
        }

        /// <summary>Map a break that sits after the given index; null when that row or column is deleted.</summary>
        public int? MapIndex(int index) => MapSpan(index, index)?.from;

        /// <summary>
        /// Map a drawing's start and end (1-based index, offset into it).
        /// A drawing whose cells are all deleted keeps its size and moves to the deletion point, so it is never lost.
        /// </summary>
        public (int from, long fromOffset, int to, long toOffset) MapAnchor(int from, long fromOffset, int to, long toOffset, bool resizes)
        {
            int span = to - from;
            // An end at offset 0 lies on the border above/left of its cell.
            int lastCovered = toOffset == 0 && to > from ? to - 1 : to;
            if (IsInsert)
            {
                if (from >= At) return (from + Count, fromOffset, to + Count, toOffset);
                return resizes && lastCovered >= At ? (from, fromOffset, to + Count, toOffset) : (from, fromOffset, to, toOffset);
            }

            int newFrom = from > LastDeleted ? from - Count : from >= At ? At : from;
            long newFromOffset = from >= At && from <= LastDeleted ? 0 : fromOffset;
            if (!resizes || (from >= At && lastCovered <= LastDeleted)) return (newFrom, newFromOffset, newFrom + span, toOffset);
            int newTo = to > LastDeleted ? to - Count : to >= At ? At : to;
            long newToOffset = to >= At && to <= LastDeleted ? 0 : toOffset;
            return (newFrom, newFromOffset, newTo, newToOffset);
        }
    }
}
