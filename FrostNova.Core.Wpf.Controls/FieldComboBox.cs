using FrostNova.Core.Wpf.Fields;
using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Combo box of a choice. Unlike <see cref="System.Windows.Controls.Primitives.Selector.SelectedValue"/>, its value changes only when
    /// the user selects something. It stays when the items are read again, or when it is not one of them.
    /// </summary>
    internal sealed class FieldComboBox : ComboBox
    {
        private bool _isShowing;
        private bool _isShowRequested;

        /// <param name="isFace">Whether it is what a cell shows while it is not edited.</param>
        public FieldComboBox(FieldDefinition field, bool isFace = false)
        {
            Field = field;
            if (isFace) DefaultStyleKey = DataGridComboBoxColumn.TextBlockComboBoxStyleKey;
            IsSynchronizedWithCurrentItem = false; // ICollectionView を渡されると、同じ候補を使う欄が連動してしまう
            SelectedValuePath = field.ValuePath;
            DisplayMemberPath = field.DisplayPath;
        }

        public FieldDefinition Field { get; }

        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            "Value", typeof(object), typeof(FieldComboBox),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((FieldComboBox)d).ShowValue()));

        protected override void OnSelectionChanged(SelectionChangedEventArgs e)
        {
            base.OnSelectionChanged(e);
            // 何も選ばれていない状態は、利用者の操作では起きない。候補が入れ替わったためなので、値は変えない
            if (!_isShowing && SelectedItem is { } item) SetCurrentValue(ValueProperty, MemberPath.GetValue(item, Field.ValuePath));
        }

        protected override void OnItemsSourceChanged(IEnumerable oldValue, IEnumerable newValue)
        {
            base.OnItemsSourceChanged(oldValue, newValue);
            ShowValue();
        }

        protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
        {
            base.OnItemsChanged(e);
            if (_isShowRequested) return;
            _isShowRequested = true; // 1件ずつ追加されることがあるので、まとめて1回だけ探す
            Dispatcher.BeginInvoke(DispatcherPriority.DataBind, () => { if (_isShowRequested) ShowValue(); });
        }

        private void ShowValue()
        {
            _isShowRequested = false;
            var item = FieldItems.Of(ItemsSource, Field)?.Find(GetValue(ValueProperty));
            _isShowing = true;
            try { SetCurrentValue(SelectedItemProperty, item); }
            finally { _isShowing = false; }
        }
    }

    /// <summary>Finds the items of a choice by value. The cells of a column share one, so that long lists are read only once.</summary>
    internal sealed class FieldItems
    {
        private static readonly ConditionalWeakTable<IEnumerable, Dictionary<string, FieldItems>> Known = new();

        private readonly IEnumerable _source;
        private readonly FieldDefinition _field;
        private Lookup? _lookup;

        private sealed record Lookup(Dictionary<object, object> Values, Dictionary<string, object> Texts, object? NullItem);

        private FieldItems(IEnumerable source, FieldDefinition field)
        {
            (_source, _field) = (source, field);
            if (source is INotifyCollectionChanged changing) CollectionChangedEventManager.AddHandler(changing, OnChanged);
        }

        private void OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => _lookup = null;

        public static FieldItems? Of(IEnumerable? source, FieldDefinition field)
        {
            if (source == null) return null;
            var known = Known.GetOrCreateValue(source);
            lock (known)
            {
                string key = field.ValuePath + "\n" + field.DisplayPath;
                return known.TryGetValue(key, out var items) ? items : known[key] = new FieldItems(source, field);
            }
        }

        /// <summary>Finds the item of the value. A value of another type counts when its text is the same, such as "1" and 1.</summary>
        public object? Find(object? value)
        {
            var lookup = _lookup ??= Read();
            if (value == null) return lookup.NullItem;
            return lookup.Values.TryGetValue(value, out var item) || lookup.Texts.TryGetValue(TextOf(value), out item) ? item : null;
        }

        public object? FindLabel(string label) => _source.Cast<object?>().FirstOrDefault(x => MemberPath.GetText(x, _field.DisplayPath) == label);

        private Lookup Read()
        {
            var lookup = new Lookup([], [], null);
            bool isChecked = false;
            foreach (var item in _source)
            {
                if (item == null) continue;
                if (!isChecked)
                {
                    CheckPath(item, _field.ValuePath);
                    CheckPath(item, _field.DisplayPath);
                    isChecked = true;
                }
                if (MemberPath.GetValue(item, _field.ValuePath) is { } value)
                {
                    lookup.Values.TryAdd(value, item);
                    lookup.Texts.TryAdd(TextOf(value), item);
                }
                else if (lookup.NullItem == null) lookup = lookup with { NullItem = item };
            }
            return lookup;
        }

        // 名前を間違えると何も出ないだけで気づきにくいので、エラーにする
        private static void CheckPath(object? item, string path)
        {
            foreach (var name in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                if (item == null) return;
                var property = TypeDescriptor.GetProperties(item).Find(name, false)
                    ?? throw new InvalidOperationException($"The items of the choice have no property '{name}'. Their type is {item.GetType()}.");
                item = property.GetValue(item);
            }
        }

        private static string TextOf(object value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    }
}
