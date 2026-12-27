using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.Input;
using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.Models.DataGrdExtCols;

namespace FrostNova.Core.Wpf.Controls.Sample;

/// <summary>Shows the columns whose cells look the same whether or not they are edited.</summary>
public partial class DataGrid3View : UserControl
{
    public DataGrid3View()
    {
        InitializeComponent();
        ColumnType[] types = [ColumnType.text, ColumnType.comboBox, ColumnType.date, ColumnType.time, ColumnType.textButton];
        DataGridEx.SetExtColumns(grid, new(types.Select(type => new ExtensionColumnInfo
        {
            UniqueKey = type.ToString(),
            HeaderText = type.ToString(),
            Type = type,
            Width = "130",
            Command = type == ColumnType.textButton ? new RelayCommand<object>(OnButton) : null,
            Options = [.. Enumerable.Range(1, 5).Select(i => new ComboBoxOption { Value = i.ToString(), Label = $"選択肢 {i}" })],
        })));
        ShowRows(20);
    }

    private void OnManyRowsClick(object sender, RoutedEventArgs e) => ShowRows(manyRows.IsChecked == true ? 10000 : 20);

    private void ShowRows(int count) => grid.ItemsSource = Enumerable.Range(0, count).Select(i =>
    {
        var row = new DataGridSampleModel2();
        bool isEmpty = i % 10 == 9; // 空のセルの見た目も確かめられるようにする
        row.CustomItems.Add(nameof(ColumnType.text), isEmpty ? "" : $"文字 {i + 1}");
        row.CustomItems.Add(nameof(ColumnType.comboBox), isEmpty ? null! : (i % 5 + 1).ToString());
        row.CustomItems.Add(nameof(ColumnType.date), isEmpty ? null! : DateTime.Today.AddDays(i % 900));
        row.CustomItems.Add(nameof(ColumnType.time), isEmpty ? null! : TimeSpan.FromMinutes(i * 15 % 1440));
        row.CustomItems.Add(nameof(ColumnType.textButton), isEmpty ? "" : $"コード {i + 1}");
        return row;
    }).ToList();

    private void OnButton(object? item)
    {
        if (item is not DataGridSampleModel2 row) return;
        message.Text = $"「{row.CustomItems[nameof(ColumnType.textButton)]}」の行のボタンが押されました";
        row.CustomItems[nameof(ColumnType.textButton)] = $"{DateTime.Now:HH:mm:ss} に選択";
    }
}
