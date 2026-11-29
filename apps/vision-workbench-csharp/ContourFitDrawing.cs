using System.Drawing.Drawing2D;

namespace VisionWorkbench;

/// <summary>在原尺寸影像上繪製質心及 OpenCV 擬合結果。</summary>
internal static class ContourFitDrawing
{
    /// <summary>以十字標記矩質心。</summary>
    internal static void DrawCentroid(Graphics graphics, ContourPoint center, Pen pen, float radius)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(pen);
        if (!double.IsFinite(center.X) || !double.IsFinite(center.Y) || !float.IsFinite(radius) || radius <= 0)
            throw new ArgumentException("質心與標記大小須為有限值。");
        float x = (float)center.X, y = (float)center.Y;
        graphics.DrawLine(pen, x - radius, y, x + radius, y);
        graphics.DrawLine(pen, x, y - radius, x, y + radius);
    }

    /// <summary>沿已擬合方向把直線延伸至影像畫布範圍並由 GDI+ 裁切。</summary>
    internal static void DrawLine(Graphics graphics, ContourFittedLine line, Size imageSize, Pen pen)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(pen);
        double vx = line.Direction.X, vy = line.Direction.Y;
        double x = line.Point.X, y = line.Point.Y;
        double norm = Math.Sqrt(vx * vx + vy * vy);
        if (!double.IsFinite(norm) || norm <= 0 || !double.IsFinite(x) || !double.IsFinite(y) ||
            imageSize.Width <= 0 || imageSize.Height <= 0)
            throw new ArgumentException("擬合直線須有有限方向、通過點與有效影像尺寸。");
        vx /= norm;
        vy /= norm;
        double reach = Math.Sqrt((double)imageSize.Width * imageSize.Width + (double)imageSize.Height * imageSize.Height) * 2;
        graphics.DrawLine(pen, (float)(x - vx * reach), (float)(y - vy * reach),
            (float)(x + vx * reach), (float)(y + vy * reach));
    }

    /// <summary>沿 OpenCV 旋轉角度繪製 180 段橢圓線，角度依影像向下的 Y 軸轉換。</summary>
    internal static void DrawEllipse(Graphics graphics, ContourRotatedRect ellipse, Pen pen)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(pen);
        if (!double.IsFinite(ellipse.Center.X) || !double.IsFinite(ellipse.Center.Y) ||
            !double.IsFinite(ellipse.Width) || !double.IsFinite(ellipse.Height) ||
            !double.IsFinite(ellipse.AngleDegrees) || ellipse.Width < 0 || ellipse.Height < 0)
            throw new ArgumentException("擬合橢圓須包含有限中心、邊長與角度。");
        if (ellipse.Width == 0 || ellipse.Height == 0) return;

        double angle = ellipse.AngleDegrees * Math.PI / 180;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double rx = ellipse.Width / 2, ry = ellipse.Height / 2;
        var points = new PointF[181];
        for (int index = 0; index < points.Length; index++)
        {
            double theta = index * Math.PI / 90;
            double localX = rx * Math.Cos(theta), localY = ry * Math.Sin(theta);
            points[index] = new PointF((float)(ellipse.Center.X + localX * cos - localY * sin),
                (float)(ellipse.Center.Y + localX * sin + localY * cos));
        }
        graphics.DrawLines(pen, points);
    }
}
