using System.Windows;
using System.Windows.Media;

namespace OdmpScore.Wpf.Infrastructure;

/// <summary>The built-in ODMP logo (vector, drawn from <c>Assets/odmp-logo.svg</c>), shown when no logo of the operator exists.</summary>
public static class DefaultLogo
{
    private const string Ink = "#13293D";
    private const string InkOnDark = "#E8EEF3";
    private const string Hit = "#E5383B";

    /// <summary>The frozen logo in the ink colour that fits the theme.</summary>
    public static ImageSource Create(bool dark)
    {
        var ink = Brush(dark ? InkOnDark : Ink);
        var hit = Brush(Hit);
        var group = new DrawingGroup();

        // Fixes the extent to the viewBox of the SVG.
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 260, 64))));

        // Mark: open target, the three darts of a visit fly in through the gap.
        group.Children.Add(Stroke(ink, 6, "M55.56 21.01A26 26 0 1 1 42.99 8.44"));
        group.Children.Add(Stroke(ink, 5, "M46.50 25.24A16 16 0 1 1 38.76 17.50"));
        group.Children.Add(Dot(hit, 32, 32, 5));
        group.Children.Add(Dot(hit, 38.54, 25.46, 1.8));
        group.Children.Add(Dot(hit, 46.67, 17.33, 2.2));
        group.Children.Add(Dot(hit, 55.33, 8.67, 2.6));

        // Wordmark O D M P as outlines (no font needed); "F0" is the even-odd rule that cuts the holes.
        group.Children.Add(Fill(ink, "F0 M78 32A20 20 0 1 0 118 32A20 20 0 1 0 78 32Z M85 32A13 13 0 1 0 111 32A13 13 0 1 0 85 32Z"));
        group.Children.Add(Fill(ink, "F0 M128 12H146A20 20 0 0 1 146 52H128Z M135 19H146A13 13 0 0 1 146 45H135Z"));
        group.Children.Add(Fill(ink, "F0 M176 52V12H183L196 32L209 12H216V52H209V26L196 46L183 26V52Z"));
        group.Children.Add(Fill(ink, "F0 M226 52V12H242A12 12 0 0 1 242 36H233V52Z M233 19H242A5 5 0 0 1 242 29H233Z"));

        group.Freeze();
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static SolidColorBrush Brush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static GeometryDrawing Stroke(Brush ink, double width, string path)
    {
        var pen = new Pen(ink, width);
        pen.Freeze();
        return new GeometryDrawing(null, pen, Geometry.Parse(path));
    }

    private static GeometryDrawing Fill(Brush ink, string path) => new(ink, null, Geometry.Parse(path));

    private static GeometryDrawing Dot(Brush brush, double x, double y, double radius) =>
        new(brush, null, new EllipseGeometry(new Point(x, y), radius, radius));
}
