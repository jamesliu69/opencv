using System.Buffers.Binary;

namespace VisionPro
{
    internal static class ColorHistogramVerification
    {
        internal static void Run()
        {
            // BGR primary colors, white, black and neutral; padded stride must not contribute samples.
            using var image = NativeInspector.FromSamples([0, 0, 255, 0, 255, 0, 255, 0, 0, 77, 77, 255, 255, 255, 0, 0, 0, 128, 128, 128, 77, 77], 3, 2, 11, PixelFormatKind.Bgr24);
            var       cases = new (PreprocessingKind Kind, int[] RedGreenBlue, int Tolerance)[] { (PreprocessingKind.HsvHue, [0, 60, 120], 0), (PreprocessingKind.HsvSaturation, [255, 255, 255], 0), (PreprocessingKind.HsvValue, [255, 255, 255], 0), (PreprocessingKind.HlsHue, [0, 60, 120], 0), (PreprocessingKind.HlsLightness, [128, 128, 128], 1), (PreprocessingKind.HlsSaturation, [255, 255, 255], 0), (PreprocessingKind.LabLightness, [136, 224, 82], 2), (PreprocessingKind.LabA, [208, 42, 207], 2), (PreprocessingKind.LabB, [195, 211, 20], 2), (PreprocessingKind.LuvLightness, [136, 224, 82], 2), (PreprocessingKind.LuvU, [223, 36, 90], 3), (PreprocessingKind.LuvV, [173, 241, 9], 3) };

            foreach(var item in cases)
            {
                using var channel = NativePreprocessing.Apply(image, item.Kind);
                Require(channel.Channels == 1 && channel.BitDepth == 8 && channel.Width == 3 && channel.Height == 2, "非 Mono8 或變更影像座標：" + item.Kind);

                for(int x = 0; x < 3; x++)
                    Require(Math.Abs(NativePixelAccess.Read(channel, x, 0).MonoDn!.Value - item.RedGreenBlue[x]) <= item.Tolerance, $"色彩通道真值不符：{item.Kind}, x={x}, actual={NativePixelAccess.Read(channel, x, 0).MonoDn}");
                Require(PreprocessingRules.WholeImageOnly(item.Kind) && PreprocessingRules.Describe(item.Kind).First is null && PreprocessingRules.Describe(item.Kind).Second is null && PreprocessingRules.Describe(item.Kind).Kernels is null, "前處理參數契約不符");
                Reject(() => NativePreprocessing.Apply(image,   item.Kind, new Roi(0, 0, 2, 1)).Dispose(), "接受局部色彩通道");
                Reject(() => NativePreprocessing.Apply(image,   item.Kind, parameter1: 1).Dispose(),       "接受非零色彩參數");
                Reject(() => NativePreprocessing.Apply(channel, item.Kind).Dispose(),                      "Mono 當 BGR 再轉換");
                Reject(() => NativeAdvancedTools.MeasureColorDifference(channel, channel, null),           "色彩通道當 BGR 色差");
            }
            Require(NativePixelAccess.Read(image, 0, 0).Red == 255 && image.Channels == 3, "色彩轉換修改來源");
            using var pipeline = new InspectionImagePipeline(image, image);
            pipeline.Apply(new PreprocessingSettings(PreprocessingKind.HsvHue, 0, 0, 0) { ApplyToGolden = true }, null, null);
            Require(pipeline.Candidate.Channels == 1 && pipeline.Reference!.Channels == 1, "流水線未同步轉換基準圖");
            var hue = NativePreprocessing.Histogram(pipeline.Candidate);
            Require(hue.Counts[0] == 4 && hue.Counts[60] == 1 && hue.Counts[120] == 1 && hue.PixelCount == 6, "HSV H Histogram 錯誤");
            pipeline.Apply(new PreprocessingSettings(PreprocessingKind.FixedThreshold, 90, 0, 0) { ApplyToGolden = true }, null, null);
            var mask = NativePreprocessing.Histogram(pipeline.Candidate);
            Require(mask.Counts[255] == 1 && mask.Counts[0] == 5, "HSV H 串接二值化不符");
            Require(image.Channels == 3,                          "流水線修改輸入");
            var red = NativePreprocessing.Histogram(image, channel: HistogramChannel.Red);
            Require(red.Counts[0] == 3 && red.Counts[128] == 1 && red.Counts[255] == 2 && red.BinWidthDn == 1, "BGR R histogram 錯誤");
            var gray = NativePreprocessing.Histogram(image);
            Require(new[] { 0, 29, 76, 128, 150, 255 }.All(i => gray.Counts[i] == 1), "BGR 灰階 histogram 錯誤");
            var greenRoi = NativePreprocessing.Histogram(image, new Roi(0, 0, 2, 1), HistogramChannel.Green, 4);
            Require(greenRoi.Counts.SequenceEqual(new long[] { 1, 0, 0, 1 }) && greenRoi.PixelCount == 2, "ROI histogram 錯誤");
            byte[]   bytes  = new byte[20];
            ushort[] values = [0, 30000, 30001, 65535, 12345, 65535, 30001, 0];

            for(int y = 0; y < 2; y++)
                for(int x = 0; x < 4; x++)
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(y * 10 + x * 2, 2), values[y * 4 + x]);
            using var mono  = NativeInspector.FromSamples(bytes, 4, 2, 10, PixelFormatKind.Mono16);
            var       exact = NativePreprocessing.Histogram(mono, bins: 65536);
            Require(exact.BitDepth == 16 && exact.PixelCount == 8 && exact.BinWidthDn == 1 && exact.Counts[0] == 2 && exact.Counts[30000] == 1 && exact.Counts[30001] == 2 && exact.Counts[65535] == 2 && exact.Counts[12345] == 1, "16-bit 原始 DN histogram 錯誤");
            var grouped = NativePreprocessing.Histogram(mono, bins: 4);
            Require(grouped.Counts.SequenceEqual(new long[] { 3, 3, 0, 2 }) && grouped.BinWidthDn == 16384, "16-bit 均勻分箱錯誤");
            Reject(() => NativePreprocessing.Histogram(mono,  channel: HistogramChannel.Red), "Mono 接受 BGR histogram");
            Reject(() => NativePreprocessing.Histogram(mono,  bins: 3),                       "接受非二次方 bins");
            Reject(() => NativePreprocessing.Histogram(image, bins: 512),                     "8-bit 接受超過 256 bins");
            Reject(() => NativePreprocessing.Histogram(image, new Roi(2, 1, 2, 1)),           "接受越界 ROI");
            Reject(() => NativePreprocessing.Histogram(image, channel: (HistogramChannel)9),  "接受未知 histogram channel");
            Console.WriteLine("PASS color space channels HSV/HLS/Lab/Luv, Mono pipeline, exact 8/16-bit histogram");
        }

