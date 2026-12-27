using System.Collections;
using System.Globalization;
using System.Windows;
using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.InputValidation;

namespace FrostNova.Core.Wpf.Fields
{
    /// <summary>What a field holds, which decides the control it is edited with.</summary>
    public enum FieldKind
    {
        Text,
        Number,
        Date,
        Time,
        Choice,

        /// <summary>A date, a time, both, or a part of them, in the form of <see cref="FieldDefinition.DateTimeFormat"/>.</summary>
        DateTime,
    }

    /// <summary>One of the values of a <see cref="FieldKind.Choice"/> field.</summary>
    /// <param name="Value">The value. Its type must be that of the bound property.</param>
    /// <param name="Label">The text shown for the value.</param>
    public sealed record FieldChoice(object Value, string Label);

    /// <summary>
    /// How a field is entered and shown, wherever it appears. Make one with <see cref="Field"/> and change the rest using <c>with</c>.
    /// </summary>
    public sealed record FieldDefinition
    {
        public FieldKind Kind { get; init; }

        /// <summary>The name shown to the user, such as in column headers.</summary>
        public string? Header { get; init; }

        /// <summary>The width of the column in grids. Null fits it to the content.</summary>
        public double? ColumnWidth { get; init; }

        /// <summary>The alignment of texts and numbers. By default numbers are on the right.</summary>
        public TextAlignment? Alignment { get; init; }

        /// <summary>Whether a text or number has a button next to it, such as to choose the value in a dialog.</summary>
        public bool HasButton { get; init; }

        /// <summary>The largest number of characters of a text. 0 means no limit.</summary>
        public int MaxLength { get; init; }

        /// <summary>The kinds of characters a text can have.</summary>
        public AllowedCharTypes CharTypes { get; init; } = AllowedCharTypes.All;

        /// <summary>Characters a text can have in addition to <see cref="CharTypes"/>.</summary>
        public string? AllowedChars { get; init; }

        /// <summary>Characters a text can never have.</summary>
        public string? DeniedChars { get; init; }

        /// <summary>The largest number of digits before the decimal point.</summary>
        public int IntegerDigits { get; init; } = 9;

        /// <summary>The number of digits after the decimal point.</summary>
        public int DecimalDigits { get; init; }

        /// <summary>Whether the digits of a number are grouped, as in 1,234.</summary>
        public bool UseSeparator { get; init; }

        /// <summary>
        /// The format string of a number, such as <c>#,0.##</c> or <c>00000</c>. It can have digits and separators only, as it is also the
        /// text that is edited. By default all decimal digits are shown.
        /// </summary>
        public string? NumberFormat { get; init; }

        /// <summary>The smallest number. With 0 or more, a minus sign cannot be typed.</summary>
        public decimal? Minimum { get; init; }

        public decimal? Maximum { get; init; }

        /// <summary>Whether a time has seconds.</summary>
        public bool ShowSeconds { get; init; }

        /// <summary>The step of the minutes in the list of a time.</summary>
        public int MinuteStep { get; init; } = 5;

        /// <summary>The format of a <see cref="FieldKind.DateTime"/> field, as described at <see cref="DateTimeTextFormat"/>.</summary>
        public string? DateTimeFormat { get; init; }

        /// <summary>The items of a <see cref="FieldKind.Choice"/> field. Null when each screen gives them, such as after reading them from a database.</summary>
        public IEnumerable? Items { get; init; }

        /// <summary>The property of the items that has the value. Without it, the item itself is the value.</summary>
        public string ValuePath { get; init; } = "";

        /// <summary>The property of the items that is shown.</summary>
        public string DisplayPath { get; init; } = "";

        /// <summary>The alignment in effect.</summary>
        public TextAlignment EffectiveAlignment => Alignment ?? (Kind == FieldKind.Number ? TextAlignment.Right : TextAlignment.Left);

        /// <summary>The format string in effect, or null for anything but numbers.</summary>
        public string? EffectiveNumberFormat => Kind == FieldKind.Number ? NumberFormat ?? (UseSeparator ? "N" : "F") + DecimalDigits : null;

        /// <summary>
        /// Puts a text or number that was not typed, such as a pasted one, into the form typing would give it: characters that are not
        /// allowed are removed, and a number outside the limits becomes the nearest limit.
        /// </summary>
        /// <returns>False when the text is too long or not a number.</returns>
        public bool TryNormalize(string? text, CultureInfo culture, out string normalized)
        {
            normalized = text ?? "";
            if (normalized.Length == 0) return true;
            if (Kind == FieldKind.Text)
            {
                normalized = new CharacterInputRule(CharTypes, AllowedChars, DeniedChars, false, false).Filter(normalized);
                return MaxLength == 0 || normalized.Length <= MaxLength;
            }
            if (Kind != FieldKind.Number) return true;

            var rule = CreateNumberRule(culture);
            normalized = CharacterInputRule.ToHalfWidth(normalized).Trim();
            if (normalized.Length == 0) return true;
            return rule.TryClamp(normalized, out normalized) || rule.TryFormat(normalized, out normalized);
        }

