namespace VisionWorkbench;

internal static class PackedColorVerification
{
    /// <summary>驗證兩種打包格式的像素位元、量化、色序、透明度及拒絕條件。</summary>
    internal static void Run()
    {
        VerifyPack(PackedColorFormat.Bgr565, [0x23, 0xd4, 0x23, 0xd4],
            [0x23, 0xd4, 0x23, 0xd4], [0x30, 0x84]);
        VerifyPack(PackedColorFormat.Bgr555, [0x03, 0xea, 0x03, 0x6a],
            [0x03, 0x6a, 0x03, 0x6a], [0x10, 0x42]);
        VerifyUnpack(PackedColorFormat.Bgr565, [0x23, 0xd4, 0, 0, 255, 255, 0x23, 0xd4],
            green: 132, gray: 142, whiteGreen: 252, whiteGray: 250, blackAlpha: 255, lastAlpha: 255);
        VerifyUnpack(PackedColorFormat.Bgr555, [0x03, 0xea, 0, 0, 255, 255, 0x03, 0x6a],
            green: 128, gray: 140, whiteGreen: 248, whiteGray: 248, blackAlpha: 0, lastAlpha: 0);

        using var packed = NativeImage.FromSamples([0, 0], 1, 1, ImageDepth.UInt8, 2);
        using var deep = NativeImage.FromSamples([0, 0], 1, 1, ImageDepth.UInt16, 1);
        using var widePacked = NativeImage.FromSamples([0, 0, 0, 0], 1, 1, ImageDepth.UInt16, 2);
        Reject(() => NativeVision.PackColor(packed, PackedColorFormat.Bgr565).Dispose());
        Reject(() => NativeVision.PackColor(deep, PackedColorFormat.Bgr555).Dispose());
        Reject(() => NativeVision.UnpackColor(deep, PackedColorFormat.Bgr565, ImageColorLayout.Gray).Dispose());
        Reject(() => NativeVision.UnpackColor(widePacked, PackedColorFormat.Bgr555, ImageColorLayout.Bgr).Dispose());
        Reject(() => NativeVision.UnpackColor(packed, (PackedColorFormat)4, ImageColorLayout.Bgr).Dispose());
        Reject(() => NativeVision.UnpackColor(packed, PackedColorFormat.Bgr555, (ImageColorLayout)9).Dispose());
        Reject(() => packed.ToBitmap().Dispose());
        Reject(() => NativeVision.EncodePng(packed));
    }

    /// <summary>比對兩種紅藍順序、灰階及有無 alpha 的打包位元。</summary>
    private static void VerifyPack(PackedColorFormat format, byte[] withAlpha, byte[] withoutAlpha, byte[] grayBytes)
    {
        byte[] pixels = [31, 135, 213, 1, 31, 135, 213, 0];
        using var source = NativeImage.FromSamples(pixels, 2, 1, ImageDepth.UInt8, 4);
        foreach (var (layout, expected) in new (ImageColorLayout, byte[])[]
        {
            (ImageColorLayout.Bgr, withoutAlpha), (ImageColorLayout.Rgb, withoutAlpha),
            (ImageColorLayout.Bgra, withAlpha), (ImageColorLayout.Rgba, withAlpha)
        })
        {
            using var colors = NativeVision.ConvertColor(source, layout);
            using var packed = NativeVision.PackColor(colors, format);
            Require(packed, new ImageSampleLayout(2, 1, 0, 2, 1), expected, rgb: false);
        }
        Require(source, new ImageSampleLayout(2, 1, 0, 4, 1), pixels, rgb: false);
        using var gray = NativeImage.FromSamples([135], 1, 1, ImageDepth.UInt8, 1);
        using var packedGray = NativeVision.PackColor(gray, format);
        Require(packedGray, new ImageSampleLayout(1, 1, 0, 2, 1), grayBytes, rgb: false);
    }

    /// <summary>用已知打包位元組獨立驗證展開，包含黑白端點及 1 位元 alpha。</summary>
    private static void VerifyUnpack(PackedColorFormat format, byte[] bytes, byte green, byte gray,
        byte whiteGreen, byte whiteGray, byte blackAlpha, byte lastAlpha)
    {
        using var packed = NativeImage.FromSamples(bytes, 2, 2, ImageDepth.UInt8, 2);
        using var grayImage = NativeVision.UnpackColor(packed, format, ImageColorLayout.Gray);
        Require(grayImage, new ImageSampleLayout(2, 2, 0, 1, 1), [gray, 0, whiteGray, gray], rgb: false);

        using var bgr = NativeVision.UnpackColor(packed, format, ImageColorLayout.Bgr);
        Require(bgr, new ImageSampleLayout(2, 2, 0, 3, 1), [24, green, 208, 0, 0, 0, 248, whiteGreen, 248, 24, green, 208], rgb: false);
        using var rgb = NativeVision.UnpackColor(packed, format, ImageColorLayout.Rgb);
        Require(rgb, bgr.Layout, [208, green, 24, 0, 0, 0, 248, whiteGreen, 248, 208, green, 24], rgb: true);

        using var bgra = NativeVision.UnpackColor(packed, format, ImageColorLayout.Bgra);
        byte[] bgraBytes = [24, green, 208, 255, 0, 0, 0, blackAlpha, 248, whiteGreen, 248, 255, 24, green, 208, lastAlpha];
        Require(bgra, new ImageSampleLayout(2, 2, 0, 4, 1), bgraBytes, rgb: false);
        using var rgba = NativeVision.UnpackColor(packed, format, ImageColorLayout.Rgba);
        Require(rgba, bgra.Layout,
            [208, green, 24, 255, 0, 0, 0, blackAlpha, 248, whiteGreen, 248, 255, 208, green, 24, lastAlpha], rgb: true);

        using var reread = NativeVision.DecodeRaw(NativeVision.EncodePng(bgra), ImageReadMode.Unchanged);
        Require(reread, bgra.Layout, bgraBytes, rgb: false);
        Require(packed, new ImageSampleLayout(2, 2, 0, 2, 1), bytes, rgb: false);
    }

    /// <summary>核對轉換後矩陣的型別、通道排列與全部樣本。</summary>
    private static void Require(NativeImage image, ImageSampleLayout layout, byte[] expected, bool rgb)
    {
        var actual = image.CopySamples();
        if (image.Layout != layout || image.IsRgb != rgb || !actual.SequenceEqual(expected))
            throw new InvalidOperationException($"打包色彩樣本不符。預期 {Convert.ToHexString(expected)}，實際 {Convert.ToHexString(actual)}。");
    }

    /// <summary>確認受控入口拒絕不支援的來源、格式及目的。</summary>
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return; }
        throw new InvalidOperationException("無效的打包色彩輸入未被拒絕。");
    }
}
