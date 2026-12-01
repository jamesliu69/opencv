namespace VisionPro
{
    internal static class AiToolRules
    {
        internal static bool IsAi(ToolKind kind) => kind is ToolKind.AiClassification or ToolKind.AiObjectDetection or ToolKind.AiSegmentation or ToolKind.AiAnomalyDetection;

        internal static AiTaskKind Task(ToolKind kind) => kind switch
                                                          {
                                                              ToolKind.AiClassification   => AiTaskKind.Classification,
                                                              ToolKind.AiObjectDetection  => AiTaskKind.ObjectDetection,
                                                              ToolKind.AiSegmentation     => AiTaskKind.SemanticSegmentation,
                                                              ToolKind.AiAnomalyDetection => AiTaskKind.AnomalyDetection,
                                                              var _                       => throw new ArgumentException("不支援的 AI 工具類型。"),
                                                          };

        internal static void Validate(InspectionTool tool)
        {
            if(!IsAi(tool.Kind))
            {
                if(tool.Ai is not null)
                {
                    throw new ArgumentException("AI 分類設定與工具類型不符。");
                }
                return;
            }
            var ai = tool.Ai;

            if(ai is null || ai.ModelId == Guid.Empty || ai.ModelVersion < 1 || ai.ManifestSha256 is not { Length: 64 } || !ai.ManifestSha256.All(char.IsAsciiHexDigitUpper) || ai.AcceptedClass is < 0 or > 4095 || !double.IsFinite(ai.MinimumConfidence) || ai.MinimumConfidence is < 0 or > 1)
            {
                throw new ArgumentException($"工具「{tool.Name}」缺少有效模型、允收類別或信心門檻。");
            }

            if(tool.Kind == ToolKind.AiAnomalyDetection)
            {
                if(ai.MaximumAnomalyScore is not double maximum || !Ratio(maximum) || ai.AcceptedClass != 0 || ai.MinimumConfidence != 0 || ai.Count is not null || ai.Coverage is not null)
                {
                    throw new ArgumentException($"工具「{tool.Name}」的最大異常分數或任務欄位無效。");
                }
                return;
            }

            if(ai.MaximumAnomalyScore is not null)
            {
                throw new ArgumentException("非異常偵測工具不可設定最大異常分數。");
            }

            if(tool.Kind == ToolKind.AiObjectDetection)
            {
                if(ai.Count is not { } count || count.Minimum is < 0 or > 4096 || count.Maximum > 4096 || (count.Maximum != -1 && count.Maximum < count.Minimum) || !Ratio(count.NmsThreshold) || ai.Coverage is not null)
                {
                    throw new ArgumentException($"工具「{tool.Name}」的偵測數量或 NMS 設定無效。");
                }
            }
            else if(tool.Kind == ToolKind.AiSegmentation)
            {
                if(ai.Coverage is not { } coverage || !Ratio(coverage.Minimum) || !Ratio(coverage.Maximum) || coverage.Minimum > coverage.Maximum || ai.Count is not null)
                {
                    throw new ArgumentException($"工具「{tool.Name}」的分割面積比例設定無效。");
                }
            }
            else if(ai.Count is not null || ai.Coverage is not null)
            {
                throw new ArgumentException("分類工具不能包含物件數量或分割比例設定。");
            }
        }

        private static bool Ratio(double value) => double.IsFinite(value) && value is >= 0 and <= 1;

        internal static AiModelVersion Resolve(AiModelRepository? repository, InspectionTool tool)
        {
            var limits = tool.Ai ?? throw new InvalidDataException("缺少 AI 工具設定。");

            if(repository is null)
            {
                throw new InvalidOperationException("此執行環境沒有設定 AI 模型儲存庫。");
            }
            var model = repository.Load(limits.ModelId, limits.ModelVersion);

            if(!string.Equals(model.ManifestSha256, limits.ManifestSha256, StringComparison.Ordinal) || limits.AcceptedClass >= model.Settings.Labels.Length || model.Settings.TaskKind != Task(tool.Kind))
            {
                throw new InvalidDataException("Recipe 鎖定的模型 manifest 或允收類別不符。");
            }
            return model;
        }

        internal static NativeToolResult Execute(VisionImage candidate, InspectionTool tool, bool render, AiModelRepository? repository, CancellationToken token)
        {
            var limits = tool.Ai ?? throw new InvalidDataException("缺少 AI 分類設定。");
            var model  = Resolve(repository, tool);

            if(tool.Kind == ToolKind.AiObjectDetection)
            {
                return Detect(candidate, tool, render, repository!, model, limits, token);
            }

            if(tool.Kind == ToolKind.AiSegmentation)
            {
                return Segment(candidate, tool, render, repository!, model, limits, token);
            }

            if(tool.Kind == ToolKind.AiAnomalyDetection)
            {
                double maximum  = limits.MaximumAnomalyScore ?? throw new InvalidDataException("缺少異常分數允收門檻。");
                var    score    = AiClassifier.ScoreAnomaly(repository!, model, candidate, token, tool.Region);
                bool   accepted = AiAnomalyRules.IsAccepted(score, maximum);

                return new NativeToolResult(accepted, $"模型 {model.Name} v{model.Version}：異常分數 {score.Score:G9}；最大允收 {maximum:G9}；{(accepted ? "OK" : "NG")}。", [], render ? AiAnomalyRules.Render(candidate, score, maximum, tool.Region) : null)
                {
                    Measurements =
                    [
                        new ImageMeasurement("異常分數", score.Score,     "score") { LowerLimit = 0, UpperLimit = maximum, Result = accepted ? InspectionStatus.OK : InspectionStatus.NG },
                        new ImageMeasurement("推論耗時", score.ElapsedMs, "ms"),
                    ],
                };
            }
            var     result       = AiClassifier.Predict(repository!, model, candidate, token, tool.Region);
            bool    classOk      = result.ClassIndex == limits.AcceptedClass;
            bool    confidenceOk = result.Confidence >= limits.MinimumConfidence;
            bool    passed       = classOk && confidenceOk;
            string  detail       = $"模型 {model.Name} v{model.Version}：{result.Label}；信心 {result.Confidence:P2}；" + $"允收 {model.Settings.Labels[limits.AcceptedClass]}；最低信心 {limits.MinimumConfidence:P2}。";
            Bitmap? overlay      = null;

            if(render)
            {
                overlay = NativeInspector.Preview(candidate);

                try
                {
                    using var graphics = Graphics.FromImage(overlay);
                    using var pen      = new Pen(passed ? Color.LimeGreen : Color.OrangeRed, 2);
                    var       roi      = tool.Region ?? new Roi(0, 0, candidate.Width, candidate.Height);
                    graphics.DrawRectangle(pen, roi.X, roi.Y, roi.Width - 1, roi.Height - 1);
                }
                catch
                {
                    overlay.Dispose();
                    throw;
                }
            }

            return new NativeToolResult(passed, detail, [], overlay)
            {
                Measurements =
                [
                    new ImageMeasurement("分類索引",  result.ClassIndex, "index") { Nominal    = limits.AcceptedClass, LowerLimit     = limits.AcceptedClass, UpperLimit = limits.AcceptedClass, Result = classOk ? InspectionStatus.OK : InspectionStatus.NG },
                    new ImageMeasurement("AI 信心", result.Confidence, "ratio") { LowerLimit = limits.MinimumConfidence, UpperLimit = 1, Result                        = confidenceOk ? InspectionStatus.OK : InspectionStatus.NG },
                    new ImageMeasurement("推論耗時",  result.ElapsedMs,  "ms"),
                ],
            };
        }

        private static NativeToolResult Detect(VisionImage candidate, InspectionTool tool, bool render, AiModelRepository repository, AiModelVersion model, AiInspectionLimits limits, CancellationToken token)
        {
            var  settings = limits.Count!;
            var  result   = AiClassifier.Detect(repository, model, candidate, token, tool.Region, limits.MinimumConfidence, settings.NmsThreshold);
            var  objects  = result.Objects.Select(o => new AiObjectObservation(o.ClassIndex, o.Label, o.Confidence, o.Bounds.X, o.Bounds.Y, o.Bounds.Width, o.Bounds.Height)).ToArray();
            int  count    = objects.Count(o => o.ClassIndex == limits.AcceptedClass);
            bool passed   = AiSpatialRules.DetectionCount(result, limits.AcceptedClass, settings.Minimum, settings.Maximum);
            var  metrics  = new List<ImageMeasurement> { new("指定類別數量", count, "個") { LowerLimit = settings.Minimum, UpperLimit = settings.Maximum == -1 ? null : settings.Maximum, Result = passed ? InspectionStatus.OK : InspectionStatus.NG }, new("偵測物件總數", objects.Length, "個"), new("推論耗時", result.ElapsedMs, "ms") };

            foreach(IGrouping<int, AiObjectObservation> group in objects.GroupBy(o => o.ClassIndex))
            {
                metrics.Add(new ImageMeasurement($"類別 {group.Key}: {model.Settings.Labels[group.Key]}", group.Count(), "個"));
            }
            return new NativeToolResult(passed, $"模型 {model.Name} v{model.Version}：{model.Settings.Labels[limits.AcceptedClass]} 共 {count} 個；" + $"信心門檻 {limits.MinimumConfidence:P2}；NMS IoU {settings.NmsThreshold:F3}。", [], render ? AiSpatialRules.RenderDetection(candidate, result) : null) { Measurements = metrics.ToArray(), AiObjects = objects };
        }

        private static NativeToolResult Segment(VisionImage candidate, InspectionTool tool, bool render, AiModelRepository repository, AiModelVersion model, AiInspectionLimits limits, CancellationToken token)
        {
            AiCoverageLimits       settings = limits.Coverage!;
            AiSegmentationResult   result   = AiClassifier.Segment(repository, model, candidate, token, tool.Region, limits.MinimumConfidence);
            double                 coverage = AiSpatialRules.Coverage(result, limits.AcceptedClass);
            bool                   passed   = AiSpatialRules.SegmentationCoverage(result, limits.AcceptedClass, settings.Minimum, settings.Maximum);
            List<ImageMeasurement> metrics  = new() { new ImageMeasurement("指定類別覆蓋率", coverage, "ratio") { LowerLimit = settings.Minimum, UpperLimit = settings.Maximum, Result = coverage >= settings.Minimum && coverage <= settings.Maximum ? InspectionStatus.OK : InspectionStatus.NG }, new ImageMeasurement("低信心遮罩格數", result.UnknownCount, "個") { LowerLimit = 0, UpperLimit = 0, Result = result.UnknownCount == 0 ? InspectionStatus.OK : InspectionStatus.NG }, new ImageMeasurement("遮罩寬度", result.Width, "px"), new ImageMeasurement("遮罩高度", result.Height, "px"), new ImageMeasurement("推論耗時", result.ElapsedMs, "ms") };
            return new NativeToolResult(passed, $"模型 {model.Name} v{model.Version}：{model.Settings.Labels[limits.AcceptedClass]} 覆蓋率 {coverage:P2}；" + $"低信心遮罩格數 {result.UnknownCount}。", [], render ? AiSpatialRules.RenderSegmentation(candidate, result) : null) { Measurements = metrics.ToArray() };
        }
    }
}
