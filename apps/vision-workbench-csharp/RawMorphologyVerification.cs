using System.Drawing;
using System.Runtime.InteropServices;

namespace VisionWorkbench;

/// <summary>由成品 C# 入口核對自訂形態學的原始樣本、大小、型別與無效輸入。</summary>
internal static class RawMorphologyVerification
{
    /// <summary>使用可逐樣本比較的影像，驗證操作編號、中心錨點、重複次數與無效參數。</summary>
    internal static void Run()
    {
        byte[] impulse = [0, 0, 255, 0, 0];
        byte[] zeros = new byte[5];
        byte[] wide = [0, 255, 255, 255, 0];
        using var image = NativeImage.FromSamples(impulse, 5, 1, ImageDepth.UInt8, 1);
        using var kernel = NativeImage.FromSamples([1, 1, 1], 3, 1, ImageDepth.UInt8, 1);
        byte[][] expected = [zeros, wide, zeros, impulse, wide, impulse, zeros];
        for (int mode = 0; mode < expected.Length; mode++)
            Expect(image, NativeVision.MorphologyRaw(image, (MorphologyMode)mode, kernel), expected[mode]);
        Expect<byte>(image, NativeVision.MorphologyRaw(image, MorphologyMode.Dilate, kernel, new Point(0, 0)),
            [255, 255, 255, 0, 0]);
        Expect<byte>(image, NativeVision.MorphologyRaw(image, MorphologyMode.Dilate, kernel, iterations: 2),
            [255, 255, 255, 255, 255]);
        Expect(image, NativeVision.MorphologyRaw(image, MorphologyMode.Erode, kernel, iterations: 0), impulse);
        if (!image.CopySamples().AsSpan().SequenceEqual(impulse) || !kernel.CopySamples().AsSpan().SequenceEqual(new byte[] { 1, 1, 1 }))
            throw new InvalidOperationException("形態學操作改動了來源或核心。");

        using var emptyKernel = NativeImage.FromSamples([0, 0], 2, 1, ImageDepth.UInt8, 1);
        using var intImage = Create<int>([10, 20], 2, 1, ImageDepth.Int32);
        Reject(() => NativeVision.MorphologyRaw(image, MorphologyMode.Erode, emptyKernel));
        Reject(() => NativeVision.MorphologyRaw(image, MorphologyMode.Erode, kernel, new Point(3, 0)));
        Reject(() => NativeVision.MorphologyRaw(image, MorphologyMode.Erode, kernel, iterations: -1));
        Reject(() => NativeVision.MorphologyRaw(image, MorphologyMode.Erode, kernel, iterations: int.MaxValue));
        Reject(() => NativeVision.MorphologyRaw(image, MorphologyMode.Erode, kernel, border: (MorphologyBorder)3));
        Reject(() => NativeVision.MorphologyRaw(image, (MorphologyMode)8, kernel));
        Reject(() => NativeVision.MorphologyRaw(intImage, MorphologyMode.Erode, kernel));
        VerifyBorders();
        VerifyHitMiss();
    }

