using System;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PDF_Notebooks.Models;
using Windows.Foundation;
using Windows.UI;
using InkPath = Microsoft.UI.Xaml.Shapes.Path;

namespace PDF_Notebooks.Views;

/// <summary>
/// Page ink overlay that can show a drawing cursor. UIElement.ProtectedCursor
/// is protected, so a small Canvas subclass is needed to set it.
/// </summary>
internal sealed class InkSurface : Canvas
{
    private static readonly InputSystemCursor DrawingCursor =
        InputSystemCursor.Create(InputSystemCursorShape.Cross);
    private static readonly InputSystemCursor HandCursor =
        InputSystemCursor.Create(InputSystemCursorShape.Hand);

    private InputSystemCursor? _currentCursor;

    public void SetFallbackCursor(InkTool tool, bool isPanning)
    {
        InputSystemCursor? next = isPanning || tool == InkTool.Hand
            ? HandCursor
            : tool == InkTool.None
                ? null
                : DrawingCursor;
        if (ReferenceEquals(_currentCursor, next)) return;
        _currentCursor = next;
        ProtectedCursor = next;
    }
}

/// <summary>
/// Shared geometry, color, path construction, and hit-testing helpers for freehand ink.
/// </summary>
internal static class InkGeometry
{
    public const double HighlighterOpacity = 0.35;
    public const byte HighlighterAlpha = 90;

    public static BezierSegment CreateCatmullRomSegment(Point p0, Point p1, Point p2, Point p3)
    {
        return new BezierSegment
        {
            Point1 = new Point(
                p1.X + (p2.X - p0.X) / 6.0,
                p1.Y + (p2.Y - p0.Y) / 6.0),
            Point2 = new Point(
                p2.X - (p3.X - p1.X) / 6.0,
                p2.Y - (p3.Y - p1.Y) / 6.0),
            Point3 = p2
        };
    }

    public static Color ColorFromHex(string hex)
    {
        string value = hex.TrimStart('#');
        if (value.Length == 6
            && byte.TryParse(value.Substring(0, 2), NumberStyles.HexNumber, null, out byte r)
            && byte.TryParse(value.Substring(2, 2), NumberStyles.HexNumber, null, out byte g)
            && byte.TryParse(value.Substring(4, 2), NumberStyles.HexNumber, null, out byte b))
        {
            return ColorHelper.FromArgb(255, r, g, b);
        }

        return ColorHelper.FromArgb(255, 26, 26, 26);
    }

    public static SolidColorBrush BrushFromHex(string hex) => new(ColorFromHex(hex));

    public static double InkCanvasWidth(Canvas canvas)
    {
        if (!double.IsNaN(canvas.Width) && canvas.Width > 0) return canvas.Width;
        return Math.Max(1, canvas.ActualWidth);
    }

    public static double InkCanvasHeight(Canvas canvas)
    {
        if (!double.IsNaN(canvas.Height) && canvas.Height > 0) return canvas.Height;
        return Math.Max(1, canvas.ActualHeight);
    }

    public static InkPath AddStrokePath(Canvas canvas, InkStroke stroke)
    {
        double width = InkCanvasWidth(canvas);
        PenLineCap cap = stroke.IsHighlighter ? PenLineCap.Flat : PenLineCap.Round;
        var path = new InkPath
        {
            Stroke = BrushFromHex(stroke.Color),
            StrokeThickness = Math.Max(1.0, stroke.Thickness * width),
            Opacity = stroke.IsHighlighter ? HighlighterOpacity : 1.0,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = cap,
            StrokeEndLineCap = cap,
            IsHitTestVisible = false
        };
        canvas.Children.Add(path);
        return path;
    }

    public static void UpdateStrokePath(InkPath path, InkStroke stroke, double width, double height)
    {
        if (stroke.X.Count == 0)
        {
            path.Data = null;
            return;
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(CreateStrokeFigure(stroke, width, height));
        path.Data = geometry;
    }

    /// <summary>The full geometry for a finished stroke: a dot, or one smooth Catmull-Rom curve.</summary>
    public static PathFigure CreateStrokeFigure(InkStroke stroke, double width, double height)
    {
        int count = stroke.X.Count;
        var points = new Point[count];
        for (int i = 0; i < count; i++)
            points[i] = new Point(stroke.X[i] * width, stroke.Y[i] * height);

        var figure = new PathFigure { StartPoint = points[0], IsClosed = false, IsFilled = false };

        if (count == 1)
        {
            figure.Segments.Add(new LineSegment
            {
                Point = new Point(points[0].X + 0.1, points[0].Y)
            });
        }
        else
        {
            // Catmull-Rom curve through every point. This gives one smooth line
            // with no corners between the sampled pen points.
            for (int i = 0; i < count - 1; i++)
            {
                var p0 = i == 0 ? points[0] : points[i - 1];
                var p3 = i + 2 < count ? points[i + 2] : points[count - 1];
                figure.Segments.Add(CreateCatmullRomSegment(p0, points[i], points[i + 1], p3));
            }
        }

        return figure;
    }

    public static bool StrokeHit(InkStroke stroke, double x, double y, double radiusX, double radiusY)
    {
        double extra = stroke.Thickness * 0.75;
        for (int i = 0; i < stroke.X.Count; i++)
        {
            if (Math.Abs(stroke.X[i] - x) <= radiusX + extra && Math.Abs(stroke.Y[i] - y) <= radiusY + extra)
                return true;
        }
        return false;
    }
}
