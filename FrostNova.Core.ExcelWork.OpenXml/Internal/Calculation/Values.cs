using System.Globalization;
using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    /// <summary>Conversions, operators and comparisons with Excel's rules.</summary>
    internal static class Values
    {
        /// <summary>Convert to a number: a double, or the error the conversion yields.</summary>
        public static object Number(object? value) => value switch
        {
            null => 0d,
            double d => d,
            bool b => b ? 1d : 0d,
            ExcelError e => e,
            string s => ParseText(s),
            _ => throw new UnsupportedFormulaException("An array cannot be used as a number here."),
        };

        private static object ParseText(string text)
        {
            if (Regex.IsMatch(text, @"^\s*[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?\s*$")) return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            // Dates, currencies and separators are read according to the user's locale.
            if (text.Any(char.IsDigit)) throw new UnsupportedFormulaException($"Reading '{text}' as a number depends on the locale.");
            return ExcelError.Value;
        }

        /// <summary>Convert to text the way the &amp; operator does.</summary>
        public static object Text(object? value)
        {
            switch (value)
            {
                case null: return "";
                case string or ExcelError: return value;
                case bool b: return b ? "TRUE" : "FALSE";
                case double d:
                    if (d == 0) return "0";
                    if (Math.Abs(d) is < 1e-4 or >= 1e15) throw new UnsupportedFormulaException("Converting a very small or large number to text is not supported.");
                    return ((decimal)d).ToString("0.###################", CultureInfo.InvariantCulture);
                default: throw new UnsupportedFormulaException("An array cannot be used as text here.");
            }
        }

        /// <summary>Convert to a condition: a bool, or an error.</summary>
        public static object Condition(object? value) => value switch
        {
            null => false,
            bool or ExcelError => value,
            double d => d != 0,
            string s when s.Equals("TRUE", StringComparison.OrdinalIgnoreCase) => true,
            string s when s.Equals("FALSE", StringComparison.OrdinalIgnoreCase) => false,
            _ => ExcelError.Value,
        };

        public static object? Binary(string op, object? x, object? y)
        {
            if (x is ExcelError) return x;
            if (y is ExcelError) return y;
            if (op == "&") return (string)Text(x) + (string)Text(y);
            if (op is "=" or "<>" or "<" or ">" or "<=" or ">=")
            {
                if (op is "=" or "<>") return AreEqual(x, y) == (op == "=");
                int order = Compare(x, y);
                return op switch { "<" => order < 0, ">" => order > 0, "<=" => order <= 0, _ => order >= 0 };
            }

            var left = Number(x);
            if (left is not double a) return left;
            var right = Number(y);
            if (right is not double b) return right;
            switch (op)
            {
                case "+": return Add(a, b);
                case "-": return Add(a, -b);
                case "*": return Finite(a * b);
                case "/": return b == 0 ? ExcelError.Div0 : Finite(a / b);
                case "^": return a == 0 && b == 0 ? ExcelError.Num : a == 0 && b < 0 ? ExcelError.Div0 : Finite(Math.Pow(a, b));
                default: throw new UnsupportedFormulaException($"Operator '{op}' is not supported.");
            }
        }

        public static object Finite(double value) => double.IsFinite(value) ? value : ExcelError.Num;

        /// <summary>Add, treating a remainder at the limit of the precision as zero (so 0.3-0.1-0.2 is 0).</summary>
        private static object Add(double a, double b)
        {
            double sum = a + b;
            return Math.Abs(sum) < Math.Abs(a) * Math.Pow(2, -48) ? 0d : Finite(sum);
        }

        private static double Round15(double d)
            => d == 0 || !double.IsFinite(d) ? d : double.Parse(d.ToString("E14", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

        /// <summary>Compare numbers by their first 15 digits; the costly rounding is needed only for close ones.</summary>
        private static int CompareNumbers(double a, double b)
            => a == b ? 0 : Math.Abs(a - b) > 1e-13 * Math.Max(Math.Abs(a), Math.Abs(b)) ? a.CompareTo(b) : Round15(a).CompareTo(Round15(b));

        private static int Rank(object? value) => value switch { double => 0, string => 1, bool => 2, _ => throw new UnsupportedFormulaException("The values cannot be compared.") };

        private static (object x, object y) FillBlank(object? x, object? y)
        {
            static object Like(object? other) => other switch { string => "", bool => false, _ => 0d };
            return (x ?? Like(y), y ?? Like(x));
        }

        public static bool AreEqual(object? x, object? y)
        {
            (x, y) = FillBlank(x, y);
            if (Rank(x) != Rank(y)) return false;
            if (x is string s && y is string t) return SameText(s, t);
            return x is double a && y is double b ? CompareNumbers(a, b) == 0 : x.Equals(y);
        }

        /// <summary>
        /// Case-insensitive equality. Whether kana types and character widths are distinguished depends on the
        /// language of Excel, so texts that differ only in that are not decided here.
        /// </summary>
        public static bool SameText(string a, string b)
        {
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            if (a.All(char.IsAscii) && b.All(char.IsAscii)) return false;
            if (a.Length > 0 && b.Length > 0 && CultureInfo.InvariantCulture.CompareInfo.Compare(a, b, CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth) == 0)
            {
                throw new UnsupportedFormulaException("Comparing texts that differ only in kana type or width depends on the locale.");
            }
            return false;
        }

        /// <summary>Order two values: numbers, then text, then logical values.</summary>
        public static int Compare(object? x, object? y)
        {
            (x, y) = FillBlank(x, y);
            if (Rank(x) != Rank(y)) return Rank(x).CompareTo(Rank(y));
            if (x is double a && y is double b) return CompareNumbers(a, b);
            if (x is bool p && y is bool q) return p.CompareTo(q);
            var (s, t) = ((string)x, (string)y);
            if (SameText(s, t)) return 0;
            // Beyond plain letters and digits the order depends on the locale.
            if (!s.Concat(t).All(char.IsAsciiLetterOrDigit)) throw new UnsupportedFormulaException("The order of these texts depends on the locale.");
            return string.Compare(s, t, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A regular expression for text with the wildcards * and ?, escaped by ~.</summary>
        public static Regex Wildcard(string pattern, bool whole)
        {
            var expression = Regex.Replace(pattern, @"~[*?~]|[*?]|[^*?~]+|~", m => m.Value switch
            {
                "*" => ".*",
                "?" => ".",
                ['~', var c] => Regex.Escape(c.ToString()),
                _ => Regex.Escape(m.Value),
            });
            return new Regex(whole ? $"^{expression}$" : expression, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
        }

        /// <summary>The test described by a criterion such as ">=10", "a*" or a plain value, as in SUMIF.</summary>
        public static Func<object?, bool> Criterion(object? criterion)
        {
            if (criterion is null) criterion = 0d;
            if (criterion is not string text) return v => v != null && v.GetType() == criterion.GetType() && (v is ExcelError ? v.Equals(criterion) : AreEqual(v, criterion));

            var match = Regex.Match(text, "^(<>|<=|>=|=|<|>)?(.*)$", RegexOptions.Singleline);
            string op = match.Groups[1].Value, operand = match.Groups[2].Value;
            if (operand == "")
            {
                return op switch
                {
                    "" => v => v is null or "",
                    "=" => v => v is null,
                    "<>" => v => v is not null,
                    _ => _ => false,
                };
            }
            if (operand.StartsWith('#')) throw new UnsupportedFormulaException("Criteria on errors are not supported.");

            object? wanted = operand.ToUpperInvariant() switch
            {
                "TRUE" => true,
                "FALSE" => false,
                // Text without wildcards that has digits may be a date or a currency in the user's locale.
                _ => Regex.IsMatch(operand, @"^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$") ? Number(operand)
                    : Regex.IsMatch(operand, @"^[\s\d.,:/%\\¥$€()年月日時分秒-]*$") && operand.Any(char.IsDigit) ? throw new UnsupportedFormulaException($"The criterion '{text}' depends on the locale.") : operand,
            };
            if (wanted is string s)
            {
                if (op is "" or "=" or "<>")
                {
                    bool negate = op == "<>";
                    if (s.IndexOfAny(['*', '?', '~']) < 0) return v => (v is string t && SameText(t, s)) != negate;
                    var regex = Wildcard(s, whole: true);
                    return v => (v is string t && regex.IsMatch(t)) != negate;
                }
                return v => v is string t && Holds(op, Compare(t, s));
            }
            return v =>
            {
                // Numbers stored as text satisfy an equality with the number.
                if (v is string t && wanted is double && op is "" or "=" or "<>" && v is string && Regex.IsMatch((string)v, @"^\s*[+-]?[\d.]+\s*$")) v = Number(v);
                bool same = v != null && v.GetType() == wanted.GetType();
                if (op == "<>") return !(same && AreEqual(v, wanted));
                return same && Holds(op, Compare(v, wanted));
            };
        }

        private static bool Holds(string op, int order) => op switch { "<" => order < 0, ">" => order > 0, "<=" => order <= 0, ">=" => order >= 0, _ => order == 0 };

        /// <summary>Format a value for TEXT. Only formats that look the same in every locale are supported.</summary>
        public static object Format(object? value, string format, bool uses1904)
        {
            if (value is string or ExcelError) return value;
            if (Number(value) is not double number) return ExcelError.Value;

            if (Regex.IsMatch(format, @"^(#,##0|#,###|0+|#)(\.0+)?%?$") || format == "@")
            {
                if (format == "@") return Text(value);
                bool percent = format.EndsWith('%');
                int decimals = format.Contains('.') ? format.TrimEnd('%').Length - format.IndexOf('.') - 1 : 0;
                if (Math.Abs(number) >= 1e15) throw new UnsupportedFormulaException("The number is too large for TEXT.");
                var rounded = Math.Round((decimal)number * (percent ? 100 : 1), Math.Min(decimals, 15), MidpointRounding.AwayFromZero);
                return rounded.ToString(format.TrimEnd('%'), CultureInfo.InvariantCulture) + (percent ? "%" : "");
            }

            var tokens = Regex.Matches(format, "\"([^\"]*)\"|\\\\(.)|y+|m+|d+|h+|s+|[/:\\- .年月日時分秒]|.", RegexOptions.IgnoreCase | RegexOptions.Singleline).ToList();
            var letters = tokens.Select(t => t.Value.ToLowerInvariant()).ToList();
            var date = Date(number, uses1904);
            var result = new System.Text.StringBuilder();
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Groups[1].Success || tokens[i].Groups[2].Success)
                {
                    result.Append(tokens[i].Groups[1].Value).Append(tokens[i].Groups[2].Value);
                    continue;
                }
                // "m" means minutes right after hours or right before seconds.
                string? before = letters.Take(i).LastOrDefault(t => "ymdhs".Contains(t[0])), after = letters.Skip(i + 1).FirstOrDefault(t => "ymdhs".Contains(t[0]));
                bool minutes = before?[0] == 'h' || after?[0] == 's';
                int? part = letters[i] switch
                {
                    "yyyy" => date.Year,
                    "yy" => date.Year % 100,
                    "m" or "mm" => minutes ? date.Minute : date.Month,
                    "d" or "dd" => date.Day,
                    "h" or "hh" => date.Hour,
                    "s" or "ss" => date.Second,
                    _ => null,
                };
                if (part is { } n) result.Append(n.ToString(letters[i].Length > 1 ? new string('0', letters[i].Length) : "0", CultureInfo.InvariantCulture));
                else if ("/:- .年月日時分秒".Contains(letters[i])) result.Append(letters[i]);
                else throw new UnsupportedFormulaException($"The format '{format}' is not supported in TEXT.");
            }
            return result.ToString();
        }

        /// <summary>Convert a date serial, rounded to the second.</summary>
        public static DateTime Date(double serial, bool uses1904)
        {
            if (uses1904) serial += 1462;
            // Before March 1900 Excel's calendar contains a day that never existed.
            if (serial is < 61 or >= 2958466) 
            {
                if (serial is >= 0 and < 1) return DateTime.FromOADate(Math.Round(serial * 86400) / 86400);
                throw new UnsupportedFormulaException("The date is outside the supported period.");
            }
            double seconds = Math.Round(serial * 86400);
            return new DateTime(1899, 12, 30).AddSeconds(seconds);
        }

        public static double Serial(DateTime date, bool uses1904) => date.ToOADate() - (uses1904 ? 1462 : 0);
    }
}
