namespace FrostNova.Core.ExcelWork
{
    /// <summary>
    /// A practical subset of preset auto-shapes supported by the NPOI backend.
    /// (The EPPlus backend exposed the full eShapeStyle set; NPOI maps these to OOXML preset geometries.)
    /// </summary>
    public enum ShapeStyle
    {
        Rectangle,
        RoundRectangle,
        Ellipse,
        Triangle,
        RightTriangle,
        Diamond,
        Parallelogram,
        Trapezoid,
        Hexagon,
        Octagon,
        Plus,
        Pentagon,
        Chevron,
        Star5,
        RightArrow,
        LeftArrow,
        UpArrow,
        DownArrow,
        Heart,
        Cloud,
        Can,
        Cube,
    }

    /// <summary>Kinds of charts that can be created. The first four are supported by all backends.</summary>
    public enum ChartType
    {
        Line,
        Bar,
        Column,
        Scatter,
#if EXCELWORK_OPENXML
        Pie,
        Doughnut,
        Area,
        Radar,
        StackedColumn,
        StackedColumn100,
        StackedBar,
        StackedBar100,
        StackedArea,
        StackedArea100,
        StackedLine,
        Waterfall,
        Treemap,
#endif
    }
}
