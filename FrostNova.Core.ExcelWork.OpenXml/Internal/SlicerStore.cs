using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using System.Text.RegularExpressions;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;
using X14 = DocumentFormat.OpenXml.Office2010.Excel;
using X15 = DocumentFormat.OpenXml.Office2013.Excel;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// The parts of slicers: the frame in the drawing, the view of the sheet with its look, and the cache of the workbook
    /// with what is filtered. The names connect them.
    /// </summary>
    internal static class SlicerStore
    {
        private const string Namespace14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main", Namespace15 = "http://schemas.microsoft.com/office/spreadsheetml/2010/11/main";
        private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        public const string FrameUri = "http://schemas.microsoft.com/office/drawing/2010/slicer";

        private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        #region find

        public static SlicerCachePart? CacheOf(WorkbookContext book, string? name) => book.Part.SlicerCacheParts.FirstOrDefault(p => Same(p.SlicerCacheDefinition!.Name?.Value, name));

        public static IEnumerable<X14.Slicer> ViewsOf(SheetContext sheet) => sheet.Part.SlicersParts.SelectMany(p => p.Slicers!.Elements<X14.Slicer>());

        private static IEnumerable<X14.Slicer> Views(WorkbookContext book) => book.Sheets.SelectMany(ViewsOf);

        public static X14.Slicer? View(SheetContext sheet, X.GraphicFrame frame) => Reference(frame) is { } name ? ViewsOf(sheet).FirstOrDefault(v => Same(v.Name?.Value, name)) : null;

        private static OpenXmlElement? Pointer(X.GraphicFrame frame) => frame.Graphic?.GraphicData is { } data && data.Uri?.Value == FrameUri ? data.ChildElements.FirstOrDefault(e => e.LocalName == "slicer") : null;

        private static string? Reference(X.GraphicFrame frame) => Pointer(frame)?.GetAttributes().FirstOrDefault(a => a.LocalName == "name").Value;

        public static IEnumerable<X.GraphicFrame> FramesOf(SheetContext sheet) => sheet.Part.DrawingsPart?.WorksheetDrawing?.Descendants<X.GraphicFrame>().Where(f => Pointer(f) != null) ?? [];

        /// <summary>The pivot tables a slicer filters.</summary>
        public static IEnumerable<(SheetContext sheet, PivotTablePart part)> PivotsOf(WorkbookContext book, SlicerCachePart cache)
        {
            foreach (var entry in cache.SlicerCacheDefinition!.SlicerCachePivotTables?.Elements<X14.SlicerCachePivotTable>() ?? [])
            {
                if (book.Sheets.FirstOrDefault(s => s.Entry.SheetId?.Value == entry.TabId?.Value) is not { } sheet) continue;
                if (sheet.Part.PivotTableParts.FirstOrDefault(p => Same(p.PivotTableDefinition!.Name?.Value, entry.Name?.Value)) is { } part) yield return (sheet, part);
            }
        }

        public static bool Controls(WorkbookContext book, SlicerCachePart cache, PivotTablePart pivot) => PivotsOf(book, cache).Any(p => p.part == pivot);

        public static List<SlicerCachePart> CachesOf(WorkbookContext book, IEnumerable<PivotTablePart> pivots)
        {
            var set = pivots.ToHashSet();
            return book.Part.SlicerCacheParts.Where(c => PivotsOf(book, c).Any(p => set.Contains(p.part))).ToList();
        }

        /// <summary>What a slicer for a table refers to, or null.</summary>
        public static X15.TableSlicerCache? TableLink(SlicerCachePart cache) => cache.SlicerCacheDefinition!.Descendants<X15.TableSlicerCache>().FirstOrDefault();

        /// <summary>The table and the 1-based column a slicer filters.</summary>
        public static (SheetContext sheet, TableDefinitionPart part, int column)? TableOf(WorkbookContext book, SlicerCachePart cache)
        {
            if (TableLink(cache) is not { } link) return null;
            foreach (var sheet in book.Sheets)
            {
                if (sheet.Part.TableDefinitionParts.FirstOrDefault(p => p.Table!.Id?.Value == link.TableId?.Value) is not { } part) continue;
                int column = part.Table!.TableColumns!.Elements<S.TableColumn>().ToList().FindIndex(c => c.Id?.Value == link.Column?.Value);
                return column < 0 ? null : (sheet, part, column + 1);
            }
            return null;
        }

        #endregion

        #region create

        /// <summary>A name for a cache that nothing in the workbook uses.</summary>
        private static string CacheName(WorkbookContext book, string column)
        {
            var used = (book.Xml.DefinedNames?.Elements<S.DefinedName>().Select(d => d.Name?.Value ?? "") ?? []).Concat(book.TableNames()).Concat(book.Part.SlicerCacheParts.Select(p => p.SlicerCacheDefinition!.Name?.Value ?? "")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = column.StartsWith("Slicer_", StringComparison.Ordinal) || column.StartsWith("スライサー_", StringComparison.Ordinal) ? column : "Slicer_" + Regex.Replace(column, @"[^\p{L}\p{N}\p{M}_.]", "_");
            var result = name = name.Length > 200 ? name[..200] : name;
            for (int n = 1; used.Contains(result); n++) result = name + n;
            return result;
        }

        /// <summary>The names of slicers and timelines, which must all be different.</summary>
        public static HashSet<string> NamesOf(WorkbookContext book) => Views(book).Select(v => v.Name?.Value ?? "").Concat(book.Sheets.SelectMany(TimelineStore.ViewsOf).Select(v => v.Name?.Value ?? "")).ToHashSet(StringComparer.OrdinalIgnoreCase);

        public static string ViewName(WorkbookContext book, string name)
        {
            var used = NamesOf(book);
            var result = name;
            for (int n = 1; used.Contains(result); n++) result = $"{name} {n}";
            return result;
        }

        private static SlicerCachePart AddCache(WorkbookContext book, X14.SlicerCacheDefinition definition, bool isTable)
        {
            var part = book.Part.AddNewPart<SlicerCachePart>();
            part.SlicerCacheDefinition = definition;
            var list = book.Xml.GetFirstChild<S.WorkbookExtensionList>();
            if (list == null && !book.Xml.AddChild(list = new S.WorkbookExtensionList(), false)) book.Xml.AppendChild(list);
            string uri = isTable ? "{46BE6895-7355-4a93-B00E-2C351335B9C9}" : "{BBE1A952-AA13-448e-AADC-164F8A28A991}";
            var extension = list!.Elements<S.WorkbookExtension>().FirstOrDefault(e => Same(e.Uri?.Value, uri));
            if (extension == null)
            {
                extension = new S.WorkbookExtension { Uri = uri };
                extension.AddNamespaceDeclaration(isTable ? "x15" : "x14", isTable ? Namespace15 : Namespace14);
                // Excel writes the slicers of pivot tables first.
                if (isTable) list.AppendChild(extension); else list.PrependChild(extension);
            }
            OpenXmlCompositeElement? caches = isTable ? extension.GetFirstChild<X15.SlicerCaches>() : extension.GetFirstChild<X14.SlicerCaches>();
            if (caches == null)
            {
                caches = isTable ? new X15.SlicerCaches() : new X14.SlicerCaches();
                caches.AddNamespaceDeclaration("x14", Namespace14);
                extension.AppendChild(caches);
            }
            caches.AppendChild(new X14.SlicerCache { Id = book.Part.GetIdOfPart(part) });
            (book.Xml.DefinedNames ??= new S.DefinedNames()).AppendChild(new S.DefinedName("#N/A") { Name = definition.Name!.Value });
            return part;
        }

        public static SlicerCachePart AddPivotCache(WorkbookContext book, string column, uint pivotCacheId) => AddCache(book, new X14.SlicerCacheDefinition(new X14.SlicerCachePivotTables(), new X14.SlicerCacheData(new X14.TabularSlicerCache(new X14.TabularSlicerCacheItems { Count = 0 }) { PivotCacheId = pivotCacheId }))
        {
            Name = CacheName(book, column), SourceName = SharedStringStore.Encode(column),
        }, false);

        public static SlicerCachePart AddTableCache(WorkbookContext book, string column, uint table, uint columnId) => AddCache(book, new X14.SlicerCacheDefinition($$"""
            <slicerCacheDefinition xmlns="{{Namespace14}}" xmlns:x="{{Main}}" xmlns:x15="{{Namespace15}}"><extLst><x:ext uri="{2F2917AC-EB37-4324-AD4E-5DD8C200BD13}"><x15:tableSlicerCache tableId="{{table}}" column="{{columnId}}"/></x:ext></extLst></slicerCacheDefinition>
            """) { Name = CacheName(book, column), SourceName = SharedStringStore.Encode(column) }, true);

        public static void Connect(SlicerCachePart cache, SheetContext sheet, PivotTablePart pivot)
            => cache.SlicerCacheDefinition!.SlicerCachePivotTables!.AppendChild(new X14.SlicerCachePivotTable { TabId = sheet.Entry.SheetId!.Value, Name = pivot.PivotTableDefinition!.Name!.Value });

        /// <summary>Show a cache on a sheet. The frame in the drawing is still to be made.</summary>
        public static X14.Slicer AddView(SheetContext sheet, SlicerCachePart cache, string name, string caption)
        {
            bool isTable = TableLink(cache) != null;
            string uri = isTable ? "{3A4CF648-6AED-40f4-86FF-DC5316D8AED3}" : "{A8765BA9-456A-4dab-B4F3-ACF838C121DE}";
            var list = sheet.Xml.GetFirstChild<S.WorksheetExtensionList>() ?? sheet.AddElement(new S.WorksheetExtensionList());
            var extension = list.Elements<S.WorksheetExtension>().FirstOrDefault(e => Same(e.Uri?.Value, uri));
            if (extension == null)
            {
                extension = new S.WorksheetExtension { Uri = uri };
                extension.AddNamespaceDeclaration(isTable ? "x15" : "x14", isTable ? Namespace15 : Namespace14);
                list.AppendChild(extension);
            }
            SlicersPart part;
            if (extension.Descendants<X14.SlicerRef>().FirstOrDefault()?.Id?.Value is { } id) part = (SlicersPart)sheet.Part.GetPartById(id);
            else
            {
                part = sheet.Part.AddNewPart<SlicersPart>();
                part.Slicers = new X14.Slicers();
                extension.RemoveAllChildren();
                var views = new X14.SlicerList(new X14.SlicerRef { Id = sheet.Part.GetIdOfPart(part) });
                views.AddNamespaceDeclaration("x14", Namespace14);
                extension.AppendChild(views);
            }
            return part.Slicers!.AppendChild(new X14.Slicer { Name = ViewName(sheet.Book, name), Cache = cache.SlicerCacheDefinition!.Name!.Value, Caption = caption, RowHeight = 241300 });
        }

        #endregion

        #region remove

        /// <summary>Remove a view and its frame; without another view, the cache goes as well.</summary>
        public static void RemoveView(SheetContext sheet, X14.Slicer view)
        {
            Drop(sheet, view);
            Clean(sheet.Book);
        }

        private static void Drop(SheetContext sheet, X14.Slicer view)
        {
            var name = view.Name?.Value;
            foreach (var frame in FramesOf(sheet).Where(f => Same(Reference(f), name)).ToList())
            {
                var whole = frame.Ancestors<AlternateContent>().LastOrDefault() ?? (OpenXmlElement)frame;
                if (whole.Parent is X.TwoCellAnchor or X.OneCellAnchor or X.AbsoluteAnchor) whole.Parent.Remove(); else whole.Remove();
            }
            foreach (var part in sheet.Part.SlicersParts.ToList())
            {
                if (view.Parent != part.Slicers) continue;
                view.Remove();
                if (part.Slicers!.HasChildren) break;
                var id = sheet.Part.GetIdOfPart(part);
                foreach (var reference in sheet.Xml.Descendants<X14.SlicerRef>().Where(r => r.Id?.Value == id).ToList())
                {
                    var extension = reference.Ancestors<S.WorksheetExtension>().First();
                    reference.Remove();
                    if (extension.Descendants<X14.SlicerRef>().Any()) continue;
                    var list = extension.Parent!;
                    extension.Remove();
                    if (!list.HasChildren) list.Remove();
                }
                sheet.Part.DeletePart(part);
                break;
            }
        }

        private static void RemoveCache(WorkbookContext book, SlicerCachePart cache)
        {
            var name = cache.SlicerCacheDefinition!.Name?.Value;
            var id = book.Part.GetIdOfPart(cache);
            foreach (var reference in book.Xml.Descendants<X14.SlicerCache>().Where(r => r.Id?.Value == id).ToList())
            {
                var extension = reference.Ancestors<S.WorkbookExtension>().First();
                reference.Remove();
                if (extension.Descendants<X14.SlicerCache>().Any()) continue;
                var list = extension.Parent!;
                extension.Remove();
                if (!list.HasChildren) list.Remove();
            }
            foreach (var defined in book.Xml.DefinedNames?.Elements<S.DefinedName>().Where(d => Same(d.Name?.Value, name)).ToList() ?? []) defined.Remove();
            if (book.Xml.DefinedNames is { HasChildren: false } empty) empty.Remove();
            book.Part.DeletePart(cache);
        }

        /// <summary>After something was removed: drop slicers that have nothing left to filter, and caches that no slicer shows.</summary>
        public static void Clean(WorkbookContext book)
        {
            foreach (var cache in book.Part.SlicerCacheParts.ToList())
            {
                var definition = cache.SlicerCacheDefinition!;
                bool isAlive;
                if (TableLink(cache) != null) isAlive = TableOf(book, cache) != null;
                else if (definition.SlicerCachePivotTables is { HasChildren: true } list)
                {
                    foreach (var entry in list.Elements<X14.SlicerCachePivotTable>().ToList())
                        if (!book.Sheets.Any(s => s.Entry.SheetId?.Value == entry.TabId?.Value && s.Part.PivotTableParts.Any(p => Same(p.PivotTableDefinition!.Name?.Value, entry.Name?.Value)))) entry.Remove();
                    isAlive = list.HasChildren;
                }
                else isAlive = true;
                var views = book.Sheets.SelectMany(s => ViewsOf(s).Where(v => Same(v.Cache?.Value, definition.Name?.Value)).Select(v => (s, v))).ToList();
                if (isAlive && views.Count > 0) continue;
                RemoveCache(book, cache);
                foreach (var (sheet, view) in views) Drop(sheet, view);
            }
        }

        #endregion

        /// <summary>
        /// Give the slicers on copied sheets names of their own. Those for tables that were copied along filter the copies;
        /// others stay with their tables, if these are in the same workbook.
        /// </summary>
        /// <param name="tables">The new numbers of copied tables.</param>
        /// <param name="pivotCacheIds">The new numbers of copied pivot caches.</param>
        public static void FollowCopies(WorkbookContext from, IReadOnlyList<(SheetContext source, SheetContext copy)> sheets, Dictionary<uint, uint> tables, Func<PivotTablePart, uint> pivotCacheIdOf)
        {
            var book = sheets[0].copy.Book;
            var caches = new Dictionary<SlicerCachePart, SlicerCachePart?>();
            SlicerCachePart? Twin(SlicerCachePart cache)
            {
                if (caches.TryGetValue(cache, out var known)) return known;
                var definition = (X14.SlicerCacheDefinition)cache.SlicerCacheDefinition!.CloneNode(true);
                foreach (var id in definition.GetAttributes().Where(a => a.LocalName == "uid").ToList()) definition.RemoveAttribute(id.LocalName, id.NamespaceUri);
                bool isCopied = false;
                if (definition.Descendants<X15.TableSlicerCache>().FirstOrDefault() is { } link)
                {
                    if (isCopied = tables.TryGetValue(link.TableId!.Value, out uint table)) link.TableId = table;
                }
                else if (definition.SlicerCachePivotTables is { } list)
                {
                    list.RemoveAllChildren();
                    foreach (var (sheet, pivot) in PivotsOf(from, cache))
                    {
                        if (sheets.FirstOrDefault(s => s.source == sheet).copy is not { } copy) continue;
                        var name = pivot.PivotTableDefinition!.Name!.Value;
                        list.AppendChild(new X14.SlicerCachePivotTable { TabId = copy.Entry.SheetId!.Value, Name = name });
                        var twin = copy.Part.PivotTableParts.First(p => Same(p.PivotTableDefinition!.Name?.Value, name));
                        if (definition.Descendants<X14.TabularSlicerCache>().FirstOrDefault() is { } tabular) tabular.PivotCacheId = pivotCacheIdOf(twin);
                        isCopied = true;
                    }
                }
                if (!isCopied) return caches[cache] = from == book ? cache : null;
                definition.Name = CacheName(book, definition.Name!.Value!);
                return caches[cache] = AddCache(book, definition, TableLink(cache) != null);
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
                    view.Cache = twin.SlicerCacheDefinition!.Name!.Value;
                    // Without its name for a moment, so that it does not count as a used one.
                    view.Name = "";
                    var name = view.Name = ViewName(book, old ?? "Slicer");
                    foreach (var frame in frames)
                    {
                        Pointer(frame)!.SetAttribute(new OpenXmlAttribute("name", "", name!));
                        if (frame.NonVisualGraphicFrameProperties?.NonVisualDrawingProperties is { } properties) properties.Name = name;
                    }
                }
            }
        }

        /// <summary>The frame that shows a slicer in a drawing.</summary>
        public static string FrameXml(uint id, string name, bool isTable, long width, long height)
        {
            var escaped = System.Security.SecurityElement.Escape(name);
            var requires = isTable ? "Requires=\"sle15\" xmlns:sle15=\"http://schemas.microsoft.com/office/drawing/2012/slicer\"" : "Requires=\"a14\" xmlns:a14=\"http://schemas.microsoft.com/office/drawing/2010/main\"";
            return $"""
                <mc:AlternateContent xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"><mc:Choice {requires}><xdr:graphicFrame macro=""><xdr:nvGraphicFramePr><xdr:cNvPr id="{id}" name="{escaped}"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm><a:graphic><a:graphicData uri="{FrameUri}"><sle:slicer xmlns:sle="{FrameUri}" name="{escaped}"/></a:graphicData></a:graphic></xdr:graphicFrame></mc:Choice><mc:Fallback><xdr:sp macro="" textlink=""><xdr:nvSpPr><xdr:cNvPr id="{id + 1}" name=""/><xdr:cNvSpPr><a:spLocks noTextEdit="1"/></xdr:cNvSpPr></xdr:nvSpPr><xdr:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{width}" cy="{height}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:solidFill><a:prstClr val="white"/></a:solidFill><a:ln w="1"><a:solidFill><a:prstClr val="gray"/></a:solidFill></a:ln></xdr:spPr><xdr:txBody><a:bodyPr vertOverflow="clip" horzOverflow="clip"/><a:lstStyle/><a:p><a:r><a:rPr lang="en-US" sz="1100"/><a:t>This slicer needs Excel {(isTable ? 2013 : 2010)} or later.</a:t></a:r></a:p></xdr:txBody></xdr:sp></mc:Fallback></mc:AlternateContent>
                """;
        }

        public static void RenameFrame(X.GraphicFrame frame, string name) => Pointer(frame)!.SetAttribute(new OpenXmlAttribute("name", "", name));
    }
}