    /// <summary>逐格驗證原生核心形狀，並比對兩類原生入口對空核心的錨點規則。</summary>
    internal static void VerifyKernels()
    {
        Size size = new(4, 2);
        using var center = NativeVision.CreateMorphologyKernel(MorphologyShape.Cross, size);
        ExpectKernel(center, size, [0, 0, 1, 0, 1, 1, 1, 1]);
        using var cross = NativeVision.CreateMorphologyKernel(MorphologyShape.Cross, size, new Point(1, 0));
        ExpectKernel(cross, size, [1, 1, 1, 1, 0, 1, 0, 0]);
        using var rectangle = NativeVision.CreateMorphologyKernel(MorphologyShape.Rectangle, size, Point.Empty);
        ExpectKernel(rectangle, size, [1, 1, 1, 1, 1, 1, 1, 1]);
        Size wide = new(5, 3);
        using var ellipse = NativeVision.CreateMorphologyKernel(MorphologyShape.Ellipse, wide, Point.Empty);
        ExpectKernel(ellipse, wide, [0, 0, 1, 0, 0, 1, 1, 1, 1, 1, 0, 0, 1, 0, 0]);
        using var diamond = NativeVision.CreateMorphologyKernel(MorphologyShape.Diamond, wide);
        ExpectKernel(diamond, wide, [0, 0, 1, 0, 0, 0, 1, 1, 1, 0, 0, 0, 1, 0, 0]);
        using var single = NativeVision.CreateMorphologyKernel(MorphologyShape.Diamond, new Size(1, 1));
        ExpectKernel(single, new Size(1, 1), [1]);

        using var impulse = NativeImage.FromSamples([0, 0, 255, 0, 0], 5, 1, ImageDepth.UInt8, 1);
        Expect<byte>(impulse, NativeVision.DilateRaw(impulse, anchor: Point.Empty), [0, 255, 255, 255, 0]);
        Expect<byte>(impulse, NativeVision.MorphologyRaw(impulse, MorphologyMode.Dilate, anchor: Point.Empty),
            [255, 255, 255, 0, 0]);
        Expect<byte>(impulse, NativeVision.DilateRaw(impulse, anchor: Point.Empty, iterations: 2),
            [255, 255, 255, 255, 255]);
        Expect<byte>(impulse, NativeVision.DilateRaw(impulse, rectangle, Point.Empty), [255, 255, 255, 0, 0]);
        Expect<byte>(impulse, NativeVision.MorphologyRaw(impulse, MorphologyMode.HitMiss), [0, 0, 0, 0, 0]);
        using var hole = NativeImage.FromSamples([255, 255, 0, 255, 255], 5, 1, ImageDepth.UInt8, 1);
        Expect<byte>(hole, NativeVision.ErodeRaw(hole, anchor: Point.Empty), [255, 0, 0, 0, 255]);
        Expect<byte>(hole, NativeVision.MorphologyRaw(hole, MorphologyMode.Erode, anchor: Point.Empty),
            [0, 0, 0, 255, 255]);

        Reject(() => NativeVision.CreateMorphologyKernel(MorphologyShape.Cross, size, new Point(0, 2)));
        Reject(() => NativeVision.CreateMorphologyKernel((MorphologyShape)4, size));
        Reject(() => NativeVision.CreateMorphologyKernel(MorphologyShape.Rectangle, new Size(0, 2)));
        Reject(() => NativeVision.CreateMorphologyKernel(MorphologyShape.Rectangle, new Size(int.MaxValue, 2)));
        Reject(() => NativeVision.CreateMorphologyKernel(MorphologyShape.Ellipse, new Size(1, 92682)));
        Reject(() => NativeVision.DilateRaw(impulse, anchor: new Point(3, 0)));
        Reject(() => NativeVision.DilateRaw(impulse, iterations: int.MaxValue));
    }

    /// <summary>核對核心尺寸、8 位元單通道型別及所有格點。</summary>
    private static void ExpectKernel(NativeImage kernel, Size size, byte[] samples)
    {
        if (kernel.Layout != new ImageSampleLayout(size.Width, size.Height, (int)ImageDepth.UInt8, 1, 1)
            || !kernel.CopySamples().AsSpan().SequenceEqual(samples))
            throw new InvalidOperationException("結構元素尺寸、型別或格點樣本不符。");
    }

