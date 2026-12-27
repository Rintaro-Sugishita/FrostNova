using FrostNova.Core.Wpf.Behaviors;
using FrostNova.Core.Wpf.VisualHelpers;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Column whose cells hold their input control only while they are edited, and otherwise show a <see cref="CellFace"/>
    /// that looks the same. The button of the face enters edit mode and presses the real one with a single click.
    /// </summary>
    public abstract class DataGridFaceColumn : DataGridBoundColumn
    {
        /// <summary>
        /// Resource key of the <see cref="DataTemplate"/> of the button. In an application without it, every cell holds the input control.
        /// </summary>
        protected abstract object ButtonTemplateKey { get; }

        /// <summary>Resource key of the text shown in empty cells.</summary>
        protected virtual object? PlaceholderKey => null;

        protected virtual DependencyProperty FaceValueProperty => CellFace.ValueProperty;
        protected abstract DependencyProperty EditorValueProperty { get; }

        protected abstract FrameworkElement CreateEditor();

        /// <summary>Makes the same text as the input control. It is also what is copied.</summary>
        protected abstract string Format(object? value, CultureInfo culture);

        /// <summary>Reads pasted text.</summary>
        protected abstract bool TryParse(string text, object? current, CultureInfo culture, out object? value);

        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            if (cell.TryFindResource(ButtonTemplateKey) is not DataTemplate template) return GenerateEditingElement(cell, dataItem);

            CellPress.Attach(DataGridOwner);
            var culture = CultureOf(cell);
            var face = new CellFace(cell, template)
            {
                Format = value => Format(value, culture),
                Placeholder = PlaceholderKey is { } key ? cell.TryFindResource(key) as string : null,
            };
            face.Refresh();
            if (Binding != null) face.SetBinding(FaceValueProperty, Binding);
            return face;
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
        {
            var editor = CreateEditor();
            if (EditingElementStyle != null) editor.Style = EditingElementStyle;
            editor.SetValue(Control.BackgroundProperty, Brushes.Transparent); // 表示中と同じく、行の色を見せる
            if (Binding != null) editor.SetBinding(EditorValueProperty, Binding);
            return editor;
        }

        protected override object? PrepareCellForEdit(FrameworkElement editingElement, RoutedEventArgs editingEventArgs)
        {
            editingElement.UpdateLayout();
            if (GeneralHelper.FindVisualChild<TextBox>(editingElement) is { } box)
            {
                box.Focus();
                box.SelectAll();
            }
            else editingElement.Focus();
            return editingElement.GetValue(EditorValueProperty);
        }

        protected override bool CommitCellEdit(FrameworkElement editingElement)
        {
            // 入力した文字はフォーカスが外れたときに値になる。部品はこのあとすぐ外されるので、先に知らせて値にさせる
            if (GeneralHelper.FindVisualChild<TextBox>(editingElement) is { } box)
                box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, box));
            if (BindingOperations.GetBindingExpressionBase(editingElement, EditorValueProperty) is { IsDirty: true } expression)
                expression.UpdateSource();
            return base.CommitCellEdit(editingElement);
        }

        protected override void CancelCellEdit(FrameworkElement editingElement, object uneditedValue)
        {
            // 変えるたびに書き込むバインドでは、元の値を書き戻さないと取り消しにならない
            if (!Equals(editingElement.GetValue(EditorValueProperty), uneditedValue))
                editingElement.SetCurrentValue(EditorValueProperty, uneditedValue);
            // 入力途中の文字も戻す。残すと、部品が外されてフォーカスを失うときに値になってしまう
            if (GeneralHelper.FindVisualChild<TextBox>(editingElement) is { } box)
            {
                if (BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty) is { } expression) expression.UpdateTarget();
                else box.Text = Format(uneditedValue, CultureOf(editingElement));
            }
            base.CancelCellEdit(editingElement, uneditedValue);
        }

        public override object? OnCopyingCellClipboardContent(object item)
            => base.OnCopyingCellClipboardContent(item) is { } value ? value as string ?? Format(value, CultureOf(DataGridOwner)) : null;

        /// <summary>
        /// Writes the pasted text. The base class can neither write to a binding whose mode is left to the target nor write null,
        /// so it is not used, and <see cref="DataGridColumn.PastingCellClipboardContent"/> does not occur.
        /// </summary>
        public override void OnPastingCellClipboardContent(object item, object? cellContent)
        {
            if (Binding == null || IsReadOnly) return;
            if (cellContent is string text)
            {
                if (string.IsNullOrWhiteSpace(text)) cellContent = null;
                else if (!TryParse(text.Trim(), base.OnCopyingCellClipboardContent(item), CultureOf(DataGridOwner), out cellContent)) return;
            }
            var carrier = new FrameworkElement { DataContext = item };
            BindingOperations.SetBinding(carrier, PastedValueProperty, Binding);
            carrier.SetCurrentValue(PastedValueProperty, cellContent);
            BindingOperations.GetBindingExpressionBase(carrier, PastedValueProperty)?.UpdateSource();
        }

        private static readonly DependencyProperty PastedValueProperty = DependencyProperty.RegisterAttached(
            "PastedValue", typeof(object), typeof(DataGridFaceColumn),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        // DatePicker と同じ決め方。Language が指定されていなければ、アプリの言語ではなく地域の設定に従う
        private static CultureInfo CultureOf(FrameworkElement? element)
            => element != null && DependencyPropertyHelper.GetValueSource(element, FrameworkElement.LanguageProperty).BaseValueSource != BaseValueSource.Default
                ? ((XmlLanguage)element.GetValue(FrameworkElement.LanguageProperty)).GetSpecificCulture()
                : CultureInfo.CurrentCulture;
    }

    /// <summary>Column of dates. Only the edited cell holds a <see cref="DatePicker"/>.</summary>
    public class DataGridDateColumn : DataGridFaceColumn
    {
        protected override object ButtonTemplateKey => "FrostNova.Cell.DateButton";
        protected override object? PlaceholderKey => "FrostNova.Cell.DatePlaceholder";
        protected override DependencyProperty FaceValueProperty => CellFace.DateProperty;
        protected override DependencyProperty EditorValueProperty => DatePicker.SelectedDateProperty;

        protected override FrameworkElement CreateEditor() => new DatePicker { BorderThickness = new Thickness(0) };

        protected override string Format(object? value, CultureInfo culture)
            => value switch { DateTime date => date.ToString("d", FormatOf(culture)), null => "", _ => value.ToString() ?? "" };

        protected override bool TryParse(string text, object? current, CultureInfo culture, out object? value)
        {
            bool isDate = DateTime.TryParse(text, FormatOf(culture), DateTimeStyles.None, out var date);
            value = isDate ? date : null;
            return isDate;
        }

        // DatePicker は、和暦などの地域設定でも西暦で表示する
        private static DateTimeFormatInfo FormatOf(CultureInfo culture)
        {
            if (culture.Calendar is GregorianCalendar) return culture.DateTimeFormat;
            var format = ((CultureInfo)culture.Clone()).DateTimeFormat;
            var gregorian = culture.OptionalCalendars.OfType<GregorianCalendar>().FirstOrDefault();
            if (gregorian == null) return ((CultureInfo)CultureInfo.InvariantCulture.Clone()).DateTimeFormat;
            format.Calendar = gregorian;
            return format;
        }
    }
}
