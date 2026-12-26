using DocumentFormat.OpenXml.Packaging;
using System.Globalization;
using FrostNova.Core.ExcelWork.Internal;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;
using X14 = DocumentFormat.OpenXml.Office2010.Excel;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>A button of a slicer.</summary>
    /// <param name="Text">The caption.</param>
    /// <param name="Value">The value it stands for, or null for empty cells. Groups of dates or numbers are given by their captions.</param>
    /// <param name="HasData">Whether any rows are left for it by the other filters. Excel shows the others faded.</param>
    public sealed record SlicerItem(string Text, object? Value, bool IsSelected, bool HasData);

    /// <summary>
    /// Buttons that filter pivot tables, or a table, by the values of a column. Position and size are those of any drawing.
    /// </summary>
    public sealed class Slicer : ExcelDrawing
    {
        private readonly X14.Slicer _view;

        internal Slicer(SheetContext sheet, X.GraphicFrame frame, X14.Slicer view) : base(sheet, frame) => _view = view;

        private WorkbookContext Book => Sheet.Book;
        private SlicerCachePart Cache => SlicerStore.CacheOf(Book, _view.Cache?.Value) ?? throw new InvalidOperationException("The slicer was removed.");

        /// <summary>The name, which no other slicer or timeline of the workbook has.</summary>
        public override string Name
        {
            get => _view.Name?.Value ?? "";
            set
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
                if (!string.Equals(Name, value, StringComparison.OrdinalIgnoreCase) && SlicerStore.NamesOf(Book).Contains(value)) throw new ArgumentException($"The name '{value}' is already in use.", nameof(value));
                SlicerStore.RenameFrame((X.GraphicFrame)Element, value);
                base.Name = value;
                _view.Name = value;
            }
        }

        internal string CacheName => _view.Cache?.Value ?? "";

        /// <summary>The name of the field it filters by: that of the column, or for groups of dates one like "Years (Date)".</summary>
        public string Field => SharedStringStore.Decode(Cache.SlicerCacheDefinition!.SourceName?.Value ?? "");

        /// <summary>The text above the buttons.</summary>
        public string Caption { get => _view.Caption?.Value ?? Field; set => _view.Caption = value; }

        /// <summary>Whether the caption is shown.</summary>
        public bool HasHeader { get => _view.ShowCaption?.Value != false; set => _view.ShowCaption = value ? null : false; }

        /// <summary>The number of buttons side by side.</summary>
        public int ColumnCount
        {
            get => (int)(_view.ColumnCount?.Value ?? 1);
            set => _view.ColumnCount = value is >= 1 and <= 20000 ? value == 1 ? null : (uint)value : throw new ArgumentOutOfRangeException(nameof(value), value, "A slicer needs at least one column.");
        }

        /// <summary>The height of the buttons in points.</summary>
        public double ButtonHeight
        {
            get => (_view.RowHeight?.Value ?? 241300) / 12700.0;
            set => _view.RowHeight = value > 0 ? (uint)Math.Round(value * 12700) : throw new ArgumentOutOfRangeException(nameof(value), value, "The height must be above zero.");
        }

        /// <summary>Such as "SlicerStyleLight2" or "SlicerStyleDark1", up to 6 each. By default that of the workbook.</summary>
        public string? StyleName { get => _view.Style?.Value; set => _view.Style = value; }

        /// <summary>The first line of buttons that shows, when there are more than fit.</summary>
        internal int FirstItem => (int)(_view.StartItem?.Value ?? 0);

        /// <summary>The pivot tables it filters. There are none when it belongs to a table.</summary>
        public IReadOnlyList<PivotTable> PivotTables => SlicerStore.PivotsOf(Book, Cache).Select(p => new PivotTable(p.sheet, p.part)).ToList();

        /// <summary>The table it filters, or null when it belongs to pivot tables.</summary>
        public ExcelTable? Table => SlicerStore.TableOf(Book, Cache) is var (sheet, part, _) ? new ExcelTable(sheet, part) : null;

        /// <summary>The buttons in the order in which Excel shows them: those without data last.</summary>
        public IReadOnlyList<SlicerItem> Items
        {
            get
            {
                var cache = Cache;
                if (SlicerStore.TableOf(Book, cache) is var (sheet, part, column))
                {
                    var link = SlicerStore.TableLink(cache)!;
                    return Arrange(new ExcelTable(sheet, part).ItemsOf(column, link.SortOrder?.Value == X14.TabularSlicerCacheSortOrderValues.Descending), link.CrossFilter?.Value);
                }
                if (SlicerStore.PivotsOf(Book, cache).Select(p => p.part).FirstOrDefault() is not { } pivot || cache.SlicerCacheDefinition!.SlicerCacheData?.GetFirstChild<X14.TabularSlicerCache>() is not { } tabular) return [];
                var source = pivot.PivotTableCacheDefinitionPart!.PivotCacheDefinition!;
                var format = PivotStore.FormatOf(Book, source, cache.SlicerCacheDefinition.SourceName!.Value!);
                bool isJapanese = pivot.PivotTableDefinition!.DataCaption?.Value == "値";
                return Arrange(PivotStore.ItemsOf(source, cache).Select(i => new SlicerItem(PivotStore.CaptionOf(i.value, format, isJapanese), i.value is Internal.Calculation.ExcelError e ? e.Code : i.value, i.isSelected, i.hasData)), tabular.CrossFilter?.Value);
            }
        }

        private static List<SlicerItem> Arrange(IEnumerable<SlicerItem> items, X14.SlicerCacheCrossFilterValues? crossFilter)
            => crossFilter == null || crossFilter == X14.SlicerCacheCrossFilterValues.ShowItemsWithDataAtTop ? items.OrderBy(i => !i.HasData).ToList() : items.ToList();

        /// <summary>Whether items without data look different.</summary>
        internal bool Fades => (SlicerStore.TableLink(Cache)?.CrossFilter ?? Cache.SlicerCacheDefinition!.SlicerCacheData?.GetFirstChild<X14.TabularSlicerCache>()?.CrossFilter)?.Value is not { } value || value != X14.SlicerCacheCrossFilterValues.None;

        /// <summary>
        /// Press the buttons with these values, and release all others. Pivot tables are laid out anew from their source, and
        /// the rows of a table hidden or shown.
        /// </summary>
        /// <param name="values">Values as in <see cref="SlicerItem.Value"/>, or captions; null stands for empty cells.</param>
        public void Select(params object?[] values)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (values.Length == 0) throw new ArgumentException($"No value is given. To show everything, call {nameof(SelectAll)}.", nameof(values));
            var items = Items;
            var comparer = new PivotStore.ItemComparer();
            var chosen = new List<SlicerItem>();
            foreach (var value in values)
            {
                var wanted = PivotStore.Normalized(value);
                var found = items.Where(i => comparer.Equals(PivotStore.Normalized(i.Value), wanted)).ToList();
                if (found.Count == 0 && value is not null) found = items.Where(i => string.Equals(i.Text, Convert.ToString(value, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)).ToList();
                if (found.Count == 0) throw new ArgumentException($"The slicer '{Name}' has no item '{value ?? "(blank)"}'. Available: {string.Join(", ", items.Take(20).Select(i => i.Text))}{(items.Count > 20 ? " …" : "")}", nameof(values));
                chosen.AddRange(found);
            }
            if (Table is { } table) table.Choose(SlicerStore.TableOf(Book, Cache)!.Value.column, chosen);
            else PivotStore.Select(Book, Cache, chosen.Select(i => i.Value).Distinct().ToList());
        }

        /// <summary>Remove the filter.</summary>
        public void SelectAll()
        {
            if (SlicerStore.TableOf(Book, Cache) is var (sheet, part, column)) new ExcelTable(sheet, part).AutoFilter?.Clear(column);
            else PivotStore.Select(Book, Cache, null);
        }

        /// <summary>
        /// Let it filter another pivot table with the same source, too. That table takes over the present selection.
        /// </summary>
        public void Connect(PivotTable table)
        {
            ArgumentNullException.ThrowIfNull(table);
            if (table.Context.Book != Book) throw new ArgumentException("The pivot table belongs to another workbook.", nameof(table));
            if (Table != null) throw new InvalidOperationException("A slicer of a table cannot filter pivot tables.");
            PivotStore.Connect(Book, Cache, table.Context, table.Part);
        }

        /// <summary>Remove the slicer. What it has filtered stays filtered.</summary>
        public override void Delete() => SlicerStore.RemoveView(Sheet, _view);
    }

    public sealed partial class PivotTable
    {
        internal SheetContext Context => _sheet;
        internal PivotTablePart Part => _part;

        /// <summary>
        /// Add a slicer, which filters the table by a column whether the table shows it or not. The table is laid out anew,
        /// as by <see cref="Refresh"/>.
        /// </summary>
        /// <param name="field">Usually just the name of a column. For groups of dates see <see cref="PivotField.GroupBy"/>;
        /// <see cref="PivotField.Only"/> gives a first selection.</param>
        /// <param name="sheet">Where to show it; by default beside the table. Move it with <see cref="ExcelDrawing.AnchorTo"/>.</param>
        public Slicer AddSlicer(PivotField field, Sheet? sheet = null)
        {
            ArgumentNullException.ThrowIfNull(field);
            var target = sheet ?? new Sheet(_sheet);
            target.CheckBook(_sheet.Book);
            var cache = PivotStore.AddSlicer(_sheet, _part, field);
            return target.ShowSlicer(cache, sheet == null ? Range : null);
        }

        /// <summary>The slicers that filter this table, on all sheets.</summary>
        public IReadOnlyList<Slicer> Slicers => Sheet.SlicersOf(_sheet.Book, SlicerStore.CachesOf(_sheet.Book, [_part]));
    }

    public sealed partial class ExcelTable
    {
        /// <summary>Add a slicer, which filters the table by a column. Excel 2013 and later show it.</summary>
        /// <param name="sheet">Where to show it; by default beside the table. Move it with <see cref="ExcelDrawing.AnchorTo"/>.</param>
        public Slicer AddSlicer(string column, Sheet? sheet = null)
        {
            int index = ColumnNames.ToList().FindIndex(n => string.Equals(n, column, StringComparison.OrdinalIgnoreCase));
            if (index < 0) throw new ArgumentException($"The table '{Name}' has no column '{column}'. Available: {string.Join(", ", ColumnNames)}", nameof(column));
            if (HeaderRows == 0) throw new InvalidOperationException("A table without a header row cannot be filtered.");
            var target = sheet ?? new Sheet(_sheet);
            target.CheckBook(_sheet.Book);
            EnsureFilter();
            var cache = SlicerStore.AddTableCache(_sheet.Book, ColumnNames[index], Element.Id!.Value, Element.TableColumns!.Elements<DocumentFormat.OpenXml.Spreadsheet.TableColumn>().ElementAt(index).Id!.Value);
            return target.ShowSlicer(cache, sheet == null ? Range : null);
        }

        /// <summary>The slicers that filter this table, on all sheets.</summary>
        public IReadOnlyList<Slicer> Slicers => Sheet.SlicersOf(_sheet.Book, _sheet.Book.Part.SlicerCacheParts.Where(c => SlicerStore.TableLink(c)?.TableId?.Value == Element.Id?.Value).ToList());

        private AutoFilter EnsureFilter()
        {
            if (AutoFilter is { } known) return known;
            Element.AutoFilter = new DocumentFormat.OpenXml.Spreadsheet.AutoFilter { Reference = (Area with { Row2 = Area.Row2 - TotalRows }).ToString() };
            return AutoFilter!;
        }

        /// <summary>The distinct values of a column as the buttons of a slicer.</summary>
        internal IReadOnlyList<SlicerItem> ItemsOf(int column, bool isDescending)
        {
            var filter = AutoFilter;
            var found = new Dictionary<string, (string text, object? value, bool isSelected, bool hasData)>(StringComparer.OrdinalIgnoreCase);
            for (int row = Area.Row1 + HeaderRows; row <= Area.Row2 - TotalRows; row++)
            {
                int c = Area.Column1 + column - 1;
                var cell = _sheet.FindCell(row, c);
                var text = cell == null ? "" : _sheet.TextOf(cell, _sheet.Book.Styles.Read(_sheet.StyleOf(cell)).Format).Trim();
                bool hasData = filter?.Passes(row, column) != false;
                if (found.TryGetValue(text, out var known)) found[text] = known with { hasData = known.hasData || hasData };
                else found[text] = (text, text.Length == 0 ? null : _sheet.GetValue(row, c), filter?.Matches(row, column) != false, hasData);
            }
            bool isJapanese = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";
            var items = found.Values.OrderBy(i => PivotStore.Normalized(i.value), new PivotStore.ItemOrder(isJapanese)).Select(i => new SlicerItem(i.text.Length > 0 ? i.text : isJapanese ? "(空白)" : "(blank)", i.value, i.isSelected, i.hasData)).ToList();
            if (isDescending) items.Reverse();
            return items;
        }

        internal void Choose(int column, IReadOnlyList<SlicerItem> items) => EnsureFilter().Filter(column, items.Where(i => i.Value is not DateTime).Select(i => i.Value == null ? "" : i.Text).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), items.Select(i => i.Value).OfType<DateTime>().Distinct().ToList());
    }

    public partial class Sheet
    {
        internal void CheckBook(WorkbookContext book)
        {
            if (_sheet.Book != book) throw new ArgumentException("The slicer must be in the workbook of its table.");
        }

        internal static IReadOnlyList<Slicer> SlicersOf(WorkbookContext book, IReadOnlyCollection<SlicerCachePart> caches)
        {
            var names = caches.Select(c => c.SlicerCacheDefinition!.Name?.Value ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            return names.Count == 0 ? [] : book.Sheets.SelectMany(s => new Sheet(s).GetSlicers()).Where(s => names.Contains(s.CacheName)).ToList();
        }

        internal Slicer ShowSlicer(SlicerCachePart cache, Range? beside)
        {
            var field = SharedStringStore.Decode(cache.SlicerCacheDefinition!.SourceName!.Value!);
            const int width = 192, height = 266;
            var view = SlicerStore.AddView(_sheet, cache, field, field);
            var frame = Append<X.GraphicFrame>(GetOrCreateDrawings(), "Slicer", 1, 1, width, height, (id, _) => SlicerStore.FrameXml(id, view.Name!.Value!, SlicerStore.TableLink(cache) != null, width * 9525L, height * 9525L));
            var slicer = new Slicer(_sheet, frame, view);
            if (beside != null)
            {
                // Next to those that are there already.
                int column = Math.Min(ExcelOperator.MAX_COLUMN - 3, beside.ToColumn + 2);
                var others = GetSlicers().Where(s => s.Name != slicer.Name && s.RowIndex == beside.Row - 1).ToList();
                if (others.Count > 0) column = Math.Min(ExcelOperator.MAX_COLUMN - 3, Math.Max(column, others.Max(s => s.GetAnchorRange().ToColumn) + 1));
                (slicer.RowIndex, slicer.ColumnIndex) = (beside.Row - 1, column - 1);
            }
            // The rows of a table come and go with its filter.
            if (slicer.Table != null) slicer.Placement = DrawingPlacement.FreeFloating;
            return slicer;
        }

        /// <summary>All slicers on the sheet.</summary>
        public IReadOnlyList<Slicer> GetSlicers() => DrawingElements<X.GraphicFrame>().Select(f => (f, view: SlicerStore.View(_sheet, f))).Where(p => p.view != null).Select(p => new Slicer(_sheet, p.f, p.view!)).ToList();

        /// <summary>Find a slicer by its name.</summary>
        public Slicer GetSlicer(string name) => ByName(GetSlicers(), name);
    }
}
