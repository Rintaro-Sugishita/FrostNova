using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.Behaviors;
using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace FrostNova.Core.Wpf.VisualHelpers
{
    public class DataGridHelper
    {

        internal static DataGridCell? GetCell(DataGrid dataGrid, DataGridCellInfo cellInfo)
        {
            var row = GetDataGridRow(dataGrid,cellInfo.Item);
            if (row == null) return null;

            var presenter = GeneralHelper.FindVisualChild<DataGridCellsPresenter>(row);
            if (presenter == null) return null;

            var cell = (DataGridCell)presenter.ItemContainerGenerator.ContainerFromIndex(cellInfo.Column.DisplayIndex);
            return cell;
        }

        internal static DataGridRow? GetDataGridRow(DataGrid dataGrid, object item)
        {
          var row = dataGrid.ItemContainerGenerator.ContainerFromItem(item);
            if (row is DataGridRow rowObject)
            {
                return rowObject;
            }
            return null;
        }
        internal static DataGridRowHeader? GetRowHeader(DataGrid dataGrid, object item)
        {
            return GetRowHeader(GetDataGridRow(dataGrid, item));
        }


        internal static DataGridRowHeader? GetRowHeader(DataGrid dataGrid, DataGridCellInfo cellInfo)
        {
            return GetRowHeader(GetDataGridRow(dataGrid, cellInfo.Item)); 
        }

        internal static DataGridRowHeader? GetRowHeader(DataGridRow? row)
        {
            if (row==null) return null;
            return GeneralHelper.FindVisualChild<DataGridRowHeader>(row);
        }
        internal static DataGridRow? GetRow(DataGridRowHeader? header)
        {
            if (header == null) return null;

            DependencyObject parent = header;
            while (parent != null && parent is not DataGridRow)
            {
                parent = VisualTreeHelper.GetParent(parent);
            }

            return parent as DataGridRow;
        }
        internal static DataGridRow? GetRow(DataGrid dataGrid, DataGridCellInfo cellInfo)
        {
            return GetDataGridRow(dataGrid, cellInfo.Item);
        }
        internal static void ClearAllColumnSelectionFlagsAndSelectedCells(DataGrid grid)
        {
            // ヘッダー上のAttachedPropertyを全部 false に（見た目用）
            foreach (var header in grid.FindVisualChildren<DataGridColumnHeader>())
            {
                DataGridColumnHeaderEx.SetIsSelectedHeader(header, false);
                DataGridColumnHeaderEx.SetIsAllSelectedHeader(header, false);
            }

            // DataGridの選択セルをクリア
            grid.SelectedCells.Clear();
        }
        /// <summary>
        /// True while cells are being selected or deselected in bulk and more are to come.
        /// Handlers of <see cref="DataGrid.SelectedCellsChanged"/> can skip their refresh meanwhile.
        /// </summary>
        private static readonly DependencyProperty IsSelectingManyProperty =
            DependencyProperty.RegisterAttached("IsSelectingMany", typeof(bool), typeof(DataGridHelper), new PropertyMetadata(false));

        internal static bool GetIsSelectingMany(DataGrid grid) => (bool)grid.GetValue(IsSelectingManyProperty);

        private static void AddCells(DataGrid grid, IEnumerable<DataGridCellInfo> cells)
            => ChangeCells(grid, cells.Where(ci => !grid.SelectedCells.Contains(ci)).ToList(), ci => grid.SelectedCells.Add(ci));

        private static void ChangeCells(DataGrid grid, List<DataGridCellInfo> cells, Action<DataGridCellInfo> change)
        {
            if (cells.Count == 0) return;
            grid.SetValue(IsSelectingManyProperty, true);
            try
            {
                for (int i = 0; i < cells.Count - 1; i++) change(cells[i]);
            }
            finally
            {
                grid.ClearValue(IsSelectingManyProperty);
            }
            // The last change is raised without the flag, so it does the one refresh.
            change(cells[^1]);
        }

        internal static void SelectWholeColumn(DataGrid grid, DataGridColumn column)
        {
            // Itemsをループして、各行の DataGridCellInfo を SelectedCells に追加
            var toAdd = new List<DataGridCellInfo>();
            foreach (var item in grid.Items)
            {
                // NewItemPlaceholder を除外（CanUserAddRows=true のとき）
                if (item == CollectionView.NewItemPlaceholder) continue;
                toAdd.Add(new DataGridCellInfo(item, column));
            }

            AddCells(grid, toAdd);
        }
        internal static void SelectWholeRow(DataGrid grid, DataGridRow row)
        {
            // Itemsをループして、各行の DataGridCellInfo を SelectedCells に追加
            var toAdd = new List<DataGridCellInfo>();

            foreach (var column in grid.Columns)
            {
                // NewItemPlaceholder を除外（CanUserAddRows=true のとき）
                if (column == CollectionView.NewItemPlaceholder) continue;
                toAdd.Add(new DataGridCellInfo(row.Item, column));
            }

            AddCells(grid, toAdd);
        }

        internal static void DeselectWholeColumn(DataGrid grid, DataGridColumn column)
        {
            // SelectedCells から同じ列のものを取り除く
            var toRemove = grid.SelectedCells
                               .Where(ci => ci.Column == column)
                               .ToList();

            ChangeCells(grid, toRemove, ci => grid.SelectedCells.Remove(ci));
        }

        internal static void DeselectWholeRow(DataGrid grid, DataGridRow row)
        {
            // SelectedCells から同じ行のものを取り除く
            var toRemove = grid.SelectedCells
                               .Where(ci => Equals(ci.Item, row.Item))
                               .ToList();

            ChangeCells(grid, toRemove, ci => grid.SelectedCells.Remove(ci));
        }

        public static DataGrid? GetDataGrid(DataGridCell cell)
        {

            var dataGrid = ItemsControl.ItemsControlFromItemContainer(cell) as DataGrid;

            if (dataGrid != null) return dataGrid;


            var dataGrid2 = GeneralHelper.FindAncestor<DataGrid>(cell) as DataGrid;
            return dataGrid2 != null ? dataGrid2 : null;

        }


    }
}
