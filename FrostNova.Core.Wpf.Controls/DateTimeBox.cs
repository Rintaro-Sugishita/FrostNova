using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.Behaviors;
using FrostNova.Core.Wpf.Controls.Theming;
using FrostNova.Core.Wpf.Fields;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Text box for a date, a time, both, or a part of them, in any <see cref="Format"/>. It has a calendar when the format has a whole
    /// date, and a clock when it has hours and minutes. F4 and Alt+Down open the calendar.
    /// </summary>
    [TemplatePart(Name = "PART_CalendarButton", Type = typeof(ButtonBase))]
    [TemplatePart(Name = "PART_Calendar", Type = typeof(Calendar))]
    public class DateTimeBox : TextBox
    {
        static DateTimeBox()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(DateTimeBox), new FrameworkPropertyMetadata(typeof(DateTimeBox)));
            IsUndoEnabledProperty.OverrideMetadata(typeof(DateTimeBox), new FrameworkPropertyMetadata(false)); // 書式を整えるたびに履歴が増えるため
        }

        private DateTimeTextFormat _format = new("yyyy/MM/dd");
        private ButtonBase? _button;
        private Calendar? _calendar;
        private bool _isShowing;

        public DateTimeBox()
        {
            ControlTheme.Follow(this);
            LostFocus += (_, _) => Commit();
            InputMethod.SetIsInputMethodEnabled(this, false);
            ApplyFormat();
        }

        #region properties

        /// <summary>
        /// A <see cref="DateTime"/>, a <see cref="TimeSpan"/>, a text in the format, or a number where the format has a single part, such as d.
        /// What the format does not show, such as the year of MM/dd, stays as it is.
        /// </summary>
        public object? Value
        {
            get => GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(object), typeof(DateTimeBox),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((DateTimeBox)d).Show()));

        /// <summary>The format, as described at <see cref="DateTimeTextFormat"/>, such as "yyyy年M月d日(ddd)" or "HH:mm".</summary>
        public string Format
        {
            get => (string)GetValue(FormatProperty);
            set => SetValue(FormatProperty, value);
        }
        public static readonly DependencyProperty FormatProperty = DependencyProperty.Register(nameof(Format), typeof(string), typeof(DateTimeBox),
            new PropertyMetadata("yyyy/MM/dd", (d, e) =>
            {
                var box = (DateTimeBox)d;
                box._format = new DateTimeTextFormat((string)e.NewValue);
                box.ApplyFormat();
            }));

        /// <summary>The step of the minutes in the list of the clock.</summary>
        public int MinuteSpan
        {
            get => (int)GetValue(MinuteSpanProperty);
            set => SetValue(MinuteSpanProperty, value);
        }
        public static readonly DependencyProperty MinuteSpanProperty = DependencyProperty.Register(nameof(MinuteSpan), typeof(int), typeof(DateTimeBox), new PropertyMetadata(5));

        public bool IsCalendarOpen
        {
            get => (bool)GetValue(IsCalendarOpenProperty);
            set => SetValue(IsCalendarOpenProperty, value);
        }
        public static readonly DependencyProperty IsCalendarOpenProperty = DependencyProperty.Register(nameof(IsCalendarOpen), typeof(bool), typeof(DateTimeBox),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((DateTimeBox)d).OnCalendarOpenChanged((bool)e.NewValue)));

        private static readonly DependencyPropertyKey HasCalendarKey = DependencyProperty.RegisterReadOnly(nameof(HasCalendar), typeof(bool), typeof(DateTimeBox), new PropertyMetadata(false));
        public static readonly DependencyProperty HasCalendarProperty = HasCalendarKey.DependencyProperty;
        public bool HasCalendar => (bool)GetValue(HasCalendarProperty);

        private static readonly DependencyPropertyKey HasClockKey = DependencyProperty.RegisterReadOnly(nameof(HasClock), typeof(bool), typeof(DateTimeBox), new PropertyMetadata(false));
        public static readonly DependencyProperty HasClockProperty = HasClockKey.DependencyProperty;
        public bool HasClock => (bool)GetValue(HasClockProperty);

        private static readonly DependencyPropertyKey HasSecondsKey = DependencyProperty.RegisterReadOnly(nameof(HasSeconds), typeof(bool), typeof(DateTimeBox), new PropertyMetadata(false));
        public static readonly DependencyProperty HasSecondsProperty = HasSecondsKey.DependencyProperty;
        public bool HasSeconds => (bool)GetValue(HasSecondsProperty);

        // 時計とやり取りする時刻。値の型(DateTime など)に関係なく TimeSpan にする
        internal static readonly DependencyProperty ClockTimeProperty = DependencyProperty.Register("ClockTime", typeof(object), typeof(DateTimeBox),
            new FrameworkPropertyMetadata(null, (d, e) => ((DateTimeBox)d).OnClockTimeChanged(e.NewValue)));
        internal object? ClockTime
        {
            get => GetValue(ClockTimeProperty);
            set => SetValue(ClockTimeProperty, value);
        }

        #endregion

        private void ApplyFormat()
        {
            SetValue(HasCalendarKey, _format.HasDate);
            SetValue(HasClockKey, _format.HasTime);
            SetValue(HasSecondsKey, _format.HasSeconds);
            // よくある書式では、あり得ない月日や時刻を入力中に止められる
            var type = _format.FindType();
            TextBoxInput.SetDateTimeFormat(this, type);
            TextBoxInput.SetFormatType(this, type == DateTimeFormatType.None ? InputFormatType.None : InputFormatType.DateTime);
            TextBoxBehaviors.SetEnableTextInputLimit(this, type != DateTimeFormatType.None);
            Show();
        }

        private void Show()
        {
            _isShowing = true;
            try
            {
                Text = _format.ToText(Value);
                if (_format.HasTime) SetCurrentValue(ClockTimeProperty, Value == null ? null : _format.ToDateTime(Value)?.TimeOfDay);
            }
            finally { _isShowing = false; }
        }

        /// <summary>Accepts the edited text, or returns to the current value when it is not one.</summary>
        internal void Commit()
        {
            // 触っていなければ書き込まない。文字に出ていない部分(秒など)が消えてしまう
            if (Text == _format.ToText(Value)) return;

            if (string.IsNullOrWhiteSpace(Text))
            {
                if (GetSourceType() is not { IsValueType: true } type || Nullable.GetUnderlyingType(type) != null) Accept(null);
            }
            else if (_format.TryParse(Text, Value, GetSourceType(), out var value)) Accept(value);
            Show();
        }

        internal void Accept(object? value)
        {
            SetCurrentValue(ValueProperty, value);
            if (BindingOperations.GetBindingExpressionBase(this, ValueProperty) is { IsDirty: true } expression) expression.UpdateSource();
        }

        /// <summary>Accepts a date and time that was chosen, in the type of the value.</summary>
        private void Accept(DateTime chosen)
        {
            var type = GetSourceType();
            type = type == null || type == typeof(object) ? Value is string ? null : Value?.GetType() : Nullable.GetUnderlyingType(type) ?? type;
            Accept(type == typeof(string) ? _format.ToText(chosen) : type == typeof(TimeSpan) ? chosen.TimeOfDay : (object)chosen);
        }

        private Type? GetSourceType() => FieldParts.FindSourceType(this, ValueProperty);

        private void OnClockTimeChanged(object? time)
        {
            if (_isShowing || IsReadOnly || time is not TimeSpan chosen) return;
            Accept(((Value == null ? null : _format.ToDateTime(Value)) ?? DateTime.Today).Date + chosen);
        }

        #region calendar

        public override void OnApplyTemplate()
        {
            if (_button != null) _button.Click -= OnCalendarButtonClick;
            if (_calendar != null)
            {
                _calendar.SelectedDatesChanged -= OnDateChosen;
                _calendar.PreviewMouseUp -= OnCalendarMouseUp;
                _calendar.PreviewKeyDown -= OnCalendarKeyDown;
            }
            base.OnApplyTemplate();
            _button = GetTemplateChild("PART_CalendarButton") as ButtonBase;
            _calendar = GetTemplateChild("PART_Calendar") as Calendar;
            if (_button != null) _button.Click += OnCalendarButtonClick;
            if (_calendar == null) return;
            _calendar.SelectedDatesChanged += OnDateChosen;
            _calendar.PreviewMouseUp += OnCalendarMouseUp;
            _calendar.PreviewKeyDown += OnCalendarKeyDown;
        }

        private void OnCalendarButtonClick(object sender, RoutedEventArgs e) => SetCurrentValue(IsCalendarOpenProperty, true);

        private void OnCalendarOpenChanged(bool isOpen)
        {
            if (_calendar == null) return;
            if (!isOpen)
            {
                if (_calendar.IsKeyboardFocusWithin) Focus();
                return;
            }
            Commit();
            _isShowing = true;
            try
            {
                var date = (Value == null ? null : _format.ToDateTime(Value))?.Date;
                _calendar.DisplayMode = CalendarMode.Month;
                _calendar.SelectedDate = date;
                _calendar.DisplayDate = date ?? DateTime.Today;
            }
            finally { _isShowing = false; }
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (IsCalendarOpen) _calendar.Focus(); });
        }

        private void OnDateChosen(object? sender, SelectionChangedEventArgs e)
        {
            if (_isShowing || _calendar!.SelectedDate is not { } date) return;
            Accept(date.Date + ((Value == null ? null : _format.ToDateTime(Value))?.TimeOfDay ?? TimeSpan.Zero));
        }

        private void OnCalendarMouseUp(object sender, MouseButtonEventArgs e)
        {
            for (var element = e.OriginalSource as DependencyObject; element != null && element != sender; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            {
                if (element is not CalendarDayButton) continue;
                // 日を押したカレンダーはマウスをつかんだままになり、次のクリックが効かなくなる
                Mouse.Capture(null);
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => SetCurrentValue(IsCalendarOpenProperty, false));
                return;
            }
        }

        private void OnCalendarKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is not (Key.Escape or Key.F4) && !(e.Key == Key.Enter && _calendar!.DisplayMode == CalendarMode.Month)) return;
            SetCurrentValue(IsCalendarOpenProperty, false);
            e.Handled = true;
        }

        #endregion

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            bool isDropDownKey = (e.Key == Key.F4 && Keyboard.Modifiers == ModifierKeys.None)
                || (e.Key == Key.System && e.SystemKey == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt);
            if (isDropDownKey && !IsReadOnly && HasCalendar && !IsCalendarOpen)
            {
                SetCurrentValue(IsCalendarOpenProperty, true);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && !IsCalendarOpen) Commit(); // 既定のボタンも働くように、処理済みにはしない
            base.OnPreviewKeyDown(e);
        }

        protected override void OnPreviewTextInput(TextCompositionEventArgs e)
        {
            // 名前(午前など)のない書式では、数字と区切りだけを受け付ける。Enter などの制御文字もここに来る
            if (!_format.HasNames && e.Text.Length > 0 && !char.IsControl(e.Text[0]) && !e.Text.All(c => char.IsAsciiDigit(c) || "/-.: ".Contains(c) || Format.Contains(c)))
                e.Handled = true;
            base.OnPreviewTextInput(e);
        }
    }

    /// <summary>Shows the text of a date or time in a cell that is not edited.</summary>
    internal static class DateTimeText
    {
        public static readonly DependencyProperty FormatProperty = DependencyProperty.RegisterAttached("Format", typeof(DateTimeTextFormat), typeof(DateTimeText));

        public static readonly DependencyProperty ValueProperty = DependencyProperty.RegisterAttached("Value", typeof(object), typeof(DateTimeText),
            new PropertyMetadata(null, (d, e) =>
            {
                string text = ((DateTimeTextFormat)d.GetValue(FormatProperty)).ToText(e.NewValue);
                if (d is CellFace face) face.Text = text; else ((TextBlock)d).Text = text;
            }));
    }
}
