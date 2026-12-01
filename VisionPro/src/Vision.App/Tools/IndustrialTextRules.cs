using System.Text;

namespace VisionPro
{
    internal static class IndustrialTextRules
    {
        internal static void Validate(InspectionTool tool)
        {
            if(tool.Kind == ToolKind.Barcode)
            {
                var limits = tool.Barcode;

                if(limits is null || !Enum.IsDefined(limits.Kind) || !Enum.IsDefined(limits.Match) || limits.ExpectedText is null || limits.ExpectedText.Length > 4096 || (limits.Match == CodeMatchMode.Literal ? limits.ExpectedText.Length == 0 : limits.ExpectedText.Length != 0))
                {
                    throw new ArgumentException($"工具「{tool.Name}」的條碼種類或內容比對設定無效。");
                }
            }
            else if(tool.Barcode is not null)
            {
                throw new ArgumentException("條碼設定與工具類型不符。");
            }

            if(tool.Kind == ToolKind.OcrText)
            {
                var limits = tool.Ocr;

                if(limits is null || !Enum.IsDefined(limits.Layout) || !double.IsFinite(limits.MinimumConfidence) || limits.MinimumConfidence is < 0 or > 1 || limits.ExpectedText is null || limits.ExpectedText.Length > 4096 || (limits.ExactText ? limits.ExpectedText.Length == 0 : limits.ExpectedText.Length != 0))
                {
                    throw new ArgumentException($"工具「{tool.Name}」的 OCR／OCV 設定無效。");
                }
                OcrDataRepository.CheckLanguage(limits.Language);
                OcrDataRepository.CheckSha256(limits.DataSha256);
                OcrDataRepository.CheckSha256(limits.ManifestSha256);
            }
            else if(tool.Ocr is not null)
            {
                throw new ArgumentException("OCR 設定與工具類型不符。");
            }
        }

        internal static OcrDataVersion Resolve(OcrDataRepository? repository, OcrInspectionLimits limits)
        {
            if(repository is null)
            {
                throw new InvalidOperationException("此執行環境沒有 OCR 語言資料儲存庫。");
            }
            var version = repository.Load(limits.Language, limits.DataSha256);

            if(version.ManifestSha256 != limits.ManifestSha256)
            {
                throw new InvalidDataException("Recipe 鎖定的 OCR 語言資料 manifest 不符。");
            }
            return version;
        }

        internal static NativeToolResult Barcode(VisionImage image, InspectionTool tool, bool render, string serial, string lot)
        {
            var limits = tool.Barcode ?? throw new InvalidDataException("缺少條碼設定。");

            string? expected = limits.Match switch
                               {
                                   CodeMatchMode.Any     => null,
                                   CodeMatchMode.Literal => limits.ExpectedText,
                                   CodeMatchMode.Serial  => serial,
                                   CodeMatchMode.Lot     => lot,
                                   var _                 => throw new InvalidDataException("條碼比對模式無效。"),
                               };

            if(expected is { Length: 0 })
            {
                throw new InvalidDataException("指定的工件序號／批號未提供。");
            }
            var     results      = IndustrialCodes.Decode(image, tool.Region, limits.Kind);
            var     observations = results.Select(x => new DecodedBarcode(x.Kind, x.Text, x.Points.Select(p => new CodeCorner(p.X, p.Y)).ToArray())).ToArray();
            bool    passed       = observations.Length == 1 && (expected is null || observations[0].Text == expected);
            Bitmap? overlay      = null;

            if(render)
            {
                overlay = NativeInspector.Preview(image);

                try
                {
                    using var graphics = Graphics.FromImage(overlay);
                    using var pen      = new Pen(passed ? Color.LimeGreen : Color.OrangeRed, 2);

                    foreach(var item in results)
                        foreach(var point in item.Points)
                            graphics.DrawEllipse(pen, point.X - 2, point.Y - 2, 4, 4);
                }
                catch
                {
                    overlay.Dispose();
                    throw;
                }
            }
            return new NativeToolResult(passed, observations.Length == 0 ? $"{limits.Kind} 未解碼。" : observations.Length != 1 ? $"偵測到 {observations.Length} 個解碼結果，請使用單碼 ROI。" : passed ? $"{limits.Kind} 解碼及內容符合設定。" : $"{limits.Kind} 內容不符。", [], overlay) { Barcodes = observations, Measurements = [new ImageMeasurement("解碼結果數", observations.Length, "個") { LowerLimit = 1, UpperLimit = 1, Result = observations.Length == 1 ? InspectionStatus.OK : InspectionStatus.NG }] };
        }

