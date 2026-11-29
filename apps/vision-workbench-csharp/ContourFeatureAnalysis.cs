namespace VisionWorkbench;

/// <summary>AOI 頁目前顯示的直線或橢圓擬合。</summary>
internal enum ContourFitMode { None, Line, EllipseStandard, EllipseAms, EllipseDirect }

/// <summary>保存同一輪廓分析使用的擬合演算法與數值設定，供結果及 CSV 重現。</summary>
internal sealed record ContourFitSettings(ContourFitMode Mode, ContourDistance Distance,
    double Param, double Reps, double Aeps);

/// <summary>保存每條輪廓的完整矩、可用質心及所選擬合狀態。</summary>
internal sealed record ContourFeatureResult(ContourMomentResult Moments, ContourPoint? Centroid,
    ContourFittedLine? Line, ContourRotatedRect? Ellipse, string FitStatus);

/// <summary>逐輪廓執行矩和擬合；幾何退化或 OpenCV 拒絕個別輪廓時保留其他結果。</summary>
internal static class ContourFeatureAnalysis
{
    /// <summary>計算完整輪廓矩，並依畫面模式嘗試直線或橢圓擬合。</summary>
    internal static ContourFeatureResult Analyze(IReadOnlyList<Point> points, ContourFitMode mode,
        ContourDistance distance, double param, double reps, double aeps)
    {
        ArgumentNullException.ThrowIfNull(points);
        ContourMomentResult moments = ContourFeatures.Moments(points);
        if (moments.Raw.Length < 3 || moments.Raw.Any(value => !double.IsFinite(value)))
            throw new InvalidOperationException("OpenCV 未回傳有限的輪廓矩。");

        double area = moments.Raw[0];
        ContourPoint? centroid = area != 0
            ? new ContourPoint(moments.Raw[1] / area, moments.Raw[2] / area)
            : null;
        if (centroid is ContourPoint center && (!double.IsFinite(center.X) || !double.IsFinite(center.Y)))
            centroid = null;

        if (mode == ContourFitMode.None)
            return new ContourFeatureResult(moments, centroid, null, null, "未選擇");

        int required = mode == ContourFitMode.Line ? 2 : 5;
        if (points.Count < required)
            return new ContourFeatureResult(moments, centroid, null, null, $"點數不足：至少 {required} 點");
        if (points.Distinct().Count() < required)
            return new ContourFeatureResult(moments, centroid, null, null, $"不同點不足：至少 {required} 個不同點");

        try
        {
            if (mode == ContourFitMode.Line)
            {
                ContourFittedLine line = ContourFeatures.FitLine(points, distance, param, reps, aeps);
                return new ContourFeatureResult(moments, centroid, line, null, "完成");
            }

            ContourEllipseMethod method = mode switch
            {
                ContourFitMode.EllipseStandard => ContourEllipseMethod.Standard,
                ContourFitMode.EllipseAms => ContourEllipseMethod.AMS,
                ContourFitMode.EllipseDirect => ContourEllipseMethod.Direct,
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
            ContourRotatedRect ellipse = ContourFeatures.FitEllipse(points, method);
            return new ContourFeatureResult(moments, centroid, null, ellipse, "完成");
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return new ContourFeatureResult(moments, centroid, null, null, $"無法擬合：{error.Message}");
        }
    }
}
