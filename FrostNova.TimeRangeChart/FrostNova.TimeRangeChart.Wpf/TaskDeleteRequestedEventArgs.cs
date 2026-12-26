using System.Collections.Generic;
using System.Windows;
using FrostNova.TimeRangeChart.TimeRangeHelpers;

namespace FrostNova.TimeRangeChart.Wpf;

/// <summary>
/// Tells that the user pressed Delete on the selected tasks. The chart removes nothing by itself.
/// Set <see cref="RoutedEventArgs.Handled"/> after removing them, so that the key goes no further.
/// </summary>
public class TaskDeleteRequestedEventArgs : RoutedEventArgs
{
    internal TaskDeleteRequestedEventArgs(RoutedEvent routedEvent, IReadOnlyList<ITimeRangeRowIndex> tasks) : base(routedEvent)
    {
        Tasks = tasks;
    }

    /// <summary>The selected tasks.</summary>
    public IReadOnlyList<ITimeRangeRowIndex> Tasks { get; }
}
