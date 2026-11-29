using System.Runtime.InteropServices;

namespace VisionWorkbench;

/// <summary>以已知的整數、浮點與遮罩矩陣驗證 OpenCV 回傳值及樣本。</summary>
internal static class RawThresholdVerification
{
    /// <summary>核對固定門檻模式、原生深度、自動門檻、只量測及輸入拒絕。</summary>
    internal static void Run()
    {
        byte[] samples = [0, 10, 11, 255];
        using var image = NativeImage.FromSamples(samples, 4, 1, ImageDepth.UInt8, 1);
        samples[0] = 99;
        Require(image.CopySamples()[0] == 0, "建立矩陣後應獨立持有樣本。");
        byte[][] expected = [[0, 0, 200, 200], [200, 200, 0, 0], [0, 10, 10, 10], [0, 0, 11, 255], [0, 10, 0, 0]];
        foreach (ThresholdMode mode in Enum.GetValues<ThresholdMode>())
            Applied(NativeVision.ThresholdRaw(image, 10.8, 200, mode), 10, image.Layout, expected[(int)mode]);

        using var signed16 = Create<short>([-30000, -8, 0, 12000], 4, 1, ImageDepth.Int16);
        Applied(NativeVision.ThresholdRaw(signed16, -7.2, 0, ThresholdMode.Truncate), -8, signed16.Layout,
            new short[] { -30000, -8, -8, -8 });
        using var unsigned16 = Create<ushort>([1000, 1000, 60000, 60000], 4, 1, ImageDepth.UInt16);
        using var split = Create<byte>([1, 0, 2, 0], 4, 1, ImageDepth.UInt8);
        VerifySeeded(image, split, unsigned16);
        Applied(NativeVision.ThresholdRaw(image, 255, 255, ThresholdMode.Binary, mask: split), 255, image.Layout,
            new byte[] { 0, 10, 0, 255 });
        Applied(NativeVision.ThresholdRaw(image, -1, 255, ThresholdMode.Binary, mask: split), -1, image.Layout,
            new byte[] { 255, 10, 255, 255 });
        Applied(NativeVision.ThresholdRaw(signed16, short.MaxValue, 255, ThresholdMode.Binary, mask: split),
            short.MaxValue, signed16.Layout, new short[] { 0, -8, 0, 12000 });
        Applied(NativeVision.ThresholdRaw(unsigned16, ushort.MaxValue, 65535, ThresholdMode.Binary, mask: split),
            ushort.MaxValue, unsigned16.Layout, new ushort[] { 0, 1000, 0, 60000 });
        Applied(NativeVision.ThresholdRaw(unsigned16, 0, 65535, ThresholdMode.Binary, ThresholdMethod.Otsu, split),
            1000, unsigned16.Layout, new ushort[] { 0, 1000, 65535, 60000 });
        Require(NativeVision.ThresholdRaw(unsigned16, 0, 65535, ThresholdMode.Binary, ThresholdMethod.Otsu, dryRun: true)
            == (1000d, null), "16U Otsu 只量測時應回傳 1,000 且無輸出影像。");

        using var float32 = Create<float>([1.25f, -0.5f, 0.5f, 0.75f], 2, 1, ImageDepth.Float32, channels: 2);
        using var firstPixel = Create<byte>([1, 0], 2, 1, ImageDepth.UInt8);
        Applied(NativeVision.ThresholdRaw(float32, 0.5, 2, ThresholdMode.Binary, mask: firstPixel),
            0.5, float32.Layout, new float[] { 2, 0, 0.5f, 0.75f });
        using var float64 = Create<double>([0.125, 0.5, 1.5, 12], 4, 1, ImageDepth.Float64);
        Applied(NativeVision.ThresholdRaw(float64, 0.5, 42.25, ThresholdMode.Binary),
            0.5, float64.Layout, new double[] { 0, 0, 42.25, 42.25 });

        byte[] maskingSamples = [10, 20, 60, 200, 20, 60, 100, 240];
        using var masked = Create(maskingSamples, 4, 2, ImageDepth.UInt8);
        using var mask = Create<byte>([1, 255, 0, 2, 7, 0, 0, 128], 4, 2, ImageDepth.UInt8);
        Applied(NativeVision.ThresholdRaw(masked, 0, 255, ThresholdMode.Binary, ThresholdMethod.Otsu, mask),
            20, masked.Layout, new byte[] { 0, 0, 60, 255, 0, 60, 100, 255 });
        Require(NativeVision.ThresholdRaw(masked, 0, 255, ThresholdMode.Binary, ThresholdMethod.Otsu, mask, dryRun: true)
            == (20d, null), "遮罩 Otsu 只量測時應回傳 20 且無輸出影像。");
        Require(masked.CopySamples().AsSpan().SequenceEqual(maskingSamples), "遮罩或只量測寫入了來源。");
        using var clear = Create(new byte[8], 4, 2, ImageDepth.UInt8);
        Applied(NativeVision.ThresholdRaw(masked, 80, 255, ThresholdMode.Binary, mask: clear),
            80, masked.Layout, maskingSamples);
        Applied(NativeVision.ThresholdRaw(masked, 255, 255, ThresholdMode.Binary, mask: clear),
            255, masked.Layout, maskingSamples);

        using var uniform = Create<byte>([0, 0, 0, 0], 4, 1, ImageDepth.UInt8);
        Applied(NativeVision.ThresholdRaw(uniform, 0, 255, ThresholdMode.Binary, ThresholdMethod.Triangle),
            1, uniform.Layout, new byte[4]);
        Require(NativeVision.ThresholdRaw(uniform, 0, 255, ThresholdMode.Binary, ThresholdMethod.Triangle, dryRun: true)
            == (1d, null), "均勻零值的 Triangle 量測門檻應為 1。");

        using var int8 = Create<sbyte>([-128, 127], 2, 1, ImageDepth.Int8);
        Require(int8.Layout == new ImageSampleLayout(2, 1, 1, 1, 1)
            && int8.CopySamples().AsSpan().SequenceEqual(new byte[] { 128, 127 }), "8S 的建構及樣本讀回不符。");
        using var int32 = Create<int>([-100000], 1, 1, ImageDepth.Int32);
        Require(int32.Layout == new ImageSampleLayout(1, 1, 4, 1, 4)
            && MemoryMarshal.Read<int>(int32.CopySamples()) == -100000, "32S 的建構及樣本讀回不符。");
        Reject(() => NativeVision.ThresholdRaw(int32, 0, 255, ThresholdMode.Binary).Image?.Dispose());
        Reject(() => NativeVision.ThresholdRaw(unsigned16, 0, 255, ThresholdMode.Binary, ThresholdMethod.Triangle).Image?.Dispose());
        Reject(() => NativeVision.ThresholdRaw(image, 0, 255, (ThresholdMode)5).Image?.Dispose());
        Reject(() => NativeVision.ThresholdRaw(image, 0, 255, ThresholdMode.Binary, (ThresholdMethod)24).Image?.Dispose());
        Reject(() => NativeVision.ThresholdRaw(image, 0, 255, ThresholdMode.Binary, mask: mask).Image?.Dispose());
        Reject(() => NativeVision.ThresholdRaw(image, 0, 255, ThresholdMode.Binary, mask: unsigned16).Image?.Dispose());
        Reject(() => NativeVision.ThresholdRaw(image, double.MaxValue, 255, ThresholdMode.Binary, dryRun: true).Image?.Dispose());
        Reject(() => NativeVision.ThresholdRaw(image, 0, double.NaN, ThresholdMode.Binary).Image?.Dispose());
        Reject(() => NativeVision.ThresholdRaw(float32, 0, double.MaxValue, ThresholdMode.Binary).Image?.Dispose());
        Reject(() => NativeImage.FromSamples([1, 2, 3], 2, 2, ImageDepth.UInt8, 1).Dispose());
        Reject(() => NativeImage.FromSamples([1], int.MaxValue, int.MaxValue, ImageDepth.Float64, 128).Dispose());
        Reject(() => NativeImage.FromSamples([1], 1, 1, ImageDepth.UInt8, 129).Dispose());
        Reject(() => NativeImage.FromSamples([1], 1, 1, (ImageDepth)15, 1).Dispose());
    }

