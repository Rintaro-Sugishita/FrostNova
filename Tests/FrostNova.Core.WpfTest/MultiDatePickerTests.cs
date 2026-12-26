using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using FrostNova.Core.Wpf.Controls;

namespace FrostNova.Core.WpfTest
{
    public class MultiDatePickerTests
    {
        private static DateTime D(int day, int month = 12) => new(2026, month, day);
        private const MultiCalendarSelectionMode Range = MultiCalendarSelectionMode.Range;

        private static T Part<T>(MultiDatePicker p, string name) where T : class => (T)p.Template.FindName(name, p);
        private static MultiCalendar Calendar(MultiDatePicker p) => Part<MultiCalendar>(p, "PART_Calendar");
        private static string[] Texts(MultiDatePicker p)
            => Part<ItemsControl>(p, "PART_Items").Items.Cast<MultiDatePicker.DateGroup>().Select(g => g.Text).ToArray();
        private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        private static void Select(MultiDatePicker p, params DateTime[] days)
        {
            foreach (var day in days)
            {
                Calendar(p).BeginSelect(day);
                Calendar(p).EndSelect();
            }
        }

        private static MultiDatePicker Show(MultiDatePicker picker)
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo("ja-JP");
            Ui.Show(picker, 300, 200);
            return picker;
        }

        private sealed class Model
        {
            public ObservableCollection<DateTime> Days { get; } = [D(10), D(8), D(9), D(20)];
            public DateTime? From { get; set; }
            public DateTime? To { get; set; }
        }

        [Fact]
        public void Multiple_ShowsDaysInARowAsOneTag() => Ui.Run(() =>
        {
            var model = new Model();
            var p = new MultiDatePicker { DateFormat = "M/d", DataContext = model };
            p.SetBinding(MultiDatePicker.SelectedDatesProperty, new Binding(nameof(Model.Days)) { Mode = BindingMode.OneWay });
            Show(p);
            int notices = 0;
            p.SelectionChanged += (_, _) => notices++;
            Assert.Equal(["12/8 ～ 12/10", "12/20"], Texts(p));

            Select(p, D(21), D(9));
            Assert.Equal(["12/8", "12/10", "12/20 ～ 12/21"], Texts(p));
            Assert.Equal([D(8), D(10), D(20), D(21)], model.Days.Order());
            Assert.Equal(2, notices);

            model.Days.Add(D(1)); // by the application
            Assert.Equal("12/1", Texts(p)[0]);
            Assert.Equal(3, notices);

            Ui.Idle(p);
            Click(Ui.Find<Button>(Part<ItemsControl>(p, "PART_Items")).Last());
            Assert.Equal([D(1), D(8), D(10)], model.Days.Order());
            Click(Part<Button>(p, "PART_ClearButton"));
            Assert.Empty(model.Days);
            Assert.False(p.HasSelection);
            Assert.Equal(Visibility.Visible, Part<TextBlock>(p, "placeholder").Visibility);
        });

        [Fact]
        public void Range_ClosesWhenBothEndsAreChosen() => Ui.Run(() =>
        {
            var model = new Model { From = D(3), To = D(5) };
            var p = new MultiDatePicker { SelectionMode = Range, DataContext = model };
            p.SetBinding(MultiDatePicker.RangeStartProperty, new Binding(nameof(Model.From)));
            p.SetBinding(MultiDatePicker.RangeEndProperty, new Binding(nameof(Model.To)));
            Show(p);
            Assert.Equal(["2026/12/03 ～ 2026/12/05"], Texts(p));

            Click(Part<Button>(p, "PART_Button"));
            Assert.True(p.IsDropDownOpen);
            Select(p, D(20));
            Assert.True(p.IsDropDownOpen);
            Select(p, D(16));
            Assert.False(p.IsDropDownOpen);
            Assert.Equal((D(16), D(20)), (model.From, model.To));

            p.RangeEnd = p.RangeStart;
            Assert.Equal(["2026/12/16"], Texts(p));
            Ui.Idle(p);
            Click(Ui.Find<Button>(Part<ItemsControl>(p, "PART_Items")).Single());
            Assert.Equal(((DateTime?)null, (DateTime?)null), (model.From, model.To));
            Assert.Empty(Texts(p));
        });