    /// <summary>核對 OpenCV 5 布林矩陣的樣本格式及四種形態學輸出。</summary>
    internal static void VerifyBoolean()
    {
        byte[] samples = [0, 0, 1, 0, 0];
        using var image = NativeImage.FromSamples(samples, 5, 1, ImageDepth.Boolean, 1);
        if (image.Layout != new ImageSampleLayout(5, 1, 9, 1, 1)
            || !image.CopySamples().AsSpan().SequenceEqual(samples))
            throw new InvalidOperationException("布林來源的位元組、尺寸或深度不符。");
        using var kernel = NativeVision.CreateMorphologyKernel(MorphologyShape.Rectangle, new Size(3, 1));
        byte[] off = new byte[5];
        byte[][] expected = [off, [0, 1, 1, 1, 0], off, samples];
        for (int mode = 0; mode < expected.Length; mode++)
            Expect(image, NativeVision.MorphologyRaw(image, (MorphologyMode)mode, kernel), expected[mode]);
        Expect(image, NativeVision.ErodeRaw(image, kernel), off);
        Expect(image, NativeVision.DilateRaw(image), expected[(int)MorphologyMode.Dilate]);
        Expect<byte>(image, NativeVision.DilateRaw(image, kernel, borderValue: (1, 0, 0, 0)), [1, 1, 1, 1, 1]);
        using var channels = NativeImage.FromSamples([0, 1, 0, 1, 0, 0, 0, 0, 0], 3, 1, ImageDepth.Boolean, 3);
        Expect<byte>(channels, NativeVision.DilateRaw(channels, kernel), [1, 1, 0, 1, 1, 0, 1, 0, 0]);

        foreach (var mode in new[] { MorphologyMode.Gradient, MorphologyMode.TopHat, MorphologyMode.BlackHat, MorphologyMode.HitMiss })
            Reject(() => NativeVision.MorphologyRaw(image, mode, kernel));
        Reject(() => NativeImage.FromSamples([0, 255], 2, 1, ImageDepth.Boolean, 1));
        Reject(() => NativeImage.FromSamples([0, 1], 3, 1, ImageDepth.Boolean, 1));
    }

    /// <summary>以方向性的稀疏核心顯示各邊界延拓差異，並核對浮點及多通道結果。</summary>
    private static void VerifyBorders()
    {
        using var row = NativeImage.FromSamples([10, 40, 20], 3, 1, ImageDepth.UInt8, 1);
        using var sparse = NativeImage.FromSamples([7, 0, 0], 3, 1, ImageDepth.UInt8, 1);
        Point right = new(2, 0);
        Expect<byte>(row, NativeVision.MorphologyRaw(row, MorphologyMode.Erode, sparse, right), [255, 255, 10]);
        Expect<byte>(row, NativeVision.MorphologyRaw(row, MorphologyMode.Erode, sparse, right,
            borderValue: (5, 0, 0, 0)), [5, 5, 10]);
        Expect<byte>(row, NativeVision.MorphologyRaw(row, MorphologyMode.Erode, sparse, right,
            border: MorphologyBorder.Replicate), [10, 10, 10]);
        Expect<byte>(row, NativeVision.MorphologyRaw(row, MorphologyMode.Erode, sparse, right,
            border: MorphologyBorder.Reflect), [40, 10, 10]);
        Expect<byte>(row, NativeVision.MorphologyRaw(row, MorphologyMode.Erode, sparse, right,
            border: MorphologyBorder.Reflect101 | MorphologyBorder.Isolated), [20, 40, 10]);

        using var even = NativeImage.FromSamples([1, 1], 2, 1, ImageDepth.UInt8, 1);
        using var single = Create<float>([3.5f, 1.25f, 8.75f], 3, 1, ImageDepth.Float32);
        Expect<float>(single, NativeVision.MorphologyRaw(single, MorphologyMode.Erode, even, Point.Empty,
            borderValue: (-2, 0, 0, 0)), [1.25f, 1.25f, -2]);
        Reject(() => NativeVision.MorphologyRaw(single, MorphologyMode.Erode, even,
            borderValue: (double.NaN, 0, 0, 0)));
        using var wide = Create<double>([16.125, -5.0625], 2, 1, ImageDepth.Float64);
        Expect<double>(wide, NativeVision.MorphologyRaw(wide, MorphologyMode.Dilate, even, Point.Empty), [16.125, -5.0625]);
        using var signed = Create<short>([-1000, -20], 2, 1, ImageDepth.Int16);
        Expect<short>(signed, NativeVision.MorphologyRaw(signed, MorphologyMode.Erode, even, Point.Empty), [-1000, -20]);
        using var color = Create<ushort>([1000, 300, 2000, 4, 20, 2, 5000, 100], 2, 1, ImageDepth.UInt16, channels: 4);
        Expect<ushort>(color, NativeVision.MorphologyRaw(color, MorphologyMode.Erode, even, Point.Empty,
            borderValue: (19, 25, 31, 41)), [20, 2, 2000, 4, 19, 2, 31, 41]);
    }

