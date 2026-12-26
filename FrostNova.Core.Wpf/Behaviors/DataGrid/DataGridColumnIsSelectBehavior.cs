using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.VisualHelpers;
using Microsoft.Xaml.Behaviors;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace FrostNova.Core.Wpf.Behaviors
{
    /// <summary>
    /// Marks the column headers and row headers that contain selected cells.
    /// </summary>
    public class DataGridColumnIsSelectBehavior : Behavior<DataGrid>
    {
        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.SelectedCellsChanged += OnSelectedCellsChanged;
            AssociatedObject.LoadingRow += OnLoadingRow;
        }

        protected override void OnDetaching()
        {
            base.OnDetaching();
            AssociatedObject.SelectedCellsChanged -= OnSelectedCellsChanged;
            AssociatedObject.LoadingRow -= OnLoadingRow;
        }

        private void OnSelectedCellsChanged(object sender, SelectedCellsChangedEventArgs e)
        {
            var grid = AssociatedObject;
            // Selecting a whole column adds the cells one by one. Only the last one needs a refresh.
            if (DataGridHelper.GetIsSelectingMany(grid)) return;

            var columns = new HashSet<DataGridColumn>();
            var items = new HashSet<object>();
            foreach (var cell in grid.SelectedCells)
            {
                columns.Add(cell.Column);
                items.Add(cell.Item);
            }

            foreach (var header in GeneralHelper.FindVisualChildren<DataGridColumnHeader>(grid))
            {
                DataGridColumnHeaderEx.SetIsSelectedHeader(header, header.Column != null && columns.Contains(header.Column));
                DataGridColumnHeaderEx.SetIsAllSelectedHeader(header, false);
            }

            foreach (var header in GeneralHelper.FindVisualChildren<DataGridRowHeader>(grid))
            {
                var row = DataGridHelper.GetRow(header);
                Mark(header, row != null && items.Contains(row.Item));
            }
        }

        private void OnLoadingRow(object? sender, DataGridRowEventArgs e)
        {
            // Rows are reused while scrolling, so the mark of the previous item has to be replaced.
            // A new row has no header yet; it exists once the row has been laid out.
            var row = e.Row;
            if (DataGridHelper.GetRowHeader(row) is { } header)
                Mark(header, IsRowSelected(row));
            else
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    if (AssociatedObject != null && DataGridHelper.GetRowHeader(row) is { } made)
                        Mark(made, IsRowSelected(row));
                });
        }

        private bool IsRowSelected(DataGridRow row)
            => AssociatedObject.SelectedCells.Any(cell => Equals(cell.Item, row.Item));

        private static void Mark(DataGridRowHeader header, bool selected)
        {
            DataGridRowHeaderEx.SetIsSelectedHeader(header, selected);
            DataGridRowHeaderEx.SetIsAllSelectedHeader(header, false);
        }
    }
}
