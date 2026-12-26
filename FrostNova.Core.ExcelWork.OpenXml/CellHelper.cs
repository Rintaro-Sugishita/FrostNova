namespace FrostNova.Core.ExcelWork
{
    /// <summary>Value conversion shared by the typed getters.</summary>
    internal static class CellHelper
    {
        public static bool IsDateOrTime(Type type)
            => type == typeof(DateTime) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan) || type == typeof(DateTimeOffset);

        /// <summary>
        /// Convert the number behind a date or time (days, with the time as fraction), rounded to the millisecond as
        /// Excel shows it. Null when the type cannot hold it.
        /// </summary>
        public static object? FromSerial(double serial, Type type, bool uses1904)
        {
            const double day = 86400000;
            if (!(Math.Abs(serial) < 1e7)) return null;
            double time = Math.Round(serial * day);
            // A duration does not depend on where the calendar starts.
            if (type == typeof(TimeSpan)) return new TimeSpan((long)time * TimeSpan.TicksPerMillisecond);
            if (uses1904) time += 1462 * day;
            if (time is < 0 or >= 2958466 * day) return null;
            var date = new DateTime(1899, 12, 30).AddTicks((long)time * TimeSpan.TicksPerMillisecond);
            if (type == typeof(DateOnly)) return DateOnly.FromDateTime(date);
            if (type == typeof(TimeOnly)) return TimeOnly.FromDateTime(date);
            if (type == typeof(DateTimeOffset)) return new DateTimeOffset(date);
            return date;
        }

        private static object ParseText(string text, Type type)
        {
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            if (type == typeof(DateOnly)) return DateOnly.Parse(text, culture);
            if (type == typeof(TimeOnly)) return TimeOnly.Parse(text, culture);
            if (type == typeof(TimeSpan)) return TimeSpan.Parse(text, culture);
            return DateTimeOffset.Parse(text, culture);
        }

        /// <summary>The date and time a number stands for, or the number itself when it is outside the calendar.</summary>
        public static object DateOf(double number, bool uses1904)
        {
            double serial = number + (uses1904 ? 1462 : 0);
            return serial is >= 0 and < 2958466 ? DateTime.FromOADate(serial) : number;
        }

        /// <summary>
        /// Convert what a cell shows, or the number behind it, which is more exact for dates and times and does not depend
        /// on the format of the cell. Null when it cannot be converted.
        /// </summary>
        public static object? Convert(object? value, double? number, Type type, bool uses1904)
        {
            var target = Nullable.GetUnderlyingType(type) ?? type;
            if (value is double or DateTime && number is { } n)
            {
                if (IsDateOrTime(target)) return FromSerial(n, target, uses1904);
                if (value is DateTime && target.IsPrimitive || target == typeof(decimal)) value = n;
            }
            return Convert(value, target);
        }

        /// <summary>Convert a cell value to <typeparamref name="T"/>, or default when it cannot be converted.</summary>
        public static T? ConvertTo<T>(object? value) => Convert(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T)) is T result ? result : default;

        private static object? Convert(object? value, Type target)
        {
            if (value == null || target.IsInstanceOfType(value)) return value;
            if (value is double or DateTime && IsDateOrTime(target)) return FromSerial(value is DateTime d ? d.ToOADate() : (double)value, target, false);
            if (value is DateTime date && target != typeof(string)) value = date.ToOADate();
            try
            {
                if (value is string text && target != typeof(DateTime) && IsDateOrTime(target)) return ParseText(text, target);
                if (target == typeof(string)) return System.Convert.ToString(value, System.Globalization.CultureInfo.CurrentCulture);
                if (target.IsEnum) return value is string name ? Enum.Parse(target, name, ignoreCase: true) : Enum.ToObject(target, System.Convert.ToInt64(value));
                if (target == typeof(Guid)) return Guid.Parse((string)value);
                return System.Convert.ChangeType(value, target);
            }
            catch
            {
                return null;
            }
        }
    }
}
