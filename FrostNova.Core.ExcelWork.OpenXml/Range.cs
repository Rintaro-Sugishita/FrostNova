using System.Data;
using System.Drawing;
using DocumentFormat.OpenXml;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>A rectangular cell range (1-based, inclusive bounds).</summary>
    public partial class Range : IDisposable
    {
        private readonly SheetContext _sheet;

        internal CellArea Area { get; }

        internal Range(SheetContext sheet, int fromRow, int fromColumn, int toRow, int toColumn)
        {
            _sheet = sheet;
            Area = new CellArea(Math.Min(fromRow, toRow), Math.Min(fromColumn, toColumn), Math.Max(fromRow, toRow), Math.Max(fromColumn, toColumn));
        }

        public void Dispose() { /* Ranges hold no resources; kept for API parity. */ }

        internal SheetContext SheetContext => _sheet;

        /// <summary>The absolute address with its sheet, as charts and rules refer to it.</summary>
        internal string QualifiedAddress
        {
            get
            {
                var kind = IsSingleCell ? FormulaRef.Notation.Cell : FormulaRef.Notation.Range;
                return FormulaRewriter.QuoteSheet(_sheet.Name) + "!" + new FormulaRef(Area, kind, true, true, true, true);
            }
        }

        #region basic properties

        /// <summary>The value of a single cell, or a 0-based matrix for a larger range.</summary>
        public object? Value
        {
            get
            {
                if (IsSingleCell) return _sheet.Current(Row, Column).GetValue(Row, Column);
                if (_sheet.Book.Mode == CalculationMode.Always) _sheet.Book.CalculateIfNeeded();
                var values = new object?[RowCount, ColumnCount];
                foreach (var (row, column, _) in _sheet.ReadCells(Area)) values[row - Row, column - Column] = _sheet.GetValue(row, column);
                return values;
            }
            set
            {
                if (value is object?[,] matrix)
                {
                    int rows = Math.Min(RowCount, matrix.GetLength(0)), columns = Math.Min(ColumnCount, matrix.GetLength(1));
                    _sheet.WriteRows(Row, Column, columns, Enumerable.Range(0, rows).Select(i => Enumerable.Range(0, columns).Select(j => matrix[i, j]).ToArray()));
                    return;
                }
                foreach (var (row, column) in Positions()) _sheet.SetValue(row, column, value);
            }
        }

        public int Row => Area.Row1;
        public int Column => Area.Column1;
        public int ToRow => Area.Row2;
        public int ToColumn => Area.Column2;
        public string Address => Area.ToString();
        public int RowCount => ToRow - Row + 1;
        public int ColumnCount => ToColumn - Column + 1;
        public bool IsSingleCell => Area.IsSingleCell;

        public double Height
        {
            get => _sheet.RowHeight(Row);
            set { for (int r = Row; r <= ToRow; r++) _sheet.SetRowHeight(r, value); }
        }

        public double Width
        {
            get => _sheet.ColumnWidth(Column);
            set { for (int c = Column; c <= ToColumn; c++) _sheet.SetColumnWidth(c, value); }
        }

        #endregion

        /// <summary>
        /// The formula of the first cell without "=", as Excel shows it, or an empty string. Setting it is the same as
        /// <see cref="SetFormula"/>.
        /// </summary>
        public string Formula
        {
            get => _sheet.FormulaOf(Row, Column) is { } text ? FormulaRewriter.RemoveFunctionPrefixes(FormulaRewriter.ShowSpills(text)) : "";
            set => SetFormula(value);
        }

        /// <summary>Whether the first cell holds a formula.</summary>
        public bool HasFormula => _sheet.FormulaOf(Row, Column) != null;

        /// <summary>The value of a single cell as a given type. See <see cref="Sheet.GetValue{T}(int, int)"/>.</summary>
        public T? GetValue<T>() => IsSingleCell ? _sheet.Current(Row, Column).GetValue<T>(Row, Column) : CellHelper.ConvertTo<T>(Value);

        /// <summary>
        /// Set an A1 formula. Every cell of the range gets the same text. Newer functions such as XLOOKUP are stored
        /// with the prefix Excel needs. Functions that return lists, such as FILTER, UNIQUE and SEQUENCE, and references
        /// like A1# fill as many cells as they need, as if typed into Excel; for other formulas there is
        /// <see cref="SetDynamicFormula"/>.
        /// </summary>
        public void SetFormula(string formula)
        {
            foreach (var (row, column) in Positions()) _sheet.SetFormula(row, column, formula);
        }

        /// <summary>
        /// Set an A1 formula the way current versions of Excel take it: calculated with whole ranges, it fills as many
        /// cells below and to the right as the result needs. A1:A9*2 gives nine results, and @A1:A9 only the one in line
        /// with the cell. If anything is in the way, the result is #SPILL!.
        /// </summary>
        public void SetDynamicFormula(string formula)
        {
            foreach (var (row, column) in Positions()) _sheet.SetFormula(row, column, formula, spills: true);
        }

        /// <summary>The cells filled by the formula of the first cell, or null if it has no formula that can fill others.</summary>
        public Range? SpillRange
        {
            get
            {
                if (_sheet.FindCell(Row, Column) is not { } cell || !SpillStore.IsDynamic(cell)) return null;
                _sheet.Book.CalculateIfNeeded();
                return CellArea.TryParse(cell.CellFormula!.Reference?.Value, out var area) ? new Range(_sheet, area.Row1, area.Column1, area.Row2, area.Column2) : null;
            }
        }

        /// <summary>Set a formula written with R1C1 cell references (whole-row and whole-column references are not converted).</summary>
        public void SetFormulaR1C1(string formula)
        {
            foreach (var (row, column) in Positions()) _sheet.SetFormula(row, column, FormulaRewriter.FromR1C1(formula, row, column));
        }

        public void Insert(InsertShiftType shiftType) => SheetShifter.Run(_sheet, shiftType switch
        {
            InsertShiftType.Down => new ShiftOperation(true, Row, RowCount, true, Column, ToColumn),
            InsertShiftType.Right => new ShiftOperation(false, Column, ColumnCount, true, Row, ToRow),
            InsertShiftType.EntireColumn => ShiftOperation.Columns(Column, ColumnCount, insert: true),
            _ => ShiftOperation.Rows(Row, RowCount, insert: true),
        });

        public void Delete(DeleteShiftType shiftType) => SheetShifter.Run(_sheet, shiftType switch
        {
            DeleteShiftType.Top => new ShiftOperation(true, Row, RowCount, false, Column, ToColumn),
            DeleteShiftType.Left => new ShiftOperation(false, Column, ColumnCount, false, Row, ToRow),
            DeleteShiftType.EntireColumn => ShiftOperation.Columns(Column, ColumnCount, insert: false),
            _ => ShiftOperation.Rows(Row, RowCount, insert: false),
        });

        /// <summary>
        /// Copy values, formulas (relative references follow), formats and merged cells to the area starting at the
        /// top-left cell of <paramref name="destRange"/>. Conditional formats and validations are not copied.
        /// </summary>
        public void CopyToRange(Range destRange)
        {
            var target = destRange._sheet;
            if (target.Book != _sheet.Book) throw new NotSupportedException("Copying between workbooks is not supported.");
            int rows = destRange.Row - Row, columns = destRange.Column - Column;
            var area = new CellArea(destRange.Row, destRange.Column, ToRow + rows, ToColumn + columns);
            if (area.Row2 > ExcelOperator.MAX_ROW_COUNT || area.Column2 > ExcelOperator.MAX_COLUMN) throw new ArgumentException("The copy does not fit on the sheet.", nameof(destRange));

            _sheet.Book.Touch();
            _sheet.Unshare();

            // Take a snapshot first: the two areas may overlap.
            var cells = _sheet.CellsIn(Area);
            var spills = cells.Where(c => SpillStore.IsDynamic(c.cell)).Select(c => CellArea.TryParse(c.cell.CellFormula!.Reference?.Value, out var a) ? a : default).ToList();
            var source = cells.Select(c => (c.row, c.column, cell: (S.Cell)c.cell.CloneNode(true), isSpilled: _sheet.Book.Spills.Cells.Contains(c.cell) && spills.Any(a => a.Contains(new CellArea(c.row, c.column, c.row, c.column))))).ToList();
            var merges = Merges(_sheet).Select(m => CellArea.Parse(m.Reference!.Value!)).Where(Area.Contains).ToList();

            foreach (var (_, _, cell) in target.CellsIn(area))
            {
                target.Clear(cell);
                cell.StyleIndex = null;
            }
            foreach (var (row, column, cell, isSpilled) in source)
            {
                var copy = target.GetOrCreateCell(row + rows, column + columns);
                copy.StyleIndex = cell.StyleIndex?.Value;
                if (isSpilled) continue; // the copy of the formula fills it
                copy.DataType = cell.DataType?.Value;
                copy.CellMetaIndex = cell.CellMetaIndex?.Value;
                foreach (var child in cell.ChildElements) copy.AppendChild(child.CloneNode(true));
                if (copy.CellFormula is not { } formula) continue;
                copy.CellValue = null; // the result of the original, not of the copy
                copy.DataType = null;
                if (formula.Text.Length > 0) formula.Text = FormulaRewriter.Translate(formula.Text, rows, columns);
                if (formula.Reference?.Value is { } reference)
                {
                    var a = CellArea.Parse(reference);
                    formula.Reference = SpillStore.IsDynamic(copy) ? copy.CellReference!.Value : new CellArea(a.Row1 + rows, a.Column1 + columns, a.Row2 + rows, a.Column2 + columns).ToString();
                }
                _sheet.Book.FormulasChanged = true;
            }

            foreach (var merge in Merges(target).Where(m => area.Contains(CellArea.Parse(m.Reference!.Value!))).ToList()) merge.Remove();
            foreach (var merge in merges)
            {
                var moved = new CellArea(merge.Row1 + rows, merge.Column1 + columns, merge.Row2 + rows, merge.Column2 + columns);
                // Overlapping merges would damage the file.
                if (Merges(target).Any(m => moved.Intersects(CellArea.Parse(m.Reference!.Value!)))) continue;
                var list = target.Xml.GetFirstChild<S.MergeCells>() ?? target.AddElement(new S.MergeCells());
                list.AppendChild(new S.MergeCell { Reference = moved.ToString() });
            }
            if (target.Xml.GetFirstChild<S.MergeCells>() is { } all)
            {
                if (all.HasChildren) all.Count = (uint)all.ChildElements.Count; else all.Remove();
            }
        }

        private static IEnumerable<S.MergeCell> Merges(SheetContext sheet)
            => sheet.Xml.GetFirstChild<S.MergeCells>()?.Elements<S.MergeCell>() ?? [];

        public RangeValue GetRangeValue() => new RangeValue(Value, Column, Row, this);

        #region style

        private void ApplyStyle(StyleChange change) => _sheet.ApplyStyle(Area, change);

        public void SetBackground(Color color) => ApplyStyle(new StyleChange { Fill = color });

        public void SetForeground(Color color) => ApplyStyle(new StyleChange { FontColor = color });

        public void SetFontFamily(string fontFamily) => ApplyStyle(new StyleChange { FontName = fontFamily });

        public void SetFontSize(float size) => ApplyStyle(new StyleChange { FontSize = size });

        /// <summary>Turn bold on or off, keeping the rest of the font.</summary>
        public void SetBold(bool bold) => ApplyStyle(new StyleChange { Bold = bold });

        public void DrawBorder(Color color, BorderPosition position = BorderPosition.All, BorderStyle style = BorderStyle.Thin)
            => ApplyStyle(new StyleChange { BorderSides = position, BorderStyle = style, BorderColor = color });

        public void ClearBorder(BorderPosition position = BorderPosition.All)
            => ApplyStyle(new StyleChange { BorderSides = position, BorderStyle = BorderStyle.None });

        public void SetHorizontalContentAlignment(HorizontalAlignment horizontalAlignment) => ApplyStyle(new StyleChange { Horizontal = horizontalAlignment });

        public void SetVerticalContentAlignment(VerticalAlignment verticalAlignment) => ApplyStyle(new StyleChange { Vertical = verticalAlignment });

        /// <summary>Set a number format of Excel, such as "#,##0". For the format strings of .NET see <see cref="SetFormat{T}"/>.</summary>
        public void SetFormat(string format) => ApplyStyle(new StyleChange { Format = format });

        /// <summary>
        /// Set the number format by a format string of .NET for values of a type, such as
        /// <c>SetFormat&lt;DateTime&gt;("yyyy/MM/dd HH:mm")</c> or <c>SetFormat&lt;decimal&gt;("N2")</c>. The type only says how the
        /// format is meant; the cells need not hold such values. See <see cref="ExcelFormat.FromDotNet{T}"/>.
        /// </summary>
        public void SetFormat<T>(string format, System.Globalization.CultureInfo? culture = null) => SetFormat(ExcelFormat.FromDotNet<T>(format, culture));

        #endregion

        /// <summary>Select the range and make its sheet the active one.</summary>
        public void Select()
        {
            _sheet.Book.Activate(_sheet);
            var view = _sheet.View;
            string cell = new CellArea(Row, Column, Row, Column).ToString();
            var pane = view.Pane?.ActivePane?.Value;
            var selection = view.Elements<S.Selection>().FirstOrDefault(s => pane == null || s.Pane?.Value == pane);
            if (selection == null)
            {
                selection = new S.Selection();
                if (pane != null) selection.Pane = pane;
                view.AddChild(selection);
            }
            selection.ActiveCell = cell;
            selection.ActiveCellId = null;
            selection.SequenceOfReferences = new ListValue<StringValue> { InnerText = Address };
        }

        public void SetTable(DataTable dt, bool isCreateColumn = true, int maxRow = ExcelOperator.MAX_ROW_COUNT)
        {
            var values = Value as object?[,];

            if (isCreateColumn)
            {
                dt.Clear();
                dt.Columns.Clear();
            }

            if (values == null) return;

            int columnLength = ColumnCount;
            int rowLength = RowCount;

            if (isCreateColumn)
            {
                for (int i = 0; i < columnLength; i++)
                {
                    var name = ExcelFunctions.GetColumnName(i + 1);
                    dt.Columns.Add(new DataColumn { Caption = name, ColumnName = name, DataType = typeof(object) });
                }
            }

            int loopColumnCount = Math.Min(columnLength, dt.Columns.Count);
            int loopRowCount = Math.Min(rowLength, maxRow);

            for (int i = 0; i < loopRowCount; i++)
            {
                var newRow = dt.NewRow();
                for (int j = 0; j < loopColumnCount; j++)
                {
                    newRow[j] = values[i, j] ?? (object)DBNull.Value;
                }
                dt.Rows.Add(newRow);
            }
        }

        #region validation

        public void AddListValidation(IEnumerable<string> items, bool allowBlank = true, string errorMessage = "", string errorTitle = "")
        {
            var list = string.Join(",", items);
            if (list.Length > 255) throw new ArgumentException("A list written into the rule holds at most 255 characters. Put the items in cells and use AddListValidation(Range).", nameof(items));
            var validation = new S.DataValidation(new S.Formula1("\"" + list.Replace("\"", "\"\"") + "\""))
            {
                Type = S.DataValidationValues.List,
                AllowBlank = allowBlank,
                ErrorStyle = S.DataValidationErrorStyleValues.Warning,
            };
            if (!string.IsNullOrEmpty(errorMessage))
            {
                validation.ShowErrorMessage = true;
                validation.ErrorTitle = errorTitle;
                validation.Error = errorMessage;
            }
            AddValidation(validation);
        }

        public void AddListValidation(Range referenceRange)
            => AddValidation(new S.DataValidation(new S.Formula1(referenceRange.QualifiedAddress)) { Type = S.DataValidationValues.List, AllowBlank = true });

        /// <summary>Add a rule, taking the range out of earlier rules because a cell can have only one.</summary>
        private void AddValidation(S.DataValidation validation)
        {
            var all = _sheet.Xml.GetFirstChild<S.DataValidations>() ?? _sheet.AddElement(new S.DataValidations());
            RemoveValidation(all);
            validation.SequenceOfReferences = new ListValue<StringValue> { InnerText = Address };
            all.AppendChild(validation);
            all.Count = (uint)all.Elements<S.DataValidation>().Count();
        }

        private void RemoveValidation(S.DataValidations all)
        {
            foreach (var other in all.Elements<S.DataValidation>().ToList())
            {
                var areas = (other.SequenceOfReferences?.InnerText ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(CellArea.Parse).ToList();
                if (!areas.Any(a => a.Intersects(Area))) continue;
                var rest = areas.SelectMany(a => a.Subtract(Area)).ToList();
                if (rest.Count == 0) other.Remove();
                else other.SequenceOfReferences = new ListValue<StringValue> { InnerText = string.Join(' ', rest) };
            }
        }

        #endregion

        private IEnumerable<(int row, int column)> Positions()
        {
            for (int r = Row; r <= ToRow; r++)
            {
                for (int c = Column; c <= ToColumn; c++) yield return (r, c);
            }
        }
    }
}
