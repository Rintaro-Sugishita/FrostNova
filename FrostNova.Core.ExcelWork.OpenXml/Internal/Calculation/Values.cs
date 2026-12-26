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

        /// <summary>True for a number that reads the same in every locale. Not \d, which also matches full-width digits.</summary>
        private static bool IsPlainNumber(string text) => Regex.IsMatch(text, @"^\s*[+-]?([0-9]+\.?[0-9]*|\.[0-9]+)([eE][+-]?[0-9]+)?\s*$");

        /// <summary>A time such as 8:30 or 25:30:15 in days, or null for anything else.</summary>
        public static double? Time(string text)
        {
            var match = Regex.Match(text, @"^([0-9]{1,4}):([0-9]{1,2})(?::([0-9]{1,2}(?:\.[0-9]+)?))?$");
            if (!match.Success) return null;
            double Part(int i) => match.Groups[i].Success ? double.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
            return Part(2) < 60 && Part(3) < 60 ? (Part(1) * 3600 + Part(2) * 60 + Part(3)) / 86400 : null;
        }

        /// <summary>The date system of the workbook being calculated, needed wherever a text is read as a date.</summary>
        [ThreadStatic] public static bool Uses1904;

        /// <summary>
        /// The serial of a date starting with a four-digit year, optionally with a time, or null for anything else.
        /// This is the order every locale understands.
        /// </summary>
        public static double? Date(string text)
        {
            var match = Regex.Match(text, @"^([0-9]{4})(?:/([0-9]{1,2})/([0-9]{1,2})|-([0-9]{1,2})-([0-9]{1,2})|年([0-9]{1,2})月([0-9]{1,2})日)(?: +([0-9:.]+))?$");
            if (!match.Success) return null;
            int Part(int i) => int.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture);
            int first = match.Groups[2].Success ? 2 : match.Groups[4].Success ? 4 : 6, year = Part(1), month = Part(first), day = Part(first + 1);
            if (year < (Uses1904 ? 1904 : 1900) || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
            double time = 0;
            if (match.Groups[8].Success)
            {
                if (Time(match.Groups[8].Value) is not (< 1 and var t)) return null;
                time = t;
            }
            return MonthSerial(year, month, Uses1904) + day - 1 + time;
        }

        private static object ParseText(string text)
        {
            if (IsPlainNumber(text)) return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (Time(text) is { } time) return time;
            if (Date(text) is { } date) return date;
            // Dates in other notations, currencies and separators are read according to the user's locale.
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
                    return ToDecimal(d).ToString("0.###################", CultureInfo.InvariantCulture);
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

        public static object? Binary(string op, object? x, object? y, bool isLast = false)
        {
            if (x is ExcelError) return x;
            if (y is ExcelError) return x is string && op is "+" or "-" or "*" or "/" or "^" && Number(x) is ExcelError first ? first : y;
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
                case "+": return Finite(isLast ? AddLast(a, b) : a + b);
                case "-": return Finite(isLast ? AddLast(a, -b) : a - b);
                case "*": return Finite(a * b);
                case "/": return b == 0 ? ExcelError.Div0 : Finite(a / b);
                case "^": return a == 0 && b == 0 ? ExcelError.Num : a == 0 && b < 0 ? ExcelError.Div0 : Finite(Math.Pow(a, b));
                default: throw new UnsupportedFormulaException($"Operator '{op}' is not supported.");
            }
        }

        public static object Finite(double value) => double.IsFinite(value) ? value : ExcelError.Num;

        /// <summary>
        /// Add, treating a remainder at the limit of the precision as zero (so 0.3-0.1-0.2 is 0). Excel does this only
        /// for the last operation of a formula and the last addition of SUM and AVERAGE, not for steps in between.
        /// </summary>
        public static double AddLast(double a, double b)
        {
            double sum = a + b;
            return sum != 0 && Math.ILogB(sum) <= Math.Max(Math.ILogB(a), Math.ILogB(b)) - 50 ? 0 : sum;
        }

        /// <summary>Round to the 15 significant digits Excel shows.</summary>
        public static double Round15(double d)
            => d == 0 || !double.IsFinite(d) ? d : double.Parse(d.ToString("E14", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

        /// <summary>
        /// The number with 15 significant digits. A cast rounds the shortest notation instead, which makes 0.8414709848078965
        /// (really a bit more) end in 6, not 7.
        /// </summary>
        public static decimal ToDecimal(double d) => decimal.Parse(d.ToString("E14", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);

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

        /// <summary>Equal for values that are equal, and for texts <see cref="SameText"/> does not decide about.</summary>
        public static int HashOf(object? value) => value switch
        {
            double d => (Round15(d) + 0d).GetHashCode(),
            string s => CultureInfo.InvariantCulture.CompareInfo.GetHashCode(s, CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth),
            _ => value?.GetHashCode() ?? 0,
        };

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
            if (criterion is double number) return v => v is double d ? AreEqual(d, number) : v is string s && TextEquals(s, number);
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
                _ => operand.Trim() == operand && IsPlainNumber(operand) || Time(operand) != null || Date(operand) != null ? Number(operand)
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
                // Numbers stored as text satisfy an equality with the number, but count as different for "<>" too.
                if (v is string t && wanted is double number && op is "" or "=") return TextEquals(t, number);
                bool same = v != null && v.GetType() == wanted.GetType();
                if (op == "<>") return !(same && AreEqual(v, wanted));
                return same && Holds(op, Compare(v, wanted));
            };
        }

        /// <summary>
        /// Whether text in a cell equals the number of a criterion. Excel reads the text like typed input, including
        /// dates, percentages and separators; where the locale could make it equal, nothing is decided here.
        /// </summary>
        private static bool TextEquals(string text, double number)
        {
            if (!text.Any(char.IsDigit)) return false;
            if (IsPlainNumber(text) || Time(text) != null || Date(text) != null) return AreEqual(Number(text), number);

            static string Digits(string s) => Regex.Replace(s, "[^0-9]", "").Trim('0');
            const string era = "(明治|大正|昭和|平成|令和)", month = "(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*";
            string plain = text.Normalize(System.Text.NormalizationForm.FormKC);
            bool possible = Regex.IsMatch(plain, @"^[\s(+\\¥$€£-]*[0-9.,][0-9.,\s]*([eE][+-]?[0-9]+)?[\s)%¥$€£円-]*$") && (plain.Contains('e', StringComparison.OrdinalIgnoreCase) || Digits(plain) == Digits(number.ToString("E14", CultureInfo.InvariantCulture).Split('E')[0]));
            possible |= Regex.IsMatch(plain, @"^[0-9\s:/,.年月日時分秒午前後apm-]*[0-9](:|時)[0-9\s:.時分秒apm]*$", RegexOptions.IgnoreCase);
            if (!possible && number >= 1 && Regex.IsMatch(plain, $@"^\s*{era}?\s*([0-9]{{1,4}}|{month})[\s,/.年月-]+([0-9]{{1,2}}|{month})([\s,/.月-]+[0-9]{{1,4}})?\s*[月日]?\s*$", RegexOptions.IgnoreCase))
            {
                // A date. Its year tells whether it can be the serial number wanted.
                var year = Regex.Match(plain, "[0-9]{4}");
                possible = year.Success ? Math.Abs(1900 + number / 365.25 - int.Parse(year.Value, CultureInfo.InvariantCulture)) < 2 : number >= 10000 || Regex.IsMatch(plain, era);
            }
            return possible ? throw new UnsupportedFormulaException($"Whether the text '{text}' equals {number.ToString(CultureInfo.InvariantCulture)} depends on the locale.") : false;
        }

        private static bool Holds(string op, int order) => op switch { "<" => order < 0, ">" => order > 0, "<=" => order <= 0, ">=" => order >= 0, _ => order == 0 };

        /// <summary>Format a value for TEXT. Only formats that look the same in every locale are supported.</summary>
        public static object Format(object? value, string format, bool uses1904)
        {
            if (value is ExcelError) return value;
            // Japanese Excel takes a backslash for the yen sign, others for an escape. Before digits only the first makes sense.
            format = Regex.Replace(format, "\"[^\"]*\"|\\\\(?=[0#])|[（）￥]", m => m.Value switch { "\"\\\"" or "\\" => "¥", "（" => "(", "）" => ")", "￥" => "¥", var other => other });
            if (format.Contains('\\')) throw new UnsupportedFormulaException("The meaning of a backslash in a format depends on the locale.");
            if (value is bool or string && Regex.IsMatch(Regex.Replace(format, "\"[^\"]*\"|G/標準|\\[\\$[^\\]]*\\]", "", RegexOptions.IgnoreCase), "[A-Za-z-[abeghmsydpABEGHMSYDP]]")) throw new UnsupportedFormulaException($"The format '{format}' is not supported in TEXT.");
            if (value is bool) return DisplayText.OfText((string)Text(value)!, format);
            if (value is string text)
            {
                // Text that reads as a number is formatted as one.
                if (!text.Any(char.IsDigit)) return DisplayText.OfText(text, format);
                value = ParseText(text);
                if (value is not double) return DisplayText.OfText(text, format);
            }
            if (Number(value) is not double number) return ExcelError.Value;

            if (format.EndsWith(";@") && !format[..^2].Contains(';') && StyleStore.IsDateCode(format)) format = format[..^2];
            if (Regex.IsMatch(format, @"^(#,##0|#,###|0+|#)(\.0+)?%?$") || format == "@")
            {
                if (format == "@") return Math.Abs(number) is 0 or (>= 1e-4 and < 1e11) ? DisplayText.General(number) : throw new UnsupportedFormulaException("The number is too small or too large for this format.");
                bool percent = format.EndsWith('%');
                int decimals = format.Contains('.') ? format.TrimEnd('%').Length - format.IndexOf('.') - 1 : 0;
                if (Math.Abs(number) >= 1e15) throw new UnsupportedFormulaException("The number is too large for TEXT.");
                var rounded = Math.Round(ToDecimal(number) * (percent ? 100 : 1), Math.Min(decimals, 15), MidpointRounding.AwayFromZero);
                return rounded.ToString(format.TrimEnd('%'), CultureInfo.InvariantCulture) + (percent ? "%" : "");
            }

            if (DisplayText.OfSpecial(number, format, uses1904) is { } special) return special;
            if (DisplayText.IsExact(format)) return DisplayText.OfExact(number, format, uses1904);

            var tokens = Regex.Matches(format, "\"([^\"]*)\"|\\[(?:h+|m+|s+)\\]|y+|m+|d+|h+|s+|[/:\\- .年月日時分秒]|.", RegexOptions.IgnoreCase | RegexOptions.Singleline).ToList();
            var letters = tokens.Select(t => t.Value.ToLowerInvariant()).ToList();
            if (tokens.Any(t => !t.Groups[1].Success && !Regex.IsMatch(t.Value, @"^(yyyy|yy|mm?|dd?|hh?|ss?|\[(h+|m+|s+)\]|[/:\- .年月日時間分秒])$", RegexOptions.IgnoreCase)))
            {
                throw new UnsupportedFormulaException($"The format '{format}' is not supported in TEXT.");
            }
            if (number < 0 && !uses1904) return ExcelError.Value;
            var date = DateParts(number, uses1904);
            long elapsed = (long)Math.Round(number * 86400);
            static bool IsUnit(string token) => "ymdhs".Contains(token[0]) || token[0] == '[' && token.Length > 1;
            var result = new System.Text.StringBuilder();
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Groups[1].Success)
                {
                    result.Append(tokens[i].Groups[1].Value);
                    continue;
                }
                // "m" means minutes right after hours or right before seconds.
                string? before = letters.Take(i).LastOrDefault(IsUnit), after = letters.Skip(i + 1).FirstOrDefault(IsUnit);
                bool minutes = before?.Trim('[')[0] == 'h' || after?.Trim('[')[0] == 's';
                long? part = letters[i] switch
                {
                    "yyyy" => date.Year,
                    "yy" => date.Year % 100,
                    "m" or "mm" => minutes ? date.Minute : date.Month,
                    "d" or "dd" => date.Day,
                    "h" or "hh" => date.Hour,
                    "s" or "ss" => date.Second,
                    // Elapsed time, which does not start again after 24 hours.
                    ['[', 'h', ..] => elapsed / 3600,
                    ['[', 'm', ..] => elapsed / 60,
                    ['[', 's', ..] => elapsed,
                    _ => null,
                };
                if (part is { } n) result.Append(n.ToString(new string('0', letters[i].Trim('[', ']').Length), CultureInfo.InvariantCulture));
                else result.Append(letters[i]);
            }
            return result.ToString();
        }

        /// <summary>
        /// The calendar parts of a date serial, rounded to the second. Excel's calendar starts with day 0 of January
        /// 1900 and contains February 29, 1900, which never existed; blank cells are day 0.
        /// </summary>
        public static (int Year, int Month, int Day, int Hour, int Minute, int Second, int Weekday) DateParts(double serial, bool uses1904)
        {
            if (uses1904) serial += 1462;
            if (serial is < 0 or >= 2958466) throw new UnsupportedFormulaException("The date is outside the supported period.");
            long seconds = (long)Math.Round(serial * 86400);
            int days = (int)(seconds / 86400), rest = (int)(seconds % 86400);
            var date = new DateTime(1899, 12, days < 60 ? 31 : 30).AddDays(days);
            var (year, month, day) = days switch { 0 => (1900, 1, 0), 60 => (1900, 2, 29), _ => (date.Year, date.Month, date.Day) };
            return (year, month, day, rest / 3600, rest / 60 % 60, rest % 60, (days + 6) % 7); // Sunday is 0
        }

        /// <summary>The serial of the first day of a month from January 1900 on.</summary>
        public static double MonthSerial(int year, int month, bool uses1904)
            => Serial(new DateTime(year, month, 1), uses1904) - (year == 1900 && month < 3 ? 1 : 0);

        public static double Serial(DateTime date, bool uses1904) => date.ToOADate() - (uses1904 ? 1462 : 0);
    }
}
