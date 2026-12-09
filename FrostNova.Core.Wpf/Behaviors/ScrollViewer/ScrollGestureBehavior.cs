using FrostNova.Core.Wpf.VisualHelpers;
using Microsoft.Xaml.Behaviors;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace FrostNova.Core.Wpf.Behaviors
{

    /// <summary>
    /// Provides a behavior that enables enhanced mouse wheel and horizontal scroll gesture support for a <see
    /// cref="ScrollViewer"/>.
    /// </summary>
    /// <remarks>Attach this behavior to a <see cref="ScrollViewer"/> to enable handling of both vertical and
    /// horizontal mouse wheel gestures, including support for horizontal scrolling via Shift+Mouse Wheel or dedicated
    /// horizontal wheel devices. When the target cannot scroll vertically (vertical scrolling disabled, or the content
    /// already fits) a plain wheel gesture falls back to horizontal scrolling. Gestures the behavior cannot act on are
    /// left unhandled so that the application and any outer <see cref="ScrollViewer"/> still receive them; Ctrl+Wheel
    /// is always left to the application, since it is commonly used for zooming. This behavior is intended for use in
    /// WPF applications and should not be used in design mode.</remarks>
    public class ScrollGestureBehavior : Behavior<FrameworkElement>
    {

        ScrollViewer? _attachTarget = null!;

        /// <summary>
        /// 
        /// </summary>
        protected override void OnAttached()
        {
            base.OnAttached();

            GeneralHelper.ResolveChildWhenLoaded<ScrollViewer>(AssociatedObject, scrollViewer =>
            {
                if (scrollViewer != null)
                {
                    _attachTarget = scrollViewer;
                    SetHook();
                }
            });
        }

        /// <summary>
        /// 
        /// </summary>
        protected override void OnDetaching()
        {
            base.OnDetaching();

            if (_attachTarget != null) _attachTarget.Loaded -= OnTargetLoaded;
            if (_pendingWindow != null)
            {
                _pendingWindow.SourceInitialized -= OnWindowSourceInitialized;
                _pendingWindow = null;
            }
            if (hwndSource != null)
            {
                hwndSource.RemoveHook(WndProc);
                hwndSource = null;
            }
        }

        private Window? _pendingWindow;

        /// <summary>
        /// ホイールメッセージを拾うためのフックをウィンドウに張る。
        /// XAML の i:Interaction.Behaviors で載せた場合、Attach はウィンドウの HWND が
        /// 作られる前に走る。そのときは PresentationSource が null で何も張れないので、
        /// Loaded / SourceInitialized を待って張り直す。
        /// (以前はここで黙って諦めていたため、XAML から載せた behavior は丸ごと無効だった)
        /// </summary>
        private void SetHook()
        {
            if (_attachTarget == null || hwndSource != null) return;

            var window = Window.GetWindow(_attachTarget);
            if (window == null)
            {
                // まだウィンドウに繋がっていない
                _attachTarget.Loaded -= OnTargetLoaded;
                _attachTarget.Loaded += OnTargetLoaded;
                return;
            }

            if (PresentationSource.FromVisual(window) is not HwndSource source)
            {
                // ウィンドウはあるが HWND がまだ無い(Show 前)
                _pendingWindow = window;
                window.SourceInitialized -= OnWindowSourceInitialized;
                window.SourceInitialized += OnWindowSourceInitialized;
                return;
            }

            hwndSource = source;
            hwndSource.AddHook(WndProc);
        }

        private void OnTargetLoaded(object sender, RoutedEventArgs e)
        {
            if (_attachTarget != null) _attachTarget.Loaded -= OnTargetLoaded;
            SetHook();
        }

        private void OnWindowSourceInitialized(object? sender, EventArgs e)
        {
            if (sender is Window w) w.SourceInitialized -= OnWindowSourceInitialized;
            _pendingWindow = null;
            SetHook();
        }

        private HwndSource? hwndSource;
        private const int WM_MOUSEHWHEEL = 0x020E;
        private const int WM_MOUSEWHEEL = 0x020A;

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_attachTarget == null) return IntPtr.Zero;

            int delta = (short)((((long)wParam) >> 16) & 0xFFFF);
            if (msg == WM_MOUSEHWHEEL)
            {
                try
                {
                    if (GeneralHelper.IsInMousePoint(_attachTarget) == false) return IntPtr.Zero;
                    // 送る先が無いなら握らない。handled にすると外側の ScrollViewer まで止めてしまう。
                    if (_attachTarget.ScrollableWidth <= 0) return IntPtr.Zero;

                    _attachTarget.ScrollToHorizontalOffset(_attachTarget.HorizontalOffset + delta);
                    handled = true;
                }
                catch { return IntPtr.Zero; }

            }
            else if (msg == WM_MOUSEWHEEL)
            {
                try
                {

                    if (GeneralHelper.IsInMousePoint(_attachTarget) == false) return IntPtr.Zero;

                    // Ctrl+ホイールはアプリ側のズームに使われる定番の操作。ここで handled にすると
                    // WPF のホイールイベントそのものが作られず、載せた側が受け取れないので手を出さない。
                    if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control) return IntPtr.Zero;

                    // 縦に送れるか。縦スクロールを無効にしている、または中身が収まっているときは送れない。
                    bool canScrollVertical = _attachTarget.ScrollableHeight > 0;

                    // Shift+ホイールは横スクロール。加えて、縦に送れない ScrollViewer でも横に余りが
                    // あるなら横に回す。そうしないと縦無効の ScrollViewer ではホイールが丸ごと死ぬ
                    // (この behavior が handled にする一方、縦には動かせないため)。
                    if (Keyboard.Modifiers == ModifierKeys.Shift || delta == 0 || !canScrollVertical)
                    {
                        // 横スクロール扱い
                        if (_attachTarget.ScrollableWidth <= 0) return IntPtr.Zero;
                        _attachTarget.ScrollToHorizontalOffset(_attachTarget.HorizontalOffset - delta);
                    }
                    else
                    {
                        // 任意の係数をかけてスクロール速度を調整(かけないと早すぎる)
                        if (_attachTarget.CanContentScroll)
                        {
                            if (delta > 0) _attachTarget.LineUp();
                            else _attachTarget.LineDown();
                        }
                        else
                        {
                            double adjusted = delta * 0.3;
                            _attachTarget.ScrollToVerticalOffset(_attachTarget.VerticalOffset - adjusted);
                        }

                    }
                    handled = true;
                }
                catch { return IntPtr.Zero; }
            }

            return IntPtr.Zero;
        }


    }
}
