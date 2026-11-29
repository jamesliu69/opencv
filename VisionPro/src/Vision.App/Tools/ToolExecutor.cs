namespace VisionPro;

internal static class ToolExecutor
{
    // Each implementation has an explicit revision independent of the Recipe version.
    internal static string Version(ToolKind kind) => kind switch
    {
        ToolKind.TemplateLocation or ToolKind.Caliper => $"ABI2/{kind}/2",
        ToolKind.AiClassification or ToolKind.AiObjectDetection or ToolKind.AiSegmentation or ToolKind.AiAnomalyDetection => $"ONNXRuntime/1.23.2/{kind}/1",
        ToolKind.Barcode => "ZXing.Net/0.16.9/1",
        ToolKind.OcrText => "Tesseract/5.2.0/2",
        _ => $"ABI2/{kind}/1"
    };

    internal static string Version(InspectionTool tool) =>
        tool.Kind == ToolKind.BlobAnalysis && tool.Advanced is { } a && AdvancedToolRules.IsContourDetail(a.Metric)
            ? "ABI2/BlobAnalysis/ContourDetails1" :
        tool.Position is not null ? Version(tool with { Position = null }) + "/Position1" :
        tool.Shapes is not null ? $"ABI2/{tool.Kind}/Mask1" :
        tool.Kind == ToolKind.TemplateLocation && tool.Template?.Pattern is not null
            ? "ABI2/TemplateLocation/3" : Version(tool.Kind);

