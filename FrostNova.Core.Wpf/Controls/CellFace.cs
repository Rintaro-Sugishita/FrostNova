using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using FrostNova.Core.Wpf.AttachedProperties;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// What a cell shows while it is not edited: the text and the picture of the button. It looks like the input control
    /// that takes its place for editing, and is far lighter, which matters when a grid shows hundreds of them.
    /// </summary>
    public sealed class CellFace : FrameworkElement
    {
        // 編集用の欄は、文字の後ろにカーソルの分の幅も取る。同じだけ空けておき、編集に入っても列の幅が変わらないようにする
        private const double CaretSpace = 4;

        // Style は空にする。セルのスタイルが持つ TextBlock 用のスタイルは、親を探すバインドがあって重い
        private readonly TextBlock _text = new() { Style = null, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly ContentPresenter _button;

        public CellFace(DataGridCell cell, DataTemplate buttonTemplate, object? buttonContent = null)
        {
            _button = new ContentPresenter { ContentTemplate = buttonTemplate, Content = buttonContent };
            DataGridEx.SetIsCellButton(_button, true);
            // 押しても編集に入れないセルでは薄くする
            _button.SetBinding(OpacityProperty, new Binding(nameof(DataGridCell.IsReadOnly)) { Source = cell, Converter = ReadOnlyOpacity.Instance });
            AddVisualChild(_text);
            AddVisualChild(_button);
        }

        /// <summary>Makes the text from <see cref="Value"/> or <see cref="Date"/>.</summary>
        internal Func<object?, string>? Format { get; init; }

        /// <summary>Shown in a lighter color while there is no text.</summary>
        internal string? Placeholder { get; init; }

        /// <summary>The alignment of the text, which has to be that of the input control.</summary>
        public TextAlignment TextAlignment
        {
            get => _text.TextAlignment;
            set => _text.TextAlignment = value;
        }

        public string? Text
        {
            get => (string?)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(CellFace), new PropertyMetadata(null, (d, e) => ((CellFace)d).Show((string?)e.NewValue)));

        public object? Value
        {
            get => GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(object), typeof(CellFace), new PropertyMetadata(null, (d, _) => ((CellFace)d).Refresh()));

        // DatePicker.SelectedDate と同じ型にして、文字列などの値も同じ変換を通す
        public DateTime? Date
        {
            get => (DateTime?)GetValue(DateProperty);
            set => SetValue(DateProperty, value);
        }
        public static readonly DependencyProperty DateProperty = DependencyProperty.Register(
            nameof(Date), typeof(DateTime?), typeof(CellFace), new PropertyMetadata(null, (d, _) => ((CellFace)d).Refresh()));

        /// <summary>Shows the current value. Call it once after creation, as a null value raises no change.</summary>
        internal void Refresh() => Show(Format?.Invoke(Value ?? Date));

        private void Show(string? text)
        {
            bool isEmpty = string.IsNullOrEmpty(text);
            _text.Text = isEmpty ? Placeholder ?? "" : text;
            if (isEmpty && Placeholder != null) _text.SetResourceReference(TextBlock.ForegroundProperty, "FrostNova.Brush.PlaceholderText");
            else _text.ClearValue(TextBlock.ForegroundProperty);
        }

        private sealed class ReadOnlyOpacity : IValueConverter
        {
            public static ReadOnlyOpacity Instance { get; } = new();
            public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value is true ? 0.4 : 1.0;
            public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => Binding.DoNothing;
        }

        protected override int VisualChildrenCount => 2;
        protected override Visual GetVisualChild(int index) => index == 0 ? _text : _button;

        protected override Size MeasureOverride(Size availableSize)
        {
            _button.Measure(availableSize);
            double buttonWidth = _button.DesiredSize.Width;
            _text.Measure(new Size(Math.Max(0, availableSize.Width - buttonWidth), availableSize.Height));
            // 高さは文字だけで決める。ボタンの絵で行を押し広げない
            return new Size(_text.DesiredSize.Width + CaretSpace + buttonWidth, _text.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double buttonWidth = Math.Min(_button.DesiredSize.Width, finalSize.Width);
            _text.Arrange(new Rect(0, 0, finalSize.Width - buttonWidth, finalSize.Height));
            _button.Arrange(new Rect(finalSize.Width - buttonWidth, 0, buttonWidth, finalSize.Height));
            return finalSize;
        }
    }
}
