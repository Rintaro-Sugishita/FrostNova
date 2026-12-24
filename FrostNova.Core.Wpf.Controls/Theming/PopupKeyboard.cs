using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace FrostNova.Core.Wpf.Controls.Theming
{
    /// <summary>Lets a popup opened by a toggle button be used with the keyboard.</summary>
    internal static class PopupKeyboard
    {
        /// <summary>
        /// Moves the focus into the opened popup. Enter confirms and Escape cancels, and the focus returns to the button.
        /// </summary>
        public static void Enable(Popup popup, UIElement content, ToggleButton toggleButton, Action confirm,
            Func<bool>? canTakeFocus = null)
        {
            popup.Opened += (_, _) =>
            {
                if (canTakeFocus?.Invoke() == false) return;
                popup.Dispatcher.BeginInvoke(
                    () => content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)), DispatcherPriority.Input);
            };
            content.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) confirm();
                else if (e.Key == Key.Escape) toggleButton.IsChecked = false;
                else return;
                e.Handled = true;
                toggleButton.Focus();
            };
        }
    }
}
