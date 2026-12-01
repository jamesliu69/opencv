using System.Text;

namespace VisionPro
{
    internal static class ExpandedPipelineVerification
    {
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "expanded-pipeline-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var models  = new AiModelRepository(Path.Combine(root, "AI"));
            var recipes = new RecipeRepository(Path.Combine(root,  "Recipes"), models);
            var results = new ResultRepository(Path.Combine(root,  "Results"));
            var runtime = new Runtime(results, models);
            VerifyPreprocessing(root, recipes, results, runtime);
            VerifyWorld(root, recipes, results, runtime);
            VerifyAi(root, recipes, models, results, runtime);
            results.CheckHealth();
        }

        private static void VerifyPreprocessing(string root, RecipeRepository recipes, ResultRepository results, Runtime runtime)
        {
            const int width  = 32, height = 24;
            byte[]    pixels = Enumerable.Repeat((byte)30, width * height).ToArray();

            for(int y = 7; y < 12; y++)
                for(int x = 9; x < 17; x++)
                    pixels[y * width + x] = 150;
            string imagePath = Path.Combine(root, "preprocess.pgm");
            byte[] original  = Pgm(width, height, pixels);
            File.WriteAllBytes(imagePath, original);
            var pre       = Tool(ToolKind.Preprocess,   "增益") with { Preprocessing = new PreprocessingSettings(PreprocessingKind.BrightnessContrast, 2,   0, 0) };
            var mask      = Tool(ToolKind.Preprocess,   "二值化") with { Preprocessing = new PreprocessingSettings(PreprocessingKind.FixedThreshold,    200, 0, 0) };
            var blob      = Tool(ToolKind.BlobAnalysis, "area") with { Threshold = 180, Advanced = new AdvancedLimits(AdvancedMetric.TotalArea, false, 40, 40, 40) };
            var recipe    = new Recipe(Guid.NewGuid(), 1, "preprocess", "", [pre, mask, blob]);
            var published = recipes.Publish(recipe, null);
            Require(recipes.LoadPublished(recipe.Id, 1).Recipe.Tools.SequenceEqual(recipe.Tools), "前處理 XML 往返");
            ValidateSchema(root, published);

            using(var outcome = Inspect(runtime, published, imagePath, "PREPROCESSED"))
            {
                Require(outcome.Record.Status == InspectionStatus.OK                          && outcome.Record.Tools.Length == 3 && outcome.Record.Tools[2].Measurements!.Single(m => m.Name == "總面積").Value == 40, "前處理結果未傳遞至下游工具");
                Require(results.ReadSource(outcome.Record.RequestId)!.SequenceEqual(original) && outcome.Record.SourceHash   == ResultFileCodec.Hash(original),                                                      "前處理不得修改原始影像");
            }
            var noPre = recipes.Publish(recipe with { Tools = [blob] }, null);

            using(var result = Inspect(runtime, noPre, imagePath, "RAW"))
                Require(result.Record.Status == InspectionStatus.NG, "未前處理卻誤判 OK");
            Reject(() => recipes.Publish(recipe with { Tools = [pre, mask] },                                                                                                                       null), "僅前處理不可發布");
            Reject(() => recipes.Publish(recipe with { Tools = [pre with { Preprocessing = new PreprocessingSettings(PreprocessingKind.Canny,                              200, 100, 3) }, blob] }, null), "無效 Canny 門檻");
            Reject(() => recipes.Publish(recipe with { Tools = [pre with { Region = new Roi(1, 1, 5, 5), Preprocessing = new PreprocessingSettings(PreprocessingKind.Gray, 0,   0,   0) }, blob] }, null), "局部灰階不可改變通道");
            var diff = Tool(ToolKind.GoldenDifference, "基準圖") with { Threshold = 30, MaxCount = 0 };
            var both = recipes.Publish(recipe with { Tools = [pre with { Preprocessing = pre.Preprocessing! with { ApplyToGolden = true } }, diff] }, original);

            using(var result = Inspect(runtime, both, imagePath, "BOTH"))
                Require(result.Record.Status == InspectionStatus.OK, "同步前處理 Golden 失敗");
            var candidateOnly = recipes.Publish(recipe with { Tools = [pre, diff] }, original);

            using(var result = Inspect(runtime, candidateOnly, imagePath, "CANDIDATE"))
                Require(result.Record.Status == InspectionStatus.NG, "未同步 Golden 卻誤判 OK");
        }

