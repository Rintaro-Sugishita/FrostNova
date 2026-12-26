using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X14 = DocumentFormat.OpenXml.Office2010.Excel;

namespace FrostNova.Core.ExcelWork.Internal
{
    internal static partial class PivotStore
    {
        #region slicers

        private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>The field of a cache, as options would name it.</summary>
        public static PivotField FieldOf(S.PivotCacheDefinition cache, string name)
        {
            var fields = cache.CacheFields!.Elements<S.CacheField>().ToList();
            var field = fields.FirstOrDefault(f => Same(f.Name?.Value, name)) ?? throw new InvalidOperationException($"The pivot tables have no field '{name}'.");
            var range = field.FieldGroup?.GetFirstChild<S.RangeProperties>();
            var plain = SharedStringStore.Decode(name);
            if (range == null) return plain;
            if (field.DatabaseField?.Value != false) return new PivotField(plain) { GroupBy = PivotGrouping.Numbers };
            return new PivotField(SharedStringStore.Decode(fields[(int)field.FieldGroup!.Base!.Value].Name!.Value!)) { GroupBy = range.GroupBy!.InnerText switch { "years" => PivotGrouping.Years, "quarters" => PivotGrouping.Quarters, "months" => PivotGrouping.Months, "days" => PivotGrouping.Days, _ => throw Unknown("groups of this kind") } };
        }

        /// <summary>Change the filter of a field, wherever it is. A field the table does not have yet is filtered without being shown.</summary>
        private static Shape Filtered(Shape shape, PivotField field, Func<PivotField, PivotField> change)
        {
            bool isFound = false;
            IReadOnlyList<PivotField> In(IReadOnlyList<PivotField> list) => list.Select(f =>
            {
                // Ranges of numbers replace the values, so there is only one such field.
                if (!Same(f.Column, field.Column) || f.GroupBy != field.GroupBy && !(field.GroupBy == PivotGrouping.None && f.GroupBy == PivotGrouping.Numbers)) return f;
                isFound = true;
                return change(f);
            }).ToList();
            var result = new Shape(shape.Options with { Rows = In(shape.Options.Rows), Columns = In(shape.Options.Columns), Filters = In(shape.Options.Filters) }, In(shape.Sliced));
            return isFound ? result : result with { Sliced = [.. result.Sliced, change(field with { Sort = PivotSort.Ascending })] };
        }

        private static uint SlicerIdOf(PivotTableCacheDefinitionPart cache, bool isNew = false)
        {
            var known = cache.PivotCacheDefinition!.Descendants<X14.PivotCacheDefinition>().FirstOrDefault();
            if (!isNew && known?.PivotCacheId?.Value is { } id) return id;
            uint next = cache.GetParentParts().OfType<WorkbookPart>().SelectMany(w => w.PivotTableCacheDefinitionParts).SelectMany(p => p.PivotCacheDefinition!.Descendants<X14.PivotCacheDefinition>()).Select(d => d.PivotCacheId?.Value ?? 0).DefaultIfEmpty(0u).Max() + 1;
            if (known == null)
            {
                const string uri = "{725AE2AE-9491-48be-B2B4-4EB974FC3084}";
                var list = cache.PivotCacheDefinition.GetFirstChild<S.PivotCacheDefinitionExtensionList>() ?? cache.PivotCacheDefinition.AppendChild(new S.PivotCacheDefinitionExtensionList());
                var extension = new S.PivotCacheDefinitionExtension { Uri = uri };
                extension.AddNamespaceDeclaration("x14", "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main");
                extension.AppendChild(known = new X14.PivotCacheDefinition());
                list.AppendChild(extension);
            }
            known.PivotCacheId = next;
            return next;
        }

        private static bool IsFor(string? sourceName, string column) => Same(SharedStringStore.Decode(sourceName ?? ""), column);

        /// <summary>Make a slicer cache for a field of a pivot table.</summary>
        public static SlicerCachePart AddSlicer(SheetContext sheet, PivotTablePart pivot, PivotField field)
        {
            var book = sheet.Book;
            var cache = pivot.PivotTableCacheDefinitionPart!;
            // A selection the field already has is kept.
            var reports = Layout(book, cache, (part, shape) => part == pivot ? Filtered(shape, field, f => field.Only == null ? f : f with { Only = field.Only }) : shape);
            var column = reports[pivot].ColumnOf(field);
            // A table has one cache for a field, whose selection all slicers for it share.
            if (SlicerStore.CachesOf(book, [pivot]).FirstOrDefault(c => IsFor(c.SlicerCacheDefinition!.SourceName?.Value, column.Name)) is { } known) return known;
            var slicer = SlicerStore.AddPivotCache(book, column.Name, SlicerIdOf(cache));
            SlicerStore.Connect(slicer, sheet, pivot);
            reports[pivot].WriteSlicer(slicer.SlicerCacheDefinition!);
            return slicer;
        }

