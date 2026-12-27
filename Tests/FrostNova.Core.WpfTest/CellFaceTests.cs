using CommunityToolkit.Mvvm.Input;
using FrostNova.Core.Common;
using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.Controls;
using FrostNova.Core.Wpf.Models.DataGrdExtCols;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FrostNova.Core.WpfTest
{
    /// <summary>Columns that show a light picture of their input control until a cell is edited, and ButtonTextBox.</summary>
    [Collection(Ui.ClickingTests)]
    public class CellFaceTests
    {
        private sealed class Row
        {
            public ObservableDictionary<string, object> CustomItems { get; } = new();
            public DateTime When { get; set; } = new(2026, 12, 27, 9, 30, 0);
            public DateTime? MaybeWhen { get; set; } = new(2026, 12, 27, 9, 30, 0);
            public TimeSpan Time { get; set; } = new(9, 30, 0);
            public TimeSpan? MaybeTime { get; set; } = new(9, 30, 0);
        }

        private static object ValueOf(ColumnType type) => type switch
        {
            ColumnType.date => new DateTime(2026, 12, 27),
            ColumnType.time => new TimeSpan(9, 30, 0),
            _ => "1",
        };

        private static (DataGrid Grid, Row Row, DataGridCell Cell) Show(ColumnType type, object? value, ICommand? command = null, double fontSize = 12, string width = "Auto")
        {
            var row = new Row();
            row.CustomItems.Add("key", value!);
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = new[] { row, new Row() }, FontSize = fontSize };
            grid.Columns.Add(new DataGridTextColumn { Binding = new Binding("CustomItems[key]"), Width = 60 });
            DataGridEx.SetExtColumnInsertIndex(grid, 1);
            DataGridEx.SetExtColumns(grid, [new ExtensionColumnInfo { UniqueKey = "key", Type = type, Command = command, Width = width, Options = [new() { Value = "1", Label = "Ag" }, new() { Value = "2", Label = "B" }] }]);
            Ui.Show(grid);
            return (grid, row, Ui.Find<DataGridCell>(grid).ElementAt(1));
        }

        private static void Edit(DataGrid grid, DataGridCell cell)
        {
            grid.CurrentCell = new DataGridCellInfo(cell);
            Assert.True(grid.BeginEdit());
            Ui.Idle(grid);
        }

        [Theory]
        [InlineData(ColumnType.date, 12)]
        [InlineData(ColumnType.time, 12)]
        [InlineData(ColumnType.comboBox, 12)]
        [InlineData(ColumnType.textButton, 12)]
        [InlineData(ColumnType.date, 18)]
        [InlineData(ColumnType.time, 18)]
        [InlineData(ColumnType.comboBox, 18)]
        [InlineData(ColumnType.textButton, 18)]
        public void EditingCell_LooksTheSame(ColumnType type, double fontSize) => Ui.Run(() =>
        {
            foreach (var width in new[] { "Auto", "130" })
            {
                var (grid, _, cell) = Show(type, ValueOf(type), fontSize: fontSize, width: width);
                var size = new Size(cell.ActualWidth, cell.ActualHeight);
                var (text, position) = TextOf(cell);
                Assert.Equal(3.5, position.X, 0.1); // the same as in the text columns
                var button = ButtonPixels(cell);
                Assert.True(button.Distinct().Count() > 2, "No button is drawn.");

                Edit(grid, cell);
                Assert.True(cell.IsEditing);
                Assert.Equal(size.Width, cell.ActualWidth, 0.1);
                Assert.Equal(size.Height, cell.ActualHeight, 0.1);
                var (editedText, editedPosition) = TextOf(cell);
                Assert.Equal(text, editedText);
                Assert.True((editedPosition - position).Length < 0.6, $"{position} -> {editedPosition}");
                Assert.Equal(button, ButtonPixels(cell));
            }

            static (string, Point) TextOf(DataGridCell cell)
            {
                if (Ui.Find<TextBox>(cell).FirstOrDefault(b => b.IsVisible) is { } box)
                    return (box.Text, box.TranslatePoint(box.GetRectFromCharacterIndex(0).TopLeft, cell));
                var text = Ui.Find<TextBlock>(cell).First(t => t.IsVisible && t.Text != "");
                return (text.Text, text.TranslatePoint(new Point(), cell));
            }

            // 右端のボタンの絵。セルの枠はフォーカスで色が変わるので除く
            static uint[] ButtonPixels(DataGridCell cell)
            {
                const int left = 26, border = 3;
                int width = (int)cell.ActualWidth, height = (int)cell.ActualHeight;
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render((Visual)VisualTreeHelper.GetChild(cell, 0));
                var pixels = new uint[(left - border) * (height - 2 * border)];
                bitmap.CopyPixels(new Int32Rect(width - left, border, left - border, height - 2 * border), pixels, (left - border) * 4, 0);
                return pixels;
            }
        });

        [Theory]
        [InlineData(ColumnType.date)]
        [InlineData(ColumnType.time)]
        [InlineData(ColumnType.comboBox)]
        [InlineData(ColumnType.textButton)]
        public void ButtonOfTheFace_WorksWithTheFirstClick(ColumnType type) => Ui.Run(() =>
        {
            foreach (bool isEditOnEnter in new[] { false, true })
            {
                object? pressedRow = null;
                var (grid, row, cell) = Show(type, ValueOf(type), new RelayCommand<object>(x => pressedRow = x));
                DataGridEx.SetIsEditOnEnter(grid, isEditOnEnter);
                Assert.Empty(Ui.Find<TextBox>(cell));

                var button = Ui.Find<FrameworkElement>(cell).First(DataGridEx.GetIsCellButton);
                Ui.Click(button);
                Assert.True(cell.IsEditing, type.ToString());
                bool isDone = type switch
                {
                    ColumnType.date => ((DatePicker)cell.Content).IsDropDownOpen,
                    ColumnType.comboBox => ((ComboBox)cell.Content).IsDropDownOpen,
                    ColumnType.time => Ui.Find<ToggleButton>(cell).Single().IsChecked == true,
                    _ => ReferenceEquals(pressedRow, row),
                };
                Assert.True(isDone, type.ToString());
                Window.GetWindow(grid).Close(); // closes the drop-down, which would take the next click
            }
        });

        [Theory]
        [InlineData(ColumnType.date, "2027/1/5")]
        [InlineData(ColumnType.time, "10:45")]
        [InlineData(ColumnType.textButton, "abc")]
        [InlineData(ColumnType.text, "abc")]
        public void TypedText_IsCommittedOrCancelled(ColumnType type, string typed) => Ui.Run(() =>
        {
            object expected = type switch { ColumnType.date => DateTime.Parse(typed), ColumnType.time => TimeSpan.Parse(typed), _ => typed };
            var (grid, row, cell) = Show(type, ValueOf(type));
            foreach (bool isCommitted in new[] { false, true })
            {
                Edit(grid, cell);
                (cell.Content as TextBox ?? Ui.Find<TextBox>(cell).First()).Text = typed;
                if (isCommitted) grid.CommitEdit(DataGridEditingUnit.Cell, true);
                else grid.CancelEdit(DataGridEditingUnit.Cell);
                Ui.Idle(grid);
                Assert.False(cell.IsEditing);
                Assert.Equal(isCommitted ? expected : ValueOf(type), row.CustomItems["key"]);
            }
            if (type != ColumnType.text) Assert.IsType<CellFace>(cell.Content);
        });

        [Fact]
        public void TimeColumn_KeepsTheDateOfDateTimes() => Ui.Run(() =>
        {
            var row = new Row();
            var column = new DataGridTimeColumn { Binding = new Binding(nameof(Row.When)) };
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = new[] { row }, Columns = { column } };
            Ui.Show(grid);
            var cell = Ui.Find<DataGridCell>(grid).First();
            Edit(grid, cell);
            Ui.Find<TextBox>(cell).First().Text = "10:45";
            grid.CommitEdit(DataGridEditingUnit.Row, true);
            Assert.Equal(new DateTime(2026, 12, 27, 10, 45, 0), row.When);

            column.OnPastingCellClipboardContent(row, "11:00");
            Assert.Equal(new DateTime(2026, 12, 27, 11, 0, 0), row.When);
            Assert.Equal("11:00", column.OnCopyingCellClipboardContent(row));
        });

        [Fact]
        public void ButtonOfTheFace_IsDimmedWhileTheGridIsReadOnly() => Ui.Run(() =>
        {
            var (grid, _, cell) = Show(ColumnType.date, ValueOf(ColumnType.date));
            var button = Ui.Find<FrameworkElement>(cell).First(DataGridEx.GetIsCellButton);
            Assert.Equal(1, button.Opacity);
            grid.IsReadOnly = true;
            Assert.True(button.Opacity < 1);
            Ui.Click(button);
            Assert.False(cell.IsEditing);
        });

        [Fact]
        public void EmptyTime_IsBlankAndStaysEmptyUntilTyped() => Ui.Run(() =>
        {
            var (grid, row, cell) = Show(ColumnType.time, null);
            Assert.Equal("", Ui.Find<TextBlock>(cell).First().Text);

            Edit(grid, cell);
            Assert.Equal("", Ui.Find<TextBox>(cell).First().Text);
            grid.CommitEdit(DataGridEditingUnit.Cell, true);
            Ui.Idle(grid);
            Assert.Null(row.CustomItems["key"]);
            Assert.Equal("", Ui.Find<TextBlock>(cell).First().Text);

            Edit(grid, cell);
            Ui.Find<TextBox>(cell).First().Text = "0:00";
            grid.CommitEdit(DataGridEditingUnit.Cell, true);
            Ui.Idle(grid);
            Assert.Equal(TimeSpan.Zero, row.CustomItems["key"]);
            Assert.Equal("00:00", Ui.Find<TextBlock>(cell).First().Text);
        });

        [Theory]
        [InlineData(nameof(Row.Time), false, false)]
        [InlineData(nameof(Row.MaybeTime), false, true)]
        [InlineData(nameof(Row.When), true, false)]
        [InlineData(nameof(Row.MaybeWhen), true, true)]
        public void TimePickerEditBox_ClearsTheValueWithTheText(string property, bool isDateTime, bool isCleared) => Ui.Run(() =>
        {
            var row = new Row();
            object? Value() => typeof(Row).GetProperty(property)!.GetValue(row);
            var before = Value();
            var box = new TimePickerEditBox { IsPartsDateTime = isDateTime };
            box.SetBinding(TimePickerEditBox.TimeValueProperty, new Binding(property) { Source = row });
            Ui.Show(box);
            var text = Ui.Find<TextBox>(box).First();
            text.Text = "";
            text.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, text));
            Assert.Equal(isCleared ? null : before, Value());
            Assert.Equal(isCleared ? "" : "09:30", text.Text);
            Assert.False(Validation.GetHasError(box));
        });

        [Theory]
        [InlineData(nameof(Row.Time), false)]
        [InlineData(nameof(Row.MaybeTime), true)]
        [InlineData(nameof(Row.When), false)]
        [InlineData(nameof(Row.MaybeWhen), true)]
        [InlineData("CustomItems[key]", true)]
        public void TimeColumn_ClearsTheValueWithTheText(string path, bool isCleared) => Ui.Run(() =>
        {
            var row = new Row();
            row.CustomItems.Add("key", new TimeSpan(9, 30, 0));
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = new[] { row }, Columns = { new DataGridTimeColumn { Binding = new Binding(path) } } };
            Ui.Show(grid);
            var cell = Ui.Find<DataGridCell>(grid).First();
            // 消したあと、同じセルにもう一度打てることも確かめる
            foreach (var (typed, shown) in new[] { ("", isCleared ? "" : "09:30"), ("10:45", "10:45") })
            {
                Edit(grid, cell);
                Ui.Find<TextBox>(cell).First().Text = typed;
                Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
                Ui.Idle(grid);
                Assert.False(cell.IsEditing);
                Assert.Equal(shown, Ui.Find<TextBlock>(cell).First().Text);
            }
        });

        [Fact]
        public void TimePickerEditBox_WritesTypedTimesToDateTimes() => Ui.Run(() =>
        {
            var row = new Row();
            var box = new TimePickerEditBox { IsPartsDateTime = true };
            box.SetBinding(TimePickerEditBox.TimeValueProperty, new Binding(nameof(Row.When)) { Source = row });
            Ui.Show(box);
            var text = Ui.Find<TextBox>(box).First();
            text.Text = "10:45";
            text.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, text));
            Assert.Equal(new DateTime(2026, 12, 27, 10, 45, 0), row.When);
        });

        [Fact]
        public void DateColumn_CopiesAndPastesText() => Ui.Run(() =>
        {
            var (grid, row, cell) = Show(ColumnType.date, ValueOf(ColumnType.date));
            var column = grid.Columns[1];
            Assert.Equal(new DateTime(2026, 12, 27).ToString("d"), column.OnCopyingCellClipboardContent(row));
            column.OnPastingCellClipboardContent(row, "2027/1/5");
            Assert.Equal(new DateTime(2027, 1, 5), row.CustomItems["key"]);
            column.OnPastingCellClipboardContent(row, "not a date");
            Assert.Equal(new DateTime(2027, 1, 5), row.CustomItems["key"]);
            column.OnPastingCellClipboardContent(row, "");
            Assert.Null(row.CustomItems["key"]);
            Ui.Idle(grid);
            Assert.Equal(ControlText.SelectDate, Ui.Find<TextBlock>(cell).First().Text);
        });

        [Fact]
        public void ButtonTextBox_WritesTheTextBeforeTheButtonWorks() => Ui.Run(() =>
        {
            var source = new TextBlock { Text = "old" };
            var seen = new List<string>();
            var box = new ButtonTextBox { ButtonCommand = new RelayCommand(() => seen.Add(source.Text)) };
            box.SetBinding(TextBox.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = source, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
            box.ButtonClick += (_, _) => seen.Add("click " + source.Text);
            Ui.Show(new StackPanel { Children = { box } });
            Assert.Equal(24, box.ActualHeight, 0.5);

            box.Text = "new";
            Ui.Click(Ui.Find<Button>(box).Single());
            Assert.Equal(["click new", "new"], seen);

            box.Text = "newer";
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), 0, Key.F4) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert.Equal(["click new", "new", "click newer", "newer"], seen);
        });
    }
}
