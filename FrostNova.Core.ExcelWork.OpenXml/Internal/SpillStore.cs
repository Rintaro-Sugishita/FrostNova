using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Formulas whose results fill as many cells as they need. In the file they are array formulas with a mark from the
    /// metadata part, and the cells they fill look like constants. This keeps the two apart: what a formula has filled
    /// gives way to its next result, what the user has written blocks it.
    /// </summary>
    internal sealed class SpillStore(WorkbookContext book)
    {
        private const string Name = "XLDAPR";
        private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", Dynamic = "http://schemas.microsoft.com/office/spreadsheetml/2017/dynamicarray";

        private HashSet<S.Cell>? _cells;
        private uint? _index;

        /// <summary>
        /// Errors that Excel keeps outside of the cell. Written into the cell, they would make the file unreadable, so
        /// it holds #VALUE! instead, and Excel calculates when it opens the file.
        /// </summary>
        public Dictionary<S.Cell, Calculation.ExcelError> Errors { get; } = new();

        public static bool IsDynamic(S.Cell cell) => cell.CellMetaIndex != null && cell.CellFormula?.FormulaType?.Value == S.CellFormulaValues.Array;

        /// <summary>Whether a cell has a formula of its own. Excel writes empty ones into cells filled by others at times.</summary>
        public static bool HasFormula(S.Cell cell) => cell.CellFormula is { } formula && (formula.Text.Length > 0 || formula.FormulaType != null);

        /// <summary>The cells filled by formulas of other cells.</summary>
        public HashSet<S.Cell> Cells
        {
            get
            {
                if (_cells != null) return _cells;
                _cells = new();
                if (book.Part.CellMetadataPart != null) foreach (var sheet in book.Sheets) Include(sheet);
                return _cells;
            }
        }

        /// <summary>Note the cells filled on a sheet that came from a file or another sheet.</summary>
        public void Include(SheetContext sheet)
        {
            if (book.Part.CellMetadataPart == null) return;
            foreach (var (_, _, cell) in sheet.StoredCells(SheetContext.Everything))
            {
                if (IsDynamic(cell)) Cells.UnionWith(Filled(sheet, cell));
            }
        }

        private static List<S.Cell> Filled(SheetContext sheet, S.Cell cell)
        {
            if (!CellArea.TryParse(cell.CellFormula!.Reference?.Value, out var area) || area.IsSingleCell) return [];
            return sheet.StoredCells(area).Select(c => c.cell).Where(c => c != cell && !HasFormula(c)).ToList();
        }

        /// <summary>Empty the cells a formula has filled, when it goes away or has to be calculated anew.</summary>
        public void Withdraw(SheetContext sheet, S.Cell cell)
        {
            foreach (var filled in Filled(sheet, cell).Where(Cells.Contains)) sheet.Clear(filled);
            cell.CellFormula!.Reference = cell.CellReference!.Value;
        }

        public void WithdrawAll(SheetContext sheet)
        {
            if (book.Part.CellMetadataPart == null) return;
            foreach (var (_, _, cell) in sheet.StoredCells(SheetContext.Everything)) if (IsDynamic(cell)) Withdraw(sheet, cell);
        }

        /// <summary>Make the formula of a cell one that fills other cells.</summary>
        public void Mark(S.Cell cell)
        {
            cell.CellFormula!.FormulaType = S.CellFormulaValues.Array;
            cell.CellFormula.Reference = cell.CellReference!.Value;
            cell.CellMetaIndex = Index();
        }

        /// <summary>The mark of such formulas, added to the workbook when it is missing.</summary>
        public uint Index()
        {
            if (_index is { } known) return known;
            _ = Cells; // read what is there before the part appears
            var part = book.Part.CellMetadataPart;
            XElement root;
            if (part == null)
            {
                part = book.Part.AddNewPart<CellMetadataPart>();
                root = new XElement(Main + "metadata", new XAttribute(XNamespace.Xmlns + "xda", Dynamic.NamespaceName));
            }
            else using (var stream = part.GetStream(FileMode.Open, FileAccess.Read)) root = XElement.Load(stream);

            XElement Section(string name, params string[] before)
            {
                if (root.Element(Main + name) is { } found) return found;
                var section = new XElement(Main + name);
                if (root.Elements().LastOrDefault(e => before.Contains(e.Name.LocalName)) is { } previous) previous.AddAfterSelf(section); else root.AddFirst(section);
                return section;
            }
            static void Append(XElement section, XElement item)
            {
                if (section.Element(Main + "extLst") is { } last) last.AddBeforeSelf(item); else section.Add(item);
                section.SetAttributeValue("count", section.Elements(item.Name).Count());
            }

            var types = Section("metadataTypes");
            int type = types.Elements(Main + "metadataType").ToList().FindIndex(t => (string?)t.Attribute("name") == Name) + 1;
            if (type == 0)
            {
                var element = new XElement(Main + "metadataType", new XAttribute("name", Name), new XAttribute("minSupportedVersion", 120000));
                foreach (var flag in new[] { "copy", "pasteAll", "pasteValues", "merge", "splitFirst", "rowColShift", "clearFormats", "clearComments", "assign", "coerce", "cellMeta" }) element.SetAttributeValue(flag, 1);
                Append(types, element);
                type = types.Elements(Main + "metadataType").Count();
            }
            var future = root.Elements(Main + "futureMetadata").FirstOrDefault(f => (string?)f.Attribute("name") == Name);
            if (future == null)
            {
                future = new XElement(Main + "futureMetadata", new XAttribute("name", Name), new XAttribute("count", 0));
                root.Elements().Last(e => e.Name.LocalName is "metadataTypes" or "metadataStrings" or "mdxMetadata" or "futureMetadata").AddAfterSelf(future);
            }
            int block = future.Elements(Main + "bk").ToList().FindIndex(b => b.Descendants(Dynamic + "dynamicArrayProperties").Any(p => (string?)p.Attribute("fDynamic") is "1" or "true" && (string?)p.Attribute("fCollapsed") is null or "0" or "false"));
            if (block < 0)
            {
                Append(future, new XElement(Main + "bk", new XElement(Main + "extLst", new XElement(Main + "ext", new XAttribute("uri", "{bdbb8cdc-fa1e-496e-a857-3c3f30c029c3}"),
                    new XElement(Dynamic + "dynamicArrayProperties", new XAttribute("fDynamic", 1), new XAttribute("fCollapsed", 0))))));
                block = future.Elements(Main + "bk").Count() - 1;
            }
            var cells = Section("cellMetadata", "metadataTypes", "metadataStrings", "mdxMetadata", "futureMetadata");
            int index = cells.Elements(Main + "bk").ToList().FindIndex(b => b.Elements().Count() == 1 && b.Element(Main + "rc") is { } rc && (int?)rc.Attribute("t") == type && (int?)rc.Attribute("v") == block) + 1;
            if (index == 0)
            {
                Append(cells, new XElement(Main + "bk", new XElement(Main + "rc", new XAttribute("t", type), new XAttribute("v", block))));
                index = cells.Elements(Main + "bk").Count();
            }
            using (var stream = part.GetStream(FileMode.Create, FileAccess.Write)) root.Save(stream);
            return (_index = (uint)index).Value;
        }
    }
}