        /// <summary>Filter all pivot tables of a slicer.</summary>
        /// <param name="only">The items to show, or null for all.</param>
        public static void Select(WorkbookContext book, SlicerCachePart slicer, IReadOnlyCollection<object?>? only)
        {
            var pivots = SlicerStore.PivotsOf(book, slicer).Select(p => p.part).ToHashSet();
            if (pivots.Count == 0) throw Unknown("a source outside this workbook");
            var cache = pivots.First().PivotTableCacheDefinitionPart!;
            var field = FieldOf(cache.PivotCacheDefinition!, slicer.SlicerCacheDefinition!.SourceName!.Value!);
            Layout(book, cache, (part, shape) => pivots.Contains(part) ? Filtered(shape, field, f => f with { Only = only }) : shape);
        }

        /// <summary>Let a slicer filter another pivot table, too. Both must have the same source, and share one cache from now on.</summary>
        public static void Connect(WorkbookContext book, SlicerCachePart slicer, SheetContext sheet, PivotTablePart pivot)
        {
            var connected = SlicerStore.PivotsOf(book, slicer).Select(p => p.part).ToList();
            if (connected.Contains(pivot)) return;
            if (connected.Count == 0) throw Unknown("a source outside this workbook");
            var cache = connected[0].PivotTableCacheDefinitionPart!;
            var name = slicer.SlicerCacheDefinition!.SourceName!.Value!;
            if (SlicerStore.CachesOf(book, [pivot]).Any(c => IsFor(c.SlicerCacheDefinition!.SourceName?.Value, SharedStringStore.Decode(name)))) throw new InvalidOperationException($"The pivot table already has another slicer for '{SharedStringStore.Decode(name)}'. Delete that first.");
            var field = FieldOf(cache.PivotCacheDefinition!, name);
            // The selection of the slicer holds for the new table as well.
            var only = SelectionOf(cache.PivotCacheDefinition!, slicer);
            var reports = Join(book, connected[0], pivot, "A slicer", shape => Filtered(shape, field, f => f with { Only = only }));
            SlicerStore.Connect(slicer, sheet, pivot);
            reports[pivot].WriteSlicer(slicer.SlicerCacheDefinition!);
        }

        /// <summary>The items of a slicer with their values.</summary>
        public static IEnumerable<(object? value, bool isSelected, bool hasData)> ItemsOf(S.PivotCacheDefinition cache, SlicerCachePart slicer)
        {
            var field = cache.CacheFields!.Elements<S.CacheField>().FirstOrDefault(f => Same(f.Name?.Value, slicer.SlicerCacheDefinition!.SourceName?.Value));
            var values = (field?.FieldGroup?.GetFirstChild<S.GroupItems>() ?? (DocumentFormat.OpenXml.OpenXmlCompositeElement?)field?.SharedItems)?.ChildElements.ToList();
            if (values == null) yield break;
            foreach (var item in slicer.SlicerCacheDefinition!.Descendants<X14.TabularSlicerCacheItem>())
                if (item.Atom?.Value is { } index && index < values.Count) yield return (ValueOf(values[(int)index]), item.IsSelected?.Value == true, item.NonDisplay?.Value != true);
        }

        private static List<object?>? SelectionOf(S.PivotCacheDefinition cache, SlicerCachePart slicer)
        {
            var items = ItemsOf(cache, slicer).ToList();
            return items.All(i => i.isSelected) ? null : items.Where(i => i.isSelected).Select(i => i.value).ToList();
        }

        /// <summary>The number format of the values of a field.</summary>
        public static string FormatOf(WorkbookContext book, S.PivotCacheDefinition cache, string name)
            => cache.CacheFields!.Elements<S.CacheField>().FirstOrDefault(f => Same(f.Name?.Value, name))?.NumberFormatId?.Value is > 0 and var id ? book.Styles.CodeOf(id) ?? "" : "";

        #endregion

        #region copies of sheets

