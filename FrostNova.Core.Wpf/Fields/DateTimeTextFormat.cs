using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.InputValidation;

namespace FrostNova.Core.Wpf.Fields
{
    /// <summary>
    /// Shows dates and times in a format chosen by the developer, and reads what the user types for them.
    /// </summary>
    /// <remarks>
    /// The format has the letters of .NET: y, M, d, H, h, m, s, tt, ddd (day of the week) and g (Japanese era). Everything else is shown as
    /// it is, also / and :, which do not follow the region. The user need not type the literals: for "yyyy年M月d日", 2026/12/27, 2026-12-27
    /// and 20261227 are accepted as well.
    /// </remarks>
    public sealed class DateTimeTextFormat
    {
        private sealed record Part(char Letter, int Length);

        /// <summary>The parts of a date or time a text has. The others are null.</summary>
        private readonly record struct Values(int? Year, int? Month, int? Day, int? Hour, int? Minute, int? Second);

        private readonly string _pattern;
        private readonly string _relaxedPattern; // 0埋めの書式でも1桁を受け付ける
        private readonly Part[] _parts;
        private readonly Part[] _numbers;
        private CultureInfo? _culture, _cultureSource;

        /// <exception cref="ArgumentException">What is shown in this format could not be read again.</exception>
        public DateTimeTextFormat(string format)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(format);
            Format = format;
            (_pattern, _parts) = Parse(format);
            _numbers = [.. _parts.Where(x => "yHhms".Contains(x.Letter) || (x.Letter is 'M' or 'd' && x.Length <= 2))];
            _relaxedPattern = Regex.Replace(_pattern, "'[^']*'|MM+|dd+|HH|hh|mm|ss", x => x.Value.Length == 2 && x.Value[0] != '\'' ? x.Value[..1] : x.Value);
            if (FindProblem() is { } problem) throw new ArgumentException($"The date and time format '{format}' cannot be used. {problem}", nameof(format));
        }

        public string Format { get; }

        /// <summary>Whether the format has a whole date, which can be chosen in a calendar.</summary>
        public bool HasDate => Has('y') && Has('M') && Has('d');

        /// <summary>Whether the format has hours and minutes, which can be chosen in a list.</summary>
        public bool HasTime => (Has('H') || Has('h')) && Has('m');

        public bool HasSeconds => Has('s');

        /// <summary>Whether anything but digits and signs can be needed to type it, such as AM.</summary>
        public bool HasNames => _parts.Any(x => x.Letter is 't' or 'g' || (x.Letter == 'M' && x.Length > 2));

        private bool Has(char letter) => _parts.Any(x => x.Letter == letter && (letter != 'd' || x.Length <= 2));

        /// <summary>The kind of input limit that is the same as the format, or None.</summary>
        public DateTimeFormatType FindType()
            => Enum.GetValues<DateTimeFormatType>().FirstOrDefault(x => x != DateTimeFormatType.None && DateTimeInputRule.GetDisplayFormat(x) == Format);

