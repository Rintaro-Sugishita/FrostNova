using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;

namespace FrostNova.Core.Wpf.Theming
{
    /// <summary>テーマの選び方。</summary>
    public enum FrostNovaThemeMode
    {
        /// <summary>Windows のアプリ用テーマ（AppsUseLightTheme）に従う。</summary>
        System,
        /// <summary>常に明色。</summary>
        Light,
        /// <summary>常に暗色。</summary>
        Dark,
    }

    /// <summary>
    /// FrostNova の共有ダイアログ（MessageWindow / ProgressWindow）と共有スタイルの
    /// 明暗を切り替える継ぎ目(seam)。
    ///
    /// ライブラリ側はアプリの設定クラスを知らないので、配色の正本をここに置き、
    /// アプリは起動時と設定変更時に <see cref="Mode"/> を入れるだけでよい。
    /// 既定は <see cref="FrostNovaThemeMode.Light"/>＝テーマを知らない既存アプリの見た目は変わらない。
    /// OS 追従にしたいアプリだけ <c>Mode = FrostNovaThemeMode.System</c> を明示する。
    /// </summary>
    public static class FrostNovaTheme
    {
        /// <summary>テーマ辞書を見分けるための目印キー（ThemeLight/ThemeDark.xaml が持つ）。</summary>
        private const string ThemeDictionaryKindKey = "FrostNova.ThemeDictionaryKind";

        private static readonly Uri LightUri =
            new Uri("pack://application:,,,/FrostNova.Core.Wpf;component/Resources/ThemeLight.xaml", UriKind.Absolute);
        private static readonly Uri DarkUri =
            new Uri("pack://application:,,,/FrostNova.Core.Wpf;component/Resources/ThemeDark.xaml", UriKind.Absolute);

        private static FrostNovaThemeMode _mode = FrostNovaThemeMode.Light;
        private static bool _watchingOs;

        /// <summary>
        /// テーマが切り替わったときに発火する。
        /// <see cref="Attach"/> 済みのウィンドウは自分で追従するので、アプリ側で購読する必要はない。
        /// </summary>
        public static event Action? Changed;

