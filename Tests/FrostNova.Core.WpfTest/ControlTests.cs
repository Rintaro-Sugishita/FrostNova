using FrostNova.Core.Wpf.Behaviors;
using CommunityToolkit.Mvvm.Input;
using FrostNova.Core.Wpf.Models.DataGrdExtCols;
using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Common;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FrostNova.Core.Wpf.Controls;

namespace FrostNova.Core.WpfTest
{
    [Collection(Ui.ClickingTests)]
    public class ControlTests
    {
        private static T Part<T>(Control control, string name) where T : class => (T)control.Template.FindName(name, control);

        private static bool Press(UIElement target, Key key)
        {
            // Someone may be holding a modifier key of the real keyboard, which the controls look at.
            for (int i = 0; i < 200 && Keyboard.Modifiers != ModifierKeys.None; i++)
            {
                Thread.Sleep(10);
                Ui.Idle(target);
            }
            var source = PresentationSource.FromVisual(target);
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(e);
            if (e.Handled) return true;
            e = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
            target.RaiseEvent(e);
            return e.Handled;
        }

        // ── Number ──

        [Fact]
        public void NumericUpDown_ShowsAndReadsSeparators() => Ui.Run(() =>
        {
            var number = new NumericUpDown { MinimumValue = -10_000_000, MaximumValue = 10_000_000, IntDigits = 8, DecDigits = 1, Value = 1234567 };
            Ui.Show(number);
            var box = Part<TextBox>(number, "PART_numTextBox");
            Assert.Equal("1,234,567", box.Text);

            box.Text = "12,345";
            Press(box, Key.Enter);
            Assert.Equal(12345, number.Value);
            Press(box, Key.Up);
            Assert.Equal(12346, number.Value);
            number.Value = -1234;
            Assert.Equal("-1,234", box.Text);
        });

        // ── Lists bound in a template ──

        private sealed class ListModel(object list) { public object List { get; set; } = list; }

        [Theory, InlineData("Tags"), InlineData("Calendar"), InlineData("Picker")]
        public void BoundLists_SurviveInTemplates(string kind) => Ui.Run(() =>
        {
            System.Collections.IList list = kind == "Tags" ? new ObservableCollection<string> { "a" } : new ObservableCollection<DateTime> { new(2026, 1, 1) };
            (Type type, DependencyProperty property) = kind switch
            {
                "Tags" => (typeof(TagBox), TagBox.TagsProperty),
                "Calendar" => (typeof(MultiCalendar), MultiCalendar.SelectedDatesProperty),
                _ => (typeof(MultiDatePicker), MultiDatePicker.SelectedDatesProperty),
            };
            var factory = new FrameworkElementFactory(type);
            factory.SetBinding(property, new Binding(nameof(ListModel.List)));
            var content = new ContentControl { ContentTemplate = new DataTemplate { VisualTree = factory }, Content = new ListModel(list) };
            Ui.Show(content);
            var control = Ui.Find<Control>(content).First(c => c.GetType() == type);
            Assert.Same(list, control.GetValue(property));
            Assert.Single(list);
        });

        // ── Two-way bindings without Mode=TwoWay, like TextBox ──

        public static TheoryData<string> TwoWayProperties => ["Number", "Time", "Color", "Palette", "Font", "Search"];

        [Theory, MemberData(nameof(TwoWayProperties))]
        public void InputProperties_BindTwoWayByDefault(string kind) => Ui.Run(() =>
        {
            (FrameworkElement control, DependencyProperty property) = kind switch
            {
                "Number" => ((FrameworkElement)new NumericUpDown(), NumericUpDown.ValueProperty),
                "Time" => (new TimePicker(), TimePicker.TimeValueProperty),
                "Color" => (new ColorSelector(), ColorSelector.SelectedColorProperty),
                "Palette" => (new ColorPalette(), ColorPalette.SelectedColorProperty),
                "Font" => (new FontComboBox(), FontComboBox.SelectedFontFamilyProperty),
                _ => (new SearchComboBox(), SearchComboBox.SelectedItemProperty),
            };
            Assert.True(((FrameworkPropertyMetadata)property.GetMetadata(control)).BindsTwoWayByDefault);
        });