        /// <summary>Makes the text of a <see cref="DateTime"/>, <see cref="TimeSpan"/>, text, or number where the format has a single part.</summary>
        public string ToText(object? value)
        {
            switch (value)
            {
                case null or "": return "";
                case int number: return number.ToString(new string('0', _numbers.Length == 1 ? _numbers[0].Length : 1), CultureInfo.InvariantCulture);
                // 1日以上の時間や負の時間は、時刻として書くと別の値に見えてしまう
                case TimeSpan time when time < TimeSpan.Zero || time.Days > 0: return time.ToString();
            }
            if (ToDateTime(value) is not { } date) return value.ToString() ?? "";
            try { return date.ToString(_pattern, GetCulture()); }
            catch (ArgumentOutOfRangeException) { return date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture); } // 明治より前の日付には元号がない
        }

        /// <summary>
        /// Reads a text. What the format lacks, such as the year of MM/dd, is taken from the current value, or from today. A month
        /// without a day becomes its first day.
        /// </summary>
        /// <param name="text">The text the user typed.</param>
        /// <param name="current">The value before.</param>
        /// <param name="type">The type to make: DateTime, TimeSpan, string or int. Null means that of the current value.</param>
        /// <param name="value">The value that was read.</param>
        public bool TryParse(string text, object? current, Type? type, out object? value)
        {
            value = null;
            if (Read(text) is not { } read) return false;
            type = type == null || type == typeof(object) ? current is string ? null : current?.GetType() : Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(int))
            {
                if (_numbers.Length != 1) return false;
                value = read.Year ?? read.Month ?? read.Day ?? read.Hour ?? read.Minute ?? read.Second;
                return true;
            }
            if (Combine(read, (current == null ? null : ToDateTime(current)) ?? DateTime.Today) is not { } result) return false;
            value = type == typeof(string) ? ToText(result) : type == typeof(TimeSpan) ? result.TimeOfDay : result;
            return true;
        }

        /// <summary>The date and time of a value, or null when it has none. What it lacks is taken from today.</summary>
        public DateTime? ToDateTime(object value) => value switch
        {
            DateTime date => date,
            TimeSpan time => DateTime.Today + new TimeSpan(time.Ticks % TimeSpan.TicksPerDay),
            string text => Read(text) is { } read ? Combine(read, DateTime.Today) : null,
            _ => null,
        };

        private static DateTime? Combine(Values read, DateTime before)
        {
            int year = read.Year ?? before.Year;
            int month = read.Month ?? (read.Year != null ? 1 : before.Month);
            int day = read.Day ?? (read.Year != null || read.Month != null ? 1 : before.Day);
            if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;

            var date = new DateTime(year, month, day);
            if (read.Hour == null && read.Minute == null && read.Second == null)
                return read.Day != null ? date + before.TimeOfDay : date;
            int hour = read.Hour ?? before.Hour, minute = read.Minute ?? (read.Hour != null ? 0 : before.Minute), second = read.Second ?? 0;
            return hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0 or > 59 ? null : date + new TimeSpan(hour, minute, second);
        }

        private Values? Read(string text)
        {
            text = text.Trim();
            if (text.Length == 0) return null;
            var culture = GetCulture();
            if (DateTime.TryParseExact(text, [_pattern, _relaxedPattern], culture, DateTimeStyles.None, out var exact)) return Pick(exact);

            string narrow = text.Normalize(NormalizationForm.FormKC);
            if (ReadNumbers(narrow, culture) is { } numbers) return numbers;
            // ファイルなどから読んだ、書式どおりでない値
            if (!Has('y') && !Has('M') && !Has('d') && TimeSpan.TryParse(narrow, CultureInfo.InvariantCulture, out var time) && narrow.Contains(':'))
                return time >= TimeSpan.Zero && time.Days == 0 ? Pick(DateTime.MinValue + time) : null;
            return Regex.IsMatch(narrow, @"^\d{4}\D") && DateTime.TryParse(narrow, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? Pick(date) : null;
        }

        private Values Pick(DateTime date) => new(
            Has('y') ? date.Year : null, Has('M') ? date.Month : null, Has('d') ? date.Day : null,
            Has('H') || Has('h') ? date.Hour : null, Has('m') ? date.Minute : null, Has('s') ? date.Second : null);

        /// <summary>Takes the numbers of the text in the order of the format, whatever is between them.</summary>
        private Values? ReadNumbers(string text, CultureInfo culture)
        {
            if (_parts.Any(x => x.Letter == 'M' && x.Length > 2)) return null; // 月の名前は数字だけでは読めない
            if (culture.DateTimeFormat.Calendar is JapaneseCalendar) text = text.Replace("元年", "1年");
            var found = Regex.Matches(text, @"\d+").Select(x => x.Value).ToList();
            int[] widths = [.. _numbers.Select(x => x.Letter == 'y' ? Math.Max(2, x.Length) : 2)];
            if (found.Count == 1 && widths.Length > 1 && found[0].Length == widths.Sum())
            {
                string digits = found[0];
                found = [.. widths.Select((width, i) => digits.Substring(widths.Take(i).Sum(), width))];
            }
            if (found.Count == _numbers.Length - 1 && found.Count > 1 && _numbers[^1].Letter == 's') found.Add("0"); // 秒は省ける
            if (found.Count != _numbers.Length || found.Any(x => x.Length > 4)) return null;

            var values = new Values();
            for (int i = 0; i < found.Count; i++)
            {
                int number = int.Parse(found[i], CultureInfo.InvariantCulture);
                switch (_numbers[i].Letter)
                {
                    case 'y': if (ToFullYear(number, text, culture) is not { } year) return null; values = values with { Year = year }; break;
                    case 'M': values = values with { Month = number }; break;
                    case 'd': values = values with { Day = number }; break;
                    case 'H': values = values with { Hour = number }; break;
                    case 'h': values = values with { Hour = ToFullHour(number, text, culture) }; break;
                    case 'm': values = values with { Minute = number }; break;
                    case 's': values = values with { Second = number }; break;
                }
            }
            return values;
        }

        private static int? ToFullYear(int year, string text, CultureInfo culture)
        {
            if (year >= 100) return year;
            if (culture.DateTimeFormat.Calendar is not JapaneseCalendar calendar) return culture.Calendar.ToFourDigitYear(year);
            // 元号は「令和」「令」「R」のどれでもよい。書かなければ今の元号とみなし、知らない文字なら読まない
            string name = Regex.Match(text, @"^[^\d]*").Value.Trim();
            int era = name.Length == 0 ? calendar.Eras[0]
                : calendar.Eras.FirstOrDefault(x => culture.DateTimeFormat.GetEraName(x) == name || culture.DateTimeFormat.GetAbbreviatedEraName(x) == name);
            if (era == 0 && name.Length == 1) era = "MTSHR".IndexOf(char.ToUpperInvariant(name[0])) + 1;
            if (era == 0 || year < 1) return null;
            // 元号の年は 1 年ずつ西暦と対応する。元年の年の途中から始まるので、その年の終わりで調べる
            int first = calendar.ToDateTime(1, 12, 31, 0, 0, 0, 0, era).Year;
            return first + year - 1;
        }

        private static int ToFullHour(int hour, string text, CultureInfo culture)
        {
            bool Has(string name) => name.Length > 0 && text.Contains(name, StringComparison.OrdinalIgnoreCase);
            if (hour > 12) return hour;
            if (Has(culture.DateTimeFormat.PMDesignator) || Has("PM")) return hour % 12 + 12;
            return Has(culture.DateTimeFormat.AMDesignator) || Has("AM") ? hour % 12 : hour;
        }

        /// <summary>The culture of the names of days, months and eras. The calendar is that of the format, not that of the region.</summary>
        private CultureInfo GetCulture()
        {
            var current = CultureInfo.CurrentCulture;
            if (_culture != null && _cultureSource == current) return _culture;
            CultureInfo culture = current;
            if (_parts.Any(x => x.Letter == 'g'))
            {
                culture = (CultureInfo)CultureInfo.GetCultureInfo("ja-JP").Clone();
                culture.DateTimeFormat.Calendar = new JapaneseCalendar();
            }
            else if (current.DateTimeFormat.Calendar is not GregorianCalendar)
            {
                culture = (CultureInfo)current.Clone();
                if (culture.OptionalCalendars.OfType<GregorianCalendar>().FirstOrDefault() is { } gregorian) culture.DateTimeFormat.Calendar = gregorian;
                else culture = CultureInfo.InvariantCulture;
            }
            (_culture, _cultureSource) = (culture, current);
            return culture;
        }

        /// <summary>Quotes everything that is not a letter of the format, so that nothing is replaced by the region.</summary>
        private static (string Pattern, Part[] Parts) Parse(string format)
        {
            var pattern = new StringBuilder();
            var parts = new List<Part>();
            for (int i = 0; i < format.Length;)
            {
                char c = format[i];
                int start = i;
                if (c is '\'' or '"')
                {
                    int end = format.IndexOf(c, i + 1);
                    if (end < 0) throw new ArgumentException($"The date and time format '{format}' lacks a closing quotation mark.", nameof(format));
                    foreach (char literal in format[(i + 1)..end]) pattern.Append('\\').Append(literal);
                    i = end + 1;
                }
                else if (c == '\\' && i + 1 < format.Length) { pattern.Append(c).Append(format[i + 1]); i += 2; }
                else if (c == '%') i++;
                else if (char.IsAsciiLetter(c))
                {
                    while (i < format.Length && format[i] == c) i++;
                    pattern.Append(c, i - start);
                    parts.Add(new Part(c, i - start));
                }
                else { pattern.Append('\\').Append(c); i++; }
            }
            // 1文字だけだと .NET の標準の書式とみなされる
            if (pattern.Length == 1) pattern.Insert(0, '%');
            return (pattern.ToString(), [.. parts]);
        }

        private string? FindProblem()
        {
            if (_parts.FirstOrDefault(x => !"yMdHhmstg".Contains(x.Letter)) is { } unknown) return $"The letter '{unknown.Letter}' is not supported. Put text in quotation marks.";
            if (_numbers.Length == 0) return "It has no date or time.";
            if (_numbers.GroupBy(x => char.ToLowerInvariant(x.Letter) + (x.Letter == 'M' ? "M" : "")).Any(x => x.Count() > 1)) return "It has the same part twice.";
            if (Has('h') && !_parts.Any(x => x.Letter == 't')) return "With h, tt is needed to tell the morning from the afternoon. Use H for 24 hours.";
            foreach (var sample in new[] { new DateTime(2026, 11, 23, 21, 34, 56), new DateTime(2027, 1, 2, 3, 4, 5) })
                if (Read(ToText(sample)) != Pick(sample)) return $"The text '{ToText(sample)}' cannot be read as the same date and time.";
            return null;
        }
    }
}
