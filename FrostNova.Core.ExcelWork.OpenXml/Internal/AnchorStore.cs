using System.Globalization;
using DocumentFormat.OpenXml;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// The places of the drawings of a sheet, in EMU. A file states most of them as two cells even when a drawing does not
    /// follow the cells, so those have to be written anew whenever rows or columns change their size.
    /// </summary>
    internal sealed class AnchorStore(SheetContext sheet)
    {
        public const int EmuPerPixel = 9525;

        private sealed record Kept(X.TwoCellAnchor Anchor, bool IsFixed, long X, long Y, long Width, long Height);

        private List<Kept>? _kept;

        private static long Number(OpenXmlLeafTextElement? e) => long.TryParse(e?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : 0;

        private long Size(bool isRow, int position) => (long)(isRow ? sheet.RowPixels(position) : sheet.ColumnPixels(position)) * EmuPerPixel;

        private static int Last(bool isRow) => isRow ? ExcelOperator.MAX_ROW_COUNT : ExcelOperator.MAX_COLUMN;

        /// <summary>The distance from a 0-based cell to a place in the same or a later one.</summary>
        private long Distance(bool isRow, int fromCell, long fromOffset, int toCell, long toOffset)
        {
            long sum = 0;
            for (int i = fromCell; i < toCell; i++) sum += Size(isRow, i + 1);
            // An offset never reaches beyond its cell.
            return sum + Math.Min(toOffset, Size(isRow, toCell + 1)) - Math.Min(fromOffset, Size(isRow, fromCell + 1));
        }

        /// <summary>The 0-based cell and the offset in it that are a distance away from another place.</summary>
        private (int cell, long offset) Walk(bool isRow, int cell, long offset, long distance)
        {
            long rest = Math.Min(offset, Size(isRow, cell + 1)) + distance;
            while (cell < Last(isRow) - 1 && Size(isRow, cell + 1) is var size && rest >= size)
            {
                rest -= size;
                cell++;
            }
            return (cell, Math.Clamp(rest, 0, Size(isRow, cell + 1)));
        }

        private static (int column, long x, int row, long y) Read(X.MarkerType marker)
            => ((int)Number(marker.ColumnId), Number(marker.ColumnOffset), (int)Number(marker.RowId), Number(marker.RowOffset));

        private static void Write(X.MarkerType marker, (int cell, long offset) column, (int cell, long offset) row)
        {
            (marker.ColumnId, marker.ColumnOffset) = (new X.ColumnId(Text(column.cell)), new X.ColumnOffset(Text(column.offset)));
            (marker.RowId, marker.RowOffset) = (new X.RowId(Text(row.cell)), new X.RowOffset(Text(row.offset)));
        }

        private static string Text(long number) => number.ToString(CultureInfo.InvariantCulture);

        /// <summary>The top-left corner as a 0-based cell and an offset.</summary>
        public (int column, long x, int row, long y) TopLeft(OpenXmlCompositeElement anchor)
        {
            if (anchor.GetFirstChild<X.FromMarker>() is { } from) return Read(from);
            var position = anchor.GetFirstChild<X.Position>();
            var (column, x) = Walk(false, 0, 0, position?.X?.Value ?? 0);
            var (row, y) = Walk(true, 0, 0, position?.Y?.Value ?? 0);
            return (column, x, row, y);
        }

        /// <summary>The distance of the top-left corner from the start of the sheet.</summary>
        public (long x, long y) Position(OpenXmlCompositeElement anchor)
        {
            var from = TopLeft(anchor);
            return (Distance(false, 0, 0, from.column, from.x), Distance(true, 0, 0, from.row, from.y));
        }

        public (long width, long height) SizeOf(OpenXmlCompositeElement anchor)
        {
            if (anchor.GetFirstChild<X.ToMarker>() is not { } to) return anchor.GetFirstChild<X.Extent>() is { } extent ? (extent.Cx?.Value ?? 0, extent.Cy?.Value ?? 0) : (0, 0);
            var (a, b) = (TopLeft(anchor), Read(to));
            return (Distance(false, a.column, a.x, b.column, b.x), Distance(true, a.row, a.y, b.row, b.y));
        }

        /// <summary>The bottom-right corner. An offset of 0 is the border between the cell and the one before it.</summary>
        public (int column, long x, int row, long y) BottomRight(OpenXmlCompositeElement anchor)
        {
            if (anchor.GetFirstChild<X.ToMarker>() is { } to) return Read(to);
            var from = TopLeft(anchor);
            var (width, height) = SizeOf(anchor);
            var (column, x) = Walk(false, from.column, from.x, width);
            var (row, y) = Walk(true, from.row, from.y, height);
            return (column, x, row, y);
        }

        /// <summary>Move the far corner so that the drawing has a size.</summary>
        public void Resize(OpenXmlCompositeElement anchor, long width, long height)
        {
            if (anchor.GetFirstChild<X.ToMarker>() is not { } to)
            {
                var extent = anchor.GetFirstChild<X.Extent>()!;
                (extent.Cx, extent.Cy) = (width, height);
            }
            else if (SizeOf(anchor) != (width, height))
            {
                var from = TopLeft(anchor);
                Write(to, Walk(false, from.column, from.x, width), Walk(true, from.row, from.y, height));
            }
        }

        public void CheckMargin(CellArea area, DrawingMargin margin)
        {
            if (margin == default) return;
            if (Math.Min(Math.Min(margin.Left, margin.Right), Math.Min(margin.Top, margin.Bottom)) < 0) throw new ArgumentOutOfRangeException(nameof(margin), "The margin must not be negative.");
            Check(false, area.Column1, area.Column2, margin.Left, margin.Right);
            Check(true, area.Row1, area.Row2, margin.Top, margin.Bottom);

            void Check(bool isRow, int first, int last, long before, long after)
            {
                long size = Distance(isRow, first - 1, 0, last - 1, long.MaxValue);
                if (before + after > 0 && (before + after) * EmuPerPixel >= size)
                {
                    throw new ArgumentException($"The margin leaves no room: {area} is only {size / EmuPerPixel} pixels {(isRow ? "high" : "wide")}.", nameof(margin));
                }
            }
        }

        /// <summary>Stretch a drawing between two cells over an area, leaving a margin that was checked before.</summary>
        public void Cover(OpenXmlCompositeElement anchor, CellArea area, DrawingMargin margin)
        {
            (int, long) Start(bool isRow, int first, long space) => Walk(isRow, first - 1, 0, space * EmuPerPixel);
            // The last row and column of a sheet have no cell after them.
            (int, long) End(bool isRow, int first, int last, long space)
                => space > 0 ? Walk(isRow, first - 1, 0, Distance(isRow, first - 1, 0, last - 1, long.MaxValue) - space * EmuPerPixel)
                : last < Last(isRow) ? (last, 0)
                : (last - 1, Size(isRow, last));
            Write(anchor.GetFirstChild<X.FromMarker>()!,
                margin.Left > 0 ? Start(false, area.Column1, margin.Left) : (area.Column1 - 1, 0),
                margin.Top > 0 ? Start(true, area.Row1, margin.Top) : (area.Row1 - 1, 0));
            Write(anchor.GetFirstChild<X.ToMarker>()!,
                End(false, area.Column1, area.Column2, margin.Right),
                End(true, area.Row1, area.Row2, margin.Bottom));
        }

        /// <summary>State the place of a drawing in another way, without moving it.</summary>
        public OpenXmlCompositeElement Convert(OpenXmlCompositeElement old, bool toTwoCells)
        {
            var from = TopLeft(old);
            var (width, height) = SizeOf(old);
            var start = new X.FromMarker();
            Write(start, (from.column, from.x), (from.row, from.y));
            OpenXmlCompositeElement anchor;
            if (toTwoCells)
            {
                var end = new X.ToMarker();
                Write(end, Walk(false, from.column, from.x, width), Walk(true, from.row, from.y, height));
                anchor = new X.TwoCellAnchor(start, end);
            }
            else anchor = new X.OneCellAnchor(start, new X.Extent { Cx = width, Cy = height });
            foreach (var child in old.ChildElements.Where(c => c is not (X.FromMarker or X.ToMarker or X.Position or X.Extent)).ToList())
            {
                child.Remove();
                anchor.AppendChild(child);
            }
            old.InsertAfterSelf(anchor);
            old.Remove();
            return anchor;
        }

        /// <summary>The anchor of a drawing that is given with an alternative for other programs, as form controls are.</summary>
        public static OpenXmlElement Unwrap(OpenXmlElement anchor)
            => anchor is AlternateContent ? anchor.GetFirstChild<AlternateContentChoice>()?.ChildElements.FirstOrDefault(e => e is X.TwoCellAnchor or X.OneCellAnchor or X.AbsoluteAnchor) ?? anchor : anchor;

        /// <summary>Call before rows or columns change their size or place.</summary>
        public void Remember()
        {
            if (_kept != null) return;
            _kept = new List<Kept>();
            foreach (var anchor in sheet.Part.DrawingsPart?.WorksheetDrawing?.ChildElements.Select(Unwrap).OfType<X.TwoCellAnchor>() ?? [])
            {
                var behavior = anchor.EditAs?.InnerText;
                if (behavior is not ("oneCell" or "absolute") || anchor.FromMarker == null || anchor.ToMarker == null) continue;
                var (from, (width, height)) = (TopLeft(anchor), SizeOf(anchor));
                bool isFixed = behavior == "absolute";
                _kept.Add(new Kept(anchor, isFixed, isFixed ? Distance(false, 0, 0, from.column, from.x) : 0, isFixed ? Distance(true, 0, 0, from.row, from.y) : 0, width, height));
            }
        }

        /// <summary>Give drawings that do not follow the cells their old size, and fixed ones their old place.</summary>
        public void Settle()
        {
            if (_kept is not { } all) return;
            _kept = null;
            foreach (var kept in all)
            {
                if (kept.Anchor.Parent == null) continue;
                if (kept.IsFixed)
                {
                    var from = TopLeft(kept.Anchor);
                    if ((Distance(false, 0, 0, from.column, from.x), Distance(true, 0, 0, from.row, from.y)) != (kept.X, kept.Y))
                    {
                        Write(kept.Anchor.FromMarker!, Walk(false, 0, 0, kept.X), Walk(true, 0, 0, kept.Y));
                    }
                }
                Resize(kept.Anchor, kept.Width, kept.Height);
            }
        }
    }
}
