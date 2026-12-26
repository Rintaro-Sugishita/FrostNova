using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace FrostNova.Core.WpfTest
{
    public class ListVirtualizationTests
    {
        [Fact]
        public void ListBox_CreatesOnlyTheItemsInView() => Ui.Run(() =>
        {
            var list = new ListBox { ItemsSource = Enumerable.Range(0, 2000).ToList() };
            var window = Ui.Show(list);
            int Created() => Enumerable.Range(0, 2000).Count(i => list.ItemContainerGenerator.ContainerFromIndex(i) != null);
            Assert.InRange(Created(), 1, 100);

            list.ScrollIntoView(1999);
            Ui.Idle(list);
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(1999));
            Assert.InRange(Created(), 1, 150);
            window.Close();
        });

        [Fact]
        public void ScrollBars_TakeNoFocus() => Ui.Run(() =>
        {
            var viewer = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Visible, VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
                Content = new Border { Width = 2000, Height = 2000 },
            };
            var window = Ui.Show(viewer);
            var buttons = Ui.Find<RepeatButton>(viewer).ToList();
            Assert.NotEmpty(buttons);
            Assert.All(buttons, b => Assert.False(b.Focusable));
            window.Close();
        });

        [Fact]
        public void TextBox_StillScrolls() => Ui.Run(() =>
        {
            var box = new TextBox
            {
                AcceptsReturn = true, Height = 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Text = string.Join("\n", Enumerable.Range(0, 60)),
            };
            var window = Ui.Show(box);
            box.ScrollToEnd();
            Ui.Idle(box);
            Assert.True(box.ExtentHeight > box.ViewportHeight);
            Assert.InRange(box.VerticalOffset, box.ExtentHeight - box.ViewportHeight - 1, box.ExtentHeight - box.ViewportHeight + 1);
            window.Close();
        });
    }
}
