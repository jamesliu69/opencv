using System.Buffers.Binary;

namespace VisionPro
{
    /// <summary>從正式 P/Invoke、SafeHandle 與原始 16-bit DN 驗證串接和 ROI。</summary>
    internal static class PreprocessingNativeVerification
    {
        internal static void Run()
        {
            const int width   = 12, height = 10, stride = width * 2 + 2;
            var       samples = new byte[height * stride];

            for(int y = 0; y < height; y++)
                for(int x = 0; x < width; x++)
                    BinaryPrimitives.WriteUInt16LittleEndian(samples.AsSpan(y * stride + x * 2, 2), (ushort)(x < 6 ? 30000 : 30001));
            using var source   = NativeInspector.FromSamples(samples, width, height, stride, PixelFormatKind.Mono16);
            var       region   = new Roi(2, 2, 8, 6);
            using var adjusted = NativePreprocessing.Apply(source,   PreprocessingKind.BrightnessContrast, region, 1, 1);
            using var mask     = NativePreprocessing.Apply(adjusted, PreprocessingKind.FixedThreshold,     region, 30001.5);
            Check(mask.Width          == width && mask.Height           == height && mask.BitDepth == 16 && mask.Channels == 1, "前處理尺寸或原始位元深度被改變。");
            Check(Value(source, 7, 3) == 30001 && Value(adjusted, 7, 3) == 30002,                                               "前處理修改原圖或 16-bit DN 不符。");
            Check(Value(mask,   5, 3) == 0     && Value(mask,     7, 3) == 65535 && Value(mask, 11, 3) == 30001,                "二值門檻或 ROI 外像素錯誤。");
            adjusted.Dispose();
            source.Dispose();
            Check(Value(mask, 7, 3) == 65535, "前處理結果未獨立擁有影像。");
            using var identity = NativePreprocessing.Apply(mask, PreprocessingKind.Gamma, parameter1: 1);
            Check(Value(identity, 11, 3) == 30001, "16-bit Gamma LUT 精度不符。");
            using var color = NativeInspector.FromSamples([20, 30, 40, 50, 60, 70], 2, 1, 6, PixelFormatKind.Bgr24);
            using var red   = NativePreprocessing.Apply(color, PreprocessingKind.Red);
            Check(red.Channels == 1 && Value(red, 0, 0) == 40 && Value(red, 1, 0) == 70, "BGR 通道擷取錯誤。");
            ExpectInvalid(() => NativePreprocessing.Apply(color, PreprocessingKind.Red,            new Roi(0, 0, 1, 1)).Dispose());
            ExpectInvalid(() => NativePreprocessing.Apply(color, PreprocessingKind.FixedThreshold, parameter1: 30).Dispose());
            ExpectInvalid(() => NativePreprocessing.Apply(red,   PreprocessingKind.GaussianBlur,   kernelSize: 4).Dispose());
            ExpectInvalid(() => NativePreprocessing.Apply(red,   PreprocessingKind.Gamma,          parameter1: double.NaN).Dispose());
            ExpectInvalid(() => NativePreprocessing.Apply(red,   PreprocessingKind.Gamma,          new Roi(1, 0, 2, 1), 1).Dispose());
        }

        private static double Value(VisionImage image, int x, int y) => NativeQualityCodes.Measure(image, new Roi(x, y, 1, 1)).Mean;

        private static void Check(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException(message);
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
            throw new InvalidDataException("無效前處理參數未被拒絕。");
        }
    }
}