        [Fact]
        public void Label_FollowsTheTheme() => Ui.Run(() =>
        {
            var label = new Label { Content = "a" };
            var window = Ui.Show(label);
            var brush = new SolidColorBrush(Colors.Orange);
            window.Resources["FrostNova.Brush.Text"] = brush;
            Assert.Same(brush, label.Foreground);
        });

        // ── Texts ──

        [Theory]
        [InlineData("ja-JP", "キャンセル")]
        [InlineData("en-US", "Cancel")]
        [InlineData("fr-FR", "Cancel")]
        public void Texts_FollowTheUiLanguage(string culture, string expected) => Ui.Run(() =>
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Equal(expected, ControlText.Cancel);
        });

        [Fact]
        public void Texts_AreAllTranslated() => Ui.Run(() =>
        {
            var properties = typeof(ControlText).GetProperties().Where(p => p.PropertyType == typeof(string)).ToList();
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            Assert.All(properties, p => Assert.All((string)p.GetValue(null)!, c => Assert.InRange(c, ' ', '~')));
        });

        // ── Search ──

        [Theory]
        [InlineData("Fuji Trading", "ＦＵＪＩ", true)]
        [InlineData("カトウ商店", "かとう", true)]
        [InlineData("ﾔﾏﾀﾞ電機", "やまだ", true)]
        [InlineData("東京タワー観光", "タワー 東京", true)]
        [InlineData("東京タワー観光", "タワー 大阪", false)]
        public void Search_IgnoresCaseWidthAndKana(string text, string words, bool expected)
            => Assert.Equal(expected, SearchComboBox.IsMatch(text, words.Split(' ')));

        [Fact]
        public void SearchComboBox_SelectsByTyping() => Ui.Run(() =>
        {
            var search = new SearchComboBox { ItemsSource = new[] { "青木書店", "東京タワー観光", "タワー商会" } };
            Ui.Show(search);
            int committed = 0;
            search.SelectionCommitted += (_, _) => committed++;
            search.IsDropDownOpen = true;
            Ui.Idle(search);
            var box = Part<TextBox>(search, "PART_SearchBox");
            box.Text = "タワー";
            Ui.Idle(search);
            Press(box, Key.Down);
            Press(box, Key.Enter);
            Assert.Equal(("タワー商会", false, 1), (search.SelectedItem, search.IsDropDownOpen, committed));

            search.IsDropDownOpen = true;
            Ui.Idle(search);
            Press(box, Key.Escape);
            Assert.Equal(("タワー商会", false, 1), (search.SelectedItem, search.IsDropDownOpen, committed));
        });

        [Fact]
        public void SearchComboBox_TakesTheValueBeforeTheItems() => Ui.Run(() =>
        {
            var search = new SearchComboBox { SelectedValuePath = "Key", DisplayMemberPath = "Value", SelectedValue = 2 };
            search.ItemsSource = new Dictionary<int, string> { [1] = "a", [2] = "b" };
            Assert.Equal(new KeyValuePair<int, string>(2, "b"), search.SelectedItem);
            search.SelectedItem = null;
            Assert.Null(search.SelectedValue);
        });

        // ── Tags ──

