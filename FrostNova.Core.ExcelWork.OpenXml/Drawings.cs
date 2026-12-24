using System.Drawing;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal;
using A = DocumentFormat.OpenXml.Drawing;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>
    /// Base class for charts, shapes and images. For an object inside a group, position and size apply to the group.
    /// </summary>
    public abstract class ExcelDrawing
    {
        private protected const int EmuPerPixel = 9525;
        private protected readonly SheetContext Sheet;
        private OpenXmlCompositeElement _anchor;

        /// <summary>The drawing's XML, for settings this library does not wrap.</summary>
        public OpenXmlCompositeElement Element { get; }

        private protected ExcelDrawing(SheetContext sheet, OpenXmlCompositeElement element)
        {
            Sheet = sheet;
            Element = element;
            _anchor = (OpenXmlCompositeElement)element.Ancestors().First(e => e is X.TwoCellAnchor or X.OneCellAnchor or X.AbsoluteAnchor);
        }

        private X.NonVisualDrawingProperties Properties => Element.Descendants<X.NonVisualDrawingProperties>().First();

        /// <summary>The name shown in Excel's name box and selection pane.</summary>
        public string Name
        {
            get => Properties.Name?.Value ?? "";
            set => Properties.Name = value;
        }

        private X.FromMarker? From => _anchor.GetFirstChild<X.FromMarker>();
        private X.ToMarker? To => _anchor.GetFirstChild<X.ToMarker>();

        private static int Int(OpenXmlLeafTextElement? e) => int.TryParse(e?.Text, out int n) ? n : 0;
        private static int Pixels(OpenXmlLeafTextElement? e) => long.TryParse(e?.Text, out long n) ? (int)(n / EmuPerPixel) : 0;

        private X.FromMarker MovableFrom => From ?? throw new NotSupportedException("The drawing has a fixed position that is not tied to a cell.");

        /// <summary>1-based number of the last row the drawing touches.</summary>
        internal int LastRow
        {
            get
            {
                if (To is { } to) return Int(to.RowId) + (Int(to.RowOffset) == 0 ? 0 : 1);
                if (From is not { } from) return 0;
                int row = Int(from.RowId) + 1, rest = Pixels(from.RowOffset) + GetSize().height;
                while (rest > Sheet.RowPixels(row) && row < ExcelOperator.MAX_ROW_COUNT) rest -= Sheet.RowPixels(row++);
                return row;
            }
        }

        /// <summary>0-based row of the top-left corner. Changing it moves the drawing without resizing it.</summary>
        public int RowIndex
        {
            get => Int(From?.RowId);
            set
            {
                int delta = value - Int(MovableFrom.RowId);
                MovableFrom.RowId!.Text = value.ToString();
                if (To is { } to) to.RowId!.Text = (Int(to.RowId) + delta).ToString();
            }
        }

        /// <summary>0-based column of the top-left corner. Changing it moves the drawing without resizing it.</summary>
        public int ColumnIndex
        {
            get => Int(From?.ColumnId);
            set
            {
                int delta = value - Int(MovableFrom.ColumnId);
                MovableFrom.ColumnId!.Text = value.ToString();
                if (To is { } to) to.ColumnId!.Text = (Int(to.ColumnId) + delta).ToString();
            }
        }

        /// <summary>Horizontal offset in pixels within the cell given by <see cref="ColumnIndex"/>.</summary>
        public int Left
        {
            get => Pixels(From?.ColumnOffset);
            set
            {
                var (width, height) = GetSize();
                MovableFrom.ColumnOffset!.Text = ((long)value * EmuPerPixel).ToString();
                if (To != null) SetSize(width, height);
            }
        }

        /// <summary>Vertical offset in pixels within the cell given by <see cref="RowIndex"/>.</summary>
        public int Top
        {
            get => Pixels(From?.RowOffset);
            set
            {
                var (width, height) = GetSize();
                MovableFrom.RowOffset!.Text = ((long)value * EmuPerPixel).ToString();
                if (To != null) SetSize(width, height);
            }
        }

        /// <summary>
        /// Set the size in pixels. A drawing that was stretched between two cells is afterwards tied to its
        /// top-left cell only, so that the size is exact whatever the column widths are.
        /// </summary>
        public void SetSize(int width, int height)
        {
            long cx = (long)width * EmuPerPixel, cy = (long)height * EmuPerPixel;
            if (_anchor is X.TwoCellAnchor old)
            {
                var anchor = new X.OneCellAnchor(old.FromMarker!.CloneNode(true), new X.Extent { Cx = cx, Cy = cy });
                foreach (var child in old.ChildElements.Where(c => c is not (X.FromMarker or X.ToMarker)).ToList())
                {
                    child.Remove();
                    anchor.AppendChild(child);
                }
                old.InsertAfterSelf(anchor);
                old.Remove();
                _anchor = anchor;
            }
            else
            {
                var extent = _anchor.GetFirstChild<X.Extent>()!;
                extent.Cx = cx;
                extent.Cy = cy;
            }
            if (Element.Parent == _anchor && Element.GetFirstChild<X.ShapeProperties>()?.Transform2D?.Extents is { } extents)
            {
                extents.Cx = cx;
                extents.Cy = cy;
            }
        }

        /// <summary>Size in pixels. For a drawing stretched between two cells this is computed from the column widths.</summary>
        public (int width, int height) GetSize()
        {
            if (_anchor.GetFirstChild<X.Extent>() is { } extent) return ((int)(extent.Cx!.Value / EmuPerPixel), (int)(extent.Cy!.Value / EmuPerPixel));
            int width = Pixels(To!.ColumnOffset) - Pixels(From!.ColumnOffset), height = Pixels(To.RowOffset) - Pixels(From.RowOffset);
            for (int c = Int(From.ColumnId); c < Int(To.ColumnId); c++) width += Sheet.ColumnPixels(c + 1);
            for (int r = Int(From.RowId); r < Int(To.RowId); r++) height += Sheet.RowPixels(r + 1);
            return (width, height);
        }

        /// <summary>Remove the drawing from the sheet.</summary>
        public void Delete()
        {
            if (Element.Parent is X.GroupShape) Element.Remove(); else _anchor.Remove();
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

        /// <summary>All charts on the sheet. Chart types introduced with Excel 2016 (waterfall, treemap, ...) are not listed.</summary>
        public IReadOnlyList<ExcelDrawingChart> GetCharts()
        {
            var part = _sheet.Part.DrawingsPart;
            return DrawingElements<X.GraphicFrame>()
                .Select(frame => (frame, id: frame.Descendants<DocumentFormat.OpenXml.Drawing.Charts.ChartReference>().FirstOrDefault()?.Id?.Value))
                .Where(f => f.id != null)
                .Select(f => new ExcelDrawingChart(_sheet, f.frame, (ChartPart)part!.GetPartById(f.id!))).ToList();
        }

        /// <summary>All shapes and text boxes on the sheet, including those inside groups.</summary>
        public IReadOnlyList<ExcelDrawingShape> GetShapes() => DrawingElements<X.Shape>().Select(s => new ExcelDrawingShape(_sheet, s)).ToList();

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

        private IEnumerable<ExcelDrawing> GetDrawings() => GetCharts().Concat<ExcelDrawing>(GetShapes()).Concat(GetImages());

        #endregion

        #region add drawings

        private DrawingsPart GetOrCreateDrawings()
        {
            if (_sheet.Part.DrawingsPart is { } existing) return existing;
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
            var part = GetOrCreateDrawings();
            var chart = part.AddNewPart<ChartPart>();
            chart.ChartSpace = ExcelDrawingChart.CreateSpace(chartType);
            string relation = part.GetIdOfPart(chart);
            var frame = Append<X.GraphicFrame>(part, "Chart", 6, 1, 576, 300, (id, name) => $"""
                <xdr:graphicFrame macro=""><xdr:nvGraphicFramePr><xdr:cNvPr id="{id}" name="{name}"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/chart"><c:chart xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" r:id="{relation}"/></a:graphicData></a:graphic></xdr:graphicFrame>
                """);
            return new ExcelDrawingChart(_sheet, frame, chart);
        }

        #endregion
    }
}
