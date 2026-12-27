using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.Fields;
using FrostNova.Core.Wpf.Models.DataGrdExtCols;
using System.Windows.Controls;
using System.Windows.Data;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>Makes the extension columns that are edited with the controls of this assembly.</summary>
    public sealed class ExtensionColumnFactory : IExtensionColumnFactory
    {
        public static ExtensionColumnFactory Instance { get; } = new();

        public DataGridColumn? Create(ExtensionColumnInfo info, Binding binding)
            => string.IsNullOrEmpty(info.FieldKey) ? CreateByType(info, binding) : CreateField(info, binding);

        private static DataGridColumn CreateField(ExtensionColumnInfo info, Binding binding)
        {
            // 文字と数は確定したときに書き込む。打つたびに書き込むと、桁数や範囲に合わない途中の値が渡る
            if (FieldParts.Find(info.FieldKey!, null)?.Kind is FieldKind.Text or FieldKind.Number)
                binding.UpdateSourceTrigger = UpdateSourceTrigger.LostFocus;
            var column = new DataGridFieldColumnExtension { Key = info.FieldKey!, Binding = binding }.CreateColumn();
            if (column is DataGridButtonTextColumn button) (button.ButtonCommand, button.ButtonContent) = (info.Command, info.ButtonContent);
            if (info.ItemsSource != null && column is FieldChoiceColumn choice) choice.Items = info.ItemsSource;
            return column;
        }

        private static DataGridColumn? CreateByType(ExtensionColumnInfo info, Binding binding) => info.Type switch
        {
            ColumnType.time => new DataGridTimeColumn { Binding = binding },
            ColumnType.textButton => new DataGridButtonTextColumn { Binding = binding, ButtonCommand = info.Command, ButtonContent = info.ButtonContent },
            _ => null,
        };
    }
}
