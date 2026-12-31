using FrostNova.Core.Wpf.Behaviors;
using FrostNova.Core.Wpf.Fields;
using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// Makes the column of a field of <see cref="FieldDictionary.Default"/>:
    /// <c>&lt;ctrls:DataGridFieldColumn Key="CustomerCode" Binding="{Binding Code}" /&gt;</c>.
    /// Its result is an ordinary column of the type that suits the field.
    /// </summary>
    [MarkupExtensionReturnType(typeof(DataGridColumn))]
    public class DataGridFieldColumnExtension : MarkupExtension
    {
        /// <summary>The key of the field.</summary>
        public string Key { get; set; } = "";

        public BindingBase? Binding { get; set; }

        /// <summary>Replaces the header of the definition.</summary>
        public object? Header { get; set; }

        /// <summary>Replaces the width of the definition.</summary>
        public DataGridLength? Width { get; set; }

        public bool IsReadOnly { get; set; }

        /// <summary>
        /// Binding of the command of the buttons, against the data context of the grid. The parameter of the command is the
        /// item of the row. Without it, handle <see cref="ButtonTextBox.ButtonClickEvent"/> on the grid.
        /// </summary>
        public BindingBase? ButtonCommand { get; set; }

        /// <summary>Binding of the items of a choice, against the data context of the grid, instead of those of the definition.</summary>
        public BindingBase? ItemsSource { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider) => CreateColumn();

        /// <summary>Makes the column, for grids built in code.</summary>
        public DataGridColumn CreateColumn()
        {
            if (FieldParts.Find(Key, null) is not { } field) return new DataGridTextColumn { Header = Header ?? Key }; // デザイナーの中

            FieldParts.ApplyFormat(Binding, field);
            DataGridColumn column = field.Kind switch
            {
                FieldKind.Date => new DataGridDateColumn { Binding = Binding },
                FieldKind.Time => new DataGridTimeColumn { Binding = Binding, IsShowSecond = field.ShowSeconds, MinuteSpan = field.MinuteStep },
                FieldKind.Choice => new FieldChoiceColumn(field) { SelectedValueBinding = Binding, ItemsBinding = ItemsSource, Items = field.Items },
                FieldKind.DateTime => new FieldDateTimeColumn(field) { Binding = Binding },
                _ when field.HasButton => new FieldButtonTextColumn(field) { Binding = Binding, CommandBinding = ButtonCommand },
                _ => new FieldTextColumn(field) { Binding = Binding },
            };
            column.Header = Header ?? field.Header ?? Key;
            if ((Width ?? field.ColumnWidth) is { } width) column.Width = width;
            if (IsReadOnly) column.IsReadOnly = true; // false は書かない。書くと、読み取り専用の表でも編集できる列になる
            return column;
        }
    }

    internal sealed class FieldTextColumn(FieldDefinition field) : DataGridTextColumn
    {
        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            var element = base.GenerateElement(cell, dataItem);
            element.SetValue(TextBlock.TextAlignmentProperty, field.EffectiveAlignment);
            return element;
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
        {
            var box = (TextBox)base.GenerateEditingElement(cell, dataItem);
            FieldParts.Apply(box, field);
            return box;
        }

        protected override bool CommitCellEdit(FrameworkElement editingElement)
        {
            FieldCell.Finish(editingElement);
            return base.CommitCellEdit(editingElement);
        }

        protected override void CancelCellEdit(FrameworkElement editingElement, object uneditedValue)
        {
            FieldCell.Restore(editingElement, uneditedValue);
            base.CancelCellEdit(editingElement, uneditedValue);
        }

        public override void OnPastingCellClipboardContent(object item, object? cellContent)
            => FieldCell.Paste(this, Binding, field, item, cellContent);
    }

    internal sealed class FieldButtonTextColumn(FieldDefinition field) : DataGridButtonTextColumn
    {
        public BindingBase? CommandBinding { get; init; }

        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            if (CommandBinding != null) GridDataContext.Bind(this, ButtonCommandProperty, CommandBinding, DataGridOwner);
            var element = base.GenerateElement(cell, dataItem);
            if (element is CellFace face) face.TextAlignment = field.EffectiveAlignment;
            return element;
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
        {
            var box = (TextBox)base.GenerateEditingElement(cell, dataItem);
            FieldParts.Apply(box, field);
            return box;
        }

        protected override bool CommitCellEdit(FrameworkElement editingElement)
        {
            FieldCell.Finish(editingElement);
            return base.CommitCellEdit(editingElement);
        }

        public override void OnPastingCellClipboardContent(object item, object? cellContent)
            => FieldCell.Paste(this, Binding, field, item, cellContent);
    }

    internal sealed class FieldChoiceColumn(FieldDefinition field) : DataGridComboBoxColumn
    {
        /// <summary>Binding of the items against the data context of the grid.</summary>
        public BindingBase? ItemsBinding { get; init; }

        // ItemsSource は、変わるたびに表がセルを作り直すので使わない
        public IEnumerable? Items
        {
            get => (IEnumerable?)GetValue(ItemsProperty);
            set => SetValue(ItemsProperty, value);
        }
        public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
            nameof(Items), typeof(IEnumerable), typeof(FieldChoiceColumn), new PropertyMetadata(null));

        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            CellPress.Attach(DataGridOwner);
            var box = Create(new FieldComboBox(field, isFace: true));
            box.Style = ElementStyle;
            return box;
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
        {
            var box = Create(new FieldComboBox(field));
            box.Style = EditingElementStyle;
            return box;
        }

        private FieldComboBox Create(FieldComboBox box)
        {
            if (ItemsBinding != null) GridDataContext.Bind(this, ItemsProperty, ItemsBinding, DataGridOwner);
            box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(Items)) { Source = this });
            if (SelectedValueBinding != null) box.SetBinding(FieldComboBox.ValueProperty, SelectedValueBinding);
            return box;
        }

        protected override object? PrepareCellForEdit(FrameworkElement editingElement, RoutedEventArgs editingEventArgs)
        {
            var before = editingElement.GetValue(FieldComboBox.ValueProperty);
            base.PrepareCellForEdit(editingElement, editingEventArgs);
            return before;
        }

        protected override bool CommitCellEdit(FrameworkElement editingElement)
        {
            if (BindingOperations.GetBindingExpressionBase(editingElement, FieldComboBox.ValueProperty) is { IsDirty: true } expression) expression.UpdateSource();
            return base.CommitCellEdit(editingElement);
        }

        protected override void CancelCellEdit(FrameworkElement editingElement, object? uneditedValue)
        {
            if (!Equals(editingElement.GetValue(FieldComboBox.ValueProperty), uneditedValue))
                editingElement.SetCurrentValue(FieldComboBox.ValueProperty, uneditedValue);
        }

        /// <summary>Accepts the value or the label of an item.</summary>
        public override void OnPastingCellClipboardContent(object item, object? cellContent)
        {
            if (cellContent is string { Length: > 0 } text)
            {
                text = text.Trim();
                if (FieldItems.Of(Items, field) is not { } items || (items.Find(text) ?? items.FindLabel(text)) is not { } found) return;
                cellContent = MemberPath.GetValue(found, field.ValuePath);
            }
            else cellContent = null;
            FieldCell.Write(this, SelectedValueBinding, item, cellContent);
        }
    }

    /// <summary>Lets bindings of a column use the data context of its grid. A column is not in the tree and has none.</summary>
    internal static class GridDataContext
    {
        private static readonly DependencyProperty ValueProperty = DependencyProperty.RegisterAttached("Value", typeof(object), typeof(GridDataContext));

        // バインドの Source は弱い参照なので、列に持たせておく
        private static readonly DependencyProperty CarrierProperty = DependencyProperty.RegisterAttached("Carrier", typeof(FrameworkElement), typeof(GridDataContext));

        public static void Bind(DataGridColumn column, DependencyProperty property, BindingBase binding, DataGrid grid)
        {
            if (column.GetValue(CarrierProperty) != null) return;
            var carrier = new FrameworkElement();
            column.SetValue(CarrierProperty, carrier);
            carrier.SetBinding(FrameworkElement.DataContextProperty, new Binding(nameof(DataGrid.DataContext)) { Source = grid });
            carrier.SetBinding(ValueProperty, binding);
            BindingOperations.SetBinding(column, property, new Binding { Source = carrier, Path = new PropertyPath(ValueProperty) });
        }
    }

    internal sealed class FieldDateTimeColumn(FieldDefinition field) : DataGridTextColumn
    {
        private readonly DateTimeTextFormat _format = new(field.DateTimeFormat!);

        protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
        {
            string? button = _format.HasDate ? _format.HasTime ? "FrostNova.Cell.DateTimeButton" : "FrostNova.Cell.DateButton"
                : _format.HasTime ? "FrostNova.Cell.TimeButton" : null;
            FrameworkElement element;
            if (button != null && cell.TryFindResource(button) is DataTemplate template)
            {
                CellPress.Attach(DataGridOwner);
                element = new CellFace(cell, template) { TextAlignment = field.EffectiveAlignment };
            }
            else
            {
                element = base.GenerateElement(cell, dataItem);
                BindingOperations.ClearBinding(element, TextBlock.TextProperty);
                element.SetValue(TextBlock.TextAlignmentProperty, field.EffectiveAlignment);
            }
            element.SetValue(DateTimeText.FormatProperty, _format);
            if (Binding != null) element.SetBinding(DateTimeText.ValueProperty, Binding);
            return element;
        }

        protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem)
        {
            var box = new DateTimeBox
            {
                Format = field.DateTimeFormat!, MinuteSpan = field.MinuteStep, TextAlignment = field.EffectiveAlignment,
                BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
            };
            if (Binding != null) box.SetBinding(DateTimeBox.ValueProperty, Binding);
            return box;
        }

        protected override object? PrepareCellForEdit(FrameworkElement editingElement, RoutedEventArgs editingEventArgs)
        {
            _valueBefore = ((DateTimeBox)editingElement).Value;
            return base.PrepareCellForEdit(editingElement, editingEventArgs);
        }
        private object? _valueBefore;

        protected override bool CommitCellEdit(FrameworkElement editingElement)
        {
            ((DateTimeBox)editingElement).Commit();
            return base.CommitCellEdit(editingElement);
        }

        protected override void CancelCellEdit(FrameworkElement editingElement, object uneditedValue)
        {
            // カレンダーで選んだ値はすぐに書き込まれるので、元の値を書き戻す
            var box = (DateTimeBox)editingElement;
            if (!Equals(box.Value, _valueBefore)) box.Accept(_valueBefore);
            FieldCell.Restore(editingElement, uneditedValue);
            base.CancelCellEdit(editingElement, uneditedValue);
        }

        public override object? OnCopyingCellClipboardContent(object item)
            => _format.ToText(base.OnCopyingCellClipboardContent(item));

        public override void OnPastingCellClipboardContent(object item, object? cellContent)
        {
            if (Binding == null || IsReadOnly) return;
            // 書式にない部分(年など)を残すため、今の値を読んでから書き込む
            var carrier = new DateTimeBox { Format = field.DateTimeFormat!, DataContext = item };
            carrier.SetBinding(DateTimeBox.ValueProperty, Binding);
            carrier.Text = cellContent?.ToString() ?? "";
            carrier.Commit();
        }
    }

    /// <summary>What the columns of texts and numbers do in the same way.</summary>
    internal static class FieldCell
    {
        /// <summary>
        /// Applies the limits to the edited text. That happens when the box loses the focus, but the grid takes the value before.
        /// </summary>
        public static void Finish(FrameworkElement editingElement)
            => editingElement.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, editingElement));

        public static void Restore(FrameworkElement editingElement, object uneditedValue)
        {
            // 打つたびに書き込むバインドでは、元の文字を書き戻さないと取り消しにならない
            if (editingElement is TextBox box && uneditedValue is string text && box.Text != text) box.Text = text;
        }

        /// <summary>Writes a pasted text the way typing would have made it. One that is too long or not a number is ignored.</summary>
        public static void Paste(DataGridColumn column, BindingBase binding, FieldDefinition field, object item, object? content)
        {
            // バインドが数を読むときと同じ言語で整える
            var culture = (binding as Binding)?.ConverterCulture ?? XmlLanguage.GetLanguage("en-US").GetSpecificCulture();
            if (field.TryNormalize(content?.ToString(), culture, out var text)) Write(column, binding, item, text);
        }

        /// <summary>
        /// Writes a value to the property. The base class cannot when the mode of the binding is left to the target.
        /// </summary>
        public static void Write(DataGridColumn column, BindingBase? binding, object item, object? value)
        {
            if (binding == null || column.IsReadOnly) return;
            var carrier = new FrameworkElement { DataContext = item };
            var property = value is string ? TextCarrierProperty : ValueCarrierProperty;
            BindingOperations.SetBinding(carrier, property, binding);
            carrier.SetCurrentValue(property, value);
            BindingOperations.GetBindingExpressionBase(carrier, property)?.UpdateSource();
        }

        private static readonly DependencyProperty TextCarrierProperty = DependencyProperty.RegisterAttached(
            "TextCarrier", typeof(string), typeof(FieldCell),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        private static readonly DependencyProperty ValueCarrierProperty = DependencyProperty.RegisterAttached(
            "ValueCarrier", typeof(object), typeof(FieldCell),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    }
}
