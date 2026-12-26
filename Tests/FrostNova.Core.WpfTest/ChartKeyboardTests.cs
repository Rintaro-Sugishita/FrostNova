using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using FrostNova.TimeRangeChart;
using FrostNova.TimeRangeChart.Wpf;
using Chart = FrostNova.TimeRangeChart.Wpf.TimeRangeChart;

namespace FrostNova.Core.WpfTest
{
    public class ChartKeyboardTests
    {
        private static readonly DateTime Day = new(2026, 1, 5);
        private static DateTime At(double hour) => Day.AddHours(hour);

        private sealed class Item(DateTime start, DateTime end) : TimeRange(start, end)
        {
            private bool _isLocked;
            /// <summary>Fixed by the style only. The model itself allows everything.</summary>
            public bool IsLocked { get => _isLocked; set => SetProperty(ref _isLocked, value); }
        }

        private sealed class Row
        {
            public ObservableCollection<TimeRange> Tasks { get; } = [];
        }

        /// <summary>
        /// Rows: 0 = a (9-10), b (13-14) / 1 = empty / 2 = c (8-9), d (13:30-15) / 29 = far (20-21).
        /// </summary>
        private sealed class Fixture
        {
            public readonly Item A = new(At(9), At(10)), B = new(At(13), At(14)), C = new(At(8), At(9)),
                D = new(At(13.5), At(15)), Far = new(At(20), At(21));
            public readonly List<Row> Rows = Enumerable.Range(0, 30).Select(_ => new Row()).ToList();
            public readonly GridTimeRangeChart Grid;
            public readonly Chart Chart;
            public readonly List<string> Log = [];

            public Fixture(Style? style = null, bool fixedByModel = false)
            {
                if (fixedByModel) A.CanDrag = A.CanExpandSpan = false;
                foreach (var t in new[] { B, A }) Rows[0].Tasks.Add(t);
                foreach (var t in new[] { C, D }) Rows[2].Tasks.Add(t);
                Rows[29].Tasks.Add(Far);
                Grid = new GridTimeRangeChart
                {
                    StartTime = Day, EndTime = Day.AddDays(1), MinSpan = TimeSpan.FromMinutes(15), ChartHeight = 40,
                    ScaleIncrement = TimeSpan.FromHours(1), WidthPerRuledLine = 60, HeaderFormat = "HH:mm",
                    TasksSourcePath = nameof(Row.Tasks), ItemsSource = Rows,
                };
                if (style != null) Grid.TimeRangeStyle = style;
                Grid.TaskDragStart += (_, e) => Log.Add("start");
                Grid.TaskDragEnd += (_, e) => Log.Add("end");
                Grid.PreviewTaskDrop += (_, e) => Log.Add($"preview {e.OldRowIndex}>{e.NewRowIndex}");
                Grid.TaskDrop += (_, e) => Log.Add($"drop {e.OldRowIndex}>{e.NewRowIndex}");
                Ui.Show(Grid, 1000, 400);
                Chart = Ui.Find<Chart>(Grid).Single();
            }

            public bool Press(Key key, ModifierKeys modifiers = ModifierKeys.None)
            {
                bool handled = Chart.HandleKey(key, modifiers);
                Ui.Idle(Chart);
                return handled;
            }

            public TimeRange[] Selected => new[] { A, B, C, D, Far }.Where(t => t.IsSelected).ToArray();
        }

        private const ModifierKeys Ctrl = ModifierKeys.Control, Shift = ModifierKeys.Shift;

        [Fact]
        public void Arrows_SelectTheNeighbor() => Ui.Run(() =>
        {
            var f = new Fixture();
            Assert.True(f.Press(Key.Right));
            Assert.Equal([f.A], f.Selected);
            f.Press(Key.Right);
            Assert.Equal([f.B], f.Selected);
            f.Press(Key.Right);
            Assert.Equal([f.B], f.Selected); // the end of the row
            f.Press(Key.Down);
            Assert.Equal([f.D], f.Selected); // skips the empty row, takes the nearest time
            f.Press(Key.Left);
            Assert.Equal([f.C], f.Selected);
            f.Press(Key.Up);
            Assert.Equal([f.A], f.Selected);
            Assert.Empty(f.Log);
        });

