using FrostNova.Core.Wpf.Controls.Theming;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// A <see cref="TextBox"/> with a button at its right end, for values that can be typed or chosen in a dialog.
    /// F4 and Alt+Down press the button. The button also works while <see cref="TextBoxBase.IsReadOnly"/> is true,
    /// which makes a box that can only be filled by choosing.
    /// </summary>
    [TemplatePart(Name = "PART_Button", Type = typeof(ButtonBase))]
    public class ButtonTextBox : TextBox
    {
        /// <summary>What the button shows when nothing else is set.</summary>
        public const string DefaultButtonContent = "…";

        static ButtonTextBox()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(ButtonTextBox), new FrameworkPropertyMetadata(typeof(ButtonTextBox)));
        }

        public ButtonTextBox() => ControlTheme.Follow(this);

        private ButtonBase? _button;

        public override void OnApplyTemplate()
        {
            if (_button != null) _button.Click -= OnButtonClick;
            base.OnApplyTemplate();
            _button = GetTemplateChild("PART_Button") as ButtonBase;
            if (_button != null) _button.Click += OnButtonClick;
        }

        /// <summary>The content of the button.</summary>
        public object? ButtonContent
        {
            get => GetValue(ButtonContentProperty);
            set => SetValue(ButtonContentProperty, value);
        }
        public static readonly DependencyProperty ButtonContentProperty = DependencyProperty.Register(
            nameof(ButtonContent), typeof(object), typeof(ButtonTextBox), new PropertyMetadata(DefaultButtonContent));

        public DataTemplate? ButtonContentTemplate
        {
            get => (DataTemplate?)GetValue(ButtonContentTemplateProperty);
            set => SetValue(ButtonContentTemplateProperty, value);
        }
        public static readonly DependencyProperty ButtonContentTemplateProperty = DependencyProperty.Register(
            nameof(ButtonContentTemplate), typeof(DataTemplate), typeof(ButtonTextBox));

        /// <summary>The command the button runs. The edited text has been written to its binding by then.</summary>
        public ICommand? ButtonCommand
        {
            get => (ICommand?)GetValue(ButtonCommandProperty);
            set => SetValue(ButtonCommandProperty, value);
        }
        public static readonly DependencyProperty ButtonCommandProperty = DependencyProperty.Register(
            nameof(ButtonCommand), typeof(ICommand), typeof(ButtonTextBox));

        public object? ButtonCommandParameter
        {
            get => GetValue(ButtonCommandParameterProperty);
            set => SetValue(ButtonCommandParameterProperty, value);
        }
        public static readonly DependencyProperty ButtonCommandParameterProperty = DependencyProperty.Register(
            nameof(ButtonCommandParameter), typeof(object), typeof(ButtonTextBox));

        /// <summary>The tooltip of the button, which is also the name screen readers announce.</summary>
        public string? ButtonToolTip
        {
            get => (string?)GetValue(ButtonToolTipProperty);
            set => SetValue(ButtonToolTipProperty, value);
        }
        public static readonly DependencyProperty ButtonToolTipProperty = DependencyProperty.Register(
            nameof(ButtonToolTip), typeof(string), typeof(ButtonTextBox));

        /// <summary>Occurs when the button is pressed, before <see cref="ButtonCommand"/> runs.</summary>
        public event RoutedEventHandler ButtonClick
        {
            add => AddHandler(ButtonClickEvent, value);
            remove => RemoveHandler(ButtonClickEvent, value);
        }
        public static readonly RoutedEvent ButtonClickEvent = EventManager.RegisterRoutedEvent(
            nameof(ButtonClick), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(ButtonTextBox));

        private void OnButtonClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true; // the click inside the template is not of interest outside
            NotifyClick();
        }

        private void NotifyClick()
        {
            // ボタンの処理が入力途中の値を見られるように、先に書き込む
            if (BindingOperations.GetBindingExpressionBase(this, TextProperty) is { IsDirty: true } expression) expression.UpdateSource();
            RaiseEvent(new RoutedEventArgs(ButtonClickEvent, this));
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled) return;
            bool isDropDownKey = (e.Key == Key.F4 && Keyboard.Modifiers == ModifierKeys.None)
                || (e.Key == Key.System && e.SystemKey == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt);
            if (!isDropDownKey || _button is not { IsEnabled: true }) return;

            e.Handled = true;
            NotifyClick();
            if (ButtonCommand?.CanExecute(ButtonCommandParameter) == true) ButtonCommand.Execute(ButtonCommandParameter);
        }
    }
}