    /// <summary>核對命中、拒絕相鄰亮點、零值不參與比對及二值輸入限制。</summary>
    private static void VerifyHitMiss()
    {
        byte[] isolated = [0, 255, 0, 0, 0];
        using var image = NativeImage.FromSamples(isolated, 5, 1, ImageDepth.UInt8, 1);
        using var pair = NativeImage.FromSamples([0, 255, 255, 0, 0], 5, 1, ImageDepth.UInt8, 1);
        using var signed8 = Create<sbyte>([-1, 1, -1], 3, 1, ImageDepth.Int8);
        using var signed32 = Create<int>([-1, 1, 0], 3, 1, ImageDepth.Int32);
        using var required = NativeImage.FromSamples([0, 1, 0], 3, 1, ImageDepth.UInt8, 1);
        using var noPattern = NativeImage.FromSamples([0, 0, 0], 3, 1, ImageDepth.UInt8, 1);
        Expect(image, NativeVision.MorphologyRaw(image, MorphologyMode.HitMiss, signed8), isolated);
        Expect<byte>(pair, NativeVision.MorphologyRaw(pair, MorphologyMode.HitMiss, signed8), [0, 0, 0, 0, 0]);
        Expect(pair, NativeVision.MorphologyRaw(pair, MorphologyMode.HitMiss, signed32), isolated);
        Expect<byte>(pair, NativeVision.MorphologyRaw(pair, MorphologyMode.HitMiss, required), [0, 255, 255, 0, 0]);
        Expect<byte>(pair, NativeVision.MorphologyRaw(pair, MorphologyMode.HitMiss, noPattern), [0, 255, 255, 0, 0]);

        using var gray = NativeImage.FromSamples([0, 1, 0, 255, 0], 5, 1, ImageDepth.UInt8, 1);
        using var invalid = Create<sbyte>([-2, 1, 0], 3, 1, ImageDepth.Int8);
        Reject(() => NativeVision.MorphologyRaw(gray, MorphologyMode.HitMiss, signed8));
        Reject(() => NativeVision.MorphologyRaw(image, MorphologyMode.HitMiss, invalid));
        Reject(() => NativeVision.MorphologyRaw(image, MorphologyMode.Erode, signed8));
    }

    /// <summary>將測試樣本以原生小端序交給正式矩陣建構入口。</summary>
    private static NativeImage Create<T>(T[] samples, int width, int height, ImageDepth depth, int channels = 1) where T : unmanaged =>
        NativeImage.FromSamples(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray(), width, height, depth, channels);

    /// <summary>逐位元組比對結果並釋放其原生資源。</summary>
    private static void Expect<T>(NativeImage input, NativeImage result, T[] samples) where T : unmanaged
    {
        using (result)
        {
            byte[] actual = result.CopySamples();
            if (input.Layout != result.Layout || input.IsRgb != result.IsRgb
                || !actual.AsSpan().SequenceEqual(MemoryMarshal.AsBytes(samples.AsSpan())))
                throw new InvalidOperationException($"形態學輸出型別或樣本不符，實際樣本位元組 {Convert.ToHexString(actual)}。");
        }
    }

    /// <summary>確認錯誤輸入會由成品橋接拒絕。</summary>
    private static void Reject(Func<NativeImage> operation)
    {
        try { using var output = operation(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("不合法的原始形態學輸入被接受。");
    }
}
