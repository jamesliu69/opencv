using System.Drawing;

namespace VisionWorkbench;

/// <summary>以唯一頂點數處理一般及退化輪廓幾何的 GDI+ 疊繪。</summary>
internal static class ContourOverlayDrawing
{
    /// <summary>單一位置畫點、兩個位置畫線，其餘頂點依序繪成封閉多邊形。</summary>
    internal static void Draw(Graphics graphics, Pen pen, Brush point, IReadOnlyList<ContourPoint> vertices)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(pen);
        ArgumentNullException.ThrowIfNull(point);
        ArgumentNullException.ThrowIfNull(vertices);
        if (vertices.Count == 0) return;

        PointF[] points = vertices.Select(vertex => new PointF((float)vertex.X, (float)vertex.Y)).ToArray();
        PointF[] distinct = points.Distinct().ToArray();
        if (distinct.Length == 1)
            graphics.FillRectangle(point, distinct[0].X, distinct[0].Y, 1, 1);
        else if (distinct.Length == 2)
            graphics.DrawLine(pen, distinct[0], distinct[1]);
        else
            graphics.DrawPolygon(pen, points);
    }
}
