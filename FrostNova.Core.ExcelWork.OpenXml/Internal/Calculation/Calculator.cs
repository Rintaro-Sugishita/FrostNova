using System.Globalization;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    /// <summary>A reference to cells, kept unresolved so that functions can tell cells from plain values.</summary>
    internal sealed record CellRange(SheetContext Sheet, CellArea Area);

    /// <summary>The cell a formula belongs to, and whether it is evaluated as an array formula.</summary>
    internal sealed record Scope(SheetContext? Sheet, int Row, int Column, bool IsArray, int Depth);

    /// <summary>
    /// Calculates the formulas of a workbook and stores the results. It never guesses: a formula that uses
    /// anything it does not fully know stays without a result, as does everything that depends on it.
    /// </summary>
    internal sealed class Calculator
    {
        // Bounds the recursion through chains of dependent cells; the calculation runs on its own large stack.
        private const int MaxDepth = 4000;
        private const int StackSize = 128 * 1024 * 1024;

        private readonly WorkbookContext _book;
        private readonly Dictionary<S.Cell, object?> _results = new();
        private readonly Dictionary<S.Cell, string> _failures = new();
        private readonly HashSet<S.Cell> _running = new();
        // Cells that depend on the one being evaluated, but were put off because the chain was too deep.
        private readonly HashSet<S.Cell> _waiting = new();
        private readonly Dictionary<string, Node> _parsed = new();
        private readonly Dictionary<S.Cell, string> _shared = new();
        // Cells filled by the array formula of another cell.
        private readonly Dictionary<S.Cell, (SheetContext sheet, int row, int column, S.Cell cell, CellArea area)> _arrays = new();

        public DateTime Now { get; } = DateTime.Now;
        public WorkbookContext Book => _book;

        private Calculator(WorkbookContext book) => _book = book;

        /// <summary>Calculate everything. Returns the cells that could not be calculated, with the reason.</summary>
        public static List<UncalculatedCell> Run(WorkbookContext book)
        {
            List<UncalculatedCell> result = [];
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try { result = new Calculator(book).Run(); }
                catch (Exception e) { error = e; }
            }, StackSize);
            thread.Start();
            thread.Join();
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            return result;
        }

        private List<UncalculatedCell> Run()
        {
            var formulas = new List<(SheetContext sheet, int row, int column, S.Cell cell)>();
            foreach (var sheet in _book.Sheets)
            {
                // Read shared formulas without rewriting them, so that calculating changes nothing but results.
                foreach (var (cell, text) in sheet.SharedFormulas()) _shared[cell] = text;
                foreach (var (row, column, cell) in sheet.CellsIn(SheetContext.Everything))
                {
                    if (cell.CellFormula == null) continue;
                    formulas.Add((sheet, row, column, cell));
                }
            }
            foreach (var f in formulas)
            {
                if (f.cell.CellFormula!.FormulaType?.Value != S.CellFormulaValues.Array || !CellArea.TryParse(f.cell.CellFormula.Reference?.Value, out var area) || area.IsSingleCell) continue;
                for (int r = area.Row1; r <= area.Row2; r++)
                {
                    for (int c = area.Column1; c <= area.Column2; c++) _arrays[f.sheet.GetOrCreateCell(r, c)] = (f.sheet, f.row, f.column, f.cell, area);
                }
            }

            foreach (var (sheet, row, column, cell) in formulas)
            {
                EvaluateFully(sheet, row, column, cell);
            }

            // Results are written only at the end, so that evaluation always sees consistent input.
            foreach (var (cell, array) in _arrays)
            {
                if (cell == array.cell) continue;
                if (_failures.ContainsKey(array.cell)) array.sheet.Clear(cell);
                else Store(cell, ArrayItem(array, cell));
            }
            var failed = new List<UncalculatedCell>();
            foreach (var (sheet, row, column, cell) in formulas)
            {
                if (_failures.TryGetValue(cell, out var reason))
                {
                    cell.CellValue = null;
                    cell.DataType = null;
                    failed.Add(new UncalculatedCell(sheet.Name, new CellArea(row, column, row, column).ToString(), TextOf(cell), reason));
                }
                else
                {
                    Store(cell, _arrays.TryGetValue(cell, out var array) ? ArrayItem(array, cell) : _results[cell]);
                }
            }
            return failed;
        }

        /// <summary>Evaluate a cell; where its chain of dependencies is too deep, the far part is done first.</summary>
        private void EvaluateFully(SheetContext sheet, int row, int column, S.Cell cell)
        {
            var pending = new Stack<(SheetContext sheet, int row, int column, S.Cell cell)>();
            pending.Push((sheet, row, column, cell));
            while (pending.TryPeek(out var next))
            {
                _waiting.Remove(next.cell);
                try
                {
                    ValueOf(next.sheet, next.row, next.column, next.cell, 0);
                    pending.Pop();
                }
                catch (UnsupportedFormulaException) { pending.Pop(); /* recorded in _failures */ }
                catch (TooDeepException deep)
                {
                    _waiting.Add(next.cell);
                    pending.Push((deep.Sheet, deep.Row, deep.Column, deep.Cell));
                }
            }
        }

        private sealed class TooDeepException(SheetContext sheet, int row, int column, S.Cell cell) : Exception
        {
            public SheetContext Sheet => sheet;
            public int Row => row;
            public int Column => column;
            public S.Cell Cell => cell;
        }

        private static void Store(S.Cell cell, object? value)
        {
            var (type, text) = value switch
            {
                double d => ((S.CellValues?)null, d.ToString(CultureInfo.InvariantCulture)),
                bool b => (S.CellValues.Boolean, b ? "1" : "0"),
                ExcelError e => (S.CellValues.Error, e.Code),
                string s => (S.CellValues.String, SharedStringStore.Encode(s)),
                _ => (null, "0"),
            };
            cell.DataType = type is { } known ? known : null;
            cell.CellValue = new S.CellValue(text);
            if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]))) cell.CellValue.Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve;
        }

        #region cells

        /// <summary>The value of a cell: null, double, string, bool or <see cref="ExcelError"/>.</summary>
        public object? CellValue(SheetContext sheet, int row, int column, int depth)
            => sheet.FindCell(row, column) is { } cell ? ValueOf(sheet, row, column, cell, depth) : null;

        private object? ArrayItem((SheetContext sheet, int row, int column, S.Cell cell, CellArea area) array, S.Cell cell)
        {
            if (_results[array.cell] is not object?[,] values) return _results[array.cell];
            var position = CellArea.Parse(cell.CellReference!.Value!);
            int r = values.GetLength(0) == 1 ? 0 : position.Row1 - array.area.Row1, c = values.GetLength(1) == 1 ? 0 : position.Column1 - array.area.Column1;
            return r < values.GetLength(0) && c < values.GetLength(1) ? values[r, c] ?? 0d : ExcelError.NA;
        }

        private object? ValueOf(SheetContext sheet, int row, int column, S.Cell cell, int depth)
        {
            if (_arrays.TryGetValue(cell, out var array))
            {
                Evaluate(array.sheet, array.row, array.column, array.cell, depth);
                return ArrayItem(array, cell);
            }
            return cell.CellFormula == null ? sheet.RawValue(cell) : Evaluate(sheet, row, column, cell, depth);
        }

        private object? Evaluate(SheetContext sheet, int row, int column, S.Cell cell, int depth)
        {
            if (_results.TryGetValue(cell, out var known)) return known;
            if (_failures.TryGetValue(cell, out var reason)) throw new UnsupportedFormulaException(reason);
            try
            {
                if (depth > MaxDepth) throw new TooDeepException(sheet, row, column, cell);
                if (_waiting.Contains(cell) || !_running.Add(cell)) throw new UnsupportedFormulaException("The formula refers to itself.");
                try
                {
                    var type = cell.CellFormula!.FormulaType?.Value;
                    if (type != null && !_shared.ContainsKey(cell) && type != S.CellFormulaValues.Normal && type != S.CellFormulaValues.Array) throw new UnsupportedFormulaException($"Formula type '{cell.CellFormula.FormulaType!.InnerText}' is not supported.");
                    bool isArray = type == S.CellFormulaValues.Array;
                    var scope = new Scope(sheet, row, column, isArray, depth + 1);
                    var value = Evaluate(Parse(TextOf(cell)), scope);
                    value = isArray ? ToArrayOrScalar(value, scope) : Scalar(value, scope);
                    if (value is object?[,] values)
                    {
                        bool dynamic = cell.CellMetaIndex != null;
                        var area = _arrays.TryGetValue(cell, out var array) ? array.area : new CellArea(row, column, row, column);
                        if (dynamic && (area.Row2 - area.Row1 + 1 != values.GetLength(0) || area.Column2 - area.Column1 + 1 != values.GetLength(1)))
                        {
                            throw new UnsupportedFormulaException("The result spills into a different number of cells than before.");
                        }
                        if (!_arrays.ContainsKey(cell)) value = values[0, 0];
                    }
                    if (value is double number && !double.IsFinite(number)) value = ExcelError.Num;
                    if (value is string { Length: > 32767 }) value = ExcelError.Value;
                    return _results[cell] = value ?? 0d; // a formula never yields a blank
                }
                finally { _running.Remove(cell); }
            }
            catch (UnsupportedFormulaException e)
            {
                _failures.TryAdd(cell, e.Message);
                throw;
            }
        }

        public string TextOf(S.Cell cell) => _shared.TryGetValue(cell, out var text) ? text : SharedStringStore.Decode(cell.CellFormula!.Text);

        private Node Parse(string formula) => _parsed.TryGetValue(formula, out var node) ? node : _parsed[formula] = FormulaParser.Parse(formula);

        /// <summary>The existing cells of a range with their values. Blank cells may be missing.</summary>
        public IEnumerable<(int row, int column, object? value)> Cells(CellRange range, Scope scope)
        {
            foreach (var (row, column, cell) in range.Sheet.CellsIn(range.Area)) yield return (row, column, ValueOf(range.Sheet, row, column, cell, scope.Depth));
        }

        #endregion

        #region evaluation

        public object? Evaluate(Node node, Scope scope)
        {
            switch (node)
            {
                case ConstantNode constant: return constant.Value;
                case ArrayNode array: return array.Values;
                case ReferenceNode reference: return new CellRange(FindSheet(reference.Sheet, scope), reference.Area);
                case NameNode name: return EvaluateName(name, scope);
                case TableNode table: return TableReference.Resolve(_book, table, scope);
                case CallNode call: return Functions.Call(this, call, scope);
                case UnaryNode unary:
                    return Map(Evaluate(unary.Operand, scope), scope, v =>
                    {
                        if (unary.Operator == '+') return v;
                        return Values.Number(v) switch { double d => unary.Operator == '-' ? -d : d / 100, var e => e };
                    });
                case BinaryNode { Operator: ":" } span:
                    if (Evaluate(span.Left, scope) is not CellRange a || Evaluate(span.Right, scope) is not CellRange b || a.Sheet != b.Sheet) throw new UnsupportedFormulaException("The range operator needs two references.");
                    return new CellRange(a.Sheet, new CellArea(Math.Min(a.Area.Row1, b.Area.Row1), Math.Min(a.Area.Column1, b.Area.Column1), Math.Max(a.Area.Row2, b.Area.Row2), Math.Max(a.Area.Column2, b.Area.Column2)));
                case BinaryNode binary:
                    return Map(Evaluate(binary.Left, scope), Evaluate(binary.Right, scope), scope, (x, y) => Values.Binary(binary.Operator, x, y));
                default: throw new UnsupportedFormulaException("Unknown expression.");
            }
        }

        private SheetContext FindSheet(string? name, Scope scope)
        {
            if (name == null) return scope.Sheet ?? throw new UnsupportedFormulaException("A reference without a sheet has no meaning here.");
            return _book.Find(name) ?? throw new UnsupportedFormulaException($"Sheet '{name}' was not found.");
        }

        private object? EvaluateName(NameNode node, Scope scope)
        {
            var sheet = node.Sheet == null ? scope.Sheet : FindSheet(node.Sheet, scope);
            int position = sheet == null ? -1 : _book.PositionOf(sheet);
            var names = _book.Xml.DefinedNames?.Elements<S.DefinedName>().Where(n => string.Equals(n.Name?.Value, node.Name, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
            var name = names.FirstOrDefault(n => n.LocalSheetId?.Value == position) ?? names.FirstOrDefault(n => n.LocalSheetId == null);
            if (name == null)
            {
                // A bare table name means its data.
                return TableReference.TryResolve(_book, node.Name, scope) ?? throw new UnsupportedFormulaException($"Name '{node.Name}' is not known.");
            }
            if (scope.Depth > MaxDepth) throw new UnsupportedFormulaException($"Name '{node.Name}' refers to itself.");
            return Evaluate(Parse(name.Text), scope with { Depth = scope.Depth + 1 });
        }

        /// <summary>Reduce to one value. A range outside an array formula means the cell in line with the formula.</summary>
        public object? Scalar(object? value, Scope scope)
        {
            if (value is object?[,] array) return array[0, 0];
            if (value is not CellRange range) return value;
            var a = range.Area;
            if (a.IsSingleCell) return CellValue(range.Sheet, a.Row1, a.Column1, scope.Depth);
            if (a.Column1 == a.Column2 && scope.Row >= a.Row1 && scope.Row <= a.Row2) return CellValue(range.Sheet, scope.Row, a.Column1, scope.Depth);
            if (a.Row1 == a.Row2 && scope.Column >= a.Column1 && scope.Column <= a.Column2) return CellValue(range.Sheet, a.Row1, scope.Column, scope.Depth);
            return ExcelError.Value;
        }

        /// <summary>All values as a matrix. Whole rows and columns are cut to the used part of the sheet.</summary>
        public object?[,] Array(object? value, Scope scope)
        {
            if (value is object?[,] array) return array;
            if (value is not CellRange range) return new[,] { { value } };
            var a = range.Area;
            if ((long)(a.Row2 - a.Row1 + 1) * (a.Column2 - a.Column1 + 1) > 5_000_000) throw new UnsupportedFormulaException("The range is too large to calculate as an array.");
            var result = new object?[a.Row2 - a.Row1 + 1, a.Column2 - a.Column1 + 1];
            foreach (var (row, column, v) in Cells(range, scope)) result[row - a.Row1, column - a.Column1] = v;
            return result;
        }

        private object? ToArrayOrScalar(object? value, Scope scope)
            => value is CellRange { Area.IsSingleCell: false } or object?[,] ? Array(value, scope) : Scalar(value, scope);

        /// <summary>Apply a function to a value, element by element in array formulas.</summary>
        public object? Map(object? x, Scope scope, Func<object?, object?> f) => Map([x], scope, v => f(v[0]));

        public object? Map(object? x, object? y, Scope scope, Func<object?, object?, object?> f) => Map([x, y], scope, v => f(v[0], v[1]));

        public object? Map(object?[] arguments, Scope scope, Func<object?[], object?> f)
        {
            // Array constants spread in any formula; ranges only in array formulas.
            var values = arguments.Select(a => scope.IsArray || a is object?[,] ? ToArrayOrScalar(a, scope) : Scalar(a, scope)).ToArray();
            var arrays = values.OfType<object?[,]>().ToList();
            if (arrays.Count == 0) return f(values);
            int rows = arrays.Max(a => a.GetLength(0)), columns = arrays.Max(a => a.GetLength(1));
            var result = new object?[rows, columns];
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    // Single rows and columns repeat; a missing element is #N/A.
                    result[r, c] = f(values.Select(v =>
                    {
                        if (v is not object?[,] a) return v;
                        int i = a.GetLength(0) == 1 ? 0 : r, j = a.GetLength(1) == 1 ? 0 : c;
                        return i < a.GetLength(0) && j < a.GetLength(1) ? a[i, j] : ExcelError.NA;
                    }).ToArray());
                }
            }
            return result;
        }

        #endregion
    }
}
