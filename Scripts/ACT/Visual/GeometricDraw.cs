using System;
using Godot;

namespace ACTSpike.ACT.Visual;

/// <summary>
/// Shared 2D procedural drawing primitives for「遗迹几何表现」hard-edged faceted geometry.
/// </summary>
public static class GeometricDraw
{
    private const int MaxPooledVertices = 16;

    [ThreadStatic]
    private static Vector2[]?[]? _vertexPool;

    private static Vector2[] RentVertexBuffer(int vertexCount)
    {
        Vector2[]?[] pool = _vertexPool ??= new Vector2[MaxPooledVertices + 1][];
        return pool[vertexCount] ??= new Vector2[vertexCount];
    }

    public static void FillPolygon(CanvasItem canvas, Vector2[] points, Color color)
    {
        if (points.Length < 3) return;
        canvas.DrawColoredPolygon(points, color);
    }

    public static void StrokePolygon(CanvasItem canvas, Vector2[] points, Color color, float width = 2f, bool antialiased = true)
    {
        if (points.Length < 2) return;
        int closedLength = points.Length + 1;
        Vector2[] closed = closedLength <= MaxPooledVertices
            ? RentVertexBuffer(closedLength)
            : new Vector2[closedLength];
        Array.Copy(points, closed, points.Length);
        closed[points.Length] = points[0];
        canvas.DrawPolyline(closed, color, width, antialiased);
    }

    public static void FillAndStrokePolygon(CanvasItem canvas, Vector2[] points, Color fill, Color stroke, float width = 2f, bool antialiased = true)
    {
        FillPolygon(canvas, points, fill);
        StrokePolygon(canvas, points, stroke, width, antialiased);
    }

    private static void WriteTransformedPoints(
        ReadOnlySpan<Vector2> localPoints,
        Vector2[] destination,
        Vector2 origin,
        float scaleX,
        float scaleY,
        float rotation)
    {
        float cos = Mathf.Cos(rotation);
        float sin = Mathf.Sin(rotation);
        for (int i = 0; i < localPoints.Length; i++)
        {
            float x = localPoints[i].X * scaleX;
            float y = localPoints[i].Y * scaleY;
            destination[i] = origin + new Vector2(x * cos - y * sin, x * sin + y * cos);
        }
    }

    public static Vector2[] TransformPoints(
        ReadOnlySpan<Vector2> localPoints,
        Vector2 origin,
        float scaleX = 1f,
        float scaleY = 1f,
        float rotation = 0f)
    {
        var result = new Vector2[localPoints.Length];
        WriteTransformedPoints(localPoints, result, origin, scaleX, scaleY, rotation);
        return result;
    }

    internal static Vector2[] TransformPointsPooled(
        ReadOnlySpan<Vector2> localPoints,
        Vector2 origin,
        float scaleX = 1f,
        float scaleY = 1f,
        float rotation = 0f)
    {
        if (localPoints.Length is >= 1 and <= MaxPooledVertices)
        {
            Vector2[] pooled = RentVertexBuffer(localPoints.Length);
            WriteTransformedPoints(localPoints, pooled, origin, scaleX, scaleY, rotation);
            return pooled;
        }
        return TransformPoints(localPoints, origin, scaleX, scaleY, rotation);
    }

    public static void FillTransformedPolygon(
        CanvasItem canvas,
        ReadOnlySpan<Vector2> localPoints,
        Color color,
        Vector2 origin,
        float scaleX = 1f,
        float scaleY = 1f,
        float rotation = 0f)
    {
        if (localPoints.Length < 3) return;
        Vector2[] points = TransformPointsPooled(localPoints, origin, scaleX, scaleY, rotation);
        canvas.DrawColoredPolygon(points, color);
    }

    public static void StrokeTransformedPolygon(
        CanvasItem canvas,
        ReadOnlySpan<Vector2> localPoints,
        Color color,
        Vector2 origin,
        float scaleX = 1f,
        float scaleY = 1f,
        float rotation = 0f,
        float width = 2f,
        bool antialiased = true)
    {
        if (localPoints.Length < 2) return;
        Vector2[] points = TransformPointsPooled(localPoints, origin, scaleX, scaleY, rotation);
        StrokePolygon(canvas, points, color, width, antialiased);
    }

    public static void FillAndStrokeTransformedPolygon(
        CanvasItem canvas,
        ReadOnlySpan<Vector2> localPoints,
        Color fill,
        Color stroke,
        Vector2 origin,
        float scaleX = 1f,
        float scaleY = 1f,
        float rotation = 0f,
        float width = 2f,
        bool antialiased = true)
    {
        if (localPoints.Length < 3) return;
        Vector2[] points = TransformPointsPooled(localPoints, origin, scaleX, scaleY, rotation);
        canvas.DrawColoredPolygon(points, fill);
        StrokePolygon(canvas, points, stroke, width, antialiased);
    }

