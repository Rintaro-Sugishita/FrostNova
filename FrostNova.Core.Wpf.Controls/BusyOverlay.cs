using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FrostNova.Core.Wpf.Controls.Theming;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Covers its content while <see cref="IsBusy"/> is true. The content cannot be used from the first moment, but the
    /// cover appears only after <see cref="Delay"/>, so that short work does not flicker.
    /// </summary>
    [TemplatePart(Name = "PART_Content", Type = typeof(UIElement))]
    [TemplatePart(Name = "PART_Overlay", Type = typeof(UIElement))]
    [TemplatePart(Name = "PART_CancelButton", Type = typeof(UIElement))]
    public class BusyOverlay : ContentControl
    {
        private readonly DispatcherTimer _timer;
        private UIElement? _content;
        private UIElement? _overlay;
        private UIElement? _cancelButton;
        private IInputElement? _focusBefore;

        static BusyOverlay()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(BusyOverlay), new FrameworkPropertyMetadata(typeof(BusyOverlay)));
            FocusableProperty.OverrideMetadata(typeof(BusyOverlay), new FrameworkPropertyMetadata(false));
        }

        public BusyOverlay()
        {
            ControlTheme.Follow(this);
            _timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
            _timer.Tick += (_, _) => ShowOverlay();
        }

        #region properties

        public bool IsBusy
        {
            get => (bool)GetValue(IsBusyProperty);
            set => SetValue(IsBusyProperty, value);
        }
        public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(nameof(IsBusy), typeof(bool),
            typeof(BusyOverlay), new PropertyMetadata(false, (d, _) => ((BusyOverlay)d).OnIsBusyChanged()));

        /// <summary>What is being done. "Please wait..." when it is not set.</summary>
        public object? Message
        {
            get => GetValue(MessageProperty);
            set => SetValue(MessageProperty, value);
        }
        public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(nameof(Message), typeof(object),
            typeof(BusyOverlay));

        /// <summary>Progress from 0 to 100. A spinning ring is shown when it is null, the default.</summary>
        public double? Progress
        {
            get => (double?)GetValue(ProgressProperty);
            set => SetValue(ProgressProperty, value);
        }
        public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double?),
            typeof(BusyOverlay));

        /// <summary>Shows a cancel button that executes this command.</summary>
        public ICommand? CancelCommand
        {
            get => (ICommand?)GetValue(CancelCommandProperty);
            set => SetValue(CancelCommandProperty, value);
        }
        public static readonly DependencyProperty CancelCommandProperty = DependencyProperty.Register(nameof(CancelCommand),
            typeof(ICommand), typeof(BusyOverlay));

        /// <summary>How long the work goes on before the cover appears. The default is 0.3 seconds.</summary>
        public TimeSpan Delay
        {
            get => (TimeSpan)GetValue(DelayProperty);
            set => SetValue(DelayProperty, value);
        }
        public static readonly DependencyProperty DelayProperty = DependencyProperty.Register(nameof(Delay), typeof(TimeSpan),
            typeof(BusyOverlay), new PropertyMetadata(TimeSpan.FromMilliseconds(300)));

        private static readonly DependencyPropertyKey IsOverlayVisiblePropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsOverlayVisible), typeof(bool), typeof(BusyOverlay), new PropertyMetadata(false));
        public static readonly DependencyProperty IsOverlayVisibleProperty = IsOverlayVisiblePropertyKey.DependencyProperty;
        /// <summary>Whether the cover is shown.</summary>
        public bool IsOverlayVisible => (bool)GetValue(IsOverlayVisibleProperty);

        #endregion

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _content = GetTemplateChild("PART_Content") as UIElement;
            _overlay = GetTemplateChild("PART_Overlay") as UIElement;
            _cancelButton = GetTemplateChild("PART_CancelButton") as UIElement;
            if (IsOverlayVisible && _content != null) _content.IsEnabled = false;
        }

        private void OnIsBusyChanged()
        {
            _timer.Stop();
            if (!IsBusy)
            {
                HideOverlay();
            }
            else if (Delay > TimeSpan.Zero)
            {
                _timer.Interval = Delay;
                _timer.Start();
            }
            else
            {
                ShowOverlay();
            }
        }

        private void ShowOverlay()
        {
            _timer.Stop();
            if (!IsBusy || IsOverlayVisible) return;

            var hadFocus = _content?.IsKeyboardFocusWithin == true;
            _focusBefore = hadFocus ? Keyboard.FocusedElement : null;
            SetValue(IsOverlayVisiblePropertyKey, true);
            if (hadFocus)
            {
                UpdateLayout();
                if (_cancelButton?.Focus() != true) _overlay?.Focus();
            }
            // アクセスキーや既定のボタンでも動かないように、覆っている間は中身を無効にする
            if (_content != null) _content.IsEnabled = false;
        }

        private void HideOverlay()
        {
            if (!IsOverlayVisible) return;

            // 待っている間に利用者が別の場所へ移っていたら、フォーカスを奪わない
            var restore = _overlay?.IsKeyboardFocusWithin == true;
            if (_content != null) _content.IsEnabled = true;
            if (restore) _focusBefore?.Focus();
            _focusBefore = null;
            SetValue(IsOverlayVisiblePropertyKey, false);
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            // 覆いが出る前でも、中身への入力は受け付けない
            if (IsBusy && _content?.IsKeyboardFocusWithin == true) e.Handled = true;
        }

        protected override void OnPreviewTextInput(TextCompositionEventArgs e)
        {
            base.OnPreviewTextInput(e);
            if (IsBusy && _content?.IsKeyboardFocusWithin == true) e.Handled = true;
        }
    }
}
