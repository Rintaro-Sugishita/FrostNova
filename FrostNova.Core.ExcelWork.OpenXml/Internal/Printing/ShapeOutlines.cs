namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>The outlines of Excel's ready-made shapes.</summary>
    internal static class ShapeOutlines
    {
        /// <summary>The part of a shape its text is written in, as fractions of the size.</summary>
        public static (double left, double top, double right, double bottom) TextArea(string type, double w, double h)
        {
            double small = Math.Min(w, h), dx = w > 0 ? small / w : 0, dy = h > 0 ? small / h : 0;
            return type switch
            {
                "ellipse" or "wedgeEllipseCallout" or "flowChartConnector" => (0.146, 0.146, 0.854, 0.854),
                "diamond" or "flowChartDecision" => (0.25, 0.25, 0.75, 0.75),
                "triangle" => (0.25, 0.5, 0.75, 1),
                "rtTriangle" => (0.083, 0.583, 0.583, 0.917),
                "roundRect" => (0.049 * dx, 0.049 * dy, 1 - 0.049 * dx, 1 - 0.049 * dy),
                "wedgeRoundRectCallout" => (0.049 * dx, 0.049 * dy, 1 - 0.049 * dx, 1 - 0.049 * dy),
                "octagon" => (0.146 * dx, 0.146 * dy, 1 - 0.146 * dx, 1 - 0.146 * dy),
                "hexagon" => (0.144, 0.144, 0.856, 0.856),
                "star5" => (0.309, 0.382, 0.691, 0.764),
                "rightArrow" => (0, 0.25, 1 - 0.25 * dx, 0.75), "leftArrow" => (0.25 * dx, 0.25, 1, 0.75),
                "downArrow" => (0.25, 0, 0.75, 1 - 0.25 * dy), "upArrow" => (0.25, 0.25 * dy, 0.75, 1),
                "can" => (0, 0.25 * dy, 1, 1 - 0.125 * dy),
                "cube" => (0, 0.25 * dy, 1 - 0.25 * dx, 1),
                "heart" => (0.167, 0.25, 0.833, 0.667), "cloud" => (0.138, 0.151, 0.791, 0.803),
                "lightningBolt" => (0.405, 0.383, 0.596, 0.596),
                "flowChartTerminator" => (0.047, 0.146, 0.953, 0.854),
                "homePlate" => (0, 0, 1 - 0.25 * dx, 1), "chevron" => (0.5 * dx, 0, 1 - 0.5 * dx, 1),
                "parallelogram" => (0.2, 0.2, 0.8, 0.8), "trapezoid" => (0.167 * dx, 0.167 * dy, 1 - 0.167 * dx, 1),
                "leftBracket" => (0.293, 0, 1, 1), "rightBracket" => (0, 0, 0.707, 1), "leftBrace" => (0.646, 0, 1, 1), "rightBrace" => (0, 0, 0.354, 1),
                "rightArrowCallout" => (0, 0, 0.65, 1), "leftArrowCallout" => (0.35, 0, 1, 1), "downArrowCallout" => (0, 0, 1, 0.65), "upArrowCallout" => (0, 0.35, 1, 1),
                _ => (0, 0, 1, 1),
            };
        }

        /// <summary>The outline to fill, followed by further lines; null for a shape that is not known.</summary>
        public static List<Outline>? Of(string type, double x, double y, double w, double h, Func<string, double, double> adjust)
        {
            double r = x + w, b = y + h, cx = x + w / 2, cy = y + h / 2, small = Math.Min(w, h);
            List<Outline> Polygon(params (double, double)[] points) => [Outline.Polygon(points)];
            switch (type)
            {
                case "rect" or "flowChartProcess" or "textBox": return [Outline.Rectangle(x, y, w, h)];
                case "roundRect" or "flowChartAlternateProcess":
                {
                    double c = small * Math.Clamp(adjust("adj", 0.16667), 0, 0.5);
                    return [Outline.RoundRectangle(x, y, w, h, c, c)];
                }
                case "flowChartTerminator": return [Outline.RoundRectangle(x, y, w, h, w * 0.1609, h / 2)];
                case "lightningBolt":
                    return Polygon(new (double x, double y)[] { (8472, 0), (12860, 6080), (11050, 6797), (16577, 12007), (14767, 12877), (21600, 21600), (10012, 14915), (12222, 13987), (5022, 9705), (7602, 8382), (0, 3890) }.Select(p => (x + w * p.x / 21600, y + h * p.y / 21600)).ToArray());
                case "rightArrowCallout" or "leftArrowCallout" or "downArrowCallout" or "upArrowCallout":
                {
                    // The box and the arrow, along the direction of the arrow and across it.
                    bool isAcross = type is "rightArrowCallout" or "leftArrowCallout", isBack = type is "leftArrowCallout" or "upArrowCallout";
                    double length = isAcross ? w : h, breadth = isAcross ? h : w, shaft = small * adjust("adj1", 0.25) / 2, head = small * adjust("adj2", 0.25), tip = small * adjust("adj3", 0.25), box = length * adjust("adj4", 0.64977), mid = breadth / 2;
                    (double, double) At(double along, double across)
                    {
                        if (isBack) along = length - along;
                        return isAcross ? (x + along, y + across) : (x + across, y + along);
                    }
                    return Polygon(At(0, 0), At(box, 0), At(box, mid - shaft), At(length - tip, mid - shaft), At(length - tip, mid - head), At(length, mid), At(length - tip, mid + head), At(length - tip, mid + shaft), At(box, mid + shaft), At(box, breadth), At(0, breadth));
                }
                case "ellipse" or "flowChartConnector": return [Outline.Ellipse(x, y, w, h)];
                case "triangle" or "flowChartExtract": return Polygon((x + w * adjust("adj", 0.5), y), (r, b), (x, b));
                case "flowChartMerge": return Polygon((x, y), (r, y), (cx, b));
                case "rtTriangle": return Polygon((x, y), (r, b), (x, b));
                case "diamond" or "flowChartDecision": return Polygon((cx, y), (r, cy), (cx, b), (x, cy));
                case "parallelogram" or "flowChartInputOutput":
                {
                    double s = type == "parallelogram" ? small * adjust("adj", 0.25) : w / 5;
                    return Polygon((x + s, y), (r, y), (r - s, b), (x, b));
                }
                case "trapezoid": { double s = small * adjust("adj", 0.25); return Polygon((x + s, y), (r - s, y), (r, b), (x, b)); }
                case "hexagon": { double s = small * adjust("adj", 0.25); return Polygon((x + s, y), (r - s, y), (r, cy), (r - s, b), (x + s, b), (x, cy)); }
                case "octagon": { double s = small * adjust("adj", 0.29289); return Polygon((x + s, y), (r - s, y), (r, y + s), (r, b - s), (r - s, b), (x + s, b), (x, b - s), (x, y + s)); }
                case "pentagon": return Polygon((cx, y), (r, y + h * 0.382), (x + w * 0.809, b), (x + w * 0.191, b), (x, y + h * 0.382));
                case "plus" or "mathPlus": { double s = small * adjust("adj", 0.25); return Polygon((x + s, y), (r - s, y), (r - s, y + s), (r, y + s), (r, b - s), (r - s, b - s), (r - s, b), (x + s, b), (x + s, b - s), (x, b - s), (x, y + s), (x + s, y + s)); }
                case "homePlate" or "flowChartOffpageConnector" when type == "homePlate": { double s = small * adjust("adj", 0.5); return Polygon((x, y), (r - s, y), (r, cy), (r - s, b), (x, b)); }
                case "chevron": { double s = small * adjust("adj", 0.5); return Polygon((x, y), (r - s, y), (r, cy), (r - s, b), (x, b), (x + s, cy)); }
                case "star5" or "star4" or "star6" or "star8":
                {
                    int points = type[4] - '0';
                    double inner = type switch { "star4" => 0.38, "star5" => 0.382, "star6" => 0.577, _ => 0.75 };
                    // The five points touch the frame only after stretching.
                    double sx = points == 5 ? 1.0515 : 1, sy = points == 5 ? 1.1056 : 1, my = points == 5 ? y + h * 0.5528 : cy;
                    return [Outline.Polygon(Enumerable.Range(0, points * 2).Select(i =>
                    {
                        double a = Math.PI * i / points - Math.PI / 2, d = i % 2 == 0 ? 1 : inner;
                        return (cx + w / 2 * sx * d * Math.Cos(a), my + h / 2 * sy * d * Math.Sin(a));
                    }).ToArray())];
                }
                case "rightArrow" or "leftArrow":
                {
                    double t = h * (1 - adjust("adj1", 0.5)) / 2, s = small * adjust("adj2", 0.5);
                    return type == "rightArrow" ? Polygon((x, y + t), (r - s, y + t), (r - s, y), (r, cy), (r - s, b), (r - s, b - t), (x, b - t))
                        : Polygon((r, y + t), (x + s, y + t), (x + s, y), (x, cy), (x + s, b), (x + s, b - t), (r, b - t));
                }
                case "upArrow" or "downArrow":
                {
                    double t = w * (1 - adjust("adj1", 0.5)) / 2, s = small * adjust("adj2", 0.5);
                    return type == "downArrow" ? Polygon((x + t, y), (r - t, y), (r - t, b - s), (r, b - s), (cx, b), (x, b - s), (x + t, b - s))
                        : Polygon((x + t, b), (r - t, b), (r - t, y + s), (r, y + s), (cx, y), (x, y + s), (x + t, y + s));
                }
                case "leftRightArrow":
                {
                    double t = h * (1 - adjust("adj1", 0.5)) / 2, s = small * adjust("adj2", 0.5);
                    return Polygon((x, cy), (x + s, y), (x + s, y + t), (r - s, y + t), (r - s, y), (r, cy), (r - s, b), (r - s, b - t), (x + s, b - t), (x + s, b));
                }
                case "heart":
                    return [new Outline().Move(cx, y + h * 0.25).Curve(x + w * 0.7083, y - h * 0.3333, x + w * 1.5208, y + h * 0.25, cx, b).Curve(x - w * 0.5208, y + h * 0.25, x + w * 0.2917, y - h * 0.3333, cx, y + h * 0.25).Close()];
                case "cloud":
                {
                    var cloud = new Outline().Move(x + w * 0.09, y + h * 0.33);
                    foreach (var (x1, y1, x2, y2, px, py) in new[]
                    {
                        (0.07, 0.05, 0.27, 0.03, 0.33, 0.11), (0.38, 0.0, 0.5, 0.0, 0.52, 0.07), (0.57, -0.02, 0.67, -0.02, 0.7, 0.05), (0.78, -0.04, 0.9, 0.0, 0.89, 0.13),
                        (0.98, 0.18, 1.0, 0.28, 0.97, 0.35), (1.03, 0.5, 0.98, 0.68, 0.86, 0.7), (0.86, 0.86, 0.75, 0.9, 0.67, 0.85), (0.62, 1.0, 0.45, 1.03, 0.38, 0.9),
                        (0.28, 0.98, 0.16, 0.94, 0.13, 0.81), (0.04, 0.82, 0.0, 0.7, 0.05, 0.59), (-0.02, 0.52, 0.0, 0.35, 0.09, 0.33),
                    }) cloud.Curve(x + w * x1, y + h * y1, x + w * x2, y + h * y2, x + w * px, y + h * py);
                    return [cloud.Close()];
                }
                case "can" or "flowChartMagneticDisk":
                {
                    double e = type == "can" ? small * adjust("adj", 0.25) / 2 : h / 6;
                    return [new Outline().Move(x, y + e).Arc(cx, y + e, w / 2, e, 180, 180).Line(r, b - e).Arc(cx, b - e, w / 2, e, 0, 180).Close(), Outline.Ellipse(x, y, w, 2 * e)];
                }
                case "cube":
                {
                    double s = small * adjust("adj", 0.25);
                    return [Outline.Polygon((x, y + s), (x + s, y), (r, y), (r, b - s), (r - s, b), (x, b)), new Outline().Move(x, y + s).Line(r - s, y + s).Line(r - s, b), new Outline().Move(r - s, y + s).Line(r, y)];
                }
                case "donut": case "noSmoking":
                {
                    double d = small * adjust("adj", type == "donut" ? 0.25 : 0.1875);
                    var ring = Outline.Ellipse(x, y, w, h);
                    var hole = Outline.Ellipse(x + d, y + d, w - 2 * d, h - 2 * d);
                    // The hole runs the other way around, so that it stays empty.
                    ring.Move(r - d, cy).Arc(cx, cy, w / 2 - d, h / 2 - d, 0, -360).Close();
                    return type == "donut" ? [ring] : [ring, new Outline().Move(cx - (w / 2 - d) * 0.7071, cy - (h / 2 - d) * 0.7071).Line(cx + (w / 2 - d) * 0.7071, cy + (h / 2 - d) * 0.7071)];
                }
                case "wedgeRectCallout" or "wedgeRoundRectCallout" or "wedgeEllipseCallout":
                {
                    double px = cx + w * adjust("adj1", -0.20833), py = cy + h * adjust("adj2", 0.625);
                    var body = type == "wedgeRectCallout" ? Outline.Rectangle(x, y, w, h) : type == "wedgeRoundRectCallout" ? Outline.RoundRectangle(x, y, w, h, small / 6, small / 6) : Outline.Ellipse(x, y, w, h);
                    if (px > x && px < r && py > y && py < b) return [body];
                    if (type == "wedgeEllipseCallout")
                    {
                        double a = Math.Atan2((py - cy) / h, (px - cx) / w) * 180 / Math.PI;
                        return [new Outline().Move(px, py).Line(cx + w / 2 * Math.Cos((a + 11) * Math.PI / 180), cy + h / 2 * Math.Sin((a + 11) * Math.PI / 180)).Arc(cx, cy, w / 2, h / 2, a + 11, 338).Close()];
                    }
                    bool isVertical = Math.Abs(py - cy) / h >= Math.Abs(px - cx) / w;
                    double side = isVertical ? (px < cx ? x + w / 6 : x + w * 7 / 12) : (py < cy ? y + h / 6 : y + h * 7 / 12), c = type == "wedgeRectCallout" ? 0 : small / 6;
                    // The tip is let into the side it points from.
                    var o = new Outline().Move(x + c, y);
                    if (isVertical && py < cy) o.Line(side, y).Line(px, py).Line(side + w / 4, y);
                    o.Line(r - c, y).Arc(r - c, y + c, c, c, -90, 90);
                    if (!isVertical && px > cx) o.Line(r, side).Line(px, py).Line(r, side + h / 4);
                    o.Line(r, b - c).Arc(r - c, b - c, c, c, 0, 90);
                    if (isVertical && py > cy) o.Line(side + w / 4, b).Line(px, py).Line(side, b);
                    o.Line(x + c, b).Arc(x + c, b - c, c, c, 90, 90);
                    if (!isVertical && px < cx) o.Line(x, side + h / 4).Line(px, py).Line(x, side);
                    return [o.Line(x, y + c).Arc(x + c, y + c, c, c, 180, 90).Close()];
                }
                case "leftBracket": { double e = Math.Min(h / 2, small * adjust("adj", 0.08333)); return [new Outline().Move(r, y).Arc(r, y + e, w, e, -90, -90).Line(x, b - e).Arc(r, b - e, w, e, 180, -90)]; }
                case "rightBracket": { double e = Math.Min(h / 2, small * adjust("adj", 0.08333)); return [new Outline().Move(x, y).Arc(x, y + e, w, e, -90, 90).Line(r, b - e).Arc(x, b - e, w, e, 0, 90)]; }
                case "leftBrace": { double e = Math.Min(h / 4, small * adjust("adj1", 0.08333)); return [new Outline().Move(r, y).Arc(r, y + e, w / 2, e, -90, -90).Line(cx, cy - e).Arc(x, cy - e, w / 2, e, 0, 90).Arc(x, cy + e, w / 2, e, -90, 90).Line(cx, b - e).Arc(r, b - e, w / 2, e, 180, -90)]; }
                case "rightBrace": { double e = Math.Min(h / 4, small * adjust("adj1", 0.08333)); return [new Outline().Move(x, y).Arc(x, y + e, w / 2, e, -90, 90).Line(cx, cy - e).Arc(r, cy - e, w / 2, e, 180, -90).Arc(r, cy + e, w / 2, e, -90, -90).Line(cx, b - e).Arc(x, b - e, w / 2, e, 0, 90)]; }
                case "flowChartDocument": return [new Outline().Move(x, y).Line(r, y).Line(r, y + h * 0.8).Curve(cx, y + h * 0.8, cx, y + h * 1.1, x, y + h * 0.933).Close()];
                case "flowChartPredefinedProcess": return [Outline.Rectangle(x, y, w, h), new Outline().Move(x + w / 8, y).Line(x + w / 8, b), new Outline().Move(r - w / 8, y).Line(r - w / 8, b)];
                case "frame": { double t = small * adjust("adj1", 0.125); var o = Outline.Rectangle(x, y, w, h); o.Move(x + t, y + t).Line(x + t, b - t).Line(r - t, b - t).Line(r - t, y + t).Close(); return [o]; }
                case "foldedCorner": { double s = small * adjust("adj", 0.16667); return [Outline.Polygon((x, y), (r, y), (r, b - s), (r - s, b), (x, b)), new Outline().Move(r - s, b).Line(r - s, b - s).Line(r, b - s)]; }
                default: return null;
            }
        }
    }
}