        [Fact]
        public void Selecting_ScrollsToTheTask() => Ui.Run(() =>
        {
            var f = new Fixture();
            f.D.IsSelected = true;
            f.Press(Key.Down);
            Assert.Equal([f.Far], f.Selected);
            Assert.Contains(Ui.Find<TimeRangeControl>(f.Chart), c => c.DataContext == f.Far);
            var bar = Ui.Find<TimeRangeControl>(f.Chart).Single(c => c.DataContext == f.Far);
            var box = bar.TransformToAncestor(f.Chart).TransformBounds(new Rect(bar.RenderSize));
            Assert.InRange(box.Left, 0, f.Chart.ActualWidth - box.Width);
            Assert.InRange(box.Top, 0, f.Chart.ActualHeight - box.Height);
        });

        [Fact]
        public void CtrlArrows_MoveInTime() => Ui.Run(() =>
        {
            var f = new Fixture();
            f.A.IsSelected = true;
            f.Press(Key.Right, Ctrl);
            Assert.Equal((At(9.25), At(10.25)), (f.A.StartTime, f.A.EndTime));
            Assert.Equal(["start", "end"], f.Log);

            f.A.StartTime = Day.AddMinutes(9 * 60 + 7); // off the grid
            f.Press(Key.Left, Ctrl);
            Assert.Equal(At(9), f.A.StartTime);
        });

        [Fact]
        public void CtrlArrows_StopAtTheEdgesWithoutNotice() => Ui.Run(() =>
        {
            var f = new Fixture();
            f.A.StartTime = At(23); f.A.EndTime = At(24); f.A.IsSelected = true;
            Assert.True(f.Press(Key.Right, Ctrl));
            Assert.Equal((At(23), At(24)), (f.A.StartTime, f.A.EndTime));

            f.A.StartTime = At(-2); f.A.EndTime = At(1); // begins before the chart
            f.Press(Key.Left, Ctrl);
            Assert.Equal(At(-2), f.A.StartTime);
            Assert.Empty(f.Log);
        });

        [Fact]
        public void Move_TakesTheWholeSelectionButNotFixedTasks() => Ui.Run(() =>
        {
            var f = new Fixture();
            f.C.CanDrag = false;
            foreach (var t in new[] { f.A, f.B, f.C }) t.IsSelected = true;
            f.Press(Key.Right, Ctrl);
            Assert.Equal((At(9.25), At(13.25), At(8)), (f.A.StartTime, f.B.StartTime, f.C.StartTime));
            Assert.Equal(["start", "end"], f.Log);
        });

        private static Style FixedByStyle()
        {
            var trigger = new DataTrigger { Binding = new Binding(nameof(Item.IsLocked)), Value = true };
            trigger.Setters.Add(new Setter(TimeRangeControl.CanDragProperty, false));
            trigger.Setters.Add(new Setter(TimeRangeControl.CanExpandSpanProperty, false));
            var style = new Style(typeof(TimeRangeControl));
            style.Triggers.Add(trigger);
            return style;
        }

        private static TimeRangeControl Bar(Fixture f, TimeRange t) => Ui.Find<TimeRangeControl>(f.Chart).Single(c => c.DataContext == t);

        [Fact]
        public void TheStyle_CanFixTasks() => Ui.Run(() =>
        {
            var f = new Fixture(FixedByStyle());
            f.A.IsLocked = true;
            Ui.Idle(f.Chart);
            Assert.Equal((false, false), (Bar(f, f.A).CanDrag, Bar(f, f.A).CanExpandSpan));
            Assert.Equal((true, true), (Bar(f, f.C).CanDrag, Bar(f, f.C).CanExpandSpan));

            var before = (f.A.StartTime, f.A.EndTime);
            f.A.IsSelected = true;
            f.Press(Key.Right, Ctrl);
            f.Press(Key.Right, Shift);
            f.Press(Key.Left, Ctrl | Shift);
            f.Press(Key.Down, Ctrl);
            Assert.Equal(before, (f.A.StartTime, f.A.EndTime));
            Assert.Equal(0, f.A.RowIndex);
            Assert.Empty(f.Log);
        });

