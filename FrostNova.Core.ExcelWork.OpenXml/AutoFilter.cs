using System.Globalization;
using System.Text.RegularExpressions;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>The filter buttons of a list. Setting a condition hides the other rows at once.</summary>
    public sealed class AutoFilter
    {
        private readonly SheetContext _sheet;
        private readonly S.AutoFilter _element;
        private readonly int _totals;

        internal AutoFilter(SheetContext sheet, S.AutoFilter element, int totals = 0)
        {
            _sheet = sheet;
            _element = element;
            _totals = totals;
        }

        private CellArea Area => CellArea.Parse(_element.Reference!.Value!);

        /// <summary>The filtered list with its header row.</summary>
        public Range Range => new(_sheet, Area.Row1, Area.Column1, Area.Row2, Area.Column2);

        /// <summary>Show only rows whose cell in a column shows one of these texts. An empty text stands for empty cells.</summary>
        /// <param name="column">The 1-based column within the list.</param>
        public void Filter(int column, params string[] texts)
        {
            if (texts.Length == 0) throw new ArgumentException("No text is given.", nameof(texts));
            Filter(column, texts, []);
        }

        /// <summary>Excel lists dates by their parts instead of their text.</summary>
        internal void Filter(int column, IReadOnlyList<string> texts, IReadOnlyList<DateTime> dates)
        {
            var filters = new S.Filters { Blank = texts.Contains("") ? true : null };
            foreach (var text in texts.Where(t => t.Length > 0)) filters.AppendChild(new S.Filter { Val = text });
            foreach (var date in dates)
            {
                var item = new S.DateGroupItem { Year = (ushort)date.Year, Month = (ushort)date.Month, Day = (ushort)date.Day, DateTimeGrouping = S.DateTimeGroupingValues.Day };
                if (date.TimeOfDay != TimeSpan.Zero) (item.Hour, item.Minute, item.Second, item.DateTimeGrouping) = ((ushort)date.Hour, (ushort)date.Minute, (ushort)date.Second, S.DateTimeGroupingValues.Second);
                filters.AppendChild(item);
            }
            Set(column, filters);
        }

        /// <summary>Whether a row meets the condition of a column, if there is one.</summary>
        /// <param name="column">The 1-based column within the list.</param>
        internal bool Matches(int row, int column)
        {
            if (_element.Elements<S.FilterColumn>().FirstOrDefault(c => c.ColumnId?.Value == column - 1) is not { } condition) return true;
            CheckSupported(condition);
            return Matches(row, Area.Column1 + column - 1, condition);
        }

        /// <summary>Whether a row meets the conditions of all other columns.</summary>
        internal bool Passes(int row, int column) => _element.Elements<S.FilterColumn>().All(c => c.ColumnId?.Value == column - 1 || Matches(row, (int)c.ColumnId!.Value + 1));

        /// <summary>
        /// Show only rows whose cell compares to a value: a number, a date or a text, in which * and ? stand for any
        /// characters. A second condition can be combined with it.
        /// </summary>
        public void Filter(int column, ComparisonOperator comparison, object value, ComparisonOperator? comparison2 = null, object? value2 = null, bool matchesEither = false)
        {
            if (comparison is ComparisonOperator.Between or ComparisonOperator.NotBetween)
            {
                bool inside = comparison == ComparisonOperator.Between;
                Filter(column, inside ? ComparisonOperator.GreaterThanOrEqual : ComparisonOperator.LessThan, value, inside ? ComparisonOperator.LessThanOrEqual : ComparisonOperator.GreaterThan,
                    value2 ?? throw new ArgumentNullException(nameof(value2)), matchesEither: !inside);
                return;
            }
            var filters = new S.CustomFilters(Condition(comparison, value));
            if (comparison2 is { } second)
            {
                filters.And = matchesEither ? null : true;
                filters.AppendChild(Condition(second, value2 ?? throw new ArgumentNullException(nameof(value2))));
            }
            Set(column, filters);
        }

        private S.CustomFilter Condition(ComparisonOperator comparison, object value) => new()
        {
            Operator = comparison switch
            {
                ComparisonOperator.Equal => null,
                ComparisonOperator.NotEqual => S.FilterOperatorValues.NotEqual,
                ComparisonOperator.GreaterThan => S.FilterOperatorValues.GreaterThan,
                ComparisonOperator.LessThan => S.FilterOperatorValues.LessThan,
                ComparisonOperator.GreaterThanOrEqual => S.FilterOperatorValues.GreaterThanOrEqual,
                ComparisonOperator.LessThanOrEqual => S.FilterOperatorValues.LessThanOrEqual,
                _ => throw new ArgumentException("Between can only be the first condition.", nameof(comparison)),
            },
            Val = value switch
            {
                string text => text,
                DateTime date => (date.ToOADate() - (_sheet.Book.Uses1904 ? 1462 : 0)).ToString(CultureInfo.InvariantCulture),
                IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
                _ => throw new ArgumentException($"A value of type {value.GetType().Name} cannot be compared with cells.", nameof(value)),
            },
        };

        private void Set(int column, DocumentFormat.OpenXml.OpenXmlElement condition)
        {
            if (column < 1 || column > Area.Column2 - Area.Column1 + 1) throw new ArgumentOutOfRangeException(nameof(column), column, "The list has no such column.");
            foreach (var other in _element.Elements<S.FilterColumn>()) if (other.ColumnId?.Value != column - 1) CheckSupported(other);
            Remove(column);
            var next = _element.Elements<S.FilterColumn>().FirstOrDefault(c => c.ColumnId?.Value > column - 1);
            var definition = new S.FilterColumn(condition) { ColumnId = (uint)(column - 1) };
            if (next != null) next.InsertBeforeSelf(definition); else _element.PrependChild(definition);
            if (next == null && _element.Elements<S.FilterColumn>().Count() > 1)
            {
                definition.Remove();
                _element.Elements<S.FilterColumn>().Last().InsertAfterSelf(definition);
            }
            Apply();
        }

        private void Remove(int column)
        {
            foreach (var old in _element.Elements<S.FilterColumn>().Where(c => c.ColumnId?.Value == column - 1).ToList()) old.Remove();
        }

        /// <summary>Remove the condition of one column.</summary>
        public void Clear(int column)
        {
            Remove(column);
            Apply();
        }

        /// <summary>Remove all conditions and show all rows.</summary>
        public void Clear()
        {
            foreach (var old in _element.Elements<S.FilterColumn>().ToList()) old.Remove();
            Apply();
        }

        private static void CheckSupported(S.FilterColumn column)
        {
            if (column.ChildElements.Any(e => e is not (S.Filters or S.CustomFilters)) || column.Descendants<S.DateGroupItem>().Any(d => d.Year == null))
                throw new NotSupportedException("The list is filtered by a kind of condition this library cannot apply, such as a color or a period.");
        }

        /// <summary>Apply the conditions again, after values have changed.</summary>
        public void Apply()
        {
            var columns = _element.Elements<S.FilterColumn>().ToList();
            foreach (var column in columns) CheckSupported(column);
            if (_sheet.Book.Mode != CalculationMode.Never) _sheet.Book.CalculateIfNeeded();
            _sheet.Anchors.Remember();
            for (int row = Area.Row1 + 1; row <= Area.Row2; row++)
            {
                bool shown = columns.All(c => Matches(row, Area.Column1 + (int)c.ColumnId!.Value, c));
                if (shown && _sheet.FindRow(row) == null) continue;
                _sheet.GetOrCreateRow(row).Hidden = shown ? null : true;
            }
            _sheet.Book.Touch(); // SUBTOTAL leaves out filtered rows
        }

        private bool Matches(int row, int column, S.FilterColumn condition)
        {
            var cell = _sheet.FindCell(row, column);
            var text = cell == null ? "" : _sheet.TextOf(cell, _sheet.Book.Styles.Read(_sheet.StyleOf(cell)).Format).Trim();
            if (condition.Filters is { } filters)
            {
                return text.Length == 0 ? filters.Blank?.Value == true : filters.Elements<S.Filter>().Any(f => string.Equals(f.Val?.Value?.Trim(), text, StringComparison.OrdinalIgnoreCase))
                    || filters.Elements<S.DateGroupItem>().Any(d => _sheet.GetValue(row, column) is DateTime date && Contains(d, date));
            }
            var custom = condition.CustomFilters!;
            var raw = cell == null ? null : _sheet.RawValue(cell);
            var results = custom.Elements<S.CustomFilter>().Select(f => Compare(raw, text, f.Operator?.InnerText ?? "equal", f.Val?.Value ?? ""));
            return custom.And?.Value == true ? results.All(r => r) : results.Any(r => r);
        }

        /// <summary>Whether a date lies within a year, a month, or any smaller part.</summary>
        private static bool Contains(S.DateGroupItem part, DateTime date)
            => part.Year!.Value == date.Year && (part.Month == null || part.Month.Value == date.Month) && (part.Day == null || part.Day.Value == date.Day)
                && (part.Hour == null || part.Hour.Value == date.Hour) && (part.Minute == null || part.Minute.Value == date.Minute) && (part.Second == null || part.Second.Value == date.Second);

        private static bool Compare(object? raw, string text, string comparison, string wanted)
        {
            bool isNumber = double.TryParse(wanted, NumberStyles.Float, CultureInfo.InvariantCulture, out double limit);
            if (comparison is "equal" or "notEqual")
            {
                bool equal = isNumber && raw is double number ? number == limit
                    : Regex.IsMatch(text, "^" + Regex.Replace(Regex.Escape(wanted), @"~\\([*?])|\\([*?])", m => m.Groups[1].Success ? "\\" + m.Groups[1].Value : m.Groups[2].Value == "*" ? ".*" : ".") + "$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                return equal == (comparison == "equal");
            }
            // Numbers and texts are never compared with each other.
            int order;
            if (isNumber) { if (raw is not double number) return false; order = number.CompareTo(limit); }
            else { if (raw is not string s) return false; order = string.Compare(s, wanted, StringComparison.CurrentCultureIgnoreCase); }
            return comparison switch { "greaterThan" => order > 0, "lessThan" => order < 0, "greaterThanOrEqual" => order >= 0, _ => order <= 0 };
        }

        private const string HiddenName = "_xlnm._FilterDatabase";

        internal static AutoFilter Create(SheetContext sheet, CellArea area)
        {
            foreach (var table in sheet.Part.TableDefinitionParts.Select(p => p.Table!))
                if (CellArea.Parse(table.Reference!.Value!).Intersects(area)) throw new InvalidOperationException($"The table '{table.DisplayName?.Value}' has a filter of its own.");
            Remove(sheet);
            var element = sheet.AddElement(new S.AutoFilter { Reference = area.ToString() });
            // Excel finds the list by a hidden name.
            var address = FormulaRewriter.QuoteSheet(sheet.Name) + "!" + new FormulaRef(area, area.IsSingleCell ? FormulaRef.Notation.Cell : FormulaRef.Notation.Range, true, true, true, true);
            sheet.Book.SetLocalName(sheet, HiddenName, address);
            foreach (var name in sheet.Book.Xml.DefinedNames!.Elements<S.DefinedName>().Where(n => n.Name?.Value == HiddenName)) name.Hidden = true;
            return new AutoFilter(sheet, element);
        }

        internal static void Remove(SheetContext sheet)
        {
            if (sheet.Xml.GetFirstChild<S.AutoFilter>() is not { } filter) return;
            var area = CellArea.Parse(filter.Reference!.Value!);
            sheet.Anchors.Remember();
            if (filter.HasChildren) for (int row = area.Row1 + 1; row <= area.Row2; row++) if (sheet.FindRow(row) is { } r) r.Hidden = null;
            filter.Remove();
            sheet.Book.SetLocalName(sheet, HiddenName, null);
            sheet.Book.Touch();
        }
    }

    public partial class Sheet
    {
        /// <summary>The filter of the sheet, or null. Tables have filters of their own; see <see cref="ExcelTable.AutoFilter"/>.</summary>
        public AutoFilter? AutoFilter => _sheet.Xml.GetFirstChild<S.AutoFilter>() is { } element ? new AutoFilter(_sheet, element) : null;

        /// <summary>Remove the filter of the sheet and show its rows.</summary>
        public void RemoveAutoFilter() => ExcelWork.AutoFilter.Remove(_sheet);
    }

    public partial class Range
    {
        /// <summary>Add filter buttons to the first row. A sheet can have one filter besides those of its tables.</summary>
        public AutoFilter SetAutoFilter() => AutoFilter.Create(_sheet, Area);
    }
}
