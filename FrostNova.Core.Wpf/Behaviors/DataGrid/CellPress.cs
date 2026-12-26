using FrostNova.Core.Wpf.AttachedProperties;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FrostNova.Core.Wpf.Behaviors
{
    /// <summary>Lets the button drawn in a cell that is not edited work like the real one, with a single click.</summary>
    public static class CellPress
    {
        private static readonly DependencyProperty IsAttachedProperty = DependencyProperty.RegisterAttached(
            "IsAttached", typeof(bool), typeof(CellPress), new PropertyMetadata(false));

        /// <summary>Watches the presses on <see cref="DataGridEx.IsCellButtonProperty"/> elements of the grid.</summary>
        public static void Attach(DataGrid? grid)
        {
            if (grid == null || (bool)grid.GetValue(IsAttachedProperty)) return;
            grid.SetValue(IsAttachedProperty, true);
            grid.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not DependencyObject pressed) return;
                if (FindCell(grid, pressed, DataGridEx.GetIsCellButton, out bool isOnButton) is { IsEditing: false } cell && isOnButton)
                    PressInEditMode(grid, cell, e);
            };
        }

        /// <summary>The cell of the grid that was pressed, and whether the press was on an element that matches.</summary>
        internal static DataGridCell? FindCell(DataGrid grid, DependencyObject pressed, Func<DependencyObject, bool> match, out bool isOnMatch)
        {
            isOnMatch = false;
            for (DependencyObject? element = pressed; element != null; element = GetParent(element))
            {
                if (element is DataGridCell cell)
                    // セルの中に別の DataGrid があるときは、その DataGrid に任せる
                    return ItemsControl.ItemsControlFromItemContainer(DataGridRow.GetRowContainingElement(cell)) == grid ? cell : null;
                isOnMatch |= match(element);
            }
            return null;
        }

        /// <summary>
        /// Enters edit mode first and then passes the press on to the control that is at that place by then.
        /// Entering edit mode replaces the elements of the cell, so the press would be lost with the one that took it.
        /// </summary>
        internal static void PressInEditMode(DataGrid grid, DataGridCell cell, MouseButtonEventArgs e)
        {
            var point = PositionOf(e, cell);
            grid.CurrentCell = new DataGridCellInfo(cell);
            DataGridEditOnEnterBehavior.EnterEdit(cell, grid);
            if (!cell.IsEditing) return;
            cell.UpdateLayout();
            if (cell.InputHitTest(point) is not { } target) return;

            e.Handled = true;
            var press = new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, e.ChangedButton, e.StylusDevice)
            {
                RoutedEvent = Mouse.PreviewMouseDownEvent
            };
            target.RaiseEvent(press);
            if (press.Handled) return;
            press.RoutedEvent = Mouse.MouseDownEvent;
            target.RaiseEvent(press);
        }

        /// <summary>Where the cell was pressed. Must be read before the elements of the cell are replaced.</summary>
        private static Point PositionOf(MouseButtonEventArgs e, DataGridCell cell)
        {
            var point = e.GetPosition(cell);
            if (new Rect(cell.RenderSize).Contains(point)) return point;

            // 位置は今のマウスから求められるので、押した直後に動いていたり、実際のマウスによらない押下だったりするとセルの外になる
            var pressed = e.OriginalSource as DependencyObject;
            while (pressed != null && pressed is not UIElement) pressed = GetParent(pressed);
            return pressed is UIElement element && cell.IsAncestorOf(element)
                ? element.TranslatePoint(new Point(element.RenderSize.Width / 2, element.RenderSize.Height / 2), cell)
                : point;
        }

        /// <summary>
        /// The parent of what was pressed. Text made of parts (a link, a caption with an access key) reports the part,
        /// which is not a visual.
        /// </summary>
        internal static DependencyObject? GetParent(DependencyObject element)
            => element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
    }
}
