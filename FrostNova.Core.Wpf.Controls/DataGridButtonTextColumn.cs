using FrostNova.Core.Wpf.Behaviors;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Text column with a button in every cell. Only the edited cell holds a <see cref="ButtonTextBox"/>.
    /// </summary>
    public class DataGridButtonTextColumn : DataGridTextColumn
    {
        /// <summary>The content of the buttons. Use <see cref="ButtonContentTemplate"/> for anything but text.</summary>
        public object? ButtonContent { get; set; } = ButtonTextBox.DefaultButtonContent;

        public DataTemplate? ButtonContentTemplate { get; set; }

        /// <summary>The tooltip of the button, which is also the name screen readers announce.</summary>
        public string? ButtonToolTip { get; set; }

        /// <summary>The command the buttons run. Its parameter is the item of the row.</summary>
        public ICommand? ButtonCommand
        {
            get => (ICommand?)GetValue(ButtonCommandProperty);
            set => SetValue(ButtonCommandProperty, value);
        }
        public static readonly DependencyProperty ButtonCommandProperty = DependencyProperty.Register(
            nameof(ButtonCommand), typeof(ICommand), typeof(DataGridButtonTextColumn));

        /// <summary>Whether the text can be changed only with the button.</summary>
        public bool IsTextReadOnly { get; set; }

        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            if (cell.TryFindResource("FrostNova.Cell.TextButton") is not DataTemplate template) return GenerateEditingElement(cell, dataItem);
            CellPress.Attach(DataGridOwner);
            var face = new CellFace(cell, template, this);
            if (Binding != null) face.SetBinding(CellFace.TextProperty, Binding);
            return face;
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
        {
            var box = new ButtonTextBox
            {
                BorderThickness = new Thickness(0), Background = Brushes.Transparent, IsReadOnly = IsTextReadOnly,
                ButtonContent = ButtonContent, ButtonContentTemplate = ButtonContentTemplate, ButtonToolTip = ButtonToolTip,
            };
            box.SetBinding(ButtonTextBox.ButtonCommandProperty, new Binding(nameof(ButtonCommand)) { Source = this });
            box.SetBinding(ButtonTextBox.ButtonCommandParameterProperty, new Binding());
            if (Binding != null) box.SetBinding(TextBox.TextProperty, Binding);
            return box;
        }

        protected override void CancelCellEdit(FrameworkElement editingElement, object uneditedValue)
        {
            // 打つたびに書き込むバインドでは、元の文字を書き戻さないと取り消しにならない
            if (editingElement is TextBox box && uneditedValue is string text && box.Text != text) box.Text = text;
            base.CancelCellEdit(editingElement, uneditedValue);
        }
    }
}
