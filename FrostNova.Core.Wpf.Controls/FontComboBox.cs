using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using FrostNova.Core.Common;
using FrostNova.Core.Wpf.Controls.Theming;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Selects a font. The list can be searched by the names of the fonts in any language, and shows the recently used
    /// ones first. They are kept for each application in the user's data folder.
    /// </summary>
    [TemplatePart(Name = "PART_ComboBox", Type = typeof(SearchComboBox))]
    public class FontComboBox : Control
    {
        static FontComboBox()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(FontComboBox), new FrameworkPropertyMetadata(typeof(FontComboBox)));
        }
        public FontComboBox()
        {
            ControlTheme.Follow(this);
            FontFamilies = new NotifyCollection<FontFamily>();

            FontFamilies.AddRange(GetFontList());

        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (GetTemplateChild("PART_ComboBox") is not SearchComboBox comboBox) return;

            comboBox.SearchTextSelector = GetSearchText;
            // 別の欄で選ばれたフォントも出るように、開くたびに読み直す
            comboBox.DropDownOpened += (_, _) =>
            {
                // 全フォントの名前を読むのは遅いので、一覧を見せている裏で済ませる
                if (SearchTexts.IsEmpty)
                {
                    var fonts = FontFamilies.ToList();
                    Task.Run(() => fonts.ForEach(x => GetSearchText(x)));
                }
                if (MaxRecentFonts <= 0) return;
                comboBox.RecentItems.Clear();
                foreach (var name in ReadRecentFonts())
                {
                    if (FontFamilies.FirstOrDefault(x => x.Source == name) is { } font) comboBox.RecentItems.Add(font);
                }
            };
            comboBox.SelectionCommitted += (_, _) =>
            {
                if (MaxRecentFonts > 0) SaveRecentFonts(comboBox.RecentItems.OfType<FontFamily>().Select(x => x.Source));
            };
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> SearchTexts = [];

        /// <summary>"Meiryo" is also found as "メイリオ".</summary>
        private static string GetSearchText(object item)
        {
            var font = (FontFamily)item;
            if (!SearchTexts.TryGetValue(font.Source, out var text))
                SearchTexts[font.Source] = text = string.Join("\n", font.FamilyNames.Values.Prepend(font.Source).Distinct());
            return text;
        }

        internal static string GetRecentFontsPath()
            => System.IO.Path.Combine(FrostNova.Core.PathHelpers.PathHelper.GetUserDataPath(), "recentFonts.txt");

        private static string[] ReadRecentFonts()
        {
            try
            {
                var path = GetRecentFontsPath();
                return System.IO.File.Exists(path) ? System.IO.File.ReadAllLines(path) : [];
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        private static void SaveRecentFonts(IEnumerable<string> names)
        {
            // 履歴が残らないだけなので、書けなくても選択は続ける
            try
            {
                var path = GetRecentFontsPath();
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                System.IO.File.WriteAllLines(path, names);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"[FontComboBox] Save error: {ex}");
            }
        }


        /// <summary>
        /// selected value
        /// </summary>
        public FontFamily SelectedFontFamily
        {
            get { return (FontFamily)GetValue(SelectedFontFamilyProperty); }
            set { SetValue(SelectedFontFamilyProperty, value); }
        }
        public static DependencyProperty SelectedFontFamilyProperty = DependencyProperty.Register(nameof(SelectedFontFamily), typeof(FontFamily), typeof(FontComboBox),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        /// <summary>
        /// fonts
        /// </summary>
        public NotifyCollection<FontFamily> FontFamilies
        {
            get { return (NotifyCollection<FontFamily>)GetValue(FontFamiliesProperty); }
            private set { SetValue(FontFamiliesProperty, value); }
        }
        public static DependencyProperty FontFamiliesProperty = DependencyProperty.Register(nameof(FontFamilies), typeof(NotifyCollection<FontFamily>), typeof(FontComboBox));

        /// <summary>
        /// Whether to display text with the font family applied
        /// </summary>
        public bool FontTextVisibility
        {
            get { return (bool)GetValue(FontTextVisibilityProperty); }
            set { SetValue(FontTextVisibilityProperty, value); }
        }
        public static DependencyProperty FontTextVisibilityProperty = DependencyProperty.Register(nameof(FontTextVisibility), typeof(bool), typeof(FontComboBox),new PropertyMetadata(true));

        /// <summary>
        /// Whether to display text without the font family applied
        /// </summary>
        public bool NormalTextVisibility
        {
            get { return (bool)GetValue(NormalTextVisibilityProperty); }
            set { SetValue(NormalTextVisibilityProperty, value); }
        }
        public static DependencyProperty NormalTextVisibilityProperty = DependencyProperty.Register(nameof(NormalTextVisibility), typeof(bool), typeof(FontComboBox), new PropertyMetadata(true));



        /// <summary>How many recently used fonts are shown. 0 shows none and does not record them.</summary>
        public int MaxRecentFonts
        {
            get => (int)GetValue(MaxRecentFontsProperty);
            set => SetValue(MaxRecentFontsProperty, value);
        }
        public static readonly DependencyProperty MaxRecentFontsProperty = DependencyProperty.Register(nameof(MaxRecentFonts), typeof(int), typeof(FontComboBox), new PropertyMetadata(5));

        /// <summary>
        /// すべてのフォントを取得するメソッド
        /// </summary>
        /// <returns></returns>
        private ICollection<FontFamily> GetFontList()
        {
            return Fonts.SystemFontFamilies.OrderBy(font => font.Source, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }
}
