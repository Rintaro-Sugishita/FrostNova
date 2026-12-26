using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using FrostNova.TimeRangeChart.TimeRangeHelpers;

namespace FrostNova.TimeRangeChart.Wpf;

// キーボード操作。動かし方と通知はドラッグと同じ規則にそろえる。
public partial class TimeRangeChart
{
    /// <summary>
    /// Whether the tasks can be selected, moved and resized with the keyboard. The default is true.
    /// </summary>
    public bool AllowKeyboardOperation
    {
        get => (bool)GetValue(AllowKeyboardOperationProperty);
        set => SetValue(AllowKeyboardOperationProperty, value);
    }
    public static readonly DependencyProperty AllowKeyboardOperationProperty = DependencyProperty.Register(
        nameof(AllowKeyboardOperation), typeof(bool), typeof(TimeRangeChart), new PropertyMetadata(true));

    /// <summary>
    /// Occurs when Delete is pressed on the selected tasks. The chart itself removes nothing.
    /// </summary>
    public event EventHandler<TaskDeleteRequestedEventArgs>? TaskDeleteRequested
    {
        add { AddHandler(TaskDeleteRequestedEvent, value); }
        remove { RemoveHandler(TaskDeleteRequestedEvent, value); }
    }
    public static readonly RoutedEvent TaskDeleteRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(TaskDeleteRequested), RoutingStrategy.Bubble,
        typeof(EventHandler<TaskDeleteRequestedEventArgs>), typeof(TimeRangeChart));

    // 最後にクリックまたはキーで選んだタスク。複数選択中の矢印の起点になる。
    private ITimeRangeRowIndex? _currentTask;

    /// <summary>
    /// Moves the keyboard focus here without letting an outer scroll viewer jump to the chart.
    /// </summary>
    private void FocusForKeyboard()
    {
        if (!AllowKeyboardOperation || IsKeyboardFocusWithin) return;

        RequestBringIntoViewEventHandler ignore = (_, e) => e.Handled = true;
        RequestBringIntoView += ignore;
        try { Focus(); }
        finally { RequestBringIntoView -= ignore; }
    }

    // ScrollViewer が矢印キーをスクロールに使う前に受け取るため、Preview で処理する。
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || !AllowKeyboardOperation || IsDragging) return;

        // バーの中に置かれた入力欄などのキーは横取りしない
        if (e.OriginalSource != this && e.OriginalSource != _scrollViewer && e.OriginalSource is not TimeRangeControl) return;

        e.Handled = HandleKey(e.Key, Keyboard.Modifiers);
    }

    /// <summary>Performs the operation of a key. Returns false when the key has no meaning here.</summary>
    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (ItemsSource == null || RowOffsets.Length == 0) return false;
        _offscreenPermissions.Clear();

        int horizontal = key == Key.Left ? -1 : key == Key.Right ? 1 : 0;
        int vertical = key == Key.Up ? -1 : key == Key.Down ? 1 : 0;

        if (horizontal != 0 || vertical != 0)
        {
            var current = GetCurrentTask();
            switch (modifiers)
            {
                case ModifierKeys.None:
                    return SelectByArrow(current, horizontal, vertical);
                case ModifierKeys.Control when current != null:
                    if (horizontal != 0) MoveByKey(current, horizontal);
                    else MoveRowByKey(current, vertical);
                    return true;
                case ModifierKeys.Shift when current != null && horizontal != 0:
                    ResizeByKey(current, horizontal, isStart: false);
                    return true;
                case ModifierKeys.Control | ModifierKeys.Shift when current != null && horizontal != 0:
                    ResizeByKey(current, horizontal, isStart: true);
                    return true;
                default:
                    return false;
            }
        }

        if (key == Key.A && modifiers == ModifierKeys.Control && AllowMultiSelection)
        {
            foreach (var task in ItemsSource) task.IsSelected = true;
            return true;
        }

        if (modifiers != ModifierKeys.None || (key != Key.Escape && key != Key.Delete)) return false;

        var selected = ItemsSource.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0) return false; // ダイアログの Esc などはそのまま通す

        if (key == Key.Escape)
        {
            ClearAllSelection();
            return true;
        }

        var args = new TaskDeleteRequestedEventArgs(TaskDeleteRequestedEvent, selected);
        RaiseEvent(args);
        return args.Handled;
    }

    private ITimeRangeRowIndex? GetCurrentTask()
    {
        if (_currentTask is { IsSelected: true } && ItemsSource.Contains(_currentTask)) return _currentTask;
        return _currentTask = InDisplayOrder(ItemsSource.Where(t => t.IsSelected)).FirstOrDefault();
    }

    private IEnumerable<ITimeRangeRowIndex> InDisplayOrder(IEnumerable<ITimeRangeRowIndex> tasks)
        => tasks.OrderBy(t => t.RowIndex).ThenBy(t => t.StartTime)
                .ThenBy(t => _dataStackLevelMap.TryGetValue(t, out int level) ? level : 0);

    private bool SelectByArrow(ITimeRangeRowIndex? current, int horizontal, int vertical)
    {
        ITimeRangeRowIndex? next;
        if (current == null)
        {
            // 何も選ばれていなければ、見えている最初のバーから始める。無ければ通常のスクロールに任せる。
            next = InDisplayOrder(ItemsSource.Where(IsInViewport)).FirstOrDefault();
            if (next == null) return false;
        }
        else if (horizontal != 0)
        {
            var row = InDisplayOrder(ItemsSource.Where(t => t.RowIndex == current.RowIndex)).ToList();
            next = row.ElementAtOrDefault(row.IndexOf(current) + horizontal);
        }
        else
        {
            // 空の行は飛ばし、時間の近いバーへ移る
            next = ItemsSource
                .Where(t => (t.RowIndex - current.RowIndex) * vertical > 0)
                .GroupBy(t => Math.Abs(t.RowIndex - current.RowIndex))
                .MinBy(g => g.Key)?
                .OrderBy(t => Gap(t, current))
                .ThenBy(t => (t.StartTime - current.StartTime).Duration())
                .FirstOrDefault();
        }

        // 端では選択を変えない
        next ??= current!;
        ClearAllSelection();
        next.IsSelected = true;
        _currentTask = next;
        ScrollToTask(next);
        return true;

        static TimeSpan Gap(ITimeRangeRowIndex a, ITimeRangeRowIndex b)
        {
            if (a.StartTime > b.EndTime) return a.StartTime - b.EndTime;
            if (b.StartTime > a.EndTime) return b.StartTime - a.EndTime;
            return TimeSpan.Zero;
        }
    }

    private void MoveByKey(ITimeRangeRowIndex task, int direction)
    {
        if (!CanDragItem(task)) return;

        ScrollToTask(task); // 画面外のバーは、個別の設定を持つコントロールを先に用意する
        var newStart = NextIncrement(task.StartTime, KeyIncrement(task), direction);
        var duration = task.EndTime - task.StartTime;
        if (direction < 0 && newStart < StartTime) newStart = StartTime;
        if (direction > 0 && newStart + duration > EndTime) newStart = EndTime - duration;

        ChangeByKey(task, newStart - task.StartTime, direction,
            (targets, diff) => MoveTasks(targets, diff, IgnoresNonWorkingTimes(task)));
    }

    private void ResizeByKey(ITimeRangeRowIndex task, int direction, bool isStart)
    {
        ScrollToTask(task);
        if (!CanExpandItem(task) || IsMilestone(task)) return;

        var minSpan = EffectiveMinSpan(task);
        var oldTime = isStart ? task.StartTime : task.EndTime;
        var newTime = NextIncrement(oldTime, KeyIncrement(task), direction);
        if (isStart)
        {
            if (newTime < StartTime) newTime = StartTime;
            if (newTime > task.EndTime - minSpan) newTime = task.EndTime - minSpan;
        }
        else
        {
            if (newTime > EndTime) newTime = EndTime;
            if (newTime < task.StartTime + minSpan) newTime = task.StartTime + minSpan;
        }

        ChangeByKey(task, newTime - oldTime, direction,
            (targets, diff) => ResizeTasks(targets.Where(t => !IsMilestone(t)), diff, isStart, IgnoresNonWorkingTimes(task)));
    }

    /// <summary>
    /// Changes the tasks with the same notifications as a drag. Canceling puts all of them back.
    /// </summary>
    private void ChangeByKey(ITimeRangeRowIndex task, TimeSpan diff, int direction, Action<List<ITimeRangeRowIndex>, TimeSpan> change)
    {
        // 端や下限で動かないとき（逆向きに戻される場合も含む）は通知もしない
        if (Math.Sign(diff.Ticks) != direction) return;

        var start = CreateDragStartArgs(task);
        RaiseEvent(start);
        if (start.Cancel) return;

        var targets = GetDragTargets(task);
        var before = targets.Select(t => (Task: t, t.StartTime, t.EndTime, t.WorkingSpan, t.ActualSpan)).ToList();
        var leader = before.First(b => b.Task == task);

        change(targets, diff);
        UpdateAfterChange(targets);

        var end = new DragDropRangeEventArgs(TaskDragEndEvent)
        {
            DragStartTime = leader.StartTime,
            DragEndTime = leader.EndTime,
            DragWorkingSpan = leader.WorkingSpan ?? TimeSpan.Zero,
            DragActualSpan = leader.ActualSpan,
            DragData = task,
            DropStartTime = task.StartTime,
            DropWorkingSpan = task.WorkingSpan,
            DropActualSpan = task.ActualSpan,
        };
        RaiseEvent(end);

        if (end.Cancel)
        {
            foreach (var b in before)
            {
                b.Task.StartTime = b.StartTime;
                b.Task.EndTime = b.EndTime;
                b.Task.WorkingSpan = b.WorkingSpan;
                b.Task.ActualSpan = b.ActualSpan;
            }
            UpdateAfterChange(targets);
        }

        _forceSyncVisuals = true;
        UpdateVisibleRange();
        ScrollToTask(task);
    }

    private void MoveRowByKey(ITimeRangeRowIndex task, int direction)
    {
        int oldRow = task.RowIndex;
        int newRow = oldRow + direction;
        if (!CanDragItem(task) || !CanDragTasksBetweenRows || !task.CanDragTasksBetweenRows) return;
        if (oldRow < 0 || newRow < 0 || newRow >= RowOffsets.Length) return;

        var preview = new DropOnRowEventArgs(PreviewTaskDropEvent, task.StartTime, task) { OldRowIndex = oldRow, NewRowIndex = newRow };
        RaiseEvent(preview);
        if (preview.Cancel) return;

        MoveAnotherRow(task, newRow);

        var drop = new DropOnRowEventArgs(TaskDropEvent, task.StartTime, task)
        {
            DragStartPoint = task.StartTime,
            OldRowIndex = oldRow,
            NewRowIndex = newRow,
        };
        RaiseEvent(drop);
        if (drop.Cancel) MoveAnotherRow(task, oldRow);

        UpdateMetricsForRows(oldRow, newRow);
        RaiseEvent(new RoutedEventArgs(RowHeightsChangedEvent, this));
        _forceSyncVisuals = true;
        UpdateVisibleRange();
        ScrollToTask(task);
    }

    // ── 補助 ────────────────────────────────────────────────────────────────────

    private bool IsMilestone(ITimeRangeRowIndex task) => _activeControls.TryGetValue(task, out var c) && c.IsMilestone;

    private bool IgnoresNonWorkingTimes(ITimeRangeRowIndex task)
        => _activeControls.TryGetValue(task, out var c) && c.IgnoreNonWorkingTimes;

    // マウスで動かすときの刻みと同じ。0 のときだけ目盛りの間隔を使う。
    private TimeSpan KeyIncrement(ITimeRangeRowIndex task)
    {
        var increment = EffectiveMinSpan(task);
        return increment > TimeSpan.Zero ? increment : ScaleIncrement;
    }

    /// <summary>Gets the next multiple of the increment in the direction. A time off the grid moves onto it.</summary>
    private static DateTime NextIncrement(DateTime time, TimeSpan increment, int direction)
    {
        if (increment <= TimeSpan.Zero) return time;

        var rounded = TimeHelper.RoundToNearestIncrement(time, increment);
        if (rounded.CompareTo(time) * direction <= 0)
            rounded = TimeHelper.RoundToNearestIncrement(time + increment * direction, increment);
        return rounded.CompareTo(time) * direction > 0 ? rounded : time + increment * direction;
    }

    private (double Top, double Bottom) GetVerticalRange(ITimeRangeRowIndex task)
    {
        int level = _dataStackLevelMap.TryGetValue(task, out int l) ? l : 0;
        double top = RowOffsets[task.RowIndex] + task.StackBaseTop + level * (StackHeight + StackMargin);
        return (top, top + StackHeight);
    }

    private bool IsInViewport(ITimeRangeRowIndex task)
    {
        if (_scrollViewer == null || task.RowIndex < 0 || task.RowIndex >= RowOffsets.Length) return false;

        var (top, bottom) = GetVerticalRange(task);
        return bottom > _scrollViewer.VerticalOffset
            && top < _scrollViewer.VerticalOffset + _scrollViewer.ViewportHeight
            && TimeToPoint(task.EndTime) >= _scrollViewer.HorizontalOffset
            && TimeToPoint(task.StartTime) < _scrollViewer.HorizontalOffset + _scrollViewer.ViewportWidth;
    }

    /// <summary>Scrolls just enough to show the task. A task larger than the view shows its beginning.</summary>
    private void ScrollToTask(ITimeRangeRowIndex task)
    {
        if (_scrollViewer == null || task.RowIndex < 0 || task.RowIndex >= RowOffsets.Length) return;

        var (top, bottom) = GetVerticalRange(task);
        double x = Fit(_scrollViewer.HorizontalOffset, _scrollViewer.ViewportWidth, TimeToPoint(task.StartTime), TimeToPoint(task.EndTime));
        double y = Fit(_scrollViewer.VerticalOffset, _scrollViewer.ViewportHeight, top, bottom);
        if (x == _scrollViewer.HorizontalOffset && y == _scrollViewer.VerticalOffset) return;

        _scrollViewer.ScrollToHorizontalOffset(x);
        _scrollViewer.ScrollToVerticalOffset(y);
        _scrollViewer.UpdateLayout(); // ここで ScrollChanged が起き、見える範囲のバーが用意される

        static double Fit(double offset, double viewport, double from, double to)
        {
            const double Margin = 8;
            if (to + Margin > offset + viewport) offset = to + Margin - viewport;
            if (from - Margin < offset) offset = from - Margin;
            return Math.Max(0, offset);
        }
    }
}
