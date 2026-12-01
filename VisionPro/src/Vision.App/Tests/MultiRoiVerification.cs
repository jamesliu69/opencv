using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace VisionPro
{
    /// <summary>驗證 ROI 相容格式、多 ROI 執行合併、校驗規則與影像座標。</summary>
    internal static class MultiRoiVerification
    {
        /// <summary>以 base 既有單 ROI 配方位元組及雜湊作不可變相容基準。</summary>
        private const string BaseSingleRoiXml = "<RecipeEnvelope sha256=\"4848E483783CE81B5893C3C96C7F6C4E59F8CB0971912514C999969448685EB7\">" + "<Payload schemaVersion=\"1\"><Recipe><Id>11111111-1111-1111-1111-111111111111</Id>" + "<Version>1</Version><Product>ROI compatibility</Product><PartNumber>001</PartNumber><Tools><Tool>" + "<Id>22222222-2222-2222-2222-222222222222</Id><Name>Bright</Name><Kind>Bright</Kind>" + "<Enabled>true</Enabled><Region><X>2</X><Y>3</Y><Width>10</Width><Height>11</Height></Region>" + "<Threshold>40</Threshold><MinArea>1</MinArea><MinCount>0</MinCount><MaxCount>0</MaxCount>" + "<MaxItemArea>-1</MaxItemArea><Alignment>Fixed</Alignment><Morphology>None</Morphology>" + "<KernelSize>3</KernelSize></Tool></Tools></Recipe></Payload></RecipeEnvelope>";

        /// <summary>保存 base payload 的固定 SHA-256，防止單 ROI envelope 漂移。</summary>
        private const string BaseSingleRoiPayloadHash = "4848E483783CE81B5893C3C96C7F6C4E59F8CB0971912514C999969448685EB7";

        /// <summary>保存 base 完整單 ROI XML 檔案的固定 SHA-256。</summary>
        private const string BaseSingleRoiFileHash = "CFFA229CCDFCD3E2D053EBE57D1B327DD5202CCAAF3716BF9EC40C6B1A495759";

        /// <summary>以隔離檔案驗證 v1/v2 配方、逐 ROI 判定、訓練與疊圖。</summary>
        internal static void Run(string root, string? fixtures = null)
        {
            string work = Path.Combine(root, "multi-roi");
            Directory.CreateDirectory(work);
            var    first                   = new Roi(2, 3, 10, 11);
            var    fixedTool               = Tool("Bright", ToolKind.Bright) with { Id = Guid.Parse("22222222-2222-2222-2222-222222222222"), Region = first };
            var    fixedRecipe             = new Recipe(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, "ROI compatibility", "001", [fixedTool]);
            string compatibilityRoot       = Path.Combine(work, "single-roi");
            var    compatibilityRepository = new RecipeRepository(compatibilityRoot);
            compatibilityRepository.SaveDraft(fixedRecipe, null);
            string compatibilityPath = Path.Combine(compatibilityRoot, "drafts", $"{fixedRecipe.Id:N}.xml");
            byte[] actualBytes       = File.ReadAllBytes(compatibilityPath);
            Require(actualBytes.SequenceEqual(Encoding.UTF8.GetBytes(BaseSingleRoiXml)) && Convert.ToHexString(SHA256.HashData(actualBytes)) == BaseSingleRoiFileHash, "單一 ROI 配方 XML 與 base 位元組或 SHA-256 不同");
            var singleDocument = XDocument.Load(compatibilityPath);
            var singlePayload  = singleDocument.Root!.Element("Payload")!;
            Require((int?)singlePayload.Attribute("schemaVersion") == 1 && Convert.ToHexString(SHA256.HashData(RecipeXml.Serialize(singlePayload))) == BaseSingleRoiPayloadHash, "單一 ROI payload 版本或 payload SHA-256 不同");
            ValidateSchema(compatibilityPath);
            string legacyRoot   = Path.Combine(work,       "legacy-v1");
            string legacyDrafts = Path.Combine(legacyRoot, "drafts");
            Directory.CreateDirectory(legacyDrafts);
            File.WriteAllBytes(Path.Combine(legacyDrafts, $"{fixedRecipe.Id:N}.xml"), actualBytes);
            var legacy = new RecipeRepository(legacyRoot).LoadDraft(fixedRecipe.Id);
            Require(legacy.Recipe.Tools.Single().Region == first && legacy.Recipe.Tools.Single().Regions is null, "既有 v1 單 ROI 配方載入後改變模型形狀");
            var    repository        = new RecipeRepository(Path.Combine(work, "recipes"));
            var    results           = new ResultRepository(Path.Combine(work, "results"));
            var    runtime           = new Runtime(results);
            var    second            = new Roi(30, 32, 18, 19);
            var    multiTool         = Tool("多區亮區", ToolKind.Bright) with { Region = first, Regions = [first, second] };
            var    multiPublished    = repository.Publish(new Recipe(Guid.NewGuid(), 1, "多 ROI", "MR-001", [multiTool]), null);
            string multiPath         = Path.Combine(work, "recipes", "published", multiPublished.Recipe.Id.ToString("N"), "00000001.xml");
            var    multiDocument     = XDocument.Load(multiPath, LoadOptions.PreserveWhitespace);
            var    multiPayload      = multiDocument.Root!.Element("Payload")!;
            var    serializedRegions = multiPayload.Element("Recipe")!.Element("Tools")!.Element("Tool")!.Element("Regions")!.Elements("Region").ToArray();
            ValidateSchema(multiPath);
            var roundTrip        = repository.LoadPublished(multiPublished.Recipe.Id, 1).Recipe.Tools.Single();
            var roundTripRegions = roundTrip.Regions;
            Require((int?)multiPayload.Attribute("schemaVersion") == 2 && serializedRegions.Length == 2 && roundTrip.Region == first && roundTripRegions is { Count: 2 } && roundTripRegions.SequenceEqual([first, second]), "v2 Regions 發布、順序或內容往返不一致");
            var invalidModels = new[] { Tool("Caliper", ToolKind.Caliper) with { Region = first, Regions = [first, second], Caliper = new CaliperLimits(CaliperAxis.Horizontal, EdgePolarity.Rising, 20, true, 1, 100) }, Tool("Template", ToolKind.TemplateLocation) with { Region = first, Regions = [first, second], Template = new TemplateLimits(new Roi(0, 0, 8, 8), .8, .05) } };

            foreach(var invalid in invalidModels)
                ExpectInvalid(() => RecipeRepository.Validate(new Recipe(Guid.NewGuid(), 1, "Invalid", "X", [invalid]), null, false));
            ExpectInvalid(() => RecipeRepository.Validate(new Recipe(Guid.NewGuid(), 1, "Empty Regions",     "X", [Tool("Empty",    ToolKind.Bright) with { Regions = [], Region = null }]),        null, false));
            ExpectInvalid(() => RecipeRepository.Validate(new Recipe(Guid.NewGuid(), 1, "Mismatched Region", "X", [Tool("Mismatch", ToolKind.Bright) with { Region = first, Regions = [second] }]), null, false));
            var tooMany = Enumerable.Repeat(new Roi(0, 0, 1, 1), 65).ToArray();
            ExpectInvalid(() => RecipeRepository.Validate(new Recipe(Guid.NewGuid(), 1, "Too many", "X", [Tool("Too many", ToolKind.Bright) with { Region = tooMany[0], Regions = tooMany }]), null, false));
            var bothRegionForms = new XElement(multiPayload);
            var bothTool        = bothRegionForms.Element("Recipe")!.Element("Tools")!.Element("Tool")!;
            bothTool.AddFirst(RecipeXml.CreatePayload(fixedRecipe, null).Element("Recipe")!.Element("Tools")!.Element("Tool")!.Element("Region")!);
            ExpectInvalid(() => RecipeXml.ParsePayload(bothRegionForms));
            var v1Regions = new XElement(multiPayload);
            v1Regions.SetAttributeValue("schemaVersion", 1);
            ExpectInvalid(() => RecipeXml.ParsePayload(v1Regions));
            var emptyRegions = new XElement(multiPayload);
            emptyRegions.Element("Recipe")!.Element("Tools")!.Element("Tool")!.Element("Regions")!.RemoveNodes();
            ExpectInvalid(() => RecipeXml.ParsePayload(emptyRegions));
            var singleRegionList        = new XElement(multiPayload);
            var singleRegionListElement = singleRegionList.Element("Recipe")!.Element("Tools")!.Element("Tool")!.Element("Regions")!;
            singleRegionListElement.RemoveNodes();
            singleRegionListElement.Add(new XElement(serializedRegions[0]));
            ExpectInvalid(() => RecipeXml.ParsePayload(singleRegionList));
            var excessiveRegions        = new XElement(multiPayload);
            var excessiveRegionsElement = excessiveRegions.Element("Recipe")!.Element("Tools")!.Element("Tool")!.Element("Regions")!;
            excessiveRegionsElement.RemoveNodes();
            excessiveRegionsElement.Add(Enumerable.Repeat(serializedRegions[0], 65).Select(region => new XElement(region)));
            ExpectInvalid(() => RecipeXml.ParsePayload(excessiveRegions));
            string goodPath = Path.Combine(root, "良品.png");
            string badPath  = Path.Combine(root, "不良品.png");
            Require(File.Exists(goodPath) && File.Exists(badPath), "缺少基準自我測試的 OK/NG 影像");
            var defectRegion   = new Roi(17, 22, 15, 12);
            var safeRegion     = new Roi(2,  2,  14, 14);
            var judgmentTool   = Tool("逐 ROI 判定", ToolKind.Bright) with { Region = defectRegion, Regions = [defectRegion, safeRegion] };
            var judgmentRecipe = repository.Publish(new Recipe(Guid.NewGuid(), 1, "逐 ROI 判定", "MR-NG", [judgmentTool]), null);

            using(var ng = Inspect(runtime, judgmentRecipe, badPath, render: true))
            {
                var toolResult = ng.Record.Tools.Single();
                Require(ng.Record.Status == InspectionStatus.NG && toolResult.Status == InspectionStatus.NG && toolResult.Findings is [{ X: 20, Y: 25, Width: 6, Height: 6, Area: 36 }] && toolResult.Detail.Contains("ROI 1", StringComparison.Ordinal) && toolResult.Detail.Contains("ROI 2", StringComparison.Ordinal), "一區 NG、一區 OK 未合併為 NG 或缺陷座標不是全影像座標");
                using var source   = NativeInspector.Open(File.ReadAllBytes(badPath));
                using var original = NativeInspector.Preview(source);
                Require(ng.Overlay is not null && RegionVisible(ng.Overlay, original, safeRegion), "多 ROI 疊圖未繪出第二個 ROI");
            }

            using(var ok = Inspect(runtime, judgmentRecipe, goodPath))
                Require(ok.Record.Status == InspectionStatus.OK && ok.Record.Tools.Single().Status == InspectionStatus.OK, "全部 ROI 通過時沒有回報 OK");
            var outside    = new Roi(60, 60, 8, 8);
            var outOfFrame = repository.Publish(new Recipe(Guid.NewGuid(), 1, "超出影像", "MR-ERROR", [judgmentTool with { Region = safeRegion, Regions = [safeRegion, outside] }]), null);

            using(var error = Inspect(runtime, outOfFrame, goodPath))
                Require(error.Record.Status == InspectionStatus.ERROR && error.Record.Tools.Single().Status == InspectionStatus.ERROR, "ROI 超出影像仍回報 OK 或 NG");
            var qualityLimits    = new QualityLimits(8, 0, 255, 0, 0);
            var qualitySingle    = Tool("品質", ToolKind.ImageQuality) with { Region = first, Quality = qualityLimits };
            var qualityOneRecipe = repository.Publish(new Recipe(Guid.NewGuid(), 1, "單 ROI 品質", "Q-1", [qualitySingle]), null);

            using(var quality = Inspect(runtime, qualityOneRecipe, goodPath))
                Require(quality.Record.Tools.Single().Measurements!.Select(item => item.Name).SequenceEqual(["位元深度", "平均亮度", "灰階標準差", "最低灰階", "最高灰階", "Laplacian 變異數"]), "ImageQuality 單一 ROI 量測名稱改變");
            var qualityMulti       = qualitySingle with { Regions = [first, second] };
            var qualityMultiRecipe = repository.Publish(new Recipe(Guid.NewGuid(), 1, "多 ROI 品質", "Q-N", [qualityMulti]), null);

            using(var quality = Inspect(runtime, qualityMultiRecipe, goodPath))
            {
                string[] names = quality.Record.Tools.Single().Measurements!.Select(item => item.Name).ToArray();
                Require(names.Length == 12 && names.Distinct(StringComparer.Ordinal).Count() == names.Length && names.Contains("平均亮度 [ROI 1]", StringComparer.Ordinal) && names.Contains("平均亮度 [ROI 2]", StringComparer.Ordinal), "ImageQuality 多 ROI 量測名稱未以穩定索引區分");
            }
            VerifyTrainer(work, goodPath);
            VerifyTranslation(repository, runtime, work);
            VerifyQr(repository, runtime, work, fixtures);
        }

        /// <summary>建立具有指定名稱、種類及預設檢測門檻的工具。</summary>
        private static InspectionTool Tool(string name, ToolKind kind) => new(Guid.NewGuid(), name, kind, true, null, 40, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);

        /// <summary>以 Runtime 檢測樣本，並將預覽疊圖交由呼叫端釋放。</summary>
        private static InspectionOutput Inspect(Runtime runtime, PublishedRecipe recipe, string path, bool render = false) => runtime.InspectAsync(recipe, path, "MULTI-" + Guid.NewGuid().ToString("N"), "MULTI", TimeSpan.FromSeconds(30), CancellationToken.None, persist: false, render: render).GetAwaiter().GetResult();

        /// <summary>建立訓練與獨立驗證樣本，確認 SampleTrainer 使用完整 ROI 清單。</summary>
        private static void VerifyTrainer(string work, string goldenPath)
        {
            string samples   = Path.Combine(work,    "trainer");
            string trainGood = Path.Combine(samples, "train-good");
            string trainBad  = Path.Combine(samples, "train-bad");
            string validGood = Path.Combine(samples, "valid-good");
            string validBad  = Path.Combine(samples, "valid-bad");

            foreach(string directory in new[] { trainGood, trainBad, validGood, validBad })
                Directory.CreateDirectory(directory);
            const int width = 64, height = 64;
            byte[]    good  = new byte[width * height];
            byte[]    bad   = (byte[])good.Clone();

            for(int y = 25; y < 31; y++)
                for(int x = 20; x < 26; x++)
                    bad[y * width + x] = 255;
            byte[] validGoodImage = (byte[])good.Clone();
            validGoodImage[^1] = 1;
            byte[] validBadImage = (byte[])bad.Clone();
            validBadImage[^1] = 1;
            WritePgm(Path.Combine(trainGood, "good.pgm"), width, height, good);
            WritePgm(Path.Combine(trainBad,  "bad.pgm"),  width, height, bad);
            WritePgm(Path.Combine(validGood, "good.pgm"), width, height, validGoodImage);
            WritePgm(Path.Combine(validBad,  "bad.pgm"),  width, height, validBadImage);
            var dataset = SampleTrainer.ReadDataset(trainGood, trainBad, [], CancellationToken.None);
            var roiTool = Tool("訓練多 ROI", ToolKind.Bright) with { Region = new Roi(0, 0, 12, 12), Regions = [new Roi(0, 0, 12, 12), new Roi(17, 22, 15, 12)] };
            var trained = SampleTrainer.Train(dataset, File.ReadAllBytes(goldenPath), roiTool, 8, CancellationToken.None);
            Require(trained.Best is { GoodAccepted: 1, BadRejected: 1, Errors: 0 }, "SampleTrainer 訓練未透過所有 ROI 判定");
            var validation = SampleTrainer.ReadDataset(validGood, validBad, dataset.Samples.Select(sample => sample.Hash), CancellationToken.None);
            var validated  = SampleTrainer.Validate(validation, File.ReadAllBytes(goldenPath), roiTool with { Threshold = trained.Best!.Threshold }, CancellationToken.None);
            Require(validated is { GoodAccepted: 1, BadRejected: 1, Errors: 0 }, "SampleTrainer 獨立驗證未透過所有 ROI 判定");
        }

        /// <summary>確認 Translation 多 ROI 仍由原生函式各自對完整影像求偏移。</summary>
        private static void VerifyTranslation(RecipeRepository repository, Runtime runtime, string work)
        {
            const int width     = 96, height = 80, dx = 4, dy = 3;
            byte[]    reference = new byte[width * height];
            byte[]    candidate = new byte[width * height];
            new Random(245).NextBytes(reference);

            for(int y = 0; y < height - dy; y++)
                Array.Copy(reference, y * width, candidate, (y + dy) * width + dx, width - dx);
            string referencePath = Path.Combine(work, "translation-reference.pgm");
            string candidatePath = Path.Combine(work, "translation-candidate.pgm");
            WritePgm(referencePath, width, height, reference);
            WritePgm(candidatePath, width, height, candidate);
            var       first  = new Roi(8,  8,  64, 48);
            var       second = new Roi(16, 14, 32, 24);
            var       tool   = Tool("平移多 ROI", ToolKind.GoldenDifference) with { Region = first, Regions = [first, second], Alignment = AlignmentMode.Translation, Threshold = 5 };
            var       recipe = repository.Publish(new Recipe(Guid.NewGuid(), 1, "平移多 ROI", "GD-N", [tool]), File.ReadAllBytes(referencePath));
            using var result = Inspect(runtime, recipe, candidatePath);
            Require(result.Record.Status == InspectionStatus.OK && result.Record.Tools.Single().Findings.Length == 0 && result.Record.Tools.Single().Detail.Contains("ROI 1 OK", StringComparison.Ordinal) && result.Record.Tools.Single().Detail.Contains("ROI 2 OK", StringComparison.Ordinal), "GoldenDifference Translation 多 ROI 未逐區通過");
        }

        /// <summary>確認 QR 多 ROI 對各區套用數量及文字限制並回傳全影像角點。</summary>
        private static void VerifyQr(RecipeRepository repository, Runtime runtime, string work, string? fixtures)
        {
            string fixture = Path.Combine(fixtures ?? Path.Combine(AppContext.BaseDirectory, "examples"), "quality_codes_fixture.png");
            Require(File.Exists(fixture), "缺少 QR 真值影像");
            using var image = NativeInspector.Open(File.ReadAllBytes(fixture));
            var       full  = NativeQualityCodes.DetectQr(image);
            Require(full.Codes.Length > 0 && full.Codes.All(code => code.Text == "VISIONPRO-QR-123"), "QR 真值影像內容與預期不符");
            Roi       codeRegion          = EncloseQr(full.Codes, image.Width, image.Height);
            Roi       emptyRegion         = FindEmptyQrRegion(image, codeRegion, full.Codes) ?? codeRegion;
            var       tool                = Tool("QR 多 ROI", ToolKind.QrCode) with { Region = codeRegion, Regions = [codeRegion, emptyRegion], Qr = new QrLimits(1, -1, "VISIONPRO-QR-123") };
            var       recipe              = repository.Publish(new Recipe(Guid.NewGuid(), 1, "QR 多 ROI", "QR-N", [tool]), null);
            using var result              = Inspect(runtime, recipe, fixture, render: true);
            var       toolResult          = result.Record.Tools.Single();
            bool      separateEmptyRegion = emptyRegion != codeRegion;
            var       codeResults         = toolResult.Codes;
            Require(result.Record.Status == (separateEmptyRegion ? InspectionStatus.NG : InspectionStatus.OK) && codeResults is { Length: > 0 } && codeResults[0].Text == full.Codes[0].Text && Math.Abs(codeResults[0].Corners[0].X - full.Codes[0].Corners[0].X) < .001f && toolResult.Measurements!.Select(measurement => measurement.Name).Distinct(StringComparer.Ordinal).Count() == 4 && toolResult.Detail.Contains("ROI 1", StringComparison.Ordinal) && toolResult.Detail.Contains("ROI 2", StringComparison.Ordinal), "QR 多 ROI 未逐區判定、彙總程式碼／量測或輸出原圖座標");
            using var original = NativeInspector.Preview(image);
            Require(result.Overlay is not null && RegionVisible(result.Overlay, original, emptyRegion), "QR 多 ROI 疊圖未顯示全部區域");
        }

        /// <summary>建立包含全部 QR 角點並留有邊界的影像座標 ROI。</summary>
        private static Roi EncloseQr(QrCodeDetection[] codes, int width, int height)
        {
            float minX   = codes.SelectMany(code => code.Corners).Min(point => point.X);
            float minY   = codes.SelectMany(code => code.Corners).Min(point => point.Y);
            float maxX   = codes.SelectMany(code => code.Corners).Max(point => point.X);
            float maxY   = codes.SelectMany(code => code.Corners).Max(point => point.Y);
            int   x      = Math.Max(0, (int)Math.Floor(minX)        - 16);
            int   y      = Math.Max(0, (int)Math.Floor(minY)        - 16);
            int   right  = Math.Min(width,  (int)Math.Ceiling(maxX) + 17);
            int   bottom = Math.Min(height, (int)Math.Ceiling(maxY) + 17);
            return new Roi(x, y, right - x, bottom - y);
        }

        /// <summary>搜尋不包含已解碼 QR 且尺寸符合原生限制的獨立影像區域。</summary>
        private static Roi? FindEmptyQrRegion(VisionImage image, Roi codeRegion, QrCodeDetection[] codes)
        {
            // ponytail: 固定真值圖以 24 px 格點尋找；若改成大型或多碼 fixture，應由 fixture metadata 指定空白 ROI。
            for(int y = 0; y + 24 <= image.Height; y += 24)
                for(int x = 0; x + 24 <= image.Width; x += 24)
                {
                    var candidate = new Roi(x, y, 24, 24);

                    if(Intersects(candidate, codeRegion) || codes.Any(code => code.Corners.Any(point => point.X >= x && point.X < x + candidate.Width && point.Y >= y && point.Y < y + candidate.Height)))
                    {
                        continue;
                    }

                    if(NativeQualityCodes.DetectQr(image, candidate).Codes.Length == 0)
                    {
                        return candidate;
                    }
                }
            return null;
        }

        /// <summary>判斷兩個矩形 ROI 是否有正面積相交。</summary>
        private static bool Intersects(Roi first, Roi second) => first.X < (long)second.X + second.Width && second.X < (long)first.X + first.Width && first.Y < (long)second.Y + second.Height && second.Y < (long)first.Y + first.Height;

        /// <summary>確認疊圖在 ROI 上邊界繪出與來源影像不同的標示像素。</summary>
        private static bool RegionVisible(Bitmap overlay, Bitmap original, Roi region)
        {
            for(int x = region.X + 2; x < Math.Min(region.X + region.Width - 2, original.Width); x++)
                if(overlay.GetPixel(x, region.Y) != original.GetPixel(x, region.Y))
                {
                    return true;
                }
            return false;
        }

        /// <summary>以 UTF-8 XML schema 驗證指定配方封套。</summary>
        private static void ValidateSchema(string path)
        {
            string schemaPath = Path.Combine(AppContext.BaseDirectory, "recipe-schema.xsd");
            var    schemas    = new XmlSchemaSet { XmlResolver = null };

            using(var reader = XmlReader.Create(schemaPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                schemas.Add(null, reader);
            schemas.Compile();
            XDocument.Load(path, LoadOptions.PreserveWhitespace).Validate(schemas, null);
        }

        /// <summary>確認指定驗證動作因無效 ROI 資料而拒絕。</summary>
        private static void ExpectInvalid(Action action)
        {
            try
            {
                action();
            }
            catch(Exception error) when(error is ArgumentException or InvalidDataException)
            {
                return;
            }
            throw new InvalidOperationException("無效 ROI 設定未被拒絕。");
        }

        /// <summary>建立固定寬高的 8-bit PGM 影像供原生檢測使用。</summary>
        private static void WritePgm(string path, int width, int height, byte[] pixels)
        {
            if(pixels.Length != checked(width * height))
            {
                throw new ArgumentException("PGM 像素數與尺寸不符。", nameof(pixels));
            }
            using var stream = File.Create(path);
            stream.Write(Encoding.ASCII.GetBytes($"P5\n{width} {height}\n255\n"));
            stream.Write(pixels);
        }

        /// <summary>檢查多 ROI 驗證條件成立，否則中止目前自我測試。</summary>
        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