    /// <summary>核對遮罩外的自訂初值、上下邊界、只量測與來源獨立性。</summary>
    private static void VerifySeeded(NativeImage source, NativeImage mask, NativeImage wrongDepth)
    {
        byte[] initialBytes = [41, 42, 43, 44];
        using var initial = Create(initialBytes, 4, 1, ImageDepth.UInt8);
        Applied(NativeVision.ThresholdRaw(source, 10, 199, ThresholdMode.Binary, mask: mask, initialDestination: initial),
            10, source.Layout, new byte[] { 0, 42, 199, 44 });
        Applied(NativeVision.ThresholdRaw(source, 255, 199, ThresholdMode.Binary, mask: mask, initialDestination: initial),
            255, source.Layout, new byte[] { 0, 42, 0, 44 });
        Applied(NativeVision.ThresholdRaw(source, -1, 199, ThresholdMode.Binary, mask: mask, initialDestination: initial),
            -1, source.Layout, new byte[] { 199, 42, 199, 44 });
        using var clear = Create(new byte[4], 4, 1, ImageDepth.UInt8);
        Applied(NativeVision.ThresholdRaw(source, 255, 199, ThresholdMode.Binary, mask: clear, initialDestination: initial),
            255, source.Layout, initialBytes);
        Require(NativeVision.ThresholdRaw(source, 10, 199, ThresholdMode.Binary, mask: mask, dryRun: true, initialDestination: initial)
            == (10d, null), "含目的初值時只量測仍須回傳實際門檻與空影像。");
        Require(source.CopySamples().AsSpan().SequenceEqual(new byte[] { 0, 10, 11, 255 })
            && initial.CopySamples().AsSpan().SequenceEqual(initialBytes), "門檻寫入來源或目的初值。");

        using var wrongSize = Create(new byte[3], 3, 1, ImageDepth.UInt8);
        Reject(() => NativeVision.ThresholdRaw(source, 10, 199, ThresholdMode.Binary, initialDestination: initial).Image?.Dispose());
        Reject(() => NativeVision.ThresholdRaw(source, 10, 199, ThresholdMode.Binary, mask: mask, initialDestination: wrongSize).Image?.Dispose());
        Reject(() => NativeVision.ThresholdRaw(source, 10, 199, ThresholdMode.Binary, mask: mask, initialDestination: wrongDepth).Image?.Dispose());

        using var bgr = Create<byte>([1, 2, 3, 4, 5, 6], 2, 1, ImageDepth.UInt8, channels: 3);
        using var rgb = NativeVision.DecodeRaw(NativeVision.EncodePng(bgr), ImageReadMode.Rgb);
        using var colorMask = Create<byte>([1, 0], 2, 1, ImageDepth.UInt8);
        try
        {
            NativeVision.ThresholdRaw(bgr, 10, 199, ThresholdMode.Binary, mask: colorMask, initialDestination: rgb).Image?.Dispose();
            throw new InvalidOperationException("目的初值與來源的 BGR／RGB 順序不合時應拒絕。");
        }
        catch (ArgumentException exception) when (exception.ParamName == "initialDestination") { }
    }

    /// <summary>將測試樣本依 Windows x64 小端序傳入正式原生建構入口。</summary>
    private static NativeImage Create<T>(T[] samples, int width, int height, ImageDepth depth, int channels = 1) where T : unmanaged =>
        NativeImage.FromSamples(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray(), width, height, depth, channels);

    /// <summary>核對實際門檻、矩陣配置及所有樣本，完成後釋放輸出。</summary>
    private static void Applied<T>((double Threshold, NativeImage? Image) result, double threshold,
        ImageSampleLayout layout, T[] expected) where T : unmanaged
    {
        using var image = result.Image;
        Require(result.Threshold == threshold && image is not null && image.Layout == layout,
            $"實際門檻或輸出型別不符，預期門檻 {threshold}，實得 {result.Threshold}。");
        Require(image!.CopySamples().AsSpan().SequenceEqual(MemoryMarshal.AsBytes(expected.AsSpan())),
            $"門檻 {threshold} 的原始樣本不符。");
    }

    /// <summary>確認原生端拒絕不支援的型別、遮罩、模式或數值。</summary>
    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("不合法的原始矩陣或門檻輸入被接受。");
    }

    /// <summary>將門檻驗收未符合的條件列在成品報告。</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
