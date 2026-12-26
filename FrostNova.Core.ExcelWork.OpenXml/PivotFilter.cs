namespace FrostNova.Core.ExcelWork
{
    /// <summary>What the number of <see cref="PivotFilter.Top"/> and <see cref="PivotFilter.Bottom"/> means.</summary>
    public enum PivotRank
    {
        /// <summary>That many items. Items with the same value as the last one are included.</summary>
        Items,
        /// <summary>As many items as are needed to reach this percentage of the total.</summary>
        Percent,
        /// <summary>As many items as are needed to reach this sum.</summary>
        Sum,
    }

    /// <summary>
    /// Leaves out items of a row or column field, depending on their values in the table or on their captions. The totals only
    /// include what is left. With several fields, each filter works on what the ones before it have left; rows come first.
    /// </summary>
    public sealed record PivotFilter
    {
        /// <summary>The name of the filter in the file, such as "count" or "captionBeginsWith".</summary>
        internal string Type { get; private init; } = "";
        internal bool IsBottom { get; init; }
        internal double Number { get; init; }
        internal double Number2 { get; init; }
        internal string Text { get; init; } = "";
        internal string Text2 { get; init; } = "";
        /// <summary>The value in the table to look at.</summary>
        internal string? By { get; init; }
        /// <summary>The place among the filters of all fields, for those read from a file.</summary>
        internal uint? Order { get; init; }
        /// <summary>That of a timeline.</summary>
        internal string? Name { get; init; }
        /// <summary>Compare dates without their time.</summary>
        internal bool UsesWholeDays { get; init; }

        private PivotFilter() { }

        internal bool IsByValue => Type is "count" or "percent" or "sum" || Type.StartsWith("value", StringComparison.Ordinal);
        internal bool IsByDate => Type.StartsWith("date", StringComparison.Ordinal);

        /// <summary>The comparison, for filters that have one.</summary>
        internal ComparisonOperator? Comparison => Type.StartsWith("date", StringComparison.Ordinal)
            ? Type[4..] switch { "OlderThan" => ComparisonOperator.LessThan, "OlderThanOrEqual" => ComparisonOperator.LessThanOrEqual, "NewerThan" => ComparisonOperator.GreaterThan, "NewerThanOrEqual" => ComparisonOperator.GreaterThanOrEqual, var rest => Parse(rest) }
            : IsByValue || Type.StartsWith("caption", StringComparison.Ordinal) ? Parse(Type.Replace("value", "").Replace("caption", "")) : null;

        private static ComparisonOperator? Parse(string name) => Enum.TryParse<ComparisonOperator>(name, out var found) ? found : null;

        internal static bool IsKnown(string type) => type is "count" or "percent" or "sum" || type.StartsWith("caption", StringComparison.Ordinal) || type.StartsWith("value", StringComparison.Ordinal) || new PivotFilter { Type = type }.Comparison != null;

        internal static PivotFilter Read(string type) => new() { Type = type };

        /// <summary>Keep the items with the largest values.</summary>
        /// <param name="amount">How many; see <paramref name="unit"/>.</param>
        /// <param name="by">The name, or the column, of one of the <see cref="PivotOptions.Values"/>; by default the first.</param>
        public static PivotFilter Top(double amount, PivotRank unit = PivotRank.Items, string? by = null) => Rank(amount, unit, by, false);

        /// <summary>Keep the items with the smallest values.</summary>
        /// <inheritdoc cref="Top"/>
        public static PivotFilter Bottom(double amount, PivotRank unit = PivotRank.Items, string? by = null) => Rank(amount, unit, by, true);

        private static PivotFilter Rank(double amount, PivotRank unit, string? by, bool isBottom)
        {
            if (double.IsNaN(amount) || unit != PivotRank.Sum && amount <= 0 || unit == PivotRank.Items && amount != Math.Floor(amount) || unit == PivotRank.Percent && amount > 100)
                throw new ArgumentOutOfRangeException(nameof(amount), amount, unit == PivotRank.Percent ? "The percentage must be above 0 and at most 100." : "The number of items must be a whole number above 0.");
            return new() { Type = unit switch { PivotRank.Percent => "percent", PivotRank.Sum => "sum", _ => "count" }, Number = amount, By = by, IsBottom = isBottom };
        }

        /// <summary>Keep the items whose value meets a condition. An empty value counts as 0.</summary>
        /// <param name="second">The upper limit for <see cref="ComparisonOperator.Between"/> and <see cref="ComparisonOperator.NotBetween"/>.</param>
        /// <param name="by">The name, or the column, of one of the <see cref="PivotOptions.Values"/>; by default the first.</param>
        public static PivotFilter ByValue(ComparisonOperator comparison, double value, double? second = null, string? by = null)
        {
            CheckSecond(comparison, second != null);
            return new() { Type = "value" + comparison, Number = value, Number2 = second ?? 0, By = by };
        }

        /// <summary>Keep the items whose caption meets a condition. Numbers are compared as numbers; upper and lower case are the same.</summary>
        /// <param name="second">The upper limit for <see cref="ComparisonOperator.Between"/> and <see cref="ComparisonOperator.NotBetween"/>.</param>
        public static PivotFilter ByLabel(ComparisonOperator comparison, string text, string? second = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(text);
            CheckSecond(comparison, second != null);
            if (comparison is ComparisonOperator.Equal or ComparisonOperator.NotEqual && text.AsSpan().IndexOfAny('*', '?', '~') >= 0)
                throw new ArgumentException($"For texts with * or ? use {nameof(LabelContains)}, {nameof(LabelBeginsWith)} or {nameof(LabelEndsWith)}.", nameof(text));
            return new() { Type = "caption" + comparison, Text = text, Text2 = second ?? "" };
        }

        /// <summary>Keep the items with this text in their caption. * stands for any text and ? for any character.</summary>
        /// <param name="negate">Leave them out instead.</param>
        public static PivotFilter LabelContains(string text, bool negate = false) => Pattern("Contains", text, negate);
        /// <summary>Keep the items whose caption begins with this text. * stands for any text and ? for any character.</summary>
        /// <inheritdoc cref="LabelContains"/>
        public static PivotFilter LabelBeginsWith(string text, bool negate = false) => Pattern("BeginsWith", text, negate);
        /// <summary>Keep the items whose caption ends with this text. * stands for any text and ? for any character.</summary>
        /// <inheritdoc cref="LabelContains"/>
        public static PivotFilter LabelEndsWith(string text, bool negate = false) => Pattern("EndsWith", text, negate);

        private static PivotFilter Pattern(string kind, string text, bool negate)
        {
            ArgumentException.ThrowIfNullOrEmpty(text);
            return new() { Type = $"caption{(negate ? "Not" : "")}{kind}", Text = text };
        }

        /// <summary>Keep the dates that meet a condition. Times of the day do not matter.</summary>
        /// <param name="second">The last day for <see cref="ComparisonOperator.Between"/> and <see cref="ComparisonOperator.NotBetween"/>.</param>
        public static PivotFilter ByDate(ComparisonOperator comparison, DateTime date, DateTime? second = null)
        {
            CheckSecond(comparison, second != null);
            var name = comparison switch { ComparisonOperator.LessThan => "OlderThan", ComparisonOperator.LessThanOrEqual => "OlderThanOrEqual", ComparisonOperator.GreaterThan => "NewerThan", ComparisonOperator.GreaterThanOrEqual => "NewerThanOrEqual", _ => comparison.ToString() };
            return new() { Type = "date" + name, Number = date.Date.ToOADate(), Number2 = second?.Date.ToOADate() ?? 0, UsesWholeDays = true };
        }

        private static void CheckSecond(ComparisonOperator comparison, bool isGiven)
        {
            if (comparison is ComparisonOperator.Between or ComparisonOperator.NotBetween != isGiven)
                throw new ArgumentException(isGiven ? $"{comparison} takes only one limit." : $"{comparison} needs two limits.", "second");
        }

        internal static bool Compare(ComparisonOperator comparison, Func<int, int> to) => comparison switch
        {
            ComparisonOperator.Equal => to(0) == 0, ComparisonOperator.NotEqual => to(0) != 0, ComparisonOperator.GreaterThan => to(0) > 0, ComparisonOperator.GreaterThanOrEqual => to(0) >= 0,
            ComparisonOperator.LessThan => to(0) < 0, ComparisonOperator.LessThanOrEqual => to(0) <= 0, ComparisonOperator.Between => to(0) >= 0 && to(1) <= 0, _ => to(0) < 0 || to(1) > 0,
        };
    }
}
