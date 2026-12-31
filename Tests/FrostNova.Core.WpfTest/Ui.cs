using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FrostNova.Core.WpfTest
{
    /// <summary>Runs WPF code in tests.</summary>
    internal static class Ui
    {
        /// <summary>
        /// Collection of the test classes that click. They take turns, as only one window at a time can capture the mouse and be active.
        /// </summary>
        public const string ClickingTests = "Clicking";

        [ThreadStatic] private static List<Window>? _windows;
        private static int _clicks;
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

        /// <summary>
        /// Clicks the middle of the element. The input goes straight to WPF, so the real mouse is neither moved nor needed.
        /// </summary>
        public static void Click(FrameworkElement element)
        {
            // Windows gives the click to the front window at that place. Tests run at the same time, also in other processes,
            // so every click gets a place of its own.
            var window = Window.GetWindow(element);
            (window.Left, window.Top) = (-20000 + Environment.ProcessId / 4 % 10 * 900, -5000 - Interlocked.Increment(ref _clicks) % 30 * 500);

            var source = PresentationSource.FromVisual(element);
            var point = source.CompositionTarget.TransformToDevice.Transform(
                element.TransformToAncestor((Visual)source.RootVisual).Transform(new Point(element.ActualWidth / 2, element.ActualHeight / 2)));
            const int activate = 0x02, move = 0x10, press = 0x40, release = 0x80; // RawMouseActions
            // Every report activates the mouse: WPF drops the others once it notices that the real mouse is elsewhere.
            // Do not wait in between either, as WPF would then look up the real position and the press would leave the element.
            Report(source, activate | move, point);
            SetLeftButton(true);
            Report(source, activate | move | press, point);
            SetLeftButton(false);
            Report(source, activate | move | release, point);
            Idle(element);
        }

        private static void Report(PresentationSource source, int actions, Point point)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var assembly = typeof(Mouse).Assembly;
            var report = assembly.GetType("System.Windows.Input.RawMouseInputReport")!.GetConstructors(flags)[0].Invoke(
                [InputMode.Foreground, Environment.TickCount, source,
                 Enum.ToObject(assembly.GetType("System.Windows.Input.RawMouseActions")!, actions), (int)point.X, (int)point.Y, 0, IntPtr.Zero]);
            var args = (InputEventArgs)assembly.GetType("System.Windows.Input.InputReportEventArgs")!.GetConstructors(flags)[0]
                .Invoke([Mouse.PrimaryDevice, report]);
            args.RoutedEvent = (RoutedEvent)typeof(InputManager).GetField("PreviewInputReportEvent", flags)!.GetValue(null)!;
            InputManager.Current.ProcessInput(args);
        }

        /// <summary>Presses Tab, or Shift+Tab, on the element that has the focus.</summary>
        public static void Tab(bool isBackward)
        {
            const int shift = 0x10, leftShift = 0xA0, tab = 0x09;
            var focused = (Visual)Keyboard.FocusedElement;
            SetKey(tab, true);
            SetKey(shift, isBackward);
            SetKey(leftShift, isBackward);
            InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(focused), Environment.TickCount, Key.Tab)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent, // WPF raises KeyDown after this
            });
            foreach (int key in new[] { tab, shift, leftShift }) SetKey(key, false);
            Idle(focused);
        }

        private static void SetLeftButton(bool isPressed) => SetKey(1, isPressed);

        // Affects only what this thread sees.
        private static void SetKey(int key, bool isPressed)
        {
            var keys = new byte[256];
            GetKeyboardState(keys);
            keys[key] = (byte)(isPressed ? 0x80 : 0);
            SetKeyboardState(keys);
        }

        [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] keys);
        [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] keys);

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
