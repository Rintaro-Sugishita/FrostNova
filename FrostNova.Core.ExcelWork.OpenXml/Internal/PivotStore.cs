using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal.Calculation;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Pivot tables: the copy of the source ("cache"), the definition and the cells. All three are written as Excel does
    /// after a refresh, so the table is complete even where nothing refreshes it.
    /// </summary>
    internal static class PivotStore
    {
        #region source

        /// <summary>A column of the source. Values are null, double, DateTime, string, bool or an error.</summary>
        private sealed class Column(string name)
        {
            public string Name { get; } = name;
            public List<object?> Values { get; } = [];
            public string DateFormat = "";
            /// <summary>How this column was made from another one, for fields that group values.</summary>
            public Grouping? Group;
            /// <summary>The distinct values in order of appearance, and which of them each row has.</summary>
            public List<object?> Items = [];
            public int[] Indexes = [];

            public void Share()
            {
                if (Indexes.Length > 0) return;
                var known = new Dictionary<object, int>(new ItemComparer());
                Indexes = new int[Values.Count];
                for (int i = 0; i < Indexes.Length; i++)
                {
                    var key = Values[i] ?? DBNull.Value;
                    if (!known.TryGetValue(key, out int index))
                    {
                        known[key] = index = Items.Count;
                        Items.Add(Values[i]);
                    }
                    Indexes[i] = index;
                }
            }
        }

        /// <summary>Ranges of the values of a column. Dates are given by their serial numbers.</summary>
        private sealed record Grouping(Column Base, PivotGrouping Kind, double Interval, double Start, double End);

        /// <summary>The first and last date, or number, that groups have to cover.</summary>
        private static (DateTime first, DateTime end) Bounds(List<DateTime> dates)
        {
            var last = dates.Max();
            // A last day without a time counts to its end.
            return (dates.Min(), last.TimeOfDay == TimeSpan.Zero ? last.AddDays(1) : last);
        }

        /// <summary>A column of groups, whose items are captions in a fixed order.</summary>
        private static Column Grouped(Column source, PivotField field, bool isJapanese)
        {
            source.Share();
            Column result;
            if (field.GroupBy == PivotGrouping.Numbers)
            {
                if (source.Values.Any(v => v is not double) || source.Values.Count == 0) throw new ArgumentException($"The column '{field.Column}' cannot be grouped, because it holds something other than numbers.");
                double width = field.GroupInterval, low = source.Values.Cast<double>().Min(), high = source.Values.Cast<double>().Max();
                if (!(width > 0)) throw new ArgumentException("The width of groups must be above zero.");
                double start = field.GroupStart ?? Math.Floor(low / width) * width, end = field.GroupEnd ?? Math.Max(Math.Ceiling(high / width) * width, start + width);
                if (end <= start || (end - start) / width > 30000) throw new ArgumentException($"The groups of '{field.Column}' from {start} to {end} are not possible.");
                result = new Column(source.Name) { Group = new Grouping(source, field.GroupBy, width, start, end) };
                // Whole numbers have ranges that do not touch.
                bool isWhole = source.Values.Cast<double>().Concat([width, start, end]).All(n => n == Math.Floor(n));
                int count = (int)Math.Ceiling((end - start) / width - 1e-9);
                static string Text(double n) => DisplayText.General(n);
                result.Items.Add("<" + Text(start));
                for (int i = 0; i < count; i++)
                {
                    double from = start + i * width, to = from + width;
                    bool isLast = i == count - 1;
                    result.Items.Add(isWhole ? $"{Text(from)}-{Text(isLast ? to : to - 1)}" : $"{Text(from)}-{Text(to)}");
                }
                result.Items.Add(">" + Text(start + count * width));
                result.Indexes = source.Values.Cast<double>().Select(n => n < start ? 0 : n > end ? count + 1 : Math.Min(count, 1 + (int)Math.Floor((n - start) / width + 1e-9))).ToArray();
                return result;
            }

            if (source.Values.Any(v => v is not (null or DateTime)) || !source.Values.OfType<DateTime>().Any()) throw new ArgumentException($"The column '{field.Column}' cannot be grouped, because it holds something other than dates.");
            var (first, last) = Bounds(source.Values.OfType<DateTime>().ToList());
            var (japanese, english) = field.GroupBy switch { PivotGrouping.Years => ("年", "Years"), PivotGrouping.Quarters => ("四半期", "Quarters"), PivotGrouping.Months => ("月", "Months"), _ => ("日", "Days") };
            string Day(DateTime d) => d.ToString(isJapanese ? "yyyy/M/d" : "M/d/yyyy", CultureInfo.InvariantCulture);
            double days = field.GroupBy == PivotGrouping.Days ? Math.Max(1, Math.Floor(field.GroupInterval)) : 1;
            result = new Column($"{(isJapanese ? japanese : english)} ({source.Name})") { Group = new Grouping(source, field.GroupBy, days, first.ToOADate(), last.ToOADate()) };
            result.Items.Add("<" + Day(first));
            Func<DateTime, int> place;
            var months = CultureInfo.InvariantCulture.DateTimeFormat;
            switch (field.GroupBy)
            {
                case PivotGrouping.Years:
                    for (int y = first.Year; y <= last.Year; y++) result.Items.Add(isJapanese ? $"{y}年" : y.ToString(CultureInfo.InvariantCulture));
                    place = d => d.Year - first.Year + 1;
                    break;
                case PivotGrouping.Quarters:
                    for (int q = 1; q <= 4; q++) result.Items.Add(isJapanese ? $"第{q}四半期" : $"Qtr{q}");
                    place = d => (d.Month + 2) / 3;
                    break;
                case PivotGrouping.Months:
                    for (int m = 1; m <= 12; m++) result.Items.Add(isJapanese ? $"{m}月" : months.GetAbbreviatedMonthName(m));
                    place = d => d.Month;
                    break;
                case PivotGrouping.Days when days > 1:
                    for (var d = first.Date; d < last; d = d.AddDays(days))
                    {
                        var to = d.AddDays(days - 1);
                        var end = last.TimeOfDay == TimeSpan.Zero ? last.AddDays(-1) : last.Date;
                        result.Items.Add($"{Day(d)} - {Day(to < end ? to : end)}");
                    }
                    place = d => (int)((d.Date - first.Date).TotalDays / days) + 1;
                    break;
                default:
                    for (var d = new DateTime(2024, 1, 1); d.Year == 2024; d = d.AddDays(1)) result.Items.Add(isJapanese ? $"{d.Month}月{d.Day}日" : $"{d.Day}-{months.GetAbbreviatedMonthName(d.Month)}");
                    place = d => new DateTime(2024, d.Month, d.Day).DayOfYear;
                    break;
            }
            result.Items.Add(">" + Day(last));
            result.Indexes = source.Values.Select(v => v is DateTime d ? place(d) : 0).ToArray();
            return result;
        }

        private sealed class ItemComparer : IEqualityComparer<object>
        {
            public new bool Equals(object? a, object? b) => a is string s && b is string t ? string.Equals(s, t, StringComparison.OrdinalIgnoreCase) : object.Equals(a, b);
            public int GetHashCode(object o) => o is string s ? StringComparer.OrdinalIgnoreCase.GetHashCode(s) : o.GetHashCode();
        }

        /// <summary>The cells a cache refers to by address, table or defined name, or null.</summary>
        public static (SheetContext sheet, CellArea area)? SourceOf(WorkbookContext book, S.PivotCacheDefinition cache)
        {
            if (cache.CacheSource?.Type?.Value != S.SourceValues.Worksheet || cache.CacheSource.GetFirstChild<S.WorksheetSource>() is not { } source || source.Id != null) return null;
            SheetContext? Named(string? name) => book.Sheets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (source.Reference?.Value is { } reference) return Named(source.Sheet?.Value) is { } sheet && CellArea.TryParse(reference, out var area) ? (sheet, area) : null;
            foreach (var s in book.Sheets)
            {
                if (s.Part.TableDefinitionParts.Select(p => p.Table!).FirstOrDefault(t => string.Equals(t.DisplayName?.Value, source.Name?.Value, StringComparison.OrdinalIgnoreCase)) is not { } table) continue;
                var all = CellArea.Parse(table.Reference!.Value!);
                return (s, all with { Row2 = all.Row2 - (int)(table.TotalsRowCount?.Value ?? 0) });
            }
            var name = book.Xml.DefinedNames?.Elements<S.DefinedName>().FirstOrDefault(d => string.Equals(d.Name?.Value, source.Name?.Value, StringComparison.OrdinalIgnoreCase))?.Text;
            int mark = name?.LastIndexOf('!') ?? -1;
            return mark > 0 && Named(name![..mark].Trim('\'').Replace("''", "'")) is { } target && CellArea.TryParse(name[(mark + 1)..], out var cells) ? (target, cells) : null;
        }

        private static List<Column> Read(SheetContext sheet, CellArea area)
        {
            if (sheet.UsedArea() is { } used && area.Row2 > used.Row2) area = area with { Row2 = Math.Max(area.Row1 + 1, used.Row2) };
            if (area.Row2 <= area.Row1) throw new ArgumentException("The source of a pivot table needs a row with the column names and at least one row of data.");
            if (sheet.StoredCells(area).Any(c => c.cell.CellFormula != null))
            {
                sheet.Book.Calculate();
                if (sheet.Book.Uncalculated.FirstOrDefault(u => u.SheetName == sheet.Name && area.Contains(CellArea.Parse(u.Address))) is { } unknown)
                    throw new NotSupportedException($"The source cell {unknown.Address} holds a formula this library cannot calculate: {unknown.Reason}");
            }
            var columns = new List<Column>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int c = area.Column1; c <= area.Column2; c++)
            {
                var cell = sheet.Peek(area.Row1, c);
                var text = cell == null ? "" : sheet.TextOf(cell, sheet.Book.Styles.Read(sheet.StyleOf(cell)).Format);
                if (text.Length == 0) throw new ArgumentException($"The source column {ExcelFunctions.GetColumnName(c)} has no name in its first row.");
                var name = text;
                for (int n = 2; !names.Add(name); n++) name = text + n;
                var column = new Column(name);
                column.Values.AddRange(new object?[area.Row2 - area.Row1]);
                columns.Add(column);
            }
            foreach (var (row, c, cell) in sheet.ReadCells(area))
            {
                if (row == area.Row1) continue;
                var value = sheet.RawValue(cell);
                var column = columns[c - area.Column1];
                if (value is double d && sheet.Book.Styles.IsDate(sheet.StyleOf(cell)) && d + (sheet.Book.Uses1904 ? 1462 : 0) is >= 0 and < 2958466 and var serial)
                {
                    value = DateTime.FromOADate(serial);
                    if (column.DateFormat.Length == 0) column.DateFormat = sheet.Book.Styles.Read(sheet.StyleOf(cell)).Format;
                }
                column.Values[row - area.Row1 - 1] = value;
            }
            return columns;
        }

        #endregion

        #region public operations

        public static PivotTable Create(SheetContext source, CellArea area, string? table, Range destination, PivotOptions options)
        {
            var sheet = destination.Context;
            if (sheet.Book != source.Book) throw new ArgumentException("The pivot table must be in the workbook of its source.", nameof(destination));
            var book = sheet.Book;
            var used = book.Sheets.SelectMany(s => s.Part.PivotTableParts).Select(p => p.PivotTableDefinition!.Name?.Value ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = options.Name;
            if (name == null)
            {
                int n = 1;
                while (used.Contains("PivotTable" + n)) n++;
                name = "PivotTable" + n;
            }
            else if (used.Contains(name)) throw new ArgumentException($"The name '{name}' is already in use.", nameof(options));
            var report = new Report(book, Read(source, area), options);
            int top = destination.Area.Row1 + (options.Filters.Count > 0 ? options.Filters.Count + 1 : 0);
            CheckRoom(sheet, report.AreaAt(top, destination.Area.Column1), [], null);

            var part = sheet.Part.AddNewPart<PivotTablePart>();
            var cache = book.Part.AddNewPart<PivotTableCacheDefinitionPart>();
            part.AddPart(cache);
            var caches = book.Xml.PivotCaches ??= new S.PivotCaches();
            uint id = caches.Elements<S.PivotCache>().Select(c => c.CacheId?.Value ?? 0).DefaultIfEmpty(0u).Max() + 1;
            caches.AppendChild(new S.PivotCache { CacheId = id, Id = book.Part.GetIdOfPart(cache) });
            var from = table != null ? new S.WorksheetSource { Name = table } : new S.WorksheetSource { Reference = area.ToString(), Sheet = source.Name };
            cache.PivotCacheDefinition = new S.PivotCacheDefinition(new S.CacheSource(from) { Type = S.SourceValues.Worksheet })
            {
                RefreshOnLoad = options.RefreshOnOpen ? true : null, CreatedVersion = 6, RefreshedVersion = 6, MinRefreshableVersion = 3,
            };
            part.PivotTableDefinition = new S.PivotTableDefinition { Name = name, CacheId = id };
            report.WriteCache(cache);
            report.WriteDefinition(part.PivotTableDefinition, top, destination.Area.Column1);
            report.WriteCells(sheet, top, destination.Area.Column1);
            return new PivotTable(sheet, part);
        }

        public static void Refresh(SheetContext sheet, PivotTablePart part)
        {
            var cache = part.PivotTableCacheDefinitionPart!;
            var definition = part.PivotTableDefinition!;
            if (sheet.Book.Sheets.SelectMany(s => s.Part.PivotTableParts).Any(p => p != part && p.PivotTableCacheDefinitionPart == cache)) throw Unknown("a source shared with another pivot table");
            if (SourceOf(sheet.Book, cache.PivotCacheDefinition!) is not var (source, area)) throw Unknown("a source outside this workbook");
            var options = OptionsOf(sheet.Book, definition, cache.PivotCacheDefinition!);
            var report = new Report(sheet.Book, Read(source, area), options);
            var old = CellsOf(definition);
            var body = CellArea.Parse(definition.Location!.Reference!.Value!);
            var now = report.AreaAt(body.Row1, body.Column1);
            CheckRoom(sheet, now, old, part);
            foreach (var part1 in old) Clear(sheet, part1);
            report.WriteCache(cache);
            report.WriteDefinition(definition, body.Row1, body.Column1);
            report.WriteCells(sheet, body.Row1, body.Column1);
        }

        public static void Delete(SheetContext sheet, PivotTablePart part)
        {
            foreach (var area in CellsOf(part.PivotTableDefinition!)) Clear(sheet, area);
            var cache = part.PivotTableCacheDefinitionPart;
            sheet.Part.DeletePart(part);
            if (cache == null || sheet.Book.Sheets.SelectMany(s => s.Part.PivotTableParts).Any(p => p.PivotTableCacheDefinitionPart == cache)) return;
            var id = sheet.Book.Part.GetIdOfPart(cache);
            var caches = sheet.Book.Xml.PivotCaches;
            foreach (var entry in caches?.Elements<S.PivotCache>().Where(c => c.Id?.Value == id).ToList() ?? []) entry.Remove();
            if (caches is { HasChildren: false }) caches.Remove();
            sheet.Book.Part.DeletePart(cache);
        }

        /// <summary>The table and its filters.</summary>
        private static List<CellArea> CellsOf(S.PivotTableDefinition definition)
        {
            var body = CellArea.Parse(definition.Location!.Reference!.Value!);
            int filters = definition.PageFields?.ChildElements.Count ?? 0;
            return filters == 0 ? [body] : [body, new CellArea(body.Row1 - filters - 1, body.Column1, body.Row1 - 2, body.Column1 + 1)];
        }

        private static void Clear(SheetContext sheet, CellArea area)
        {
            sheet.Book.Touch();
            foreach (var (_, _, cell) in sheet.CellsIn(area))
            {
                sheet.Clear(cell);
                if (cell.StyleIndex != null) cell.StyleIndex = sheet.Book.Styles.Derive(cell.StyleIndex.Value, new StyleChange { PivotButton = false, Format = "General", Horizontal = HorizontalAlignment.General, Indent = 0 });
            }
        }

        private static void CheckRoom(SheetContext sheet, List<CellArea> areas, List<CellArea> own, PivotTablePart? except)
        {
            foreach (var area in areas)
            {
                if (area.Row2 > ExcelOperator.MAX_ROW_COUNT || area.Column2 > ExcelOperator.MAX_COLUMN) throw new InvalidOperationException("The pivot table does not fit on the sheet.");
                TableStore.CheckFree(sheet, area, null, except);
                foreach (var (row, column, cell) in sheet.CellsIn(area))
                {
                    if (cell.CellValue == null && cell.CellFormula == null && cell.InlineString == null) continue;
                    var at = new CellArea(row, column, row, column);
                    if (!own.Any(o => o.Contains(at))) throw new InvalidOperationException($"The pivot table needs the cells {area}, but {at} is not empty.");
                }
            }
        }

        private static NotSupportedException Unknown(string feature) => new($"The pivot table uses {feature}, which this library cannot lay out. Set RefreshOnOpen to let Excel do it.");

        #endregion

        #region reading a definition

        private static readonly (PivotFunction function, S.DataConsolidateFunctionValues xml, string japanese, string english)[] Functions =
        [
            (PivotFunction.Sum, S.DataConsolidateFunctionValues.Sum, "合計", "Sum"), (PivotFunction.Count, S.DataConsolidateFunctionValues.Count, "個数", "Count"),
            (PivotFunction.Average, S.DataConsolidateFunctionValues.Average, "平均", "Average"), (PivotFunction.Max, S.DataConsolidateFunctionValues.Maximum, "最大", "Max"),
            (PivotFunction.Min, S.DataConsolidateFunctionValues.Minimum, "最小", "Min"), (PivotFunction.Product, S.DataConsolidateFunctionValues.Product, "積", "Product"),
            (PivotFunction.CountNumbers, S.DataConsolidateFunctionValues.CountNumbers, "数値の個数", "Count"), (PivotFunction.StdDev, S.DataConsolidateFunctionValues.StandardDeviation, "標本標準偏差", "StdDev"),
            (PivotFunction.StdDevP, S.DataConsolidateFunctionValues.StandardDeviationP, "標準偏差", "StdDevp"), (PivotFunction.Var, S.DataConsolidateFunctionValues.Variance, "標本分散", "Var"),
            (PivotFunction.VarP, S.DataConsolidateFunctionValues.VarianceP, "分散", "Varp"),
        ];

        private static object? ValueOf(OpenXmlElement item) => item switch
        {
            S.NumberItem n => n.Val!.Value, S.StringItem s => SharedStringStore.Decode(s.Val!.Value!), S.DateTimeItem d => d.Val!.Value, S.BooleanItem b => b.Val!.Value,
            S.ErrorItem e => new ExcelError(e.Val!.Value!), S.MissingItem => null, _ => throw Unknown("an unknown kind of item"),
        };

        /// <summary>The options that lead to a definition, or an exception when some part of it has no option.</summary>
        private static PivotOptions OptionsOf(WorkbookContext book, S.PivotTableDefinition d, S.PivotCacheDefinition cache)
        {
            var columns = cache.CacheFields!.Elements<S.CacheField>().ToList();
            var fields = d.PivotFields!.Elements<S.PivotField>().ToList();
            // Groups as Excel makes them: fields of their own for dates, and ranges within the field for numbers.
            if (columns.Any(c => c.FieldGroup is { } g && (g.ChildElements.Any(x => x.LocalName == "discretePr") || g.GetFirstChild<S.RangeProperties>() is { } range && (c.DatabaseField?.Value == false) == ((range.GroupBy?.InnerText ?? "range") == "range")
                || g.GetFirstChild<S.RangeProperties>()?.GroupBy?.InnerText is "hours" or "minutes" or "seconds" || g.GetFirstChild<S.RangeProperties>() == null && g.ParentId == null))) throw Unknown("groups of this kind");
            if (columns.Any(c => c.Formula != null || c.DatabaseField?.Value == false && c.FieldGroup == null) || cache.CalculatedItems != null) throw Unknown("calculated fields");
            if (cache.PivotHierarchies() || d.PivotFilters != null) throw Unknown("filters by value or label");
            if (d.Formats != null || d.ConditionalFormats != null || d.ChartFormats != null) throw Unknown("formats of its own");
            if (d.DataOnRows?.Value == true || d.RowFields?.Elements<S.Field>().Any(f => f.Index?.Value == -2) == true) throw Unknown("values arranged in rows");
            if (d.RowFields == null || d.DataFields == null) throw Unknown("no row fields or no values");
            if (d.ColumnFields?.ChildElements.Count == 1 && d.DataFields.ChildElements.Count > 1 && d.ColumnFields.Elements<S.Field>().First().Index?.Value == -2 && d.Descendants<DocumentFormat.OpenXml.Office2010.Excel.PivotTableDefinition>().FirstOrDefault()?.HideValuesRow?.Value != true || d.RowHeaderCaption != null || d.ColumnHeaderCaption != null || d.GrandTotalCaption != null || d.ShowMissing?.Value == false || d.MissingCaption != null || d.ErrorCaption != null || d.ShowError?.Value == true
                || d.PageOverThenDown?.Value == true || d.PageWrap?.Value > 0 || d.MergeItem?.Value == true || d.GridDropZones?.Value == true || d.ShowHeaders?.Value == false || d.Indent?.Value is > 0 and not 127) throw Unknown("display options");
            var used = d.RowFields.Elements<S.Field>().Concat(d.ColumnFields?.Elements<S.Field>() ?? []).Where(f => f.Index!.Value >= 0).Select(f => fields[f.Index!.Value]).ToList();
            bool isCompact = used.All(f => f.Compact?.Value != false), isOutline = used.All(f => f.Outline?.Value != false);
            if (!isCompact && used.Any(f => f.Compact?.Value != false) || !isOutline && used.Any(f => f.Outline?.Value != false) || isCompact && !isOutline) throw Unknown("different layouts for its fields");

            PivotField Field(int index, int? selected = null)
            {
                var f = fields[index];
                if (f.Name != null || f.SubtotalCaption != null) throw Unknown("captions of its own");
                if (f.SumSubtotal?.Value == true || f.CountSubtotal?.Value == true || f.CountASubtotal?.Value == true || f.AverageSubTotal?.Value == true || f.MaxSubtotal?.Value == true || f.MinSubtotal?.Value == true || f.ApplyProductInSubtotal?.Value == true
                    || f.ApplyStandardDeviationInSubtotal?.Value == true || f.ApplyStandardDeviationPInSubtotal?.Value == true || f.ApplyVarianceInSubtotal?.Value == true || f.ApplyVariancePInSubtotal?.Value == true) throw Unknown("subtotals of a different kind");
                if (f.AutoSortScope != null || f.AutoShow?.Value == true || f.ShowAll?.Value != false && f.ShowAll != null || f.InsertBlankRow?.Value == true || f.InsertPageBreak?.Value == true || f.SubtotalTop?.Value == false || f.DataSourceSort?.Value == true) throw Unknown("options of a field");
                var group = columns[index].FieldGroup;
                var range = group?.GetFirstChild<S.RangeProperties>();
                var shared = (range != null ? group!.GetFirstChild<S.GroupItems>()! : (OpenXmlCompositeElement)columns[index].SharedItems!).ChildElements.Select(ValueOf).ToList();
                bool isNumber = range != null && columns[index].DatabaseField?.Value != false;
                var items = f.Items!.Elements<S.Item>().Where(i => i.Index != null).ToList();
                if (items.Any(i => i.HideDetails?.Value == false || i.GetAttributes().Any(a => a.LocalName == "n"))) throw Unknown("collapsed items or captions of its own");
                var only = selected is { } s ? [items[s]] : items.Any(i => i.Hidden?.Value == true) ? items.Where(i => i.Hidden?.Value != true).ToList() : null;
                return new PivotField(SharedStringStore.Decode(columns[range != null && !isNumber ? (int)group!.Base!.Value : index].Name!.Value!))
                {
                    GroupBy = range == null ? PivotGrouping.None : isNumber ? PivotGrouping.Numbers : range.GroupBy!.InnerText switch { "years" => PivotGrouping.Years, "quarters" => PivotGrouping.Quarters, "months" => PivotGrouping.Months, _ => PivotGrouping.Days },
                    GroupInterval = range?.GroupInterval?.Value ?? 1, GroupStart = isNumber && range!.AutoStart?.Value == false ? range.StartNumber?.Value : null, GroupEnd = isNumber && range!.AutoEnd?.Value == false ? range.EndNum?.Value : null,
                    HasSubtotal = f.DefaultSubtotal?.Value != false,
                    Sort = f.SortType?.Value is { } sort && sort == S.FieldSortValues.Ascending ? PivotSort.Ascending : f.SortType?.Value is { } sort2 && sort2 == S.FieldSortValues.Descending ? PivotSort.Descending : PivotSort.Source,
                    Order = items.Select(i => shared[(int)i.Index!.Value]).ToList(), Only = only?.Select(i => shared[(int)i.Index!.Value]).ToList(),
                };
            }

            return new PivotOptions
            {
                Name = d.Name?.Value,
                Rows = d.RowFields.Elements<S.Field>().Select(f => Field(f.Index!.Value)).ToList(),
                Columns = d.ColumnFields?.Elements<S.Field>().Where(f => f.Index!.Value >= 0).Select(f => Field(f.Index!.Value)).ToList() ?? [],
                Filters = d.PageFields?.Elements<S.PageField>().Select(f => f.Hierarchy?.Value is null or -1 ? Field(f.Field!.Value, (int?)f.Item?.Value) : throw Unknown("an OLAP source")).ToList() ?? [],
                Values = d.DataFields.Elements<S.DataField>().Select(f =>
                {
                    var showAs = f.ShowDataAs?.InnerText switch { null or "normal" => PivotShowAs.Value, "percentOfTotal" => PivotShowAs.PercentOfTotal, "percentOfCol" => PivotShowAs.PercentOfColumn, "percentOfRow" => PivotShowAs.PercentOfRow, _ => throw Unknown("differences or running totals") };
                    if (f.Descendants().Any(e => e.LocalName == "dataField")) throw Unknown("ranks or percentages of a parent");
                    var function = f.Subtotal?.Value is { } xml ? Functions.First(p => p.xml == xml).function : PivotFunction.Sum;
                    return new PivotValue(SharedStringStore.Decode(columns[(int)f.Field!.Value].Name!.Value!), function) { Name = f.Name?.Value, ShowAs = showAs, Format = f.NumberFormatId?.Value is { } id && id != 0 ? book.Styles.CodeOf(id) ?? throw Unknown("an unknown number format") : null };
                }).ToList(),
                Layout = isCompact ? PivotLayout.Compact : isOutline ? PivotLayout.Outline : PivotLayout.Tabular,
                HasRowTotals = d.ColumnGrandTotals?.Value != false, HasColumnTotals = d.RowGrandTotals?.Value != false,
                StyleName = d.PivotTableStyle?.Name?.Value,
                Culture = CultureInfo.GetCultureInfo(d.DataCaption?.Value == "値" ? "ja" : "en"),
            };
        }

        private static bool PivotHierarchies(this S.PivotCacheDefinition cache) => cache.CacheHierarchies != null;

        #endregion

        /// <summary>The results of one group of rows for one value.</summary>
        private struct Tally
        {
            private int _count, _numbers;
            private double _sum, _mean, _squares, _min, _max, _product;
            private ExcelError? _error;

            public void Add(object? value)
            {
                if (value == null) return;
                _count++;
                if (value is ExcelError error) _error ??= error;
                double number = value switch { double d => d, DateTime t => t.ToOADate(), _ => double.NaN };
                if (double.IsNaN(number)) return;
                (_min, _max, _product) = _numbers == 0 ? (number, number, number) : (Math.Min(_min, number), Math.Max(_max, number), _product * number);
                _numbers++;
                _sum += number;
                double difference = number - _mean;
                _mean += difference / _numbers;
                _squares += difference * (number - _mean);
            }

            /// <summary>The result, or null when all cells are empty.</summary>
            public readonly object? Result(PivotFunction function)
            {
                if (_count == 0) return null;
                if (_error != null && function is not (PivotFunction.Count or PivotFunction.CountNumbers)) return _error;
                return function switch
                {
                    PivotFunction.Sum => _sum, PivotFunction.Count => (double)_count, PivotFunction.CountNumbers => (double)_numbers,
                    PivotFunction.Max => _max, PivotFunction.Min => _min, PivotFunction.Product => _product,
                    PivotFunction.Average when _numbers > 0 => _sum / _numbers,
                    PivotFunction.StdDev when _numbers > 1 => Math.Sqrt(_squares / (_numbers - 1)), PivotFunction.StdDevP when _numbers > 0 => Math.Sqrt(_squares / _numbers),
                    PivotFunction.Var when _numbers > 1 => _squares / (_numbers - 1), PivotFunction.VarP when _numbers > 0 => _squares / _numbers,
                    _ => ExcelError.Div0,
                };
            }
        }

        /// <summary>An item of a row or column field below the items of the fields before it.</summary>
        private sealed class Node(Node? parent, int position, int depth, int id)
        {
            public Node? Parent { get; } = parent;
            /// <summary>The place among the items of the field, which are sorted.</summary>
            public int Position { get; } = position;
            public int Depth { get; } = depth;
            public int Id { get; } = id;
            public SortedDictionary<int, Node> Children { get; } = [];
        }

        private enum LineKind { Item, Subtotal, Total }

        /// <summary>A row or column of the report. Items before <paramref name="Shared"/> are those of the line before.</summary>
        private sealed record Line(LineKind Kind, Node Node, int Shared, bool HasValues = true);

        private sealed class Axis
        {
            public required List<(PivotField field, Column column, List<int> order)> Fields { get; init; }
            public Node Root { get; } = new(null, 0, -1, 0);
            private int _count = 1;

            /// <summary>The groups a row of the source belongs to, from the whole down to the smallest.</summary>
            public void Find(int row, Node[] path)
            {
                var node = path[0] = Root;
                for (int i = 0; i < Fields.Count; i++)
                {
                    int position = Fields[i].order.IndexOf(Fields[i].column.Indexes[row]);
                    if (!node.Children.TryGetValue(position, out var child)) node.Children[position] = child = new Node(node, position, i, _count++);
                    path[i + 1] = node = child;
                }
            }

            public object? ItemOf(Node node) => Fields[node.Depth].column.Items[Fields[node.Depth].order[node.Position]];

            public List<Line> Lines(bool isTabular, bool hasTotal)
            {
                var result = new List<Line>();
                int changed = 0;
                void Add(Node node)
                {
                    foreach (var child in node.Children.Values)
                    {
                        int depth = child.Depth;
                        bool isLast = depth == Fields.Count - 1, hasSubtotal = Fields[depth].field.HasSubtotal;
                        if (isLast) result.Add(new Line(LineKind.Item, child, isTabular ? Math.Min(changed, depth) : depth));
                        else if (!isTabular) result.Add(new Line(LineKind.Item, child, depth, hasSubtotal));
                        changed = isLast ? depth : changed;
                        if (isLast) continue;
                        Add(child);
                        if (isTabular && hasSubtotal) result.Add(new Line(LineKind.Subtotal, child, depth));
                        changed = depth;
                    }
                }
                Add(Root);
                if (hasTotal) result.Add(new Line(LineKind.Total, Root, 0));
                return result;
            }

            public static Node AtDepth(Node node, int depth)
            {
                while (node.Depth > depth) node = node.Parent!;
                return node;
            }
        }

        /// <summary>A pivot table laid out in memory.</summary>
        private sealed class Report
        {
            private readonly WorkbookContext _book;
            private readonly List<Column> _columns;
            // Fields for groups of dates, which follow the columns of the source.
            private readonly List<Column> _groups = [];
            private readonly PivotOptions _options;
            private readonly Axis _rows, _across;
            private readonly List<(PivotField field, Column column, List<int> order)> _filters;
            private readonly List<(PivotValue value, Column column, string name, string? format)> _values = [];
            private readonly Dictionary<(int row, int column), Tally[]> _tallies = [];
            private readonly List<Line> _down, _right;
            private readonly bool _isJapanese;

            private bool IsCompact => _options.Layout == PivotLayout.Compact;
            private int HeaderRows => _across.Fields.Count == 0 ? 1 : 1 + _across.Fields.Count + (_values.Count > 1 ? 1 : 0);
            private int LabelColumns => IsCompact ? 1 : _rows.Fields.Count;

            public Report(WorkbookContext book, List<Column> columns, PivotOptions options)
            {
                (_book, _columns, _options) = (book, columns, options);
                _isJapanese = options.Culture.TwoLetterISOLanguageName == "ja";
                if (options.Rows.Count == 0 || options.Values.Count == 0) throw new ArgumentException("A pivot table needs at least one row field and one value.");
                var twice = options.Rows.Concat(options.Columns).Concat(options.Filters).GroupBy(f => f.Column.ToUpperInvariant() + (f.GroupBy is PivotGrouping.None or PivotGrouping.Numbers ? "" : f.GroupBy)).FirstOrDefault(g => g.Count() > 1);
                if (twice != null) throw new ArgumentException($"The column '{twice.First().Column}' is used for more than one field.");
                _rows = new Axis { Fields = options.Rows.Select(Resolve).ToList() };
                _across = new Axis { Fields = options.Columns.Select(Resolve).ToList() };
                _filters = options.Filters.Select(Resolve).ToList();
                var names = columns.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var value in options.Values)
                {
                    var (_, _, japanese, english) = Functions.First(f => f.function == value.Function);
                    var caption = value.Name ?? (_isJapanese ? $"{japanese} / {value.Column}" : $"{english} of {value.Column}");
                    var name = caption;
                    for (int n = 2; value.Name == null && names.Contains(name); n++) name = caption + n;
                    if (!names.Add(name)) throw new ArgumentException($"The name '{name}' is used by a column of the source or another value.");
                    _values.Add((value, Find(value.Column), name, value.Format ?? (value.ShowAs == PivotShowAs.Value ? null : "0.00%")));
                }
                Count();
                _down = _rows.Lines(options.Layout == PivotLayout.Tabular, options.HasColumnTotals);
                _right = _across.Fields.Count == 0 ? [new Line(LineKind.Item, _across.Root, 0)] : _across.Lines(true, options.HasRowTotals);
            }

            private Column Find(string name) => _columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"The source has no column '{name}'.");

            private (PivotField, Column, List<int>) Resolve(PivotField field)
            {
                var column = Find(field.Column);
                if (field.GroupBy != PivotGrouping.None)
                {
                    column = Grouped(column, field, _isJapanese);
                    if (field.GroupBy != PivotGrouping.Numbers) _groups.Add(column);
                    var range = Enumerable.Range(0, column.Items.Count).ToList();
                    if (field.Sort == PivotSort.Descending) range.Reverse();
                    return (field, column, range);
                }
                column.Share();
                var order = Enumerable.Range(0, column.Items.Count).ToList();
                if (field.Sort != PivotSort.Source)
                {
                    var compare = CultureInfo.GetCultureInfo(_isJapanese ? "ja-JP" : _options.Culture.Name).CompareInfo;
                    static int Rank(object? o) => o switch { double => 0, string => 1, bool => 2, DateTime => 3, null => 5, _ => 4 };
                    int sign = field.Sort == PivotSort.Descending ? -1 : 1;
                    static double Number(object? o) => o is DateTime d ? d.ToOADate() : (double)o!;
                    order.Sort((x, y) =>
                    {
                        var (a, b) = (column.Items[x], column.Items[y]);
                        if (Rank(a) != Rank(b)) return sign * Rank(a).CompareTo(Rank(b));
                        int result = Rank(a) switch { 0 or 3 => Number(a).CompareTo(Number(b)), 1 => CompareTexts((string)a!, (string)b!, compare), 2 => ((bool)a!).CompareTo((bool)b!), _ => 0 };
                        return result != 0 ? sign * result : x.CompareTo(y);
                    });
                }
                else if (field.Order != null)
                {
                    // Known items keep their place; new ones follow.
                    var known = new Dictionary<object, int>(new ItemComparer());
                    foreach (var item in field.Order) known.TryAdd(item ?? DBNull.Value, known.Count);
                    order = order.OrderBy(i => known.GetValueOrDefault(column.Items[i] ?? DBNull.Value, int.MaxValue)).ToList();
                }
                return (field, column, order);
            }

            /// <summary>
            /// Excel's order for texts: hyphens and apostrophes count last, and among equal kana half-width ones come first
            /// and hiragana last.
            /// </summary>
            private static int CompareTexts(string a, string b, CompareInfo compare)
            {
                static string Letters(string s) => s.Replace("-", "").Replace("'", "");
                var (p, q) = (Letters(a), Letters(b));
                int result = compare.Compare(p, q, CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth);
                static int Kind(char c) => c switch { >= '\uFF61' and <= '\uFF9F' => 0, >= '\u30A1' and <= '\u30FA' => 1, >= '\u3041' and <= '\u3096' => 2, >= '\uFF01' and <= '\uFF5E' => 1, _ => 0 };
                for (int i = 0; result == 0 && i < Math.Min(p.Length, q.Length); i++) result = Kind(p[i]).CompareTo(Kind(q[i]));
                if (result == 0) result = a.Length.CompareTo(b.Length);
                return result != 0 || string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ? result : string.CompareOrdinal(a, b);
            }

            /// <summary>Which items of a field are included, by their index in the column.</summary>
            private static HashSet<int>? Included(PivotField field, Column column)
            {
                if (field.Only == null) return null;
                if (column.Group is { Kind: PivotGrouping.Years or PivotGrouping.Quarters or PivotGrouping.Months } group && field.Only.OfType<IConvertible>().Where(v => v is not string).Select(v => v.ToInt32(CultureInfo.InvariantCulture)).ToList() is { Count: > 0 } numbers)
                {
                    int before = group.Kind == PivotGrouping.Years ? DateTime.FromOADate(group.Start).Year - 1 : 0;
                    return numbers.Select(n => n - before).Where(i => i > 0 && i < column.Items.Count - 1).ToHashSet() is { Count: > 0 } found ? found : throw new ArgumentException($"The column '{field.Column}' has none of the values asked for.");
                }
                var wanted = field.Only.Select(v => v switch
                {
                    null or DBNull => DBNull.Value, string or bool or DateTime or ExcelError => v, DateOnly d => d.ToDateTime(TimeOnly.MinValue),
                    IConvertible c => c.ToDouble(CultureInfo.InvariantCulture), _ => v,
                }).ToHashSet<object>(new ItemComparer());
                var result = Enumerable.Range(0, column.Items.Count).Where(i => wanted.Contains(column.Items[i] ?? DBNull.Value)).ToHashSet();
                return result.Count > 0 ? result : throw new ArgumentException($"The column '{field.Column}' has none of the values asked for.");
            }

            private void Count()
            {
                var filters = _rows.Fields.Concat(_across.Fields).Concat(_filters).Select(f => (f.column.Indexes, Included(f.field, f.column))).Where(f => f.Item2 != null).ToList();
                var (down, right) = (new Node[_rows.Fields.Count + 1], new Node[_across.Fields.Count + 1]);
                for (int row = 0; row < _columns[0].Values.Count; row++)
                {
                    if (filters.Any(f => !f.Item2!.Contains(f.Indexes[row]))) continue;
                    _rows.Find(row, down);
                    _across.Find(row, right);
                    foreach (var r in down)
                    {
                        foreach (var c in right)
                        {
                            if (!_tallies.TryGetValue((r.Id, c.Id), out var tally)) _tallies[(r.Id, c.Id)] = tally = new Tally[_values.Count];
                            for (int v = 0; v < tally.Length; v++) tally[v].Add(_values[v].column.Values[row]);
                        }
                    }
                }
            }

            private object? Result(Node row, Node column, int value)
            {
                var (v, _, _, _) = _values[value];
                object? Of(Node r, Node c) => _tallies.TryGetValue((r.Id, c.Id), out var tally) ? tally[value].Result(v.Function) : null;
                var result = Of(row, column);
                if (v.ShowAs == PivotShowAs.Value) return result;
                var whole = v.ShowAs switch { PivotShowAs.PercentOfRow => Of(row, _across.Root), PivotShowAs.PercentOfColumn => Of(_rows.Root, column), _ => Of(_rows.Root, _across.Root) };
                if (result is ExcelError || whole is ExcelError) return result as ExcelError ?? whole;
                return whole is double and not 0 ? (double)(result ?? 0.0) / (double)whole : ExcelError.Div0;
            }

            public List<CellArea> AreaAt(int top, int left)
            {
                var body = new CellArea(top, left, top + HeaderRows + _down.Count - 1, left + LabelColumns + _right.Count * _values.Count - 1);
                return _filters.Count == 0 ? [body] : [body, new CellArea(top - _filters.Count - 1, left, top - 2, left + 1)];
            }

            #region cells

            private string Grand => _isJapanese ? "総計" : "Grand Total";
            private string GrandOf(string value) => _isJapanese ? "全体の " + value : "Total " + value;

            /// <summary>The caption of an item as text, as used in front of "Total".</summary>
            private string TextOf(object? item, Column column) => item switch
            {
                null => _isJapanese ? "(空白)" : "(blank)", string s => s, bool b => b ? "TRUE" : "FALSE", double d => DisplayText.General(d),
                DateTime d => DisplayText.Of(d.ToOADate(), column.DateFormat, false), _ => ((ExcelError)item).Code,
            };

            public void WriteCells(SheetContext sheet, int top, int left)
            {
                void Put(int row, int column, object? value, StyleChange? change = null)
                {
                    if (value is ExcelError error)
                    {
                        sheet.SetValue(row, column, 0);
                        var cell = sheet.FindCell(row, column)!;
                        cell.DataType = S.CellValues.Error;
                        cell.CellValue = new S.CellValue(error.Code);
                    }
                    else if (value is DateTime date) sheet.SetValue(row, column, date.ToOADate() - (_book.Uses1904 ? 1462 : 0));
                    else sheet.SetValue(row, column, value);
                    if (change != null)
                    {
                        var cell = sheet.GetOrCreateCell(row, column);
                        cell.StyleIndex = _book.Styles.Derive(sheet.StyleOf(cell), change);
                    }
                }
                void PutItem(int row, int column, object? item, Column source, StyleChange change)
                    => Put(row, column, item is null or bool ? TextOf(item, source) : item, item is DateTime or double && source.DateFormat.Length > 0 ? change with { Format = source.DateFormat } : change);
                var button = new StyleChange { PivotButton = true };

                for (int i = 0; i < _filters.Count; i++)
                {
                    var (field, column, _) = _filters[i];
                    int row = top - 1 - _filters.Count + i;
                    Put(row, left, column.Name, button);
                    var shown = Included(field, column);
                    if (shown is { Count: 1 }) PutItem(row, left + 1, column.Items[shown.First()], column, column.Items[shown.First()] is double or DateTime ? new StyleChange { Horizontal = HorizontalAlignment.Left } : new StyleChange());
                    else Put(row, left + 1, shown == null || shown.Count == column.Items.Count ? _isJapanese ? "(すべて)" : "(All)" : _isJapanese ? "(複数のアイテム)" : "(Multiple Items)");
                }

                // The header.
                int first = left + LabelColumns, last = top + HeaderRows - 1, levels = _across.Fields.Count;
                if (IsCompact) Put(last, left, _isJapanese ? "行ラベル" : "Row Labels", button);
                else for (int i = 0; i < _rows.Fields.Count; i++) Put(last, left + i, _rows.Fields[i].column.Name, button);
                if (levels > 0)
                {
                    if (_values.Count == 1) Put(top, left, _values[0].name, button);
                    if (IsCompact) Put(top, first, _isJapanese ? "列ラベル" : "Column Labels", button);
                    else
                    {
                        var captions = _across.Fields.Select(f => f.column.Name).ToList();
                        if (_values.Count > 1) captions.Add(_isJapanese ? "値" : "Values");
                        // A narrow table has no room for all of them.
                        for (int i = 0; i < captions.Count && i < _right.Count * _values.Count; i++) Put(top, first + i, captions[i], button);
                    }
                }
                for (int c = 0; c < _right.Count; c++)
                {
                    var line = _right[c];
                    for (int v = 0; v < _values.Count; v++)
                    {
                        int column = first + c * _values.Count + v;
                        var name = _values[v].name;
                        if (levels == 0) Put(top, column, name);
                        else if (line.Kind == LineKind.Total) Put(top + 1, column, _values.Count == 1 ? Grand : GrandOf(name));
                        else if (line.Kind == LineKind.Subtotal) Put(top + 1 + line.Node.Depth, column, $"{TextOf(_across.ItemOf(line.Node), _across.Fields[line.Node.Depth].column)} {(_values.Count > 1 ? name : _isJapanese ? "集計" : "Total")}");
                        else
                        {
                            if (_values.Count > 1) Put(last, column, name);
                            for (int d = line.Shared; v == 0 && d < levels; d++) PutItem(top + 1 + d, column, _across.ItemOf(Axis.AtDepth(line.Node, d)), _across.Fields[d].column, new StyleChange());
                        }
                    }
                }

                for (int r = 0; r < _down.Count; r++)
                {
                    var line = _down[r];
                    int row = last + 1 + r;
                    if (line.Kind == LineKind.Total) Put(row, left, Grand, IsCompact ? new StyleChange { Horizontal = HorizontalAlignment.Left } : null);
                    else if (line.Kind == LineKind.Subtotal) Put(row, left + line.Node.Depth, $"{TextOf(_rows.ItemOf(line.Node), _rows.Fields[line.Node.Depth].column)} {(_isJapanese ? "集計" : "Total")}");
                    else if (IsCompact) PutItem(row, left, _rows.ItemOf(line.Node), _rows.Fields[line.Node.Depth].column, new StyleChange { Horizontal = HorizontalAlignment.Left, Indent = line.Node.Depth });
                    else for (int d = line.Shared; d <= line.Node.Depth; d++) PutItem(row, left + d, _rows.ItemOf(Axis.AtDepth(line.Node, d)), _rows.Fields[d].column, new StyleChange());
                    if (!line.HasValues) continue;
                    for (int c = 0; c < _right.Count; c++)
                    {
                        for (int v = 0; v < _values.Count; v++) Put(row, first + c * _values.Count + v, Result(line.Node, _right[c].Node, v), _values[v].format is { } format ? new StyleChange { Format = format } : null);
                    }
                }
            }

            #endregion

            #region definition

            public void WriteDefinition(S.PivotTableDefinition d, int top, int left)
            {
                bool isCompact = IsCompact, isOutline = _options.Layout != PivotLayout.Tabular;
                d.ApplyNumberFormats ??= false;
                d.ApplyBorderFormats ??= false;
                d.ApplyFontFormats ??= false;
                d.ApplyPatternFormats ??= false;
                d.ApplyAlignmentFormats ??= false;
                d.ApplyWidthHeightFormats ??= true;
                d.DataCaption ??= _isJapanese ? "値" : "Values";
                d.UpdatedVersion ??= 6;
                d.MinRefreshableVersion ??= 3;
                d.CreatedVersion ??= 6;
                d.UseAutoFormatting ??= true;
                d.ItemPrintTitles ??= true;
                d.Indent ??= 0;
                d.MultipleFieldFilters ??= false;
                d.Outline = isOutline ? true : null;
                d.OutlineData = isOutline ? true : null;
                d.Compact = isCompact ? null : false;
                d.CompactData = isCompact ? null : false;
                // The file speaks of the total row and the total column.
                d.RowGrandTotals = _options.HasColumnTotals ? null : false;
                d.ColumnGrandTotals = _options.HasRowTotals ? null : false;

                d.Location = new S.Location
                {
                    Reference = AreaAt(top, left)[0].ToString(), FirstHeaderRow = _across.Fields.Count == 0 && _values.Count > 1 ? 0u : 1u, FirstDataRow = (uint)HeaderRows, FirstDataColumn = (uint)LabelColumns,
                    RowPageCount = _filters.Count > 0 ? (uint)_filters.Count : null, ColumnsPerPage = _filters.Count > 0 ? 1u : null,
                };
                var fields = new S.PivotFields { Count = (uint)(_columns.Count + _groups.Count) };
                foreach (var column in _columns.Concat(_groups))
                {
                    var f = new S.PivotField { ShowAll = false };
                    if (!isCompact) f.Compact = false;
                    if (!isOutline) f.Outline = false;
                    if (column.DateFormat.Length > 0) f.NumberFormatId = _book.Styles.NumberFormatId(column.DateFormat);
                    if (_values.Any(v => v.column == column)) f.DataField = true;
                    foreach (var (list, axis) in new[] { (_rows.Fields, S.PivotTableAxisValues.AxisRow), (_across.Fields, S.PivotTableAxisValues.AxisColumn), (_filters, S.PivotTableAxisValues.AxisPage) })
                    {
                        var (field, _, order) = list.FirstOrDefault(l => l.column == column || l.column.Group is { Kind: PivotGrouping.Numbers } g && g.Base == column);
                        if (field == null) continue;
                        f.Axis = axis;
                        // Groups have an order of their own, which Excel would replace by that of the captions.
                        if (field.Sort != PivotSort.Source && field.GroupBy == PivotGrouping.None) f.SortType = field.Sort == PivotSort.Ascending ? S.FieldSortValues.Ascending : S.FieldSortValues.Descending;
                        if (!field.HasSubtotal) f.DefaultSubtotal = false;
                        var shown = Included(field, list.First(l => l.field == field).column);
                        bool isPage = axis == S.PivotTableAxisValues.AxisPage;
                        if (isPage && shown is { Count: > 1 }) f.MultipleItemSelectionAllowed = true;
                        var items = order.Select(i => new S.Item { Index = (uint)i, Hidden = shown?.Contains(i) == false && !(isPage && shown.Count == 1) ? true : null }).ToList();
                        if (field.HasSubtotal) items.Add(new S.Item { ItemType = S.ItemValues.Default });
                        f.Items = new S.Items(items) { Count = (uint)items.Count };
                    }
                    if (f.Items == null && _groups.Any(g => g.Group!.Base == column))
                    {
                        // The dates behind the groups are listed, although they are not shown.
                        var items = column.Items.Select((v, i) => (v, i)).OrderBy(p => p.v == null).ThenBy(p => p.v as DateTime?).Select(p => new S.Item { Index = (uint)p.i }).Append(new S.Item { ItemType = S.ItemValues.Default }).ToList();
                        f.Items = new S.Items(items) { Count = (uint)items.Count };
                    }
                    fields.AppendChild(f);
                }
                d.PivotFields = fields;
                int IndexOf(Column column) => column.Group is not { } g ? _columns.IndexOf(column) : g.Kind == PivotGrouping.Numbers ? _columns.IndexOf(g.Base) : _columns.Count + _groups.IndexOf(column);
                d.RowFields = new S.RowFields(_rows.Fields.Select(f => new S.Field { Index = IndexOf(f.column) })) { Count = (uint)_rows.Fields.Count };
                d.RowItems = new S.RowItems(_down.Select(l => ItemOf(l, 0, _options.Layout == PivotLayout.Tabular, false))) { Count = (uint)_down.Count };
                var across = _across.Fields.Select(f => IndexOf(f.column)).ToList();
                if (_values.Count > 1) across.Add(-2);
                d.ColumnFields = across.Count == 0 ? null : new S.ColumnFields(across.Select(i => new S.Field { Index = i })) { Count = (uint)across.Count };
                var right = _across.Fields.Count == 0 && _values.Count == 1 ? [new S.RowItem()] : _right.SelectMany(l => Enumerable.Range(0, _values.Count).Select(v => ItemOf(l, v, true, _values.Count > 1))).ToList();
                d.ColumnItems = new S.ColumnItems(right) { Count = (uint)right.Count };
                d.PageFields = _filters.Count == 0 ? null : new S.PageFields(_filters.Select(f => new S.PageField
                {
                    Field = IndexOf(f.column), Hierarchy = -1, Item = Included(f.field, f.column) is { Count: 1 } one ? (uint)f.order.IndexOf(one.First()) : null,
                })) { Count = (uint)_filters.Count };
                d.DataFields = new S.DataFields(_values.Select(v => new S.DataField
                {
                    Name = v.name, Field = (uint)IndexOf(v.column), BaseField = 0, BaseItem = 0u,
                    Subtotal = v.value.Function == PivotFunction.Sum ? null : Functions.First(f => f.function == v.value.Function).xml,
                    ShowDataAs = v.value.ShowAs switch { PivotShowAs.PercentOfTotal => S.ShowDataAsValues.PercentOfTotal, PivotShowAs.PercentOfColumn => S.ShowDataAsValues.PercentOfColumn, PivotShowAs.PercentOfRow => S.ShowDataAsValues.PercentOfRaw, _ => null },
                    NumberFormatId = v.format == null ? null : _book.Styles.NumberFormatId(v.format),
                })) { Count = (uint)_values.Count };
                if (d.GetFirstChild<S.PivotTableDefinitionExtensionList>() == null)
                {
                    // Otherwise Excel adds a row for the caption of the values.
                    d.AppendChild(new S.PivotTableDefinitionExtensionList(new S.PivotTableDefinitionExtension(new DocumentFormat.OpenXml.Office2010.Excel.PivotTableDefinition { HideValuesRow = true }) { Uri = "{962EF5D1-5CA2-4c93-8EF4-DBF5C05439D2}" }));
                }
                d.PivotTableStyle ??= new S.PivotTableStyle { Name = _options.StyleName, ShowRowHeaders = true, ShowColumnHeaders = true, ShowRowStripes = false, ShowColumnStripes = false, ShowLastColumn = true };
            }

            private static S.RowItem ItemOf(Line line, int value, bool isTabular, bool hasValues)
            {
                var item = new S.RowItem { Index = value > 0 ? (uint)value : null };
                if (line.Kind != LineKind.Item)
                {
                    item.ItemType = line.Kind == LineKind.Total ? S.ItemValues.Grand : S.ItemValues.Default;
                    if (line.Shared > 0) item.RepeatedItemCount = (uint)line.Shared;
                    item.AppendChild(Member(line.Kind == LineKind.Total ? 0 : line.Node.Position));
                    return item;
                }
                // The second value and those after it repeat all items.
                int depth = line.Node.Depth, shared = value > 0 ? depth + 1 : line.Shared;
                if (shared > 0) item.RepeatedItemCount = (uint)shared;
                for (int d = isTabular ? shared : depth; d <= depth; d++) item.AppendChild(Member(Axis.AtDepth(line.Node, d).Position));
                if (hasValues) item.AppendChild(Member(value));
                return item;
            }

            private static S.MemberPropertyIndex Member(int position) => new() { Val = position == 0 ? null : position };

            #endregion

            #region cache

            public void WriteCache(PivotTableCacheDefinitionPart part)
            {
                var cache = part.PivotCacheDefinition!;
                var shared = _rows.Fields.Concat(_across.Fields).Concat(_filters).Select(f => f.column.Group?.Base ?? f.column).ToHashSet();
                cache.RefreshedDate = DateTime.Now.ToOADate();
                cache.RecordCount = (uint)_columns[0].Values.Count;
                cache.Invalid = null;
                cache.CacheFields = new S.CacheFields(_columns.Select(c => new S.CacheField(SharedItems(c, shared.Contains(c)))
                {
                    Name = SharedStringStore.Encode(c.Name), NumberFormatId = c.DateFormat.Length > 0 ? _book.Styles.NumberFormatId(c.DateFormat) : 0,
                }).Concat(_groups.Select(g => new S.CacheField { Name = SharedStringStore.Encode(g.Name), NumberFormatId = 0, DatabaseField = false }))) { Count = (uint)(_columns.Count + _groups.Count) };
                var fields = cache.CacheFields.Elements<S.CacheField>().ToList();
                foreach (var column in _rows.Fields.Concat(_across.Fields).Concat(_filters).Select(f => f.column).Where(c => c.Group != null))
                {
                    var group = column.Group!;
                    int from = _columns.IndexOf(group.Base);
                    bool isNumber = group.Kind == PivotGrouping.Numbers;
                    var range = isNumber
                        ? new S.RangeProperties { AutoStart = false, AutoEnd = false, StartNumber = group.Start, EndNum = group.End, GroupInterval = group.Interval }
                        : new S.RangeProperties
                        {
                            GroupBy = group.Kind switch { PivotGrouping.Years => S.GroupByValues.Years, PivotGrouping.Quarters => S.GroupByValues.Quarters, PivotGrouping.Months => S.GroupByValues.Months, _ => S.GroupByValues.Days },
                            StartDate = Whole(DateTime.FromOADate(group.Start)), EndDate = Whole(DateTime.FromOADate(group.End)), GroupInterval = group.Interval == 1 ? null : group.Interval,
                        };
                    fields[isNumber ? from : _columns.Count + _groups.IndexOf(column)].FieldGroup = new S.FieldGroup(range, new S.GroupItems(column.Items.Select(ItemFor)) { Count = (uint)column.Items.Count }) { Base = (uint)from };
                    if (!isNumber) fields[from].FieldGroup = new S.FieldGroup { ParentId = (uint)(_columns.Count + _groups.FindLastIndex(g => g.Group!.Base == group.Base)) };
                }

                var records = part.PivotTableCacheRecordsPart ?? part.AddNewPart<PivotTableCacheRecordsPart>();
                cache.Id = part.GetIdOfPart(records);
                var rows = new S.PivotCacheRecords { Count = cache.RecordCount };
                for (int i = 0; i < _columns[0].Values.Count; i++)
                    rows.AppendChild(new S.PivotCacheRecord(_columns.Select(c => shared.Contains(c) ? new S.FieldItem { Val = (uint)c.Indexes[i] } : ItemFor(c.Values[i]))));
                records.PivotCacheRecords = rows;
            }

            private static OpenXmlElement ItemFor(object? value) => value switch
            {
                null => new S.MissingItem(), double d => new S.NumberItem { Val = d }, string s => new S.StringItem { Val = SharedStringStore.Encode(s) }, bool b => new S.BooleanItem { Val = b },
                DateTime d => new S.DateTimeItem { Val = Whole(d) }, _ => new S.ErrorItem { Val = ((ExcelError)value).Code },
            };

            /// <summary>A date without a time zone and with full seconds, as Excel stores it.</summary>
            private static DateTime Whole(DateTime d) => new(d.AddMilliseconds(500).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Unspecified);

            /// <summary>Excel checks the description of the values against the values themselves.</summary>
            private static S.SharedItems SharedItems(Column column, bool isShared)
            {
                var result = new S.SharedItems();
                var numbers = column.Values.OfType<double>().ToList();
                var dates = column.Values.OfType<DateTime>().Select(Whole).ToList();
                bool hasText = column.Values.Any(v => v is not (null or double or DateTime)), hasBlank = column.Values.Contains(null);
                if (!hasText)
                {
                    if (!hasBlank) result.ContainsSemiMixedTypes = false;
                    result.ContainsString = false;
                    if (numbers.Count == 0) result.ContainsNonDate = false;
                }
                if (dates.Count > 0)
                {
                    result.ContainsDate = true;
                    (result.MinDate, result.MaxDate) = Bounds(dates);
                }
                if (hasBlank) result.ContainsBlank = true;
                if ((hasText ? 1 : 0) + (numbers.Count > 0 ? 1 : 0) + (dates.Count > 0 ? 1 : 0) > 1) result.ContainsMixedTypes = true;
                if (numbers.Count > 0 && dates.Count == 0)
                {
                    result.ContainsNumber = true;
                    if (numbers.All(n => n == Math.Floor(n) && Math.Abs(n) < int.MaxValue)) result.ContainsInteger = true;
                    result.MinValue = numbers.Min();
                    result.MaxValue = numbers.Max();
                }
                if (column.Values.Any(v => v is string { Length: > 255 })) result.LongText = true;
                if (!isShared) return result;
                result.Append(column.Items.Select(ItemFor));
                result.Count = (uint)column.Items.Count;
                return result;
            }

            #endregion
        }
    }
}
