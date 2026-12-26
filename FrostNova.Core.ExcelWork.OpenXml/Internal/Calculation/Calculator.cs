using System.Globalization;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    /// <summary>A reference to cells, kept unresolved so that functions can tell cells from plain values.</summary>
    internal sealed record CellRange(SheetContext Sheet, CellArea Area);

    /// <summary>The cell a formula belongs to, whether it is evaluated as an array formula, and names defined by LET.</summary>
    /// <param name="IsArray">Also true inside arguments that ordinary formulas evaluate as arrays, like those of SUMPRODUCT.</param>
    /// <param name="IsInner">Whether a function around this part takes whole arrays, instead of one element after the other.</param>
    internal sealed record Scope(SheetContext? Sheet, int Row, int Column, bool IsArray, int Depth, IReadOnlyDictionary<string, object?>? Names = null, bool IsArrayFormula = false, Node? Root = null, bool IsInner = false);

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

        // What was read from larger ranges so far.
        private readonly Dictionary<(SheetContext Sheet, int Row1, int Column1, int Column2), Column> _cells = new();
        private readonly Dictionary<(SheetContext Sheet, CellArea Area), object?[,]> _matrices = new();
        private readonly Dictionary<(SheetContext Sheet, CellArea Area), LookupList> _lists = new();
        private readonly Dictionary<SheetContext, CellArea?> _used = new();
        private long _remembered;

        // The cells taken for the results of dynamic formulas, when these are to be found out; otherwise as stored.
        private Dictionary<S.Cell, CellArea>? _areas;
        private readonly Dictionary<S.Cell, CellArea> _found = new();
        private readonly Dictionary<S.Cell, CellArea> _wanted = new();
        private IReadOnlyDictionary<S.Cell, string>? _refused;
        private HashSet<S.Cell>? _blocked;
        private List<(SheetContext sheet, int row, int column, S.Cell cell)> _formulas = [];

        public DateTime Now { get; private init; } = DateTime.Now;
        public WorkbookContext Book => _book;

        private Calculator(WorkbookContext book) => _book = book;

        /// <summary>Calculate everything. Returns the cells that could not be calculated, with the reason.</summary>
        public static List<UncalculatedCell> Run(WorkbookContext book)
        {
            List<UncalculatedCell> result = [];
            OnLargeStack(book, () => result = Settled(book).Run());
            return result;
        }

        /// <summary>Run something on a thread with room for long chains of dependent cells.</summary>
        public static void OnLargeStack(WorkbookContext book, Action action)
        {
            Exception? error = null;
            var thread = new Thread(() =>
            {
                Values.Uses1904 = book.Uses1904;
                try { action(); }
                catch (Exception e) { error = e; }
            }, StackSize);
            thread.Start();
            thread.Join();
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        }

        /// <summary>A calculator for single cells. It is good until anything in the workbook changes.</summary>
        public static Calculator Start(WorkbookContext book)
        {
            var calculator = new Calculator(book);
            calculator.Prepare();
            return calculator;
        }

        /// <summary>A calculator for single cells after changes. It also brings the cells filled by formulas up to date.</summary>
        public static Calculator StartCurrent(WorkbookContext book)
        {
            if (book.Part.CellMetadataPart == null) return Start(book);
            Calculator? result = null;
            OnLargeStack(book, () => (result = Settled(book)).FillAreas());
            return result!;
        }

        /// <summary>
        /// A calculator that knows how many cells each dynamic formula fills. The size follows from the result, which may
        /// depend on what others fill. So it starts with the sizes of the last time, and repeats until they do not change.
        /// </summary>
        private static Calculator Settled(WorkbookContext book)
        {
            var now = DateTime.Now;
            Dictionary<S.Cell, CellArea>? areas = null;
            Dictionary<S.Cell, CellArea>? stored = null;
            var refused = new Dictionary<S.Cell, string>();
            var blocked = new HashSet<S.Cell>();
            for (int round = 1; ; round++)
            {
                var calculator = new Calculator(book) { Now = now, _areas = areas ?? [], _refused = refused, _blocked = blocked };
                calculator._formulas = calculator.Prepare();
                var formulas = calculator._formulas.Where(f => SpillStore.IsDynamic(f.cell)).ToList();
                if (formulas.Count == 0) return calculator;
                stored ??= new(calculator._areas);
                foreach (var (sheet, row, column, cell) in formulas) calculator.EvaluateFully(sheet, row, column, cell);

                var before = calculator._areas;
                areas = formulas.ToDictionary(f => f.cell, f => refused.ContainsKey(f.cell) ? new CellArea(f.row, f.column, f.row, f.column) : calculator._found.TryGetValue(f.cell, out var found) ? found : before[f.cell]);
                var changed = formulas.Where(f => areas[f.cell] != before[f.cell]).ToList();
                if (changed.Count > 0)
                {
                    if (round % 100 == 0) foreach (var f in changed) refused[f.cell] = "The size of the result changes with each calculation.";
                    continue;
                }

                // Which of two results that need the same cell gets it depends on the order they were entered in. That is
                // known only if one of them had the cell already.
                var owners = new Dictionary<(SheetContext, int, int), S.Cell>();
                int known = refused.Count + blocked.Count;
                foreach (var f in formulas)
                {
                    var area = areas[f.cell];
                    if (area.IsSingleCell) continue;
                    for (int r = area.Row1; r <= area.Row2; r++)
                    {
                        for (int c = area.Column1; c <= area.Column2; c++)
                        {
                            if (owners.TryAdd((f.sheet, r, c), f.cell) || owners[(f.sheet, r, c)] is var other && other == f.cell) continue;
                            var contested = new CellArea(r, c, r, c);
                            bool isOwn = stored[f.cell].Contains(contested), isOther = stored[other].Contains(contested);
                            if (isOwn != isOther) blocked.Add(isOwn ? other : f.cell);
                            else refused[f.cell] = refused[other] = "The result needs the same cells as that of another formula.";
                        }
                    }
                }
                foreach (var f in formulas.Where(f => blocked.Contains(f.cell) && !refused.ContainsKey(f.cell) && calculator._wanted.ContainsKey(f.cell)))
                {
                    var area = calculator._wanted[f.cell];
                    if (!formulas.Any(o => o.sheet == f.sheet && o.cell != f.cell && areas[o.cell].Intersects(area))) refused[f.cell] = "Whether the result finds enough free cells depends on other results.";
                }
                if (refused.Count + blocked.Count == known) return calculator;
            }
        }

        /// <summary>Write down which cells the dynamic formulas fill now, and empty those they no longer do.</summary>
        private void FillAreas()
        {
            var filled = new List<S.Cell>();
            foreach (var (cell, array) in _arrays)
            {
                if (cell != array.cell && SpillStore.IsDynamic(array.cell) && !_failures.ContainsKey(array.cell)) filled.Add(cell);
            }
            foreach (var (sheet, row, column, cell) in _formulas)
            {
                if (!SpillStore.IsDynamic(cell)) continue;
                var area = _failures.ContainsKey(cell) ? new CellArea(row, column, row, column) : _areas![cell];
                cell.CellFormula!.Reference = area.ToString();
            }
            var all = _book.Spills.Cells;
            var kept = filled.ToHashSet();
            foreach (var cell in all.Where(c => !kept.Contains(c)).ToList())
            {
                all.Remove(cell);
                (cell.CellFormula, cell.CellValue, cell.InlineString, cell.DataType, cell.ValueMetaIndex) = (null, null, null, null, null);
            }
            foreach (var cell in filled) cell.CellFormula = null;
            all.UnionWith(filled);
        }

        /// <summary>Whether a result cannot go where it should, because the cells are in use or do not exist.</summary>
        private bool IsBlocked(SheetContext sheet, S.Cell formula, CellArea area)
        {
            if (area.Row2 > ExcelOperator.MAX_ROW_COUNT || area.Column2 > ExcelOperator.MAX_COLUMN) return true;
            if (sheet.Xml.GetFirstChild<S.MergeCells>()?.Elements<S.MergeCell>().Any(m => CellArea.Parse(m.Reference!.Value!).Intersects(area)) == true) return true;
            if (sheet.Part.TableDefinitionParts.Any(p => CellArea.Parse(p.Table!.Reference!.Value!).Intersects(area))) return true;
            return sheet.ReadCells(area).Any(c => c.cell != formula && (IsInUse(c.cell) || _arrays.TryGetValue(c.cell, out var array) && !SpillStore.IsDynamic(array.cell)));
        }

        private bool IsInUse(S.Cell cell) => SpillStore.HasFormula(cell) || (cell.CellValue != null || cell.InlineString != null) && !_book.Spills.Cells.Contains(cell);

        /// <summary>All cells filled by the formula of a cell, as A1# means.</summary>
        public object? SpillOf(CellRange range, Scope scope)
        {
            var (row, column) = (range.Area.Row1, range.Area.Column1);
            if (!range.Area.IsSingleCell || range.Sheet.Peek(row, column) is not { CellFormula: not null } cell) return ExcelError.Ref;
            ValueOf(range.Sheet, row, column, cell, scope.Depth);
            return _arrays.TryGetValue(cell, out var array) && array.cell == cell ? range with { Area = array.area } : range;
        }

        private readonly HashSet<S.Cell> _updated = new();

        /// <summary>Calculate one cell with what it depends on, and store its result.</summary>
        public void Update(SheetContext sheet, int row, int column)
        {
            if (sheet.Peek(row, column) is not { } cell || !_updated.Add(cell)) return;
            bool isFilled = _arrays.TryGetValue(cell, out var array);
            if (cell.CellFormula == null && !isFilled) return;
            OnLargeStack(_book, () => EvaluateFully(sheet, row, column, cell));
            if (_failures.ContainsKey(isFilled ? array.cell : cell))
            {
                cell.CellValue = null;
                cell.DataType = null;
            }
            else Store(cell, isFilled ? ArrayItem(array, cell) : _results[cell]);
        }

        /// <summary>Find all formulas, and read what shared and array formulas mean for other cells.</summary>
        private List<(SheetContext sheet, int row, int column, S.Cell cell)> Prepare()
        {
            var formulas = new List<(SheetContext sheet, int row, int column, S.Cell cell)>();
            foreach (var sheet in _book.Sheets)
            {
                // Read shared formulas without rewriting them, so that calculating changes nothing but results.
                foreach (var (cell, text) in sheet.SharedFormulas()) _shared[cell] = text;
                foreach (var (row, column, cell) in sheet.StoredCells(SheetContext.Everything))
                {
                    if (!SpillStore.HasFormula(cell)) continue;
                    formulas.Add((sheet, row, column, cell));
                }
            }
            foreach (var f in formulas)
            {
                if (f.cell.CellFormula!.FormulaType?.Value != S.CellFormulaValues.Array) continue;
                if (!CellArea.TryParse(f.cell.CellFormula.Reference?.Value, out var area)) area = new CellArea(f.row, f.column, f.row, f.column);
                bool isDynamic = _areas != null && SpillStore.IsDynamic(f.cell);
                if (isDynamic && !_areas!.TryAdd(f.cell, area)) area = _areas[f.cell];
                if (area.IsSingleCell) continue;
                for (int r = area.Row1; r <= area.Row2; r++)
                {
                    for (int c = area.Column1; c <= area.Column2; c++)
                    {
                        var cell = f.sheet.GetOrCreateCell(r, c);
                        // What was written over a result stays, and blocks the next one.
                        if (!isDynamic || cell == f.cell || !IsInUse(cell)) _arrays[cell] = (f.sheet, f.row, f.column, f.cell, area);
                    }
                }
            }
            return formulas;
        }

        private List<UncalculatedCell> Run()
        {
            var formulas = _formulas;
            foreach (var (sheet, row, column, cell) in formulas)
            {
                EvaluateFully(sheet, row, column, cell);
            }
            FillAreas();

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

        private void Store(S.Cell cell, object? value)
        {
            if (value is ExcelError error && (error == ExcelError.Spill || error == ExcelError.Calc))
            {
                _book.Spills.Errors[cell] = error;
                value = ExcelError.Value;
            }
            else _book.Spills.Errors.Remove(cell);
            cell.ValueMetaIndex = null; // it would show in place of the value
            var (type, text) = value switch
            {
                double d => ((S.CellValues?)null, (d == 0 ? 0 : d).ToString(CultureInfo.InvariantCulture)), // no "-0"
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
            => sheet.Peek(row, column) is { } cell ? ValueOf(sheet, row, column, cell, depth) : null;

        private object? ArrayItem((SheetContext sheet, int row, int column, S.Cell cell, CellArea area) array, S.Cell cell)
        {
            if (_results[array.cell] is not object?[,] values) return _results[array.cell];
            var position = CellArea.Parse(cell.CellReference!.Value!);
            int r = values.GetLength(0) == 1 ? 0 : position.Row1 - array.area.Row1, c = values.GetLength(1) == 1 ? 0 : position.Column1 - array.area.Column1;
            return r < values.GetLength(0) && c < values.GetLength(1) ? values[r, c] ?? 0d : ExcelError.NA;
        }

        public object? ValueOf(SheetContext sheet, int row, int column, S.Cell cell, int depth)
        {
            if (_arrays.TryGetValue(cell, out var array))
            {
                Evaluate(array.sheet, array.row, array.column, array.cell, depth);
                return ArrayItem(array, cell);
            }
            if (cell.CellFormula != null) return Evaluate(sheet, row, column, cell, depth);
            // What a formula filled the last time counts no longer.
            return _areas != null && _book.Spills.Cells.Contains(cell) ? null : sheet.RawValue(cell);
        }

        private object? Evaluate(SheetContext sheet, int row, int column, S.Cell cell, int depth)
        {
            if (_results.TryGetValue(cell, out var known)) return known;
            if (_failures.TryGetValue(cell, out var reason)) throw new UnsupportedFormulaException(reason);
            try
            {
                if (depth > MaxDepth) throw new TooDeepException(sheet, row, column, cell);
                if (_refused?.TryGetValue(cell, out var refusal) == true) throw new UnsupportedFormulaException(refusal);
                if (_waiting.Contains(cell) || !_running.Add(cell)) throw new UnsupportedFormulaException("The formula refers to itself.");
                try
                {
                    var type = cell.CellFormula!.FormulaType?.Value;
                    if (type != null && !_shared.ContainsKey(cell) && type != S.CellFormulaValues.Normal && type != S.CellFormulaValues.Array) throw new UnsupportedFormulaException($"Formula type '{cell.CellFormula.FormulaType!.InnerText}' is not supported.");
                    bool isArray = type == S.CellFormulaValues.Array;
                    bool isDynamic = SpillStore.IsDynamic(cell);
                    var node = Parse(TextOf(cell));
                    var scope = new Scope(sheet, row, column, isArray, depth + 1, IsArrayFormula: isArray, Root: node, IsInner: isDynamic || _arrays.ContainsKey(cell));
                    var value = Evaluate(node, scope);
                    if (!isArray && value is object?[,] { Length: > 1 } && node is CallNode { Function: "IF" or "CHOOSE" }) throw new UnsupportedFormulaException("The formula needs to be an array formula.");
                    value = isArray ? ToArrayOrScalar(value, scope) : Scalar(value, scope);
                    if (isDynamic)
                    {
                        var (rows, columns) = value is object?[,] matrix ? (matrix.GetLength(0), matrix.GetLength(1)) : (1, 1);
                        if ((long)rows * columns > 1_000_000) throw new UnsupportedFormulaException("The result has too many cells.");
                        var area = new CellArea(row, column, row + rows - 1, column + columns - 1);
                        _wanted[cell] = area;
                        if (!area.IsSingleCell && (_blocked?.Contains(cell) == true || IsBlocked(sheet, cell, area))) (value, area) = (ExcelError.Spill, new CellArea(row, column, row, column));
                        _found[cell] = area;
                        // Without the task to find out the sizes, those of the last calculation have to do.
                        if (_areas == null && area != (_arrays.TryGetValue(cell, out var stored) ? stored.area : new CellArea(row, column, row, column))) throw new UnsupportedFormulaException("The result fills a different number of cells than before.");
                    }
                    if (value is object?[,] values)
                    {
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
            catch (Exception e) when (e is not (TooDeepException or OutOfMemoryException))
            {
                // A fault in a function must not keep the file from being saved.
                var message = $"Unexpected {e.GetType().Name}: {e.Message}";
                _failures.TryAdd(cell, message);
                throw new UnsupportedFormulaException(message);
            }
        }

        public string TextOf(S.Cell cell) => _shared.TryGetValue(cell, out var text) ? text : SharedStringStore.Decode(cell.CellFormula!.Text);

        private Node Parse(string formula) => _parsed.TryGetValue(formula, out var node) ? node : _parsed[formula] = FormulaParser.Parse(formula);

        /// <summary>The existing cells of a range with their values. Blank cells may be missing.</summary>
        public IEnumerable<(int row, int column, object? value)> Cells(CellRange range, Scope scope)
        {
            // Many formulas look at the same list, or like running totals at one that grows from formula to formula.
            // Values do not change while calculating, so they are read once.
            var area = range.Area;
            var key = (range.Sheet, area.Row1, area.Column1, area.Column2);
            int next = area.Row1;
            if (_cells.TryGetValue(key, out var known))
            {
                for (int i = 0, count = known.Values.Count; i < count; i++)
                {
                    var item = known.Values[i];
                    if (item.row > area.Row2) yield break;
                    yield return item;
                }
                next = known.LastRow + 1;
                if (next > area.Row2) yield break;
            }
            var values = new List<(int row, int column, object? value)>();
            foreach (var (row, column, cell) in range.Sheet.ReadCells(area with { Row1 = next }))
            {
                var item = (row, column, ValueOf(range.Sheet, row, column, cell, scope.Depth));
                values.Add(item);
                yield return item;
            }
            // The list may have grown meanwhile, by formulas this range depends on.
            if (known == null ? _cells.ContainsKey(key) : known.LastRow != next - 1) yield break;
            if (known == null && area.Row2 - area.Row1 < 15 || values.Count > 0 && !Remember(values.Count)) yield break;
            known ??= _cells[key] = new Column();
            known.Values.AddRange(values);
            known.LastRow = area.Row2;
        }

        /// <summary>The values read so far from the top of a range downwards.</summary>
        private sealed class Column
        {
            public List<(int row, int column, object? value)> Values { get; } = new();
            public int LastRow { get; set; }
        }

        private bool Remember(int count) => (_remembered += count) < 20_000_000;

        /// <summary>The bounding box of the cells of a sheet.</summary>
        public CellArea? UsedArea(SheetContext sheet) => _used.TryGetValue(sheet, out var area) ? area : _used[sheet] = sheet.UsedArea();

        /// <summary>The cells of a single row or column as a list to search in.</summary>
        public LookupList ListOf(object? value, Scope scope)
        {
            var key = value is CellRange range ? (range.Sheet, range.Area) : default;
            if (key.Sheet != null && _lists.TryGetValue(key, out var known)) return known;
            var list = new LookupList(Array(value, scope));
            if (key.Sheet != null && list.Count >= 16 && Remember(list.Count)) _lists[key] = list;
            return list;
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
                case CallNode call: return Functions.Call(this, Functions.OverSheets.Contains(call.Function) ? OverSheets(call) : call, scope);
                case SheetSpanNode: throw new UnsupportedFormulaException("A reference to several sheets is supported only in functions such as SUM and AVERAGE.");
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
                    return Map(Operand(binary.Left, scope), Operand(binary.Right, scope), scope, (x, y) => Values.Binary(binary.Operator, x, y, binary.IsLast));
                default: throw new UnsupportedFormulaException("Unknown expression.");
            }
        }

        /// <summary>
        /// Evaluate something that is calculated with. An array chosen by IF or CHOOSE works as an argument like the table
        /// of VLOOKUP, but Excel calculates with it only partly unless the formula is an array formula.
        /// </summary>
        public object? Operand(Node node, Scope scope)
        {
            var value = Evaluate(node, scope);
            if (!scope.IsArray && value is object?[,] { Length: > 1 } && node is CallNode { Function: "IF" or "CHOOSE" }
                || !scope.IsArray && value is CellRange { Area.IsSingleCell: false } && node is CallNode { Function: "SWITCH" or "IFS" or "XLOOKUP" }) throw new UnsupportedFormulaException("The formula needs to be an array formula.");
            return value;
        }

        /// <summary>Evaluate a formula that belongs to no cell, such as that of a rule, as if it were in the given one.</summary>
        public object? Evaluate(SheetContext sheet, string formula, int row, int column)
        {
            try
            {
                var node = Parse(formula);
                var scope = new Scope(sheet, row, column, false, 1, Root: node);
                return Scalar(Evaluate(node, scope), scope);
            }
            catch (TooDeepException) { throw new UnsupportedFormulaException("The chain of dependent cells is too long."); }
        }

        /// <summary>Replace references to several sheets by one reference per sheet.</summary>
        private CallNode OverSheets(CallNode call)
        {
            if (!call.Arguments.Any(a => a is SheetSpanNode)) return call;
            var arguments = new List<Node>();
            foreach (var argument in call.Arguments)
            {
                if (argument is not SheetSpanNode span) { arguments.Add(argument); continue; }
                int first = _book.PositionOf(FindSheet(span.First, new Scope(null, 0, 0, false, 0))), last = _book.PositionOf(FindSheet(span.Last, new Scope(null, 0, 0, false, 0)));
                arguments.AddRange(_book.Sheets.Where(s => _book.PositionOf(s) is var at && at >= Math.Min(first, last) && at <= Math.Max(first, last)).Select(s => new ReferenceNode(s.Name, span.Area)));
            }
            return arguments.Count <= 255 ? call with { Arguments = arguments } : throw new UnsupportedFormulaException("The reference spans too many sheets.");
        }

        private SheetContext FindSheet(string? name, Scope scope)
        {
            if (name == null) return scope.Sheet ?? throw new UnsupportedFormulaException("A reference without a sheet has no meaning here.");
            return _book.Find(name) ?? throw new UnsupportedFormulaException($"Sheet '{name}' was not found.");
        }

        private object? EvaluateName(NameNode node, Scope scope)
        {
            if (node.Sheet == null && scope.Names?.TryGetValue(node.Name, out var local) == true) return local;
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
            return Evaluate(Parse(name.Text), scope with { Depth = scope.Depth + 1, Names = null });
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

        /// <summary>All values as a matrix, which must not be changed.</summary>
        public object?[,] Array(object? value, Scope scope)
        {
            if (value is object?[,] array) return array;
            if (value is not CellRange range) return new[,] { { value } };
            var a = range.Area;
            if (_matrices.TryGetValue((range.Sheet, a), out var known)) return known;
            if ((long)(a.Row2 - a.Row1 + 1) * (a.Column2 - a.Column1 + 1) > 5_000_000) throw new UnsupportedFormulaException("The range is too large to calculate as an array.");
            var result = new object?[a.Row2 - a.Row1 + 1, a.Column2 - a.Column1 + 1];
            foreach (var (row, column, v) in Cells(range, scope)) result[row - a.Row1, column - a.Column1] = v;
            if (result.Length >= 16 && Remember(result.Length)) _matrices[(range.Sheet, a)] = result;
            return result;
        }

        private object? ToArrayOrScalar(object? value, Scope scope)
            => value is CellRange { Area.IsSingleCell: false } or object?[,] ? Array(value, scope) : Scalar(value, scope);

        /// <summary>Apply a function to a value, element by element in array formulas.</summary>
        public object? Map(object? x, Scope scope, Func<object?, object?> f) => Map([x], scope, v => f(v[0]));

        public object? Map(object? x, object? y, Scope scope, Func<object?, object?, object?> f) => Map([x, y], scope, v => f(v[0], v[1]));

        public object? Map(object?[] arguments, Scope scope, Func<object?[], object?> f, bool keepBlanks = false)
        {
            // Array constants spread in any formula; ranges only in array formulas.
            var values = arguments.Select(a => scope.IsArray || a is object?[,] ? ToArrayOrScalar(a, scope) : Scalar(a, scope)).ToArray();
            var arrays = values.OfType<object?[,]>().ToList();
            if (arrays.Count == 0) return f(values);
            int rows = arrays.Max(a => a.GetLength(0)), columns = arrays.Max(a => a.GetLength(1));
            var result = new object?[rows, columns];
            var item = new object?[values.Length];
            // A blank chosen by IF and the like becomes 0 once a function takes the whole array.
            object? blank = keepBlanks || scope is { IsArrayFormula: true, IsInner: false } ? null : 0d;
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    for (int k = 0; k < values.Length; k++)
                    {
                        // Single rows and columns repeat; a missing element is #N/A.
                        item[k] = values[k];
                        if (values[k] is not object?[,] a) continue;
                        int i = a.GetLength(0) == 1 ? 0 : r, j = a.GetLength(1) == 1 ? 0 : c;
                        item[k] = i < a.GetLength(0) && j < a.GetLength(1) ? a[i, j] : ExcelError.NA;
                    }
                    result[r, c] = f(item) ?? blank;
                }
            }
            return result;
        }

        #endregion
    }
}
