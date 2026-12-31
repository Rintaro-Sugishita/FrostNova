using System.Windows;
using System.Windows.Controls.Primitives;
using FrostNova.Core.Wpf.Controls.Theming;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// An on/off switch. Bind <see cref="ToggleButton.IsChecked"/>. <see cref="OnContent"/> and <see cref="OffContent"/>
    /// show the state, and the content is a label that is always shown.
    /// </summary>
    public class ToggleSwitch : ToggleButton
    {
        static ToggleSwitch()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(ToggleSwitch), new FrameworkPropertyMetadata(typeof(ToggleSwitch)));
        }

        public ToggleSwitch() => ControlTheme.Follow(this);

        /// <summary>Shown while the switch is on.</summary>
        public object? OnContent
        {
            get => GetValue(OnContentProperty);
            set => SetValue(OnContentProperty, value);
        }
        public static readonly DependencyProperty OnContentProperty =
            DependencyProperty.Register(nameof(OnContent), typeof(object), typeof(ToggleSwitch));

        /// <summary>Shown while the switch is off.</summary>
        public object? OffContent
        {
            get => GetValue(OffContentProperty);
            set => SetValue(OffContentProperty, value);
        }
        public static readonly DependencyProperty OffContentProperty =
            DependencyProperty.Register(nameof(OffContent), typeof(object), typeof(ToggleSwitch));
    }
}
