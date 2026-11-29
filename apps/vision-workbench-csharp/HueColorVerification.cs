using System.Drawing;
using System.Runtime.InteropServices;

namespace VisionWorkbench;

internal static class HueColorVerification
{
    /// <summary>比對一般及全範圍的 HSV／HLS，包含通道順序、8U 量化與浮點容差。</summary>
    internal static void Run()
    {
        byte[] colors = [0, 0, 255, 1, 255, 255, 0, 0, 255, 0, 0, 35, 64, 64, 64, 255];
        using var source = NativeImage.FromSamples(colors, 4, 1, ImageDepth.UInt8, 4);
        VerifyBytes(source, ImageColorSpace.Hsv,
            [0, 255, 255, 90, 255, 255, 120, 255, 255, 0, 0, 64],
            [0, 0, 255, 255, 255, 0, 255, 0, 0, 64, 64, 64]);
        VerifyBytes(source, ImageColorSpace.HsvFull,
            [0, 255, 255, 128, 255, 255, 171, 255, 255, 0, 0, 64],
            [0, 0, 255, 255, 252, 0, 255, 0, 6, 64, 64, 64]);
        VerifyBytes(source, ImageColorSpace.Hls,
            [0, 128, 255, 90, 128, 255, 120, 128, 255, 0, 64, 0],
            [1, 1, 255, 255, 255, 1, 255, 1, 1, 64, 64, 64]);
        VerifyBytes(source, ImageColorSpace.HlsFull,
            [0, 128, 255, 128, 128, 255, 171, 128, 255, 0, 64, 0],
            [1, 1, 255, 255, 252, 1, 255, 1, 7, 64, 64, 64]);
        Require(source.CopySamples().SequenceEqual(colors), "色相轉換改動來源色彩。");
        VerifyFloat();
        VerifyColorSpaceGuards();
    }

    /// <summary>使用四種來源色序及獨立的分量樣本驗證兩個轉換方向。</summary>
    private static void VerifyBytes(NativeImage source, ImageColorSpace space, byte[] components, byte[] expectedBgr)
    {
        ImageColorLayout[] layouts = [ImageColorLayout.Bgr, ImageColorLayout.Rgb, ImageColorLayout.Bgra, ImageColorLayout.Rgba];
        foreach (var layout in layouts)
        {
            using var ordered = NativeVision.ConvertColor(source, layout);
            using var hue = NativeVision.ToColorSpace(ordered, space);
            Require(hue.Layout == new ImageSampleLayout(4, 1, 0, 3, 1) && hue.ColorSpace == space && !hue.IsRgb &&
                hue.CopySamples().SequenceEqual(components), $"8U {space} 的 {layout} 來源或色相刻度不符。");
        }

        using var input = NativeImage.FromSamples(components, 4, 1, ImageDepth.UInt8, 3, colorSpace: space);
        foreach (var layout in layouts)
        {
            bool rgb = layout is ImageColorLayout.Rgb or ImageColorLayout.Rgba;
            int channels = layout is ImageColorLayout.Bgra or ImageColorLayout.Rgba ? 4 : 3;
            using var restored = NativeVision.FromColorSpace(input, layout);
            Require(restored.Layout == new ImageSampleLayout(4, 1, 0, channels, 1) && restored.ColorSpace is null &&
                restored.IsRgb == rgb, $"{space} 展開後的 {layout} 通道或色序不符。");
            byte[] output = restored.CopySamples();
            for (int i = 0; i < 4; i++)
            {
                ReadOnlySpan<byte> expected = expectedBgr.AsSpan(3 * i, 3);
                ReadOnlySpan<byte> pixel = output.AsSpan(channels * i, channels);
                Require(pixel[0] == expected[rgb ? 2 : 0] && pixel[1] == expected[1] && pixel[2] == expected[rgb ? 0 : 2] &&
                    (channels == 3 || pixel[3] == 255), $"8U {space} 轉回 {layout} 的第 {i + 1} 個像素不符。");
            }
        }
        Require(input.CopySamples().SequenceEqual(components), "反向轉換改動色相樣本。");

        using var bgra = NativeVision.FromColorSpace(input, ImageColorLayout.Bgra);
        using var decoded = NativeVision.DecodeRaw(NativeVision.EncodePng(bgra), ImageReadMode.Unchanged);
        Require(decoded.Layout == bgra.Layout && decoded.CopySamples().SequenceEqual(bgra.CopySamples()),
            $"{space} 轉回 BGRA 後的 PNG 往返不符。");
    }

