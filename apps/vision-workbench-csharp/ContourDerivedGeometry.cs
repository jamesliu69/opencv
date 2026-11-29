namespace VisionWorkbench;

/// <summary>AOI 輪廓預覽可附加的衍生幾何。</summary>
internal enum ContourOverlayMode { None, ConvexHull, ClosedApproximation, MinimumAreaRectangle }

/// <summary>以現有輪廓頂點計算預覽與 CSV 共用的衍生頂點。</summary>
internal static class ContourDerivedGeometry
{
    /// <summary>依選取模式回傳原圖座標；不修改傳入的原始輪廓頂點。</summary>
    internal static ContourPoint[] Create(IReadOnlyList<Point> points, ContourOverlayMode mode, double epsilon)
    {
        ArgumentNullException.ThrowIfNull(points);
        return mode switch
        {
            ContourOverlayMode.None => [],
            ContourOverlayMode.ConvexHull => ContourGeometry.ConvexHull(points)
                .Select(point => new ContourPoint(point.X, point.Y)).ToArray(),
            ContourOverlayMode.ClosedApproximation => ContourGeometry.ApproxPolyDP(points, epsilon, closed: true)
                .Select(point => new ContourPoint(point.X, point.Y)).ToArray(),
            ContourOverlayMode.MinimumAreaRectangle => points.Count == 0 ? [] : ContourGeometry.BoxPoints(
                ContourGeometry.MinAreaRect(points)),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), "不支援的輪廓幾何疊繪模式。")
        };
    }
}
