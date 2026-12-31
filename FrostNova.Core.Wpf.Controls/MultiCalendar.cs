using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FrostNova.Core.Wpf.Controls.Theming;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>What the user selects in a <see cref="MultiCalendar"/>.</summary>
    public enum MultiCalendarSelectionMode
    {
        /// <summary>Any number of single days, in <see cref="MultiCalendar.SelectedDates"/>.</summary>
        Multiple,
        /// <summary>One period, in <see cref="MultiCalendar.RangeStart"/> and <see cref="MultiCalendar.RangeEnd"/>.</summary>
        Range,
    }

    /// <summary>
    /// A calendar to select several days or a period without holding down keys. In the Multiple mode a click adds or
    /// removes a day, a drag does so for every day it passes, and Shift+click adds the days since the last click. In the
    /// Range mode the first click is one end of the period and the second click the other; a drag does it in one go.
    /// </summary>
    [TemplatePart(Name = "PART_Months", Type = typeof(Panel))]
    [TemplatePart(Name = "PART_Titles", Type = typeof(ItemsControl))]
    [TemplatePart(Name = "PART_YearMonths", Type = typeof(ItemsControl))]
    [TemplatePart(Name = "PART_PreviousButton", Type = typeof(ButtonBase))]
    [TemplatePart(Name = "PART_NextButton", Type = typeof(ButtonBase))]
    public class MultiCalendar : Control
    {
        internal sealed record YearMonth(string Name, DateTime Month, bool IsShown, bool IsEnabled);

        private Panel? _months;
        private ItemsControl? _titles, _yearMonths;
        private ButtonBase? _previous, _next;
        private readonly List<MultiCalendarDay> _days = [];
        private readonly List<TextBlock> _dayNames = [];

        private DateTime? _focusDate, _lastClicked;
        private int _yearViewYear;

        // 選択中の状態。範囲では2回目のクリックを待つ間も _anchor を持ち続ける。
        private DateTime? _anchor, _hover;
        private (DateTime? Start, DateTime? End) _rangeBefore;
        private HashSet<DateTime> _datesBefore = [];
        private bool _isAdding, _isDragging, _dragMoved, _isSecondClick;

        private bool _isUpdating, _hasChanged;

        static MultiCalendar()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(MultiCalendar), new FrameworkPropertyMetadata(typeof(MultiCalendar)));
            IsTabStopProperty.OverrideMetadata(typeof(MultiCalendar), new FrameworkPropertyMetadata(false));
        }

        public MultiCalendar()
        {
            ControlTheme.Follow(this);
            AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnButtonClick));
            Loaded += (_, _) => Refresh(); // 日付が変わったあとに開き直したとき「今日」を合わせる
        }

        #region properties

        public MultiCalendarSelectionMode SelectionMode
        {
            get => (MultiCalendarSelectionMode)GetValue(SelectionModeProperty);
            set => SetValue(SelectionModeProperty, value);
        }
        public static readonly DependencyProperty SelectionModeProperty = DependencyProperty.Register(nameof(SelectionMode),
            typeof(MultiCalendarSelectionMode), typeof(MultiCalendar),
            new PropertyMetadata(MultiCalendarSelectionMode.Multiple, (d, _) => ((MultiCalendar)d).OnSelectionModeChanged()));

        /// <summary>
        /// The selected days of the Multiple mode. The control adds to and removes from this list, or replaces it when it is
        /// read-only or null. Other changes are shown when the list notifies them, like an ObservableCollection does.
        /// </summary>
        public IList<DateTime>? SelectedDates
        {
            get => (IList<DateTime>?)GetValue(SelectedDatesProperty);
            set => SetValue(SelectedDatesProperty, value);
        }
        public static readonly DependencyProperty SelectedDatesProperty = DependencyProperty.Register(nameof(SelectedDates),
            typeof(IList<DateTime>), typeof(MultiCalendar), new FrameworkPropertyMetadata(null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((MultiCalendar)d).OnSelectedDatesChanged(e)));

        /// <summary>The first day of the Range mode. After the first click it equals <see cref="RangeEnd"/>.</summary>
        public DateTime? RangeStart
        {
            get => (DateTime?)GetValue(RangeStartProperty);
            set => SetValue(RangeStartProperty, value);
        }
        public static readonly DependencyProperty RangeStartProperty = DependencyProperty.Register(nameof(RangeStart),
            typeof(DateTime?), typeof(MultiCalendar), new FrameworkPropertyMetadata(null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((MultiCalendar)d).OnSelectionChanged()));

        /// <summary>The last day of the Range mode. The day itself belongs to the period.</summary>
        public DateTime? RangeEnd
        {
            get => (DateTime?)GetValue(RangeEndProperty);
            set => SetValue(RangeEndProperty, value);
        }
        public static readonly DependencyProperty RangeEndProperty = DependencyProperty.Register(nameof(RangeEnd),
            typeof(DateTime?), typeof(MultiCalendar), new FrameworkPropertyMetadata(null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((MultiCalendar)d).OnSelectionChanged()));

        /// <summary>A day in the first shown month. While it is null, the month of the selection or of today is shown.</summary>
        public DateTime? DisplayDate
        {
            get => (DateTime?)GetValue(DisplayDateProperty);
            set => SetValue(DisplayDateProperty, value);
        }
        public static readonly DependencyProperty DisplayDateProperty = DependencyProperty.Register(nameof(DisplayDate),
            typeof(DateTime?), typeof(MultiCalendar), new FrameworkPropertyMetadata(null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnLayoutPropertyChanged));

        /// <summary>The first day that can be shown and selected.</summary>
        public DateTime? DisplayDateStart
        {
            get => (DateTime?)GetValue(DisplayDateStartProperty);
            set => SetValue(DisplayDateStartProperty, value);
        }
        public static readonly DependencyProperty DisplayDateStartProperty = DependencyProperty.Register(nameof(DisplayDateStart),
            typeof(DateTime?), typeof(MultiCalendar), new PropertyMetadata(null, OnLayoutPropertyChanged));

        /// <summary>The last day that can be shown and selected.</summary>
        public DateTime? DisplayDateEnd
        {
            get => (DateTime?)GetValue(DisplayDateEndProperty);
            set => SetValue(DisplayDateEndProperty, value);
        }
        public static readonly DependencyProperty DisplayDateEndProperty = DependencyProperty.Register(nameof(DisplayDateEnd),
            typeof(DateTime?), typeof(MultiCalendar), new PropertyMetadata(null, OnLayoutPropertyChanged));

        /// <summary>Days the user cannot select. A period can pass over them, but not begin or end there.</summary>
        public IEnumerable<DateTime>? DisabledDates
        {
            get => (IEnumerable<DateTime>?)GetValue(DisabledDatesProperty);
            set => SetValue(DisabledDatesProperty, value);
        }
        public static readonly DependencyProperty DisabledDatesProperty = DependencyProperty.Register(nameof(DisabledDates),
            typeof(IEnumerable<DateTime>), typeof(MultiCalendar), new PropertyMetadata(null, (d, e) => ((MultiCalendar)d).OnDisabledDatesChanged(e)));

        /// <summary>Number of months shown side by side, from 1 to 12.</summary>
        public int MonthCount
        {
            get => (int)GetValue(MonthCountProperty);
            set => SetValue(MonthCountProperty, value);
        }
        public static readonly DependencyProperty MonthCountProperty = DependencyProperty.Register(nameof(MonthCount), typeof(int),
            typeof(MultiCalendar), new PropertyMetadata(1, OnLayoutPropertyChanged, (_, value) => Math.Clamp((int)value, 1, 12)));

        /// <summary>
        /// Whether the user can show other months. When it is false, only days of the shown months can be selected.
        /// The application can still change <see cref="DisplayDate"/>.
        /// </summary>
        public bool CanChangeMonth
        {
            get => (bool)GetValue(CanChangeMonthProperty);
            set => SetValue(CanChangeMonthProperty, value);
        }
        public static readonly DependencyProperty CanChangeMonthProperty = DependencyProperty.Register(nameof(CanChangeMonth),
            typeof(bool), typeof(MultiCalendar), new PropertyMetadata(true, (d, _) => ((MultiCalendar)d).SetYearView(false)));

        /// <summary>First day of a week. The one of the current culture when it is null.</summary>
        public DayOfWeek? FirstDayOfWeek
        {
            get => (DayOfWeek?)GetValue(FirstDayOfWeekProperty);
            set => SetValue(FirstDayOfWeekProperty, value);
        }
        public static readonly DependencyProperty FirstDayOfWeekProperty = DependencyProperty.Register(nameof(FirstDayOfWeek),
            typeof(DayOfWeek?), typeof(MultiCalendar), new PropertyMetadata(null, OnLayoutPropertyChanged));

        private static readonly DependencyPropertyKey IsYearViewPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsYearView),
            typeof(bool), typeof(MultiCalendar), new PropertyMetadata(false));
        public static readonly DependencyProperty IsYearViewProperty = IsYearViewPropertyKey.DependencyProperty;
        /// <summary>Whether the twelve months of a year are shown to choose from.</summary>
        public bool IsYearView => (bool)GetValue(IsYearViewProperty);

        public static readonly RoutedEvent SelectionChangedEvent = EventManager.RegisterRoutedEvent(nameof(SelectionChanged),
            RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MultiCalendar));
        /// <summary>Occurs once per operation of the user, and when the application changes the selection.</summary>
        public event RoutedEventHandler SelectionChanged
        {
            add => AddHandler(SelectionChangedEvent, value);
            remove => RemoveHandler(SelectionChangedEvent, value);
        }

        private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((MultiCalendar)d).Refresh();

        #endregion

        #region selection

        private bool IsRange => SelectionMode == MultiCalendarSelectionMode.Range;

        /// <summary>Clears the selection of the current mode.</summary>
        public void ClearSelection()
        {
            _anchor = _lastClicked = null;
            Change(() =>
            {
                if (IsRange) SetRange(null, null);
                else SetDates([]);
            });
        }

        private void OnSelectedDatesChanged(DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is INotifyCollectionChanged old) CollectionChangedEventManager.RemoveHandler(old, OnDatesCollectionChanged);
            if (e.NewValue is INotifyCollectionChanged current) CollectionChangedEventManager.AddHandler(current, OnDatesCollectionChanged);
            OnSelectionChanged();
        }

        private void OnDatesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnSelectionChanged();

        private void OnDisabledDatesChanged(DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is INotifyCollectionChanged old) CollectionChangedEventManager.RemoveHandler(old, OnDisabledCollectionChanged);
            if (e.NewValue is INotifyCollectionChanged current) CollectionChangedEventManager.AddHandler(current, OnDisabledCollectionChanged);
            UpdateDays();
        }

        private void OnDisabledCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateDays();

        private void OnSelectionChanged()
        {
            _hasChanged = true;
            if (_isUpdating) return;

            // アプリ側が変えたときは、選びかけの状態を捨てる
            StopSelecting();
            Refresh();
            RaiseSelectionChanged();
        }

        /// <summary>Occurs when both ends of a period have been chosen.</summary>
        internal event EventHandler? RangeCompleted;

        internal void RemoveDates(DateTime from, DateTime to)
        {
            if (IsRange) ClearSelection();
            else Change(() => SetDates(SelectedDates?.Select(d => d.Date).Where(d => d < from || d > to).ToHashSet() ?? []));
        }

        /// <summary>Drops what is being selected, and shows the month of the selection again.</summary>
        internal void Restart(DateTime? displayDate = null)
        {
            StopSelecting();
            _lastClicked = _focusDate = null;
            SetCurrentValue(DisplayDateProperty, displayDate);
            SetValue(IsYearViewPropertyKey, false);
            Refresh();
        }

        private void OnSelectionModeChanged()
        {
            StopSelecting();
            _lastClicked = null;
            Refresh();
        }

        private void StopSelecting()
        {
            _anchor = _hover = null;
            _isDragging = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        private void RaiseSelectionChanged()
        {
            _hasChanged = false;
            RaiseEvent(new RoutedEventArgs(SelectionChangedEvent, this));
        }

        /// <summary>Changes the selection with at most one notice.</summary>
        private void Change(Action change)
        {
            // 選んだ結果で表示月が動かないよう、自動のままなら今の月に固定する
            if (DisplayDate == null) SetCurrentValue(DisplayDateProperty, GetFirstMonth());

            _hasChanged = false;
            _isUpdating = true;
            try { change(); }
            finally { _isUpdating = false; }
            UpdateDays();
            if (_hasChanged) RaiseSelectionChanged();
        }

        private void SetRange(DateTime? start, DateTime? end)
        {
            if (start > end) (start, end) = (end, start);
            SetCurrentValue(RangeStartProperty, start);
            SetCurrentValue(RangeEndProperty, end);
        }

        private void SetDates(HashSet<DateTime> dates)
        {
            var list = SelectedDates;
            if (list == null || list.IsReadOnly)
            {
                if (list == null ? dates.Count > 0 : !dates.SetEquals(list.Select(d => d.Date)))
                    SetCurrentValue(SelectedDatesProperty, new ObservableCollection<DateTime>(dates.Order()));
                return;
            }

            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (dates.Contains(list[i].Date)) continue;
                list.RemoveAt(i);
                _hasChanged = true; // 変更を通知しないリストもある
            }
            var existing = list.Select(d => d.Date).ToHashSet();
            foreach (var date in dates.Where(d => !existing.Contains(d)).Order())
            {
                int index = 0;
                while (index < list.Count && list[index] < date) index++;
                list.Insert(index, date);
                _hasChanged = true;
            }
        }

        private bool CanSelect(DateTime date)
            => date >= (DisplayDateStart?.Date ?? DateTime.MinValue) && date <= (DisplayDateEnd?.Date ?? DateTime.MaxValue)
               && DisabledDates?.Any(d => d.Date == date) != true;

        /// <summary>Presses a day.</summary>
        internal void BeginSelect(DateTime date, bool extend = false)
        {
            _focusDate = date;
            if (!CanSelect(date))
            {
                UpdateDays();
                return;
            }

            _isDragging = true;
            _dragMoved = false;
            if (IsRange)
            {
                _isSecondClick = _anchor != null || (extend && RangeStart != null);
                if (_anchor == null)
                {
                    _rangeBefore = (RangeStart, RangeEnd);
                    _anchor = extend && RangeStart != null ? RangeStart.Value.Date : date;
                }
                _hover = null;
                Change(() => SetRange(_anchor, date));
            }
            else
            {
                _datesBefore = SelectedDates?.Select(d => d.Date).ToHashSet() ?? [];
                _anchor = extend && _lastClicked != null ? _lastClicked : date;
                _isAdding = extend || !_datesBefore.Contains(date);
                _lastClicked = date;
                SelectUntil(date);
            }
        }

        /// <summary>Moves to a day, with the button down or between the two clicks of a period.</summary>
        internal void MoveTo(DateTime? date)
        {
            if (_anchor == null) return;
            if (!_isDragging)
            {
                if (date is { } d && !CanSelect(d)) date = null;
                if (_hover == date) return;
                _hover = date;
                UpdateDays();
                return;
            }

            if (date is not { } target || target == _focusDate || !CanSelect(target)) return;
            _focusDate = target;
            _dragMoved = true;
            if (IsRange) Change(() => SetRange(_anchor, target));
            else
            {
                _lastClicked = target;
                SelectUntil(target);
            }
        }

        /// <summary>Releases the button.</summary>
        internal void EndSelect()
        {
            if (!_isDragging) return;
            _isDragging = false;
            // 範囲の1回目のクリックだけは、次のクリックを待つ
            if (!IsRange || _isSecondClick || _dragMoved) _anchor = null;
            UpdateDays();
            if (IsRange && _anchor == null) RangeCompleted?.Invoke(this, EventArgs.Empty);
        }

        private void SelectUntil(DateTime date)
        {
            var dates = new HashSet<DateTime>(_datesBefore);
            var (from, to) = _anchor!.Value <= date ? (_anchor.Value, date) : (date, _anchor.Value);
            for (int i = 0; i <= (to - from).Days; i++)
            {
                var day = from.AddDays(i);
                if (!_isAdding) dates.Remove(day);
                else if (CanSelect(day)) dates.Add(day);
            }
            Change(() => SetDates(dates));
        }

        /// <summary>Puts back the period as it was before the first click.</summary>
        private bool CancelSelecting()
        {
            if (_anchor == null) return false;
            var (dates, range) = (_datesBefore, _rangeBefore);
            StopSelecting();
            Change(() =>
            {
                if (IsRange) SetRange(range.Start, range.End);
                else SetDates(dates);
            });
            return true;
        }

        #endregion

        #region months

        private static DateTime MonthOf(DateTime date) => new(date.Year, date.Month, 1);

        private static int MonthNumber(DateTime date) => date.Year * 12 + date.Month - 1;

        private DateTime ClampMonth(int monthNumber)
        {
            int min = MonthNumber(DisplayDateStart ?? DateTime.MinValue);
            int max = Math.Max(min, MonthNumber(DisplayDateEnd ?? DateTime.MaxValue) - MonthCount + 1);
            monthNumber = Math.Clamp(monthNumber, min, max);
            return new DateTime(monthNumber / 12, monthNumber % 12 + 1, 1);
        }

        private DateTime GetFirstMonth()
        {
            var date = DisplayDate
                ?? (IsRange ? RangeStart : SelectedDates is { Count: > 0 } dates ? dates.Min() : null)
                ?? DateTime.Today;
            return ClampMonth(MonthNumber(date));
        }

        private void ShowMonth(int monthNumber) => SetCurrentValue(DisplayDateProperty, ClampMonth(monthNumber));

        private void SetYearView(bool isYearView)
        {
            _yearViewYear = GetFirstMonth().Year;
            SetValue(IsYearViewPropertyKey, isYearView);
            Refresh();
        }

        private void OnButtonClick(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is not ButtonBase button || button is MultiCalendarDay) return;
            e.Handled = true;
            if (!CanChangeMonth) return;

            int step = button == _next ? 1 : button == _previous ? -1 : 0;
            if (step != 0)
            {
                if (!IsYearView) ShowMonth(MonthNumber(GetFirstMonth()) + step);
                else
                {
                    _yearViewYear += step;
                    Refresh();
                }
            }
            else if (button.DataContext is YearMonth month)
            {
                ShowMonth(MonthNumber(month.Month));
                SetYearView(false);
            }
            else SetYearView(!IsYearView);
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _months = GetTemplateChild("PART_Months") as Panel;
            _titles = GetTemplateChild("PART_Titles") as ItemsControl;
            _yearMonths = GetTemplateChild("PART_YearMonths") as ItemsControl;
            _previous = GetTemplateChild("PART_PreviousButton") as ButtonBase;
            _next = GetTemplateChild("PART_NextButton") as ButtonBase;
            _days.Clear();
            _dayNames.Clear();
            Refresh();
        }

        private void BuildMonths(Panel months)
        {
            months.Children.Clear();
            _days.Clear();
            _dayNames.Clear();
            for (int m = 0; m < MonthCount; m++)
            {
                var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(m == 0 ? 0 : 8, 0, m == MonthCount - 1 ? 0 : 8, 0) };
                for (int i = 0; i < 7; i++)
                {
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var name = new TextBlock { FontSize = 11, Margin = new Thickness(0, 2, 0, 4), HorizontalAlignment = HorizontalAlignment.Center };
                    name.SetResourceReference(TextBlock.ForegroundProperty, "FrostNova.Brush.TextSub");
                    Grid.SetColumn(name, i);
                    grid.Children.Add(name);
                    _dayNames.Add(name);
                }
                for (int i = 0; i < 42; i++)
                {
                    var day = new MultiCalendarDay { Owner = this };
                    Grid.SetColumn(day, i % 7);
                    Grid.SetRow(day, i / 7 + 1);
                    grid.Children.Add(day);
                    _days.Add(day);
                }
                months.Children.Add(grid);
            }
        }

        /// <summary>Culture of the shown names. It is the one the other built-in texts use, with the days of this calendar.</summary>
        private static CultureInfo GetCulture()
        {
            var culture = (CultureInfo)CultureInfo.CurrentUICulture.Clone();
            if (culture.DateTimeFormat.Calendar is not GregorianCalendar)
            {
                var gregorian = culture.OptionalCalendars.OfType<GregorianCalendar>().FirstOrDefault();
                if (gregorian == null) return CultureInfo.InvariantCulture;
                culture.DateTimeFormat.Calendar = gregorian;
            }
            return culture;
        }

        private void Refresh()
        {
            if (_months == null) return;
            if (_days.Count != MonthCount * 42) BuildMonths(_months);

            var culture = GetCulture();
            var format = culture.DateTimeFormat;
            var firstMonth = GetFirstMonth();
            int firstDay = (int)(FirstDayOfWeek ?? CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek);
            var today = DateTime.Today;

            for (int i = 0; i < _dayNames.Count; i++) _dayNames[i].Text = format.AbbreviatedDayNames[(firstDay + i) % 7];

            for (int i = 0; i < _days.Count; i++)
            {
                int number = MonthNumber(firstMonth) + i / 42;
                var day = _days[i];
                // 月が範囲外（上限が近いとき）なら空にする
                if (number > MonthNumber(DateTime.MaxValue))
                {
                    day.Visibility = Visibility.Hidden;
                    continue;
                }
                var month = new DateTime(number / 12, number % 12 + 1, 1);
                int offset = i % 42 - ((int)month.DayOfWeek - firstDay + 7) % 7;
                long ticks = month.Ticks + offset * TimeSpan.TicksPerDay;
                bool exists = ticks >= 0 && ticks <= DateTime.MaxValue.Ticks;
                var date = exists ? new DateTime(ticks) : default;
                bool inMonth = exists && date.Month == month.Month;

                // 複数の月を並べるときは同じ日が2か所に出ないよう、月を固定しているときは選べないよう、前後の月の日を隠す
                day.Visibility = inMonth || (exists && MonthCount == 1 && CanChangeMonth) ? Visibility.Visible : Visibility.Hidden;
                day.Date = date;
                day.IsInactive = !inMonth;
                day.IsToday = exists && date == today;
                day.Content = date.Day.ToString(culture);
                AutomationProperties.SetName(day, date.ToString("D", culture));
            }

            if (_titles != null)
            {
                string yearFormat = format.YearMonthPattern.Contains("yyyy年") ? "yyyy年" : "yyyy";
                _titles.ItemsSource = IsYearView
                    ? [new DateTime(_yearViewYear, 1, 1).ToString(yearFormat, culture)]
                    : Enumerable.Range(0, MonthCount).Select(i => MonthNumber(firstMonth) + i)
                        .Select(n => n > MonthNumber(DateTime.MaxValue) ? "" : new DateTime(n / 12, n % 12 + 1, 1).ToString("Y", culture)).ToArray();
            }

            int min = MonthNumber(DisplayDateStart ?? DateTime.MinValue), max = MonthNumber(DisplayDateEnd ?? DateTime.MaxValue);
            if (_yearMonths != null)
            {
                _yearMonths.ItemsSource = !IsYearView ? null : Enumerable.Range(0, 12).Select(i =>
                {
                    var month = new DateTime(_yearViewYear, i + 1, 1);
                    int number = MonthNumber(month);
                    return new YearMonth(format.AbbreviatedMonthNames[i], month, month == firstMonth, number >= min && number <= max);
                }).ToArray();
            }

            int first = MonthNumber(firstMonth);
            if (_previous != null) _previous.IsEnabled = IsYearView ? _yearViewYear > min / 12 : first > min;
            if (_next != null) _next.IsEnabled = IsYearView ? _yearViewYear < max / 12 : first + MonthCount - 1 < max;

            UpdateDays();
        }

        /// <summary>Shows the selection on the days.</summary>
        private void UpdateDays()
        {
            if (_days.Count == 0) return;

            var dates = IsRange ? null : SelectedDates?.Select(d => d.Date).ToHashSet();
            var disabled = DisabledDates?.Select(d => d.Date).ToHashSet();
            DateTime? start = null, end = null;
            if (IsRange)
            {
                start = (RangeStart ?? RangeEnd)?.Date;
                end = (RangeEnd ?? RangeStart)?.Date;
                if (start > end) (start, end) = (end, start);
            }
            // 1回目のクリックのあとは、マウスの位置までを仮に示す
            var (shownStart, shownEnd) = (start, end);
            if (_hover != null && _anchor != null)
                (shownStart, shownEnd) = _anchor <= _hover ? (_anchor, _hover) : (_hover, _anchor);

            var tabStop = FindTabStop();
            foreach (var day in _days)
            {
                var date = day.Date;
                bool isShown = day.Visibility == Visibility.Visible;
                day.SetCurrentValue(ToggleButton.IsCheckedProperty,
                    isShown && (dates != null ? dates.Contains(date) : date >= start && date <= end));
                day.RangePart = !isShown || !(date >= shownStart && date <= shownEnd) ? MultiCalendarRangePart.None
                    : shownStart == shownEnd ? MultiCalendarRangePart.Single
                    : date == shownStart ? MultiCalendarRangePart.Start
                    : date == shownEnd ? MultiCalendarRangePart.End
                    : MultiCalendarRangePart.Middle;
                day.IsBlackedOut = disabled?.Contains(date) == true
                    || date < (DisplayDateStart?.Date ?? DateTime.MinValue) || date > (DisplayDateEnd?.Date ?? DateTime.MaxValue);
                day.IsTabStop = day == tabStop;
            }
        }

        #endregion

        #region mouse and keyboard

        private MultiCalendarDay? FindDay(DateTime? date)
            => _days.FirstOrDefault(d => d.Date == date && !d.IsInactive && d.Visibility == Visibility.Visible);

        // Tab で入る日。最後に操作した日、選択、今日の順で、見えているものを選ぶ。
        private MultiCalendarDay? FindTabStop()
            => FindDay(_focusDate)
               ?? (IsRange ? FindDay(RangeStart?.Date) : SelectedDates?.Order().Select(d => FindDay(d.Date)).FirstOrDefault(d => d != null))
               ?? FindDay(DateTime.Today)
               ?? _days.FirstOrDefault(d => !d.IsInactive && d.Visibility == Visibility.Visible);

        private static MultiCalendarDay? DayAt(DependencyObject? source)
        {
            while (source is not (null or MultiCalendarDay))
                source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            return source as MultiCalendarDay;
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonDown(e);
            if (DayAt(e.OriginalSource as DependencyObject) is not { } day) return;

            e.Handled = true;
            day.Focus();
            BeginSelect(day.Date, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            if (_isDragging) CaptureMouse();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_anchor == null || _months == null) return;
            MoveTo(DayAt(_months.InputHitTest(e.GetPosition(_months)) as DependencyObject)?.Date);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_isDragging) MoveTo(null);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!_isDragging) return;
            e.Handled = true;
            EndSelect();
            ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (e.OriginalSource == this) EndSelect();
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            if (e.OriginalSource == this) FindTabStop()?.Focus();
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (!e.Handled) e.Handled = HandleKey(e.Key, Keyboard.Modifiers);
        }

        internal bool HandleKey(Key key, ModifierKeys modifiers)
        {
            if (key == Key.Escape)
            {
                if (CancelSelecting()) return true;
                if (!IsYearView) return false; // ダイアログの Esc はそのまま通す
                SetYearView(false);
                return true;
            }
            if (IsYearView || _isDragging || FindTabStop() is not { } current) return false;

            var date = current.Date;
            bool ctrl = modifiers == ModifierKeys.Control;
            if (key is Key.Space or Key.Enter && (modifiers is ModifierKeys.None or ModifierKeys.Shift))
            {
                BeginSelect(date, modifiers == ModifierKeys.Shift);
                EndSelect();
                return true;
            }
            if (modifiers != ModifierKeys.None && !(ctrl && (key is Key.PageUp or Key.PageDown))) return false;

            // 右から左に書く言語では、左右の見た目が逆になる
            int right = FlowDirection == FlowDirection.RightToLeft ? -1 : 1;
            try
            {
                switch (key)
                {
                    case Key.Left: date = date.AddDays(-right); break;
                    case Key.Right: date = date.AddDays(right); break;
                    case Key.Up: date = date.AddDays(-7); break;
                    case Key.Down: date = date.AddDays(7); break;
                    case Key.PageUp: date = date.AddMonths(ctrl ? -12 : -1); break;
                    case Key.PageDown: date = date.AddMonths(ctrl ? 12 : 1); break;
                    case Key.Home: date = MonthOf(date); break;
                    case Key.End: date = MonthOf(date).AddDays(DateTime.DaysInMonth(date.Year, date.Month) - 1); break;
                    default: return false;
                }
            }
            catch (ArgumentOutOfRangeException)
            {
                return true; // 表せる日付の端
            }

            if (date < DisplayDateStart?.Date) date = DisplayDateStart.Value.Date;
            if (date > DisplayDateEnd?.Date) date = DisplayDateEnd.Value.Date;
            MoveFocus(date);
            return true;
        }

        private void MoveFocus(DateTime date)
        {
            int first = MonthNumber(GetFirstMonth()), month = MonthNumber(date);
            if (!CanChangeMonth && (month < first || month >= first + MonthCount)) return;

            bool hadFocus = IsKeyboardFocusWithin;
            _focusDate = date;
            if (month < first) ShowMonth(month);
            else if (month >= first + MonthCount) ShowMonth(month - MonthCount + 1);
            if (_anchor != null) MoveTo(date);
            UpdateDays();
            if (hadFocus) FindDay(date)?.Focus();
        }

        #endregion
    }

    /// <summary>Place of a day in the period of a <see cref="MultiCalendar"/>.</summary>
    public enum MultiCalendarRangePart
    {
        None,
        /// <summary>The period is this day only.</summary>
        Single,
        Start,
        Middle,
        End,
    }

    /// <summary>A day of a <see cref="MultiCalendar"/>. IsChecked tells whether it is selected.</summary>
    public class MultiCalendarDay : ToggleButton
    {
        static MultiCalendarDay()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(MultiCalendarDay), new FrameworkPropertyMetadata(typeof(MultiCalendarDay)));
        }

        internal MultiCalendar? Owner { get; init; }

        public DateTime Date { get; internal set; }

        private static readonly DependencyPropertyKey IsTodayPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsToday),
            typeof(bool), typeof(MultiCalendarDay), new PropertyMetadata(false));
        public static readonly DependencyProperty IsTodayProperty = IsTodayPropertyKey.DependencyProperty;
        public bool IsToday { get => (bool)GetValue(IsTodayProperty); internal set => SetValue(IsTodayPropertyKey, value); }

        private static readonly DependencyPropertyKey IsInactivePropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsInactive),
            typeof(bool), typeof(MultiCalendarDay), new PropertyMetadata(false));
        public static readonly DependencyProperty IsInactiveProperty = IsInactivePropertyKey.DependencyProperty;
        /// <summary>Whether the day belongs to the month before or after the shown one.</summary>
        public bool IsInactive { get => (bool)GetValue(IsInactiveProperty); internal set => SetValue(IsInactivePropertyKey, value); }

        private static readonly DependencyPropertyKey IsBlackedOutPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsBlackedOut),
            typeof(bool), typeof(MultiCalendarDay), new PropertyMetadata(false));
        public static readonly DependencyProperty IsBlackedOutProperty = IsBlackedOutPropertyKey.DependencyProperty;
        /// <summary>Whether the day cannot be selected.</summary>
        public bool IsBlackedOut { get => (bool)GetValue(IsBlackedOutProperty); internal set => SetValue(IsBlackedOutPropertyKey, value); }

        private static readonly DependencyPropertyKey RangePartPropertyKey = DependencyProperty.RegisterReadOnly(nameof(RangePart),
            typeof(MultiCalendarRangePart), typeof(MultiCalendarDay), new PropertyMetadata(MultiCalendarRangePart.None));
        public static readonly DependencyProperty RangePartProperty = RangePartPropertyKey.DependencyProperty;
        public MultiCalendarRangePart RangePart { get => (MultiCalendarRangePart)GetValue(RangePartProperty); internal set => SetValue(RangePartPropertyKey, value); }

        // 読み上げソフトなどからの操作。マウスとキーはカレンダーが先に受け取る。
        protected override void OnToggle()
        {
            Owner?.BeginSelect(Date);
            Owner?.EndSelect();
        }
    }
}
