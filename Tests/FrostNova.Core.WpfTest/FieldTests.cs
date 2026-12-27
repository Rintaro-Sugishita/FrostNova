using CommunityToolkit.Mvvm.Input;
using FrostNova.Core.Common;
using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.Controls;
using FrostNova.Core.Wpf.Fields;
using FrostNova.Core.Wpf.Models.DataGrdExtCols;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;

namespace FrostNova.Core.WpfTest
{
    /// <summary>FieldDictionary, and the inputs and columns made from it.</summary>
    [Collection(Ui.ClickingTests)]
    public class FieldTests
    {
        public sealed class Row
        {
            public string Code { get; set; } = "AB12";
            public decimal? Amount { get; set; } = 1234.5m;
            public int Count { get; set; } = 5;
            public DateTime? Day { get; set; } = new(2026, 12, 27);
            public DateTime? When { get; set; } = new(2026, 12, 27, 9, 30, 0);
            public TimeSpan? Time { get; set; } = new(9, 30, 0);
            public int? State { get; set; } = 2;
            public int Day31 { get; set; } = 7;
            public TimeSpan Lap { get; set; } = new(1, 10, 20);
            public string Month { get; set; } = "2026/12";
            public ObservableDictionary<string, object?> Items { get; } = new();
        }

        static FieldTests()
        {
            var fields = FieldDictionary.Default;
            fields.Add("Test.Code", Field.Code(6) with { Header = "コード", ColumnWidth = 90 });
            fields.Add("Test.Search", Field.Code(6) with { HasButton = true });
            fields.Add("Test.Amount", Field.Number(6, 2) with { Header = "金額", Minimum = 0, Maximum = 5000 });
            fields.Add("Test.AmountButton", Field.Number(6, 2) with { HasButton = true });
            fields.Add("Test.Rate", Field.Number(3, 2) with { NumberFormat = "0.##" });
            foreach (var format in Enum.GetValues<DateTimeFormatType>().Where(x => x != DateTimeFormatType.None))
                fields.Add("Test." + format, Field.DateTime(format));
            foreach (var format in new[] { "yyyy年M月d日(ddd)", "yyyy-MM-dd", "H時mm分", "yyyy/MM/dd HH:mm", "M月d日" })
                fields.Add("Free." + format, Field.DateTime(format));
            fields.Add("Test.Master", Field.Choice(nameof(Master.Id), nameof(Master.Name)));
            fields.Add("Test.MasterTypo", Field.Choice("Idd", nameof(Master.Name)));
            fields.Add("Test.Day", Field.Date());
            fields.Add("Test.Time", Field.Time());
            fields.Add("Test.State", Field.Choice((1, "有効"), (2, "無効")));
        }

        public sealed record Master(int? Id, string Name);

        public sealed class Screen
        {
            public ObservableCollection<Master> Masters { get; set; } = [new(null, "未定"), new(1, "東"), new(2, "西")];
            public ICommand Command { get; } = new RelayCommand(() => { });
        }

        #region dictionary

        [Fact]
        public void Dictionary_RejectsMistakes()
        {
            var fields = new FieldDictionary();
            fields.Add("A", Field.Code(8));
            Assert.Throws<ArgumentException>(() => fields.Add("A", Field.Code(9)));
            Assert.Equal(8, fields["A"].MaxLength);
            Assert.Contains("'B'", Assert.Throws<KeyNotFoundException>(() => fields["B"]).Message);
            Assert.Throws<KeyNotFoundException>(() => fields.Replace("B", Field.Code(9)));
            fields.Replace("A", Field.Code(9));
            Assert.Equal(9, fields["A"].MaxLength);

            FieldDefinition[] wrong =
            [
                Field.Code(-1), Field.Number(3, -1), Field.Number(3) with { Minimum = 2, Maximum = 1 }, Field.Choice(),
                Field.Choice((1, "a"), (1, "b")), Field.Date() with { HasButton = true }, Field.Time() with { MinuteStep = 0 },
                Field.Number(5) with { NumberFormat = "¥#,0" }, Field.Number(5, 2) with { NumberFormat = "0.0" }, Field.Number(5) with { NumberFormat = "#,#" },
                Field.Number(3) with { NumberFormat = "00000" }, Field.Number(5) with { NumberFormat = "#,0", UseSeparator = false }, Field.DateTime(DateTimeFormatType.None), Field.DateTime("yyyy/yyyy"), Field.DateTime("hh:mm"), Field.DateTime("yyyyx"),
            ];
            foreach (var definition in wrong) Assert.Throws<ArgumentException>(() => fields.Add("C", definition));
            Assert.Equal(["A"], fields.Keys);
            foreach (var (format, digits, decimals) in new[] { ("#,0.##", 9, 2), ("00000", 5, 0), ("0.00", 3, 2) })
                fields.Add(format, Field.Number(digits, decimals) with { NumberFormat = format });
        }

