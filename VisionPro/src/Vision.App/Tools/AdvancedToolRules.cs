namespace VisionPro
{
    internal enum AdvancedMetric
    {
        Count,
        TotalArea,
        LargestArea,
        Perimeter,
        Circularity,
        Rectangularity,
        Solidity,
        AspectRatio,
        Holes,
        CenterX,
        CenterY,
        Major,
        Minor,
        Angle,
        Rms,
        MeanDeltaE,
        MaximumDeltaE,
        OuterDiameter,
        InnerDiameter,
        CenterOffset,
        MinimumWall,
        MaximumWall,
        MinimumDistance,
        MidpointDistance,
        IntersectionX,
        IntersectionY,
        ContourArea,
        OuterArea,
        HoleArea,
        ContourCount,
        HierarchyDepth,
        HullVertices,
        HullArea,
        HullPerimeter,
        ApproximationVertices,
        DefectCount,
        MaximumDefectDepth,
        RotatedMajor,
        RotatedMinor,
        RotatedAngle,
    }

    internal sealed record AdvancedLimits(AdvancedMetric Metric, bool Dark, double Nominal, double Minimum, double Maximum)
    {
        /// <summary>只將面積不超過此值的連通元件納入量測；未設定時沿用既有最小面積篩選。</summary>
        public int? CandidateMaximumArea { get; init; }
    }

    /// <summary>進階工具的量測名稱、單位及允收規格，由 Recipe 固定而非執行時猜測。</summary>
    internal static class AdvancedToolRules
    {
        internal static bool IsAdvanced(ToolKind kind) => kind is ToolKind.BlobAnalysis or ToolKind.LineFit or ToolKind.CircleFit or ToolKind.EllipseFit or ToolKind.ColorDifference || CompositeToolRules.IsComposite(kind);

        /// <summary>可共用二值候選篩選、自動 ROI 與階段影像的量測工具。</summary>
        internal static bool SupportsSegmentation(ToolKind kind) => kind is ToolKind.BlobAnalysis or ToolKind.LineFit or ToolKind.CircleFit or ToolKind.EllipseFit;

        /// <summary>單一矩形檢區可顯示與量測一致的分割階段影像。</summary>
        internal static bool SupportsSegmentationPreview(InspectionTool tool) => SupportsSegmentation(tool.Kind) && tool.Regions is null && tool.Shapes is null;

        internal static bool IsContourDetail(AdvancedMetric metric) => metric is AdvancedMetric.ContourCount or AdvancedMetric.HierarchyDepth or AdvancedMetric.HullVertices or AdvancedMetric.HullArea or AdvancedMetric.HullPerimeter or AdvancedMetric.ApproximationVertices or AdvancedMetric.DefectCount or AdvancedMetric.MaximumDefectDepth or AdvancedMetric.RotatedMajor or AdvancedMetric.RotatedMinor or AdvancedMetric.RotatedAngle;

        internal static AdvancedMetric[] Available(ToolKind kind) => kind switch
                                                                     {
                                                                         ToolKind.BlobAnalysis =>
                                                                         [
                                                                             AdvancedMetric.Count, AdvancedMetric.TotalArea, AdvancedMetric.LargestArea,
                                                                             AdvancedMetric.Perimeter, AdvancedMetric.Circularity, AdvancedMetric.Rectangularity, AdvancedMetric.Solidity,
                                                                             AdvancedMetric.AspectRatio, AdvancedMetric.Holes, AdvancedMetric.CenterX, AdvancedMetric.CenterY,
                                                                             AdvancedMetric.ContourCount, AdvancedMetric.HierarchyDepth, AdvancedMetric.HullVertices,
                                                                             AdvancedMetric.HullArea, AdvancedMetric.HullPerimeter, AdvancedMetric.ApproximationVertices,
                                                                             AdvancedMetric.DefectCount, AdvancedMetric.MaximumDefectDepth, AdvancedMetric.RotatedMajor,
                                                                             AdvancedMetric.RotatedMinor, AdvancedMetric.RotatedAngle,
                                                                         ],
                                                                         ToolKind.LineFit   => [AdvancedMetric.Major, AdvancedMetric.Angle, AdvancedMetric.Rms, AdvancedMetric.CenterX, AdvancedMetric.CenterY],
                                                                         ToolKind.CircleFit => [AdvancedMetric.Major, AdvancedMetric.Rms, AdvancedMetric.CenterX, AdvancedMetric.CenterY],
                                                                         ToolKind.EllipseFit =>
                                                                         [
                                                                             AdvancedMetric.Major, AdvancedMetric.Minor, AdvancedMetric.Angle, AdvancedMetric.Rms,
                                                                             AdvancedMetric.CenterX, AdvancedMetric.CenterY,
                                                                         ],
                                                                         ToolKind.ColorDifference => [AdvancedMetric.MeanDeltaE, AdvancedMetric.MaximumDeltaE],
                                                                         ToolKind.RingMeasurement =>
                                                                         [
                                                                             AdvancedMetric.OuterDiameter, AdvancedMetric.InnerDiameter, AdvancedMetric.CenterOffset,
                                                                             AdvancedMetric.MinimumWall, AdvancedMetric.MaximumWall,
                                                                         ],
                                                                         ToolKind.EdgePairMeasurement =>
                                                                         [
                                                                             AdvancedMetric.MinimumDistance, AdvancedMetric.MidpointDistance, AdvancedMetric.Angle,
                                                                             AdvancedMetric.IntersectionX, AdvancedMetric.IntersectionY,
                                                                         ],
                                                                         ToolKind.ContourArea => [AdvancedMetric.ContourArea, AdvancedMetric.OuterArea, AdvancedMetric.HoleArea, AdvancedMetric.Holes],
                                                                         var _                => [],
                                                                     };

        internal static (string Name, string Unit) Describe(AdvancedMetric metric, ToolKind kind, bool world = false) => metric switch
                                                                                                                         {
                                                                                                                             AdvancedMetric.Count          => ("物件數量", "個"),
                                                                                                                             AdvancedMetric.TotalArea      => ("總面積", "px²"),
                                                                                                                             AdvancedMetric.LargestArea    => ("最大物件面積", "px²"),
                                                                                                                             AdvancedMetric.Perimeter      => ("外輪廓周長", "px"),
                                                                                                                             AdvancedMetric.Circularity    => ("圓形度", "ratio"),
                                                                                                                             AdvancedMetric.Rectangularity => ("矩形度", "ratio"),
                                                                                                                             AdvancedMetric.Solidity       => ("實心度", "ratio"),
                                                                                                                             AdvancedMetric.AspectRatio    => ("長寬比", "ratio"),
                                                                                                                             AdvancedMetric.Holes          => ("孔洞數", "個"),
                                                                                                                             AdvancedMetric.CenterX        => ("中心 X", "px"),
                                                                                                                             AdvancedMetric.CenterY        => ("中心 Y", "px"),
                                                                                                                             AdvancedMetric.Major => (kind switch
                                                                                                                                                      {
                                                                                                                                                          ToolKind.LineFit   => "線長",
                                                                                                                                                          ToolKind.CircleFit => "圓直徑",
                                                                                                                                                          var _              => "橢圓長軸",
                                                                                                                                                      }, "px"),
                                                                                                                             AdvancedMetric.Minor                 => ("橢圓短軸", "px"),
                                                                                                                             AdvancedMetric.Angle                 => ("角度", "deg"),
                                                                                                                             AdvancedMetric.Rms                   => ("擬合 RMS", "px"),
                                                                                                                             AdvancedMetric.MeanDeltaE            => ("平均色差 ΔE76", "ΔE"),
                                                                                                                             AdvancedMetric.MaximumDeltaE         => ("最大色差 ΔE76", "ΔE"),
                                                                                                                             AdvancedMetric.OuterDiameter         => ("擬合外徑", "px"),
                                                                                                                             AdvancedMetric.InnerDiameter         => ("擬合內徑", "px"),
                                                                                                                             AdvancedMetric.CenterOffset          => ("雙圓中心偏差", "px"),
                                                                                                                             AdvancedMetric.MinimumWall           => ("擬合最小壁厚", "px"),
                                                                                                                             AdvancedMetric.MaximumWall           => ("擬合最大壁厚", "px"),
                                                                                                                             AdvancedMetric.MinimumDistance       => ("有限線段最短距離", world ? "mm" : "px"),
                                                                                                                             AdvancedMetric.MidpointDistance      => ("線段中心間距", world ? "mm" : "px"),
                                                                                                                             AdvancedMetric.IntersectionX         => ("有限線段交點 X", world ? "mm" : "px"),
                                                                                                                             AdvancedMetric.IntersectionY         => ("有限線段交點 Y", world ? "mm" : "px"),
                                                                                                                             AdvancedMetric.ContourArea           => ("輪廓淨面積", world ? "mm²" : "px²"),
                                                                                                                             AdvancedMetric.OuterArea             => ("外輪廓面積", world ? "mm²" : "px²"),
                                                                                                                             AdvancedMetric.HoleArea              => ("孔洞輪廓面積", world ? "mm²" : "px²"),
                                                                                                                             AdvancedMetric.ContourCount          => ("輪廓總數", "個"),
                                                                                                                             AdvancedMetric.HierarchyDepth        => ("輪廓階層深度", "層"),
                                                                                                                             AdvancedMetric.HullVertices          => ("凸包頂點數", "個"),
                                                                                                                             AdvancedMetric.HullArea              => ("凸包面積", "px²"),
                                                                                                                             AdvancedMetric.HullPerimeter         => ("凸包周長", "px"),
                                                                                                                             AdvancedMetric.ApproximationVertices => ("多邊形近似頂點數（1 px）", "個"),
                                                                                                                             AdvancedMetric.DefectCount           => ("凸包凹陷數", "個"),
                                                                                                                             AdvancedMetric.MaximumDefectDepth    => ("最大凸包凹陷深度", "px"),
                                                                                                                             AdvancedMetric.RotatedMajor          => ("最小旋轉外框長邊", "px"),
                                                                                                                             AdvancedMetric.RotatedMinor          => ("最小旋轉外框短邊", "px"),
                                                                                                                             AdvancedMetric.RotatedAngle          => ("最小旋轉外框長軸角度", "deg"),
                                                                                                                             var _                                => throw new ArgumentOutOfRangeException(nameof(metric)),
                                                                                                                         };

        /// <summary>驗證進階量測的允收範圍及可選候選元件面積上限。</summary>
        internal static void Validate(InspectionTool tool)
        {
            if(tool.AutomaticRoi && !SupportsSegmentationPreview(tool))
            {
                throw new ArgumentException($"工具「{tool.Name}」的自動 ROI 僅支援全圖或單一矩形檢區的候選量測。");
            }

            if(!IsAdvanced(tool.Kind))
            {
                if(tool.Advanced is not null)
                {
                    throw new ArgumentException("進階允收設定與工具類型不符。");
                }
                return;
            }
            var value = tool.Advanced;

            if(value?.CandidateMaximumArea is { } maximumArea && (!SupportsSegmentation(tool.Kind) || maximumArea < tool.MinArea || maximumArea > 40_000_000))
            {
                throw new ArgumentException($"工具「{tool.Name}」的候選面積上限無效。");
            }

            if(value is null || !Available(tool.Kind).Contains(value.Metric) || !double.IsFinite(value.Nominal) || !double.IsFinite(value.Minimum) || !double.IsFinite(value.Maximum) || value.Minimum < -1_000_000_000 || value.Maximum > 1_000_000_000 || value.Nominal < value.Minimum || value.Nominal > value.Maximum || (value.Metric is not (AdvancedMetric.Angle or AdvancedMetric.IntersectionX or AdvancedMetric.IntersectionY) && value.Minimum < 0) || (tool.Kind is ToolKind.ColorDifference or ToolKind.EdgePairMeasurement && value.Dark))
            {
                throw new ArgumentException($"工具「{tool.Name}」的進階量測項目或允收規格無效。");
            }
        }

        internal static ImageMeasurement Measure(InspectionTool tool, AdvancedMetric metric, double value)
        {
            if(!double.IsFinite(value))
            {
                throw new InvalidDataException("原生工具回傳非有限量測值。");
            }
            (string name, string unit) = Describe(metric, tool.Kind, tool.Composite?.World == true);
            ImageMeasurement measurement = new(name, value, unit);
            AdvancedLimits   limit       = tool.Advanced!;
            return metric == limit.Metric ? measurement with { Nominal = limit.Nominal, LowerLimit = limit.Minimum, UpperLimit = limit.Maximum, Result = value >= limit.Minimum && value <= limit.Maximum ? InspectionStatus.OK : InspectionStatus.NG } : measurement;
        }
    }
}
