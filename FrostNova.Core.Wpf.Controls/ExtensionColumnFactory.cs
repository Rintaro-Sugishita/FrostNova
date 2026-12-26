using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.Models.DataGrdExtCols;
using System.Windows.Controls;
using System.Windows.Data;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>Makes the extension columns that are edited with the controls of this assembly.</summary>
    public sealed class ExtensionColumnFactory : IExtensionColumnFactory
    {
        public static ExtensionColumnFactory Instance { get; } = new();

        public DataGridColumn? Create(ExtensionColumnInfo info, Binding binding) => info.Type switch
        {
            ColumnType.time => new DataGridTimeColumn { Binding = binding },
            ColumnType.textButton => new DataGridButtonTextColumn { Binding = binding, ButtonCommand = info.Command, ButtonContent = info.ButtonContent },
            _ => null,
        };
    }
}
