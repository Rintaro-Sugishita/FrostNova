using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X14 = DocumentFormat.OpenXml.Office2010.Excel;
using X15 = DocumentFormat.OpenXml.Office2013.Excel;

namespace FrostNova.Core.ExcelWork.Internal
{
    internal static partial class PivotStore
    {
        /// <summary>Make a timeline cache for a column of dates.</summary>
        public static TimeLineCachePart AddTimeline(SheetContext sheet, PivotTablePart pivot, string column)
        {
            var book = sheet.Book;
            var cache = pivot.PivotTableCacheDefinitionPart!;
            var field = new PivotField(column);
            if (TimelineStore.CachesOf(book, [pivot]).FirstOrDefault(c => IsFor(c.TimelineCacheDefinition!.SourceName?.Value, column)) is { } known) return known;
            var reports = Layout(book, cache, (part, shape) => part == pivot ? Filtered(shape, field, f => f) : shape);
            var dates = reports[pivot].ColumnOf(field);
            if (!dates.Items.Any(i => i is DateTime) || dates.Items.Any(i => i is not (null or DateTime)))
            {
                Layout(book, cache, (_, shape) => shape with { Sliced = shape.Sliced.Where(f => f.Only != null || f.Conditions.Count > 0).ToList() });
                throw new ArgumentException($"A timeline needs a column of dates, which '{column}' is not.", nameof(column));
            }
            var timeline = TimelineStore.AddCache(book, dates.Name, SlicerIdOf(cache));
            TimelineStore.Connect(timeline, sheet, pivot);
            reports[pivot].WriteTimeline(timeline.TimelineCacheDefinition!);
            return timeline;
        }

        private static PivotField Within(PivotField field, string name, (DateTime from, DateTime to)? range)
        {
            var others = field.Conditions.Where(c => !c.IsByDate);
            return field with { Conditions = range is var (from, to) ? [.. others, PivotFilter.ByDate(ComparisonOperator.Between, from, to) with { Name = name }] : others.ToList() };
        }

        /// <summary>Filter all pivot tables of a timeline.</summary>
        public static void Select(WorkbookContext book, TimeLineCachePart timeline, (DateTime from, DateTime to)? range)
        {
            var pivots = TimelineStore.PivotsOf(book, timeline).Select(p => p.part).ToHashSet();
            if (pivots.Count == 0) throw Unknown("a source outside this workbook");
            var name = SharedStringStore.Decode(timeline.TimelineCacheDefinition!.SourceName!.Value!);
            Layout(book, pivots.First().PivotTableCacheDefinitionPart!, (part, shape) => pivots.Contains(part) ? Filtered(shape, new PivotField(name), f => Within(f, name, range)) : shape);
        }

        /// <summary>Let a timeline filter another pivot table, too. Both must have the same source, and share one cache from now on.</summary>
        public static void Connect(WorkbookContext book, TimeLineCachePart timeline, SheetContext sheet, PivotTablePart pivot)
        {
            var connected = TimelineStore.PivotsOf(book, timeline).Select(p => p.part).ToList();
            if (connected.Contains(pivot)) return;
            if (connected.Count == 0) throw Unknown("a source outside this workbook");
            var name = SharedStringStore.Decode(timeline.TimelineCacheDefinition!.SourceName!.Value!);
            if (TimelineStore.CachesOf(book, [pivot]).Any(c => IsFor(c.TimelineCacheDefinition!.SourceName?.Value, name))) throw new InvalidOperationException($"The pivot table already has another timeline for '{name}'. Delete that first.");
            var range = SelectionOf(timeline);
            var reports = Join(book, connected[0], pivot, "A timeline", shape => Filtered(shape, new PivotField(name), f => Within(f, name, range)));
            TimelineStore.Connect(timeline, sheet, pivot);
            reports[pivot].WriteTimeline(timeline.TimelineCacheDefinition!);
        }

        /// <summary>Lay out a pivot table with the cache of another one, along with all tables it shared its own with.</summary>
        private static Dictionary<PivotTablePart, Report> Join(WorkbookContext book, PivotTablePart known, PivotTablePart pivot, string what, Func<Shape, Shape> change)
        {
            var (cache, other) = (known.PivotTableCacheDefinitionPart!, pivot.PivotTableCacheDefinitionPart!);
            if (cache != other && (SourceOf(book, cache.PivotCacheDefinition!) is not { } source || SourceOf(book, other.PivotCacheDefinition!) != source)) throw new ArgumentException($"{what} can only filter pivot tables with the same source.");
            var joining = cache == other ? [] : TablesOf(book, other).ToList();
            var (slicers, timelines) = (SlicerStore.CachesOf(book, joining.Select(j => j.part)), TimelineStore.CachesOf(book, joining.Select(j => j.part)));
            var reports = Layout(book, cache, (part, shape) => part == pivot ? change(shape) : shape, joining);
            foreach (var moved in slicers) moved.SlicerCacheDefinition!.Descendants<X14.TabularSlicerCache>().First().PivotCacheId = SlicerIdOf(cache);
            foreach (var moved in timelines) moved.TimelineCacheDefinition!.TimelineState!.PivotCacheId = SlicerIdOf(cache);
            if (cache != other) DropUnused(book, [other]);
            return reports;
        }

        public static (DateTime from, DateTime to)? SelectionOf(TimeLineCachePart timeline)
            => timeline.TimelineCacheDefinition!.TimelineState?.SelectionTimelineRange is { StartDate.Value: var from, EndDate.Value: var to } ? (from, to) : null;

        private sealed partial class Report
        {
            /// <summary>Write the range of a timeline, and what it selects.</summary>
            public void WriteTimeline(X15.TimelineCacheDefinition timeline)
            {
                var name = SharedStringStore.Decode(timeline.SourceName!.Value!);
                var (field, column, _) = AxisFields.Concat(_filters).Concat(_sliced).FirstOrDefault(f => f.column.Name == name && f.column.Group == null);
                if (field == null) return;
                var state = timeline.TimelineState!;
                var dates = column.Items.OfType<DateTime>().ToList();
                if (dates.Count > 0)
                    state.BoundsTimelineRange = new X15.BoundsTimelineRange { StartDate = new DateTime(dates.Min().Year, 1, 1), EndDate = new DateTime(Math.Min(9998, dates.Max().Year) + 1, 1, 1) };
                var filter = field.Conditions.FirstOrDefault(c => c.IsByDate && c.Comparison == ComparisonOperator.Between);
                state.FilterType = filter == null ? S.PivotFilterValues.Unknown : S.PivotFilterValues.DateBetween;
                state.SelectionTimelineRange = filter == null ? null : new X15.SelectionTimelineRange { StartDate = DateTime.FromOADate(filter.Number), EndDate = DateTime.FromOADate(filter.Number2) };
            }
        }
    }
}
