namespace VisionPro;

/// <summary>集中執行工具演算法，並以每個 ROI 的個別結果合併工具判定。</summary>
internal static class ToolExecutor
{
    /// <summary>依序執行工具的各 ROI，彙總結果並可附加已發布校正的公制量測。</summary>
    internal static NativeToolResult Execute(VisionImage candidate, VisionImage? reference,
        InspectionTool tool, bool render, CalibrationVersion? calibration = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(tool);
        if (tool.Regions is not { } regions)
            return ExecuteSingle(candidate, reference, tool, render, calibration);
        if (regions.Count is < 1 or > 64 || regions.Any(region =>
                region is null || !region.Fits(int.MaxValue, int.MaxValue)) || tool.Region != regions[0])
            throw new InvalidDataException("工具 ROI 清單必須包含 1 至 64 個區域，且首項須與 Region 相同。");
        if (regions.Count == 1)
            return ExecuteSingle(candidate, reference, tool, render, calibration);
        if (tool.Kind is ToolKind.Caliper or ToolKind.TemplateLocation)
            throw new InvalidDataException("此工具類型不支援多 ROI。");
        return ExecuteMultiple(candidate, reference, tool, regions, render, calibration);
    }

    /// <summary>依單一 ROI 保留各工具既有的原生呼叫與量測路徑。</summary>
    private static NativeToolResult ExecuteSingle(VisionImage candidate, VisionImage? reference,
        InspectionTool tool, bool render, CalibrationVersion? calibration)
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

    /// <summary>逐區執行既有單 ROI 工具，彙整執行錯誤並釋放已建立的疊圖。</summary>
    private static NativeToolResult ExecuteMultiple(VisionImage candidate, VisionImage? reference,
        InspectionTool tool, IReadOnlyList<Roi> regions, bool render, CalibrationVersion? calibration)
    {
        var results = new List<NativeToolResult>(regions.Count);
        try
        {
            for (int i = 0; i < regions.Count; i++)
            {
                try
                {
                    results.Add(ExecuteSingle(candidate, reference,
                        tool with { Region = regions[i], Regions = null }, render, calibration));
                }
                catch (Exception error) when (error is not (OutOfMemoryException or
                    OperationCanceledException or TimeoutException))
                {
                    results.Add(new NativeToolResult(false, error.Message, [], null)
                        { StatusOverride = InspectionStatus.ERROR });
                }
            }
            var measurements = results.SelectMany((result, index) => (result.Measurements ?? [])
                .Select(measurement => measurement with { Name = $"{measurement.Name} [ROI {index + 1}]" }))
                .ToArray();
            var codes = results.Any(result => result.Codes is not null)
                ? results.SelectMany(result => result.Codes ?? []).ToArray() : null;
            string detail = string.Join("；", results.Select((result, index) =>
                $"ROI {index + 1} {(result.StatusOverride ?? (result.Passed ? InspectionStatus.OK : InspectionStatus.NG))}：{result.Note}"));
            return new NativeToolResult(results.All(result => result.Passed) &&
                results.All(result => result.StatusOverride is null), detail,
                results.SelectMany(result => result.Findings).ToArray(),
                render ? RenderMultipleOverlay(candidate, regions, results) : null)
            {
                StatusOverride = results.Any(result => result.StatusOverride == InspectionStatus.ERROR)
                    ? InspectionStatus.ERROR : null,
                Measurements = measurements.Length == 0 ? null : measurements,
                Codes = codes
            };
        }
        finally
        {
            foreach (var result in results) result.Overlay?.Dispose();
        }
    }

    /// <summary>以完整影像為底圖標示所有 ROI、缺陷與 QR 角點。</summary>
    private static Bitmap RenderMultipleOverlay(VisionImage candidate, IReadOnlyList<Roi> regions,
        IReadOnlyList<NativeToolResult> results)
    {
        Bitmap bitmap = results.FirstOrDefault(result => result.Overlay is not null)?.Overlay is { } first
            ? new Bitmap(first) : NativeInspector.Preview(candidate);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            using var regionPen = new Pen(Color.Gold, 2);
            using var findingPen = new Pen(Color.OrangeRed, 2);
            using var decodedPen = new Pen(Color.LimeGreen, 2);
            foreach (var region in regions)
            {
                int x = Math.Clamp(region.X, 0, candidate.Width);
                int y = Math.Clamp(region.Y, 0, candidate.Height);
                int right = (int)Math.Clamp((long)region.X + region.Width, 0, candidate.Width);
                int bottom = (int)Math.Clamp((long)region.Y + region.Height, 0, candidate.Height);
                if (right > x && bottom > y)
                    graphics.DrawRectangle(regionPen, x, y, right - x - 1, bottom - y - 1);
            }
            foreach (var finding in results.SelectMany(result => result.Findings))
                graphics.DrawRectangle(findingPen, finding.X, finding.Y,
                    finding.Width - 1, finding.Height - 1);
            foreach (var code in results.SelectMany(result => result.Codes ?? []))
            {
                if (code.Corners.Length != 4) continue;
                var points = code.Corners.Select(point => new PointF(point.X, point.Y)).ToArray();
                graphics.DrawPolygon(code.Text is null ? findingPen : decodedPen, points);
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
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
