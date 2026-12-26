using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using FrostNova.Core.Wpf.Controls;

namespace FrostNova.Core.WpfTest
{
    public class MultiCalendarTests
    {
        private static DateTime D(int day, int month = 12) => new(2026, month, day);
        private const MultiCalendarSelectionMode Range = MultiCalendarSelectionMode.Range;

        private static MultiCalendar Show(MultiCalendar calendar)
        {
            calendar.DisplayDate ??= D(1);
            Ui.Show(calendar, 700, 400);
            return calendar;
        }

        private static void Click(MultiCalendar c, DateTime date, bool shift = false)
        {
            c.BeginSelect(date, shift);
            c.EndSelect();
        }

        private static void Drag(MultiCalendar c, params DateTime[] path)
        {
            c.BeginSelect(path[0]);
            foreach (var d in path.Skip(1)) c.MoveTo(d);
            c.EndSelect();
        }

        private static MultiCalendarDay Day(MultiCalendar c, DateTime date)
            => Ui.Find<MultiCalendarDay>(c).Single(d => d.IsVisible && d.Date == date && !d.IsInactive);

        private static void Press(MultiCalendar c, string part)
            => ((ButtonBase)c.Template.FindName(part, c)).RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));

        [Fact]
        public void Multiple_ClickAddsAndRemoves() => Ui.Run(() =>
        {
            var dates = new ObservableCollection<DateTime> { D(20) };
            var c = Show(new MultiCalendar { SelectedDates = dates });
            int notices = 0;
            c.SelectionChanged += (_, _) => notices++;
            Click(c, D(5));
            Click(c, D(10));
            Assert.Equal([D(5), D(10), D(20)], dates); // the same list, in order
            Click(c, D(10));
            Assert.Equal([D(5), D(20)], dates);
            Assert.Equal(3, notices);
            Assert.True(Day(c, D(5)).IsChecked);
            Assert.False(Day(c, D(10)).IsChecked);

            dates.Add(D(7)); // changed by the application
            Assert.True(Day(c, D(7)).IsChecked);
            Assert.Equal(4, notices);
        });

        [Fact]
        public void MouseButton_SelectsOnce() => Ui.Run(() =>
        {
            var c = Show(new MultiCalendar { SelectionMode = Range });
            void Press(DateTime date)
            {
                MouseButtonEventArgs Args(System.Windows.RoutedEvent e) => new(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = e };
                var day = Day(c, date);
                day.RaiseEvent(Args(Mouse.PreviewMouseDownEvent));
                c.RaiseEvent(Args(Mouse.MouseUpEvent));
                Assert.False(c.IsMouseCaptured);
            }
            Press(D(8));
            Assert.Equal((D(8), D(8)), (c.RangeStart, c.RangeEnd));
            Press(D(17));
            Assert.Equal((D(8), D(17)), (c.RangeStart, c.RangeEnd));
        });

        [Fact]
        public void Multiple_DragAndShift() => Ui.Run(() =>
        {
            var c = Show(new MultiCalendar { DisabledDates = [D(12)] });
            Drag(c, D(10), D(14), D(13)); // back again: the 14th is dropped, the disabled day is skipped
            Assert.Equal([D(10), D(11), D(13)], c.SelectedDates!);
            Drag(c, D(11), D(9)); // begins on a selected day: removes
            Assert.Equal([D(13)], c.SelectedDates!);
            Click(c, D(20));
            Click(c, D(22), shift: true);
            Assert.Equal([D(13), D(20), D(21), D(22)], c.SelectedDates!);
            Click(c, D(12));
            Assert.Equal(4, c.SelectedDates!.Count);

            c.BeginSelect(D(1));
            c.MoveTo(D(3));
            Assert.True(c.HandleKey(Key.Escape, ModifierKeys.None));
            Assert.Equal([D(13), D(20), D(21), D(22)], c.SelectedDates!);
        });

        [Fact]
        public void Multiple_ReplacesReadOnlyAndMissingLists() => Ui.Run(() =>
        {
            var array = new[] { D(3).AddHours(5) };
            var c = Show(new MultiCalendar { SelectedDates = array });
            Assert.True(Day(c, D(3)).IsChecked);
            Click(c, D(4));
            Assert.Equal([D(3), D(4)], c.SelectedDates!);
            Assert.Single(array);
            c.SelectedDates = null;
            Click(c, D(6));
            Assert.Equal([D(6)], c.SelectedDates!);
            c.ClearSelection();
            Assert.Empty(c.SelectedDates!);

            // a list without change notices still raises the event
            var plain = new List<DateTime>();
            c.SelectedDates = plain;
            int notices = 0;
            c.SelectionChanged += (_, _) => notices++;
            Click(c, D(8));
            Assert.Equal((1, 1), (plain.Count, notices));
        });

        [Fact]
        public void Range_TwoClicksInAnyOrder() => Ui.Run(() =>
        {
            var c = Show(new MultiCalendar { SelectionMode = Range });
            var log = new List<string>();
            c.SelectionChanged += (_, _) => log.Add($"{c.RangeStart:dd}-{c.RangeEnd:dd}");
            Click(c, D(15));
            c.MoveTo(D(12)); // a preview does not change the value
            Assert.Equal((D(15), D(15)), (c.RangeStart, c.RangeEnd));
            Assert.Equal(MultiCalendarRangePart.Start, Day(c, D(12)).RangePart);
            Assert.False(Day(c, D(12)).IsChecked);
            Click(c, D(10));
            Assert.Equal((D(10), D(15)), (c.RangeStart, c.RangeEnd));
            Assert.Equal(["15-15", "10-15"], log);
            Assert.Equal([MultiCalendarRangePart.None, MultiCalendarRangePart.Start, MultiCalendarRangePart.Middle, MultiCalendarRangePart.End],
                new[] { 9, 10, 12, 15 }.Select(d => Day(c, D(d)).RangePart));

            Click(c, D(20)); // begins a new one
            Assert.Equal((D(20), D(20)), (c.RangeStart, c.RangeEnd));
            Assert.True(c.HandleKey(Key.Escape, ModifierKeys.None));
            Assert.Equal((D(10), D(15)), (c.RangeStart, c.RangeEnd));
            Assert.False(c.HandleKey(Key.Escape, ModifierKeys.None)); // a dialog can close

            Click(c, D(18), shift: true);
            Assert.Equal((D(10), D(18)), (c.RangeStart, c.RangeEnd));
            Click(c, D(7));
            Click(c, D(7));
            Click(c, D(8));
            Assert.Equal((D(8), D(8)), (c.RangeStart, c.RangeEnd));
        });

        [Fact]
        public void Range_DragAcrossDisabledDays() => Ui.Run(() =>
        {
            var c = Show(new MultiCalendar { SelectionMode = Range, DisabledDates = [D(12), D(14)], DisplayDateStart = D(3), DisplayDateEnd = D(28) });
            Drag(c, D(10), D(13), D(14));
            Assert.Equal((D(10), D(13)), (c.RangeStart, c.RangeEnd));
            foreach (var refused in new[] { D(12), D(2), D(29) }) Click(c, refused);
            Assert.Equal((D(10), D(13)), (c.RangeStart, c.RangeEnd));
            Click(c, D(20)); // the drag was complete, so this is a first click
            Assert.Equal((D(20), D(20)), (c.RangeStart, c.RangeEnd));

            c.RangeStart = D(5); // the application takes over
            Click(c, D(25));
            Assert.Equal((D(25), D(25)), (c.RangeStart, c.RangeEnd));
        });

        private sealed class Model
        {
            public DateTime? From { get; set; } = D(24);
            public DateTime? To { get; set; } = D(3, 1).AddYears(1);
            public ObservableCollection<DateTime> Days { get; set; } = [D(9, 3)];
        }

        [Fact]
        public void Bindings_AreTwoWayAndDecideTheMonth() => Ui.Run(() =>
        {
            var model = new Model();
            var c = new MultiCalendar { SelectionMode = Range, MonthCount = 2, DataContext = model };
            c.SetBinding(MultiCalendar.RangeStartProperty, new Binding(nameof(Model.From)));
            c.SetBinding(MultiCalendar.RangeEndProperty, new Binding(nameof(Model.To)));
            c.SetBinding(MultiCalendar.SelectedDatesProperty, new Binding(nameof(Model.Days)));
            Ui.Show(c, 700, 400);
            Assert.True(Day(c, D(24)).IsChecked);
            Assert.True(Day(c, new DateTime(2027, 1, 3)).IsChecked);
            Assert.Single(Ui.Find<MultiCalendarDay>(c), d => d.IsVisible && d.Date == D(31)); // not twice

            Drag(c, D(28), new DateTime(2027, 1, 8));
            Assert.Equal((D(28), new DateTime(2027, 1, 8)), (model.From, model.To));
            Assert.Equal(D(1), c.DisplayDate);

            c.DisplayDate = null;
            c.SelectionMode = MultiCalendarSelectionMode.Multiple;
            Assert.True(Day(c, D(9, 3)).IsChecked);
            Click(c, D(2, 4));
            Assert.Equal([D(9, 3), D(2, 4)], model.Days);
        });

        [Fact]
        public void Keyboard_MovesAndSelects() => Ui.Run(() =>
        {
            var c = Show(new MultiCalendar { SelectionMode = Range, RangeStart = D(30), RangeEnd = D(30) });
            bool Key(Key key, ModifierKeys m = ModifierKeys.None) => c.HandleKey(key, m);
            Assert.True(Key(System.Windows.Input.Key.Enter));
            Key(System.Windows.Input.Key.Down);
            Assert.Equal(new DateTime(2027, 1, 1), c.DisplayDate);
            Assert.Equal(MultiCalendarRangePart.End, Day(c, new DateTime(2027, 1, 6)).RangePart);
            Key(System.Windows.Input.Key.Space);
            Assert.Equal((D(30), new DateTime(2027, 1, 6)), (c.RangeStart, c.RangeEnd));
            Key(System.Windows.Input.Key.PageUp, ModifierKeys.Control);
            Key(System.Windows.Input.Key.End);
            Assert.True(Day(c, D(31, 1)).IsTabStop);
            Key(System.Windows.Input.Key.PageDown);
            Assert.True(Day(c, D(28, 2)).IsTabStop);
            Assert.Single(Ui.Find<MultiCalendarDay>(c), d => d.IsTabStop);
            Assert.False(Key(System.Windows.Input.Key.Tab));
            Assert.False(Key(System.Windows.Input.Key.Left, ModifierKeys.Alt));
        });

        [Fact]
        public void Months_StopAtTheLimits() => Ui.Run(() =>
        {
            var c = Show(new MultiCalendar { DisplayDateStart = D(5, 11), DisplayDateEnd = D(20) });
            var next = (ButtonBase)c.Template.FindName("PART_NextButton", c);
            var previous = (ButtonBase)c.Template.FindName("PART_PreviousButton", c);
            Assert.False(next.IsEnabled);
            Press(c, "PART_PreviousButton");
            Assert.Equal(D(1, 11), c.DisplayDate);
            Assert.False(previous.IsEnabled);
            Assert.True(Day(c, D(4, 11)).IsBlackedOut);
            for (int i = 0; i < 9; i++) c.HandleKey(Key.Up, ModifierKeys.None);
            Assert.True(Day(c, D(5, 11)).IsTabStop);

            // the ends of what a date can be
            c.DisplayDateStart = c.DisplayDateEnd = null;
            c.DisplayDate = DateTime.MinValue;
            Assert.False(previous.IsEnabled);
            for (int i = 0; i < 9; i++) Assert.True(c.HandleKey(Key.PageUp, ModifierKeys.None));
            c.MonthCount = 2;
            c.DisplayDate = DateTime.MaxValue;
            Assert.False(next.IsEnabled);
            Assert.True(Day(c, DateTime.MaxValue.Date).IsVisible);
            Click(c, DateTime.MaxValue.Date);
            Assert.True(c.HandleKey(Key.Right, ModifierKeys.None));
        });

        [Theory, InlineData(1), InlineData(2)]
        public void FixedMonth_CannotBeLeft(int monthCount) => Ui.Run(() =>
        {
            var c = Show(new MultiCalendar { MonthCount = monthCount, SelectedDates = [D(1)] });
            var title = Ui.Find<Button>((ItemsControl)c.Template.FindName("PART_Titles", c)).First();
            title.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(c.IsYearView);
            c.CanChangeMonth = false;
            Assert.False(c.IsYearView);
            Ui.Idle(c);

            foreach (var part in new[] { "PART_PreviousButton", "PART_NextButton" })
            {
                Assert.False(((ButtonBase)c.Template.FindName(part, c)).IsVisible);
                Press(c, part);
            }
            Ui.Find<Button>((ItemsControl)c.Template.FindName("PART_Titles", c)).First()
                .RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.False(c.IsYearView);

            foreach (var key in new[] { Key.Left, Key.Up, Key.PageUp }) Assert.True(c.HandleKey(key, ModifierKeys.None));
            c.HandleKey(Key.PageDown, ModifierKeys.Control);
            Assert.Equal(D(1), c.DisplayDate);
            Assert.True(Day(c, D(1)).IsTabStop);
            var days = Ui.Find<MultiCalendarDay>(c).Where(d => d.IsVisible).Select(d => d.Date).ToList();
            Assert.Equal((D(1), D(1).AddMonths(monthCount).AddDays(-1)), (days.Min(), days.Max()));

            c.DisplayDate = D(1, 5); // the application can
            Assert.True(Day(c, D(31, 5)).IsVisible);
        });

        [Fact]
        public void YearView_ChoosesAMonth() => Ui.Run(() =>
        {
            var c = Show(new MultiCalendar());
            Button Title() => Ui.Find<Button>((ItemsControl)c.Template.FindName("PART_Titles", c)).First();
            Title().RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(c.IsYearView);
            Press(c, "PART_NextButton");
            Ui.Idle(c);
            var months = Ui.Find<Button>((ItemsControl)c.Template.FindName("PART_YearMonths", c)).ToList();
            Assert.Equal(12, months.Count);
            months[2].RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.False(c.IsYearView);
            Assert.Equal(new DateTime(2027, 3, 1), c.DisplayDate);
        });

        [Theory]
        [InlineData("ja-JP", "2026年12月", "日")]
        [InlineData("en-US", "December 2026", "Sun")]
        [InlineData("ar-SA", null, null)]
        [InlineData("th-TH", null, null)]
        public void Names_FollowTheUiCulture(string name, string? title, string? firstDay) => Ui.Run(() =>
        {
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = new CultureInfo(name);
            var c = Show(new MultiCalendar());
            Assert.True(Day(c, D(31)).IsVisible);
            if (title == null) return;
            Assert.Equal(title, Ui.Find<Button>((ItemsControl)c.Template.FindName("PART_Titles", c)).First().Content);
            Assert.Equal(firstDay, Ui.Find<TextBlock>((Panel)c.Template.FindName("PART_Months", c)).First().Text);
            c.FirstDayOfWeek = DayOfWeek.Monday;
            Assert.NotEqual(firstDay, Ui.Find<TextBlock>((Panel)c.Template.FindName("PART_Months", c)).First().Text);
            Assert.Equal(0, Grid.GetColumn(Day(c, D(7)))); // a Monday
        });

        [Fact]
        public void ScreenReaders_CanReadAndSelect() => Ui.Run(() =>
        {
            var c = Show(new MultiCalendar());
            var peer = UIElementAutomationPeer.CreatePeerForElement(Day(c, D(24)));
            Assert.Contains("24", peer.GetName());
            var toggle = (IToggleProvider)peer.GetPattern(PatternInterface.Toggle);
            toggle.Toggle();
            Assert.Equal([D(24)], c.SelectedDates!);
            Assert.Equal(ToggleState.On, toggle.ToggleState);
        });
    }
}
