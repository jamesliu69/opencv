using System.Drawing.Imaging;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace VisionPro
{
    /// <summary>驗證 Recipe 校正綁定、失效拒絕、Runtime 去畸變及公制量測。</summary>
    internal static class CalibrationBindingVerification
    {
        /// <summary>執行隔離的配方、校正、Runtime、公制量測與訓練前處理回歸。</summary>
        internal static void Run(string root)
        {
            string work = Path.Combine(root, "calibration-binding-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            DateTimeOffset   now          = DateTimeOffset.UtcNow;
            var              calibrations = new CalibrationRepository(Path.Combine(work, "Calibration"));
            CalibrationModel model        = IdentityModel(64, 48);
            VerifyNonFiniteMetricHandling(work, model, now);
            VerifyMetricSafetyBoundaries(work, model, now);
            var                metric              = new MetricScale(0.5, 5, 10, "已知標件");
            var                fixture             = new FixtureFrame(10, 20, "治具基準點");
            Guid               calibrationId       = Guid.NewGuid();
            CalibrationVersion calibration         = calibrations.Publish(calibrationId, "綁定測試", "verification", now.AddMinutes(-1), now.AddDays(1), model, Samples(), metric, fixture);
            CalibrationVersion restoredCalibration = calibrations.Load(calibrationId, calibration.Version);
            Require(restoredCalibration.MetricScale == metric && restoredCalibration.FixtureFrame == fixture, "校正 XML 未往返尺度與治具原點");
            var    bright        = BrightTool();
            Recipe unboundRecipe = new(Guid.NewGuid(), 1, "校正綁定", "K13", [bright]);
            Recipe boundRecipe   = unboundRecipe with { CalibrationReference = new CalibrationReference(calibration.Id, calibration.Version) };
            VerifyRecipeXml(unboundRecipe, expectedReference: null);
            VerifyRecipeXml(boundRecipe,   boundRecipe.CalibrationReference);
            var             recipeRepository = new RecipeRepository(Path.Combine(work, "Recipes"), calibrations: calibrations);
            PublishedRecipe published        = recipeRepository.Publish(boundRecipe, null);
            PublishedRecipe loaded           = recipeRepository.LoadPublished(boundRecipe.Id, published.Recipe.Version);
            Require(published.Calibration is { } snapshot && snapshot.Id == calibration.Id && snapshot.Version == calibration.Version && loaded.Calibration?.Version == calibration.Version && !ReferenceEquals(snapshot.Model.Matrix, calibration.Model.Matrix), "發布或載入未解析並隔離校正快照");
            var missingReference = new CalibrationReference(Guid.NewGuid(), 1);
            var missingSnapshot  = RecipeRepository.CreatePreview(boundRecipe with { CalibrationReference = missingReference }, null);
            ExpectInvalidOperation(() => CalibrationBinding.Resolve(missingSnapshot, calibrations, now),                                                                                                                          "不存在", "解析不存在的校正版本");
            ExpectInvalidOperation(() => new RecipeRepository(Path.Combine(work, "MissingPublish"), calibrations: calibrations).Publish(boundRecipe with { Id = Guid.NewGuid(), CalibrationReference = missingReference }, null), "不存在", "發布綁定不存在校正的配方");
            DateTimeOffset     expiredCreated  = now.AddDays(-2), expiredAt = now.AddDays(-1);
            CalibrationVersion expired         = calibrations.Publish(Guid.NewGuid(), "已過期", "verification", expiredCreated, expiredAt, model, Samples());
            var                expiredRecipe   = boundRecipe with { Id = Guid.NewGuid(), CalibrationReference = new CalibrationReference(expired.Id, expired.Version) };
            var                expiredSnapshot = RecipeRepository.CreatePreview(expiredRecipe, null);
            ExpectInvalidOperation(() => CalibrationBinding.Resolve(expiredSnapshot, calibrations, now),                                                      "過期", "解析已過期校正版本");
            ExpectInvalidOperation(() => new RecipeRepository(Path.Combine(work, "ExpiredPublish"), calibrations: calibrations).Publish(expiredRecipe, null), "過期", "發布綁定已過期校正的配方");
            string imagePath = Path.Combine(work, "64x48.pgm");
            byte[] pixels    = new byte[64 * 48];
            pixels[20 * 64 + 20] = 255;
            File.WriteAllBytes(imagePath, Pgm(64, 48, pixels));
            var             results                = new ResultRepository(Path.Combine(work, "Results"));
            var             runtime                = new Runtime(results);
            PublishedRecipe expiredRuntimeSnapshot = RecipeRepository.CreatePreview(expiredRecipe, null) with { IsPublished = true, Calibration = expired };

            using(InspectionOutput expiredOutput = Run(runtime, expiredRuntimeSnapshot, imagePath, "EXPIRED"))
            {
                Require(expiredOutput.Record.Status == InspectionStatus.ERROR && expiredOutput.Record.Status != InspectionStatus.OK && expiredOutput.Record.Detail.Contains("過期", StringComparison.Ordinal) && expiredOutput.Record.Tools.Single().Status == InspectionStatus.NOT_INSPECTED, "Runtime 未以 ERROR 完整紀錄拒絕過期校正");
            }
            string wrongSizePath = Path.Combine(work, "32x32.pgm");
            File.WriteAllBytes(wrongSizePath, Pgm(32, 32, new byte[32 * 32]));
            PublishedRecipe validSnapshot = RecipeRepository.CreatePreview(boundRecipe, null) with { IsPublished = true, Calibration = loaded.Calibration };

            using(InspectionOutput wrongSize = Run(runtime, validSnapshot, wrongSizePath, "WRONG-SIZE"))
            {
                Require(wrongSize.Record.Status == InspectionStatus.ERROR && wrongSize.Record.Status != InspectionStatus.OK && wrongSize.Record.Detail.Contains("尺寸", StringComparison.Ordinal) && wrongSize.Record.Tools.Single().Status == InspectionStatus.NOT_INSPECTED, "Runtime 未以 ERROR 完整紀錄拒絕不同尺寸影像");
            }
            PublishedRecipe unresolvedSnapshot = RecipeRepository.CreatePreview(boundRecipe, null) with { IsPublished = true };

            using(InspectionOutput unresolved = Run(runtime, unresolvedSnapshot, imagePath, "UNRESOLVED"))
            {
                Require(unresolved.Record.Status == InspectionStatus.ERROR && unresolved.Record.Status != InspectionStatus.OK && unresolved.Record.Detail.Contains("尚未解析", StringComparison.Ordinal), "Runtime 接受了尚未解析的綁定校正");
            }

            using(InspectionOutput validOutput = Run(runtime, validSnapshot, imagePath, "IDENTITY"))
            {
                Require(validOutput.Record.Status == InspectionStatus.OK && validOutput.Overlay is not null, "單位矩陣與零畸變的綁定檢測未能正常執行");
            }
            VerifyRuntimePreparesGoldenReference(work, calibrations, now);
            VerifyMetricMeasurements(work, calibrations, recipeRepository, calibration);
            VerifyTrainingUsesSamePreparation(work, calibrations, now);
        }

        /// <summary>確認越界記憶體校正導致的非有限公制結果以工具錯誤拒絕。</summary>
        private static void VerifyNonFiniteMetricHandling(string work, CalibrationModel model, DateTimeOffset now)
        {
            const int width   = 64, height = 48, templateWidth = 9, templateHeight = 8;
            byte[]    pattern = new byte[templateWidth * templateHeight];
            new Random(81).NextBytes(pattern);
            byte[] candidatePixels = new byte[width * height];
            byte[] referencePixels = new byte[width * height];

            for(int y = 0; y < templateHeight; y++)
            {
                Array.Copy(pattern, y * templateWidth, candidatePixels, (20 + y) * width + 28, templateWidth);
                Array.Copy(pattern, y * templateWidth, referencePixels, y * width,             templateWidth);
            }
            byte[] profile = [10, 10, 10, 30, 110, 150, 150, 150, 150, 150, 110, 30, 10, 10, 10, 10, 10, 10, 10, 10];

            for(int y = 38; y < 44; y++)
                Array.Copy(profile, 0, candidatePixels, y * width, profile.Length);
            byte[]    candidateBytes     = Pgm(width, height, candidatePixels);
            byte[]    referenceBytes     = Pgm(width, height, referencePixels);
            var       locate             = new InspectionTool(Guid.NewGuid(), "越界尺度定位", ToolKind.TemplateLocation, true, new Roi(10, 6,  45, 35), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Template = new TemplateLimits(new Roi(0, 0, templateWidth, templateHeight), 0.9, 0.05) };
            var       caliper            = new InspectionTool(Guid.NewGuid(), "越界尺度間距", ToolKind.Caliper,          true, new Roi(1,  38, 15, 4),  0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Caliper  = new CaliperLimits(CaliperAxis.Horizontal, EdgePolarity.Rising, 50, true, 0, 20) };
            var       invalidCalibration = new CalibrationVersion(Guid.NewGuid(), 1, "記憶體越界尺度", "verification", now.AddMinutes(-1), now.AddDays(1), model, Samples(), new MetricScale(1e308, 1e308, 1, "越界測試"));
            using var candidate          = NativeInspector.Open(candidateBytes);
            using var reference          = NativeInspector.Open(referenceBytes);
            ExpectInvalidData(() => ToolExecutor.Execute(candidate, reference, locate,  false, calibration: invalidCalibration), "公制換算結果非有限值", "ToolExecutor 模板定位 mm 換算");
            ExpectInvalidData(() => ToolExecutor.Execute(candidate, null,      caliper, false, calibration: invalidCalibration), "公制換算結果非有限值", "ToolExecutor Caliper mm 換算");
            Recipe          recipe     = new(Guid.NewGuid(), 1, "越界尺度拒絕", "K13-METRIC-OVERFLOW", [locate]) { CalibrationReference = new CalibrationReference(invalidCalibration.Id, invalidCalibration.Version) };
            PublishedRecipe snapshot   = RecipeRepository.CreatePreview(recipe, referenceBytes) with { Calibration = invalidCalibration };
            string          sourcePath = Path.Combine(work, "metric-overflow-candidate.pgm");
            File.WriteAllBytes(sourcePath, candidateBytes);
            using InspectionOutput output     = new Runtime(new ResultRepository(Path.Combine(work, "MetricOverflowResults"))).InspectAsync(snapshot, sourcePath, "METRIC-OVERFLOW", "K13", TimeSpan.FromSeconds(10), CancellationToken.None, persist: false, render: false).GetAwaiter().GetResult();
            ToolResult             toolResult = output.Record.Tools.Single();
            Require(output.Record.Status == InspectionStatus.ERROR && toolResult.Status == InspectionStatus.ERROR && output.Record.Detail.Contains("公制換算結果非有限值", StringComparison.Ordinal) && toolResult.Measurements is null, "Runtime 未將非有限公制換算記為 ERROR 且清除量測");
        }

        /// <summary>驗證 UI 輸入、發布、載入與產品預設公制／治具邊界。</summary>
        private static void VerifyMetricSafetyBoundaries(string work, CalibrationModel model, DateTimeOffset now)
        {
            foreach((string known, string pixels, double expected) in new[] { ("1e-9", "1", 1e-9), ("1000", "1", 1e3), ("1000000000", "1000000000", 1d) })
            {
                MetricScale result = CalibrationDialog.ReadMetricScale(known, pixels, null) ?? throw new InvalidOperationException("UI 未接受邊界內的公制尺度。");
                Require(result.MillimetersPerPixel == expected, "UI 接受的邊界尺度值不符。");
            }

            foreach((string known, string pixels, string expectedMessage, string label) in new[] { ("1e308", "1", "標件長度與實測像素長度", "UI 拒絕 1e308 mm / 1 px"), ("0", "1", "大於 0", "UI 拒絕零標件長度"), ("-1", "1", "大於 0", "UI 拒絕負標件長度"), ("1", "0", "大於 0", "UI 拒絕零實測像素長度"), ("1", "-1", "大於 0", "UI 拒絕負實測像素長度"), ("NaN", "1", "有效數字", "UI 拒絕 NaN"), ("5e-10", "1", "1e-9 至 1e3", "UI 拒絕低於尺度下限"), ("1001", "1", "1e-9 至 1e3", "UI 拒絕高於尺度上限"), ("1000000001", "1000000001", "不超過", "UI 拒絕超過 1e9 的長度"), ("1", "1000000001", "不超過", "UI 拒絕超過 1e9 的像素長度") })
            {
                ExpectInvalidData(() => CalibrationDialog.ReadMetricScale(known, pixels, null), expectedMessage, label);
            }

            foreach((string x, string y) in new[] { ("2000000", "0"), ("-2000000", "0") })
                ExpectInvalidData(() => CalibrationDialog.ReadFixtureFrame(x, y, null), "絕對值不可超過 1,000,000", "UI 拒絕超界治具原點 " + x);
            Require(CalibrationDialog.ReadFixtureFrame("1000000", "-1000000", null) is { OriginXPixels: 1_000_000, OriginYPixels: -1_000_000 }, "UI 未接受治具原點的有限邊界值");
            var invalidMetrics    = new (string Name, MetricScale Value, string Message)[] { ("1e308 mm / 1 px", new MetricScale(1e308, 1e308, 1, null), "標件長度與實測像素長度"), ("零長度", new MetricScale(0, 0, 1, null), "大於 0"), ("負長度", new MetricScale(-1, -1, 1, null), "大於 0"), ("NaN", new MetricScale(double.NaN, double.NaN, 1, null), "有限值"), ("低於尺度下限", new MetricScale(5e-10, 5e-10, 1, null), "1e-9 至 1e3"), ("高於尺度上限", new MetricScale(1001, 1001, 1, null), "1e-9 至 1e3"), ("標件長度超界", new MetricScale(1, 1_000_000_001, 1_000_000_001, null), "不超過"), ("實測像素超界", new MetricScale(1e9 / 1_000_000_001, 1e9, 1_000_000_001, null), "不超過") };
            var publishRepository = new CalibrationRepository(Path.Combine(work, "MetricPublish"));

            foreach((string name, MetricScale value, string message) in invalidMetrics)
                ExpectInvalidData(() => publishRepository.Publish(Guid.NewGuid(), "越界尺度", "verification", now.AddMinutes(-1), now.AddDays(1), model, Samples(), value), message, "Publish 拒絕 " + name);
            var invalidFixtures = new (string Name, FixtureFrame Value, string Message)[] { ("正原點超界", new FixtureFrame(2_000_000, 0, null), "絕對值不可超過 1,000,000"), ("負原點超界", new FixtureFrame(-2_000_000, 0, null), "絕對值不可超過 1,000,000"), ("NaN 原點", new FixtureFrame(double.NaN, 0, null), "必須是有限值") };

            foreach((string name, FixtureFrame value, string message) in invalidFixtures)
            {
                ExpectInvalidData(() => publishRepository.Publish(Guid.NewGuid(), "越界治具", "verification", now.AddMinutes(-1), now.AddDays(1), model, Samples(), new MetricScale(1, 1, 1, null), value), message, "Publish 拒絕 " + name);
            }
            CalibrationRepository validRepository = new(Path.Combine(work, "MetricValid"));

            foreach(MetricScale value in new[] { new MetricScale(1e-9, 1e-9, 1, null), new MetricScale(1e3, 1e3, 1, null), new MetricScale(1, 1e9, 1e9, null) })
            {
                CalibrationVersion published = validRepository.Publish(Guid.NewGuid(), "尺度邊界", "verification", now.AddMinutes(-1), now.AddDays(1), model, Samples(), value, new FixtureFrame(1e6, -1e6, null));
                CalibrationVersion loaded    = validRepository.Load(published.Id, published.Version);
                Require(loaded.MetricScale == value && loaded.FixtureFrame is { OriginXPixels: 1e6, OriginYPixels: -1e6 }, "Publish/Load 未接受並往返合法的公制與治具邊界");
            }
            CalibrationRepository loadRepository = new(Path.Combine(work, "MetricLoad"));

            foreach((string name, MetricScale value, string message) in invalidMetrics)
            {
                CalibrationVersion valid = loadRepository.Publish(Guid.NewGuid(), "待篡改尺度", "verification", now.AddMinutes(-1), now.AddDays(1), model, Samples(), new MetricScale(1, 1, 1, null));

                RewriteCalibration(Path.Combine(work, "MetricLoad"), valid, payload =>
                {
                    XElement metric = payload.Element("MetricScale")!;
                    SetNumber(metric, "MillimetersPerPixel",    value.MillimetersPerPixel);
                    SetNumber(metric, "KnownLengthMillimeters", value.KnownLengthMillimeters);
                    SetNumber(metric, "MeasuredLengthPixels",   value.MeasuredLengthPixels);
                });
                ExpectInvalidData(() => loadRepository.Load(valid.Id, valid.Version), message, "Load 拒絕已重算雜湊的 " + name);
            }

            foreach((string name, FixtureFrame value, string message) in invalidFixtures)
            {
                CalibrationVersion valid = loadRepository.Publish(Guid.NewGuid(), "待篡改治具", "verification", now.AddMinutes(-1), now.AddDays(1), model, Samples(), new MetricScale(1, 1, 1, null), new FixtureFrame(0, 0, null));

                RewriteCalibration(Path.Combine(work, "MetricLoad"), valid, payload =>
                {
                    XElement fixture = payload.Element("FixtureFrame")!;
                    SetNumber(fixture, "OriginXPixels", value.OriginXPixels);
                    SetNumber(fixture, "OriginYPixels", value.OriginYPixels);
                });
                ExpectInvalidData(() => loadRepository.Load(valid.Id, valid.Version), message, "Load 拒絕已重算雜湊的 " + name);
            }
        }

        /// <summary>確認帶與不帶 Calibration 元素的配方往返及 XSD 驗證。</summary>
        private static void VerifyRecipeXml(Recipe recipe, CalibrationReference? expectedReference)
        {
            XElement           payload      = RecipeXml.CreatePayload(recipe, null);
            byte[]             payloadBytes = RecipeXml.Serialize(payload);
            XElement           envelope     = new("RecipeEnvelope", new XAttribute("sha256", Convert.ToHexString(SHA256.HashData(payloadBytes))), payload);
            using MemoryStream stream       = new(RecipeXml.Serialize(envelope));
            XDocument          document     = XDocument.Load(stream);
            string             schemaPath   = Path.Combine(AppContext.BaseDirectory, "recipe-schema.xsd");
            XmlSchemaSet       schemas      = new() { XmlResolver = null };

            using(XmlReader reader = XmlReader.Create(schemaPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                schemas.Add(null, reader);
            }
            schemas.Compile();
            document.Validate(schemas, null);
            (Recipe Recipe, byte[]? GoldenSample) parsed = RecipeXml.ParsePayload(document.Root!.Element("Payload")!);
            Require(parsed.Recipe.CalibrationReference == expectedReference && (expectedReference is null ? document.Root.Element("Payload")!.Element("Recipe")!.Element("Calibration") is null : document.Root.Element("Payload")!.Element("Recipe")!.Element("Calibration") is not null), "Recipe XML 校正參照缺少或往返不一致");
        }

        /// <summary>驗證模板世界座標與 Caliper mm 距離並保留原始 px 量測。</summary>
        private static void VerifyMetricMeasurements(string work, CalibrationRepository calibrations, RecipeRepository recipes, CalibrationVersion calibration)
        {
            const int width   = 64, height = 48, templateWidth = 9, templateHeight = 8, templateX = 28, templateY = 19;
            byte[]    pattern = new byte[templateWidth * templateHeight];
            new Random(17).NextBytes(pattern);
            byte[] candidate = new byte[width * height];

            for(int y = 0; y < templateHeight; y++)
            {
                Array.Copy(pattern, y * templateWidth, candidate, (templateY + y) * width + templateX, templateWidth);
            }
            byte[] profile = [10, 10, 10, 30, 110, 150, 150, 150, 150, 150, 110, 30, 10, 10, 10, 10, 10, 10, 10, 10];

            for(int y = 38; y < 44; y++)
            {
                Array.Copy(profile, 0, candidate, y * width, profile.Length);
            }
            string candidatePath   = Path.Combine(work, "metric-candidate.pgm");
            string referencePath   = Path.Combine(work, "metric-reference.pgm");
            byte[] referencePixels = new byte[width * height];

            for(int y = 0; y < templateHeight; y++)
            {
                Array.Copy(pattern, y * templateWidth, referencePixels, y * width, templateWidth);
            }
            byte[] reference = Pgm(width,                height, referencePixels);
            File.WriteAllBytes(candidatePath, Pgm(width, height, candidate));
            File.WriteAllBytes(referencePath, reference);
            InspectionTool  locate   = new(Guid.NewGuid(), "模板定位", ToolKind.TemplateLocation, true, new Roi(10, 6,  45, 35), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Template = new TemplateLimits(new Roi(0, 0, templateWidth, templateHeight), 0.9, 0.05) };
            InspectionTool  caliper  = new(Guid.NewGuid(), "間距", ToolKind.Caliper, true, new Roi(1,             38, 15, 4), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Caliper   = new CaliperLimits(CaliperAxis.Horizontal, EdgePolarity.Rising, 50, true, 0, 20) };
            Recipe          recipe   = new(Guid.NewGuid(), 1, "公制量測", "K13-METRIC", [locate, caliper]) { CalibrationReference                                                                     = new CalibrationReference(calibration.Id, calibration.Version) };
            PublishedRecipe snapshot = recipes.Publish(recipe, reference);
            Require(snapshot.Calibration is not null, "公制量測配方沒有解析校正快照");
            using InspectionOutput output = Run(new Runtime(new ResultRepository(Path.Combine(work, "MetricResults"))), snapshot, candidatePath, "METRIC");
            Require(output.Record.Status == InspectionStatus.OK, "帶校正的模板／Caliper 檢測未通過：" + output.Record.Detail);
            ImageMeasurement[] templateMetrics = output.Record.Tools.Single(tool => tool.ToolId == locate.Id).Measurements!;
            Require(templateMetrics.Single(m => m.Name == "定位 X").Value == templateX && templateMetrics.Single(m => m.Name == "定位 Y").Value == templateY && Math.Abs(templateMetrics.Single(m => m.Unit == "mm" && m.Name.Contains("定位 X", StringComparison.Ordinal)).Value - 9) < 1e-9 && Math.Abs(templateMetrics.Single(m => m.Unit == "mm" && m.Name.Contains("定位 Y", StringComparison.Ordinal)).Value + 0.5) < 1e-9, "模板定位的 px 或治具世界座標 mm 不符");
            ImageMeasurement[] caliperMetrics = output.Record.Tools.Single(tool => tool.ToolId == caliper.Id).Measurements!;
            Require(Math.Abs(caliperMetrics.Single(m => m.Name == "邊緣間距" && m.Unit == "px").Value - 6.8) < 1e-6 && Math.Abs(caliperMetrics.Single(m => m.Name == "邊緣間距" && m.Unit == "mm").Value - 3.4) < 1e-6, "Caliper px 距離或換算 mm 距離不符");
            _ = calibrations.Load(calibration.Id, calibration.Version);
        }

        /// <summary>確認 Runtime 對候選與相同位元組的 GoldenDifference 基準圖套用相同去畸變。</summary>
        private static void VerifyRuntimePreparesGoldenReference(string work, CalibrationRepository calibrations, DateTimeOffset now)
        {
            const int          width          = 64, height = 48;
            CalibrationModel   distortedModel = IdentityModel(width, height) with { Matrix = [40, 0, 32, 0, 40, 24, 0, 0, 1], Distortion = [0.45, 0.08, 0.002, -0.002, 0] };
            CalibrationVersion calibration    = calibrations.Publish(Guid.NewGuid(), "Golden 參考去畸變", "verification", now.AddMinutes(-1), now.AddDays(1), distortedModel, Samples());
            byte[]             pixels         = PatternImage(width, height, 73);
            byte[]             identicalImage = Pgm(width, height, pixels);
            string             sourcePath     = Path.Combine(work, "golden-reference-identical.pgm");
            File.WriteAllBytes(sourcePath, identicalImage);
            InspectionTool         tool     = new(Guid.NewGuid(), "同圖差異", ToolKind.GoldenDifference, true, new Roi(0, 0, width, height), 0, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            Recipe                 recipe   = new(Guid.NewGuid(), 1, "Golden 同圖去畸變", "K13-GOLDEN", [tool]) { CalibrationReference = new CalibrationReference(calibration.Id, calibration.Version) };
            PublishedRecipe        snapshot = RecipeRepository.CreatePreview(recipe, identicalImage) with { Calibration = calibration };
            Runtime                runtime  = new(new ResultRepository(Path.Combine(work, "GoldenReferenceResults")));
            using InspectionOutput output   = runtime.InspectAsync(snapshot, sourcePath, "GOLDEN-IDENTICAL", "K13", TimeSpan.FromSeconds(10), CancellationToken.None, persist: false, render: false).GetAwaiter().GetResult();
            Require(output.Record.Status == InspectionStatus.OK && output.Record.Tools.Single().Status == InspectionStatus.OK, $"相同位元組的校正 GoldenDifference 影像未通過：{output.Record.Status} / {output.Record.Detail}");
            byte[]                 mismatchedReference = Pgm(32, 32, PatternImage(32, 32, 74));
            PublishedRecipe        mismatchedSnapshot  = RecipeRepository.CreatePreview(recipe, mismatchedReference) with { Calibration = calibration };
            using InspectionOutput rejectedReference   = runtime.InspectAsync(mismatchedSnapshot, sourcePath, "GOLDEN-WRONG-SIZE", "K13", TimeSpan.FromSeconds(10), CancellationToken.None, persist: false, render: false).GetAwaiter().GetResult();
            Require(rejectedReference.Record.Status == InspectionStatus.ERROR && rejectedReference.Record.Detail.Contains("尺寸", StringComparison.Ordinal) && rejectedReference.Record.Tools.Single().Status == InspectionStatus.NOT_INSPECTED, "Runtime 未以 ERROR 拒絕尺寸與校正不符的 Golden 參考影像");
            byte[]                 sixteenBitReference = [.. "P5\n64 48\n65535\n"u8, .. new byte[width * height * 2]];
            PublishedRecipe        sixteenBitSnapshot  = RecipeRepository.CreatePreview(recipe, sixteenBitReference) with { Calibration = calibration };
            using InspectionOutput rejectedBitDepth    = runtime.InspectAsync(sixteenBitSnapshot, sourcePath, "GOLDEN-WRONG-DEPTH", "K13", TimeSpan.FromSeconds(10), CancellationToken.None, persist: false, render: false).GetAwaiter().GetResult();
            Require(rejectedBitDepth.Record.Status == InspectionStatus.ERROR && rejectedBitDepth.Record.Detail.Contains("位元深度", StringComparison.Ordinal) && rejectedBitDepth.Record.Tools.Single().Status == InspectionStatus.NOT_INSPECTED, "Runtime 未以 ERROR 拒絕位元深度與校正不符的 Golden 參考影像");
        }

        /// <summary>比對校正訓練／驗證結果與手動逐張去畸變後的相同資料集。</summary>
        private static void VerifyTrainingUsesSamePreparation(string work, CalibrationRepository calibrations, DateTimeOffset now)
        {
            const int          width          = 64, height = 48;
            CalibrationModel   distortedModel = IdentityModel(width, height) with { Matrix = [55, 0, 32, 0, 55, 24, 0, 0, 1], Distortion = [0.18, -0.025, 0.001, -0.001, 0] };
            CalibrationVersion calibration    = calibrations.Publish(Guid.NewGuid(), "訓練去畸變", "verification", now.AddMinutes(-1), now.AddDays(1), distortedModel, Samples());
            InspectionTool     tool           = new(Guid.NewGuid(), "差異", ToolKind.GoldenDifference, true, null, 40, 3, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3);
            Recipe             recipe         = new(Guid.NewGuid(), 1, "訓練前處理", "K13-TRAIN", [tool]) { CalibrationReference = new CalibrationReference(calibration.Id, calibration.Version) };
            byte[]             goldenPixels   = PatternImage(width, height, 31);
            byte[]             golden         = Pgm(width, height, goldenPixels);
            byte[]             good           = goldenPixels.Select(pixel => (byte)Math.Min(byte.MaxValue, pixel + 5)).ToArray();
            byte[]             bad            = goldenPixels.ToArray();

            for(int y = 20; y < 25; y++)
            {
                for(int x = 30; x < 36; x++)
                {
                    bad[y * width + x] = 240;
                }
            }
            string rawRoot = Path.Combine(work,    "raw-training");
            string rawGood = Path.Combine(rawRoot, "good"), rawBad = Path.Combine(rawRoot, "bad");
            Directory.CreateDirectory(rawGood);
            Directory.CreateDirectory(rawBad);
            File.WriteAllBytes(Path.Combine(rawGood, "good.pgm"), Pgm(width, height, good));
            File.WriteAllBytes(Path.Combine(rawBad,  "bad.pgm"),  Pgm(width, height, bad));
            PublishedRecipe calibrationRecipe = RecipeRepository.CreatePreview(recipe, golden) with { Calibration = calibration };
            string          manualRoot        = Path.Combine(work,       "manual-training");
            string          manualGood        = Path.Combine(manualRoot, "good"), manualBad = Path.Combine(manualRoot, "bad");
            Directory.CreateDirectory(manualGood);
            Directory.CreateDirectory(manualBad);
            byte[] manualGolden = UndistortPng(golden, calibrationRecipe, Path.Combine(manualRoot, "golden.png"));
            _ = UndistortPng(File.ReadAllBytes(Path.Combine(rawGood, "good.pgm")), calibrationRecipe, Path.Combine(manualGood, "good.png"));
            _ = UndistortPng(File.ReadAllBytes(Path.Combine(rawBad,  "bad.pgm")),  calibrationRecipe, Path.Combine(manualBad,  "bad.png"));
            SampleTrainer.Dataset        rawDataset     = SampleTrainer.ReadDataset(rawGood,    rawBad,    [SampleTrainer.Hash(golden)],       CancellationToken.None);
            SampleTrainer.Dataset        manualDataset  = SampleTrainer.ReadDataset(manualGood, manualBad, [SampleTrainer.Hash(manualGolden)], CancellationToken.None);
            SampleTrainer.TrainingResult boundTraining  = SampleTrainer.Train(rawDataset,    golden,       tool, 8, CancellationToken.None, calibrationRecipe: calibrationRecipe);
            SampleTrainer.TrainingResult manualTraining = SampleTrainer.Train(manualDataset, manualGolden, tool, 8, CancellationToken.None);
            Require(boundTraining.Scores.Length == manualTraining.Scores.Length && boundTraining.Scores.Zip(manualTraining.Scores).All(pair => SameScore(pair.First, pair.Second)), "綁定校正的訓練結果不同於標準與候選皆手動去畸變的結果");
            SampleTrainer.Score boundValidation  = SampleTrainer.Validate(rawDataset,    golden,       tool, CancellationToken.None, calibrationRecipe: calibrationRecipe);
            SampleTrainer.Score manualValidation = SampleTrainer.Validate(manualDataset, manualGolden, tool, CancellationToken.None);
            Require(SameScore(boundValidation, manualValidation), "綁定校正的獨立驗證結果不同於標準與候選皆手動去畸變的結果");
        }

        /// <summary>以共用前處理產生可由現有解碼器讀取的去畸變 PNG 真值影像。</summary>
        private static byte[] UndistortPng(byte[] bytes, PublishedRecipe recipe, string path)
        {
            using VisionImage raw      = NativeInspector.Open(bytes);
            using VisionImage prepared = Runtime.PrepareFrame(recipe, raw, DateTimeOffset.UtcNow) ?? throw new InvalidOperationException("測試配方沒有套用校正。");
            using Bitmap      preview  = NativeInspector.Preview(prepared);
            preview.Save(path, ImageFormat.Png);
            return File.ReadAllBytes(path);
        }

        /// <summary>比較訓練／驗證中所有門檻與計數欄位及診斷內容。</summary>
        private static bool SameScore(SampleTrainer.Score first, SampleTrainer.Score second) => first.Threshold == second.Threshold && first.GoodAccepted == second.GoodAccepted && first.GoodRejected == second.GoodRejected && first.BadAccepted == second.BadAccepted && first.BadRejected == second.BadRejected && first.GoodErrors == second.GoodErrors && first.BadErrors == second.BadErrors && first.ErrorDetails.SequenceEqual(second.ErrorDetails);

        /// <summary>以通用真值模型建立與指定影像同尺寸的單位校正。</summary>
        private static CalibrationModel IdentityModel(int width, int height) => new(width, height, 3, 3, 1, [1, 0, width / 2d, 0, 1, height / 2d, 0, 0, 1], new double[5], 0, new double[5]);

        /// <summary>建立具有唯一檔名與 SHA-256 的五張校正樣本清單。</summary>
        private static CalibrationSample[] Samples() => Enumerable.Range(0, 5).Select(index => new CalibrationSample($"view-{index}.png", Convert.ToHexString(SHA256.HashData([(byte)index, 0x4B, 0x31, 0x33])), 0)).ToArray();

        /// <summary>建立供校正錯誤路徑驗證使用的啟用亮區工具。</summary>
        private static InspectionTool BrightTool() => new(Guid.NewGuid(), "亮區", ToolKind.Bright, true, null, 200, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3);

        /// <summary>執行單張影像，並回傳已完成或錯誤狀態的完整 Runtime 紀錄。</summary>
        private static InspectionOutput Run(Runtime runtime, PublishedRecipe recipe, string path, string serial) => runtime.InspectAsync(recipe, path, serial, "K13", TimeSpan.FromSeconds(10), CancellationToken.None).GetAwaiter().GetResult();

        /// <summary>產生指定尺寸、具固定偽隨機內容的灰階測試影像。</summary>
        private static byte[] PatternImage(int width, int height, int seed)
        {
            byte[] pixels = new byte[width * height];
            new Random(seed).NextBytes(pixels);
            return pixels;
        }

        /// <summary>以 P5 編碼保存 8-bit 灰階測試影像。</summary>
        private static byte[] Pgm(int width, int height, byte[] pixels) => [.. "P5\n"u8, .. Encoding.ASCII.GetBytes($"{width} {height}\n255\n"), .. pixels];

        /// <summary>修改發布 XML 的指定量測值並重算 Payload 雜湊，以測試 Load 的內容驗證。</summary>
        private static void RewriteCalibration(string repositoryRoot, CalibrationVersion version, Action<XElement> update)
        {
            string    path     = Path.Combine(repositoryRoot, version.Id.ToString("N"), version.Version.ToString("D8", CultureInfo.InvariantCulture) + ".xml");
            XDocument document = XDocument.Load(path, LoadOptions.PreserveWhitespace);
            XElement  payload  = document.Root?.Element("Payload") ?? throw new InvalidDataException("測試校正 XML 缺少 Payload。");
            update(payload);
            byte[] payloadBytes = new UTF8Encoding(false, true).GetBytes(payload.ToString(SaveOptions.DisableFormatting));
            document.Root!.SetAttributeValue("sha256", Convert.ToHexString(SHA256.HashData(payloadBytes)));
            File.WriteAllText(path, document.Root.ToString(SaveOptions.DisableFormatting), new UTF8Encoding(false, true));
        }

        /// <summary>以 round-trip 格式寫入手改校正 XML 的數值欄位。</summary>
        private static void SetNumber(XElement parent, string name, double value)
        {
            XElement element = parent.Element(name) ?? throw new InvalidDataException($"測試 XML 缺少 {name}。");
            element.Value = value.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>拒絕不符合指定條件或不含預期繁中原因的操作。</summary>
        private static void ExpectInvalidOperation(Action action, string expected, string label)
        {
            try
            {
                action();
            }
            catch(InvalidOperationException error) when(error.Message.Contains(expected, StringComparison.Ordinal))
            {
                return;
            }
            throw new InvalidOperationException($"{label}未拒絕或錯誤訊息不符。");
        }

        /// <summary>拒絕未以指定原因丟出 InvalidDataException 的校正儲存操作。</summary>
        private static void ExpectInvalidData(Action action, string expected, string label)
        {
            try
            {
                action();
            }
            catch(InvalidDataException error) when(error.Message.Contains(expected, StringComparison.Ordinal))
            {
                return;
            }
            throw new InvalidOperationException($"{label}未拒絕或錯誤訊息不符。");
        }

        /// <summary>在驗證條件不成立時中止本項回歸。</summary>
        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException("校正綁定驗證失敗：" + message);
            }
        }
    }
}
