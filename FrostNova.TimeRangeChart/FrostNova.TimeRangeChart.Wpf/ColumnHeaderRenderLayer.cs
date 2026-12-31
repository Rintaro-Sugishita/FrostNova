using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FrostNova.TimeRangeChart.TimeRangeHelpers;

namespace FrostNova.TimeRangeChart.Wpf;

/// <summary>
/// Represents the visual layer responsible for rendering column headers in a time range chart control.
/// </summary>
/// <remarks>This element renders the time-axis header above the chart. When
/// <see cref="GridTimeRangeChart.ShowSummaryHeader"/> is enabled it draws two tiers:
/// a lower tier with one label per tick (the existing behavior), and an upper "summary" tier that groups
/// adjacent ticks sharing the same coarse label (e.g. year/month) and pins that label to the left edge of
/// the viewport while the group is visible (sticky), so the current position stays visible even after the
/// axis wraps a full unit (a year for a day-scale, a day for an hour-scale).</remarks>
public class ColumnHeaderRenderLayer : FrameworkElement
{
    public GridTimeRangeChart? ParentChart
    {
        get; internal set;
    }

    /// <summary>Fill of the header band. The labels are drawn over it.</summary>
    public Brush? Background
    {
        get => (Brush?)GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }
    public static readonly DependencyProperty BackgroundProperty =
        Panel.BackgroundProperty.AddOwner(typeof(ColumnHeaderRenderLayer),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private double SummaryHeight =>
        (ParentChart != null && ParentChart.ShowSummaryHeader) ? Math.Max(0, ParentChart.SummaryHeaderHeight) : 0;

    private double BaseHeight =>
        ParentChart != null ? Math.Max(0, ParentChart.ColumnHeaderHeight) : 20;

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (ParentChart == null || ParentChart._chart == null) return;

        var snap = new RuledLineSnap(ParentChart.RuledLineThickness, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var linePen = snap.CreatePen(ParentChart.RuledLineFill);
        double offset = GetHorizontalOffset();

        var ticks = ParentChart._chart.TimeTicks;
        if (ticks == null || ticks.Count == 0) return;

        double summaryH = SummaryHeight;
        double baseH = BaseHeight;

        // ヘッダ全域をヒットテスト可能にする（列ヘッダクリックイベント用）。
        drawingContext.DrawRectangle(Background ?? Brushes.Transparent, null, new Rect(RenderSize));

        // 下段：各目盛りのラベル。列幅は隣接目盛りの LeftPoint 差で求める。
        // 見えている列だけ描く（1年分を時間単位で並べると目盛りが数千になるため）。
        double viewStart = offset;
        double viewEnd = offset + GetViewportWidth();
        var selector = ParentChart.HeaderBrushSelector;
        bool onLine = ParentChart.HeaderLabelPlacement == HeaderLabelPlacement.Line;
        int step = onLine ? GetLabelStep(ticks) : 1;
        int count = onLine ? ticks.Count : ticks.Count - 1; // 線に付けるときは右端の線にも付ける
        DrawSubTicks(drawingContext, ticks, snap, linePen, offset, viewStart, viewEnd, onLine);
        for (int i = 0; i < count; i++)
        {
            if (ticks[i] is not RuledLineData t) continue;
            double right = i < ticks.Count - 1 ? ticks[i + 1].LeftPoint : double.PositiveInfinity;
            if (right < viewStart) continue;
            // 線に付けるラベルは線の左にもはみ出すので、1列先まで描く。
            if ((onLine && i > 0 ? ticks[i - 1].LeftPoint : t.LeftPoint) > viewEnd) break;

            // 文字はテーマを切り替える前に作られていることがあるので、色は描くときに決める。
            var brush = selector?.Invoke(ParentChart._chart, t.DateValue.Date) ?? ParentChart.Foreground ?? Brushes.Black;
            t.FormattedText?.SetForegroundBrush(brush);

            if (onLine)
            {
                // 文字に線が重ならないよう、線は下端の短い印だけにする。
                bool labeled = i % step == 0;
                if (labeled && t.FormattedText != null)
                {
                    drawingContext.DrawText(t.FormattedText,
                        new Point(GetLineLabelLeft(ticks, i), summaryH + (baseH - MarkLength - t.FormattedText.Height) / 2));
                }
                double mark = i == ticks.Count - 1 ? snap.Before(t.LeftPoint, offset) : snap.After(t.LeftPoint, offset);
                drawingContext.DrawLine(linePen, new Point(mark, summaryH + baseH - (labeled ? MarkLength : MarkLength / 2)), new Point(mark, summaryH + baseH));
                continue;
            }

            DrawCellText(drawingContext, t.FormattedText, new Rect(t.LeftPoint, summaryH, Math.Max(0, right - t.LeftPoint), baseH));

            double x = snap.After(t.LeftPoint, offset);
            drawingContext.DrawLine(linePen, new Point(x, summaryH), new Point(x, summaryH + baseH));
        }

        // 上段：粗単位でグループ化し、ラベルを左端スティッキーで描画。
        if (summaryH > 0)
        {
            DrawSummaryTier(drawingContext, ticks, summaryH, offset, snap, linePen);
        }

        // 段の境目、右端、下端の線
        double end = ticks[^1].LeftPoint;
        double endX = snap.Before(end, offset);
        drawingContext.DrawLine(linePen, new Point(endX, 0), new Point(endX, onLine ? summaryH : summaryH + baseH));
        if (summaryH > 0)
        {
            double middle = snap.Before(summaryH);
            drawingContext.DrawLine(linePen, new Point(0, middle), new Point(end, middle));
        }
        double bottom = snap.Before(Math.Max(summaryH + baseH, RenderSize.Height));
        drawingContext.DrawLine(linePen, new Point(0, bottom), new Point(Math.Max(end, RenderSize.Width), bottom));
    }

    /// <summary>Draws the marks of the minor ticks, and their labels when all of them fit.</summary>
    private void DrawSubTicks(DrawingContext dc, IList<IRuledLine> ticks, RuledLineSnap snap, Pen linePen,
        double offset, double viewStart, double viewEnd, bool onLine)
    {
        var chart = ParentChart!._chart!;
        double bottom = SummaryHeight + BaseHeight;
        string? format = onLine ? ParentChart.SubScaleFormat : null;
        double spacing = chart.GetSubTickSpacing();
        double mainWidth = ticks.OfType<RuledLineData>().FirstOrDefault()?.FormattedText?.Width ?? 0;
        var typeface = new Typeface(ParentChart.FontFamily, ParentChart.FontStyle, ParentChart.FontWeight, ParentChart.FontStretch);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        dc.PushOpacity(0.7);
        foreach (var (time, left) in chart.GetSubTicks(viewStart, viewEnd, MarkLength))
        {
            double x = snap.After(left, offset);
            dc.DrawLine(linePen, new Point(x, bottom - MarkLength / 2), new Point(x, bottom));

            if (string.IsNullOrEmpty(format)) continue;
            var text = new FormattedText(time.ToString(format, CultureInfo.CurrentCulture), CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, typeface, ParentChart.FontSize, ParentChart.Foreground ?? Brushes.Black, dpi);
            // 両端のラベルは半分ずれて内側に入るので、その分も空ける。
            if (spacing < Math.Max(mainWidth, text.Width) + text.Width / 2 + 6)
            {
                format = null;
                continue;
            }
            dc.DrawText(text, new Point(left - text.Width / 2, SummaryHeight + (BaseHeight - MarkLength - text.Height) / 2));
        }
        dc.Pop();
    }

    /// <summary>Length of the mark that ties a label to its ruled line.</summary>
    private const double MarkLength = 4;

    /// <summary>
    /// Left edge of the label that belongs to the ruled line <paramref name="index"/>.
    /// The labels at both ends are moved inside, where they are not cut off.
    /// </summary>
    private static double GetLineLabelLeft(IList<IRuledLine> ticks, int index)
    {
        double width = (ticks[index] as RuledLineData)?.FormattedText?.Width ?? 0;
        double left = ticks[index].LeftPoint - width / 2;
        double end = ticks[^1].LeftPoint;
        return Math.Max(ticks[0].LeftPoint + 2, Math.Min(left, end - width - 2));
    }

    /// <summary>
    /// Every how many lines a label fits. It depends only on the widths, not on the scroll position,
    /// so labels do not appear and disappear while scrolling.
    /// </summary>
    private static int GetLabelStep(IList<IRuledLine> ticks)
    {
        if (ticks.Count < 2) return 1;
        double column = (ticks[^1].LeftPoint - ticks[0].LeftPoint) / (ticks.Count - 1);
        double label = ticks.OfType<RuledLineData>().Max(t => t.FormattedText?.Width ?? 0);
        // One and a half, because the labels at both ends are moved by half their width.
        return column > 0 ? Math.Max(1, (int)Math.Ceiling((label * 1.5 + 6) / column)) : 1;
    }

    private void DrawSummaryTier(DrawingContext dc, IList<IRuledLine> ticks, double summaryH,
        double offset, RuledLineSnap snap, Pen linePen)
    {
        int n = ticks.Count;
        if (n < 2) return;

        string fmt = GetEffectiveSummaryFormat();
        // 目盛りより上の階層なので、既定の太さのときは少し太くする。
        var weight = ParentChart!.FontWeight == FontWeights.Normal ? FontWeights.SemiBold : ParentChart.FontWeight;
        var tf = new Typeface(ParentChart.FontFamily, ParentChart.FontStyle, weight, ParentChart.FontStretch);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Brush fg = ParentChart.SummaryHeaderForeground ?? ParentChart.Foreground ?? Brushes.Black;

        // 描画対象の列は 0..n-2。最後の目盛り(n-1)は軸右端の境界として使う。
        int groupStart = 0;
        string groupKey = Key(ticks[0].DateValue, fmt);
        for (int col = 1; col <= n - 1; col++)
        {
            bool isEnd = (col == n - 1);
            string? key = isEnd ? null : Key(ticks[col].DateValue, fmt);
            if (isEnd || key != groupKey)
            {
                double groupLeft = ticks[groupStart].LeftPoint;
                double groupRight = ticks[col].LeftPoint;
                DrawSummaryGroup(dc, groupKey, groupLeft, groupRight, summaryH, offset, tf, dpi, fg, snap, linePen);
                groupStart = col;
                groupKey = key!;
            }
        }
    }

    private void DrawSummaryGroup(DrawingContext dc, string label, double groupLeft, double groupRight,
        double summaryH, double offset, Typeface tf, double dpi, Brush fg, RuledLineSnap snap, Pen linePen)
    {
        double groupWidth = Math.Max(0, groupRight - groupLeft);

        // グループの境目
        double line = snap.After(groupLeft, offset);
        dc.DrawLine(linePen, new Point(line, 0), new Point(line, summaryH));

        if (string.IsNullOrEmpty(label) || groupWidth <= 0) return;

        var ft = new FormattedText(
            label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            tf, ParentChart!.FontSize, fg, dpi)
        {
            MaxTextWidth = groupWidth,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };

        const double pad = 4;
        double y = (summaryH - ft.Height) / 2;

        // スティッキー：表示中は左端に寄せる。ただしグループ範囲からははみ出さない。
        double x = Math.Max(groupLeft + pad, offset + pad);
        double maxX = groupRight - ft.Width - pad;
        if (x > maxX) x = maxX;
        if (x < groupLeft + pad) x = groupLeft + pad;

        dc.DrawText(ft, new Point(x, y));
    }

    private void DrawCellText(DrawingContext dc, FormattedText? text, Rect band)
    {
        if (text == null) return;
        double x = band.X + band.Width / 2 - text.Width / 2;
        double y = band.Y + band.Height / 2 - text.Height / 2;
        dc.DrawText(text, new Point(x, y));
    }

    private string GetEffectiveSummaryFormat()
    {
        var f = ParentChart!.SummaryHeaderFormat;
        if (!string.IsNullOrEmpty(f)) return f;

        if (ParentChart.TimeUnit == TimeUnitType.Month) return "yyyy";
        if (ParentChart.ScaleIncrement >= TimeSpan.FromDays(1)) return "yyyy/MM";
        return "yyyy/MM/dd";
    }

    private static string Key(DateTime d, string fmt) => d.ToString(fmt, CultureInfo.CurrentCulture);

    // 列ヘッダ ScrollViewer の横スクロール量。レイヤーはこの ScrollViewer によって -offset だけ
    // 平行移動されているため、content 座標 x=offset に描くと画面左端に貼り付く。
    private double GetHorizontalOffset()
    {
        DependencyObject? p = VisualTreeHelper.GetParent(this);
        while (p != null)
        {
            if (p is ScrollViewer sv) return sv.HorizontalOffset;
            p = VisualTreeHelper.GetParent(p);
        }
        return 0;
    }

    private double GetViewportWidth()
    {
        for (var p = VisualTreeHelper.GetParent(this); p != null; p = VisualTreeHelper.GetParent(p))
            if (p is ScrollViewer sv) return sv.ViewportWidth;
        return double.PositiveInfinity;
    }

    /// <summary>
    /// A label on a ruled line also covers the end of the previous column.
    /// Clicking there means the column that the label names.
    /// </summary>
    private double SnapToLabel(IList<IRuledLine> ticks, double x)
    {
        if (ParentChart!.HeaderLabelPlacement != HeaderLabelPlacement.Line) return x;

        int step = GetLabelStep(ticks);
        for (int i = 0; i < ticks.Count - 1; i += step)
        {
            if (ticks[i].LeftPoint <= x) continue;
            return GetLineLabelLeft(ticks, i) <= x ? ticks[i].LeftPoint : x;
        }
        return x;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (ParentChart?._chart?.TimeTicks is not { Count: >= 2 } ticks) return;

        var pos = e.GetPosition(this);
        bool isSummary = ParentChart.ShowSummaryHeader && pos.Y < SummaryHeight;

        if (TryGetClickRange(ticks, isSummary ? pos.X : SnapToLabel(ticks, pos.X), isSummary, out var clicked, out var rangeStart, out var rangeEnd))
        {
            ParentChart.RaiseColumnHeaderClick(clicked, rangeStart, rangeEnd, isSummary);
            e.Handled = true;
        }
    }

    // クリック位置 x（content座標）を、下段=1目盛り／上段=同一サマリキーの連続グループ の時刻範囲に変換する。
    private bool TryGetClickRange(IList<IRuledLine> ticks, double x, bool summary,
        out DateTime clicked, out DateTime rangeStart, out DateTime rangeEnd)
    {
        clicked = rangeStart = rangeEnd = default;
        int n = ticks.Count;
        int col = FindColumnIndex(ticks, x);   // 0..n-2
        if (col < 0) return false;

        if (!summary)
        {
            clicked = rangeStart = ticks[col].DateValue;
            rangeEnd = ticks[col + 1].DateValue;
            return true;
        }

        // 上段：クリックした列と同じサマリキーの連続範囲へ拡張。
        string fmt = GetEffectiveSummaryFormat();
        string key = Key(ticks[col].DateValue, fmt);
        int first = col, last = col;
        while (first - 1 >= 0 && Key(ticks[first - 1].DateValue, fmt) == key) first--;
        while (last + 1 <= n - 2 && Key(ticks[last + 1].DateValue, fmt) == key) last++;

        clicked = rangeStart = ticks[first].DateValue;
        rangeEnd = ticks[last + 1].DateValue;
        return true;
    }

    // クリック位置 x を含む列インデックス（ticks[i].LeftPoint <= x < ticks[i+1].LeftPoint）を返す。0..n-2 にクランプ。
    private static int FindColumnIndex(IList<IRuledLine> ticks, double x)
    {
        int n = ticks.Count;
        if (n < 2) return -1;
        if (x <= ticks[0].LeftPoint) return 0;
        if (x >= ticks[n - 1].LeftPoint) return n - 2;

        int lo = 0, hi = n - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (ticks[mid].LeftPoint <= x) lo = mid + 1;
            else hi = mid - 1;
        }
        // hi = x 以下で最大の LeftPoint を持つインデックス
        return Math.Max(0, Math.Min(hi, n - 2));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (ParentChart == null || ParentChart._chart == null)
        {
            return base.MeasureOverride(availableSize);
        }

        double width = ParentChart._chart.ContentWidth;
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
        {
            width = availableSize.Width;
        }
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
        {
            width = 0;
        }

        double height = SummaryHeight + BaseHeight;
        if (double.IsNaN(height) || double.IsInfinity(height) || height <= 0)
            height = 0;

        return new Size(width, height);
    }

}
