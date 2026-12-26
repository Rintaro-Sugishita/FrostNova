using System.Drawing;
using A = DocumentFormat.OpenXml.Drawing;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    internal sealed partial class SheetPrinter
    {
        private static readonly Color ControlFace = Color.FromArgb(0xF0, 0xF0, 0xF0), ControlThumb = Color.FromArgb(0xCD, 0xCD, 0xCD), ControlEdge = Color.FromArgb(0x64, 0x64, 0x64), ControlMixed = Color.FromArgb(0x80, 0x80, 0x80);

        /// <summary>
        /// Draw a form control as Excel prints it on a display without magnification. Excel prints scroll bars as plain gray
        /// areas; here they look as on the screen.
        /// </summary>
        private void DrawControl(PrintPage page, FormControlStore.Entry control, double x, double y, double width, double height)
        {
            if (width <= 0 || height <= 0) return;
            double unit = 0.75 * _scale;
            Color Tint(Color color) => _isMonochrome ? Color.White : color;
            void Box(double left, double top, double wide, double high, Color fill, Color? edge = null)
                => page.Items.Add(new PathItem(Outline.Rectangle(left, top, wide, high), fill, edge is { } e ? Shade(e) : null, unit / 2, null));
            void Arrow(double cx, double cy, double size, int dx, int dy)
            {
                double w = size / 2, h = size * 0.285;
                page.Items.Add(new PathItem(dy != 0 ? Outline.Polygon((cx - w, cy - h * dy), (cx + w, cy - h * dy), (cx, cy + h * dy)) : Outline.Polygon((cx - h * dx, cy - w), (cx - h * dx, cy + w), (cx + h * dx, cy)), Color.Black, null, 0, null));
            }
            var body = control.Shape.TextBody;
            var state = _sheet.FormControls.StateOf(control);
            page.Clip(x - unit, y - unit, x + width + unit, y + height + unit);
            switch (control.Type)
            {
                case FormControlType.Button:
                    double corner = Math.Min(4 * unit, height / 4);
                    page.Items.Add(new PathItem(Outline.RoundRectangle(x + unit / 2, y + unit / 2, Math.Max(0, width - unit), Math.Max(0, height - unit), corner, corner), Color.White, Shade(ControlMixed), unit / 2, null));
                    if (body != null) DrawTextBody(page, body, Color.Black, "rect", x, y, width, height);
                    break;
                case FormControlType.Label:
                    if (body != null) DrawTextBody(page, body, Color.Black, "rect", x, y, width, height);
                    break;
                case FormControlType.GroupBox:
                    double title = control.Text.Length == 0 || body == null ? 0 : DrawingType.WidthOf(control.Text, new TextFormat("Meiryo UI", (body.Descendants<A.Run>().FirstOrDefault()?.RunProperties?.FontSize?.Value ?? 900) / 100.0, false, false, Color.Black));
                    double from = x + 5.8 * _scale, to = title > 0 ? Math.Min(x + width, x + 11.3 * _scale + title + 3.5 * _scale) : from, line = 1.5 * unit;
                    page.Line(x, y, from, y, line, Color.Black);
                    page.Line(to, y, x + width, y, line, Color.Black);
                    page.Items.Add(new PathItem(new Outline().Move(x, y).Line(x, y + height).Line(x + width, y + height).Line(x + width, y), null, Color.Black, line, null));
                    if (body != null) DrawTextBody(page, body, Color.Black, "rect", x + 7.7 * _scale, y - 4.4 * _scale, Math.Max(0, width - 7.7 * _scale), height);
                    break;
                case FormControlType.CheckBox:
                case FormControlType.OptionButton:
                    double side = 10 * unit, bx = x + 1.5 * unit, by = y + (height - side) / 2, half = side / 2;
                    bool isRound = control.Type == FormControlType.OptionButton;
                    page.Items.Add(new PathItem(isRound ? Outline.Ellipse(bx, by, side, side) : Outline.Rectangle(bx, by, side, side), state is CheckState.Mixed ? ControlMixed : Color.White, Color.Black, unit, null));
                    if (state is CheckState.Checked && isRound) page.Items.Add(new PathItem(Outline.Ellipse(bx + side / 4, by + side / 4, half, half), Color.Black, null, 0, null));
                    else if (state is CheckState.Checked) page.Items.Add(new PathItem(new Outline().Move(bx + side * 0.24, by + side * 0.5).Line(bx + side * 0.43, by + side * 0.7).Line(bx + side * 0.77, by + side * 0.27), null, Color.Black, 1.6 * unit, null));
                    if (body != null) DrawTextBody(page, body, Color.Black, "rect", x + 7.7 * _scale, y, Math.Max(0, width - 7.7 * _scale), height);
                    break;
                case FormControlType.DropDown:
                    Box(x, y, width, height, Color.White, ControlEdge);
                    double button = Math.Min(height, width / 2);
                    Box(x + width - button, y + unit / 2, button - unit / 2, height - unit, Tint(ControlFace));
                    Arrow(x + width - button / 2, y + height / 2, Math.Min(button / 2, 10.3 * _scale), 0, 1);
                    var items = _sheet.FormControls.ItemsOf(control);
                    if (state is int chosen && chosen > 0 && chosen <= items.Count) Item(items[chosen - 1], y + (height - 12 * _scale) / 2, width - button);
                    break;
                case FormControlType.ListBox:
                    DrawList();
                    break;
                case FormControlType.ScrollBar:
                    DrawBar(control["horiz"] is "1" or "true", x, y, width, height, state as int? ?? 0, FormControlStore.IntOf(control, "min", 0), FormControlStore.IntOf(control, "max", 100), FormControlStore.IntOf(control, "page", 10));
                    break;
                case FormControlType.Spinner:
                    Box(x, y, width, height, Tint(ControlFace), ControlEdge);
                    page.Line(x, y + height / 2, x + width, y + height / 2, unit / 2, Shade(ControlEdge));
                    double tip = Math.Min(width, height / 2) / 2;
                    Arrow(x + width / 2, y + height / 4, tip, 0, -1);
                    Arrow(x + width / 2, y + height * 3 / 4, tip, 0, 1);
                    break;
            }
            page.Unclip();

            void Item(string text, double top, double room)
            {
                var written = DrawingType.Lines(Split(text.ReplaceLineEndings(" "), "Meiryo UI", "Meiryo UI", new TextFormat("", 9, false, false, Color.Black)))[0];
                page.Clip(x, y, x + room, y + height);
                DrawingType.Draw(page, written, x + 1.7 * _scale, top + (12 * _scale - written.Height) / 2 + written.Above);
                page.Unclip();
            }

            void DrawBar(bool isHorizontal, double left, double top, double wide, double high, int value, int least, int most, int step)
            {
                Box(left, top, wide, high, Tint(ControlFace), ControlEdge);
                double length = isHorizontal ? wide : high, thick = isHorizontal ? high : wide, end = Math.Min(thick, length / 2);
                if (isHorizontal) { Arrow(left + end / 2, top + high / 2, end / 2, -1, 0); Arrow(left + wide - end / 2, top + high / 2, end / 2, 1, 0); }
                else { Arrow(left + wide / 2, top + end / 2, end / 2, 0, -1); Arrow(left + wide / 2, top + high - end / 2, end / 2, 0, 1); }
                double track = length - 2 * end;
                if (most <= least || track < 4 * unit) return;
                double thumb = Math.Clamp(track * step / (most - least + (double)step), Math.Min(track, 8 * unit), track), at = end + (track - thumb) * (value - least) / (most - least);
                if (isHorizontal) Box(left + at, top + unit / 2, thumb, high - unit, ControlThumb); else Box(left + unit / 2, top + at, wide - unit, thumb, ControlThumb);
            }

            void DrawList()
            {
                Box(x, y, width, height, Color.White, ControlEdge);
                var texts = _sheet.FormControls.ItemsOf(control);
                double row = 12 * _scale, bar = Math.Min(12 * _scale, width / 2);
                int visible = Math.Max(1, (int)Math.Round(height / row)), first = Math.Clamp(FormControlStore.IntOf(control, "val", 0), 0, Math.Max(0, texts.Count - visible));
                var marked = FormControlStore.IsMultiple(control) ? (control["multiSel"] ?? "").Split(',').Select(t => int.TryParse(t, out int n) ? n : 0).ToHashSet() : [state as int? ?? 0];
                for (int i = first; i < Math.Min(texts.Count, first + visible); i++)
                {
                    double at = y + (i - first) * row;
                    Item(texts[i], at, width - bar);
                    // In print Excel frames what is highlighted on the screen.
                    if (marked.Contains(i + 1)) page.Items.Add(new PathItem(Outline.Rectangle(x + unit / 2, at + unit / 2, width - bar - unit, row - unit), null, Color.Black, 1.3 * unit, null));
                }
                if (texts.Count > visible) DrawBar(false, x + width - bar, y, bar, height, first, 0, texts.Count - visible, visible);
                else Box(x + width - bar, y, bar, height, Tint(ControlFace), null);
            }
        }
    }
}
