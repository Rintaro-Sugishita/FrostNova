using System.Globalization;
using FrostNova.Core.Wpf.AttachedProperties;

namespace FrostNova.Core.Wpf.InputValidation
{
    /// <summary>
    /// Validates and formats date and time input. Contains no WPF dependency so that it can be unit tested.
    /// </summary>
    internal static class DateTimeInputRule
    {
        /// <summary>Gets the format used to display a committed value.</summary>
        public static string GetDisplayFormat(DateTimeFormatType type) => type switch
        {
            DateTimeFormatType.yyyyMMddHHmmss => "yyyy/MM/dd HH:mm:ss",
            DateTimeFormatType.yyyyMMddHHmm => "yyyy/MM/dd HH:mm",
            DateTimeFormatType.yyyyMMdd => "yyyy/MM/dd",
            DateTimeFormatType.yyyyMM => "yyyy/MM",
            DateTimeFormatType.MMdd => "MM/dd",
            // A lone "d" is the standard short date pattern. "%d" is the day of the month.
            DateTimeFormatType.d => "%d",
            DateTimeFormatType.HHmmss => "HH:mm:ss",
            DateTimeFormatType.HHmm => "HH:mm",
            DateTimeFormatType.mmss => "mm:ss",
            _ => string.Empty
        };

        /// <summary>
        /// Gets the formats accepted on commit. Single letter specifiers also accept two digits.
        /// </summary>
        public static string[] GetParseFormats(DateTimeFormatType type) => type switch
        {
            DateTimeFormatType.yyyyMMddHHmmss => ["yyyy/M/d H:m:s", "yyyy/M/d H:m", "yyyy/M/d"],
            DateTimeFormatType.yyyyMMddHHmm => ["yyyy/M/d H:m", "yyyy/M/d", "yyyy/M/d H:m:s"],
            DateTimeFormatType.yyyyMMdd => ["yyyy/M/d", "yyyy/M/d H:m:s", "yyyy/M/d H:m"],
            DateTimeFormatType.yyyyMM => ["yyyy/M", "yyyy/M/d", "yyyy/M/d H:m:s", "yyyy/M/d H:m"],
            DateTimeFormatType.MMdd => ["M/d", "yyyy/M/d", "yyyy/M/d H:m:s", "yyyy/M/d H:m"],
            DateTimeFormatType.d => ["%d"],
            DateTimeFormatType.HHmmss => ["H:m:s", "H:m"],
            DateTimeFormatType.HHmm => ["H:m", "H:m:s"],
            DateTimeFormatType.mmss => ["m:s"],
            _ => []
        };

        /// <summary>Classifies the text.</summary>
        public static TextInputState Validate(string text, DateTimeFormatType type)
        {
            if (string.IsNullOrEmpty(text))
                return TextInputState.Intermediate;

            if (type == DateTimeFormatType.None)
                return text.All(c => char.IsAsciiDigit(c) || c is '/' or ':' or ' ')
                    ? TextInputState.Complete
                    : TextInputState.Invalid;

            if (TryParse(text, type, out _))
                return TextInputState.Complete;

            return IsPrefix(text, GetDisplayFormat(type)) ? TextInputState.Intermediate : TextInputState.Invalid;
        }

        /// <summary>Formats a complete value for display. Returns false when the text is not a complete value.</summary>
        public static bool TryFormat(string text, DateTimeFormatType type, out string formatted)
        {
            formatted = text;
            if (type == DateTimeFormatType.None)
                return true;

            if (!TryParse(text, type, out var value))
                return false;

            formatted = Format(value, type);
            return true;
        }

        /// <summary>Formats a value independently of the calendar and separators of the current culture.</summary>
        public static string Format(DateTime value, DateTimeFormatType type)
        {
            var format = GetDisplayFormat(type);
            return format.Length == 0 ? string.Empty : value.ToString(format, CultureInfo.InvariantCulture);
        }

        private static bool TryParse(string text, DateTimeFormatType type, out DateTime value)
        {
            // Without a year the parser assumes the current one, which rejects 02/29 in common years.
            if (type == DateTimeFormatType.MMdd
                && DateTime.TryParseExact("2000/" + text, "yyyy/M/d", CultureInfo.InvariantCulture, DateTimeStyles.None, out value))
                return true;

            return DateTime.TryParseExact(text, GetParseFormats(type), CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        }

        /// <summary>
        /// Determines whether the text can grow into a value of the format, checking each field against its own range.
        /// </summary>
        private static bool IsPrefix(string text, string format)
        {
            int? year = null;
            int? month = null;
            int textIndex = 0;
            int formatIndex = 0;

            while (formatIndex < format.Length)
            {
                char specifier = format[formatIndex];
                if (specifier == '%')
                {
                    formatIndex++;
                    continue;
                }

                if (specifier is '/' or ':' or ' ')
                {
                    if (textIndex == text.Length)
                        return true;
                    if (text[textIndex] != specifier)
                        return false;
                    textIndex++;
                    formatIndex++;
                    continue;
                }

                while (formatIndex < format.Length && format[formatIndex] == specifier)
                    formatIndex++;

                int maxLength = specifier == 'y' ? 4 : 2;
                int start = textIndex;
                while (textIndex < text.Length && textIndex - start < maxLength && char.IsAsciiDigit(text[textIndex]))
                    textIndex++;

                int length = textIndex - start;
                bool isLast = textIndex == text.Length;
                if (length == 0)
                    return isLast;

                int value = int.Parse(text.AsSpan(start, length), NumberStyles.None, CultureInfo.InvariantCulture);
                bool canGrow = isLast && length < maxLength;
                if (!IsFieldValid(specifier, value, length, canGrow, year, month))
                    return false;

                if (specifier == 'y')
                    year = value;
                else if (specifier == 'M')
                    month = value;
            }

            return textIndex == text.Length;
        }

        private static bool IsFieldValid(char specifier, int value, int length, bool canGrow, int? year, int? month)
        {
            switch (specifier)
            {
                case 'y':
                    return canGrow || (length == 4 && value >= 1);
                case 'M':
                    return value <= 12 && (value >= 1 || canGrow);
                case 'd':
                    // Without a year, assume a leap year so that 02/29 can be typed.
                    int maxDay = month is int m ? DateTime.DaysInMonth(year ?? 2000, m) : 31;
                    return value <= maxDay && (value >= 1 || canGrow);
                case 'H':
                    return value <= 23;
                default:
                    return value <= 59;
            }
        }
    }
}
