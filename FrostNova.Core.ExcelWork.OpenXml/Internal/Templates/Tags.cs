using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.Internal.Templates
{
    /// <summary>What a tag asks for: a path such as Customer.Name or Sales[Month], or a function over one.</summary>
    internal sealed class Expression
    {
        private static readonly string[] Functions = ["sum", "count", "average", "min", "max"];

        private abstract record Step;
        private sealed record Member(string Name) : Step;
        private sealed record Index(object? Fixed, Expression? Key) : Step;

        private readonly List<Step> _steps = new();
        private readonly string? _function;

        public string Text { get; }

        /// <summary>The path as it is written, by which a group is known.</summary>
        public string Path { get; }

        public Expression(string text)
        {
            Text = Path = text.Trim();
            if (Regex.Match(Path, @"^(\w+)\s*\((.*)\)$", RegexOptions.Singleline) is { Success: true } call)
            {
                _function = call.Groups[1].Value.ToLowerInvariant();
                if (!Functions.Contains(_function)) throw new FormatException($"the function '{call.Groups[1].Value}' is not known; there are {string.Join(", ", Functions)}");
                Path = call.Groups[2].Value.Trim();
            }
            if (Path.Length == 0) throw new FormatException("a name is missing");
            if (Path == ".") return;
            int i = 0;
            while (i < Path.Length)
            {
                if (Path[i] == '[')
                {
                    int depth = 0, end = i;
                    for (; end < Path.Length; end++) if (Path[end] == '[') depth++; else if (Path[end] == ']' && --depth == 0) break;
                    if (end == Path.Length || end == i + 1) throw new FormatException($"the bracket in '{text}' is not complete");
                    var key = Path[(i + 1)..end].Trim();
                    _steps.Add(int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? new Index(number, null)
                        : key.Length > 1 && key[0] is '\'' or '"' && key[^1] == key[0] ? new Index(key[1..^1], null) : new Index(null, new Expression(key)));
                    i = end + 1;
                    if (i < Path.Length && Path[i] == '.') i++;
                    continue;
                }
                int stop = Path.IndexOfAny(['.', '['], i);
                if (stop < 0) stop = Path.Length;
                var name = Path[i..stop].Trim();
                if (name.Length == 0) throw new FormatException($"a name is missing in '{text}'");
                _steps.Add(new Member(name));
                i = stop < Path.Length && Path[stop] == '.' ? stop + 1 : stop;
                if (i == Path.Length && Path[^1] == '.') throw new FormatException($"a name is missing in '{text}'");
            }
        }

        /// <summary>The value for a place in the template. False when the data has no such name.</summary>
        public bool TryGet(Scopes scopes, out object? value)
        {
            value = null;
            if (scopes.IsBlank) return true;
            if (_function == null) return TryPath(scopes, all: false, out value);
            if (!TryPath(scopes, all: true, out value)) return false;
            value = Aggregate(((List<object?>)value!).Where(v => v != null).ToList());
            return true;
        }

        private object? Aggregate(List<object?> values)
        {
            if (_function == "count") return values.Count;
            if (_function is "min" or "max")
            {
                var sorted = values.Order(ValueComparer.Instance);
                return _function == "min" ? sorted.FirstOrDefault() : sorted.LastOrDefault();
            }
            if (values.Count == 0) return _function == "sum" ? 0 : null;
            object sum;
            if (values.All(v => v is TimeSpan)) sum = values.Aggregate(TimeSpan.Zero, (a, v) => a + (TimeSpan)v!);
            else if (values.Find(v => !IsNumber(v)) is { } other) throw new FormatException($"'{Text}' needs numbers, but there is '{other}'");
            else sum = values.Any(v => v is double or float) ? values.Sum(v => Convert.ToDouble(v, CultureInfo.InvariantCulture)) : values.Sum(v => Convert.ToDecimal(v, CultureInfo.InvariantCulture));
            if (_function == "sum") return sum;
            return sum switch { TimeSpan t => t / values.Count, double d => d / values.Count, _ => (decimal)sum / values.Count };
        }

        public static bool IsNumber(object? value) => value != null && !value.GetType().IsEnum && Type.GetTypeCode(value.GetType()) is >= TypeCode.SByte and <= TypeCode.Decimal;

        /// <param name="all">Whether to go through every item of the lists on the way, and return a list.</param>
        private bool TryPath(Scopes scopes, bool all, out object? value)
        {
            value = null;
            if (_steps.Count == 0) // the item itself
            {
                value = scopes.All().FirstOrDefault(s => s.Number > 0 || s.Parent == null)?.Item;
                if (all) value = DataReader.AsList(value) ?? [value];
                return true;
            }
            if (_steps is [Member { Name: ['$', ..] special }])
            {
                var listed = scopes.Listed;
                value = special.ToLowerInvariant() switch
                {
                    "$no" => listed?.Number, "$index" => listed?.Number - 1, "$count" => listed?.Count,
                    _ => throw new FormatException($"'{special}' is not known; there are $no, $index and $count"),
                };
                return listed != null;
            }

            foreach (var scope in scopes.All())
            {
                // Within a group or page, the name of the list means the items there.
                if (scope.ListPath is { } list && (Path.Equals(list, StringComparison.OrdinalIgnoreCase) || Path.StartsWith(list + ".", StringComparison.OrdinalIgnoreCase)))
                {
                    int used = new Expression(list)._steps.Count;
                    return Follow(scope.Items, used, scopes, all, out value);
                }
                if (_steps[0] is not Member first) return false;
                if (scope.IsGroup)
                {
                    // A name of the items themselves, if they all agree.
                    var values = new List<object?>();
                    foreach (var item in scope.Items!)
                    {
                        if (!DataReader.TryMember(item, first.Name, out var one)) { values.Clear(); break; }
                        if (values.Count == 0 || !Equals(values[0], one)) values.Add(one);
                        if (values.Count > 1) throw new FormatException($"'{first.Name}' differs within the group; use a function such as sum({scope.ListPath}.{first.Name}), or repeat the items with {{{{#{scope.ListPath}}}}}");
                    }
                    if (values.Count == 1) return Follow(values[0], 1, scopes, all, out value);
                    continue;
                }
                if (DataReader.TryMember(scope.Item, first.Name, out var found)) return Follow(found, 1, scopes, all, out value);
            }
            // Known from the former templates.
            if (_steps is [Member { Name: "no" }] && scopes.Listed is { } numbered)
            {
                value = numbered.Number;
                return true;
            }
            return false;
        }

        private bool Follow(object? value, int step, Scopes scopes, bool all, out object? result)
        {
            result = value;
            if (step == _steps.Count)
            {
                if (all) result = DataReader.AsList(value) is { } items ? items : new List<object?> { value };
                return true;
            }
            if (all && _steps[step] is Member && DataReader.AsList(value) is { } list)
            {
                var found = new List<object?>();
                foreach (var item in list)
                {
                    if (item == null) continue;
                    if (!Follow(item, step, scopes, all, out var part)) return false;
                    found.AddRange((List<object?>)part!);
                }
                result = found;
                return true;
            }
            if (value == null)
            {
                // Nothing there has no parts either.
                result = all ? new List<object?>() : null;
                return true;
            }
            object? next;
            if (_steps[step] is Index index)
            {
                var key = index.Fixed;
                if (index.Key is { } expression && !expression.TryGet(scopes, out key)) return false;
                if (!DataReader.TryIndex(value, key, out next)) return false;
            }
            else if (!DataReader.TryMember(value, ((Member)_steps[step]).Name, out next)) return false;
            return Follow(next, step + 1, scopes, all, out result);
        }
    }

    /// <summary>Puts blanks first, then numbers of any type, and texts in the order of the culture.</summary>
    internal sealed class ValueComparer : IComparer<object?>, IEqualityComparer<object?>
    {
        public static readonly ValueComparer Instance = new();

        public int Compare(object? a, object? b)
        {
            if (a == null || b == null) return (a == null ? 0 : 1) - (b == null ? 0 : 1);
            if (Expression.IsNumber(a) && Expression.IsNumber(b))
            {
                return a is double or float || b is double or float ? Convert.ToDouble(a, CultureInfo.InvariantCulture).CompareTo(Convert.ToDouble(b, CultureInfo.InvariantCulture))
                    : Convert.ToDecimal(a, CultureInfo.InvariantCulture).CompareTo(Convert.ToDecimal(b, CultureInfo.InvariantCulture));
            }
            if (a is string s && b is string t) return string.Compare(s, t, StringComparison.CurrentCulture);
            if (a.GetType() == b.GetType() && a is IComparable c) return c.CompareTo(b);
            throw new FormatException($"'{a}' and '{b}' cannot be compared");
        }

        bool IEqualityComparer<object?>.Equals(object? a, object? b) => object.Equals(a, b);
        int IEqualityComparer<object?>.GetHashCode(object? value) => value?.GetHashCode() ?? 0;
    }

    /// <summary>A part of a text: plain, {{value}}, {{#list}}, {{^list}} or {{/list}}.</summary>
    internal sealed class Tag
    {
        public enum TagKind { Text, Value, Open, OpenEmpty, Close }

        private static readonly string[] Known = ["format", "right", "down", "group", "sort", "chunk", "min", "page", "merge", "once", "link"];

        /// <summary>What remains of a mark for rows or columns.</summary>
        public static readonly Tag Nothing = new() { Kind = TagKind.Text };

        public TagKind Kind { get; private init; }

        /// <summary>The text, or the name after "/".</summary>
        public string Text { get; private init; } = "";
        public Expression? Expression { get; private init; }

        /// <summary>A format string of .NET after a colon, as in C#.</summary>
        public string? NetFormat { get; private init; }
        public Dictionary<string, string> Options { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The other end of a section that ends within the same text.</summary>
        public int End { get; set; } = -1;

        public bool Has(string option) => Options.ContainsKey(option);

        public int Number(string option)
        {
            if (!Options.TryGetValue(option, out var text)) return 0;
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : throw new FormatException($"'{option}={text}' needs a whole number from 1");
        }

        public static bool AreIn(string text) => text.Contains("{{", StringComparison.Ordinal);

        public static List<Tag> Parse(string text)
        {
            var result = new List<Tag>();
            int position = 0;
            foreach (Match m in Regex.Matches(text, @"\{\{(.*?)\}\}", RegexOptions.Singleline))
            {
                if (m.Index > position) result.Add(new Tag { Kind = TagKind.Text, Text = text[position..m.Index] });
                position = m.Index + m.Length;
                result.Add(ParseOne(m.Groups[1].Value.Trim()));
            }
            if (position < text.Length) result.Add(new Tag { Kind = TagKind.Text, Text = text[position..] });

            // Sections that begin and end here repeat text only.
            var open = new Stack<int>();
            for (int i = 0; i < result.Count; i++)
            {
                if (result[i].Kind is TagKind.Open or TagKind.OpenEmpty) open.Push(i);
                else if (result[i].Kind == TagKind.Close && open.Count > 0 && Closes(result[i], result[open.Peek()]) && (result[open.Peek()].Has("right") || result[open.Peek()].Has("down"))) open.Pop();
                else if (result[i].Kind == TagKind.Close && open.Count > 0 && Closes(result[i], result[open.Peek()])) result[open.Pop()].End = i;
            }
            return result;
        }

        public static bool Closes(Tag close, Tag open) => close.Text.Length == 0 || close.Text.Equals(open.Expression!.Text, StringComparison.OrdinalIgnoreCase);

        private static Tag ParseOne(string content)
        {
            var parts = content.Split(';');
            var head = parts[0].Trim();
            var kind = head.Length == 0 ? throw new FormatException("a name is missing in '{{}}'") : head[0] switch { '#' => TagKind.Open, '^' => TagKind.OpenEmpty, '/' => TagKind.Close, _ => TagKind.Value };
            if (kind != TagKind.Value) head = head[1..].Trim();
            if (kind == TagKind.Close) return new Tag { Kind = kind, Text = head };

            string? format = null;
            if (kind == TagKind.Value && Colon(head) is >= 0 and var colon) (head, format) = (head[..colon], head[(colon + 1)..]);
            var tag = new Tag { Kind = kind, Expression = new Expression(head), NetFormat = format };
            foreach (var option in parts.Skip(1).Where(p => p.Trim().Length > 0))
            {
                int equal = option.IndexOf('=');
                var name = (equal < 0 ? option : option[..equal]).Trim();
                if (name.Equals("formula", StringComparison.OrdinalIgnoreCase)) throw new FormatException("'formula=' works with GetTemplate only; here write the formula into the cell itself");
                if (!Known.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new FormatException($"the option '{name}' is not known; there are {string.Join(", ", Known)}");
                tag.Options[name] = equal < 0 ? "" : option[(equal + 1)..].Trim();
            }
            return tag;
        }

        /// <summary>The colon before a format, not one within brackets or quotation marks.</summary>
        private static int Colon(string text)
        {
            int depth = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] is '[' or '(') depth++;
                else if (text[i] is ']' or ')') depth--;
                else if (text[i] == ':' && depth == 0) return i;
            }
            return -1;
        }

        /// <summary>Everything a list becomes: its items, its groups or its pages, or the one item that is no list.</summary>
        public static List<Scope> Expand(Tag tag, Scopes scopes, bool keepsOne = false)
        {
            var parent = scopes.Row;
            if (scopes.IsBlank) return tag.Kind == TagKind.Open && (tag.Has("min") || keepsOne) ? Enumerable.Range(0, Math.Max(1, tag.Number("min"))).Select(_ => new Scope(null, parent) { IsBlank = true }).ToList() : [];
            if (!tag.Expression!.TryGet(scopes, out var value)) throw new UnknownNameException(tag.Expression.Text);
            var list = DataReader.AsList(value);
            bool isEmpty = value is null or false or "" || list is { Count: 0 };
            if (tag.Kind == TagKind.OpenEmpty) return isEmpty ? [new Scope(null, parent)] : [];
            if (list == null && !isEmpty) return [value is true ? new Scope(null, parent) : new Scope(value, parent)];

            var items = list ?? [];
            if (tag.Options.TryGetValue("sort", out var sort)) items = Sorted(items, sort);
            var path = tag.Expression.Path;
            List<List<object?>>? parts = null;
            bool isGroup = false;
            if (tag.Options.TryGetValue("group", out var group))
            {
                if (tag.Has("chunk")) throw new FormatException("'group' and 'chunk' cannot be used together; put one section into the other");
                var keys = Keys(group);
                parts = items.GroupBy(i => (IStructuralEquatable)keys.Select(k => Value(k, i)).ToArray(), StructuralComparer.Instance).Select(g => g.ToList()).ToList();
                isGroup = true;
            }
            else if (tag.Number("chunk") is > 0 and var size) parts = items.Chunk(size).Select(c => c.ToList()).ToList();

            var result = parts != null
                ? parts.Select((p, i) => new Scope(null, parent) { Number = i + 1, Count = parts.Count, ListPath = path, Items = p, IsGroup = isGroup }).ToList()
                : items.Select((item, i) => new Scope(item, parent) { Number = i + 1, Count = items.Count }).ToList();
            for (int least = Math.Max(tag.Number("min"), keepsOne ? 1 : 0); result.Count < least;) result.Add(new Scope(null, parent) { IsBlank = true });
            return result;
        }

        private sealed class StructuralComparer : IEqualityComparer<IStructuralEquatable>
        {
            public static readonly StructuralComparer Instance = new();
            public bool Equals(IStructuralEquatable? a, IStructuralEquatable? b) => a!.Equals(b, EqualityComparer<object?>.Default);
            public int GetHashCode(IStructuralEquatable value) => value.GetHashCode(EqualityComparer<object?>.Default);
        }

        private static List<Expression> Keys(string text) => text.Split(',').Select(k => new Expression(k)).ToList();

        private static object? Value(Expression key, object? item)
            => key.TryGet(new Scopes(new Scope(item, null)), out var value) ? value : throw new UnknownNameException(key.Text);

        private static List<object?> Sorted(List<object?> items, string sort)
        {
            IOrderedEnumerable<object?>? result = null;
            foreach (var part in sort.Split(','))
            {
                var words = part.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool isDescending = words.Length > 1 && words[^1].Equals("desc", StringComparison.OrdinalIgnoreCase);
                if (isDescending || words.Length > 1 && words[^1].Equals("asc", StringComparison.OrdinalIgnoreCase)) words = words[..^1];
                var key = new Expression(string.Join(' ', words));
                object? Get(object? item) => Value(key, item);
                result = (result, isDescending) switch
                {
                    (null, false) => items.OrderBy(Get, ValueComparer.Instance), (null, true) => items.OrderByDescending(Get, ValueComparer.Instance),
                    (_, false) => result.ThenBy(Get, ValueComparer.Instance), _ => result.ThenByDescending(Get, ValueComparer.Instance),
                };
            }
            return result!.ToList();
        }

        /// <summary>The text with its values filled in.</summary>
        public static string Render(List<Tag> tags, Scopes scopes, CultureInfo culture, Func<string, string>? escape = null) => Render(tags, 0, tags.Count, scopes, culture, escape ?? (s => s));

        private static string Render(List<Tag> tags, int from, int to, Scopes scopes, CultureInfo culture, Func<string, string> escape)
        {
            var result = new StringBuilder();
            for (int i = from; i < to; i++)
            {
                var tag = tags[i];
                if (tag.Kind == TagKind.Text) result.Append(tag.Text);
                else if (tag.Kind == TagKind.Value)
                {
                    var value = tag.Get(scopes);
                    result.Append(escape((value is IFormattable f ? f.ToString(tag.NetFormat, culture) : value?.ToString()) ?? ""));
                }
                else if (tag.End >= 0)
                {
                    foreach (var scope in Expand(tag, scopes)) result.Append(Render(tags, i + 1, tag.End, new Scopes(scope, scopes.Column), culture, escape));
                    i = tag.End;
                }
                else throw new FormatException($"'{{{{{(tag.Kind == TagKind.Close ? "/" + tag.Text : "#" + tag.Expression!.Text)}}}}}' has no counterpart in this text");
            }
            return result.ToString();
        }

        public object? Get(Scopes scopes)
        {
            if (!Expression!.TryGet(scopes, out var value)) throw new UnknownNameException(Expression.Text);
            return value is System.Text.Json.JsonElement || DataReader.AsList(value) != null ? throw new FormatException($"'{Expression.Text}' is not a single value; repeat it with {{{{#{Expression.Text}}}}}") : value;
        }
    }

    internal sealed class UnknownNameException(string name) : Exception($"'{name}' is not in the data");
}
