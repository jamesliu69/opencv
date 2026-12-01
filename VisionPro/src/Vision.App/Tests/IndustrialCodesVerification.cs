using System.Drawing.Imaging;
using System.Security.Cryptography;
using Tesseract;
using ZXing;
using ZXing.Common;

namespace VisionPro
{
    /// <summary>自行生成有已知內容的碼與文字；不使用客戶影像。</summary>
    internal static class IndustrialCodesVerification
    {
        internal static void RunBarcode()
        {
            var cases = new (IndustrialCodeKind Kind, BarcodeFormat Format, string Text)[] { (IndustrialCodeKind.Qr, BarcodeFormat.QR_CODE, "VP-QR-123"), (IndustrialCodeKind.DataMatrix, BarcodeFormat.DATA_MATRIX, "VP-DM-123"), (IndustrialCodeKind.Code39, BarcodeFormat.CODE_39, "VP-39-123"), (IndustrialCodeKind.Code128, BarcodeFormat.CODE_128, "VP128a-123"), (IndustrialCodeKind.Ean8, BarcodeFormat.EAN_8, "96385074"), (IndustrialCodeKind.Ean13, BarcodeFormat.EAN_13, "4006381333931"), (IndustrialCodeKind.UpcA, BarcodeFormat.UPC_A, "036000291452"), (IndustrialCodeKind.UpcE, BarcodeFormat.UPC_E, "04252614") };

            foreach(var item in cases)
            {
                bool      twoDimensional = item.Kind is IndustrialCodeKind.Qr or IndustrialCodeKind.DataMatrix;
                var       writer         = new BarcodeWriterPixelData { Format = item.Format, Options = new EncodingOptions { Width = twoDimensional ? 260 : 420, Height = twoDimensional ? 260 : 140, Margin = 20, PureBarcode = true } };
                var       generated      = writer.Write(item.Text);
                const int offsetX        = 31,                   offsetY = 23;
                int       width          = generated.Width + 80, height  = generated.Height + 60;
                var       samples        = new byte[width * height];
                Array.Fill(samples, (byte)255);

                for(int y = 0; y < generated.Height; y++)
                    for(int x = 0; x < generated.Width; x++)
                        samples[(y + offsetY) * width + x + offsetX] = generated.Pixels[4 * (y * generated.Width + x)];
                var       roi   = new Roi(offsetX, offsetY, generated.Width, generated.Height);
                using var image = NativeInspector.FromSamples(samples, width, height, width, PixelFormatKind.Mono8);
                VerifyBarcode(image, roi, item.Kind, item.Text);

                // 同一碼明確經 16-bit -> 8-bit 固定範圍轉換，再驗證解碼。
                var high = new byte[samples.Length * 2];

                for(int i = 0; i < samples.Length; i++)
                    high[2 * i] = high[2 * i + 1] = samples[i];
                using var sixteen = NativeInspector.FromSamples(high, width, height, width * 2, PixelFormatKind.Mono16);
                VerifyBarcode(sixteen, roi, item.Kind, item.Text);
                Check(IndustrialCodes.Decode(image,        new Roi(0,         0, 20, 20), item.Kind).Length == 0, "空白 ROI 誤判為條碼：" + item.Kind);
                Reject(() => IndustrialCodes.Decode(image, new Roi(width - 1, 0, 2,  1),  item.Kind), "條碼 ROI 越界");
            }
        }

        private static void VerifyBarcode(VisionImage image, Roi roi, IndustrialCodeKind kind, string expected)
        {
            var observations = IndustrialCodes.Decode(image, roi, kind);
            Check(observations.Length           == 1 && observations[0].Kind == kind && observations[0].Matches(expected) && !observations[0].Matches(expected + "X"),        $"{kind} 解碼真值不符：{string.Join(", ", observations.Select(x => x.Text))}");
            Check(observations[0].Points.Length >= 2 && observations[0].Points.All(p => p.X >= roi.X && p.X < roi.X + roi.Width && p.Y >= roi.Y && p.Y < roi.Y + roi.Height), "條碼定位點或 ROI 偏移不符：" + kind);
        }

