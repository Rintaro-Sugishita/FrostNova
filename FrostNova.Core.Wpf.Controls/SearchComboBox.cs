using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using FrostNova.Core.Wpf.Controls.Theming;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// A combo box with a search box in its list, for long lists. The search ignores case, character width, and the
    /// difference between hiragana and katakana, and words separated by a space must all match.
    /// </summary>
    [TemplatePart(Name = "PART_Popup", Type = typeof(Popup))]
    [TemplatePart(Name = "PART_SearchBox", Type = typeof(TextBox))]
    [TemplatePart(Name = "PART_List", Type = typeof(ListBox))]
    [TemplatePart(Name = "PART_Button", Type = typeof(ToggleButton))]
    public class SearchComboBox : Control
    {
        private const int PageRows = 8;

        private Popup? _popup;
        private TextBox? _searchBox;
        private ListBox? _list;
        private ToggleButton? _button;
        private bool _isSyncing;
        private List<object> _candidates = [];
        // 検索する文字は、最初に検索されるときに読む
        private List<string>? _candidateTexts;

        static SearchComboBox()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(SearchComboBox), new FrameworkPropertyMetadata(typeof(SearchComboBox)));
        }

        public SearchComboBox() => ControlTheme.Follow(this);

        /// <summary>Occurs when the user has chosen an item, even the one that was selected before.</summary>
        public event EventHandler? SelectionCommitted;

        /// <summary>Occurs before the list is shown.</summary>
        public event EventHandler? DropDownOpened;

        #region properties

        public IEnumerable? ItemsSource
        {
            get => (IEnumerable?)GetValue(ItemsSourceProperty);
            set => SetValue(ItemsSourceProperty, value);
        }
        public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(nameof(ItemsSource),
            typeof(IEnumerable), typeof(SearchComboBox), new PropertyMetadata(null, (d, e) => ((SearchComboBox)d).OnItemsSourceChanged(e)));

        public object? SelectedItem
        {
            get => GetValue(SelectedItemProperty);
            set => SetValue(SelectedItemProperty, value);
        }
        public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(nameof(SelectedItem),
            typeof(object), typeof(SearchComboBox), new FrameworkPropertyMetadata(null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((SearchComboBox)d).OnSelectedItemChanged()));

        /// <summary>
        /// The value of <see cref="SelectedValuePath"/> of the selected item. A value that no item has is kept, and the
        /// item is selected as soon as the items contain it.
        /// </summary>
        public object? SelectedValue
        {
            get => GetValue(SelectedValueProperty);
            set => SetValue(SelectedValueProperty, value);
        }
        public static readonly DependencyProperty SelectedValueProperty = DependencyProperty.Register(nameof(SelectedValue),
            typeof(object), typeof(SearchComboBox), new FrameworkPropertyMetadata(null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((SearchComboBox)d).SelectByValue()));

        /// <summary>Property of the items used as <see cref="SelectedValue"/>. The item itself when empty.</summary>
        public string? SelectedValuePath
        {
            get => (string?)GetValue(SelectedValuePathProperty);
            set => SetValue(SelectedValuePathProperty, value);
        }
        public static readonly DependencyProperty SelectedValuePathProperty = DependencyProperty.Register(nameof(SelectedValuePath),
            typeof(string), typeof(SearchComboBox), new PropertyMetadata(null, (d, _) => ((SearchComboBox)d).OnSelectedValuePathChanged()));

        /// <summary>Property of the items to be shown and searched, like "Name" or "Customer.Name".</summary>
        public string? DisplayMemberPath
        {
            get => (string?)GetValue(DisplayMemberPathProperty);
            set => SetValue(DisplayMemberPathProperty, value);
        }
        public static readonly DependencyProperty DisplayMemberPathProperty = DependencyProperty.Register(nameof(DisplayMemberPath),
            typeof(string), typeof(SearchComboBox), new PropertyMetadata(null, (d, _) => ((SearchComboBox)d).UpdateItemTemplate()));

        /// <summary>Shows the items. <see cref="DisplayMemberPath"/> is still used by the search.</summary>
        public DataTemplate? ItemTemplate
        {
            get => (DataTemplate?)GetValue(ItemTemplateProperty);
            set => SetValue(ItemTemplateProperty, value);
        }
        public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(nameof(ItemTemplate),
            typeof(DataTemplate), typeof(SearchComboBox), new PropertyMetadata(null, (d, _) => ((SearchComboBox)d).UpdateItemTemplate()));

        private static readonly DependencyPropertyKey ActualItemTemplatePropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(ActualItemTemplate), typeof(DataTemplate), typeof(SearchComboBox), new PropertyMetadata(null));
        public static readonly DependencyProperty ActualItemTemplateProperty = ActualItemTemplatePropertyKey.DependencyProperty;
        /// <summary>The template in use, made from <see cref="ItemTemplate"/> or <see cref="DisplayMemberPath"/>.</summary>
        public DataTemplate? ActualItemTemplate => (DataTemplate?)GetValue(ActualItemTemplateProperty);

        /// <summary>Gets the text to be searched. Use it when an item has other names than the one shown.</summary>
        public Func<object, string>? SearchTextSelector
        {
            get => (Func<object, string>?)GetValue(SearchTextSelectorProperty);
            set => SetValue(SearchTextSelectorProperty, value);
        }
        public static readonly DependencyProperty SearchTextSelectorProperty = DependencyProperty.Register(nameof(SearchTextSelector),
            typeof(Func<object, string>), typeof(SearchComboBox));

        /// <summary>Shown while nothing is selected.</summary>
        public string? Placeholder
        {
            get => (string?)GetValue(PlaceholderProperty);
            set => SetValue(PlaceholderProperty, value);
        }
        public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(nameof(Placeholder),
            typeof(string), typeof(SearchComboBox));

        public bool IsDropDownOpen
        {
            get => (bool)GetValue(IsDropDownOpenProperty);
            set => SetValue(IsDropDownOpenProperty, value);
        }
        public static readonly DependencyProperty IsDropDownOpenProperty = DependencyProperty.Register(nameof(IsDropDownOpen),
            typeof(bool), typeof(SearchComboBox), new FrameworkPropertyMetadata(false,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((SearchComboBox)d).OnIsDropDownOpenChanged((bool)e.NewValue)));

        public double MaxDropDownHeight
        {
            get => (double)GetValue(MaxDropDownHeightProperty);
            set => SetValue(MaxDropDownHeightProperty, value);
        }
        public static readonly DependencyProperty MaxDropDownHeightProperty = DependencyProperty.Register(nameof(MaxDropDownHeight),
            typeof(double), typeof(SearchComboBox), new PropertyMetadata(360.0));

        /// <summary>The list is at least as wide as the control and this value.</summary>
        public double MinDropDownWidth
        {
            get => (double)GetValue(MinDropDownWidthProperty);
            set => SetValue(MinDropDownWidthProperty, value);
        }
        public static readonly DependencyProperty MinDropDownWidthProperty = DependencyProperty.Register(nameof(MinDropDownWidth),
            typeof(double), typeof(SearchComboBox), new PropertyMetadata(180.0));

        /// <summary>How many recently chosen items are shown above the others. 0, the default, shows none.</summary>
        public int MaxRecentItems
        {
            get => (int)GetValue(MaxRecentItemsProperty);
            set => SetValue(MaxRecentItemsProperty, value);
        }
        public static readonly DependencyProperty MaxRecentItemsProperty = DependencyProperty.Register(nameof(MaxRecentItems),
            typeof(int), typeof(SearchComboBox), new PropertyMetadata(0));

        /// <summary>Recently chosen items, the newest first. Fill it to restore them.</summary>
        public ObservableCollection<object> RecentItems { get; } = [];

        #endregion

        #region selection

        private void OnItemsSourceChanged(DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is INotifyCollectionChanged old)
                CollectionChangedEventManager.RemoveHandler(old, OnItemsChanged);
            if (e.NewValue is INotifyCollectionChanged current)
                CollectionChangedEventManager.AddHandler(current, OnItemsChanged);
            OnItemsChanged(null, null);
        }

        private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs? e)
        {
            if (SelectedItem == null && SelectedValue != null) SelectByValue();
            if (!IsDropDownOpen) return;
            ReadCandidates();
            UpdateList();
        }

        private void OnSelectedItemChanged()
        {
            if (_isSyncing) return;
            Sync(SelectedValueProperty, MemberPath.GetValue(SelectedItem, SelectedValuePath));
        }

        private void OnSelectedValuePathChanged()
        {
            if (SelectedItem != null) OnSelectedItemChanged();
            else SelectByValue();
        }

        private void SelectByValue()
        {
            if (_isSyncing) return;
            var value = SelectedValue;
            var item = value == null
                ? null
                : ItemsSource?.Cast<object>().FirstOrDefault(x => Equals(MemberPath.GetValue(x, SelectedValuePath), value));
            Sync(SelectedItemProperty, item);
        }

        private void Sync(DependencyProperty property, object? value)
        {
            _isSyncing = true;
            try { SetCurrentValue(property, value); }
            finally { _isSyncing = false; }
        }

        private void UpdateItemTemplate()
        {
            var template = ItemTemplate;
            if (template == null && !string.IsNullOrEmpty(DisplayMemberPath))
            {
                var text = new FrameworkElementFactory(typeof(TextBlock));
                text.SetBinding(TextBlock.TextProperty, new Binding(DisplayMemberPath));
                text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                template = new DataTemplate { VisualTree = text };
                template.Seal();
            }
            SetValue(ActualItemTemplatePropertyKey, template);
        }

        #endregion

        #region list

        public override void OnApplyTemplate()
        {
            if (_searchBox != null)
            {
                _searchBox.TextChanged -= OnSearchTextChanged;
                _searchBox.PreviewKeyDown -= OnSearchKeyDown;
            }
            if (_list != null) _list.PreviewMouseLeftButtonUp -= OnListClick;
            if (_popup != null) _popup.Opened -= OnPopupOpened;

            base.OnApplyTemplate();
            _popup = GetTemplateChild("PART_Popup") as Popup;
            _searchBox = GetTemplateChild("PART_SearchBox") as TextBox;
            _list = GetTemplateChild("PART_List") as ListBox;
            _button = GetTemplateChild("PART_Button") as ToggleButton;

            if (_searchBox != null)
            {
                _searchBox.TextChanged += OnSearchTextChanged;
                _searchBox.PreviewKeyDown += OnSearchKeyDown;
            }
            if (_list != null) _list.PreviewMouseLeftButtonUp += OnListClick;
            if (_popup != null) _popup.Opened += OnPopupOpened;
            if (IsDropDownOpen) OnIsDropDownOpenChanged(true);
        }

        private void OnIsDropDownOpenChanged(bool isOpen)
        {
            if (isOpen)
            {
                DropDownOpened?.Invoke(this, EventArgs.Empty);
                ReadCandidates();
                if (_searchBox != null) _searchBox.Text = string.Empty;
                UpdateList();
            }
            else
            {
                // 外側のクリックで閉じたときは、クリックされた側にフォーカスを渡す
                if (_searchBox?.IsKeyboardFocusWithin == true) _button?.Focus();
                if (_list != null) _list.ItemsSource = null;
                _candidates = [];
                _candidateTexts = null;
            }
        }

        private void OnPopupOpened(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsDropDownOpen) return;
                _searchBox?.Focus();
                if (_list?.SelectedItem != null) _list.ScrollIntoView(_list.SelectedItem);
            }, DispatcherPriority.Input);
        }

        private void ReadCandidates()
        {
            _candidates = ItemsSource?.Cast<object>().Where(x => x != null).ToList() ?? [];
            _candidateTexts = null;
        }

        private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            if (IsDropDownOpen) UpdateList();
        }

        private void UpdateList()
        {
            if (_list == null) return;

            var words = (_searchBox?.Text ?? string.Empty).Split([' ', '\u3000', '\t'], StringSplitOptions.RemoveEmptyEntries);
            var rows = new List<SearchComboBoxRow>();
            if (words.Length == 0 && MaxRecentItems > 0)
            {
                var known = _candidates.ToHashSet();
                var recent = RecentItems.Where(known.Contains).Take(MaxRecentItems).ToList();
                if (recent.Count > 0)
                {
                    rows.Add(new(null, ControlText.Recent));
                    rows.AddRange(recent.Select(x => new SearchComboBoxRow(x, null)));
                    rows.Add(new(null, ControlText.All));
                }
            }
            IEnumerable<object> matches = _candidates;
            if (words.Length > 0)
            {
                var toText = SearchTextSelector ?? (x => MemberPath.GetText(x, DisplayMemberPath));
                var texts = _candidateTexts ??= _candidates.ConvertAll(x => toText(x));
                matches = _candidates.Where((_, i) => IsMatch(texts[i], words));
            }
            rows.AddRange(matches.Select(x => new SearchComboBoxRow(x, null)));

            _list.ItemsSource = rows;
            var selected = words.Length == 0 && SelectedItem != null ? rows.FindIndex(x => Equals(x.Item, SelectedItem)) : -1;
            if (selected < 0) selected = rows.FindIndex(x => !x.IsHeader);
            _list.SelectedIndex = selected;
            if (selected >= 0) _list.ScrollIntoView(rows[selected]);
        }

        internal static bool IsMatch(string text, string[] words)
        {
            const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;
            var compare = CultureInfo.CurrentCulture.CompareInfo;
            return words.All(x => compare.IndexOf(text, x, options) >= 0);
        }

        private void MoveHighlight(int offset)
        {
            if (_list?.ItemsSource is not List<SearchComboBoxRow> rows || rows.Count == 0) return;

            var index = Math.Clamp(_list.SelectedIndex + offset, 0, rows.Count - 1);
            // 見出しは飛ばす。先が無いときは動かさない
            while (index >= 0 && index < rows.Count && rows[index].IsHeader) index += Math.Sign(offset);
            if (index < 0 || index >= rows.Count) index = offset < 0 ? rows.FindIndex(x => !x.IsHeader) : _list.SelectedIndex;
            _list.SelectedIndex = index;
            if (index >= 0) _list.ScrollIntoView(rows[index]);
            if (rows.FindIndex(x => !x.IsHeader) == index) _list.ScrollIntoView(rows[0]);
        }

        private void Commit(object? item)
        {
            if (item == null) return;

            if (MaxRecentItems > 0)
            {
                RecentItems.Remove(item);
                RecentItems.Insert(0, item);
                while (RecentItems.Count > MaxRecentItems) RecentItems.RemoveAt(RecentItems.Count - 1);
            }
            SetCurrentValue(SelectedItemProperty, item);
            SetCurrentValue(IsDropDownOpenProperty, false);
            SelectionCommitted?.Invoke(this, EventArgs.Empty);
        }

        #endregion

        #region input

        private void OnListClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source
                && ItemsControl.ContainerFromElement(_list!, source) is ListBoxItem { DataContext: SearchComboBoxRow { IsHeader: false } row })
                Commit(row.Item);
        }

        private void OnSearchKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key == Key.System ? e.SystemKey : e.Key)
            {
                case Key.Down when e.KeyboardDevice.Modifiers == ModifierKeys.None: MoveHighlight(1); break;
                case Key.Up when e.KeyboardDevice.Modifiers == ModifierKeys.None: MoveHighlight(-1); break;
                case Key.PageDown: MoveHighlight(PageRows); break;
                case Key.PageUp: MoveHighlight(-PageRows); break;
                case Key.Enter: Commit((_list?.SelectedItem as SearchComboBoxRow)?.Item); break;
                case Key.Escape:
                case Key.F4 when e.KeyboardDevice.Modifiers == ModifierKeys.None:
                case Key.Up or Key.Down when e.KeyboardDevice.Modifiers == ModifierKeys.Alt:
                    SetCurrentValue(IsDropDownOpenProperty, false);
                    break;
                case Key.Tab:
                    // 閉じてボタンへ戻してから、通常の Tab 移動に任せる
                    SetCurrentValue(IsDropDownOpenProperty, false);
                    _button?.MoveFocus(new TraversalRequest(e.KeyboardDevice.Modifiers == ModifierKeys.Shift
                        ? FocusNavigationDirection.Previous
                        : FocusNavigationDirection.Next));
                    break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled || IsDropDownOpen) return;

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var modifiers = e.KeyboardDevice.Modifiers;
            if (key is Key.Down or Key.Up && modifiers is ModifierKeys.None or ModifierKeys.Alt
                || key is Key.F4 or Key.Space && modifiers == ModifierKeys.None)
            {
                SetCurrentValue(IsDropDownOpenProperty, true);
                e.Handled = true;
            }
        }

        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            base.OnTextInput(e);
            // 閉じたまま文字を打ったら、その文字で検索を始める
            if (e.Handled || IsDropDownOpen || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;

            SetCurrentValue(IsDropDownOpenProperty, true);
            if (_searchBox != null)
            {
                _searchBox.Text = e.Text;
                _searchBox.CaretIndex = e.Text.Length;
            }
            e.Handled = true;
        }

        #endregion
    }

    /// <summary>A row in the list of a <see cref="SearchComboBox"/>: an item, or the header of a group.</summary>
    internal sealed class SearchComboBoxRow(object? item, string? header)
    {
        public object? Item { get; } = item;
        public string? Header { get; } = header;
        public bool IsHeader => Header != null;
    }
}