        internal static NativeToolResult Ocr(VisionImage image, InspectionTool tool, bool render, OcrDataRepository? repository)
        {
            var  limits       = tool.Ocr ?? throw new InvalidDataException("缺少 OCR 設定。");
            var  version      = Resolve(repository, limits);
            var  result       = IndustrialOcr.Recognize(image, tool.Region, version.DataDirectory, version.Language, version.DataSha256, limits.Layout);
            bool confidenceOk = result.Text.Length > 0 && result.MeanConfidence >= limits.MinimumConfidence;
            bool contentOk    = !limits.ExactText || string.Equals(result.Text, limits.ExpectedText, StringComparison.Ordinal);
            bool passed       = confidenceOk && contentOk;
            var  measurements = new List<ImageMeasurement> { new("OCR 信心", result.MeanConfidence, "ratio") { LowerLimit = limits.MinimumConfidence, UpperLimit = 1, Result = confidenceOk ? InspectionStatus.OK : InspectionStatus.NG }, new("OCR 字框數", result.Words.Length, "個") };

            if(limits.ExactText)
            {
                if(result.Text.Length > 4096)
                {
                    throw new InvalidDataException("OCV 辨識文字超出 4096 UTF-16 code units，請縮小文字檢區。");
                }
                Rune[] expected   = limits.ExpectedText.EnumerateRunes().ToArray();
                Rune[] recognized = result.Text.EnumerateRunes().ToArray();
                measurements.Add(new ImageMeasurement("OCV 預期字元數",    expected.Length,                    "個"));
                measurements.Add(new ImageMeasurement("OCV 辨識字元數",    recognized.Length,                  "個"));
                measurements.Add(new ImageMeasurement("OCV 最少文字編輯次數", EditDistance(expected, recognized), "次") { Nominal = 0, LowerLimit = 0, UpperLimit = 0, Result = contentOk ? InspectionStatus.OK : InspectionStatus.NG });
            }
            Bitmap? overlay = null;

            if(render)
            {
                overlay = NativeInspector.Preview(image);

                try
                {
                    using Graphics graphics = Graphics.FromImage(overlay);
                    using Pen      pen      = new(passed ? Color.LimeGreen : Color.OrangeRed, 2);

                    foreach(OcrWord word in result.Words)
                    {
                        graphics.DrawRectangle(pen, word.Bounds);
                    }
                }
                catch
                {
                    overlay.Dispose();
                    throw;
                }
            }
            return new NativeToolResult(passed, $"OCR {version.Language}：{(result.Text.Length == 0 ? "未辨識" : result.Text)}；" + $"引擎信心 {result.MeanConfidence:P2}；{(passed ? "符合允收" : "未通過信心或內容檢查")}。", [], overlay) { Ocr = result, Measurements = measurements.ToArray() };
        }

        private static int EditDistance(Rune[] expected, Rune[] actual)
        {
            int[] row = Enumerable.Range(0, actual.Length + 1).ToArray();

            for(int i = 1; i <= expected.Length; i++)
            {
                int diagonal = row[0];
                row[0] = i;

                for(int j = 1; j <= actual.Length; j++)
                {
                    int above = row[j];
                    row[j]   = Math.Min(Math.Min(above + 1, row[j - 1] + 1), diagonal + (expected[i - 1] == actual[j - 1] ? 0 : 1));
                    diagonal = above;
                }
            }
            return row[^1];
        }
    }
}
