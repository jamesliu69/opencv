namespace VisionPro;

internal static class ToolExecutor
{
    /// <summary>依工具類型執行檢測，並可附加已發布校正的公制量測。</summary>
    internal static NativeToolResult Execute(VisionImage candidate, VisionImage? reference,
        InspectionTool tool, bool render, CalibrationVersion? calibration = null)
    {
        return tool.Kind switch
        {
            ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference =>
                NativeInspector.Inspect(candidate, reference, tool, render),
            ToolKind.ImageQuality => Quality(candidate, tool, render),
            ToolKind.QrCode => Qr(candidate, tool, render),
            ToolKind.TemplateLocation => Locate(candidate, reference, tool, render, calibration),
            ToolKind.Caliper => Caliper(candidate, tool, render, calibration),
            _ => throw new InvalidDataException("不支援的檢測工具。")
        };
    }

    private static NativeToolResult Quality(VisionImage candidate, InspectionTool tool, bool render)
    {
        var limits = tool.Quality ?? throw new InvalidDataException("缺少影像品質允收設定。");
        var quality = NativeQualityCodes.Measure(candidate, tool.Region);
        if (quality.BitDepth != limits.BitDepth)
            throw new InvalidDataException($"品質工具需要 {limits.BitDepth}-bit 影像，實際為 {quality.BitDepth}-bit。");
        var failures = new List<string>();
        if (quality.Mean < limits.MinMean || quality.Mean > limits.MaxMean) failures.Add("平均亮度超限");
        if (quality.StandardDeviation < limits.MinStdDev) failures.Add("灰階對比不足");
        if (quality.LaplacianVariance < limits.MinLaplacianVariance) failures.Add("清晰度不足");
        var metrics = new ImageMeasurement[]
        {
            new("位元深度", quality.BitDepth, "bit"),
            new("平均亮度", quality.Mean, "DN"),
            new("灰階標準差", quality.StandardDeviation, "DN"),
            new("最低灰階", quality.Minimum, "DN"),
            new("最高灰階", quality.Maximum, "DN"),
            new("Laplacian 變異數", quality.LaplacianVariance, "DN²")
        };
        return new NativeToolResult(failures.Count == 0,
            failures.Count == 0 ? "影像品質符合允收設定。" : string.Join("；", failures),
            [], render ? NativeInspector.Preview(candidate) : null) { Measurements = metrics };
    }

    private static NativeToolResult Qr(VisionImage candidate, InspectionTool tool, bool render)
    {
        var limits = tool.Qr ?? throw new InvalidDataException("缺少 QR 允收設定。");
        var result = NativeQualityCodes.DetectQr(candidate, tool.Region);
        int decoded = result.Codes.Count(c => c.IsDecoded);
        bool countOk = decoded >= limits.MinDecoded && (limits.MaxDecoded == -1 || decoded <= limits.MaxDecoded);
        bool textOk = limits.ExpectedText.Length == 0 ||
            result.Codes.All(c => string.Equals(c.Text, limits.ExpectedText, StringComparison.Ordinal));
        bool passed = result.Status == QrDetectionStatus.Decoded && countOk && textOk;
        string note = result.Status switch
        {
            QrDetectionStatus.Absent => "未偵測到 QR。",
            QrDetectionStatus.Undecoded => "有 QR 未能解碼。",
            _ => !countOk ? "QR 數量超出允收範圍。" :
                !textOk ? "QR 內容不符。" : "QR 內容及數量符合允收設定。"
        };
        return new NativeToolResult(passed, note, [], render ? NativeQualityCodes.RenderQr(candidate, result) : null)
        {
            Measurements = [new("偵測 QR", result.Codes.Length, "個"), new("已解碼 QR", decoded, "個")],
            Codes = result.Codes.Select(c => new CodeObservation(c.Text,
                c.Corners.Select(p => new CodeCorner(p.X, p.Y)).ToArray())).ToArray()
        };
    }

