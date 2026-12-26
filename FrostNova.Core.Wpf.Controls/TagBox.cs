using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FrostNova.Core.Wpf.Controls.Theming;
using FrostNova.Core.Wpf.Interfaces;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Shows tags and lets the user add and remove them. Enter or a comma adds the typed text, Backspace in the empty
    /// input box removes the last tag, and pasted text is split at commas, tabs and line breaks.
    /// </summary>
    [TemplatePart(Name = "PART_Panel", Type = typeof(Panel))]
    [TemplatePart(Name = "PART_Input", Type = typeof(TextBox))]
    public class TagBox : Control, ICustomTextPaste
    {
        private static readonly char[] Separators = [',', '，', '、', '\t', '\r', '\n'];

        private Panel? _panel;
        private TextBox? _input;

        static TagBox()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(TagBox), new FrameworkPropertyMetadata(typeof(TagBox)));
        }

        public TagBox()
        {
            // Tags の空のリストは、最初のタグを足すときに作る。ここで入れると、テンプレートの中でバインドした値を消してしまう
            ControlTheme.Follow(this);
        }

        #region properties

        /// <summary>
        /// The tags. The control adds to and removes from this list, and makes one when it is null. Other changes are shown when the list notifies them,
        /// like an ObservableCollection does.
        /// </summary>
        public IList? Tags
        {
            get => (IList?)GetValue(TagsProperty);
            set => SetValue(TagsProperty, value);
        }
        public static readonly DependencyProperty TagsProperty = DependencyProperty.Register(nameof(Tags), typeof(IList), typeof(TagBox),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((TagBox)d).OnTagsChanged(e)));

        /// <summary>Property of the tags to be shown. The tag itself when empty.</summary>
        public string? DisplayMemberPath
        {
            get => (string?)GetValue(DisplayMemberPathProperty);
            set => SetValue(DisplayMemberPathProperty, value);
        }
        public static readonly DependencyProperty DisplayMemberPathProperty = DependencyProperty.Register(nameof(DisplayMemberPath),
            typeof(string), typeof(TagBox), new PropertyMetadata(null, (d, _) => ((TagBox)d).Rebuild()));

        /// <summary>
        /// Makes a tag from the typed text, or returns null to refuse it. The text itself becomes the tag when this is not
        /// set, so it is needed when the tags are not strings.
        /// </summary>
        public Func<string, object?>? CreateTag
        {
            get => (Func<string, object?>?)GetValue(CreateTagProperty);
            set => SetValue(CreateTagProperty, value);
        }
        public static readonly DependencyProperty CreateTagProperty = DependencyProperty.Register(nameof(CreateTag),
            typeof(Func<string, object?>), typeof(TagBox));

        /// <summary>Whether a tag that is shown the same as another one can be added. The default is false.</summary>
        public bool AllowDuplicates
        {
            get => (bool)GetValue(AllowDuplicatesProperty);
            set => SetValue(AllowDuplicatesProperty, value);
        }
        public static readonly DependencyProperty AllowDuplicatesProperty = DependencyProperty.Register(nameof(AllowDuplicates),
            typeof(bool), typeof(TagBox), new PropertyMetadata(false));

        public bool IsReadOnly
        {
            get => (bool)GetValue(IsReadOnlyProperty);
            set => SetValue(IsReadOnlyProperty, value);
        }
        public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(nameof(IsReadOnly),
            typeof(bool), typeof(TagBox), new PropertyMetadata(false, (d, _) => ((TagBox)d).Rebuild()));

        /// <summary>Shown while there are no tags and no text.</summary>
        public string? Placeholder
        {
            get => (string?)GetValue(PlaceholderProperty);
            set => SetValue(PlaceholderProperty, value);
        }
        public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(nameof(Placeholder),
            typeof(string), typeof(TagBox));

        public Brush? TagBackground
        {
            get => (Brush?)GetValue(TagBackgroundProperty);
            set => SetValue(TagBackgroundProperty, value);
        }
        public static readonly DependencyProperty TagBackgroundProperty = DependencyProperty.Register(nameof(TagBackground),
            typeof(Brush), typeof(TagBox));

        public Brush? TagForeground
        {
            get => (Brush?)GetValue(TagForegroundProperty);
            set => SetValue(TagForegroundProperty, value);
        }
        public static readonly DependencyProperty TagForegroundProperty = DependencyProperty.Register(nameof(TagForeground),
            typeof(Brush), typeof(TagBox));

        /// <summary>Background of the round remove button.</summary>
        public Brush? TagButtonBackground
        {
            get => (Brush?)GetValue(TagButtonBackgroundProperty);
            set => SetValue(TagButtonBackgroundProperty, value);
        }
        public static readonly DependencyProperty TagButtonBackgroundProperty = DependencyProperty.Register(nameof(TagButtonBackground),
            typeof(Brush), typeof(TagBox));

        private static readonly DependencyPropertyKey HasTagsPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasTags),
            typeof(bool), typeof(TagBox), new PropertyMetadata(false));
        public static readonly DependencyProperty HasTagsProperty = HasTagsPropertyKey.DependencyProperty;
        public bool HasTags => (bool)GetValue(HasTagsProperty);

        #endregion

        #region tags

        private bool CanEdit => !IsReadOnly && IsEnabled && Tags is not { IsReadOnly: true } and not { IsFixedSize: true };

        private void OnTagsChanged(DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is INotifyCollectionChanged old)
                CollectionChangedEventManager.RemoveHandler(old, OnCollectionChanged);
            if (e.NewValue is INotifyCollectionChanged current)
                CollectionChangedEventManager.AddHandler(current, OnCollectionChanged);
            Rebuild();
        }

        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

        /// <summary>Shows the tags in front of the input box, which stays where it is and so keeps the focus and an IME composition.</summary>
        private void Rebuild()
        {
            var tags = Tags;
            SetValue(HasTagsPropertyKey, tags is { Count: > 0 });
            if (_panel == null) return;

            for (int i = _panel.Children.Count - 1; i >= 0; i--)
            {
                if (_panel.Children[i] is TagBoxItem) _panel.Children.RemoveAt(i);
            }
            if (tags == null) return;
            for (int i = 0; i < tags.Count; i++)
            {
                var item = new TagBoxItem(tags[i]) { Content = MemberPath.GetText(tags[i], DisplayMemberPath), CanRemove = CanEdit };
                item.SetBinding(BackgroundProperty, new Binding(nameof(TagBackground)) { Source = this });
                item.SetBinding(ForegroundProperty, new Binding(nameof(TagForeground)) { Source = this });
                item.RemoveClick += (s, _) => Remove(((TagBoxItem)s!).Value);
                _panel.Children.Insert(i, item);
            }
        }

        private void Remove(object? tag)
        {
            if (!CanEdit || Tags is not { } tags) return;

            // 同じ値の札が並ぶことがあるので、まず同じ実体を探す
            var index = tags.Cast<object?>().ToList().FindIndex(x => ReferenceEquals(x, tag));
            if (index < 0) index = tags.IndexOf(tag);
            if (index < 0) return;
            tags.RemoveAt(index);
            Changed(tags);
            _input?.Focus();
        }

        /// <summary>Adds the text as tags, split at commas, tabs and line breaks. Returns the number of tags added.</summary>
        public int AddText(string text)
        {
            if (!CanEdit) return 0;

            if (Tags == null) SetCurrentValue(TagsProperty, new ObservableCollection<object>());
            var tags = Tags!;
            var added = 0;
            foreach (var part in text.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var tag = CreateTag != null ? CreateTag(part) : part;
                if (tag == null) continue;
                var shown = MemberPath.GetText(tag, DisplayMemberPath);
                if (!AllowDuplicates && tags.Cast<object?>().Any(x => MemberPath.GetText(x, DisplayMemberPath) == shown)) continue;
                tags.Add(tag);
                added++;
            }
            if (added > 0) Changed(tags);
            return added;
        }

        private void Changed(IList tags)
        {
            if (tags is not INotifyCollectionChanged) Rebuild();
        }

        void ICustomTextPaste.Paste(string text) => AddText(text);

        #endregion

        #region input

        public override void OnApplyTemplate()
        {
            if (_input != null)
            {
                _input.PreviewKeyDown -= OnInputKeyDown;
                _input.PreviewTextInput -= OnInputText;
                _input.LostKeyboardFocus -= OnInputLostFocus;
                DataObject.RemovePastingHandler(_input, OnPasting);
            }

            base.OnApplyTemplate();
            _panel = GetTemplateChild("PART_Panel") as Panel;
            _input = GetTemplateChild("PART_Input") as TextBox;

            if (_input != null)
            {
                _input.PreviewKeyDown += OnInputKeyDown;
                _input.PreviewTextInput += OnInputText;
                _input.LostKeyboardFocus += OnInputLostFocus;
                DataObject.AddPastingHandler(_input, OnPasting);
            }
            Rebuild();
        }

        private void CommitInput()
        {
            if (_input == null || string.IsNullOrWhiteSpace(_input.Text)) return;
            var text = _input.Text;
            _input.Text = string.Empty;
            AddText(text);
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            // IME の変換中は ImeProcessed になるので、変換の確定では札にならない
            if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(_input!.Text))
            {
                CommitInput();
                e.Handled = true;
            }
            else if (e.Key == Key.Back && _input!.Text.Length == 0 && !e.IsRepeat && Tags is { Count: > 0 } tags)
            {
                Remove(tags[^1]);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && _input!.Text.Length > 0)
            {
                _input.Text = string.Empty;
                e.Handled = true;
            }
        }

        private void OnInputText(object sender, TextCompositionEventArgs e)
        {
            if (e.Text.Length == 0 || e.Text.IndexOfAny(Separators) < 0 || char.IsControl(e.Text[0])) return;

            var text = _input!.Text.Remove(_input.SelectionStart, _input.SelectionLength).Insert(_input.SelectionStart, e.Text);
            _input.Text = string.Empty;
            AddText(text);
            e.Handled = true;
        }

        private void OnInputLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            // 右クリックメニューを開いただけのときは確定しない
            if (e.NewFocus is not (MenuBase or MenuItem)) CommitInput();
        }

        private void OnPasting(object sender, DataObjectPastingEventArgs e)
        {
            if (e.SourceDataObject.GetData(DataFormats.UnicodeText, true) is not string text
                || text.Trim().IndexOfAny(Separators) < 0) return;

            e.CancelCommand();
            AddText(_input!.Text + text);
            _input.Text = string.Empty;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!IsReadOnly && _input?.Focus() == true) e.Handled = true;
        }

        #endregion
    }

    /// <summary>A tag shown by a <see cref="TagBox"/>.</summary>
    [TemplatePart(Name = "PART_RemoveButton", Type = typeof(ButtonBase))]
    public class TagBoxItem : ContentControl
    {
        static TagBoxItem()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(TagBoxItem), new FrameworkPropertyMetadata(typeof(TagBoxItem)));
        }

        internal TagBoxItem(object? value) => Value = value;

        internal object? Value { get; }

        internal event EventHandler? RemoveClick;

        public bool CanRemove
        {
            get => (bool)GetValue(CanRemoveProperty);
            set => SetValue(CanRemoveProperty, value);
        }
        public static readonly DependencyProperty CanRemoveProperty = DependencyProperty.Register(nameof(CanRemove),
            typeof(bool), typeof(TagBoxItem), new PropertyMetadata(true));

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (GetTemplateChild("PART_RemoveButton") is ButtonBase button)
                button.Click += (_, _) => RemoveClick?.Invoke(this, EventArgs.Empty);
        }
    }
}
