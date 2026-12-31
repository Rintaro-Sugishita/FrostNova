using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FrostNova.Core.Wpf.Behaviors;

namespace FrostNova.Core.Wpf.AttachedProperties
{
    /// <summary>
    /// Gives the standard columns of a <see cref="DataGrid"/> the styles the application uses for its controls.
    /// </summary>
    /// <remarks>
    /// The standard columns put their own styles on the elements they make, so implicit styles never reach them.
    /// Columns with a style of their own are left as they are.
    /// </remarks>
    internal static class StandardColumnStyles
    {
        private static readonly DependencyProperty IsAttachedProperty = DependencyProperty.RegisterAttached(
            "IsAttached", typeof(bool), typeof(StandardColumnStyles), new PropertyMetadata(false));

        /// <summary>Shows the text of a combo box column at the same place as in a text column, which has 1px more on the left and none above and below.</summary>
        internal static Style ComboBoxElementStyle { get; } = CreateComboBoxElementStyle();

        private static Style CreateComboBoxElementStyle()
        {
            var style = new Style(typeof(ComboBox), DataGridComboBoxColumn.DefaultElementStyle);
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(1, -1, 0, -1)));
            style.Seal(); // 別のスレッドのウィンドウからも使えるようにする
            return style;
        }

        public static void Attach(DataGrid grid)
        {
            if (!(bool)grid.GetValue(IsAttachedProperty))
            {
                grid.SetValue(IsAttachedProperty, true);
                CellPress.Attach(grid);
                grid.Columns.CollectionChanged += (_, e) =>
                {
                    if (e.Action != NotifyCollectionChangedAction.Remove) Apply(grid);
                };
                // 画面に載る前はウィンドウのスタイルが見つからないことがあるので、載ったときにもう一度探す
                grid.Loaded += (_, _) => Apply(grid);

                // コンボは文字だけの行より高い。編集に入る前のセルの高さを覚えておいて合わせる
                double height = double.NaN;
                grid.BeginningEdit += (_, e) =>
                    height = e.Column.GetCellContent(e.Row)?.Parent is DataGridCell cell ? ContentHeight(cell) : double.NaN;
                grid.PreparingCellForEdit += (_, e) =>
                {
                    if (DataGridEx.GetUseAppColumnStyles(grid) && e.Column is DataGridComboBoxColumn
                        && e.EditingElement is ComboBox { Style: not null } combo && double.IsNaN(combo.Height))
                        combo.Height = height;
                };
            }
            Apply(grid);
        }

        /// <summary>The height an editor can take without making the row of the cell higher; NaN when it is not known yet.</summary>
        internal static double ContentHeight(DataGridCell cell)
        {
            // 1 は罫線の分
            double height = cell.ActualHeight - cell.BorderThickness.Top - cell.BorderThickness.Bottom - 1;
            return height > 0 ? height : double.NaN;
        }

        private static void Apply(DataGrid grid)
        {
            if (!DataGridEx.GetUseAppColumnStyles(grid)) return;
            foreach (var column in grid.Columns)
            {
                switch (column)
                {
                    case DataGridTextColumn or DataGridHyperlinkColumn:
                        Set(column, DataGridBoundColumn.EditingElementStyleProperty, grid.TryFindResource("dataGridTextBoxStyle") as Style);
                        break;
                    case DataGridCheckBoxColumn:
                        // 表示中のチェックボックスは、標準の列と同じく押しても反応させない(編集に入ってから切り替わる)
                        Set(column, DataGridBoundColumn.ElementStyleProperty, CheckBoxStyle(grid,
                            new Setter(UIElement.IsHitTestVisibleProperty, false), new Setter(UIElement.FocusableProperty, false)));
                        Set(column, DataGridBoundColumn.EditingElementStyleProperty, CheckBoxStyle(grid));
                        break;
                    case DataGridComboBoxColumn:
                        Set(column, DataGridComboBoxColumn.ElementStyleProperty,
                            grid.TryFindResource("dataGridComboBoxElementStyle") as Style ?? ComboBoxElementStyle);
                        Set(column, DataGridComboBoxColumn.EditingElementStyleProperty, Derive(grid, typeof(ComboBox),
                            new Setter(Control.BorderThicknessProperty, new Thickness(0)), // 枠はセルが示す
                            new Setter(Control.BackgroundProperty, Brushes.Transparent))); // 表示中と同じく、行の色を見せる
                        break;
                }
            }
        }

        private static Style? CheckBoxStyle(DataGrid grid, params Setter[] setters) => Derive(grid, typeof(CheckBox),
        [
            new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center),
            new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center),
            new Setter(FrameworkElement.MarginProperty, new Thickness(0, -2, 0, -2)), // 文字より少し高い分で行を押し広げない
            .. setters,
        ]);

        private static Style? Derive(DataGrid grid, Type type, params Setter[] setters)
        {
            if (grid.TryFindResource(type) is not Style basedOn) return null;
            var style = new Style(type, basedOn);
            foreach (var setter in setters) style.Setters.Add(setter);
            return style;
        }

        private static void Set(DataGridColumn column, DependencyProperty property, Style? style)
        {
            // 列に指定されたスタイルは上書きしない
            if (style != null && DependencyPropertyHelper.GetValueSource(column, property).BaseValueSource == BaseValueSource.Default)
                column.SetValue(property, style);
        }
    }
}