        [Theory]
        [InlineData("ＡＢ-12", true, "AB12")]
        [InlineData("AB12345", false, null)]
        [InlineData("", true, "")]
        [InlineData(null, true, "")]
        public void Normalize_Code(string? text, bool isValid, string? expected) => Normalize(Field.Code(6), text, isValid, expected);

        [Theory]
        [InlineData("１,２３４.５", true, "1,234.50")]
        [InlineData(" 9999 ", true, "5,000.00")]
        [InlineData("-1", true, "0.00")]
        [InlineData("abc", false, null)]
        [InlineData("1.234", false, null)]
        [InlineData("", true, "")]
        public void Normalize_Number(string text, bool isValid, string? expected)
            => Normalize(Field.Number(6, 2) with { Minimum = 0, Maximum = 5000 }, text, isValid, expected);

        private static void Normalize(FieldDefinition field, string? text, bool isValid, string? expected)
        {
            Assert.Equal(isValid, field.TryNormalize(text, CultureInfo.InvariantCulture, out var normalized));
            if (isValid) Assert.Equal(expected, normalized);
        }

        #endregion

        #region FieldInput

        private static (FieldInput Input, Row Row) ShowInput(string key, string path)
        {
            var row = new Row();
            var input = new FieldInput { Key = key, Binding = new Binding(path), DataContext = row };
            Ui.Show(new StackPanel { Children = { input } });
            return (input, row);
        }

        [Fact]
        public void Input_IsSetUpFromTheDefinition() => Ui.Run(() =>
        {
            var code = Assert.IsType<TextBox>(ShowInput("Test.Code", nameof(Row.Code)).Input.Child);
            Assert.Equal(("AB12", 6, TextAlignment.Left, "コード"), (code.Text, code.MaxLength, code.TextAlignment, AutomationProperties.GetName(code)));
            code.Text = "ｘ-9";
            Assert.Equal("x9", code.Text); // 全角の英字は半角になり、記号は入らない

            Assert.IsType<ButtonTextBox>(ShowInput("Test.Search", nameof(Row.Code)).Input.Child);
            Assert.Equal(new DateTime(2026, 12, 27), Assert.IsType<DatePicker>(ShowInput("Test.Day", nameof(Row.Day)).Input.Child).SelectedDate);
            Assert.Equal(new TimeSpan(9, 30, 0), Assert.IsType<TimePickerEditBox>(ShowInput("Test.Time", nameof(Row.Time)).Input.Child).TimeValue);

            var (state, row) = ShowInput("Test.State", nameof(Row.State));
            var combo = Assert.IsAssignableFrom<ComboBox>(state.Child);
            Assert.Equal("無効", ((FieldChoice)combo.SelectedItem).Label);
            combo.SelectedIndex = 0;
            Assert.Equal(1, row.State);
        });

        [Fact]
        public void Inputs_HaveTheSameHeight() => Ui.Run(() =>
        {
            (string, string)[] fields = [("Code", "Code"), ("Search", "Code"), ("Amount", "Amount"), ("Day", "Day"), ("Time", "Time"), ("State", "State")];
            Assert.Equal([28.0], fields.Select(x => ShowInput("Test." + x.Item1, x.Item2).Input.Child.RenderSize.Height).Distinct());
        });