        internal static void RunOcr(string tessdataDirectory, string expectedDataSha256)
        {
            const string truth  = "LOT 12345";
            using var    bitmap = new Bitmap(660, 180, PixelFormat.Format24bppRgb);

            using(var graphics = Graphics.FromImage(bitmap))
                using(var font = new Font(FontFamily.GenericSansSerif, 56, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    graphics.Clear(Color.White);
                    graphics.DrawString(truth, font, Brushes.Black, new PointF(50, 45));
                }
            using var image  = NativeInspector.FromSamples(CodeImage.BgrPixels(bitmap), bitmap.Width, bitmap.Height, bitmap.Width * 3, PixelFormatKind.Bgr24);
            var       roi    = new Roi(30, 25, 560, 130);
            var       result = IndustrialOcr.Recognize(image, roi, tessdataDirectory, "eng", expectedDataSha256);
            Check(result.Text         == truth && result.Matches(truth, .5) && !result.Matches("LOT 99999", .5) && !result.Matches(truth.ToLowerInvariant(), .5),                                                                                                                                $"OCR/OCV 真值不符：{result.Text}; confidence={result.MeanConfidence}");
            Check(result.Words.Length >= 2     && result.Words.All(w => w.Confidence >= 0 && w.Confidence <= 1 && w.Bounds.Left >= roi.X && w.Bounds.Top >= roi.Y && w.Bounds.Right <= roi.X + roi.Width && w.Bounds.Bottom <= roi.Y + roi.Height && w.Bounds.Width > 0 && w.Bounds.Height > 0), "OCR 字框或信心無效。");
            Reject(() => IndustrialOcr.Recognize(image, roi,                     tessdataDirectory, "eng",    new string('0', 64)), "錯誤語言資料 SHA");
            Reject(() => IndustrialOcr.Recognize(image, roi,                     tessdataDirectory, "../eng", expectedDataSha256),  "語言路徑逃逸");
            Reject(() => IndustrialOcr.Recognize(image, new Roi(650, 0, 20, 10), tessdataDirectory, "eng",    expectedDataSha256),  "OCR ROI 越界");
            Reject(() => result.Matches(truth, double.NaN),                                                                         "OCV 信心非法");
            using var blank = NativeInspector.FromSamples(Enumerable.Repeat((byte)255, 240 * 100).ToArray(), 240, 100, 240, PixelFormatKind.Mono8);
            var       empty = IndustrialOcr.Recognize(blank, null, tessdataDirectory, "eng", expectedDataSha256, OcrLayout.Block);
            Check(empty.Text.Length == 0 && empty.Words.Length == 0 && !empty.Matches("", 0), "空白影像誤判為有效 OCR／OCV。");

            try
            {
                _ = IndustrialOcr.Recognize(image, roi, tessdataDirectory, "vp_missing_" + Guid.NewGuid().ToString("N"), expectedDataSha256);
                throw new InvalidDataException("缺少語言資料仍執行 OCR。");
            }
            catch(FileNotFoundException)
            {
            }
            Console.WriteLine($"OCR actual text: {result.Text}; mean confidence={result.MeanConfidence:R}; words={result.Words.Length}");
        }

        /// <summary>只在隔離根目錄匯入本機測試資料，不修改其來源或正式資料根。</summary>
        internal static void RunOcrRepository(string root, string sourcePath, string expectedDataSha256)
        {
            string directory = Path.Combine(root, "ocr-data-" + Guid.NewGuid().ToString("N"));
            var    repo      = new OcrDataRepository(directory);
            Check(repo.List().Count == 0, "空 OCR repository 不是空清單。");
            var imported = repo.Import(sourcePath, "eng", "僅供離線 QA 驗證的本機資料；不可散布\r\n來源：本機 fixture", "QA");
            Check(imported.Language == "eng" && imported.DataSha256 == expectedDataSha256 && imported.ManifestSha256.Length == 64 && imported.Actor == "QA", "OCR 匯入版本不符。");
            var loaded = repo.Load("eng", expectedDataSha256);
            Check(loaded == imported && repo.List().Count == 1 && loaded.DataDirectory == Path.Combine(directory, "eng", expectedDataSha256), "OCR 版本往返不符。");
            Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sourcePath))) == expectedDataSha256,                                  "OCR 匯入修改原始資料。");
            RejectRepository(() => repo.Import(sourcePath, "eng",    "重新聲明", "QA"),                                "重複內容覆寫");
            RejectRepository(() => repo.Import(sourcePath, "../eng", "測試",   "QA"),                                "語言路徑逃逸");
            RejectRepository(() => repo.Import(sourcePath, "eng",    "",     "QA"),                                "缺少授權聲明");
            RejectRepository(() => repo.Load("eng", "../bad"),                                                     "SHA 路徑逃逸");
            RejectRepository(() => IndustrialOcr.CheckEnginePath(Path.Combine(root, new string('a', 240)), "eng"), "原生 OCR 不支援的長路徑");
            string malformed = Path.Combine(root, Guid.NewGuid().ToString("N") + ".traineddata");
            File.WriteAllBytes(malformed, [0, 1, 2, 3, 4, 5]);
            RejectRepository(() => repo.Import(malformed, "eng", "僅供無效資料測試", "QA"), "無效 traineddata");
            Check(repo.List().Count == 1, "無效匯入留下可使用版本。");
            string manifest = Path.Combine(loaded.DataDirectory, "manifest.xml");
            string original = File.ReadAllText(manifest);

            try
            {
                File.WriteAllText(manifest, original.Replace("QA", "CHANGED", StringComparison.Ordinal));
                RejectRepository(() => repo.Load("eng", expectedDataSha256), "manifest 篡改");
            }
            finally
            {
                File.WriteAllText(manifest, original);
            }
            string dataFile     = Path.Combine(loaded.DataDirectory, "eng.traineddata");
            byte[] originalData = File.ReadAllBytes(dataFile);

            try
            {
                File.WriteAllBytes(dataFile, [0, 1, 2]);
                RejectRepository(() => repo.Load("eng", expectedDataSha256), "語言資料篡改");
            }
            finally
            {
                File.WriteAllBytes(dataFile, originalData);
            }
            string unexpected = Path.Combine(loaded.DataDirectory, "extra.txt");

            try
            {
                File.WriteAllText(unexpected, "unexpected");
                RejectRepository(() => repo.Load("eng", expectedDataSha256), "額外未驗證檔案");
            }
            finally
            {
                File.Delete(unexpected);
            }
            Check(repo.Load("eng", expectedDataSha256) == loaded, "原樣復原後 OCR 版本不符。");
            (byte[] manifestBytes, byte[] dataBytes) = repo.ExportSnapshot(loaded);
            OcrDataVersion validated = OcrDataRepository.ValidateSnapshot("eng", expectedDataSha256, manifestBytes, dataBytes);
            Check(validated.ManifestSha256 == loaded.ManifestSha256 && validated.DataDirectory == "" && validated.CreatedUtc == loaded.CreatedUtc && validated.LicenseDeclaration == loaded.LicenseDeclaration, "OCR 快照驗證未保留原始 metadata。");
            OcrDataRepository destination = new(Path.Combine(root, "ocr-copy-" + Guid.NewGuid().ToString("N")));
            destination.CheckSnapshotConflict(validated);
            OcrDataVersion exact = destination.ImportSnapshot("eng", expectedDataSha256, manifestBytes, dataBytes);
            Check(exact.ManifestSha256 == loaded.ManifestSha256 && exact.DataDirectory != loaded.DataDirectory && exact.LicenseDeclaration == loaded.LicenseDeclaration && exact.CreatedUtc == loaded.CreatedUtc && exact.Actor == loaded.Actor, "OCR 快照匯入改變版本。");
            (byte[] Manifest, byte[] Data) copied = destination.ExportSnapshot(exact);
            Check(copied.Manifest.AsSpan().SequenceEqual(manifestBytes)                                    && copied.Data.AsSpan().SequenceEqual(dataBytes), "OCR 快照未逐位元組保留。");
            Check(destination.ImportSnapshot("eng", expectedDataSha256, manifestBytes, dataBytes) == exact && destination.List().Count == 1,                 "相同快照未 idempotent。");
            OcrDataRepository conflict = new(Path.Combine(root, "ocr-conflict-" + Guid.NewGuid().ToString("N")));
            OcrDataVersion    other    = conflict.Import(sourcePath, "eng", "不同授權聲明", "QA2");
            RejectRepository(() => conflict.CheckSnapshotConflict(validated),                                    "同 key 不同 manifest 衝突");
            RejectRepository(() => conflict.ImportSnapshot("eng", expectedDataSha256, manifestBytes, dataBytes), "覆寫衝突快照");
            Check(conflict.Load("eng", expectedDataSha256) == other, "衝突快照修改原版本。");
            byte[] corrupted = (byte[])dataBytes.Clone();
            corrupted[0] ^= 1;
            RejectRepository(() => OcrDataRepository.ValidateSnapshot("eng",     expectedDataSha256, manifestBytes,          corrupted), "快照資料篡改");
            RejectRepository(() => OcrDataRepository.ValidateSnapshot("eng",     expectedDataSha256, [.. manifestBytes, 10], dataBytes), "非 canonical manifest");
            RejectRepository(() => OcrDataRepository.ValidateSnapshot("chi_tra", expectedDataSha256, manifestBytes,          dataBytes), "快照語言不符");
            RunOcr(loaded.DataDirectory, loaded.DataSha256);
        }

        private static void RejectRepository(Action action, string message)
        {
            try
            {
                action();
            }
            catch(ArgumentException)
            {
                return;
            }
            catch(InvalidOperationException)
            {
                return;
            }
            catch(InvalidDataException)
            {
                return;
            }
            catch(TesseractException)
            {
                return;
            }
            throw new InvalidDataException("未拒絕：" + message);
        }

        private static void Check(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException(message);
            }
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(ArgumentException)
            {
                return;
            }
            catch(InvalidDataException)
            {
                return;
            }
            throw new InvalidDataException("未拒絕：" + message);
        }
    }
}
