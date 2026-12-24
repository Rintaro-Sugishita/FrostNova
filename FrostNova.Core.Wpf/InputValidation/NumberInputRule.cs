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

        /// <summary>
        /// Creates a rule. Pass 0 as <paramref name="decimalDigits"/> to accept integers only.
        /// </summary>
        public NumberInputRule(int integerDigits, int decimalDigits, bool useSeparator, CultureInfo culture)
        {
            _integerDigits = Math.Max(0, integerDigits);
            _decimalDigits = Math.Max(0, decimalDigits);
            _useSeparator = useSeparator;
            _culture = culture;
        }

        /// <summary>Classifies the text.</summary>
        public TextInputState Validate(string text) => Analyze(text, out _);

        /// <summary>Formats a complete value for display. Returns false when the text is not a complete value.</summary>
        public bool TryFormat(string text, out string formatted)
        {
            formatted = text;
            if (Analyze(text, out var invariant) != TextInputState.Complete)
                return false;

            if (!decimal.TryParse(invariant, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var value))
                return false;

            formatted = value.ToString((_useSeparator ? "N" : "F") + _decimalDigits, _culture);
            return true;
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
