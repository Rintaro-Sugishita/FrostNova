namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    // Probability distributions, regression, matrices, units and less common financial functions.
    internal static partial class Functions
    {
        #region distributions

        /// <summary>The error function, by its series near zero and a continued fraction for the rest.</summary>
        private static double Erf(double x) => Math.Abs(x) < 2 ? ErfSeries(x) : x > 0 ? 1 - ErfcTail(x) : ErfcTail(-x) - 1;

        private static double Erfc(double x) => x < 2 ? 1 - Erf(x) : ErfcTail(x);

        private static double ErfSeries(double x)
        {
            double term = x, sum = x;
            for (int n = 1; n < 200 && Math.Abs(term) > 1e-18 * Math.Abs(sum); n++) sum += term *= 2 * x * x / (2 * n + 1);
            return 2 / Math.Sqrt(Math.PI) * Math.Exp(-x * x) * sum;
        }

        private static double ErfcTail(double x)
        {
            if (x > 27) return 0;
            double fraction = x;
            for (int n = 200; n > 0; n--) fraction = x + n / 2d / fraction;
            return Math.Exp(-x * x) / Math.Sqrt(Math.PI) / fraction;
        }

        private static double NormalDensity(double z) => Math.Exp(-z * z / 2) / Math.Sqrt(2 * Math.PI);
        private static double Normal(double z) => z < 0 ? Erfc(-z / Math.Sqrt(2)) / 2 : (1 + Erf(z / Math.Sqrt(2))) / 2;

        private static double NormalInverse(double p)
        {
            if (p is <= 0 or >= 1) throw Bad();
            if (p == 0.5) return 0;
            if (p > 0.5) return -NormalInverse(1 - p);
            return Bisect(z => Normal(z), p, -40, 0, NormalDensity);
        }

        /// <summary>Where a rising function reaches a value: Newton's steps, kept inside a shrinking interval.</summary>
        private static double Bisect(Func<double, double> f, double target, double low, double high, Func<double, double> slope)
        {
            double x = (low + high) / 2;
            for (int i = 0; i < 400; i++)
            {
                double difference = f(x) - target;
                if (difference == 0) return x;
                if (difference < 0) low = x; else high = x;
                double next = x - difference / slope(x);
                if (!(next > low && next < high)) next = (low + high) / 2;
                if (Math.Abs(next - x) <= 1e-16 * Math.Abs(x) || next == low || next == high) return next;
                x = next;
            }
            return x;
        }

        /// <summary>The logarithm of the gamma function: Stirling's series after moving the argument up.</summary>
        private static double LogGamma(double x)
        {
            double shift = 0;
            if (x < 20)
            {
                double product = 1;
                for (; x < 20; x++) product *= x;
                shift = Math.Log(product);
            }
            double r = 1 / (x * x);
            return (x - 0.5) * Math.Log(x) - x + Math.Log(2 * Math.PI) / 2 + (1 / 12d - r * (1 / 360d - r * (1 / 1260d - r * (1 / 1680d - r / 1188)))) / x - shift;
        }

        private static double Gamma(double x)
        {
            if (x <= 0 && x == Math.Floor(x)) throw Bad();
            if (x == Math.Floor(x) && x < 172) return Factorial((long)x - 1);
            if (x < 0.5) return Math.PI / (Math.Sin(Math.PI * x) * Gamma(1 - x));
            return Values.Finite(Math.Exp(LogGamma(x))) is double d ? d : throw Bad();
        }

        /// <summary>The regularized lower incomplete gamma function, or the upper one.</summary>
        private static double IncompleteGamma(double a, double x, bool upper)
        {
            if (x <= 0) return upper ? 1 : 0;
            double front = Math.Exp(a * Math.Log(x) - x - LogGamma(a));
            if (x < a + 1)
            {
                double term = 1 / a, sum = term;
                for (int n = 1; n < 100000 && term > 1e-17 * sum; n++) sum += term *= x / (a + n);
                return upper ? 1 - front * sum : front * sum;
            }
            double b = x + 1 - a, c = 1e300, d = 1 / b, h = d;
            for (int i = 1; i < 100000; i++)
            {
                double an = -i * (i - a);
                b += 2;
                d = 1 / Tiny(an * d + b);
                c = Tiny(b + an / c);
                h *= d * c;
                if (Math.Abs(d * c - 1) < 1e-16) break;
            }
            return upper ? front * h : 1 - front * h;
        }

        private static double Tiny(double d) => Math.Abs(d) < 1e-300 ? 1e-300 : d;

        /// <summary>The regularized incomplete beta function.</summary>
        private static double IncompleteBeta(double a, double b, double x)
        {
            if (x <= 0) return 0;
            if (x >= 1) return 1;
            if (x > (a + 1) / (a + b + 2)) return 1 - IncompleteBeta(b, a, 1 - x);
            double front = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + a * Math.Log(x) + b * Math.Log(1 - x)) / a;
            double c = 1, d = 1 / Tiny(1 - (a + b) * x / (a + 1)), h = d;
            for (int m = 1; m < 100000; m++)
            {
                double even = m * (b - m) * x / ((a + 2 * m - 1) * (a + 2 * m));
                d = 1 / Tiny(1 + even * d);
                c = Tiny(1 + even / c);
                h *= d * c;
                double odd = -(a + m) * (a + b + m) * x / ((a + 2 * m) * (a + 2 * m + 1));
                d = 1 / Tiny(1 + odd * d);
                c = Tiny(1 + odd / c);
                h *= d * c;
                if (Math.Abs(d * c - 1) < 1e-16) break;
            }
            return front * h;
        }

        /// <summary>The probability that Student's t exceeds a non-negative value.</summary>
        private static double StudentTail(double t, double df) => IncompleteBeta(df / 2, 0.5, df / (df + t * t)) / 2;

        private static double StudentDensity(double t, double df) => Math.Exp(LogGamma((df + 1) / 2) - LogGamma(df / 2) - (df + 1) / 2 * Math.Log(1 + t * t / df)) / Math.Sqrt(df * Math.PI);

        private static double Binomial(double k, double n, double p) => k > n ? 0 : Choose(n, k) * Math.Pow(p, k) * Math.Pow(1 - p, n - k);

        private static double Hypergeometric(double k, double n, double marked, double all) => k < 0 || k > n || k > marked || n - k > all - marked ? 0 : Math.Exp(LogChoose(marked, k) + LogChoose(all - marked, n - k) - LogChoose(all, n));

        private static double LogChoose(double n, double k) => Math.Log(Choose(n, k));

        private static bool Cumulative(object? value) => (bool)Check(Values.Condition(value))!;

        private static void RegisterDistributions()
        {
            Scalar("ERF", 1, 2, (v, _) => v.Length > 1 ? Erf(Num(v[1])) - Erf(Num(v[0])) : Erf(Num(v[0])));
            OfNumber("ERF.PRECISE", Erf);
            foreach (var name in new[] { "ERFC", "ERFC.PRECISE" }) OfNumber(name, Erfc);
            OfNumber("PHI", NormalDensity);
            OfNumber("GAUSS", z => Erf(z / Math.Sqrt(2)) / 2);
            OfNumber("NORMSDIST", Normal);
            Scalar("NORM.S.DIST", 2, 2, (v, _) => Cumulative(v[1]) ? Normal(Num(v[0])) : NormalDensity(Num(v[0])));
            foreach (var name in new[] { "NORMSINV", "NORM.S.INV" }) OfNumber(name, NormalInverse);
            foreach (var name in new[] { "NORMDIST", "NORM.DIST" }) Scalar(name, 4, 4, (v, _) => Num(v[2]) is > 0 and var s && (Num(v[0]) - Num(v[1])) / s is var z ? Cumulative(v[3]) ? Normal(z) : NormalDensity(z) / s : ExcelError.Num);
            foreach (var name in new[] { "NORMINV", "NORM.INV" }) Scalar(name, 3, 3, (v, _) => Num(v[2]) is > 0 and var s ? Num(v[1]) + s * NormalInverse(Num(v[0])) : ExcelError.Num);
            Scalar("LOGNORMDIST", 3, 3, (v, _) => Num(v[0]) is > 0 and var x && Num(v[2]) is > 0 and var s ? Normal((Math.Log(x) - Num(v[1])) / s) : ExcelError.Num);
            Scalar("LOGNORM.DIST", 4, 4, (v, _) => Num(v[0]) is > 0 and var x && Num(v[2]) is > 0 and var s && (Math.Log(x) - Num(v[1])) / s is var z ? Cumulative(v[3]) ? Normal(z) : NormalDensity(z) / (s * x) : ExcelError.Num);
            foreach (var name in new[] { "LOGINV", "LOGNORM.INV" }) Scalar(name, 3, 3, (v, _) => Num(v[2]) is > 0 and var s ? Math.Exp(Num(v[1]) + s * NormalInverse(Num(v[0]))) : ExcelError.Num);
            foreach (var name in new[] { "CONFIDENCE", "CONFIDENCE.NORM" }) Scalar(name, 3, 3, (v, _) => Num(v[0]) is > 0 and < 1 and var a && Num(v[1]) is > 0 and var s && Math.Truncate(Num(v[2])) is >= 1 and var n ? -NormalInverse(a / 2) * s / Math.Sqrt(n) : ExcelError.Num);
            foreach (var name in new[] { "EXPONDIST", "EXPON.DIST" }) Scalar(name, 3, 3, (v, _) => Num(v[0]) is >= 0 and var x && Num(v[1]) is > 0 and var l ? Cumulative(v[2]) ? 1 - Math.Exp(-l * x) : l * Math.Exp(-l * x) : ExcelError.Num);
            foreach (var name in new[] { "WEIBULL", "WEIBULL.DIST" }) Scalar(name, 4, 4, (v, _) => Num(v[0]) is >= 0 and var x && Num(v[1]) is > 0 and var a && Num(v[2]) is > 0 and var b
                ? Cumulative(v[3]) ? 1 - Math.Exp(-Math.Pow(x / b, a)) : x == 0 ? 0 : a / Math.Pow(b, a) * Math.Pow(x, a - 1) * Math.Exp(-Math.Pow(x / b, a)) : ExcelError.Num);
            foreach (var name in new[] { "POISSON", "POISSON.DIST" }) Scalar(name, 3, 3, (v, _) =>
            {
                double k = Math.Truncate(Num(v[0])), mean = Num(v[1]);
                if (k < 0 || mean < 0) return ExcelError.Num;
                if (Cumulative(v[2])) return mean == 0 ? 1d : IncompleteGamma(k + 1, mean, upper: true);
                return mean == 0 ? k == 0 ? 1d : 0d : Math.Exp(k * Math.Log(mean) - mean - LogGamma(k + 1));
            });
            foreach (var name in new[] { "BINOMDIST", "BINOM.DIST" }) Scalar(name, 4, 4, (v, _) =>
            {
                double k = Math.Truncate(Num(v[0])), n = Math.Truncate(Num(v[1])), p = Num(v[2]);
                if (k < 0 || k > n || p is < 0 or > 1) return ExcelError.Num;
                if (p == 1 && k == 0 && n > 0 && !Cumulative(v[3])) return ExcelError.Num; // so in Excel
                return Cumulative(v[3]) ? BinomialSum(0, k, n, p) : Binomial(k, n, p);
            });
            Scalar("BINOM.DIST.RANGE", 3, 4, (v, _) =>
            {
                double n = Math.Truncate(Num(v[0])), p = Num(v[1]), from = Math.Truncate(Num(v[2])), to = v.Length > 3 ? Math.Truncate(Num(v[3])) : from;
                return n < 0 || p is < 0 or > 1 || from < 0 || from > n || to < from || to > n ? ExcelError.Num : BinomialSum(from, to, n, p);
            });
            foreach (var name in new[] { "CRITBINOM", "BINOM.INV" }) Scalar(name, 3, 3, (v, _) =>
            {
                double n = Math.Truncate(Num(v[0])), p = Num(v[1]), alpha = Num(v[2]), sum = 0;
                if (n is < 0 or > 5000 || p is <= 0 or >= 1 || alpha is <= 0 or >= 1) return n > 5000 ? throw new UnsupportedFormulaException("The number of trials is too large.") : ExcelError.Num;
                for (double k = 0; k <= n; k++) if ((sum += Binomial(k, n, p)) >= alpha) return k;
                return n;
            });
            static double BinomialSum(double from, double to, double n, double p)
            {
                if (to - from > 5000) throw new UnsupportedFormulaException("The number of trials is too large.");
                double sum = 0;
                for (double k = from; k <= to; k++) sum += Binomial(k, n, p);
                return Math.Min(sum, 1);
            }
            Scalar("NEGBINOMDIST", 3, 3, (v, _) => Failures(Math.Truncate(Num(v[0])), Math.Truncate(Num(v[1])), Num(v[2]), false));
            Scalar("NEGBINOM.DIST", 4, 4, (v, _) => Failures(Math.Truncate(Num(v[0])), Math.Truncate(Num(v[1])), Num(v[2]), Cumulative(v[3])));
            static object Failures(double f, double s, double p, bool sum)
            {
                if (f < 0 || s < 1 || p is <= 0 or >= 1) return ExcelError.Num;
                return sum ? IncompleteBeta(s, f + 1, p) : Choose(f + s - 1, s - 1) * Math.Pow(p, s) * Math.Pow(1 - p, f);
            }
            Scalar("HYPGEOMDIST", 4, 4, (v, _) => Drawn(v, false));
            Scalar("HYPGEOM.DIST", 5, 5, (v, _) => Drawn(v, Cumulative(v[4])));
            static object Drawn(object?[] v, bool sum)
            {
                double k = Math.Truncate(Num(v[0])), n = Math.Truncate(Num(v[1])), marked = Math.Truncate(Num(v[2])), all = Math.Truncate(Num(v[3]));
                if (k < 0 || n < 0 || n > all || marked < 0 || marked > all || all <= 0) return ExcelError.Num;
                if (!sum) return Hypergeometric(k, n, marked, all);
                double result = 0;
                for (double i = 0; i <= k; i++) result += Hypergeometric(i, n, marked, all);
                return Math.Min(result, 1);
            }
            Scalar("FISHER", 1, 1, (v, _) => Num(v[0]) is > -1 and < 1 and var x ? Math.Log((1 + x) / (1 - x)) / 2 : ExcelError.Num);
            OfNumber("FISHERINV", y => Math.Tanh(y));
            foreach (var name in new[] { "GAMMALN", "GAMMALN.PRECISE" }) Scalar(name, 1, 1, (v, _) => Num(v[0]) is > 0 and var x ? LogGamma(x) : ExcelError.Num);
            OfNumber("GAMMA", Gamma);

            // Chi-square, t, F, gamma and beta
            Scalar("CHISQ.DIST", 3, 3, (v, _) => Num(v[0]) is >= 0 and var x && Degrees(v[1]) is var k ? Cumulative(v[2]) ? IncompleteGamma(k / 2, x / 2, false) : Density(k / 2, 2, x) : ExcelError.Num);
            foreach (var name in new[] { "CHIDIST", "CHISQ.DIST.RT" }) Scalar(name, 2, 2, (v, _) => Num(v[0]) is >= 0 and var x ? IncompleteGamma(Degrees(v[1]) / 2, x / 2, true) : ExcelError.Num);
            foreach (var name in new[] { "GAMMADIST", "GAMMA.DIST" }) Scalar(name, 4, 4, (v, _) => Num(v[0]) is >= 0 and var x && Num(v[1]) is > 0 and var a && Num(v[2]) is > 0 and var b ? Cumulative(v[3]) ? IncompleteGamma(a, x / b, false) : x == 0 && a <= 1 ? ExcelError.Num : Density(a, b, x) : ExcelError.Num);
            static double Density(double a, double b, double x) => x == 0 ? a < 1 ? throw Bad() : a == 1 ? 1 / b : 0 : Math.Exp((a - 1) * Math.Log(x / b) - x / b - LogGamma(a)) / b;
            static double Degrees(object? value) => Math.Truncate(Num(value)) is >= 1 and <= 1e10 and var d ? d : throw Bad();
            Scalar("T.DIST", 3, 3, (v, _) => !Cumulative(v[2]) && Math.Truncate(Num(v[1])) == 0 ? ExcelError.Div0 : Num(v[0]) is var t && Degrees(v[1]) is var k && !Cumulative(v[2]) ? StudentDensity(t, k) : t < 0 ? StudentTail(-t, k) : 1 - StudentTail(t, k));
            Scalar("T.DIST.RT", 2, 2, (v, _) => Num(v[0]) is var t && Degrees(v[1]) is var k && t < 0 ? 1 - StudentTail(-t, k) : StudentTail(t, k));
            Scalar("T.DIST.2T", 2, 2, (v, _) => Num(v[0]) is >= 0 and var t ? 2 * StudentTail(t, Degrees(v[1])) : ExcelError.Num);
            Scalar("TDIST", 3, 3, (v, _) => Num(v[0]) is >= 0 and var t && Math.Truncate(Num(v[2])) is 1 or 2 ? Math.Truncate(Num(v[2])) * StudentTail(t, Degrees(v[1])) : ExcelError.Num);
            foreach (var name in new[] { "TINV", "T.INV.2T" }) Scalar(name, 2, 2, (v, _) => Num(v[0]) == 0 && Degrees(v[1]) == 1 ? ExcelError.Div0 : Num(v[0]) is > 0 and <= 1 and var p ? StudentInverse(p / 2, Degrees(v[1])) : ExcelError.Num);
            Scalar("T.INV", 2, 2, (v, _) => Num(v[0]) == 0 && Degrees(v[1]) == 1 ? ExcelError.Div0 : Num(v[0]) is > 0 and < 1 and var p ? p < 0.5 ? -StudentInverse(p, Degrees(v[1])) : StudentInverse(1 - p, Degrees(v[1])) : ExcelError.Num);
            static double StudentInverse(double tail, double df)
            {
                if (tail == 0.5) return 0;
                double high = 1;
                while (StudentTail(high, df) > tail && high < 1e150) high *= 2;
                return Bisect(t => -StudentTail(t, df), -tail, 0, high, t => StudentDensity(t, df));
            }
            foreach (var name in new[] { "CHIINV", "CHISQ.INV.RT" }) Scalar(name, 2, 2, (v, _) => Num(v[0]) is > 0 and <= 1 and var p ? GammaInverse(p, Degrees(v[1]) / 2, 2, true) : ExcelError.Num);
            Scalar("CHISQ.INV", 2, 2, (v, _) => Num(v[0]) is >= 0 and < 1 and var p ? GammaInverse(p, Degrees(v[1]) / 2, 2, false) : ExcelError.Num);
            foreach (var name in new[] { "GAMMAINV", "GAMMA.INV" }) Scalar(name, 3, 3, (v, _) => Num(v[0]) is >= 0 and < 1 and var p && Num(v[1]) is > 0 and var a && Num(v[2]) is > 0 and var b ? GammaInverse(p, a, b, false) : ExcelError.Num);
            static double GammaInverse(double p, double a, double b, bool upper)
            {
                if (p == (upper ? 1 : 0)) return 0;
                double high = a + 1;
                while (upper ? IncompleteGamma(a, high, true) > p : IncompleteGamma(a, high, false) < p) high *= 2;
                return b * Bisect(x => upper ? -IncompleteGamma(a, x, true) : IncompleteGamma(a, x, false), upper ? -p : p, 0, high, x => Density(a, 1, x));
            }
            Scalar("F.DIST", 4, 4, (v, _) =>
            {
                double x = Num(v[0]), a = Degrees(v[1]), b = Degrees(v[2]);
                if (x < 0) return ExcelError.Num;
                if (Cumulative(v[3])) return IncompleteBeta(a / 2, b / 2, a * x / (a * x + b));
                if (x == 0) return a < 2 ? ExcelError.Num : a == 2 ? 1d : 0d;
                return Math.Exp(LogGamma((a + b) / 2) - LogGamma(a / 2) - LogGamma(b / 2) + a / 2 * Math.Log(a / b) + (a / 2 - 1) * Math.Log(x) - (a + b) / 2 * Math.Log(1 + a * x / b));
            });
            foreach (var name in new[] { "FDIST", "F.DIST.RT" }) Scalar(name, 3, 3, (v, _) => Num(v[0]) is >= 0 and var x && Degrees(v[1]) is var a && Degrees(v[2]) is var b ? IncompleteBeta(b / 2, a / 2, b / (a * x + b)) : ExcelError.Num);

            // Tests
            foreach (var name in new[] { "ZTEST", "Z.TEST" }) General(name, 2, 3, c =>
            {
                var n = NumbersIn(c, 0, 1);
                if (n.Count == 0) return ExcelError.NA;
                double s = c.Has(2) && !c.IsOmitted(2) ? c.Number(2) : (double)Check(Deviation(n, sample: true, root: true))!;
                return s <= 0 ? ExcelError.Num : 1 - Normal((Sum(n) / n.Count - c.Number(1)) / (s / Math.Sqrt(n.Count)));
            });
            General("PROB", 3, 4, c =>
            {
                var pairs = Pairs(c, 0, 1);
                double low = c.Number(2), high = c.Number(3, low);
                if (pairs.Any(p => p.y is <= 0 or > 1) || Math.Abs(pairs.Sum(p => p.y) - 1) > 1e-9) return ExcelError.Num;
                return pairs.Where(p => p.x >= low && p.x <= high).Sum(p => p.y);
            });
        }

        #endregion

        #region regression and matrices

        /// <summary>A straight fit through several variables: the coefficients, the constant, and what LINEST tells about them.</summary>
        private sealed record LinearFit(double[] Slopes, double Constant, double[] SlopeErrors, double ConstantError, double RegressionSum, double ResidualSum, double Freedom);

        /// <summary>Solve a system of equations, returning also the inverse and the determinant; null when it cannot be solved.</summary>
        private static double[,]? Invert(double[,] source, out double determinant)
        {
            int n = source.GetLength(0);
            var a = (double[,])source.Clone();
            var inverse = new double[n, n];
            for (int i = 0; i < n; i++) inverse[i, i] = 1;
            determinant = 1;
            for (int k = 0; k < n; k++)
            {
                int pivot = k;
                for (int r = k + 1; r < n; r++) if (Math.Abs(a[r, k]) > Math.Abs(a[pivot, k])) pivot = r;
                if (a[pivot, k] == 0) { determinant = 0; return null; }
                if (pivot != k)
                {
                    determinant = -determinant;
                    for (int j = 0; j < n; j++)
                    {
                        (a[k, j], a[pivot, j]) = (a[pivot, j], a[k, j]);
                        (inverse[k, j], inverse[pivot, j]) = (inverse[pivot, j], inverse[k, j]);
                    }
                }
                determinant *= a[k, k];
                for (int r = k + 1; r < n; r++)
                {
                    double factor = a[r, k] / a[k, k];
                    if (factor == 0) continue;
                    for (int j = k; j < n; j++) a[r, j] -= factor * a[k, j];
                    for (int j = 0; j < n; j++) inverse[r, j] -= factor * inverse[k, j];
                }
            }
            for (int k = n - 1; k >= 0; k--)
            {
                for (int j = 0; j < n; j++)
                {
                    for (int i = k + 1; i < n; i++) inverse[k, j] -= a[k, i] * inverse[i, j];
                    inverse[k, j] /= a[k, k];
                }
            }
            return inverse;
        }

        /// <summary>The known values of y and x: one row per observation. A missing x counts 1, 2, 3, ...</summary>
        private static (double[] y, double[,] x, bool vertical, (int, int) shape) Observations(Invocation c, bool logarithm)
        {
            var known = Matrix(c, 0);
            int rows = known.GetLength(0), columns = known.GetLength(1), count = rows * columns;
            var y = known.Cast<double>().ToArray();
            if (logarithm) y = y.Any(d => d <= 0) ? throw Bad() : y.Select(d => Math.Log(d)).ToArray();
            double[,] x;
            bool vertical = columns == 1;
            if (c.IsOmitted(1))
            {
                x = new double[count, 1];
                for (int i = 0; i < count; i++) x[i, 0] = i + 1;
                return (y, x, vertical, (rows, columns));
            }
            var given = Matrix(c, 1);
            if (given.GetLength(0) == rows && given.GetLength(1) == columns)
            {
                x = new double[count, 1];
                for (int i = 0; i < count; i++) x[i, 0] = given[i / columns, i % columns];
                return (y, x, vertical, (rows, columns));
            }
            if (vertical && given.GetLength(0) == rows) return (y, given, true, (rows, columns));
            if (rows != 1 || given.GetLength(1) != columns) throw Bad(ExcelError.Ref);
            return (y, Turned(given), false, (rows, columns));
        }

        private static double[,] Turned(double[,] m)
        {
            var result = new double[m.GetLength(1), m.GetLength(0)];
            for (int r = 0; r < m.GetLength(0); r++) for (int k = 0; k < m.GetLength(1); k++) result[k, r] = m[r, k];
            return result;
        }

        private static LinearFit FitLine(double[] y, double[,] x, bool withConstant)
        {
            int n = y.Length, m = x.GetLength(1);
            double freedom = n - m - (withConstant ? 1 : 0);
            if (freedom < 0) throw new UnsupportedFormulaException("There are fewer observations than unknowns.");
            var means = Enumerable.Range(0, m).Select(k => withConstant ? Enumerable.Range(0, n).Average(i => x[i, k]) : 0).ToArray();
            double meanY = withConstant ? y.Average() : 0;
            var normal = new double[m, m];
            var right = new double[m];
            for (int a = 0; a < m; a++)
            {
                for (int b = 0; b < m; b++) for (int i = 0; i < n; i++) normal[a, b] += (x[i, a] - means[a]) * (x[i, b] - means[b]);
                for (int i = 0; i < n; i++) right[a] += (x[i, a] - means[a]) * (y[i] - meanY);
            }
            var inverse = Invert(normal, out _);
            // Excel drops variables that depend on others; that is not done here.
            if (inverse == null || Enumerable.Range(0, m).Any(k => normal[k, k] * inverse[k, k] > 1e8)) throw new UnsupportedFormulaException("The variables depend on each other.");
            var slopes = new double[m];
            for (int a = 0; a < m; a++) for (int b = 0; b < m; b++) slopes[a] += inverse[a, b] * right[b];
            double constant = meanY - slopes.Select((s, k) => s * means[k]).Sum(), residual = 0, total = 0;
            for (int i = 0; i < n; i++)
            {
                double fitted = constant + slopes.Select((s, k) => s * x[i, k]).Sum();
                residual += (y[i] - fitted) * (y[i] - fitted);
                total += (y[i] - meanY) * (y[i] - meanY);
            }
            double variance = freedom > 0 ? residual / freedom : 0, spread = withConstant ? 1d / n : 0;
            for (int a = 0; a < m && withConstant; a++) for (int b = 0; b < m; b++) spread += means[a] * inverse[a, b] * means[b];
            return new LinearFit(slopes, constant, Enumerable.Range(0, m).Select(k => Math.Sqrt(variance * inverse[k, k])).ToArray(), Math.Sqrt(variance * spread), total - residual, residual, freedom);
        }

        /// <summary>LINEST and LOGEST.</summary>
        private static object Coefficients(Invocation c, bool logarithm)
        {
            var (y, x, _, _) = Observations(c, logarithm);
            bool withConstant = c.IsOmitted(2) || c.Condition(2), details = !c.IsOmitted(3) && c.Condition(3);
            var fit = FitLine(y, x, withConstant);
            int m = fit.Slopes.Length;
            var result = new object?[details ? 5 : 1, m + 1];
            double Shown(double d) => logarithm ? Math.Exp(d) : d;
            for (int k = 0; k < m; k++) result[0, k] = Shown(fit.Slopes[m - 1 - k]);
            result[0, m] = Shown(fit.Constant);
            if (!details) return result;
            if (fit.ResidualSum < 1e-22 * fit.RegressionSum) throw new UnsupportedFormulaException("The details of a perfect fit are mere rounding errors.");
            for (int r = 1; r < 5; r++) for (int k = 0; k <= m; k++) result[r, k] = ExcelError.NA;
            for (int k = 0; k < m; k++) result[1, k] = fit.SlopeErrors[m - 1 - k];
            if (withConstant) result[1, m] = fit.ConstantError;
            result[2, 0] = Quotient(fit.RegressionSum, fit.RegressionSum + fit.ResidualSum);
            result[2, 1] = fit.Freedom > 0 ? Math.Sqrt(fit.ResidualSum / fit.Freedom) : 0d;
            result[3, 0] = fit.Freedom > 0 ? Quotient(fit.RegressionSum / m, fit.ResidualSum / fit.Freedom) : ExcelError.Num;
            result[3, 1] = fit.Freedom;
            result[4, 0] = fit.RegressionSum;
            result[4, 1] = fit.ResidualSum;
            return result;

            static object Quotient(double a, double b) => b == 0 ? ExcelError.Num : a / b;
        }

        /// <summary>TREND and GROWTH.</summary>
        private static object Fitted(Invocation c, bool logarithm)
        {
            var (y, x, vertical, shape) = Observations(c, logarithm);
            var fit = FitLine(y, x, c.IsOmitted(3) || c.Condition(3));
            int m = fit.Slopes.Length;
            double Value(Func<int, double> variable)
            {
                double value = fit.Constant + fit.Slopes.Select((double s, int k) => s * variable(k)).Sum();
                return logarithm ? Math.Exp(value) : value;
            }
            if (c.IsOmitted(2))
            {
                var same = new object?[shape.Item1, shape.Item2];
                for (int i = 0; i < y.Length; i++) same[i / shape.Item2, i % shape.Item2] = Value(k => x[i, k]);
                return same;
            }
            var wanted = Matrix(c, 2);
            if (m == 1)
            {
                var each = new object?[wanted.GetLength(0), wanted.GetLength(1)];
                for (int r = 0; r < each.GetLength(0); r++) for (int k = 0; k < each.GetLength(1); k++) each[r, k] = Value(_ => wanted[r, k]);
                return each;
            }
            if (!vertical) wanted = Turned(wanted);
            if (wanted.GetLength(1) != m) return ExcelError.Ref;
            int count = wanted.GetLength(0);
            var result = vertical ? new object?[count, 1] : new object?[1, count];
            for (int i = 0; i < count; i++) result[vertical ? i : 0, vertical ? 0 : i] = Value(k => wanted[i, k]);
            return result;
        }

        private static void RegisterMatrices()
        {
            General("LINEST", 1, 4, c => Coefficients(c, false));
            General("LOGEST", 1, 4, c => Coefficients(c, true));
            General("TREND", 1, 4, c => Fitted(c, false));
            General("GROWTH", 1, 4, c => Fitted(c, true));
            General("MDETERM", 1, 1, c =>
            {
                var m = Matrix(c, 0);
                if (m.GetLength(0) != m.GetLength(1)) return ExcelError.Value;
                Invert(m, out double determinant);
                return determinant;
            });
            General("MINVERSE", 1, 1, c =>
            {
                var m = Matrix(c, 0);
                if (m.GetLength(0) != m.GetLength(1)) return ExcelError.Value;
                return Invert(m, out _) is { } inverse ? ToArray(inverse) : ExcelError.Num;
            });
            General("MODE.MULT", 1, 255, c =>
            {
                var groups = NumbersIn(c, 0, c.Count, asArray: true).GroupBy(x => x).Select(g => (g.Key, Count: g.Count())).ToList();
                int most = groups.Count == 0 ? 0 : groups.Max(g => g.Count);
                if (most < 2) return ExcelError.NA;
                var modes = groups.Where(g => g.Count == most).ToList();
                var result = new object?[modes.Count, 1];
                for (int i = 0; i < modes.Count; i++) result[i, 0] = modes[i].Key;
                return result;
            });
            General("RANDARRAY", 0, 5, c =>
            {
                double rows = Math.Truncate(c.Number(0, 1)), columns = Math.Truncate(c.Number(1, 1)), low = c.Number(2, 0), high = c.Number(3, 1);
                bool whole = !c.IsOmitted(4) && c.Condition(4);
                if (rows == 0 || columns == 0) throw NoItems;
                if (rows < 1 || columns < 1 || low > high || whole && (low != Math.Floor(low) || high != Math.Floor(high))) return ExcelError.Value;
                if (rows * columns > 1_000_000) throw new UnsupportedFormulaException("The array is too large.");
                var result = new object?[(int)rows, (int)columns];
                for (int r = 0; r < rows; r++) for (int k = 0; k < columns; k++) result[r, k] = whole ? low + Math.Floor(Random.Shared.NextDouble() * (high - low + 1)) : low + Random.Shared.NextDouble() * (high - low);
                return result;
            });
        }

        #endregion

        #region units

        // Kind and size of the units CONVERT knows. Those in the second list also take prefixes such as "k".
        private static readonly Dictionary<string, (string kind, double size)> Units = new(StringComparer.Ordinal);
        private static readonly HashSet<string> Prefixable = new(StringComparer.Ordinal);

        private static readonly Dictionary<string, double> UnitPrefixes = new(StringComparer.Ordinal)
        {
            ["Y"] = 1e24, ["Z"] = 1e21, ["E"] = 1e18, ["P"] = 1e15, ["T"] = 1e12, ["G"] = 1e9, ["M"] = 1e6, ["k"] = 1e3, ["h"] = 1e2, ["da"] = 1e1, ["e"] = 1e1,
            ["d"] = 1e-1, ["c"] = 1e-2, ["m"] = 1e-3, ["u"] = 1e-6, ["n"] = 1e-9, ["p"] = 1e-12, ["f"] = 1e-15, ["a"] = 1e-18, ["z"] = 1e-21, ["y"] = 1e-24,
        };

        private static void AddUnits(string kind, bool prefixes, params (string names, double size)[] units)
        {
            foreach (var (names, size) in units)
            {
                foreach (var name in names.Split(' '))
                {
                    Units[name] = (kind, size);
                    if (prefixes) Prefixable.Add(name);
                }
            }
        }

        private static (string kind, double size, string name)? UnitOf(string text)
        {
            if (Units.TryGetValue(text, out var unit)) return (unit.kind, unit.size, text);
            if (text.Length > 3 && text[1] == 'i' && text[2..] is "bit" or "byte" && "kMGTPEZY".IndexOf(text[0]) is >= 0 and var step)
            {
                return ("information", Units[text[2..]].size * Math.Pow(1024, step + 1), text[2..]);
            }
            foreach (var (prefix, factor) in UnitPrefixes)
            {
                if (!text.StartsWith(prefix, StringComparison.Ordinal) || !Prefixable.Contains(text[prefix.Length..])) continue;
                var (kind, size) = Units[text[prefix.Length..]];
                // A square kilometre is a thousand times a thousand square metres.
                if (kind == "temperature") throw new UnsupportedFormulaException("Prefixed temperatures are not supported.");
                int power = text.EndsWith("m2") || text.EndsWith("m^2") ? 2 : text.EndsWith("m3") || text.EndsWith("m^3") ? 3 : 1;
                return (kind, size * Math.Pow(factor, power), text[prefix.Length..]);
            }
            return null;
        }

        private static void RegisterUnits()
        {
            const double inch = 0.0254, point = inch / 72, light = 9460730472580800, foot = 12 * inch, yard = 3 * foot, mile = 5280 * foot, sea = 1852, pound = 453.59237, gravity = 9.80665, gallon = 231 * inch * inch * inch, imperial = 0.00454609;
            AddUnits("mass", true, ("g", 1), ("u", 1.660538782E-24));
            AddUnits("mass", false, ("sg", pound * gravity / foot), ("lbm", pound), ("ozm", pound / 16), ("grain", pound / 7000), ("cwt shweight", pound * 100), ("uk_cwt lcwt hweight", pound * 112), ("stone", pound * 14), ("ton", pound * 2000), ("uk_ton LTON brton", pound * 2240));
            AddUnits("length", true, ("m", 1), ("ang", 1e-10), ("ly", light), ("parsec pc", 3.08567758128155E+16));
            AddUnits("length", false, ("mi", mile), ("Nmi", sea), ("in", inch), ("ft", foot), ("yd", yard), ("ell", 45 * inch), ("Picapt Pica", point), ("pica", inch / 6), ("survey_mi", 5280 * 1200 / 3937d));
            AddUnits("time", true, ("sec s", 1));
            AddUnits("time", false, ("yr", 365.25 * 86400), ("day d", 86400), ("hr", 3600), ("mn min", 60));
            AddUnits("pressure", true, ("Pa p", 1), ("atm at", 101325), ("mmHg", 133.322));
            AddUnits("pressure", false, ("psi", pound / 1000 * gravity / (inch * inch)), ("Torr", 101325 / 760d));
            AddUnits("force", true, ("N", 1), ("dyn dy", 1e-5), ("pond", gravity / 1000));
            AddUnits("force", false, ("lbf", pound / 1000 * gravity));
            AddUnits("energy", true, ("J", 1), ("e", 1e-7), ("c", 4.184), ("cal", 4.1868), ("eV ev", 1.602176487E-19), ("Wh wh", 3600));
            AddUnits("energy", false, ("HPh hh", 550 * foot * pound / 1000 * gravity * 3600), ("flb", foot * pound / 1000 * gravity), ("BTU btu", 1055.05585262));
            AddUnits("power", true, ("W w", 1));
            AddUnits("power", false, ("HP h", 550 * foot * pound / 1000 * gravity), ("PS", 75 * gravity));
            AddUnits("magnetism", true, ("T", 1), ("ga", 1e-4));
            AddUnits("temperature", true, ("K kel", 1));
            AddUnits("temperature", false, ("C cel", 1), ("F fah", 1), ("Rank", 1), ("Reau", 1));
            AddUnits("volume", true, ("l L lt", 0.001), ("m3 m^3", 1), ("ang3 ang^3", 1e-30));
            AddUnits("volume", false, ("tsp", gallon / 768), ("tspm", 5e-6), ("tbs", gallon / 256), ("oz", gallon / 128), ("cup", gallon / 16), ("pt us_pt", gallon / 8), ("uk_pt", imperial / 8), ("qt", gallon / 4), ("uk_qt", imperial / 4), ("gal", gallon), ("uk_gal", imperial),
                ("barrel", 42 * gallon), ("bushel", 2150.42 * inch * inch * inch), ("ft3 ft^3", foot * foot * foot), ("in3 in^3", inch * inch * inch), ("mi3 mi^3", mile * mile * mile), ("yd3 yd^3", yard * yard * yard), ("Nmi3 Nmi^3", sea * sea * sea), ("ly3 ly^3", light * light * light), ("Picapt3 Pica3 Picapt^3 Pica^3", point * point * point), ("GRT regton", 100 * foot * foot * foot), ("MTON", 40 * foot * foot * foot));
            AddUnits("area", true, ("m2 m^2", 1), ("ar", 100), ("ang2 ang^2", 1e-20));
            AddUnits("area", false, ("ha", 10000), ("uk_acre", 4840 * yard * yard), ("us_acre", 43560 * (1200 / 3937d) * (1200 / 3937d)), ("ft2 ft^2", foot * foot), ("in2 in^2", inch * inch), ("mi2 mi^2", mile * mile), ("Nmi2 Nmi^2", sea * sea), ("yd2 yd^2", yard * yard), ("Morgen", 2500), ("ly2 ly^2", light * light), ("Picapt2 Pica2 Picapt^2 Pica^2", point * point));
            AddUnits("information", true, ("bit", 1), ("byte", 8));
            AddUnits("speed", true, ("m/s m/sec", 1), ("m/h m/hr", 1 / 3600d));
            AddUnits("speed", false, ("kn", sea / 3600), ("admkn", 6080 * foot / 3600), ("mph", mile / 3600));
            Scalar("CONVERT", 3, 3, (v, _) =>
            {
                double x = Num(v[0]);
                if (UnitOf(Str(v[1])) is not { } from || UnitOf(Str(v[2])) is not { } to || from.kind != to.kind) return ExcelError.NA;
                if (from.kind != "temperature") return from.name == to.name && from.size == to.size ? x : x * from.size / to.size;
                double kelvin = from.name switch { "C" or "cel" => x + 273.15, "F" or "fah" => (x + 459.67) / 1.8, "Rank" => x / 1.8, "Reau" => x * 1.25 + 273.15, _ => x * from.size };
                if (from.name[0] == to.name[0] && from.size == to.size && from.name != "Rank" && from.name != "Reau") return x;
                return to.name switch { "C" or "cel" => kelvin - 273.15, "F" or "fah" => kelvin * 1.8 - 459.67, "Rank" => kelvin * 1.8, "Reau" => (kelvin - 273.15) * 0.8, _ => kelvin / to.size };
            });
        }

        #endregion

        #region more finance and text

        private static void RegisterRest()
        {
            General("XIRR", 2, 3, c =>
            {
                var amounts = c.ArrayExpression(0).Cast<object?>().Select(Num).ToList();
                var days = c.ArrayExpression(1).Cast<object?>().Select(d => Math.Truncate(Num(d))).ToList();
                if (amounts.Count != days.Count || !amounts.Any(a => a > 0) || !amounts.Any(a => a < 0) || days.Any(d => d < days[0])) return ExcelError.Num;
                double Value(double rate) => amounts.Select((a, i) => a / Math.Pow(1 + rate, (days[i] - days[0]) / 365)).Sum();
                // One change of sign means one solution; with several, Excel's choice depends on its steps.
                var signs = amounts.Zip(days).OrderBy(p => p.Second).Select(p => Math.Sign(p.First)).Where(s => s != 0).ToList();
                if (signs.Zip(signs.Skip(1)).Count(p => p.First != p.Second) != 1) throw new UnsupportedFormulaException("XIRR may have several solutions here.");
                double low = -0.9999, high = 1;
                while (Value(high) * signs[0] < 0 && high < 1e6) high *= 2;
                if (Value(low) * Value(high) > 0) throw new UnsupportedFormulaException("XIRR found no solution.");
                for (int i = 0; i < 200; i++)
                {
                    double middle = (low + high) / 2;
                    if (Math.Sign(Value(middle)) == Math.Sign(Value(low))) low = middle; else high = middle;
                }
                return (low + high) / 2;
            });
            Scalar("ISPMT", 4, 4, (v, _) => Num(v[2]) is var n && n == 0 ? ExcelError.Div0 : Num(v[3]) * Num(v[0]) * (Num(v[1]) / n - 1));
            General("FVSCHEDULE", 2, 2, c => c.ArrayExpression(1).Cast<object?>().Aggregate(c.Number(0), (sum, r) => r is null or double ? sum * (1 + (r as double? ?? 0)) : throw Bad((r as ExcelError) ?? ExcelError.Value)));
            Scalar("DOLLARDE", 2, 2, (v, _) => InFractions(v, (x, f, size) => Math.Truncate(x) + (x - Math.Truncate(x)) * size / f));
            Scalar("DOLLARFR", 2, 2, (v, _) => InFractions(v, (x, f, size) => Math.Truncate(x) + (x - Math.Truncate(x)) * f / size));
            static object InFractions(object?[] v, Func<double, double, double, double> convert)
            {
                double x = Num(v[0]), f = Math.Truncate(Num(v[1]));
                return f < 0 ? ExcelError.Num : f < 1 ? ExcelError.Div0 : convert(x, f, Math.Pow(10, Math.Ceiling(Math.Log10(f))));
            }
            // Bills and discounted securities
            Scalar("DISC", 4, 5, (v, book) => Discounted(v, book, (price, redemption, share) => (redemption - price) / redemption / share));
            Scalar("INTRATE", 4, 5, (v, book) => Discounted(v, book, (invested, redemption, share) => (redemption - invested) / invested / share));
            Scalar("YIELDDISC", 4, 5, (v, book) => Discounted(v, book, (price, redemption, share) => (redemption - price) / price / share));
            Scalar("RECEIVED", 4, 5, (v, book) => Discounted(v, book, (invested, discount, share) => 1 - discount * share is > 0 and var rest ? invested / rest : throw Bad()));
            Scalar("PRICEDISC", 4, 5, (v, book) => Discounted(v, book, (discount, redemption, share) => redemption * (1 - discount * share)));
            static object Discounted(object?[] v, WorkbookContext book, Func<double, double, double, double> calculate)
            {
                double from = WholeDay(v[0]), to = WholeDay(v[1]), a = Num(v[2]), b = Num(v[3]);
                double basis = Math.Truncate(Num(v, 4, 0));
                if (from >= to || a <= 0 || b <= 0 || basis is < 0 or > 4) return ExcelError.Num;
                if (basis == 1) throw new UnsupportedFormulaException("The basis 1 is not supported here.");
                return Check(YearShare(from, to, (int)basis, book)) is double share ? calculate(a, b, share) : ExcelError.Num;
            }
            Scalar("TBILLPRICE", 3, 3, (v, book) => Bill(v, book, (rate, days) => 100 * (1 - rate * days / 360) is > 0 and var p ? p : throw Bad()));
            Scalar("TBILLYIELD", 3, 3, (v, book) => Bill(v, book, (price, days) => (100 - price) / price * 360 / days));
            static object Bill(object?[] v, WorkbookContext book, Func<double, double, double> calculate)
            {
                double from = WholeDay(v[0]), to = WholeDay(v[1]), x = Num(v[2]);
                var (a, b) = (YearMonthDay(from, book), YearMonthDay(to, book));
                bool withinYear = (b.Year, b.Month, b.Day).CompareTo((a.Year + 1, a.Month, a.Day)) <= 0;
                return from >= to || !withinYear || x <= 0 ? ExcelError.Num : calculate(x, to - from);
            }
            Scalar("VDB", 5, 7, (v, _) =>
            {
                double cost = Num(v[0]), salvage = Num(v[1]), life = Num(v[2]), start = Num(v[3]), end = Num(v[4]), factor = Num(v, 5, 2);
                bool noSwitch = v.Length > 6 && Cumulative(v[6]);
                if (cost < 0 || salvage < 0 || life <= 0 || start < 0 || end < start || end > life || factor < 0) return ExcelError.Num;
                if (start != Math.Floor(start) || end != Math.Floor(end) || life != Math.Floor(life) || salvage > cost) throw new UnsupportedFormulaException("VDB is supported for whole periods only.");
                double book = cost, result = 0;
                bool straight = false;
                double amount = 0;
                for (int period = 1; period <= end; period++)
                {
                    double declining = Math.Min(book * Math.Min(factor / life, 1), Math.Max(book - salvage, 0)), rest = (book - salvage) / (life - period + 1);
                    if (!straight && !noSwitch && rest > declining) (straight, amount) = (true, rest);
                    if (!straight) amount = declining;
                    book -= amount;
                    if (period > start) result += amount;
                }
                return result;
            });

            // The same function shows the currency of the installation; in Japanese it is called YEN.
            foreach (var name in new[] { "DOLLAR", "YEN" }) Scalar(name, 1, 2, (_, _) => throw new UnsupportedFormulaException("The currency of DOLLAR depends on the locale."));
            Scalar("DATESTRING", 1, 1, (v, book) => Values.Format(Num(v[0]), "gggee年mm月dd日", book.Uses1904));

            // Positions in bytes, as in Shift_JIS
            Scalar("FINDB", 2, 3, (v, _) => BytePosition(v, (text, start) => text.IndexOf(Str(v[0]), start, StringComparison.Ordinal)));
            Scalar("SEARCHB", 2, 3, (v, _) => Str(v[0]).IndexOfAny(['?', '*']) >= 0 ? throw new UnsupportedFormulaException("SEARCHB with wildcards is not supported.") : BytePosition(v, (text, start) => Values.Wildcard(Str(v[0]), whole: false).Match(text, start) is { Success: true } m ? m.Index : -1));
            static object BytePosition(object?[] v, Func<string, int, int> find)
            {
                string text = Str(v[1]);
                double start = Math.Floor(Num(v, 2, 1)), bytes = 1;
                if (start < 1 || start > text.Sum(Bytes) + 1) return ExcelError.Value;
                int index = 0;
                while (bytes < start) bytes += Bytes(text[index++]);
                if (bytes != start) throw new UnsupportedFormulaException("The position is within a character.");
                int found = find(text, index);
                return found < 0 ? ExcelError.Value : text[..found].Sum(Bytes) + 1d;
            }
            Scalar("REPLACEB", 4, 4, (v, _) =>
            {
                string text = Str(v[0]);
                double start = Math.Floor(Num(v[1])), count = Math.Floor(Num(v[2]));
                if (start < 1 || count < 0) return ExcelError.Value;
                return CutBytes(text, 0, start - 1) + Str(v[3]) + CutBytes(text, start - 1 + count, int.MaxValue);
            });
        }

        #endregion
    }
}
