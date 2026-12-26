using System.Globalization;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal.Calculation;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    internal static partial class PivotStore
    {
        /// <summary>A line of a pivot table as its file describes it.</summary>
        /// <param name="Items">The items by the numbers of their fields.</param>
        /// <param name="Innermost">The field of the last of the items, or null for a grand total.</param>
        private readonly record struct LineItems(Dictionary<int, int> Items, int? Innermost, int Value, bool HasValues);

        private static List<LineItems> LinesOf(S.PivotTableDefinition d, bool isRow)
        {
            var fields = (isRow ? d.RowFields?.Elements<S.Field>() : d.ColumnFields?.Elements<S.Field>())?.Select(f => f.Index!.Value).ToList() ?? [];
            var definitions = d.PivotFields!.Elements<S.PivotField>().ToList();
            int valueLevel = fields.IndexOf(-2);
            var result = new List<LineItems>();
            var path = new List<int>();
            foreach (var line in (isRow ? d.RowItems?.Elements<S.RowItem>() : d.ColumnItems?.Elements<S.RowItem>()) ?? [])
            {
                bool isData = line.ItemType?.Value is not { } type || type == S.ItemValues.Data;
                int kept = Math.Min((int)(line.RepeatedItemCount?.Value ?? 0), path.Count);
                path = [.. path.Take(kept), .. line.Elements<S.MemberPropertyIndex>().Select(x => x.Val?.Value ?? 0)];
                bool isGrand = line.ItemType?.Value is { } kind && kind == S.ItemValues.Grand;
                var items = new Dictionary<int, int>();
                int? innermost = null;
                if (!isGrand) for (int l = 0; l < Math.Min(path.Count, fields.Count); l++) if (l != valueLevel) items[(innermost = fields[l]).Value] = path[l];
                bool hasValues = line.ItemType?.Value is not { } blank || blank != S.ItemValues.Blank;
                if (isData && path.Count < fields.Count)
                {
                    // The line of a group has values only when its subtotal is at the top.
                    var last = path.Count == 0 || path.Count - 1 == valueLevel ? null : definitions[fields[path.Count - 1]];
                    hasValues = last != null && valueLevel < path.Count && last.DefaultSubtotal?.Value != false && last.SubtotalTop?.Value != false && last.Outline?.Value != false;
                }
                result.Add(new LineItems(items, innermost, (int)(line.Index?.Value ?? 0), hasValues));
            }
            return result;
        }

        /// <summary>The cell of a pivot table that shows a value for some items, or null when there is none.</summary>
        /// <param name="value">The name of the value, or its column.</param>
        /// <param name="pairs">Fields and items.</param>
        public static (int row, int column)? Find(SheetContext sheet, int row, int column, string value, IReadOnlyList<(string field, object? item)> pairs)
        {
            var found = sheet.Part.PivotTableParts.LastOrDefault(p => p.PivotTableDefinition?.Location?.Reference != null && CellsOf(p.PivotTableDefinition!).Any(a => a.Row1 <= row && row <= a.Row2 && a.Column1 <= column && column <= a.Column2));
            if (found?.PivotTableDefinition is not { } d || found.PivotTableCacheDefinitionPart?.PivotCacheDefinition?.CacheFields is not { } cacheFields) return null;
            var columns = cacheFields.Elements<S.CacheField>().ToList();
            var definitions = d.PivotFields!.Elements<S.PivotField>().ToList();
            string NameOf(int index) => SharedStringStore.Decode(columns[index].Name?.Value ?? "");

            var data = d.DataFields?.Elements<S.DataField>().ToList() ?? [];
            int wanted = data.FindIndex(f => Same(f.Name?.Value, value));
            if (wanted < 0)
            {
                var same = data.Where(f => Same(NameOf((int)f.Field!.Value), value)).ToList();
                if (same.Count == 0) return null;
                wanted = data.IndexOf(same[0]);
            }

            var items = new Dictionary<int, int>();
            var filters = new Dictionary<int, bool>();
            var shown = (d.RowFields?.Elements<S.Field>() ?? []).Concat(d.ColumnFields?.Elements<S.Field>() ?? []).Select(f => f.Index!.Value).Where(i => i >= 0).ToHashSet();
            foreach (var (name, item) in pairs)
            {
                int field = definitions.FindIndex(f => Same(f.Name?.Value, name));
                if (field < 0) field = columns.FindIndex(c => Same(SharedStringStore.Decode(c.Name?.Value ?? ""), name));
                if (field < 0) return null;
                if (!shown.Contains(field))
                {
                    // A filter of the whole table: its values belong to an item only when that is the only one selected.
                    if (d.PageFields?.Elements<S.PageField>().FirstOrDefault(f => f.Field?.Value == field) is not { Item.Value: var selected }) return null;
                    if (IndexOf(sheet.Book, columns[field], definitions[field], item, d.DataCaption?.Value == "値") is not { } given) return null;
                    // Of several items of one filter it is enough that one is the selected one.
                    filters[field] = filters.GetValueOrDefault(field) || given == (int)selected;
                    continue;
                }
                if (IndexOf(sheet.Book, columns[field], definitions[field], item, d.DataCaption?.Value == "値") is not { } index || !items.TryAdd(field, index) && items[field] != index) return null;
            }

            if (filters.ContainsValue(false)) return null;

            var (rows, across) = (LinesOf(d, true), LinesOf(d, false));
            var body = CellArea.Parse(d.Location!.Reference!.Value!);
            int top = body.Row1 + (int)(d.Location.FirstDataRow?.Value ?? 1), left = body.Column1 + (int)(d.Location.FirstDataColumn?.Value ?? 1);
            var rowFields = (d.RowFields?.Elements<S.Field>() ?? []).Select(f => f.Index!.Value).ToHashSet();
            var (inRows, inColumns) = (items.Where(i => rowFields.Contains(i.Key)).ToList(), items.Where(i => !rowFields.Contains(i.Key)).ToList());
            // The items of outer fields may be left out, as long as only one line remains.
            static bool Fits(LineItems line, List<KeyValuePair<int, int>> wanted)
                => line.HasValues && (line.Innermost is { } last ? wanted.Any(w => w.Key == last) : wanted.Count == 0) && wanted.All(w => line.Items.TryGetValue(w.Key, out int at) && at == w.Value);
            (int r, int c)? result = null;
            for (int r = 0; r < rows.Count; r++)
            {
                if (!Fits(rows[r], inRows)) continue;
                for (int c = 0; c < across.Count; c++)
                {
                    if (Math.Max(rows[r].Value, across[c].Value) != wanted || !Fits(across[c], inColumns)) continue;
                    if (result is not { } first) result = (r, c);
                    else if (!SameItems(rows[first.r], rows[r]) || !SameItems(across[first.c], across[c])) return null;
                }
            }
            return result is { } cell ? (top + cell.r, left + cell.c) : null;
        }

        private static bool SameItems(LineItems a, LineItems b) => a.Items.Count == b.Items.Count && a.Items.All(i => b.Items.TryGetValue(i.Key, out int at) && at == i.Value);

        /// <summary>The place of an item in the list of a field.</summary>
        private static int? IndexOf(WorkbookContext book, S.CacheField column, S.PivotField field, object? wanted, bool isJapanese)
        {
            var values = (column.FieldGroup?.GetFirstChild<S.GroupItems>() ?? (DocumentFormat.OpenXml.OpenXmlCompositeElement?)column.SharedItems)?.ChildElements.Select(ValueOf).ToList() ?? [];
            var format = column.NumberFormatId?.Value is > 0 and var id ? book.Styles.CodeOf(id) ?? "" : "";
            var items = field.Items?.Elements<S.Item>().ToList() ?? [];
            object? At(int i) => items[i].Index?.Value is { } x && x < values.Count ? values[(int)x] : null;
            var places = Enumerable.Range(0, items.Count).Where(i => items[i].Index != null).ToList();
            string text = wanted switch { double n => n.ToString("R", CultureInfo.InvariantCulture), bool b => b ? "TRUE" : "FALSE", null => "", _ => wanted.ToString()! };
            if (wanted is double given && column.FieldGroup?.GetFirstChild<S.RangeProperties>() is { } range) return PlaceOf(range, given) is { } place ? places.Where(i => items[i].Index!.Value == place).Select(i => (int?)i).FirstOrDefault() : null;
            foreach (int i in places)
            {
                if (wanted is double number && At(i) switch { double d => d, DateTime t => t.ToOADate(), _ => (double?)null } is { } own && own == number) return i;
                if (Same(items[i].ItemName?.Value ?? CaptionOf(At(i), format, isJapanese), text)) return i;
            }
            if (wanted is string && places.Any(i => At(i) is DateTime) && DateTime.TryParse(text, CultureInfo.CurrentCulture, out var date))
                return places.Where(i => At(i) is DateTime t && t == date).Select(i => (int?)i).FirstOrDefault();
            return null;
        }

        /// <summary>The group a number stands for: ranges go by their lower bound, months and the like by their number, and ranges of days by a day in them.</summary>
        private static uint? PlaceOf(S.RangeProperties range, double number)
        {
            string kind = range.GroupBy?.InnerText ?? "range";
            double interval = range.GroupInterval?.Value ?? 1;
            double place;
            if (kind == "range")
            {
                // The number has to be the bound itself in all 15 digits, except that Excel takes one less than a width below the first bound for that bound.
                double start = range.StartNumber?.Value ?? 0, steps = (number - start) / interval, nearest = Math.Round(steps);
                static string Digits(double n) => n.ToString("E14", CultureInfo.InvariantCulture);
                if (Digits(start + nearest * interval) == Digits(number)) place = nearest + 1;
                else if (steps < 0) place = Math.Truncate(steps) + 1;
                else return null;
            }
            else
            {
                double first = range.StartDate?.Value.ToOADate() ?? 0;
                place = kind switch
                {
                    "years" => Math.Truncate(number) - DateTime.FromOADate(first).Year + 1,
                    "quarters" or "months" => Math.Truncate(number),
                    "days" => interval > 1 ? Math.Truncate((number - Math.Floor(first)) / interval) + 1 : Math.Truncate(number),
                    _ => Math.Truncate(number) + 1, // Hours, minutes and seconds begin with 0.
                };
            }
            return place is >= 0 and <= uint.MaxValue ? (uint)place : null;
        }
    }
}
