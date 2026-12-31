using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.VisualHelpers;
using Microsoft.Xaml.Behaviors;

namespace FrostNova.Core.Wpf.Behaviors
{
    public class DataGridEditOnEnterBehavior : Behavior<DataGrid>
    {

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.CurrentCellChanged += AssociatedObject_CurrentCellChanged;
            AssociatedObject.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        }

        protected override void OnDetaching()
        {
            base.OnDetaching();
            AssociatedObject.CurrentCellChanged -= AssociatedObject_CurrentCellChanged;
            AssociatedObject.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
        }

        /// <summary>
        /// Lets a button, check box and the like in a cell work with the first click. Entering edit mode replaces the
        /// controls of the cell, so the press would be lost with the control that took it.
        /// </summary>
        private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Ctrl と Shift は選択の操作なので、標準の動きに任せる
            if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not DependencyObject pressed) return;
            if (CellPress.FindCell(AssociatedObject, pressed, element => element is Control || DataGridEx.GetIsCellButton(element), out bool isOnControl)
                is not { IsEditing: false } cell) return;

            // 文字だけのセルは従来どおり(編集に入って全体を選択する)。
            // 標準のチェックボックス列は、表示中は押しても反応しない作りなので列の種類で見分ける。コンボはどこを押しても一覧を開く
            if (isOnControl || cell.Column is DataGridCheckBoxColumn or DataGridComboBoxColumn)
                CellPress.PressInEditMode(AssociatedObject, cell, e);
        }

        private void AssociatedObject_CurrentCellChanged(object? sender, EventArgs e)
        {

            if (sender is DataGrid grid)
            {
                DataGridCell? cell = DataGridHelper.GetCell(grid, grid.CurrentCell);

                if (cell != null)
                {
                    EnterEdit(cell, grid);
                }
            }
        }


        public static void EnterEdit(DataGridCell gridCell, DataGrid grid)
        {
            //if (gridCell != null && !gridCell.IsEditing)
            //{


            //    // enables editing on single click  
            //    if (!gridCell.IsFocused)
            //        gridCell.Focus();
            //    if (!gridCell.IsSelected && grid.SelectionUnit == DataGridSelectionUnit.Cell)
            //        gridCell.IsSelected = true;
            //    grid.BeginEdit();




            //    //if (bFocus)
            //    //{
            //    //    gridCell.Focus();

            //    //}
            //}



            if (gridCell == null || gridCell.IsEditing)
                return;

            if (!gridCell.IsSelected &&
                grid.SelectionUnit == DataGridSelectionUnit.Cell)
            {
                gridCell.IsSelected = true;
            }

            bool hadFocus = gridCell.IsKeyboardFocusWithin;
            grid.BeginEdit();

            // テンプレート列は編集に入っても中の部品へフォーカスが移らず、Tab がセルと部品で2回止まる。
            // 逆送りでは、フォーカスを受けた部品が作り直されて消えてしまう。標準の列と同じく部品へ直接移す
            if (hadFocus && gridCell.IsEditing && gridCell.Column is DataGridTemplateColumn)
                FocusControl(gridCell);
        }

        private static void FocusControl(DataGridCell cell)
        {
            cell.UpdateLayout();
            var controls = FindTabStops(cell);
            bool isBackward = Keyboard.IsKeyDown(Key.Tab) && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            (isBackward ? controls.LastOrDefault() : controls.FirstOrDefault())?.Focus();
        }

        private static IEnumerable<Control> FindTabStops(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is Control { Focusable: true, IsTabStop: true, IsEnabled: true, IsVisible: true } control)
                    yield return control;
                foreach (var nested in FindTabStops(child)) yield return nested;
            }
        }





    }
}
