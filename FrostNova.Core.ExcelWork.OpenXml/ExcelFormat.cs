using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>
    /// Translates the format strings of .NET, as used with ToString, into number formats of Excel. The two look alike but
    /// differ: "MM" is the month in .NET, while Excel tells months from minutes by what stands next to them.
    /// </summary>
    public static class ExcelFormat
    {
        /// <summary>
        /// The Excel format that shows a value the way <c>value.ToString(format, culture)</c> does.
        /// </summary>
        /// <typeparam name="T">The type whose format string it is: a number, DateTime, DateOnly, TimeOnly, DateTimeOffset or TimeSpan.</typeparam>
        /// <param name="format">A standard format such as "N2" or "d", or a custom one such as "yyyy/MM/dd HH:mm".</param>
        /// <param name="culture">Whose separators, names and symbols to use. By default those of the current culture, as with ToString.</param>
        /// <exception cref="FormatException">.NET does not accept the format.</exception>
        /// <exception cref="NotSupportedException">Excel has no way to show it.</exception>
        public static string FromDotNet<T>(string? format, CultureInfo? culture = null) => FromDotNet(typeof(T), format, culture);

        internal static string FromDotNet(Type type, string? format, CultureInfo? culture)
        {
            culture ??= CultureInfo.CurrentCulture;
            format ??= "";
            type = Nullable.GetUnderlyingType(type) ?? type;
            // .NET itself knows best what it accepts.
            if (Sample(type) is not { } sample) throw new NotSupportedException($"{type.Name} has no format strings that Excel could show.");
            sample.ToString(format, culture);
            if (type == typeof(TimeSpan)) return new DateTranslator(format, culture, type).Duration();
            if (sample is DateTime or DateOnly or TimeOnly or DateTimeOffset) return new DateTranslator(format, culture, type).Date();
            return Number(format, culture.NumberFormat);
        }

        private static IFormattable? Sample(Type type)
        {
            if (type.IsEnum) return null;
            if (type == typeof(DateTime)) return new DateTime(2001, 2, 3);
            if (type == typeof(DateOnly)) return new DateOnly(2001, 2, 3);
            if (type == typeof(TimeOnly)) return new TimeOnly(4, 5);
            if (type == typeof(DateTimeOffset)) return new DateTimeOffset(2001, 2, 3, 0, 0, 0, TimeSpan.Zero);
            if (type == typeof(TimeSpan)) return TimeSpan.Zero;
            return Type.GetTypeCode(type) is >= TypeCode.SByte and <= TypeCode.Decimal ? (IFormattable)Convert.ChangeType(1, type, CultureInfo.InvariantCulture) : null;
        }

        private static NotSupportedException Impossible(string format, string reason) => new($"Excel cannot show the .NET format '{format}': {reason}");

        #region numbers

        private static string Number(string format, NumberFormatInfo info)
        {
            if (format.Length == 0) return "General";
            if (!char.IsAsciiLetter(format[0]) || !format.AsSpan(1).ToString().All(char.IsAsciiDigit)) return CustomNumber(format, info);

            int? digits = format.Length > 1 ? int.Parse(format.AsSpan(1), CultureInfo.InvariantCulture) : null;
            string Digits(int count) => count == 0 ? "0" : "0." + new string('0', count);
            string Grouped(int[] sizes, int count) => sizes is [] or [0] ? Digits(count)
                : sizes is [3] or [3, 3] ? "#,##" + Digits(count)
                : throw Impossible(format, "it only groups digits by thousands.");
            if (digits > 30) throw Impossible(format, "it shows at most 30 decimals.");
            switch (char.ToUpperInvariant(format[0]))
            {
                case 'G' when digits is null or 0:
                case 'R':
                    return "General";
                case 'G': throw Impossible(format, "it has no significant digits; use a fixed number of decimals such as \"0.00\".");
                case 'D': return new string('0', Math.Max(1, digits ?? 1));
                case 'F': return Digits(digits ?? info.NumberDecimalDigits);
                case 'E' when format[0] == 'E': return Digits(digits ?? 6) + "E+000";
                case 'E': throw Impossible(format, "it writes exponents with a capital E.");
                case 'N':
                {
                    var n = Grouped(info.NumberGroupSizes, digits ?? info.NumberDecimalDigits);
                    return info.NumberNegativePattern switch { 0 => $"{n};({n})", 1 => n, 2 => $"{n};- {n}", 3 => $"{n};{n}-", _ => $"{n};{n} -" };
                }
                case 'P':
                {
                    var n = Grouped(info.PercentGroupSizes, digits ?? info.PercentDecimalDigits);
                    var positive = info.PercentPositivePattern switch { 0 => "n %", 1 => "n%", 2 => "%n", _ => "% n" };
                    var negative = info.PercentNegativePattern switch
                    {
                        0 => "-n %", 1 => "-n%", 2 => "-%n", 3 => "%-n", 4 => "%n-", 5 => "n-%", 6 => "n%-", 7 => "-% n", 8 => "n %-", 9 => "% n-", 10 => "% -n", _ => "n- %",
                    };
                    return Signed(positive, negative, n);
                }
                case 'C':
                {
                    var n = Grouped(info.CurrencyGroupSizes, digits ?? info.CurrencyDecimalDigits);
                    var positive = info.CurrencyPositivePattern switch { 0 => "$n", 1 => "n$", 2 => "$ n", _ => "n $" };
                    var negative = info.CurrencyNegativePattern switch
                    {
                        0 => "($n)", 1 => "-$n", 2 => "$-n", 3 => "$n-", 4 => "(n$)", 5 => "-n$", 6 => "n-$", 7 => "n$-", 8 => "-n $", 9 => "-$ n",
                        10 => "n $-", 11 => "$ n-", 12 => "$ -n", 13 => "n- $", 14 => "($ n)", 15 => "(n $)", _ => "$- n",
                    };
                    return Signed(positive.Replace("$", Quoted(info.CurrencySymbol)), negative.Replace("$", Quoted(info.CurrencySymbol)), n);
                }
                default: throw Impossible(format, "there is no such number format.");
            }

            // The digits go in last, so that no letter of a symbol is taken for them.
            static string Signed(string positive, string negative, string digits)
            {
                static string Put(string pattern, string digits)
                {
                    bool isQuoted = false;
                    var result = new StringBuilder();
                    foreach (char c in pattern)
                    {
                        if (c == '"') isQuoted = !isQuoted;
                        if (c == 'n' && !isQuoted) result.Append(digits); else result.Append(c);
                    }
                    return result.ToString();
                }
                return negative == "-" + positive ? Put(positive, digits) : Put(positive, digits) + ";" + Put(negative, digits);
            }
        }

        /// <summary>A format such as "#,##0.00;(#,##0.00)", whose placeholders mean the same but whose texts need quotation marks.</summary>
        private static string CustomNumber(string format, NumberFormatInfo info)
        {
            var sections = Sections(format).Select(s => Section(format, s, info)).ToList();
            var result = sections[0];
            // .NET uses the first section in place of an empty one; Excel would show nothing.
            if (sections.Count > 1) result += ";" + (sections[1].Length > 0 ? sections[1] : "-" + sections[0]);
            if (sections.Count > 2) result += ";" + (sections[2].Length > 0 ? sections[2] : sections[0]);
            return result;
        }

        private static List<string> Sections(string format)
        {
            var result = new List<string>();
            int start = 0;
            for (int i = 0; i < format.Length && result.Count < 3; i++)
            {
                if (format[i] == '\\') i++;
                else if (format[i] is '\'' or '"') i = End(format, i);
                else if (format[i] == ';') { result.Add(format[start..i]); start = i + 1; }
            }
            if (result.Count < 3) result.Add(format[start..]);
            return result;
        }

        /// <summary>The position of the closing quotation mark, or the end when it is missing.</summary>
        private static int End(string format, int start)
        {
            int end = format.IndexOf(format[start], start + 1);
            return end < 0 ? format.Length : end;
        }

        private static string Section(string format, string section, NumberFormatInfo info)
        {
            var result = new StringBuilder();
            var text = new StringBuilder();
            void Flush() { result.Append(Quoted(text.ToString())); text.Clear(); }
            static bool IsDigit(char c) => c is '0' or '#';
            int digits = 0;
            bool hasPoint = false;
            for (int i = 0; i < section.Length; i++)
            {
                char c = section[i];
                switch (c)
                {
                    case '0' or '#':
                        Flush();
                        result.Append(c);
                        digits++;
                        break;
                    case '.':
                        if (hasPoint) break; // further ones are ignored
                        Flush();
                        // Without a digit after it, .NET leaves the point out.
                        if (Regex.IsMatch(section[(i + 1)..], "[0#]")) result.Append('.');
                        hasPoint = true;
                        break;
                    case ',':
                        // Between digits it groups them, after the last one it divides by 1000, and elsewhere it means nothing.
                        if (digits == 0 || hasPoint) break;
                        var rest = section.AsSpan(i).TrimStart(',');
                        bool isLast = !Regex.IsMatch(rest.ToString().Split('.')[0], "[0#]");
                        if (text.Length > 0 || !isLast && !(rest.Length > 0 && IsDigit(rest[0]))) throw Impossible(format, "a comma has to stand directly between or after digits.");
                        if (isLast) result.Append(',');
                        else if (info.NumberGroupSizes is not ([3] or [3, 3])) throw Impossible(format, "it only groups digits by thousands.");
                        else if (result[^1] != ',') result.Append(',');
                        break;
                    case '%':
                        Flush();
                        result.Append('%');
                        break;
                    case '‰': throw Impossible(format, "it has no per mille.");
                    case 'E' or 'e' when Regex.Match(section[i..], "^[Ee]([+-]?)(0+)") is { Success: true } exponent:
                        if (c == 'e') throw Impossible(format, "it writes exponents with a capital E.");
                        Flush();
                        result.Append(exponent.Groups[1].Value == "+" ? "E+" : "E-").Append(exponent.Groups[2].Value);
                        i += exponent.Length - 1;
                        break;
                    case '\\':
                        if (++i < section.Length) text.Append(section[i]);
                        break;
                    case '\'' or '"':
                        int end = End(section, i);
                        text.Append(section, i + 1, end - i - 1);
                        i = end;
                        break;
                    default: text.Append(c); break;
                }
            }
            Flush();
            return result.ToString();
        }

        #endregion

        /// <summary>A text as part of an Excel format. Only marks that need no quotation marks go without.</summary>
        private static string Quoted(string text)
        {
            if (text.All(c => c is ' ' or '-' or '+' or '(' or ')' or '$')) return text;
            // Quotation marks cannot be escaped within quotation marks.
            return string.Join("\\\"", text.Split('"').Select(part => part.Length > 0 ? $"\"{part}\"" : ""));
        }

        /// <summary>Goes through a date or time format of .NET.</summary>
        private sealed class DateTranslator(string format, CultureInfo culture, Type type)
        {
            // The parts of the format: letters of Excel, or texts.
            private readonly List<(char kind, string code)> _parts = new();
            private readonly StringBuilder _text = new();
            private bool _needsLanguage;

            private DateTimeFormatInfo Info => culture.DateTimeFormat;

            private void Add(char kind, string code)
            {
                Flush();
                _parts.Add((kind, code));
            }

            private void Flush()
            {
                if (_text.Length == 0) return;
                var text = _text.ToString();
                _text.Clear();
                // After seconds a point would start their decimals.
                bool isPlain = text.All(c => c is ' ' or '-' or ',' or '/' or ':' or '.') && !(text.StartsWith('.') && _parts is [.., ('s', _)]);
                _parts.Add(('"', isPlain ? text : Quoted(text)));
            }

            public string Date()
            {
                var pattern = Pattern();
                bool has12Hours = false, has24Hours = false, hasMark = false;
                for (int i = 0; i < pattern.Length;)
                {
                    char c = pattern[i];
                    int length = 1;
                    while (i + length < pattern.Length && pattern[i + length] == c) length++;
                    switch (c)
                    {
                        case 'y' when Info.Calendar is JapaneseCalendar:
                            if (length > 2) throw Impossible(format, "years of an era have at most two digits.");
                            _needsLanguage = true;
                            Add('y', new string('e', length));
                            break;
                        case 'y':
                            if (Info.Calendar is not GregorianCalendar) throw Impossible(format, $"the calendar {Info.Calendar.GetType().Name} is not supported.");
                            if (length is 1 or > 4) throw Impossible(format, "it shows years with two or four digits.");
                            Add('y', length == 2 ? "yy" : "yyyy");
                            break;
                        case 'g':
                            if (Info.Calendar is not JapaneseCalendar) throw Impossible(format, "it knows only Japanese eras; use a culture with the JapaneseCalendar.");
                            _needsLanguage = true;
                            Add('g', "ggg");
                            break;
                        case 'M' when length <= 2: Add('M', new string('m', length)); break;
                        case 'M':
                            _needsLanguage = true;
                            // Excel shows only the number for the short name.
                            if (length == 3 && culture.TwoLetterISOLanguageName == "ja") { Add('M', "m"); _text.Append('月'); }
                            else Add('N', length == 3 ? "mmm" : "mmmm");
                            break;
                        case 'd':
                            _needsLanguage |= length > 2;
                            Add('d', new string('d', Math.Min(4, length)));
                            break;
                        case 'H': has24Hours = true; Add('h', new string('h', Math.Min(2, length))); break;
                        case 'h': has12Hours = true; Add('h', new string('h', Math.Min(2, length))); break;
                        case 'm': Add('m', new string('m', Math.Min(2, length))); break;
                        case 's': Add('s', new string('s', Math.Min(2, length))); break;
                        case 'f': Fraction(length); break;
                        case 't':
                            hasMark = _needsLanguage = true;
                            if (length == 1 && culture.TwoLetterISOLanguageName != "en" && !culture.Equals(CultureInfo.InvariantCulture)) throw Impossible(format, "it has the short form \"A/P\" only in English.");
                            Add('t', length == 1 ? "A/P" : "AM/PM");
                            break;
                        case 'F': throw Impossible(format, "it cannot leave out zeros at the end; use \"f\".");
                        case 'K' or 'z': throw Impossible(format, "cells have no time zone.");
                        case '/': length = 1; _text.Append(Info.DateSeparator); break;
                        case ':': length = 1; _text.Append(Info.TimeSeparator); break;
                        default: length = Literal(pattern, i); break;
                    }
                    i += length;
                }
                Flush();
                if (has12Hours && !hasMark) throw Impossible(format, "hours up to 12 need the mark for morning and afternoon, \"tt\". For hours up to 24 write \"HH\".");
                if (has24Hours && hasMark) throw Impossible(format, "with the mark for morning and afternoon it always counts hours up to 12.");
                return Result();
            }

            public string Duration()
            {
                if (format is "" or "c" or "t" or "T" or "g" or "G") throw Impossible(format, "its length would depend on the value. Write for example @\"hh\\:mm\\:ss\"; Excel's own \"[h]:mm:ss\" shows more than 24 hours.");
                for (int i = 0; i < format.Length;)
                {
                    char c = format[i];
                    int length = 1;
                    while (i + length < format.Length && format[i + length] == c) length++;
                    switch (c)
                    {
                        case 'd': throw Impossible(format, "it cannot count days. Its own \"[h]:mm:ss\" shows them as hours.");
                        case 'h' or 'm' or 's': Add(c, new string(c, length)); break;
                        case 'f': Fraction(length); break;
                        case 'F': throw Impossible(format, "it cannot leave out zeros at the end; use \"f\".");
                        default: length = Literal(format, i); break;
                    }
                    i += length;
                }
                Flush();
                return Result();
            }

            /// <summary>The custom format behind a standard one.</summary>
            private string Pattern()
            {
                var standard = format.Length > 0 ? format : type == typeof(DateOnly) ? "d" : type == typeof(TimeOnly) ? "t" : "G";
                if (standard.Length > 1) return standard;
                return standard[0] switch
                {
                    'd' => Info.ShortDatePattern,
                    'D' => Info.LongDatePattern,
                    't' => Info.ShortTimePattern,
                    'T' => Info.LongTimePattern,
                    'f' => Info.LongDatePattern + " " + Info.ShortTimePattern,
                    'F' => Info.FullDateTimePattern,
                    'g' => Info.ShortDatePattern + " " + Info.ShortTimePattern,
                    'G' => Info.ShortDatePattern + " " + Info.LongTimePattern,
                    'M' or 'm' => Info.MonthDayPattern,
                    'Y' or 'y' => Info.YearMonthPattern,
                    's' => "yyyy'-'MM'-'dd'T'HH':'mm':'ss",
                    'u' when type == typeof(DateTime) => "yyyy'-'MM'-'dd HH':'mm':'ss'Z'",
                    'o' or 'O' when type == typeof(DateOnly) => "yyyy'-'MM'-'dd",
                    'r' or 'R' when type == typeof(TimeOnly) => "HH':'mm':'ss",
                    'o' or 'O' => throw Impossible(format, "it shows at most milliseconds."),
                    _ => throw Impossible(format, "it depends on English names or a time zone. Write the format out."),
                };
            }

            private void Fraction(int length)
            {
                if (length > 3) throw Impossible(format, "it shows at most milliseconds.");
                if (_text.ToString() != "." || _parts is not [.., ('s', _)]) throw Impossible(format, "decimals have to follow the seconds and a point.");
                _text.Clear();
                Add('f', "." + new string('0', length));
            }

            /// <summary>Take over a text at a position, and return its length in the format.</summary>
            private int Literal(string pattern, int i)
            {
                switch (pattern[i])
                {
                    case '\\':
                        _text.Append(pattern[i + 1]);
                        return 2;
                    case '\'' or '"':
                        int length = 1;
                        for (; pattern[i + length] != pattern[i]; length++)
                        {
                            if (pattern[i + length] == '\\') length++;
                            _text.Append(pattern[i + length]);
                        }
                        return length + 1;
                    case '%': return 1;
                    default: _text.Append(pattern[i]); return 1;
                }
            }

            private string Result()
            {
                // Excel takes "m" for minutes after hours or before seconds, and for months elsewhere.
                var codes = _parts.Where(p => p.kind != '"').ToList();
                for (int i = 0; i < codes.Count; i++)
                {
                    if (codes[i].kind is not ('M' or 'm')) continue;
                    bool isMinute = i > 0 && codes[i - 1].kind == 'h' || i + 1 < codes.Count && codes[i + 1].kind == 's';
                    if (isMinute != (codes[i].kind == 'm')) throw Impossible(format, isMinute ? "a month next to hours or seconds would be taken for minutes." : "minutes without hours before or seconds after them would be taken for the month.");
                }
                var result = string.Concat(_parts.Select(p => p.code));
                if (!_needsLanguage) return result;
                int language = culture.Equals(CultureInfo.InvariantCulture) ? 0x409 : culture.LCID;
                if (language is 0x1000 or 0x1400) throw Impossible(format, $"it does not know the language '{culture.Name}'.");
                return $"[$-{language:X}]{result}";
            }
        }
    }
}
