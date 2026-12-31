using System.Drawing;
using System.Globalization;
using DocumentFormat.OpenXml;
using FrostNova.Core.ExcelWork.Internal.Calculation;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>What the conditional formats make of a cell.</summary>
    internal sealed record RuleEffect(CellStyle Style)
    {
        public (double From, double To, Color Color, bool IsPlain)? Bar { get; init; }
        public (string Set, int Index)? Icon { get; init; }
        public bool HidesValue { get; init; }
    }

    /// <summary>Finds out which conditional formats of a sheet apply to a cell.</summary>
    internal sealed class RuleEvaluator
    {
        private sealed class Rule
        {
            public required S.ConditionalFormattingRule Element { get; init; }
            public required List<CellArea> Areas { get; init; }
            // The values of all cells of the rule, for those that compare them.
            public List<object?>? Values;
            public List<double>? Numbers;
            public Dictionary<string, int>? Counts;
            public double[]? Limits;
            public bool? IsPlain;
        }

        private readonly SheetContext _sheet;
        private readonly Calculator _calculator;
        private readonly Action<string> _omit;
        private readonly List<Rule> _rules;

        public RuleEvaluator(SheetContext sheet, Calculator calculator, Action<string> omit)
        {
            (_sheet, _calculator, _omit) = (sheet, calculator, omit);
            _rules = sheet.Xml.Elements<S.ConditionalFormatting>()
                .Select(f => (areas: (f.SequenceOfReferences?.InnerText ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(CellArea.Parse).ToList(), f))
                .Where(f => f.areas.Count > 0)
                .SelectMany(f => f.f.Elements<S.ConditionalFormattingRule>().Select(r => new Rule { Element = r, Areas = f.areas }))
                .OrderBy(r => r.Element.Priority?.Value ?? int.MaxValue).ToList();
        }

        public bool HasRules => _rules.Count > 0;

        public RuleEffect Apply(int row, int column, CellStyle style)
        {
            var effect = new RuleEffect(style);
            var cell = new CellArea(row, column, row, column);
            // The first rule that says something about a property decides it.
            bool font = false, color = false, fill = false, format = false, left = false, right = false, top = false, bottom = false, line = false, strike = false;
            foreach (var rule in _rules)
            {
                if (!rule.Areas.Any(a => a.Contains(cell))) continue;
                var e = rule.Element;
                var type = e.Type?.InnerText;
                bool isMet;
                try
                {
                    if (type is "colorScale" or "dataBar" or "iconSet")
                    {
                        if (Value(row, column) is not double number) continue;
                        if (type == "colorScale" && !fill && Scale(rule, number) is { } shade) { effect = effect with { Style = effect.Style with { Background = shade } }; fill = true; }
                        if (type == "dataBar" && effect.Bar == null) effect = Bar(rule, number, effect);
                        if (type == "iconSet" && effect.Icon == null) effect = Icon(rule, number, effect);
                        if (e.StopIfTrue?.Value == true) break;
                        continue;
                    }
                    isMet = IsMet(rule, type, row, column);
                }
                catch (UnsupportedFormulaException x)
                {
                    _omit($"Conditional format of {string.Join(' ', rule.Areas)}: {x.Message}");
                    continue;
                }
                if (!isMet) continue;
                if (e.FormatId?.Value is { } id && _sheet.Book.Styles.DifferentialAt(id) is { } d)
                {
                    var s = effect.Style;
                    var styles = _sheet.Book.Styles;
                    if (d.Font is { } f)
                    {
                        if (!font && (f.Bold ?? (OpenXmlElement?)f.Italic) != null) { s = s with { IsBold = f.Bold == null ? s.IsBold : StyleStore.IsOn(f.Bold), IsItalic = f.Italic == null ? s.IsItalic : StyleStore.IsOn(f.Italic) }; font = true; }
                        if (!color && styles.Resolve(f.Color) is { } c) { s = s with { Foreground = c }; color = true; }
                        if (!line && f.Underline != null) { s = s with { Underline = StyleStore.UnderlineOf(f.Underline) }; line = true; }
                        if (!strike && f.Strike != null) { s = s with { IsStrikethrough = StyleStore.IsOn(f.Strike) }; strike = true; }
                    }
                    if (!fill && d.Fill != null) { s = s with { Background = styles.BackgroundOf(d.Fill, isRule: true) }; fill = true; }
                    if (!format && d.NumberingFormat?.FormatCode?.Value is { } code) { s = s with { Format = code }; format = true; }
                    BorderLine? Line(S.BorderPropertiesType? side, ref bool done)
                    {
                        if (done || side?.Style?.InnerText is not { } name || !Enum.TryParse<BorderStyle>(name, true, out var kind)) return null;
                        done = true;
                        return new BorderLine(kind, styles.Resolve(side.Color) ?? Color.Black);
                    }
                    s = s with
                    {
                        LeftBorder = Line(d.Border?.LeftBorder, ref left) ?? s.LeftBorder, RightBorder = Line(d.Border?.RightBorder, ref right) ?? s.RightBorder,
                        TopBorder = Line(d.Border?.TopBorder, ref top) ?? s.TopBorder, BottomBorder = Line(d.Border?.BottomBorder, ref bottom) ?? s.BottomBorder,
                    };
                    effect = effect with { Style = s };
                }
                if (e.StopIfTrue?.Value == true) break;
            }
            return effect;
        }

        #region conditions

        private object? Value(int row, int column) => _calculator.CellValue(_sheet, row, column, 0);

        private object? Formula(Rule rule, string text, int row, int column)
        {
            // The formula is written for the top left cell of all areas.
            int row1 = rule.Areas.Min(a => a.Row1), column1 = rule.Areas.Min(a => a.Column1);
            return _calculator.Evaluate(_sheet, FormulaRewriter.Translate(SharedStringStore.Decode(text), row - row1, column - column1), row, column);
        }

        private bool IsMet(Rule rule, string? type, int row, int column)
        {
            var e = rule.Element;
            var formulas = e.Elements<S.Formula>().Select(f => f.Text).ToList();
            object? value;
            switch (type)
            {
                case "expression" or "containsText" or "notContainsText" or "beginsWith" or "endsWith" or "containsBlanks" or "notContainsBlanks" or "containsErrors" or "notContainsErrors" or "timePeriod":
                    return formulas.Count > 0 && Values.Condition(Formula(rule, formulas[0], row, column)) is true;
                case "cellIs":
                {
                    value = Value(row, column);
                    if (value is ExcelError || formulas.Count == 0) return false;
                    var first = Formula(rule, formulas[0], row, column);
                    if (first is ExcelError) return false;
                    // A blank cell equals nothing but a blank.
                    if (value == null && first is not (null or 0d or "")) return e.Operator?.InnerText is "notEqual" || Values.Compare(0d, first) is var n && e.Operator?.InnerText switch { "lessThan" => n < 0, "lessThanOrEqual" => n <= 0, "greaterThan" => n > 0, "greaterThanOrEqual" => n >= 0, _ => false } && first is double;
                    int order = Values.Compare(value, first);
                    switch (e.Operator?.InnerText)
                    {
                        case "equal": return Values.AreEqual(value, first);
                        case "notEqual": return !Values.AreEqual(value, first);
                        case "greaterThan": return order > 0;
                        case "greaterThanOrEqual": return order >= 0;
                        case "lessThan": return order < 0;
                        case "lessThanOrEqual": return order <= 0;
                        case "between" or "notBetween":
                            var second = Formula(rule, formulas[1], row, column);
                            if (Values.Compare(first, second) > 0) (first, second) = (second, first);
                            return (Values.Compare(value, first) >= 0 && Values.Compare(value, second) <= 0) == (e.Operator.InnerText == "between");
                        default: return false;
                    }
                }
                case "duplicateValues" or "uniqueValues":
                    value = Value(row, column);
                    if (value is null or "") return false;
                    rule.Counts ??= AllValues(rule).Where(v => v is not (null or "")).GroupBy(KeyOf).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                    return rule.Counts.GetValueOrDefault(KeyOf(value)) > 1 == (type == "duplicateValues");
                case "top10":
                {
                    if (Value(row, column) is not double number) return false;
                    var numbers = Numbers(rule);
                    int rank = (int)(e.Rank?.Value ?? 10);
                    int count = Math.Clamp(e.Percent?.Value == true ? Math.Max(1, numbers.Count * rank / 100) : rank, 1, numbers.Count);
                    return e.Bottom?.Value == true ? number <= numbers[count - 1] : number >= numbers[^count];
                }
                case "aboveAverage":
                {
                    if (Value(row, column) is not double number) return false;
                    var numbers = Numbers(rule);
                    double average = numbers.Average();
                    bool isAbove = e.AboveAverage?.Value != false;
                    if (e.StdDev?.Value is { } deviations and > 0)
                    {
                        double spread = numbers.Count < 2 ? 0 : Math.Sqrt(numbers.Sum(n => (n - average) * (n - average)) / (numbers.Count - 1));
                        average += (isAbove ? 1 : -1) * deviations * spread;
                    }
                    return isAbove ? number > average || e.EqualAverage?.Value == true && number == average : number < average || e.EqualAverage?.Value == true && number == average;
                }
                default: throw new UnsupportedFormulaException($"the kind '{type}' is not supported.");
            }
        }

        private static string KeyOf(object? value) => value switch { double d => "n" + d.ToString("R", CultureInfo.InvariantCulture), string s => "s" + s, _ => "o" + value };

        private List<object?> AllValues(Rule rule)
            => rule.Values ??= rule.Areas.SelectMany(a => _sheet.CellsIn(a)).Select(c => Value(c.row, c.column)).ToList();

        private List<double> Numbers(Rule rule) => rule.Numbers ??= AllValues(rule).OfType<double>().Order().ToList();

        #endregion

        #region scales

        private double Limit(Rule rule, S.ConditionalFormatValueObject limit, bool isBar = false)
        {
            var numbers = Numbers(rule);
            double Given()
            {
                var text = limit.Val?.Value ?? "0";
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) return number;
                return Values.Number(Formula(rule, text, rule.Areas.Min(a => a.Row1), rule.Areas.Min(a => a.Column1))) is double d ? d : 0;
            }
            switch (limit.Type?.InnerText)
            {
                case "min": return numbers[0];
                case "max": return numbers[^1];
                case "percent": return numbers[0] + (numbers[^1] - numbers[0]) * Given() / 100;
                case "percentile":
                    double position = (numbers.Count - 1) * Given() / 100;
                    int index = Math.Clamp((int)position, 0, numbers.Count - 1);
                    return index + 1 < numbers.Count ? numbers[index] + (numbers[index + 1] - numbers[index]) * (position - index) : numbers[index];
                default: return Given();
            }
        }

        private Color? Scale(Rule rule, double number)
        {
            if (rule.Element.GetFirstChild<S.ColorScale>() is not { } scale) return null;
            rule.Limits ??= scale.Elements<S.ConditionalFormatValueObject>().Select(l => Limit(rule, l)).ToArray();
            var colors = scale.Elements<S.Color>().Select(c => _sheet.Book.Styles.Resolve(c) ?? Color.White).ToArray();
            var limits = rule.Limits;
            if (colors.Length != limits.Length || limits.Length < 2) return null;
            int i = 0;
            while (i < limits.Length - 2 && number > limits[i + 1]) i++;
            double share = limits[i + 1] > limits[i] ? Math.Clamp((number - limits[i]) / (limits[i + 1] - limits[i]), 0, 1) : number >= limits[i + 1] ? 1 : 0;
            int Mix(int a, int b) => (int)Math.Round(a + (b - a) * share);
            return Color.FromArgb(Mix(colors[i].R, colors[i + 1].R), Mix(colors[i].G, colors[i + 1].G), Mix(colors[i].B, colors[i + 1].B));
        }

        /// <summary>Whether a data bar has one color all along. Newer versions of Excel say so in a second rule elsewhere in the sheet.</summary>
        private bool IsPlain(S.ConditionalFormattingRule rule)
        {
            var id = rule.Descendants().FirstOrDefault(e => e.LocalName == "id")?.InnerText;
            var other = string.IsNullOrEmpty(id) ? null : _sheet.Xml.GetFirstChild<S.WorksheetExtensionList>()?.Descendants().FirstOrDefault(e => e.LocalName == "cfRule" && e.GetAttributes().Any(a => a.LocalName == "id" && a.Value == id));
            return other?.ChildElements.FirstOrDefault(e => e.LocalName == "dataBar")?.GetAttributes().Any(a => a is { LocalName: "gradient", Value: "0" or "false" }) == true;
        }

        private RuleEffect Bar(Rule rule, double number, RuleEffect effect)
        {
            if (rule.Element.GetFirstChild<S.DataBar>() is not { } bar) return effect;
            rule.Limits ??= bar.Elements<S.ConditionalFormatValueObject>().Select(l => Limit(rule, l)).ToArray();
            if (rule.Limits.Length < 2) return effect;
            double low = (bar.MinLength?.Value ?? 10) / 100.0, high = (bar.MaxLength?.Value ?? 90) / 100.0, range = rule.Limits[1] - rule.Limits[0];
            double share = range > 0 ? Math.Clamp((number - rule.Limits[0]) / range, 0, 1) : 0;
            return effect with { Bar = (0, low + (high - low) * share, _sheet.Book.Styles.Resolve(bar.GetFirstChild<S.Color>()) ?? Color.SteelBlue, rule.IsPlain ??= IsPlain(rule.Element)), HidesValue = effect.HidesValue || bar.ShowValue?.Value == false };
        }

        private RuleEffect Icon(Rule rule, double number, RuleEffect effect)
        {
            if (rule.Element.GetFirstChild<S.IconSet>() is not { } set) return effect;
            var steps = set.Elements<S.ConditionalFormatValueObject>().ToList();
            rule.Limits ??= steps.Select(l => Limit(rule, l)).ToArray();
            int index = 0;
            for (int i = 1; i < steps.Count; i++) if (steps[i].GreaterThanOrEqual?.Value == false ? number > rule.Limits[i] : number >= rule.Limits[i]) index = i;
            if (set.Reverse?.Value == true) index = steps.Count - 1 - index;
            return effect with { Icon = (set.IconSetValue?.InnerText ?? "3TrafficLights1", index), HidesValue = effect.HidesValue || set.ShowValue?.Value == false };
        }

        #endregion
    }
}
