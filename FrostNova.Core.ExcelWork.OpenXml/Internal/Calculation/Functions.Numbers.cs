using System.Numerics;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    // Mathematics, statistics, finance, number systems and database functions.
    internal static partial class Functions
    {
        /// <summary>Register a function of one number.</summary>
        private static void OfNumber(string name, Func<double, double> f) => Scalar(name, 1, 1, (v, _) => Values.Finite(f(Num(v[0]))));

        /// <summary>Errors and texts of plain values come before errors in cells.</summary>
        private static ExcelError? PlainFirst(Invocation c, int count = int.MaxValue) => Enumerable.Range(0, Math.Min(count, c.Count)).Select(c.Raw).Where(v => v is not (CellRange or object?[,])).Select(Values.Number).OfType<ExcelError>().FirstOrDefault();

        private static ErrorResult Bad(ExcelError? error = null) => new(error ?? ExcelError.Num);

        /// <summary>A whole number within limits, or #NUM!.</summary>
        private static long Limited(object? value, long min, long max) => Math.Truncate(Num(value)) is var d && d >= min && d <= max ? (long)d : throw Bad();

        private static double Factorial(long n)
        {
            double result = 1;
            for (long i = 2; i <= n; i++) result *= i;
            return result;
        }

        private static double Choose(double n, double k)
        {
            if (n < 0 || k < 0 || k > n) throw Bad();
            if (n >= 1e15) throw new UnsupportedFormulaException("The number is too large.");
            BigInteger result = 1;
            k = Math.Min(k, n - k);
            if (k > 5000) throw new UnsupportedFormulaException("The number is too large.");
            for (long i = 1; i <= (long)k; i++) result = result * ((long)n - (long)k + i) / i;
            return (double)result;
        }

        private static double Gcd(double a, double b)
        {
            while (b != 0) (a, b) = (b, a % b);
            return a;
        }

        /// <summary>The numbers of a list of whole, non-negative arguments.</summary>
        private static List<double> Naturals(Invocation c)
        {
            var numbers = AllValues(c).Where(v => v != null).Select(v => v is bool ? throw Bad(ExcelError.Value) : Num(v)).ToList();
            return numbers.Any(n => n is < 0 or >= 9007199254740992) ? throw Bad() : numbers.Select(Math.Truncate).ToList();
        }

        private static double[,] Matrix(Invocation c, int i)
        {
            var source = c.ArrayExpression(i);
            var result = new double[source.GetLength(0), source.GetLength(1)];
            for (int r = 0; r < result.GetLength(0); r++) for (int k = 0; k < result.GetLength(1); k++) result[r, k] = Check(source[r, k]) is double d ? d : throw Bad(ExcelError.Value);
            return result;
        }

        private static object?[,] ToArray(double[,] m)
        {
            var result = new object?[m.GetLength(0), m.GetLength(1)];
            for (int r = 0; r < m.GetLength(0); r++) for (int k = 0; k < m.GetLength(1); k++) result[r, k] = Values.Finite(m[r, k]);
            return result;
        }

        /// <summary>Two lists of equal size, without the pairs in which one side is not a number.</summary>
        private static List<(double x, double y)> Pairs(Invocation c, int x, int y, bool strict = false)
        {
            object?[] a = c.ArrayExpression(x).Cast<object?>().ToArray(), b = c.ArrayExpression(y).Cast<object?>().ToArray();
            if (a.Length != b.Length) throw Bad(ExcelError.NA);
            var result = new List<(double, double)>();
            for (int i = 0; i < a.Length; i++) if (Check(a[i]) is double p & Check(b[i]) is double q) result.Add(((double)a[i]!, (double)b[i]!));
            return result;
        }

        private readonly record struct Fit(int Count, double MeanX, double MeanY, double Sxx, double Syy, double Sxy);

        private static Fit Regression(List<(double x, double y)> pairs)
        {
            if (pairs.Count == 0) throw Bad(ExcelError.Div0);
            double mx = pairs.Average(p => p.x), my = pairs.Average(p => p.y);
            return new Fit(pairs.Count, mx, my, pairs.Sum(p => (p.x - mx) * (p.x - mx)), pairs.Sum(p => (p.y - my) * (p.y - my)), pairs.Sum(p => (p.x - mx) * (p.y - my)));
        }

        private static double Ratio(double a, double b) => b == 0 ? throw Bad(ExcelError.Div0) : a / b;

        private static object Percentile(List<double> n, double k, bool exclusive)
        {
            if (n.Count == 0 || k < 0 || k > 1) return ExcelError.Num;
            n.Sort();
            double position = exclusive ? k * (n.Count + 1) - 1 : k * (n.Count - 1);
            if (exclusive && (position < 0 || position > n.Count - 1)) return ExcelError.Num;
            int low = (int)Math.Floor(position);
            return low + 1 < n.Count ? n[low] + (position - low) * (n[low + 1] - n[low]) : n[low];
        }

        private static object PercentRank(Invocation c, bool exclusive)
        {
            var n = NumbersIn(c, 0, 1);
            n.Sort();
            double x = c.Number(1), digits = Math.Truncate(c.Number(2, 3));
            if (n.Count == 0 || digits < 1) return ExcelError.Num;
            if (x < n[0] || x > n[^1]) return ExcelError.NA;
            int below = n.Count(v => v < x);
            double position = below;
            if (n[below] != x) position = below - 1 + (x - n[below - 1]) / (n[below] - n[below - 1]);
            double rank = exclusive ? (position + 1) / (n.Count + 1) : n.Count == 1 ? 1 : position / (n.Count - 1);
            return Round(rank, (int)digits, Math.Truncate);
        }

        /// <summary>Numbers as the functions ending in A see them: text in cells is 0 and logical values count.</summary>
        private static List<double> LooseNumbers(Invocation c)
        {
            var result = new List<double>();
            for (int i = 0; i < c.Count; i++)
            {
                var raw = c.Raw(i);
                if (raw is CellRange or object?[,])
                {
                    var values = raw is CellRange r ? c.Calculator.Cells(r, c.Scope).Select(v => v.value) : ((object?[,])raw).Cast<object?>();
                    foreach (var v in values) if (v != null) result.Add(Check(v) switch { double d => d, true => 1, _ => 0 });
                }
                else result.Add(Num(raw));
            }
            return result;
        }

        private static object Mode(List<double> n)
        {
            var best = n.GroupBy(x => x).OrderByDescending(g => g.Count()).FirstOrDefault();
            return best == null || best.Count() < 2 ? ExcelError.NA : best.Key;
        }

        private static double Moment(List<double> n, int power, double deviation)
        {
            double mean = n.Average();
            return n.Sum(x => Math.Pow((x - mean) / deviation, power));
        }

        #region finance

        private static double Annuity(double rate, double periods) => rate == 0 ? periods : (Math.Pow(1 + rate, periods) - 1) / rate;

        private static double Payment(double rate, double n, double pv, double fv, bool atStart)
        {
            if (n == 0) throw Bad();
            if (rate == 0) return -(pv + fv) / n;
            double growth = Math.Pow(1 + rate, n);
            return -rate * (pv * growth + fv) / ((atStart ? 1 + rate : 1) * (growth - 1));
        }

        private static double Future(double rate, double n, double payment, double pv, bool atStart)
            => rate == 0 ? -(pv + payment * n) : -(pv * Math.Pow(1 + rate, n) + payment * (atStart ? 1 + rate : 1) * Annuity(rate, n));

        private static double Interest(double rate, double period, double n, double pv, double fv, bool atStart)
        {
            if (period < 1 || period >= n + 1) throw Bad();
            if (atStart && period == 1) return 0;
            double payment = Payment(rate, n, pv, fv, atStart), balance = Future(rate, period - 1, payment, pv, atStart);
            // Payments at the start of a period reduce the balance before interest accrues.
            return atStart ? balance * rate / (1 + rate) : balance * rate;
        }

        private static double Solve(Func<double, double> f, double guess)
        {
            double x = guess;
            for (int i = 0; i < 200; i++)
            {
                double y = f(x), h = Math.Max(1e-7, Math.Abs(x) * 1e-7), slope = (f(x + h) - f(x - h)) / (2 * h);
                if (!double.IsFinite(y) || slope == 0 || !double.IsFinite(slope)) break;
                double next = x - y / slope;
                if (next <= -1) next = (x - 1) / 2;
                if (Math.Abs(next - x) < 1e-14 * Math.Max(1, Math.Abs(x))) return next;
                x = next;
            }
            // Excel may still find a result, or give up elsewhere.
            throw new UnsupportedFormulaException("No interest rate was found.");
        }

        private static double Declining(double cost, double salvage, double life, double period, double factor)
        {
            if (cost < 0 || salvage < 0 || life <= 0 || period < 1 || period > life || factor <= 0) throw Bad();
            double rate = Math.Min(factor / life, 1), value = cost * Math.Pow(1 - rate, period - 1);
            return Math.Max(0, Math.Min(value * rate, value - salvage));
        }

        #endregion

        /// <summary>The values of a database column in the rows that fulfil the criteria.</summary>
        private static IEnumerable<object?> Records(Invocation c, bool fieldNeeded = true)
        {
            var data = c.Array(0);
            var criteria = c.Array(2);
            int Column(object? field)
            {
                if (field is double number) return number >= 1 && number <= data.GetLength(1) ? (int)number - 1 : throw Bad(ExcelError.Value);
                for (int k = 0; k < data.GetLength(1); k++) if (data[0, k] is string header && field is string name && Values.SameText(header, name)) return k;
                return -1;
            }
            int column = c.IsOmitted(1) && !fieldNeeded ? -1 : Column(c.Value(1));
            if (column < 0 && !(c.IsOmitted(1) && !fieldNeeded)) throw Bad(ExcelError.Value);

            var tests = new List<List<(int column, Func<object?, bool> test)>>();
            for (int r = 1; r < criteria.GetLength(0); r++)
            {
                var row = new List<(int, Func<object?, bool>)>();
                for (int k = 0; k < criteria.GetLength(1); k++)
                {
                    if (criteria[r, k] is not { } criterion) continue;
                    int target = criteria[0, k] is { } header ? Column(header) : -1;
                    if (target < 0) throw new UnsupportedFormulaException("Database criteria that are formulas are not supported.");
                    // Here plain text means "begins with".
                    if (criterion is string text && text.Length > 0 && text[0] is not ('=' or '<' or '>') && Values.Number(text) is ExcelError) criterion = text + "*";
                    row.Add((target, Values.Criterion(criterion)));
                }
                tests.Add(row);
            }
            for (int r = 1; r < data.GetLength(0); r++)
            {
                if (tests.Any(row => row.All(t => t.test(data[r, t.column])))) yield return column < 0 ? 1d : data[r, column];
            }
        }

        private static List<double> RecordNumbers(Invocation c) => Records(c).Select(Check).OfType<double>().ToList();

        /// <summary>AGGREGATE: SUBTOTAL with more functions, and optionally without errors.</summary>
        private static object? Aggregate(Invocation c)
        {
            int kind = Whole(c.Value(0)), option = Whole(c.Value(1));
            if (kind is < 1 or > 19 || option is < 0 or > 7) return ExcelError.Value;
            bool skipHidden = option is 1 or 3 or 5 or 7, skipErrors = option is 2 or 3 or 6 or 7, skipNested = option < 4;
            var values = new List<object?>();
            for (int i = 2; i < (kind >= 14 ? 3 : c.Count); i++)
            {
                var raw = kind >= 14 ? c.RawArray(i) : c.Range(i);
                if (raw is not CellRange range) { values.AddRange(c.Calculator.Array(raw, c.Scope).Cast<object?>()); continue; }
                foreach (var (row, column, cell) in range.Sheet.ReadCells(range.Area))
                {
                    if (skipHidden && range.Sheet.FindRow(row)?.Hidden?.Value == true) continue;
                    if (skipNested && cell.CellFormula != null && System.Text.RegularExpressions.Regex.IsMatch(c.Calculator.TextOf(cell), @"\b(SUBTOTAL|AGGREGATE)\(", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
                    values.Add(c.Calculator.ValueOf(range.Sheet, row, column, cell, c.Scope.Depth));
                }
            }
            if (skipErrors) values.RemoveAll(v => v is ExcelError);
            if (kind == 2) return (double)values.Count(v => v is double);
            if (kind == 3) return (double)values.Count(v => v != null);
            var n = values.Select(Check).OfType<double>().ToList();
            if (kind >= 14)
            {
                double k = c.Number(3);
                return kind switch
                {
                    14 => k >= 1 && k <= n.Count ? n.OrderDescending().ElementAt((int)Math.Ceiling(k) - 1) : ExcelError.Num,
                    15 => k >= 1 && k <= n.Count ? n.Order().ElementAt((int)Math.Floor(k) - 1) : ExcelError.Num,
                    16 or 18 => Percentile(n, k, kind == 18),
                    _ => Percentile(n, Math.Truncate(k) / 4, kind == 19),
                };
            }
            return Summary(kind, n);
        }

        private static object Summary(int kind, List<double> n) => kind switch
        {
            1 => Average(n),
            4 => n.DefaultIfEmpty().Max(),
            5 => n.DefaultIfEmpty().Min(),
            6 => n.Count == 0 ? 0d : n.Aggregate((a, b) => a * b),
            7 => Deviation(n, true, true),
            8 => Deviation(n, false, true),
            9 => Sum(n),
            10 => Deviation(n, true, false),
            11 => Deviation(n, false, false),
            12 => Median(n),
            13 => Mode(n),
            _ => ExcelError.Value,
        };

        private static object Median(List<double> values) => values.Order().ToList() is { Count: > 0 } n ? (n[(n.Count - 1) / 2] + n[n.Count / 2]) / 2 : ExcelError.Num;

        /// <summary>Convert between number systems of up to ten digits, negative ones as complements.</summary>
        private static object ToSystem(object?[] v, int radix, double min, double max)
        {
            double number = Math.Truncate(Num(v[0]));
            if (number < min || number > max) return ExcelError.Num;
            if (number < 0) number += Math.Pow(radix, 10);
            var digits = Digits((long)number, radix);
            if (v.Length < 2 || v[1] == Omitted) return digits;
            double places = Math.Truncate(Num(v[1]));
            if (places is < 1 or > 10) return ExcelError.Num;
            return Num(v[0]) < 0 ? digits : digits.Length > places ? ExcelError.Num : digits.PadLeft((int)places, '0');
        }

        private static string Digits(long number, int radix)
        {
            string result = "";
            do { result = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"[(int)(number % radix)] + result; number /= radix; } while (number > 0);
            return result;
        }

        private static double FromSystem(object? value, int radix)
        {
            var text = Str(value).ToUpperInvariant();
            if (text.Length > 10) throw Bad();
            double result = 0;
            foreach (char c in text) result = "0123456789ABCDEF".IndexOf(c) is >= 0 and var d && d < radix ? result * radix + d : throw Bad();
            return result >= Math.Pow(radix, 10) / 2 ? result - Math.Pow(radix, 10) : result;
        }

        private static void RegisterNumbers()
        {
            const int Many = 255;
            static double Angle(double x) => Math.Abs(x) >= 134217728 ? double.NaN : x;

            OfNumber("SIN", x => Math.Sin(Angle(x)));
            OfNumber("COS", x => Math.Cos(Angle(x)));
            OfNumber("TAN", x => Math.Tan(Angle(x)));
            OfNumber("ASIN", Math.Asin);
            OfNumber("ACOS", Math.Acos);
            OfNumber("ATAN", Math.Atan);
            OfNumber("SINH", Math.Sinh);
            OfNumber("COSH", Math.Cosh);
            OfNumber("TANH", Math.Tanh);
            OfNumber("ASINH", Math.Asinh);
            OfNumber("ACOSH", Math.Acosh);
            OfNumber("ATANH", Math.Atanh);
            OfNumber("SEC", x => 1 / Math.Cos(Angle(x)));
            OfNumber("SECH", x => 1 / Math.Cosh(x));
            OfNumber("CSC", x => Ratio(1, Math.Sin(Angle(x))));
            OfNumber("CSCH", x => Ratio(1, Math.Sinh(x)));
            OfNumber("COT", x => Ratio(1, Math.Tan(Angle(x))));
            OfNumber("COTH", x => Ratio(1, Math.Tanh(x)));
            OfNumber("ACOT", x => x == 0 ? Math.PI / 2 : Math.Atan(1 / x) + (x < 0 ? Math.PI : 0));
            OfNumber("ACOTH", x => Math.Abs(x) <= 1 ? double.NaN : Math.Atanh(1 / x));
            OfNumber("DEGREES", x => x * 180 / Math.PI);
            OfNumber("RADIANS", x => x * Math.PI / 180);
            OfNumber("SQRTPI", x => Math.Sqrt(x * Math.PI));
            OfNumber("EVEN", x => Math.Sign(x) * Math.Ceiling(Math.Abs(x) / 2) * 2);
            OfNumber("ODD", x => x == 0 ? 1 : Math.Sign(x) * (Math.Ceiling((Math.Abs(x) - 1) / 2) * 2 + 1));
            OfNumber("FACT", x => x is < 0 or >= 171 ? double.NaN : Factorial((long)Slot(x)));
            OfNumber("FACTDOUBLE", x =>
            {
                if (x is <= -2 or >= 301) return double.NaN;
                double result = 1;
                for (double i = Math.Truncate(x); i > 1; i -= 2) result *= i;
                return result;
            });
            Scalar("ATAN2", 2, 2, (v, _) => Num(v[0]) is var x && Num(v[1]) is var y && x == 0 && y == 0 ? ExcelError.Div0 : Math.Atan2(y, x));
            Scalar("LOG", 1, 2, (v, _) =>
            {
                double x = Num(v[0]), b = Num(v, 1, 0);
                if (x <= 0 || v.Length > 1 && b <= 0) return ExcelError.Num;
                return v.Length == 1 ? Math.Log10(x) : Ratio(Math.Log(x), Math.Log(b));
            });
            Scalar("COMBIN", 2, 2, (v, _) => Values.Finite(Choose(Math.Truncate(Num(v[0])), Math.Truncate(Num(v[1])))));
            Scalar("COMBINA", 2, 2, (v, _) => Math.Truncate(Num(v[0])) is var n && Math.Truncate(Num(v[1])) is var k && k == 0 && n >= 0 ? 1d : n < 0 || k < 0 ? ExcelError.Num : Values.Finite(Choose(n + k - 1, k)));
            Scalar("PERMUT", 2, 2, (v, _) =>
            {
                double n = Math.Truncate(Num(v[0])), k = Math.Truncate(Num(v[1])), result = 1;
                if (n < 0 || k < 0 || k > n) return ExcelError.Num;
                for (double i = 0; i < k && double.IsFinite(result); i++) result *= n - i;
                return Values.Finite(result);
            });
            Scalar("PERMUTATIONA", 2, 2, (v, _) => Math.Truncate(Num(v[0])) is >= 0 and var n && Math.Truncate(Num(v[1])) is >= 0 and var k ? Values.Finite(Math.Pow(n, k)) : ExcelError.Num);
            General("GCD", 1, Many, c => Naturals(c).Aggregate(0d, Gcd));
            General("LCM", 1, Many, c => Naturals(c) is var n && n.Contains(0) ? 0d : n.Aggregate(1d, (a, b) => a / Gcd(a, b) * b));
            General("MULTINOMIAL", 1, Many, c => Naturals(c) is var n && n.Sum() >= 171 ? ExcelError.Num : Math.Round(Factorial((long)n.Sum()) / n.Aggregate(1d, (a, b) => a * Factorial((long)b))));
            Scalar("QUOTIENT", 2, 2, (v, _) => Math.Truncate(Ratio(Num(v[0]), Num(v[1]))));
            Scalar("CEILING.MATH", 1, 3, (v, _) => Num(v, 1, 1) is var step && step == 0 ? 0d : Num(v[0]) is var x && Num(v, 2, 0) != 0 && x < 0 ? Floor(x / Math.Abs(step)) * Math.Abs(step) : -Floor(-x / Math.Abs(step)) * Math.Abs(step), passOmitted: true);
            Scalar("FLOOR.MATH", 1, 3, (v, _) => Num(v, 1, 1) is var step && step == 0 ? 0d : Num(v[0]) is var x && Num(v, 2, 0) != 0 && x < 0 ? -Floor(-x / Math.Abs(step)) * Math.Abs(step) : Floor(x / Math.Abs(step)) * Math.Abs(step), passOmitted: true);
            foreach (var name in new[] { "CEILING.PRECISE", "ISO.CEILING" }) Scalar(name, 1, 2, (v, _) => Math.Abs(Num(v, 1, 1)) is > 0 and var step ? -Floor(-Num(v[0]) / step) * step : 0d, passOmitted: true);
            Scalar("FLOOR.PRECISE", 1, 2, (v, _) => Math.Abs(Num(v, 1, 1)) is > 0 and var step ? Floor(Num(v[0]) / step) * step : 0d, passOmitted: true);
            Scalar("BASE", 2, 3, (v, _) =>
            {
                double n = Math.Truncate(Num(v[0]));
                if (n is < 0 or >= 9007199254740992) return ExcelError.Num;
                return (n == 0 && v.Length > 2 ? "" : Digits((long)n, (int)Limited(v[1], 2, 36))).PadLeft(v.Length > 2 ? (int)Limited(v[2], 0, 255) : 0, '0');
            });
            Scalar("DECIMAL", 2, 2, (v, _) =>
            {
                int radix = (int)Limited(v[1], 2, 36);
                double result = 0;
                foreach (char d in Str(v[0]).ToUpperInvariant()) result = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ".IndexOf(d) is >= 0 and var i && i < radix ? result * radix + i : throw Bad();
                return result;
            });
            string[] roman = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
            int[] worth = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
            Scalar("ROMAN", 1, 2, (v, _) =>
            {
                if (v.Length > 1 && !(v[1] is null or true || v[1] is double and 0)) throw new UnsupportedFormulaException("Simplified Roman numerals are not supported.");
                double n = Math.Truncate(Num(v[0]));
                if (n is < 0 or > 3999) return ExcelError.Value;
                string result = "";
                for (int i = 0; i < worth.Length; i++) for (; n >= worth[i]; n -= worth[i]) result += roman[i];
                return result;
            });
            Scalar("ARABIC", 1, 1, (v, _) =>
            {
                var text = Str(v[0]).Trim().ToUpperInvariant();
                bool negative = text.StartsWith('-');
                double result = 0;
                int rest = 0;
                foreach (char d in text.TrimStart('-').Reverse())
                {
                    if (Array.IndexOf(roman, d.ToString()) is not (>= 0 and var i)) return ExcelError.Value;
                    result += worth[i] < rest ? -worth[i] : worth[i];
                    rest = Math.Max(rest, worth[i]);
                }
                return negative ? -result : result;
            });
            General("RAND", 0, 0, _ => Random.Shared.NextDouble());
            Scalar("RANDBETWEEN", 2, 2, (v, _) => Math.Ceiling(Num(v[0])) is var low && Math.Floor(Num(v[1])) is var high && low > high ? ExcelError.Num : low + Math.Floor(Random.Shared.NextDouble() * (high - low + 1)));

            // Sums of products, and matrices
            General("SUMSQ", 1, Many, c => NumbersIn(c, 0, c.Count).Sum(x => x * x));
            General("SUMX2MY2", 2, 2, c => Pairs(c, 0, 1).Sum(p => p.x * p.x - p.y * p.y));
            General("SUMX2PY2", 2, 2, c => Pairs(c, 0, 1).Sum(p => p.x * p.x + p.y * p.y));
            General("SUMXMY2", 2, 2, c => Pairs(c, 0, 1).Sum(p => (p.x - p.y) * (p.x - p.y)));
            General("SERIESSUM", 4, 4, c =>
            {
                double x = c.Number(0), n = c.Number(1), m = c.Number(2);
                return Values.Finite(c.ArrayExpression(3).Cast<object?>().Select((a, i) => Num(a) * Math.Pow(x, n + i * m)).Sum());
            });
            General("MMULT", 2, 2, c =>
            {
                double[,] a = Matrix(c, 0), b = Matrix(c, 1);
                if (a.GetLength(1) != b.GetLength(0)) return ExcelError.Value;
                var result = new double[a.GetLength(0), b.GetLength(1)];
                for (int r = 0; r < a.GetLength(0); r++) for (int k = 0; k < b.GetLength(1); k++) for (int i = 0; i < b.GetLength(0); i++) result[r, k] += a[r, i] * b[i, k];
                return ToArray(result);
            });
            General("MUNIT", 1, 1, c =>
            {
                int size = (int)Math.Truncate(c.Number(0));
                if (size is < 1 or > 1000) return ExcelError.Value;
                var result = new double[size, size];
                for (int i = 0; i < size; i++) result[i, i] = 1;
                return ToArray(result);
            });
            General("AGGREGATE", 3, Many, Aggregate);

            // Statistics
            General("AVERAGEA", 1, Many, c => PlainFirst(c) ?? (object)Average(LooseNumbers(c)));
            General("MAXA", 1, Many, c => PlainFirst(c) ?? (object)(LooseNumbers(c).DefaultIfEmpty().Max()));
            General("MINA", 1, Many, c => PlainFirst(c) ?? (object)(LooseNumbers(c).DefaultIfEmpty().Min()));
            General("STDEVA", 1, Many, c => PlainFirst(c) ?? (object)Deviation(LooseNumbers(c), true, true));
            General("STDEVPA", 1, Many, c => PlainFirst(c) ?? (object)Deviation(LooseNumbers(c), false, true));
            General("VARA", 1, Many, c => PlainFirst(c) ?? (object)Deviation(LooseNumbers(c), true, false));
            General("VARPA", 1, Many, c => PlainFirst(c) ?? (object)Deviation(LooseNumbers(c), false, false));
            General("MODE MODE.SNGL", 1, Many, c => Mode(NumbersIn(c, 0, c.Count, asArray: true)));
            General("PERCENTILE PERCENTILE.INC", 2, 2, c => Percentile(NumbersIn(c, 0, 1), c.Number(1), false));
            General("PERCENTILE.EXC", 2, 2, c => Percentile(NumbersIn(c, 0, 1), c.Number(1), true));
            General("QUARTILE QUARTILE.INC", 2, 2, c => Percentile(NumbersIn(c, 0, 1), Math.Truncate(c.Number(1)) / 4, false));
            General("QUARTILE.EXC", 2, 2, c => Percentile(NumbersIn(c, 0, 1), Math.Truncate(c.Number(1)) / 4, true));
            General("PERCENTRANK PERCENTRANK.INC", 2, 3, c => PercentRank(c, false));
            General("PERCENTRANK.EXC", 2, 3, c => PercentRank(c, true));
            General("RANK.AVG", 2, 3, c =>
            {
                double value = c.Number(0);
                var n = NumbersIn(c, 1, 2);
                int same = n.Count(x => x == value);
                return same == 0 ? ExcelError.NA : n.Count(x => c.Number(2, 0) == 0 ? x > value : x < value) + (same + 1) / 2d;
            });
            General("TRIMMEAN", 2, 2, c =>
            {
                var n = NumbersIn(c, 0, 1);
                double share = c.Number(1);
                if (share is < 0 or >= 1 || n.Count == 0) return ExcelError.Num;
                int cut = (int)Math.Floor(n.Count * share / 2);
                n.Sort();
                return Average(n.Skip(cut).Take(n.Count - 2 * cut).ToList());
            });
            General("DEVSQ", 1, Many, c => NumbersIn(c, 0, c.Count) is { Count: > 0 } n && n.Average() is var mean ? n.Sum(x => (x - mean) * (x - mean)) : ExcelError.Num);
            General("AVEDEV", 1, Many, c => NumbersIn(c, 0, c.Count) is { Count: > 0 } n && n.Average() is var mean ? n.Sum(x => Math.Abs(x - mean)) / n.Count : ExcelError.Num);
            General("GEOMEAN", 1, Many, c => NumbersIn(c, 0, c.Count) is { Count: > 0 } n && n.All(x => x > 0) ? Math.Pow(n.Aggregate(1d, (a, b) => a * b), 1d / n.Count) is > 0 and < double.PositiveInfinity and var mean ? mean : Math.Exp(n.Sum(Math.Log) / n.Count) : ExcelError.Num);
            General("HARMEAN", 1, Many, c => NumbersIn(c, 0, c.Count) is { Count: > 0 } n && n.All(x => x > 0) ? n.Count / n.Sum(x => 1 / x) : ExcelError.Num);
            General("SKEW", 1, Many, c => NumbersIn(c, 0, c.Count) is { Count: > 2 } n && Deviation(n, true, true) is > 0d and double s ? n.Count / ((n.Count - 1d) * (n.Count - 2)) * Moment(n, 3, s) : ExcelError.Div0);
            General("SKEW.P", 1, Many, c => NumbersIn(c, 0, c.Count) is { Count: > 2 } n && Deviation(n, false, true) is > 0d and double s ? Moment(n, 3, s) / n.Count : ExcelError.Div0);
            General("KURT", 1, Many, c =>
            {
                var values = NumbersIn(c, 0, c.Count);
                double n = values.Count;
                if (n < 4 || Deviation(values, true, true) is not (> 0d and double s)) return ExcelError.Div0;
                return n * (n + 1) / ((n - 1) * (n - 2) * (n - 3)) * Moment(values, 4, s) - 3 * (n - 1) * (n - 1) / ((n - 2) * (n - 3));
            });
            General("CORREL PEARSON", 2, 2, c => Regression(Pairs(c, 0, 1)) is var f ? Ratio(f.Sxy, Math.Sqrt(f.Sxx * f.Syy)) : 0);
            General("RSQ", 2, 2, c => Regression(Pairs(c, 0, 1)) is var f ? Ratio(f.Sxy * f.Sxy, f.Sxx * f.Syy) : 0);
            General("COVAR COVARIANCE.P", 2, 2, c => Regression(Pairs(c, 0, 1)) is var f ? f.Sxy / f.Count : 0);
            General("COVARIANCE.S", 2, 2, c => Regression(Pairs(c, 0, 1)) is var f ? Ratio(f.Sxy, f.Count - 1) : 0);
            General("SLOPE", 2, 2, c => Regression(Pairs(c, 1, 0)) is var f ? Ratio(f.Sxy, f.Sxx) : 0);
            General("INTERCEPT", 2, 2, c => Regression(Pairs(c, 1, 0)) is var f ? f.MeanY - Ratio(f.Sxy, f.Sxx) * f.MeanX : 0);
            General("FORECAST FORECAST.LINEAR", 3, 3, c => Regression(Pairs(c, 2, 1)) is var f ? f.MeanY + Ratio(f.Sxy, f.Sxx) * (c.Number(0) - f.MeanX) : 0);
            General("STEYX", 2, 2, c => Regression(Pairs(c, 1, 0)) is { Count: > 2 } f ? Math.Sqrt((f.Syy - Ratio(f.Sxy * f.Sxy, f.Sxx)) / (f.Count - 2)) : ExcelError.Div0);
            Scalar("STANDARDIZE", 3, 3, (v, _) => Num(v[2]) is > 0 and var s ? (Num(v[0]) - Num(v[1])) / s : ExcelError.Num);
            General("FREQUENCY", 2, 2, c =>
            {
                var numbers = NumbersIn(c, 0, 1);
                var bins = c.ArrayExpression(1).Cast<object?>().Select(Check).OfType<double>().ToList();
                if (!bins.SequenceEqual(bins.Order())) throw new UnsupportedFormulaException("FREQUENCY needs sorted classes.");
                var result = new object?[bins.Count + 1, 1];
                for (int i = 0; i <= bins.Count; i++) result[i, 0] = (double)numbers.Count(x => (i == 0 || x > bins[i - 1]) && (i == bins.Count || x <= bins[i]));
                return result;
            });

            // Finance
            Scalar("PMT", 3, 5, (v, _) => Values.Finite(Payment(Num(v[0]), Num(v[1]), Num(v[2]), Num(v, 3, 0), Num(v, 4, 0) != 0)));
            Scalar("FV", 3, 5, (v, _) => Values.Finite(Future(Num(v[0]), Num(v[1]), Num(v[2]), Num(v, 3, 0), Num(v, 4, 0) != 0)));
            Scalar("PV", 3, 5, (v, _) =>
            {
                double rate = Num(v[0]), n = Num(v[1]), payment = Num(v[2]), fv = Num(v, 3, 0);
                return Values.Finite(rate == 0 ? -(fv + payment * n) : -(fv + payment * (Num(v, 4, 0) != 0 ? 1 + rate : 1) * Annuity(rate, n)) / Math.Pow(1 + rate, n));
            });
            Scalar("NPER", 3, 5, (v, _) =>
            {
                double rate = Num(v[0]), payment = Num(v[1]), pv = Num(v[2]), fv = Num(v, 3, 0);
                if (rate == 0) return payment == 0 ? ExcelError.Num : -(pv + fv) / payment;
                double due = payment * (Num(v, 4, 0) != 0 ? 1 + rate : 1) / rate;
                return Values.Finite(Math.Log((due - fv) / (due + pv)) / Math.Log(1 + rate));
            });
            Scalar("IPMT", 4, 6, (v, _) => Values.Finite(Interest(Num(v[0]), Num(v[1]), Num(v[2]), Num(v[3]), Num(v, 4, 0), Num(v, 5, 0) != 0)));
            Scalar("PPMT", 4, 6, (v, _) => Values.Finite(Payment(Num(v[0]), Num(v[2]), Num(v[3]), Num(v, 4, 0), Num(v, 5, 0) != 0) - Interest(Num(v[0]), Num(v[1]), Num(v[2]), Num(v[3]), Num(v, 4, 0), Num(v, 5, 0) != 0)));
            Scalar("RATE", 3, 6, (v, _) => Solve(r => Future(r, Num(v[0]), Num(v[1]), Num(v[2]), Num(v, 4, 0) != 0) - Num(v, 3, 0), Num(v, 5, 0.1)), passOmitted: true);
            foreach (var principal in new[] { false, true })
            {
                Scalar(principal ? "CUMPRINC" : "CUMIPMT", 6, 6, (v, _) =>
                {
                    double rate = Num(v[0]), n = Num(v[1]), pv = Num(v[2]), first = Math.Truncate(Num(v[3])), last = Math.Truncate(Num(v[4])), type = Num(v[5]);
                    if (rate <= 0 || n <= 0 || pv <= 0 || first < 1 || last < first || last > n || type is not (0 or 1)) return ExcelError.Num;
                    double sum = 0, payment = Payment(rate, n, pv, 0, type == 1);
                    for (double p = first; p <= last; p++) sum += Interest(rate, p, n, pv, 0, type == 1) is var i && principal ? payment - i : i;
                    return sum;
                });
            }
            General("NPV", 2, Many, c =>
            {
                double rate = c.Number(0);
                return Values.Finite(NumbersIn(c, 1, c.Count).Select((x, i) => x / Math.Pow(1 + rate, i + 1)).Sum());
            });
            General("IRR", 1, 2, c =>
            {
                if (c.RawArray(0) is ExcelError error) return error;
                double guess = c.Number(1, 0.1);
                var flows = NumbersIn(c, 0, 1, asArray: true);
                if (!flows.Any(x => x > 0) || !flows.Any(x => x < 0)) return ExcelError.Num;
                return Solve(r => flows.Select((x, i) => x / Math.Pow(1 + r, i)).Sum(), guess);
            });
            static List<(double amount, double years)> Dated(Invocation c, int values, int dates)
            {
                var flows = Pairs(c, values, dates).Select(p => (p.x, day: Math.Floor(p.y))).ToList();
                if (flows.Count == 0 || flows.Any(f => f.day < flows[0].day)) throw Bad();
                return flows.Select(f => (f.x, (f.day - flows[0].day) / 365)).ToList();
            }
            General("XNPV", 3, 3, c => c.Number(0) is var rate && rate <= 0 ? throw new UnsupportedFormulaException("XNPV needs a positive rate.") : Dated(c, 1, 2).Sum(f => f.amount / Math.Pow(1 + rate, f.years)));
            General("MIRR", 3, 3, c =>
            {
                var flows = NumbersIn(c, 0, 1);
                double finance = c.Number(1), reinvest = c.Number(2);
                int n = flows.Count;
                double gains = flows.Select((x, i) => x > 0 ? x * Math.Pow(1 + reinvest, n - 1 - i) : 0).Sum(), costs = flows.Select((x, i) => x < 0 ? x / Math.Pow(1 + finance, i) : 0).Sum();
                return gains == 0 || costs == 0 ? ExcelError.Div0 : Math.Pow(gains / -costs, 1d / (n - 1)) - 1;
            });
            Scalar("EFFECT", 2, 2, (v, _) => Num(v[0]) is > 0 and var r && Math.Truncate(Num(v[1])) is >= 1 and var n ? Math.Pow(1 + r / n, n) - 1 : ExcelError.Num);
            Scalar("NOMINAL", 2, 2, (v, _) => Num(v[0]) is > 0 and var r && Math.Truncate(Num(v[1])) is >= 1 and var n ? n * (Math.Pow(1 + r, 1 / n) - 1) : ExcelError.Num);
            Scalar("RRI", 3, 3, (v, _) => Num(v[0]) is > 0 and var n && Num(v[1]) is var pv && pv != 0 ? Values.Finite(Math.Pow(Num(v[2]) / pv, 1 / n) - 1) : ExcelError.Num);
            Scalar("PDURATION", 3, 3, (v, _) => Num(v[0]) is > 0 and var r && Num(v[1]) is > 0 and var pv && Num(v[2]) is > 0 and var fv ? (Math.Log(fv) - Math.Log(pv)) / Math.Log(1 + r) : ExcelError.Num);
            Scalar("SLN", 3, 3, (v, _) => Ratio(Num(v[0]) - Num(v[1]), Num(v[2])));
            Scalar("SYD", 4, 4, (v, _) => Num(v[2]) is > 0 and var life && Num(v[3]) is >= 1 and var p && p <= life ? (Num(v[0]) - Num(v[1])) * (life - p + 1) * 2 / (life * (life + 1)) : ExcelError.Num);
            Scalar("DDB", 4, 5, (v, _) => Declining(Num(v[0]), Num(v[1]), Num(v[2]), Num(v[3]), Num(v, 4, 2)));
            Scalar("DB", 4, 5, (v, _) =>
            {
                double cost = Num(v[0]), salvage = Num(v[1]), life = Math.Truncate(Num(v[2])), period = Math.Truncate(Num(v[3])), months = Math.Truncate(Num(v, 4, 12));
                if (cost < 0 || salvage < 0 || life < 1 || period < 1 || months is < 1 or > 12 || period > life + (months < 12 ? 1 : 0)) return ExcelError.Num;
                if (cost == 0) return 0d;
                double rate = Round(1 - Math.Pow(salvage / cost, 1 / life), 3, HalfAway), total = 0, amount = 0;
                for (int i = 1; i <= period; i++)
                {
                    amount = i == 1 ? cost * rate * months / 12 : i > life ? (cost - total) * rate * (12 - months) / 12 : (cost - total) * rate;
                    total += amount;
                }
                return amount;
            });

            // Number systems and bits
            Scalar("DEC2BIN", 1, 2, (v, _) => ToSystem(v, 2, -512, 511), passOmitted: true);
            Scalar("DEC2OCT", 1, 2, (v, _) => ToSystem(v, 8, -536870912, 536870911), passOmitted: true);
            Scalar("DEC2HEX", 1, 2, (v, _) => ToSystem(v, 16, -549755813888, 549755813887), passOmitted: true);
            foreach (var (from, radix) in new[] { ("BIN", 2), ("OCT", 8), ("HEX", 16) })
            {
                Scalar(from + "2DEC", 1, 1, (v, _) => FromSystem(v[0], radix));
                foreach (var (to, other, min, max) in new[] { ("BIN", 2, -512d, 511d), ("OCT", 8, -536870912d, 536870911d), ("HEX", 16, -549755813888d, 549755813887d) })
                {
                    if (from != to) Scalar(from + "2" + to, 1, 2, (v, _) => ToSystem([FromSystem(v[0], radix), .. v[1..]], other, min, max), passOmitted: true);
                }
            }
            static long Bits(object? v) => Num(v) is >= 0 and < 281474976710656 and var d && d == Math.Floor(d) ? (long)d : throw Bad();
            Scalar("BITAND", 2, 2, (v, _) => (double)(Bits(v[0]) & Bits(v[1])));
            Scalar("BITOR", 2, 2, (v, _) => (double)(Bits(v[0]) | Bits(v[1])));
            Scalar("BITXOR", 2, 2, (v, _) => (double)(Bits(v[0]) ^ Bits(v[1])));
            static object Shift(object?[] v, int sign)
            {
                double by = Math.Truncate(Num(v[1])) * sign;
                if (Math.Abs(by) > 53) return ExcelError.Num;
                double result = Math.Floor(Bits(v[0]) * Math.Pow(2, by));
                return result >= 281474976710656 ? ExcelError.Num : result;
            }
            Scalar("BITLSHIFT", 2, 2, (v, _) => Shift(v, 1));
            Scalar("BITRSHIFT", 2, 2, (v, _) => Shift(v, -1));
            Scalar("DELTA", 1, 2, (v, _) => Num(v[0]) == Num(v, 1, 0) ? 1d : 0d);
            Scalar("GESTEP", 1, 2, (v, _) => Num(v[0]) >= Num(v, 1, 0) ? 1d : 0d);

            // Databases
            General("DSUM", 3, 3, c => RecordNumbers(c).Sum());
            General("DAVERAGE", 3, 3, c => RecordNumbers(c) is { Count: > 0 } n ? n.Sum() / n.Count : ExcelError.Div0);
            General("DMAX", 3, 3, c => RecordNumbers(c).DefaultIfEmpty().Max());
            General("DMIN", 3, 3, c => RecordNumbers(c).DefaultIfEmpty().Min());
            General("DPRODUCT", 3, 3, c => RecordNumbers(c) is { Count: > 0 } n ? n.Aggregate((a, b) => a * b) : 0d);
            General("DCOUNT", 3, 3, c => (double)Records(c, fieldNeeded: false).Count(v => v is double));
            General("DCOUNTA", 3, 3, c => (double)Records(c, fieldNeeded: false).Count(v => v != null));
            General("DSTDEV", 3, 3, c => Deviation(RecordNumbers(c), true, true));
            General("DSTDEVP", 3, 3, c => Deviation(RecordNumbers(c), false, true));
            General("DVAR", 3, 3, c => Deviation(RecordNumbers(c), true, false));
            General("DVARP", 3, 3, c => Deviation(RecordNumbers(c), false, false));
            General("DGET", 3, 3, c => Records(c).Where(v => v != null).Take(2).ToList() switch { [var only] => only, [] => ExcelError.Value, _ => ExcelError.Num });
        }
    }
}
