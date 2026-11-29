using System.Runtime.InteropServices;

namespace VisionWorkbench;

internal static class ComponentColorVerification
{
    /// <summary>核對三通道分量轉換、兩端色序、深度、提示與舊橋接入口。</summary>
    internal static void Run()
    {
        using var bytes = FromSamples<byte>([24, 64, 128, 1, 255, 255, 255, 0], ImageDepth.UInt8, 4);
        Verify<byte>(bytes, ImageColorSpace.Xyz, [80, 75, 33, 242, 255, 255], [128, 65, 24, 255, 255, 254, 231, 255]);
        Verify<byte>(bytes, ImageColorSpace.YCrCb, [79, 163, 97, 255, 128, 128], [128, 65, 24, 255, 255, 255, 255, 255]);
        Verify<byte>(bytes, ImageColorSpace.Yuv, [79, 101, 171, 255, 128, 128], [128, 65, 24, 255, 255, 255, 255, 255]);

        using var words = FromSamples<ushort>([6144, 16384, 32768, 1, 65535, 65535, 65535, 0], ImageDepth.UInt16, 4);
        Verify<ushort>(words, ImageColorSpace.Xyz, [20481, 19128, 8422, 62287, 65535, 65535],
            [32768, 16382, 6141, 65535, 65535, 65291, 59386, 65535]);
        Verify<ushort>(words, ImageColorSpace.YCrCb, [20116, 41789, 24887, 65535, 32768, 32768],
            [32773, 16386, 6143, 65535, 65535, 65535, 65535, 65535]);
        Verify<ushort>(words, ImageColorSpace.Yuv, [20116, 25894, 43864, 65535, 32768, 32768],
            [32766, 16385, 6148, 65535, 65535, 65535, 65535, 65535]);

        using var floats = FromSamples<float>([0.09375f, 0.25f, 0.5f, 0.1f, 1f, 1f, 1f, 0f], ImageDepth.Float32, 4);
        Verify<float>(floats, ImageColorSpace.Xyz, [0.31253615f, 0.29189134f, 0.12854902f, 0.95045602f, 1f, 1.08875394f],
            [0.49999988f, 0.24999994f, 0.09374993f, 1f, 1.00000072f, 1f, 0.99999952f, 1f], Near);
        Verify<float>(floats, ImageColorSpace.YCrCb, [0.30693752f, 0.63765353f, 0.37976223f, 1f, 0.5f, 0.5f],
            [0.50006545f, 0.25001472f, 0.09375596f, 1f, 1f, 1f, 1f, 1f], Near);
        Verify<float>(floats, ImageColorSpace.Yuv, [0.30693752f, 0.39511174f, 0.66931582f, 1f, 0.5f, 0.5f],
            [0.49995756f, 0.24999589f, 0.09380457f, 1f, 1f, 1f, 1f, 1f], Near);

        using var xyz = NativeVision.ToColorSpace(bytes, ImageColorSpace.Xyz);
        using var signed = FromSamples<short>([0, 0, 0, 0, 1, 1, 1, 1], ImageDepth.Int16, 4);
        Reject(() => NativeVision.ToColorSpace(signed, ImageColorSpace.Yuv).Dispose());
        Reject(() => NativeVision.ToColorSpace(words, ImageColorSpace.Hls).Dispose());
        Reject(() => NativeVision.ToColorSpace(bytes, ImageColorSpace.YCrCb, (ColorAlgorithmHint)(-1)).Dispose());
        Reject(() => NativeVision.FromColorSpace(xyz, ImageColorLayout.Rgba, (ColorAlgorithmHint)3).Dispose());
        Reject(() => NativeVision.ToColorSpace(xyz, ImageColorSpace.Yuv).Dispose());
        Reject(() => NativeVision.EncodePng(xyz));
        Reject(() => NativeImage.FromSamples([1, 2, 3], 1, 1, ImageDepth.UInt8, 3, rgb: true, colorSpace: ImageColorSpace.YCrCb).Dispose());
        VerifyLegacyHue(bytes);
    }