    /// <summary>輸出模板像素定位、可用的 mm 座標與相似度。</summary>
    private static NativeToolResult Locate(VisionImage candidate, VisionImage? reference, InspectionTool tool,
        bool render, CalibrationVersion? calibration)
    {
        var settings = tool.Template ?? throw new InvalidDataException("缺少模板定位設定。");
        if (reference is null) throw new InvalidDataException("模板定位需要標準影像。");
        var found = NativeMeasurementTools.LocateTemplate(candidate, reference, tool.Region, settings.ReferenceRegion,
            settings.MinimumScore, settings.MinimumPeakGap);
        Bitmap? overlay = null;
        if (render)
        {
            overlay = NativeInspector.Preview(candidate);
            try
            {
                using var graphics = Graphics.FromImage(overlay);
                using var pen = new Pen(Color.LimeGreen, 2);
                graphics.DrawRectangle(pen, found.X, found.Y, found.Width - 1, found.Height - 1);
            }
            catch { overlay.Dispose(); throw; }
        }
        var metrics = new List<ImageMeasurement>
        {
            new("定位 X", found.X, "px"), new("定位 Y", found.Y, "px"), new("匹配相似度", found.Score, "ratio")
        };
        if (calibration?.MetricScale is { } scale)
        {
            // 世界座標沿用影像軸向（X 向右、Y 向下）；未設定治具原點時僅以影像原點表示。
            var fixture = calibration.FixtureFrame;
            double originX = fixture?.OriginXPixels ?? 0;
            double originY = fixture?.OriginYPixels ?? 0;
            string frameName = fixture is null ? "影像原點" : "治具座標";
            double xMillimeters = RequireFiniteMillimeters((found.X - originX) * scale.MillimetersPerPixel);
            double yMillimeters = RequireFiniteMillimeters((found.Y - originY) * scale.MillimetersPerPixel);
            metrics.Add(new($"定位 X ({frameName})", xMillimeters, "mm"));
            metrics.Add(new($"定位 Y ({frameName})", yMillimeters, "mm"));
        }
        if (found.RunnerUpScore.HasValue) metrics.Add(new("次佳相似度", found.RunnerUpScore.Value, "ratio"));
        return new NativeToolResult(true, "模板唯一定位成功（未變換後續工具座標）。", [], overlay)
            { Measurements = metrics.ToArray() };
    }

    /// <summary>維持原有像素允收判定，並在有尺度時附加配對邊緣的 mm 距離。</summary>
    private static NativeToolResult Caliper(VisionImage candidate, InspectionTool tool, bool render,
        CalibrationVersion? calibration)
    {
        var settings = tool.Caliper ?? throw new InvalidDataException("缺少 Caliper 允收設定。");
        var result = NativeMeasurementTools.MeasureCaliper(candidate, tool.Region, settings.Axis,
            settings.FirstPolarity, settings.MinimumGradient, settings.MeasurePair);
        double value = settings.MeasurePair
            ? result.DistancePx ?? throw new InvalidDataException("缺少第二個有效邊緣。")
            : result.First.PositionPx;
        bool passed = value >= settings.MinimumPx && value <= settings.MaximumPx;
        double? distanceMillimeters = settings.MeasurePair && calibration?.MetricScale is { } scale
            ? RequireFiniteMillimeters(value * scale.MillimetersPerPixel)
            : null;
        var metrics = new List<ImageMeasurement>
        {
            new("第一邊緣位置", result.First.PositionPx, "px"),
            new("第一邊緣梯度", result.First.GradientDnPerPx, "DN/px")
        };
        if (result.Second is { } second)
        {
            metrics.Add(new("第二邊緣位置", second.PositionPx, "px"));
            metrics.Add(new("第二邊緣梯度", second.GradientDnPerPx, "DN/px"));
            metrics.Add(new("邊緣間距", value, "px"));
            if (distanceMillimeters.HasValue)
                metrics.Add(new("邊緣間距", distanceMillimeters.Value, "mm"));
        }
        Bitmap? overlay = null;
        if (render)
        {
            overlay = NativeInspector.Preview(candidate);
            try
            {
                var region = tool.Region ?? new Roi(0, 0, candidate.Width, candidate.Height);
                using var graphics = Graphics.FromImage(overlay);
                using var pen = new Pen(passed ? Color.LimeGreen : Color.OrangeRed, 2);
                void DrawEdge(double position)
                {
                    if (settings.Axis == CaliperAxis.Horizontal)
                        graphics.DrawLine(pen, (float)position, region.Y, (float)position, region.Y + region.Height - 1);
                    else graphics.DrawLine(pen, region.X, (float)position, region.X + region.Width - 1, (float)position);
                }
                DrawEdge(result.First.PositionPx);
                if (result.Second is { } other) DrawEdge(other.PositionPx);
            }
            catch { overlay.Dispose(); throw; }
        }
        return new NativeToolResult(passed, passed ? "像素量測符合允收範圍。" : "像素量測超出允收範圍。",
            [], overlay) { Measurements = metrics.ToArray() };
    }

    /// <summary>拒絕非有限的校正衍生公制量測，讓 Runtime 將工具記為 ERROR。</summary>
    private static double RequireFiniteMillimeters(double value) =>
        double.IsFinite(value) ? value : throw new InvalidDataException("公制換算結果非有限值。");
}
