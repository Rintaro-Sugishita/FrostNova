using System.Drawing;
using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal.Calculation;
using A = DocumentFormat.OpenXml.Drawing;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    internal sealed partial class SheetPrinter
    {
        /// <summary>An anchored drawing with its place on the unscaled sheet, in points.</summary>
        private sealed record PlacedDrawing(OpenXmlElement Element, double X, double Y, double Width, double Height, SignatureLineOptions? Line = null);

        private List<PlacedDrawing>? _drawings;
        private readonly Dictionary<string, Bitmap?> _pictures = new();

        private IEnumerable<OpenXmlCompositeElement> Anchors()
            => (_sheet.Part.DrawingsPart?.WorksheetDrawing?.ChildElements.Select(AnchorStore.Unwrap).OfType<OpenXmlCompositeElement>() ?? [])
                // A drawing can be excluded from printing.
                .Where(a => _isImage || a.GetFirstChild<X.ClientData>()?.PrintWithSheet?.Value != false);

        private static int Int(OpenXmlLeafTextElement? e) => int.TryParse(e?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
        private static double Points(OpenXmlLeafTextElement? e) => long.TryParse(e?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n / 12700.0 : 0;

        private IEnumerable<Signing.SignatureLineStore.Entry> SignatureLines() => Signing.SignatureLineStore.All(_sheet).Where(l => _isImage || l.IsPrinted);

        /// <summary>The last row and column of each drawing.</summary>
        private IEnumerable<(int row, int column)> DrawingEnds()
        {
            foreach (var line in SignatureLines())
            {
                yield return (LegacyDrawing.Reach(line.Row, line.RowOffset + (int)(line.Height / 0.75), _sheet.RowPixels, ExcelOperator.MAX_ROW_COUNT).position, LegacyDrawing.Reach(line.Column, line.ColumnOffset + (int)(line.Width / 0.75), _sheet.ColumnPixels, ExcelOperator.MAX_COLUMN).position);
            }
            foreach (var anchor in Anchors())
            {
                if (anchor.GetFirstChild<X.ToMarker>() is { } to)
                {
                    yield return (Int(to.RowId) + (Points(to.RowOffset) > 0 ? 1 : 0), Int(to.ColumnId) + (Points(to.ColumnOffset) > 0 ? 1 : 0));
                    continue;
                }
                int row = 1, column = 1;
                double x = 0, y = 0;
                if (anchor.GetFirstChild<X.FromMarker>() is { } from) (row, column, x, y) = (Int(from.RowId) + 1, Int(from.ColumnId) + 1, Points(from.ColumnOffset), Points(from.RowOffset));
                else if (anchor.GetFirstChild<X.Position>() is { } position) (x, y) = ((position.X?.Value ?? 0) / 12700.0, (position.Y?.Value ?? 0) / 12700.0);
                var extent = anchor.GetFirstChild<X.Extent>();
                x += (extent?.Cx?.Value ?? 0) / 12700.0;
                y += (extent?.Cy?.Value ?? 0) / 12700.0;
                for (; column < ExcelOperator.MAX_COLUMN; column++)
                {
                    var c = _sheet.FindColumn(column);
                    double width = c?.Hidden?.Value == true ? 0 : _rules.ScreenColumnWidth(c?.Width?.Value);
                    if (x <= width) break;
                    x -= width;
                }
                for (; row < ExcelOperator.MAX_ROW_COUNT; row++)
                {
                    var r = _sheet.FindRow(row);
                    double height = r?.Hidden?.Value == true ? 0 : r?.Height?.Value ?? _rules.DefaultRowHeight;
                    if (y <= height) break;
                    y -= height;
                }
                yield return (row, column);
            }
        }

        /// <summary>The place in print of a place on the screen.</summary>
        private static double Map(double position, double[] screen, double[] print)
        {
            int i = Array.BinarySearch(screen, 1, screen.Length - 1, position);
            if (i < 0) i = ~i - 1;
            i = Math.Clamp(i, 1, screen.Length - 2);
            while (i > 1 && screen[i + 1] <= screen[i]) i--;
            double size = screen[i + 1] - screen[i];
            return size > 0 ? print[i] + (print[i + 1] - print[i]) * (position - screen[i]) / size : print[i];
        }

        private List<PlacedDrawing> Drawings()
        {
            if (_drawings != null) return _drawings;
            _drawings = new List<PlacedDrawing>();
            foreach (var anchor in Anchors())
            {
                (double x, double y) At(OpenXmlLeafTextElement? column, OpenXmlLeafTextElement? columnOffset, OpenXmlLeafTextElement? row, OpenXmlLeafTextElement? rowOffset)
                {
                    int c = Math.Clamp(Int(column) + 1, 1, _screenColumns.Length - 2), r = Math.Clamp(Int(row) + 1, 1, _screenRows.Length - 2);
                    // An offset never reaches beyond its cell.
                    return (Math.Min(_screenColumns[c] + Points(columnOffset), _screenColumns[c + 1]), Math.Min(_screenRows[r] + Points(rowOffset), _screenRows[r + 1]));
                }
                double x1 = 0, y1 = 0, x2, y2;
                if (anchor.GetFirstChild<X.FromMarker>() is { } from) (x1, y1) = At(from.ColumnId, from.ColumnOffset, from.RowId, from.RowOffset);
                else if (anchor.GetFirstChild<X.Position>() is { } position) (x1, y1) = ((position.X?.Value ?? 0) / 12700.0, (position.Y?.Value ?? 0) / 12700.0);
                if (anchor.GetFirstChild<X.ToMarker>() is { } to) (x2, y2) = At(to.ColumnId, to.ColumnOffset, to.RowId, to.RowOffset);
                else (x2, y2) = (x1 + (anchor.GetFirstChild<X.Extent>()?.Cx?.Value ?? 0) / 12700.0, y1 + (anchor.GetFirstChild<X.Extent>()?.Cy?.Value ?? 0) / 12700.0);
                double left = Map(x1, _screenColumns, _columns), top = Map(y1, _screenRows, _rows), right = Map(x2, _screenColumns, _columns), bottom = Map(y2, _screenRows, _rows);
                // Only a drawing between two cells follows their size in print.
                if (anchor.GetFirstChild<X.Extent>() is { } size) (right, bottom) = (left + (size.Cx?.Value ?? 0) / 12700.0, top + (size.Cy?.Value ?? 0) / 12700.0);
                foreach (var element in anchor.ChildElements)
                {
                    var content = element is AlternateContent alternate ? alternate.Descendants().FirstOrDefault(e => e is X.Shape or X.Picture or X.GraphicFrame or X.GroupShape or X.ConnectionShape) : element;
                    if (content is X.Shape or X.Picture or X.GraphicFrame or X.GroupShape or X.ConnectionShape)
                    {
                        // The shapes that stand for form controls are always hidden.
                        if (content.Descendants<X.NonVisualDrawingProperties>().FirstOrDefault()?.Hidden?.Value == true && !Controls.ContainsKey(content)) continue;
                        _drawings.Add(new PlacedDrawing(content, left, top, Math.Max(0, right - left), Math.Max(0, bottom - top)));
                    }
                }
            }
            foreach (var line in SignatureLines())
            {
                int c = Math.Clamp(line.Column, 1, _screenColumns.Length - 2), r = Math.Clamp(line.Row, 1, _screenRows.Length - 2);
                double x1 = _screenColumns[c] + line.ColumnOffset * 0.75, y1 = _screenRows[r] + line.RowOffset * 0.75;
                double left = Map(x1, _screenColumns, _columns), top = Map(y1, _screenRows, _rows);
                _drawings.Add(new PlacedDrawing(new X.Picture(), left, top, Map(x1 + line.Width, _screenColumns, _columns) - left, Map(y1 + line.Height, _screenRows, _rows) - top, line.Options));
            }
            if (_sheet.Book.WasSigned && _drawings.Any(d => d.Line != null)) _omit("Signature lines are drawn without their signatures, because those end when the workbook is changed.");
            return _drawings;
        }

        private Dictionary<OpenXmlElement, FormControlStore.Entry>? _controls;

        private Dictionary<OpenXmlElement, FormControlStore.Entry> Controls => _controls ??= _sheet.FormControls.All().ToDictionary(c => (OpenXmlElement)c.Shape);

        private static string NameOf(OpenXmlElement element) => element.Descendants<X.NonVisualDrawingProperties>().FirstOrDefault()?.Name?.Value ?? element.LocalName;

        private void DrawDrawing(PrintPage page, PlacedDrawing drawing, double x, double y, double width, double height)
        {
            if (drawing.Line == null) DrawElement(page, drawing.Element, x, y, width, height);
            else if (_only == null) Signing.SignatureLinePainter.Draw(page, DrawingType, new Signing.SignatureLinePainter.Content(drawing.Line), x, y, width, height);
        }

        private void DrawElement(PrintPage page, OpenXmlElement element, double x, double y, double width, double height)
        {
            if (_only != null && _only != element && !_only.Ancestors().Contains(element) && !element.Ancestors().Contains(_only)) return;
            switch (element)
            {
                case X.GroupShape group:
                {
                    var transform = group.GroupShapeProperties?.TransformGroup;
                    double ox = transform?.ChildOffset?.X?.Value ?? 0, oy = transform?.ChildOffset?.Y?.Value ?? 0, cx = transform?.ChildExtents?.Cx?.Value ?? 0, cy = transform?.ChildExtents?.Cy?.Value ?? 0;
                    if (cx <= 0 || cy <= 0) return;
                    double angle = (transform?.Rotation?.Value ?? 0) / 60000.0;
                    if (angle != 0) page.Turn(angle, x + width / 2, y + height / 2);
                    foreach (var child in group.ChildElements)
                    {
                        A.Offset? offset;
                        A.Extents? extents;
                        if (child is X.GroupShape inner) (offset, extents) = (inner.GroupShapeProperties?.TransformGroup?.Offset, inner.GroupShapeProperties?.TransformGroup?.Extents);
                        else if (child is X.GraphicFrame frame) (offset, extents) = (frame.Transform?.Offset, frame.Transform?.Extents);
                        else if (child.GetFirstChild<X.ShapeProperties>()?.Transform2D is { } t) (offset, extents) = (t.Offset, t.Extents);
                        else continue;
                        DrawElement(page, child, x + ((offset?.X?.Value ?? 0) - ox) / cx * width, y + ((offset?.Y?.Value ?? 0) - oy) / cy * height, (extents?.Cx?.Value ?? 0) / cx * width, (extents?.Cy?.Value ?? 0) / cy * height);
                    }
                    if (angle != 0) page.Unclip();
                    return;
                }
                case X.GraphicFrame frame:
                    DrawFrame(page, frame, x, y, width, height);
                    return;
                case X.Picture picture:
                    WithTransform(page, picture.ShapeProperties?.Transform2D, ref x, ref y, ref width, ref height, () => DrawPicture(page, picture, x, y, width, height));
                    return;
                case X.Shape control when Controls.TryGetValue(control, out var entry):
                    if (_isImage || entry.Look.Get("print") is not ("0" or "false")) DrawControl(page, entry, x, y, width, height);
                    return;
                case X.Shape shape:
                    WithTransform(page, shape.ShapeProperties?.Transform2D, ref x, ref y, ref width, ref height, () => DrawShape(page, shape, x, y, width, height));
                    return;
                case X.ConnectionShape line:
                    DrawConnection(page, line, x, y, width, height);
                    return;
            }
        }

        /// <summary>Draw something turned. For steep angles the frame in the sheet is that of the turned shape.</summary>
        private static void WithTransform(PrintPage page, A.Transform2D? transform, ref double x, ref double y, ref double width, ref double height, Action draw)
        {
            double angle = (transform?.Rotation?.Value ?? 0) / 60000.0 % 360;
            if (angle < 0) angle += 360;
            if (angle % 180 is >= 45 and < 135)
            {
                (x, y) = (x + (width - height) / 2, y + (height - width) / 2);
                (width, height) = (height, width);
            }
            if (angle != 0) page.Turn(angle, x + width / 2, y + height / 2);
            draw();
            if (angle != 0) page.Unclip();
        }

        #region colors

        /// <summary>The color of a drawing, or null when it is fully transparent.</summary>
        internal Color? ColorOf(OpenXmlElement? parent, Color? placeholder = null)
        {
            var element = parent?.ChildElements.FirstOrDefault(e => e is A.RgbColorModelHex or A.SchemeColor or A.SystemColor or A.PresetColor or A.RgbColorModelPercentage);
            Color? result = element switch
            {
                A.RgbColorModelHex rgb => StyleStore.Parse(rgb.Val?.Value ?? "000000"),
                A.SystemColor system => StyleStore.Parse(system.LastColor?.Value ?? "000000"),
                A.SchemeColor scheme => Scheme(scheme.Val?.InnerText, placeholder),
                A.PresetColor preset => Color.FromName(preset.Val?.InnerText ?? "black") is { IsKnownColor: true } c ? Color.FromArgb(c.R, c.G, c.B) : Color.Black,
                _ => null,
            };
            if (result is not { } color) return null;
            foreach (var change in element!.ChildElements)
            {
                double value = double.TryParse(change.GetAttributes().FirstOrDefault(a => a.LocalName == "val").Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v / 100000 : 1;
                switch (change.LocalName)
                {
                    case "alpha":
                        if (value <= 0.001) return null;
                        // Transparency is mixed with white, the usual background.
                        color = Mix(color, Color.White, 1 - value);
                        break;
                    case "shade": color = Color.FromArgb((int)(color.R * Math.Pow(value, 0.45)), (int)(color.G * Math.Pow(value, 0.45)), (int)(color.B * Math.Pow(value, 0.45))); break;
                    case "tint": color = Mix(color, Color.White, 1 - value); break;
                    case "lumMod": color = StyleStore.Tint(color, value - 1); break;
                    case "lumOff": color = StyleStore.Lighten(color, value); break;
                }
            }
            return color;
        }

        internal static Color Mix(Color a, Color b, double share) => Color.FromArgb((int)Math.Round(a.R + (b.R - a.R) * share), (int)Math.Round(a.G + (b.G - a.G) * share), (int)Math.Round(a.B + (b.B - a.B) * share));

        private Color? Scheme(string? name, Color? placeholder)
        {
            if (name == "phClr") return placeholder;
            int index = name switch { "bg1" or "lt1" => 0, "tx1" or "dk1" => 1, "bg2" or "lt2" => 2, "tx2" or "dk2" => 3, "hlink" => 10, "folHlink" => 11, _ => name?.StartsWith("accent") == true && int.TryParse(name[6..], out int n) ? n + 3 : 1 };
            return _sheet.Book.Styles.Theme.ElementAtOrDefault(index);
        }

        /// <summary>The colors of a filling from top to bottom; one for a plain filling, none for no filling.</summary>
        internal (List<(double at, Color color)> stops, double angle)? FillOf(OpenXmlElement? properties, OpenXmlElement? reference = null)
        {
            foreach (var child in properties?.ChildElements ?? Enumerable.Empty<OpenXmlElement>())
            {
                switch (child)
                {
                    case A.NoFill: return null;
                    case A.SolidFill: return ColorOf(child) is { } c ? ([(0, c)], 0) : null;
                    case A.GradientFill gradient:
                        var stops = gradient.GradientStopList?.Elements<A.GradientStop>().Select(s => ((s.Position?.Value ?? 0) / 100000.0, ColorOf(s) ?? Color.White)).OrderBy(s => s.Item1).ToList();
                        return stops is { Count: > 0 } ? (stops, (gradient.GetFirstChild<A.LinearGradientFill>()?.Angle?.Value ?? 5400000) / 60000.0) : null;
                    case A.PatternFill pattern: return ColorOf(pattern.ForegroundColor) is { } front ? ([(0, Mix(front, ColorOf(pattern.BackgroundColor) ?? Color.White, 0.5))], 0) : null;
                    case A.BlipFill: _omit("A shape filled with a picture is drawn without the filling."); return null;
                }
            }
            if (reference?.GetAttributes().FirstOrDefault(a => a.LocalName == "idx").Value is { } index && index != "0" && ColorOf(reference) is { } color) return ([(0, color)], 0);
            return null;
        }

        internal (Color color, double width, double[]? dashes)? LineOf(A.Outline? outline, OpenXmlElement? reference = null)
        {
            if (outline?.GetFirstChild<A.NoFill>() != null) return null;
            Color? color = outline?.GetFirstChild<A.SolidFill>() is { } solid ? ColorOf(solid) : outline?.GetFirstChild<A.GradientFill>()?.Descendants<A.GradientStop>().FirstOrDefault() is { } stop ? ColorOf(stop) : null;
            if (color == null)
            {
                if (reference?.GetAttributes().FirstOrDefault(a => a.LocalName == "idx").Value is not { } index || index == "0") return null;
                color = ColorOf(reference);
            }
            if (color is not { } c) return null;
            // The width of a style comes from the theme.
            int style = int.TryParse(reference?.GetAttributes().FirstOrDefault(a => a.LocalName == "idx").Value, out int n) ? n : 0;
            var themed = _sheet.Book.Part.ThemePart?.Theme?.ThemeElements?.FormatScheme?.LineStyleList?.Elements<A.Outline>().ElementAtOrDefault(style - 1);
            double width = (outline?.Width?.Value ?? themed?.Width?.Value ?? 9525) / 12700.0;
            double[]? dashes = outline?.GetFirstChild<A.PresetDash>()?.Val?.InnerText switch
            {
                "dot" or "sysDot" => [1, 1], "dash" => [4, 3], "sysDash" => [3, 1], "lgDash" => [8, 3], "dashDot" => [4, 3, 1, 3], "sysDashDot" => [3, 1, 1, 1], "lgDashDot" => [8, 3, 1, 3], "lgDashDotDot" or "sysDashDotDot" => [8, 3, 1, 3, 1, 3], _ => null,
            };
            return (c, width, dashes?.Select(d => d * width).ToArray());
        }

        /// <summary>Fill an outline. A gradient is drawn in narrow bands.</summary>
        internal void Paint(PrintPage page, Outline outline, (List<(double at, Color color)> stops, double angle)? fill, (Color color, double width, double[]? dashes)? line, double x, double y, double width, double height)
        {
            Color Tone(Color c) => _isMonochrome ? Color.White : c;
            if (fill is { stops.Count: 1 } plain) page.Items.Add(new PathItem(outline, Tone(plain.stops[0].color), null, 0, null));
            else if (fill != null && _isMonochrome) page.Items.Add(new PathItem(outline, Color.White, null, 0, null));
            else if (fill is { } gradient)
            {
                bool isAcross = gradient.angle % 180 is < 45 or > 135, isReversed = gradient.angle is > 135 and < 315;
                const int bands = 64;
                var polygon = Flatten(outline);
                var item = new GradientItem(outline, gradient.stops, isAcross && isReversed ? x + width : x, !isAcross && isReversed ? y + height : y, isAcross && !isReversed ? x + width : x, !isAcross && !isReversed ? y + height : y, [new PathItem(outline, gradient.stops[0].color, null, 0, null)]);
                page.Items.Add(item);
                for (int i = 0; i < bands; i++)
                {
                    double share = (i + 0.5) / bands;
                    if (isReversed) share = 1 - share;
                    var band = isAcross ? Slice(polygon, x + width * i / bands, x + width * (i + 1.05) / bands, true) : Slice(polygon, y + height * i / bands, y + height * (i + 1.05) / bands, false);
                    if (band.Count > 2) item.Bands.Add(new PathItem(Outline.Polygon(band.ToArray()), item.ColorAt(share), null, 0, null));
                }
            }
            if (line is { } l) page.Items.Add(new PathItem(outline, null, Shade(l.color), l.width * _scale, l.dashes?.Select(d => d * _scale).ToArray()));
        }

        private static List<(double x, double y)> Flatten(Outline outline)
        {
            var result = new List<(double x, double y)>();
            foreach (var s in outline.Steps)
            {
                if (s.Kind == 'Z') break;
                if (s.Kind != 'C') { result.Add((s.X, s.Y)); continue; }
                var (x0, y0) = result[^1];
                for (int i = 1; i <= 8; i++)
                {
                    double t = i / 8.0, u = 1 - t;
                    result.Add((u * u * u * x0 + 3 * u * u * t * s.X1 + 3 * u * t * t * s.X2 + t * t * t * s.X, u * u * u * y0 + 3 * u * u * t * s.Y1 + 3 * u * t * t * s.Y2 + t * t * t * s.Y));
                }
            }
            return result;
        }

        /// <summary>The part of a polygon between two parallel lines.</summary>
        private static List<(double x, double y)> Slice(List<(double x, double y)> polygon, double from, double to, bool isAcross)
        {
            List<(double x, double y)> Cut(List<(double x, double y)> points, double limit, int side)
            {
                var result = new List<(double x, double y)>();
                double Of((double x, double y) p) => ((isAcross ? p.x : p.y) - limit) * side;
                for (int i = 0; i < points.Count; i++)
                {
                    var (a, b) = (points[i], points[(i + 1) % points.Count]);
                    double da = Of(a), db = Of(b);
                    if (da >= 0) result.Add(a);
                    if (da >= 0 != db >= 0) result.Add((a.x + (b.x - a.x) * da / (da - db), a.y + (b.y - a.y) * da / (da - db)));
                }
                return result;
            }
            return Cut(Cut(polygon, from, 1), to, -1);
        }

        #endregion

        #region pictures

        private void DrawPicture(PrintPage page, X.Picture picture, double x, double y, double width, double height)
        {
            var id = picture.BlipFill?.Blip?.Embed?.Value;
            if (id == null) { _omit($"The linked picture '{NameOf(picture)}' is not printed."); return; }
            if (!_pictures.TryGetValue(id, out var bitmap))
            {
                try
                {
                    using var stream = _sheet.Part.DrawingsPart!.GetPartById(id).GetStream();
                    using var copy = new MemoryStream();
                    stream.CopyTo(copy);
                    bitmap = Bitmap.Read(copy.ToArray());
                }
                catch (NotSupportedException e) { _omit($"The picture '{NameOf(picture)}' is not printed: {e.Message}"); }
                _pictures[id] = bitmap;
            }
            if (bitmap == null) return;
            var cut = picture.BlipFill!.SourceRectangle;
            var transform = picture.ShapeProperties?.Transform2D;
            if (transform?.HorizontalFlip?.Value == true || transform?.VerticalFlip?.Value == true) _omit($"The picture '{NameOf(picture)}' is drawn without being mirrored.");
            page.Items.Add(new ImageItem(bitmap, x, y, width, height, (cut?.Left?.Value ?? 0) / 100000.0, (cut?.Top?.Value ?? 0) / 100000.0, (cut?.Right?.Value ?? 0) / 100000.0, (cut?.Bottom?.Value ?? 0) / 100000.0));
            if (LineOf(picture.ShapeProperties?.GetFirstChild<A.Outline>()) is { } line) Paint(page, Outline.Rectangle(x, y, width, height), null, line, x, y, width, height);
        }

        #endregion

        #region shapes

        private void DrawConnection(PrintPage page, X.ConnectionShape shape, double x, double y, double width, double height)
        {
            var properties = shape.ShapeProperties;
            var transform = properties?.Transform2D;
            bool flipX = transform?.HorizontalFlip?.Value == true, flipY = transform?.VerticalFlip?.Value == true;
            var outline = properties?.GetFirstChild<A.Outline>();
            if (LineOf(outline, shape.ShapeStyle?.LineReference) is not { } line) return;
            var type = properties?.GetFirstChild<A.PresetGeometry>()?.Preset?.InnerText ?? "line";
            (double x, double y) P(double a, double b) => (x + width * (flipX ? 1 - a : a), y + height * (flipY ? 1 - b : b));
            List<(double x, double y)> points = type.StartsWith("bentConnector") ? [P(0, 0), P(0.5, 0), P(0.5, 1), P(1, 1)] : [P(0, 0), P(1, 1)];
            if (type.StartsWith("bentConnector2")) points = [P(0, 0), P(1, 0), P(1, 1)];
            if (type.StartsWith("curved")) _omit($"The curved line '{NameOf(shape)}' is drawn straight.");
            double angle = (transform?.Rotation?.Value ?? 0) / 60000.0;
            if (angle != 0) page.Turn(angle, x + width / 2, y + height / 2);
            DrawLine(page, points, line, outline);
            if (angle != 0) page.Unclip();
        }

        private void DrawLine(PrintPage page, List<(double x, double y)> points, (Color color, double width, double[]? dashes) line, A.Outline? outline)
        {
            var path = new Outline().Move(points[0].x, points[0].y);
            foreach (var (px, py) in points.Skip(1)) path.Line(px, py);
            page.Items.Add(new PathItem(path, null, Shade(line.color), line.width * _scale, line.dashes?.Select(d => d * _scale).ToArray()));
            void Head(OpenXmlElement? end, (double x, double y) tip, (double x, double y) from)
            {
                if (end?.GetAttributes().FirstOrDefault(a => a.LocalName == "type").Value is not { } kind || kind == "none") return;
                double size = Math.Max(2, line.width) * 3 * _scale, length = Math.Max(0.001, Math.Sqrt(Math.Pow(tip.x - from.x, 2) + Math.Pow(tip.y - from.y, 2)));
                double dx = (tip.x - from.x) / length * size, dy = (tip.y - from.y) / length * size;
                if (kind == "oval") page.Items.Add(new PathItem(Outline.Ellipse(tip.x - size / 2, tip.y - size / 2, size, size), Shade(line.color), null, 0, null));
                else page.Items.Add(new PathItem(Outline.Polygon(tip, (tip.x - dx - dy / 2, tip.y - dy + dx / 2), (tip.x - dx + dy / 2, tip.y - dy - dx / 2)), Shade(line.color), null, 0, null));
            }
            Head(outline?.GetFirstChild<A.HeadEnd>(), points[0], points[1]);
            Head(outline?.GetFirstChild<A.TailEnd>(), points[^1], points[^2]);
        }

        private void DrawShape(PrintPage page, X.Shape shape, double x, double y, double width, double height)
        {
            var properties = shape.ShapeProperties;
            var preset = properties?.GetFirstChild<A.PresetGeometry>();
            var type = preset?.Preset?.InnerText ?? "rect";
            var transform = properties?.Transform2D;
            bool flipX = transform?.HorizontalFlip?.Value == true, flipY = transform?.VerticalFlip?.Value == true;
            var line = LineOf(properties?.GetFirstChild<A.Outline>(), shape.ShapeStyle?.LineReference);
            if (type is "line" or "straightConnector1")
            {
                if (line is { } l) DrawLine(page, [(flipX ? x + width : x, flipY ? y + height : y), (flipX ? x : x + width, flipY ? y : y + height)], l, properties?.GetFirstChild<A.Outline>());
                return;
            }
            double Adjust(string name, double fallback)
            {
                var formula = preset?.AdjustValueList?.Elements<A.ShapeGuide>().FirstOrDefault(g => g.Name?.Value == name)?.Formula?.Value;
                return formula?.StartsWith("val ") == true && double.TryParse(formula[4..], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v / 100000 : fallback;
            }
            var custom = properties?.GetFirstChild<A.CustomGeometry>();
            var outlines = custom != null ? Custom(custom, x, y, width, height) : ShapeOutlines.Of(type, x, y, width, height, Adjust);
            if (outlines == null)
            {
                _omit($"The shape '{NameOf(shape)}' ({type}) is drawn as a rectangle.");
                outlines = [Outline.Rectangle(x, y, width, height)];
            }
            if (flipX || flipY) foreach (var o in outlines) Flip(o, flipX ? 2 * x + width : null, flipY ? 2 * y + height : null);
            var fill = FillOf(properties, shape.ShapeStyle?.FillReference);
            for (int i = 0; i < outlines.Count; i++) Paint(page, outlines[i], i == 0 || custom != null ? fill : type is "can" && fill is { } body2 ? (body2.stops.Select(s => (s.at, Mix(s.color, Color.White, 0.4))).ToList(), body2.angle) : null, line, x, y, width, height);
            if (shape.TextBody is { } body) DrawTextBody(page, body, ColorOf(shape.ShapeStyle?.FontReference) ?? Color.Black, type, x, y, width, height);
        }

        private static void Flip(Outline outline, double? x, double? y)
        {
            for (int i = 0; i < outline.Steps.Count; i++)
            {
                var s = outline.Steps[i];
                if (x is { } mx) s = s with { X = mx - s.X, X1 = mx - s.X1, X2 = mx - s.X2 };
                if (y is { } my) s = s with { Y = my - s.Y, Y1 = my - s.Y1, Y2 = my - s.Y2 };
                outline.Steps[i] = s;
            }
        }

        private static List<Outline>? Custom(A.CustomGeometry geometry, double x, double y, double width, double height)
        {
            var result = new List<Outline>();
            foreach (var path in geometry.PathList?.Elements<A.Path>() ?? [])
            {
                double w = path.Width?.Value ?? 0, h = path.Height?.Value ?? 0;
                if (w <= 0 || h <= 0) return null;
                var outline = new Outline();
                foreach (var step in path.ChildElements)
                {
                    var points = step.Descendants<A.Point>().Select(p => (double.TryParse(p.X?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double px) ? x + px / w * width : double.NaN, double.TryParse(p.Y?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double py) ? y + py / h * height : double.NaN)).ToList();
                    if (points.Any(p => double.IsNaN(p.Item1) || double.IsNaN(p.Item2))) return null;
                    if (step is A.MoveTo && points.Count == 1) outline.Move(points[0].Item1, points[0].Item2);
                    else if (step is A.LineTo && points.Count == 1) outline.Line(points[0].Item1, points[0].Item2);
                    else if (step is A.CubicBezierCurveTo && points.Count == 3) outline.Curve(points[0].Item1, points[0].Item2, points[1].Item1, points[1].Item2, points[2].Item1, points[2].Item2);
                    else if (step is A.CloseShapePath) outline.Close();
                    else return null;
                }
                if (outline.Steps.Count > 0) result.Add(outline);
            }
            return result.Count > 0 ? result : null;
        }

        private void DrawTextBody(PrintPage page, X.TextBody body, Color defaultColor, string type, double x, double y, double width, double height)
        {
            var properties = body.BodyProperties;
            double Inset(Int32Value? value, double fallback) => (value?.Value / 12700.0 ?? fallback) * _scale;
            var (l, t, r, b) = ShapeOutlines.TextArea(type, width, height);
            double left = x + width * l + Inset(properties?.LeftInset, 7.2), top = y + height * t + Inset(properties?.TopInset, 3.6), right = x + width * r - Inset(properties?.RightInset, 7.2), bottom = y + height * b - Inset(properties?.BottomInset, 3.6);
            var vertical = properties?.Vertical?.InnerText ?? "horz";
            bool isTurned = vertical is "vert" or "vert270", isStacked = vertical is "eaVert" or "wordArtVert" or "mongolianVert" or "wordArtVertRtl";
            if (isTurned)
            {
                double cx = (left + right) / 2, cy = (top + bottom) / 2, w = bottom - top, h = right - left;
                page.Turn(vertical == "vert" ? 90 : 270, cx, cy);
                (left, right, top, bottom) = (cx - w / 2, cx + w / 2, cy - h / 2, cy + h / 2);
            }
            bool isWrapped = properties?.Wrap?.InnerText != "none";
            double shrink = (properties?.GetFirstChild<A.NormalAutoFit>()?.FontScale?.Value ?? 100000) / 100000.0;
            var lines = new List<(TextLine line, string align)>();
            foreach (var paragraph in body.Elements<A.Paragraph>())
            {
                var texts = new List<StyledText>();
                TextFormat FormatOf(OpenXmlElement? run)
                {
                    var p = run as A.TextCharacterPropertiesType;
                    var fallback = paragraph.ParagraphProperties?.GetFirstChild<A.DefaultRunProperties>();
                    return new TextFormat("", (p?.FontSize?.Value ?? fallback?.FontSize?.Value ?? 1100) / 100.0 * shrink, p?.Bold?.Value == true, p?.Italic?.Value == true, Shade(ColorOf(p?.GetFirstChild<A.SolidFill>()) ?? defaultColor),
                        p?.Underline?.InnerText switch { null or "none" => UnderlineStyle.None, "dbl" => UnderlineStyle.Double, _ => UnderlineStyle.Single }, p?.Strike?.InnerText is "sngStrike" or "dblStrike", p?.Baseline?.Value switch { > 0 => FontPosition.Superscript, < 0 => FontPosition.Subscript, _ => FontPosition.Normal });
                }
                void Add(string text, OpenXmlElement? run) => texts.AddRange(Split(text, run?.GetFirstChild<A.LatinFont>()?.Typeface?.Value ?? "+mn-lt", run?.GetFirstChild<A.EastAsianFont>()?.Typeface?.Value ?? "+mn-ea", FormatOf(run)));
                foreach (var child in paragraph.ChildElements)
                {
                    if (child is A.Run run) Add(run.Text?.Text ?? "", run.RunProperties);
                    else if (child is A.Field field) Add(field.Text?.Text ?? "", field.RunProperties);
                    else if (child is A.Break) Add("\n", null);
                }
                if (texts.Count == 0) Add("", paragraph.GetFirstChild<A.EndParagraphRunProperties>());
                var align = paragraph.ParagraphProperties?.Alignment?.InnerText ?? "l";
                foreach (var line in DrawingType.Lines(texts, isStacked ? null : isWrapped ? Math.Max(1, right - left) : null)) lines.Add((line, align));
            }
            var anchor = properties?.Anchor?.InnerText ?? "t";
            if (isStacked)
            {
                // Lines run from the right to the left.
                double at = anchor switch { "ctr" => (left + right + lines.Sum(l => l.line.Height)) / 2, "b" => left + lines.Sum(l => l.line.Height), _ => right };
                foreach (var (line, align) in lines)
                {
                    double length = line.Glyphs.Sum(g => g.Size), ty = align switch { "ctr" => (top + bottom - length) / 2, "r" => bottom - length, _ => top };
                    foreach (var g in line.Glyphs)
                    {
                        page.Items.Add(new TextItem(g.Font, g.Size, at - line.Height / 2 - g.Width / 2, ty + g.Size * 0.88, 0, [g.Id], [g.Width], [g.Character], g.Format.Color));
                        ty += g.Size;
                    }
                    at -= line.Height;
                }
                return;
            }
            double total = lines.Sum(l => l.line.Height), position = anchor switch { "ctr" => (top + bottom - total) / 2, "b" => bottom - total, _ => top };
            foreach (var (line, align) in lines)
            {
                double lx = align switch { "ctr" => (left + right - line.Width) / 2, "r" => right - line.Width, _ => left };
                DrawingType.Draw(page, line, lx, position + line.Above, 0, align is "just" or "dist" && line.IsBroken ? right - left : 0);
                position += line.Height;
            }
            if (isTurned) page.Unclip();
        }

        #endregion

        private void DrawFrame(PrintPage page, X.GraphicFrame frame, double x, double y, double width, double height)
        {
            var (view, line) = (SlicerStore.View(_sheet, frame), TimelineStore.View(_sheet, frame));
            if (view != null || line != null)
            {
                // LibreOffice knows neither and shows what the file offers instead.
                if (!IsLibreOffice && view != null) DrawSlicer(page, new Slicer(_sheet, frame, view), x, y, width, height);
                else if (!IsLibreOffice) DrawTimeline(page, new Timeline(_sheet, frame, line!), x, y, width, height);
                else if (frame.Ancestors<AlternateContent>().FirstOrDefault()?.Descendants<AlternateContentFallback>().FirstOrDefault()?.GetFirstChild<X.Shape>() is { } shape) DrawShape(page, shape, x, y, width, height);
                return;
            }
            var id = ModernChart.References(frame).Select(ModernChart.RelationOf).FirstOrDefault(r => r != null);
            var part = id == null ? null : _sheet.Part.DrawingsPart!.GetPartById(id);
            if (part is not ChartPart && !(part is ExtendedChartPart { ChartSpace: { } space } && ChartPainter.CanDraw(space))) { _omit($"The drawing '{NameOf(frame)}' is of a kind that is not printed."); return; }
            new ChartPainter(this, page, part!, x, y, width, height, _scale, NameOf(frame)).Draw();
        }

        private (string latin, string eastAsian)? _minor, _major;

        /// <summary>Western and East Asian characters of a drawing have fonts of their own, often those of the theme ("+mn-lt").</summary>
        internal List<StyledText> Split(string text, string? latin, string? eastAsian, TextFormat format)
        {
            (string, string) Fonts(A.FontCollectionType? fonts)
            {
                var western = fonts?.GetFirstChild<A.LatinFont>()?.Typeface?.Value;
                var eastern = fonts?.GetFirstChild<A.EastAsianFont>()?.Typeface?.Value;
                if (string.IsNullOrEmpty(eastern)) eastern = fonts?.Elements<A.SupplementalFont>().FirstOrDefault(f => f.Script?.Value == "Jpan")?.Typeface?.Value;
                // LibreOffice knows only what the theme says itself, and otherwise uses fonts of its own.
                if (IsLibreOffice) return (string.IsNullOrEmpty(western) ? "Arial" : western, fonts?.GetFirstChild<A.EastAsianFont>()?.Typeface?.Value is { Length: > 0 } own ? own : _rules.Fallbacks[0]);
                return (string.IsNullOrEmpty(western) ? _normal.Family : western, !string.IsNullOrEmpty(eastern) ? eastern : fonts == null ? "Yu Gothic" : _normal.Family);
            }
            var scheme = _sheet.Book.Part.ThemePart?.Theme?.ThemeElements?.FontScheme;
            _minor ??= Fonts(scheme?.MinorFont);
            _major ??= Fonts(scheme?.MajorFont);
            string Name(string? name, bool isEastern)
            {
                if (!string.IsNullOrEmpty(name) && name[0] != '+') return name;
                var (western, eastern) = name?.StartsWith("+mj") == true ? _major.Value : _minor.Value;
                return isEastern && name?.EndsWith("-lt") != true ? eastern : western;
            }
            TextFormat first = format with { Family = Name(latin, false) }, second = format with { Family = Name(eastAsian, true) };
            var result = new List<StyledText>();
            int start = 0;
            static bool IsEastern(char c) => c >= 0x2E80 || c is >= '\u2010' and <= '\u27BF';
            for (int i = 1; i <= text.Length; i++)
            {
                if (i < text.Length && (IsEastern(text[i]) == IsEastern(text[start]) || text[i] is ' ' or '\n')) continue;
                result.Add(new StyledText(text[start..i], IsEastern(text[start]) ? second : first));
                start = i;
            }
            if (result.Count == 0) result.Add(new StyledText("", first));
            return result;
        }

        internal Typesetter Type => DrawingType;
        internal bool IsLibreOffice => _rules is LibreOfficeRules;
        internal string NormalFamily => _normal.Family;
        internal bool IsMonochrome => _isMonochrome;
        internal void Omit(string text) => _omit(text);
        internal SheetContext Sheet => _sheet;
        internal Calculator Calculator => _calculator;
    }
}
