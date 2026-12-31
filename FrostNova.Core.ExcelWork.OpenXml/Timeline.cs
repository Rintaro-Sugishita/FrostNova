using DocumentFormat.OpenXml.Packaging;
using System.Globalization;
using FrostNova.Core.ExcelWork.Internal;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;
using X15 = DocumentFormat.OpenXml.Office2013.Excel;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>The steps of a timeline.</summary>
    public enum TimelineLevel
    {
        /// <summary>Years.</summary>
        Years,
        /// <summary>Quarters of a year.</summary>
        Quarters,
        /// <summary>Months.</summary>
        Months,
        /// <summary>Days.</summary>
        Days,
    }

    /// <summary>A bar of time that filters pivot tables by a range of dates. Excel 2013 and later show it. Position and size are those of any drawing.</summary>
    public sealed class Timeline : ExcelDrawing
    {
        private readonly X15.Timeline _view;

        internal Timeline(SheetContext sheet, X.GraphicFrame frame, X15.Timeline view) : base(sheet, frame) => _view = view;

        private WorkbookContext Book => Sheet.Book;
        private TimeLineCachePart Cache => TimelineStore.CacheOf(Book, _view.Cache?.Value) ?? throw new InvalidOperationException("The timeline was removed.");
        internal string CacheName => _view.Cache?.Value ?? "";

        /// <summary>The name, which no other slicer or timeline of the workbook has.</summary>
        public override string Name
        {
            get => _view.Name?.Value ?? "";
            set
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
                if (!string.Equals(Name, value, StringComparison.OrdinalIgnoreCase) && SlicerStore.NamesOf(Book).Contains(value)) throw new ArgumentException($"The name '{value}' is already in use.", nameof(value));
                TimelineStore.RenameFrame((X.GraphicFrame)Element, value);
                base.Name = value;
                _view.Name = value;
            }
        }

        /// <summary>The column of dates it filters by.</summary>
        public string Field => SharedStringStore.Decode(Cache.TimelineCacheDefinition!.SourceName?.Value ?? "");

        /// <summary>The text at the top.</summary>
        public string Caption { get => _view.Caption?.Value ?? Field; set => _view.Caption = value; }

        /// <summary>The steps it shows.</summary>
        public TimelineLevel Level { get => (TimelineLevel)(_view.Level?.Value ?? 2); set => _view.Level = Enum.IsDefined(value) ? (uint)value : throw new ArgumentOutOfRangeException(nameof(value)); }

        /// <summary>The steps in which the selection is written.</summary>
        internal TimelineLevel SelectionLevel => (TimelineLevel)(_view.SelectionLevel?.Value ?? 2);

        /// <summary>The first day in view.</summary>
        public DateTime ScrollPosition { get => _view.ScrollPosition?.Value ?? Bounds.from; set => _view.ScrollPosition = value.Date; }

        /// <summary>Whether the caption is shown.</summary>
        public bool HasHeader { get => _view.ShowHeader?.Value != false; set => _view.ShowHeader = value ? null : false; }
        /// <summary>Whether the selected range is written below the caption.</summary>
        public bool HasSelectionLabel { get => _view.ShowSelectionLabel?.Value != false; set => _view.ShowSelectionLabel = value ? null : false; }
        /// <summary>Whether the reader can change the <see cref="Level"/>.</summary>
        public bool HasLevelSelector { get => _view.ShowTimeLevel?.Value != false; set => _view.ShowTimeLevel = value ? null : false; }
        /// <summary>Whether there is a scroll bar.</summary>
        public bool HasScrollBar { get => _view.ShowHorizontalScrollbar?.Value != false; set => _view.ShowHorizontalScrollbar = value ? null : false; }

        /// <summary>Such as "TimeSlicerStyleLight2" or "TimeSlicerStyleDark1", up to 6 each. By default that of the workbook.</summary>
        public string? StyleName { get => _view.Style?.Value; set => _view.Style = value; }

        /// <summary>The first selected day, or null when nothing is filtered.</summary>
        public DateTime? StartDate => PivotStore.SelectionOf(Cache)?.from;
        /// <summary>The last selected day, or null when nothing is filtered.</summary>
        public DateTime? EndDate => PivotStore.SelectionOf(Cache)?.to;

        /// <summary>The first day of the timeline, and the one after its last.</summary>
        internal (DateTime from, DateTime to) Bounds => Cache.TimelineCacheDefinition!.TimelineState?.BoundsTimelineRange is { StartDate.Value: var from, EndDate.Value: var to } ? (from, to) : (new DateTime(DateTime.Today.Year, 1, 1), new DateTime(DateTime.Today.Year + 1, 1, 1));

        /// <summary>The pivot tables it filters.</summary>
        public IReadOnlyList<PivotTable> PivotTables => TimelineStore.PivotsOf(Book, Cache).Select(p => new PivotTable(p.sheet, p.part)).ToList();

        internal bool IsJapanese => TimelineStore.PivotsOf(Book, Cache).Select(p => p.part.PivotTableDefinition!.DataCaption?.Value).FirstOrDefault() is { } caption ? caption == "値" : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

        /// <summary>Show only the rows from one day to another, both included. The pivot tables are laid out anew from their source.</summary>
        public void Select(DateTime from, DateTime to)
        {
            (from, to) = (from.Date, to.Date);
            if (from > to) throw new ArgumentException("The first day must not be after the last.", nameof(to));
            PivotStore.Select(Book, Cache, (from, to));
            // Excel writes the selection in the steps it consists of.
            var after = to.AddDays(1);
            var level = Enum.GetValues<TimelineLevel>().First(l => l >= Level && StartOf(from, l) == from && StartOf(after, l) == after || l == TimelineLevel.Days);
            _view.SelectionLevel = (uint)level;
            ScrollPosition = StartOf(from, Level);
        }

        internal static DateTime StartOf(DateTime day, TimelineLevel level) => level switch
        {
            TimelineLevel.Years => new DateTime(day.Year, 1, 1), TimelineLevel.Quarters => new DateTime(day.Year, (day.Month - 1) / 3 * 3 + 1, 1), TimelineLevel.Months => new DateTime(day.Year, day.Month, 1), _ => day.Date,
        };

        /// <summary>Remove the filter.</summary>
        public void SelectAll()
        {
            PivotStore.Select(Book, Cache, null);
            _view.SelectionLevel = (uint)Level;
        }

        /// <summary>Let it filter another pivot table with the same source, too. That table takes over the present selection.</summary>
        public void Connect(PivotTable table)
        {
            ArgumentNullException.ThrowIfNull(table);
            if (table.Context.Book != Book) throw new ArgumentException("The pivot table belongs to another workbook.", nameof(table));
            PivotStore.Connect(Book, Cache, table.Context, table.Part);
        }

        /// <summary>Remove the timeline. What it has filtered stays filtered.</summary>
        public override void Delete() => TimelineStore.RemoveView(Sheet, _view);
    }

    public sealed partial class PivotTable
    {
        /// <summary>
        /// Add a timeline, which filters the table by a column of dates whether the table shows it or not. The table is laid
        /// out anew, as by <see cref="Refresh"/>.
        /// </summary>
        /// <param name="column">A column that holds only dates and empty cells.</param>
        /// <param name="sheet">Where to show it; by default beside the table. Move it with <see cref="ExcelDrawing.AnchorTo"/>.</param>
        public Timeline AddTimeline(string column, Sheet? sheet = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(column);
            var target = sheet ?? new Sheet(_sheet);
            target.CheckBook(_sheet.Book);
            var cache = PivotStore.AddTimeline(_sheet, _part, column);
            return target.ShowTimeline(cache, sheet == null ? Range : null);
        }

        /// <summary>The timelines that filter this table, on all sheets.</summary>
        public IReadOnlyList<Timeline> Timelines
        {
            get
            {
                var names = TimelineStore.CachesOf(_sheet.Book, [_part]).Select(c => c.TimelineCacheDefinition!.Name?.Value ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
                return names.Count == 0 ? [] : _sheet.Book.Sheets.SelectMany(s => new Sheet(s).GetTimelines()).Where(s => names.Contains(s.CacheName)).ToList();
            }
        }
    }

    public partial class Sheet
    {
        internal Timeline ShowTimeline(TimeLineCachePart cache, Range? beside)
        {
            const int width = 350, height = 176;
            var view = TimelineStore.AddView(_sheet, cache, SharedStringStore.Decode(cache.TimelineCacheDefinition!.SourceName!.Value!));
            var frame = Append<X.GraphicFrame>(GetOrCreateDrawings(), "Timeline", 1, 1, width, height, (id, _) => TimelineStore.FrameXml(id, view.Name!.Value!, width * 9525L, height * 9525L));
            var timeline = new Timeline(_sheet, frame, view);
            if (beside != null)
            {
                // Next to the table, below those that are there already.
                int column = Math.Min(ExcelOperator.MAX_COLUMN - 6, beside.ToColumn + 2), row = beside.Row;
                var others = GetTimelines().Where(t => t.Name != timeline.Name && t.ColumnIndex == column - 1).Concat<ExcelDrawing>(GetSlicers().Where(s => s.RowIndex == beside.Row - 1)).ToList();
                if (others.Count > 0) row = Math.Min(ExcelOperator.MAX_ROW_COUNT - 12, Math.Max(row, others.Max(t => t.GetAnchorRange().ToRow) + 2));
                (timeline.RowIndex, timeline.ColumnIndex) = (row - 1, column - 1);
            }
            return timeline;
        }

        /// <summary>All timelines on the sheet.</summary>
        public IReadOnlyList<Timeline> GetTimelines() => DrawingElements<X.GraphicFrame>().Select(f => (f, view: TimelineStore.View(_sheet, f))).Where(p => p.view != null).Select(p => new Timeline(_sheet, p.f, p.view!)).ToList();

        /// <summary>Find a timeline by its name.</summary>
        public Timeline GetTimeline(string name) => ByName(GetTimelines(), name);
    }
}