        [Fact]
        public void TagBox_AddsAndRemoves() => Ui.Run(() =>
        {
            var tags = new TagBox { Tags = new ObservableCollection<string> { "wpf" } };
            Ui.Show(tags);
            var box = Part<TextBox>(tags, "PART_Input");
            box.Text = "new";
            Assert.True(Press(box, Key.Enter));
            Assert.Equal(["wpf", "new"], tags.Tags!.Cast<string>());
            box.Text = "wpf"; // already there
            Press(box, Key.Enter);
            Assert.Equal(2, tags.Tags!.Count);
            box.Text = "";
            Assert.False(Press(box, Key.Enter)); // the default button of a dialog still works
            tags.AddText("x, y\r\nz\tx");
            Assert.Equal(["wpf", "new", "x", "y", "z"], tags.Tags!.Cast<string>());
            Ui.Idle(tags);
            Ui.Find<Button>(tags).First().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Press(box, Key.Back);
            Assert.Equal(["new", "x", "y"], tags.Tags!.Cast<string>());
        });

        // ── Segments, toast and busy ──

        [Fact]
        public void SegmentedControl_StaysSelectedWhenClickedAgain() => Ui.Run(() =>
        {
            var segments = new SegmentedControl { ItemsSource = new[] { "Day", "Week", "Month" }, SelectedIndex = 0 };
            Ui.Show(segments);
            var item = Ui.Find<SegmentedItem>(segments).ElementAt(2);
            for (int i = 0; i < 2; i++)
            {
                item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                Assert.Equal(2, segments.SelectedIndex);
            }
        });

        [Fact]
        public void Toast_AppearsAndCloses() => Ui.Run(() =>
        {
            var window = Ui.Show(new Grid());
            var toast = Toast.Show("Saved", ToastKind.Success, Timeout.InfiniteTimeSpan, window);
            Ui.Idle(window);
            Assert.Equal([toast], Ui.Find<ToastItem>(window));
            toast!.Close();
            Assert.True(WaitFor(window, () => !Ui.Find<ToastItem>(window).Any()));
        });

