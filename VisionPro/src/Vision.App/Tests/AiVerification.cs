using System.Text;

namespace VisionPro
{
    /// <summary>驗證 ONNX 模型匯入、推論、版本完整性與發布前授權門控。</summary>
    internal static class AiVerification
    {
        internal static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "VisionPro-ai-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            try
            {
                string file = Path.Combine(root, "fixture.onnx");
                File.WriteAllBytes(file, FlattenModel(1, 1, 2));
                var shape = AiClassifier.Inspect(file);
                Require(shape == new AiModelShape("pixels", "scores", 2, 1, 1, 2), "ONNX metadata 不符。");
                var  settings   = new AiModelSettings("pixels", "scores", 2, 1, 1, 1f / 255, 0, AiOutputKind.Logits, "dark\nlight");
                var  repository = new AiModelRepository(Path.Combine(root, "AI"));
                VerifyImportRevocation(root, file, settings);
                Guid id         = Guid.NewGuid();
                var  v1         = repository.Import(id, "fixture", "test", "Self-authored verification fixture",                file, settings);
                var  v2         = repository.Import(id, "fixture", "test", "Self-authored verification fixture\r\nTest rights", file, settings with { OutputKind = AiOutputKind.Probabilities });
                Require(v1.Version == 1 && v2.Version == 2 && v1.Sha256 == v2.Sha256 && v1.ManifestSha256 != v2.ManifestSha256 && repository.Load(id, 1) == v1 && repository.Load(id, 2) == v2 && v2.License.Contains("\nTest rights", StringComparison.Ordinal) && repository.List().Count == 2, "不可變版本管理不符。");
                using var image = new Bitmap(2, 1);
                image.SetPixel(0, 0, Color.Black);
                image.SetPixel(1, 0, Color.White);
                var p = AiClassifier.Predict(repository, v1, image, CancellationToken.None);
                Require(p.ClassIndex == 1 && p.Label == "light" && Math.Abs(p.Confidence - 1 / (1 + Math.Exp(-1))) < 1e-6 && p.ElapsedMs >= 0, "實際 ONNX Flatten / Softmax 真值不符。");
                var prob = AiClassifier.Predict(repository, v2, image, CancellationToken.None);
                Require(prob.ClassIndex == 1 && Math.Abs(prob.Confidence - 1) < 1e-6, "機率輸出解讀不符。");
                image.SetPixel(0, 0, Color.White);
                image.SetPixel(1, 0, Color.Black);
                p = AiClassifier.Predict(repository, v1, image, CancellationToken.None);
                Require(p.ClassIndex == 0 && p.Label == "dark", "ONNX 推論未隨輸入像素改變。");
                using var cropped = new Bitmap(4, 1);
                cropped.SetPixel(0, 0, Color.White);
                cropped.SetPixel(1, 0, Color.Black);
                cropped.SetPixel(2, 0, Color.White);
                cropped.SetPixel(3, 0, Color.Black);
                Require(AiClassifier.Predict(repository, v1, cropped, CancellationToken.None, new Rectangle(1, 0, 2, 1)).ClassIndex == 1, "ROI 前處理不符。");
                ExpectInvalid(() => repository.Import(id, "invalid", "test", "self-authored", file, settings with { Width = 1 }));
                ExpectInvalid(() => AiClassifier.Predict(repository, v1 with { Settings = settings with { Scale = 1 } }, image, CancellationToken.None));
                ExpectInvalid(() => AiClassifier.Predict(repository, v1,                                                 image, CancellationToken.None, new Rectangle(-1, 0, 2, 1)));
                ExpectInvalid(() => AiClassifier.Interpret([float.NaN, 0], AiOutputKind.Logits));
                ExpectInvalid(() => AiClassifier.Interpret([0.1f, 0.2f],   AiOutputKind.Probabilities));
                using var cancelled = new CancellationTokenSource();
                cancelled.Cancel();

                try
                {
                    _ = AiClassifier.Predict(repository, v1, image, cancelled.Token);
                    throw new InvalidOperationException("已取消推論不應成功。");
                }
                catch(OperationCanceledException)
                {
                }

                // Native ABI path must preserve 8-bit data, including rejecting silent 16-bit conversion.
                using var native = NativeInspector.FromSamples([0, 255], 2, 1, 2, PixelFormatKind.Mono8);
                Require(AiClassifier.Predict(repository, v1, native, CancellationToken.None).ClassIndex == 1, "Native VisionImage 前處理結果不符。");
                using var mono16 = NativeInspector.FromSamples([0, 0, 255, 255], 2, 1, 4, PixelFormatKind.Mono16);
                ExpectInvalid(() => AiClassifier.Predict(repository, v1, mono16, CancellationToken.None));
                string rgbFile = Path.Combine(root, "rgb.onnx");
                File.WriteAllBytes(rgbFile, FlattenModel(3, 1, 1));
                var       rgb       = repository.Import(Guid.NewGuid(), "rgb", "test", "Self-authored", rgbFile, settings with { Width = 1, Channels = 3, LabelText = "red\ngreen\nblue", OutputKind = AiOutputKind.Probabilities });
                using var nativeRgb = NativeInspector.FromSamples([0, 0, 255], 1, 1, 3, PixelFormatKind.Bgr24);
                var       red       = AiClassifier.Predict(repository, rgb, nativeRgb, CancellationToken.None);
                Require(red.ClassIndex == 0 && red.Label == "red" && Math.Abs(red.Confidence - 1) < 1e-6, "BGR 來源轉 RGB NCHW 通道順序不符。");
                RunSpatial(repository, root);
                RunAnomaly(repository, root, v2);
                string version  = Path.Combine(root,    "AI", id.ToString("N"), "00000001");
                string manifest = Path.Combine(version, "manifest.xml");
                string original = File.ReadAllText(manifest);
                File.WriteAllText(manifest, original.Replace("fixture", "tampered", StringComparison.Ordinal));
                ExpectInvalid(() => repository.Load(id, 1));
                File.WriteAllText(manifest, original);
                string binary = Path.Combine(version, "model.onnx");

                using(var stream = new FileStream(binary, FileMode.Append, FileAccess.Write, FileShare.None))
                    stream.WriteByte(0);
                ExpectInvalid(() => repository.Load(id, 1));
                Require(repository.Load(id,             2) == v2, "舊版損壞不應污染另一個版本。");

                // UI initialization is exercised separately by MainForm.VerifyUi.
                // Constructing a WinForms control here installs a synchronization context
                // on the STA self-test thread and can deadlock subsequent synchronous
                // waits on asynchronous protocol tests.
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private static void RunSpatial(AiModelRepository repository, string root)
        {
            string detection = Path.Combine(root, "detect.onnx");
            File.WriteAllBytes(detection, DetectionModel());
            var dshape = AiClassifier.Inspect(detection);
            Require(dshape.TaskKind == AiTaskKind.ObjectDetection && dshape.CandidateCount == 4, "Detection metadata 不符。");
            var ds = new AiModelSettings("pixels", "scores", 6, 4, 1, .1f, 0, AiOutputKind.Probabilities, "A\nB") { TaskKind = AiTaskKind.ObjectDetection };
            var d  = repository.Import(Guid.NewGuid(), "detector", "test", "Self-authored", detection, ds);
            Require(repository.Load(d.Id, d.Version) == d, "Detection manifest 未保留任務設定。");
            byte[] rows = [0, 0, 40, 30, 9, 0, 5, 0, 40, 30, 8, 0, 0, 0, 40, 30, 7, 10, 40, 20, 60, 40, 2, 0];

            // Embed a 2x enlarged tensor image in an offset ROI.
            var pixels = new byte[16 * 12];

            for(int y = 0; y < 8; y++)
                for(int x = 0; x < 12; x++)
                    pixels[(y + 2) * 16 + x + 3] = rows[(y / 2) * 6 + x / 2];
            using var candidate = NativeInspector.FromSamples(pixels, 16, 12, 16, PixelFormatKind.Mono8);
            var       roi       = new Roi(3, 2, 12, 8);
            var       detected  = AiClassifier.Detect(repository, d, candidate, CancellationToken.None, roi);
            Require(detected.Objects.Length == 2                     && detected.Objects[0].ClassIndex == 0 && detected.Objects[1].ClassIndex == 1 && detected.Objects[0].Bounds == new RectangleF(3, 2, 8, 6) && Math.Abs(detected.Objects[0].Confidence - .9) < 1e-6, "Detection ROI/NMS/信心真值不符。");
            Require(AiSpatialRules.DetectionCount(detected, 0, 1, 1) && !AiSpatialRules.DetectionCount(detected, 0, 2, 2),                                                                                                                                              "Detection 數量允收不符。");
            var all = AiClassifier.Detect(repository, d, candidate, CancellationToken.None, roi, .1, 1);
            Require(all.Objects.Length == 4, "Detection confidence/NMS 可設定門檻無效。");
            using var boxes = AiSpatialRules.RenderDetection(candidate, detected);
            Require(boxes.Width == 16 && boxes.Height == 12, "Detection overlay 尺寸不符。");
            var largePixels = new byte[80 * 60];

            for(int y = 0; y < 40; y++)
                for(int x = 0; x < 60; x++)
                    largePixels[(y + 10) * 80 + x + 10] = rows[(y / 10) * 6 + x / 10];
            using var large       = NativeInspector.FromSamples(largePixels, 80, 60, 80, PixelFormatKind.Mono8);
            var       largeResult = AiClassifier.Detect(repository, d, large, CancellationToken.None, new Roi(10, 10, 60, 40));
            using var largeBoxes  = AiSpatialRules.RenderDetection(large, largeResult);
            Require(largeBoxes.GetPixel(10, 25).ToArgb() == Color.LimeGreen.ToArgb() && largeBoxes.GetPixel(2, 55).ToArgb() == Color.Black.ToArgb(), "Detection overlay 原圖座標真值不符。");
            ExpectInvalid(() => AiClassifier.Predict(repository, d, candidate, CancellationToken.None));
            ExpectInvalid(() => repository.Import(Guid.NewGuid(), "wrong", "test", "Self-authored", detection, ds with { TaskKind = AiTaskKind.Classification }));
            ExpectInvalid(() => AiClassifier.DecodeDetections([0, 0, 1, 1, .9f, 1.5f], ds, new Rectangle(0, 0, 6, 4), .5, .45, CancellationToken.None));
            var clipped = AiClassifier.DecodeDetections([-1, -2, 2, 3, .9f, 0, 0, 0, 0, 0, 0, 0], ds, new Rectangle(3, 2, 12, 8), .5, .45, CancellationToken.None);
            Require(clipped.Length == 1 && clipped[0].Bounds == new RectangleF(3, 2, 4, 6), "Detection clip/padding 不符。");
            string segmentation = Path.Combine(root, "segment.onnx");
            File.WriteAllBytes(segmentation, SegmentationModel());
            var sshape = AiClassifier.Inspect(segmentation);
            Require(sshape.TaskKind == AiTaskKind.SemanticSegmentation && sshape.OutputWidth == 2 && sshape.OutputHeight == 2 && sshape.Classes == 3, "Segmentation metadata 不符。");
            var ss = new AiModelSettings("pixels", "scores", 2, 2, 3, 1f / 255, 0, AiOutputKind.Probabilities, "red\ngreen\nblue") { TaskKind = AiTaskKind.SemanticSegmentation };
            var s  = repository.Import(Guid.NewGuid(), "segmenter", "test", "Self-authored", segmentation, ss);
            Require(repository.Load(s.Id, s.Version) == s, "Segmentation manifest 未保留任務設定。");

            // Four RGB classes on a 4x4 ROI, at offset (1,1), in a 6x6 source.
            var      rgb    = new byte[6 * 6 * 3];
            byte[][] colors = [[0, 0, 255], [0, 255, 0], [255, 0, 0], [0, 0, 255]];

            for(int y = 0; y < 4; y++)
                for(int x = 0; x < 4; x++)
                    colors[(y / 2) * 2 + x / 2].CopyTo(rgb, ((y + 1) * 6 + x + 1) * 3);
            using var color     = NativeInspector.FromSamples(rgb, 6, 6, 18, PixelFormatKind.Bgr24);
            var       sr        = new Roi(1, 1, 4, 4);
            var       segmented = AiClassifier.Segment(repository, s, color, CancellationToken.None, sr);
            Require(segmented.ClassIndices.SequenceEqual([0, 1, 2, 0]) && segmented.Confidences.All(c => c == 1) && segmented.Region == new Rectangle(1, 1, 4, 4) && segmented.UnknownCount == 0 && AiSpatialRules.Coverage(segmented, 0) == .5 && AiSpatialRules.SegmentationCoverage(segmented, 0, .5, .5), "Segmentation mask/coverage/ROI 真值不符。");
            using var overlay  = AiSpatialRules.RenderSegmentation(color, segmented);
            Color     redColor = AiSpatialRules.ClassColor(0);
            Require(overlay.GetPixel(0, 0).ToArgb() == Color.Black.ToArgb() && overlay.GetPixel(1, 1).ToArgb() == Color.FromArgb((255 + redColor.R) / 2, redColor.G / 2, redColor.B / 2).ToArgb(), "Segmentation overlay 未精確映射 ROI。");
            var logits    = repository.Import(s.Id, "segmenter", "test", "Self-authored", segmentation, ss with { OutputKind = AiOutputKind.Logits });
            var uncertain = AiClassifier.Segment(repository, logits, color, CancellationToken.None, sr, .9);
            Require(uncertain.UnknownCount == 4 && !AiSpatialRules.SegmentationCoverage(uncertain, 0, 0, 1) && Math.Abs(uncertain.Confidences[0] - Math.Exp(1) / (Math.Exp(1) + 2)) < 1e-6, "Segmentation Softmax/未知格 fail-closed 不符。");
            using var unknownOverlay = AiSpatialRules.RenderSegmentation(color, uncertain);
            Require(unknownOverlay.GetPixel(1, 1).ToArgb() == Color.FromArgb(255, 0, 127).ToArgb(), "未知格色彩不符。");
            ExpectInvalid(() => AiClassifier.DecodeSegmentation(new float[12], sshape, AiOutputKind.Probabilities, .5, CancellationToken.None));
            ExpectInvalid(() => AiClassifier.Segment(repository, s, color, CancellationToken.None, new Roi(5, 5, 2, 2)));
        }

        private static void RunAnomaly(AiModelRepository repository, string root, AiModelVersion classifier)
        {
            string file = Path.Combine(root, "anomaly.onnx");
            File.WriteAllBytes(file, AnomalyModel());
            var shape = AiClassifier.Inspect(file);
            Require(shape.TaskKind == AiTaskKind.AnomalyDetection && shape.Width == 2 && shape.Height == 1 && shape.Channels == 1, "Anomaly tensor metadata 不符。");
            var settings = new AiModelSettings("pixels", "scores", 2, 1, 1, 1f / 255, -.5f, AiOutputKind.AnomalyScore, "Normal\nAnomaly") { TaskKind = AiTaskKind.AnomalyDetection };
            var model    = repository.Import(Guid.NewGuid(), "anomaly", "test", "Self-authored fixture", file, settings);
            Require(repository.Load(model.Id, model.Version) == model, "Anomaly manifest 未鎖定任務設定。");
            var exported = repository.ExportSnapshot(model);
            Require(AiModelRepository.ValidateSnapshot(model.Id, model.Version, exported.Manifest, exported.Model) == model, "Anomaly exact snapshot 驗證失敗。");
            using var normal = NativeInspector.FromSamples([127, 128], 2, 1, 2, PixelFormatKind.Mono8);
            using var defect = NativeInspector.FromSamples([0, 255],   2, 1, 2, PixelFormatKind.Mono8);
            var       low    = AiClassifier.ScoreAnomaly(repository, model, normal, CancellationToken.None);
            var       high   = AiClassifier.ScoreAnomaly(repository, model, defect, CancellationToken.None);
            Require(Math.Abs(low.Score - .5 / 255) < 1e-6 && Math.Abs(high.Score - .5) < 1e-6 && AiAnomalyRules.IsAccepted(low, .25) && !AiAnomalyRules.IsAccepted(high, .25) && AiAnomalyRules.IsAccepted(high, high.Score), "Anomaly Abs/ReduceMean 分數或 inclusive 門檻不符。");
            using var larger = NativeInspector.FromSamples([0, 127, 128, 255], 4, 1, 4, PixelFormatKind.Mono8);
            var       roi    = new Roi(1, 0, 2, 1);
            Require(Math.Abs(AiClassifier.ScoreAnomaly(repository, model, larger, CancellationToken.None, roi).Score - low.Score) < 1e-6, "Anomaly ROI 真值不符。");
            using var overlay = AiAnomalyRules.Render(larger, low, .25, roi);
            Require(overlay.Width == 4 && overlay.Height == 1, "Anomaly ROI 疊圖不符。");
            ExpectInvalid(() => AiClassifier.ScoreAnomaly(repository, model, larger, CancellationToken.None, new Roi(3, 0, 2, 1)));
            ExpectInvalid(() => AiClassifier.Predict(repository, model, normal, CancellationToken.None));
            ExpectInvalid(() => repository.Import(Guid.NewGuid(), "wrong", "test", "fixture", file, settings with { OutputKind = AiOutputKind.Probabilities }));
            ExpectInvalid(() => repository.Import(Guid.NewGuid(), "wrong", "test", "fixture", file, settings with { LabelText = "Normal" }));
            ExpectInvalid(() => repository.Import(Guid.NewGuid(), "wrong", "test", "fixture", file, settings with { Width = 1 }));
            var invalid = repository.Import(model.Id, "anomaly-invalid", "test", "fixture", file, settings with { Scale = 1, Offset = 0 });
            ExpectInvalid(() => AiClassifier.ScoreAnomaly(repository, invalid, defect, CancellationToken.None));
            string scalar = Path.Combine(root, "scalar.onnx");
            File.WriteAllBytes(scalar, FlattenModel(1, 1, 1));
            var       negative = repository.Import(Guid.NewGuid(), "negative", "test", "fixture", scalar, settings with { Width = 1, Scale = 1, Offset = -1 });
            using var dark     = NativeInspector.FromSamples([0], 1, 1, 1, PixelFormatKind.Mono8);
            ExpectInvalid(() => AiClassifier.ScoreAnomaly(repository, negative, dark, CancellationToken.None));
            using var mono16 = NativeInspector.FromSamples([0, 0, 255, 255], 2, 1, 4, PixelFormatKind.Mono16);
            ExpectInvalid(() => AiClassifier.ScoreAnomaly(repository, model, mono16, CancellationToken.None));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();

            try
            {
                _ = AiClassifier.ScoreAnomaly(repository, model, normal, cancelled.Token);
                throw new Exception("Cancellation ignored.");
            }
            catch(OperationCanceledException)
            {
            }
            var tool = new InspectionTool(Guid.NewGuid(), "anomaly", ToolKind.AiAnomalyDetection, true, null, 10, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Ai = new AiInspectionLimits(model.Id, model.Version, model.ManifestSha256, 0, 0) { MaximumAnomalyScore = .25 } };
            AiToolRules.Validate(tool);
            var passed = AiToolRules.Execute(normal, tool, false, repository, CancellationToken.None);
            var failed = AiToolRules.Execute(defect, tool, false, repository, CancellationToken.None);
            Require(passed.Passed && !failed.Passed && failed.Measurements!.Single(x => x.Name == "異常分數").Result == InspectionStatus.NG, "Anomaly ToolRules 允收錯誤。");
            ExpectInvalid(() => AiToolRules.Resolve(repository, tool with { Ai = tool.Ai! with { ManifestSha256 = new string('0', 64) } }));
            string packageRoot   = Path.Combine(root, "anomaly-package");
            var    sourceRecipes = new RecipeRepository(Path.Combine(packageRoot, "source"), repository);
            var    recipe        = sourceRecipes.Publish(new Recipe(Guid.NewGuid(), 1, "Anomaly", "fixture", [tool]), null);
            string packagePath   = Path.Combine(packageRoot, "anomaly.vrecipe");
            new RecipePackage(sourceRecipes, repository).ExportPublished(recipe.Recipe.Id, recipe.Recipe.Version, packagePath, "QA", _ => "Self-authored fixture; commercial use and redistribution permitted.");
            var targetModels  = new AiModelRepository(Path.Combine(packageRoot, "target-models"));
            var targetRecipes = new RecipeRepository(Path.Combine(packageRoot,  "target"), targetModels);
            var draft         = new RecipePackage(targetRecipes, targetModels).ImportDraft(packagePath, "QA", _ => true);
            Require(draft.Recipe.Tools.Single().Ai == tool.Ai && targetModels.Load(model.Id, model.Version) == model && targetModels.List().Count == 1, "Anomaly Recipe XML/Package 未保留原模型 pin 與最大分數。");
            var    targetPublished = targetRecipes.Publish(draft.Recipe, draft.GoldenSample);
            string fixtureImage    = Path.Combine(packageRoot, "defect.pgm");
            File.WriteAllBytes(fixtureImage, [.. "P5\n2 1\n255\n"u8, 0, 255]);
            var results = new ResultRepository(Path.Combine(packageRoot, "Results"));
            var runtime = new Runtime(results, models: targetModels);

            using(var output = runtime.InspectAsync(targetPublished, fixtureImage, "ANOMALY", "QA", TimeSpan.FromSeconds(10), CancellationToken.None, persist: true, render: false).GetAwaiter().GetResult())
            {
                Require(output.Record.Status == InspectionStatus.NG && output.Record.Tools.Single().Measurements!.Single(m => m.Name == "異常分數").Value > .25 && results.Query(new ResultRepository.Filter(RequestId: output.Record.RequestId)).Single().Status == InspectionStatus.NG, "Anomaly Runtime 實際持久化 NG 判定失敗。");
            }

            // Four independently labelled samples intentionally contain one false
            // positive and one false negative, so every confusion cell is nonzero.
            string dataset = Path.Combine(root, "anomaly-eval");

            void Save(string folder, string name, byte a, byte b)
            {
                string directory = Path.Combine(dataset, folder);
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(Path.Combine(directory, name + ".pgm"), [.. "P5\n2 1\n255\n"u8, a, b]);
            }

            Save("0", "normal",         127, 128);
            Save("0", "false-positive", 0,   255);
            Save("1", "false-negative", 126, 129);
            Save("1", "defect",         1,   254);
            var report = AiModelEvaluation.Evaluate(repository, model, dataset, true, .25);

            Require(report.ModelId        == model.Id
                 && report.ModelVersion   == model.Version
                 && report.ManifestSha256 == model.ManifestSha256
                 && report.Samples.Count  == 4
                 && report.Correct        == 2
                 && report.Accuracy       == .5
                 && report.Confusion.SequenceEqual([
                        new AiConfusionCell(0, 0, 1), new AiConfusionCell(0, 1, 1),
                        new AiConfusionCell(1, 0, 1), new AiConfusionCell(1, 1, 1),
                    ])
                 && report.Samples.All(s => s.ElapsedMs >= 0 && s.Sha256.Length == 64)
                 && report.P95ElapsedMs == report.MaxElapsedMs, "Anomaly 獨立樣本混淆矩陣或耗時不符。");
            var classification = AiModelEvaluation.Evaluate(repository, classifier, dataset, true, null);
            Require(classification.Samples.Count == 4 && classification.Confusion.Sum(c => c.Count) == 4, "Classification 獨立樣本評估失敗。");

            try
            {
                _ = AiModelEvaluation.Evaluate(repository, model, dataset, false, .25);
                throw new Exception("Dataset confirmation bypassed.");
            }
            catch(InvalidOperationException)
            {
            }

            try
            {
                _ = AiModelEvaluation.Evaluate(repository, model, dataset, true, .25, cancelled.Token);
                throw new Exception("Cancellation ignored.");
            }
            catch(OperationCanceledException)
            {
            }
            Save("1", "duplicate", 127, 128);
            ExpectInvalid(() => AiModelEvaluation.Evaluate(repository, model, dataset, true, .25));
            File.Delete(Path.Combine(dataset, "1", "duplicate.pgm"));
            Save("2", "invalid-label", 1, 2);
            ExpectInvalid(() => AiModelEvaluation.Evaluate(repository, model, dataset, true, .25));
            Console.WriteLine("PASS AI anomaly: actual scalar ONNX, ROI/threshold/version, invalid score/shape, independent evaluation/confusion/latency");
        }

        // Absolute deviation of normalized input from a fixed centre, then mean
        // across H/W. This is a synthetic score fixture, not a trained model.
        internal static byte[] AnomalyModel()
        {
            byte[] abs   = Join(Text(1, "pixels"),    Text(2, "deviation"), Text(4, "Abs"));
            byte[] mean  = Join(Text(1, "deviation"), Text(2, "scores"),    Text(4, "ReduceMean"), Field(5, Join(Text(1, "axes"), Number(8, 2), Number(8, 3), Number(20, 7))), Field(5, Join(Text(1, "keepdims"), Number(3, 0), Number(20, 2))));
            byte[] graph = Join(Field(1,                                                                    abs),                                                              Field(1, mean), Text(2, "VisionProAnomalyFixture"), Field(11, ValueInfo("pixels", [1, 1, 1, 2])), Field(12, ValueInfo("scores", [1, 1])));
            return Join(Number(1, 8), Text(2, "VisionPro tests"), Field(7, graph), Field(8, Number(2, 13)));
        }

        /// <summary>於獨立 STA UI 驗證固定控件、AI 任務綁定及輸出選項。</summary>
        internal static void VerifyUi(string root)
        {
            using var dialog = new AiModelDialog(root, "QA", () => true, allowRecipeBinding: true, bindingTask: AiTaskKind.AnomalyDetection, audit: (_, _, _) => { });
            dialog.CreateControl();
            dialog.PerformLayout();
            var task   = (ComboBox)dialog.Controls.Find("_taskKind",   true).Single();
            var output = (ComboBox)dialog.Controls.Find("_outputKind", true).Single();
            Require(task.SelectedIndex == (int)AiTaskKind.AnomalyDetection     && !task.Enabled && output.Items.Count == 1 && output.SelectedItem!.ToString()!.Contains("Anomaly score") && !output.Enabled, "Anomaly UI binding/output contract 未隔離。");
            Require(dialog.Controls.Find("_evaluate", true).Single() is Button && dialog.Controls.Find("_anomalyMaximum", true).Single() is TextBox,                                                         "Anomaly/Evaluation 固定 Designer controls 缺失。");
            using var bitmap = new Bitmap(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(bitmap, dialog.ClientRectangle);
            Console.WriteLine("PASS AI anomaly model UI: fixed controls, task binding, scalar output");
        }

        /// <summary>驗證發布前撤權或取消會清除暫存，且相同模型目錄可重試匯入。</summary>
        private static void VerifyImportRevocation(string root, string modelPath, AiModelSettings settings)
        {
            Guid                 id         = Guid.NewGuid();
            AiModelRepository    repository = new(Path.Combine(root, "AI-import-cancellation"));
            string               directory  = Path.Combine(root, "AI-import-cancellation", id.ToString("N"));
            int                  checks     = 0;

            try
            {
                _ = repository.Import(id, "revoked", "QA", "Self-authored fixture", modelPath, settings, CancellationToken.None, () => ++checks == 1);
                throw new InvalidOperationException("撤權後的模型匯入不應提交。");
            }
            catch(UnauthorizedAccessException)
            {
            }
            Require(checks == 2 && repository.List().Count == 0 && Directory.Exists(directory) && !Directory.EnumerateDirectories(directory).Any(path => Path.GetFileName(path).StartsWith(".pending-", StringComparison.Ordinal)), "撤權後模型已發布或暫存目錄未清除。");
            AiModelVersion first = repository.Import(id, "fixture", "QA", "Self-authored fixture", modelPath, settings, CancellationToken.None, () => true);
            using CancellationTokenSource cancellation = new();
            checks = 0;

            try
            {
                _ = repository.Import(id, "cancelled", "QA", "Self-authored fixture", modelPath, settings, cancellation.Token, () =>
                {
                    if(++checks == 2)
                    {
                        cancellation.Cancel();
                    }
                    return true;
                });
                throw new InvalidOperationException("提交前取消的模型匯入不應成功。");
            }
            catch(OperationCanceledException)
            {
            }
            Require(checks == 2 && repository.List().SequenceEqual([first]) && !Directory.EnumerateDirectories(directory).Any(path => Path.GetFileName(path).StartsWith(".pending-", StringComparison.Ordinal)), "取消後模型版本或暫存目錄不符。");
            AiModelVersion second = repository.Import(id, "fixture", "QA", "Self-authored fixture", modelPath, settings, CancellationToken.None, () => true);
            Require(second.Version == 2 && repository.List().Count == 2, "清理後模型目錄無法再次匯入。");
        }

        // ONNX protobuf generated directly from public schema; no downloaded model/training data.
        internal static byte[] FlattenModel(int channels, int height, int width)
        {
            byte[] node  = Join(Text(1, "pixels"), Text(2, "scores"),           Text(4, "Flatten"));
            byte[] graph = Join(Field(1, node),    Text(2, "VisionProFixture"), Field(11, ValueInfo("pixels", [1, channels, height, width])), Field(12, ValueInfo("scores", [1, channels * height * width])));
            return Join(Number(1, 8), Text(2, "VisionPro tests"), Field(7, graph), Field(8, Number(2, 13)));
        }

        // [1,1,4,6] -> [1,4,6], rows come directly from test-image samples (not a constant output).
        internal static byte[] DetectionModel()
        {
            byte[] node  = Join(Text(1, "pixels"), Text(1, "shape"), Text(2, "scores"), Text(4,                             "Reshape"));
            byte[] shape = Join(Number(1, 3),      Number(2, 7),     Number(7, 1),      Number(7, 4), Number(7, 6), Text(8, "shape"));
            byte[] graph = Join(Field(1, node),    Text(2,                                                                  "VisionProDetectionFixture"), Field(5, shape), Field(11, ValueInfo("pixels", [1, 1, 4, 6])), Field(12, ValueInfo("scores", [1, 4, 6])));
            return Join(Number(1, 8), Text(2, "VisionPro tests"), Field(7, graph), Field(8, Number(2, 13)));
        }

        // [1,3,2,2] -> [1,3,2,2], the RGB channels become per-pixel class scores.
        internal static byte[] SegmentationModel()
        {
            byte[] node  = Join(Text(1, "pixels"), Text(2, "scores"),                       Text(4, "Identity"));
            byte[] graph = Join(Field(1, node),    Text(2, "VisionProSegmentationFixture"), Field(11, ValueInfo("pixels", [1, 3, 2, 2])), Field(12, ValueInfo("scores", [1, 3, 2, 2])));
            return Join(Number(1, 8), Text(2, "VisionPro tests"), Field(7, graph), Field(8, Number(2, 13)));
        }

        private static byte[] ValueInfo(string name, int[] dimensions)
        {
            byte[] shape = Join(dimensions.Select(d => Field(1, Number(1, d))).ToArray());
            return Join(Text(1, name), Field(2, Field(1, Join(Number(1, 1), Field(2, shape)))));
        }

        private static byte[] Number(int field, int    value) => Join(Varint(field << 3), Varint(value));
        private static byte[] Text(int   field, string value) => Field(field, Encoding.UTF8.GetBytes(value));

        private static byte[] Field(int field, byte[] payload) => Join(Varint((field << 3) | 2), Varint(payload.Length), payload);

        private static byte[] Varint(int value)
        {
            var  result    = new List<byte>();
            uint remaining = checked((uint)value);

            while(remaining >= 128)
            {
                result.Add((byte)((remaining & 127) | 128));
                remaining >>= 7;
            }
            result.Add((byte)remaining);
            return result.ToArray();
        }

        private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void ExpectInvalid(Action action)
        {
            try
            {
                action();
            }
            catch(InvalidDataException)
            {
                return;
            }
            throw new InvalidOperationException("預期拒絕無效或遭修改的 AI 資料。");
        }
    }
}
