using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FrostNova.Core.Wpf.Controls.Theming;

namespace FrostNova.Core.Wpf.Controls
{
    public enum ToastKind
    {
        Info,
        Success,
        Warning,
        Error
    }

    /// <summary>Shows short messages in a corner of a window. They disappear by themselves or when clicked, and do not take the focus.</summary>
    public static class Toast
    {
        /// <summary>How long a message is shown when no duration is given.</summary>
        public static TimeSpan DefaultDuration { get; set; } = TimeSpan.FromSeconds(3);

        /// <summary>
        /// Shows a message. It can be called from any thread.
        /// </summary>
        /// <param name="message">The text to be shown.</param>
        /// <param name="kind">Determines the icon and its color.</param>
        /// <param name="duration">
        /// How long it is shown. <see cref="Timeout.InfiniteTimeSpan"/> keeps it until the user closes it.
        /// </param>
        /// <param name="owner">The window to show it in. The active window, or else the main window, when null.</param>
        /// <returns>The message, which can be closed early, or null when there is no window to show it in.</returns>
        public static ToastItem? Show(string message, ToastKind kind = ToastKind.Info, TimeSpan? duration = null, Window? owner = null)
        {
            var dispatcher = owner?.Dispatcher ?? Application.Current?.Dispatcher;
            if (dispatcher == null) return null;
            if (!dispatcher.CheckAccess()) return dispatcher.Invoke(() => Show(message, kind, duration, owner));

            owner ??= Application.Current?.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive) ?? Application.Current?.MainWindow;
            if (owner is not { IsVisible: true, Content: UIElement content }) return null;
            if (ToastHost.Get(content) is not { } host) return null;

            var item = new ToastItem { Content = message, Kind = kind };
            host.Add(item, duration ?? DefaultDuration);
            return item;
        }
    }

    /// <summary>A message shown by <see cref="Toast"/>.</summary>
    [TemplatePart(Name = "PART_CloseButton", Type = typeof(ButtonBase))]
    public class ToastItem : ContentControl
    {
        private readonly DispatcherTimer _timer;
        private readonly TranslateTransform _offset = new(0, 12);
        private bool _isClosing;

        static ToastItem()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(ToastItem), new FrameworkPropertyMetadata(typeof(ToastItem)));
        }

        internal ToastItem()
        {
            ControlTheme.Follow(this);
            _timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
            _timer.Tick += (_, _) => Close();
            RenderTransform = _offset;
            Opacity = 0;
        }

        internal event EventHandler? Closed;

        public ToastKind Kind
        {
            get => (ToastKind)GetValue(KindProperty);
            set => SetValue(KindProperty, value);
        }
        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(ToastKind),
            typeof(ToastItem), new PropertyMetadata(ToastKind.Info));

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (GetTemplateChild("PART_CloseButton") is ButtonBase button) button.Click += (_, _) => Close();
        }

        internal void Open(TimeSpan duration)
        {
            Animate(1, 0, null);
            if (duration > TimeSpan.Zero && duration.TotalMilliseconds < int.MaxValue)
            {
                _timer.Interval = duration;
                if (!IsMouseOver) _timer.Start();
            }
            // 読み上げソフトに知らせる
            Dispatcher.BeginInvoke(() => UIElementAutomationPeer.CreatePeerForElement(this)
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged), DispatcherPriority.Loaded);
        }

        /// <summary>Closes the message before its time is up.</summary>
        public void Close()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(Close);
                return;
            }
            if (_isClosing) return;
            _isClosing = true;
            _timer.Stop();
            Animate(0, 12, () => Closed?.Invoke(this, EventArgs.Empty));
        }

        private void Animate(double opacity, double offset, Action? completed)
        {
            var time = new Duration(TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 180 : 0));
            var fade = new DoubleAnimation(opacity, time);
            if (completed != null) fade.Completed += (_, _) => completed();
            _offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, time) { EasingFunction = new QuadraticEase() });
            BeginAnimation(OpacityProperty, fade);
        }

        // どこを押しても閉じる。× は小さく、狙わないと押せないため
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            // 後ろの部品まで押したことにならないようにする
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            e.Handled = true;
            Close();
        }

        // 読んでいる間は消さない
        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            _timer.Stop();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_isClosing && _timer.Interval > TimeSpan.Zero) _timer.Start();
        }
    }

    /// <summary>Stacks the messages above the content of a window.</summary>
    internal sealed class ToastHost : Adorner
    {
        private const int MaxItems = 5;

        private readonly StackPanel _panel = new()
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12)
        };
        private readonly Grid _root = new();

        private ToastHost(UIElement content) : base(content)
        {
            _root.Children.Add(_panel);
            AddVisualChild(_root);
            AddLogicalChild(_root);
        }

        public static ToastHost? Get(UIElement content)
        {
            if (AdornerLayer.GetAdornerLayer(content) is not { } layer) return null;
            var host = layer.GetAdorners(content)?.OfType<ToastHost>().FirstOrDefault();
            if (host == null)
            {
                host = new ToastHost(content);
                layer.Add(host);
            }
            return host;
        }

        public void Add(ToastItem item, TimeSpan duration)
        {
            item.Closed += (_, _) =>
            {
                _panel.Children.Remove(item);
                if (_panel.Children.Count == 0) AdornerLayer.GetAdornerLayer(AdornedElement)?.Remove(this);
            };
            _panel.Children.Add(item);
            if (_panel.Children.Count > MaxItems) ((ToastItem)_panel.Children[0]).Close();
            item.Open(duration);
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _root;

        protected override Size MeasureOverride(Size constraint)
        {
            var size = AdornedElement.RenderSize;
            _root.Measure(size);
            return size;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _root.Arrange(new Rect(finalSize));
            return finalSize;
        }
    }
}
