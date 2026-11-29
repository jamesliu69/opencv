using System.Buffers.Binary;

namespace VisionWorkbench;

/// <summary>從 C# 原生與影像處理文件入口驗證縮放的取樣結果。</summary>
internal static class ResizeVerification
{
    /// <summary>逐樣本對照七種插值、原始比例、型別與無效參數。</summary>
    internal static void Run()
    {
        byte[] original = [0, 60, 120];
        using var row = NativeImage.FromSamples(original, 3, 1, ImageDepth.UInt8, 1);
        Size widthFour = new(4, 1);
        byte[][] expected =
        [
            [0, 0, 60, 120], [0, 38, 83, 120], [0, 32, 88, 124], [0, 40, 80, 120],
            [0, 31, 89, 123], [0, 38, 83, 120], [0, 60, 60, 120]
        ];
        for (int mode = 0; mode < expected.Length; mode++)
            Expect(row, widthFour, NativeVision.ResizeRaw(row, widthFour, (ResizeInterpolation)mode), expected[mode]);
        Expect(row, widthFour, NativeVision.ResizeRaw(row, 1.4, 1), [0, 34, 77, 120]);
        Expect(row, widthFour, NativeVision.ResizeRaw(row, 1.4, 1, ResizeInterpolation.NearestExact), expected[6]);
        Expect(row, new Size(3, 1), NativeVision.ResizeRaw(row, 1.0, 1.0), original);
        if (!row.CopySamples().AsSpan().SequenceEqual(original))
            throw new InvalidOperationException("縮放改動了來源影像。");

        byte[] floatBytes = new byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(floatBytes, 0.125f);
        BinaryPrimitives.WriteSingleLittleEndian(floatBytes.AsSpan(4), 0.375f);
        BinaryPrimitives.WriteSingleLittleEndian(floatBytes.AsSpan(8), 1.125f);
        using var floating = NativeImage.FromSamples(floatBytes, 3, 1, ImageDepth.Float32, 1);
        using var linear = NativeVision.ResizeRaw(floating, widthFour);
        Expect(floating, widthFour, NativeVision.ResizeRaw(floating, widthFour, ResizeInterpolation.LinearExact), linear.CopySamples());

        byte[] packed = Enumerable.Range(0, 32).Select(index => (byte)(240 - index)).ToArray();
        using var wide = NativeImage.FromSamples(packed, 2, 1, ImageDepth.UInt64, 2);
        byte[] doubled = [.. packed[..16], .. packed[..16], .. packed[16..], .. packed[16..]];
        Expect(wide, widthFour, NativeVision.ResizeRaw(wide, widthFour, ResizeInterpolation.NearestExact), doubled);
        Expect(wide, widthFour, NativeVision.ResizeRaw(wide, widthFour, ResizeInterpolation.Nearest), doubled);
        Reject(() => NativeVision.ResizeRaw(wide, widthFour, ResizeInterpolation.Linear).Dispose());
        Reject(() => NativeVision.ResizeRaw(row, Size.Empty).Dispose());
        Reject(() => NativeVision.ResizeRaw(row, new Size(7000, 7000)).Dispose());
        Reject(() => NativeVision.ResizeRaw(row, new Size(16385, 1)).Dispose());
        Reject(() => NativeVision.ResizeRaw(row, 0.01, 1).Dispose());
        Reject(() => NativeVision.ResizeRaw(row, double.NaN, 1).Dispose());
        Reject(() => NativeVision.ResizeRaw(row, 1, double.MaxValue).Dispose());
        Reject(() => NativeVision.ResizeRaw(row, widthFour, (ResizeInterpolation)7).Dispose());
        VerifyDocument();
    }

    /// <summary>由原本的處理文件入口驗證兩個新操作的用值次序、像素及失敗時的歷程。</summary>
    internal static void VerifyAdvancedDocument()
    {
        using var input = new Bitmap(3, 1);
        for (int x = 0; x < input.Width; x++) input.SetPixel(x, 0, Color.FromArgb(x * 60, x * 60, x * 60));
        using var document = new ImageProcessingDocument();
        document.Load(input, null, false);
        var size = ImageToolsOperations.All[(int)ImageOperation.ResizeWithInterpolation];
        var ratio = ImageToolsOperations.All[(int)ImageOperation.ResizeByRatio];
        if (!size.Parameters[2].Choices!.SequenceEqual(ratio.Parameters[2].Choices!)
            || ratio.Parameters[2].Choices!.Length != 7)
            throw new InvalidOperationException("縮放操作的插值選項不同步。");
        document.Apply(size, [4, 1, (int)ResizeInterpolation.Linear], null, false);
        if (document.Current?.Size != new Size(4, 1) || document.Current.GetPixel(1, 0).R != 38)
            throw new InvalidOperationException("自訂尺寸操作未依指定尺寸取樣。");
        document.Undo(false);
        document.Apply(ratio, [1.4, 1, (int)ResizeInterpolation.Linear], null, false);
        Bitmap? result = document.Current;
        if (result?.Size != new Size(4, 1) || result.GetPixel(1, 0).R != 34 || result.GetPixel(2, 0).R != 77)
            throw new InvalidOperationException("倍率操作未依原始數值取樣。");
        Reject(() => document.Apply(ratio, [0.01, 1, (int)ResizeInterpolation.Linear], null, false));
        Reject(() => document.Apply(size, [4, 1, 7], null, false));
        if (!ReferenceEquals(document.Current, result) || document.HistoryCount != 1)
            throw new InvalidOperationException("失敗的進階縮放改動了目前影像或歷程。");
        document.Undo(false);
        if (document.Current?.Size != input.Size || document.Current.GetPixel(1, 0).R != 60)
            throw new InvalidOperationException("進階縮放復原後的來源不符。");
    }

    /// <summary>驗證既有桌面操作以面積插值同時縮小兩軸，單軸放大仍線性插值。</summary>
    private static void VerifyDocument()
    {
        using var input = new Bitmap(3, 3);
        using (var graphics = Graphics.FromImage(input))
            graphics.Clear(Color.Black);
        input.SetPixel(1, 1, Color.White);
        using var document = new ImageProcessingDocument();
        document.Load(input, null, false);
        document.Apply(ImageToolsOperations.All[(int)ImageOperation.Resize], [1, 1], null, false);
        if (document.Current?.Size != new Size(1, 1) || document.Current.GetPixel(0, 0).R != 28)
            throw new InvalidOperationException("既有尺寸縮放未對兩軸縮小使用面積插值。");
        document.Undo(false);
        document.Apply(ImageToolsOperations.All[(int)ImageOperation.Resize], [6, 3], null, false);
        var result = document.Current;
        if (result?.Size != new Size(6, 3) || result.GetPixel(1, 1).R != 64 || result.GetPixel(2, 1).R != 191)
            throw new InvalidOperationException("既有單軸縮放的線性像素不符。");
    }

    /// <summary>逐位元組確認結果與來源型別、指定尺寸和預期樣本一致。</summary>
    private static void Expect(NativeImage input, Size size, NativeImage output, byte[] expected)
    {
        using (output)
        {
            var layout = input.Layout with { Width = size.Width, Height = size.Height };
            if (output.Layout != layout || output.IsRgb != input.IsRgb
                || !output.CopySamples().AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException("原始縮放結果的尺寸、型別或樣本不符。");
        }
    }

    /// <summary>確認成品入口拒絕不合法的比例、大小或 OpenCV 不支援的深度與插值組合。</summary>
    private static void Reject(Action operation)
    {
        try { operation(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return; }
        throw new InvalidOperationException("不合法的縮放呼叫被接受。");
    }
}
