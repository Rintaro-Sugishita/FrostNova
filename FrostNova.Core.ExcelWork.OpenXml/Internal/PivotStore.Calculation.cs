using System.Text;
using FrostNova.Core.ExcelWork.Internal.Calculation;
using FormulaNode = FrostNova.Core.ExcelWork.Internal.Calculation.Node;

namespace FrostNova.Core.ExcelWork.Internal
{
    internal static partial class PivotStore
    {
        /// <summary>A calculated field. Its formula works on the sums of columns, not on single rows of the source.</summary>
        private sealed class Calculation
        {
            /// <summary>Stands for the field where a column of the source would.</summary>
            public required Column Field { get; init; }
            /// <summary>The formula as stored in the file.</summary>
            public string Text { get; private set; } = "";
            private FormulaNode? _formula;
            private readonly List<(string name, Column? column, Calculation? calculation)> _names = [];

            /// <summary>The columns whose sums the formula needs, also by way of other fields.</summary>
            public IEnumerable<Column> Columns => _names.SelectMany(n => n.column != null ? [n.column] : n.calculation!.Columns);

            public static List<Calculation> Read(IReadOnlyList<PivotCalculatedField> fields, List<Column> columns)
            {
                var all = fields.Select(f => new Calculation { Field = new Column(f.Name) }).ToList();
                foreach (var group in all.Select(c => c.Field.Name).Concat(columns.Select(c => c.Name)).GroupBy(n => n, StringComparer.OrdinalIgnoreCase))
                    if (group.Count() > 1) throw new ArgumentException($"The name '{group.Key}' is used by more than one field.");
                for (int i = 0; i < all.Count; i++) all[i].Parse(fields[i].Formula, columns, all);
                var state = new Dictionary<Calculation, bool>();
                void Visit(Calculation c)
                {
                    if (state.TryGetValue(c, out bool isDone))
                    {
                        if (!isDone) throw new ArgumentException($"The calculated field '{c.Field.Name}' refers to itself.");
                        return;
                    }
                    state[c] = false;
                    foreach (var name in c._names) if (name.calculation != null) Visit(name.calculation);
                    state[c] = true;
                }
                all.ForEach(Visit);
                return all;
            }