    /// <summary>檢查 32F 色相角度、分量刻度及補入的不透明度。</summary>
    private static void VerifyFloat()
    {
        float[] colors = [0f, 0.5f, 1f, 0.25f];
        using var source = NativeImage.FromSamples(MemoryMarshal.AsBytes(colors.AsSpan()).ToArray(), 1, 1, ImageDepth.Float32, 4);
        foreach (var space in new[] { ImageColorSpace.Hsv, ImageColorSpace.HsvFull, ImageColorSpace.Hls, ImageColorSpace.HlsFull })
        {
            using var hue = NativeVision.ToColorSpace(source, space);
            Require(hue.Layout == new ImageSampleLayout(1, 1, 5, 3, 4) && hue.ColorSpace == space, $"32F {space} 型別不符。");
            ExpectFloats(hue, space is ImageColorSpace.Hsv or ImageColorSpace.HsvFull ? [30, 1, 1] : [30, 0.5f, 1],
                firstTolerance: 1e-4f);
            using var restored = NativeVision.FromColorSpace(hue, ImageColorLayout.Rgba);
            Require(restored.Layout == new ImageSampleLayout(1, 1, 5, 4, 4) && restored.IsRgb, $"32F {space} 轉回 RGBA 的型別不符。");
            ExpectFloats(restored, [1, 0.5f, 0, 1]);
        }
    }

    /// <summary>量測 32F 通道與已知樣本的差異。</summary>
    private static void ExpectFloats(NativeImage image, float[] expected, float firstTolerance = 1e-6f)
    {
        ReadOnlySpan<float> samples = MemoryMarshal.Cast<byte, float>(image.CopySamples());
        for (int i = 0; i < expected.Length; i++)
            Require(MathF.Abs(samples[i] - expected[i]) <= (i == 0 ? firstTolerance : 1e-6f),
                $"32F 色彩分量 {i} 預期 {expected[i]}，實際 {samples[i]}。");
    }

    /// <summary>驗證原始影像運算保留色相標記，且具色序意義的操作拒絕誤用。</summary>
    private static void VerifyColorSpaceGuards()
    {
        using var hsv = NativeImage.FromSamples([60, 255, 255], 1, 1, ImageDepth.UInt8, 3, colorSpace: ImageColorSpace.Hsv);
        using var hls = NativeImage.FromSamples([60, 128, 255], 1, 1, ImageDepth.UInt8, 3, colorSpace: ImageColorSpace.Hls);
        using var ordinary = NativeImage.FromSamples([0, 255, 0], 1, 1, ImageDepth.UInt8, 3);
        using var gray = NativeImage.FromSamples([127], 1, 1, ImageDepth.UInt8, 1);
        using var deep = NativeImage.FromSamples([0, 1, 0, 2, 0, 3], 1, 1, ImageDepth.UInt16, 3);
        using var resized = NativeVision.ResizeRaw(hsv, new Size(3, 1), ResizeInterpolation.Nearest);
        using var rotated = NativeVision.RotateRaw(resized, RotateMode.Clockwise90);
        using var thresholded = NativeVision.ThresholdRaw(hsv, 255, 255, ThresholdMode.Truncate).Image;
        using var eroded = NativeVision.ErodeRaw(hsv);
        Require(thresholded is { ColorSpace: ImageColorSpace.Hsv } && eroded.ColorSpace == ImageColorSpace.Hsv &&
            thresholded.CopySamples().SequenceEqual(hsv.CopySamples()) && eroded.CopySamples().SequenceEqual(hsv.CopySamples()),
            "原始門檻或侵蝕的輸出色彩空間標記不符。");
        using var restored = NativeVision.FromColorSpace(rotated, ImageColorLayout.Bgr);
        Require(rotated.ColorSpace == ImageColorSpace.Hsv && restored.Layout == new ImageSampleLayout(1, 3, 0, 3, 1) &&
            restored.CopySamples().AsSpan().SequenceEqual<byte>([0, 255, 0, 0, 255, 0, 0, 255, 0]),
            "原始縮放及旋轉未保留 HSV 的型別或樣本。");
        Reject(() => hsv.ToBitmap().Dispose());
        Reject(() => NativeVision.EncodePng(hsv));
        Reject(() => NativeVision.Encode(hsv, jpeg: true, level: 95, progressive: false));
        Reject(() => NativeVision.ConvertColor(hsv, ImageColorLayout.Gray).Dispose());
        Reject(() => NativeVision.PackColor(hsv, PackedColorFormat.Bgr565).Dispose());
        Reject(() => NativeVision.ToColorSpace(hsv, ImageColorSpace.Hls).Dispose());
        Reject(() => NativeVision.ToColorSpace(gray, ImageColorSpace.Hsv).Dispose());
        Reject(() => NativeVision.ToColorSpace(deep, ImageColorSpace.Hls).Dispose());
        Reject(() => NativeVision.ToColorSpace(ordinary, (ImageColorSpace)int.MaxValue).Dispose());
        Reject(() => NativeVision.FromColorSpace(ordinary, ImageColorLayout.Bgr).Dispose());
        Reject(() => NativeVision.FromColorSpace(hls, ImageColorLayout.Gray).Dispose());
        Reject(() => NativeImage.FromSamples([1], 1, 1, ImageDepth.UInt8, 1, colorSpace: ImageColorSpace.Hsv).Dispose());
        Reject(() => NativeVision.ThresholdRaw(hsv, 0, 255, ThresholdMode.Binary, mask: gray, initialDestination: hls).Image?.Dispose());
    }

    /// <summary>確認 API 以參數、型別或色序錯誤回應無效樣本。</summary>
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return; }
        throw new InvalidOperationException("無效的色相轉換輸入未被拒絕。");
    }

    /// <summary>若驗收值不符，將色空間、輸出或防護條件寫入成品報告。</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
