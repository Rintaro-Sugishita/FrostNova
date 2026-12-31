using System.Globalization;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;
using static FrostNova.Core.ExcelWork.Internal.LegacyDrawing;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// The form controls of a sheet. A file describes each one in four places: a hidden shape among the drawings (place and
    /// text), an entry in the sheet (macro and printing), a part with its settings, and a shape in the older drawing part.
    /// The first three are kept up to date all the time, and the last one is brought in line when the workbook is saved.
    /// </summary>
    internal sealed class FormControlStore(SheetContext sheet)
    {
        private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006",
            Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", Office2010 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main",
            DrawingMain = "http://schemas.openxmlformats.org/drawingml/2006/main", SheetDrawing = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing",
            Drawing2010 = "http://schemas.microsoft.com/office/drawing/2010/main";

        private sealed record Kind(FormControlType Type, string Name, string Legacy, string Caption, int Width, int Height);

        private static readonly Kind[] Kinds =
        [
            new(FormControlType.Button, "Button", "Button", "Button", 96, 32),
            new(FormControlType.CheckBox, "CheckBox", "Checkbox", "Check Box", 128, 24),
            new(FormControlType.OptionButton, "Radio", "Radio", "Option Button", 128, 24),
            new(FormControlType.GroupBox, "GBox", "GBox", "Group Box", 192, 96),
            new(FormControlType.DropDown, "Drop", "Drop", "Drop Down", 128, 24),
            new(FormControlType.ListBox, "List", "List", "List Box", 128, 96),
            new(FormControlType.Label, "Label", "Label", "Label", 128, 24),
            new(FormControlType.ScrollBar, "Scroll", "Scroll", "Scroll Bar", 24, 128),
            new(FormControlType.Spinner, "Spin", "Spin", "Spinner", 24, 48),
        ];

        internal sealed record Entry(S.Control Control, X.Shape Shape, ControlPropertiesPart Part)
        {
            public OpenXmlElement Properties => Part.RootElement!;
            public FormControlType Type => Kinds.First(k => k.Name == Properties.Get("objectType")).Type;
            public OpenXmlElement? Look => Control.Child("controlPr");
            public string? this[string setting] { get => Properties.Get(setting); set => Set(Properties, setting, value); }
            public string Text => string.Join("\n", Shape.TextBody?.Elements<A.Paragraph>().Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text))) ?? []);
        }

        public static void Set(OpenXmlElement element, string attribute, string? value)
        {
            if (value != null) element.SetAttribute(new OpenXmlAttribute(attribute, "", value));
            else if (element.Get(attribute) != null) element.RemoveAttribute(attribute, "");
        }

        private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

        private static bool IsShown(OpenXmlElement element) => !element.Ancestors<AlternateContentFallback>().Any();

        #region find

        private IEnumerable<S.Control> Controls()
            => sheet.Part.ControlPropertiesParts.Any() ? sheet.Xml.ChildElements.Where(e => e is AlternateContent or S.Controls).SelectMany(e => e.Descendants<S.Control>()).Where(IsShown) : [];

        /// <summary>The controls from the back to the front, which is also the order in which option buttons count.</summary>
        public List<Entry> All()
        {
            var controls = Controls().ToList();
            if (controls.Count == 0 || sheet.Part.DrawingsPart?.WorksheetDrawing is not { } drawing) return [];
            var shapes = new Dictionary<uint, X.Shape>();
            foreach (var shape in drawing.Descendants<X.Shape>().Where(IsShown)) if (NumberOf(shape) is { } number) shapes.TryAdd(number, shape);
            var found = new List<Entry>();
            foreach (var control in controls)
            {
                if (control.Id?.Value is not { } id || !sheet.Part.TryGetPartById(id, out var part) || part is not ControlPropertiesPart { RootElement: { } root } properties) continue;
                if (control.ShapeId?.Value is { } number && shapes.TryGetValue(number, out var shape) && Kinds.Any(k => k.Name == root.Get("objectType"))) found.Add(new Entry(control, shape, properties));
            }
            return found;
        }

        /// <summary>The number a drawing has in the older drawing part.</summary>
        private static uint? NumberOf(X.Shape shape)
        {
            if (shape.NonVisualShapeProperties?.NonVisualDrawingProperties is not { } properties) return null;
            return LegacyDrawing.NumberOf(properties.Descendants().FirstOrDefault(e => e.LocalName == "compatExt").Get("spid")) is > 0 and var number ? (uint)number : null;
        }

        #endregion

        #region references

        /// <summary>The cells a setting refers to, directly or by a name.</summary>
        public Range? RangeOf(string? formula)
        {
            for (int depth = 0; depth < 5 && !string.IsNullOrEmpty(formula); depth++)
            {
                Range? found = null;
                int count = 0;
                FormulaRewriter.RewriteText(formula, (target, reference, _) =>
                {
                    var owner = target == null ? sheet : sheet.Book.Find(target);
                    var a = reference.Area;
                    if (count++ == 0 && owner != null) found = new Range(owner, a.Row1, a.Column1, a.Row2, a.Column2);
                    return null;
                });
                if (count > 0) return count == 1 ? found : null;
                var name = formula.Trim();
                formula = sheet.Book.LocalName(sheet, name) ?? sheet.Book.Xml.DefinedNames?.Elements<S.DefinedName>().FirstOrDefault(d => d.LocalSheetId == null && string.Equals(d.Name?.Value, name, StringComparison.OrdinalIgnoreCase))?.Text;
            }
            return null;
        }

        /// <summary>Whether a control takes its state from a cell, and the value there.</summary>
        private bool IsLinked(string? link, out object? value)
        {
            value = null;
            if (RangeOf(link) is not { } cells) return false;
            var owner = cells.SheetContext.Current(cells.Row, cells.Column);
            value = owner.Peek(cells.Row, cells.Column) is { } cell ? owner.RawValue(cell) : null;
            return true;
        }

        private void Tell(Entry control, object? value)
        {
            if (RangeOf(LinkOf(control)) is not { } cells) return;
            var target = cells.SheetContext;
            target.SetValue(cells.Row, cells.Column, value ?? 0);
            if (value != null) return;
            // Neither on nor off.
            var cell = target.FindCell(cells.Row, cells.Column)!;
            (cell.DataType, cell.CellValue) = (S.CellValues.Error, new S.CellValue("#N/A"));
        }

        /// <summary>Option buttons share the link of the first one.</summary>
        public string? LinkOf(Entry control)
            => control.Type != FormControlType.OptionButton ? control["fmlaLink"] : GroupOf(control).Select(c => c["fmlaLink"]).FirstOrDefault(l => !string.IsNullOrEmpty(l));

        public void SetLink(Entry control, string? link)
        {
            var state = StateOf(control);
            var members = control.Type == FormControlType.OptionButton ? GroupOf(control) : [control];
            foreach (var member in members) member["fmlaLink"] = null;
            members[0]["fmlaLink"] = link;
            if (link == null) return;
            // As in Excel, the cell takes over the state.
            if (state is CheckState check) SetCheck(control, check, isLinking: true);
            else if (state is int number) SetNumber(control, number);
        }

        #endregion

        #region state

        /// <summary>A <see cref="CheckState"/>, the 1-based chosen item, or the value of a scroll bar or spinner.</summary>
        public object? StateOf(Entry control)
        {
            bool isLinked = IsLinked(LinkOf(control), out var value);
            double number = value is double d && double.IsFinite(d) ? d : 0;
            switch (control.Type)
            {
                case FormControlType.CheckBox:
                    if (!isLinked) return CheckOf(control);
                    return value switch { bool b => b ? CheckState.Checked : CheckState.Unchecked, double => number != 0 ? CheckState.Checked : CheckState.Unchecked, Calculation.ExcelError => CheckState.Mixed, _ => CheckState.Unchecked };
                case FormControlType.OptionButton:
                    if (!isLinked) return CheckOf(control);
                    return (int)Math.Min(number, int.MaxValue) == GroupOf(control).FindIndex(c => c.Part == control.Part) + 1 ? CheckState.Checked : CheckState.Unchecked;
                case FormControlType.DropDown:
                case FormControlType.ListBox:
                    if (IsMultiple(control)) return null;
                    return isLinked ? (int)Math.Clamp(number, 0, ItemsOf(control).Count) : IntOf(control, "sel", 0);
                case FormControlType.ScrollBar:
                case FormControlType.Spinner:
                    int least = IntOf(control, "min", 0), most = Math.Max(least, IntOf(control, "max", 100));
                    return Math.Clamp(isLinked ? (int)Math.Clamp(number, 0, 30000) : IntOf(control, "val", 0), least, most);
                default:
                    return null;
            }
        }

        private static CheckState CheckOf(Entry control) => control["checked"] switch { "Checked" => CheckState.Checked, "Mixed" => CheckState.Mixed, _ => CheckState.Unchecked };

        public static int IntOf(Entry control, string setting, int fallback) => int.TryParse(control[setting], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;

        public static bool IsMultiple(Entry control) => control["seltype"] is "multi" or "extended";

        public void SetCheck(Entry control, CheckState state, bool isLinking = false)
        {
            if (control.Type == FormControlType.OptionButton)
            {
                var group = GroupOf(control);
                int chosen = isLinking ? group.FindIndex(c => CheckOf(c) == CheckState.Checked) : state == CheckState.Checked ? group.FindIndex(c => c.Part == control.Part)
                    : StateOf(control) is CheckState.Checked ? -1 : group.FindIndex(c => StateOf(c) is CheckState.Checked);
                for (int i = 0; i < group.Count; i++) group[i]["checked"] = i == chosen ? "Checked" : null;
                Tell(control, chosen + 1);
                return;
            }
            control["checked"] = state == CheckState.Unchecked ? null : state.ToString();
            Tell(control, state switch { CheckState.Checked => true, CheckState.Unchecked => false, _ => null });
        }

        public void SetNumber(Entry control, int value)
        {
            control[control.Type is FormControlType.DropDown or FormControlType.ListBox ? "sel" : "val"] = Number(value);
            Tell(control, value);
        }

        public List<string> ItemsOf(Entry control)
        {
            if (string.IsNullOrEmpty(control["fmlaRange"])) return control.Properties.Child("itemLst")?.ChildElements.Select(i => i.Get("val") ?? "").ToList() ?? [];
            if (RangeOf(control["fmlaRange"]) is not { } cells) return [];
            var area = cells.Area;
            // Whole columns are lists as long as their content.
            int last = Math.Min(area.Row2, Math.Max(area.Row1, cells.SheetContext.UsedArea()?.Row2 ?? 0));
            return Enumerable.Range(area.Row1, last - area.Row1 + 1).Select(r => new Range(cells.SheetContext, r, area.Column1, r, area.Column1).Text).ToList();
        }

        #endregion

        #region option buttons

        private (long left, long top, long right, long bottom) PlaceOf(Entry control)
        {
            var anchor = AnchorOf(control.Shape);
            var (x, y) = sheet.Anchors.Position(anchor);
            var (width, height) = sheet.Anchors.SizeOf(anchor);
            return (x, y, x + width, y + height);
        }

        private static OpenXmlCompositeElement AnchorOf(X.Shape shape) => (OpenXmlCompositeElement)shape.Ancestors().First(e => e is X.TwoCellAnchor or X.OneCellAnchor or X.AbsoluteAnchor);

        /// <summary>Option buttons that belong together: those inside the same group box, or outside all of them.</summary>
        private List<List<Entry>> Groups()
        {
            sheet.Anchors.Settle();
            var all = All();
            var buttons = all.Where(c => c.Type == FormControlType.OptionButton).ToList();
            if (buttons.Count == 0) return [];
            var boxes = all.Where(c => c.Type == FormControlType.GroupBox).Select(PlaceOf).ToList();
            if (boxes.Count == 0) return [buttons];
            return buttons.GroupBy(b =>
            {
                var p = PlaceOf(b);
                return Enumerable.Range(0, boxes.Count).Where(i => boxes[i] is var o && o.left <= p.left && o.top <= p.top && o.right >= p.right && o.bottom >= p.bottom)
                    .OrderBy(i => (double)(boxes[i].right - boxes[i].left) * (boxes[i].bottom - boxes[i].top)).Select(i => (int?)i).FirstOrDefault() ?? -1;
            }).Select(g => g.ToList()).ToList();
        }

        private List<Entry> GroupOf(Entry button) => Groups().FirstOrDefault(g => g.Any(c => c.Part == button.Part)) ?? [button];

        #endregion

        #region add and remove

        public Entry Add(FormControlType type, Func<DrawingsPart> drawings)
        {
            var kind = Kinds.First(k => k.Type == type);
            var part = drawings();
            var known = Controls().Select(c => c.ShapeId?.Value ?? 0).DefaultIfEmpty(0u).Max();
            if (known == 0)
            {
                var (legacy, document) = Open(sheet);
                known = (uint)LegacyDrawing.NumberOf(NextId(sheet, document.Root!)) - 1;
                Store(legacy, document);
            }
            uint number = Math.Max(known, part.WorksheetDrawing!.Descendants<X.NonVisualDrawingProperties>().Select(p => p.Id?.Value ?? 0).DefaultIfEmpty(0u).Max()) + 1;
            uint start = Controls().Select(c => c.ShapeId?.Value ?? number).DefaultIfEmpty(number).Min() / BlockSize * BlockSize;
            string name = $"{kind.Caption} {number - start}";
            bool isButton = type == FormControlType.Button;
            var alternate = new AlternateContent($"""
                <mc:AlternateContent xmlns:mc="{Compatibility}"><mc:Choice Requires="a14" xmlns:a14="{Drawing2010}"><xdr:twoCellAnchor editAs="oneCell" xmlns:xdr="{SheetDrawing}" xmlns:a="{DrawingMain}"><xdr:from><xdr:col>1</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>1</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from><xdr:to><xdr:col>1</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>1</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to><xdr:sp macro="" textlink=""><xdr:nvSpPr><xdr:cNvPr id="{number}" name="{name}" hidden="1"><a:extLst><a:ext uri="{"{63B3BB69-23CF-44E3-9099-C40C66FF867C}"}"><a14:compatExt spid="_x0000_s{number}"/></a:ext></a:extLst></xdr:cNvPr><xdr:cNvSpPr/></xdr:nvSpPr><xdr:spPr bwMode="auto"><a:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:noFill/><a:ln w="9525"><a:noFill/></a:ln></xdr:spPr>{BodyOf(type)}</xdr:sp><xdr:clientData{(isButton ? " fPrintsWithSheet=\"0\"" : "")}/></xdr:twoCellAnchor></mc:Choice><mc:Fallback/></mc:AlternateContent>
                """);
            part.WorksheetDrawing!.AppendChild(alternate);
            var shape = alternate.Descendants<X.Shape>().First();
            sheet.Anchors.Resize(AnchorOf(shape), kind.Width * AnchorStore.EmuPerPixel, kind.Height * AnchorStore.EmuPerPixel);

            var properties = NewPart(new DocumentFormat.OpenXml.Office2010.Excel.FormControlProperties());
            foreach (var (setting, value) in Defaults(kind)) Set(properties.RootElement!, setting, value);
            var entry = new Entry(AddEntry(number, name, properties, new S.ControlProperties { DefaultSize = false, Print = isButton ? false : null, AutoFill = false, AutoPict = false, AutoLine = type is FormControlType.CheckBox or FormControlType.OptionButton ? false : null }), shape, properties);
            sheet.Book.Touch();
            return entry;
        }

        private static (string, string)[] Defaults(Kind kind) => kind.Type switch
        {
            FormControlType.Button or FormControlType.Label => [("objectType", kind.Name), ("lockText", "1")],
            FormControlType.CheckBox or FormControlType.OptionButton => [("objectType", kind.Name), ("lockText", "1"), ("noThreeD", "1")],
            FormControlType.GroupBox => [("objectType", kind.Name), ("noThreeD", "1")],
            FormControlType.DropDown => [("objectType", kind.Name), ("dropStyle", "combo"), ("dx", "22"), ("noThreeD", "1"), ("sel", "0"), ("val", "0")],
            FormControlType.ListBox => [("objectType", kind.Name), ("dx", "22"), ("noThreeD", "1"), ("sel", "0"), ("val", "0")],
            _ => [("objectType", kind.Name), ("dx", "22"), ("max", kind.Type == FormControlType.Spinner ? "30000" : "100"), ("page", "10"), ("val", "0")],
        };

        private static string BodyOf(FormControlType type)
        {
            if (!HasText(type)) return "";
            var (font, size, align, anchor, insets, wrap) = type switch
            {
                FormControlType.Button => ("游ゴシック", 1100, "ctr", "ctr", "lIns=\"45720\" tIns=\"68580\" rIns=\"45720\" bIns=\"68580\"", "square"),
                FormControlType.GroupBox => ("Meiryo UI", 900, "l", "t", "lIns=\"45720\" tIns=\"36576\" rIns=\"0\" bIns=\"0\"", "none"),
                FormControlType.Label => ("Meiryo UI", 900, "l", "t", "lIns=\"45720\" tIns=\"36576\" rIns=\"0\" bIns=\"0\"", "square"),
                _ => ("Meiryo UI", 900, "l", "ctr", "lIns=\"45720\" tIns=\"36576\" rIns=\"0\" bIns=\"36576\"", "square"),
            };
            return $"""<xdr:txBody><a:bodyPr vertOverflow="clip" wrap="{wrap}" {insets} anchor="{anchor}" upright="1"/><a:lstStyle/><a:p><a:pPr algn="{align}" rtl="0"><a:defRPr sz="1000"/></a:pPr><a:r><a:rPr lang="ja-JP" altLang="en-US" sz="{size}" b="0" i="0" u="none" strike="noStrike" baseline="0"><a:solidFill><a:srgbClr val="000000"/></a:solidFill><a:latin typeface="{font}"/><a:ea typeface="{font}"/></a:rPr><a:t></a:t></a:r></a:p></xdr:txBody>""";
        }

        public static bool HasText(FormControlType type) => type is FormControlType.Button or FormControlType.CheckBox or FormControlType.OptionButton or FormControlType.GroupBox or FormControlType.Label;

        private ControlPropertiesPart NewPart(DocumentFormat.OpenXml.Office2010.Excel.FormControlProperties content)
        {
            var part = sheet.Part.AddNewPart<ControlPropertiesPart>();
            part.FormControlProperties = content;
            return part;
        }

        private S.Control AddEntry(uint number, string name, ControlPropertiesPart part, S.ControlProperties look)
        {
            var list = sheet.Xml.ChildElements.Where(e => e is AlternateContent or S.Controls).SelectMany(e => e.Descendants<S.Controls>().Concat(e is S.Controls c ? [c] : [])).FirstOrDefault(IsShown);
            if (list == null)
            {
                var place = new AlternateContent($"""<mc:AlternateContent xmlns:mc="{Compatibility}" xmlns="{Main}"><mc:Choice Requires="x14" xmlns:x14="{Office2010}"><controls/></mc:Choice></mc:AlternateContent>""");
                // Behind the drawings, and in front of what follows them.
                string[] following = ["webPublishItems", "tableParts", "extLst"];
                if (sheet.Xml.ChildElements.FirstOrDefault(e => following.Contains(e.LocalName)) is { } next) next.InsertBeforeSelf(place);
                else sheet.Xml.AppendChild(place);
                list = place.Descendants<S.Controls>().First();
            }
            var alternate = new AlternateContent($"""<mc:AlternateContent xmlns:mc="{Compatibility}" xmlns="{Main}"><mc:Choice Requires="x14" xmlns:x14="{Office2010}"><control shapeId="{number}" r:id="{sheet.Part.GetIdOfPart(part)}" name="" xmlns:r="{Relations}"/></mc:Choice></mc:AlternateContent>""");
            list.AppendChild(alternate);
            var control = alternate.Descendants<S.Control>().First();
            control.Name = name;
            control.AppendChild(look);
            return control;
        }

        /// <summary>Another control like this one for a copy of its shape, which has its number already.</summary>
        public Entry Copy(Entry source, X.Shape shape)
        {
            var properties = shape.NonVisualShapeProperties!.NonVisualDrawingProperties!;
            uint number = properties.Id!.Value;
            SetNumberOf(shape, number);
            var part = NewPart((DocumentFormat.OpenXml.Office2010.Excel.FormControlProperties)source.Properties.CloneNode(true));
            return new Entry(AddEntry(number, properties.Name?.Value ?? "", part, (S.ControlProperties)source.Look!.CloneNode(true)), shape, part);
        }

        private static void SetNumberOf(X.Shape shape, uint number)
        {
            shape.NonVisualShapeProperties!.NonVisualDrawingProperties!.Id = number;
            Set(shape.NonVisualShapeProperties.NonVisualDrawingProperties.Descendants().First(e => e.LocalName == "compatExt"), "spid", IdOf((int)number));
        }

        /// <summary>Remove all of a control but its shape among the drawings.</summary>
        public void Remove(Entry control)
        {
            var id = IdOf((int)control.Control.ShapeId!.Value);
            OpenXmlElement? element = control.Control;
            while (element?.Parent is { } parent && parent != sheet.Xml && (element is S.Control || !element.Descendants<S.Control>().Any()))
            {
                element.Remove();
                element = parent;
            }
            if (element is AlternateContent or S.Controls && element.Parent == sheet.Xml && !element.Descendants<S.Control>().Any()) element.Remove();
            sheet.Part.DeletePart(control.Part);
            if (sheet.Xml.GetFirstChild<S.LegacyDrawing>()?.Id?.Value is not { } legacy) return;
            var part = (VmlDrawingPart)sheet.Part.GetPartById(legacy);
            var document = Load(part);
            var shapes = document.Root!.Elements(V + "shape").Where(s => (string?)s.Attribute("id") == id).ToList();
            foreach (var shape in shapes) shape.Remove();
            if (shapes.Count > 0) Store(part, document);
        }

        /// <summary>Give the shapes of a copied sheet numbers of their own.</summary>
        public void Renew()
        {
            if (sheet.Part.DrawingsPart?.WorksheetDrawing is not { } drawing || sheet.Xml.GetFirstChild<S.LegacyDrawing>()?.Id?.Value is not { } id) return;
            var links = drawing.Descendants().Where(e => e.LocalName == "compatExt").ToList();
            if (links.Count == 0) return;
            var part = (VmlDrawingPart)sheet.Part.GetPartById(id);
            var document = Load(part);
            var root = document.Root!;
            var blocks = new Dictionary<int, int>();
            int last = 0;
            int Renumber(int number)
            {
                if (!blocks.TryGetValue(number / BlockSize, out int block)) blocks[number / BlockSize] = block = last = FreeBlock(sheet, last + 1);
                return block * BlockSize + number % BlockSize;
            }
            foreach (var shape in root.Elements(V + "shape")) if (LegacyDrawing.NumberOf((string?)shape.Attribute("id")) is > 0 and var number) shape.SetAttributeValue("id", IdOf(Renumber(number)));
            foreach (var link in links)
            {
                if (LegacyDrawing.NumberOf(link.Get("spid")) is not (> 0 and var number)) continue;
                Set(link, "spid", IdOf(Renumber(number)));
                if (link.Ancestors<X.NonVisualDrawingProperties>().FirstOrDefault() is { } properties && properties.Id?.Value == number) properties.Id = (uint)Renumber(number);
            }
            // Also embedded objects, which are drawn in the same way.
            foreach (var element in sheet.Xml.ChildElements.Where(e => e is not S.SheetData).SelectMany(e => e.Descendants()).Where(e => e.LocalName is "control" or "oleObject").ToList())
            {
                if (int.TryParse(element.Get("shapeId"), out int number) && number > 0) Set(element, "shapeId", Number(Renumber(number)));
            }
            SetBlocks(root, blocks.Values.Order());
            Store(part, document);
        }

        #endregion

        #region save

        /// <summary>Bring all places that describe a control in line.</summary>
        public void Sync()
        {
            var all = All();
            if (all.Count == 0) return;
            sheet.Anchors.Settle();
            foreach (var group in Groups())
            {
                var link = group.Select(c => c["fmlaLink"]).FirstOrDefault(l => !string.IsNullOrEmpty(l));
                for (int i = 0; i < group.Count; i++)
                {
                    if (group[i]["firstButton"] is "1" or "true" != (i == 0)) group[i]["firstButton"] = i == 0 ? "1" : null;
                    if ((group[i]["fmlaLink"] ?? "") != (i == 0 ? link ?? "" : "")) group[i]["fmlaLink"] = i == 0 ? link : null;
                }
                if (!IsLinked(link, out var value)) continue;
                for (int i = 0; i < group.Count; i++) if (CheckOf(group[i]) == CheckState.Checked != (value is double n && (int)n == i + 1)) group[i]["checked"] = CheckOf(group[i]) == CheckState.Checked ? null : "Checked";
            }
            var (part, document) = Open(sheet);
            var root = document.Root!;
            var before = root.ToString(SaveOptions.DisableFormatting);
            var shapes = root.Elements(V + "shape").GroupBy(s => (string?)s.Attribute("id") ?? "").ToDictionary(g => g.Key, g => g.First());
            AddShapeType(root);
            var blocks = BlocksOf(root);
            var used = shapes.Keys.Select(k => LegacyDrawing.NumberOf(k)).Concat(all.Select(c => (int)c.Control.ShapeId!.Value)).ToHashSet();
            foreach (var control in all)
            {
                var anchor = AnchorOf(control.Shape);
                if (anchor is not X.TwoCellAnchor && control.Shape.Parent == anchor)
                {
                    bool isFixed = anchor is X.AbsoluteAnchor;
                    anchor = sheet.Anchors.Convert(anchor, toTwoCells: true);
                    ((X.TwoCellAnchor)anchor).EditAs = isFixed ? X.EditAsValues.Absolute : X.EditAsValues.OneCell;
                }
                Settle(control);
                var name = control.Shape.NonVisualShapeProperties!.NonVisualDrawingProperties!.Name?.Value ?? "";
                if (control.Control.Name?.Value != name) control.Control.Name = name;

                int number = (int)control.Control.ShapeId!.Value;
                bool isKnown = shapes.TryGetValue(IdOf(number), out var legacy) && Kinds.Any(k => k.Legacy == (string?)legacy.Element(LegacyDrawing.X + "ClientData")?.Attribute("ObjectType"));
                if (!isKnown && (legacy != null || !blocks.Contains(number / BlockSize)))
                {
                    // A note has taken the number in the meantime, or the block is full.
                    number = NextNumber(sheet, root, used);
                    used.Add(number);
                    blocks = BlocksOf(root);
                    control.Control.ShapeId = (uint)number;
                    SetNumberOf(control.Shape, (uint)number);
                }
                var id = IdOf(number);
                // Controls in a group with shapes keep the place the group gives them.
                bool isMoved = control.Shape.Parent == anchor && FollowAnchor(control, (X.TwoCellAnchor)anchor);
                if (!isKnown || legacy == null) root.Add(legacy = shapes[id] = NewShape(control, id));
                var data = legacy.Element(LegacyDrawing.X + "ClientData")!;
                if (!isKnown || isMoved) Place(control, (X.TwoCellAnchor)anchor, legacy, data);
                Describe(control, legacy, data, isNew: !isKnown || isMoved);
            }
            if (root.ToString(SaveOptions.DisableFormatting) != before) Store(part, document);
        }

        /// <summary>Note the state that the linked cell gives.</summary>
        private void Settle(Entry control)
        {
            if (control.Type == FormControlType.OptionButton || string.IsNullOrEmpty(control["fmlaLink"])) return;
            var state = StateOf(control);
            if (state is CheckState check)
            {
                if (CheckOf(control) != check) control["checked"] = check == CheckState.Unchecked ? null : check.ToString();
            }
            else if (state is int number)
            {
                var setting = control.Type is FormControlType.DropDown or FormControlType.ListBox ? "sel" : "val";
                if (IntOf(control, setting, 0) != number) control[setting] = Number(number);
            }
        }

        /// <summary>Repeat the place of the drawing in the entry of the sheet. True when it was another one.</summary>
        private static bool FollowAnchor(Entry control, X.TwoCellAnchor anchor)
        {
            if (control.Look is not { } look) return false;
            var behavior = anchor.EditAs?.InnerText ?? "twoCell";
            string? moves = behavior == "absolute" ? null : "1", sizes = behavior == "twoCell" ? "1" : null;
            string Spell(string name, X.MarkerType m) => $"""<{name}><xdr:col>{m.ColumnId!.Text}</xdr:col><xdr:colOff>{m.ColumnOffset!.Text}</xdr:colOff><xdr:row>{m.RowId!.Text}</xdr:row><xdr:rowOff>{m.RowOffset!.Text}</xdr:rowOff></{name}>""";
            var old = look.Child("anchor");
            static string Values(OpenXmlElement? a) => a == null ? "" : string.Join(",", new[] { "from", "to" }.SelectMany(n => a.Child(n)?.ChildElements.Select(e => e.InnerText.Trim()) ?? []));
            static bool IsOn(string? v) => v is "1" or "true";
            if (old != null && Values(old) == Values(anchor) && IsOn(old.Get("moveWithCells")) == (moves != null) && IsOn(old.Get("sizeWithCells")) == (sizes != null)) return false;
            old?.Remove();
            look.PrependChild(new S.ObjectAnchor($"""<anchor{(moves != null ? " moveWithCells=\"1\"" : "")}{(sizes != null ? " sizeWithCells=\"1\"" : "")} xmlns="{Main}" xmlns:xdr="{SheetDrawing}">{Spell("from", anchor.FromMarker!)}{Spell("to", anchor.ToMarker!)}</anchor>"""));
            return true;
        }

        private static XElement NewShape(Entry control, string id)
        {
            var type = control.Type;
            var kind = Kinds.First(k => k.Type == type);
            string look = kind.Type switch
            {
                FormControlType.Button => """fillcolor="buttonFace [67]" """,
                FormControlType.CheckBox or FormControlType.OptionButton => """filled="f" fillcolor="windowText [64]" stroked="f" strokecolor="window [65]" """,
                FormControlType.GroupBox or FormControlType.ListBox => """fillcolor="window [65]" strokecolor="windowText [64]" """,
                FormControlType.DropDown or FormControlType.Label => """filled="f" fillcolor="windowText [64]" strokecolor="windowText [64]" """,
                _ => "",
            };
            string fill = kind.Type switch { FormControlType.Button => """<v:fill color2="buttonFace [67]" o:detectmouseclick="t"/>""", FormControlType.ScrollBar or FormControlType.Spinner => "", _ => """<v:fill color2="window [65]"/>""" };
            string path = kind.Type is FormControlType.CheckBox or FormControlType.OptionButton ? """<v:path shadowok="t" strokeok="t" fillok="t"/>""" : "";
            string text = HasText(kind.Type) ? "" : " text=\"t\"";
            var shape = XElement.Parse($"""
                <v:shape xmlns:v="{V}" xmlns:o="{O}" xmlns:x="{LegacyDrawing.X}" id="{id}" type="#_x0000_t201" style="position:absolute" {look}o:insetmode="auto">{fill}{path}<o:lock v:ext="edit" rotation="t"{text}/><x:ClientData ObjectType="{kind.Legacy}"/></v:shape>
                """);
            // The declarations are at the top of the part already.
            foreach (var declaration in shape.Attributes().Where(a => a.IsNamespaceDeclaration).ToList()) declaration.Remove();
            return shape;
        }

        private void Place(Entry control, X.TwoCellAnchor anchor, XElement shape, XElement data)
        {
            var (left, top, right, bottom) = PlaceOf(control);
            static string Points(long emu) => (emu / 12700.0).ToString("0.###", CultureInfo.InvariantCulture);
            var kept = ((string?)shape.Attribute("style") ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(s => s.Split(':')[0].Trim() is not ("position" or "margin-left" or "margin-top" or "width" or "height"));
            shape.SetAttributeValue("style", string.Join(";", new[] { "position:absolute", $"margin-left:{Points(left)}pt", $"margin-top:{Points(top)}pt", $"width:{Points(right - left)}pt", $"height:{Points(bottom - top)}pt" }.Concat(kept)));
            static string Spell(X.MarkerType m) => $"{m.ColumnId!.Text}, {long.Parse(m.ColumnOffset!.Text) / AnchorStore.EmuPerPixel}, {m.RowId!.Text}, {long.Parse(m.RowOffset!.Text) / AnchorStore.EmuPerPixel}";
            var behavior = anchor.EditAs?.InnerText ?? "twoCell";
            // These say what does not follow the cells.
            Put(data, "MoveWithCells", behavior == "absolute" ? "" : null);
            Put(data, "SizeWithCells", behavior != "twoCell" ? "" : null);
            Put(data, "Anchor", $"{Spell(anchor.FromMarker!)}, {Spell(anchor.ToMarker!)}");
        }

        private static readonly string[] Order =
        [
            "MoveWithCells", "SizeWithCells", "Anchor", "Locked", "PrintObject", "AutoFill", "AutoLine", "FmlaMacro", "TextHAlign", "TextVAlign", "LockText", "Checked", "FmlaLink", "NoThreeD", "FirstButton",
            "Val", "Min", "Max", "Inc", "Page", "Horiz", "Dx", "FmlaRange", "Sel", "NoThreeD2", "SelType", "MultiSel", "LCT", "DropStyle", "DropLines",
        ];

        /// <summary>Set an element, unless it says so already, or remove it.</summary>
        private static void Put(XElement data, string name, string? value)
        {
            var old = data.Element(LegacyDrawing.X + name);
            if (value == null) { old?.Remove(); return; }
            if (old != null)
            {
                static string Plain(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
                if (Plain(old.Value) != Plain(value)) old.Value = value;
                return;
            }
            var element = value.Length > 0 ? new XElement(LegacyDrawing.X + name, value) : new XElement(LegacyDrawing.X + name);
            int rank = Array.IndexOf(Order, name);
            if (data.Elements().LastOrDefault(e => Array.IndexOf(Order, e.Name.LocalName) < rank) is { } before) before.AddAfterSelf(element);
            else data.AddFirst(element);
        }

        private void Describe(Entry control, XElement shape, XElement data, bool isNew)
        {
            var type = control.Type;
            bool isList = type is FormControlType.DropDown or FormControlType.ListBox, isBar = type is FormControlType.ScrollBar or FormControlType.Spinner;
            static bool IsOff(string? v) => v is "0" or "false";
            static bool IsOn(string? v) => v is "1" or "true";
            static string? Formula(string? text) => string.IsNullOrEmpty(text) ? null : text;

            Put(data, "Locked", IsOff(control.Look.Get("locked")) ? "False" : null);
            Put(data, "PrintObject", IsOff(control.Look.Get("print")) ? "False" : null);
            if (type is not (FormControlType.GroupBox or FormControlType.ListBox) && !isBar) Put(data, "AutoFill", "False");
            if (type is FormControlType.CheckBox or FormControlType.OptionButton) Put(data, "AutoLine", "False");
            Put(data, "FmlaMacro", Formula(control.Look.Get("macro")));
            Put(data, "FmlaLink", Formula(control["fmlaLink"]));
            if (HasText(type))
            {
                if (type == FormControlType.Button) Put(data, "TextHAlign", "Center");
                if (type is not (FormControlType.GroupBox or FormControlType.Label)) Put(data, "TextVAlign", "Center");
                if (type is FormControlType.CheckBox or FormControlType.OptionButton) Put(data, "Checked", CheckOf(control) switch { CheckState.Checked => "1", CheckState.Mixed => "2", _ => null });
                if (type is FormControlType.CheckBox or FormControlType.OptionButton or FormControlType.GroupBox) Put(data, "NoThreeD", IsOn(control["noThreeD"]) ? "" : null);
                if (type == FormControlType.OptionButton) Put(data, "FirstButton", IsOn(control["firstButton"]) ? "" : null);
                WriteText(control, shape, data);
                return;
            }
            if (isList)
            {
                Put(data, "FmlaRange", Formula(control["fmlaRange"]));
                Put(data, "Sel", control["sel"] ?? "0");
                Put(data, "NoThreeD2", IsOn(control["noThreeD"]) ? "" : null);
                Put(data, "SelType", control["seltype"] switch { "multi" => "Multi", "extended" => "Extend", _ => "Single" });
                Put(data, "MultiSel", Formula(control["multiSel"]));
                Put(data, "LCT", "Normal");
                if (isNew)
                {
                    // Excel takes the scrolling of a list from here only.
                    int lines = type == FormControlType.ListBox ? Math.Max(1, (int)Math.Round(sheet.Anchors.SizeOf(AnchorOf(control.Shape)).height / 152400.0)) : 10;
                    int rest = type == FormControlType.ListBox ? Math.Max(0, ItemsOf(control).Count - lines) : 0;
                    Put(data, "Val", Number(Math.Min(rest, IntOf(control, "val", 0))));
                    Put(data, "Min", "0");
                    Put(data, "Max", Number(rest));
                    Put(data, "Inc", "1");
                    Put(data, "Page", Number(lines));
                    Put(data, "Dx", control["dx"] ?? "22");
                }
                if (type == FormControlType.DropDown)
                {
                    Put(data, "DropStyle", "Combo");
                    Put(data, "DropLines", control["dropLines"] ?? "8");
                }
                return;
            }
            if (!isBar) return;
            Put(data, "Val", control["val"] ?? "0");
            Put(data, "Min", control["min"] ?? "0");
            Put(data, "Max", control["max"] ?? "100");
            Put(data, "Inc", control["inc"] ?? "1");
            Put(data, "Page", control["page"] ?? "10");
            Put(data, "Horiz", IsOn(control["horiz"]) ? "" : null);
            Put(data, "Dx", control["dx"] ?? "22");
        }

        private static void WriteText(Entry control, XElement shape, XElement data)
        {
            static string Plain(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
            var box = shape.Element(V + "textbox");
            var text = control.Text;
            var run = control.Shape.TextBody?.Descendants<A.Run>().FirstOrDefault()?.RunProperties;
            string font = run?.GetFirstChild<A.LatinFont>()?.Typeface?.Value ?? "Meiryo UI", size = Number((run?.FontSize?.Value ?? 900) / 5);
            string color = run?.GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value is { } hex && hex != "000000" ? "#" + hex.ToLowerInvariant() : "auto";
            if (box != null && Plain(box.Value) == Plain(text) && (box.Descendants("font").FirstOrDefault() is not { } old || (string?)old.Attribute("face") == font && (string?)old.Attribute("size") == size)) return;
            var lines = text.Split('\n').SelectMany((line, i) => i == 0 ? new object[] { line } : [new XElement("br"), line]).ToArray();
            object content = lines;
            if (run?.Italic?.Value == true) content = new XElement("i", content);
            if (run?.Bold?.Value == true) content = new XElement("b", content);
            content = new XElement("font", new XAttribute("face", font), new XAttribute("size", size), new XAttribute("color", color), content);
            var fresh = new XElement(V + "textbox", new XAttribute("style", "mso-direction-alt:auto"), new XAttribute(O + "singleclick", "f"),
                new XElement("div", new XAttribute("style", control.Type == FormControlType.Button ? "text-align:center" : "text-align:left"), content));
            if (box != null) box.ReplaceWith(fresh); else data.AddBeforeSelf(fresh);
        }

        /// <summary>Add the definition the shapes refer to, unless it is there.</summary>
        private static void AddShapeType(XElement root)
        {
            if (root.Elements(V + "shapetype").Any(t => (string?)t.Attribute("id") == "_x0000_t201")) return;
            var type = XElement.Parse($"""
                <v:shapetype xmlns:v="{V}" xmlns:o="{O}" id="_x0000_t201" coordsize="21600,21600" o:spt="201" path="m,l,21600r21600,l21600,xe"><v:stroke joinstyle="miter"/><v:path shadowok="f" o:extrusionok="f" strokeok="f" fillok="f" o:connecttype="rect"/><o:lock v:ext="edit" shapetype="t"/></v:shapetype>
                """);
            foreach (var declaration in type.Attributes().Where(a => a.IsNamespaceDeclaration).ToList()) declaration.Remove();
            if (root.Element(O + "shapelayout") is { } layout) layout.AddAfterSelf(type); else root.AddFirst(type);
        }

        #endregion
    }
}