            private void Parse(string formula, List<Column> columns, List<Calculation> calculations)
            {
                (_formula, Text) = Translate($"calculated field '{Field.Name}'", formula, (name, _) =>
                {
                    var column = columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
                    var calculation = column != null ? null : calculations.FirstOrDefault(c => string.Equals(c.Field.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (column == null && calculation == null) return $"the source has no column '{name}'.";
                    int known = _names.FindIndex(n => n.column == column && n.calculation == calculation);
                    if (known < 0)
                    {
                        known = _names.Count;
                        _names.Add(($"_field.{known}", column, calculation));
                    }
                    var official = column?.Name ?? calculation!.Field.Name;
                    return (_names[known].name, IsAddress(official) ? Quoted(official) : QuotedIfNeeded(official));
                }, null);
            }

            private static string Quoted(string name) => $"'{name.Replace("'", "''")}'";

            /// <summary>Excel quotes names that could be read as something else.</summary>
            private static string QuotedIfNeeded(string name)
                => (char.IsLetter(name[0]) || name[0] == '_') && name.All(IsWord) && name.ToUpperInvariant() is not ("TRUE" or "FALSE") ? name : Quoted(name);

            /// <summary>What a name in a formula stands for: the name to calculate with and the one to store, or why it cannot be used.</summary>
            private readonly record struct Meaning(string Inner, string Stored, string? Reason)
            {
                public static implicit operator Meaning((string inner, string stored) names) => new(names.inner, names.stored, null);
                public static implicit operator Meaning(string reason) => new("", "", reason);
            }

            /// <param name="refer">Gets a name and whether it was quoted.</param>
            /// <param name="field">The field whose items are named, which may stand before them as in Region[East], or null when columns are named.</param>
            private static (FormulaNode formula, string stored) Translate(string what, string formula, Func<string, bool, Meaning> refer, string? field)
            {
                ArgumentException Wrong(string reason) => new($"The formula of the {what} cannot be used: {reason}");
                var source = formula.TrimStart();
                if (source.StartsWith('=')) source = source[1..];
                var (inner, stored) = (new StringBuilder(), new StringBuilder());

                int Closing(int start)
                {
                    char c = source[start];
                    int end = start + 1;
                    while (end < source.Length && (source[end] != c || end + 1 < source.Length && source[end + 1] == c)) end += source[end] == c ? 2 : 1;
                    return end < source.Length ? end : throw Wrong($"a {c} is missing.");
                }
                // Append a name that ends before a place, and return the place after it.
                int Refer(string name, bool isQuoted, int next)
                {
                    if (field != null && next < source.Length && source[next] == '[')
                    {
                        if (!string.Equals(name, field, StringComparison.OrdinalIgnoreCase)) throw Wrong($"it may only use items of the field '{field}'.");
                        next++;
                        while (next < source.Length && source[next] == ' ') next++;
                        isQuoted = next < source.Length && source[next] == '\'';
                        int end = isQuoted ? Closing(next) : source.IndexOf(']', next);
                        if (end < 0) throw Wrong("a ] is missing.");
                        name = isQuoted ? source[(next + 1)..end].Replace("''", "'") : source[next..end].Trim();
                        next = isQuoted ? source.IndexOf(']', end) + 1 : end + 1;
                        if (next == 0) throw Wrong("a ] is missing.");
                        if (!isQuoted && name.TrimStart('+', '-').All(char.IsDigit)) throw Wrong("items must be given by their captions, not by their places.");
                    }
                    var meaning = refer(name, isQuoted);
                    if (meaning.Reason != null) throw Wrong(meaning.Reason);
                    inner.Append(meaning.Inner);
                    stored.Append(meaning.Stored);
                    return next;
                }

                for (int i = 0; i < source.Length;)
                {
                    char c = source[i];
                    if (c is '"' or '\'')
                    {
                        int end = Closing(i);
                        if (c == '\'') i = Refer(source[(i + 1)..end].Replace("''", "'"), true, end + 1);
                        else
                        {
                            inner.Append(source, i, end + 1 - i);
                            stored.Append(source, i, end + 1 - i);
                            i = end + 1;
                        }
                    }
                    else if (char.IsLetter(c) || c == '_')
                    {
                        int end = i;
                        while (end < source.Length && IsWord(source[end])) end++;
                        var word = source[i..end];
                        int next = end;
                        while (next < source.Length && source[next] == ' ') next++;
                        bool isCall = next < source.Length && source[next] == '(';
                        if (isCall || word.ToUpperInvariant() is "TRUE" or "FALSE")
                        {
                            inner.Append(word);
                            stored.Append(word);
                            i = end;
                        }
                        else i = Refer(word, false, end);
                    }
                    else if (char.IsDigit(c) || c == '.')
                    {
                        int end = i;
                        while (end < source.Length && (char.IsDigit(source[end]) || source[end] == '.' || source[end] is 'e' or 'E' || source[end] is '+' or '-' && source[end - 1] is 'e' or 'E')) end++;
                        inner.Append(source, i, end - i);
                        stored.Append(source, i, end - i);
                        i = end;
                    }
                    else if (c is '!' or '[' or ']' or '$' or ':' or '#') throw Wrong("it must not refer to cells.");
                    else
                    {
                        inner.Append(c);
                        stored.Append(c);
                        i++;
                    }
                }
                try
                {
                    return (FormulaParser.Parse(inner.ToString().Trim()), FormulaRewriter.AddFunctionPrefixes(stored.ToString().Trim()));
                }
                catch (UnsupportedFormulaException e)
                {
                    throw Wrong(e.Message);
                }
            }

            private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark;

            private static bool IsAddress(string name) => CellArea.TryParse(name, out _) || System.Text.RegularExpressions.Regex.IsMatch(name, @"^[Rr]\d*([Cc]\d*)?$|^[Cc]\d*$");

            /// <param name="sumOf">The sum of a column in the cell of the table, or null when there is nothing to add up.</param>
            public object? Evaluate(Calculator calculator, Func<Column, object?> sumOf)
                => Evaluate(calculator, _formula!, $"calculated field '{Field.Name}'", _names.Select(n => (n.name, n.column != null ? sumOf(n.column) : n.calculation!.Evaluate(calculator, sumOf))));

            private static object? Evaluate(Calculator calculator, FormulaNode formula, string what, IEnumerable<(string name, object? value)> values)
            {
                var names = values.ToDictionary(n => n.name, n => n.value ?? 0.0, StringComparer.OrdinalIgnoreCase);
                var scope = new Scope(null, 1, 1, false, 1, names!, Root: formula);
                try
                {
                    // An empty result would look like an empty cell.
                    return calculator.Scalar(calculator.Evaluate(formula, scope), scope) ?? 0.0;
                }
                catch (UnsupportedFormulaException e)
                {
                    throw new NotSupportedException($"The {what} uses something this library cannot calculate: {e.Message}");
                }
            }

            /// <summary>An item calculated from other items of a column.</summary>
            public sealed class Item(Column column, string name)
            {
                private FormulaNode? _formula;
                private readonly List<int> _items = [];

                public Column Column => column;
                public string Name => name;
                /// <summary>The place among the items of the column.</summary>
                public int Index { get; private set; }
                /// <summary>The formula as stored in the file.</summary>
                public string Text { get; private set; } = "";

                public static List<Item> Read(IReadOnlyList<PivotCalculatedItem> items, List<Column> columns)
                {
                    var all = items.Select(i => new Item(columns.FirstOrDefault(c => Same(c.Name, i.Column)) ?? throw new ArgumentException($"The source has no column '{i.Column}'."), i.Name)).ToList();
                    foreach (var item in all)
                    {
                        ArgumentException.ThrowIfNullOrWhiteSpace(item.Name);
                        item.Column.Share();
                        if (item.Column.Items.Any(i => Same(CaptionOf(i, item.Column.DateFormat, true), item.Name))) throw new ArgumentException($"The column '{item.Column.Name}' already has an item '{item.Name}'.");
                        item.Index = item.Column.Items.Count;
                        item.Column.Items.Add(item.Name);
                        item.Column.CalculatedCount++;
                    }
                    for (int i = 0; i < all.Count; i++) all[i].Parse(items[i].Formula);
                    var state = new Dictionary<Item, bool>();
                    void Visit(Item item)
                    {
                        if (state.TryGetValue(item, out bool isDone))
                        {
                            if (!isDone) throw new ArgumentException($"The calculated item '{item.Name}' refers to itself.");
                            return;
                        }
                        state[item] = false;
                        foreach (var other in all) if (other.Column == item.Column && item._items.Contains(other.Index)) Visit(other);
                        state[item] = true;
                    }
                    all.ForEach(Visit);
                    return all;
                }

                private void Parse(string formula)
                {
                    (_formula, Text) = Translate($"calculated item '{name}'", formula, (caption, _) =>
                    {
                        int index = column.Items.FindIndex(i => Same(CaptionOf(i, column.DateFormat, true), caption) || Same(CaptionOf(i, column.DateFormat, false), caption));
                        if (index < 0) return $"the column '{column.Name}' has no item '{caption}'.";
                        if (!_items.Contains(index)) _items.Add(index);
                        return ($"_item.{index}", $"{QuotedIfNeeded(column.Name)}[{QuotedIfNeeded(CaptionOf(column.Items[index], column.DateFormat, true))}]");
                    }, column.Name);
                }

                /// <param name="valueOf">The value of another item in the same place of the table.</param>
                public object? Evaluate(Calculator calculator, Func<int, object?> valueOf) => Calculation.Evaluate(calculator, _formula!, $"calculated item '{name}'", _items.Select(i => ($"_item.{i}", valueOf(i))));
            }
        }
    }
}
