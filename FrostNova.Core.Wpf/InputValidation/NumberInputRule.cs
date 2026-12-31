using System.Globalization;
using System.Text;

namespace FrostNova.Core.Wpf.InputValidation
{
    /// <summary>
    /// Validates and formats integer and decimal input. Contains no WPF dependency so that it can be unit tested.
    /// </summary>
    internal sealed class NumberInputRule
    {
        private readonly int _integerDigits;
        private readonly int _decimalDigits;
        private readonly bool _useSeparator;
        private readonly CultureInfo _culture;
        private readonly decimal? _minimum;
        private readonly decimal? _maximum;
        private readonly string? _format;

        /// <summary>
        /// Creates a rule. Pass 0 as <paramref name="decimalDigits"/> to accept integers only. A limit that is null
        /// does not apply. Without a <paramref name="format"/>, all decimal digits are shown.
        /// </summary>
        public NumberInputRule(int integerDigits, int decimalDigits, bool useSeparator, CultureInfo culture,
            decimal? minimum = null, decimal? maximum = null, string? format = null)
        {
            _integerDigits = Math.Max(0, integerDigits);
            _decimalDigits = Math.Max(0, decimalDigits);
            _useSeparator = useSeparator;
            _culture = culture;
            _minimum = minimum;
            _maximum = maximum;
            _format = string.IsNullOrEmpty(format) ? null : format;
        }

        /// <summary>
        /// Classifies the text. A number outside the limits is not invalid, because it may be on the way to one inside
        /// them. Only a minus sign is, when the minimum excludes negative numbers.
        /// </summary>
        public TextInputState Validate(string text)
        {
            var state = Analyze(text, out var invariant);
            return _minimum >= 0 && invariant.StartsWith('-') ? TextInputState.Invalid : state;
        }

        /// <summary>
        /// Gets the nearest limit for a complete value outside the limits. Returns false when there is nothing to change.
        /// </summary>
        public bool TryClamp(string text, out string clamped)
        {
            clamped = text;
            if (!TryParse(text, out var value))
                return false;

            var limited = value;
            if (limited > _maximum) limited = _maximum.Value;
            if (limited < _minimum) limited = _minimum.Value;
            if (limited == value)
                return false;

            clamped = Format(limited);
            return true;
        }

        /// <summary>Formats a complete value for display. Returns false when the text is not a complete value.</summary>
        public bool TryFormat(string text, out string formatted)
        {
            formatted = text;
            if (!TryParse(text, out var value))
                return false;

            formatted = Format(value);
            return true;
        }

        private bool TryParse(string text, out decimal value)
        {
            value = 0;
            return Analyze(text, out var invariant) == TextInputState.Complete
                   && decimal.TryParse(invariant, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                       CultureInfo.InvariantCulture, out value);
        }

        private string Format(decimal value) => value.ToString(_format ?? (_useSeparator ? "N" : "F") + _decimalDigits, _culture);

        /// <summary>
        /// Tells whether formatted numbers can be read as the same number. Otherwise the text shown could not be edited.
        /// </summary>
        public bool CanReadFormat()
        {
            const int precision = 28; // of decimal
            int integers = Math.Min(_integerDigits, precision / 2), decimals = Math.Min(_decimalDigits, precision / 2);
            decimal largest = decimal.Parse("0" + new string('9', integers), CultureInfo.InvariantCulture);
            decimal fraction = decimals == 0 ? 0 : decimal.Parse("0." + new string('1', decimals), CultureInfo.InvariantCulture);
            decimal[] samples = [0, Math.Min(1, largest), largest, largest + fraction, fraction];
            return samples.Concat(_minimum >= 0 ? [] : samples.Select(x => -x))
                .All(x => TryParse(Format(x), out var read) && read == x);
        }

        /// <summary>
        /// Checks the text and builds a culture independent representation of it.
        /// </summary>
        private TextInputState Analyze(string text, out string invariant)
        {
            invariant = string.Empty;
            if (string.IsNullOrEmpty(text))
                return TextInputState.Intermediate;

            var decimalSeparator = _culture.NumberFormat.NumberDecimalSeparator;
            var groupSeparator = _culture.NumberFormat.NumberGroupSeparator;
            var builder = new StringBuilder(text.Length);
            int index = 0;
            int integerCount = 0;
            int decimalCount = 0;
            bool inDecimalPart = false;

            if (text[0] is '-' or '\u2212')
            {
                builder.Append('-');
                index = 1;
            }

            while (index < text.Length)
            {
                char c = text[index];

                // Only ASCII digits are accepted because decimal parsing rejects other Unicode digits.
                if (char.IsAsciiDigit(c))
                {
                    if (inDecimalPart)
                        decimalCount++;
                    else
                        integerCount++;
                    builder.Append(c);
                    index++;
                }
                else if (!inDecimalPart && _decimalDigits > 0 && StartsWithAt(text, index, decimalSeparator))
                {
                    inDecimalPart = true;
                    builder.Append('.');
                    index += decimalSeparator.Length;
                }
                else if (_useSeparator && !inDecimalPart && integerCount > 0 && IsGroupSeparator(text, index, groupSeparator))
                {
                    index += Math.Max(1, groupSeparator.Length);
                }
                else
                {
                    return TextInputState.Invalid;
                }
            }

            if (integerCount > _integerDigits || decimalCount > _decimalDigits)
                return TextInputState.Invalid;

            invariant = builder.ToString();
            return integerCount + decimalCount > 0 ? TextInputState.Complete : TextInputState.Intermediate;
        }

        private static bool StartsWithAt(string text, int index, string value)
            => value.Length > 0 && string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

        /// <summary>Cultures grouping with a no-break space also accept a plain space, which is what users type.</summary>
        private static bool IsGroupSeparator(string text, int index, string separator)
            => StartsWithAt(text, index, separator)
               || (separator.Length == 1 && char.IsWhiteSpace(separator[0]) && text[index] == ' ');
    }
}
