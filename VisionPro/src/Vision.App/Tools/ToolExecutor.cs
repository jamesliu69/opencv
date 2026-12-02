namespace VisionPro
{
    internal static class ToolExecutor
    {
        // Each implementation has an explicit revision independent of the Recipe version.
        internal static string Version(ToolKind kind) => kind switch
                                                         {
                                                             ToolKind.TemplateLocation or ToolKind.Caliper                                                                     => $"ABI2/{kind}/2",
                                                             ToolKind.AiClassification or ToolKind.AiObjectDetection or ToolKind.AiSegmentation or ToolKind.AiAnomalyDetection => $"ONNXRuntime/1.23.2/{kind}/1",
                                                             ToolKind.Barcode                                                                                                  => "ZXing.Net/0.16.9/1",
                                                             ToolKind.OcrText                                                                                                  => "Tesseract/5.2.0/2",
                                                             var _                                                                                                             => $"ABI2/{kind}/1",
                                                         };

        /// <summary>以既有工具版本加上已啟用的候選分割與工具內多步前處理版本供結果追溯。</summary>
        internal static string Version(InspectionTool tool)
        {
            bool segmentation  = tool.AutomaticRoi || tool.Advanced?.CandidateMaximumArea is not null;
            bool preprocessing = tool.PreprocessingSteps is not null;

            if(segmentation || preprocessing)
            {
                var original = tool with { AutomaticRoi = false, PreprocessingSteps = null, Advanced = tool.Advanced is { } settings ? settings with { CandidateMaximumArea = null } : null };
                return Version(original) + (segmentation ? "/Segmentation1" : "") + (preprocessing ? "/Preprocessing1" : "");
            }
            return tool.Kind == ToolKind.BlobAnalysis && tool.Advanced is { } a && AdvancedToolRules.IsContourDetail(a.Metric) ? "ABI2/BlobAnalysis/ContourDetails1" : tool.Position is not null ? Version(tool with { Position = null }) + "/Position1" : tool.Shapes is not null ? $"ABI2/{tool.Kind}/Mask1" : tool.Kind == ToolKind.TemplateLocation && tool.Template?.Pattern is not null ? "ABI2/TemplateLocation/3" : Version(tool.Kind);
        }

        /// <summary>依序執行工具的各 ROI，彙總結果與校正量測；單一分割工具可選擇階段影像。</summary>
        internal static NativeToolResult Execute(VisionImage candidate, VisionImage? reference, InspectionTool tool, bool render, AiModelRepository? models = null, CancellationToken token = default(CancellationToken), PlanarCalibrationVersion? planar = null, OcrDataRepository? ocr = null, string serial = "", string lot = "", CalibrationVersion? calibration = null, SegmentationPreviewStage? previewStage = null)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            ArgumentNullException.ThrowIfNull(tool);

            if(tool.AutomaticRoi && !AdvancedToolRules.SupportsSegmentationPreview(tool))
            {
                throw new InvalidDataException("自動 ROI 僅支援單一矩形檢區的候選量測工具。");
            }

            if(previewStage is { } stage)
            {
                if(!render || !Enum.IsDefined(stage) || !AdvancedToolRules.SupportsSegmentationPreview(tool))
                {
                    throw new InvalidDataException("分割階段預覽僅支援單一矩形檢區的候選量測工具。");
                }
                AdvancedLimits settings = tool.Advanced ?? throw new InvalidDataException("缺少進階量測規格。");
                token.ThrowIfCancellationRequested();
                using VisionImage preview = NativeAdvancedTools.PreviewSegmentation(candidate, tool.Region, tool.Threshold, settings.Dark, tool.MinArea, stage, settings.CandidateMaximumArea ?? int.MaxValue);
                NativeToolResult  result;

                try
                {
                    result = Execute(candidate, reference, tool, false, models, token, planar, ocr, serial, lot, calibration);
                }
                catch(InvalidDataException error)
                {
                    result = new NativeToolResult(false, error.Message, [], null) { StatusOverride = InspectionStatus.ERROR, ErrorCode = InspectionErrorCodes.ToolError };
                }
                token.ThrowIfCancellationRequested();
                return result with { Overlay = NativeInspector.Preview(preview) };
            }

            if(tool.Shapes is { } shapes)
            {
                if(tool.Regions is not null)
                {
                    throw new InvalidDataException("幾何遮罩與有序矩形 ROI 不可並用。");
                }
                return NativeRoiMask.Inspect(candidate, reference, tool, shapes, render);
            }

            if(tool.Regions is not { } regions)
            {
                return ExecuteSingle(candidate, reference, tool, render, models, token, planar, ocr, serial, lot, calibration);
            }

            if(regions.Count is < 2 or > 64 || regions.Any(region => region is null || !region.Fits(int.MaxValue, int.MaxValue)) || tool.Region != regions[0])
            {
                throw new InvalidDataException("工具 ROI 清單必須包含 2 至 64 個區域，且首項須與 Region 相同。");
            }

            if(!RecipeRepository.SupportsOrderedRegions(tool.Kind))
            {
                throw new InvalidDataException("此工具類型不支援多 ROI。");
            }
            return ExecuteMultiple(candidate, reference, tool, regions, render, models, token, planar, ocr, serial, lot, calibration);
        }

        /// <summary>依單一 ROI 保留各工具既有的原生呼叫與量測路徑。</summary>
        private static NativeToolResult ExecuteSingle(VisionImage candidate, VisionImage? reference, InspectionTool tool, bool render, AiModelRepository? models, CancellationToken token, PlanarCalibrationVersion? planar, OcrDataRepository? ocr, string serial, string lot, CalibrationVersion? calibration)
        {
            return tool.Kind switch
                   {
                       ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference                                                      => NativeInspector.Inspect(candidate, reference, tool, render),
                       ToolKind.ImageQuality                                                                                              => Quality(candidate, tool, render),
                       ToolKind.QrCode                                                                                                    => Qr(candidate, tool, render),
                       ToolKind.TemplateLocation                                                                                          => Locate(candidate, reference, tool, render, calibration),
                       ToolKind.FeatureLocation                                                                                           => LocateFeature(candidate, reference, tool, render),
                       ToolKind.Registration                                                                                              => RegistrationRules.Execute(candidate, reference, tool, render),
                       ToolKind.Caliper                                                                                                   => Caliper(candidate, tool, render, planar, calibration),
                       ToolKind.RingMeasurement or ToolKind.EdgePairMeasurement or ToolKind.ContourArea                                   => CompositeToolRules.Execute(candidate, tool, render, planar),
                       ToolKind.BlobAnalysis or ToolKind.LineFit or ToolKind.CircleFit or ToolKind.EllipseFit or ToolKind.ColorDifference => Advanced(candidate, reference, tool, render),
                       ToolKind.AiClassification or ToolKind.AiObjectDetection or ToolKind.AiSegmentation or ToolKind.AiAnomalyDetection  => AiToolRules.Execute(candidate, tool, render, models, token),
                       ToolKind.Barcode                                                                                                   => IndustrialTextRules.Barcode(candidate, tool, render, serial, lot),
                       ToolKind.OcrText                                                                                                   => IndustrialTextRules.Ocr(candidate, tool, render, ocr),
                       var _                                                                                                              => throw new InvalidDataException("不支援的檢測工具。"),
                   };
        }

        /// <summary>逐區執行既有單 ROI 工具，彙整執行錯誤並釋放已建立的疊圖。</summary>
        private static NativeToolResult ExecuteMultiple(VisionImage candidate, VisionImage? reference, InspectionTool tool, IReadOnlyList<Roi> regions, bool render, AiModelRepository? models, CancellationToken token, PlanarCalibrationVersion? planar, OcrDataRepository? ocr, string serial, string lot, CalibrationVersion? calibration)
        {
            List<NativeToolResult> results = new(regions.Count);

            try
            {
                for(int i = 0; i < regions.Count; i++)
                {
                    token.ThrowIfCancellationRequested();

                    try
                    {
                        results.Add(ExecuteSingle(candidate, reference, tool with { Region = regions[i], Regions = null }, render, models, token, planar, ocr, serial, lot, calibration));
                    }
                    catch(Exception error) when(error is not (OutOfMemoryException or OperationCanceledException or TimeoutException))
                    {
                        results.Add(new NativeToolResult(false, error.Message, [], null) { StatusOverride = InspectionStatus.ERROR, ErrorCode = InspectionErrorCodes.ToolError });
                    }
                }
                ImageMeasurement[] measurements = results.SelectMany((result, index) => (result.Measurements ?? []).Select(measurement => measurement with { Name = $"{measurement.Name} [ROI {index + 1}]" })).ToArray();
                CodeObservation[]? codes        = results.Any(result => result.Codes is not null) ? results.SelectMany(result => result.Codes ?? []).ToArray() : null;
                string             detail       = string.Join("；", results.Select((result, index) => $"ROI {index + 1} {result.StatusOverride ?? (result.Passed ? InspectionStatus.OK : InspectionStatus.NG)}：{result.Note}"));
                return new NativeToolResult(results.All(result => result.Passed) && results.All(result => result.StatusOverride is null), detail, results.SelectMany(result => result.Findings).ToArray(), render ? RenderMultipleOverlay(candidate, regions, results) : null) { StatusOverride = results.Any(result => result.StatusOverride == InspectionStatus.ERROR) ? InspectionStatus.ERROR : null, Measurements = measurements.Length == 0 ? null : measurements, Codes = codes };
            }
            finally
            {
                foreach(NativeToolResult result in results)
                {
                    result.Overlay?.Dispose();
                }
            }
        }

        /// <summary>以完整影像為底圖標示所有 ROI、缺陷與 QR 角點。</summary>
        private static Bitmap RenderMultipleOverlay(VisionImage candidate, IReadOnlyList<Roi> regions, IReadOnlyList<NativeToolResult> results)
        {
            Bitmap bitmap = results.FirstOrDefault(result => result.Overlay is not null)?.Overlay is { } first ? new Bitmap(first) : NativeInspector.Preview(candidate);

            try
            {
                using Graphics graphics   = Graphics.FromImage(bitmap);
                using Pen      regionPen  = new(Color.Gold, 2);
                using Pen      findingPen = new(Color.OrangeRed, 2);
                using Pen      decodedPen = new(Color.LimeGreen, 2);

                foreach(Roi region in regions)
                {
                    int x      = Math.Clamp(region.X, 0, candidate.Width);
                    int y      = Math.Clamp(region.Y, 0, candidate.Height);
                    int right  = (int)Math.Clamp((long)region.X + region.Width,  0, candidate.Width);
                    int bottom = (int)Math.Clamp((long)region.Y + region.Height, 0, candidate.Height);

                    if(right > x && bottom > y)
                    {
                        graphics.DrawRectangle(regionPen, x, y, right - x - 1, bottom - y - 1);
                    }
                }

                foreach(Finding finding in results.SelectMany(result => result.Findings))
                {
                    graphics.DrawRectangle(findingPen, finding.X, finding.Y, finding.Width - 1, finding.Height - 1);
                }

                foreach(CodeObservation code in results.SelectMany(result => result.Codes ?? []))
                {
                    if(code.Corners.Length != 4)
                    {
                        continue;
                    }
                    PointF[] points = code.Corners.Select(point => new PointF(point.X, point.Y)).ToArray();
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

        /// <summary>拒絕非有限的校正衍生公制量測，讓 Runtime 將工具記為 ERROR。</summary>
        private static double RequireFiniteMillimeters(double value) => double.IsFinite(value) ? value : throw new InvalidDataException("公制換算結果非有限值。");

        private static NativeToolResult Quality(VisionImage candidate, InspectionTool tool, bool render)
        {
            QualityLimits       limits  = tool.Quality ?? throw new InvalidDataException("缺少影像品質允收設定。");
            ImageQualityMetrics quality = NativeQualityCodes.Measure(candidate, tool.Region);

            if(quality.BitDepth != limits.BitDepth)
            {
                throw new InvalidDataException($"品質工具需要 {limits.BitDepth}-bit 影像，實際為 {quality.BitDepth}-bit。");
            }
            List<string> failures = new();

            if(quality.Mean < limits.MinMean || quality.Mean > limits.MaxMean)
            {
                failures.Add("平均亮度超限");
            }

            if(quality.StandardDeviation < limits.MinStdDev)
            {
                failures.Add("灰階對比不足");
            }

            if(quality.LaplacianVariance < limits.MinLaplacianVariance)
            {
                failures.Add("清晰度不足");
            }
            ImageMeasurement[] metrics = new ImageMeasurement[] { new("位元深度", quality.BitDepth, "bit"), new("平均亮度", quality.Mean, "DN"), new("灰階標準差", quality.StandardDeviation, "DN"), new("最低灰階", quality.Minimum, "DN"), new("最高灰階", quality.Maximum, "DN"), new("Laplacian 變異數", quality.LaplacianVariance, "DN²") };
            return new NativeToolResult(failures.Count == 0, failures.Count == 0 ? "影像品質符合允收設定。" : string.Join("；", failures), [], render ? NativeInspector.Preview(candidate) : null) { Measurements = metrics };
        }

        private static NativeToolResult Qr(VisionImage candidate, InspectionTool tool, bool render)
        {
            QrLimits          limits  = tool.Qr ?? throw new InvalidDataException("缺少 QR 允收設定。");
            QrDetectionResult result  = NativeQualityCodes.DetectQr(candidate, tool.Region);
            int               decoded = result.Codes.Count(c => c.IsDecoded);
            bool              countOk = decoded                    >= limits.MinDecoded && (limits.MaxDecoded == -1 || decoded <= limits.MaxDecoded);
            bool              textOk  = limits.ExpectedText.Length == 0 || result.Codes.All(c => string.Equals(c.Text, limits.ExpectedText, StringComparison.Ordinal));
            bool              passed  = result.Status              == QrDetectionStatus.Decoded && countOk && textOk;

            string note = result.Status switch
                          {
                              QrDetectionStatus.Absent    => "未偵測到 QR。",
                              QrDetectionStatus.Undecoded => "有 QR 未能解碼。",
                              var _                       => !countOk ? "QR 數量超出允收範圍。" : !textOk ? "QR 內容不符。" : "QR 內容及數量符合允收設定。",
                          };
            return new NativeToolResult(passed, note, [], render ? NativeQualityCodes.RenderQr(candidate, result) : null) { Measurements = [new ImageMeasurement("偵測 QR", result.Codes.Length, "個"), new ImageMeasurement("已解碼 QR", decoded, "個")], Codes = result.Codes.Select(c => new CodeObservation(c.Text, c.Corners.Select(p => new CodeCorner(p.X, p.Y)).ToArray())).ToArray() };
        }

        private static NativeToolResult LocateFeature(VisionImage candidate, VisionImage? reference, InspectionTool tool, bool render)
        {
            FeatureLocationLimits f = tool.Feature ?? throw new InvalidDataException("缺少特徵定位設定。");

            if(reference is null)
            {
                throw new InvalidDataException("特徵定位需要標準影像。");
            }
            FeatureLocation match = NativeFeatureLocation.Locate(candidate, reference, tool.Region, f.ReferenceRegion, f.Detector, f.Matcher, f.MaximumFeatures, f.RatioThreshold, f.MinimumInliers, f.MinimumInlierRatio, f.MaximumReprojectionError);

            List<ImageMeasurement> measurements = new()
            {
                new ImageMeasurement("基準特徵數", match.ReferenceFeatures, "個"), new ImageMeasurement("搜尋特徵數", match.CandidateFeatures, "個"), new ImageMeasurement("雙向匹配數",   match.Matches, "個"), new ImageMeasurement("內點數",     match.Inliers, "個") { LowerLimit = f.MinimumInliers, Result = InspectionStatus.OK }, new ImageMeasurement("內點比例", match.InlierRatio, "ratio") { LowerLimit = f.MinimumInlierRatio, Result = InspectionStatus.OK }, new ImageMeasurement("重投影 RMS", match.RmsErrorPx, "px") { UpperLimit = f.MaximumReprojectionError, Result = InspectionStatus.OK }, new ImageMeasurement("基準覆蓋率", match.ReferenceCoverage, "ratio"), new ImageMeasurement("搜尋覆蓋率", match.CandidateCoverage, "ratio"), new ImageMeasurement("H00", match.H00, "ratio"), new ImageMeasurement("H01", match.H01, "ratio"),
                new ImageMeasurement("H02",   match.H02,               "px"), new ImageMeasurement("H10",  match.H10,               "ratio"), new ImageMeasurement("H11", match.H11,     "ratio"), new ImageMeasurement("H12", match.H12,     "px"), new ImageMeasurement("H20",                                                                 match.H20,         "1/px"), new ImageMeasurement("H21",                                                                          match.H21,        "1/px"), new ImageMeasurement("H22",                                                                           match.H22,               "ratio"),
            };
            bool passed = PositionRules.Append(tool, measurements, match.CenterX, match.CenterY);

            for(int i = 0; i < match.Corners.Length; i++)
            {
                measurements.Add(new ImageMeasurement($"定位角點 {i + 1} X", match.Corners[i].X, "px"));
                measurements.Add(new ImageMeasurement($"定位角點 {i + 1} Y", match.Corners[i].Y, "px"));
            }
            Bitmap? overlay = null;

            if(render)
            {
                overlay = NativeInspector.Preview(candidate);

                try
                {
                    using Graphics graphics = Graphics.FromImage(overlay);
                    using Pen      pen      = new(passed ? Color.LimeGreen : Color.Red, 2);
                    graphics.DrawPolygon(pen, match.Corners);
                    graphics.DrawLine(pen, (float)match.CenterX - 5, (float)match.CenterY, (float)match.CenterX + 5, (float)match.CenterY);
                    graphics.DrawLine(pen, (float)match.CenterX,     (float)match.CenterY                       - 5, (float)match.CenterX, (float)match.CenterY + 5);
                }
                catch
                {
                    overlay.Dispose();
                    throw;
                }
            }
            return new NativeToolResult(passed, passed ? "特徵定位與平面幾何驗證成功（不建立 Fixture）。" : "定位中心超出允收。", [], overlay) { Measurements = measurements.ToArray() };
        }

        /// <summary>輸出模板像素定位、位置允收、可用的 mm 座標與相似度。</summary>
        private static NativeToolResult Locate(VisionImage candidate, VisionImage? reference, InspectionTool tool, bool render, CalibrationVersion? calibration)
        {
            TemplateLimits settings = tool.Template ?? throw new InvalidDataException("缺少模板定位設定。");

            if(reference is null)
            {
                throw new InvalidDataException("模板定位需要標準影像。");
            }

            if(settings.Pattern is { } pattern)
            {
                return LocatePattern(candidate, reference, tool, settings, pattern, render);
            }
            TemplateLocation       found   = NativeMeasurementTools.LocateTemplate(candidate, reference, tool.Region, settings.ReferenceRegion, settings.MinimumScore, settings.MinimumPeakGap);
            List<ImageMeasurement> centers = new();
            bool                   passed  = PositionRules.Append(tool, centers, found.X + (found.Width - 1) / 2d, found.Y + (found.Height - 1) / 2d);
            Bitmap?                overlay = null;

            if(render)
            {
                overlay = NativeInspector.Preview(candidate);

                try
                {
                    using Graphics graphics = Graphics.FromImage(overlay);
                    using Pen      pen      = new(passed ? Color.LimeGreen : Color.Red, 2);
                    graphics.DrawRectangle(pen, found.X, found.Y, found.Width - 1, found.Height - 1);
                }
                catch
                {
                    overlay.Dispose();
                    throw;
                }
            }
            List<ImageMeasurement> metrics = new() { new ImageMeasurement("定位 X", found.X, "px"), new ImageMeasurement("定位 Y", found.Y, "px"), new ImageMeasurement("匹配相似度", found.Score, "ratio") };

            if(found.RunnerUpScore.HasValue)
            {
                metrics.Add(new ImageMeasurement("次佳相似度", found.RunnerUpScore.Value, "ratio"));
            }

            if(tool.Position is not null)
            {
                metrics.AddRange(centers);
            }

            if(calibration?.MetricScale is { } scale)
            {
                // 世界座標沿用影像軸向（X 向右、Y 向下）；未設定治具原點時僅以影像原點表示。
                FixtureFrame? fixture   = calibration.FixtureFrame;
                double        originX   = fixture?.OriginXPixels ?? 0;
                double        originY   = fixture?.OriginYPixels ?? 0;
                string        frameName = fixture is null ? "影像原點" : "治具座標";
                metrics.Add(new ImageMeasurement($"定位 X ({frameName})", RequireFiniteMillimeters((found.X - originX) * scale.MillimetersPerPixel), "mm"));
                metrics.Add(new ImageMeasurement($"定位 Y ({frameName})", RequireFiniteMillimeters((found.Y - originY) * scale.MillimetersPerPixel), "mm"));
            }
            Point offset = new(found.X - settings.ReferenceRegion.X, found.Y - settings.ReferenceRegion.Y);

            if(settings.EstablishFixture)
            {
                metrics.Add(new ImageMeasurement("Fixture X 位移", offset.X, "px"));
                metrics.Add(new ImageMeasurement("Fixture Y 位移", offset.Y, "px"));
            }
            return new NativeToolResult(passed, !passed ? "定位中心超出允收。" : settings.EstablishFixture ? "模板定位成功，已建立平移 Fixture。" : "模板唯一定位成功。", [], overlay) { Measurements = metrics.ToArray(), FixtureOffset = settings.EstablishFixture ? offset : null };
        }

        private static NativeToolResult LocatePattern(VisionImage candidate, VisionImage reference, InspectionTool tool, TemplateLimits settings, PatternSearchLimits pattern, bool render)
        {
            RecipeRepository.ValidatePattern(tool, settings);
            PatternLocation        found      = NativePatternLocation.Locate(candidate, reference, tool.Region, settings.ReferenceRegion, pattern.MinimumAngle, pattern.MaximumAngle, pattern.AngleStep, pattern.MinimumScale, pattern.MaximumScale, pattern.ScaleStep, settings.MinimumScore, settings.MinimumPeakGap);
            bool                   angleOk    = found.AngleDegrees >= pattern.AcceptedMinimumAngle && found.AngleDegrees <= pattern.AcceptedMaximumAngle;
            bool                   scaleOk    = found.Scale        >= pattern.AcceptedMinimumScale && found.Scale        <= pattern.AcceptedMaximumScale;
            bool                   passed     = angleOk                                            && scaleOk;
            List<ImageMeasurement> metrics    = new() { new ImageMeasurement("匹配相似度", found.Score, "ratio"), new ImageMeasurement("定位角度", found.AngleDegrees, "deg") { LowerLimit = pattern.AcceptedMinimumAngle, UpperLimit = pattern.AcceptedMaximumAngle, Result = angleOk ? InspectionStatus.OK : InspectionStatus.NG }, new ImageMeasurement("定位比例", found.Scale, "ratio") { LowerLimit = pattern.AcceptedMinimumScale, UpperLimit = pattern.AcceptedMaximumScale, Result = scaleOk ? InspectionStatus.OK : InspectionStatus.NG }, new ImageMeasurement("仿射 M00", found.M00, "ratio"), new ImageMeasurement("仿射 M01", found.M01, "ratio"), new ImageMeasurement("仿射 M02", found.M02, "px"), new ImageMeasurement("仿射 M10", found.M10, "ratio"), new ImageMeasurement("仿射 M11", found.M11, "ratio"), new ImageMeasurement("仿射 M12", found.M12, "px") };
            bool                   positionOk = PositionRules.Append(tool, metrics, found.CenterX, found.CenterY);
            passed &= positionOk;

            for(int i = 0; i < found.Corners.Length; ++i)
            {
                metrics.Add(new ImageMeasurement($"定位角點 {i + 1} X", found.Corners[i].X, "px"));
                metrics.Add(new ImageMeasurement($"定位角點 {i + 1} Y", found.Corners[i].Y, "px"));
            }

            if(found.RunnerUpScore is double runner)
            {
                metrics.Add(new ImageMeasurement("次佳相似度", runner, "ratio"));
            }
            Point? offset = null;

            if(settings.EstablishFixture)
            {
                if(!passed || found.AngleDegrees != 0 || found.Scale != 1 || found.M00 != 1 || found.M11 != 1 || found.M01 != 0 || found.M10 != 0 || found.M02 != Math.Truncate(found.M02) || found.M12 != Math.Truncate(found.M12))
                {
                    throw new InvalidDataException("非有效整像素平移不可建立 Fixture。");
                }
                offset = new Point(checked((int)found.M02), checked((int)found.M12));
                metrics.Add(new ImageMeasurement("Fixture X 位移", offset.Value.X, "px"));
                metrics.Add(new ImageMeasurement("Fixture Y 位移", offset.Value.Y, "px"));
            }
            Bitmap? overlay = null;

            if(render)
            {
                overlay = NativeInspector.Preview(candidate);

                try
                {
                    using Graphics graphics = Graphics.FromImage(overlay);
                    using Pen      pen      = new(passed ? Color.LimeGreen : Color.Red, 2);
                    graphics.DrawPolygon(pen, found.Corners);
                    graphics.DrawLine(pen, (float)found.CenterX - 3, (float)found.CenterY, (float)found.CenterX + 3, (float)found.CenterY);
                    graphics.DrawLine(pen, (float)found.CenterX,     (float)found.CenterY                       - 3, (float)found.CenterX, (float)found.CenterY + 3);
                }
                catch
                {
                    overlay.Dispose();
                    throw;
                }
            }
            string note = passed ? offset.HasValue ? "定位符合允收，已建立平移 Fixture。" : "定位符合允收。" : string.Join("；", new[] { !angleOk ? "定位角度超出允收" : null, !scaleOk ? "定位比例超出允收" : null, !positionOk ? "定位中心超出允收" : null }.OfType<string>()) + "。";
            return new NativeToolResult(passed, note, [], overlay) { Measurements = metrics.ToArray(), FixtureOffset = offset };
        }

        /// <summary>維持像素／世界座標允收判定，並在有綁定校正尺度時附加配對邊緣的 mm 距離。</summary>
        private static NativeToolResult Caliper(VisionImage candidate, InspectionTool tool, bool render, PlanarCalibrationVersion? planar, CalibrationVersion? calibration)
        {
            CaliperLimits      settings   = tool.Caliper ?? throw new InvalidDataException("缺少 Caliper 允收設定。");
            CaliperMeasurement result     = NativeMeasurementTools.MeasureCaliper(candidate, tool.Region, settings.Axis, settings.FirstPolarity, settings.MinimumGradient, settings.MeasurePair);
            double             value      = settings.MeasurePair ? result.DistancePx ?? throw new InvalidDataException("缺少第二個有效邊緣。") : result.First.PositionPx;
            bool               passed     = value >= settings.MinimumPx && value <= settings.MaximumPx;
            Roi                region     = tool.Region ?? new Roi(0, 0, candidate.Width, candidate.Height);
            double?            distanceMm = null;

            if(settings.World is { } world)
            {
                if(planar is null || result.Second is not { } secondEdge)
                {
                    throw new InvalidDataException("實體平面間距需要校正及兩個邊緣。");
                }

                // Caliper averages profiles across the ROI; use actual edge positions on its center line.
                double      centerX     = region.X + (region.Width  - 1) / 2.0;
                double      centerY     = region.Y + (region.Height - 1) / 2.0;
                PlanarPoint first       = settings.Axis == CaliperAxis.Horizontal ? new PlanarPoint(result.First.PositionPx, centerY) : new PlanarPoint(centerX, result.First.PositionPx);
                PlanarPoint secondPoint = settings.Axis == CaliperAxis.Horizontal ? new PlanarPoint(secondEdge.PositionPx,   centerY) : new PlanarPoint(centerX, secondEdge.PositionPx);
                distanceMm = planar.Distance(first, secondPoint);
                passed     = distanceMm.Value >= world.Minimum && distanceMm.Value <= world.Maximum;
            }
            List<ImageMeasurement> metrics = new() { new ImageMeasurement("第一邊緣位置", result.First.PositionPx, "px") { LowerLimit = settings.MeasurePair ? null : settings.MinimumPx, UpperLimit = settings.MeasurePair ? null : settings.MaximumPx, Result = settings.MeasurePair ? null : passed ? InspectionStatus.OK : InspectionStatus.NG }, new ImageMeasurement("第一邊緣梯度", result.First.GradientDnPerPx, "DN/px") };

            if(result.Second is { } second)
            {
                metrics.Add(new ImageMeasurement("第二邊緣位置", second.PositionPx,      "px"));
                metrics.Add(new ImageMeasurement("第二邊緣梯度", second.GradientDnPerPx, "DN/px"));
                metrics.Add(new ImageMeasurement("邊緣間距",   value,                  "px") { LowerLimit = settings.World is null ? settings.MinimumPx : null, UpperLimit = settings.World is null ? settings.MaximumPx : null, Result = settings.World is null ? passed ? InspectionStatus.OK : InspectionStatus.NG : null });
            }

            if(settings.World is { } worldLimits && distanceMm.HasValue)
            {
                metrics.Add(new ImageMeasurement("校正中心線間距", distanceMm.Value, "mm") { Nominal = worldLimits.Nominal, LowerLimit = worldLimits.Minimum, UpperLimit = worldLimits.Maximum, Result = passed ? InspectionStatus.OK : InspectionStatus.NG });
            }

            // 綁定校正的公制尺度僅附加換算值，不改變像素允收判定。
            if(settings.World is null && settings.MeasurePair && calibration?.MetricScale is { } metricScale)
            {
                metrics.Add(new ImageMeasurement("邊緣間距", RequireFiniteMillimeters(value * metricScale.MillimetersPerPixel), "mm"));
            }
            Bitmap? overlay = null;

            if(render)
            {
                overlay = NativeInspector.Preview(candidate);

                try
                {
                    using Graphics graphics = Graphics.FromImage(overlay);
                    using Pen      pen      = new(passed ? Color.LimeGreen : Color.OrangeRed, 2);

                    void DrawEdge(double position)
                    {
                        if(settings.Axis == CaliperAxis.Horizontal)
                        {
                            graphics.DrawLine(pen, (float)position, region.Y, (float)position, region.Y + region.Height - 1);
                        }
                        else
                        {
                            graphics.DrawLine(pen, region.X, (float)position, region.X + region.Width - 1, (float)position);
                        }
                    }

                    DrawEdge(result.First.PositionPx);

                    if(result.Second is { } other)
                    {
                        DrawEdge(other.PositionPx);
                    }
                }
                catch
                {
                    overlay.Dispose();
                    throw;
                }
            }
            string unit = settings.World is null ? "像素" : "校正平面中心線";
            return new NativeToolResult(passed, passed ? $"{unit}量測符合允收範圍。" : $"{unit}量測超出允收範圍。", [], overlay) { Measurements = metrics.ToArray() };
        }

        /// <summary>共用候選分割、可選自動檢區與面積篩選後執行量測，疊圖保留輸入影像。</summary>
        private static NativeToolResult Advanced(VisionImage candidate, VisionImage? reference, InspectionTool tool, bool render)
        {
            AdvancedLimits     settings         = tool.Advanced ?? throw new InvalidDataException("缺少進階量測規格。");
            VisionImage        displayCandidate = candidate;
            Roi                detectedRegion   = tool.Region ?? new Roi(0, 0, candidate.Width, candidate.Height);
            using VisionImage? segmented        = tool.AutomaticRoi || settings.CandidateMaximumArea is not null ? NativeAdvancedTools.SegmentCandidates(candidate, tool.Region, tool.Threshold, settings.Dark, tool.MinArea, settings.CandidateMaximumArea ?? int.MaxValue, out detectedRegion) : null;

            if(segmented is not null)
            {
                if(!AdvancedToolRules.SupportsSegmentation(tool.Kind))
                {
                    throw new InvalidDataException("此工具不支援候選元件面積篩選。");
                }
                candidate = segmented;
                tool      = tool with { Threshold = 127, Region = tool.AutomaticRoi ? detectedRegion : tool.Region };
                settings  = settings with { Dark = false };
            }
            List<ImageMeasurement> metrics  = new();
            List<Finding>          findings = new();
            RectangleF?            bounds   = null;
            void Add(AdvancedMetric metric, double value) => metrics.Add(AdvancedToolRules.Measure(tool, metric, value));

            if(tool.Kind == ToolKind.BlobAnalysis)
            {
                BlobAnalysis result = NativeAdvancedTools.AnalyzeBlobs(candidate, tool.Region, tool.Threshold, settings.Dark, tool.MinArea);
                Add(AdvancedMetric.Count,     result.Count);
                Add(AdvancedMetric.TotalArea, result.TotalAreaPx);

                if(result.Count > 0)
                {
                    Add(AdvancedMetric.LargestArea,    result.LargestAreaPx);
                    Add(AdvancedMetric.Perimeter,      result.PerimeterPx);
                    Add(AdvancedMetric.Circularity,    result.Circularity);
                    Add(AdvancedMetric.Rectangularity, result.Rectangularity);
                    Add(AdvancedMetric.Solidity,       result.Solidity);
                    Add(AdvancedMetric.AspectRatio,    result.AspectRatio);
                    Add(AdvancedMetric.Holes,          result.HoleCount);
                    Add(AdvancedMetric.CenterX,        result.CentroidX);
                    Add(AdvancedMetric.CenterY,        result.CentroidY);
                    bounds = new RectangleF(result.X, result.Y, result.Width, result.Height);
                }

                if(AdvancedToolRules.IsContourDetail(settings.Metric))
                {
                    ContourDetails details = NativeAdvancedTools.AnalyzeContourDetails(candidate, tool.Region, tool.Threshold, settings.Dark, tool.MinArea);
                    Add(AdvancedMetric.ContourCount,   details.ContourCount);
                    Add(AdvancedMetric.HierarchyDepth, details.HierarchyDepth);

                    if(details.GeometryValid)
                    {
                        Add(AdvancedMetric.HullVertices,          details.HullVertices);
                        Add(AdvancedMetric.HullArea,              details.HullArea);
                        Add(AdvancedMetric.HullPerimeter,         details.HullPerimeter);
                        Add(AdvancedMetric.ApproximationVertices, details.ApproximationVertices);
                        Add(AdvancedMetric.DefectCount,           details.DefectCount);
                        Add(AdvancedMetric.MaximumDefectDepth,    details.MaximumDefectDepth);
                        Add(AdvancedMetric.RotatedMajor,          details.Major);
                        Add(AdvancedMetric.RotatedMinor,          details.Minor);

                        if(details.AngleValid)
                        {
                            Add(AdvancedMetric.RotatedAngle, details.Angle);
                        }
                    }
                }
            }
            else if(tool.Kind == ToolKind.ColorDifference)
            {
                ColorDifference result = NativeAdvancedTools.MeasureColorDifference(candidate, reference ?? throw new InvalidDataException("色差需要標準樣本。"), tool.Region);
                Add(AdvancedMetric.MeanDeltaE,    result.MeanDeltaE);
                Add(AdvancedMetric.MaximumDeltaE, result.MaximumDeltaE);
            }
            else
            {
                AdvancedShapeKind kind = tool.Kind switch
                                         {
                                             ToolKind.LineFit    => AdvancedShapeKind.Line,
                                             ToolKind.CircleFit  => AdvancedShapeKind.Circle,
                                             ToolKind.EllipseFit => AdvancedShapeKind.Ellipse,
                                             var _               => throw new InvalidDataException("不支援的形狀。"),
                                         };
                ShapeMeasurement shape = NativeAdvancedTools.MeasureShape(candidate, tool.Region, tool.Threshold, settings.Dark, tool.MinArea, kind);
                Add(AdvancedMetric.CenterX, shape.CenterX);
                Add(AdvancedMetric.CenterY, shape.CenterY);
                Add(AdvancedMetric.Major,   shape.MajorPx);
                Add(AdvancedMetric.Rms,     shape.RmsErrorPx);

                if(kind != AdvancedShapeKind.Circle)
                {
                    Add(AdvancedMetric.Angle, shape.AngleDegrees);
                }

                if(kind == AdvancedShapeKind.Ellipse)
                {
                    Add(AdvancedMetric.Minor, shape.MinorPx);
                }

                // Render a fitted axis/ellipse, not a misleading axis-aligned bounding rectangle.
                bool    ok           = metrics.Single(m => m.Result.HasValue).Result == InspectionStatus.OK;
                Bitmap? shapeOverlay = null;

                if(render)
                {
                    shapeOverlay = NativeInspector.Preview(displayCandidate);

                    try
                    {
                        using Graphics graphics = Graphics.FromImage(shapeOverlay);
                        using Pen      pen      = new(ok ? Color.LimeGreen : Color.OrangeRed, 2);
                        graphics.TranslateTransform((float)shape.CenterX, (float)shape.CenterY);
                        graphics.RotateTransform((float)shape.AngleDegrees);
                        float major = (float)shape.MajorPx, minor = (float)shape.MinorPx;

                        if(kind == AdvancedShapeKind.Line)
                        {
                            graphics.DrawLine(pen, -major / 2, 0, major / 2, 0);
                        }
                        else
                        {
                            graphics.DrawEllipse(pen, -major / 2, -minor / 2, major, minor);
                        }
                    }
                    catch
                    {
                        shapeOverlay.Dispose();
                        throw;
                    }
                }
                return new NativeToolResult(ok, ok ? "幾何量測符合允收範圍。" : "幾何量測超出允收範圍。", [], shapeOverlay) { Measurements = metrics.ToArray() };
            }
            ImageMeasurement? selected = metrics.SingleOrDefault(m => m.Result.HasValue);
            bool              passed   = selected?.Result == InspectionStatus.OK;

            if(!passed && bounds is { } box)
            {
                findings.Add(new Finding((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height, checked((int)metrics.Single(m => m.Name == "最大物件面積").Value)));
            }
            Bitmap? overlay = null;

            if(render)
            {
                overlay = NativeInspector.Preview(displayCandidate);

                try
                {
                    using Graphics graphics = Graphics.FromImage(overlay);
                    using Pen      pen      = new(passed ? Color.LimeGreen : Color.OrangeRed, 2);
                    Roi            region   = tool.Region ?? new Roi(0, 0, candidate.Width, candidate.Height);

                    if(bounds is { } b)
                    {
                        graphics.DrawRectangle(pen, b.X, b.Y, Math.Max(0, b.Width - 1), Math.Max(0, b.Height - 1));
                    }
                    else
                    {
                        graphics.DrawRectangle(pen, region.X, region.Y, region.Width - 1, region.Height - 1);
                    }
                }
                catch
                {
                    overlay.Dispose();
                    throw;
                }
            }
            return new NativeToolResult(passed, selected is null ? "沒有可量測的物件。" : passed ? "量測符合允收範圍。" : "量測超出允收範圍。", findings.ToArray(), overlay) { Measurements = metrics.ToArray() };
        }
    }
}