        internal static void RunUi(string root)
        {
            using var image     = NativeInspector.FromSamples([0, 0, 0, 128, 255, 255, 0, 128], 4, 1, 8, PixelFormatKind.Mono16);
            var       histogram = NativePreprocessing.Histogram(image, bins: 65536);
            string    path      = Path.Combine(root, "histogram-" + Guid.NewGuid().ToString("N") + ".csv");
            HistogramDialog.ExportCsv(histogram, path);
            var lines = File.ReadAllLines(path);
            Require(lines.Length == 65537 && lines[1] == "Gray,16,0,0,1,1,4" && lines[32769] == "Gray,16,32768,32768,32769,2,4" && lines[65536] == "Gray,16,65535,65535,65536,1,4", "完整 16-bit histogram CSV 不符");
            using var dialog = new HistogramDialog(image, new Roi(1, 0, 3, 1));
            image.Dispose(); // dialog retains independent ownership
            Require(dialog.Controls.Count > 0, "Histogram Designer UI 無控件");
            using var bitmap = new Bitmap(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            Console.WriteLine("PASS Histogram fixed dialog, retained native image, exact full-resolution CSV");
        }

        private static void Require(bool result, string message)
        {
            if(!result)
            {
                throw new InvalidDataException("Color/Histogram：" + message);
            }
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception e) when(e is ArgumentException or InvalidDataException)
            {
                return;
            }
            throw new InvalidDataException("Color/Histogram 未拒絕：" + message);
        }
    }
}
