using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.Behaviors;
using FrostNova.Core.Wpf.Fields;
using FrostNova.Core.Wpf.Controls.Theming;
using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Place for a field of <see cref="FieldDictionary.Default"/>. It holds the one control the field is edited with,
    /// set up with the length, characters, alignment and so on of the definition.
    /// </summary>
    public class FieldInput : Decorator
    {
        /// <summary>Resource key of the style of the text boxes without a button.</summary>
        public static ResourceKey TextBoxStyleKey { get; } = new ComponentResourceKey(typeof(FieldInput), "TextBox");

        static FieldInput()
        {
            // 部品ごとに違う高さを揃える。時刻の欄がいちばん高い
            MinHeightProperty.OverrideMetadata(typeof(FieldInput), new FrameworkPropertyMetadata(28.0));
        }

        public FieldInput() => ControlTheme.Follow(this);

        private string? _key;
        private BindingBase? _binding;

        /// <summary>The key of the field.</summary>
        public string? Key
        {
            get => _key;
            set { _key = value; if (IsInitialized) Build(); }
        }

        /// <summary>The binding of the value. As in the columns of a grid, this is the binding itself, so a style cannot set it.</summary>
        public BindingBase? Binding
        {
            get => _binding;
            set { _binding = value; if (IsInitialized) Build(); }
        }

        /// <summary>Whether the value cannot be edited. The button of a text still works, for values that can only be chosen.</summary>
        public bool IsReadOnly
        {
            get => (bool)GetValue(IsReadOnlyProperty);
            set => SetValue(IsReadOnlyProperty, value);
        }
        public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
            nameof(IsReadOnly), typeof(bool), typeof(FieldInput), new PropertyMetadata(false, (d, _) => ((FieldInput)d).ApplyReadOnly()));

        /// <summary>
        /// The items of a choice, instead of those of the definition. The value stays as it is while they are replaced or read again,
        /// also when it is not one of them.
        /// </summary>
        public IEnumerable? ItemsSource
        {
            get => (IEnumerable?)GetValue(ItemsSourceProperty);
            set => SetValue(ItemsSourceProperty, value);
        }
        public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
            nameof(ItemsSource), typeof(IEnumerable), typeof(FieldInput), new PropertyMetadata(null, (d, _) => ((FieldInput)d).ApplyItems()));

        /// <summary>The command of the button of a field that has one. <see cref="ButtonTextBox.ButtonClickEvent"/> also occurs.</summary>
        public ICommand? ButtonCommand
        {
            get => (ICommand?)GetValue(ButtonCommandProperty);
            set => SetValue(ButtonCommandProperty, value);
        }
        public static readonly DependencyProperty ButtonCommandProperty = DependencyProperty.Register(
            nameof(ButtonCommand), typeof(ICommand), typeof(FieldInput));

        public object? ButtonCommandParameter
        {
            get => GetValue(ButtonCommandParameterProperty);
            set => SetValue(ButtonCommandParameterProperty, value);
        }
        public static readonly DependencyProperty ButtonCommandParameterProperty = DependencyProperty.Register(
            nameof(ButtonCommandParameter), typeof(object), typeof(FieldInput));

        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            Build();
        }

        /// <summary>Makes the access key of a <see cref="Label"/> whose target this is go to the control.</summary>
        protected override void OnAccessKey(AccessKeyEventArgs e)
        {
            if (Child is { } child && !child.Focus()) child.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        private void Build()
        {
            if (_key == null) { Child = null; return; }
            if (FieldParts.Find(_key, this) is not { } field) { Child = new TextBox { Text = _key }; return; } // デザイナーの中

            Child = field.Kind switch
            {
                FieldKind.Date => Bind(new DatePicker(), DatePicker.SelectedDateProperty),
                FieldKind.Time => Bind(CreateTime(field), TimePickerEditBox.TimeValueProperty),
                FieldKind.Choice => Bind(CreateChoice(field), FieldComboBox.ValueProperty),
                FieldKind.DateTime => Bind(CreateDateTime(field), DateTimeBox.ValueProperty),
                _ => Bind(CreateText(field), TextBox.TextProperty),
            };
            if (field.Header != null) AutomationProperties.SetName(Child, field.Header);
            ApplyReadOnly();
            ApplyItems();

            FrameworkElement Bind(FrameworkElement input, DependencyProperty property)
            {
                FieldParts.ApplyFormat(_binding, field);
                if (_binding != null) input.SetBinding(property, _binding);
                return input;
            }
        }

        private TextBox CreateText(FieldDefinition field)
        {
            var box = field.HasButton ? new ButtonTextBox() : new TextBox();
            if (field.HasButton)
            {
                box.SetBinding(ButtonTextBox.ButtonCommandProperty, new Binding(nameof(ButtonCommand)) { Source = this });
                box.SetBinding(ButtonTextBox.ButtonCommandParameterProperty, new Binding(nameof(ButtonCommandParameter)) { Source = this });
            }
            else box.SetResourceReference(StyleProperty, TextBoxStyleKey);
            FieldParts.Apply(box, field);
            return box;
        }

        private static FieldComboBox CreateChoice(FieldDefinition field)
        {
            var box = new FieldComboBox(field);
            box.SetResourceReference(StyleProperty, typeof(ComboBox)); // 派生した型には、アプリの暗黙のスタイルが効かない
            return box;
        }

        private static DateTimeBox CreateDateTime(FieldDefinition field)
            => new() { Format = field.DateTimeFormat!, MinuteSpan = field.MinuteStep, TextAlignment = field.EffectiveAlignment };

        private static TimePickerEditBox CreateTime(FieldDefinition field)
        {
            var picker = new TimePickerEditBox { IsShowSecond = field.ShowSeconds, MinuteSpan = field.MinuteStep };
            // 日付も持つ値かどうかは、触られるときに調べる。それまでにバインド先や値が変わることがあるため
            picker.PreviewGotKeyboardFocus += (_, _) => FindType();
            picker.PreviewMouseDown += (_, _) => FindType();
            return picker;

            void FindType() => picker.IsPartsDateTime = picker.TimeValue is DateTime
                || picker.GetSourceType() is { } type && (Nullable.GetUnderlyingType(type) ?? type) == typeof(DateTime);
        }

        private void ApplyItems()
        {
            if (Child is FieldComboBox box) box.ItemsSource = ItemsSource ?? box.Field.Items;
        }

        private void ApplyReadOnly()
        {
            if (Child is TextBox box) box.IsReadOnly = IsReadOnly;
            else if (Child != null) Child.IsEnabled = !IsReadOnly;
        }
    }

    /// <summary>The header of a field, for labels: <c>Text="{ctrls:FieldHeader CustomerCode}"</c>.</summary>
    [MarkupExtensionReturnType(typeof(string))]
    public class FieldHeaderExtension(string key) : MarkupExtension
    {
        [ConstructorArgument("key")]
        public string Key { get; set; } = key;

        public override object ProvideValue(IServiceProvider serviceProvider) => FieldParts.Find(Key, null)?.Header ?? Key;
    }

    /// <summary>What the inputs and the columns of fields have in common.</summary>
    internal static class FieldParts
    {
        /// <summary>The definition of the key, or null in the designer, where the application has not filled the dictionary.</summary>
        public static FieldDefinition? Find(string key, DependencyObject? element)
            => !FieldDictionary.Default.TryGet(key, out var field) && DesignerProperties.GetIsInDesignMode(element ?? new DependencyObject())
                ? null : field ?? FieldDictionary.Default[key];

        /// <summary>The type of the property the target is bound to, or null when it is not known, such as with an indexer.</summary>
        public static Type? FindSourceType(DependencyObject target, DependencyProperty property)
            => BindingOperations.GetBindingExpression(target, property) is { ResolvedSource: { } source, ResolvedSourcePropertyName: { } name }
                ? TypeDescriptor.GetProperties(source)[name]?.PropertyType
                : null;

        /// <summary>Lets the binding format numbers, which gives the same text with and without editing, and turn an empty text into null.</summary>
        public static void ApplyFormat(BindingBase? binding, FieldDefinition field)
        {
            if (binding is Binding { Converter: null } single && (field.Kind is FieldKind.Number or FieldKind.Time))
                single.Converter = new FieldValueConverter(field.Kind);
            if (binding == null || field.EffectiveNumberFormat == null) return;
            binding.StringFormat ??= field.EffectiveNumberFormat;
            if (binding.TargetNullValue == DependencyProperty.UnsetValue) binding.TargetNullValue = "";
        }

        public static void Apply(TextBox box, FieldDefinition field)
        {
            box.TextAlignment = field.EffectiveAlignment;
            if (field.Kind == FieldKind.Number)
            {
                TextBoxInput.SetFormatType(box, field.DecimalDigits > 0 ? InputFormatType.Decimal : InputFormatType.Integer);
                TextBoxInput.SetIntegerDigits(box, field.IntegerDigits);
                TextBoxInput.SetDecimalDigits(box, field.DecimalDigits);
                TextBoxInput.SetUseSeparator(box, field.UseSeparator);
                TextBoxInput.SetNumberFormat(box, field.NumberFormat);
                TextBoxInput.SetMinimum(box, field.Minimum);
                TextBoxInput.SetMaximum(box, field.Maximum);
            }
            else
            {
                box.MaxLength = field.MaxLength;
                TextBoxInput.SetAllowedCharTypes(box, field.CharTypes);
                if (field.AllowedChars != null) TextBoxInput.SetAllowedChars(box, field.AllowedChars);
                if (field.DeniedChars != null) TextBoxInput.SetDeniedChars(box, field.DeniedChars);
            }
            TextBoxBehaviors.SetEnableTextInputLimit(box, true);
        }
    }

    /// <summary>
    /// Converts numbers and times where the property does not have their type: a text, as after loading from a file, or a value of a
    /// dictionary, which would otherwise receive the typed text.
    /// </summary>
    internal sealed class FieldValueConverter(FieldKind kind) : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string text) return value;
            if (kind == FieldKind.Number)
                return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) ? number : text == "" ? null : text;
            return TimeSpan.TryParse(text, culture, out var time) ? time
                : DateTime.TryParse(text, out var date) ? date.TimeOfDay : null;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var type = Nullable.GetUnderlyingType(targetType) ?? targetType;
            bool canBeNull = !type.IsValueType || type != targetType;
            if (value is null or "") return type == typeof(string) ? "" : canBeNull ? null : DependencyProperty.UnsetValue;
            if (kind == FieldKind.Time) return type == typeof(string) ? value.ToString() : value;

            if (!decimal.TryParse(value.ToString(), NumberStyles.Number, culture, out var number)) return DependencyProperty.UnsetValue;
            if (type == typeof(object)) return number;
            try { return System.Convert.ChangeType(number, type, CultureInfo.InvariantCulture); }
            catch (Exception ex) when (ex is OverflowException or InvalidCastException) { return DependencyProperty.UnsetValue; }
        }
    }
}
