using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace FrostNova.Core.WpfTest
{
    /// <summary>Runs WPF code in tests.</summary>
    internal static class Ui
    {
        [ThreadStatic] private static List<Window>? _windows;
        private static List<Window> Windows => _windows ??= [];

        /// <summary>Runs the test on an STA thread, as WPF requires, and fails when it does not end.</summary>
        public static void Run(Action test)
        {
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try { test(); }
                catch (Exception ex) { error = ex; }
                finally
                {
                    // Shutting down with a window still open can wait forever.
                    foreach (var window in Windows) window.Close();
                    Windows.Clear();
                    Idle(Dispatcher.CurrentDispatcher); // popups close a little later than their window
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "The UI thread is blocked.");
            if (error != null) throw new InvalidOperationException(error.ToString(), error);
        }

        /// <summary>Shows the content outside the screen, with the FrostNova styles, and waits for its layout.</summary>
        public static Window Show(UIElement content, double width = 400, double height = 300)
        {
            var window = new Window
            {
                Content = content, Width = width, Height = height, Left = -10000, Top = -10000,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false,
            };
            window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/FrostNova.Core.Wpf.Controls;component/Themes/FrostNovaCustomDictionary.xaml", UriKind.Relative),
            });
            Windows.Add(window);
            window.Show();
            Idle(window);
            return window;
        }

        public static void Idle(Dispatcher dispatcher) => dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        public static void Idle(DispatcherObject target)
            => target.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        public static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var nested in Find<T>(child)) yield return nested;
            }
        }
    }
}