    public static void VerticalGradient(CanvasItem canvas, Rect2 rect, Color top, Color bottom, int bands = 16)
    {
        int count = Mathf.Max(1, bands);
        float bandHeight = rect.Size.Y / count;
        for (int i = 0; i < count; i++)
        {
            float t = (i + 0.5f) / count;
            canvas.DrawRect(
                new Rect2(rect.Position.X, rect.Position.Y + i * bandHeight, rect.Size.X, bandHeight + 1f),
                top.Lerp(bottom, t));
        }
    }

    public static void FacetedPlatform(CanvasItem canvas, Rect2 rect, bool drawLitTopEdge = true)
    {
        canvas.DrawRect(rect, RuinGeometryPalette.PlatformBody);
        if (rect.Size.Y > 12f)
        {
            canvas.DrawRect(
                new Rect2(rect.Position.X, rect.Position.Y + 12f, rect.Size.X, rect.Size.Y - 12f),
                RuinGeometryPalette.PlatformShadow);
        }

        if (!drawLitTopEdge) return;

        canvas.DrawRect(new Rect2(rect.Position.X, rect.Position.Y, rect.Size.X, 7f), RuinGeometryPalette.PlatformTopLit);
        if (rect.Size.Y > 12f)
            canvas.DrawRect(new Rect2(rect.Position.X, rect.Position.Y + 7f, rect.Size.X, 5f), RuinGeometryPalette.PlatformTopBevel);

        for (float gx = rect.Position.X + 80f; gx < rect.End.X - 20f; gx += 120f)
            canvas.DrawLine(new Vector2(gx, rect.Position.Y + 12f), new Vector2(gx, rect.End.Y), RuinGeometryPalette.PlatformJoint, 2f);
    }

    internal static Vector2[] BuildDiamondPooled(Vector2 center, float halfWidth, float halfHeight)
    {
        Vector2[] points = RentVertexBuffer(4);
        points[0] = center + new Vector2(0f, -halfHeight);
        points[1] = center + new Vector2(halfWidth, 0f);
        points[2] = center + new Vector2(0f, halfHeight);
        points[3] = center + new Vector2(-halfWidth, 0f);
        return points;
    }

    public static void Diamond(CanvasItem canvas, Vector2 center, float halfWidth, float halfHeight, Color color)
    {
        Vector2[] points = BuildDiamondPooled(center, halfWidth, halfHeight);
        canvas.DrawColoredPolygon(points, color);
    }

    public static void AngledBar(
        CanvasItem canvas,
        Rect2 rect,
        float fraction,
        Color background,
        Color fill,
        float skew = 8f)
    {
        float clamped = Mathf.Clamp(fraction, 0f, 1f);
        SkewedRect(canvas, rect, skew, background);

        if (clamped <= 0.005f) return;

        var fillRect = new Rect2(rect.Position, new Vector2(rect.Size.X * clamped, rect.Size.Y));
        SkewedRect(canvas, fillRect, skew, fill);
    }

    private static void WriteSkewedRect(Rect2 rect, float skew, Vector2[] destination)
    {
        Vector2 pos = rect.Position;
        float w = rect.Size.X;
        float h = rect.Size.Y;
        destination[0] = pos;
        destination[1] = pos + new Vector2(w, 0f);
        destination[2] = pos + new Vector2(w - skew, h);
        destination[3] = pos + new Vector2(-skew, h);
    }

    public static Vector2[] BuildSkewedRect(Rect2 rect, float skew)
    {
        var result = new Vector2[4];
        WriteSkewedRect(rect, skew, result);
        return result;
    }

    internal static Vector2[] BuildSkewedRectPooled(Rect2 rect, float skew)
    {
        Vector2[] points = RentVertexBuffer(4);
        WriteSkewedRect(rect, skew, points);
        return points;
    }

    public static void SkewedRect(CanvasItem canvas, Rect2 rect, float skew, Color color)
    {
        Vector2[] points = BuildSkewedRectPooled(rect, skew);
        canvas.DrawColoredPolygon(points, color);
    }

    public static void SkewedRect(
        CanvasItem canvas,
        Rect2 rect,
        float skew,
        Color fill,
        Color stroke,
        float strokeWidth = 2f,
        bool antialiased = true)
    {
        Vector2[] points = BuildSkewedRectPooled(rect, skew);
        FillAndStrokePolygon(canvas, points, fill, stroke, strokeWidth, antialiased);
    }

    public static void StrokeSkewedRect(
        CanvasItem canvas,
        Rect2 rect,
        float skew,
        Color color,
        float strokeWidth = 2f,
        bool antialiased = true)
    {
        Vector2[] points = BuildSkewedRectPooled(rect, skew);
        StrokePolygon(canvas, points, color, strokeWidth, antialiased);
    }
}
