using FrostNova.Core.Wpf.Models.DataGrdExtCols;
using System.Windows.Controls;
using System.Windows.Data;

namespace FrostNova.Core.Wpf.AttachedProperties
{
    /// <summary>Makes columns from <see cref="ExtensionColumnInfo"/>.</summary>
    public interface IExtensionColumnFactory
    {
        /// <summary>Returns the column, or null to leave it to <see cref="DataGridEx"/>.</summary>
        DataGridColumn? Create(ExtensionColumnInfo info, Binding binding);
    }
}
