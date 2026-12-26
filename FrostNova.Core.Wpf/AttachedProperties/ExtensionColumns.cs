using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FrostNova.Core.Wpf.Behaviors;

namespace FrostNova.Core.Wpf.AttachedProperties
{
    // DataGrid の標準の列は、編集用の部品に自前のスタイルを直接入れるので、アプリの暗黙スタイルが効かない。
    // (暗色テーマでも白い欄のままになる。) 生成した部品に、セルの位置から見えるスタイルを当て直す。
    // 列を作る時点では DataGrid が画面に載っていないことがあるので、探すのは部品を作るとき。

    /// <summary>Text column made from an <see cref="Models.DataGrdExtCols.ExtensionColumnInfo"/>.</summary>
    internal sealed class ExtensionTextColumn : DataGridTextColumn
    {
        public TextAlignment? EditingAlignment { get; init; }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
        {
            var element = base.GenerateEditingElement(cell, dataItem);
            // FrostNovaDataGridTextBoxColumn と同じ、セル用の枠なしのスタイルを優先する
            if ((cell.TryFindResource("dataGridTextBoxStyle") ?? cell.TryFindResource(typeof(TextBox))) is Style style)
                element.Style = style;
            if (EditingAlignment is { } alignment) element.SetValue(TextBox.TextAlignmentProperty, alignment);
            return element;
        }

        protected override void CancelCellEdit(FrameworkElement editingElement, object uneditedValue)
        {
            // 打つたびに書き込むバインドでは、元の文字を書き戻さないと取り消しにならない
            if (editingElement is TextBox box && uneditedValue is string text && box.Text != text) box.Text = text;
            base.CancelCellEdit(editingElement, uneditedValue);
        }
    }

    /// <summary>Check box column made from an <see cref="Models.DataGrdExtCols.ExtensionColumnInfo"/>.</summary>
    internal sealed class ExtensionCheckBoxColumn : DataGridCheckBoxColumn
    {
        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
            => Prepare(base.GenerateElement(cell, dataItem), cell);

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
            => Prepare(base.GenerateEditingElement(cell, dataItem), cell);

        private static FrameworkElement Prepare(FrameworkElement element, DataGridCell cell)
        {
            if (cell.TryFindResource(typeof(CheckBox)) is Style style) element.Style = style;
            element.HorizontalAlignment = HorizontalAlignment.Center;
            element.VerticalAlignment = VerticalAlignment.Center;
            element.Margin = new Thickness(0, -2, 0, -2); // 文字より少し高い分で行を押し広げない
            return element;
        }
    }

    /// <summary>Combo box column made from an <see cref="Models.DataGrdExtCols.ExtensionColumnInfo"/>.</summary>
    internal sealed class ExtensionComboBoxColumn : DataGridComboBoxColumn
    {
        public ExtensionComboBoxColumn() => ElementStyle = StandardColumnStyles.ComboBoxElementStyle;

        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            var element = base.GenerateElement(cell, dataItem);
            if (cell.TryFindResource("dataGridComboBoxElementStyle") is Style style) element.Style = style;
            CellPress.Attach(DataGridOwner);
            return element;
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
        {
            var element = base.GenerateEditingElement(cell, dataItem);
            if (cell.TryFindResource(typeof(ComboBox)) is Style style)
            {
                element.Style = style;
                // 編集に入っただけで行の高さが変わらないようにする
                element.SetValue(Control.BorderThicknessProperty, new Thickness(0)); // 枠はセルが示す
                element.SetValue(Control.BackgroundProperty, Brushes.Transparent); // 表示中と同じく、行の色を見せる
                element.Height = StandardColumnStyles.ContentHeight(cell);
            }
            return element;
        }
    }
}
