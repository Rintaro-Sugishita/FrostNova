using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FrostNova.Core.Wpf.Behaviors;
using Microsoft.Xaml.Behaviors;

namespace FrostNova.Core.WpfTest
{
    public class ClipboardTableTests
    {
        [Theory]
        [InlineData("a\tb\r\nc\td\r\n", "a|b/c|d")]
        [InlineData("\ta\r\n", "|a")]                       // empty first cell
        [InlineData("a\t\t\r\n", "a||")]                    // empty last cells
        [InlineData("a\r\n\r\nb\r\n", "a//b")]              // empty row in the middle
        [InlineData("a\r\n\r\n", "a/")]                     // empty row at the end
        [InlineData("a", "a")]
        [InlineData(" a \tb", " a |b")]
        [InlineData("\"x\ny\"\tb\r\n", "x\ny|b")]           // line break inside a cell
        [InlineData("\"say \"\"hi\"\"\n!\"\tb", "say \"hi\"\n!|b")]
        [InlineData("\"quoted\"\tb", "\"quoted\"|b")]       // typed quotes
        [InlineData("\"open\tb", "\"open|b")]
        public void Parse_KeepsEveryValueInItsPlace(string text, string expected)
            => Assert.Equal(expected, string.Join("/", ClipboardTable.Parse(text).Select(x => string.Join("|", x))));

        public class Item
        {
            public string? A { get; set; }
            public string? B { get; set; }
            public string? C { get; set; }
            public override string ToString() => $"{A}|{B}|{C}";
        }

        private static (DataGrid Grid, DataGridTablePasteBehavior Behavior, ObservableCollection<Item> Items) Make(int rows)
        {
            var items = new ObservableCollection<Item>(Enumerable.Range(0, rows).Select(i => new Item { A = "a" + i, B = "b" + i, C = "c" + i }));
            var grid = new DataGrid
            {
                AutoGenerateColumns = false, CanUserAddRows = false, SelectionUnit = DataGridSelectionUnit.Cell, ItemsSource = items,
            };
            foreach (var name in new[] { "A", "B", "C" })
                grid.Columns.Add(new DataGridTextColumn { Header = name, Binding = new Binding(name), Width = 60 });
            var behavior = new DataGridTablePasteBehavior();
            Interaction.GetBehaviors(grid).Add(behavior);
            Ui.Show(grid);
            return (grid, behavior, items);
        }

        private static void Select(DataGrid grid, params (int Row, int Column)[] cells)
        {
            foreach (var (row, column) in cells)
                grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[row], grid.Columns[column]));
        }

        [Fact]
        public void Paste_StartsAtTheUpperLeftOfTheSelection() => Ui.Run(() =>
        {
            var (grid, behavior, items) = Make(4);
            Select(grid, (2, 2), (2, 1), (1, 2), (1, 1)); // selected from the lower right
            behavior.Paste("1\t2\r\n3\t4\r\n");
            Assert.Equal(["a0|b0|c0", "a1|1|2", "a2|3|4", "a3|b3|c3"], items.Select(x => x.ToString()));
        });

        [Fact]
        public void Paste_FollowsTheShownColumns() => Ui.Run(() =>
        {
            var (grid, behavior, items) = Make(1);
            grid.Columns[2].DisplayIndex = 0;                     // C, A, B
            grid.Columns[0].Visibility = Visibility.Collapsed;    // C, B
            Ui.Idle(grid);
            Select(grid, (0, 2));
            behavior.Paste("1\t2");
            Assert.Equal("a0|2|1", items[0].ToString());
        });

        [Fact]
        public void Paste_KeepsEmptyCellsAndRows() => Ui.Run(() =>
        {
            var (grid, behavior, items) = Make(3);
            Select(grid, (0, 0));
            behavior.Paste("\t1\r\n\r\n\t2\r\n");
            Assert.Equal(["|1|c0", "|b1|c1", "|2|c2"], items.Select(x => x.ToString()));
        });

        [Fact]
        public void Paste_AsksForTheMissingRows() => Ui.Run(() =>
        {
            var (grid, behavior, items) = Make(2);
            behavior.NewItemNeededWhenPaste = new Command(count => { for (int i = 0; i < count; i++) items.Add(new Item()); });
            Select(grid, (1, 0));
            behavior.Paste("1\r\n2\r\n3\r\n");
            Assert.Equal(["a0|b0|c0", "1|b1|c1", "2||", "3||"], items.Select(x => x.ToString()));
        });

        private sealed class Command(Action<int> execute) : System.Windows.Input.ICommand
        {
            public event EventHandler? CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object? parameter) => true;
            public void Execute(object? parameter) => execute((int)parameter!);
        }
    }
}
