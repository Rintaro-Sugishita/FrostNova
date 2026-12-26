using DocumentFormat.OpenXml;
using System.Drawing;
using System.Globalization;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X15 = DocumentFormat.OpenXml.Office2013.Excel;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    internal sealed partial class SheetPrinter
    {
        /// <param name="Joint">Between two selected blocks.</param>
        /// <param name="Track">The selected range in the scroll bar.</param>
        private sealed record TimelineLook(Color? Back, Color? Frame, Color? Underline, Color Caption, Color Label, Color Level, Color Upper, Color Lower, Color Block, Color Top, Color Bottom, Color Joint, Color Track, bool IsCaptionBold = true);

        private TimelineLook TimelineLookOf(string? name)
        {
            var styles = _sheet.Book.Styles;
            name ??= styles.DefaultTimelineStyle ?? "TimeSlicerStyleLight1";
            int number = name.Length > 0 && char.IsDigit(name[^1]) ? name[^1] - '0' : 1;
            var accent = styles.Theme[3 + Math.Clamp(number, 1, 6)];
            bool isDark = name.StartsWith("TimeSlicerStyleDark", StringComparison.OrdinalIgnoreCase);
            Color grey = StyleStore.Parse("808080"), light = StyleStore.Tint(accent, 0.6);
            var look = new TimelineLook(Color.White, accent, accent, Color.Black, StyleStore.Tint(accent, -0.25), grey, grey, grey, StyleStore.Parse(isDark ? "BFBFBF" : "D9D9D9"),
                isDark ? accent : light, isDark ? StyleStore.Tint(accent, -0.5) : accent, StyleStore.Tint(accent, 0.4), StyleStore.Tint(accent, 0.8));
            if (styles.TableStyle(name) is not { } own) return look;

            // A style defined in the workbook.
            var whole = LookOf(own);
            var formats = styles.TimelineFormats(name);
            Color Text(string type) => styles.Resolve(formats.GetValueOrDefault(type)?.Font?.GetFirstChild<S.Color>()) ?? Color.Black;
            Color Fill(string type, Color otherwise) => styles.BackgroundOf(formats.GetValueOrDefault(type)?.Fill, true) ?? otherwise;
            var stops = formats.GetValueOrDefault("selectedTimeBlock")?.Fill?.GradientFill?.Elements<S.GradientStop>().ToList();
            var top = Fill("selectedTimeBlock", Color.White);
            return new TimelineLook(whole.Back, whole.Frame, whole.Underline, whole.Caption, Text("selectionLabel"), Text("timeLevel"), Text("periodLabel1"), Text("periodLabel2"), Fill("unselectedTimeBlock", Color.White),
                top, stops?.Count > 1 ? styles.Resolve(stops[^1].Color) ?? top : top, Fill("selectedTimeBlockSpace", top), look.Track, whole.IsCaptionBold);
        }

        private static DateTime Next(DateTime start, TimelineLevel level) => level switch { TimelineLevel.Years => start.AddYears(1), TimelineLevel.Quarters => start.AddMonths(3), TimelineLevel.Months => start.AddMonths(1), _ => start.AddDays(1) };

        private static string SelectionText(DateTime from, DateTime to, TimelineLevel level, bool isJapanese)
        {
            var english = CultureInfo.InvariantCulture;
            bool isSameYear = from.Year == to.Year, isSingle = Timeline.StartOf(from, level) == Timeline.StartOf(to, level);
            if (isJapanese)
            {
                static string Year(DateTime d) => $"{d.Year} 年";
                static string Quarter(DateTime d) => $"第 {(d.Month + 2) / 3} 四半期";
                string first = level switch { TimelineLevel.Years => Year(from), TimelineLevel.Quarters => $"{Year(from)} {Quarter(from)}", TimelineLevel.Months => $"{Year(from)} {from.Month} 月", _ => $"{Year(from)} {from.Month} 月 {from.Day} 日" };
                if (isSingle) return first;
                string last = level switch { TimelineLevel.Years => Year(to), TimelineLevel.Quarters => Quarter(to), TimelineLevel.Months => $"{to.Month} 月", _ => isSameYear && from.Month == to.Month ? $"{to.Day} 日" : $"{to.Month} 月 {to.Day} 日" };
                return $"{first} ～ {(isSameYear || level == TimelineLevel.Years ? "" : Year(to) + " ")}{last}";
            }
            string Part(DateTime d) => level switch { TimelineLevel.Years => d.Year.ToString(english), TimelineLevel.Quarters => $"Q{(d.Month + 2) / 3}", TimelineLevel.Months => d.ToString("MMM", english), _ => d.ToString("MMM d", english) };
            if (level == TimelineLevel.Years) return isSingle ? Part(from) : $"{Part(from)} - {Part(to)}";
            if (isSingle) return $"{Part(from)} {from.Year}";
            return $"{Part(from)}{(isSameYear ? "" : " " + from.Year)} - {(level == TimelineLevel.Days && isSameYear && from.Month == to.Month ? to.Day.ToString(english) : Part(to))} {to.Year}";
        }

        private void DrawTimeline(PrintPage page, Timeline timeline, double x, double y, double width, double height)
        {
            // Measured in PDF files by Excel, in points.
            const double pad = 6, edge = 0.75, gap = 2.04;
            double s = _scale;
            if (width <= 0 || height <= 0) return;
            var look = TimelineLookOf(timeline.StyleName);
            bool isJapanese = timeline.IsJapanese;
            Color line = StyleStore.Parse("C4C4C4"), arrow = StyleStore.Parse("787775");
            void Fill(double left, double top, double right, double bottom, Color color, Color? end = null)
            {
                if (right <= left || bottom <= top) return;
                List<(double, Color)> stops = end is { } to ? [(0, color), (1, to)] : [(0, color)];
                Paint(page, Outline.Rectangle(left, top, right - left, bottom - top), (stops, 90), null, left, top, right - left, bottom - top);
            }
            void Box(double left, double top, double right, double bottom, Color? fill, Color frame)
            {
                if (fill is { } back) Fill(left, top, right, bottom, back);
                page.Items.Add(new PathItem(Outline.Rectangle(left, top, right - left, bottom - top), null, Shade(frame), edge * s, null));
            }
            void Triangle(double x1, double y1, double x2, double y2, double x3, double y3, Color color)
            {
                var outline = new Outline();
                outline.Move(x1, y1);
                outline.Line(x2, y2);
                outline.Line(x3, y3);
                outline.Close();
                page.Items.Add(new PathItem(outline, Shade(color), null, 0, null));
            }
            TextLine Set(string text, double size, Color color, bool isBold = false) => DrawingType.Lines([new StyledText(text, _normal with { Color = Shade(color), Bold = isBold, Italic = false, Size = size })])[0];

            page.Clip(x - edge * s, y - edge * s, x + width + edge * s, y + height + edge * s);
            if (look.Back is { } ground) Fill(x, y, x + width, y + height, ground);
            if (look.Frame is { } around) Box(x, y, x + width, y + height, null, around);
            double left = x + pad * s, right = x + width - pad * s;
            if (timeline.HasHeader)
            {
                DrawingType.Draw(page, Set(timeline.Caption.ReplaceLineEndings(" "), 11, look.Caption, look.IsCaptionBold), left, y + 15.2 * s);
                if (look.Underline is { } under) page.Line(left, y + 23 * s, right, y + 23 * s, edge * s, Shade(under));
            }
            double shift = (timeline.HasHeader ? 0 : -5.76) + (timeline.HasSelectionLabel ? 0 : timeline.HasLevelSelector ? -1.44 : -24.84);
            var selection = timeline.StartDate is { } from && timeline.EndDate is { } to ? (from, to) : ((DateTime from, DateTime to)?)null;
            var (level, bounds) = (timeline.Level, timeline.Bounds);
            if (timeline.HasSelectionLabel)
            {
                var text = selection is var (first, last) ? SelectionText(first, last, timeline.SelectionLevel, isJapanese) : isJapanese ? "すべての期間" : "All Periods";
                DrawingType.Draw(page, Set(text, 10, look.Label), left, y + (38.7 + shift) * s);
            }
            if (timeline.HasLevelSelector)
            {
                var set = Set(level switch { TimelineLevel.Years => isJapanese ? "年" : "YEARS", TimelineLevel.Quarters => isJapanese ? "四半期" : "QUARTERS", TimelineLevel.Months => isJapanese ? "月" : "MONTHS", _ => isJapanese ? "日" : "DAYS" }, 9, look.Level);
                DrawingType.Draw(page, set, x + width - 18.8 * s - set.Width, y + (39.4 + shift) * s);
                double tip = y + (37.74 + shift) * s;
                Triangle(x + width - 14.34 * s, tip - 3 * s, x + width - 9.06 * s, tip - 3 * s, x + width - 11.7 * s, tip, StyleStore.Parse("B2B2B2"));
            }

            void Arrow(double at, double top, bool isLeft)
            {
                Box(at, top, at + 10.56 * s, top + 11.28 * s, Color.White, line);
                double middle = top + 5.94 * s, thick = at + (isLeft ? 7.5 : 3.66) * s, tip = at + (isLeft ? 3.78 : 7.38) * s;
                Triangle(thick, middle - 3 * s, thick, middle + 3 * s, tip, middle, arrow);
            }
            double bar = y + (87.06 + shift) * s, scale = level switch { TimelineLevel.Years => 43.5 / 365, TimelineLevel.Quarters => 96.0 / 90, TimelineLevel.Months => 0.8, _ => 24 } * s;
            var (start, end) = (left, right);
            if (!timeline.HasScrollBar)
            {
                // The arrows move beside the bar.
                Arrow(left, bar + 0.06 * s, true);
                Arrow(right - 10.56 * s, bar + 0.06 * s, false);
                (start, end) = (x + 21.9 * s, x + width - 21.9 * s);
            }
            var scroll = timeline.ScrollPosition;
            if (scroll < bounds.from) scroll = bounds.from;
            // It cannot be scrolled beyond its end.
            var furthest = bounds.to.AddDays(-Math.Max(0, Math.Floor((end - start) / scale)));
            if (scroll > furthest) scroll = furthest < bounds.from ? bounds.from : furthest;
            double At(DateTime day) => start + (day - scroll).TotalDays * scale;
            page.Clip(start, y, end, y + height);
            var (chosen, after) = selection is var (a, b) ? (a, b.AddDays(1)) : bounds;
            var upper = "";
            for (var day = Timeline.StartOf(scroll, level); day < bounds.to && At(day) < end; day = Next(day, level))
            {
                var next = Next(day, level);
                Fill(At(day), bar, At(next) - gap * s, bar + 12.12 * s, look.Block);
                if (day < scroll) continue;
                var label = level switch
                {
                    TimelineLevel.Years => $"{day.Year}", TimelineLevel.Quarters => isJapanese ? $"第 {(day.Month + 2) / 3} 四半期" : $"Q{(day.Month + 2) / 3}",
                    TimelineLevel.Months => isJapanese ? $"{day.Month}" : day.ToString("MMM", CultureInfo.InvariantCulture).ToUpperInvariant(), _ => $"{day.Day}",
                };
                DrawingType.Draw(page, Set(label, 9, look.Lower), At(day) + 0.77 * s, y + (80.2 + shift) * s);
                var group = level == TimelineLevel.Years ? "" : level != TimelineLevel.Days ? $"{day.Year}" : isJapanese ? $"{day.Year} 年 {day.Month} 月" : day.ToString("MMM yyyy", CultureInfo.InvariantCulture).ToUpperInvariant();
                if (group == upper) continue;
                DrawingType.Draw(page, Set(upper = group, 9, look.Upper), At(day) + 0.77 * s, y + (60.64 + shift) * s);
            }
            if (At(after) > start && At(chosen) < end)
            {
                Fill(Math.Max(start, At(chosen)), bar, Math.Min(end, At(after)), bar + 12.12 * s, look.Joint);
                for (var day = Timeline.StartOf(chosen < scroll ? scroll : chosen, level); day < after && At(day) < end; day = Next(day, level))
                {
                    var next = Next(day, level);
                    Fill(At(day < chosen ? chosen : day), bar, At(next > after ? after : next) - gap * s, bar + 12.12 * s, look.Top, look.Bottom);
                }
            }
            page.Unclip();

            if (timeline.HasScrollBar)
            {
                double top = y + (105.12 + shift) * s, begin = x + 18 * s, length = Math.Max(0, width - 36 * s), days = (bounds.to - bounds.from).TotalDays, seen = (end - start) / scale;
                double Place(DateTime day) => begin + Math.Clamp((day - bounds.from).TotalDays / days, 0, 1) * length;
                Fill(Place(chosen), top + 2.94 * s, Place(after), top + 8.22 * s, look.Track);
                if (seen < days)
                {
                    double thumb = Math.Min(length, Math.Max(12 * s, seen / days * length)), at = Math.Min(Place(scroll), begin + length - thumb);
                    Box(at, top, at + thumb, top + 11.28 * s, Color.White, line);
                }
                Arrow(left, top, true);
                Arrow(right - 10.56 * s, top, false);
            }
            page.Unclip();
        }
    }
}
