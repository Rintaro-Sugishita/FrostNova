using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FrostNova.Core.Wpf.Controls.Theming;

namespace FrostNova.Core.Wpf.Controls
{
    /// <summary>
    /// A row of choices of which one is selected, like "Day | Week | Month". Use it like a ListBox. Once an item is
    /// selected, the user can switch to another one but not clear the selection.
    /// </summary>
    public class SegmentedControl : ListBox
    {
        static SegmentedControl()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(SegmentedControl), new FrameworkPropertyMetadata(typeof(SegmentedControl)));
        }

        public SegmentedControl() => ControlTheme.Follow(this);

        protected override DependencyObject GetContainerForItemOverride() => new SegmentedItem();

        protected override bool IsItemItsOwnContainerOverride(object item) => item is SegmentedItem;

        protected override void OnKeyDown(KeyEventArgs e)
        {
            // Ctrl+Space で選択が外れるのを防ぐ
            if (e.Key == Key.Space && e.OriginalSource is SegmentedItem { IsSelected: true })
            {
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }
    }

    /// <summary>One choice of a <see cref="SegmentedControl"/>.</summary>
    public class SegmentedItem : ListBoxItem
    {
        static SegmentedItem()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(SegmentedItem), new FrameworkPropertyMetadata(typeof(SegmentedItem)));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            // Ctrl を押しながらのクリックで選択が外れるのを防ぐ
            if (IsSelected)
            {
                Focus();
                e.Handled = true;
                return;
            }
            base.OnMouseLeftButtonDown(e);
        }
    }
}