        [Fact]
        public void TheModel_CanFixTasksTheStyleAllows() => Ui.Run(() =>
        {
            var style = new Style(typeof(TimeRangeControl));
            style.Setters.Add(new Setter(TimeRangeControl.CanDragProperty, true));
            style.Setters.Add(new Setter(TimeRangeControl.CanExpandSpanProperty, true));
            var f = new Fixture(style, fixedByModel: true);
            Assert.Equal((false, false), (Bar(f, f.A).CanDrag, Bar(f, f.A).CanExpandSpan));
            Assert.True(Bar(f, f.C).CanDrag);
        });

        [Fact]
        public void TheStyle_FixesSelectedTasksOutsideTheViewToo() => Ui.Run(() =>
        {
            var f = new Fixture(FixedByStyle());
            f.Far.IsLocked = true;
            Ui.Idle(f.Chart);
            Assert.DoesNotContain(Ui.Find<TimeRangeControl>(f.Chart), c => c.DataContext == f.Far);
            int bars = Ui.Find<TimeRangeControl>(f.Chart).Count();
            var far = (f.Far.StartTime, f.Far.EndTime);

            f.A.IsSelected = f.Far.IsSelected = true;
            f.Press(Key.Right, Ctrl);
            Assert.Equal(At(9.25), f.A.StartTime);
            f.Press(Key.Right, Shift);
            Assert.Equal(far, (f.Far.StartTime, f.Far.EndTime));
            Assert.Equal(bars, Ui.Find<TimeRangeControl>(f.Chart).Count()); // nothing is left behind

            f.Far.IsLocked = false; // read again for each operation
            f.Press(Key.Right, Ctrl);
            Assert.Equal(At(20.25), f.Far.StartTime);
        });

        [Fact]
        public void ManyTasksOutsideTheView_FollowTheStyle() => Ui.Run(() =>
        {
            var f = new Fixture(FixedByStyle());
            var many = Enumerable.Range(0, 2000).Select(i => new Item(At(1), At(2)) { IsLocked = i % 2 == 0 }).ToList();
            foreach (var t in many) f.Rows[29].Tasks.Add(t);
            Ui.Idle(f.Chart);
            f.Press(Key.A, Ctrl);
            f.Press(Key.Right, Ctrl);
            Assert.All(many, t => Assert.Equal(t.IsLocked ? At(1) : At(1.25), t.StartTime));
        });

        [Fact]
        public void CancelingTheEnd_PutsEveryTaskBack() => Ui.Run(() =>
        {
            var f = new Fixture();
            f.Grid.TaskDragEnd += (_, e) => e.Cancel = true;
            f.A.IsSelected = f.B.IsSelected = true;
            f.Press(Key.Right, Ctrl);
            Assert.Equal((At(9), At(10), At(13), At(14)), (f.A.StartTime, f.A.EndTime, f.B.StartTime, f.B.EndTime));
        });

        [Fact]
        public void CancelingTheStart_ChangesNothing() => Ui.Run(() =>
        {
            var f = new Fixture();
            f.Grid.TaskDragStart += (_, e) => e.Cancel = true;
            f.A.IsSelected = true;
            f.Press(Key.Right, Ctrl);
            Assert.Equal(At(9), f.A.StartTime);
            Assert.Equal(["start"], f.Log);
        });

        [Fact]
        public void ShiftArrows_Resize() => Ui.Run(() =>
        {
            var f = new Fixture();
            f.A.IsSelected = true;
            f.Press(Key.Right, Shift);
            Assert.Equal((At(9), At(10.25)), (f.A.StartTime, f.A.EndTime));
            f.Press(Key.Left, Ctrl | Shift);
            Assert.Equal((At(8.75), At(10.25)), (f.A.StartTime, f.A.EndTime));
            Assert.Equal(TimeSpan.FromHours(1.5), f.A.ActualSpan);
            for (int i = 0; i < 10; i++) f.Press(Key.Left, Shift);
            Assert.Equal((At(8.75), At(9)), (f.A.StartTime, f.A.EndTime)); // the shortest span

            f.A.IsSelected = false; f.B.IsSelected = true; f.B.CanExpandSpan = false;
            f.Press(Key.Right, Shift);
            Assert.Equal(At(14), f.B.EndTime);
        });

