using System.Drawing;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal;
using FrostNova.Core.ExcelWork.Internal.Printing;
using A = DocumentFormat.OpenXml.Drawing;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>What happens to a drawing when the cells under it move or change their size.</summary>
    public enum DrawingPlacement
    {
        /// <summary>It moves with the cells and is stretched with them.</summary>
        MoveAndSize,
        /// <summary>It moves with its top-left cell and keeps its size.</summary>
        MoveOnly,
        /// <summary>It stays where it is on the sheet.</summary>
        FreeFloating,
    }

    /// <summary>The space in pixels between a drawing and the edges of the cells it is laid over. A number stands for the same space on all sides.</summary>
    public readonly record struct DrawingMargin
    {
        public int Left { get; init; }
        public int Top { get; init; }
        public int Right { get; init; }
        public int Bottom { get; init; }

        public DrawingMargin(int left, int top, int right, int bottom) => (Left, Top, Right, Bottom) = (left, top, right, bottom);

        public DrawingMargin(int all) : this(all, all, all, all)
        {
        }

        public DrawingMargin(int horizontal, int vertical) : this(horizontal, vertical, horizontal, vertical)
        {
        }

        public static implicit operator DrawingMargin(int all) => new(all);
    }

    /// <summary>
    /// Base class for charts, shapes and images. For an object inside a group, position and size apply to the group.
    /// </summary>
    public abstract class ExcelDrawing
    {
        private const int EmuPerPixel = AnchorStore.EmuPerPixel;
        private protected readonly SheetContext Sheet;

        /// <summary>The drawing's XML, for settings this library does not wrap.</summary>
        public OpenXmlCompositeElement Element { get; }

        private protected ExcelDrawing(SheetContext sheet, OpenXmlCompositeElement element)
        {
            Sheet = sheet;
            Element = element;
        }

        /// <summary>Save this chart, shape or picture alone as an image.</summary>
        public ImageResult SaveImage(string fileName, ImageOptions? options = null) => ImageOptions.ToFile(fileName, s => PrintJob.SaveImage(Sheet, null, Element, s, options ??= new ImageOptions(), options.FormatFor(fileName)));

        public ImageResult SaveImage(Stream stream, ImageOptions? options = null) => PrintJob.SaveImage(Sheet, null, Element, stream, options ??= new ImageOptions(), options.FormatFor(null));

        private X.NonVisualDrawingProperties Properties => Element.Descendants<X.NonVisualDrawingProperties>().First();

        /// <summary>The name shown in Excel's name box and selection pane.</summary>
        public virtual string Name
        {
            get => Properties.Name?.Value ?? "";
            set => Properties.Name = value;
        }

        private AnchorStore Anchors => Sheet.Anchors;

        // Looked up every time, because a change of the placement can replace it.
        private OpenXmlCompositeElement Tie => (OpenXmlCompositeElement?)Element.Ancestors().FirstOrDefault(e => e is X.TwoCellAnchor or X.OneCellAnchor or X.AbsoluteAnchor)
            ?? throw new InvalidOperationException("The drawing was removed from the sheet.");

        /// <summary>The element that ties the drawing to the sheet, up to date with all changes of rows and columns.</summary>
        private OpenXmlCompositeElement Anchor
        {
            get
            {
                Anchors.Settle();
                return Tie;
            }
        }

        /// <summary>1-based number of the last row the drawing touches.</summary>
        internal int LastRow => Anchors.BottomRight(Anchor) is var (_, _, row, y) ? row + (y == 0 ? 0 : 1) : 0;

        private void MoveTo(int? row = null, int? column = null, int? left = null, int? top = null)
        {
            if (row is < 0 or >= ExcelOperator.MAX_ROW_COUNT) throw new ArgumentOutOfRangeException(nameof(row), row, "The row is outside the sheet.");
            if (column is < 0 or >= ExcelOperator.MAX_COLUMN) throw new ArgumentOutOfRangeException(nameof(column), column, "The column is outside the sheet.");
            if (left < 0 || top < 0) throw new ArgumentOutOfRangeException(left < 0 ? nameof(left) : nameof(top), "The offset must not be negative.");
            // A position without a cell can only be stated anew.
            if (Anchor is X.AbsoluteAnchor) Placement = DrawingPlacement.FreeFloating;
            var (width, height) = Anchors.SizeOf(Tie);
            var from = Tie.GetFirstChild<X.FromMarker>()!;
            if (Tie.GetFirstChild<X.ToMarker>() is { } to)
            {
                if (row is { } r) to.RowId!.Text = Math.Min(ExcelOperator.MAX_ROW_COUNT - 1, int.Parse(to.RowId.Text) + r - int.Parse(from.RowId!.Text)).ToString();
                if (column is { } c) to.ColumnId!.Text = Math.Min(ExcelOperator.MAX_COLUMN - 1, int.Parse(to.ColumnId.Text) + c - int.Parse(from.ColumnId!.Text)).ToString();
            }
            if (row != null) from.RowId!.Text = row.Value.ToString();
            if (column != null) from.ColumnId!.Text = column.Value.ToString();
            if (left != null) from.ColumnOffset!.Text = ((long)left * EmuPerPixel).ToString();
            if (top != null) from.RowOffset!.Text = ((long)top * EmuPerPixel).ToString();
            Anchors.Resize(Tie, width, height);
        }

        /// <summary>0-based row of the top-left corner. Changing it moves the drawing without resizing it.</summary>
        public int RowIndex
        {
            get => Anchors.TopLeft(Anchor).row;
            set => MoveTo(row: value);
        }

        /// <summary>0-based column of the top-left corner. Changing it moves the drawing without resizing it.</summary>
        public int ColumnIndex
        {
            get => Anchors.TopLeft(Anchor).column;
            set => MoveTo(column: value);
        }

        /// <summary>Horizontal offset in pixels within the cell given by <see cref="ColumnIndex"/>.</summary>
        public int Left
        {
            get => (int)(Anchors.TopLeft(Anchor).x / EmuPerPixel);
            set => MoveTo(left: value);
        }

        /// <summary>Vertical offset in pixels within the cell given by <see cref="RowIndex"/>.</summary>
        public int Top
        {
            get => (int)(Anchors.TopLeft(Anchor).y / EmuPerPixel);
            set => MoveTo(top: value);
        }

        /// <summary>
        /// Whether the drawing moves and changes its size with the cells under it, as set under "Properties" in Excel.
        /// Changing it leaves the drawing where it is. Drawings added by this library start as <see cref="DrawingPlacement.MoveOnly"/>.
        /// </summary>
        public DrawingPlacement Placement
        {
            get => Tie switch
            {
                X.OneCellAnchor => DrawingPlacement.MoveOnly,
                X.AbsoluteAnchor => DrawingPlacement.FreeFloating,
                _ => ((X.TwoCellAnchor)Tie).EditAs?.InnerText switch { "oneCell" => DrawingPlacement.MoveOnly, "absolute" => DrawingPlacement.FreeFloating, _ => DrawingPlacement.MoveAndSize },
            };
            set
            {
                if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, null);
                if (Anchor is not X.TwoCellAnchor)
                {
                    if (value == DrawingPlacement.MoveOnly)
                    {
                        if (Tie is X.AbsoluteAnchor) Anchors.Convert(Tie, toTwoCells: false);
                        return;
                    }
                    Anchors.Convert(Tie, toTwoCells: true);
                }
                ((X.TwoCellAnchor)Tie).EditAs = value switch
                {
                    DrawingPlacement.MoveOnly => X.EditAsValues.OneCell,
                    DrawingPlacement.FreeFloating => X.EditAsValues.Absolute,
                    _ => X.EditAsValues.TwoCell,
                };
            }
        }

        /// <summary>
        /// Lay the drawing over cells: it moves to them and takes their size, less the margin. The margin must leave room
        /// for the drawing.
        /// </summary>
        public void AnchorTo(Range cells, DrawingPlacement placement = DrawingPlacement.MoveAndSize, DrawingMargin margin = default)
        {
            if (cells.SheetContext != Sheet) throw new ArgumentException("The cells must be on the sheet of the drawing.", nameof(cells));
            var area = cells.Area;
            Anchors.CheckMargin(area, margin);
            Placement = DrawingPlacement.MoveAndSize;
            Anchors.Cover(Tie, area, margin);
            SyncExtents();
            Placement = placement;
        }

        /// <summary>The cells the drawing touches.</summary>
        public Range GetAnchorRange()
        {
            var (from, to) = (Anchors.TopLeft(Anchor), Anchors.BottomRight(Tie));
            return new Range(Sheet, from.row + 1, from.column + 1, Math.Max(from.row + 1, to.row + (to.y == 0 ? 0 : 1)), Math.Max(from.column + 1, to.column + (to.x == 0 ? 0 : 1)));
        }

        /// <summary>Set the size in pixels. The top-left corner and <see cref="Placement"/> stay.</summary>
        public void SetSize(int width, int height)
        {
            if (width < 0 || height < 0) throw new ArgumentOutOfRangeException(width < 0 ? nameof(width) : nameof(height), "The size must not be negative.");
            // Tied to one cell only, the size is exact on every screen.
            if (Anchor is X.TwoCellAnchor && Placement == DrawingPlacement.MoveOnly) Anchors.Convert(Tie, toTwoCells: false);
            Anchors.Resize(Tie, (long)width * EmuPerPixel, (long)height * EmuPerPixel);
            SyncExtents();
        }

        /// <summary>Shapes and pictures repeat their size, which some programs read.</summary>
        private void SyncExtents()
        {
            if (Element.Parent != Tie || Element.GetFirstChild<X.ShapeProperties>()?.Transform2D?.Extents is not { } extents) return;
            var (width, height) = Anchors.SizeOf(Tie);
            (extents.Cx, extents.Cy) = (width, height);
        }

        /// <summary>Size in pixels. For a drawing stretched between two cells this is computed from the column widths.</summary>
        public (int width, int height) GetSize()
        {
            var (width, height) = Anchors.SizeOf(Anchor);
            return ((int)(width / EmuPerPixel), (int)(height / EmuPerPixel));
        }

        /// <summary>Remove the drawing from the sheet.</summary>
        public virtual void Delete()
        {
            if (Element.Parent is X.GroupShape) Element.Remove();
            // Form controls are wrapped once more.
            else if (Tie.Parent is AlternateContentChoice { Parent: AlternateContent whole }) whole.Remove();
            else Tie.Remove();
        }

        /// <summary>Replace the text of a text body, keeping the format of its first paragraph and first run.</summary>
        private protected static void ReplaceText(OpenXmlCompositeElement body, string text)
        {
            var paragraphs = body.Elements<A.Paragraph>().ToList();
            var properties = paragraphs.FirstOrDefault()?.ParagraphProperties;
            var run = body.Descendants<A.Run>().FirstOrDefault()?.RunProperties;
            var end = paragraphs.FirstOrDefault()?.GetFirstChild<A.EndParagraphRunProperties>();
            foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
            {
                var paragraph = new A.Paragraph();
                if (properties != null) paragraph.AppendChild(properties.CloneNode(true));
                if (line.Length > 0)
                {
                    // A shape that was empty keeps its text format in the paragraph end mark.
                    var format = run?.CloneNode(true) ?? (end != null ? new A.RunProperties(end.OuterXml.Replace("endParaRPr", "rPr")) : new A.RunProperties());
                    paragraph.AppendChild(new A.Run(format, new A.Text(line)));
                }
                if (end != null) paragraph.AppendChild(end.CloneNode(true));
                body.AppendChild(paragraph);
            }
            foreach (var paragraph in paragraphs) paragraph.Remove();
        }

        private protected static string ReadText(OpenXmlElement? body)
            => body == null ? "" : string.Join("\n", body.Elements<A.Paragraph>().Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text))));
    }

    /// <summary>An auto-shape or text box.</summary>
    public class ExcelDrawingShape : ExcelDrawing
    {
        private readonly X.Shape _shape;

        internal ExcelDrawingShape(SheetContext sheet, X.Shape shape) : base(sheet, shape)
        {
            _shape = shape;
        }

        /// <summary>
        /// The text. Setting it keeps the format of the first paragraph and run; a link to a cell is removed.
        /// </summary>
        public string Text
        {
            get => ReadText(_shape.TextBody);
            set
            {
                _shape.TextLink = null;
                var body = _shape.TextBody ??= new X.TextBody(new A.BodyProperties(), new A.ListStyle(), new A.Paragraph());
                ReplaceText(body, value);
            }
        }

        private X.ShapeProperties ShapeProperties => _shape.ShapeProperties ??= new X.ShapeProperties();

        /// <summary>Rotation in degrees, clockwise.</summary>
        public double Rotation
        {
            get => (ShapeProperties.Transform2D?.Rotation?.Value ?? 0) / 60000.0;
            set => (ShapeProperties.Transform2D ??= new A.Transform2D()).Rotation = (int)Math.Round(value * 60000);
        }

        private A.BodyProperties Body
        {
            get
            {
                var text = _shape.TextBody ??= new X.TextBody(new A.BodyProperties(), new A.ListStyle(), new A.Paragraph());
                return text.BodyProperties ??= new A.BodyProperties();
            }
        }

        /// <summary>Where the text stands in the shape: at the top, in the middle or at the bottom.</summary>
        public VerticalAlignment VerticalAlignment
        {
            get => _shape.TextBody?.BodyProperties?.Anchor?.InnerText switch { "ctr" => VerticalAlignment.Center, "b" => VerticalAlignment.Bottom, _ => VerticalAlignment.Top };
            set => Body.Anchor = value switch
            {
                VerticalAlignment.Top => A.TextAnchoringTypeValues.Top,
                VerticalAlignment.Center => A.TextAnchoringTypeValues.Center,
                VerticalAlignment.Bottom => A.TextAnchoringTypeValues.Bottom,
                _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Text in a shape can be at the top, center or bottom."),
            };
        }

        /// <summary>How the lines are aligned; read from the first paragraph and set for all.</summary>
        public HorizontalAlignment HorizontalAlignment
        {
            get => _shape.TextBody?.GetFirstChild<A.Paragraph>()?.ParagraphProperties?.Alignment?.InnerText switch
            {
                "ctr" => HorizontalAlignment.Center, "r" => HorizontalAlignment.Right, "just" => HorizontalAlignment.Justify, "dist" => HorizontalAlignment.Distributed, _ => HorizontalAlignment.Left,
            };
            set
            {
                var alignment = value switch
                {
                    HorizontalAlignment.General or HorizontalAlignment.Left => A.TextAlignmentTypeValues.Left,
                    HorizontalAlignment.Center => A.TextAlignmentTypeValues.Center,
                    HorizontalAlignment.Right => A.TextAlignmentTypeValues.Right,
                    HorizontalAlignment.Justify => A.TextAlignmentTypeValues.Justified,
                    HorizontalAlignment.Distributed => A.TextAlignmentTypeValues.Distributed,
                    _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Text in a shape cannot be aligned like this."),
                };
                _ = Body;
                foreach (var paragraph in _shape.TextBody!.Elements<A.Paragraph>()) (paragraph.ParagraphProperties ??= new A.ParagraphProperties()).Alignment = alignment;
            }
        }

        private A.Outline Border
        {
            get
            {
                if (ShapeProperties.GetFirstChild<A.Outline>() is { } outline) return outline;
                ShapeProperties.AddChild(outline = new A.Outline());
                return outline;
            }
        }

        private static OpenXmlElement Solid(Color color) => new A.SolidFill(new A.RgbColorModelHex { Val = Hex(color) });

        private static string Hex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

        private static OpenXmlElement Gradient(IEnumerable<(double position, Color color)> colors)
        {
            var stops = colors.OrderBy(c => c.position)
                .Select(c => new A.GradientStop(new A.RgbColorModelHex { Val = Hex(c.color) }) { Position = (int)Math.Round(Math.Clamp(c.position, 0, 100) * 1000) }).ToList();
            if (stops.Count < 2) throw new ArgumentException("A gradient needs at least two colors.", nameof(colors));
            return new A.GradientFill(new A.GradientStopList(stops), new A.LinearGradientFill { Angle = 5400000, Scaled = false }) { RotateWithShape = true };
        }

        private static void SetFill(OpenXmlCompositeElement owner, OpenXmlElement fill)
        {
            foreach (var old in owner.ChildElements.Where(e => e is A.NoFill or A.SolidFill or A.GradientFill or A.BlipFill or A.PatternFill or A.GroupFill).ToList()) old.Remove();
            owner.AddChild(fill);
        }

        public void SetBackground(Color color) => SetFill(ShapeProperties, Solid(color));

        /// <summary>Fill with a vertical gradient; positions run from 0 to 100.</summary>
        public void SetBackgroundGradient(IEnumerable<(double position, Color color)> colors) => SetFill(ShapeProperties, Gradient(colors));

        public void SetBorder(Color color) => SetFill(Border, Solid(color));

        /// <summary>Border width in points.</summary>
        public void SetBorderWidth(double width) => Border.Width = (int)Math.Round(width * 12700);

        public void SetBorderGradient(IEnumerable<(double position, Color color)> colors) => SetFill(Border, Gradient(colors));

        internal static A.ShapeTypeValues Preset(ShapeStyle style) => style switch
        {
            ShapeStyle.RoundRectangle => A.ShapeTypeValues.RoundRectangle,
            ShapeStyle.Ellipse => A.ShapeTypeValues.Ellipse,
            ShapeStyle.Triangle => A.ShapeTypeValues.Triangle,
            ShapeStyle.RightTriangle => A.ShapeTypeValues.RightTriangle,
            ShapeStyle.Diamond => A.ShapeTypeValues.Diamond,
            ShapeStyle.Parallelogram => A.ShapeTypeValues.Parallelogram,
            ShapeStyle.Trapezoid => A.ShapeTypeValues.Trapezoid,
            ShapeStyle.Hexagon => A.ShapeTypeValues.Hexagon,
            ShapeStyle.Octagon => A.ShapeTypeValues.Octagon,
            ShapeStyle.Plus => A.ShapeTypeValues.Plus,
            ShapeStyle.Pentagon => A.ShapeTypeValues.Pentagon,
            ShapeStyle.Chevron => A.ShapeTypeValues.Chevron,
            ShapeStyle.Star5 => A.ShapeTypeValues.Star5,
            ShapeStyle.RightArrow => A.ShapeTypeValues.RightArrow,
            ShapeStyle.LeftArrow => A.ShapeTypeValues.LeftArrow,
            ShapeStyle.UpArrow => A.ShapeTypeValues.UpArrow,
            ShapeStyle.DownArrow => A.ShapeTypeValues.DownArrow,
            ShapeStyle.Heart => A.ShapeTypeValues.Heart,
            ShapeStyle.Cloud => A.ShapeTypeValues.Cloud,
            ShapeStyle.Can => A.ShapeTypeValues.Can,
            ShapeStyle.Cube => A.ShapeTypeValues.Cube,
            _ => A.ShapeTypeValues.Rectangle,
        };
    }

    /// <summary>An embedded picture.</summary>
    public sealed class ExcelDrawingImage : ExcelDrawing
    {
        private readonly X.Picture _picture;
        private readonly DrawingsPart _part;

        internal ExcelDrawingImage(SheetContext sheet, DrawingsPart part, X.Picture picture) : base(sheet, picture)
        {
            _picture = picture;
            _part = part;
        }

        /// <summary>Show another image (PNG, JPEG, GIF or BMP) at the same place, size and cropping.</summary>
        public void Replace(Stream stream)
        {
            var image = ImageData.Read(stream);
            var blip = _picture.BlipFill!.Blip!;
            blip.Embed = image.AddTo(_part);
            // Drop alternatives of the old image, such as its SVG source.
            blip.RemoveAllChildren<A.BlipExtensionList>();
        }

        public void Replace(string path)
        {
            using var stream = File.OpenRead(path);
            Replace(stream);
        }

        /// <summary>Resize the picture to its native pixel dimensions.</summary>
        public void ResizeToOriginal()
        {
            if (_picture.BlipFill?.Blip?.Embed?.Value is not { } id) return;
            using var stream = _part.GetPartById(id).GetStream();
            var image = ImageData.Read(stream);
            SetSize(image.Width, image.Height);
        }
    }

    public partial class Sheet
    {
        private const string DrawingNamespaces =
            "xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";

        #region find drawings

        private IEnumerable<T> DrawingElements<T>() where T : OpenXmlElement
            // Fallback content repeats an object for older programs.
            => _sheet.Part.DrawingsPart?.WorksheetDrawing?.Descendants<T>().Where(e => !e.Ancestors<AlternateContentFallback>().Any()) ?? [];

        /// <summary>All charts on the sheet.</summary>
        public IReadOnlyList<ExcelDrawingChart> GetCharts()
        {
            var part = _sheet.Part.DrawingsPart;
            return DrawingElements<X.GraphicFrame>()
                .Select(frame => (frame, part: ModernChart.References(frame).Select(ModernChart.RelationOf).FirstOrDefault(id => id != null) is { } id ? part!.GetPartById(id) : null))
                .Select(f => f.part switch { ChartPart chart => new ExcelDrawingChart(_sheet, f.frame, chart), ExtendedChartPart modern => new ModernDrawingChart(_sheet, f.frame, modern), _ => null })
                .OfType<ExcelDrawingChart>().ToList();
        }

        /// <summary>All shapes and text boxes on the sheet, including those inside groups. For form controls see <see cref="GetFormControls"/>.</summary>
        public IReadOnlyList<ExcelDrawingShape> GetShapes() => DrawingElements<X.Shape>().Except(_sheet.FormControls.All().Select(c => c.Shape)).Select(s => new ExcelDrawingShape(_sheet, s)).ToList();

        /// <summary>All pictures on the sheet, including those inside groups.</summary>
        public IReadOnlyList<ExcelDrawingImage> GetImages()
            => DrawingElements<X.Picture>().Select(p => new ExcelDrawingImage(_sheet, _sheet.Part.DrawingsPart!, p)).ToList();

        /// <summary>Find a chart by the name shown in Excel's name box.</summary>
        public ExcelDrawingChart GetChart(string name) => ByName(GetCharts(), name);

        /// <summary>Find a shape or text box by the name shown in Excel's name box.</summary>
        public ExcelDrawingShape GetShape(string name) => ByName(GetShapes(), name);

        /// <summary>Find a picture by the name shown in Excel's name box.</summary>
        public ExcelDrawingImage GetImage(string name) => ByName(GetImages(), name);

        private T ByName<T>(IReadOnlyList<T> all, string name) where T : ExcelDrawing
            => all.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
               ?? throw new ArgumentException($"'{name}' was not found on sheet '{Name}'. Available: {string.Join(", ", all.Select(d => d.Name))}", nameof(name));

        private IEnumerable<ExcelDrawing> GetDrawings() => GetCharts().Concat<ExcelDrawing>(GetShapes()).Concat(GetImages()).Concat(GetFormControls()).Concat(GetSlicers()).Concat(GetTimelines());

        #endregion

        #region add drawings

        private DrawingsPart GetOrCreateDrawings()
        {
            if (_sheet.Part.DrawingsPart is { } existing) return existing;
            WorkbookContext.AddTheme(_sheet.Book.Part);
            var part = _sheet.Part.AddNewPart<DrawingsPart>();
            part.WorksheetDrawing = new X.WorksheetDrawing();
            _sheet.AddElement(new DocumentFormat.OpenXml.Spreadsheet.Drawing { Id = _sheet.Part.GetIdOfPart(part) });
            return part;
        }

        /// <summary>Append an object anchored to a 0-based cell, filling in a unique id and name.</summary>
        private T Append<T>(DrawingsPart part, string kind, int row, int column, int width, int height, Func<uint, string, string> xml) where T : OpenXmlElement
        {
            uint id = part.WorksheetDrawing!.Descendants<X.NonVisualDrawingProperties>().Select(p => p.Id?.Value ?? 0).DefaultIfEmpty(1u).Max() + 1;
            var anchor = new X.OneCellAnchor($"""
                <xdr:oneCellAnchor {DrawingNamespaces}><xdr:from><xdr:col>{column}</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>{row}</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from><xdr:ext cx="{width * 9525L}" cy="{height * 9525L}"/>{xml(id, $"{kind} {id}")}<xdr:clientData/></xdr:oneCellAnchor>
                """);
            part.WorksheetDrawing.AppendChild(anchor);
            return anchor.Descendants<T>().First();
        }

        public ExcelDrawingShape AddShape(ShapeStyle shapeStyle)
        {
            const int width = 192, height = 100;
            var shape = Append<X.Shape>(GetOrCreateDrawings(), "Shape", 1, 1, width, height, (id, name) => $"""
                <xdr:sp><xdr:nvSpPr><xdr:cNvPr id="{id}" name="{name}"/><xdr:cNvSpPr/></xdr:nvSpPr><xdr:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{width * 9525}" cy="{height * 9525}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></xdr:spPr><xdr:style><a:lnRef idx="2"><a:schemeClr val="accent1"><a:shade val="50000"/></a:schemeClr></a:lnRef><a:fillRef idx="1"><a:schemeClr val="accent1"/></a:fillRef><a:effectRef idx="0"><a:schemeClr val="accent1"/></a:effectRef><a:fontRef idx="minor"><a:schemeClr val="lt1"/></a:fontRef></xdr:style><xdr:txBody><a:bodyPr rtlCol="0" anchor="ctr"/><a:lstStyle/><a:p><a:pPr algn="ctr"/></a:p></xdr:txBody></xdr:sp>
                """);
            shape.ShapeProperties!.GetFirstChild<A.PresetGeometry>()!.Preset = ExcelDrawingShape.Preset(shapeStyle);
            return new ExcelDrawingShape(_sheet, shape);
        }

        public ExcelDrawingImage AddImage(string path)
        {
            using var stream = File.OpenRead(path);
            return AddImage(stream);
        }

        /// <summary>Add a picture (PNG, JPEG, GIF or BMP) at A1 in its native size.</summary>
        public ExcelDrawingImage AddImage(Stream stream)
        {
            var image = ImageData.Read(stream);
            var part = GetOrCreateDrawings();
            string embed = image.AddTo(part);
            var picture = Append<X.Picture>(part, "Picture", 0, 0, image.Width, image.Height, (id, name) => $"""
                <xdr:pic><xdr:nvPicPr><xdr:cNvPr id="{id}" name="{name}"/><xdr:cNvPicPr><a:picLocks noChangeAspect="1"/></xdr:cNvPicPr></xdr:nvPicPr><xdr:blipFill><a:blip r:embed="{embed}"/><a:stretch><a:fillRect/></a:stretch></xdr:blipFill><xdr:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{image.Width * 9525L}" cy="{image.Height * 9525L}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></xdr:spPr></xdr:pic>
                """);
            return new ExcelDrawingImage(_sheet, part, picture);
        }

        /// <summary>Add an empty chart; fill it with <see cref="ExcelDrawingChart.AddSeries(Range, IEnumerable{Range})"/>.</summary>
        public ExcelDrawingChart AddChart(ChartType chartType)
        {
            if (chartType is ChartType.Waterfall or ChartType.Treemap) return AddModernChart(chartType.ToString().ToLowerInvariant());
            var part = GetOrCreateDrawings();
            var chart = part.AddNewPart<ChartPart>();
            chart.ChartSpace = ExcelDrawingChart.CreateSpace(chartType);
            string relation = part.GetIdOfPart(chart);
            var frame = Append<X.GraphicFrame>(part, "Chart", 6, 1, 576, 300, (id, name) => $"""
                <xdr:graphicFrame macro=""><xdr:nvGraphicFramePr><xdr:cNvPr id="{id}" name="{name}"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/chart"><c:chart xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" r:id="{relation}"/></a:graphicData></a:graphic></xdr:graphicFrame>
                """);
            return new ExcelDrawingChart(_sheet, frame, chart);
        }

        private ModernDrawingChart AddModernChart(string layout)
        {
            var part = GetOrCreateDrawings();
            var chart = part.AddNewPart<ExtendedChartPart>();
            chart.ChartSpace = ModernDrawingChart.CreateSpace(layout);
            ModernDrawingChart.AddLook(chart, layout);
            string relation = part.GetIdOfPart(chart);
            // Programs that do not know these charts show the text instead.
            var frame = Append<X.GraphicFrame>(part, "Chart", 6, 1, 576, 300, (id, name) => $"""
                <mc:AlternateContent xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"><mc:Choice Requires="cx1" xmlns:cx1="http://schemas.microsoft.com/office/drawing/2015/9/8/chartex"><xdr:graphicFrame macro=""><xdr:nvGraphicFramePr><xdr:cNvPr id="{id}" name="{name}"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm><a:graphic><a:graphicData uri="{ModernChart.Namespace}"><cx:chart xmlns:cx="{ModernChart.Namespace}" r:id="{relation}"/></a:graphicData></a:graphic></xdr:graphicFrame></mc:Choice><mc:Fallback><xdr:sp macro="" textlink=""><xdr:nvSpPr><xdr:cNvPr id="{id + 1}" name=""/><xdr:cNvSpPr><a:spLocks noTextEdit="1"/></xdr:cNvSpPr></xdr:nvSpPr><xdr:spPr><a:xfrm><a:off x="0" y="0"/><a:ext cx="{576 * 9525}" cy="{300 * 9525}"/></a:xfrm><a:prstGeom prst="rect"><a:avLst/></a:prstGeom><a:solidFill><a:prstClr val="white"/></a:solidFill><a:ln w="1"><a:solidFill><a:prstClr val="gray"/></a:solidFill></a:ln></xdr:spPr><xdr:txBody><a:bodyPr vertOverflow="clip" horzOverflow="clip"/><a:lstStyle/><a:p><a:r><a:rPr lang="en-US" sz="1100"/><a:t>This chart needs Excel 2016 or later.</a:t></a:r></a:p></xdr:txBody></xdr:sp></mc:Fallback></mc:AlternateContent>
                """);
            return new ModernDrawingChart(_sheet, frame, chart);
        }

        #endregion
    }
}
