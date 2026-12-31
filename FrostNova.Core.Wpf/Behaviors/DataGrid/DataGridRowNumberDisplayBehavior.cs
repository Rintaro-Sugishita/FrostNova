using Microsoft.Xaml.Behaviors;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace FrostNova.Core.Wpf.Behaviors
{
    public class DataGridRowNumberDisplayBehavior : Behavior<DataGrid>
    {
        protected override void OnAttached()
        {
            base.OnAttached();
            AssociatedObject.LoadingRow += OnLoadingRow;
            AssociatedObject.ItemContainerGenerator.ItemsChanged += ItemContainerGenerator_ItemsChanged;
            // Rows that are already shown do not raise LoadingRow again.
            RefreshRowHeaders();
        }

        protected override void OnDetaching()
        {
            base.OnDetaching();
            AssociatedObject.LoadingRow -= OnLoadingRow;
            AssociatedObject.ItemContainerGenerator.ItemsChanged -= ItemContainerGenerator_ItemsChanged;
            foreach (var row in ShownRows())
                row.ClearValue(DataGridRow.HeaderProperty);
        }

        private void OnLoadingRow(object? sender, DataGridRowEventArgs e)
        {
            e.Row.Header = (e.Row.GetIndex() + 1).ToString();
        }

        private void ItemContainerGenerator_ItemsChanged(object sender, ItemsChangedEventArgs e)
        {
            RefreshRowHeaders();
        }

        private void RefreshRowHeaders()
        {
            foreach (var row in ShownRows())
                row.Header = (row.GetIndex() + 1).ToString();
        }

        private IEnumerable<DataGridRow> ShownRows()
            => AssociatedObject.Items.Cast<object>()
                .Select(item => AssociatedObject.ItemContainerGenerator.ContainerFromItem(item))
                .OfType<DataGridRow>();
    }
}
