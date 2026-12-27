using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using FrostNova.Core.Common;
using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.Models.DataGrdExtCols;

namespace FrostNova.Core.Wpf.Controls.Sample;

/// <summary>Shows inputs and columns set up from <see cref="SampleFields"/>.</summary>
public partial class FieldsView : UserControl
{
    public FieldsView()
    {
        InitializeComponent();
        DataGridEx.SetExtColumnInsertIndex(grid, grid.Columns.Count);
        DataGridEx.SetExtColumns(grid, [new ExtensionColumnInfo { UniqueKey = "arrived", FieldKey = SampleFields.PublishedIn, HeaderText = "入荷月" }]);
        ShowPublishers();
        grid.ItemsSource = Enumerable.Range(1, 12).Select(i => new FieldsSampleRow
        {
            BookCode = i.ToString("D8"), Title = $"はじめての図書 {i}", TitleKana = "ハジメテノトショ", ShelfCode = $"A-{i:D2}",
            Price = 980 + i * 120, LendingState = i % 3,
            LentOn = i % 3 == 1 ? DateTime.Today.AddDays(-i) : null, LentAt = i % 3 == 1 ? new TimeSpan(9 + i / 2, 15, 0) : null,
            ReturnedAt = i % 3 == 0 ? DateTime.Today.AddDays(-i).AddHours(17.5) : null, BoughtOn = new DateTime(2016 + i % 9, i, i * 2),
            Weight = 0.5m + i * 0.05m, PublishedIn = new DateTime(2020 + i % 6, i, 1), ReadingTime = new TimeSpan(0, 3 + i, i * 4), PublisherId = i % 4 + 1,
            Extras = { ["arrived"] = "2026/04/01 0:00:00" }, // ファイルから読んだ値のように、文字で入っていてもよい
        }).ToList();
        grid.CurrentItem = grid.Items[0];
    }

    /// <summary>What a master table would give.</summary>
    public ObservableCollection<SamplePublisher> Publishers { get; } = [];

    // 候補を入れ直しても、選んである値は変わらない
    private void OnReloadClick(object sender, RoutedEventArgs e) => ShowPublishers();

    private void ShowPublishers()
    {
        Publishers.Clear();
        string[] names = ["青空書房", "北風社", "みなと出版", "木洩れ日文庫"];
        for (int i = 0; i < names.Length; i++) Publishers.Add(new SamplePublisher(i + 1, names[i]));
    }

    // 上の欄と表のどちらのボタンでも同じ処理をする
    private void OnShelfClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)e.OriginalSource).DataContext is FieldsSampleRow row) row.ShelfCode = $"Z-{DateTime.Now:ss}";
    }
}

public sealed record SamplePublisher(int Id, string Name);

public partial class FieldsSampleRow : ObservableObject
{
    [ObservableProperty] private string _bookCode = "";
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _titleKana = "";
    [ObservableProperty] private string _shelfCode = "";
    [ObservableProperty] private int? _price;
    [ObservableProperty] private DateTime? _lentOn;
    [ObservableProperty] private TimeSpan? _lentAt;
    [ObservableProperty] private DateTime? _returnedAt;
    [ObservableProperty] private DateTime? _boughtOn;
    [ObservableProperty] private int _lendingState;
    [ObservableProperty] private decimal? _weight;
    [ObservableProperty] private DateTime? _publishedIn;
    [ObservableProperty] private TimeSpan? _readingTime;
    [ObservableProperty] private int? _publisherId;
    public ObservableDictionary<string, object?> Extras { get; } = new();
}
