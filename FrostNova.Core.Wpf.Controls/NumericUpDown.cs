using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using FrostNova.Core.Wpf.Controls.Theming;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Numeric input control with increment and decrement buttons.
    /// Bind <see cref="Value"/>, which is two-way by default, to read or set the current <see cref="decimal"/> value.
    /// Constrain the allowed range with <see cref="Minimum"/> and <see cref="Maximum"/>.
    /// </summary>
    public class NumericUpDown : Control
    {
        static NumericUpDown()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(NumericUpDown), new FrameworkPropertyMetadata(typeof(NumericUpDown)));
        }

        public NumericUpDown() => ControlTheme.Follow(this);


        public override void EndInit()
        {
            base.EndInit();

            if (ButtonWidth != 0)
            {
                ButtonFontSize = ButtonWidth * 0.5;
            }
            else
            {
                ButtonFontSize = 20;
            }

            //numTextBox.RefleshFormattedText();
        }

        #region properties

        public decimal Value
        {
            get => (decimal)GetValue(ValueProperty);
            set
            {
                SetValue(ValueProperty, value);
                //RaisePropertyChanged(nameof(Value));
                //RaisePropertyChanged(nameof(ValueText));
                //numTextBox.RefleshFormattedText();

            }
        }
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(decimal), typeof(NumericUpDown),
            new FrameworkPropertyMetadata(decimal.Zero, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public string ValueText
        {
            get
            {
                return Value.ToString();
            }

            set
            {
                if (decimal.TryParse(value, out decimal ttt))
                {
                    Value = ttt;
                    //RaisePropertyChanged(nameof(Value));
                    //RaisePropertyChanged(nameof(ValueText));

                }

            }
        }

        public decimal MaximumValue
        {
            get => (decimal)GetValue(MaximumValueProperty);
            set => SetValue(MaximumValueProperty, value);
        }
        private static DependencyProperty MaximumValueProperty = DependencyProperty.Register("MaximumValue", typeof(decimal), typeof(NumericUpDown),new PropertyMetadata(decimal.MaxValue));

        public decimal MinimumValue
        {
            get => (decimal)GetValue(MinimumValueProperty);
            set => SetValue(MinimumValueProperty, value);
        }
        private static DependencyProperty MinimumValueProperty = DependencyProperty.Register("MinimumValue", typeof(decimal), typeof(NumericUpDown), new PropertyMetadata(decimal.MinValue));

        public decimal IncrementValue
        {
            get => (decimal)GetValue(IncrementValueProperty);
            set => SetValue(IncrementValueProperty, value);
        }
        private static DependencyProperty IncrementValueProperty = DependencyProperty.Register("IncrementValue", typeof(decimal), typeof(NumericUpDown), new PropertyMetadata(1M));
        public decimal CtrlIncrement
        {
            get => (decimal)GetValue(CtrlIncrementProperty);
            set => SetValue(CtrlIncrementProperty, value);

        }
        public static readonly DependencyProperty CtrlIncrementProperty = DependencyProperty.Register(nameof(CtrlIncrement), typeof(decimal), typeof(NumericUpDown), new PropertyMetadata(3M));

        /// <summary>Step while Shift is pressed. 0, the default, means the same as <see cref="IncrementValue"/>.</summary>
        public decimal ShiftIncrement
        {
            get => (decimal)GetValue(ShiftIncrementProperty);
            set => SetValue(ShiftIncrementProperty, value);
        }
        public static readonly DependencyProperty ShiftIncrementProperty = DependencyProperty.Register(nameof(ShiftIncrement), typeof(decimal), typeof(NumericUpDown), new PropertyMetadata(0M));


        public bool WrapValue
        {
            get => (bool)GetValue(WrapValueProperty);
            set => SetValue(WrapValueProperty, value);
        }
        private static DependencyProperty WrapValueProperty = DependencyProperty.Register(nameof(WrapValue), typeof(bool), typeof(NumericUpDown));

        /// <summary>
        /// IntDigits
        /// </summary>
        public int IntDigits
        {
            get { return (int)GetValue(IntDigitsProperty); }
            set { SetValue(IntDigitsProperty, value); }
        }
        public static DependencyProperty IntDigitsProperty = DependencyProperty.Register(nameof(IntDigits), typeof(int), typeof(NumericUpDown), new PropertyMetadata(3));

        /// <summary>
        /// decDigits
        /// </summary>
        public int DecDigits
        {
            get { return (int)GetValue(DecDigitsProperty); }
            set { SetValue(DecDigitsProperty, value); }
        }
        public static DependencyProperty DecDigitsProperty = DependencyProperty.Register(nameof(DecDigits), typeof(int), typeof(NumericUpDown), new PropertyMetadata(2));


        public double ButtonWidth
        {
            get => (double)GetValue(ButtonWidthProperty);
            set
            {
                SetValue(ButtonWidthProperty, value);
                ////RaisePropertyChanged(nameof(ButtonWidth));
                ButtonFontSize = ButtonWidth * 0.5;
                //RaisePropertyChanged(nameof(ButtonFontSize));
            }
        }
        private static DependencyProperty ButtonWidthProperty = DependencyProperty.Register(nameof(ButtonWidth), typeof(double), typeof(NumericUpDown));

        public double ButtonFontSize
        {
            get
            {
                if (ButtonWidth > Height)
                {
                    return Height * 0.5;
                }
                else
                {
                    return ButtonWidth * 0.5;
                }

            }
            private set
            {
                //RaisePropertyChanged(nameof(ButtonFontSize));
            }
        }


        public bool IsReadOnly
        {
            get { return (bool)GetValue(IsReadOnlyProperty); }
            set { SetValue(IsReadOnlyProperty, value); }
        }
        public static DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(nameof(IsReadOnly), typeof(bool), typeof(NumericUpDown));

        public Style TextBoxStyle
        {
            get => (Style)GetValue(TextBoxStyleProperty);
            set => SetValue(TextBoxStyleProperty, value);
        }
        public static readonly DependencyProperty TextBoxStyleProperty =
            DependencyProperty.Register(nameof(TextBoxStyle), typeof(Style), typeof(NumericUpDown));

        public Style UpButtonStyle
        {
            get => (Style)GetValue(UpButtonStyleProperty);
            set => SetValue(UpButtonStyleProperty, value);
        }
        public static readonly DependencyProperty UpButtonStyleProperty =
            DependencyProperty.Register(nameof(UpButtonStyle), typeof(Style), typeof(NumericUpDown));

        public Style DownButtonStyle
        {
            get => (Style)GetValue(DownButtonStyleProperty);
            set => SetValue(DownButtonStyleProperty, value);
        }
        public static readonly DependencyProperty DownButtonStyleProperty =
            DependencyProperty.Register(nameof(DownButtonStyle), typeof(Style), typeof(NumericUpDown));


        //public delegate void OnMoveUpHandler<EventArgs>(EventArgs e);
        //public event OnMoveUpHandler<EventArgs> MoveUpHandler;


        //public delegate void OnMoveDownHandler<EventArgs>(EventArgs e);
        //public event OnMoveDownHandler<EventArgs> MoveDownHandler;

        #endregion

        #region

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            var textBox = GetTemplateChild("PART_numTextBox") as TextBox;
            var upButton = GetTemplateChild("PART_upButton") as ButtonBase;
            var downButton = GetTemplateChild("PART_downButton") as ButtonBase;

            if (upButton != null) upButton.Click += UpButton_Click;
            if (downButton != null) downButton.Click += DownButton_Click;
            if (textBox != null)
            {
                textBox.PreviewKeyDown += TextBox_PreviewKeyDown;
                textBox.LostFocus += (_, _) => ClampValue();
            }

        }

        //private static void OnButtonWidthPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        //{

        //    var button = (NumericUpDown)d;
        //    //button.RaisePropertyChanged(nameof(ButtonWidth));
        //    //button.RaisePropertyChanged(nameof(ButtonFontSize));
        //}

        //private static void OnHeightPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        //{

        //    var button = (NumericUpDown)d;
        //    //button.RaisePropertyChanged("Height");
        //    //button.RaisePropertyChanged(nameof(ButtonWidth));
        //    //button.RaisePropertyChanged(nameof(ButtonFontSize));
        //}
        private void UpButton_Click(object sender, RoutedEventArgs e)
        {
            ButtonClick(true);
        }
        private void DownButton_Click(object sender, RoutedEventArgs e)
        {
            ButtonClick(false);
        }

        private void TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {

            if (e.Key == Key.Delete || e.Key == Key.Back || e.Key == Key.Right || e.Key == Key.Left || e.Key == Key.Home || e.Key == Key.End)
            {
                //カーソル移動は通す
                //削除も通す
                return;
            }
            if (e.Key == Key.Up)
            {
                ButtonClick(true);
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                ButtonClick(false);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                ClampValue();
            }
            else
            {
                KeyDownExecute(e);
            }

        }

        private void TextBox_Pasting(object sender, DataObjectPastingEventArgs e)
        {
        }

        /// <summary>Moves a typed value back into the range of MinimumValue and MaximumValue.</summary>
        private void ClampValue()
        {
            var clamped = Math.Max(MinimumValue, Math.Min(MaximumValue, Value));
            if (clamped != Value)
                SetCurrentValue(ValueProperty, clamped);
        }

        private void ButtonClick(bool up)
        {
            if (IsReadOnly) { return; }

            // Count from the text being edited, not from the value before editing.
            (GetTemplateChild("PART_numTextBox") as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            ClampValue();
            int sign = (up ? 1 : -1);

            decimal inc = IncrementValue;
            if (Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl))
            {
                inc = CtrlIncrement;
            }
            else if (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift))
            {
                // 指定がないとき(0)は通常と同じ幅で動かす
                if (ShiftIncrement != 0) inc = ShiftIncrement;
            }

            if (up)
            {
                if (Value + inc <= MaximumValue)
                {
                    Value += inc;

                }
                else
                {
                    if (WrapValue)
                    {
                        Value = MinimumValue;

                    }
                }

            }
            else
            {
                if (MinimumValue <= Value - inc)
                {
                    Value -= inc;
                }
                else
                {
                    if (WrapValue)
                    {
                        Value = MaximumValue;
                    }
                }

            }

        }

        private void KeyDownExecute(KeyEventArgs e)
        {
            var text = ValueText;

            var chars = text.ToCharArray();

            char inputText = InputKeyToText(e.Key);

            if (inputText == 'U')
            {
                ButtonClick(true);
            }
            else if (inputText == 'Y')
            {
                ButtonClick(false);
            }
            else if (inputText != ' ')
            {
                //var i = GetInputIndex(index);
                //if (i.inputIndex != -1)
                //{
                //    chars[i.inputIndex] = inputText;
                //    string newText = new string(chars);
                //    ValueText = newText;
                //    if (newText == ValueText)
                //    {
                //        timeTextBox.CaretIndex = i.nextCaretIndex;
                //    }
                //}
            }

        }


        private char InputKeyToText(Key e)
        {
            return e switch
            {
                Key.D0 or Key.NumPad0 => '0',
                Key.D1 or Key.NumPad1 => '1',
                Key.D2 or Key.NumPad2 => '2',
                Key.D3 or Key.NumPad3 => '3',
                Key.D4 or Key.NumPad4 => '4',
                Key.D5 or Key.NumPad5 => '5',
                Key.D6 or Key.NumPad6 => '6',
                Key.D7 or Key.NumPad7 => '7',
                Key.D8 or Key.NumPad8 => '8',
                Key.D9 or Key.NumPad9 => '9',
                Key.OemPeriod => '.',
                Key.OemMinus => '-',
                Key.OemPlus => '+',
                Key.E => 'e',
                Key.Back => 'B',
                Key.Delete => 'D',
                Key.Up => 'U',
                Key.Down => 'Y',
                _ => ' ',
            };
        }

        #endregion

    }
}
