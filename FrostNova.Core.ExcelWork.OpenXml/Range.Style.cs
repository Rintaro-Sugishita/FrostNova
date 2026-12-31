using System.Drawing;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    public partial class Range
    {
        /// <summary>How the first cell is formatted. To change a format, use the Set methods.</summary>
        public CellStyle Style => _sheet.Book.Styles.Read(_sheet.StyleAt(Row, Column));

        /// <summary>
        /// The first cell's value as Excel displays it with its number format, such as "2026/12/25" or "1,234". It can
        /// differ from Excel for rare formats, and does not turn to #### when the column is too narrow.
        /// </summary>
        public string Text => _sheet.Current(Row, Column).Peek(Row, Column) is { } cell ? _sheet.TextOf(cell, Style.Format) : "";

        public void SetItalic(bool italic) => ApplyStyle(new StyleChange { Italic = italic });

        public void SetUnderline(UnderlineStyle underline) => ApplyStyle(underline == UnderlineStyle.Double ? new StyleChange { DoubleUnderline = true } : new StyleChange { Underline = underline != UnderlineStyle.None });

        public void SetUnderline(bool underline) => SetUnderline(underline ? UnderlineStyle.Single : UnderlineStyle.None);

        public void SetStrikethrough(bool strikethrough) => ApplyStyle(new StyleChange { Strike = strikethrough });

        /// <summary>Show the whole text raised or lowered. For parts of a text see <see cref="SetRichText"/>.</summary>
        public void SetFontPosition(FontPosition position) => ApplyStyle(new StyleChange { Position = position });

        /// <summary>Wrap text at the cell's width. The row height does not change; see <see cref="Sheet.AutoFitRow()"/>.</summary>
        public void SetWrapText(bool wrap) => ApplyStyle(new StyleChange { Wrap = wrap });

        public void SetShrinkToFit(bool shrink) => ApplyStyle(new StyleChange { Shrink = shrink });

        /// <summary>Indent the text by a number of steps. Excel only shows it with left, right or distributed alignment.</summary>
        public void SetIndent(int indent)
        {
            if (indent is < 0 or > 250) throw new ArgumentOutOfRangeException(nameof(indent), indent, "The indent must be from 0 to 250.");
            ApplyStyle(new StyleChange { Indent = indent });
        }

        /// <summary>Turn the text, in degrees from -90 (downwards) to 90 (upwards).</summary>
        public void SetRotation(int degrees)
        {
            if (degrees is < -90 or > 90) throw new ArgumentOutOfRangeException(nameof(degrees), degrees, "The angle must be from -90 to 90.");
            ApplyStyle(new StyleChange { Rotation = (uint)(degrees < 0 ? 90 - degrees : degrees) });
        }

        /// <summary>Stack the characters from top to bottom.</summary>
        public void SetVerticalText(bool vertical) => ApplyStyle(new StyleChange { Rotation = vertical ? 255u : 0 });

        /// <summary>Remove the background color.</summary>
        public void ClearBackground() => ApplyStyle(new StyleChange { ClearFill = true });

        /// <summary>Draw lines across the cells, or remove them with <see cref="DiagonalBorder.None"/>.</summary>
        public void DrawDiagonal(Color color, DiagonalBorder diagonal = DiagonalBorder.Up, BorderStyle style = BorderStyle.Thin)
            => ApplyStyle(new StyleChange { Diagonal = diagonal, BorderColor = color, BorderStyle = style });

        /// <summary>Draw a frame around the range as a whole, leaving the lines inside as they are.</summary>
        public void DrawOutline(Color color, BorderStyle style = BorderStyle.Thin)
        {
            void Side(int row1, int column1, int row2, int column2, BorderPosition side) => new Range(_sheet, row1, column1, row2, column2).DrawBorder(color, side, style);
            Side(Row, Column, Row, ToColumn, BorderPosition.Top);
            Side(ToRow, Column, ToRow, ToColumn, BorderPosition.Bottom);
            Side(Row, Column, ToRow, Column, BorderPosition.Left);
            Side(Row, ToColumn, ToRow, ToColumn, BorderPosition.Right);
        }

        /// <summary>
        /// Whether the cells can be edited while the sheet is protected. All cells are locked by default, and it has no
        /// effect until <see cref="Sheet.Protect"/>.
        /// </summary>
        public void SetLocked(bool locked) => ApplyStyle(new StyleChange { Locked = locked });

        /// <summary>Hide the formulas while the sheet is protected.</summary>
        public void SetFormulaHidden(bool hidden) => ApplyStyle(new StyleChange { FormulaHidden = hidden });

        /// <summary>Remove all formatting, keeping the contents.</summary>
        public void ClearFormats()
        {
            foreach (var (_, _, cell) in _sheet.CellsIn(Area)) cell.StyleIndex = null;
            _sheet.ClearBandFormats(Area);
        }

        /// <summary>Remove values and formulas, keeping the formatting.</summary>
        public void ClearContents()
        {
            _sheet.Book.Touch();
            foreach (var (_, _, cell) in _sheet.CellsIn(Area)) _sheet.Clear(cell);
        }

        /// <summary>
        /// Copy only the formatting to the area starting at the top-left cell of <paramref name="destRange"/>. A larger
        /// destination is filled by repeating the pattern.
        /// </summary>
        public void CopyFormatTo(Range destRange)
        {
            if (destRange._sheet.Book != _sheet.Book) throw new NotSupportedException("Copying formats between workbooks is not supported.");
            var styles = new uint[RowCount, ColumnCount];
            foreach (var (row, column) in Positions()) styles[row - Row, column - Column] = _sheet.StyleAt(row, column);
            int rows = Math.Max(RowCount, destRange.RowCount), columns = Math.Max(ColumnCount, destRange.ColumnCount);
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    uint style = styles[r % RowCount, c % ColumnCount];
                    if (style == 0 && destRange._sheet.StyleAt(destRange.Row + r, destRange.Column + c) == 0) continue;
                    destRange._sheet.GetOrCreateCell(destRange.Row + r, destRange.Column + c).StyleIndex = style == 0 ? null : style;
                }
            }
        }

        /// <summary>Copy values and the results of formulas, but no formulas and no formatting.</summary>
        public void CopyValuesTo(Range destRange)
        {
            var values = new object?[RowCount, ColumnCount];
            if (_sheet.Book.Mode != CalculationMode.Never) _sheet.Book.CalculateIfNeeded();
            foreach (var (row, column, cell) in _sheet.CellsIn(Area)) values[row - Row, column - Column] = cell.DataType?.Value == S.CellValues.Error ? null : _sheet.GetValue(row, column);
            for (int r = 0; r < RowCount; r++) for (int c = 0; c < ColumnCount; c++) destRange._sheet.SetValue(destRange.Row + r, destRange.Column + c, values[r, c]);
        }

        #region merge

        /// <summary>
        /// Merge the cells. Like in Excel only the first value is kept, in the top-left cell. Merged cells that lie within
        /// the range become part of it.
        /// </summary>
        public void Merge()
        {
            if (IsSingleCell) return;
            foreach (var table in _sheet.Part.TableDefinitionParts.Select(p => CellArea.Parse(p.Table!.Reference!.Value!)))
            {
                if (table.Intersects(Area)) throw new InvalidOperationException($"Cells of the table at {table} cannot be merged.");
            }
            foreach (var merge in Merges(_sheet).Select(m => CellArea.Parse(m.Reference!.Value!)))
            {
                if (merge.Intersects(Area) && !Area.Contains(merge)) throw new InvalidOperationException($"The range cuts through the merged cell at {merge}.");
            }
            _sheet.Book.Touch();
            var filled = _sheet.CellsIn(Area).Where(c => c.cell.CellFormula != null || c.cell.CellValue != null || c.cell.InlineString != null).ToList();
            if (filled.Count > 0 && (filled[0].row, filled[0].column) != (Row, Column))
            {
                var first = new Range(_sheet, filled[0].row, filled[0].column, filled[0].row, filled[0].column);
                uint style = _sheet.StyleAt(Row, Column);
                first.CopyToRange(new Range(_sheet, Row, Column, Row, Column));
                _sheet.GetOrCreateCell(Row, Column).StyleIndex = style == 0 ? null : style;
            }
            foreach (var (row, column, cell) in filled) if ((row, column) != (Row, Column)) _sheet.Clear(cell);
            Unmerge();
            var list = _sheet.Xml.GetFirstChild<S.MergeCells>() ?? _sheet.AddElement(new S.MergeCells());
            list.AppendChild(new S.MergeCell { Reference = Address });
            list.Count = (uint)list.ChildElements.Count;
        }

        /// <summary>Split all merged cells the range touches.</summary>
        public void Unmerge()
        {
            foreach (var merge in Merges(_sheet).Where(m => CellArea.Parse(m.Reference!.Value!).Intersects(Area)).ToList()) merge.Remove();
            if (_sheet.Xml.GetFirstChild<S.MergeCells>() is not { } list) return;
            if (list.HasChildren) list.Count = (uint)list.ChildElements.Count; else list.Remove();
        }

        /// <summary>The merged cell the first cell belongs to, or null.</summary>
        public Range? MergedRange
        {
            get
            {
                var cell = new CellArea(Row, Column, Row, Column);
                foreach (var merge in Merges(_sheet)) if (CellArea.Parse(merge.Reference!.Value!) is var area && area.Contains(cell)) return new Range(_sheet, area.Row1, area.Column1, area.Row2, area.Column2);
                return null;
            }
        }

        public bool IsMerged => MergedRange != null;

        #endregion
    }
}
