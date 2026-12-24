using System.Globalization;
using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.InputValidation;

namespace FrostNova.Core.WpfTest
{
    /// <summary>
    /// Tests for the rules behind TextBoxInputLimitBehavior.
    /// </summary>
    public class TextInputRuleTests
    {
        private static readonly CultureInfo Japanese = CultureInfo.GetCultureInfo("ja-JP");

        /// <summary>Every step of typing a valid value must be accepted.</summary>
        [Theory]
        [InlineData("2026/01/05 00:00:09", DateTimeFormatType.yyyyMMddHHmmss)]
        [InlineData("2026/12/24 23:59", DateTimeFormatType.yyyyMMddHHmm)]
        [InlineData("2026/02/28", DateTimeFormatType.yyyyMMdd)]
        [InlineData("2024/02/29", DateTimeFormatType.yyyyMMdd)]
        [InlineData("2026/1/5", DateTimeFormatType.yyyyMMdd)]
        [InlineData("2026/01", DateTimeFormatType.yyyyMM)]
        [InlineData("12/25", DateTimeFormatType.MMdd)]
        [InlineData("02/29", DateTimeFormatType.MMdd)]
        [InlineData("31", DateTimeFormatType.d)]
        [InlineData("10:00:00", DateTimeFormatType.HHmmss)]
        [InlineData("23:59", DateTimeFormatType.HHmm)]
        [InlineData("12:30", DateTimeFormatType.HHmm)]
        [InlineData("59:59", DateTimeFormatType.mmss)]
        public void DateTime_CanBeTypedCharacterByCharacter(string text, DateTimeFormatType type)
        {
            for (int length = 1; length < text.Length; length++)
                Assert.NotEqual(TextInputState.Invalid, DateTimeInputRule.Validate(text[..length], type));
            Assert.Equal(TextInputState.Complete, DateTimeInputRule.Validate(text, type));
        }

        [Theory]
        [InlineData("99:10", DateTimeFormatType.HHmm)]
        [InlineData("24", DateTimeFormatType.HHmm)]
        [InlineData("12:60", DateTimeFormatType.HHmm)]
        [InlineData("13/", DateTimeFormatType.MMdd)]
        [InlineData("02/30", DateTimeFormatType.MMdd)]
        [InlineData("2026/00", DateTimeFormatType.yyyyMMdd)]
        [InlineData("2026/13", DateTimeFormatType.yyyyMMdd)]
        [InlineData("2026/02/29", DateTimeFormatType.yyyyMMdd)]
        [InlineData("2026//", DateTimeFormatType.yyyyMMdd)]
        [InlineData("0000", DateTimeFormatType.yyyyMMdd)]
        [InlineData("1:2:3", DateTimeFormatType.yyyyMMdd)]
        [InlineData("32", DateTimeFormatType.d)]
        [InlineData("12a", DateTimeFormatType.None)]
        public void DateTime_RejectsImpossibleText(string text, DateTimeFormatType type)
            => Assert.Equal(TextInputState.Invalid, DateTimeInputRule.Validate(text, type));

        [Theory]
        [InlineData("2026/", DateTimeFormatType.yyyyMMdd, null)]
        [InlineData("2026/1/5", DateTimeFormatType.yyyyMMdd, "2026/01/05")]
        [InlineData("2026/12/24 0:00:00", DateTimeFormatType.yyyyMMdd, "2026/12/24")]
        [InlineData("2026/1/5", DateTimeFormatType.yyyyMMddHHmm, "2026/01/05 00:00")]
        [InlineData("2/29", DateTimeFormatType.MMdd, "02/29")]
        [InlineData("5", DateTimeFormatType.d, "5")]
        [InlineData("9:5", DateTimeFormatType.HHmm, "09:05")]
        public void DateTime_FormatsOnlyCompleteValues(string text, DateTimeFormatType type, string? expected)
        {
            Assert.Equal(expected != null, DateTimeInputRule.TryFormat(text, type, out var formatted));
            Assert.Equal(expected ?? text, formatted);
        }

        [Theory]
        [InlineData("-", 5, 2, TextInputState.Intermediate)]
        [InlineData("-.", 5, 2, TextInputState.Intermediate)]
        [InlineData("1.", 5, 2, TextInputState.Complete)]
        [InlineData("-12.34", 5, 2, TextInputState.Complete)]
        [InlineData("12.345", 5, 2, TextInputState.Invalid)]
        [InlineData("123456", 5, 2, TextInputState.Invalid)]
        [InlineData("1.", 5, 0, TextInputState.Invalid)]
        [InlineData("1-2", 5, 2, TextInputState.Invalid)]
        [InlineData("12\n", 5, 0, TextInputState.Invalid)]
        [InlineData("\u0661\u0662", 5, 0, TextInputState.Invalid)]
        [InlineData("1,234", 5, 0, TextInputState.Invalid)]
        public void Number_IsClassified(string text, int integerDigits, int decimalDigits, object expected)
            => Assert.Equal((TextInputState)expected,
                new NumberInputRule(integerDigits, decimalDigits, false, Japanese).Validate(text));