        private static void VerifyWorld(string root, RecipeRepository recipes, ResultRepository results, Runtime runtime)
        {
            const int width     = 20, height = 6;
            byte[]    profile   = [10, 10, 10, 30, 110, 150, 150, 150, 150, 150, 110, 30, 10, 10, 10, 10, 10, 10, 10, 10];
            byte[]    bytes     = Pgm(width, height, Enumerable.Range(0, height).SelectMany(_ => profile).ToArray());
            string    imagePath = Path.Combine(root, "world.pgm");
            File.WriteAllBytes(imagePath, bytes);

            PlanarCalibrationVersion PublishPlane(double maxX)
            {
                PlanarCorrespondence Pair(double x, double y) => new(new PlanarPoint(x, y), new PlanarPoint(x * .5, y * .3));
                PlanarModel                 fit        = NativePlanarCalibration.Solve(width, height, [Pair(0, 0), Pair(maxX, 0), Pair(maxX, height - 1), Pair(0, height - 1)]);
                PlanarCalibrationRepository repository = new(Path.Combine(root, "PlanarCalibration"));
                DateTimeOffset              now        = DateTimeOffset.UtcNow;
                return repository.Publish(Guid.NewGuid(), "synthetic planar", "test", now.AddMinutes(-1), now.AddDays(1), PlanarImagePlane.Raw, "synthetic optical setup", fit, .0001, [new PlanarStandard("independent length", new PlanarPoint(1, 2), new PlanarPoint(3, 2), 1, .0001)]);
            }

            PlanarCalibrationVersion plane     = PublishPlane(width - 1);
            InspectionTool           caliper   = Tool(ToolKind.Caliper, "world caliper") with { Region = new Roi(1, 1, 15, 4), Caliper = new CaliperLimits(CaliperAxis.Horizontal, EdgePolarity.Rising, 50, true, 0, 16384) { World = new WorldLengthLimits(3.4, 3.39, 3.41) } };
            Recipe                   recipe    = new(Guid.NewGuid(), 1, "world", "", [caliper]) { PlanarCalibration = plane };
            PublishedRecipe          published = recipes.Publish(recipe, null);
            Require(recipes.LoadPublished(recipe.Id, 1).Recipe.PlanarCalibration?.Sha256 == plane.Sha256, "平面校正快照未保存");
            ValidateSchema(root, published);

            using(InspectionOutput result = Inspect(runtime, published, imagePath, "WORLD"))
            {
                ImageMeasurement metric = result.Record.Tools[0].Measurements!.Single(m => m.Unit == "mm");
                Require(result.Record.Status == InspectionStatus.OK && Math.Abs(metric.Value - 3.4) < 1e-6 && metric.Nominal == 3.4 && metric.LowerLimit == 3.39 && metric.UpperLimit == 3.41, "世界座標間距真值或允收規格");
                Require(results.Query(new ResultRepository.Filter(RequestId: result.Record.RequestId)).Single().Tools[0].Measurements!.Contains(metric),                                       "mm 量測持久化");
            }
            PublishedRecipe ng = recipes.Publish(recipe with { Tools = [caliper with { Caliper = caliper.Caliper! with { World = new WorldLengthLimits(4, 3.9, 4.1) } }] }, null);

            using(InspectionOutput result = Inspect(runtime, ng, imagePath, "WORLD-NG"))
            {
                Require(result.Record.Status == InspectionStatus.NG, "mm 超限未 NG");
            }
            Reject(() => recipes.Publish(recipe with { PlanarCalibration = null }, null), "無平面校正的 mm 工具");
            PublishedRecipe narrow = recipes.Publish(recipe with { PlanarCalibration = PublishPlane(6) }, null);

            using(InspectionOutput result = Inspect(runtime, narrow, imagePath, "WORLD-OUTSIDE"))
            {
                Require(result.Record.Status == InspectionStatus.ERROR, "平面校正凸包外不得外插");
            }
        }

