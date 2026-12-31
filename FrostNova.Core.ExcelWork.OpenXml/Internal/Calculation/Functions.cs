using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    /// <summary>
    /// The worksheet functions. To add one, register it in the static constructor: <c>Scalar</c> for functions of
    /// plain values, <c>General</c> for those that need ranges or decide which arguments to evaluate.
    /// </summary>
    internal static partial class Functions
    {
        /// <summary>Stops a function with an Excel error as its result.</summary>
        private sealed class ErrorResult(ExcelError error) : Exception { public ExcelError Error { get; } = error; }

        /// <summary>One call: gives access to the arguments, evaluated on demand.</summary>
        private sealed class Invocation(Calculator calculator, CallNode call, Scope scope, IReadOnlyDictionary<int, object?>? known = null)
        {
            public Calculator Calculator => calculator;
            public Scope Scope => scope;
            private Scope Outer => ArgumentsOf(call, scope);
            public int Count => call.Arguments.Count;
            public bool Has(int i) => i < Count;
            public bool IsOmitted(int i) => i >= Count || call.Arguments[i] is ConstantNode { Value: null };
            public Node Argument(int i) => call.Arguments[i];
            public object? Raw(int i) => known != null && known.TryGetValue(i, out var value) ? value : calculator.Evaluate(call.Arguments[i], Outer);
            public object? Value(int i)
            {
                var raw = Raw(i);
                // Excel calculates such functions once per element. Those known to do so are registered with Lift.
                if (raw is object?[,] { Length: > 1 } || scope.IsArray && raw is CellRange { Area.IsSingleCell: false }) throw new UnsupportedFormulaException($"{call.Function} with an array as argument {i + 1} is not supported.");
                return calculator.Scalar(raw, scope);
            }
            public double Number(int i) => Check(Values.Number(Value(i))) is double d ? d : 0;
            public double Number(int i, double fallback) => IsOmitted(i) ? fallback : Number(i);
            public bool Condition(int i) => (bool)Check(Values.Condition(Value(i)))!;
            public object?[,] Array(int i) => calculator.Array(Raw(i), scope with { IsArray = true });
            /// <summary>Evaluate an argument the way array formulas do, as SUMPRODUCT requires.</summary>
            public object? RawArray(int i) => known != null && known.TryGetValue(i, out var value) ? value : calculator.Evaluate(call.Arguments[i], Outer with { IsArray = true });
            public object?[,] ArrayExpression(int i) => calculator.Array(RawArray(i), scope);
            public CellRange Range(int i) => Raw(i) as CellRange ?? throw new UnsupportedFormulaException($"{call.Function} needs a range as argument {i + 1}.");
        }

        private static object? Check(object? value) => value is ExcelError e ? throw new ErrorResult(e) : value;

        private static readonly Dictionary<string, (int min, int max, Func<Invocation, object?> run)> All = new();

        private static void General(string names, int min, int max, Func<Invocation, object?> run)
        {
            foreach (var name in names.Split(' ')) All[name] = (min, max, run);
        }

        private static readonly HashSet<string> ElementWise = new();

        private static Scope ArgumentsOf(CallNode call, Scope scope) => Plain.Contains(call.Function) ? scope with { IsInner = true } : scope;

        /// <summary>Register a function of plain values. It is applied element by element in array formulas.</summary>
        private static void Scalar(string name, int min, int max, Func<object?[], WorkbookContext, object?> run, bool passErrors = false, bool passOmitted = false)
        {
            ElementWise.Add(name);
            General(name, min, max, c => c.Calculator.Map(Enumerable.Range(0, c.Count).Select(i => !c.Scope.IsArray && c.Argument(i) is CallNode { Function: "IF" or "CHOOSE" or "SWITCH" or "IFS" or "XLOOKUP" } ? c.Calculator.Operand(c.Argument(i), c.Scope) : Strict.Contains(name) && c.Raw(i) is CellRange { Area.IsSingleCell: false } ? ExcelError.Value : c.Raw(i)).ToArray(), c.Scope, v =>
            {
                if (Strict.Contains(name))
                {
                    if (!v.Any(x => x is ExcelError) && v.Any(x => x is bool)) return ExcelError.Value;
                }
                if (passOmitted) for (int i = 1; i < v.Length; i++) if (c.IsOmitted(i)) v[i] = Omitted;
                if (!passErrors && FirstError(v, run, c.Calculator.Book) is { } error) return error;
                try { return run(v, c.Calculator.Book); }
                catch (ErrorResult e) { return e.Error; }
            }));
        }

        /// <summary>The first argument that is an error or fails to convert, as Excel converts them one after the other.</summary>
        private static ExcelError? FirstError(object?[] v, Func<object?[], WorkbookContext, object?> run, WorkbookContext book)
        {
            int position = Array.FindIndex(v, x => x is ExcelError);
            if (position < 0) return null;
            if (!v.Take(position).Any(x => x is string)) return (ExcelError)v[position]!;
            // Only the function knows which arguments have to be numbers; it stops at the first one that is not.
            try { run(v, book); }
            catch (ErrorResult e) when (Equals(e.Error, ExcelError.Value)) { return e.Error; }
            catch (Exception e) when (e is not UnsupportedFormulaException) { }
            return (ExcelError)v[position]!;
        }

        public static object? Call(Calculator calculator, CallNode call, Scope scope)
        {
            if (!All.TryGetValue(call.Function, out var function)) throw new UnsupportedFormulaException($"Function {call.Function} is not supported.");
            if (call.Arguments.Count < function.min || call.Arguments.Count > function.max) throw new UnsupportedFormulaException($"Function {call.Function} has an unexpected number of arguments.");
            // Most functions take an argument left out between commas as a blank, but not these.
            if ((Strict.Contains(call.Function) || NeedsAll.Contains(call.Function)) && call.Arguments.Take(function.min).Any(a => a is ConstantNode { Value: null })) return ExcelError.NA;
            if (!ElementWise.Contains(call.Function) && !Plain.Contains(call.Function) && !Lifted.ContainsKey(call.Function)) scope = scope with { IsInner = true };
            // Inside SUMPRODUCT and the like, Excel may replace an error by a whole range, depending on the expression.
            if (call.Function is "IFERROR" or "IFNA" && scope is { IsArray: true, IsArrayFormula: false } && calculator.Evaluate(call.Arguments[1], scope) is CellRange { Area.IsSingleCell: false }
                && calculator.Scalar(calculator.Evaluate(call.Arguments[0], scope), scope with { IsArray = false }) is ExcelError) throw new UnsupportedFormulaException($"{call.Function} with a range needs an array formula.");
            if (Plain.Contains(call.Function)) scope = scope with { IsArray = scope.IsArrayFormula };
            Dictionary<int, object?>? known = null;
            if (Lifted.TryGetValue(call.Function, out var isLifted) && (scope.IsArrayFormula || call.Function is not ("IFS" or "SWITCH")))
            {
                var positions = Enumerable.Range(0, call.Arguments.Count).Where(isLifted).ToArray();
                var values = positions.Select(i => Single(i) ? calculator.Scalar(calculator.Evaluate(call.Arguments[i], scope with { IsArray = false }), scope) : calculator.Evaluate(call.Arguments[i], ArgumentsOf(call, scope))).ToArray();
                if (values.Any(v => v is object?[,] { Length: > 1 } || scope.IsArray && v is CellRange { Area.IsSingleCell: false }))
                {
                    // Excel looks for all values or only for the first one, depending on where the function stands.
                    if (scope.IsArrayFormula && call.Function is ("VLOOKUP" or "HLOOKUP" or "XLOOKUP") && !ReferenceEquals(call, scope.Root)) throw new UnsupportedFormulaException($"{call.Function} with several values inside another function is not supported.");
                    return calculator.Map(values, scope, v => calculator.Scalar(Run(positions.Zip(v).ToDictionary(p => p.First, p => p.Second)), scope), keepBlanks: call.Function == "LOOKUP");
                }
                known = positions.Zip(values).ToDictionary(p => p.First, p => p.Second);
            }
            return Run(known);

            // Outside array formulas these look for the first value only, and take several columns only in places like SUMPRODUCT.
            bool Single(int i) => !scope.IsArrayFormula && call.Function is ("VLOOKUP" or "HLOOKUP" or "XLOOKUP") && (i == 0 || !scope.IsArray);

            object? Run(Dictionary<int, object?>? arguments)
            {
                try { return function.run(new Invocation(calculator, call, scope, arguments)); }
                catch (ErrorResult e) { return e.Error; }
            }
        }

        /// <summary>Functions that evaluate their arguments as in an ordinary formula, even inside SUMPRODUCT.</summary>
        private static readonly HashSet<string> Plain = new() { "IF", "IFERROR", "IFNA", "IFS", "SWITCH", "CHOOSE", "LET" };

        /// <summary>
        /// Functions of the former Analysis ToolPak. They take no logical values and no ranges of several cells,
        /// not even in array formulas; but calculated arrays are fine.
        /// </summary>
        private static readonly HashSet<string> Strict = new()
        {
            "SQRTPI", "FACTDOUBLE", "QUOTIENT", "MROUND", "EDATE", "EOMONTH", "WEEKNUM", "YEARFRAC", "DELTA", "GESTEP", "EFFECT", "NOMINAL", "CUMIPMT", "CUMPRINC", "ISEVEN", "ISODD", "RANDBETWEEN", "ERF", "ERF.PRECISE", "ERFC", "ERFC.PRECISE", "CONVERT",
            "DEC2BIN", "DEC2OCT", "DEC2HEX", "BIN2DEC", "BIN2OCT", "BIN2HEX", "OCT2DEC", "OCT2BIN", "OCT2HEX", "HEX2DEC", "HEX2BIN", "HEX2OCT",
            "DISC", "INTRATE", "YIELDDISC", "RECEIVED", "PRICEDISC", "DOLLARDE", "DOLLARFR", "TBILLPRICE", "TBILLYIELD",
        };

        /// <summary>More functions of the Analysis ToolPak, which differ from others only in requiring all arguments.</summary>
        private static readonly HashSet<string> NeedsAll = new()
        {
            "NETWORKDAYS", "WORKDAY", "NETWORKDAYS.INTL", "WORKDAY.INTL", "GCD", "LCM", "MULTINOMIAL", "FVSCHEDULE", "XNPV", "XIRR", "IMSUM", "IMPRODUCT",
        };

        /// <summary>For functions of ranges: the arguments that are single values, for which arrays give one result each.</summary>
        private static readonly Dictionary<string, Func<int, bool>> Lifted = new();

        private static void Lift(string names, Func<int, bool> arguments)
        {
            foreach (var name in names.Split(' ')) Lifted[name] = arguments;
        }

        /// <summary>Stands for an argument left out between commas, where that is not the same as a blank cell.</summary>
        private static readonly object Omitted = new();

        #region helpers

        private static double Num(object? value) => (double)Check(Values.Number(value))!;
        private static double Num(object?[] v, int i, double fallback) => i < v.Length && v[i] != Omitted ? Num(v[i]) : fallback;
        private static string Str(object? value) => (string)Check(Values.Text(value))!;
        /// <summary>A whole argument, rounded down like INT. Which functions do this and which use <see cref="Whole"/> was found by trying.</summary>
        private static int Floored(object? value) => Slot(Num(value)) is var d && Math.Abs(d) < int.MaxValue ? (int)d : throw new ErrorResult(ExcelError.Num);
        private static int Whole(object? value) => Num(value) is var d && Math.Abs(d) < int.MaxValue ? (int)Math.Truncate(d) : throw new ErrorResult(ExcelError.Num);

        /// <summary>
        /// The numbers among the arguments. Inside cells and arrays only true numbers count; values written directly
        /// into the formula are converted.
        /// </summary>
        private static List<double> NumbersIn(Invocation c, int from, int to, bool asArray = false)
        {
            var result = new List<double>();
            var values = Enumerable.Range(from, Math.Max(to - from, 0)).Select(i => asArray ? c.RawArray(i) : c.Raw(i)).ToList();
            // Errors of plain values come first, before those in cells.
            foreach (var value in values) if (value is not (CellRange or object?[,])) Num(value);
            foreach (var value in values)
            {
                switch (value)
                {
                    case CellRange range:
                        foreach (var (_, _, v) in c.Calculator.Cells(range, c.Scope)) if (Check(v) is double d) result.Add(d);
                        break;
                    case object?[,] array:
                        foreach (var v in array) if (Check(v) is double d) result.Add(d);
                        break;
                    case var v:
                        result.Add(Num(v));
                        break;
                }
            }
            return result;
        }

        private static IEnumerable<object?> AllValues(Invocation c, int from = 0)
        {
            for (int i = from; i < c.Count; i++)
            {
                switch (c.Raw(i))
                {
                    case CellRange range: foreach (var (_, _, v) in c.Calculator.Cells(range, c.Scope)) yield return v; break;
                    case object?[,] array: foreach (var v in array) yield return v; break;
                    case var v: yield return v; break;
                }
            }
        }

        private static object Average(List<double> n) => n.Count == 0 ? ExcelError.Div0 : Sum(n) / n.Count;
        private static double Sum(List<double> n) => n.Count == 0 ? 0 : Values.AddLast(n.Take(n.Count - 1).Sum(), n[^1]);
        private static object Deviation(List<double> n, bool sample, bool root)
        {
            int divisor = sample ? n.Count - 1 : n.Count;
            if (divisor < 1) return ExcelError.Div0;
            double mean = n.Average(), variance = n.Sum(x => (x - mean) * (x - mean)) / divisor;
            return root ? Math.Sqrt(variance) : variance;
        }

        private static double Round(double value, int digits, Func<decimal, decimal> round)
        {
            if (Math.Abs(value) >= 1e27 || digits > 27) return value;
            if (digits < -27) return 0;
            // Decimal arithmetic on 15 significant digits rounds 2.675 up, as Excel does.
            decimal scale = 1;
            for (int i = 0; i < Math.Abs(digits); i++) scale *= 10;
            decimal number = (decimal)value;
            try { return (double)(digits >= 0 ? round(number * scale) / scale : round(number / scale) * scale); }
            catch (OverflowException) { return value; }
        }

        private static decimal HalfAway(decimal d) => Math.Round(d, 0, MidpointRounding.AwayFromZero);
        private static decimal Away(decimal d) => d < 0 ? Math.Floor(d) : Math.Ceiling(d);

        /// <summary>Round down, taking a value that is whole in its first 15 digits as whole (0.7/0.1 is just below 7).</summary>
        /// <summary>Positions, digits and the like: rounded down, but up to 2^-22 below a whole number counts as that number.</summary>
        private static double Slot(double d) => Math.Floor(d + 1 / 4194304d);

        /// <summary>The same for numbers of digits, where negative ones are rounded towards zero.</summary>
        private static double Digits(double d) => d < 0 ? -Slot(-d) : Slot(d);

        private static double Floor(double d) => d == Math.Floor(d) || Math.Abs(d) >= 1e15 ? Math.Floor(d) : Math.Floor(Values.Round15(d));

        /// <summary>Round a quotient. Where its last digits decide about a half, Excel follows no rule known here.</summary>
        private static double Nearest(double quotient)
        {
            double result = Math.Floor(quotient + 0.5);
            return result == Math.Floor(Values.Round15(quotient) + 0.5) ? result : throw new UnsupportedFormulaException("Whether the number is halfway between two multiples depends on its last digits.");
        }

        private static object Multiple(double value, double step, Func<double, double, double> count)
        {
            if (step == 0) return 0d;
            if (value > 0 && step < 0) return ExcelError.Num;
            if (Math.Abs(value / step) >= 1e15) throw new UnsupportedFormulaException("The number is too large to round.");
            return count(value, step) * step;
        }

        /// <summary>Evaluate the range/criterion pairs of the ...IFS functions into matching offsets.</summary>
        private static IEnumerable<(int row, int column)> Matches(Invocation c, int first, CellArea shape)
        {
            var tests = new List<(CellRange range, Func<object?, bool> test)>();
            for (int i = first; i + 1 < c.Count; i += 2)
            {
                var range = c.Range(i);
                if (range.Area.Row2 - range.Area.Row1 != shape.Row2 - shape.Row1 || range.Area.Column2 - range.Area.Column1 != shape.Column2 - shape.Column1) throw new ErrorResult(ExcelError.Value);
                tests.Add((range, Values.Criterion(c.Value(i + 1))));
            }

            HashSet<(int, int)>? kept = null;
            foreach (var (range, test) in tests)
            {
                IEnumerable<(int, int)> found;
                if (test(null))
                {
                    // Blank cells match as well, so every position has to be looked at; stop where the data ends.
                    int rows = Math.Min(shape.Row2 - shape.Row1, c.Calculator.Book.Sheets.Max(s => c.Calculator.UsedArea(s)?.Row2 ?? 1)), columns = shape.Column2 - shape.Column1;
                    if (range.Area.Row2 - range.Area.Row1 > rows && c.Count == first + 2 && first == 0) throw new UnsupportedFormulaException("Counting blanks in whole columns is not supported.");
                    if ((long)(rows + 1) * (columns + 1) > 5_000_000) throw new UnsupportedFormulaException("The range is too large.");
                    var values = c.Calculator.Cells(range, c.Scope).ToDictionary(v => (v.row - range.Area.Row1, v.column - range.Area.Column1), v => v.value);
                    found = from r in Enumerable.Range(0, rows + 1) from k in Enumerable.Range(0, columns + 1) where test(values.GetValueOrDefault((r, k))) select (r, k);
                }
                else
                {
                    found = c.Calculator.Cells(range, c.Scope).Where(v => test(v.value)).Select(v => (v.row - range.Area.Row1, v.column - range.Area.Column1));
                }
                if (kept == null) kept = found.ToHashSet(); else kept.IntersectWith(found);
            }
            return kept ?? [];
        }

        private static List<double> NumbersWhere(Invocation c, CellRange values, int firstPair, CellArea shape)
        {
            var result = new List<double>();
            var matches = Matches(c, firstPair, shape);
            foreach (var (row, column) in matches.Order())
            {
                if (Check(c.Calculator.CellValue(values.Sheet, values.Area.Row1 + row, values.Area.Column1 + column, c.Scope.Depth)) is double d) result.Add(d);
            }
            return result;
        }

        /// <summary>
        /// Position of a value in a list, or -1. Mode 0 is exact, 1 the largest value not above, -1 the smallest not
        /// below. Unsorted data is refused, because Excel's result then depends on its search order.
        /// </summary>
        private static int Find(object? wanted, LookupList list, int mode, bool wildcards)
        {
            Check(wanted);
            wanted ??= 0d;
            if (mode == 0)
            {
                if (wildcards && wanted is string pattern && pattern.IndexOfAny(['*', '?', '~']) >= 0)
                {
                    var regex = Values.Wildcard(pattern, whole: true);
                    return Index(list, v => v is string s && regex.IsMatch(s));
                }
                return list.IndexOf(wanted);
            }

            return list.LastNotBeyond(wanted, mode) ?? throw new UnsupportedFormulaException("An approximate lookup needs sorted data.");
        }

        private static int Index(IReadOnlyList<object?> list, Func<object?, bool> test)
        {
            for (int i = 0; i < list.Count; i++) if (test(list[i])) return i;
            return -1;
        }

        /// <summary>A list from an argument that is one row or one column; whole columns end with the data.</summary>
        private static LookupList List(Invocation c, int i, bool asArray = false)
        {
            var raw = asArray ? c.RawArray(i) : c.Raw(i);
            if (raw is CellRange range)
            {
                if (range.Area.Row1 != range.Area.Row2 && range.Area.Column1 != range.Area.Column2) throw new ErrorResult(ExcelError.NA);
                raw = Trim(c, range);
            }
            Check(raw);
            var list = c.Calculator.ListOf(raw, c.Scope);
            return list.IsLine ? list : throw new ErrorResult(ExcelError.NA);
        }

        private static CellRange Trim(Invocation c, CellRange range)
        {
            var used = c.Calculator.UsedArea(range.Sheet) ?? new CellArea(1, 1, 1, 1);
            var a = range.Area;
            return range with { Area = a with { Row2 = Math.Max(a.Row1, Math.Min(a.Row2, used.Row2)), Column2 = Math.Max(a.Column1, Math.Min(a.Column2, used.Column2)) } };
        }

        /// <summary>One element, row, column or part of a range or array, given 0-based positions (null means all).</summary>
        private static object? Pick(Invocation c, object? source, int? row, int? column)
        {
            if (source is CellRange range)
            {
                var a = range.Area;
                if (row > a.Row2 - a.Row1 || column > a.Column2 - a.Column1) return ExcelError.Ref;
                if (row is { } r) a = a with { Row1 = a.Row1 + r, Row2 = a.Row1 + r };
                if (column is { } k) a = a with { Column1 = a.Column1 + k, Column2 = a.Column1 + k };
                return range with { Area = a };
            }
            var array = c.Calculator.Array(source, c.Scope);
            if (row >= array.GetLength(0) || column >= array.GetLength(1)) return ExcelError.Ref;
            if (row is { } i && column is { } j) return array[i, j];
            var result = new object?[row == null ? array.GetLength(0) : 1, column == null ? array.GetLength(1) : 1];
            for (int m = 0; m < result.GetLength(0); m++) for (int n = 0; n < result.GetLength(1); n++) result[m, n] = array[row ?? m, column ?? n];
            return result;
        }

        private static object? Lookup(Invocation c, bool vertical)
        {
            var table = c.Raw(1);
            Check(table);
            var wanted = Check(c.Value(0));
            // What is wrong in a cell with the position matters only once the value is found, and then counts as a wrong position.
            double position = c.Argument(2) is ReferenceNode ? Values.Number(c.Value(2)) is double n ? n : double.PositiveInfinity : c.Number(2);
            position = Slot(position);
            int size = table is CellRange r ? (vertical ? r.Area.Column2 - r.Area.Column1 : r.Area.Row2 - r.Area.Row1) + 1 : c.Calculator.Array(table, c.Scope).GetLength(vertical ? 1 : 0);
            bool approximate = !c.Has(3) || c.Condition(3);
            var keys = Pick(c, table, vertical ? null : 0, vertical ? 0 : null);
            if (keys is CellRange k) keys = Trim(c, k);
            int index = Find(wanted, c.Calculator.ListOf(keys, c.Scope), approximate ? 1 : 0, wildcards: true);
            if (index < 0) return ExcelError.NA;
            if (position < 1) return ExcelError.Value;
            if (position > size) return ExcelError.Ref;
            return c.Calculator.Scalar(Pick(c, table, vertical ? index : (int)position - 1, vertical ? (int)position - 1 : index), c.Scope);
        }

        private static object DateOf(double year, double month, double day, bool uses1904)
        {
            if (year < 1900) year += 1900;
            (month, day) = (Slot(month), Slot(day));
            if (Math.Abs(month) >= 32767) return ExcelError.Num;
            if (day is > 32767 or < -32768) day = 32767;
            double months = Slot(year) * 12 + month - 1;
            if (!(months >= 1900 * 12 && months < 10000 * 12)) return ExcelError.Num;
            return ValidDate(Values.MonthSerial((int)(months / 12), (int)(months % 12) + 1, uses1904) + day - 1, uses1904);
        }

        private static object ValidDate(double serial, bool uses1904) => serial < 0 || serial + (uses1904 ? 1462 : 0) >= 2958466 ? ExcelError.Num : serial;

        private static double DateNumber(object? value) => Num(value) is >= 0 and var serial ? serial : throw new ErrorResult(ExcelError.Num);

        /// <summary>The same day some months later, or the last day of that month if it is shorter or asked for.</summary>
        private static object AddMonths(object? date, object? months, bool uses1904, bool last)
        {
            var from = Values.DateParts(Math.Floor(DateNumber(date)), uses1904);
            long target = from.Year * 12L + from.Month - 1 + Whole(months);
            if (target is < 1900 * 12 or >= 10000 * 12) return ExcelError.Num;
            int year = (int)(target / 12), month = (int)(target % 12) + 1, days = DateTime.DaysInMonth(year, month);
            return ValidDate(Values.MonthSerial(year, month, uses1904) + (last ? days : Math.Min(from.Day, days)) - 1, uses1904);
        }

        private static object Rank(Invocation c)
        {
            double value = c.Number(0);
            var numbers = c.Calculator.Cells(c.Range(1), c.Scope).Select(v => Check(v.value)).OfType<double>().ToList();
            if (!numbers.Contains(value)) return ExcelError.NA;
            return (double)numbers.Count(n => c.Number(2, 0) == 0 ? n > value : n < value) + 1;
        }

        /// <summary>
        /// Whether a hidden row is taken as filtered out rather than hidden by the user. While a list on the sheet is
        /// filtered, Excel does so for all hidden rows.
        /// </summary>
        private static bool IsFiltered(SheetContext sheet, int row)
        {
            if (sheet.Xml.GetFirstChild<DocumentFormat.OpenXml.Spreadsheet.AutoFilter>()?.HasChildren == true) return true;
            var filtered = sheet.Part.TableDefinitionParts.Select(p => p.Table!).Where(t => t.AutoFilter?.HasChildren == true).Select(t => CellArea.Parse(t.Reference!.Value!)).ToList();
            if (filtered.Count == 0) return false;
            if (filtered.Any(a => row >= a.Row1 && row <= a.Row2)) return true;
            throw new UnsupportedFormulaException("SUBTOTAL over a hidden row outside a filtered table is not supported.");
        }

        private static object? Subtotal(Invocation c)
        {
            int kind = Whole(c.Value(0));
            var numbers = new List<double>();
            int filled = 0;
            for (int i = 1; i < c.Count; i++)
            {
                var range = c.Range(i);
                foreach (var (row, column, cell) in range.Sheet.ReadCells(range.Area))
                {
                    if (range.Sheet.FindRow(row)?.Hidden?.Value == true && (kind > 100 || IsFiltered(range.Sheet, row))) continue;
                    if (cell.CellFormula != null && Regex.IsMatch(c.Calculator.TextOf(cell), @"\b(SUBTOTAL|AGGREGATE)\(", RegexOptions.IgnoreCase)) continue;
                    var value = c.Calculator.ValueOf(range.Sheet, row, column, cell, c.Scope.Depth);
                    if (value != null) filled++;
                    if (kind % 100 is 2 or 3 && value is ExcelError) continue;
                    if (Check(value) is double d) numbers.Add(d);
                }
            }
            return (kind > 100 ? kind - 100 : kind) switch
            {
                2 => (double)numbers.Count,
                3 => (double)filled,
                >= 1 and <= 11 and var function => Summary(function, numbers),
                _ => ExcelError.Value,
            };
        }

        /// <summary>Combine conditions; text in cells is ignored, and without any condition the result is an error.</summary>
        private static object Logical(Invocation c, Func<IEnumerable<bool>, bool> combine)
        {
            var conditions = new List<bool>();
            for (int i = 0; i < c.Count; i++) if (c.Raw(i) is ExcelError error) return error; // before those in cells
            for (int i = 0; i < c.Count; i++)
            {
                if (c.Raw(i) is CellRange or object?[,])
                {
                    foreach (var v in c.Array(i)) if (Check(v) is double or bool) conditions.Add((bool)Values.Condition(v));
                }
                else
                {
                    var value = Check(c.Value(i));
                    if (value is not string text) conditions.Add((bool)Check(Values.Condition(value))!);
                    else if (text.ToUpperInvariant() is "TRUE" or "FALSE") conditions.Add(text.Length == 4); // other text is passed over
                }
            }
            return conditions.Count == 0 ? ExcelError.Value : combine(conditions);
        }

        #endregion

        static Functions()
        {
            const int Many = 255;
            RegisterNumbers();
            RegisterTexts();
            RegisterArrays();
            RegisterDistributions();
            RegisterMatrices();
            RegisterUnits();
            RegisterRest();
            RegisterBonds();
            RegisterComplex();
            RegisterTests();
            RegisterInformation();

            // Totals
            General("SUM", 1, Many, c => Sum(Numbers(c)));
            General("AVERAGE", 1, Many, c => Average(Numbers(c)));
            General("MAX", 1, Many, c => Numbers(c).DefaultIfEmpty().Max());
            General("MIN", 1, Many, c => Numbers(c).DefaultIfEmpty().Min());
            General("PRODUCT", 1, Many, c => Numbers(c) is { Count: > 0 } n ? n.Aggregate((a, b) => a * b) : 0d);
            General("MEDIAN", 1, Many, c => Median(Numbers(c)));
            General("STDEV STDEV.S", 1, Many, c => Deviation(Numbers(c), true, true));
            General("STDEVP STDEV.P", 1, Many, c => Deviation(Numbers(c), false, true));
            General("VAR VAR.S", 1, Many, c => Deviation(Numbers(c), true, false));
            General("VARP VAR.P", 1, Many, c => Deviation(Numbers(c), false, false));
            General("COUNT", 1, Many, c =>
            {
                double count = 0;
                for (int i = 0; i < c.Count; i++)
                {
                    var raw = c.Raw(i);
                    if (raw is CellRange r) count += c.Calculator.Cells(r, c.Scope).Count(v => v.value is double);
                    else if (raw is object?[,] a) count += a.Cast<object?>().Count(v => v is double);
                    else if (raw is not ExcelError && Values.Number(raw) is double) count++;
                }
                return count;
            });
            General("COUNTA", 1, Many, c => (double)Enumerable.Range(0, c.Count).Sum(i => c.Raw(i) switch
            {
                CellRange range => c.Calculator.Cells(range, c.Scope).Count(v => v.value != null),
                object?[,] array => array.Length, // blanks in calculated arrays count
                _ => c.IsOmitted(i) ? 0 : 1,
            }));
            General("COUNTBLANK", 1, 1, c =>
            {
                var range = c.Range(0);
                double size = (double)(range.Area.Row2 - range.Area.Row1 + 1) * (range.Area.Column2 - range.Area.Column1 + 1);
                return size - c.Calculator.Cells(range, c.Scope).Count(v => v.value is not (null or ""));
            });
            General("SUBTOTAL", 2, Many, Subtotal);
            General("LARGE", 2, 2, c => PlainFirst(c, 1) ?? (c.Number(1) is var k ? At(Numbers(c, 0, 1).OrderDescending().ToList(), k) : (object)ExcelError.Num));
            General("SMALL", 2, 2, c => c.Number(1) is var k && Numbers(c, 0, 1) is var n && k <= n.Count ? At(n.Order().ToList(), Math.Floor(k)) : ExcelError.Num);
            General("RANK RANK.EQ", 2, 3, Rank);
            General("SUMPRODUCT", 1, Many, c =>
            {
                var arrays = Enumerable.Range(0, c.Count).Select(c.ArrayExpression).ToList();
                if (arrays.Any(a => a.GetLength(0) != arrays[0].GetLength(0) || a.GetLength(1) != arrays[0].GetLength(1))) return ExcelError.Value;
                double sum = 0;
                for (int r = 0; r < arrays[0].GetLength(0); r++)
                {
                    for (int k = 0; k < arrays[0].GetLength(1); k++)
                    {
                        double product = 1;
                        foreach (var a in arrays) product *= Check(a[r, k]) is double d ? d : 0;
                        sum += product;
                    }
                }
                return sum;
            });

            // Conditional totals. Unlike SUM, these keep a remainder at the limit of the precision.
            General("SUMIF", 2, 3, c => If(c).Sum());
            General("AVERAGEIF", 2, 3, c => AverageWhere(If(c)));
            General("COUNTIF", 2, 2, c => (double)Matches(c, 0, c.Range(0).Area).Count());
            General("COUNTIFS", 2, Many, c => (double)Matches(c, 0, c.Range(0).Area).Count());
            General("SUMIFS", 3, Many, c => Ifs(c).Sum());
            General("AVERAGEIFS", 3, Many, c => AverageWhere(Ifs(c)));
            General("MAXIFS", 3, Many, c => Ifs(c).DefaultIfEmpty().Max());
            General("MINIFS", 3, Many, c => Ifs(c).DefaultIfEmpty().Min());

            // Conditions. Only the chosen branch is evaluated.
            General("IF", 2, 3, c =>
            {
                var condition = c.Raw(0);
                if (condition is object?[,] || c.Scope.IsArrayFormula && condition is CellRange { Area.IsSingleCell: false })
                {
                    return c.Calculator.Map(Enumerable.Range(0, 3).Select(i => c.Has(i) ? c.Raw(i) : (object)false).ToArray(), c.Scope with { IsArray = true }, v => Values.Condition(v[0]) switch { true => v[1], false => v[2], var e => e });
                }
                return c.Condition(0) ? c.Raw(1) : c.Has(2) ? c.Raw(2) : false;
            });
            General("IFS", 2, Many, c =>
            {
                for (int i = 0; i + 1 < c.Count; i += 2) if (c.Condition(i)) return c.Raw(i + 1);
                return ExcelError.NA;
            });
            General("SWITCH", 3, Many, c =>
            {
                var value = Check(c.Value(0)) ?? 0d;
                int i = 1;
                for (; i + 1 < c.Count; i += 2) if (Values.AreEqual(value, Check(c.Value(i)) ?? 0d)) return c.Raw(i + 1);
                return i < c.Count ? c.Raw(i) : ExcelError.NA;
            });
            General("CHOOSE", 2, Many, c => c.Raw(0) is object?[,] || c.Scope.IsArrayFormula && c.Raw(0) is CellRange { Area.IsSingleCell: false }
                ? c.Calculator.Map(Enumerable.Range(0, c.Count).Select(c.Raw).ToArray(), c.Scope with { IsArray = true }, v => Values.Number(v[0]) switch { double n => n >= 1 && n < v.Length ? v[(int)n] : ExcelError.Value, var e => e })
                : c.Number(0) is var n && n >= 1 && n < c.Count ? c.Raw((int)n) : ExcelError.Value);
            // Excel shortens calculated arrays here in ways that depend on the expression.
            foreach (var name in new[] { "IFERROR", "IFNA" })
            {
                var error = name == "IFNA" ? ExcelError.NA : null;
                General(name, 2, 2, c =>
                {
                    var value = c.Raw(0);
                    bool isArray = value is object?[,] { Length: > 1 };
                    if (isArray && !c.Scope.IsArrayFormula && c.Argument(0) is not CallNode { Function: not ("IFERROR" or "IFNA") }) throw new UnsupportedFormulaException($"{name} with a calculated array needs an array formula.");
                    if (isArray || c.Scope.IsArray && value is CellRange { Area.IsSingleCell: false }) return c.Calculator.Map(value, c.Raw(1), c.Scope, (x, y) => Applies(x) ? y : x);
                    // A single value decides as a whole which of both is the result.
                    value = c.Calculator.Scalar(value, c.Scope);
                    if (!Applies(value)) return value;
                    var other = c.Raw(1);
                    if (other is object?[,] { Length: > 1 } && !c.Scope.IsArrayFormula) throw new UnsupportedFormulaException($"{name} with an array needs an array formula.");
                    return c.Scope.IsArray && other is CellRange { Area.IsSingleCell: false } ? c.Calculator.Array(other, c.Scope) : other is object?[,] ? other : c.Calculator.Scalar(other, c.Scope);
                });
                bool Applies(object? value) => value is ExcelError e && (error == null || e.Equals(error));
            }
            General("AND", 1, Many, c => Logical(c, v => v.All(x => x)));
            General("OR", 1, Many, c => Logical(c, v => v.Any(x => x)));
            General("XOR", 1, Many, c => Logical(c, v => v.Count(x => x) % 2 == 1));
            Scalar("NOT", 1, 1, (v, _) => !(bool)Check(Values.Condition(v[0]))!);
            Scalar("TRUE", 0, 0, (_, _) => true);
            Scalar("FALSE", 0, 0, (_, _) => false);
            Scalar("NA", 0, 0, (_, _) => ExcelError.NA);
            Scalar("ISBLANK", 1, 1, (v, _) => v[0] is null, passErrors: true);
            Scalar("ISERROR", 1, 1, (v, _) => v[0] is ExcelError, passErrors: true);
            Scalar("ISERR", 1, 1, (v, _) => v[0] is ExcelError && !ExcelError.NA.Equals(v[0]), passErrors: true);
            Scalar("ISNA", 1, 1, (v, _) => ExcelError.NA.Equals(v[0]), passErrors: true);
            Scalar("ISNUMBER", 1, 1, (v, _) => v[0] is double, passErrors: true);
            Scalar("ISTEXT", 1, 1, (v, _) => v[0] is string, passErrors: true);
            Scalar("ISNONTEXT", 1, 1, (v, _) => v[0] is not string, passErrors: true);
            Scalar("ISLOGICAL", 1, 1, (v, _) => v[0] is bool, passErrors: true);
            // N and T take the first cell of a range.
            General("N", 1, 1, c => c.Calculator.Map(First(c), c.Scope, v => v switch { double d => d, true => 1d, ExcelError e => e, _ => 0d }));

            // Numbers
            Scalar("ABS", 1, 1, (v, _) => Math.Abs(Num(v[0])));
            Scalar("SIGN", 1, 1, (v, _) => (double)Math.Sign(Num(v[0])));
            Scalar("INT", 1, 1, (v, _) => Floor(Num(v[0])));
            Scalar("SQRT", 1, 1, (v, _) => Num(v[0]) is >= 0 and var d ? Math.Sqrt(d) : ExcelError.Num);
            Scalar("POWER", 2, 2, (v, _) => Values.Binary("^", Num(v[0]), Num(v[1])));
            Scalar("EXP", 1, 1, (v, _) => Values.Finite(Math.Exp(Num(v[0]))));
            Scalar("LN", 1, 1, (v, _) => Num(v[0]) is > 0 and var d ? Math.Log(d) : ExcelError.Num);
            Scalar("LOG10", 1, 1, (v, _) => Num(v[0]) is > 0 and var d ? Math.Log10(d) : ExcelError.Num);
            Scalar("PI", 0, 0, (_, _) => Math.PI);
            Scalar("MOD", 2, 2, (v, _) =>
            {
                double a = Num(v[0]), b = Num(v[1]);
                if (b == 0) return ExcelError.Div0;
                if (Math.Abs(a / b) >= 1e12) throw new UnsupportedFormulaException("The numbers are too large or small for MOD.");
                double rest = a % b;
                return rest != 0 && rest < 0 != b < 0 ? rest + b : rest;
            });
            Scalar("ROUND", 2, 2, (v, _) => Round(Num(v[0]), (int)Math.Clamp(Digits(Num(v[1])), -1000, 1000), HalfAway));
            Scalar("ROUNDUP", 2, 2, (v, _) => Round(Num(v[0]), Whole(v[1]), Away));
            Scalar("ROUNDDOWN", 2, 2, (v, _) => Round(Num(v[0]), Whole(v[1]), Math.Truncate));
            Scalar("TRUNC", 1, 2, (v, _) => Round(Num(v[0]), (int)Num(v, 1, 0), Math.Truncate));
            Scalar("CEILING", 2, 2, (v, _) => Multiple(Num(v[0]), Num(v[1]), (value, step) => -Floor(-value / step)));
            Scalar("FLOOR", 2, 2, (v, _) => Num(v[1]) == 0 && Num(v[0]) != 0 ? ExcelError.Div0 : Multiple(Num(v[0]), Num(v[1]), (value, step) => Floor(value / step)));
            Scalar("MROUND", 2, 2, (v, _) => Num(v[0]) * Num(v[1]) < 0 ? ExcelError.Num : Multiple(Num(v[0]), Num(v[1]), (value, step) => Nearest(value / step)));

            // Text
            Scalar("LEN", 1, 1, (v, _) => (double)Str(v[0]).Length);
            Scalar("LEFT", 1, 2, (v, _) => Slot(Num(v, 1, 1)) is >= 0 and var n && Str(v[0]) is var s ? s[..(int)Math.Min(n, s.Length)] : ExcelError.Value);
            Scalar("RIGHT", 1, 2, (v, _) => Slot(Num(v, 1, 1)) is >= 0 and var n && Str(v[0]) is var s ? s[(s.Length - (int)Math.Min(n, s.Length))..] : ExcelError.Value);
            Scalar("MID", 3, 3, (v, _) =>
            {
                string s = Str(v[0]);
                double start = Math.Floor(Num(v[1])), length = Math.Floor(Num(v[2]));
                if (start < 1 || length < 0) return ExcelError.Value;
                return start > s.Length ? "" : s.Substring((int)start - 1, (int)Math.Min(length, s.Length - start + 1));
            });
            Scalar("UPPER", 1, 1, (v, _) => Str(v[0]).ToUpperInvariant());
            Scalar("LOWER", 1, 1, (v, _) => Str(v[0]).ToLowerInvariant());
            // As in Japanese Excel, full-width spaces count too; a run of spaces is reduced to its first one.
            Scalar("TRIM", 1, 1, (v, _) => Regex.Replace(Str(v[0]).Trim(' ', '\u3000'), "[ \u3000]+", m => m.Value[..1]));
            Scalar("EXACT", 2, 2, (v, _) => Str(v[0]) == Str(v[1]));
            Scalar("REPT", 2, 2, (v, _) => Whole(v[1]) is >= 0 and var n && Str(v[0]) is var s && (long)s.Length * n <= 32767 ? string.Concat(Enumerable.Repeat(s, n)) : ExcelError.Value);
            Scalar("SUBSTITUTE", 3, 4, (v, _) =>
            {
                string s = Str(v[0]), old = Str(v[1]), with = Str(v[2]);
                if (old == "") return s;
                if (v.Length < 4) return s.Replace(old, with, StringComparison.Ordinal);
                int wanted = Floored(v[3]), position = -old.Length;
                if (wanted < 1) return ExcelError.Value;
                for (int n = 0; n < wanted; n++)
                {
                    position = s.IndexOf(old, position + old.Length, StringComparison.Ordinal);
                    if (position < 0) return s;
                }
                return s.Remove(position, old.Length).Insert(position, with);
            });
            Scalar("REPLACE", 4, 4, (v, _) =>
            {
                string s = Str(v[0]);
                int start = Floored(v[1]), length = Floored(v[2]);
                if (start < 1 || length < 0) return ExcelError.Value;
                start = Math.Min(start - 1, s.Length);
                return s[..start] + Str(v[3]) + s[Math.Min((int)Math.Min((long)start + length, int.MaxValue), s.Length)..];
            });
            Scalar("FIND", 2, 3, (v, _) => Position(v, (text, start) => text.IndexOf(Str(v[0]), start, StringComparison.Ordinal)));
            Scalar("SEARCH", 2, 3, (v, _) => Position(v, (text, start) => Values.Wildcard(Str(v[0]), whole: false).Match(text, start) is { Success: true } m ? m.Index : -1));
            Scalar("TEXT", 2, 2, (v, book) => Values.Format(v[0], Str(v[1]), book.Uses1904));
            Scalar("VALUE", 1, 1, (v, _) => Values.Number(v[0]));
            General("T", 1, 1, c => c.Calculator.Map(First(c), c.Scope, v => v switch { string s => s, ExcelError e => e, _ => "" }));
            Scalar("CONCATENATE", 1, Many, (v, _) => string.Concat(v.Select(Str)));
            General("CONCAT", 1, Many, c =>
            {
                CheckValues(c, 0);
                return string.Concat(AllValues(c).Select(Str));
            });
            // Errors of plain values come before those in cells.
            static void CheckValues(Invocation c, int first)
            {
                for (int i = first; i < c.Count; i++) if (c.Raw(i) is ExcelError error) throw new ErrorResult(error);
            }
            General("TEXTJOIN", 3, Many, c =>
            {
                if (c.Raw(0) is ExcelError error) return error;
                bool skip = c.IsOmitted(1) || c.Condition(1);
                CheckValues(c, 2);
                // Blank cells matter here when they are not skipped.
                var texts = Enumerable.Range(2, c.Count - 2).SelectMany(i => c.Array(i).Cast<object?>()).Select(Str);
                // Several separators take turns.
                var separators = c.Array(0).Cast<object?>().Select(Str).ToArray();
                var all = new System.Text.StringBuilder();
                int count = 0;
                foreach (string text in skip ? texts.Where(t => t != "") : texts) all.Append(count++ == 0 ? "" : separators[(count - 2) % separators.Length]).Append(text);
                return all.ToString();
            });

            // Dates
            General("TODAY", 0, 0, c => Values.Serial(c.Calculator.Now.Date, c.Calculator.Book.Uses1904));
            General("NOW", 0, 0, c => Values.Serial(c.Calculator.Now, c.Calculator.Book.Uses1904));
            Scalar("DATE", 3, 3, (v, book) => DateOf(Num(v[0]), Num(v[1]), Num(v[2]), book.Uses1904));
            Scalar("TIME", 3, 3, (v, _) => v.Any(p => Num(p) > 32767) ? ExcelError.Num : (TimePart(v[0]) * 3600 + TimePart(v[1]) * 60 + TimePart(v[2])) / 86400 is >= 0 and var t ? t % 1 : ExcelError.Num);
            // Excel holds the parts in 16 bits.
            static double TimePart(object? value) => Slot(Num(value)) is var d && d >= -32768 ? d : d >= -65536 ? d + 65536 : throw new UnsupportedFormulaException("The part of the time is too large.");
            Scalar("TIMEVALUE", 1, 1, (v, _) => v[0] is not string text ? ExcelError.Value : Values.Time(text) is { } time ? time % 1 : text.Any(char.IsDigit) ? throw new UnsupportedFormulaException($"Reading '{text}' as a time depends on the locale.") : ExcelError.Value);
            Scalar("YEAR", 1, 1, (v, book) => (double)Day(v[0], book).Year);
            Scalar("MONTH", 1, 1, (v, book) => (double)Day(v[0], book).Month);
            Scalar("DAY", 1, 1, (v, book) => (double)Day(v[0], book).Day);
            Scalar("HOUR", 1, 1, (v, _) => Math.Floor(Seconds(v[0]) / 3600));
            Scalar("MINUTE", 1, 1, (v, _) => Math.Floor(Seconds(v[0]) / 60) % 60);
            Scalar("SECOND", 1, 1, (v, _) => Seconds(v[0]) % 60);
            Scalar("DAYS", 2, 2, (v, _) => Math.Floor(Num(v[0])) - Math.Floor(Num(v[1])));
            Scalar("EDATE", 2, 2, (v, book) => AddMonths(v[0], v[1], book.Uses1904, last: false));
            Scalar("EOMONTH", 2, 2, (v, book) => AddMonths(v[0], v[1], book.Uses1904, last: true));
            Scalar("WEEKDAY", 1, 2, (v, book) =>
            {
                int day = Day(v[0], book).Weekday; // Sunday is 0
                return (int)Slot(Num(v, 1, 1)) switch { 1 or 17 => day + 1d, 2 or 11 => (day + 6) % 7 + 1d, 3 => (double)((day + 6) % 7), >= 12 and <= 16 and var t => (day + 17 - t) % 7 + 1d, _ => ExcelError.Num };
            });

            // Lookup
            General("VLOOKUP", 3, 4, c => Lookup(c, vertical: true));
            General("HLOOKUP", 3, 4, c => Lookup(c, vertical: false));
            General("MATCH", 2, 3, c =>
            {
                int mode = c.Has(2) ? Math.Sign(c.Number(2)) : 1;
                int index = Find(c.Value(0), List(c, 1), mode, wildcards: true);
                return index < 0 ? ExcelError.NA : index + 1d;
            });
            General("INDEX", 2, 3, c =>
            {
                var source = c.RawArray(0);
                Check(source);
                if (source == null) throw new UnsupportedFormulaException("INDEX of a blank is not supported.");
                double first = Slot(c.Number(1)), second = Slot(c.Number(2, 0));
                if (first < 0 || second < 0) return ExcelError.Value;
                int rows = source is CellRange r ? r.Area.Row2 - r.Area.Row1 + 1 : c.Calculator.Array(source, c.Scope).GetLength(0);
                // With a single row, one position means the column.
                if (rows == 1 && !c.Has(2)) (first, second) = (0, first);
                return Pick(c, source, first < 1 ? null : (int)first - 1, second < 1 ? null : (int)second - 1);
            });
            General("XLOOKUP", 3, 6, c =>
            {
                var keys = c.RawArray(1);
                bool vertical = keys is CellRange k ? k.Area.Column1 == k.Area.Column2 : c.Calculator.Array(keys, c.Scope).GetLength(1) == 1;
                int index = FindItem(c, 4);
                if (index < 0) return c.IsOmitted(3) ? ExcelError.NA : c.Raw(3) is CellRange { Area.IsSingleCell: false } ? throw new UnsupportedFormulaException("XLOOKUP with a range as replacement is not supported.") : c.Raw(3);
                return Pick(c, c.RawArray(2), vertical ? index : null, vertical ? null : index);
            });
            General("XMATCH", 2, 4, c => FindItem(c, 2) is >= 0 and var index ? index + 1d : ExcelError.NA);
            General("ROW", 0, 1, c => c.Count == 0 ? (double)c.Scope.Row : Series(c, c.Range(0).Area, rows: true));
            General("COLUMN", 0, 1, c => c.Count == 0 ? (double)c.Scope.Column : Series(c, c.Range(0).Area, rows: false));
            General("ROWS", 1, 1, c => c.RawArray(0) is CellRange r ? r.Area.Row2 - r.Area.Row1 + 1d : Check(c.RawArray(0)) is var v ? (double)c.Calculator.Array(v, c.Scope).GetLength(0) : 0d);
            General("COLUMNS", 1, 1, c => c.RawArray(0) is CellRange r ? r.Area.Column2 - r.Area.Column1 + 1d : Check(c.RawArray(0)) is var v ? (double)c.Calculator.Array(v, c.Scope).GetLength(1) : 0d);

            // Here -1 means the next smaller and 1 the next larger item, and the data need not be sorted.
            static int FindItem(Invocation c, int modes)
            {
                int mode = (int)c.Number(modes, 0), direction = (int)c.Number(modes + 1, 1);
                if (direction is 2 or -2) throw new UnsupportedFormulaException("Binary search modes are not supported.");
                if (direction is not (1 or -1)) throw new ErrorResult(ExcelError.Value);
                var list = List(c, 1, asArray: true);
                if (direction < 0) list = list.Reversed();
                if (mode is not (0 or 2 or 1 or -1)) throw new ErrorResult(ExcelError.Value);
                var wanted = Check(c.Value(0));
                int index = wanted == null || mode is 1 or -1 ? list.Nearest(wanted, mode == 2 ? 0 : mode) : Find(wanted, list, 0, wildcards: mode == 2);
                // The cells below the data are left out of the list, but blanks can be a match.
                if ((index < 0 || direction < 0 && list[index] == null) && (wanted == null || mode == 1) && c.RawArray(1) is CellRange all && all.Area != Trim(c, all).Area) throw new UnsupportedFormulaException("Finding blanks in whole columns is not supported.");
                return direction < 0 && index >= 0 ? list.Count - 1 - index : index;
            }
            Lift("IFS SWITCH", _ => true);
            Lift("VLOOKUP HLOOKUP", i => i != 1);
            Lift("MATCH", i => i != 1);
            Lift("XMATCH XLOOKUP LOOKUP", i => i == 0);
            Lift("LARGE SMALL PERCENTILE PERCENTILE.INC PERCENTILE.EXC QUARTILE QUARTILE.INC QUARTILE.EXC PERCENTRANK PERCENTRANK.INC PERCENTRANK.EXC", i => i > 0);
            Lift("RANK RANK.EQ RANK.AVG", i => i != 1);
            Lift("AGGREGATE", i => i is 0 or 1 or 3);
            Lift("COUNTIF SUMIF AVERAGEIF", i => i == 1);
            Lift("COUNTIFS", i => i % 2 == 1);
            Lift("SUMIFS AVERAGEIFS MAXIFS MINIFS", i => i > 0 && i % 2 == 0);

            static object? First(Invocation c) => c.Raw(0) switch
            {
                CellRange r => c.Calculator.CellValue(r.Sheet, r.Area.Row1, r.Area.Column1, c.Scope.Depth),
                var v => v,
            };
            static object AverageWhere(List<double> n) => n.Count == 0 ? ExcelError.Div0 : n.Sum() / n.Count;
            static (int Year, int Month, int Day, int Hour, int Minute, int Second, int Weekday) Day(object? v, WorkbookContext book) => Values.DateParts(DateNumber(v), book.Uses1904);
            static double Seconds(object? v) => Num(v) is >= 0 and var d ? Math.Round((d - Math.Floor(d)) * 86400) % 86400 : throw new ErrorResult(ExcelError.Num);
            static object At(List<double> sorted, double k) => k >= 1 && k <= sorted.Count ? sorted[(int)Math.Ceiling(k) - 1] : ExcelError.Num;
            static List<double> Numbers(Invocation c, int from = 0, int count = Many) => Functions.NumbersIn(c, from, Math.Min(c.Count, from + count));
            static List<double> If(Invocation c)
            {
                var test = c.Range(0);
                var values = c.IsOmitted(2) ? test : c.Range(2);
                return NumbersWhere(c, values, 0, test.Area);
            }
            static List<double> Ifs(Invocation c) => NumbersWhere(c, c.Range(0), 1, c.Range(0).Area);
            static object Position(object?[] v, Func<string, int, int> find)
            {
                var text = Str(v[1]);
                int start = (int)Math.Clamp(Slot(Num(v, 2, 1)), -1, int.MaxValue);
                if (start < 1 || start > text.Length + 1) return ExcelError.Value;
                int index = find(text, start - 1);
                return index < 0 ? ExcelError.Value : index + 1d;
            }
            static object Series(Invocation c, CellArea a, bool rows)
            {
                int first = rows ? a.Row1 : a.Column1, count = rows ? a.Row2 - a.Row1 + 1 : a.Column2 - a.Column1 + 1;
                if (!c.Scope.IsArray || count == 1) return (double)first;
                var result = new object?[rows ? count : 1, rows ? 1 : count];
                for (int i = 0; i < count; i++) result[rows ? i : 0, rows ? 0 : i] = (double)first + i;
                return result;
            }
        }
    }
}