    /// <summary>以固定分量檢查正反向結果，反向驗收獨立建立輸入以辨識轉換碼錯誤。</summary>
    private static void Verify<T>(NativeImage source, ImageColorSpace space, T[] expectedParts,
        T[] expectedRgba, Func<T, T, bool>? equal = null) where T : unmanaged, IEquatable<T>
    {
        byte[] original = source.CopySamples();
        int depth = source.Layout.Depth;
        int sampleBytes = source.Layout.SampleBytes;
        using var rgb = NativeVision.ConvertColor(source, ImageColorLayout.Rgb);
        using var parts = FromSamples<T>(expectedParts, (ImageDepth)depth, 3, space);
        T[] expectedBgr = [expectedRgba[2], expectedRgba[1], expectedRgba[0], expectedRgba[6], expectedRgba[5], expectedRgba[4]];
        foreach (var hint in Enum.GetValues<ColorAlgorithmHint>())
        {
            foreach (var ordered in new[] { source, rgb })
            {
                using var converted = NativeVision.ToColorSpace(ordered, space, hint);
                Require(converted.Layout == new ImageSampleLayout(2, 1, depth, 3, sampleBytes) &&
                    converted.ColorSpace == space && !converted.IsRgb, $"{space} 的分量尺寸或標記不符。");
                Expect(converted, expectedParts, equal, $"{space} {hint} 的正向分量");
            }
            using var rgba = NativeVision.FromColorSpace(parts, ImageColorLayout.Rgba, hint);
            Require(rgba.Layout == new ImageSampleLayout(2, 1, depth, 4, sampleBytes) &&
                rgba.ColorSpace is null && rgba.IsRgb, $"{space} 轉回 RGBA 的型別或色序不符。");
            Expect(rgba, expectedRgba, equal, $"{space} {hint} 轉回 RGBA");
            using var bgr = NativeVision.FromColorSpace(parts, ImageColorLayout.Bgr, hint);
            Require(bgr.Layout == new ImageSampleLayout(2, 1, depth, 3, sampleBytes) &&
                bgr.ColorSpace is null && !bgr.IsRgb, $"{space} 轉回 BGR 的型別或色序不符。");
            Expect(bgr, expectedBgr, equal, $"{space} {hint} 轉回 BGR");
        }
        Expect(parts, expectedParts, equal, "色彩轉換前的原始分量");
        Require(source.CopySamples().SequenceEqual(original), $"{space} 轉換改動來源。");
    }

    /// <summary>以相同來源核對舊的 HSV 入口，並確認新空間代碼在舊入口仍被拒絕。</summary>
    private static void VerifyLegacyHue(NativeImage input)
    {
        NativeVision.Check(ConvertLegacyHue(input, 0, 0, 0, 3, out var pointer));
        using var legacy = NativeImage.Adopt(pointer, colorSpace: ImageColorSpace.Hsv);
        using var current = NativeVision.ToColorSpace(input, ImageColorSpace.Hsv);
        Require(legacy.Layout == current.Layout && legacy.CopySamples().SequenceEqual(current.CopySamples()),
            "舊 HSV 入口的型別或樣本已變更。");
        int failed = ConvertLegacyHue(input, (int)ImageColorSpace.Xyz, 0, 0, 3, out var invalid);
        Require(failed != 0 && invalid == IntPtr.Zero, "舊 HSV 入口接受新空間代碼或回傳無效指標。");
    }

    /// <summary>建立兩個已知像素，可註明三通道分量的色彩空間。</summary>
    private static NativeImage FromSamples<T>(T[] values, ImageDepth depth, int channels, ImageColorSpace? colorSpace = null)
        where T : unmanaged =>
        NativeImage.FromSamples(MemoryMarshal.AsBytes(values.AsSpan()).ToArray(), 2, 1, depth, channels, colorSpace: colorSpace);

    /// <summary>逐分量比對預期樣本，有浮點容差時採指定的比較方式。</summary>
    private static void Expect<T>(NativeImage image, T[] expected, Func<T, T, bool>? equal, string context)
        where T : unmanaged, IEquatable<T>
    {
        ReadOnlySpan<T> actual = MemoryMarshal.Cast<byte, T>(image.CopySamples());
        Require(actual.Length == expected.Length, $"{context}的分量數不符。");
        for (int i = 0; i < expected.Length; i++)
            Require(equal?.Invoke(actual[i], expected[i]) ?? actual[i].Equals(expected[i]),
                $"{context}分量 {i} 預期 {expected[i]}，實際 {actual[i]}。");
    }

    /// <summary>依固定樣本的容差比較 32F 分量，也拒絕 NaN。</summary>
    private static bool Near(float a, float b) => MathF.Abs(a - b) <= 2e-6f;

    /// <summary>確認不支援的色彩空間、提示或樣本遭拒絕。</summary>
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return; }
        throw new InvalidOperationException("無效的色彩分量輸入未被拒絕。");
    }

    /// <summary>將型別、像素或標記差異交給成品驗收報告。</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>直接呼叫上一版的匯出符號，驗證舊成品可繼續使用 HSV。</summary>
    [DllImport("WorkbenchVision.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_color_hue")]
    private static extern int ConvertLegacyHue(NativeImage input, int space, int reverse, int rgb, int targetChannels,
        out IntPtr output);
}