        [Fact]
        public void Opening_ShowsTheMonthOfTheSelection() => Ui.Run(() =>
        {
            var p = Show(new MultiDatePicker { SelectedDates = [D(5, 3)], MonthCount = 2 });
            for (int i = 0; i < 2; i++)
            {
                p.IsDropDownOpen = true;
                Ui.Idle(p);
                var days = Ui.Find<MultiCalendarDay>(Calendar(p)).Where(d => d.IsVisible).ToList();
                Assert.Equal((D(1, 3), D(30, 4)), (days.Min(d => d.Date), days.Max(d => d.Date)));
                Calendar(p).DisplayDate = D(1, 9); // the user looks at another month, then closes
                p.IsDropDownOpen = false;
            }
        });

        [Theory, InlineData(true), InlineData(false)]
        public void ClosingTheWindow_WhileOpen(bool waits) => Ui.Run(() =>
        {
            var p = Show(new MultiDatePicker { SelectedDates = [D(5, 3)] });
            p.IsDropDownOpen = true;
            Ui.Idle(p);
            Window.GetWindow(p)!.Close();
            if (waits) Ui.Idle(p);
        });

        [Fact]
        public void Keys_OpenAndClose() => Ui.Run(() =>
        {
            var p = Show(new MultiDatePicker { SelectionMode = Range });
            Assert.False(p.HandleKey(Key.Escape, ModifierKeys.None)); // a dialog can close
            Assert.True(p.HandleKey(Key.Down, ModifierKeys.Alt));
            Assert.True(p.IsDropDownOpen);
            Ui.Idle(p);
            Select(p, D(9));

            // the first Esc takes back the first click, the second one closes
            void Escape()
            {
                foreach (var routed in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
                {
                    var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(Calendar(p)), 0, Key.Escape) { RoutedEvent = routed };
                    Calendar(p).RaiseEvent(e);
                    if (e.Handled) return;
                }
            }
            Escape();
            Assert.True(p.IsDropDownOpen);
            Assert.Null(p.RangeStart);
            Escape();
            Assert.False(p.IsDropDownOpen);
        });

        [Fact]
        public void FixedMonthAndDisabledDates() => Ui.Run(() =>
        {
            var disabled = new ObservableCollection<DateTime> { D(10, 5) };
            var p = Show(new MultiDatePicker { SelectedDates = [D(5, 3)], DisplayDate = D(1, 5), CanChangeMonth = false, DisabledDates = disabled });
            for (int i = 0; i < 2; i++)
            {
                p.IsDropDownOpen = true;
                Ui.Idle(p);
                var days = Ui.Find<MultiCalendarDay>(Calendar(p)).Where(d => d.IsVisible).ToList();
                Assert.Equal((D(1, 5), D(31, 5)), (days.Min(d => d.Date), days.Max(d => d.Date)));
                Assert.False(((ButtonBase)Calendar(p).Template.FindName("PART_NextButton", Calendar(p))).IsVisible);
                Assert.True(days.Single(d => d.Date == D(10, 5)).IsBlackedOut);
                p.IsDropDownOpen = false;
            }
            disabled.Add(D(11, 5)); // later changes count too
            Select(p, D(10, 5), D(11, 5), D(12, 5));
            Assert.Equal([D(5, 3), D(12, 5)], p.SelectedDates!);
            Assert.Equal(D(1, 5), p.DisplayDate);
        });

        [Fact]
        public void PlainListsAndIconOnly() => Ui.Run(() =>
        {
            var list = new List<DateTime>();
            var p = Show(new MultiDatePicker { SelectedDates = list, ShowsSelection = false });
            Assert.InRange(p.ActualWidth, 20, 32);
            Select(p, D(9));
            Assert.Single(list);
            Assert.True(p.HasSelection);
            p.ShowsSelection = true;
            Assert.Equal(["2026/12/09"], Texts(p));
        });

        [Fact]
        public void ManyTags_WrapAndScroll() => Ui.Run(() =>
        {
            var p = new MultiDatePicker { Width = 200, SelectedDates = Enumerable.Range(0, 30).Select(i => D(1, 1).AddDays(i * 2)).ToList() };
            Show(p);
            Assert.True(p.ActualHeight > 60);
            p.MaxHeight = 60;
            Ui.Idle(p);
            Assert.Equal(60, p.ActualHeight);
            Assert.True(Ui.Find<ScrollViewer>(p).First().ScrollableHeight > 0);
        });
    }
}