        [Fact]
        public void Input_Number() => Ui.Run(() =>
        {
            var (input, row) = ShowInput("Test.Amount", nameof(Row.Amount));
            var box = (TextBox)input.Child;
            Assert.Equal(("1,234.50", TextAlignment.Right), (box.Text, box.TextAlignment));
            Type("2000");
            Assert.Equal(("2,000.00", 2000m), (box.Text, row.Amount));
            Type("9999");
            Assert.Equal(("5,000.00", 5000m), (box.Text, row.Amount));
            Type("");
            Assert.Equal(("", null), (box.Text, row.Amount));
            Assert.False(Validation.GetHasError(box));

            void Type(string text)
            {
                box.Focus();
                box.Text = text;
                box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, box));
            }
        });

        [Fact]
        public void Input_TimeOfAnEmptyDateTime() => Ui.Run(() =>
        {
            var (input, row) = ShowInput("Test.Time", nameof(Row.When));
            var picker = (TimePickerEditBox)input.Child;
            picker.DataContext = row = new Row { When = null };
            Ui.Idle(picker);
            var box = Ui.Find<TextBox>(picker).First();
            box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, null, box) { RoutedEvent = Keyboard.PreviewGotKeyboardFocusEvent });
            box.Text = "10:15";
            box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, box));
            Assert.Equal(DateTime.Today.AddHours(10.25), row.When);
        });

        [Fact]
        public void Input_ReadOnlyAndButton() => Ui.Run(() =>
        {
            var (input, _) = ShowInput("Test.Search", nameof(Row.Code));
            object? pressed = null;
            input.IsReadOnly = true;
            input.ButtonCommand = new RelayCommand<object>(x => pressed = x);
            input.ButtonCommandParameter = "p";
            var box = (ButtonTextBox)input.Child;
            Assert.True(box.IsReadOnly);
            box.ButtonCommand!.Execute(box.ButtonCommandParameter);
            Assert.Equal("p", pressed);

            var day = ShowInput("Test.Day", nameof(Row.Day)).Input;
            day.IsReadOnly = true;
            Assert.False(day.Child.IsEnabled);
        });

        [Fact]
        public void UnknownKey_Throws() => Ui.Run(() =>
        {
            Assert.Throws<KeyNotFoundException>(() => ShowInput("Test.Typo", nameof(Row.Code)));
            Assert.Throws<KeyNotFoundException>(() => new DataGridFieldColumnExtension { Key = "Test.Typo" }.CreateColumn());
        });

        #endregion

        #region date and time forms

        public static TheoryData<DateTimeFormatType, string, string, DateTime> Forms => new()
        {
            // 書式にない部分は元の値(2026/12/27 9:30)のまま。年月だけは1日になる
            { DateTimeFormatType.yyyyMMddHHmmss, "2026/12/27 09:30:00", "2025/2/3 4:5:6", new(2025, 2, 3, 4, 5, 6) },
            { DateTimeFormatType.yyyyMMddHHmm, "2026/12/27 09:30", "2025/2/3 4:5", new(2025, 2, 3, 4, 5, 0) },
            { DateTimeFormatType.yyyyMM, "2026/12", "2025/2", new(2025, 2, 1) },
            { DateTimeFormatType.MMdd, "12/27", "2/3", new(2026, 2, 3, 9, 30, 0) },
            { DateTimeFormatType.d, "27", "31", new(2026, 12, 31, 9, 30, 0) },
            { DateTimeFormatType.mmss, "30:00", "5:6", new(2026, 12, 27, 9, 5, 6) },
        };

        [Theory]
        [MemberData(nameof(Forms))]
        public void DateTime_IsTypedInItsForm(DateTimeFormatType format, string shown, string typed, DateTime expected) => Ui.Run(() =>
        {
            var (input, row) = ShowInput("Test." + format, nameof(Row.When));
            var box = Assert.IsAssignableFrom<TextBox>(input.Child);
            Assert.Equal(shown, box.Text);
            Leave(box, typed);
            Assert.Equal(expected, row.When);
            Leave(box, "x");
            Assert.Equal(expected, row.When);
            Leave(box, "");
            Assert.Null(row.When);

            var (grid, gridRow, cell) = ShowGrid("Test." + format, nameof(Row.When));
            Assert.Equal(shown, Ui.Find<TextBlock>(cell).First(x => x.Text != "").Text);
            double height = cell.ActualHeight;
            box = Edit(grid, cell);
            Assert.Equal((shown, height), (box.Text, cell.ActualHeight));
            box.Text = typed;
            grid.CancelEdit(DataGridEditingUnit.Row);
            Ui.Idle(grid);
            Assert.Equal(new Row().When, gridRow.When);
            Edit(grid, cell).Text = typed;
            grid.CommitEdit(DataGridEditingUnit.Row, true);
            Assert.Equal(expected, gridRow.When);

            var column = grid.Columns[0];
            gridRow.When = new Row().When;
            Assert.Equal(shown, column.OnCopyingCellClipboardContent(gridRow));
            column.OnPastingCellClipboardContent(gridRow, typed);
            Assert.Equal(expected, gridRow.When);
        });

        [Fact]
        public void DateTime_ChoosesTheControl() => Ui.Run(() =>
        {
            Assert.IsType<DatePicker>(ShowInput("Test.Day", nameof(Row.When)).Input.Child); // 地域の形
            Assert.True(Assert.IsType<DateTimeBox>(ShowInput("Test.yyyyMMdd", nameof(Row.When)).Input.Child).HasCalendar); // 決まった形
            Assert.False(Assert.IsType<TimePickerEditBox>(ShowInput("Test.HHmm", nameof(Row.Time)).Input.Child).IsShowSecond);
            Assert.True(Assert.IsType<TimePickerEditBox>(ShowInput("Test.HHmmss", nameof(Row.Time)).Input.Child).IsShowSecond);
        });

        [Fact]
        public void DateTime_OtherTypes() => Ui.Run(() =>
        {
            var (day, row) = ShowInput("Test.d", nameof(Row.Day31));
            Assert.Equal("7", ((TextBox)day.Child).Text);
            Leave((TextBox)day.Child, "31");
            Assert.Equal(31, row.Day31);
            Leave((TextBox)day.Child, "");
            Assert.Equal((31, "31"), (row.Day31, ((TextBox)day.Child).Text)); // null にできない型では元に戻る

            (var lap, row) = ShowInput("Test.mmss", nameof(Row.Lap));
            Assert.Equal("10:20", ((TextBox)lap.Child).Text);
            Leave((TextBox)lap.Child, "11:00");
            Assert.Equal(new TimeSpan(1, 11, 0), row.Lap);

            (var month, row) = ShowInput("Test.yyyyMM", nameof(Row.Month));
            Leave((TextBox)month.Child, "2027/1");
            Assert.Equal("2027/01", row.Month);
        });

        [Fact]
        public void DateTime_ImpossibleDay_IsRejected() => Ui.Run(() =>
        {
            var (input, row) = ShowInput("Test.d", nameof(Row.When));
            row.When = null;
            input.DataContext = row = new Row { When = new DateTime(2026, 2, 10) };
            Ui.Idle(input);
            Leave((TextBox)input.Child, "31");
            Assert.Equal((new DateTime(2026, 2, 10), "10"), (row.When!.Value, ((TextBox)input.Child).Text));
        });

        [Theory]
        [InlineData("yyyy年M月d日(ddd)", "2026年12月27日(日)", "2026/3/4", "2026-03-04T09:30:00")]
        [InlineData("yyyy年M月d日(ddd)", "2026年12月27日(日)", "2026年3月4日(日)", "2026-03-04T09:30:00")] // 曜日は直さなくてよい
        [InlineData("yyyy-MM-dd", "2026-12-27", "20260304", "2026-03-04T09:30:00")]
        [InlineData("yy.M.d", "26.12.27", "27.3.4", "2027-03-04T09:30:00")]
        [InlineData("dd/MM/yyyy", "27/12/2026", "4/3/2027", "2027-03-04T09:30:00")]
        [InlineData("dd MMM yyyy", "27 12月 2026", "x", null)]
        [InlineData("gy年M月d日", "令和8年12月27日", "平成31年4月1日", "2019-04-01T09:30:00")]
        [InlineData("gy/M/d", "令和8/12/27", "H31/4/1", "2019-04-01T09:30:00")]
        [InlineData("gy/M/d", "令和8/12/27", "9/4/1", "2027-04-01T09:30:00")]
        [InlineData("gy/M/d", "令和8/12/27", "X9/4/1", null)]
        [InlineData("H時mm分", "9時30分", "1845", "2026-12-27T18:45:00")]
        [InlineData("tt h:mm", "午前 9:30", "午後 6:45", "2026-12-27T18:45:00")]
        [InlineData("tt h:mm", "午前 9:30", "6:45 pm", "2026-12-27T18:45:00")]
        [InlineData("yyyy/MM/dd HH:mm", "2026/12/27 09:30", "２０２６／３／４　１８：４５", "2026-03-04T18:45:00")]
        [InlineData("M'月'", "12月", "3", "2026-03-01T00:00:00")]
        [InlineData("yyyy/MM/dd", "2026/12/27", "2026/2/30", null)]
        [InlineData("HH:mm", "09:30", "25:00", null)]
        public void Format_ShowsAndReads(string format, string shown, string typed, string? expected)
        {
            var before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ja-JP");
            try
            {
                var text = new DateTimeTextFormat(format);
                Assert.Equal(shown, text.ToText(new Row().When));
                Assert.Equal(expected != null, text.TryParse(typed, new Row().When, typeof(DateTime?), out object? value));
                if (expected != null) Assert.Equal(DateTime.Parse(expected, CultureInfo.InvariantCulture), value);
                Assert.True(text.TryParse(shown, new Row().When, null, out value));
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        [Theory]
        [InlineData("de-DE")]
        [InlineData("th-TH")] // 仏暦
        [InlineData("ar-SA")] // イスラム暦
        public void Format_DoesNotFollowTheRegion(string culture)
        {
            var before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            try
            {
                var text = new DateTimeTextFormat("yyyy/MM/dd HH:mm");
                Assert.Equal("2026/12/27 09:30", text.ToText(new Row().When));
                Assert.True(text.TryParse("2026/3/4 5:06", null, typeof(DateTime), out object? value));
                Assert.Equal(new DateTime(2026, 3, 4, 5, 6, 0), value);
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        [Theory]
        [InlineData("yyyy年M月d日(ddd)", true, false)]
        [InlineData("H時mm分", false, true)]
        [InlineData("yyyy/MM/dd HH:mm", true, true)]
        [InlineData("M月d日", false, false)]
        public void Free_LooksTheSame(string format, bool hasCalendar, bool hasClock) => Ui.Run(() =>
        {
            var (input, _) = ShowInput("Free." + format, nameof(Row.When));
            var box = Assert.IsType<DateTimeBox>(input.Child);
            Assert.Equal((hasCalendar, hasClock, 28.0), (box.HasCalendar, box.HasClock, box.RenderSize.Height));
            EditingCell_LooksTheSame("Free." + format, nameof(Row.When));
        });

        [Fact]
        public void Free_CalendarAndClock() => Ui.Run(() =>
        {
            var (input, row) = ShowInput("Free.yyyy/MM/dd HH:mm", nameof(Row.When));
            var box = (DateTimeBox)input.Child;
            var calendar = (System.Windows.Controls.Calendar)box.Template.FindName("PART_Calendar", box);
            var clock = (TimePicker)box.Template.FindName("clock", box);
            box.IsCalendarOpen = true;
            Ui.Idle(box);
            Assert.Equal((new Row().When, new DateTime(2026, 12, 27)), (row.When, calendar.SelectedDate));
            calendar.SelectedDate = new DateTime(2026, 3, 4);
            box.IsCalendarOpen = false;
            Assert.Equal((new DateTime(2026, 3, 4, 9, 30, 0), "2026/03/04 09:30"), (row.When, box.Text));

            Assert.Equal(new TimeSpan(9, 30, 0), clock.TimeValue);
            clock.SetCurrentValue(TimePicker.TimeValueProperty, new TimeSpan(18, 45, 0));
            Assert.Equal((new DateTime(2026, 3, 4, 18, 45, 0), "2026/03/04 18:45"), (row.When, box.Text));

            Leave(box, "");
            Assert.Null(row.When);
            clock.SetCurrentValue(TimePicker.TimeValueProperty, new TimeSpan(8, 0, 0));
            Assert.Equal(DateTime.Today.AddHours(8), row.When);

            // 時刻だけの型でも選べる
            (input, row) = ShowInput("Free.H時mm分", nameof(Row.Time));
            box = (DateTimeBox)input.Child;
            clock = (TimePicker)box.Template.FindName("clock", box);
            clock.SetCurrentValue(TimePicker.TimeValueProperty, new TimeSpan(18, 5, 0));
            Assert.Equal((new TimeSpan(18, 5, 0), "18時05分"), (row.Time, box.Text));
        });

        [Fact]
        public void Free_Cell_CancelsWhatWasChosen() => Ui.Run(() =>
        {
            var (grid, row, cell) = ShowGrid("Free.yyyy-MM-dd", nameof(Row.When));
            var box = (DateTimeBox)Edit(grid, cell);
            box.IsCalendarOpen = true;
            ((System.Windows.Controls.Calendar)box.Template.FindName("PART_Calendar", box)).SelectedDate = new DateTime(2026, 3, 4);
            box.IsCalendarOpen = false;
            Assert.Equal("2026-03-04", box.Text);
            grid.CancelEdit(DataGridEditingUnit.Row);
            Ui.Idle(grid);
            Assert.Equal(new Row().When, row.When);
            Assert.Equal("2026-12-27", Ui.Find<TextBlock>(cell).First(x => x.Text != "").Text);
        });

        private static void Leave(TextBox box, string text)
        {
            box.Focus();
            box.Text = text;
            box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, box));
        }

        #endregion

        #region choices from a collection

        [Fact]
        public void Choice_KeepsItsValueWhileTheItemsChange() => Ui.Run(() =>
        {
            var screen = new Screen();
            var (input, row) = ShowInput("Test.Master", nameof(Row.State));
            var combo = (ComboBox)input.Child;
            Assert.Equal(2, row.State);
            input.ItemsSource = screen.Masters;
            Assert.Equal("西", combo.Text);
            input.ItemsSource = new Master[] { new(2, "西2") };
            Assert.Equal(("西2", 2), (combo.Text, row.State));
            input.ItemsSource = screen.Masters;
            Reload(screen.Masters, new(1, "東"), new(2, "新しい西"));
            Assert.Equal(("新しい西", 2), (combo.Text, row.State));
            Reload(screen.Masters, new(1, "東"));
            Assert.Equal(("", 2), (combo.Text, row.State)); // 候補から消えても値は残る
            combo.SelectedIndex = 0;
            Assert.Equal(1, row.State);
            Assert.Throws<InvalidOperationException>(() => ShowInput("Test.MasterTypo", nameof(Row.State)).Input.ItemsSource = screen.Masters);
        });

        private static void Reload(ObservableCollection<Master> masters, Master first, Master? second = null)
        {
            masters.Clear();
            Ui.Idle(System.Windows.Threading.Dispatcher.CurrentDispatcher);
            masters.Add(first);
            if (second != null) masters.Add(second);
            Ui.Idle(System.Windows.Threading.Dispatcher.CurrentDispatcher);
        }

        [Fact]
        public void Column_UsesTheDataContextOfTheGrid() => Ui.Run(() =>
        {
            var screen = new Screen();
            Row[] rows = [new Row(), new Row { State = 1 }, new Row { State = null }];
            var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = rows, DataContext = screen };
            grid.Columns.Add(new DataGridFieldColumnExtension
            {
                Key = "Test.Master", Binding = new Binding(nameof(Row.State)), ItemsSource = new Binding(nameof(Screen.Masters)), Width = 100,
            }.CreateColumn());
            grid.Columns.Add(new DataGridFieldColumnExtension { Key = "Test.Search", Binding = new Binding(nameof(Row.Code)), ButtonCommand = new Binding(nameof(Screen.Command)) }.CreateColumn());
            Ui.Show(grid);
            Assert.Equal(["西", "東", "未定"], Labels());
            Assert.Same(screen.Command, ((DataGridButtonTextColumn)grid.Columns[1]).ButtonCommand);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            Reload(screen.Masters, new(1, "East"), new(2, "West"));
            Assert.Equal(["West", "East", ""], Labels());
            grid.DataContext = new Screen();
            Ui.Idle(grid);
            Assert.Equal(["西", "東", "未定"], Labels());
            Assert.Equal([2, 1, null], rows.Select(x => x.State));

            var cell = Ui.Find<DataGridCell>(grid).First();
            grid.CurrentCell = new DataGridCellInfo(cell);
            foreach (bool isCommitted in new[] { false, true })
            {
                Assert.True(grid.BeginEdit());
                Ui.Idle(grid);
                Ui.Find<ComboBox>(cell).Single().SelectedIndex = 1;
                if (isCommitted) grid.CommitEdit(DataGridEditingUnit.Row, true); else grid.CancelEdit(DataGridEditingUnit.Row);
                Ui.Idle(grid);
                Assert.Equal(isCommitted ? 1 : 2, rows[0].State);
            }
            grid.Columns[0].OnPastingCellClipboardContent(rows[0], "西");
            Assert.Equal(2, rows[0].State);

            IEnumerable<string> Labels() => Ui.Find<ComboBox>(grid).Select(x => x.Text);
        });

        [Fact]
        public void ChoiceCell_OpensWithTheFirstClick() => Ui.Run(() =>
        {
            var (grid, _, cell) = ShowGrid("Test.State", nameof(Row.State));
            double height = cell.ActualHeight;
            Ui.Click(Ui.Find<FrameworkElement>(cell).First(DataGridEx.GetIsCellButton));
            var combo = Ui.Find<ComboBox>(cell).Single();
            Assert.True(cell.IsEditing);
            Assert.True(combo.IsDropDownOpen);
            Assert.Equal(height, cell.ActualHeight, 0.1);
        });

        #endregion

        #region dynamic columns

        [Fact]
        public void DynamicColumns_UseTheKey() => Ui.Run(() =>
        {
            var row = new Row();
            // ファイルから読んだ値は、数や日時も文字のことがある
            (string Key, string Field, object? Value, string Shown, string Typed, object? Expected)[] cells =
            [
                ("code", "Test.Code", "AB", "AB", "cd-1", "cd1"),
                ("number", "Test.Amount", 1234.5m, "1,234.50", "9999", 5000m),
                ("numberText", "Test.Amount", "1234.5", "1,234.50", "2000", 2000m),
                ("rate", "Test.Rate", 1.5m, "1.5", "2.25", 2.25m),
                ("month", "Test.yyyyMM", "2026/12/01 0:00:00", "2026/12", "2027/1", new DateTime(2027, 1, 1)),
                ("time", "Test.Time", "09:30:00", "09:30", "10:15", new TimeSpan(10, 15, 0)),
            ];
            foreach (var x in cells) row.Items.Add(x.Key, x.Value);
            row.Items.Add("state", "2");
            var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = new[] { row } };
            DataGridEx.SetExtColumnBindingPath(grid, nameof(Row.Items));
            DataGridEx.SetExtColumnInsertIndex(grid, 0);
            DataGridEx.SetExtColumns(grid, [.. cells.Select(x => new ExtensionColumnInfo { UniqueKey = x.Key, FieldKey = x.Field }),
                new ExtensionColumnInfo { UniqueKey = "state", FieldKey = "Test.Master", HeaderText = "区分", Width = "70", ItemsSource = new Screen().Masters }]);
            Ui.Show(grid, 900);

            Assert.Equal(["コード", "金額", "金額", "Test.Rate", "Test.yyyyMM", "Test.Time", "区分"], grid.Columns.Select(x => x.Header));
            Assert.Equal((90, 70), (grid.Columns[0].ActualWidth, grid.Columns[^1].ActualWidth));
            for (int i = 0; i < cells.Length; i++)
            {
                var cell = Ui.Find<DataGridCell>(grid).ElementAt(i);
                Assert.Equal(cells[i].Shown, Ui.Find<TextBlock>(cell).First(x => x.Text != "").Text);
                var box = Edit(grid, cell);
                Assert.Equal(cells[i].Shown, box.Text);
                box.Text = cells[i].Typed;
                grid.CommitEdit(DataGridEditingUnit.Row, true);
                Assert.Equal(cells[i].Expected, row.Items[cells[i].Key]);
            }
            Assert.Equal("西", Ui.Find<ComboBox>(grid).Single().Text); // "2" と 2 は同じとみなす
        });

        #endregion

        #region columns

        private static (DataGrid Grid, Row Row, DataGridCell Cell) ShowGrid(string key, string path)
        {
            var row = new Row();
            var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = new[] { row } };
            grid.Columns.Add(new DataGridFieldColumnExtension { Key = key, Binding = new Binding(path), Width = 200 }.CreateColumn());
            Ui.Show(grid);
            return (grid, row, Ui.Find<DataGridCell>(grid).First());
        }

        private static TextBox Edit(DataGrid grid, DataGridCell cell)
        {
            grid.CurrentCell = new DataGridCellInfo(cell);
            Assert.True(grid.BeginEdit());
            Ui.Idle(grid);
            return Ui.Find<TextBox>(cell).First(b => b.IsVisible);
        }

        [Fact]
        public void Xaml() => Ui.Run(() =>
        {
            var root = (StackPanel)XamlReader.Parse("""
                <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:ctrls="clr-namespace:FrostNova.Core.Wpf.Controls;assembly=FrostNova.Core.Wpf.Controls">
                    <TextBlock Text="{ctrls:FieldHeader Test.Amount}" />
                    <ctrls:FieldInput Key="Test.Amount" Binding="{Binding Amount}" />
                    <DataGrid AutoGenerateColumns="False" IsReadOnly="True">
                        <DataGrid.Columns>
                            <ctrls:DataGridFieldColumn Key="Test.Code" Binding="{Binding Code}" />
                            <ctrls:DataGridFieldColumn Key="Test.Code" Binding="{Binding Code}" Header="別名" Width="2*" />
                            <ctrls:DataGridFieldColumn Key="Test.State" Binding="{Binding State}" />
                        </DataGrid.Columns>
                    </DataGrid>
                </StackPanel>
                """);
            root.DataContext = new Row();
            Ui.Show(root);
            Assert.Equal("金額", ((TextBlock)root.Children[0]).Text);
            Assert.Equal("1,234.50", ((TextBox)((FieldInput)root.Children[1]).Child).Text);
            var columns = ((DataGrid)root.Children[2]).Columns;
            Assert.Equal(["コード", "別名", "Test.State"], columns.Select(x => x.Header));
            Assert.Equal([(90, DataGridLengthUnitType.Pixel), (2, DataGridLengthUnitType.Star)], columns.Take(2).Select(x => (x.Width.Value, x.Width.UnitType)));
            Assert.All(columns, x => Assert.True(x.IsReadOnly)); // 表の読み取り専用が効く
            Assert.Equal(["Code", "Code", "State"], columns.Select(x => x.SortMemberPath));
        });

        [Theory]
        [InlineData("Test.Code", nameof(Row.Code))]
        [InlineData("Test.Search", nameof(Row.Code))]
        [InlineData("Test.Amount", nameof(Row.Amount))]
        [InlineData("Test.AmountButton", nameof(Row.Amount))]
        public void EditingCell_LooksTheSame(string key, string path) => Ui.Run(() =>
        {
            var (grid, _, cell) = ShowGrid(key, path);
            double height = cell.ActualHeight;
            var shown = Ui.Find<TextBlock>(cell).First(x => x.IsVisible && x.Text != "");
            string text = shown.Text;
            var end = shown.ContentEnd.GetCharacterRect(System.Windows.Documents.LogicalDirection.Backward);
            var position = shown.TranslatePoint(end.TopLeft, cell);

            var box = Edit(grid, cell);
            Assert.Equal(text, box.Text);
            Assert.Equal(height, cell.ActualHeight, 0.1);
            var edited = box.TranslatePoint(box.GetRectFromCharacterIndex(box.Text.Length).TopLeft, cell);
            Assert.True((edited - position).Length < 0.6, $"{position} -> {edited}");
        });

        [Theory]
        [InlineData("Test.Search", nameof(Row.Code))]
        [InlineData("Test.State", nameof(Row.State))]
        [InlineData("Test.Day", nameof(Row.Day))]
        [InlineData("Test.Time", nameof(Row.Time))]
        [InlineData("Free.yyyy/MM/dd HH:mm", nameof(Row.When))]
        public void EditingCell_KeepsTheHeight_WithTheCellStyleOfTheApp(string key, string path) => Ui.Run(() =>
        {
            var (grid, _, _) = ShowGrid(key, path);
            grid.RowHeight = double.NaN;
            grid.CellStyle = new Style(typeof(DataGridCell)) { Setters = { new Setter(Control.BorderThicknessProperty, new Thickness(1)) } };
            Ui.Idle(grid);
            var cell = Ui.Find<DataGridCell>(grid).First();
            double height = cell.ActualHeight;
            grid.CurrentCell = new DataGridCellInfo(cell);
            Assert.True(grid.BeginEdit());
            Ui.Idle(grid);
            Assert.Equal(height, cell.ActualHeight, 0.1);
        });

        [Fact]
        public void ButtonColumn_UsesTheContentTemplate() => Ui.Run(() =>
        {
            var template = (DataTemplate)XamlReader.Parse("""
                <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><TextBlock Text="{Binding StringFormat=[{0}]}" /></DataTemplate>
                """);
            var column = new DataGridButtonTextColumn { Binding = new Binding(nameof(Row.Code)), ButtonContent = "検索", ButtonContentTemplate = template, Width = 130 };
            var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = new[] { new Row() }, Columns = { column } };
            Ui.Show(grid);
            var cell = Ui.Find<DataGridCell>(grid).First();
            Assert.Contains("[検索]", Ui.Find<TextBlock>(cell).Select(x => x.Text));
            Edit(grid, cell);
            Assert.Contains("[検索]", Ui.Find<TextBlock>(cell).Select(x => x.Text));
        });

        [Theory]
        [InlineData("Test.Amount")]
        [InlineData("Test.AmountButton")]
        public void Cell_CommitAndCancel(string key) => Ui.Run(() =>
        {
            var (grid, row, cell) = ShowGrid(key, nameof(Row.Amount));
            Edit(grid, cell).Text = "2000.5";
            grid.CommitEdit(DataGridEditingUnit.Row, true);
            Assert.Equal(2000.5m, row.Amount);

            Edit(grid, cell).Text = "3000";
            grid.CancelEdit(DataGridEditingUnit.Row);
            Ui.Idle(grid);
            Assert.Equal(2000.5m, row.Amount);

            if (key == "Test.Amount")
            {
                Edit(grid, cell).Text = "9999";
                grid.CommitEdit(DataGridEditingUnit.Row, true);
                Assert.Equal(5000m, row.Amount);
            }
            Edit(grid, cell).Text = "";
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Null(row.Amount);
        });

        [Fact]
        public void Paste() => Ui.Run(() =>
        {
            var row = new Row();
            var paste = (string key, string path, object? text) =>
            {
                var column = new DataGridFieldColumnExtension { Key = key, Binding = new Binding(path) }.CreateColumn();
                column.OnPastingCellClipboardContent(row, text);
            };
            foreach (var key in new[] { "Test.Code", "Test.Search" })
            {
                paste(key, nameof(Row.Code), "ＣＤ-3");
                Assert.Equal("CD3", row.Code);
                paste(key, nameof(Row.Code), "1234567");
                Assert.Equal("CD3", row.Code);
                paste(key, nameof(Row.Code), null);
                Assert.Equal("", row.Code);
            }
            paste("Test.Amount", nameof(Row.Amount), "2,345.6");
            Assert.Equal(2345.6m, row.Amount);
            paste("Test.Amount", nameof(Row.Amount), "x");
            Assert.Equal(2345.6m, row.Amount);
            paste("Test.Amount", nameof(Row.Amount), null);
            Assert.Null(row.Amount);

            paste("Test.State", nameof(Row.State), "有効");
            Assert.Equal(1, row.State);
            paste("Test.State", nameof(Row.State), "2");
            Assert.Equal(2, row.State);
            paste("Test.State", nameof(Row.State), "3");
            Assert.Equal(2, row.State);
            paste("Test.State", nameof(Row.State), null);
            Assert.Null(row.State);
        });

        #endregion
    }
}
