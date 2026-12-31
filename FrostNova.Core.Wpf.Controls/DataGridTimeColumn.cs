using FrostNova.Core.Wpf.Converters;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Column of times, either <see cref="TimeSpan"/> or <see cref="DateTime"/>. Only the edited cell holds a <see cref="TimePickerEditBox"/>.
    /// </summary>
    public class DataGridTimeColumn : DataGridFaceColumn
    {
        /// <summary>Whether seconds are shown and edited.</summary>
        public bool IsShowSecond { get; set; }

        /// <summary>Whether days are shown apart from the hours.</summary>
        public bool IsShowDay { get; set; }

        /// <summary>The step of the minutes in the list.</summary>
        public int MinuteSpan { get; set; } = 5;

        /// <summary>
        /// Whether the values are <see cref="DateTime"/>, whose date is kept. By default it is told from the value of each row,
        /// or from the type of the property while there is no value. It has to be set only when neither tells, such as with an indexer.
        /// </summary>
        public bool? IsPartsDateTime { get; set; }

        protected override object ButtonTemplateKey => "FrostNova.Cell.TimeButton";
        protected override DependencyProperty EditorValueProperty => TimePickerEditBox.TimeValueProperty;

        protected override FrameworkElement CreateEditor()
        {
            var editor = new TimePickerEditBox
            {
                BorderThickness = new Thickness(0), IsShowSecond = IsShowSecond, IsShowDay = IsShowDay, MinuteSpan = MinuteSpan,
            };
            // Tab は欄と時計のボタンで止まらず、次のセルへ進む
            KeyboardNavigation.SetTabNavigation(editor, KeyboardNavigationMode.Once);
            if (IsPartsDateTime is { } isDateTime) editor.IsPartsDateTime = isDateTime;
            else if (Binding is Binding { Source: null, RelativeSource: null, ElementName: null } binding)
                editor.SetBinding(TimePickerEditBox.IsPartsDateTimeProperty,
                    new Binding { Path = binding.Path, Mode = BindingMode.OneWay, Converter = IsDateTimeConverter.Instance });
            return editor;
        }

        protected override object? PrepareCellForEdit(FrameworkElement editingElement, RoutedEventArgs editingEventArgs)
        {
            var value = base.PrepareCellForEdit(editingElement, editingEventArgs);
            // 値がない間は、型を値から判断できない
            if (IsPartsDateTime == null && value == null && editingElement is TimePickerEditBox editor && editor.GetSourceType() == typeof(DateTime?))
                editor.IsPartsDateTime = true;
            return value;
        }

        protected override string Format(object? value, CultureInfo culture)
            => value switch
            {
                TimeSpan time => TimeSpanToTextConverter.Convert(time, IsShowSecond, IsShowDay),
                DateTime date => TimeSpanToTextConverter.Convert(date.TimeOfDay, IsShowSecond, IsShowDay),
                _ => "",
            };

        protected override bool TryParse(string text, object? current, CultureInfo culture, out object? value)
        {
            value = null;
            if (!TimeSpan.TryParse(text, culture, out var time)) return false;
            value = current is DateTime date ? date.Date + time : IsPartsDateTime == true ? DateTime.Today + time : time;
            return true;
        }

        private sealed class IsDateTimeConverter : IValueConverter
        {
            public static IsDateTimeConverter Instance { get; } = new();
            public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is DateTime;
            public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
        }
    }
}
