using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using System.Text.RegularExpressions;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;
using X15 = DocumentFormat.OpenXml.Office2013.Excel;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>The parts of timelines, which are arranged like those of slicers: see <see cref="SlicerStore"/>.</summary>
    internal static class TimelineStore
    {
        private const string Namespace15 = "http://schemas.microsoft.com/office/spreadsheetml/2010/11/main";
        private const string FrameUri = "http://schemas.microsoft.com/office/drawing/2012/timeslicer";
        private const string BookUri = "{D0CA8CA8-9F24-4464-BF8E-62219DCF47F9}", SheetUri = "{7E03D99C-DC04-49d9-9315-930204A7B6E9}";

        private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        #region find

        public static TimeLineCachePart? CacheOf(WorkbookContext book, string? name) => book.Part.TimeLineCacheParts.FirstOrDefault(p => Same(p.TimelineCacheDefinition!.Name?.Value, name));

        public static IEnumerable<X15.Timeline> ViewsOf(SheetContext sheet) => sheet.Part.TimeLineParts.SelectMany(p => p.Timelines!.Elements<X15.Timeline>());

        public static X15.Timeline? View(SheetContext sheet, X.GraphicFrame frame) => Reference(frame) is { } name ? ViewsOf(sheet).FirstOrDefault(v => Same(v.Name?.Value, name)) : null;

        private static OpenXmlElement? Pointer(X.GraphicFrame frame) => frame.Graphic?.GraphicData is { } data && data.Uri?.Value == FrameUri ? data.ChildElements.FirstOrDefault(e => e.LocalName == "timeslicer") : null;

        private static string? Reference(X.GraphicFrame frame) => Pointer(frame)?.GetAttributes().FirstOrDefault(a => a.LocalName == "name").Value;

        private static IEnumerable<X.GraphicFrame> FramesOf(SheetContext sheet) => sheet.Part.DrawingsPart?.WorksheetDrawing?.Descendants<X.GraphicFrame>().Where(f => Pointer(f) != null) ?? [];

        /// <summary>The pivot tables a timeline filters.</summary>
        public static IEnumerable<(SheetContext sheet, PivotTablePart part)> PivotsOf(WorkbookContext book, TimeLineCachePart cache)
        {
            foreach (var entry in cache.TimelineCacheDefinition!.TimelineCachePivotTables?.Elements<X15.TimelineCachePivotTable>() ?? [])
            {
                if (book.Sheets.FirstOrDefault(s => s.Entry.SheetId?.Value == entry.TabId?.Value) is not { } sheet) continue;
                if (sheet.Part.PivotTableParts.FirstOrDefault(p => Same(p.PivotTableDefinition!.Name?.Value, entry.Name?.Value)) is { } part) yield return (sheet, part);
            }
        }

        public static List<TimeLineCachePart> CachesOf(WorkbookContext book, IEnumerable<PivotTablePart> pivots)
        {
            var set = pivots.ToHashSet();
            return book.Part.TimeLineCacheParts.Where(c => PivotsOf(book, c).Any(p => set.Contains(p.part))).ToList();
        }

        #endregion

        #region create

        private static string CacheName(WorkbookContext book, string column)
        {
            var used = (book.Xml.DefinedNames?.Elements<S.DefinedName>().Select(d => d.Name?.Value ?? "") ?? []).Concat(book.TableNames()).Concat(book.Part.TimeLineCacheParts.Select(p => p.TimelineCacheDefinition!.Name?.Value ?? "")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = "NativeTimeline_" + Regex.Replace(column, @"[^\p{L}\p{N}\p{M}_.]", "_");
            var result = name = name.Length > 200 ? name[..200] : name;
            for (int n = 1; used.Contains(result); n++) result = name + n;
            return result;
        }

        private static TimeLineCachePart AddCache(WorkbookContext book, X15.TimelineCacheDefinition definition)
        {
            var part = book.Part.AddNewPart<TimeLineCachePart>();
            part.TimelineCacheDefinition = definition;
            var list = book.Xml.GetFirstChild<S.WorkbookExtensionList>();
            if (list == null && !book.Xml.AddChild(list = new S.WorkbookExtensionList(), false)) book.Xml.AppendChild(list);
            var extension = list!.Elements<S.WorkbookExtension>().FirstOrDefault(e => Same(e.Uri?.Value, BookUri));
            if (extension == null)
            {
                extension = new S.WorkbookExtension { Uri = BookUri };
                extension.AddNamespaceDeclaration("x15", Namespace15);
                list.AppendChild(extension);
            }
            (extension.GetFirstChild<X15.TimelineCacheReferences>() ?? extension.AppendChild(new X15.TimelineCacheReferences())).AppendChild(new X15.TimelineCacheReference { Id = book.Part.GetIdOfPart(part) });
            (book.Xml.DefinedNames ??= new S.DefinedNames()).AppendChild(new S.DefinedName("#N/A") { Name = definition.Name!.Value });
            return part;
        }

        public static TimeLineCachePart AddCache(WorkbookContext book, string column, uint pivotCacheId) => AddCache(book, new X15.TimelineCacheDefinition(new X15.TimelineCachePivotTables(),
            new X15.TimelineState(new X15.BoundsTimelineRange()) { MinimalRefreshVersion = 6, LastRefreshVersion = 6, PivotCacheId = pivotCacheId, FilterType = S.PivotFilterValues.Unknown })
        {
            Name = CacheName(book, column), SourceName = SharedStringStore.Encode(column),
        });

        public static void Connect(TimeLineCachePart cache, SheetContext sheet, PivotTablePart pivot)
            => cache.TimelineCacheDefinition!.TimelineCachePivotTables!.AppendChild(new X15.TimelineCachePivotTable { TabId = sheet.Entry.SheetId!.Value, Name = pivot.PivotTableDefinition!.Name!.Value });

        /// <summary>Show a cache on a sheet. The frame in the drawing is still to be made.</summary>
        public static X15.Timeline AddView(SheetContext sheet, TimeLineCachePart cache, string name)
        {
            var list = sheet.Xml.GetFirstChild<S.WorksheetExtensionList>() ?? sheet.AddElement(new S.WorksheetExtensionList());
            var extension = list.Elements<S.WorksheetExtension>().FirstOrDefault(e => Same(e.Uri?.Value, SheetUri));
            if (extension == null)
            {
                extension = new S.WorksheetExtension { Uri = SheetUri };
                extension.AddNamespaceDeclaration("x15", Namespace15);
                list.AppendChild(extension);
            }
            TimeLinePart part;
            if (extension.Descendants<X15.TimelineReference>().FirstOrDefault()?.Id?.Value is { } id) part = (TimeLinePart)sheet.Part.GetPartById(id);
            else
            {
                part = sheet.Part.AddNewPart<TimeLinePart>();
                part.Timelines = new X15.Timelines();
                extension.RemoveAllChildren();
                extension.AppendChild(new X15.TimelineReferences(new X15.TimelineReference { Id = sheet.Part.GetIdOfPart(part) }));
            }
            return part.Timelines!.AppendChild(new X15.Timeline
            {
                Name = SlicerStore.ViewName(sheet.Book, name), Cache = cache.TimelineCacheDefinition!.Name!.Value, Caption = name, Level = 2, SelectionLevel = 2,
                ScrollPosition = cache.TimelineCacheDefinition.TimelineState!.BoundsTimelineRange!.StartDate!.Value,
            });
        }

        /// <summary>The frame that shows a timeline in a drawing.</summary>
        public static string FrameXml(uint id, string name, long width, long height)
        {
            var escaped = System.Security.SecurityElement.Escape(name);
            return $"""
                <mc:AlternateContent xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"><mc:Choice Requires="tsle" xmlns:tsle="{FrameUri}"><xdr:graphicFrame macro=""><xdr:nvGraphicFramePr><xdr:cNvPr id="{id}" name="{escaped}"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm><a:graphic><a:graphicData uri="{FrameUri}"><tsle:timeslicer name="{escaped}"/></a:graphicData></a:graphic></xdr:graphicFrame></mc:Choice><mc:Fallback><xdr:sp macro="" textlink=""><xdr:nvSpPr><xdr:cNvPr id="{id + 1}" name=""/><xdr:cNvSpPr><a:spLocks noTextEdit="1"/></xdr:cNvSpPr></xdr:nvSpPr><xdr:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{width}" cy="{height}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:solidFill><a:prstClr val="white"/></a:solidFill><a:ln w="1"><a:solidFill><a:prstClr val="green"/></a:solidFill></a:ln></xdr:spPr><xdr:txBody><a:bodyPr vertOverflow="clip" horzOverflow="clip"/><a:lstStyle/><a:p><a:r><a:rPr lang="en-US" sz="1100"/><a:t>This timeline needs Excel 2013 or later.</a:t></a:r></a:p></xdr:txBody></xdr:sp></mc:Fallback></mc:AlternateContent>
                """;
        }

        public static void RenameFrame(X.GraphicFrame frame, string name) => Pointer(frame)!.SetAttribute(new OpenXmlAttribute("name", "", name));

        #endregion

        #region remove

        /// <summary>Remove a view and its frame; without another view, the cache goes as well.</summary>
        public static void RemoveView(SheetContext sheet, X15.Timeline view)
        {
            Drop(sheet, view);
            Clean(sheet.Book);
        }

        private static void Drop(SheetContext sheet, X15.Timeline view)
        {
            var name = view.Name?.Value;
            foreach (var frame in FramesOf(sheet).Where(f => Same(Reference(f), name)).ToList())
            {
                var whole = frame.Ancestors<AlternateContent>().LastOrDefault() ?? (OpenXmlElement)frame;
                if (whole.Parent is X.TwoCellAnchor or X.OneCellAnchor or X.AbsoluteAnchor) whole.Parent.Remove(); else whole.Remove();
            }
            foreach (var part in sheet.Part.TimeLineParts.ToList())
            {
                if (view.Parent != part.Timelines) continue;
                view.Remove();
                if (part.Timelines!.HasChildren) break;
                var id = sheet.Part.GetIdOfPart(part);
                foreach (var reference in sheet.Xml.Descendants<X15.TimelineReference>().Where(r => r.Id?.Value == id).ToList()) RemoveReference<S.WorksheetExtension, X15.TimelineReference>(reference);
                sheet.Part.DeletePart(part);
                break;
            }
        }

        private static void RemoveReference<TExtension, TReference>(TReference reference) where TExtension : OpenXmlElement where TReference : OpenXmlElement
        {
            var extension = reference.Ancestors<TExtension>().First();
            reference.Remove();
            if (extension.Descendants<TReference>().Any()) return;
            var list = extension.Parent!;
            extension.Remove();
            if (!list.HasChildren) list.Remove();
        }

        /// <summary>After something was removed: drop timelines that have nothing left to filter, and caches that no timeline shows.</summary>
        public static void Clean(WorkbookContext book)
        {
            foreach (var cache in book.Part.TimeLineCacheParts.ToList())
            {
                var definition = cache.TimelineCacheDefinition!;
                bool isAlive = true;
                if (definition.TimelineCachePivotTables is { HasChildren: true } list)
                {
                    foreach (var entry in list.Elements<X15.TimelineCachePivotTable>().ToList())
                        if (!book.Sheets.Any(s => s.Entry.SheetId?.Value == entry.TabId?.Value && s.Part.PivotTableParts.Any(p => Same(p.PivotTableDefinition!.Name?.Value, entry.Name?.Value)))) entry.Remove();
                    isAlive = list.HasChildren;
                }
                var views = book.Sheets.SelectMany(s => ViewsOf(s).Where(v => Same(v.Cache?.Value, definition.Name?.Value)).Select(v => (s, v))).ToList();
                if (isAlive && views.Count > 0) continue;
                var id = book.Part.GetIdOfPart(cache);
                foreach (var reference in book.Xml.Descendants<X15.TimelineCacheReference>().Where(r => r.Id?.Value == id).ToList()) RemoveReference<S.WorkbookExtension, X15.TimelineCacheReference>(reference);
                foreach (var defined in book.Xml.DefinedNames?.Elements<S.DefinedName>().Where(d => Same(d.Name?.Value, definition.Name?.Value)).ToList() ?? []) defined.Remove();
                if (book.Xml.DefinedNames is { HasChildren: false } empty) empty.Remove();
                book.Part.DeletePart(cache);
                foreach (var (sheet, view) in views) Drop(sheet, view);
            }
        }

        #endregion

        /// <summary>Give the timelines on copied sheets names of their own, and let them filter the copies of their tables.</summary>
        public static void FollowCopies(WorkbookContext from, IReadOnlyList<(SheetContext source, SheetContext copy)> sheets, Func<PivotTablePart, uint> pivotCacheIdOf)
        {
            var book = sheets[0].copy.Book;
            var caches = new Dictionary<TimeLineCachePart, TimeLineCachePart?>();
            TimeLineCachePart? Twin(TimeLineCachePart cache)
            {
                if (caches.TryGetValue(cache, out var known)) return known;
                var definition = (X15.TimelineCacheDefinition)cache.TimelineCacheDefinition!.CloneNode(true);
                foreach (var id in definition.GetAttributes().Where(a => a.LocalName == "uid").ToList()) definition.RemoveAttribute(id.LocalName, id.NamespaceUri);
                bool isCopied = false;
                if (definition.TimelineCachePivotTables is { } list)
                {
                    list.RemoveAllChildren();
                    foreach (var (sheet, pivot) in PivotsOf(from, cache))
                    {
                        if (sheets.FirstOrDefault(s => s.source == sheet).copy is not { } copy) continue;
                        var name = pivot.PivotTableDefinition!.Name!.Value;
                        list.AppendChild(new X15.TimelineCachePivotTable { TabId = copy.Entry.SheetId!.Value, Name = name });
                        definition.TimelineState!.PivotCacheId = pivotCacheIdOf(copy.Part.PivotTableParts.First(p => Same(p.PivotTableDefinition!.Name?.Value, name)));
                        isCopied = true;
                    }
                }
                if (!isCopied) return caches[cache] = from == book ? cache : null;
                definition.Name = CacheName(book, SharedStringStore.Decode(definition.SourceName!.Value!));
                return caches[cache] = AddCache(book, definition);
            }

            foreach (var (_, copy) in sheets)
            {
                foreach (var view in ViewsOf(copy).ToList())
                {
                    var old = view.Name?.Value;
                    foreach (var id in view.GetAttributes().Where(a => a.LocalName == "uid").ToList()) view.RemoveAttribute(id.LocalName, id.NamespaceUri);
                    if (CacheOf(from, view.Cache?.Value) is not { } cache || Twin(cache) is not { } twin)
                    {
                        RemoveView(copy, view);
                        continue;
                    }
                    var frames = FramesOf(copy).Where(f => Same(Reference(f), old)).ToList();
                    view.Cache = twin.TimelineCacheDefinition!.Name!.Value;
                    // Without its name for a moment, so that it does not count as a used one.
                    view.Name = "";
                    var name = SlicerStore.ViewName(book, old ?? "Timeline");
                    view.Name = name;
                    foreach (var frame in frames)
                    {
                        RenameFrame(frame, name);
                        if (frame.NonVisualGraphicFrameProperties?.NonVisualDrawingProperties is { } properties) properties.Name = name;
                    }
                }
            }
        }
    }
}
