using System.Windows;
using System.Windows.Media;

namespace FrostNova.TimeRangeChart.Wpf;

/// <summary>
/// Places ruled lines on whole device pixels, so that they stay equally thin and sharp at any scroll position and DPI.
/// The chart and its header use the same rounding, which keeps their lines continuous.
/// </summary>
internal readonly struct RuledLineSnap
{
    private readonly double _scale;
    private readonly int _pixels;

    public RuledLineSnap(double thickness, double pixelsPerDip)
    {
        _scale = pixelsPerDip > 0 ? pixelsPerDip : 1;
        _pixels = thickness > 0 ? Math.Max(1, (int)Math.Round(thickness * _scale)) : 0;
    }

    public Pen CreatePen(Brush? brush)
    {
        var pen = new Pen(brush, _pixels / _scale);
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    /// <summary>Center of a line whose near edge is at <paramref name="position"/>.</summary>
    /// <param name="position">Position in content coordinates.</param>
    /// <param name="offset">Scroll offset by which the content is shifted.</param>
    public double After(double position, double offset = 0)
        => (Math.Round((position - offset) * _scale) + _pixels / 2.0) / _scale + offset;

    /// <summary>Center of a line whose far edge is at <paramref name="position"/>.</summary>
    /// <inheritdoc cref="After"/>
    public double Before(double position, double offset = 0)
        => (Math.Round((position - offset) * _scale) - _pixels / 2.0) / _scale + offset;
}
