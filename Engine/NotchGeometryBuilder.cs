using System.Windows;
using System.Windows.Media;

namespace HadIsland.Engine;

/// <summary>
/// Constructs the signature MacBook notch silhouette with concave top ears
/// flowing seamlessly out of the top display bezel and smooth rounded bottom corners.
/// </summary>
public static class NotchGeometryBuilder
{
    public static PathGeometry Build(
        double width,
        double height,
        double topEarRadius,
        double bottomCornerRadius,
        double offsetX = 0.0)
    {
        double w = Math.Max(60, width);
        double h = Math.Max(20, height);
        double topR = Math.Clamp(topEarRadius, 4, Math.Min(h * 0.45, w * 0.18));
        double botR = Math.Clamp(bottomCornerRadius, 6, Math.Min(h - topR, (w - 2 * topR) * 0.45));
        double ox = offsetX;

        var figure = new PathFigure
        {
            StartPoint = new Point(ox, 0),
            IsClosed = true,
            IsFilled = true
        };

        // Top-left concave ear
        figure.Segments.Add(new QuadraticBezierSegment(
            new Point(ox + topR, 0),
            new Point(ox + topR, topR),
            isStroked: true));

        // Left vertical wall
        figure.Segments.Add(new LineSegment(
            new Point(ox + topR, h - botR),
            isStroked: true));

        // Bottom-left rounded corner
        figure.Segments.Add(new QuadraticBezierSegment(
            new Point(ox + topR, h),
            new Point(ox + topR + botR, h),
            isStroked: true));

        // Bottom horizontal edge
        figure.Segments.Add(new LineSegment(
            new Point(ox + w - topR - botR, h),
            isStroked: true));

        // Bottom-right rounded corner
        figure.Segments.Add(new QuadraticBezierSegment(
            new Point(ox + w - topR, h),
            new Point(ox + w - topR, h - botR),
            isStroked: true));

        // Right vertical wall
        figure.Segments.Add(new LineSegment(
            new Point(ox + w - topR, topR),
            isStroked: true));

        // Top-right concave ear
        figure.Segments.Add(new QuadraticBezierSegment(
            new Point(ox + w - topR, 0),
            new Point(ox + w, 0),
            isStroked: true));

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>
    /// Builds a crisp 1px top inner specular highlight curve matching CSS:
    /// inset 0 1px 0 var(--glass-specular)
    /// </summary>
    public static PathGeometry BuildTopSpecularArc(double width, double topEarRadius)
    {
        double w = Math.Max(60, width);
        double topR = Math.Clamp(topEarRadius, 4, w * 0.18);

        var figure = new PathFigure
        {
            StartPoint = new Point(topR + 1, 1.0),
            IsClosed = false,
            IsFilled = false
        };
        figure.Segments.Add(new LineSegment(new Point(w - topR - 1, 1.0), isStroked: true));

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }
}
