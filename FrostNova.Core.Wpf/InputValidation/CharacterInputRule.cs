using System.Text;
using FrostNova.Core.Wpf.AttachedProperties;

namespace FrostNova.Core.Wpf.InputValidation
{
    /// <summary>
    /// Filters text by character type. Contains no WPF dependency so that it can be unit tested.
    /// </summary>
    internal sealed class CharacterInputRule
    {
        private readonly AllowedCharTypes _allowedTypes;
        private readonly string _allowedChars;
        private readonly string _deniedChars;
        private readonly bool _acceptsReturn;
        private readonly bool _acceptsTab;

        /// <summary>Creates a rule. Denied characters take precedence over allowed ones.</summary>
        public CharacterInputRule(AllowedCharTypes allowedTypes, string? allowedChars, string? deniedChars,
            bool acceptsReturn, bool acceptsTab)
        {
            _allowedTypes = allowedTypes;
            _allowedChars = allowedChars ?? string.Empty;
            _deniedChars = deniedChars ?? string.Empty;
            _acceptsReturn = acceptsReturn;
            _acceptsTab = acceptsTab;
        }

        /// <summary>
        /// Removes characters that are not allowed. A full-width ASCII character is replaced with its half-width
        /// form when only that form is allowed.
        /// </summary>
        public string Filter(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            var builder = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (IsAllowed(c))
                {
                    builder.Append(c);
                    continue;
                }

                char half = ToHalfWidth(c);
                if (half != c && !_deniedChars.Contains(c) && IsAllowed(half))
                    builder.Append(half);
            }

            return builder.ToString();
        }

        /// <summary>Converts full-width ASCII to half-width, one character to one, so that caret positions stay valid.</summary>
        public static string ToHalfWidth(string text)
            => string.IsNullOrEmpty(text) ? text : string.Concat(text.Select(ToHalfWidth));

        private static char ToHalfWidth(char c) => c switch
        {
            >= '\uFF01' and <= '\uFF5E' => (char)(c - 0xFEE0),
            '\u3000' => ' ',
            _ => c
        };

        private bool IsAllowed(char c)
        {
            if (_deniedChars.Contains(c))
                return false;
            if (_allowedChars.Contains(c))
                return true;

            return c switch
            {
                '\r' or '\n' => _acceptsReturn || Has(AllowedCharTypes.FullWidth),
                '\t' => _acceptsTab || Has(AllowedCharTypes.FullWidth),
                // FullWidth keeps accepting a plain space for compatibility.
                ' ' => Has(AllowedCharTypes.HalfWidthSymbol) || Has(AllowedCharTypes.FullWidth),
                >= '0' and <= '9' => Has(AllowedCharTypes.Digit),
                >= 'a' and <= 'z' => Has(AllowedCharTypes.LowerAlpha),
                >= 'A' and <= 'Z' => Has(AllowedCharTypes.UpperAlpha),
                > ' ' and < '\u007F' => Has(AllowedCharTypes.HalfWidthSymbol),
                >= '\uFF65' and <= '\uFF9F' => Has(AllowedCharTypes.HalfKana),
                // The prolonged sound mark is used with both kana types.
                '\u30FC' => Has(AllowedCharTypes.Hiragana) || Has(AllowedCharTypes.Katakana) || Has(AllowedCharTypes.FullWidth),
                >= '\u3040' and <= '\u309F' => Has(AllowedCharTypes.Hiragana),
                >= '\u30A0' and <= '\u30FF' => Has(AllowedCharTypes.Katakana),
                _ => Has(AllowedCharTypes.FullWidth)
            };
        }

        private bool Has(AllowedCharTypes type) => (_allowedTypes & type) == type;
    }
}