        private static void VerifyAi(string root, RecipeRepository recipes, AiModelRepository models, ResultRepository results, Runtime runtime)
        {
            AiModelVersion Import(string name, byte[] bytes, AiModelSettings settings)
            {
                string path = Path.Combine(root, name + ".onnx");
                File.WriteAllBytes(path, bytes);
                return models.Import(Guid.NewGuid(), name, "test", "Self-authored verification model", path, settings);
            }

            AiModelVersion classifier = Import("classification", AiVerification.FlattenModel(1, 1, 2), new AiModelSettings("pixels", "scores", 2, 1, 1, 1f / 255, 0, AiOutputKind.Logits, "dark\nlight"));
            AiInspectionLimits Limits(AiModelVersion model, int accepted, double confidence) => new(model.Id, model.Version, model.ManifestSha256, accepted, confidence);
            InspectionTool  classification = Tool(ToolKind.AiClassification, "class") with { Ai = Limits(classifier, 1, .7) };
            Recipe          recipe         = new(Guid.NewGuid(), 1, "class", "", [classification]);
            PublishedRecipe published      = recipes.Publish(recipe, null);
            ValidateSchema(root, published);
            string source = Path.Combine(root, "classification.pgm");
            File.WriteAllBytes(source, Pgm(2, 1, [0, 255]));

            using(InspectionOutput result = Inspect(runtime, published, source, "CLASS-OK"))
            {
                Require(result.Record.Status == InspectionStatus.OK && result.Record.Tools[0].Measurements!.Single(m => m.Name == "分類索引").Value == 1, "真實分類 OK");
            }
            File.WriteAllBytes(source, Pgm(2, 1, [255, 0]));

            using(InspectionOutput result = Inspect(runtime, published, source, "CLASS-NG"))
            {
                Require(result.Record.Status == InspectionStatus.NG, "真實分類 NG");
            }
            Recipe badPin = recipe with { Tools = [classification with { Ai = classification.Ai! with { ManifestSha256 = new string('0', 64) } }] };
            Reject(() => recipes.Publish(badPin, null), "AI manifest 不符");
            AiModelVersion  detection       = Import("detection", AiVerification.DetectionModel(), new AiModelSettings("pixels", "scores", 6, 4, 1, .1f, 0, AiOutputKind.Probabilities, "A\nB") { TaskKind = AiTaskKind.ObjectDetection });
            InspectionTool  detectTool      = Tool(ToolKind.AiObjectDetection, "detect") with { Ai = Limits(detection, 0, .5) with { Count = new AiCountLimits(1, 1, .45) } };
            PublishedRecipe detectionRecipe = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "detect", "", [detectTool]), null);
            ValidateSchema(root, detectionRecipe);
            string detectionPath = Path.Combine(root, "detection.pgm");
            File.WriteAllBytes(detectionPath, Pgm(6, 4, [0, 0, 40, 30, 9, 0, 5, 0, 40, 30, 8, 0, 0, 0, 40, 30, 7, 10, 40, 20, 60, 40, 2, 0]));

            using(InspectionOutput result = Inspect(runtime, detectionRecipe, detectionPath, "DETECT"))
            {
                AiObjectObservation[] objects = result.Record.Tools[0].AiObjects!;
                Require(result.Record.Status == InspectionStatus.OK && objects.Length == 2 && objects.Count(o => o.ClassIndex == 0) == 1 && objects.Count(o => o.ClassIndex == 1) == 1, "真實物件偵測／NMS／類別數");
                InspectionRecord restored = results.Query(new ResultRepository.Filter(RequestId: result.Record.RequestId)).Single();
                Require(restored.Tools[0].AiObjects!.SequenceEqual(objects), "AI box metadata 未保存");
            }
            AiModelVersion  segmentation       = Import("segmentation", AiVerification.SegmentationModel(), new AiModelSettings("pixels", "scores", 2, 2, 3, 1f / 255, 0, AiOutputKind.Probabilities, "red\ngreen\nblue") { TaskKind = AiTaskKind.SemanticSegmentation });
            InspectionTool  segmentTool        = Tool(ToolKind.AiSegmentation, "segment") with { Ai = Limits(segmentation, 0, .5) with { Coverage = new AiCoverageLimits(.49, .51) } };
            PublishedRecipe segmentationRecipe = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "segment", "", [segmentTool]), null);
            ValidateSchema(root, segmentationRecipe);
            string segmentationPath = Path.Combine(root, "segmentation.ppm");
            File.WriteAllBytes(segmentationPath, Ppm(2, 2, [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 0, 0]));

            using(InspectionOutput result = Inspect(runtime, segmentationRecipe, segmentationPath, "SEGMENT-OK"))
            {
                Require(result.Record.Status == InspectionStatus.OK && result.Record.Tools[0].Measurements!.Single(m => m.Name == "指定類別覆蓋率").Value == .5 && result.Overlay is not null, "真實語意分割 coverage／overlay");
            }
            File.WriteAllBytes(segmentationPath, Ppm(2, 2, Enumerable.Repeat((byte)85, 12).ToArray()));

            using(InspectionOutput result = Inspect(runtime, segmentationRecipe, segmentationPath, "SEGMENT-UNKNOWN"))
            {
                Require(result.Record.Status == InspectionStatus.NG && result.Record.Tools[0].Measurements!.Single(m => m.Name == "低信心遮罩格數").Value == 4, "低信心遮罩不得誤判 OK");
            }
        }

        private static InspectionTool Tool(ToolKind kind, string name) => new(Guid.NewGuid(), name, kind, true, null, 128, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3);

        private static byte[] Pgm(int w, int h, byte[] bytes) => Encoding.ASCII.GetBytes(FormattableString.Invariant($"P5\n{w} {h}\n255\n")).Concat(bytes).ToArray();

        private static byte[] Ppm(int w, int h, byte[] bytes) => Encoding.ASCII.GetBytes(FormattableString.Invariant($"P6\n{w} {h}\n255\n")).Concat(bytes).ToArray();

        private static InspectionOutput Inspect(Runtime runtime, PublishedRecipe recipe, string path, string serial) => runtime.InspectAsync(recipe, path, serial, "EXPANDED-PIPELINE", TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();

        private static void ValidateSchema(string root, PublishedRecipe published) => AdvancedPipelineVerification.ValidateSchema(Path.Combine(root, "Recipes", "published", published.Recipe.Id.ToString("N"), $"{published.Recipe.Version:D8}.xml"));

        private static void Require(bool condition, string description)
        {
            if(!condition)
            {
                throw new InvalidDataException("擴充流程驗證：" + description);
            }
        }

        private static void Reject(Action action, string description)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidOperationException)
            {
                return;
            }
            throw new InvalidDataException("擴充流程未拒絕：" + description);
        }
    }
}
