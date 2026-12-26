using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using FrostNova.Core.ExcelWork.Internal.Calculation;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X15 = DocumentFormat.OpenXml.Office2013.Excel;

namespace FrostNova.Core.ExcelWork.Internal
{
    internal static partial class PivotStore
    {
        /// <summary>The values of the table: adding up, calculated items, filters and the order by values.</summary>
        private sealed partial class Report
        {
            private readonly Dictionary<(int row, int column), Tally[]> _tallies = [];
            /// <summary>The rows of the source that are included, with the groups they belong to.</summary>
            private readonly List<(int row, Node[] down, Node[] right)> _members = [];
            /// <summary>The calculated items of the fields in this table, in the order in which they were defined.</summary>
            private List<(Calculation.Item item, int field)> _items = [];
            /// <summary>The smallest cells of the source by the items of all fields, including hidden ones, for calculated items.</summary>
            private readonly Dictionary<string, Tally[]> _cells = [];

            private List<(PivotField field, Column column, List<int> order)> AxisFields => [.. _rows.Fields, .. _across.Fields];

            private void Check()
            {
                foreach (var (field, column, _) in AxisFields.Concat(_filters).Concat(_sliced))
                {
                    if (field.SortBy != null)
                    {
                        ValueNamed(field.SortBy);
                        if (field.Sort == PivotSort.Source) throw new ArgumentException($"The field '{field.Column}' cannot be sorted by a value and keep the order of the source.");
                    }
                    foreach (var condition in field.Conditions)
                    {
                        if (condition.IsByValue) ValueNamed(condition.By);
                        if (!AxisFields.Any(f => f.field == field) && (!condition.IsByDate || _filters.Any(f => f.field == field))) throw new ArgumentException($"Conditions are only possible for row and column fields, not for '{field.Column}'.");
                        if (condition.IsByDate && column.Items.Any(i => i is not (null or DateTime))) throw new ArgumentException($"The column '{field.Column}' holds something other than dates.");
                        if (!condition.IsByDate && !condition.IsByValue && column.Items.Any(i => i is DateTime)) throw new ArgumentException($"The column '{field.Column}' holds dates. Use {nameof(PivotFilter)}.{nameof(PivotFilter.ByDate)} for it.");
                    }
                    if (field.Conditions.GroupBy(c => c.IsByValue).Any(g => g.Count() > 1)) throw new ArgumentException($"The field '{field.Column}' can have one condition for values and one for captions.");
                }
                var fields = AxisFields;
                _items = Content.CalculatedItems!.Select(i => (i, fields.FindIndex(f => f.column == i.Column))).Where(i => i.Item2 >= 0).ToList();
                if (Content.CalculatedItems!.Count == 0) return;
                // The limits of Excel.
                if (_filters.FirstOrDefault(f => f.column.CalculatedCount > 0).column is { } filter) throw new ArgumentException($"The column '{filter.Name}' has calculated items and must be a row or column field.");
                if (_values.FirstOrDefault(v => v.value.Function is PivotFunction.Average or PivotFunction.StdDev or PivotFunction.StdDevP or PivotFunction.Var or PivotFunction.VarP).name is { } name) throw new ArgumentException($"Averages, deviations and variances, such as '{name}', are not possible together with calculated items.");
                if (_values.GroupBy(v => v.column).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new ArgumentException($"With calculated items the column '{twice.Key.Name}' can only be used for one value.");
            }

            /// <summary>The place of a value given by its name or its column.</summary>
            private int ValueNamed(string? name)
            {
                if (name == null) return 0;
                int found = _values.FindIndex(v => Same(v.name, name));
                if (found < 0) found = _values.FindIndex(v => Same(v.value.Column, name));
                return found >= 0 ? found : throw new ArgumentException($"The table has no value '{name}'. Available: {string.Join(", ", _values.Select(v => v.name))}");
            }

            #region captions

            /// <summary>The items of a field whose rows are included: those chosen, and those with the right captions.</summary>
            private HashSet<int>? Passing(PivotField field, Column column)
            {
                var result = Included(field, column);
                foreach (var condition in field.Conditions.Where(c => !c.IsByValue))
                    result = (result ?? Enumerable.Range(0, column.Items.Count).ToHashSet()).Where(i => condition.IsByDate ? HasDate(column.Items[i] as DateTime?, condition) : HasLabel(column.Items[i], column, condition)).ToHashSet();
                return result;
            }

            private static bool HasDate(DateTime? date, PivotFilter condition)
            {
                if (date is not { } d) return condition.Comparison is ComparisonOperator.NotEqual or ComparisonOperator.NotBetween;
                double serial = condition.UsesWholeDays ? Math.Floor(d.ToOADate()) : d.ToOADate();
                return PivotFilter.Compare(condition.Comparison!.Value, i => serial.CompareTo(i == 0 ? condition.Number : condition.Number2));
            }

            private bool HasLabel(object? item, Column column, PivotFilter condition)
            {
                var text = TextOf(item, column);
                if (condition.Comparison is { } comparison)
                {
                    var compare = CultureInfo.GetCultureInfo(_isJapanese ? "ja-JP" : _options.Culture.Name).CompareInfo;
                    return PivotFilter.Compare(comparison, i =>
                    {
                        var limit = i == 0 ? condition.Text : condition.Text2;
                        object other = double.TryParse(limit, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : limit;
                        return CompareItems(item is double ? item : text, item is double ? other : limit, compare);
                    });
                }
                bool isNegative = condition.Type.StartsWith("captionNot", StringComparison.Ordinal);
                var kind = condition.Type[(isNegative ? 10 : 7)..];
                var pattern = Regex.Replace(Regex.Escape(condition.Text), @"~(\\.)|\\\*|\\\?", m => m.Groups[1].Success ? m.Groups[1].Value : m.Value == @"\*" ? ".*" : ".");
                return Regex.IsMatch(text, $"{(kind == "Contains" || kind == "EndsWith" ? "" : "^")}(?:{pattern}){(kind == "EndsWith" ? "$" : "")}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline) != isNegative;
            }

            #endregion

            #region adding up

            private void Count()
            {
                var fields = AxisFields;
                var filters = fields.Concat(_filters).Concat(_sliced).Select(f => (f.column, items: Passing(f.field, f.column))).Where(f => f.items != null).ToList();
                for (int row = 0; row < _columns[0].Values.Count; row++)
                {
                    bool isShown = true, isKnown = true;
                    foreach (var (column, items) in filters)
                    {
                        if (items!.Contains(column.Indexes[row])) continue;
                        isShown = false;
                        // Calculated items may use hidden items of their field.
                        if (_items.Any(i => i.item.Column == column)) continue;
                        isKnown = false;
                        break;
                    }
                    if (_items.Count > 0 && isKnown)
                    {
                        var key = KeyOf(fields.Select(f => f.column.Indexes[row]));
                        if (!_cells.TryGetValue(key, out var cell)) _cells[key] = cell = new Tally[_values.Count + _summed.Count];
                        AddRow(cell, row);
                    }
                    if (!isShown) continue;
                    var (down, right) = (new Node[_rows.Fields.Count + 1], new Node[_across.Fields.Count + 1]);
                    _rows.Find(row, down);
                    _across.Find(row, right);
                    _members.Add((row, down, right));
                }
                if (_items.Count > 0)
                {
                    Extend(_rows);
                    Extend(_across);
                }
                AddUp();
            }

            private static string KeyOf(IEnumerable<int> items) => string.Join(',', items);

            private void AddRow(Tally[] tally, int row)
            {
                for (int v = 0; v < tally.Length; v++)
                {
                    var column = v < _values.Count ? _values[v].column : _summed[v - _values.Count];
                    if (column.Values.Count > 0) tally[v].Add(column.Values[row]);
                }
            }

            /// <summary>Add the calculated items to the groups of an axis. They have all items of the fields that follow.</summary>
            private void Extend(Axis axis)
            {
                var seen = axis.Fields.Select((_, i) => axis.At(i).Select(n => n.Position).ToHashSet()).ToList();
                void Visit(Node node, int depth, bool isCalculated)
                {
                    if (depth == axis.Fields.Count) return;
                    var (field, column, order) = axis.Fields[depth];
                    var passing = Passing(field, column);
                    if (isCalculated) foreach (int position in seen[depth]) axis.Child(node, position);
                    foreach (var (item, _) in _items)
                        if (item.Column == column && passing?.Contains(item.Index) != false) axis.Child(node, order.IndexOf(item.Index)).IsCalculated = true;
                    foreach (var child in node.Children.Values) Visit(child, depth + 1, isCalculated || child.IsCalculated);
                }
                Visit(axis.Root, 0, false);
            }

            private Tally[] TallyOf(Node row, Node column)
                => _tallies.TryGetValue((row.Id, column.Id), out var tally) ? tally : _tallies[(row.Id, column.Id)] = new Tally[_values.Count + _summed.Count];

            /// <summary>Add up what is left in the table.</summary>
            private void AddUp()
            {
                _tallies.Clear();
                foreach (var (row, down, right) in _members)
                {
                    if (down.Any(n => n.IsRemoved) || right.Any(n => n.IsRemoved)) continue;
                    foreach (var r in down) foreach (var c in right) AddRow(TallyOf(r, c), row);
                }
                if (_items.Count == 0) return;
                static List<Node> PathOf(Node node)
                {
                    var path = new List<Node>();
                    for (Node? n = node; n != null; n = n.Parent) path.Insert(0, n);
                    return path;
                }
                var (rows, columns) = (_rows.At(_rows.Fields.Count - 1).Select(PathOf).ToList(), _across.At(_across.Fields.Count - 1).Select(PathOf).ToList());
                foreach (var down in rows)
                {
                    foreach (var right in columns)
                    {
                        if (!down.Any(n => n.IsCalculated) && !right.Any(n => n.IsCalculated)) continue;
                        var items = down.Skip(1).Select(n => _rows.Fields[n.Depth].order[n.Position]).Concat(right.Skip(1).Select(n => _across.Fields[n.Depth].order[n.Position])).ToArray();
                        for (int v = 0; v < _values.Count + _summed.Count; v++)
                        {
                            // Calculated fields work on the sums of the item instead.
                            if (v < _values.Count && _calculations.Any(c => c.Field == _values[v].column)) continue;
                            var result = CellAt(items, v);
                            foreach (var r in down) foreach (var c in right) TallyOf(r, c)[v].Add(FunctionOf(v), result);
                        }
                    }
                }
            }

            private PivotFunction FunctionOf(int value) => value < _values.Count ? _values[value].value.Function : PivotFunction.Sum;

            /// <summary>The value where items of all fields meet. The item defined last is calculated last.</summary>
            private object? CellAt(int[] items, int value)
            {
                int last = _items.FindLastIndex(i => items[i.field] == i.item.Index);
                if (last < 0) return _cells.GetValueOrDefault(KeyOf(items))?[value].Result(FunctionOf(value));
                return _items[last].item.Evaluate(_calculator!, other =>
                {
                    var place = (int[])items.Clone();
                    place[_items[last].field] = other;
                    return CellAt(place, value);
                });
            }

            /// <summary>A value as it is, before showing it as a percentage.</summary>
            private object? Plain(Node row, Node column, int value)
            {
                var calculation = _calculations.FirstOrDefault(c => c.Field == _values[value].column);
                var tally = _tallies.GetValueOrDefault((row.Id, column.Id));
                if (calculation == null) return tally?[value].Result(_values[value].value.Function);
                var result = calculation.Evaluate(_calculator!, x => tally?[_values.Count + _summed.IndexOf(x)].Result(PivotFunction.Sum));
                if (result is ExcelError || column.Children.Count == 0) return result;
                // In columns with totals, and only there, Excel lets an error in one line spread to the totals of the lines.
                return row.Children.Values.Where(child => _tallies.ContainsKey((child.Id, column.Id))).Select(child => Plain(child, column, value)).FirstOrDefault(x => x is ExcelError) ?? result;
            }

            private object? Result(Node row, Node column, int value)
            {
                var result = Plain(row, column, value);
                var showAs = _values[value].value.ShowAs;
                if (showAs == PivotShowAs.Value) return result;
                var whole = showAs switch { PivotShowAs.PercentOfRow => Plain(row, _across.Root, value), PivotShowAs.PercentOfColumn => Plain(_rows.Root, column, value), _ => Plain(_rows.Root, _across.Root, value) };
                if (result is ExcelError || whole is ExcelError) return result as ExcelError ?? whole;
                return whole is double and not 0 ? (double)(result ?? 0.0) / (double)whole : ExcelError.Div0;
            }

            #endregion

            #region filters and order

            /// <summary>The conditions of all fields in the order in which they work.</summary>
            private List<(PivotField field, Column column, PivotFilter filter)> Conditions
                => AxisFields.Concat(_sliced).SelectMany(f => f.field.Conditions.Select(c => (f.field, f.column, filter: c))).OrderBy(f => f.filter.Order ?? uint.MaxValue).ToList();

            private double NumberOf(Axis axis, Node node, int value, PivotField field)
                => (axis == _rows ? Plain(node, _across.Root, value) : Plain(_rows.Root, node, value)) switch
                {
                    null => 0, double d => d, _ => throw new NotSupportedException($"The field '{field.Column}' cannot be filtered or sorted by '{_values[value].name}', because that has errors."),
                };

            private void Filter()
            {
                foreach (var (field, _, filter) in Conditions.Where(c => c.filter.IsByValue))
                {
                    var axis = _rows.Fields.Any(f => f.field == field) ? _rows : _across;
                    int depth = axis.Fields.FindIndex(f => f.field == field), value = ValueNamed(filter.By);
                    var removed = new List<Node>();
                    foreach (var parent in axis.At(depth - 1))
                    {
                        var children = parent.Children.Values.Select(n => (node: n, value: NumberOf(axis, n, value, field))).ToList();
                        removed.AddRange(children.Select(c => c.node).Except(Kept(children, filter)));
                    }
                    foreach (var node in removed)
                    {
                        // Groups that have nothing left disappear as well.
                        for (var n = node; n.Parent is { } parent; n = parent)
                        {
                            n.IsRemoved = true;
                            parent.Children.Remove(n.Position);
                            if (parent.Children.Count > 0) break;
                        }
                    }
                    if (removed.Count > 0) AddUp();
                }
            }

            /// <summary>
            /// Items in the order of their values. Those with the same value come in the order in which Excel shows
            /// them, which is not that of the field: it is the one a quicksort around the middle item leads to.
            /// </summary>
            private static List<(Node node, double value)> Ranked(IEnumerable<(Node node, double value)> items, bool isDescending)
            {
                var a = items.ToArray();
                // It takes far too long for many items with the same value.
                if (a.Length > 20000) return isDescending ? [.. a.OrderByDescending(i => i.value)] : [.. a.OrderBy(i => i.value)];
                void Sort(int left, int right)
                {
                    while (left < right)
                    {
                        int middle = (left + right) / 2, last = left;
                        (a[left], a[middle]) = (a[middle], a[left]);
                        for (int i = left + 1; i <= right; i++)
                        {
                            if (isDescending != a[i].value >= a[left].value) continue;
                            last++;
                            (a[last], a[i]) = (a[i], a[last]);
                        }
                        (a[left], a[last]) = (a[last], a[left]);
                        if (last - left < right - last)
                        {
                            Sort(left, last - 1);
                            left = last + 1;
                        }
                        else
                        {
                            Sort(last + 1, right);
                            right = last - 1;
                        }
                    }
                }
                Sort(0, a.Length - 1);
                return [.. a];
            }

            private static IEnumerable<Node> Kept(List<(Node node, double value)> items, PivotFilter filter)
            {
                if (filter.Comparison is { } comparison) return items.Where(i => PivotFilter.Compare(comparison, n => i.value.CompareTo(n == 0 ? filter.Number : filter.Number2))).Select(i => i.node);
                var ranked = Ranked(items, !filter.IsBottom);
                if (filter.Type == "count")
                {
                    if (ranked.Count <= filter.Number) return items.Select(i => i.node);
                    double last = ranked[(int)filter.Number - 1].value;
                    return ranked.Where(i => filter.IsBottom ? i.value <= last : i.value >= last).Select(i => i.node);
                }
                double goal = filter.Type == "percent" ? items.Sum(i => i.value) * filter.Number / 100 : filter.Number, sum = 0;
                var result = new List<Node>();
                foreach (var (node, value) in ranked)
                {
                    if (result.Count > 0 && sum >= goal) break;
                    result.Add(node);
                    sum += value;
                }
                return result;
            }

            /// <summary>Put items in the order of their values, each group by itself.</summary>
            private void Arrange()
            {
                foreach (var axis in new[] { _rows, _across })
                {
                    for (int depth = 0; depth < axis.Fields.Count; depth++)
                    {
                        var field = axis.Fields[depth].field;
                        if (field.SortBy == null) continue;
                        int value = ValueNamed(field.SortBy);
                        foreach (var parent in axis.At(depth - 1).ToList())
                        {
                            var items = Ranked(parent.Children.Values.Select(n => (node: n, value: NumberOf(axis, n, value, field))), field.Sort == PivotSort.Descending).Select(i => i.node).ToList();
                            parent.Sorted = items;
                        }
                    }
                }
            }

            private void WriteFilters(S.PivotTableDefinition d)
            {
                var conditions = Conditions;
                if (AxisFields.Concat(_sliced).Any(f => f.field.Conditions.Count + (f.field.Only == null ? 0 : 1) > 1)) d.MultipleFieldFilters = true;
                d.PivotFilters = conditions.Count == 0 ? null : new S.PivotFilters(conditions.Select((c, i) =>
                {
                    var filter = c.filter;
                    static string Text(double n) => n.ToString("R", CultureInfo.InvariantCulture);
                    var column = new S.FilterColumn { ColumnId = 0 };
                    if (filter.Type is "count" or "percent" or "sum") column.AppendChild(new S.Top10 { Top = filter.IsBottom ? false : null, Percent = filter.Type == "percent" ? true : null, Val = filter.Number, FilterValue = filter.Number });
                    else if (filter.Comparison is { } comparison)
                    {
                        bool isText = !filter.IsByValue && !filter.IsByDate;
                        string first = isText ? filter.Text : Text(filter.Number), second = isText ? filter.Text2 : Text(filter.Number2);
                        if (isText && comparison == ComparisonOperator.Equal) column.AppendChild(new S.Filters(new S.Filter { Val = first }));
                        else column.AppendChild(comparison switch
                        {
                            ComparisonOperator.Between => new S.CustomFilters(new S.CustomFilter { Operator = S.FilterOperatorValues.GreaterThanOrEqual, Val = first }, new S.CustomFilter { Operator = S.FilterOperatorValues.LessThanOrEqual, Val = second }) { And = true },
                            ComparisonOperator.NotBetween => new S.CustomFilters(new S.CustomFilter { Operator = S.FilterOperatorValues.LessThan, Val = first }, new S.CustomFilter { Operator = S.FilterOperatorValues.GreaterThan, Val = second }),
                            _ => new S.CustomFilters(new S.CustomFilter
                            {
                                Operator = comparison switch
                                {
                                    ComparisonOperator.NotEqual => S.FilterOperatorValues.NotEqual, ComparisonOperator.GreaterThan => S.FilterOperatorValues.GreaterThan, ComparisonOperator.GreaterThanOrEqual => S.FilterOperatorValues.GreaterThanOrEqual,
                                    ComparisonOperator.LessThan => S.FilterOperatorValues.LessThan, ComparisonOperator.LessThanOrEqual => S.FilterOperatorValues.LessThanOrEqual, _ => null,
                                },
                                Val = first,
                            }),
                        });
                    }
                    else
                    {
                        bool isNegative = filter.Type.StartsWith("captionNot", StringComparison.Ordinal);
                        var pattern = $"{(filter.Type.EndsWith("BeginsWith", StringComparison.Ordinal) ? "" : "*")}{filter.Text}{(filter.Type.EndsWith("EndsWith", StringComparison.Ordinal) ? "" : "*")}";
                        column.AppendChild(new S.CustomFilters(new S.CustomFilter { Operator = isNegative ? S.FilterOperatorValues.NotEqual : null, Val = pattern }));
                    }
                    var result = new S.PivotFilter(new S.AutoFilter(column) { Reference = "A1" }) { Field = (uint)Content.IndexOf(c.column), Type = new EnumValue<S.PivotFilterValues> { InnerText = filter.Type }, EvaluationOrder = -1, Id = (uint)i + 1, Name = filter.Name };
                    if (filter.IsByValue) result.MeasureField = (uint)ValueNamed(filter.By);
                    if (filter.Text.Length > 0) result.StringValue1 = filter.Text;
                    if (filter.Text2.Length > 0) result.StringValue2 = filter.Text2;
                    if (filter.UsesWholeDays)
                    {
                        // Excel 2010 does not know it.
                        d.MinRefreshableVersion = Math.Max(d.MinRefreshableVersion?.Value ?? 0, (byte)5);
                        var extension = new S.PivotFilterExtension(new X15.PivotFilter { UseWholeDay = true }) { Uri = "{0605FD5F-26C8-4aeb-8148-2DB25E43C511}" };
                        extension.AddNamespaceDeclaration("x15", "http://schemas.microsoft.com/office/spreadsheetml/2010/11/main");
                        result.AppendChild(new S.PivotFilterExtensionList(extension));
                    }
                    return result;
                })) { Count = (uint)conditions.Count };
            }

            #endregion
        }
    }
}
