using System.Buffers.Binary;

namespace VisionWorkbench;

/// <summary>驗證直角旋轉及翻轉的尺寸和原始樣本順序。</summary>
internal static class OrientationVerification
{
    /// <summary>逐像素核對三種旋轉、兩軸翻轉、高位元通道和單軸影像。</summary>
    internal static void Run()
    {
        byte[] samples = [1, 2, 3, 4, 5, 6];
        using var gray = NativeImage.FromSamples(samples, 3, 2, ImageDepth.UInt8, 1);
        Expect(gray, new Size(2, 3), NativeVision.RotateRaw(gray, RotateMode.Clockwise90), [4, 1, 5, 2, 6, 3]);
        Expect(gray, new Size(2, 3), NativeVision.RotateRaw(gray, RotateMode.Counterclockwise90), [3, 6, 2, 5, 1, 4]);
        Expect(gray, new Size(3, 2), NativeVision.RotateRaw(gray, RotateMode.Rotate180), [6, 5, 4, 3, 2, 1]);
        Expect(gray, new Size(3, 2), NativeVision.FlipRaw(gray, 0), [4, 5, 6, 1, 2, 3]);
        Expect(gray, new Size(3, 2), NativeVision.FlipRaw(gray, 91), [3, 2, 1, 6, 5, 4]);
        Expect(gray, new Size(3, 2), NativeVision.FlipRaw(gray, -27), [6, 5, 4, 3, 2, 1]);
        if (!gray.CopySamples().AsSpan().SequenceEqual(samples))
            throw new InvalidOperationException("旋轉或翻轉改動了來源影像。");

        using var row = NativeImage.FromSamples([1, 2, 3], 3, 1, ImageDepth.UInt8, 1);
        using var column = NativeImage.FromSamples([1, 2, 3], 1, 3, ImageDepth.UInt8, 1);
        Expect(row, new Size(1, 3), NativeVision.RotateRaw(row, RotateMode.Clockwise90), [1, 2, 3]);
        Expect(column, new Size(3, 1), NativeVision.RotateRaw(column, RotateMode.Clockwise90), [3, 2, 1]);
        Expect(row, new Size(3, 1), NativeVision.FlipRaw(row, 0), [1, 2, 3]);
        Expect(column, new Size(1, 3), NativeVision.FlipRaw(column, 5), [1, 2, 3]);
        Expect(row, new Size(3, 1), NativeVision.FlipRaw(row, -1), [3, 2, 1]);
        Expect(column, new Size(1, 3), NativeVision.FlipRaw(column, -1), [3, 2, 1]);

        byte[] bgra16 = new byte[48];
        for (int index = 0; index < bgra16.Length / 2; index++)
            BinaryPrimitives.WriteUInt16LittleEndian(bgra16.AsSpan(index * 2), (ushort)(256 * index + 21));
        using var color = NativeImage.FromSamples(bgra16, 3, 2, ImageDepth.UInt16, 4);
        byte[] rotated = [.. bgra16[24..32], .. bgra16[..8], .. bgra16[32..40], .. bgra16[8..16],
            .. bgra16[40..48], .. bgra16[16..24]];
        Expect(color, new Size(2, 3), NativeVision.RotateRaw(color, RotateMode.Clockwise90), rotated);

        byte[] multichannel = Enumerable.Range(0, 80).Select(index => (byte)index).ToArray();
        using var wide = NativeImage.FromSamples(multichannel, 2, 1, ImageDepth.UInt64, 5);
        Expect(wide, new Size(2, 1), NativeVision.FlipRaw(wide, 1), [.. multichannel[40..], .. multichannel[..40]]);
        Expect(wide, new Size(1, 2), NativeVision.RotateRaw(wide, RotateMode.Counterclockwise90),
            [.. multichannel[40..], .. multichannel[..40]]);
        byte[] fiveChannels = Enumerable.Range(0, 20).Select(index => (byte)index).ToArray();
        using var narrow = NativeImage.FromSamples(fiveChannels, 2, 2, ImageDepth.UInt8, 5);
        Expect(narrow, new Size(2, 2), NativeVision.RotateRaw(narrow, RotateMode.Clockwise90),
            [.. fiveChannels[10..15], .. fiveChannels[..5], .. fiveChannels[15..20], .. fiveChannels[5..10]]);
        Reject(() => NativeVision.RotateRaw(gray, (RotateMode)3).Dispose());
    }

    /// <summary>逐位元組比對原生結果，並在測試後釋放影像。</summary>
    private static void Expect(NativeImage source, Size size, NativeImage result, byte[] expected)
    {
        using (result)
        {
            if (result.Layout != (source.Layout with { Width = size.Width, Height = size.Height })
                || result.IsRgb != source.IsRgb || !result.CopySamples().AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException("旋轉或翻轉的尺寸、型別或原始像素不符。");
        }
    }

    /// <summary>驗證不支援的旋轉無法回傳原生影像。</summary>
    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("不支援的旋轉未被拒絕。");
    }
}
