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
