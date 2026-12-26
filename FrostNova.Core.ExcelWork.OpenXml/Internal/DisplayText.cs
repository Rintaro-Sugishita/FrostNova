using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// The text a number is displayed as, for estimating its size. Not exact in every detail of the format language,
    /// so it must not be used as a formula result.
    /// </summary>
    internal static class DisplayText
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        /// <summary>What was found out about a format, as whole columns share one.</summary>
        private sealed class Memo<T>(Func<string, T> find)
        {
            private readonly ConcurrentDictionary<string, T> _known = new();

            public T this[string code]
            {
                get
                {
                    if (_known.TryGetValue(code, out var known)) return known;
                    if (_known.Count > 500) _known.Clear();
                    return _known[code] = find(code);
                }
            }
        }

        private static readonly Memo<(string[] sections, bool conditional)> Sections = new(code => (SplitOnce(code).ToArray(), Regex.IsMatch(code, @"\[[<>=]")));
        private static readonly Memo<bool> DateCodes = new(StyleStore.IsDateCode);
        private static readonly Memo<(string text, bool literal)[]> Pieces = new(section => TokensOnce(section).ToArray());
        private static readonly Memo<(CultureInfo? language, int decimals)> DateDetails = new(section
            => (Language(section), Regex.Match(Regex.Replace(section, "\"[^\"]*\"|\\\\.", ""), @"s\]?\.(0+)", RegexOptions.IgnoreCase).Groups[1].Length));
        private static readonly Memo<NumberLayout> Layouts = new(plain =>
        {
            var placeholders = Regex.Match(plain, @"[0#?][0#?,]*").Value;
            var exponent = Regex.Match(plain, "E[+-](0*)", RegexOptions.IgnoreCase);
            return new NumberLayout(
                Regex.IsMatch(plain, "General|G/標準|@", RegexOptions.IgnoreCase), Regex.IsMatch(plain, "[0#?]"), plain.Count(c => c == '%'),
                // Commas after the last digit, before or after the decimal point, divide by a thousand each.
                placeholders.Length - placeholders.TrimEnd(',').Length + Regex.Match(plain, @"\.[0#?]*(,*)").Groups[1].Length,
                placeholders.TrimEnd(',').Contains(','), Regex.Match(plain, @"\.([0#?]*)").Groups[1].Length,
                exponent.Success ? exponent.Value[1] + (exponent.Groups[1].Length > 0 ? exponent.Groups[1].Value : "00") : null);
        });

        private sealed record NumberLayout(bool IsGeneral, bool HasDigits, int Percents, int Scale, bool Grouped, int Decimals, string? Exponent);

        public static string Of(double value, string code, bool uses1904)
        {
            var (sections, conditional) = Sections[code];
            // Up to three sections: positive, negative, zero. A negative section shows the sign itself.
            int index = conditional ? 0 : value < 0 && sections.Length > 1 ? 1 : value == 0 && sections.Length > 2 ? 2 : 0;
            var section = sections[index];
            if (index == 1) value = -value;

            if (DateCodes[section]) return Date(value, section, uses1904);
            return Number(value, section);
        }

        /// <summary>
        /// The text of a cell and the color its number format gives it. Characters the format only takes the space of
        /// and those it fills the cell with are marked as <see cref="Printing.Typesetter"/> expects them.
        /// </summary>
        public static (string text, System.Drawing.Color? color) Shown(double value, string code, bool uses1904)
        {
            var sections = Split(code);
            int index = value < 0 && sections.Count > 1 ? 1 : value == 0 && sections.Count > 2 ? 2 : 0;
            bool isAbsolute = index == 1;
            var conditions = sections.Select(s => Regex.Match(s, @"\[(<=|>=|<>|<|>|=)\s*(-?[0-9.]+)\]")).ToList();
            if (conditions.Any(c => c.Success))
            {
                // Sections with a condition are tried in order; one without takes the rest.
                index = conditions.FindIndex(c => !c.Success || Meets(value, c.Groups[1].Value, double.Parse(c.Groups[2].Value, Invariant)));
                if (index < 0) return ("########", null);
                // The sign is left out where the condition itself says that the number is negative.
                double limit = conditions[index].Success ? double.Parse(conditions[index].Groups[2].Value, Invariant) : 0;
                isAbsolute = conditions[index].Groups[1].Value switch { "<" => limit <= 0, "<=" or "=" => limit < 0, _ => false };
                if (index == 1 && sections.Count == 2 && !conditions[1].Success && conditions[0].Groups[1].Value is "<" or "<=") isAbsolute = double.Parse(conditions[0].Groups[2].Value, Invariant) < 0;
            }
            var section = sections[index];
            if (index == 0 && section.Length == 0 && sections.Count > 1) return ("", null);
            if (section.Trim().Length == 0 && sections.Count > 1) return (section, null);
            var color = Regex.Match(Regex.Replace(section, "\"[^\"]*\"", ""), @"\[(Black|Blue|Cyan|Green|Magenta|Red|White|Yellow|黒|青|水|緑|紫|赤|白|黄|(?:Color|色)\s*(\d+))\]", RegexOptions.IgnoreCase);
            section = Regex.Replace(section, "\"[^\"]*\"|\\\\.|_(.)|\\*(.)", m => m.Groups[1].Success ? $"\"{Printing.Typesetter.Gap}{m.Groups[1].Value}\"" : m.Groups[2].Success ? $"\"{Printing.Typesetter.Filler}{m.Groups[2].Value}\"" : m.Value, RegexOptions.Singleline);
            if (isAbsolute) value = Math.Abs(value);
            var text = StyleStore.IsDateCode(Regex.Replace(section, "\"[^\"]*\"", "")) ? Date(value, section, uses1904) : Number(value, section);
            return (text, color.Success ? Named(color.Groups[1].Value.ToLowerInvariant(), color.Groups[2].Value) : null);
        }

        private static bool Meets(double value, string comparison, double limit) => comparison switch
        {
            "<" => value < limit, "<=" => value <= limit, ">" => value > limit, ">=" => value >= limit, "=" => value == limit, _ => value != limit,
        };

        private static System.Drawing.Color? Named(string name, string number) => name switch
        {
            "black" or "黒" => System.Drawing.Color.FromArgb(0, 0, 0), "blue" or "青" => System.Drawing.Color.FromArgb(0, 0, 255), "cyan" or "水" => System.Drawing.Color.FromArgb(0, 255, 255),
            "green" or "緑" => System.Drawing.Color.FromArgb(0, 255, 0), "magenta" or "紫" => System.Drawing.Color.FromArgb(255, 0, 255), "red" or "赤" => System.Drawing.Color.FromArgb(255, 0, 0),
            "white" or "白" => System.Drawing.Color.FromArgb(255, 255, 255), "yellow" or "黄" => System.Drawing.Color.FromArgb(255, 255, 0),
            _ => int.TryParse(number, out int n) && n is > 0 and <= 56 ? StyleStore.PaletteColor(n + 7) : null,
        };

        /// <summary>
        /// Whether the result for a format is the same as Excel's, as compared with Japanese Excel, whose names for
        /// weekdays, eras and colors are used (it rejects "General" and [Red] here). Plain dates are left to <see cref="Calculation.Values.Format"/>.
        /// </summary>
        public static bool IsExact(string format)
        {
            if (Regex.IsMatch(format, @"\\|\[\$-F[48]00\]", RegexOptions.IgnoreCase)) return false; // a backslash, or a system format
            var rest = Regex.Replace(format, "\"[^\"]*\"|\\\\.|_.|\\[\\$[^\\]]*\\]|\\[(?:黒|青|水|緑|紫|赤|白|黄)\\]", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            // Names in other languages may be written differently.
            if (Regex.Match(format, @"\[\$[^\]-]*-([0-9A-F]+)\]", RegexOptions.IgnoreCase) is { Success: true } language && !Regex.IsMatch(language.Groups[1].Value, "^0*(409|411)$")
                && Regex.IsMatch(rest, "m{3}|d{3}|a{3}|g|AM/PM|A/P", RegexOptions.IgnoreCase)) return false;
            // A fourth section is for text.
            var sections = Split(rest);
            if (sections.Count == 4) rest = string.Join(";", sections.Take(3));
            if (rest.Contains(';') || Regex.IsMatch(rest, "[0#]") && !StyleStore.IsDateCode(rest)) return (Regex.IsMatch(rest, @"^([0#,.%;+()¥$€£ :\-]|G/標準|(?<![0.#])\?(?=[?0#])|\*.|" + Plain + ")*$", RegexOptions.IgnoreCase) || Regex.IsMatch(rest, @"^0(\.0+)?E\+00$")) && sections.Count <= 4 && !rest.Contains("**");
            return Regex.IsMatch(rest, @"^(y{4}|y{2}|m{1,4}|d{1,4}|h{1,2}|s{1,2}|g{1,3}|e{1,2}|a{3,4}|AM/PM|A/P|[/:\- .,()]|" + Plain + @")*$|^G/標準$", RegexOptions.IgnoreCase)
                && (rest.Length < format.Length && format.Contains("[$") || Regex.IsMatch(rest, "g|e|a|m{3}|d{3}|標準|,|(?![年月日時間分秒])" + Plain, RegexOptions.IgnoreCase));
        }

        /// <summary>Characters that stand for themselves without quotation marks.</summary>
        private const string Plain = "[\u3005\u3041-\u3096\u30A1-\u30FC\u4E00-\u9FFF△▲▽▼±℃〒№㎡㎏〆「」]";

        public static object OfExact(double value, string format, bool uses1904)
        {
            var text = Of(value, Regex.Replace(format, "\"[^\"]*\"|\\\\.|_.", m => m.Value[0] == '_' ? "\\ " : m.Value, RegexOptions.Singleline), uses1904);
            return text.StartsWith('#') ? Calculation.ExcelError.Value : text;
        }

        /// <summary>Fractions and formats with conditions, as far as they are the same as Excel's; otherwise null.</summary>
        public static object? OfSpecial(double value, string format, bool uses1904)
        {
            bool isFraction = Regex.IsMatch(format, @"^([#0] )?([?#]+/([?#]{1,3}|[1-9][0-9]{0,2})|0+/(0{1,3}|[1-9][0-9]{0,2}))$");
            var sections = Split(format);
            const string condition = @"^\[(<=|>=|<>|<|>|=)-?[0-9]+(\.[0-9]+)?\]";
            bool hasConditions = sections.Count is 2 or 3 && Regex.IsMatch(sections[0], condition) && sections.All(s => Regex.Replace(s, condition, "") is var rest && (IsExact(rest) || IsExact(rest + ";0")));
            if (!isFraction && !hasConditions) return null;
            if (isFraction && Math.Abs(value) >= (format.Contains(' ') ? 1e10 : 1e7)) throw new Calculation.UnsupportedFormulaException("The number is too large to be shown as a fraction.");
            var text = Shown(value, format, uses1904).text;
            // Excel may choose another section after rounding.
            if (!isFraction && value < 0 && format.Contains("[<=") && !text.Any(c => c is >= '1' and <= '9')) throw new Calculation.UnsupportedFormulaException("The section of the format depends on rounding.");
            // A fraction without a whole part loses its sign when it is rounded to zero.
            if (isFraction && !format.Contains(' ') && text.StartsWith('-') && !text.Split('/')[0].Any(c => c is >= '1' and <= '9')) text = text[1..];
            return text.StartsWith('#') ? Calculation.ExcelError.Value : text;
        }

        /// <summary>Text in a format: the fourth section, or the place of an "@".</summary>
        public static string OfText(string text, string format)
        {
            if (format is "General" or "@") return text;
            var sections = Split(format);
            var section = sections.Count > 3 ? sections[3] : sections.Count == 1 && Regex.IsMatch(Regex.Replace(format, "\"[^\"]*\"|\\\\.", ""), "@") ? format : null;
            return section == null ? text : string.Concat(Pieces[section].Select(t => !t.literal && t.text == "@" ? text : t.text));
        }

        private static List<string> Split(string code) => [.. Sections[code].sections];

        private static List<string> SplitOnce(string code)
            => Regex.Matches(code + ";", "((?:\"[^\"]*\"|\\\\.|[^;\"\\\\])*);", RegexOptions.Singleline).Select(m => m.Groups[1].Value).DefaultIfEmpty("General").ToList();

        /// <summary>As many digits as Excel shows without a format: 11 characters.</summary>
        public static string General(double value)
        {
            double size = Math.Abs(value);
            if (size != 0 && size is < 1e-9 or >= 99999999999.5) return value.ToString("0.#####E+00", Invariant);
            // Small numbers are written out only if no digit gets lost.
            if (size is > 0 and < 1e-4 && ((decimal)size).ToString("0.############################", Invariant).Length > 11) return value.ToString("0.#####E+00", Invariant);
            int whole = size < 1 ? 1 : (int)Math.Floor(Math.Log10(size)) + 1;
            return Math.Round(value, Math.Clamp(10 - whole, 0, 9)).ToString("0.#########", Invariant);
        }

        /// <summary>The pieces of a section: literal text as (text, true), everything else as single characters.</summary>
        private static List<(string text, bool literal)> TokensOnce(string section)
        {
            var result = new List<(string, bool)>();
            foreach (Match m in Regex.Matches(section, "\"([^\"]*)\"|\\\\(.)|_(.)|\\*.|\\[\\$([^\\]-]*)[^\\]]*\\]|\\[(h+|m+|s+)\\]|\\[[^\\]]*\\]|General|G/標準|AM/PM|A/P|[Ee][+-]|y+|m+|d+|h+|s+|g+|e+|a{3,4}|.", RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                if (m.Groups[1].Success) result.Add((m.Groups[1].Value, true));
                else if (m.Groups[2].Success) result.Add((m.Groups[2].Value, true));
                else if (m.Groups[3].Success) result.Add((m.Groups[3].Value, true)); // a gap as wide as the character
                else if (m.Groups[4].Success) result.Add((m.Groups[4].Value, true)); // a currency
                else if (m.Value[0] == '*' || m.Value[0] == '[' && !m.Groups[5].Success) continue; // a filler, color or condition
                else result.Add((m.Value, false));
            }
            return result;
        }

        private static string Number(double value, string section)
        {
            var tokens = Pieces[section];
            var plain = string.Concat(tokens.Where(t => !t.literal).Select(t => t.text));
            string sign = value < 0 ? "-" : "";
            value = Math.Abs(value);
            var layout = Layouts[plain];
            if (layout.IsGeneral)
            {
                return sign + string.Concat(tokens.Select(t => !t.literal && Regex.IsMatch(t.text, "General|G/標準|@", RegexOptions.IgnoreCase) ? General(value) : t.text));
            }
            if (!layout.HasDigits) return sign + string.Concat(tokens.Select(t => t.text));

            value *= Math.Pow(100, layout.Percents);
            value /= Math.Pow(1000, layout.Scale);
            bool grouped = layout.Grouped;
            int decimals = layout.Decimals;
            if (layout.Exponent is { } exponent)
            {
                return sign + value.ToString("0." + new string('0', decimals) + "E" + exponent, Invariant)
                    + string.Concat(tokens.Where(t => t.literal).Select(t => t.text));
            }
            if (plain.Contains('/')) return sign + Fraction(value, plain);

            var digits = Math.Abs(value) < 1e28 ? Math.Round(Calculation.Values.ToDecimal(value), Math.Min(decimals, 28), MidpointRounding.AwayFromZero).ToString("F" + Math.Min(decimals, 28), Invariant) : value.ToString("F0", Invariant);
            // A number rounded to zero loses its sign.
            if (digits.All(d => d is '0' or '.')) sign = "";
            var parts = digits.Split('.');
            int count = tokens.TakeWhile(t => t.literal || t.text != ".").Count(t => !t.literal && t.text is "0" or "#" or "?");
            string whole = parts[0] == "0" ? "" : parts[0];
            var result = new StringBuilder(sign);
            int seen = 0, seenDecimals = 0;
            bool fraction = false;
            foreach (var (text, literal) in tokens)
            {
                if (literal) result.Append(text);
                else if (text == "." && !fraction) { fraction = true; result.Append('.'); }
                else if (text is "0" or "#" or "?")
                {
                    if (fraction)
                    {
                        var rest = parts.Length > 1 ? parts[1][seenDecimals..] : "";
                        if (rest.Length > 0 && (text != "#" || rest.Any(c => c != '0'))) result.Append(rest[0]);
                        seenDecimals++;
                        continue;
                    }
                    // The first placeholder takes all digits that have no placeholder of their own.
                    int left = count - seen - 1;
                    var piece = seen == 0 && whole.Length > count ? whole[..^left] : whole.Length > left ? whole[^(left + 1)].ToString() : text == "0" ? "0" : text == "?" ? " " : "";
                    for (int i = 0; i < piece.Length; i++)
                    {
                        result.Append(piece[i]);
                        int following = piece.Length - 1 - i + left;
                        if (grouped && following > 0 && following % 3 == 0) result.Append(',');
                    }
                    seen++;
                }
                else if (text != ",") result.Append(text);
            }
            return result.ToString();
        }

        /// <summary>A number as a fraction: "# ?/?", "??/??" or with a fixed denominator as in "# ?/8".</summary>
        private static string Fraction(double value, string plain)
        {
            var form = Regex.Match(plain, @"^(.*?)([0#?]+)\s*/\s*([0-9#?]+)");
            if (!form.Success) return General(value);
            bool hasWhole = Regex.IsMatch(form.Groups[1].Value, "[0#?]"), isFixed = Regex.IsMatch(form.Groups[3].Value, "^[1-9][0-9]*$");
            double whole = hasWhole ? Math.Floor(value) : 0, part = value - whole;
            int width = form.Groups[3].Length, most = (int)Math.Pow(10, Math.Min(width, 4)) - 1;
            long numerator = 0, denominator = isFixed ? long.Parse(form.Groups[3].Value, Invariant) : 1;
            if (isFixed) numerator = (long)Math.Round(part * denominator, MidpointRounding.AwayFromZero);
            else
            {
                // The last convergent of the continued fraction whose denominator has room.
                (long n0, long d0, long n1, long d1) = (1, 0, (long)Math.Floor(part), 1);
                double rest = part - Math.Floor(part);
                while (rest > 1e-10)
                {
                    double next = 1 / rest, step = Math.Floor(next + 1e-9);
                    if (step * d1 + d0 > most) break;
                    (n0, d0, n1, d1) = (n1, d1, (long)step * n1 + n0, (long)step * d1 + d0);
                    if (Math.Abs(part - (double)n1 / d1) < 1e-12) break;
                    rest = next - step;
                }
                (numerator, denominator) = (n1, d1);
            }
            if (hasWhole && numerator == denominator) (whole, numerator) = (whole + 1, 0);
            // Without a remainder the place of the fraction stays empty.
            int digits = form.Groups[2].Length;
            if (Regex.IsMatch(form.Groups[2].Value, "^0+$"))
            {
                // Zeros are always shown.
                var ratio = numerator.ToString(Invariant).PadLeft(digits, '0') + "/" + (isFixed ? denominator.ToString(Invariant) : denominator.ToString(Invariant).PadLeft(width, '0'));
                return hasWhole && (whole > 0 || form.Groups[1].Value.Contains('0')) ? whole.ToString("0", Invariant) + " " + ratio : ratio;
            }
            // Only "?" keeps the place of digits that are not there.
            if (!form.Groups[2].Value.Contains('?') && !form.Groups[3].Value.Contains('?'))
            {
                var ratio = $"{numerator}/{denominator}";
                return !hasWhole ? ratio : numerator == 0 ? whole.ToString("0", Invariant) : whole == 0 && !form.Groups[1].Value.Contains('0') ? ratio : whole.ToString("0", Invariant) + " " + ratio;
            }
            if (hasWhole && numerator == 0) return whole.ToString("0", Invariant) + new string(' ', digits + width + 2);
            return (!hasWhole ? "" : whole == 0 && !form.Groups[1].Value.Contains('0') ? " " : whole.ToString("0", Invariant) + " ") + numerator.ToString(Invariant).PadLeft(digits) + "/" + denominator.ToString(Invariant).PadRight(width);
        }

        private static string Date(double value, string section, bool uses1904)
        {
            if (value + (uses1904 ? 1462 : 0) is < 0 or >= 2958466) return "##########";
            // Decimals of the seconds
            var (language, decimals) = DateDetails[section];
            long fraction = 0;
            if (decimals is > 0 and <= 3)
            {
                long unit = (long)Math.Pow(10, decimals), total = (long)Math.Round(value * 86400 * unit);
                fraction = total % unit;
                value = (total - fraction) / unit / 86400.0;
            }
            var date = Calculation.Values.DateParts(value, uses1904);
            long elapsed = (long)Math.Round(value * 86400);
            var tokens = Pieces[section];
            bool half = tokens.Any(t => !t.literal && t.text.ToUpperInvariant() is "AM/PM" or "A/P");
            // Eras in Japanese: the first year and the name.
            var (first, era) = (date.Year, date.Month, date.Day).CompareTo((2019, 5, 1)) >= 0 ? (2019, "令和") : (date.Year, date.Month, date.Day).CompareTo((1989, 1, 8)) >= 0 ? (1989, "平成")
                : (date.Year, date.Month, date.Day).CompareTo((1926, 12, 25)) >= 0 ? (1926, "昭和") : (date.Year, date.Month, date.Day).CompareTo((1912, 7, 30)) >= 0 ? (1912, "大正") : (1868, "明治");
            var names = (language ?? Invariant).DateTimeFormat;
            bool isJapanese = language?.TwoLetterISOLanguageName == "ja";
            string Mark(string designator, string english) => language == null || designator.Length == 0 ? english : designator;
            int seenDecimals = 0;
            bool afterHour = false;
            var result = new StringBuilder();
            for (int i = 0; i < tokens.Length; i++)
            {
                var (text, literal) = tokens[i];
                if (literal) { result.Append(text); continue; }
                string t = text.ToLowerInvariant();
                if (t == "0" && seenDecimals < decimals && decimals <= 3)
                {
                    result.Append(fraction.ToString(new string('0', decimals), Invariant)[seenDecimals++]);
                    continue;
                }
                string Padded(long n) => n.ToString(new string('0', Math.Min(t.Trim('[', ']').Length, 2)), Invariant);
                bool minutes = t[0] == 'm' && t.Length < 3 && (afterHour || tokens.Skip(i + 1).FirstOrDefault(n => !n.literal && char.IsAsciiLetter(n.text[0])).text?.ToLowerInvariant().StartsWith('s') == true);
                if (char.IsAsciiLetter(t[0]) || t[0] == '[') afterHour = t.Trim('[')[0] == 'h';
                result.Append(t switch
                {
                    ['[', 'h', ..] => Padded(elapsed / 3600),
                    ['[', 'm', ..] => Padded(elapsed / 60),
                    ['[', 's', ..] => Padded(elapsed),
                    "am/pm" => date.Hour < 12 ? Mark(names.AMDesignator, "AM") : Mark(names.PMDesignator, "PM"),
                    "a/p" => isJapanese ? date.Hour < 12 ? names.AMDesignator : names.PMDesignator : date.Hour < 12 ? "A" : "P",
                    ['y', ..] => t.Length > 2 ? date.Year.ToString("0000", Invariant) : (date.Year % 100).ToString("00", Invariant),
                    ['e', ..] => Padded(date.Year - first + 1),
                    "g" => era switch { "令和" => "R", "平成" => "H", "昭和" => "S", "大正" => "T", _ => "M" },
                    "gg" => era[..1],
                    ['g', ..] => era,
                    "aaa" => "日月火水木金土"[date.Weekday].ToString(),
                    "aaaa" => "日月火水木金土"[date.Weekday] + "曜日",
                    ['m', ..] when minutes => Padded(date.Minute),
                    "mmm" => isJapanese ? date.Month.ToString(Invariant) : Short(names.GetAbbreviatedMonthName(date.Month)),
                    "mmmmm" => names.GetMonthName(date.Month)[..1],
                    ['m', 'm', 'm', ..] => names.GetMonthName(date.Month),
                    ['m', ..] => Padded(date.Month),
                    "ddd" => Short(names.GetAbbreviatedDayName((DayOfWeek)date.Weekday)),
                    ['d', 'd', 'd', ..] => names.GetDayName((DayOfWeek)date.Weekday),
                    ['d', ..] => Padded(date.Day),
                    ['h', ..] => Padded(half ? (date.Hour + 11) % 12 + 1 : date.Hour),
                    ['s', ..] => Padded(date.Second),
                    _ => text,
                });
            }
            return result.ToString();

            // Excel writes German names without a point.
            string Short(string name) => names.GetMonthName(1) == "Januar" ? name.TrimEnd('.') : name;
        }

        /// <summary>The language a format asks for with a code such as [$-411], or null for English names.</summary>
        private static CultureInfo? Language(string section)
        {
            var code = Regex.Match(section, @"\[\$[^\]-]*-([0-9A-F]+)\]", RegexOptions.IgnoreCase).Groups[1].Value;
            if (!long.TryParse(code, NumberStyles.HexNumber, Invariant, out long id) || (id & 0xFFFF) is 0 or 0x409 or 0xF800 or 0xF400) return null;
            try
            {
                return CultureInfo.GetCultureInfo((int)(id & 0xFFFF));
            }
            catch (CultureNotFoundException)
            {
                return null;
            }
        }
    }
}
