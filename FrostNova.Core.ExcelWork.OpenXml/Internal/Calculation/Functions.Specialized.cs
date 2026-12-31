using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    internal static partial class Functions
    {
        #region bonds

        /// <summary>The interest period around a settlement day, counted back from the maturity.</summary>
        private readonly record struct Coupon(double Before, double After, int Remaining, double Days, double Passed, double Left, int Frequency, double LastPart);

        private static int Basis(object?[] v, int i) => Math.Truncate(Num(v, i, 0)) is >= 0 and <= 4 and var basis ? (int)basis : throw Bad();

        private static int FrequencyOf(object? value) => Math.Truncate(Num(value)) is (1 or 2 or 4) and var f ? (int)f : throw Bad();

        /// <summary>A day some months earlier; the last day of a month stays the last day.</summary>
        private static double MonthsBefore(double day, int months, WorkbookContext book)
        {
            var (year, month, d) = YearMonthDay(day, book);
            bool last = d == DateTime.DaysInMonth(year, month);
            int index = year * 12 + month - 1 - months;
            if (index < 1900 * 12) throw Bad();
            int length = DateTime.DaysInMonth(index / 12, index % 12 + 1);
            return Values.MonthSerial(index / 12, index % 12 + 1, book.Uses1904) + (last ? length : Math.Min(d, length)) - 1;
        }

        private static Coupon CouponOf(double settlement, double maturity, int frequency, int basis, WorkbookContext book)
        {
            if (settlement >= maturity) throw Bad();
            int remaining = 1;
            while (MonthsBefore(maturity, 12 / frequency * remaining, book) > settlement) remaining++;
            double before = MonthsBefore(maturity, 12 / frequency * remaining, book), after = remaining == 1 ? maturity : MonthsBefore(maturity, 12 / frequency * (remaining - 1), book);
            var (a, s, b) = (YearMonthDay(before, book), YearMonthDay(settlement, book), YearMonthDay(after, book));
            double days = basis switch { 1 => after - before, 3 => 365d / frequency, _ => 360d / frequency };
            double passed = basis is 0 or 4 ? Days360(a, s, basis == 4, lastOfFebruary: basis == 0) : settlement - before;
            double left = basis switch { 0 => days - passed, 4 => Days360(s, b, true), _ => after - settlement };
            // YIELD divides the last period in a way of its own.
            double lastPart = basis switch { 0 => Days360(s, b, false, lastOfFebruary: true) / days, 4 => left / days, _ => (after - settlement) / (after - before) };
            return new Coupon(before, after, remaining, days, passed, left, frequency, lastPart);
        }

        /// <summary>The price without the interest accrued so far.</summary>
        private static double PriceOf(Coupon c, double rate, double yield, double redemption)
        {
            double interest = 100 * rate / c.Frequency, step = yield / c.Frequency, part = (c.Days - c.Passed) / c.Days, accrued = interest * c.Passed / c.Days;
            if (c.Remaining == 1) return (redemption + interest) / (1 + part * step) - accrued;
            double sum = redemption / Math.Pow(1 + step, c.Remaining - 1 + part);
            for (int k = 0; k < c.Remaining; k++) sum += interest / Math.Pow(1 + step, k + part);
            return sum - accrued;
        }

        private static double YieldOf(Coupon c, int basis, double rate, double price, double redemption)
        {
            double interest = 100 * rate / c.Frequency;
            if (c.Remaining == 1)
            {
                double paid = price + interest * (basis is 0 or 4 ? c.Passed / c.Days : 1 - c.LastPart);
                return (redemption + interest - paid) / paid * c.Frequency / c.LastPart;
            }
            double low = -0.99 * c.Frequency, high = 1;
            while (PriceOf(c, rate, high, redemption) > price) if ((high *= 2) > 1e6) throw Bad();
            if (PriceOf(c, rate, low, redemption) < price) throw Bad();
            return Bisect(y => -PriceOf(c, rate, y, redemption), -price, low, high, y => (PriceOf(c, rate, y - 1e-6, redemption) - PriceOf(c, rate, y + 1e-6, redemption)) / 2e-6);
        }

        private static void RegisterBonds()
        {
            Dates("COUPNUM", c => c.Remaining);
            Dates("COUPPCD", c => c.Before);
            Dates("COUPNCD", c => c.After);
            ToolPak("COUPDAYS", 3, 4, (v, book) => Basis(v, 3) == 1 && (YearMonthDay(WholeDay(v[1]), book).Day > 28 || YearMonthDay(WholeDay(v[1]) + 1, book).Day == 1)
                ? throw new UnsupportedFormulaException("COUPDAYS with actual days is not supported for maturities at the end of a month.")
                : CouponOf(WholeDay(v[0]), WholeDay(v[1]), FrequencyOf(v[2]), Basis(v, 3), book).Days);
            Dates("COUPDAYBS", c => c.Passed);
            Dates("COUPDAYSNC", c => c.Left);
            static void Dates(string name, Func<Coupon, double> result)
                => ToolPak(name, 3, 4, (v, book) => result(CouponOf(WholeDay(v[0]), WholeDay(v[1]), FrequencyOf(v[2]), Basis(v, 3), book)));

            ToolPak("PRICE", 6, 7, (v, book) => Num(v[2]) is >= 0 and var rate && Num(v[3]) is >= 0 and var yield && Num(v[4]) is > 0 and var redemption
                ? PriceOf(CouponOf(WholeDay(v[0]), WholeDay(v[1]), FrequencyOf(v[5]), Basis(v, 6), book), rate, yield, redemption) : ExcelError.Num);
            ToolPak("YIELD", 6, 7, (v, book) => Num(v[2]) is >= 0 and var rate && Num(v[3]) is > 0 and var price && Num(v[4]) is > 0 and var redemption
                ? YieldOf(CouponOf(WholeDay(v[0]), WholeDay(v[1]), FrequencyOf(v[5]), Basis(v, 6), book), Basis(v, 6), rate, price, redemption) : ExcelError.Num);
            ToolPak("DURATION", 5, 6, (v, book) => Duration(v, book, false));
            ToolPak("MDURATION", 5, 6, (v, book) => Duration(v, book, true));
            static object Duration(object?[] v, WorkbookContext book, bool modified)
            {
                double rate = Num(v[2]), yield = Num(v[3]);
                if (rate < 0 || yield < 0) return ExcelError.Num;
                var c = CouponOf(WholeDay(v[0]), WholeDay(v[1]), FrequencyOf(v[4]), Basis(v, 5), book);
                double interest = 100 * rate / c.Frequency, step = 1 + yield / c.Frequency, part = (c.Days - c.Passed) / c.Days, value = 0, weighted = 0;
                for (int k = 0; k < c.Remaining; k++)
                {
                    double present = (interest + (k == c.Remaining - 1 ? 100 : 0)) / Math.Pow(step, k + part);
                    value += present;
                    weighted += present * (k + part);
                }
                return weighted / value / c.Frequency / (modified ? step : 1);
            }

            ToolPak("ACCRINTM", 4, 5, (v, book) => WholeDay(v[0]) is var issue && WholeDay(v[1]) is var end && issue < end && Num(v[2]) is > 0 and var rate && Num(v[3]) is > 0 and var par
                ? par * rate * Share(issue, end, Basis(v, 4), book) : ExcelError.Num);
            ToolPak("PRICEMAT", 5, 6, (v, book) =>
            {
                double settlement = WholeDay(v[0]), maturity = WholeDay(v[1]), issue = WholeDay(v[2]), rate = Num(v[3]), yield = Num(v[4]);
                int basis = Basis(v, 5);
                if (settlement >= maturity || issue >= settlement || rate < 0 || yield < 0) return ExcelError.Num;
                var (all, passed) = Shares(issue, settlement, maturity, basis, book);
                double left = all - passed;
                return (100 + all * rate * 100) / (1 + left * yield) - passed * rate * 100;
            });
            ToolPak("YIELDMAT", 5, 6, (v, book) =>
            {
                double settlement = WholeDay(v[0]), maturity = WholeDay(v[1]), issue = WholeDay(v[2]), rate = Num(v[3]), price = Num(v[4]);
                int basis = Basis(v, 5);
                if (settlement >= maturity || issue >= settlement || rate < 0 || price <= 0) return ExcelError.Num;
                var (all, passed) = Shares(issue, settlement, maturity, basis, book);
                double paid = price / 100 + passed * rate;
                return (1 + all * rate - paid) / paid / (all - passed);
            });
            ToolPak("TBILLEQ", 3, 3, (v, book) =>
            {
                double from = WholeDay(v[0]), to = WholeDay(v[1]), rate = Num(v[2]), days = to - from;
                var (a, b) = (YearMonthDay(from, book), YearMonthDay(to, book));
                if (days <= 0 || rate <= 0 || (b.Year, b.Month, b.Day).CompareTo((a.Year + 1, a.Month, a.Day)) > 0) return ExcelError.Num;
                double price = 1 - rate * days / 360, year = days == 366 ? 366 : 365, share = days / year;
                if (price <= 0) return ExcelError.Num;
                if (days <= 182) return 365 * rate / (360 - rate * days);
                return (-2 * share + 2 * Math.Sqrt(share * share - (2 * share - 1) * (1 - 1 / price))) / (2 * share - 1);
            });
            // With actual days, both parts are measured in years as long as those from issue to settlement.
            static (double all, double passed) Shares(double issue, double settlement, double maturity, int basis, WorkbookContext book)
            {
                double passed = Share(issue, settlement, basis, book);
                if (basis != 1) return (Share(issue, maturity, basis, book), passed);
                return ((maturity - issue) / (settlement - issue) * passed, passed);
            }
            static double Share(double from, double to, int basis, WorkbookContext book) => (double)Check(YearShare(from, to, basis, book))!;
        }

        #endregion

        #region complex numbers

        private static (Complex value, char unit) ComplexOf(object? value)
        {
            if (value is null) return (0, ' ');
            if (value is double d) return (d, ' ');
            var text = Str(value);
            const string number = @"(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?";
            // Excel accepts full-width digits, spaces around the parts, and a second sign.
            text = Regex.Replace(text.Trim(' '), "[０-９]", d => ((char)(d.Value[0] - '０' + '0')).ToString());
            text = Regex.Replace(text, @"^([+-]) +(?=[0-9.])|(?<=[0-9.]) *([+-]) *([+-])? *(?=[0-9.])|(?<=[0-9.]) +([+-])(?=[ij])|(?<=[0-9.]) +(?=[ij]$)",
                s => s.Value.Trim() is "" ? "" : s.Value.Count(c => c == '-') == 1 ? "-" : "+");
            var m = Regex.Match(text, $@"^(?<re>[+-]?{number})?(?:(?<im>(?:^[+-]?|[+-])(?:{number})?)(?<unit>[ij]))?$", RegexOptions.ExplicitCapture);
            if (!m.Success || text.Length == 0) throw Bad();
            double re = m.Groups["re"].Success ? Parse(m.Groups["re"].Value) : 0;
            if (!m.Groups["unit"].Success) return (re, ' ');
            var im = m.Groups["im"].Value;
            return (new Complex(re, im is "" or "+" ? 1 : im == "-" ? -1 : Parse(im)), m.Groups["unit"].Value[0]);
            static double Parse(string s) => double.Parse(s, CultureInfo.InvariantCulture) is var d && double.IsFinite(d) ? d : throw Bad();
        }

        private static object TextOf(Complex z, char unit)
        {
            if (!double.IsFinite(z.Real) || !double.IsFinite(z.Imaginary)) return ExcelError.Num;
            if (unit == ' ') unit = 'i';
            var im = z.Imaginary == 1 ? "" : z.Imaginary == -1 ? "-" : Str(z.Imaginary);
            if (z.Imaginary == 0) return Str(z.Real);
            return z.Real == 0 ? im + unit : Str(z.Real) + (im.StartsWith('-') ? "" : "+") + im + unit;
        }

        private static char CommonUnit(char a, char b, ExcelError error) => a == ' ' || a == b ? b : b == ' ' ? a : throw Bad(error);

        private static void RegisterComplex()
        {
            ToolPak("COMPLEX", 2, 3, (v, _) => (v.Length < 3 || v[2] == Omitted ? "i" : Str(v[2])) is var unit && unit is "" or "i" or "j" ? TextOf(new Complex(Num(v[0]), Num(v[1])), unit == "j" ? 'j' : 'i') : ExcelError.Value);
            Of("IMREAL", z => z.Real);
            Of("IMAGINARY", z => z.Imaginary);
            Of("IMABS", Complex.Abs);
            Of("IMARGUMENT", z => z == 0 ? throw Bad(ExcelError.Div0) : z.Phase);
            static void Of(string name, Func<Complex, double> f) => ToolPak(name, 1, 1, (v, _) => f(ComplexOf(v[0]).value));

            Turn("IMCONJUGATE", Complex.Conjugate);
            Turn("IMSQRT", z => z == 0 ? 0 : Complex.FromPolarCoordinates(Math.Sqrt(Complex.Abs(z)), z.Phase / 2));
            Turn("IMEXP", z => new Complex(Math.Exp(z.Real) * Math.Cos(z.Imaginary), Math.Exp(z.Real) * Math.Sin(z.Imaginary)));
            Turn("IMLN", Ln);
            Turn("IMLOG10", z => Ln(z) / Math.Log(10));
            Turn("IMLOG2", z => Ln(z) / Math.Log(2));
            Turn("IMSIN", Sin);
            Turn("IMCOS", Cos);
            Turn("IMTAN", z => Angle(z) is var a && Math.Cos(a) + Math.Cosh(2 * z.Imaginary) is not 0 and var d ? new Complex(Math.Sin(a) / d, Math.Sinh(2 * z.Imaginary) / d) : throw Bad());
            Turn("IMSEC", z => Over(1, Cos(z)));
            Turn("IMCSC", z => Over(1, Sin(z)));
            Turn("IMCOT", z => Angle(z) is var a && Math.Cosh(2 * z.Imaginary) - Math.Cos(a) is not 0 and var d ? new Complex(Math.Sin(a) / d, -Math.Sinh(2 * z.Imaginary) / d) : throw Bad());
            static double Angle(Complex z) => 2 * Limited(z.Real);
            Turn("IMSINH", Sinh);
            Turn("IMCOSH", Cosh);
            Turn("IMSECH", z => Over(1, Cosh(z)));
            Turn("IMCSCH", z => Over(1, Sinh(z)));
            static void Turn(string name, Func<Complex, Complex> f) => ToolPak(name, 1, 1, (v, _) => ComplexOf(v[0]) is var z ? TextOf(f(z.value), z.unit) : null);
            static Complex Ln(Complex z) => z == 0 ? throw Bad() : new Complex(Math.Log(Complex.Abs(z)), z.Phase);
            static double Limited(double angle) => Math.Abs(angle) < 134217728 ? angle : throw Bad();
            static Complex Sin(Complex z) => new(Math.Sin(Limited(z.Real)) * Math.Cosh(z.Imaginary), Math.Cos(z.Real) * Math.Sinh(z.Imaginary));
            static Complex Cos(Complex z) => new(Math.Cos(Limited(z.Real)) * Math.Cosh(z.Imaginary), -Math.Sin(z.Real) * Math.Sinh(z.Imaginary));
            static Complex Sinh(Complex z) => new(Math.Sinh(z.Real) * Math.Cos(z.Imaginary), Math.Cosh(z.Real) * Math.Sin(z.Imaginary));
            static Complex Cosh(Complex z) => new(Math.Cosh(z.Real) * Math.Cos(z.Imaginary), Math.Sinh(z.Real) * Math.Sin(z.Imaginary));
            static Complex Over(Complex a, Complex b)
            {
                double size = b.Real * b.Real + b.Imaginary * b.Imaginary;
                return size == 0 ? throw Bad() : new Complex((a.Real * b.Real + a.Imaginary * b.Imaginary) / size, (a.Imaginary * b.Real - a.Real * b.Imaginary) / size);
            }

            ToolPak("IMSUB", 2, 2, (v, _) => (ComplexOf(v[0]), ComplexOf(v[1])) is var (a, b) ? TextOf(a.value - b.value, CommonUnit(a.unit, b.unit, ExcelError.Num)) : null);
            ToolPak("IMDIV", 2, 2, (v, _) => (ComplexOf(v[0]), ComplexOf(v[1])) is var (a, b) ? TextOf(Over(a.value, b.value), CommonUnit(a.unit, b.unit, ExcelError.Num)) : null);
            ToolPak("IMPOWER", 2, 2, (v, _) =>
            {
                var (z, unit) = ComplexOf(v[0]);
                double power = Num(v[1]);
                if (z == 0) return power > 0 ? "0" : ExcelError.Num;
                return TextOf(Complex.FromPolarCoordinates(Math.Pow(Complex.Abs(z), power), z.Phase * power), unit);
            });
            General("IMSUM", 1, 255, c => Together(c, 0, (a, b) => a + b));
            General("IMPRODUCT", 1, 255, c => Together(c, 1, (a, b) => new Complex(a.Real * b.Real - a.Imaginary * b.Imaginary, a.Real * b.Imaginary + a.Imaginary * b.Real)));
            static object Together(Invocation c, Complex start, Func<Complex, Complex, Complex> add)
            {
                char unit = ' ';
                foreach (var value in AllValues(c))
                {
                    if (Check(value) is null) continue;
                    if (value is bool) return ExcelError.Value;
                    var (z, own) = ComplexOf(value);
                    unit = CommonUnit(unit, own, ExcelError.Value);
                    start = add(start, z);
                }
                return TextOf(start, unit);
            }
        }

        #endregion

        #region more distributions and tests

        private static void RegisterTests()
        {
            Scalar("BETADIST", 3, 5, (v, _) => BetaPlace(v, 3) is var (x, size) ? IncompleteBeta(Positive(v[1]), Positive(v[2]), x) : null);
            Scalar("BETA.DIST", 4, 6, (v, _) =>
            {
                var (x, size) = BetaPlace(v, 4);
                double a = Positive(v[1]), b = Positive(v[2]);
                if (Cumulative(v[3])) return IncompleteBeta(a, b, x);
                if (x == 0 && a <= 1 || x == 1 && b <= 1) return ExcelError.Num;
                return BetaDensity(a, b, x) / size;
            });
            foreach (var name in new[] { "BETAINV", "BETA.INV" }) Scalar(name, 3, 5, (v, _) =>
            {
                double p = Num(v[0]), a = Positive(v[1]), b = Positive(v[2]), low = Num(v, 3, 0), high = Num(v, 4, 1);
                return p <= 0 || p >= 1 || low >= high ? ExcelError.Num : low + (high - low) * BetaInverse(p, a, b);
            });
            static double Positive(object? value) => Num(value) is > 0 and var d ? d : throw Bad();
            static (double x, double size) BetaPlace(object?[] v, int i)
            {
                double x = Num(v[0]), low = Num(v, i, 0), high = Num(v, i + 1, 1);
                return low >= high || x < low || x > high ? throw Bad() : ((x - low) / (high - low), high - low);
            }
            static double BetaDensity(double a, double b, double x) => x == 0 ? a == 1 ? b : 0 : x == 1 ? b == 1 ? a : 0
                : Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + (a - 1) * Math.Log(x) + (b - 1) * Math.Log(1 - x));
            static double BetaInverse(double p, double a, double b) => p == 1 ? 1 : Bisect(x => IncompleteBeta(a, b, x), p, 0, 1, x => BetaDensity(a, b, x));

            foreach (var name in new[] { "FINV", "F.INV.RT" }) Scalar(name, 3, 3, (v, _) => FInverse(Num(v[0]), v, true));
            Scalar("F.INV", 3, 3, (v, _) => FInverse(Num(v[0]), v, false));
            static object FInverse(double p, object?[] v, bool upper)
            {
                double a = Freedom(v[1]), b = Freedom(v[2]);
                if (p < 0 || p > 1 || p == (upper ? 0 : 1)) return ExcelError.Num;
                if (p == (upper ? 1 : 0)) return 0d;
                // Search on the side where the share is small, for precision.
                double other = upper ? BetaInverse(p, b / 2, a / 2) : double.NaN, x = upper ? double.NaN : BetaInverse(p, a / 2, b / 2);
                return upper ? b * (1 - other) / (a * other) : b * x / (a * (1 - x));
            }
            static double Freedom(object? value) => Math.Truncate(Num(value)) is >= 1 and <= 1e10 and var d ? d : throw Bad();

            Scalar("CONFIDENCE.T", 3, 3, (v, _) =>
            {
                double alpha = Num(v[0]), deviation = Num(v[1]), n = Math.Truncate(Num(v[2]));
                if (alpha <= 0 || alpha >= 1 || deviation <= 0 || n < 1) return ExcelError.Num;
                if (n == 1) return ExcelError.Div0;
                double high = 1, df = n - 1;
                while (StudentTail(high, df) > alpha / 2 && high < 1e150) high *= 2;
                return Bisect(t => -StudentTail(t, df), -alpha / 2, 0, high, t => StudentDensity(t, df)) * deviation / Math.Sqrt(n);
            });

            foreach (var name in new[] { "CHITEST", "CHISQ.TEST" }) General(name, 2, 2, c =>
            {
                object?[,] actual = c.ArrayExpression(0), expected = c.ArrayExpression(1);
                int rows = actual.GetLength(0), columns = actual.GetLength(1);
                if (actual.Length != expected.Length || actual.Length == 1) return ExcelError.NA;
                var others = expected.Cast<object?>().ToList(); // cells correspond row by row, whatever the shape
                double sum = 0;
                for (int i = 0; i < rows; i++)
                {
                    for (int j = 0; j < columns; j++)
                    {
                        if (Check(actual[i, j]) is not double a || Check(others[i * columns + j]) is not double e) throw new UnsupportedFormulaException("The test needs numbers in all cells.");
                        if (e == 0) return ExcelError.Div0;
                        if (e < 0) return ExcelError.Num;
                        sum += (a - e) * (a - e) / e;
                    }
                }
                return IncompleteGamma((rows > 1 && columns > 1 ? (rows - 1) * (columns - 1) : actual.Length - 1) / 2d, sum / 2, true);
            });
            foreach (var name in new[] { "FTEST", "F.TEST" }) General(name, 2, 2, c =>
            {
                var (a, b) = (Sample(NumbersIn(c, 0, 1, asArray: true)), Sample(NumbersIn(c, 1, 2, asArray: true)));
                if (a.variance == 0 || b.variance == 0) return ExcelError.Div0;
                double x = a.variance / b.variance, m = a.count - 1, n = b.count - 1;
                double upper = IncompleteBeta(n / 2, m / 2, n / (m * x + n)), lower = IncompleteBeta(m / 2, n / 2, m * x / (m * x + n));
                return 2 * Math.Min(upper, lower);
            });
            foreach (var name in new[] { "TTEST", "T.TEST" }) General(name, 4, 4, c =>
            {
                double tails = Math.Truncate(c.Number(2)), kind = Math.Truncate(c.Number(3)), t, df;
                if (tails is not (1 or 2) || kind is not (1 or 2 or 3)) return ExcelError.Num;
                if (kind == 1)
                {
                    var differences = Pairs(c, 0, 1).Select(p => p.x - p.y).ToList();
                    var d = Sample(differences);
                    if (d.variance == 0) return ExcelError.Div0;
                    (t, df) = (d.mean / Math.Sqrt(d.variance / d.count), d.count - 1);
                }
                else
                {
                    var (a, b) = (Sample(NumbersIn(c, 0, 1, asArray: true)), Sample(NumbersIn(c, 1, 2, asArray: true)));
                    double p = a.variance / a.count, q = b.variance / b.count;
                    if (p + q == 0) return ExcelError.Div0;
                    if (kind == 2)
                    {
                        df = a.count + b.count - 2;
                        double pooled = ((a.count - 1) * a.variance + (b.count - 1) * b.variance) / df;
                        t = (a.mean - b.mean) / Math.Sqrt(pooled * (1d / a.count + 1d / b.count));
                    }
                    else (t, df) = ((a.mean - b.mean) / Math.Sqrt(p + q), (p + q) * (p + q) / (p * p / (a.count - 1) + q * q / (b.count - 1)));
                }
                return tails * StudentTail(Math.Abs(t), df);
            });
            static (int count, double mean, double variance) Sample(List<double> n)
            {
                if (n.Count < 2) throw Bad(ExcelError.Div0);
                double mean = Sum(n) / n.Count;
                return (n.Count, mean, n.Sum(x => (x - mean) * (x - mean)) / (n.Count - 1));
            }
        }

        #endregion

        #region information

        private static void RegisterInformation()
        {
            General("CELL", 1, 2, c =>
            {
                // Without a cell the answer is about the one selected last.
                if (!c.Has(1)) throw new UnsupportedFormulaException("CELL without a reference is not supported.");
                var kind = Str(c.Value(0)).ToLowerInvariant();
                if (Check(c.Raw(1)) is not CellRange range) throw new UnsupportedFormulaException("CELL needs a reference.");
                var a = range.Area;
                switch (kind)
                {
                    case "row": return (double)a.Row1;
                    case "col": return (double)a.Column1;
                    case "address" when range.Sheet == c.Scope.Sheet: return "$" + ExcelFunctions.GetColumnName(a.Column1) + "$" + a.Row1;
                    case "contents": return Check(c.Calculator.CellValue(range.Sheet, a.Row1, a.Column1, c.Scope.Depth)) ?? 0d;
                    case "type": return c.Calculator.CellValue(range.Sheet, a.Row1, a.Column1, c.Scope.Depth) switch { null => "b", string => "l", _ => "v" };
                    case "filename": return c.Calculator.Book.LocationOf(range.Sheet) ?? throw new UnsupportedFormulaException("The file has no name yet.");
                    case "format" or "width" or "color" or "prefix" or "protect" or "parentheses" or "address": throw new UnsupportedFormulaException($"CELL(\"{kind}\") is not supported.");
                    default: return ExcelError.Value;
                }
            });
            General("PHONETIC", 1, 1, c =>
            {
                if (Check(c.Raw(0)) is not CellRange range) throw new UnsupportedFormulaException("PHONETIC needs a reference.");
                if (!range.Area.IsSingleCell) throw new UnsupportedFormulaException("PHONETIC of several cells is not supported.");
                return range.Sheet.Peek(range.Area.Row1, range.Area.Column1) is { } cell ? range.Sheet.ReadingOf(cell) ?? throw new UnsupportedFormulaException("The reading of this cell is not known.") : "";
            });
            Scalar("VALUETOTEXT", 1, 2, (v, _) => Math.Truncate(Num(v, 1, 0)) switch { 0 => Shown(v[0], false), 1 => Shown(v[0], true), _ => ExcelError.Value }, passErrors: true);
            General("ARRAYTOTEXT", 1, 2, c =>
            {
                double format = Math.Truncate(c.Number(1, 0));
                if (format is not (0 or 1)) return ExcelError.Value;
                var values = c.ArrayExpression(0);
                if (values.Length == 1 && format == 1 && values[0, 0] is null or ExcelError) return values[0, 0] ?? ExcelError.Value;
                var rows = Enumerable.Range(0, values.GetLength(0)).Select(r => Enumerable.Range(0, values.GetLength(1)).Select(k => Shown(values[r, k], format == 1)));
                return format == 0 ? string.Join(", ", rows.SelectMany(r => r)) : "{" + string.Join(";", rows.Select(r => string.Join(",", r))) + "}";
            });
            static string Shown(object? value, bool strict) => value switch
            {
                ExcelError e => e.Code,
                string s when strict => "\"" + s.Replace("\"", "\"\"") + "\"",
                _ => Str(value),
            };
        }

        #endregion

        /// <summary>Like <see cref="Scalar"/>, for functions of the former Analysis ToolPak.</summary>
        private static void ToolPak(string name, int min, int max, Func<object?[], WorkbookContext, object?> run)
        {
            Strict.Add(name);
            Scalar(name, min, max, run);
        }
    }
}