        /// <summary>現在のテーマの選び方。設定すると <see cref="Changed"/> が発火する。</summary>
        public static FrostNovaThemeMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value) { return; }
                _mode = value;
                if (value == FrostNovaThemeMode.System) { StartWatchingOs(); }
                RaiseChanged();
            }
        }

        /// <summary>いま暗色で描くべきか。</summary>
        public static bool IsDark =>
            _mode switch
            {
                FrostNovaThemeMode.Dark => true,
                FrostNovaThemeMode.Light => false,
                _ => IsOsDark(),
            };

        /// <summary>Windows のアプリ用テーマが暗色か（取得できないときは false）。</summary>
        public static bool IsOsDark()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }

        /// <summary>現在のテーマの配色辞書を作る。</summary>
        /// <remarks>
        /// 呼び出しごとに新しいインスタンスを返す。UI スレッドが複数あるアプリでも
        /// 同じ Freezable を共有しないようにするため。
        /// </remarks>
        public static ResourceDictionary CreateDictionary()
            => new ResourceDictionary { Source = IsDark ? DarkUri : LightUri };

        /// <summary>
        /// 対象の <see cref="ResourceDictionary"/> を現在のテーマへ合わせる。
        /// 何度呼んでも辞書は積み上がらない。
        /// </summary>
        /// <remarks>
        /// 入れ子の辞書まで辿って差し替えるのが肝心なところ。
        /// スタイル辞書(ButtonStyles.xaml など)は、自分だけをマージしている既存アプリでも
        /// キーが解決できるよう明色テーマを入れ子に持っている。そして WPF は
        /// 「スタイルの中の DynamicResource」をまずそのスタイルを抱えている辞書から引くので、
        /// アプリの Application.Resources の末尾に暗色を足しただけでは、その入れ子の明色が勝ってしまう。
        /// （DataGrid のヘッダだけ明色のまま残る、という形で出る。）
        /// </remarks>
        public static void Apply(ResourceDictionary? target)
        {
            if (target == null) { return; }

            ReplaceNested(target, new HashSet<ResourceDictionary>());

            // 直下にテーマ辞書が無ければ足す(末尾が最優先で引かれる)。
            foreach (var d in target.MergedDictionaries)
            {
                if (d != null && IsThemeDictionary(d)) { return; }
            }
            target.MergedDictionaries.Add(CreateDictionary());
        }

        /// <summary>辞書の木を辿り、見つけたテーマ辞書を現在のテーマのものへ入れ替える。</summary>
        private static void ReplaceNested(ResourceDictionary dictionary, HashSet<ResourceDictionary> visited)
        {
            // 同じ辞書インスタンスが複数箇所から参照されるので、二度処理しない(循環よけも兼ねる)。
            if (!visited.Add(dictionary)) { return; }

            var merged = dictionary.MergedDictionaries;
            for (int i = 0; i < merged.Count; i++)
            {
                var child = merged[i];
                if (child == null) { continue; }

                if (IsThemeDictionary(child))
                {
                    if (!IsCurrentTheme(child))
                    {
                        merged[i] = CreateDictionary();
                    }
                    continue;
                }
                ReplaceNested(child, visited);
            }
        }

        /// <summary>
        /// その辞書自身がテーマ辞書か。
        /// </summary>
        /// <remarks>
        /// <see cref="ResourceDictionary.Contains"/> はマージ先まで見てしまうので使えない。
        /// それだと「テーマ辞書を入れ子に持っているだけのスタイル辞書」まで
        /// テーマ辞書と見なして丸ごと差し替え、スタイルが消える。
        /// <see cref="ResourceDictionary.Keys"/> は自分のキーだけを返す。
        /// </remarks>
        private static bool IsThemeDictionary(ResourceDictionary dictionary)
        {
            foreach (var key in dictionary.Keys)
            {
                if (key as string == ThemeDictionaryKindKey) { return true; }
            }
            return false;
        }

        /// <summary>その辞書が今のテーマのものか。</summary>
        private static bool IsCurrentTheme(ResourceDictionary dictionary)
        {
            try
            {
                return dictionary[ThemeDictionaryKindKey] as string
                    == (IsDark ? "Dark" : "Light");
            }
            catch { return false; }
        }

        /// <summary>アプリ全体（<see cref="Application.Resources"/>）へ現在のテーマを適用する。</summary>
        public static void ApplyToApplication() => Apply(Application.Current?.Resources);

        /// <summary>
        /// ウィンドウをテーマに追従させる。配色の差し替えとタイトルバーの明暗を引き受け、
        /// 以後 <see cref="Changed"/> のたびに自動で付け替える（Closed で購読解除）。
        /// </summary>
        public static void Attach(Window? window)
        {
            if (window == null) { return; }

            void ApplyToWindow()
            {
                Apply(window.Resources);
                ApplyTitleBar(window);
            }

            ApplyToWindow();

            // ハンドル確定前は DWM を叩けないので、確定後にもう一度当てる。
            window.SourceInitialized += (_, __) => ApplyTitleBar(window);

            Action handler = () =>
            {
                try { window.Dispatcher.Invoke(ApplyToWindow); } catch { }
            };
            Changed += handler;
            window.Closed += (_, __) => Changed -= handler;
        }

        /// <summary>
        /// タイトルバー（OS 描画）の明暗を合わせる。Windows 10 20H1 以前など未対応環境では黙って何もしない。
        /// </summary>
        public static void ApplyTitleBar(Window? window, bool? dark = null)
        {
            if (window == null) { return; }
            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) { return; }   // まだ表示前（SourceInitialized で再適用される）
                int value = (dark ?? IsDark) ? 1 : 0;
                const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;       // 新しいビルド
                const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;   // 初期の 20H1
                if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref value, sizeof(int));
                }
            }
            catch { }
        }

        /// <summary>System モードのとき、OS 側のテーマ変更に追従する。</summary>
        private static void StartWatchingOs()
        {
            if (_watchingOs) { return; }
            try
            {
                Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
                {
                    if (e.Category == Microsoft.Win32.UserPreferenceCategory.General &&
                        _mode == FrostNovaThemeMode.System)
                    {
                        RaiseChanged();
                    }
                };
                _watchingOs = true;
            }
            catch { }
        }

        private static void RaiseChanged()
        {
            var handlers = Changed;
            if (handlers == null) { return; }
            foreach (Action h in handlers.GetInvocationList())
            {
                try { h(); } catch { }
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    }
}
