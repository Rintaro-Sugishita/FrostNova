using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    /// <summary>
    /// The worksheet functions. To add one, register it in the static constructor: <c>Scalar</c> for functions of
    /// plain values, <c>General</c> for those that need ranges or decide which arguments to evaluate.
    /// </summary>
    internal static class Functions
    {
        /// <summary>Stops a function with an Excel error as its result.</summary>
        private sealed class ErrorResult(ExcelError error) : Exception { public ExcelError Error { get; } = error; }

        /// <summary>One call: gives access to the arguments, evaluated on demand.</summary>
        private sealed class Invocation(Calculator calculator, CallNode call, Scope scope)
        {
            public Calculator Calculator => calculator;
            public Scope Scope => scope;
            public int Count => call.Arguments.Count;
            public bool Has(int i) => i < Count;
            public bool IsOmitted(int i) => i >= Count || call.Arguments[i] is ConstantNode { Value: null };
            public object? Raw(int i) => calculator.Evaluate(call.Arguments[i], scope);
            public object? Value(int i) => calculator.Scalar(Raw(i), scope);
            public double Number(int i) => Check(Values.Number(Value(i))) is double d ? d : 0;
            public double Number(int i, double fallback) => IsOmitted(i) ? fallback : Number(i);
            public bool Condition(int i) => (bool)Check(Values.Condition(Value(i)))!;
            public object?[,] Array(int i) => calculator.Array(Raw(i), scope with { IsArray = true });
            /// <summary>Evaluate an argument the way array formulas do, as SUMPRODUCT requires.</summary>
            public object?[,] ArrayExpression(int i) => calculator.Array(calculator.Evaluate(call.Arguments[i], scope with { IsArray = true }), scope);
            public CellRange Range(int i) => Raw(i) as CellRange ?? throw new UnsupportedFormulaException($"{call.Function} needs a range as argument {i + 1}.");
        }

        private static object? Check(object? value) => value is ExcelError e ? throw new ErrorResult(e) : value;

        private static readonly Dictionary<string, (int min, int max, Func<Invocation, object?> run)> All = new();

        private static void General(string names, int min, int max, Func<Invocation, object?> run)
        {
            foreach (var name in names.Split(' ')) All[name] = (min, max, run);
        }

        /// <summary>Register a function of plain values. It is applied element by element in array formulas.</summary>
        private static void Scalar(string name, int min, int max, Func<object?[], WorkbookContext, object?> run, bool passErrors = false)
            => General(name, min, max, c => c.Calculator.Map(Enumerable.Range(0, c.Count).Select(c.Raw).ToArray(), c.Scope, v =>
            {
                if (!passErrors && v.OfType<ExcelError>().FirstOrDefault() is { } error) return error;
                try { return run(v, c.Calculator.Book); }
                catch (ErrorResult e) { return e.Error; }
            }));

        public static object? Call(Calculator calculator, CallNode call, Scope scope)
        {
            if (!All.TryGetValue(call.Function, out var function)) throw new UnsupportedFormulaException($"Function {call.Function} is not supported.");
            if (call.Arguments.Count < function.min || call.Arguments.Count > function.max) throw new UnsupportedFormulaException($"Function {call.Function} has an unexpected number of arguments.");
            try { return function.run(new Invocation(calculator, call, scope)); }
            catch (ErrorResult e) { return e.Error; }
        }

        #region helpers

        private static double Num(object? value) => (double)Check(Values.Number(value))!;
        private static double Num(object?[] v, int i, double fallback) => i < v.Length && v[i] != null ? Num(v[i]) : fallback;
        private static string Str(object? value) => (string)Check(Values.Text(value))!;
        private static int Whole(object? value) => Num(value) is var d && Math.Abs(d) < int.MaxValue ? (int)Math.Truncate(d) : throw new ErrorResult(ExcelError.Num);

        /// <summary>
        /// The numbers among the arguments. Inside cells and arrays only true numbers count; values written directly
        /// into the formula are converted.
        /// </summary>
        private static List<double> NumbersIn(Invocation c, int from, int to)
        {
            var result = new List<double>();
            for (int i = from; i < to; i++)
            {
                switch (c.Raw(i))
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
        private static double Sum(IEnumerable<double> n) => n.Sum();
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

        private static object Multiple(double value, double step, Func<decimal, decimal> round)
        {
            if (step == 0) return 0d;
            if (value > 0 && step < 0) return ExcelError.Num;
            if (Math.Abs(value) >= 1e15 || Math.Abs(step) >= 1e15) throw new UnsupportedFormulaException("The number is too large to round.");
            return (double)(round((decimal)value / (decimal)step) * (decimal)step);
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
                    int rows = Math.Min(shape.Row2 - shape.Row1, c.Calculator.Book.Sheets.Max(s => s.UsedArea()?.Row2 ?? 1)), columns = shape.Column2 - shape.Column1;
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
        private static int Find(object? wanted, IReadOnlyList<object?> list, int mode, bool wildcards, bool requireSorted = true)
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
                return Index(list, v => v != null && v.GetType() == wanted.GetType() && Values.AreEqual(v, wanted));
            }

            int best = -1;
            object? previous = null;
            for (int i = 0; i < list.Count; i++)
            {
                var value = list[i];
                if (value == null || value.GetType() != wanted.GetType()) continue;
                if (requireSorted && previous != null && Values.Compare(previous, value) * mode > 0) throw new UnsupportedFormulaException("An approximate lookup needs sorted data.");
                previous = value;
                int order = Values.Compare(value, wanted) * mode;
                if (order > 0) continue;
                if (requireSorted || best < 0 || Values.Compare(value, list[best]) * mode > 0) best = i;
            }
            return best;
        }

        private static int Index(IReadOnlyList<object?> list, Func<object?, bool> test)
        {
            for (int i = 0; i < list.Count; i++) if (test(list[i])) return i;
            return -1;
        }

        /// <summary>A list from an argument that is one row or one column; whole columns end with the data.</summary>
        private static List<object?> List(Invocation c, int i)
        {
            var raw = c.Raw(i);
            if (raw is CellRange range)
            {
                if (range.Area.Row1 != range.Area.Row2 && range.Area.Column1 != range.Area.Column2) throw new ErrorResult(ExcelError.NA);
                raw = Trim(range);
            }
            var array = c.Calculator.Array(raw, c.Scope);
            if (array.GetLength(0) != 1 && array.GetLength(1) != 1) throw new ErrorResult(ExcelError.NA);
            return array.Cast<object?>().ToList();
        }

        private static CellRange Trim(CellRange range)
        {
            var used = range.Sheet.UsedArea() ?? new CellArea(1, 1, 1, 1);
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
            double position = c.Number(2);
            if (position < 1) return ExcelError.Value;
            int size = table is CellRange r ? (vertical ? r.Area.Column2 - r.Area.Column1 : r.Area.Row2 - r.Area.Row1) + 1 : c.Calculator.Array(table, c.Scope).GetLength(vertical ? 1 : 0);
            if ((int)position > size) return ExcelError.Ref;
            bool approximate = !c.Has(3) || c.Condition(3);
            var keys = Pick(c, table, vertical ? null : 0, vertical ? 0 : null);
            if (keys is CellRange k) keys = Trim(k);
            int index = Find(c.Value(0), c.Calculator.Array(keys, c.Scope).Cast<object?>().ToList(), approximate ? 1 : 0, wildcards: true);
            if (index < 0) return ExcelError.NA;
            return c.Calculator.Scalar(Pick(c, table, vertical ? index : (int)position - 1, vertical ? (int)position - 1 : index), c.Scope);
        }

        private static object DateOf(double year, double month, double day, bool uses1904)
        {
            if (year < 1900) year += 1900;
            if (year is < 1900 or > 9999) return ExcelError.Num;
            double months = Math.Floor(year) * 12 + Math.Floor(month) - 1;
            if (months < 1900 * 12 + 2 || months >= 9999 * 12) throw new UnsupportedFormulaException("The date is outside the supported period.");
            double serial = Values.Serial(new DateTime((int)(months / 12), (int)(months % 12) + 1, 1), uses1904) + Math.Floor(day) - 1;
            return serial < 0 ? ExcelError.Num : serial;
        }

        private static DateTime AddMonths(object? date, object? months, bool uses1904) => Values.Date(Math.Floor(Num(date)), uses1904).AddMonths(Whole(months));

        private static object Rank(Invocation c)
        {
            double value = c.Number(0);
            var numbers = c.Calculator.Cells(c.Range(1), c.Scope).Select(v => Check(v.value)).OfType<double>().ToList();
            if (!numbers.Contains(value)) return ExcelError.NA;
            return (double)numbers.Count(n => c.Number(2, 0) == 0 ? n > value : n < value) + 1;
        }

        private static object? Subtotal(Invocation c)
        {
            int kind = Whole(c.Value(0));
            var numbers = new List<double>();
            int filled = 0;
            for (int i = 1; i < c.Count; i++)
            {
                var range = c.Range(i);
                foreach (var (row, column, cell) in range.Sheet.CellsIn(range.Area))
                {
                    // Whether a hidden row counts depends on how it was hidden.
                    if (range.Sheet.FindRow(row)?.Hidden?.Value == true) throw new UnsupportedFormulaException("SUBTOTAL over hidden rows is not supported.");
                    if (cell.CellFormula != null && Regex.IsMatch(c.Calculator.TextOf(cell), @"\b(SUBTOTAL|AGGREGATE)\(", RegexOptions.IgnoreCase)) continue;
                    var value = c.Calculator.CellValue(range.Sheet, row, column, c.Scope.Depth);
                    if (value != null) filled++;
                    if (kind % 100 is 2 or 3 && value is ExcelError) continue;
                    if (Check(value) is double d) numbers.Add(d);
                }
            }
            return (kind > 100 ? kind - 100 : kind) switch
            {
                1 => Average(numbers),
                2 => (double)numbers.Count,
                3 => (double)filled,
                4 => numbers.DefaultIfEmpty().Max(),
                5 => numbers.DefaultIfEmpty().Min(),
                6 => numbers.Count == 0 ? 0d : numbers.Aggregate((a, b) => a * b),
                7 => Deviation(numbers, true, true),
                8 => Deviation(numbers, false, true),
                9 => Sum(numbers),
                10 => Deviation(numbers, true, false),
                11 => Deviation(numbers, false, false),
                _ => ExcelError.Value,
            };
        }

        /// <summary>Combine conditions; text in cells is ignored, and without any condition the result is an error.</summary>
        private static object Logical(Invocation c, Func<IEnumerable<bool>, bool> combine)
        {
            var conditions = new List<bool>();
            for (int i = 0; i < c.Count; i++)
            {
                if (c.Raw(i) is CellRange or object?[,])
                {
                    foreach (var v in c.Array(i)) if (Check(v) is double or bool) conditions.Add((bool)Values.Condition(v));
                }
                else
                {
                    conditions.Add(c.Condition(i));
                }
            }
            return conditions.Count == 0 ? ExcelError.Value : combine(conditions);
        }

        #endregion

        static Functions()
        {
            const int Many = 255;

            // Totals
            General("SUM", 1, Many, c => Sum(Numbers(c)));
            General("AVERAGE", 1, Many, c => Average(Numbers(c)));
            General("MAX", 1, Many, c => Numbers(c).DefaultIfEmpty().Max());
            General("MIN", 1, Many, c => Numbers(c).DefaultIfEmpty().Min());
            General("PRODUCT", 1, Many, c => Numbers(c) is { Count: > 0 } n ? n.Aggregate((a, b) => a * b) : 0d);
            General("MEDIAN", 1, Many, c => Numbers(c).Order().ToList() is { Count: > 0 } n ? (n[(n.Count - 1) / 2] + n[n.Count / 2]) / 2 : ExcelError.Num);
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
            General("COUNTA", 1, Many, c => (double)AllValues(c).Count(v => v != null));
            General("COUNTBLANK", 1, 1, c =>
            {
                var range = c.Range(0);
                double size = (double)(range.Area.Row2 - range.Area.Row1 + 1) * (range.Area.Column2 - range.Area.Column1 + 1);
                return size - c.Calculator.Cells(range, c.Scope).Count(v => v.value is not (null or ""));
            });
            General("SUBTOTAL", 2, Many, Subtotal);
            General("LARGE", 2, 2, c => At(Numbers(c, 0, 1).OrderDescending().ToList(), c.Number(1)));
            General("SMALL", 2, 2, c => At(Numbers(c, 0, 1).Order().ToList(), c.Number(1)));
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

            // Conditional totals
            General("SUMIF", 2, 3, c => Sum(If(c)));
            General("AVERAGEIF", 2, 3, c => Average(If(c)));
            General("COUNTIF", 2, 2, c => (double)Matches(c, 0, c.Range(0).Area).Count());
            General("COUNTIFS", 2, Many, c => (double)Matches(c, 0, c.Range(0).Area).Count());
            General("SUMIFS", 3, Many, c => Sum(Ifs(c)));
            General("AVERAGEIFS", 3, Many, c => Average(Ifs(c)));
            General("MAXIFS", 3, Many, c => Ifs(c).DefaultIfEmpty().Max());
            General("MINIFS", 3, Many, c => Ifs(c).DefaultIfEmpty().Min());

            // Conditions. Only the chosen branch is evaluated.
            General("IF", 2, 3, c =>
            {
                if (c.Scope.IsArray && c.Raw(0) is object?[,] or CellRange { Area.IsSingleCell: false })
                {
                    return c.Calculator.Map(Enumerable.Range(0, 3).Select(i => c.Has(i) ? c.Raw(i) : (object)false).ToArray(), c.Scope, v => Values.Condition(v[0]) switch { true => v[1], false => v[2], var e => e });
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
                var value = Check(c.Value(0));
                int i = 1;
                for (; i + 1 < c.Count; i += 2) if (Values.AreEqual(value, Check(c.Value(i)))) return c.Raw(i + 1);
                return i < c.Count ? c.Raw(i) : ExcelError.NA;
            });
            General("CHOOSE", 2, Many, c => c.Number(0) is var n && n >= 1 && n < c.Count ? c.Raw((int)n) : ExcelError.Value);
            Scalar("IFERROR", 2, 2, (v, _) => v[0] is ExcelError ? v[1] ?? 0d : v[0], passErrors: true);
            Scalar("IFNA", 2, 2, (v, _) => ExcelError.NA.Equals(v[0]) ? v[1] ?? 0d : v[0], passErrors: true);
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
            Scalar("N", 1, 1, (v, _) => v[0] switch { double d => d, true => 1d, _ => 0d });

            // Numbers
            Scalar("ABS", 1, 1, (v, _) => Math.Abs(Num(v[0])));
            Scalar("SIGN", 1, 1, (v, _) => (double)Math.Sign(Num(v[0])));
            Scalar("INT", 1, 1, (v, _) => Math.Floor(Num(v[0])));
            Scalar("SQRT", 1, 1, (v, _) => Num(v[0]) is >= 0 and var d ? Math.Sqrt(d) : ExcelError.Num);
            Scalar("POWER", 2, 2, (v, _) => Values.Binary("^", v[0], v[1]));
            Scalar("EXP", 1, 1, (v, _) => Values.Finite(Math.Exp(Num(v[0]))));
            Scalar("LN", 1, 1, (v, _) => Num(v[0]) is > 0 and var d ? Math.Log(d) : ExcelError.Num);
            Scalar("LOG10", 1, 1, (v, _) => Num(v[0]) is > 0 and var d ? Math.Log10(d) : ExcelError.Num);
            Scalar("PI", 0, 0, (_, _) => Math.PI);
            Scalar("MOD", 2, 2, (v, _) =>
            {
                double a = Num(v[0]), b = Num(v[1]);
                if (b == 0) return ExcelError.Div0;
                if (Math.Abs(a) >= 1e15 || Math.Abs(b) >= 1e15 || (Math.Abs(b) < 1e-9)) throw new UnsupportedFormulaException("The numbers are too large or small for MOD.");
                return (double)((decimal)a - (decimal)b * Math.Floor((decimal)a / (decimal)b));
            });
            Scalar("ROUND", 2, 2, (v, _) => Round(Num(v[0]), Whole(v[1]), HalfAway));
            Scalar("ROUNDUP", 2, 2, (v, _) => Round(Num(v[0]), Whole(v[1]), Away));
            Scalar("ROUNDDOWN", 2, 2, (v, _) => Round(Num(v[0]), Whole(v[1]), Math.Truncate));
            Scalar("TRUNC", 1, 2, (v, _) => Round(Num(v[0]), (int)Num(v, 1, 0), Math.Truncate));
            Scalar("CEILING", 2, 2, (v, _) => Multiple(Num(v[0]), Num(v[1]), Math.Ceiling));
            Scalar("FLOOR", 2, 2, (v, _) => Num(v[1]) == 0 && Num(v[0]) != 0 ? ExcelError.Div0 : Multiple(Num(v[0]), Num(v[1]), Math.Floor));
            Scalar("MROUND", 2, 2, (v, _) => Num(v[0]) * Num(v[1]) < 0 ? ExcelError.Num : Multiple(Num(v[0]), Num(v[1]), HalfAway));

            // Text
            Scalar("LEN", 1, 1, (v, _) => (double)Str(v[0]).Length);
            Scalar("LEFT", 1, 2, (v, _) => Num(v, 1, 1) is >= 0 and var n && Str(v[0]) is var s ? s[..(int)Math.Min(n, s.Length)] : ExcelError.Value);
            Scalar("RIGHT", 1, 2, (v, _) => Num(v, 1, 1) is >= 0 and var n && Str(v[0]) is var s ? s[(s.Length - (int)Math.Min(n, s.Length))..] : ExcelError.Value);
            Scalar("MID", 3, 3, (v, _) =>
            {
                string s = Str(v[0]);
                double start = Math.Floor(Num(v[1])), length = Math.Floor(Num(v[2]));
                if (start < 1 || length < 0) return ExcelError.Value;
                return start > s.Length ? "" : s.Substring((int)start - 1, (int)Math.Min(length, s.Length - start + 1));
            });
            Scalar("UPPER", 1, 1, (v, _) => Str(v[0]).ToUpperInvariant());
            Scalar("LOWER", 1, 1, (v, _) => Str(v[0]).ToLowerInvariant());
            Scalar("TRIM", 1, 1, (v, _) => Regex.Replace(Str(v[0]).Trim(' '), " +", " "));
            Scalar("EXACT", 2, 2, (v, _) => Str(v[0]) == Str(v[1]));
            Scalar("REPT", 2, 2, (v, _) => Whole(v[1]) is >= 0 and var n && Str(v[0]) is var s && (long)s.Length * n <= 32767 ? string.Concat(Enumerable.Repeat(s, n)) : ExcelError.Value);
            Scalar("SUBSTITUTE", 3, 4, (v, _) =>
            {
                string s = Str(v[0]), old = Str(v[1]), with = Str(v[2]);
                if (old == "") return s;
                if (v.Length < 4) return s.Replace(old, with, StringComparison.Ordinal);
                int wanted = Whole(v[3]), position = -old.Length;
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
                int start = Whole(v[1]), length = Whole(v[2]);
                if (start < 1 || length < 0) return ExcelError.Value;
                start = Math.Min(start - 1, s.Length);
                return s[..start] + Str(v[3]) + s[Math.Min((int)Math.Min((long)start + length, int.MaxValue), s.Length)..];
            });
            Scalar("FIND", 2, 3, (v, _) => Position(v, (text, start) => text.IndexOf(Str(v[0]), start, StringComparison.Ordinal)));
            Scalar("SEARCH", 2, 3, (v, _) => Position(v, (text, start) => Values.Wildcard(Str(v[0]), whole: false).Match(text, start) is { Success: true } m ? m.Index : -1));
            Scalar("TEXT", 2, 2, (v, book) => Values.Format(v[0], Str(v[1]), book.Uses1904));
            Scalar("VALUE", 1, 1, (v, _) => Values.Number(v[0]));
            Scalar("T", 1, 1, (v, _) => v[0] as string ?? "");
            Scalar("CONCATENATE", 1, Many, (v, _) => string.Concat(v.Select(Str)));
            General("CONCAT", 1, Many, c => string.Concat(AllValues(c).Select(Str)));
            General("TEXTJOIN", 3, Many, c =>
            {
                bool skip = c.Condition(1);
                // Blank cells matter here when they are not skipped.
                var texts = Enumerable.Range(2, c.Count - 2).SelectMany(i => c.Array(i).Cast<object?>()).Select(Str);
                return string.Join(Str(c.Value(0)), skip ? texts.Where(t => t != "") : texts);
            });

            // Dates
            General("TODAY", 0, 0, c => Values.Serial(c.Calculator.Now.Date, c.Calculator.Book.Uses1904));
            General("NOW", 0, 0, c => Values.Serial(c.Calculator.Now, c.Calculator.Book.Uses1904));
            Scalar("DATE", 3, 3, (v, book) => DateOf(Num(v[0]), Num(v[1]), Num(v[2]), book.Uses1904));
            Scalar("TIME", 3, 3, (v, _) => (Whole(v[0]) * 3600d + Whole(v[1]) * 60d + Whole(v[2])) / 86400 is >= 0 and var t ? t % 1 : ExcelError.Num);
            Scalar("YEAR", 1, 1, (v, book) => (double)Day(v[0], book).Year);
            Scalar("MONTH", 1, 1, (v, book) => (double)Day(v[0], book).Month);
            Scalar("DAY", 1, 1, (v, book) => (double)Day(v[0], book).Day);
            Scalar("HOUR", 1, 1, (v, _) => Math.Floor(Seconds(v[0]) / 3600));
            Scalar("MINUTE", 1, 1, (v, _) => Math.Floor(Seconds(v[0]) / 60) % 60);
            Scalar("SECOND", 1, 1, (v, _) => Seconds(v[0]) % 60);
            Scalar("DAYS", 2, 2, (v, _) => Math.Floor(Num(v[0])) - Math.Floor(Num(v[1])));
            Scalar("EDATE", 2, 2, (v, book) => Values.Serial(AddMonths(v[0], v[1], book.Uses1904), book.Uses1904));
            Scalar("EOMONTH", 2, 2, (v, book) =>
            {
                var date = AddMonths(v[0], v[1], book.Uses1904);
                return Values.Serial(new DateTime(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month)), book.Uses1904);
            });
            Scalar("WEEKDAY", 1, 2, (v, book) =>
            {
                int day = (int)Day(v[0], book).DayOfWeek; // Sunday is 0
                return (int)Num(v, 1, 1) switch { 1 or 17 => day + 1d, 2 or 11 => (day + 6) % 7 + 1d, 3 => (double)((day + 6) % 7), >= 12 and <= 16 and var t => (day + 17 - t) % 7 + 1d, _ => ExcelError.Num };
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
                var source = c.Raw(0);
                double first = c.Number(1), second = c.Number(2, 0);
                if (first < 0 || second < 0) return ExcelError.Value;
                int rows = source is CellRange r ? r.Area.Row2 - r.Area.Row1 + 1 : c.Calculator.Array(source, c.Scope).GetLength(0);
                // With a single row, one position means the column.
                if (rows == 1 && !c.Has(2)) (first, second) = (0, first);
                return Pick(c, source, first < 1 ? null : (int)first - 1, second < 1 ? null : (int)second - 1);
            });
            General("XLOOKUP", 3, 6, c =>
            {
                if (c.Number(5, 1) != 1) throw new UnsupportedFormulaException("XLOOKUP search modes are not supported.");
                int mode = (int)c.Number(4, 0);
                var keys = c.Raw(1);
                bool vertical = keys is CellRange k ? k.Area.Column1 == k.Area.Column2 : c.Calculator.Array(keys, c.Scope).GetLength(1) == 1;
                // Here -1 means the next smaller and 1 the next larger item, and the data need not be sorted.
                int index = Find(c.Value(0), List(c, 1), mode switch { 0 or 2 => 0, -1 => 1, 1 => -1, _ => throw new ErrorResult(ExcelError.Value) }, wildcards: mode == 2, requireSorted: false);
                if (index < 0) return c.IsOmitted(3) ? ExcelError.NA : c.Raw(3);
                return Pick(c, c.Raw(2), vertical ? index : null, vertical ? null : index);
            });
            General("ROW", 0, 1, c => c.Count == 0 ? (double)c.Scope.Row : Series(c, c.Range(0).Area, rows: true));
            General("COLUMN", 0, 1, c => c.Count == 0 ? (double)c.Scope.Column : Series(c, c.Range(0).Area, rows: false));
            General("ROWS", 1, 1, c => c.Raw(0) is CellRange r ? r.Area.Row2 - r.Area.Row1 + 1d : (double)c.Array(0).GetLength(0));
            General("COLUMNS", 1, 1, c => c.Raw(0) is CellRange r ? r.Area.Column2 - r.Area.Column1 + 1d : (double)c.Array(0).GetLength(1));

            static DateTime Day(object? v, WorkbookContext book) => Values.Date(Math.Floor(Num(v)), book.Uses1904);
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
                int start = (int)Num(v, 2, 1);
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
