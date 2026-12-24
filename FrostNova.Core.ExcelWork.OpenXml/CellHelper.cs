namespace FrostNova.Core.ExcelWork
{
    /// <summary>Value conversion shared by the typed getters.</summary>
    internal static class CellHelper
    {
        /// <summary>Convert a cell value to <typeparamref name="T"/>, or default when it cannot be converted.</summary>
        public static T? ConvertTo<T>(object? value)
        {
            if (value == null) return default;
            if (value is T typed) return typed;

            var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            try
            {
                if (target == typeof(string)) return (T)(object)Convert.ToString(value, System.Globalization.CultureInfo.CurrentCulture)!;
                return (T)Convert.ChangeType(value, target);
            }
            catch
            {
                return default;
            }
        }
    }
}