        /// <summary>
        /// Connect pivot tables on copied sheets. They read the same source as the originals, or its copy if that was copied
        /// along. Tables with the same source share one cache, as in Excel.
        /// </summary>
        /// <param name="tables">The new names of copied tables.</param>
        /// <param name="tableIds">The new numbers of copied tables.</param>
        public static void FollowCopies(WorkbookContext from, IReadOnlyList<(SheetContext source, SheetContext copy)> sheets, Dictionary<string, string> tables, Dictionary<uint, uint> tableIds)
        {
            if (sheets.Count == 0) return;
            var book = sheets[0].copy.Book;
            var caches = new Dictionary<PivotTableCacheDefinitionPart, (PivotTableCacheDefinitionPart part, uint id)>();
            foreach (var (source, copy) in sheets)
            {
                var twins = copy.Part.PivotTableParts.ToList();
                foreach (var original in source.Part.PivotTableParts.ToList())
                {
                    var definition = original.PivotTableDefinition!;
                    var twin = twins.First(t => t.PivotTableDefinition!.Name?.Value == definition.Name?.Value && t.PivotTableDefinition.Location?.Reference?.Value == definition.Location?.Reference?.Value);
                    twins.Remove(twin);
                    foreach (var id in twin.PivotTableDefinition!.GetAttributes().Where(a => a.LocalName == "uid").ToList()) twin.PivotTableDefinition.RemoveAttribute(id.LocalName, id.NamespaceUri);
                    if (from != book) ImportFormats(from, book, twin.PivotTableDefinition);
                    if (original.PivotTableCacheDefinitionPart is not { } cache) continue;
                    var copied = twin.PivotTableCacheDefinitionPart!;
                    if (!caches.TryGetValue(cache, out var known))
                    {
                        var place = SourceOf(from, cache.PivotCacheDefinition!);
                        var target = place == null ? null : sheets.FirstOrDefault(s => s.source == place.Value.sheet).copy;
                        if (target == null && from == book) known = (cache, twin.PivotTableDefinition.CacheId!.Value);
                        else
                        {
                            book.Part.AddPart(copied);
                            var content = copied.PivotCacheDefinition!;
                            if (content.CacheSource?.GetFirstChild<S.WorksheetSource>() is { } link)
                            {
                                if (target == null)
                                {
                                    // Without its source here, the table still shows what it has, but cannot be refreshed.
                                    if (SourceOf(book, content) == null) content.RefreshOnLoad = null;
                                }
                                else if (link.Reference != null) link.Sheet = target.Name;
                                else if (link.Name?.Value is { } name && tables.TryGetValue(name, out var renamed)) link.Name = renamed;
                                // Names cannot follow, because the copy has one of its own with the same name.
                                else (link.Name, link.Reference, link.Sheet) = (null, place!.Value.area.ToString(), target.Name);
                            }
                            else if (from != book) content.RefreshOnLoad = null;
                            foreach (var id in content.GetAttributes().Where(a => a.LocalName == "uid").ToList()) content.RemoveAttribute(id.LocalName, id.NamespaceUri);
                            if (content.Descendants<X14.PivotCacheDefinition>().Any()) SlicerIdOf(copied, true);
                            if (from != book) foreach (var field in content.CacheFields?.Elements<S.CacheField>() ?? []) if (field.NumberFormatId?.Value is { } format) field.NumberFormatId = NumberFormat(from, book, format);
                            known = (copied, Enlist(book, copied));
                        }
                        caches[cache] = known;
                    }
                    if (copied != known.part)
                    {
                        twin.DeletePart(copied);
                        twin.AddPart(known.part);
                    }
                    twin.PivotTableDefinition.CacheId = known.id;
                }
            }
            SlicerStore.FollowCopies(from, sheets, tableIds, p => SlicerIdOf(p.PivotTableCacheDefinitionPart!));
            TimelineStore.FollowCopies(from, sheets, p => SlicerIdOf(p.PivotTableCacheDefinitionPart!));
        }

        private static uint NumberFormat(WorkbookContext from, WorkbookContext to, uint id) => id == 0 || from.Styles.CodeOf(id) is not { } code ? id : to.Styles.NumberFormatId(code);

        private static void ImportFormats(WorkbookContext from, WorkbookContext to, S.PivotTableDefinition definition)
        {
            foreach (var field in definition.Descendants<S.PivotField>()) if (field.NumberFormatId?.Value is { } id) field.NumberFormatId = NumberFormat(from, to, id);
            foreach (var field in definition.Descendants<S.DataField>()) if (field.NumberFormatId?.Value is { } id) field.NumberFormatId = NumberFormat(from, to, id);
            foreach (var format in definition.Descendants<S.Format>())
            {
                if (format.FormatId?.Value is not { } id) continue;
                format.FormatId = from.Styles.DifferentialAt(id) is { } look ? to.Styles.AddDifferential((S.DifferentialFormat)look.CloneNode(true)) : null;
            }
        }

        #endregion
    }
}
