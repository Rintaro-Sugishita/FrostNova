using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FrostNova.Core.Wpf.Behaviors;
using Microsoft.Xaml.Behaviors;

namespace FrostNova.Core.WpfTest
{
    public class BehaviorSwitchTests
    {
        public static TheoryData<string> SwitchProperties => new()
        {
            nameof(DataGridBehaviors.EnableCellClickProperty),
            nameof(DataGridBehaviors.EnableCheckBoxSwitchProperty),
            nameof(DataGridBehaviors.EnableCheckBoxOneClickProperty),
            nameof(DataGridBehaviors.EnableColumnSizeSavingProperty),
            nameof(DataGridBehaviors.EnableCurrentCellValueCopyProperty),
            nameof(DataGridBehaviors.EnableDragRowProperty),
            nameof(DataGridBehaviors.EnableRowNumberDisplayProperty),
            nameof(DataGridBehaviors.EnableTablePasteProperty),
            nameof(DataGridBehaviors.EnableIsSelectedProperty),
            nameof(DataGridBehaviors.DataGridColumnIsSelectProperty),
            nameof(DataGridBehaviors.DataGridHeaderClickSelectProperty),
            nameof(DataGridBehaviors.ColumnVisibilityMenuProperty),
        };

        [Theory]
        [MemberData(nameof(SwitchProperties))]
        public void DataGridBehavior_FollowsTheValue(string propertyName) => RunSta(() =>
        {
            var property = (DependencyProperty)typeof(DataGridBehaviors).GetField(propertyName)!.GetValue(null)!;
            var grid = new DataGrid();
            var behaviors = Interaction.GetBehaviors(grid);

            grid.SetValue(property, false);
            Assert.Empty(behaviors);

            grid.SetValue(property, true);
            Assert.Single(behaviors);

            grid.SetValue(property, false);
            Assert.Empty(behaviors);

            // Work queued while the behavior was attached must not wait for a window forever.
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        });

        [Fact]
        public void LineBreak_FollowsTheValue() => RunSta(() =>
        {
            var textBox = new TextBox();
            TextBoxBehaviors.SetEnableLineBreak(textBox, true);
            Assert.Single(Interaction.GetBehaviors(textBox));
            TextBoxBehaviors.SetEnableLineBreak(textBox, false);
            Assert.Empty(Interaction.GetBehaviors(textBox));
        });

        [Fact]
        public void RowNumbers_AppearAndDisappearOnShownRows() => RunSta(() =>
        {
            var grid = new DataGrid { ItemsSource = new[] { "a", "b" }, CanUserAddRows = false };
            var window = ShowOffScreen(grid);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(1);
            Assert.NotNull(row);

            DataGridBehaviors.SetEnableRowNumberDisplay(grid, true);
            Assert.Equal("2", row.Header);
            DataGridBehaviors.SetEnableRowNumberDisplay(grid, false);
            Assert.Null(row.Header);
            window.Close();
        });

        [Fact]
        public void ColumnSizes_AreSavedWhenTheWindowCloses() => RunSta(() =>
        {
            var folder = Directory.CreateTempSubdirectory("FrostNovaTest").FullName;
            try
            {
                // Attached before the grid has a window, as in XAML.
                var grid = new DataGrid();
                grid.BeginInit();
                grid.Columns.Add(new DataGridTextColumn { Header = "A", Width = 80 });
                Interaction.GetBehaviors(grid).Add(new DataGridColumnSizeSavingBehavior { SaveKey = "grid", SavePath = folder });
                grid.EndInit();

                ShowOffScreen(grid).Close();

                Assert.Single(Directory.GetFiles(folder, "grid.json", SearchOption.AllDirectories));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        });

        private static Window ShowOffScreen(UIElement content)
        {
            var window = new Window
            {
                Content = content, Width = 300, Height = 300, Left = -10000, Top = -10000,
                WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false,
            };
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return window;
        }

        /// <summary>Runs the test on an STA thread, as WPF requires, and fails when it does not end.</summary>
        private static void RunSta(Action test)
        {
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try { test(); }
                catch (Exception ex) { error = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "The UI thread is blocked.");
            if (error != null) throw new InvalidOperationException(error.Message, error);
        }
    }
}
