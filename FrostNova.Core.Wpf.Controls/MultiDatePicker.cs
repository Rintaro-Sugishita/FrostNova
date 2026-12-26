using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FrostNova.Core.Wpf.Controls.Theming;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Shows the selected days as tags, or the selected period, next to an icon that opens a <see cref="MultiCalendar"/>.
    /// Days in a row share one tag. Only the icon is shown when <see cref="ShowsSelection"/> is false.
    /// </summary>
    [TemplatePart(Name = "PART_Calendar", Type = typeof(MultiCalendar))]
    [TemplatePart(Name = "PART_Items", Type = typeof(ItemsControl))]
    [TemplatePart(Name = "PART_Display", Type = typeof(UIElement))]
    [TemplatePart(Name = "PART_Button", Type = typeof(ButtonBase))]
    [TemplatePart(Name = "PART_ClearButton", Type = typeof(ButtonBase))]
    [TemplatePart(Name = "PART_CloseButton", Type = typeof(ButtonBase))]
    public class MultiDatePicker : Control
    {
        internal sealed record DateGroup(DateTime From, DateTime To, string Text);

        private MultiCalendar? _calendar;
        private ItemsControl? _items;
        private UIElement? _display;
        private ButtonBase? _button, _clear, _close;
        private bool _isDisplayPressed;

        static MultiDatePicker()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(MultiDatePicker), new FrameworkPropertyMetadata(typeof(MultiDatePicker)));
            IsTabStopProperty.OverrideMetadata(typeof(MultiDatePicker), new FrameworkPropertyMetadata(false));
        }

        public MultiDatePicker()
        {
            ControlTheme.Follow(this);
            AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnButtonClick));
            // 変更を通知しないリストでも、カレンダーで選べば表示が変わるようにする
            SelectionChanged += (_, _) => UpdateDisplay();
        }

        #region properties

        /// <inheritdoc cref="MultiCalendar.SelectionMode"/>
        public MultiCalendarSelectionMode SelectionMode
        {
            get => (MultiCalendarSelectionMode)GetValue(SelectionModeProperty);
            set => SetValue(SelectionModeProperty, value);
        }
        public static readonly DependencyProperty SelectionModeProperty = MultiCalendar.SelectionModeProperty.AddOwner(typeof(MultiDatePicker),
            new PropertyMetadata(MultiCalendarSelectionMode.Multiple, OnDisplayPropertyChanged));

        /// <inheritdoc cref="MultiCalendar.SelectedDates"/>
        public IList<DateTime>? SelectedDates
        {
            get => (IList<DateTime>?)GetValue(SelectedDatesProperty);
            set => SetValue(SelectedDatesProperty, value);
        }
        public static readonly DependencyProperty SelectedDatesProperty = MultiCalendar.SelectedDatesProperty.AddOwner(typeof(MultiDatePicker),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((MultiDatePicker)d).OnSelectedDatesChanged(e)));

        /// <inheritdoc cref="MultiCalendar.RangeStart"/>
        public DateTime? RangeStart
        {
            get => (DateTime?)GetValue(RangeStartProperty);
            set => SetValue(RangeStartProperty, value);
        }
        public static readonly DependencyProperty RangeStartProperty = MultiCalendar.RangeStartProperty.AddOwner(typeof(MultiDatePicker),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnDisplayPropertyChanged));

        /// <inheritdoc cref="MultiCalendar.RangeEnd"/>
        public DateTime? RangeEnd
        {
            get => (DateTime?)GetValue(RangeEndProperty);
            set => SetValue(RangeEndProperty, value);
        }
        public static readonly DependencyProperty RangeEndProperty = MultiCalendar.RangeEndProperty.AddOwner(typeof(MultiDatePicker),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnDisplayPropertyChanged));

        /// <summary>A day in the month shown when the calendar opens. While it is null, that is the month of the selection or of today.</summary>
        public DateTime? DisplayDate
        {
            get => (DateTime?)GetValue(DisplayDateProperty);
            set => SetValue(DisplayDateProperty, value);
        }
        public static readonly DependencyProperty DisplayDateProperty = MultiCalendar.DisplayDateProperty.AddOwner(typeof(MultiDatePicker),
            new FrameworkPropertyMetadata(null, (d, _) => ((MultiDatePicker)d)._calendar?.Restart(((MultiDatePicker)d).DisplayDate)));

        /// <inheritdoc cref="MultiCalendar.CanChangeMonth"/>
        public bool CanChangeMonth
        {
            get => (bool)GetValue(CanChangeMonthProperty);
            set => SetValue(CanChangeMonthProperty, value);
        }
        public static readonly DependencyProperty CanChangeMonthProperty = MultiCalendar.CanChangeMonthProperty.AddOwner(typeof(MultiDatePicker), new PropertyMetadata(true));

        /// <inheritdoc cref="MultiCalendar.DisplayDateStart"/>
        public DateTime? DisplayDateStart
        {
            get => (DateTime?)GetValue(DisplayDateStartProperty);
            set => SetValue(DisplayDateStartProperty, value);
        }
        public static readonly DependencyProperty DisplayDateStartProperty = MultiCalendar.DisplayDateStartProperty.AddOwner(typeof(MultiDatePicker), new PropertyMetadata(null));

        /// <inheritdoc cref="MultiCalendar.DisplayDateEnd"/>
        public DateTime? DisplayDateEnd
        {
            get => (DateTime?)GetValue(DisplayDateEndProperty);
            set => SetValue(DisplayDateEndProperty, value);
        }
        public static readonly DependencyProperty DisplayDateEndProperty = MultiCalendar.DisplayDateEndProperty.AddOwner(typeof(MultiDatePicker), new PropertyMetadata(null));

        /// <inheritdoc cref="MultiCalendar.DisabledDates"/>
        public IEnumerable<DateTime>? DisabledDates
        {
            get => (IEnumerable<DateTime>?)GetValue(DisabledDatesProperty);
            set => SetValue(DisabledDatesProperty, value);
        }
        public static readonly DependencyProperty DisabledDatesProperty = MultiCalendar.DisabledDatesProperty.AddOwner(typeof(MultiDatePicker), new PropertyMetadata(null));

        /// <inheritdoc cref="MultiCalendar.MonthCount"/>
        public int MonthCount
        {
            get => (int)GetValue(MonthCountProperty);
            set => SetValue(MonthCountProperty, value);
        }
        public static readonly DependencyProperty MonthCountProperty = MultiCalendar.MonthCountProperty.AddOwner(typeof(MultiDatePicker), new PropertyMetadata(1));

        /// <inheritdoc cref="MultiCalendar.FirstDayOfWeek"/>
        public DayOfWeek? FirstDayOfWeek
        {
            get => (DayOfWeek?)GetValue(FirstDayOfWeekProperty);
            set => SetValue(FirstDayOfWeekProperty, value);
        }
        public static readonly DependencyProperty FirstDayOfWeekProperty = MultiCalendar.FirstDayOfWeekProperty.AddOwner(typeof(MultiDatePicker), new PropertyMetadata(null));

        /// <summary>Format of the shown days, like "M/d". The short date of the current culture when it is null.</summary>
        public string? DateFormat
        {
            get => (string?)GetValue(DateFormatProperty);
            set => SetValue(DateFormatProperty, value);
        }
        public static readonly DependencyProperty DateFormatProperty = DependencyProperty.Register(nameof(DateFormat), typeof(string),
            typeof(MultiDatePicker), new PropertyMetadata(null, OnDisplayPropertyChanged));

        /// <summary>Whether the selection is shown next to the icon. Set it to false to show it elsewhere.</summary>
        public bool ShowsSelection
        {
            get => (bool)GetValue(ShowsSelectionProperty);
            set => SetValue(ShowsSelectionProperty, value);
        }
        public static readonly DependencyProperty ShowsSelectionProperty = DependencyProperty.Register(nameof(ShowsSelection), typeof(bool),
            typeof(MultiDatePicker), new PropertyMetadata(true));

        /// <summary>Shown while nothing is selected.</summary>
        public string? Placeholder
        {
            get => (string?)GetValue(PlaceholderProperty);
            set => SetValue(PlaceholderProperty, value);
        }
        public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(nameof(Placeholder), typeof(string), typeof(MultiDatePicker));

        public bool IsDropDownOpen
        {
            get => (bool)GetValue(IsDropDownOpenProperty);
            set => SetValue(IsDropDownOpenProperty, value);
        }
        public static readonly DependencyProperty IsDropDownOpenProperty = DependencyProperty.Register(nameof(IsDropDownOpen), typeof(bool),
            typeof(MultiDatePicker), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((MultiDatePicker)d).OnIsDropDownOpenChanged((bool)e.NewValue)));

        private static readonly DependencyPropertyKey HasSelectionPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasSelection),
            typeof(bool), typeof(MultiDatePicker), new PropertyMetadata(false));
        public static readonly DependencyProperty HasSelectionProperty = HasSelectionPropertyKey.DependencyProperty;
        public bool HasSelection => (bool)GetValue(HasSelectionProperty);

        // カレンダーが起こすイベントが、そのままここまで上がってくる
        public static readonly RoutedEvent SelectionChangedEvent = MultiCalendar.SelectionChangedEvent.AddOwner(typeof(MultiDatePicker));
        /// <inheritdoc cref="MultiCalendar.SelectionChanged"/>
        public event RoutedEventHandler SelectionChanged
        {
            add => AddHandler(SelectionChangedEvent, value);
            remove => RemoveHandler(SelectionChangedEvent, value);
        }

        private static void OnDisplayPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((MultiDatePicker)d).UpdateDisplay();

        private void OnSelectedDatesChanged(DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is INotifyCollectionChanged old) CollectionChangedEventManager.RemoveHandler(old, OnDatesCollectionChanged);
            if (e.NewValue is INotifyCollectionChanged current) CollectionChangedEventManager.AddHandler(current, OnDatesCollectionChanged);
            UpdateDisplay();
        }

        private void OnDatesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateDisplay();

        #endregion

        public override void OnApplyTemplate()
        {
            if (_calendar != null) _calendar.RangeCompleted -= OnRangeCompleted;
            if (_display != null)
            {
                _display.MouseLeftButtonDown -= OnDisplayMouseDown;
                _display.MouseLeftButtonUp -= OnDisplayMouseUp;
            }
            base.OnApplyTemplate();

            _calendar = GetTemplateChild("PART_Calendar") as MultiCalendar;
            _items = GetTemplateChild("PART_Items") as ItemsControl;
            _display = GetTemplateChild("PART_Display") as UIElement;
            _button = GetTemplateChild("PART_Button") as ButtonBase;
            _clear = GetTemplateChild("PART_ClearButton") as ButtonBase;
            _close = GetTemplateChild("PART_CloseButton") as ButtonBase;
            if (_calendar != null) _calendar.RangeCompleted += OnRangeCompleted;
            if (_display != null)
            {
                _display.MouseLeftButtonDown += OnDisplayMouseDown;
                _display.MouseLeftButtonUp += OnDisplayMouseUp;
            }
            UpdateDisplay();
        }

        #region display

        private void UpdateDisplay()
        {
            var groups = GetGroups();
            SetValue(HasSelectionPropertyKey, groups.Count > 0);
            // 1日ごとの通知で作り直さないよう、変わったときだけ入れ替える
            if (_items != null && !(_items.ItemsSource is List<DateGroup> old && old.SequenceEqual(groups))) _items.ItemsSource = groups;
        }

        /// <summary>The shown tags. Days in a row are put together.</summary>
        internal List<DateGroup> GetGroups()
        {
            var groups = new List<DateGroup>();
            if (SelectionMode == MultiCalendarSelectionMode.Range)
            {
                if ((RangeStart ?? RangeEnd)?.Date is { } start && (RangeEnd ?? RangeStart)?.Date is { } end)
                    groups.Add(start <= end ? Create(start, end) : Create(end, start));
                return groups;
            }

            DateTime? from = null, to = null;
            foreach (var date in (SelectedDates ?? []).Select(d => d.Date).Distinct().Order())
            {
                if (from != null && (date - to!.Value).Days > 1)
                {
                    groups.Add(Create(from.Value, to.Value));
                    from = null;
                }
                from ??= date;
                to = date;
            }
            if (from != null) groups.Add(Create(from.Value, to!.Value));
            return groups;

            DateGroup Create(DateTime first, DateTime last)
            {
                string format = string.IsNullOrEmpty(DateFormat) ? "d" : DateFormat;
                string text = first.ToString(format, CultureInfo.CurrentCulture);
                if (first != last) text += ControlText.RangeSeparator + last.ToString(format, CultureInfo.CurrentCulture);
                return new DateGroup(first, last, text);
            }
        }

        #endregion

        #region operations

        private void OnButtonClick(object sender, RoutedEventArgs e)
        {
            var source = e.OriginalSource as ButtonBase;
            if (source == _button) SetCurrentValue(IsDropDownOpenProperty, true);
            else if (source == _close) SetCurrentValue(IsDropDownOpenProperty, false);
            else if (source == _clear) _calendar?.ClearSelection();
            else if (source?.DataContext is DateGroup group) _calendar?.RemoveDates(group.From, group.To);
            else return;
            e.Handled = true;
        }

        private void OnDisplayMouseDown(object sender, MouseButtonEventArgs e) => _isDisplayPressed = true;

        private void OnDisplayMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDisplayPressed) SetCurrentValue(IsDropDownOpenProperty, true);
            _isDisplayPressed = false;
        }

        private void OnRangeCompleted(object? sender, EventArgs e) => SetCurrentValue(IsDropDownOpenProperty, false);

        private void OnIsDropDownOpenChanged(bool isOpen)
        {
            if (_calendar == null) return;
            if (isOpen)
            {
                _calendar.Restart(DisplayDate);
                // ポップアップの中身ができてからフォーカスを移す
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (IsDropDownOpen) _calendar?.Focus(); });
            }
            else
            {
                bool hadFocus = _calendar.IsKeyboardFocusWithin || _clear?.IsKeyboardFocused == true || _close?.IsKeyboardFocused == true;
                _calendar.Restart(DisplayDate);
                if (hadFocus) _button?.Focus();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!e.Handled) e.Handled = HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        }

        internal bool HandleKey(Key key, ModifierKeys modifiers)
        {
            bool isToggle = key == Key.F4 && modifiers == ModifierKeys.None || key is Key.Up or Key.Down && modifiers == ModifierKeys.Alt;
            if (!isToggle && !(key == Key.Escape && IsDropDownOpen)) return false;
            SetCurrentValue(IsDropDownOpenProperty, !IsDropDownOpen);
            return true;
        }

        #endregion
    }
}
