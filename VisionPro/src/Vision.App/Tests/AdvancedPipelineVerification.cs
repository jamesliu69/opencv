using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace VisionPro
{
    internal static class AdvancedPipelineVerification
    {
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "advanced-pipeline-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var       repo       = new RecipeRepository(Path.Combine(root, "Recipes"));
            string    resultRoot = Path.Combine(root, "Results");
            var       runtime    = new Runtime(new ResultRepository(resultRoot));
            const int w          = 80, h = 64, dx = 14, dy = 11;
            byte[]    pattern    = new byte[9 * 8];
            new Random(122).NextBytes(pattern);
            byte[] golden = new byte[w * h], moved = new byte[w * h];

            for(int y = 0; y < 8; y++)
            {
                Array.Copy(pattern, y * 9, golden, (4 + y)      * w + 4,      9);
                Array.Copy(pattern, y * 9, moved,  (4 + dy + y) * w + 4 + dx, 9);
            }

            for(int y = 36; y < 41; y++)
                for(int x = 30; x < 38; x++)
                {
                    golden[y       * w + x]      = 255;
                    moved[(y + dy) * w + x + dx] = 255;
                }
            string source = Path.Combine(root, "moved.pgm");
            File.WriteAllBytes(source, Pgm(w, h, moved));
            var location  = Tool(ToolKind.TemplateLocation, "fixture", new Roi(0,  0,  50, 30)) with { Template = new TemplateLimits(new Roi(4, 4, 9, 8), .90, .05) { EstablishFixture = true } };
            var blob      = Tool(ToolKind.BlobAnalysis,     "area",    new Roi(28, 34, 12, 10)) with { UseFixture = true, Advanced = new AdvancedLimits(AdvancedMetric.TotalArea, false, 40, 40, 40) };
            var recipe    = new Recipe(Guid.NewGuid(), 1, "Fixture", "", [location, blob]);
            var published = repo.Publish(recipe, Pgm(w, h, golden));
            var read      = repo.LoadPublished(recipe.Id, 1);
            Require(read.Recipe.Tools.SequenceEqual(recipe.Tools), "XML 往返未保留 Fixture/允收規格");
            string path = Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), "00000001.xml");
            ValidateSchema(path);

            using(var outcome = Run(runtime, read, source, "MOVED"))
            {
                Require(outcome.Record.Status == InspectionStatus.OK && outcome.Overlay is not null, "平移 ROI 未正確檢出");
                var measured = outcome.Record.Tools[1].Measurements!.Single(m => m.Name == "總面積");
                Require(measured.Value == 40 && measured.Nominal == 40 && measured.LowerLimit == 40 && measured.UpperLimit == 40 && measured.Result == InspectionStatus.OK, "面積真值或允收規格不符");
                var restored = new ResultRepository(resultRoot).Query(new ResultRepository.Filter(RequestId: outcome.Record.RequestId)).Single();
                Require(restored.Tools[1].Measurements!.Single(m => m.Name == measured.Name) == measured && restored.Tools[1].ToolVersion == ToolExecutor.Version(ToolKind.BlobAnalysis), "結果 XML 未保留規格或工具版本");
                var row = Directory.EnumerateFiles(resultRoot, "Measurements.csv", SearchOption.AllDirectories).SelectMany(File.ReadLines).FirstOrDefault(line => line.Contains("總面積", StringComparison.Ordinal));
                Require(row is not null && row.Contains("ABI2/BlobAnalysis/1", StringComparison.Ordinal) && row.EndsWith(",\"40\",\"px²\",\"40\",\"40\",\"OK\"", StringComparison.Ordinal), "CSV 未保留真實量測規格");
            }
            var unshifted    = repo.Publish(recipe with { Tools = [location, blob with { UseFixture = false }] }, Pgm(w, h, golden));
            var detailTool   = blob with { Advanced = new AdvancedLimits(AdvancedMetric.HullArea, false, 28, 28, 28) };
            var detailRecipe = repo.Publish(recipe with { Tools = [location, detailTool] }, Pgm(w, h, golden));
            ValidateSchema(Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), $"{detailRecipe.Recipe.Version:D8}.xml"));

            using(var result = Run(runtime, detailRecipe, source, "CONTOUR"))
            {
                Require(result.Record.Status == InspectionStatus.OK && result.Record.Tools[1].Measurements!.Single(m => m.Name == "凸包面積").Value == 28 && result.Record.Tools[1].ToolVersion == "ABI2/BlobAnalysis/ContourDetails1", "輪廓凸包面積與版本真值");
            }

            using(var result = Run(runtime, unshifted, source, "UNSHIFTED"))
                Require(result.Record.Status == InspectionStatus.NG, "無 Fixture 卻誤判 OK");
            Reject(() => repo.Publish(recipe with { Tools = [blob, location] },                          Pgm(w, h, golden)), "未定位便使用 Fixture");
            Reject(() => repo.Publish(recipe with { Tools = [location with { Enabled = false }, blob] }, Pgm(w, h, golden)), "定位停用");
            var outside = repo.Publish(recipe with { Tools = [location, blob with { Region = new Roi(70, 50, 10, 10) }] }, Pgm(w, h, golden));

            using(var result = Run(runtime, outside, source, "OUTSIDE"))
                Require(result.Record.Status == InspectionStatus.ERROR, "Fixture 超界未拒絕");
            File.WriteAllBytes(source, Pgm(w, h, new byte[w * h]));

            using(var result = Run(runtime, published, source, "MISSING"))
                Require(result.Record.Status == InspectionStatus.ERROR && result.Record.Tools[1].Status == InspectionStatus.NOT_INSPECTED, "定位失敗仍執行下游");

            // 已知二值圓形，確認從 Recipe 到真實原生幾何量測、疊圖及 NG 判定。
            byte[] circle = new byte[w * h];

            for(int y = 0; y < h; y++)
                for(int x = 0; x < w; x++)
                    if((x - 40) * (x - 40) + (y - 32) * (y - 32) <= 12 * 12)
                    {
                        circle[y * w + x] = 255;
                    }
            File.WriteAllBytes(source, Pgm(w, h, circle));
            var shape       = Tool(ToolKind.CircleFit, "diameter", new Roi(20, 12, 40, 40)) with { Advanced = new AdvancedLimits(AdvancedMetric.Major, false, 24, 22, 25) };
            var shapeRecipe = repo.Publish(new Recipe(Guid.NewGuid(), 1, "circle", "", [shape]), null);

            using(var result = Run(runtime, shapeRecipe, source, "CIRCLE"))
                Require(result.Record.Status == InspectionStatus.OK && result.Record.Tools[0].Measurements!.Single(m => m.Name == "圓直徑").Value is >= 22 and <= 25, "圓形量測");
            var rejectedShape = repo.Publish(shapeRecipe.Recipe with { Tools = [shape with { Advanced = new AdvancedLimits(AdvancedMetric.Major, false, 30, 29, 31) }] }, null);

            using(var result = Run(runtime, rejectedShape, source, "CIRCLE-NG"))
                Require(result.Record.Status == InspectionStatus.NG, "圓直徑超限未 NG");
            VerifyToolPipeline(root, repo, runtime);
        }

        /// <summary>以可計算的面積和像素確認配方保存、線性及 DAG 路徑共用相同的工具序列。</summary>
        private static void VerifyToolPipeline(string root, RecipeRepository repo, Runtime runtime)
        {
            const int width  = 32, height = 24;
            var       pixels = new byte[width * height];

            for(int y = 8; y < 10; y++)
                Array.Fill(pixels, (byte)100, y * width + 10, 4);
            string source = Path.Combine(root, "tool-pipeline.pgm");
            File.WriteAllBytes(source, Pgm(width, height, pixels));

            PreprocessingSettings[] steps =
            [
                new(PreprocessingKind.BrightnessContrast, 2, 0, 0),
                new(PreprocessingKind.FixedThreshold, 180, 0, 0),
                new(PreprocessingKind.Dilate, 0, 0, 3),
            ];
            var measurement = Tool(ToolKind.BlobAnalysis, "局部序列",       new Roi(4, 4, 24, 16)) with { PreprocessingSteps = steps, AutomaticRoi = true, Advanced = new AdvancedLimits(AdvancedMetric.TotalArea, false, 24, 24, 24) { CandidateMaximumArea = 30 } };
            var unprocessed = Tool(ToolKind.Bright,       "其他工具輸入保持原值", new Roi(4, 4, 24, 16)) with { MaxCount = 0 };
            Reject(() => repo.Publish(new Recipe(Guid.NewGuid(), 1, "不支援自動 ROI", "", [unprocessed with { AutomaticRoi = true }]), null), "非候選量測不可發布自動 ROI");

            foreach(bool dag in new[] { false, true })
            {
                var recipe = new Recipe(Guid.NewGuid(), 1, "工具前處理真值", "", [measurement, unprocessed]);

                if(dag)
                {
                    recipe = recipe with { FlowParallelism = 2, Tools = recipe.Tools.Select(tool => tool with { Flow = new FlowNode([], null, null, FlowCondition.Always, null, "") }).ToArray() };
                }
                var    published = repo.Publish(recipe, null);
                string path      = Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), "00000001.xml");
                ValidateSchema(path);
                var payload = XDocument.Load(path).Root!.Element("Payload")!;
                var read    = repo.LoadPublished(recipe.Id, published.Recipe.Version);
                var tool    = read.Recipe.Tools[0];
                Require((int?)payload.Attribute("schemaVersion") == 3 && tool.PreprocessingSteps!.SequenceEqual(steps) && tool.AutomaticRoi && tool.Advanced?.CandidateMaximumArea == 30, "XML v3 保存每工具流程及其順序");
                payload.SetAttributeValue("schemaVersion", 1);

                try
                {
                    _ = RecipeXml.ParsePayload(payload);
                    throw new InvalidOperationException("v1 接受了 v3 工具設定。");
                }
                catch(InvalidDataException)
                {
                }

                using(var result = runtime.InspectAsync(read, source, dag ? "DAG" : "LINEAR", "", TimeSpan.FromSeconds(10), CancellationToken.None, render: false).GetAwaiter().GetResult())
                    Require(result.Record is { Status: InspectionStatus.OK } && result.Overlay is null && result.Record.Tools[0].Measurements!.Single(m => m.Name == "總面積").Value == 24 && result.Record.Tools[0].ToolVersion?.EndsWith("/Segmentation1/Preprocessing1", StringComparison.Ordinal) == true, "每工具前處理、篩選、面積真值及後續工具影像隔離");

                using(var result = Preview(new ToolStagePreview(0, null)))
                    Require(result.Record.Status == InspectionStatus.OK && result.Overlay?.GetPixel(10, 8).R == 200 && result.Overlay?.GetPixel(9, 7).R == 0, "前處理單步可取得對應影像及完整量測結果");

                using(var result = Preview(new ToolStagePreview(null, null, Original: true)))
                    Require(result.Record.Status == InspectionStatus.OK && result.DisplayPlane == PlanarImagePlane.Raw && result.Overlay?.GetPixel(10, 8).R == 100 && result.Record.OverlayToolId is null, "取像原圖顯示實際輸入像素並與同次量測結果並存");

                using(var result = Preview(new ToolStagePreview(null, SegmentationPreviewStage.BinaryMask)))
                    Require(result.Record.Status == InspectionStatus.OK && result.Overlay?.GetPixel(10, 8).R == 255 && result.Overlay?.GetPixel(4, 4).R == 0, "同一工具可預覽實際分割遮罩");
                InspectionOutput Preview(ToolStagePreview stage) => runtime.InspectAsync(read, source, "PREVIEW", "", TimeSpan.FromSeconds(10), CancellationToken.None, persist: false, renderToolId: measurement.Id, toolStage: stage).GetAwaiter().GetResult();
            }
        }

        internal static void ValidateSchema(string path)
        {
            var       schemas = new XmlSchemaSet { XmlResolver = null };
            using var reader  = XmlReader.Create(Path.Combine(AppContext.BaseDirectory, "recipe-schema.xsd"), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            schemas.Add(null, reader);
            schemas.Compile();
            XDocument.Load(path).Validate(schemas, null);
        }

        private static InspectionTool Tool(ToolKind kind, string name, Roi roi) => new(Guid.NewGuid(), name, kind, true, roi, 180, 3, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3);

        private static byte[] Pgm(int w, int h, byte[] pixels) => Encoding.ASCII.GetBytes(FormattableString.Invariant($"P5\n{w} {h}\n255\n")).Concat(pixels).ToArray();

        private static InspectionOutput Run(Runtime runtime, PublishedRecipe recipe, string source, string serial) => runtime.InspectAsync(recipe, source, serial, "ADVANCED", TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();

        private static void Require(bool condition, string description)
        {
            if(!condition)
            {
                throw new InvalidDataException("進階流程驗證：" + description);
            }
        }

        private static void Reject(Action action, string description)
        {
            try
            {
                action();
            }
            catch(ArgumentException)
            {
                return;
            }
            throw new InvalidDataException("進階流程驗證未拒絕：" + description);
        }
    }
}
