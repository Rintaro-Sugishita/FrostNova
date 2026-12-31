using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace FrostNova.Core.Wpf.Controls.Sample;

/// <summary>Shows ToggleSwitch, SegmentedControl, SearchComboBox, ButtonTextBox, TagBox, MultiCalendar, MultiDatePicker, Toast and BusyOverlay.</summary>
public partial class NewControlsView : UserControl
{
    public NewControlsView()
    {
        InitializeComponent();
        string[] names = ["株式会社アオイ", "有限会社さくら", "カトウ商店", "Fuji Trading", "ﾔﾏﾀﾞ電機", "東京タワー観光"];
        search.ItemsSource = names.Concat(Enumerable.Range(7, 2994).Select(i => $"取引先 {i}")).ToList();
        var month = DateTime.Today.AddDays(1 - DateTime.Today.Day);
        fixedMonth.DisabledDates = Enumerable.Range(0, 31).Select(i => month.AddDays(i)).Where(d => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday).ToList();
        tags.Tags = new ObservableCollection<string> { "wpf", "重要" };
    }

    private void OnCalendarChanged(object sender, RoutedEventArgs e)
    {
        multiDatesText.Text = string.Join("、", (multiDates.SelectedDates ?? []).Select(d => d.ToString("M/d")));
        rangeText.Text = $"{range.RangeStart:yyyy/M/d} ～ {range.RangeEnd:yyyy/M/d}";
    }

    private void OnFolderClick(object sender, RoutedEventArgs e) => ((ButtonTextBox)sender).Text = $"{DateTime.Now:HH:mm:ss} に選択";

    private void OnToastClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button { Tag: ToastKind kind }) Toast.Show($"{kind} の通知です", kind);
    }

    private async void OnBusyClick(object sender, RoutedEventArgs e)
    {
        busy.IsBusy = true;
        await Task.Delay(3000);
        busy.IsBusy = false;
    }
}