        /// <summary>Formatted output must pass validation again, otherwise the behavior rolls it back.</summary>
        [Theory]
        [InlineData("ja-JP", "1234567.5", "1,234,567.50")]
        [InlineData("en-US", "-1234.5", "-1,234.50")]
        [InlineData("de-DE", "1234,5", "1.234,50")]
        public void Number_FormattedTextIsAcceptedAgain(string culture, string text, string expected)
        {
            var rule = new NumberInputRule(9, 2, true, CultureInfo.GetCultureInfo(culture));

            Assert.True(rule.TryFormat(text, out var formatted));
            Assert.Equal(expected, formatted);
            Assert.Equal(TextInputState.Complete, rule.Validate(formatted));
            Assert.True(rule.TryFormat(formatted, out var again));
            Assert.Equal(formatted, again);
        }

        [Theory]
        [InlineData("150", "10", "100", "100")]
        [InlineData("5", "10", "100", "10")]
        [InlineData("-5", "0", null, "0")]
        [InlineData("-50", "-10", null, "-10")]
        [InlineData("50", "10", "100", null)]
        [InlineData("100", "10", "100", null)]
        [InlineData("999999", null, null, null)]
        [InlineData("-", "0", "100", null)]
        [InlineData("", "10", "100", null)]
        public void Number_OutsideTheLimitsBecomesTheNearestOne(string text, string? minimum, string? maximum, string? expected)
        {
            var rule = new NumberInputRule(9, 0, false, Japanese, ToDecimal(minimum), ToDecimal(maximum));

            Assert.Equal(expected != null, rule.TryClamp(text, out var clamped));
            Assert.Equal(expected ?? text, clamped);
        }

        /// <summary>5 may become 50, but no text starting with a minus sign can reach a minimum of 0.</summary>
        [Theory]
        [InlineData("5", "10", TextInputState.Complete)]
        [InlineData("150", "10", TextInputState.Complete)]
        [InlineData("-", "0", TextInputState.Invalid)]
        [InlineData("-5", "0", TextInputState.Invalid)]
        [InlineData("-", "-10", TextInputState.Intermediate)]
        [InlineData("-", null, TextInputState.Intermediate)]
        public void Number_LimitsWhileTyping(string text, string? minimum, object expected)
            => Assert.Equal((TextInputState)expected,
                new NumberInputRule(9, 0, false, Japanese, ToDecimal(minimum), 100).Validate(text));

        private static decimal? ToDecimal(string? text)
            => text == null ? null : decimal.Parse(text, CultureInfo.InvariantCulture);

        [Fact]
        public void Number_FrenchSeparatorsAreAcceptedAgain()
        {
            var rule = new NumberInputRule(9, 2, true, CultureInfo.GetCultureInfo("fr-FR"));

            Assert.True(rule.TryFormat("1 234,5", out var formatted));
            Assert.Equal(TextInputState.Complete, rule.Validate(formatted));
        }

        [Theory]
        [InlineData(AllowedCharTypes.Digit, "a1\uFF12 \u3042", "12")]
        [InlineData(AllowedCharTypes.FullWidth, "\uFF11\u6F22", "\uFF11\u6F22")]
        [InlineData(AllowedCharTypes.AlphaNumeric, "Ab 1-", "Ab1")]
        [InlineData(AllowedCharTypes.HalfWidthSymbol, "a -/", " -/")]
        [InlineData(AllowedCharTypes.Hiragana, "\u3089\u30FC\u30E1", "\u3089\u30FC")]
        [InlineData(AllowedCharTypes.All, "a1 \t\r\n\u3042\uFF11", "a1 \t\r\n\u3042\uFF11")]
        public void Characters_AreFilteredByType(AllowedCharTypes types, string text, string expected)
            => Assert.Equal(expected, new CharacterInputRule(types, null, null, false, false).Filter(text));

        [Fact]
        public void Characters_LineBreaksFollowAcceptsReturn()
        {
            Assert.Equal("1\r\n2", new CharacterInputRule(AllowedCharTypes.Digit, null, null, true, false).Filter("1\r\n2"));
            Assert.Equal("12", new CharacterInputRule(AllowedCharTypes.Digit, null, null, false, false).Filter("1\r\n2"));
        }

        [Fact]
        public void Characters_DeniedTakesPrecedence()
            => Assert.Equal("1#", new CharacterInputRule(AllowedCharTypes.Digit, "#2", "2", false, false).Filter("12#a"));
    }
}