    internal static NativeToolResult Execute(VisionImage candidate, VisionImage? reference,
        InspectionTool tool, bool render, AiModelRepository? models = null, CancellationToken token = default,
        PlanarCalibrationVersion? planar = null, OcrDataRepository? ocr = null, string serial = "", string lot = "")
    {
        if (tool.Shapes is { } shapes)
            return NativeRoiMask.Inspect(candidate, reference, tool, shapes, render);
        return tool.Kind switch
        {
            ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference =>
                NativeInspector.Inspect(candidate, reference, tool, render),
            ToolKind.ImageQuality => Quality(candidate, tool, render),
            ToolKind.QrCode => Qr(candidate, tool, render),
            ToolKind.TemplateLocation => Locate(candidate, reference, tool, render),
            ToolKind.FeatureLocation => LocateFeature(candidate, reference, tool, render),
            ToolKind.Registration => RegistrationRules.Execute(candidate, reference, tool, render),
            ToolKind.Caliper => Caliper(candidate, tool, render, planar),
            ToolKind.RingMeasurement or ToolKind.EdgePairMeasurement or ToolKind.ContourArea =>
                CompositeToolRules.Execute(candidate, tool, render, planar),
            ToolKind.BlobAnalysis or ToolKind.LineFit or ToolKind.CircleFit or ToolKind.EllipseFit or ToolKind.ColorDifference =>
                Advanced(candidate, reference, tool, render),
            ToolKind.AiClassification or ToolKind.AiObjectDetection or ToolKind.AiSegmentation or ToolKind.AiAnomalyDetection =>
                AiToolRules.Execute(candidate, tool, render, models, token),
            ToolKind.Barcode => IndustrialTextRules.Barcode(candidate, tool, render, serial, lot),
            ToolKind.OcrText => IndustrialTextRules.Ocr(candidate, tool, render, ocr),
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

    private static NativeToolResult LocateFeature(VisionImage candidate, VisionImage? reference, InspectionTool tool, bool render)
    {
        var f = tool.Feature ?? throw new InvalidDataException("缺少特徵定位設定。");
        if (reference is null) throw new InvalidDataException("特徵定位需要標準影像。");
        var match = NativeFeatureLocation.Locate(candidate, reference, tool.Region, f.ReferenceRegion,
            f.Detector, f.Matcher, f.MaximumFeatures, f.RatioThreshold, f.MinimumInliers,
            f.MinimumInlierRatio, f.MaximumReprojectionError);
        var measurements = new List<ImageMeasurement>
        {
            new("基準特徵數", match.ReferenceFeatures, "個"),
            new("搜尋特徵數", match.CandidateFeatures, "個"),
            new("雙向匹配數", match.Matches, "個"),
            new ImageMeasurement("內點數", match.Inliers, "個") { LowerLimit = f.MinimumInliers, Result = InspectionStatus.OK },
            new ImageMeasurement("內點比例", match.InlierRatio, "ratio") { LowerLimit = f.MinimumInlierRatio, Result = InspectionStatus.OK },
            new ImageMeasurement("重投影 RMS", match.RmsErrorPx, "px") { UpperLimit = f.MaximumReprojectionError, Result = InspectionStatus.OK },
            new("基準覆蓋率", match.ReferenceCoverage, "ratio"), new("搜尋覆蓋率", match.CandidateCoverage, "ratio"),
            new("H00", match.H00, "ratio"), new("H01", match.H01, "ratio"), new("H02", match.H02, "px"),
            new("H10", match.H10, "ratio"), new("H11", match.H11, "ratio"), new("H12", match.H12, "px"),
            new("H20", match.H20, "1/px"), new("H21", match.H21, "1/px"), new("H22", match.H22, "ratio")
        };
        bool passed = PositionRules.Append(tool, measurements, match.CenterX, match.CenterY);
        for (int i = 0; i < match.Corners.Length; i++)
        {
            measurements.Add(new($"定位角點 {i + 1} X", match.Corners[i].X, "px"));
            measurements.Add(new($"定位角點 {i + 1} Y", match.Corners[i].Y, "px"));
        }
        Bitmap? overlay = null;
        if (render)
        {
            overlay = NativeInspector.Preview(candidate);
            try
            {
                using var graphics = Graphics.FromImage(overlay);
                using var pen = new Pen(passed ? Color.LimeGreen : Color.Red, 2);
                graphics.DrawPolygon(pen, match.Corners);
                graphics.DrawLine(pen, (float)match.CenterX - 5, (float)match.CenterY, (float)match.CenterX + 5, (float)match.CenterY);
                graphics.DrawLine(pen, (float)match.CenterX, (float)match.CenterY - 5, (float)match.CenterX, (float)match.CenterY + 5);
            }
            catch { overlay.Dispose(); throw; }
        }
        return new NativeToolResult(passed, passed ? "特徵定位與平面幾何驗證成功（不建立 Fixture）。" : "定位中心超出允收。", [], overlay)
            { Measurements = measurements.ToArray() };
    }

    private static NativeToolResult Locate(VisionImage candidate, VisionImage? reference, InspectionTool tool, bool render)
    {
        var settings = tool.Template ?? throw new InvalidDataException("缺少模板定位設定。");
        if (reference is null) throw new InvalidDataException("模板定位需要標準影像。");
        if (settings.Pattern is { } pattern)
            return LocatePattern(candidate, reference, tool, settings, pattern, render);
        var found = NativeMeasurementTools.LocateTemplate(candidate, reference, tool.Region, settings.ReferenceRegion,
            settings.MinimumScore, settings.MinimumPeakGap);
        var centers = new List<ImageMeasurement>();
        bool passed = PositionRules.Append(tool, centers, found.X + (found.Width - 1) / 2d, found.Y + (found.Height - 1) / 2d);
        Bitmap? overlay = null;
        if (render)
        {
            overlay = NativeInspector.Preview(candidate);
            try
            {
                using var graphics = Graphics.FromImage(overlay);
                using var pen = new Pen(passed ? Color.LimeGreen : Color.Red, 2);
                graphics.DrawRectangle(pen, found.X, found.Y, found.Width - 1, found.Height - 1);
            }
            catch { overlay.Dispose(); throw; }
        }
        var metrics = new List<ImageMeasurement>
        {
            new("定位 X", found.X, "px"), new("定位 Y", found.Y, "px"), new("匹配相似度", found.Score, "ratio")
        };
        if (found.RunnerUpScore.HasValue) metrics.Add(new("次佳相似度", found.RunnerUpScore.Value, "ratio"));
        if (tool.Position is not null) metrics.AddRange(centers);
        Point offset = new(found.X - settings.ReferenceRegion.X, found.Y - settings.ReferenceRegion.Y);
        if (settings.EstablishFixture)
        {
            metrics.Add(new("Fixture X 位移", offset.X, "px"));
            metrics.Add(new("Fixture Y 位移", offset.Y, "px"));
        }
        return new NativeToolResult(passed, !passed ? "定位中心超出允收。" : settings.EstablishFixture ? "模板定位成功，已建立平移 Fixture。" : "模板唯一定位成功。", [], overlay)
            { Measurements = metrics.ToArray(), FixtureOffset = settings.EstablishFixture ? offset : null };
    }

    private static NativeToolResult LocatePattern(VisionImage candidate, VisionImage reference, InspectionTool tool,
        TemplateLimits settings, PatternSearchLimits pattern, bool render)
    {
        RecipeRepository.ValidatePattern(tool, settings);
        var found = NativePatternLocation.Locate(candidate, reference, tool.Region, settings.ReferenceRegion,
            pattern.MinimumAngle, pattern.MaximumAngle, pattern.AngleStep,
            pattern.MinimumScale, pattern.MaximumScale, pattern.ScaleStep,
            settings.MinimumScore, settings.MinimumPeakGap);
        bool angleOk = found.AngleDegrees >= pattern.AcceptedMinimumAngle && found.AngleDegrees <= pattern.AcceptedMaximumAngle;
        bool scaleOk = found.Scale >= pattern.AcceptedMinimumScale && found.Scale <= pattern.AcceptedMaximumScale;
        bool passed = angleOk && scaleOk;
        var metrics = new List<ImageMeasurement>
        {
            new("匹配相似度", found.Score, "ratio"),
            new ImageMeasurement("定位角度", found.AngleDegrees, "deg")
            {
                LowerLimit = pattern.AcceptedMinimumAngle, UpperLimit = pattern.AcceptedMaximumAngle,
                Result = angleOk ? InspectionStatus.OK : InspectionStatus.NG
            },
            new ImageMeasurement("定位比例", found.Scale, "ratio")
            {
                LowerLimit = pattern.AcceptedMinimumScale, UpperLimit = pattern.AcceptedMaximumScale,
                Result = scaleOk ? InspectionStatus.OK : InspectionStatus.NG
            },
            new("仿射 M00", found.M00, "ratio"), new("仿射 M01", found.M01, "ratio"),
            new("仿射 M02", found.M02, "px"), new("仿射 M10", found.M10, "ratio"),
            new("仿射 M11", found.M11, "ratio"), new("仿射 M12", found.M12, "px")
        };
        bool positionOk = PositionRules.Append(tool, metrics, found.CenterX, found.CenterY);
        passed &= positionOk;
        for (int i = 0; i < found.Corners.Length; ++i)
        {
            metrics.Add(new($"定位角點 {i + 1} X", found.Corners[i].X, "px"));
            metrics.Add(new($"定位角點 {i + 1} Y", found.Corners[i].Y, "px"));
        }
        if (found.RunnerUpScore is double runner) metrics.Add(new("次佳相似度", runner, "ratio"));
        Point? offset = null;
        if (settings.EstablishFixture)
        {
            if (!passed || found.AngleDegrees != 0 || found.Scale != 1 ||
                found.M00 != 1 || found.M11 != 1 || found.M01 != 0 || found.M10 != 0 ||
                found.M02 != Math.Truncate(found.M02) || found.M12 != Math.Truncate(found.M12))
                throw new InvalidDataException("非有效整像素平移不可建立 Fixture。");
            offset = new Point(checked((int)found.M02), checked((int)found.M12));
            metrics.Add(new("Fixture X 位移", offset.Value.X, "px"));
            metrics.Add(new("Fixture Y 位移", offset.Value.Y, "px"));
        }
        Bitmap? overlay = null;
        if (render)
        {
            overlay = NativeInspector.Preview(candidate);
            try
            {
                using var graphics = Graphics.FromImage(overlay);
                using var pen = new Pen(passed ? Color.LimeGreen : Color.Red, 2);
                graphics.DrawPolygon(pen, found.Corners);
                graphics.DrawLine(pen, (float)found.CenterX - 3, (float)found.CenterY,
                    (float)found.CenterX + 3, (float)found.CenterY);
                graphics.DrawLine(pen, (float)found.CenterX, (float)found.CenterY - 3,
                    (float)found.CenterX, (float)found.CenterY + 3);
            }
            catch { overlay.Dispose(); throw; }
        }
        string note = passed ? (offset.HasValue ? "定位符合允收，已建立平移 Fixture。" : "定位符合允收。")
            : string.Join("；", new[] { !angleOk ? "定位角度超出允收" : null, !scaleOk ? "定位比例超出允收" : null,
                !positionOk ? "定位中心超出允收" : null }.OfType<string>()) + "。";
        return new NativeToolResult(passed, note, [], overlay) { Measurements = metrics.ToArray(), FixtureOffset = offset };
    }

    private static NativeToolResult Caliper(VisionImage candidate, InspectionTool tool, bool render,
        PlanarCalibrationVersion? planar)
    {
        var settings = tool.Caliper ?? throw new InvalidDataException("缺少 Caliper 允收設定。");
        var result = NativeMeasurementTools.MeasureCaliper(candidate, tool.Region, settings.Axis,
            settings.FirstPolarity, settings.MinimumGradient, settings.MeasurePair);
        double value = settings.MeasurePair
            ? result.DistancePx ?? throw new InvalidDataException("缺少第二個有效邊緣。")
            : result.First.PositionPx;
        bool passed = value >= settings.MinimumPx && value <= settings.MaximumPx;
        var region = tool.Region ?? new Roi(0, 0, candidate.Width, candidate.Height);
        double? distanceMm = null;
        if (settings.World is { } world)
        {
            if (planar is null || result.Second is not { } secondEdge)
                throw new InvalidDataException("實體平面間距需要校正及兩個邊緣。");
            // Caliper averages profiles across the ROI; use actual edge positions on its center line.
            double centerX = region.X + (region.Width - 1) / 2.0;
            double centerY = region.Y + (region.Height - 1) / 2.0;
            PlanarPoint first = settings.Axis == CaliperAxis.Horizontal
                ? new(result.First.PositionPx, centerY) : new(centerX, result.First.PositionPx);
            PlanarPoint secondPoint = settings.Axis == CaliperAxis.Horizontal
                ? new(secondEdge.PositionPx, centerY) : new(centerX, secondEdge.PositionPx);
            distanceMm = planar.Distance(first, secondPoint);
            passed = distanceMm.Value >= world.Minimum && distanceMm.Value <= world.Maximum;
        }
        var metrics = new List<ImageMeasurement>
        {
            new ImageMeasurement("第一邊緣位置", result.First.PositionPx, "px")
            {
                LowerLimit = settings.MeasurePair ? null : settings.MinimumPx,
                UpperLimit = settings.MeasurePair ? null : settings.MaximumPx,
                Result = settings.MeasurePair ? null : passed ? InspectionStatus.OK : InspectionStatus.NG
            },
            new("第一邊緣梯度", result.First.GradientDnPerPx, "DN/px")
        };
        if (result.Second is { } second)
        {
            metrics.Add(new("第二邊緣位置", second.PositionPx, "px"));
            metrics.Add(new("第二邊緣梯度", second.GradientDnPerPx, "DN/px"));
            metrics.Add(new ImageMeasurement("邊緣間距", value, "px")
            {
                LowerLimit = settings.World is null ? settings.MinimumPx : null,
                UpperLimit = settings.World is null ? settings.MaximumPx : null,
                Result = settings.World is null ? passed ? InspectionStatus.OK : InspectionStatus.NG : null
            });
        }
        if (settings.World is { } worldLimits && distanceMm.HasValue)
            metrics.Add(new ImageMeasurement("校正中心線間距", distanceMm.Value, "mm")
            {
                Nominal = worldLimits.Nominal, LowerLimit = worldLimits.Minimum, UpperLimit = worldLimits.Maximum,
                Result = passed ? InspectionStatus.OK : InspectionStatus.NG
            });
        Bitmap? overlay = null;
        if (render)
        {
            overlay = NativeInspector.Preview(candidate);
            try
            {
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
        string unit = settings.World is null ? "像素" : "校正平面中心線";
        return new NativeToolResult(passed, passed ? $"{unit}量測符合允收範圍。" : $"{unit}量測超出允收範圍。",
            [], overlay) { Measurements = metrics.ToArray() };
    }

    private static NativeToolResult Advanced(VisionImage candidate, VisionImage? reference, InspectionTool tool, bool render)
    {
        var settings = tool.Advanced ?? throw new InvalidDataException("缺少進階量測規格。");
        var metrics = new List<ImageMeasurement>();
        var findings = new List<Finding>();
        RectangleF? bounds = null;
        void Add(AdvancedMetric metric, double value) => metrics.Add(AdvancedToolRules.Measure(tool, metric, value));
        if (tool.Kind == ToolKind.BlobAnalysis)
        {
            var result = NativeAdvancedTools.AnalyzeBlobs(candidate, tool.Region, tool.Threshold, settings.Dark, tool.MinArea);
            Add(AdvancedMetric.Count, result.Count);
            Add(AdvancedMetric.TotalArea, result.TotalAreaPx);
            if (result.Count > 0)
            {
                Add(AdvancedMetric.LargestArea, result.LargestAreaPx);
                Add(AdvancedMetric.Perimeter, result.PerimeterPx);
                Add(AdvancedMetric.Circularity, result.Circularity);
                Add(AdvancedMetric.Rectangularity, result.Rectangularity);
                Add(AdvancedMetric.Solidity, result.Solidity);
                Add(AdvancedMetric.AspectRatio, result.AspectRatio);
                Add(AdvancedMetric.Holes, result.HoleCount);
                Add(AdvancedMetric.CenterX, result.CentroidX);
                Add(AdvancedMetric.CenterY, result.CentroidY);
                bounds = new RectangleF(result.X, result.Y, result.Width, result.Height);
            }
            if (AdvancedToolRules.IsContourDetail(settings.Metric))
            {
                var details = NativeAdvancedTools.AnalyzeContourDetails(candidate, tool.Region, tool.Threshold, settings.Dark, tool.MinArea);
                Add(AdvancedMetric.ContourCount, details.ContourCount);
                Add(AdvancedMetric.HierarchyDepth, details.HierarchyDepth);
                if (details.GeometryValid)
                {
                    Add(AdvancedMetric.HullVertices, details.HullVertices);
                    Add(AdvancedMetric.HullArea, details.HullArea);
                    Add(AdvancedMetric.HullPerimeter, details.HullPerimeter);
                    Add(AdvancedMetric.ApproximationVertices, details.ApproximationVertices);
                    Add(AdvancedMetric.DefectCount, details.DefectCount);
                    Add(AdvancedMetric.MaximumDefectDepth, details.MaximumDefectDepth);
                    Add(AdvancedMetric.RotatedMajor, details.Major);
                    Add(AdvancedMetric.RotatedMinor, details.Minor);
                    if (details.AngleValid) Add(AdvancedMetric.RotatedAngle, details.Angle);
                }
            }
        }
        else if (tool.Kind == ToolKind.ColorDifference)
        {
            var result = NativeAdvancedTools.MeasureColorDifference(candidate,
                reference ?? throw new InvalidDataException("色差需要標準樣本。"), tool.Region);
            Add(AdvancedMetric.MeanDeltaE, result.MeanDeltaE);
            Add(AdvancedMetric.MaximumDeltaE, result.MaximumDeltaE);
        }
        else
        {
            var kind = tool.Kind switch
            {
                ToolKind.LineFit => AdvancedShapeKind.Line,
                ToolKind.CircleFit => AdvancedShapeKind.Circle,
                ToolKind.EllipseFit => AdvancedShapeKind.Ellipse,
                _ => throw new InvalidDataException("不支援的形狀。")
            };
            var shape = NativeAdvancedTools.MeasureShape(candidate, tool.Region, tool.Threshold, settings.Dark, tool.MinArea, kind);
            Add(AdvancedMetric.CenterX, shape.CenterX);
            Add(AdvancedMetric.CenterY, shape.CenterY);
            Add(AdvancedMetric.Major, shape.MajorPx);
            Add(AdvancedMetric.Rms, shape.RmsErrorPx);
            if (kind != AdvancedShapeKind.Circle) Add(AdvancedMetric.Angle, shape.AngleDegrees);
            if (kind == AdvancedShapeKind.Ellipse) Add(AdvancedMetric.Minor, shape.MinorPx);
            // Render a fitted axis/ellipse, not a misleading axis-aligned bounding rectangle.
            bool ok = metrics.Single(m => m.Result.HasValue).Result == InspectionStatus.OK;
            Bitmap? shapeOverlay = null;
            if (render)
            {
                shapeOverlay = NativeInspector.Preview(candidate);
                try
                {
                    using var graphics = Graphics.FromImage(shapeOverlay);
                    using var pen = new Pen(ok ? Color.LimeGreen : Color.OrangeRed, 2);
                    graphics.TranslateTransform((float)shape.CenterX, (float)shape.CenterY);
                    graphics.RotateTransform((float)shape.AngleDegrees);
                    float major = (float)shape.MajorPx, minor = (float)shape.MinorPx;
                    if (kind == AdvancedShapeKind.Line) graphics.DrawLine(pen, -major / 2, 0, major / 2, 0);
                    else graphics.DrawEllipse(pen, -major / 2, -minor / 2, major, minor);
                }
                catch { shapeOverlay.Dispose(); throw; }
            }
            return new NativeToolResult(ok, ok ? "幾何量測符合允收範圍。" : "幾何量測超出允收範圍。", [], shapeOverlay)
                { Measurements = metrics.ToArray() };
        }
        var selected = metrics.SingleOrDefault(m => m.Result.HasValue);
        bool passed = selected?.Result == InspectionStatus.OK;
        if (!passed && bounds is { } box)
            findings.Add(new Finding((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height,
                checked((int)metrics.Single(m => m.Name == "最大物件面積").Value)));
        Bitmap? overlay = null;
        if (render)
        {
            overlay = NativeInspector.Preview(candidate);
            try
            {
                using var graphics = Graphics.FromImage(overlay);
                using var pen = new Pen(passed ? Color.LimeGreen : Color.OrangeRed, 2);
                var region = tool.Region ?? new Roi(0, 0, candidate.Width, candidate.Height);
                if (bounds is { } b) graphics.DrawRectangle(pen, b.X, b.Y, Math.Max(0, b.Width - 1), Math.Max(0, b.Height - 1));
                else graphics.DrawRectangle(pen, region.X, region.Y, region.Width - 1, region.Height - 1);
            }
            catch { overlay.Dispose(); throw; }
        }
        return new NativeToolResult(passed, selected is null ? "沒有可量測的物件。" :
            passed ? "量測符合允收範圍。" : "量測超出允收範圍。", findings.ToArray(), overlay)
            { Measurements = metrics.ToArray() };
    }
}
