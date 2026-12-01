using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using ZXing;
using ZXing.Common;
using ZXing.Rendering;

namespace VisionPro
{
    /// <summary>真實解碼／辨識、發布配方、Runtime 與持久化結果端到端驗證。</summary>
    internal static class IndustrialTextPipelineVerification
    {
        internal static void Run(string parent)
        {
            string root = Path.Combine(parent, "text-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(root);
            var    recipes    = new RecipeRepository(Path.Combine(root, "Recipes"));
            string resultRoot = Path.Combine(root, "Results");
            var    results    = new ResultRepository(resultRoot);
            var    runtime    = new Runtime(results);
            var    cases      = new (IndustrialCodeKind Kind, BarcodeFormat Format, string Text)[] { (IndustrialCodeKind.Qr, BarcodeFormat.QR_CODE, "VP-QR-123"), (IndustrialCodeKind.DataMatrix, BarcodeFormat.DATA_MATRIX, "VP-DM-123"), (IndustrialCodeKind.Code39, BarcodeFormat.CODE_39, "VP-39-123"), (IndustrialCodeKind.Code128, BarcodeFormat.CODE_128, "VP128a-123"), (IndustrialCodeKind.Ean8, BarcodeFormat.EAN_8, "96385074"), (IndustrialCodeKind.Ean13, BarcodeFormat.EAN_13, "4006381333931"), (IndustrialCodeKind.UpcA, BarcodeFormat.UPC_A, "036000291452"), (IndustrialCodeKind.UpcE, BarcodeFormat.UPC_E, "04252614") };

            foreach(var item in cases)
            {
                (byte[] image, Roi roi) = GenerateBarcode(item.Format, item.Text);
                string path = Path.Combine(root, item.Kind + ".pgm");
                File.WriteAllBytes(path, image);
                InspectionTool         tool      = Tool(ToolKind.Barcode, roi) with { Barcode = new BarcodeLimits(item.Kind, CodeMatchMode.Literal, item.Text) };
                PublishedRecipe        published = Publish(recipes, root, tool);
                using InspectionOutput result    = Inspect(runtime, published, path, "BARCODE", "LOT");
                Require(result.Record.Status == InspectionStatus.OK && result.Overlay is not null, $"真實 {item.Kind} 檢測失敗：{result.Record.Detail}");
                DecodedBarcode[] observed = result.Record.Tools.Single().Barcodes!;
                Require(observed.Length == 1 && observed[0].Kind == item.Kind && observed[0].Text == item.Text && observed[0].Points.Length >= 2 && observed[0].Points.All(p => InRoi(p, roi)), $"{item.Kind} 內容或原圖定位點不符。");
                VerifyPersisted(result.Record, new ResultRepository(resultRoot), image);

                if(item.Kind == IndustrialCodeKind.DataMatrix)
                {
                    VerifyBarcodeRejections(result.Record);
                }
            }
            (byte[] codeImage, Roi codeRoi) = GenerateBarcode(BarcodeFormat.CODE_128, "SERIAL-001");
            string codePath = Path.Combine(root, "serial.pgm");
            File.WriteAllBytes(codePath, codeImage);
            InspectionTool  serialTool   = Tool(ToolKind.Barcode, codeRoi) with { Barcode = new BarcodeLimits(IndustrialCodeKind.Code128, CodeMatchMode.Serial, "") };
            PublishedRecipe serialRecipe = Publish(recipes, root, serialTool);

            using(InspectionOutput ok = Inspect(runtime, serialRecipe, codePath, "SERIAL-001", "LOT"))
            {
                Require(ok.Record.Status == InspectionStatus.OK, "序號比對未通過。");
                VerifyPersisted(ok.Record, results, codeImage);
            }

            using(InspectionOutput ng = Inspect(runtime, serialRecipe, codePath, "serial-001", "LOT"))
            {
                Require(ng.Record.Status == InspectionStatus.NG && ng.Record.Tools[0].Barcodes!.Single().Text == "SERIAL-001", "序號大小寫不符未 NG 或遺失真實文字。");
                VerifyPersisted(ng.Record, results, codeImage);
            }
            InspectionTool  lotTool   = serialTool with { Barcode = new BarcodeLimits(IndustrialCodeKind.Code128, CodeMatchMode.Lot, "") };
            PublishedRecipe lotRecipe = Publish(recipes, root, lotTool);

            using(InspectionOutput ok = Inspect(runtime, lotRecipe, codePath, "OTHER", "SERIAL-001"))
            {
                Require(ok.Record.Status == InspectionStatus.OK, "批號比對未通過。");
                VerifyPersisted(ok.Record, results, codeImage);
            }

            using(InspectionOutput error = Inspect(runtime, lotRecipe, codePath, "OTHER", ""))
            {
                Require(error.Record.Status == InspectionStatus.ERROR && error.Record.Tools[0].Barcodes is null, "缺批號時未 fail closed。");
                VerifyPersisted(error.Record, results, codeImage);
            }
            InspectionTool  blankTool   = serialTool with { Region = new Roi(0, 0, 20, 20) };
            PublishedRecipe blankRecipe = Publish(recipes, root, blankTool);

            using(InspectionOutput blank = Inspect(runtime, blankRecipe, codePath, "SERIAL-001", "LOT"))
            {
                Require(blank.Record.Status == InspectionStatus.NG && blank.Record.Tools[0].Barcodes is { Length: 0 }, "空白 ROI 未 NG 或混淆空集合與未執行。");
                VerifyPersisted(blank.Record, results, codeImage);
            }
            InspectionTool unavailable   = Tool(ToolKind.OcrText, codeRoi) with { Ocr = new OcrInspectionLimits("eng", new string('A', 64), new string('B', 64), OcrLayout.SingleLine, "LOT 12345", .5, true) };
            Recipe         missingRecipe = new(Guid.NewGuid(), 1, "missing OCR", "", [unavailable]);
            Reject(() => recipes.Publish(missingRecipe, null), "缺 OCR repository 仍發布");
            RecipeRepository missingRepo = new(Path.Combine(root, "MissingRecipes"), ocr: new OcrDataRepository(Path.Combine(root, "MissingOCR")));
            Reject(() => missingRepo.Publish(missingRecipe, null), "缺 OCR 資料仍發布");
            Require(recipes.ListPublished().All(r => r.Id != missingRecipe.Id), "缺資源發布留下配方。");
            results.CheckHealth();
        }

        /// <summary>只使用呼叫者明示且確認權利的英文語言資料，不自動尋找或下載。</summary>
        internal static void RunOcr(string parent, string sourcePath, string expectedSha256)
        {
            using(FileStream input = File.OpenRead(sourcePath))
            {
                Require(Convert.ToHexString(SHA256.HashData(input)) == expectedSha256, "OCR fixture SHA-256 不符。");
            }
            string root = Path.Combine(parent, "ocr-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(root);
            OcrDataRepository ocr     = new(Path.Combine(root, "OCR"));
            OcrDataVersion    version = ocr.Import(sourcePath, "eng", "Official tessdata_fast eng; Apache-2.0; isolated QA only.", "QA");
            Require(version.DataSha256 == expectedSha256, "OCR 資料版本不符。");
            RecipeRepository recipes    = new(Path.Combine(root, "Recipes"), ocr: ocr);
            string           resultRoot = Path.Combine(root, "Results");
            ResultRepository results    = new(resultRoot);
            Runtime          runtime    = new(results, ocr: ocr);
            const string     text       = "LOT 12345";
            Roi              roi        = new(30, 25, 560, 130);
            string           path       = Path.Combine(root, "text.png");

            using(Bitmap bitmap = new(660, 180, PixelFormat.Format24bppRgb))
            {
                using(Graphics graphics = Graphics.FromImage(bitmap))
                {
                    using(Font font = new(FontFamily.GenericSansSerif, 56, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        graphics.Clear(Color.White);
                        graphics.DrawString(text, font, Brushes.Black, new PointF(50, 45));
                        bitmap.Save(path, ImageFormat.Png);
                    }
                }
            }
            byte[]          image     = File.ReadAllBytes(path);
            InspectionTool  tool      = Tool(ToolKind.OcrText, roi) with { Ocr = new OcrInspectionLimits("eng", version.DataSha256, version.ManifestSha256, OcrLayout.SingleLine, text, .5, true) };
            PublishedRecipe published = Publish(recipes, root, tool);

            using(InspectionOutput result = Inspect(runtime, published, path, "OCR", "LOT"))
            {
                OcrObservation? observed = result.Record.Tools.Single().Ocr;
                Require(result.Record.Status == InspectionStatus.OK && result.Overlay is not null && observed is not null && observed.Text == text && observed.MeanConfidence >= .5 && observed.Words.Length >= 2 && observed.Words.All(w => w.Confidence is >= 0 and <= 1 && w.Bounds.Left >= roi.X && w.Bounds.Top >= roi.Y && w.Bounds.Right <= roi.X + roi.Width && w.Bounds.Bottom <= roi.Y + roi.Height), $"真實 OCR／OCV 辨識不符：{observed?.Text}；confidence={observed?.MeanConfidence:R}；{result.Record.Detail}");
                VerifyPersisted(result.Record, new ResultRepository(resultRoot), image);
                Require(result.Record.Tools.Single().Measurements!.Single(m => m.Name == "OCV 最少文字編輯次數") is { Value: 0, Result: InspectionStatus.OK }, "正確 OCV 編輯次數應為零");
                VerifyOcrRejections(result.Record);
                Console.WriteLine($"OCR pipeline: {observed!.Text}, mean={observed.MeanConfidence:R}, words={observed.Words.Length}");
            }
            PublishedRecipe wrong = Publish(recipes, root, tool with { Ocr = tool.Ocr! with { ExpectedText = "LOT 99999" } });

            using(InspectionOutput ng = Inspect(runtime, wrong, path, "OCR-NG", "LOT"))
            {
                Require(ng.Record.Status == InspectionStatus.NG && ng.Record.Tools.Single().Ocr?.Text == text,                                     "錯誤 OCV 內容未 NG 或遺失真實文字。");
                Require(ng.Record.Tools.Single().Measurements!.Single(m => m.Name == "OCV 最少文字編輯次數") is { Value: 5, Result: InspectionStatus.NG }, "OCV 替換五個字元的真值");
                VerifyPersisted(ng.Record, results, image);
            }
            PublishedRecipe missingCharacter = Publish(recipes, root, tool with { Ocr = tool.Ocr! with { ExpectedText = text + "6" } });

            using(InspectionOutput ng = Inspect(runtime, missingCharacter, path, "OCR-MISSING", "LOT"))
            {
                ImageMeasurement[] measures = ng.Record.Tools.Single().Measurements!;
                Require(ng.Record.Status == InspectionStatus.NG && measures.Single(m => m.Name == "OCV 預期字元數").Value == text.Length + 1 && measures.Single(m => m.Name == "OCV 辨識字元數").Value == text.Length && measures.Single(m => m.Name == "OCV 最少文字編輯次數") is { Value: 1, Result: InspectionStatus.NG }, "OCV 少辨識一個字元的真值");
                VerifyPersisted(ng.Record, results, image);
            }
            InspectionTool  blankTool   = tool with { Region = new Roi(0, 0, 25, 25), Ocr = tool.Ocr! with { ExactText = false, ExpectedText = "", Layout = OcrLayout.Block } };
            PublishedRecipe blankRecipe = Publish(recipes, root, blankTool);

            using(InspectionOutput ng = Inspect(runtime, blankRecipe, path, "OCR-BLANK", "LOT"))
            {
                Require(ng.Record.Status == InspectionStatus.NG && ng.Record.Tools.Single().Ocr is { Text.Length: 0, Words.Length: 0 }, "空白 OCR 未 NG 或未保存空觀察。");
                VerifyPersisted(ng.Record, results, image);
            }

            // 同一已發布配方在沒有 repository／沒有資料的執行環境應保存 ERROR，而非虛構 OCR。
            foreach(Runtime missingRuntime in new[] { new Runtime(results), new Runtime(results, ocr: new OcrDataRepository(Path.Combine(root, "EmptyOCR"))) })
            {
                using InspectionOutput failure = Inspect(missingRuntime, published, path, "OCR-MISSING", "LOT");
                Require(failure.Record.Status == InspectionStatus.ERROR && failure.Record.Tools.Single().Status == InspectionStatus.ERROR && failure.Record.Tools.Single().Ocr is null && failure.Overlay is null, "缺 OCR 資源仍回傳有效結果。");
                VerifyPersisted(failure.Record, results, image);
            }
            OcrDataRepository different   = new(Path.Combine(root, "ConflictOCR"));
            OcrDataVersion    conflicting = different.Import(sourcePath, "eng", "Different isolated QA declaration.", "QA2");
            Require(conflicting.ManifestSha256 != version.ManifestSha256, "OCR 衝突 fixture 未建立。");

            using(InspectionOutput failure = Inspect(new Runtime(results, ocr: different), published, path, "OCR-CONFLICT", "LOT"))
            {
                Require(failure.Record.Status == InspectionStatus.ERROR && failure.Record.Tools.Single().Ocr is null, "同資料 SHA、異 manifest 未 fail closed。");
                VerifyPersisted(failure.Record, results, image);
            }
            results.CheckHealth();
        }

        private static PublishedRecipe Publish(RecipeRepository repository, string root, InspectionTool tool)
        {
            Recipe recipe = new(Guid.NewGuid(), 1, tool.Kind.ToString(), "QA", [tool]);
            repository.SaveDraft(recipe, null);
            Require(repository.LoadDraft(recipe.Id).Recipe.Tools.Single() == tool, "草稿 XML 工業文字設定往返失敗。");
            PublishedRecipe published = repository.Publish(recipe, null);
            PublishedRecipe restored  = repository.LoadPublished(recipe.Id, published.Recipe.Version);
            Require(restored.Hash == published.Hash && restored.Recipe.Tools.Single() == tool, "發布 XML 工業文字設定往返失敗。");
            AdvancedPipelineVerification.ValidateSchema(Path.Combine(root, "Recipes", "published", recipe.Id.ToString("N"), $"{restored.Recipe.Version:D8}.xml"));
            return restored;
        }

        private static void VerifyPersisted(InspectionRecord original, ResultRepository results, byte[] source)
        {
            InspectionRecord saved = results.Query(new ResultRepository.Filter(RequestId: original.RequestId)).Single();
            Require(saved.Status == original.Status && saved.RecipeHash == original.RecipeHash && saved.Frame == original.Frame && saved.SourceHash == original.SourceHash && results.ReadSource(original.RequestId)!.SequenceEqual(source), "檢測結果與來源追溯不符。");
            ToolResult actual   = original.Tools.Single();
            ToolResult restored = saved.Tools.Single();
            Require(restored.Status == actual.Status && restored.ToolVersion == actual.ToolVersion && restored.Detail == actual.Detail && actual.Barcodes is null == restored.Barcodes is null && actual.Ocr is null == restored.Ocr is null, "工業文字執行狀態或空值往返失敗。");

            if(actual.Barcodes is { } barcodes)
            {
                DecodedBarcode[] other = restored.Barcodes!;
                Require(barcodes.Length == other.Length && barcodes.Zip(other).All(pair => pair.First.Kind == pair.Second.Kind && pair.First.Text == pair.Second.Text && pair.First.Points.SequenceEqual(pair.Second.Points)), "條碼內容／碼制／定位點 XML 往返失敗。");
            }

            if(actual.Ocr is { } ocr)
            {
                OcrObservation other = restored.Ocr!;
                Require(ocr.Text == other.Text && ocr.MeanConfidence == other.MeanConfidence && ocr.Words.SequenceEqual(other.Words), "OCR 文字／信心／字框 XML 往返失敗。");
            }
            Require((actual.Measurements ?? []).SequenceEqual(restored.Measurements ?? []), "工業文字量測 XML 往返失敗。");

            if(original.Status is InspectionStatus.OK or InspectionStatus.NG)
            {
                using VisionImage overlay = NativeInspector.Open(results.ReadOverlay(original.RequestId)!);
                Require(overlay.Width == original.Frame!.Width && overlay.Height == original.Frame.Height, "工業文字疊圖未完整保存。");
            }
        }

        private static XElement Encode(InspectionRecord record) => ResultFileCodec.Encode(new ResultFileCodec.Stored(record, "QA", record.CameraId!, "VisionPro-ABI-2", "Source.png", null, null));

        private static void VerifyBarcodeRejections(InspectionRecord record)
        {
            XElement xml = Encode(record);
            XElement Barcodes(XElement x) => x.Descendants("Barcodes").Single();

            void Invalid(Action<XElement> mutate, string message)
            {
                XElement copy = new(xml);
                mutate(copy);
                Reject(() => ResultFileCodec.Decode(copy), message);
            }

            Invalid(x => Barcodes(x).AddAfterSelf(new XElement(Barcodes(x))),                                   "重複 Barcodes");
            Invalid(x => Barcodes(x).Remove(),                                                                  "完成的條碼工具沒有結果");
            Invalid(x => Barcodes(x).Elements("Barcode").Single().SetAttributeValue("kind", "1"),               "數字碼制");
            Invalid(x => Barcodes(x).Elements("Barcode").Single().SetAttributeValue("kind", "Unknown"),         "未知碼制");
            Invalid(x => Barcodes(x).Descendants("Point").First().SetAttributeValue("x", "NaN"),                "非有限定位點");
            Invalid(x => Barcodes(x).Descendants("Point").First().SetAttributeValue("y", record.Frame!.Height), "越界定位點");
            Invalid(x => Barcodes(x).Descendants("Text").Single().SetValue(""),                                 "空條碼文字");
            Invalid(x => Barcodes(x).Descendants("Points").Single().Add(new XElement("Unknown")),               "未知定位節點");
            Invalid(x => Barcodes(x).Descendants("Text").Single().SetAttributeValue("encoding", "invalid"),     "非法文字編碼");
            Invalid(x => Barcodes(x).Descendants("Text").Single().Add(new XElement("Nested")),                  "文字巢狀節點");
            Invalid(x => Barcodes(x).RemoveNodes(),                                                             "OK 無解碼");

            // 控制碼／換行的 codec 無損性；不將人工 metadata 寫入正式結果庫。
            ToolResult       original  = record.Tools.Single();
            const string     special   = "序號\r\nA\u001dB";
            ToolResult       changed   = original with { Barcodes = [original.Barcodes!.Single() with { Text = special }] };
            InspectionRecord roundtrip = ResultFileCodec.Decode(Encode(record with { Tools = [changed] })).Record;
            Require(roundtrip.Tools.Single().Barcodes!.Single().Text == special, "條碼控制字元 Base64 往返失敗。");
            Reject(() => Encode(record with { Tools = [original with { Barcodes = [original.Barcodes!.Single() with { Points = [new CodeCorner(float.PositiveInfinity, 0)] }] }] }), "寫入非有限條碼點");
        }

        private static void VerifyOcrRejections(InspectionRecord record)
        {
            XElement xml = Encode(record);
            XElement Ocr(XElement x) => x.Descendants("Ocr").Single();

            void Invalid(Action<XElement> mutate, string message)
            {
                XElement copy = new(xml);
                mutate(copy);
                Reject(() => ResultFileCodec.Decode(copy), message);
            }

            Invalid(x => Ocr(x).AddAfterSelf(new XElement(Ocr(x))),                                            "重複 OCR");
            Invalid(x => Ocr(x).Remove(),                                                                      "完成 OCR 無觀察");
            Invalid(x => Ocr(x).Element("MeanConfidence")!.SetValue("NaN"),                                    "OCR 非有限信心");
            Invalid(x => Ocr(x).Element("MeanConfidence")!.SetValue("1.01"),                                   "OCR 信心超界");
            Invalid(x => Ocr(x).Descendants("Confidence").First().SetValue("-0.1"),                            "字信心超界");
            Invalid(x => Ocr(x).Descendants("Bounds").First().SetAttributeValue("width", "0"),                 "空字框");
            Invalid(x => Ocr(x).Descendants("Bounds").First().SetAttributeValue("x",     record.Frame!.Width), "字框越界");
            Invalid(x => Ocr(x).Descendants("Bounds").First().SetAttributeValue("width", int.MaxValue),        "字框溢位");
            Invalid(x => Ocr(x).Element("Text")!.SetValue(""),                                                 "OCR OK 無文字");
            Invalid(x => Ocr(x).Descendants("Word").First().Add(new XElement("Text", "duplicate")),            "重複字文字");
            Invalid(x => Ocr(x).Element("Words")!.Add(new XElement("Unknown")),                                "未知字節點");
            ToolResult     original  = record.Tools.Single();
            const string   special   = "LOT\r\nA\u001dB";
            ToolResult     changed   = original with { Ocr = original.Ocr! with { Text = special, Words = [original.Ocr!.Words[0] with { Text = "A\u001dB" }] } };
            OcrObservation roundtrip = ResultFileCodec.Decode(Encode(record with { Tools = [changed] })).Record.Tools.Single().Ocr!;
            Require(roundtrip.Text == special && roundtrip.Words.Single().Text == "A\u001dB", "OCR 控制字元 Base64 往返失敗。");
            Reject(() => Encode(record with { Tools = [original with { Ocr = original.Ocr! with { MeanConfidence = double.PositiveInfinity } }] }), "寫入非法 OCR 信心");
        }

        private static bool InRoi(CodeCorner point, Roi roi) => point.X >= roi.X && point.Y >= roi.Y && point.X < roi.X + roi.Width && point.Y < roi.Y + roi.Height;

        private static (byte[] Image, Roi Roi) GenerateBarcode(BarcodeFormat format, string text)
        {
            bool                   square  = format is BarcodeFormat.QR_CODE or BarcodeFormat.DATA_MATRIX;
            BarcodeWriterPixelData writer  = new() { Format = format, Options = new EncodingOptions { Width = square ? 260 : 420, Height = square ? 260 : 140, Margin = 20, PureBarcode = true } };
            PixelData              data    = writer.Write(text);
            int                    w       = data.Width + 80, h = data.Height + 60;
            Roi                    roi     = new(31, 23, data.Width, data.Height);
            byte[]                 samples = Enumerable.Repeat((byte)255, w * h).ToArray();

            for(int y = 0; y < data.Height; y++)
            {
                for(int x = 0; x < data.Width; x++)
                {
                    samples[(y + roi.Y) * w + x + roi.X] = data.Pixels[4 * (y * data.Width + x)];
                }
            }
            return (Encoding.ASCII.GetBytes(FormattableString.Invariant($"P5\n{w} {h}\n255\n")).Concat(samples).ToArray(), roi);
        }

        private static InspectionTool Tool(ToolKind kind, Roi roi) => new(Guid.NewGuid(), kind.ToString(), kind, true, roi, 128, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3);

        private static InspectionOutput Inspect(Runtime runtime, PublishedRecipe recipe, string path, string serial, string lot) => runtime.InspectAsync(recipe, path, serial, lot, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("工業文字流程驗證：" + message);
            }
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is InvalidDataException or ArgumentException or InvalidOperationException or IOException or System.FormatException)
            {
                return;
            }
            throw new InvalidDataException("工業文字流程未拒絕：" + message);
        }
    }
}
