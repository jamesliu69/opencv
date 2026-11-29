using System.Buffers.Binary;

namespace VisionWorkbench;

/// <summary>核對灰階及 RGB 系列轉換的色序、透明通道與原生深度。</summary>
internal static class ColorLayoutVerification
{
    /// <summary>用固定樣本驗證五種排列的所有組合及不合法輸入。</summary>
    internal static void Run()
    {
        (ImageColorLayout Layout, bool Rgb, byte[] Samples)[] cases =
        [
            (ImageColorLayout.Gray, false, [40]),
            (ImageColorLayout.Bgr, false, [10, 60, 120]),
            (ImageColorLayout.Rgb, true, [120, 60, 10]),
            (ImageColorLayout.Bgra, false, [10, 60, 120, 47]),
            (ImageColorLayout.Rgba, true, [120, 60, 10, 47])
        ];
        foreach (var source in cases)
        {
            using var input = NativeImage.FromSamples(source.Samples, 1, 1, ImageDepth.UInt8, source.Samples.Length, source.Rgb);
            foreach (var target in cases)
            {
                byte[] expected = (byte[])target.Samples.Clone();
                if (source.Layout == ImageColorLayout.Gray)
                {
                    Array.Fill(expected, (byte)40);
                    if (expected.Length == 4) expected[3] = 255;
                }
                else if (expected.Length == 1) expected[0] = 72;
                else if (expected.Length == 4 && source.Samples.Length != 4) expected[3] = 255;
                using var result = NativeVision.ConvertColor(input, target.Layout);
                Require(result.Layout == new ImageSampleLayout(1, 1, 0, expected.Length, 1)
                    && result.IsRgb == target.Rgb && result.CopySamples().AsSpan().SequenceEqual(expected),
                    $"色彩轉換 {source.Layout} 至 {target.Layout} 的位元組或排列不符。");
            }
            Require(input.CopySamples().AsSpan().SequenceEqual(source.Samples), "色彩轉換改動來源。");
        }
        VerifyHighDepth();

        using var wrongChannels = NativeImage.FromSamples([12, 15], 1, 1, ImageDepth.UInt8, 2);
        using var wrongDepth = NativeImage.FromSamples([0, 0, 0], 1, 1, ImageDepth.Int8, 3);
        Reject(() => NativeVision.ConvertColor(wrongChannels, ImageColorLayout.Gray).Dispose());
        Reject(() => NativeVision.ConvertColor(wrongDepth, ImageColorLayout.Rgb).Dispose());
        Reject(() => NativeVision.ConvertColor(wrongDepth, (ImageColorLayout)5).Dispose());
        Reject(() => NativeImage.FromSamples([1], 1, 1, ImageDepth.UInt8, 1, rgb: true).Dispose());
    }

    /// <summary>驗證 16 位元透明樣本換序往返及 32 位元浮點灰階權重。</summary>
    private static void VerifyHighDepth()
    {
        ushort[] samples = [300, 1500, 52000, 4567, 10, 2000, 32000, 0];
        var bytes = new byte[samples.Length * 2];
        for (int index = 0; index < samples.Length; index++)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 2), samples[index]);
        using var original = NativeImage.FromSamples(bytes, 2, 1, ImageDepth.UInt16, 4);
        using var rgba = NativeVision.ConvertColor(original, ImageColorLayout.Rgba);
        byte[] result = rgba.CopySamples();
        Require(rgba.IsRgb && result.AsSpan().SequenceEqual(
            (byte[])[.. bytes[4..6], .. bytes[2..4], .. bytes[..2], .. bytes[6..8],
                .. bytes[12..14], .. bytes[10..12], .. bytes[8..10], .. bytes[14..16]]),
            "RGBA16 未保留透明通道或透明像素的原始色彩。");
        Reject(() => NativeVision.EncodePng(rgba));
        using var bgra = NativeVision.ConvertColor(rgba, ImageColorLayout.Bgra);
        using var decoded = NativeVision.DecodeRaw(NativeVision.EncodePng(bgra), ImageReadMode.Unchanged);
        Require(decoded.Layout == original.Layout && decoded.CopySamples().AsSpan().SequenceEqual(bytes),
            "RGBA16 轉回 BGRA 後 PNG 讀回不符。");
        using var rgb = NativeVision.ConvertColor(original, ImageColorLayout.Rgb);
        using var opaque = NativeVision.ConvertColor(rgb, ImageColorLayout.Bgra);
        byte[] opaqueBytes = opaque.CopySamples();
        Require(BinaryPrimitives.ReadUInt16LittleEndian(opaqueBytes.AsSpan(6)) == ushort.MaxValue
            && BinaryPrimitives.ReadUInt16LittleEndian(opaqueBytes.AsSpan(14)) == ushort.MaxValue,
            "16 位元補透明通道的最大值不符。");

        byte[] floats = new byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(floats, 0.125f);
        BinaryPrimitives.WriteSingleLittleEndian(floats.AsSpan(4), 0.25f);
        BinaryPrimitives.WriteSingleLittleEndian(floats.AsSpan(8), 0.5f);
        using var bgr = NativeImage.FromSamples(floats, 1, 1, ImageDepth.Float32, 3);
        using var gray = NativeVision.ConvertColor(bgr, ImageColorLayout.Gray);
        float value = BinaryPrimitives.ReadSingleLittleEndian(gray.CopySamples());
        Require(gray.Layout == new ImageSampleLayout(1, 1, 5, 1, 4) && Math.Abs(value - 0.3105f) <= 1e-6f,
            "32F 灰階的深度或權重結果不符。");
        using var rgbaFloat = NativeVision.ConvertColor(gray, ImageColorLayout.Rgba);
        byte[] grayColor = rgbaFloat.CopySamples();
        Require(rgbaFloat.Layout == new ImageSampleLayout(1, 1, 5, 4, 4) && rgbaFloat.IsRgb
            && BinaryPrimitives.ReadSingleLittleEndian(grayColor) == value
            && BinaryPrimitives.ReadSingleLittleEndian(grayColor.AsSpan(4)) == value
            && BinaryPrimitives.ReadSingleLittleEndian(grayColor.AsSpan(8)) == value
            && BinaryPrimitives.ReadSingleLittleEndian(grayColor.AsSpan(12)) == 1f,
            "32F 灰階擴充四通道的色彩或透明值不符。");
    }

    /// <summary>確認無效型別、通道或色序在正式入口被拒絕。</summary>
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return; }
        throw new InvalidOperationException("無效的色彩轉換輸入未被拒絕。");
    }

    /// <summary>把色彩驗收的失敗條件寫入成品報告。</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
