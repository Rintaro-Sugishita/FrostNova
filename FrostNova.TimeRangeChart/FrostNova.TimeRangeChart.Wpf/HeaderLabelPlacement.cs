namespace FrostNova.TimeRangeChart.Wpf;

/// <summary>
/// Where the labels of the time axis are placed.
/// </summary>
public enum HeaderLabelPlacement
{
    /// <summary>In the middle of each column. Suits labels that name the whole column, such as a date.</summary>
    Cell,

    /// <summary>On each ruled line, including the last one. Suits labels that name a moment, such as a time.</summary>
    Line,
}
