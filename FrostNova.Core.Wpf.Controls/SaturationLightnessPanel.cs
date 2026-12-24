using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Two-dimensional panel that selects the saturation (left to right) and the lightness (bottom to top) of one hue.
    /// The mouse and the arrow keys move the selection. Shift or Ctrl makes the arrow keys move ten times as far.
    /// </summary>
    public class SaturationLightnessPanel : FrameworkElement
    {
        private const double Step = 0.01;
        private const double LargeStep = 0.1;
        private const double CornerRadius = 4;
        private const double MarkerRadius = 7;

        private static readonly Brush GrayLayer = Freeze(new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)));
        private static readonly Brush LightnessLayer = Freeze(new LinearGradientBrush(
            new GradientStopCollection
            {
                new GradientStop(Colors.White, 0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.5),
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.5),
                new GradientStop(Colors.Black, 1),
            },
            new Point(0, 0), new Point(0, 1)));
        private static readonly Pen MarkerOutline = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0))), 4));
        private static readonly Pen MarkerRing = Freeze(new Pen(Brushes.White, 2));

        static SaturationLightnessPanel()
        {
            FocusableProperty.OverrideMetadata(typeof(SaturationLightnessPanel), new FrameworkPropertyMetadata(true));
        }

        /// <summary>Gets or sets the fully saturated color of the hue, shown at the middle of the right edge.</summary>
        public Color HueColor
        {
            get => (Color)GetValue(HueColorProperty);
            set => SetValue(HueColorProperty, value);
        }
        public static readonly DependencyProperty HueColorProperty = DependencyProperty.Register(
            nameof(HueColor), typeof(Color), typeof(SaturationLightnessPanel),
            new FrameworkPropertyMetadata(Colors.Red, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>Gets or sets the saturation, from 0 to 1.</summary>
        public double Saturation
        {
            get => (double)GetValue(SaturationProperty);
            set => SetValue(SaturationProperty, value);
        }
        public static readonly DependencyProperty SaturationProperty = Register(nameof(Saturation), 1.0);

        /// <summary>Gets or sets the lightness, from 0 to 1.</summary>
        public double Lightness
        {
            get => (double)GetValue(LightnessProperty);
            set => SetValue(LightnessProperty, value);
        }
        public static readonly DependencyProperty LightnessProperty = Register(nameof(Lightness), 0.5);

        private static DependencyProperty Register(string name, double defaultValue) => DependencyProperty.Register(
            name, typeof(double), typeof(SaturationLightnessPanel),
            new FrameworkPropertyMetadata(defaultValue,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                null, (_, value) => Math.Clamp((double)value, 0.0, 1.0)));

        protected override void OnRender(DrawingContext drawingContext)
        {
            var area = new Rect(RenderSize);
            if (area.Width <= 0 || area.Height <= 0) return;

            var hue = HueColor;
            var saturationLayer = Freeze(new LinearGradientBrush(Color.FromArgb(0, hue.R, hue.G, hue.B), hue, 0));

            // Gray blended with the hue, then with white above and black below the middle, is exactly the HSL color.
            foreach (var layer in new[] { GrayLayer, saturationLayer, LightnessLayer })
                drawingContext.DrawRoundedRectangle(layer, null, area, CornerRadius, CornerRadius);

            var marker = new Point(Saturation * area.Width, (1 - Lightness) * area.Height);
            drawingContext.DrawEllipse(null, MarkerOutline, marker, MarkerRadius, MarkerRadius);
            drawingContext.DrawEllipse(null, MarkerRing, marker, MarkerRadius, MarkerRadius);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            CaptureMouse();
            SelectAt(e.GetPosition(this));
            // Otherwise the dialog would start to move.
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (IsMouseCaptured) SelectAt(e.GetPosition(this));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!IsMouseCaptured) return;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;

            var step = (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0 ? LargeStep : Step;
            switch (e.Key)
            {
                case Key.Left: Select(Saturation - step, Lightness); break;
                case Key.Right: Select(Saturation + step, Lightness); break;
                case Key.Up: Select(Saturation, Lightness + step); break;
                case Key.Down: Select(Saturation, Lightness - step); break;
                case Key.PageUp: Select(Saturation, Lightness + LargeStep); break;
                case Key.PageDown: Select(Saturation, Lightness - LargeStep); break;
                case Key.Home: Select(0, Lightness); break;
                case Key.End: Select(1, Lightness); break;
                default: return;
            }
            e.Handled = true;
        }

        private void SelectAt(Point point)
        {
            if (ActualWidth > 0 && ActualHeight > 0) Select(point.X / ActualWidth, 1 - point.Y / ActualHeight);
        }

        private void Select(double saturation, double lightness)
        {
            // SetCurrentValue keeps the bindings of the properties.
            SetCurrentValue(SaturationProperty, Math.Clamp(saturation, 0, 1));
            SetCurrentValue(LightnessProperty, Math.Clamp(lightness, 0, 1));
        }

        private static T Freeze<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }
    }
}