        [Fact]
        public void Toast_ClosesWhenClickedAnywhere() => Ui.Run(() =>
        {
            var window = Ui.Show(new Grid());
            var toast = Toast.Show("Saved", ToastKind.Info, Timeout.InfiniteTimeSpan, window)!;
            Ui.Idle(window);
            foreach (var routed in new[] { Mouse.MouseDownEvent, Mouse.MouseUpEvent })
                Ui.Find<TextBlock>(toast).First().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = routed });
            Assert.True(WaitFor(window, () => !Ui.Find<ToastItem>(window).Any()));
        });

        [Theory]
        [InlineData(ColumnType.text, typeof(TextBox))]
        [InlineData(ColumnType.numeric, typeof(TextBox))]
        [InlineData(ColumnType.comboBox, typeof(ComboBox))]
        [InlineData(ColumnType.checkBox, typeof(CheckBox))]
        public void ExtensionColumn_IsEditedWithTheAppStyle(ColumnType type, Type editor) => Ui.Run(() =>
        {
            var row = new ExtensionRow();
            row.CustomItems.Add("key", type == ColumnType.checkBox ? false : "1");
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = new[] { row } };
            // 列は、スタイルの見えるウィンドウに載る前に作られることがある
            DataGridEx.SetExtColumnInsertIndex(grid, 0);
            DataGridEx.SetExtColumns(grid, [new ExtensionColumnInfo { UniqueKey = "key", Type = type }]);
            Ui.Show(grid);
            grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[0]);
            Assert.True(grid.BeginEdit());
            Ui.Idle(grid);

            var element = Ui.Find<DataGridCell>(grid).First().Content;
            Assert.IsType(editor, element, exactMatch: false);
            var expected = type is ColumnType.text or ColumnType.numeric ? "dataGridTextBoxStyle" : (object)editor;
            Assert.Same(grid.FindResource(expected), ((FrameworkElement)element).Style);
        });

        [Theory]
        [InlineData(typeof(DataGridTextColumn), typeof(TextBox))]
        [InlineData(typeof(DataGridCheckBoxColumn), typeof(CheckBox))]
        [InlineData(typeof(DataGridComboBoxColumn), typeof(ComboBox))]
        public void StandardColumn_IsEditedWithTheAppStyle(Type columnType, Type editor) => Ui.Run(() =>
        {
            var row = new ExtensionRow();
            row.CustomItems.Add("key", editor == typeof(CheckBox) ? true : "1");
            var column = (DataGridColumn)Activator.CreateInstance(columnType)!;
            var binding = new System.Windows.Data.Binding("CustomItems[key]");
            if (column is DataGridBoundColumn bound) bound.Binding = binding;
            if (column is DataGridComboBoxColumn combo) (combo.SelectedItemBinding, combo.ItemsSource) = (binding, new[] { "1", "2" });
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = new[] { row }, Columns = { column } };
            Ui.Show(grid);

            var cell = Ui.Find<DataGridCell>(grid).First();
            if (cell.Content is CheckBox shown)
            {
                Assert.Same(grid.FindResource(editor), shown.Style.BasedOn);
                Assert.False(shown.IsHitTestVisible);
            }
            double height = Ui.Find<DataGridRow>(grid).First().ActualHeight;
            grid.CurrentCell = new DataGridCellInfo(row, column);
            Assert.True(grid.BeginEdit());
            Ui.Idle(grid);

            var element = (FrameworkElement)cell.Content;
            Assert.IsType(editor, element, exactMatch: false);
            if (editor == typeof(TextBox)) Assert.Same(grid.FindResource("dataGridTextBoxStyle"), element.Style);
            else Assert.Same(grid.FindResource(editor), element.Style.BasedOn);
            Assert.Equal(height, Ui.Find<DataGridRow>(grid).First().ActualHeight);
        });

        [Fact]
        public void StandardColumn_KeepsItsOwnStyle() => Ui.Run(() =>
        {
            var own = new Style(typeof(TextBox));
            var column = new DataGridTextColumn { EditingElementStyle = own };
            var added = new DataGridTextColumn();
            var grid = new DataGrid { AutoGenerateColumns = false, Columns = { column } };
            Ui.Show(grid);
            grid.Columns.Add(added);
            Assert.Same(own, column.EditingElementStyle);
            Assert.Same(grid.FindResource("dataGridTextBoxStyle"), added.EditingElementStyle);
        });

        [Fact]
        public void InputControls_KeepTheirUsualHeightAndFitALowerOne() => Ui.Run(() =>
        {
            (Control Control, double Height)[] controls =
            [
                (new ComboBox(), 24), (new DatePicker(), 24), (new SearchComboBox(), 26),
                (new NumericUpDown(), 26), (new TimePicker(), 26), (new TimePickerEditBox(), 26),
            ];
            var panel = new StackPanel();
            foreach (var (control, _) in controls) panel.Children.Add(control);
            Ui.Show(panel);
            foreach (var (control, height) in controls)
                Assert.True(control.ActualHeight >= height - 0.5, $"{control.GetType().Name}: {control.ActualHeight}");

            // 低い高さを指定しても、中身が枠からはみ出す大きさで配置されない
            foreach (var (control, _) in controls) control.Height = 18;
            Ui.Idle(panel);
            foreach (var (control, _) in controls)
                Assert.All(Ui.Find<Grid>(control), grid => Assert.True(grid.ActualHeight <= 18, $"{control.GetType().Name}: {grid.ActualHeight}"));
        });

        [Theory]
        [InlineData(9)]
        [InlineData(12)]
        [InlineData(18)]
        public void ComboBoxColumn_ShowsTheWholeTextInAnUnchangedRow(double fontSize) => Ui.Run(() =>
        {
            var row = new ExtensionRow();
            row.CustomItems.Add("key", "1");
            var standard = new DataGridComboBoxColumn { SelectedItemBinding = new System.Windows.Data.Binding("CustomItems[key]"), ItemsSource = new[] { "1", "2" } };
            var grid = new DataGrid { AutoGenerateColumns = false, FontSize = fontSize, ItemsSource = new[] { row }, Columns = { standard } };
            DataGridEx.SetExtColumnInsertIndex(grid, 1);
            DataGridEx.SetExtColumns(grid, [new ExtensionColumnInfo { UniqueKey = "key", Type = ColumnType.comboBox, Options = [new ComboBoxOption { Value = "1", Label = "Ag" }] }]);
            Ui.Show(grid);
            double height = Ui.Find<DataGridRow>(grid).First().ActualHeight;
            foreach (var column in grid.Columns)
            {
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Assert.True(grid.BeginEdit());
                Ui.Idle(grid);
                Assert.Equal(height, Ui.Find<DataGridRow>(grid).First().ActualHeight);
                var combo = (ComboBox)Ui.Find<DataGridCell>(grid).Single(cell => cell.IsEditing).Content;
                var text = Ui.Find<TextBlock>(combo).First();
                double top = text.TranslatePoint(new Point(), combo).Y;
                Assert.True(top >= 0 && top + text.ActualHeight <= combo.ActualHeight, $"{top}+{text.ActualHeight} in {combo.ActualHeight}");
                grid.CommitEdit(DataGridEditingUnit.Row, true);
            }
        });

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EditOnEnter_ControlsWorkWithTheFirstClick(bool withOneClickBehavior) => Ui.Run(() =>
        {
            int clicks = 0;
            var rows = new[] { new ExtensionRow(), new ExtensionRow() };
            foreach (var row in rows)
            {
                row.CustomItems.Add("check", false);
                row.CustomItems.Add("date", DateTime.Today);
                row.CustomItems.Add("button", "");
            }
            var standard = new DataGridCheckBoxColumn { Binding = new System.Windows.Data.Binding("CustomItems[check]") };
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = rows, Columns = { standard } };
            DataGridEx.SetExtColumnInsertIndex(grid, 1);
            DataGridEx.SetExtColumns(grid,
            [
                new ExtensionColumnInfo { UniqueKey = "check", Type = ColumnType.checkBox },
                new ExtensionColumnInfo { UniqueKey = "date", Type = ColumnType.date },
                new ExtensionColumnInfo { UniqueKey = "button", HeaderText = "Run", Type = ColumnType.button, Command = new RelayCommand(() => clicks++) },
            ]);
            DataGridEx.SetIsEditOnEnter(grid, true);
            if (withOneClickBehavior) Microsoft.Xaml.Behaviors.Interaction.GetBehaviors(grid).Add(new DataGridCheckBoxOneClickBehavior());
            Ui.Show(grid);
            DataGridCell Cell(int row, int column) => Ui.Find<DataGridCell>(Ui.Find<DataGridRow>(grid).ElementAt(row)).ElementAt(column);

            for (int row = 0; row < rows.Length; row++)
            {
                foreach (int column in new[] { 0, 1 })
                {
                    bool before = Ui.Find<CheckBox>(Cell(row, column)).Single().IsChecked == true;
                    foreach (bool expected in new[] { !before, before, !before })
                    {
                        Ui.Click(Ui.Find<CheckBox>(Cell(row, column)).Single());
                        Assert.Equal(expected, Ui.Find<CheckBox>(Cell(row, column)).Single().IsChecked);
                    }
                }

                Ui.Click(Ui.Find<FrameworkElement>(Cell(row, 2)).First(DataGridEx.GetIsCellButton));
                var date = Ui.Find<DatePicker>(Cell(row, 2)).Single();
                Assert.True(date.IsDropDownOpen);
                date.IsDropDownOpen = false;
                Ui.Idle(grid);

                Ui.Click(Ui.Find<Button>(Cell(row, 3)).Single());
                Assert.Equal(row + 1, clicks);
            }
        });

        [Fact]
        public void EditOnEnter_TabStopsOncePerCellInBothDirections() => Ui.Run(() =>
        {
            var row = new ExtensionRow();
            row.CustomItems.Add("text", "a");
            row.CustomItems.Add("button", "");
            row.CustomItems.Add("date", DateTime.Today);
            row.CustomItems.Add("check", false);
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = new[] { row } };
            DataGridEx.SetExtColumnInsertIndex(grid, 0);
            DataGridEx.SetExtColumns(grid,
            [
                new ExtensionColumnInfo { UniqueKey = "text", Type = ColumnType.text },
                new ExtensionColumnInfo { UniqueKey = "button", HeaderText = "Run", Type = ColumnType.button },
                new ExtensionColumnInfo { UniqueKey = "date", Type = ColumnType.date },
                new ExtensionColumnInfo { UniqueKey = "check", Type = ColumnType.checkBox },
            ]);
            DataGridEx.SetIsEditOnEnter(grid, true);
            Ui.Show(grid, 600);
            Ui.Find<DataGridCell>(grid).First().Focus();
            Ui.Idle(grid);

            Type[] stops = [typeof(Button), typeof(DatePickerTextBox), typeof(CheckBox), typeof(DatePickerTextBox), typeof(Button), typeof(TextBox)];
            if (Keyboard.FocusedElement is DataGridCell) Ui.Tab(false); // the first focus stays on the cell
            for (int i = 0; i < stops.Length; i++)
            {
                Ui.Tab(isBackward: i >= 3);
                Assert.IsType(stops[i], Keyboard.FocusedElement);
            }
        });

        [Fact]
        public void EditingCell_KeepsTheTextWhereItWas() => Ui.Run(() =>
        {
            var row = new ExtensionRow();
            row.CustomItems.Add("key", "1");
            var grid = new DataGrid
            {
                AutoGenerateColumns = false, ItemsSource = new[] { row },
                Columns = { new DataGridComboBoxColumn { SelectedItemBinding = new System.Windows.Data.Binding("CustomItems[key]"), ItemsSource = new[] { "1", "2" }, Width = 100 } },
            };
            DataGridEx.SetExtColumnInsertIndex(grid, 1);
            DataGridEx.SetExtColumns(grid,
            [
                new ExtensionColumnInfo { UniqueKey = "key", Type = ColumnType.comboBox, Width = "100", Options = [new ComboBoxOption { Value = "1", Label = "Ag" }] },
                new ExtensionColumnInfo { UniqueKey = "key", Type = ColumnType.numeric, Width = "100" },
                new ExtensionColumnInfo { UniqueKey = "key", Type = ColumnType.text, Width = "100" },
            ]);
            Ui.Show(grid, 600);
            foreach (var column in grid.Columns)
            {
                var cell = Ui.Find<DataGridCell>(grid).Single(c => c.Column == column);
                var before = TextPosition(cell);
                if (column is DataGridComboBoxColumn)
                    Assert.Equal(TextPosition(Ui.Find<DataGridCell>(grid).Last()).X, before.X, 0.1); // the same as in the text column
                grid.CurrentCell = new DataGridCellInfo(row, column);
                Assert.True(grid.BeginEdit());
                Ui.Idle(grid);
                var moved = TextPosition(cell) - before;
                Assert.True(moved.Length < 0.6, $"{column.GetType().Name}: {moved}");
                grid.CommitEdit(DataGridEditingUnit.Row, true);
            }

            // 左揃えは文字の左端、右揃えは右端で比べる
            static Point TextPosition(DataGridCell cell)
            {
                if (cell.Content is TextBox box)
                    return box.TranslatePoint(box.GetRectFromCharacterIndex(box.TextAlignment == TextAlignment.Right ? box.Text.Length : 0).TopLeft, cell);
                var text = cell.Content as TextBlock ?? Ui.Find<TextBlock>(cell).First();
                return text.TranslatePoint(new Point(text.TextAlignment == TextAlignment.Right ? text.ActualWidth : 0, 0), cell);
            }
        });

        [Fact]
        public void InputControls_StartTheirTextAtTheSamePlace() => Ui.Run(() =>
        {
            static Control[] Create() =>
            [
                new ComboBox { ItemsSource = new[] { "1" }, SelectedIndex = 0 }, new ComboBox { IsEditable = true, Text = "1" },
                new SearchComboBox { ItemsSource = new[] { "1" }, SelectedItem = "1" }, new DatePicker { SelectedDate = DateTime.Today },
                new DatePicker(), new TimePickerEditBox { TimeValue = TimeSpan.Zero }, new MultiDatePicker(),
            ];
            var inForm = Create();
            var inCell = Create();
            var panel = new StackPanel();
            foreach (var control in inForm) panel.Children.Add(control);
            foreach (var control in inCell)
            {
                control.BorderThickness = new Thickness(0); // as in a cell
                panel.Children.Add(control);
            }
            Ui.Show(panel, height: 600);
            foreach (var control in inForm) Assert.Equal(7, TextLeft(control), 0.1);
            // セルの枠 1.5 と合わせて 3.5 になり、文字の列と揃う
            foreach (var control in inCell) Assert.Equal(2, TextLeft(control), 0.1);

            static double TextLeft(Control control)
            {
                if (Ui.Find<TextBox>(control).FirstOrDefault(b => b.IsVisible && b.Text != "") is { } box)
                    return box.TranslatePoint(box.GetRectFromCharacterIndex(0).TopLeft, control).X;
                return Ui.Find<TextBlock>(control).First(t => t.IsVisible && t.Text != "").TranslatePoint(new Point(), control).X;
            }
        });

        [Theory]
        [InlineData(10)]
        [InlineData(12)]
        [InlineData(18)]
        public void Row_IsAsHighAsItsTextWhateverTheColumn(double fontSize) => Ui.Run(() =>
        {
            var textOnly = RowHeight(null);
            foreach (var type in Enum.GetValues<ColumnType>())
                AssertSame(type.ToString(), RowHeight(null, type));
            foreach (var type in new[] { typeof(DatePicker), typeof(TimePickerEditBox), typeof(TimePicker), typeof(NumericUpDown), typeof(SearchComboBox), typeof(ComboBox), typeof(MultiDatePicker) })
            {
                var factory = new FrameworkElementFactory(type);
                factory.SetValue(Control.BorderThicknessProperty, new Thickness(0));
                if (type == typeof(TimePickerEditBox)) factory.SetValue(TimePickerEditBox.TimeValueProperty, TimeSpan.Zero);
                AssertSame(type.Name, RowHeight(new DataGridTemplateColumn { CellTemplate = new DataTemplate { VisualTree = factory } }));
            }

            void AssertSame(string name, double height) => Assert.True(Math.Abs(textOnly - height) < 0.1, $"{name}: {height} (text only: {textOnly})");

            double RowHeight(DataGridColumn? column, ColumnType? type = null)
            {
                var row = new ExtensionRow();
                row.CustomItems.Add("k", type switch { ColumnType.checkBox => false, ColumnType.numeric => 1m, ColumnType.date => DateTime.Today, ColumnType.time => TimeSpan.Zero, _ => "1" });
                var grid = new DataGrid { ItemsSource = new[] { row }, AutoGenerateColumns = false, FontSize = fontSize };
                grid.Columns.Add(new DataGridTextColumn { Header = "a", Binding = new Binding("CustomItems[k]") });
                if (column != null) grid.Columns.Add(column);
                DataGridEx.SetExtColumnInsertIndex(grid, 1);
                if (type is { } extension)
                    DataGridEx.SetExtColumns(grid, [new ExtensionColumnInfo { UniqueKey = "k", HeaderText = "b", Type = extension, Options = [new() { Value = "1", Label = "1" }] }]);
                Ui.Show(grid);
                return Ui.Find<DataGridRow>(grid).First().ActualHeight;
            }
        });

        [Fact]
        public void InputLimit_FollowsTheFormatWhileFocused() => Ui.Run(() =>
        {
            var box = new TextBox();
            TextBoxBehaviors.SetEnableTextInputLimit(box, true);
            Ui.Show(box);
            Keyboard.Focus(box);
            Assert.True(InputMethod.GetIsInputMethodEnabled(box));
            TextBoxInput.SetFormatType(box, InputFormatType.Integer);
            Assert.False(InputMethod.GetIsInputMethodEnabled(box));
            TextBoxInput.SetFormatType(box, InputFormatType.None);
            Assert.True(InputMethod.GetIsInputMethodEnabled(box));
        });

        [Fact]
        public void InputLimit_TurnsTheImeOnOnlyWhereJapaneseIsRequired() => Ui.Run(() =>
        {
            var box = new TextBox();
            var other = new TextBox();
            TextBoxInput.SetAllowedCharTypes(box, AllowedCharTypes.Hiragana | AllowedCharTypes.Digit);
            TextBoxBehaviors.SetEnableTextInputLimit(box, true);
            Ui.Show(new StackPanel { Children = { box, other } });
            Keyboard.Focus(other);
            InputMethod.Current.ImeState = InputMethodState.On;
            if (InputMethod.Current.ImeState != InputMethodState.On) return; // no IME on this computer
            InputMethod.Current.ImeState = InputMethodState.Off;

            Keyboard.Focus(box);
            Assert.Equal(InputMethodState.On, InputMethod.Current.ImeState);
            Assert.True(InputMethod.Current.ImeConversionMode.HasFlag(ImeConversionModeValues.Native | ImeConversionModeValues.FullShape));
            TextBoxInput.SetAllowedCharTypes(box, AllowedCharTypes.Hiragana | AllowedCharTypes.AlphaNumeric);
            Assert.Equal(InputMethodState.Off, InputMethod.Current.ImeState);
            TextBoxInput.SetAllowedCharTypes(box, AllowedCharTypes.Katakana);
            Assert.Equal(InputMethodState.On, InputMethod.Current.ImeState);
            Assert.True(InputMethod.Current.ImeConversionMode.HasFlag(ImeConversionModeValues.Katakana));
            Keyboard.Focus(other);
            Assert.Equal(InputMethodState.Off, InputMethod.Current.ImeState);
        });

        private sealed class ExtensionRow
        {
            public ObservableDictionary<string, object> CustomItems { get; } = new();
        }

        [Fact]
        public void TabControl_StretchesTheContent() => Ui.Run(() =>
        {
            var content = new Grid();
            var tabs = new TabControl { Items = { new TabItem { Header = "a", Content = content } } };
            Ui.Show(tabs);
            Assert.True(content.ActualWidth > tabs.ActualWidth - 20, $"{content.ActualWidth}");
            Assert.True(content.ActualHeight > tabs.ActualHeight - 60, $"{content.ActualHeight}");
        });

        [Fact]
        public void BusyOverlay_CoversOnlyLongWork() => Ui.Run(() =>
        {
            var box = new TextBox();
            var busy = new BusyOverlay { Content = box, Delay = TimeSpan.FromMilliseconds(100) };
            var window = Ui.Show(busy);
            busy.IsBusy = true;
            Assert.False(busy.IsOverlayVisible);
            Assert.True(WaitFor(window, () => busy.IsOverlayVisible));
            Assert.False(box.IsEnabled);
            busy.IsBusy = false;
            Assert.True(WaitFor(window, () => !busy.IsOverlayVisible));
            Assert.True(box.IsEnabled);
        });

        private static bool WaitFor(Window window, Func<bool> condition)
        {
            for (var end = DateTime.UtcNow.AddSeconds(5); DateTime.UtcNow < end; Thread.Sleep(10))
            {
                Ui.Idle(window);
                if (condition()) return true;
            }
            return condition();
        }
    }
}