        private NumberInputRule CreateNumberRule(CultureInfo culture)
            => new(IntegerDigits, DecimalDigits, UseSeparator, culture, Minimum, Maximum, NumberFormat);

        /// <summary>Tells what is wrong with the definition, or null.</summary>
        internal string? FindProblem()
        {
            if (MaxLength < 0) return $"{nameof(MaxLength)} must not be negative.";
            if (IntegerDigits < 0 || DecimalDigits < 0) return "The number of digits must not be negative.";
            if (Minimum > Maximum) return $"{nameof(Minimum)} is larger than {nameof(Maximum)}.";
            if (NumberFormat != null && !CreateNumberRule(CultureInfo.InvariantCulture).CanReadFormat())
                return $"{nameof(NumberFormat)} '{NumberFormat}' gives texts that cannot be read as the same number. "
                    + $"Use digits and separators only, and as many of them as {nameof(IntegerDigits)}, {nameof(DecimalDigits)} and {nameof(UseSeparator)} allow.";
            if (Kind == FieldKind.DateTime)
            {
                if (string.IsNullOrWhiteSpace(DateTimeFormat)) return $"{nameof(DateTimeFormat)} is missing.";
                try { _ = new DateTimeTextFormat(DateTimeFormat); }
                catch (ArgumentException ex) { return ex.Message; }
            }
            if (MinuteStep is < 1 or > 60) return $"{nameof(MinuteStep)} must be from 1 to 60.";
            if (Items is IReadOnlyCollection<FieldChoice> choices)
            {
                if (choices.Count == 0) return $"{nameof(Items)} is empty.";
                if (choices.Select(x => x.Value).Distinct().Count() != choices.Count) return $"{nameof(Items)} has the same value twice.";
            }
            if (HasButton && Kind is not (FieldKind.Text or FieldKind.Number)) return $"{nameof(HasButton)} is only for texts and numbers.";
            return null;
        }
    }

    /// <summary>Makes the usual definitions.</summary>
    public static class Field
    {
        /// <summary>A code of half-width letters and digits.</summary>
        public static FieldDefinition Code(int maxLength) => new() { MaxLength = maxLength, CharTypes = AllowedCharTypes.AlphaNumeric };

        /// <summary>A code of half-width digits. Leading zeros are kept.</summary>
        public static FieldDefinition DigitCode(int maxLength) => new() { MaxLength = maxLength, CharTypes = AllowedCharTypes.Digit };

        /// <summary>A text of any characters.</summary>
        public static FieldDefinition Text(int maxLength = 0) => new() { MaxLength = maxLength };

        /// <summary>A number with grouped digits.</summary>
        public static FieldDefinition Number(int integerDigits, int decimalDigits = 0)
            => new() { Kind = FieldKind.Number, IntegerDigits = integerDigits, DecimalDigits = decimalDigits, UseSeparator = true };

        /// <summary>A date in the form of the region, with a calendar. Use <see cref="DateTime(string)"/> for a form of your own.</summary>
        public static FieldDefinition Date() => new() { Kind = FieldKind.Date };

        /// <summary>A time as HH:mm, with a clock. Use <see cref="DateTime(string)"/> for a form of your own.</summary>
        public static FieldDefinition Time() => new() { Kind = FieldKind.Time };

        /// <summary>
        /// A date, a time, both, or a part of them, in any form, such as "yyyy年M月d日(ddd)", "gy/M/d" or "H時mm分". A whole date gets the
        /// calendar and hours with minutes get the clock. Parts the form does not have, such as the year of "MM/dd", stay as they are.
        /// </summary>
        public static FieldDefinition DateTime(string format) => new() { Kind = FieldKind.DateTime, DateTimeFormat = format };

        /// <summary>A date or time in one of the usual forms.</summary>
        public static FieldDefinition DateTime(DateTimeFormatType format) => format switch
        {
            DateTimeFormatType.HHmm => Time(),
            DateTimeFormatType.HHmmss => Time() with { ShowSeconds = true },
            _ => DateTime(DateTimeInputRule.GetDisplayFormat(format)),
        };

        /// <summary>One of the given values.</summary>
        public static FieldDefinition Choice(params (object Value, string Label)[] choices)
            => Choice(nameof(FieldChoice.Value), nameof(FieldChoice.Label), choices.Select(x => new FieldChoice(x.Value, x.Label)).ToArray());

        /// <summary>
        /// One of the items of a collection of any class. Leave out the items when they come from the screen, by <c>ItemsSource</c>.
        /// </summary>
        public static FieldDefinition Choice(string valuePath, string displayPath, IEnumerable? items = null)
            => new() { Kind = FieldKind.Choice, ValuePath = valuePath, DisplayPath = displayPath, Items = items };
    }
}
