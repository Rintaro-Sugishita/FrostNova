using System.Drawing;
using System.Globalization;
using DocumentFormat.OpenXml;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    public enum ComparisonOperator { Between, NotBetween, Equal, NotEqual, GreaterThan, LessThan, GreaterThanOrEqual, LessThanOrEqual }

    /// <summary>What happens when a value that breaks a rule is entered.</summary>
    public enum ValidationAction
    {
        /// <summary>The value is refused.</summary>
        Stop,
        /// <summary>The user is asked whether to keep it.</summary>
        Warning,
        /// <summary>The user is told.</summary>
        Information,
    }

    /// <summary>What a validation rule shows to the user.</summary>
    public sealed record ValidationMessage
    {
        public ValidationAction Action { get; init; }
        public string ErrorTitle { get; init; } = "";
        public string Error { get; init; } = "";
        /// <summary>Shown while the cell is selected.</summary>
        public string PromptTitle { get; init; } = "";
        public string Prompt { get; init; } = "";
        public bool AllowsBlank { get; init; } = true;
    }

    public enum IconSet
    {
        ThreeArrows, ThreeArrowsGray, ThreeFlags, ThreeTrafficLights, ThreeTrafficLightsWithFrame, ThreeSigns, ThreeSymbols, ThreeSymbolsWithoutCircle,
        FourArrows, FourArrowsGray, FourRedToBlack, FourRatings, FourTrafficLights, FiveArrows, FiveArrowsGray, FiveRatings, FiveQuarters,
    }

    /// <summary>What a conditional format changes; null keeps the cell's own format.</summary>
    public sealed record RuleStyle
    {
        public Color? Foreground { get; init; }
        public Color? Background { get; init; }
        public bool? IsBold { get; init; }
        public bool? IsItalic { get; init; }
        public bool? IsStrikethrough { get; init; }
        public UnderlineStyle? Underline { get; init; }
        public Color? BorderColor { get; init; }
        public string? Format { get; init; }
    }

    public partial class Range
    {
        #region validation

        /// <summary>Allow whole numbers only, compared with one or two limits.</summary>
        public void AddWholeNumberValidation(ComparisonOperator comparison, long value, long? value2 = null, ValidationMessage? message = null)
            => AddValidation(S.DataValidationValues.Whole, comparison, value.ToString(CultureInfo.InvariantCulture), value2?.ToString(CultureInfo.InvariantCulture), message);

        public void AddNumberValidation(ComparisonOperator comparison, double value, double? value2 = null, ValidationMessage? message = null)
            => AddValidation(S.DataValidationValues.Decimal, comparison, value.ToString(CultureInfo.InvariantCulture), value2?.ToString(CultureInfo.InvariantCulture), message);

        public void AddDateValidation(ComparisonOperator comparison, DateTime value, DateTime? value2 = null, ValidationMessage? message = null)
        {
            string Serial(DateTime date) => (date.ToOADate() - (_sheet.Book.Uses1904 ? 1462 : 0)).ToString(CultureInfo.InvariantCulture);
            AddValidation(S.DataValidationValues.Date, comparison, Serial(value), value2 is { } second ? Serial(second) : null, message);
        }

        public void AddTimeValidation(ComparisonOperator comparison, TimeOnly value, TimeOnly? value2 = null, ValidationMessage? message = null)
            => AddValidation(S.DataValidationValues.Time, comparison, value.ToTimeSpan().TotalDays.ToString(CultureInfo.InvariantCulture), value2?.ToTimeSpan().TotalDays.ToString(CultureInfo.InvariantCulture), message);

        public void AddTextLengthValidation(ComparisonOperator comparison, int value, int? value2 = null, ValidationMessage? message = null)
            => AddValidation(S.DataValidationValues.TextLength, comparison, value.ToString(CultureInfo.InvariantCulture), value2?.ToString(CultureInfo.InvariantCulture), message);

        /// <summary>Allow what makes a formula true. It is written for the first cell and moves along for the others.</summary>
        public void AddFormulaValidation(string formula, ValidationMessage? message = null)
            => AddValidation(S.DataValidationValues.Custom, ComparisonOperator.Between, StoredRule(formula), null, message);

        private void AddValidation(S.DataValidationValues type, ComparisonOperator comparison, string first, string? second, ValidationMessage? message)
        {
            bool isRange = comparison is ComparisonOperator.Between or ComparisonOperator.NotBetween;
            if (isRange && second == null && type != S.DataValidationValues.Custom) throw new ArgumentException("Two limits are needed for this comparison.", nameof(second));
            message ??= new ValidationMessage();
            static string? Checked(string text, int max, string name) => text.Length > max ? throw new ArgumentException($"{name} holds at most {max} characters.", nameof(message)) : text.Length == 0 ? null : text;
            var validation = new S.DataValidation(new S.Formula1(first))
            {
                Type = type,
                Operator = comparison == ComparisonOperator.Between ? null : ValidationOperator(comparison),
                AllowBlank = message.AllowsBlank ? true : null,
                ShowErrorMessage = true,
                ShowInputMessage = true,
                ErrorStyle = message.Action switch { ValidationAction.Warning => S.DataValidationErrorStyleValues.Warning, ValidationAction.Information => S.DataValidationErrorStyleValues.Information, _ => null },
                ErrorTitle = Checked(message.ErrorTitle, 32, "The title"),
                Error = Checked(message.Error, 255, "The message"),
                PromptTitle = Checked(message.PromptTitle, 32, "The title"),
                Prompt = Checked(message.Prompt, 255, "The message"),
            };
            if (isRange && second != null) validation.AppendChild(new S.Formula2(second));
            AddValidation(validation);
        }

        private static S.DataValidationOperatorValues ValidationOperator(ComparisonOperator comparison) => comparison switch
        {
            ComparisonOperator.NotBetween => S.DataValidationOperatorValues.NotBetween,
            ComparisonOperator.Equal => S.DataValidationOperatorValues.Equal,
            ComparisonOperator.NotEqual => S.DataValidationOperatorValues.NotEqual,
            ComparisonOperator.GreaterThan => S.DataValidationOperatorValues.GreaterThan,
            ComparisonOperator.LessThan => S.DataValidationOperatorValues.LessThan,
            ComparisonOperator.GreaterThanOrEqual => S.DataValidationOperatorValues.GreaterThanOrEqual,
            ComparisonOperator.LessThanOrEqual => S.DataValidationOperatorValues.LessThanOrEqual,
            _ => S.DataValidationOperatorValues.Between,
        };

        /// <summary>Remove the validation rules of the cells. Rules of neighboring cells stay.</summary>
        public void RemoveValidation()
        {
            if (_sheet.Xml.GetFirstChild<S.DataValidations>() is not { } all) return;
            RemoveValidation(all);
            if (all.HasChildren) all.Count = (uint)all.Elements<S.DataValidation>().Count(); else all.Remove();
        }

        #endregion

        /// <summary>A formula for a rule, checked and in its storage form.</summary>
        private static string StoredRule(string formula)
        {
            formula = formula.StartsWith('=') ? formula[1..] : formula;
            if (FormulaRewriter.FaultIn(formula) is { } fault) throw new ArgumentException($"Excel could not open a file with the formula '{formula}': {fault}.", nameof(formula));
            return FormulaRewriter.AddFunctionPrefixes(formula);
        }

        #region conditional formats

        /// <summary>Format the cells for which a formula is true. It is written for the first cell and moves along for the others.</summary>
        public void AddFormulaRule(string formula, RuleStyle style)
            => AddRule(new S.ConditionalFormattingRule(new S.Formula(StoredRule(formula))) { Type = S.ConditionalFormatValues.Expression }, style);

        /// <summary>Format the cells whose value compares to one or two others: numbers, dates, texts or formulas starting with "=".</summary>
        public void AddCompareRule(ComparisonOperator comparison, object value, RuleStyle style, object? value2 = null)
        {
            bool isRange = comparison is ComparisonOperator.Between or ComparisonOperator.NotBetween;
            if (isRange != (value2 != null)) throw new ArgumentException(isRange ? "Two values are needed for this comparison." : "Only Between and NotBetween take two values.", nameof(value2));
            var rule = new S.ConditionalFormattingRule(new S.Formula(Constant(value)))
            {
                Type = S.ConditionalFormatValues.CellIs,
                Operator = new EnumValue<S.ConditionalFormattingOperatorValues>(new S.ConditionalFormattingOperatorValues(char.ToLowerInvariant(comparison.ToString()[0]) + comparison.ToString()[1..])),
            };
            if (value2 != null) rule.AppendChild(new S.Formula(Constant(value2)));
            AddRule(rule, style);
        }

        private string Constant(object value) => value switch
        {
            string text when text.StartsWith('=') => StoredRule(text),
            string text => "\"" + text.Replace("\"", "\"\"") + "\"",
            bool b => b ? "TRUE" : "FALSE",
            DateTime date => (date.ToOADate() - (_sheet.Book.Uses1904 ? 1462 : 0)).ToString(CultureInfo.InvariantCulture),
            DateOnly date => Constant(date.ToDateTime(TimeOnly.MinValue)),
            TimeOnly time => time.ToTimeSpan().TotalDays.ToString(CultureInfo.InvariantCulture),
            TimeSpan time => time.TotalDays.ToString(CultureInfo.InvariantCulture),
            IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
            _ => throw new ArgumentException($"A value of type {value.GetType().Name} cannot be compared with cells.", nameof(value)),
        };

        /// <summary>Format the cells whose text contains another one, ignoring upper and lower case.</summary>
        public void AddTextRule(string text, RuleStyle style)
        {
            if (text.Length == 0) throw new ArgumentException("The text is empty.", nameof(text));
            AddRule(new S.ConditionalFormattingRule(new S.Formula($"NOT(ISERROR(SEARCH(\"{text.Replace("\"", "\"\"")}\",{FirstCell})))")) { Type = S.ConditionalFormatValues.ContainsText, Operator = S.ConditionalFormattingOperatorValues.ContainsText, Text = text }, style);
        }

        public void AddDuplicateRule(RuleStyle style) => AddRule(new S.ConditionalFormattingRule { Type = S.ConditionalFormatValues.DuplicateValues }, style);

        public void AddUniqueRule(RuleStyle style) => AddRule(new S.ConditionalFormattingRule { Type = S.ConditionalFormatValues.UniqueValues }, style);

        public void AddBlankRule(RuleStyle style) => AddRule(new S.ConditionalFormattingRule(new S.Formula($"LEN(TRIM({FirstCell}))=0")) { Type = S.ConditionalFormatValues.ContainsBlanks }, style);

        public void AddErrorRule(RuleStyle style) => AddRule(new S.ConditionalFormattingRule(new S.Formula($"ISERROR({FirstCell})")) { Type = S.ConditionalFormatValues.ContainsErrors }, style);

        /// <summary>Format the largest or smallest values, given as a number of cells or as a percentage of them.</summary>
        public void AddTopRule(int rank, RuleStyle style, bool isPercent = false, bool isBottom = false)
        {
            if (rank < 1 || rank > (isPercent ? 100 : 1000)) throw new ArgumentOutOfRangeException(nameof(rank), rank, "The rank must be from 1 to 1000, or to 100 for percentages.");
            AddRule(new S.ConditionalFormattingRule { Type = S.ConditionalFormatValues.Top10, Rank = (uint)rank, Percent = isPercent ? true : null, Bottom = isBottom ? true : null }, style);
        }

        public void AddAverageRule(RuleStyle style, bool isBelow = false)
            => AddRule(new S.ConditionalFormattingRule { Type = S.ConditionalFormatValues.AboveAverage, AboveAverage = isBelow ? false : null }, style);

        /// <summary>Color the cells by their value, from the smallest to the largest and, if given, with a color for the middle.</summary>
        public void AddColorScale(Color min, Color max, Color? middle = null)
        {
            var scale = new S.ColorScale(new S.ConditionalFormatValueObject { Type = S.ConditionalFormatValueObjectValues.Min });
            if (middle != null) scale.AppendChild(new S.ConditionalFormatValueObject { Type = S.ConditionalFormatValueObjectValues.Percentile, Val = "50" });
            scale.AppendChild(new S.ConditionalFormatValueObject { Type = S.ConditionalFormatValueObjectValues.Max });
            foreach (var color in new[] { min, middle, max }) if (color is { } c) scale.AppendChild(new S.Color { Rgb = StyleStore.Argb(c) });
            AddRule(new S.ConditionalFormattingRule(scale) { Type = S.ConditionalFormatValues.ColorScale }, null);
        }

        /// <summary>Show a bar in each cell. It runs from the smallest to the largest value unless limits are given.</summary>
        public void AddDataBar(Color color, double? min = null, double? max = null, bool showsValue = true)
        {
            static S.ConditionalFormatValueObject Limit(double? value, S.ConditionalFormatValueObjectValues otherwise)
                => value is { } v ? new() { Type = S.ConditionalFormatValueObjectValues.Number, Val = v.ToString(CultureInfo.InvariantCulture) } : new() { Type = otherwise };
            var bar = new S.DataBar(Limit(min, S.ConditionalFormatValueObjectValues.Min), Limit(max, S.ConditionalFormatValueObjectValues.Max), new S.Color { Rgb = StyleStore.Argb(color) });
            if (!showsValue) bar.ShowValue = false;
            AddRule(new S.ConditionalFormattingRule(bar) { Type = S.ConditionalFormatValues.DataBar }, null);
        }

        /// <summary>Show an icon in each cell, with equal shares of the range of values for each icon.</summary>
        public void AddIconSet(IconSet icons, bool isReversed = false, bool showsValue = true)
        {
            string name = icons.ToString();
            int count = name.StartsWith("Three") ? 3 : name.StartsWith("Four") ? 4 : 5;
            string style = count + name[(count == 3 ? 5 : 4)..] switch
            {
                "TrafficLights" => count == 3 ? "TrafficLights1" : "TrafficLights",
                "TrafficLightsWithFrame" => "TrafficLights2",
                "SymbolsWithoutCircle" => "Symbols2",
                "Ratings" => "Rating",
                var other => other,
            };
            var set = new S.IconSet { IconSetValue = new EnumValue<S.IconSetValues>(new S.IconSetValues(style)), Reverse = isReversed ? true : null, ShowValue = showsValue ? null : false };
            for (int i = 0; i < count; i++) set.AppendChild(new S.ConditionalFormatValueObject { Type = S.ConditionalFormatValueObjectValues.Percent, Val = Math.Round(100.0 * i / count).ToString(CultureInfo.InvariantCulture) });
            AddRule(new S.ConditionalFormattingRule(set) { Type = S.ConditionalFormatValues.IconSet }, null);
        }

        private string FirstCell => new CellArea(Row, Column, Row, Column).ToString();

        /// <summary>Add a rule before all others, as Excel does: the last one added wins.</summary>
        private void AddRule(S.ConditionalFormattingRule rule, RuleStyle? style)
        {
            var rules = _sheet.Xml.Descendants<S.ConditionalFormattingRule>().ToList();
            foreach (var other in rules) other.Priority = (other.Priority?.Value ?? 1) + 1;
            rule.Priority = 1;
            if (style != null) rule.FormatId = _sheet.Book.Styles.AddDifferential(DifferentialOf(style));
            var last = _sheet.Xml.Elements<S.ConditionalFormatting>().LastOrDefault();
            var element = new S.ConditionalFormatting(rule) { SequenceOfReferences = new ListValue<StringValue> { InnerText = Address } };
            if (last != null) last.InsertAfterSelf(element); else _sheet.AddElement(element);
        }

        private S.DifferentialFormat DifferentialOf(RuleStyle style)
        {
            var result = new S.DifferentialFormat();
            var font = new S.Font();
            if (style.IsBold is { } bold) font.AppendChild(new S.Bold { Val = bold ? null : false });
            if (style.IsItalic is { } italic) font.AppendChild(new S.Italic { Val = italic ? null : false });
            if (style.IsStrikethrough is { } strike) font.AppendChild(new S.Strike { Val = strike ? null : false });
            if (style.Underline is { } underline) font.AppendChild(new S.Underline { Val = underline switch { UnderlineStyle.None => S.UnderlineValues.None, UnderlineStyle.Double => S.UnderlineValues.Double, _ => S.UnderlineValues.Single } });
            if (style.Foreground is { } color) font.AppendChild(new S.Color { Rgb = StyleStore.Argb(color) });
            if (font.HasChildren) result.Font = font;
            if (style.Format is { } code) result.NumberingFormat = _sheet.Book.Styles.NumberFormat(code);
            if (style.Background is { } back) result.Fill = new S.Fill(new S.PatternFill(new S.BackgroundColor { Rgb = StyleStore.Argb(back) }));
            if (style.BorderColor is { } line)
            {
                T Side<T>() where T : S.BorderPropertiesType, new() => new() { Style = S.BorderStyleValues.Thin, Color = new S.Color { Rgb = StyleStore.Argb(line) } };
                result.Border = new S.Border(Side<S.LeftBorder>(), Side<S.RightBorder>(), Side<S.TopBorder>(), Side<S.BottomBorder>());
            }
            return result;
        }

        /// <summary>Remove the conditional formats of the cells. Those of neighboring cells stay.</summary>
        public void ClearConditionalFormats()
        {
            foreach (var format in _sheet.Xml.Elements<S.ConditionalFormatting>().ToList())
            {
                if (Without(format.SequenceOfReferences?.InnerText) is not { } rest) continue;
                if (rest.Length == 0) format.Remove(); else format.SequenceOfReferences = new ListValue<StringValue> { InnerText = rest };
            }
            // Newer kinds of rules are kept in an extension.
            foreach (var cells in _sheet.Xml.Descendants().Where(e => e.LocalName == "sqref" && e.Parent?.LocalName == "conditionalFormatting").ToList())
            {
                if (Without(cells.InnerText) is not { } rest) continue;
                if (rest.Length > 0) { ((OpenXmlLeafTextElement)cells).Text = rest; continue; }
                var element = cells.Parent!;
                while (element.Parent is { } parent and not S.Worksheet && element.NextSibling() == null && element.PreviousSibling() == null) element = parent;
                element.Remove();
            }
        }

        /// <summary>A list of cells without those of this range; null when they do not meet.</summary>
        private string? Without(string? cells)
        {
            var areas = (cells ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(CellArea.Parse).ToList();
            return areas.Any(a => a.Intersects(Area)) ? string.Join(' ', areas.SelectMany(a => a.Subtract(Area))) : null;
        }

        #endregion
    }
}