        [Fact]
        public void CtrlDown_MovesToTheNextRow() => Ui.Run(() =>
        {
            var f = new Fixture();
            f.A.IsSelected = true;
            f.Press(Key.Down, Ctrl);
            Assert.Contains(f.A, f.Rows[1].Tasks);
            Assert.DoesNotContain(f.A, f.Rows[0].Tasks);
            Assert.Equal(["preview 0>1", "drop 0>1"], f.Log);
            Assert.Equal([f.A], f.Selected);

            f.Press(Key.Down, Ctrl);
            Assert.Equal([f.C, f.D, f.A], f.Rows[2].Tasks);

            f.Log.Clear();
            f.A.CanDragTasksBetweenRows = false;
            f.Press(Key.Up, Ctrl);
            Assert.Equal(2, f.A.RowIndex);
            Assert.Empty(f.Log);
        });

        [Fact]
        public void CancelingTheDrop_KeepsTheRow() => Ui.Run(() =>
        {
            var f = new Fixture();
            f.Grid.TaskDrop += (_, e) => e.Cancel = true;
            f.A.IsSelected = true;
            f.Press(Key.Down, Ctrl);
            Assert.Equal(0, f.A.RowIndex);
            Assert.Contains(f.A, f.Rows[0].Tasks);
        });

        [Fact]
        public void Delete_OnlyNotifies() => Ui.Run(() =>
        {
            var f = new Fixture();
            Assert.False(f.Press(Key.Delete)); // nothing is selected
            f.A.IsSelected = f.D.IsSelected = true;
            Assert.False(f.Press(Key.Delete)); // nobody handled it: the key goes on to the window
            Assert.Contains(f.A, f.Rows[0].Tasks);

            f.Grid.TaskDeleteRequested += (_, e) =>
            {
                foreach (var row in f.Rows)
                    foreach (TimeRange t in e.Tasks) row.Tasks.Remove(t);
                e.Handled = true;
            };
            Assert.True(f.Press(Key.Delete));
            Assert.Equal([f.B], f.Rows[0].Tasks);
            Assert.Equal([f.C], f.Rows[2].Tasks);
            Assert.DoesNotContain(Ui.Find<TimeRangeControl>(f.Chart), c => c.DataContext == f.A);
        });

        [Fact]
        public void SelectAllAndEscape() => Ui.Run(() =>
        {
            var f = new Fixture();
            Assert.True(f.Press(Key.A, Ctrl));
            Assert.Equal(5, f.Selected.Length);
            Assert.True(f.Press(Key.Escape));
            Assert.Empty(f.Selected);
            Assert.False(f.Press(Key.Escape)); // a dialog can still close
        });

        [Fact]
        public void KeyEvents_AreTakenOnlyFromTheChartItself() => Ui.Run(() =>
        {
            var f = new Fixture();
            var scroll = Ui.Find<ScrollViewer>(f.Chart).First();
            Assert.True(Send(scroll, Key.Right));
            Assert.Equal([f.A], f.Selected);

            f.Grid.AllowKeyboardOperation = false;
            Send(scroll, Key.Right);
            Assert.Equal([f.A], f.Selected);
            f.Grid.AllowKeyboardOperation = true;

            // An editor inside a bar keeps its keys.
            var box = new TextBox();
            Ui.Find<Canvas>(f.Chart).First().Children.Add(box);
            Ui.Idle(box);
            Assert.False(Send(box, Key.Right));
            Assert.Equal([f.A], f.Selected);
        });

        private static bool Send(UIElement target, Key key)
        {
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(e);
            return e.Handled;
        }
    }
}
