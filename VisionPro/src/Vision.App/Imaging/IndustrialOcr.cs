using System.Security.Cryptography;
using Tesseract;

namespace VisionPro
{
    internal enum OcrLayout
    {
        SingleLine = 0,
        SingleWord = 1,
        Block      = 2,
    }

    internal sealed record OcrWord(string Text, double Confidence, Rectangle Bounds);

    internal sealed record OcrObservation(string Text, double MeanConfidence, OcrWord[] Words)
    {
        /// <summary>OCV: 精確區分大小寫、空白及字元；信心為引擎分數，不是機率或實測準確率。</summary>
        internal bool Matches(string expected, double minimumConfidence)
        {
            if(!double.IsFinite(minimumConfidence) || minimumConfidence < 0 || minimumConfidence > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(minimumConfidence));
            }
            return Text.Length > 0 && MeanConfidence >= minimumConfidence && string.Equals(Text, expected, StringComparison.Ordinal);
        }
    }

    internal static class IndustrialOcr
    {
        /// <summary>
        ///     指定本機 Tesseract 單一語言資料目錄、語言名稱及 SHA-256。無網路下載。
        ///     文字僅去除末端 CR/LF；字框為原始影像座標。16-bit 固定轉成 8-bit 辨識資料。
        /// </summary>
        internal static OcrObservation Recognize(VisionImage image, Roi? roi, string tessdataDirectory, string language, string expectedDataSha256, OcrLayout layout = OcrLayout.SingleLine)
        {
            ArgumentNullException.ThrowIfNull(image);

            PageSegMode mode = layout switch
                               {
                                   OcrLayout.SingleLine => PageSegMode.SingleLine,
                                   OcrLayout.SingleWord => PageSegMode.SingleWord,
                                   OcrLayout.Block      => PageSegMode.SingleBlock,
                                   var _                => throw new ArgumentOutOfRangeException(nameof(layout)),
                               };
            string directory = Path.GetFullPath(tessdataDirectory);

            // 在 OCR 完成之前持有 read-only share，防止辨識時替換檔案。
            using var stream = OpenValidatedLanguageData(directory, language, expectedDataSha256);
            using var bitmap = CodeImage.Crop(image, roi, out var region);
            using var png    = new MemoryStream();
            bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            using var pix      = Pix.LoadFromMemory(png.ToArray());
            using var engine   = new TesseractEngine(directory, language, EngineMode.LstmOnly);
            using var page     = engine.Process(pix, mode);
            string    text     = (page.GetText() ?? "").TrimEnd('\r', '\n');
            double    mean     = Confidence(page.GetMeanConfidence());
            var       words    = new List<OcrWord>();
            using var iterator = page.GetIterator();
            iterator.Begin();

            do
            {
                string word = iterator.GetText(PageIteratorLevel.Word) ?? "";

                if(word.Length == 0)
                {
                    continue;
                }

                if(!iterator.TryGetBoundingBox(PageIteratorLevel.Word, out var bounds) || bounds.X1 < 0 || bounds.Y1 < 0 || bounds.X2 > bitmap.Width || bounds.Y2 > bitmap.Height || bounds.X2 <= bounds.X1 || bounds.Y2 <= bounds.Y1)
                {
                    throw new InvalidDataException("OCR 字框超出辨識區域。");
                }
                words.Add(new OcrWord(word, Confidence(iterator.GetConfidence(PageIteratorLevel.Word) / 100.0), Rectangle.FromLTRB(region.X + bounds.X1, region.Y + bounds.Y1, region.X + bounds.X2, region.Y + bounds.Y2)));
            } while(iterator.Next(PageIteratorLevel.Word));
            return new OcrObservation(text, mean, words.ToArray());
        }

        internal static void ValidateLanguageData(string directory, string language, string expectedDataSha256)
        {
            using var stream = OpenValidatedLanguageData(directory, language, expectedDataSha256);
            using var engine = new TesseractEngine(Path.GetFullPath(directory), language, EngineMode.LstmOnly);
        }

        /// <summary>隔離封存驗證專用；長路徑只由 .NET 讀取，Tesseract 僅載入短路徑的已驗證副本。</summary>
        internal static void ValidateArchivedLanguageData(OcrDataVersion version, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            OcrDataRepository.CheckLanguage(version.Language);
            OcrDataRepository.CheckSha256(version.DataSha256);
            string source = Path.Combine(version.DataDirectory, version.Language + ".traineddata");
            OcrDataRepository.RejectReparsePath(source);
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(input.Length is <= 0 or > OcrDataRepository.MaximumDataBytes)
            {
                throw new InvalidDataException("封存 OCR 語言資料大小無效。");
            }

            // 系統暫存目錄必須可供安全的短路徑初始化；不更改 TESSDATA_PREFIX。
            string tempRoot = Path.GetFullPath(Path.GetTempPath());
            OcrDataRepository.RejectReparsePath(tempRoot);
            string stage = Directory.CreateTempSubdirectory("vp-ocr-").FullName;
            string file  = Path.Combine(stage, version.Language + ".traineddata");

            try
            {
                OcrDataRepository.RejectReparsePath(stage);
                _ = CheckEnginePath(stage, version.Language);
                OcrDataRepository.RejectReparsePath(file);

                using(var output = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    var buffer = new byte[81920];
                    int count;

                    while((count = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, count);
                    }
                    output.Flush(true);
                    output.Position = 0;

                    if(Convert.ToHexString(SHA256.HashData(output)) != version.DataSha256)
                    {
                        throw new InvalidDataException("封存 OCR 語言資料 SHA-256 不符。");
                    }
                }
                token.ThrowIfCancellationRequested();
                ValidateLanguageData(stage, version.Language, version.DataSha256);
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                OcrDataRepository.RejectReparsePath(stage);
                OcrDataRepository.RejectReparsePath(file);

                if(File.Exists(file))
                {
                    File.Delete(file);
                }
                Directory.Delete(stage, false);
            }
        }

        private static FileStream OpenValidatedLanguageData(string directory, string language, string sha256)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory);
            OcrDataRepository.CheckLanguage(language);
            OcrDataRepository.CheckSha256(sha256);

            if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TESSDATA_PREFIX")))
            {
                throw new InvalidOperationException("OCR 禁止 TESSDATA_PREFIX 覆蓋已驗證的語言資料路徑。");
            }
            string file = CheckEnginePath(directory, language);
            OcrDataRepository.RejectReparsePath(file);
            var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);

            try
            {
                if(stream.Length is <= 0 or > OcrDataRepository.MaximumDataBytes || Convert.ToHexString(SHA256.HashData(stream)) != sha256)
                {
                    throw new InvalidDataException("OCR 語言資料大小或 SHA-256 不符。");
                }
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        /// <summary>此版本的 Windows Tesseract native runtime 不保證支援長路徑。</summary>
        internal static string CheckEnginePath(string directory, string language)
        {
            string file = Path.Combine(Path.GetFullPath(directory), language + ".traineddata");

            if(file.Length >= 260)
            {
                throw new InvalidDataException("OCR 語言資料路徑超過原生引擎支援長度，請使用較短的資料根目錄。");
            }
            return file;
        }

        private static double Confidence(double value)
        {
            if(!double.IsFinite(value) || value < 0 || value > 1)
            {
                throw new InvalidDataException("OCR 信心分數超出引擎範圍。");
            }
            return value;
        }
    }
}
