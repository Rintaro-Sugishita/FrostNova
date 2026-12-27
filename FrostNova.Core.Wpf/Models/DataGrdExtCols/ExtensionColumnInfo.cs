using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace FrostNova.Core.Wpf.Models.DataGrdExtCols;

public class ExtensionColumnInfo
{
    public string UniqueKey { get; set; } = string.Empty; // "ExtensionName.ItemKey"

    /// <summary>
    /// Key of a field of <see cref="Fields.FieldDictionary.Default"/>, which then decides the column instead of <see cref="Type"/> and
    /// <see cref="Options"/>. <see cref="HeaderText"/> and <see cref="Width"/> replace those of the field when they are set.
    /// </summary>
    public string? FieldKey { get; set; }

    /// <summary>The items of a <see cref="FieldKey"/> that is a choice, when its definition has none.</summary>
    public System.Collections.IEnumerable? ItemsSource { get; set; }

    public string HeaderText { get; set; } = string.Empty;
    public ColumnType Type { get; set; }
    public bool IsReadOnly { get; set; } = false;

    public bool CanUserSort { get; set; } = true;

    public Visibility Visibility { get; set; } = Visibility.Visible;

    public string Width { get; set; } = "Auto";

    // ボタン列用のコマンド
    public ICommand? Command { get; set; }

    /// <summary>textButton 列のボタンに出す文字</summary>
    public string ButtonContent { get; set; } = "…";

    // コマンドに渡す固定パラメーター（必要であれば）
    public object? CommandParameter { get; set; }
    public List<ComboBoxOption> Options { get; set; } = new();

}
