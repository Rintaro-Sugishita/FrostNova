using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.VisualHelpers;
using Microsoft.Xaml.Behaviors;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace FrostNova.Core.Wpf.Behaviors
{
    public class ColumnVisibilityMenuBehavior : Behavior<DataGrid>
    {
        private Popup? _popup;
        private StackPanel? _menuPanel;
        private Border? _menuBorder;
        private Button[] _menuButtons = [];
        private string? _settingsPath = null;

        private Button? _cornerButton;

        /// <summary>
        /// 列の表示状態を保存するフォルダ。未指定なら exe 隣
        /// (書き込み不可なら %APPDATA% 配下)。
        /// 同じ DataGrid に <see cref="DataGridColumnSizeSavingBehavior"/> が付いていて
        /// そちらに SavePath が指定されている場合はそれを引き継ぐ。
        /// </summary>
        public string SavePath
        {
            get { return (string)GetValue(SavePathProperty); }
            set { SetValue(SavePathProperty, value); }
        }
        public static readonly DependencyProperty SavePathProperty =
            DependencyProperty.Register(nameof(SavePath), typeof(string), typeof(ColumnVisibilityMenuBehavior));

        /// <summary>
        /// 保存先パス。バインディングの解決タイミングを待つため遅延で解決し、以後キャッシュする。
        /// </summary>
        private string SettingsPath => _settingsPath ??= GetSavePath();

        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.Unloaded += OnUnloaded;
            AssociatedObject.LayoutUpdated += AssociatedObject_LayoutUpdated;

            // The window is not known yet while the XAML is being loaded.
            AssociatedObject.Loaded += OnLoaded;
            WatchWindow(Window.GetWindow(AssociatedObject));
        }

        private Window? _window;

        private void OnLoaded(object sender, RoutedEventArgs e) => WatchWindow(Window.GetWindow(AssociatedObject));

        /// <summary>Saves the settings when the window closes. Replaces the window watched before.</summary>
        private void WatchWindow(Window? window)
        {
            if (_window != null) _window.Closed -= OnWindowClosed;
            _window = window;
            if (_window != null) _window.Closed += OnWindowClosed;
        }

        protected override void OnDetaching()
        {
            AssociatedObject.LayoutUpdated -= AssociatedObject_LayoutUpdated;
            AssociatedObject.Unloaded -= OnUnloaded;

            if (_cornerButton != null)
                _cornerButton.Click -= OnCornerClick;

            AssociatedObject.Loaded -= OnLoaded;
            WatchWindow(null);

            base.OnDetaching();
        }

        private void OnWindowClosed(object? sender, EventArgs e) => SaveColumnSettings();

        private void AssociatedObject_LayoutUpdated(object? sender, EventArgs e)
        {
            if (_cornerButton != null) return;

            _cornerButton = FindCornerButton(AssociatedObject);
            if (_cornerButton != null)
            {
                // 見つかったら即解除（LayoutUpdated は高頻度で発火するため）
                AssociatedObject.LayoutUpdated -= AssociatedObject_LayoutUpdated;
                _cornerButton.Click += OnCornerClick;
                CreatePopup();
                LoadColumnSettings();
            }
        }

        private Button? FindCornerButton(DependencyObject parent)
        {
            return GeneralHelper.FindVisualChildren<Button>(parent)
                .FirstOrDefault(b => b.Command == DataGrid.SelectAllCommand);
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            SaveColumnSettings();
            AssociatedObject.Unloaded -= OnUnloaded;
        }

        private void CreatePopup()
        {
            var isJapanese = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";
            var resetWidthsButton = new Button { Content = isJapanese ? "幅リセット" : "Reset widths", Margin = new Thickness(2) };
            var resetOrderButton  = new Button { Content = isJapanese ? "位置リセット" : "Reset order", Margin = new Thickness(2) };
            resetWidthsButton.Click += (_, _) => GetSizeBehavior()?.ResetWidths();
            resetOrderButton.Click  += (_, _) => GetSizeBehavior()?.ResetOrder();

            var buttonRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(5, 5, 5, 0)
            };
            buttonRow.Children.Add(resetWidthsButton);
            buttonRow.Children.Add(resetOrderButton);

            _menuPanel = new StackPanel { Margin = new Thickness(5, 0, 5, 5) };

            var outerPanel = new StackPanel();
            outerPanel.Children.Add(buttonRow);
            outerPanel.Children.Add(new Separator { Margin = new Thickness(0, 4, 0, 2) });
            outerPanel.Children.Add(_menuPanel);

            _menuButtons = [resetWidthsButton, resetOrderButton];
            _menuBorder = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4),
                // Room for the shadow.
                Margin = new Thickness(6, 2, 14, 14),
                Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Direction = 270, Opacity = 0.25 },
                Child = outerPanel
            };

            _popup = new Popup
            {
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true,
                Child = _menuBorder
            };
        }

        /// <summary>
        /// Takes the colors from the grid. The popup is not in its tree, so it cannot look them up by itself,
        /// and reading them each time it opens follows a theme change.
        /// </summary>
        private void ApplyMenuColors()
        {
            if (_menuBorder == null) return;

            Brush Find(string key, Brush fallback) => AssociatedObject.TryFindResource(key) as Brush ?? fallback;

            var text = Find("FrostNova.Brush.Text", SystemColors.WindowTextBrush);
            _menuBorder.Background = Find("FrostNova.Brush.Surface", SystemColors.WindowBrush);
            _menuBorder.BorderBrush = Find("FrostNova.Brush.Border", SystemColors.ActiveBorderBrush);

            foreach (var button in _menuButtons)
            {
                button.Background = Find("FrostNova.Brush.Control", SystemColors.ControlBrush);
                button.BorderBrush = Find("FrostNova.Brush.ControlBorder", SystemColors.ActiveBorderBrush);
                button.Foreground = text;
            }

            foreach (var item in _menuPanel!.Children.OfType<Control>())
                item.Foreground = text;
        }

        private DataGridColumnSizeSavingBehavior? GetSizeBehavior()
            => Microsoft.Xaml.Behaviors.Interaction.GetBehaviors(AssociatedObject)
                .OfType<DataGridColumnSizeSavingBehavior>()
                .FirstOrDefault();

        private void OnCornerClick(object sender, RoutedEventArgs e)
        {
            if (_popup == null || _menuPanel == null) return;

            _menuPanel.Children.Clear();

            foreach (var column in AssociatedObject.Columns)
            {
                // ForcedVisibility が設定されている列はメニューに表示しない
                if (DataGridColumnEx.GetForcedVisibility(column).HasValue) continue;

                var checkBox = new CheckBox
                {
                    Content = column.Header?.ToString(),
                    IsChecked = column.Visibility == Visibility.Visible,
                    Margin = new Thickness(4)
                };

                checkBox.Checked += (_, _) => column.Visibility = Visibility.Visible;
                checkBox.Unchecked += (_, _) => column.Visibility = Visibility.Collapsed;

                _menuPanel.Children.Add(checkBox);
            }

            ApplyMenuColors();
            _popup.PlacementTarget = sender as UIElement;
            _popup.IsOpen = true;
        }

        private static string GetColumnKey(DataGridColumn c)
            => DataGridSaveKeyHelper.GetColumnKey(c);

        private void SaveColumnSettings()
        {
            var settingsPath = SettingsPath;
            if (string.IsNullOrEmpty(settingsPath)) return;
            try
            {
                // ForcedVisibility が設定されている列はプログラマー管轄なので保存しない
                var data = AssociatedObject.Columns
                    .Where(c => !DataGridColumnEx.GetForcedVisibility(c).HasValue)
                    .Select(c => new ColumnState
                    {
                        Key = GetColumnKey(c),
                        IsVisible = c.Visibility == Visibility.Visible
                    }).ToList();

                var dir = Path.GetDirectoryName(settingsPath)!;
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(settingsPath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[ColumnVisibilityMenuBehavior] Save error: {ex}");
            }
        }

        private void LoadColumnSettings()
        {
            var settingsPath = SettingsPath;
            if (string.IsNullOrEmpty(settingsPath)) return;
            try
            {
                if (!File.Exists(settingsPath)) return;

                var json = File.ReadAllText(settingsPath);
                var data = JsonSerializer.Deserialize<List<ColumnState>>(json);
                if (data == null) return;

                var dict = data.ToDictionary(x => x.Key);
                foreach (var column in AssociatedObject.Columns)
                {
                    // ForcedVisibility が設定されている列は OnForcedVisibilityChanged が管理するのでスキップ
                    if (DataGridColumnEx.GetForcedVisibility(column).HasValue) continue;

                    var key = GetColumnKey(column);
                    if (dict.TryGetValue(key, out var state))
                        column.Visibility = state.IsVisible ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[ColumnVisibilityMenuBehavior] Load error: {ex}");
            }
        }

        private string GetSavePath()
        {
            var key = DataGridSaveKeyHelper.GetGridKey(AssociatedObject);
            if (string.IsNullOrEmpty(key)) return string.Empty;

            // 保存先の優先順:
            //   1. このビヘイビアの SavePath
            //   2. 同じ DataGrid に付いた DataGridColumnSizeSavingBehavior の SavePath
            //   3. exe 隣。ただし MSIX(ストアアプリ)や Program Files 配下は読み取り専用なので
            //      GetWritableBasePath が %APPDATA% 配下へ退避する。
            //      (単一ファイル発行では Assembly.Location が空になるため BaseDirectory 基準)
            string path = SavePath;
            if (string.IsNullOrEmpty(path))
            {
                path = GetSizeBehavior()?.SavePath ?? string.Empty;
            }
            if (string.IsNullOrEmpty(path))
            {
                path = FrostNova.Core.PathHelpers.PathHelper.GetWritableBasePath();
            }

            return System.IO.Path.Combine(path, "windowSizeData", "gridColumnVis", key + ".json");
        }

        private class ColumnState
        {
            public string Key { get; set; } = string.Empty;
            public bool IsVisible { get; set; }
        }
    }
}
