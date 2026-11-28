using System.Buffers.Binary;
using System.Drawing.Imaging;

namespace VisionWorkbench;

/// <summary>以獨立產生的 PNG 樣本驗證讀取深度、色序與縮減旗標。</summary>
internal static class ImageReadVerification
{
    /// <summary>8 × 8 灰階 PNG 的 16 位元樣本由列與欄推算，首尾另設為 1 和 65535。</summary>
    private const string Gray16 = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAIEAAAAACx9D0UAAAAhUlEQVR4nAXBEXRCAQAAwOu9IAiCIAiCIAiCIAiCIAiCIAiCIAiCIAiCIAiCIAiCIAiCIAgGg8EgCIIgCIIgCLLfHaGwiKiYuIQkKWkZWTl5BUVKyiqqauoamrS0dXT19A0MGRmbmJqZW1iysraxtbN3cOTHrz//Ts4urtzcPTy9vH0EwRebniCEUYVBngAAAABJRU5ErkJggg==";

    /// <summary>兩個 RGBA 像素分別存有不透明度 40 和 0，保留透明像素的色彩樣本。</summary>
    private const string Rgba8 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAAEUlEQVR4nGPgEpHT+LUggAEACMkCTzNS6ogAAAAASUVORK5CYII=";

    /// <summary>透過原生讀取入口檢查複製出的所有樣本及常見旗標、EXIF 和無效輸入。</summary>
    internal static void Run()
    {
        byte[] gray = Convert.FromBase64String(Gray16);
        byte[] rgba = Convert.FromBase64String(Rgba8);
        using (var image = NativeVision.DecodeRaw(gray, ImageReadMode.Unchanged))
        {
            Require(image.Layout == new ImageSampleLayout(8, 8, 2, 1, 2), "原始灰階影像應為 16UC1。");
            var samples = image.CopySamples();
            Require(samples.Length == 128, "16 位元樣本緩衝區應緊密排列。");
            for (int value = 0; value < 64; value++)
            {
                int expected = value == 0 ? 1 : value == 63 ? 65535 : value / 8 * 8192 + value % 8 * 1024;
                Require(BinaryPrimitives.ReadUInt16LittleEndian(samples.AsSpan(value * 2)) == expected,
                    "16 位元樣本未保留。");
            }
            Reject(() => image.ToBitmap().Dispose(), "8 位元 Bitmap 舊入口不應默默轉換 16 位元資料。");
            byte[] small = [42, 41];
            Reject(() => NativeVision.CopySamples(image, small), "原生端應拒絕容量不足的樣本陣列。");
            Require(small[0] == 42 && small[1] == 41, "容量驗證應在寫入任何樣本之前完成。");
        }

        using (var image = NativeVision.DecodeRaw(rgba, ImageReadMode.Unchanged))
            Require(image.Layout == new ImageSampleLayout(2, 1, 0, 4, 1)
                && image.CopySamples().AsSpan().SequenceEqual(new byte[] { 30, 20, 10, 40, 80, 160, 250, 0 }),
                "原始 BGRA 已失去色彩或 alpha。");
        using (var image = NativeVision.DecodeRaw(rgba, ImageReadMode.Bgr))
            Require(image.Layout == new ImageSampleLayout(2, 1, 0, 3, 1)
                && image.CopySamples().AsSpan().SequenceEqual(new byte[] { 30, 20, 10, 80, 160, 250 }), "BGR 色序不符。");
        using (var image = NativeVision.DecodeRaw(rgba, ImageReadMode.Rgb))
        {
            Require(image.Layout == new ImageSampleLayout(2, 1, 0, 3, 1)
                && image.CopySamples().AsSpan().SequenceEqual(new byte[] { 10, 20, 30, 250, 160, 80 }), "RGB 色序不符。");
            Reject(() => image.ToBitmap().Dispose(), "RGB 原始樣本不應被當成 BGR 顯示。");
        }
        using (var image = NativeVision.DecodeRaw(gray, ImageReadMode.PreserveDepth | ImageReadMode.Bgr))
            Require(image.Layout == new ImageSampleLayout(8, 8, 2, 3, 2)
                && image.CopySamples().AsSpan(0, 6).SequenceEqual(new byte[] { 1, 0, 1, 0, 1, 0 }),
                "保留深度仍應依選取模式轉為三通道。");
        using (var image = NativeVision.DecodeRaw(gray, ImageReadMode.Grayscale))
            Require(image.Layout == new ImageSampleLayout(8, 8, 0, 1, 1)
                && image.CopySamples()[^1] == 255, "不保留深度時應回到 8 位元灰階。");
        using (var image = NativeVision.DecodeRaw(rgba, ImageReadMode.AnyColor))
            Require(image.Layout.Channels == 3, "AnyColor 應依 PNG 決定色彩。");
        using (var image = NativeVision.DecodeRaw(rgba, ImageReadMode.AnyColor | ImageReadMode.PreserveDepth | ImageReadMode.Bgr))
            Require(image.Layout.Channels == 4 && image.CopySamples()[3] == 40,
                "BGR、AnyColor 和 PreserveDepth 同時指定時應依 OpenCV 保留來源型別。");
        foreach (var (flag, width) in new[] { (ImageReadMode.ReducedHalf, 4), (ImageReadMode.ReducedQuarter, 2), (ImageReadMode.ReducedEighth, 1) })
        {
            using var reducedGray = NativeVision.DecodeRaw(gray, flag);
            using var reducedColor = NativeVision.DecodeRaw(gray, flag | ImageReadMode.Bgr);
            Require(reducedGray.Layout == new ImageSampleLayout(width, width, 0, 1, 1)
                && reducedColor.Layout == new ImageSampleLayout(width, width, 0, 3, 1), "縮減旗標的尺寸或通道不符。");
        }

        using var unrotated = new Bitmap(8, 4, PixelFormat.Format24bppRgb);
        byte[] jpeg = NativeVision.Encode(unrotated, jpeg: true, level: 95, progressive: false);
        // APP1 的 EXIF Orientation 為 6，表示顯示時須順時針旋轉 90°。
        byte[] exif = Convert.FromHexString("FFE1002245786966000049492A0008000000010012010300010000000600000000000000");
        byte[] oriented = [jpeg[0], jpeg[1], .. exif, .. jpeg.AsSpan(2)];
        using var rotated = NativeVision.DecodeRaw(oriented, ImageReadMode.Bgr);
        using var ignored = NativeVision.DecodeRaw(oriented, ImageReadMode.Bgr | ImageReadMode.IgnoreOrientation);
        Require(rotated.Layout.Width == 4 && rotated.Layout.Height == 8
            && ignored.Layout.Width == 8 && ignored.Layout.Height == 4, "EXIF 方向旗標未依設定生效。");

        Reject(() => NativeVision.DecodeRaw(rgba, ImageReadMode.Bgr | ImageReadMode.Rgb).Dispose(), "不能同時選 BGR 與 RGB。");
        Reject(() => NativeVision.DecodeRaw(gray, ImageReadMode.ReducedHalf | ImageReadMode.ReducedQuarter).Dispose(), "不能同時選兩種縮減倍率。");
        Reject(() => NativeVision.DecodeRaw(gray, (ImageReadMode)8).Dispose(), "現行編譯設定未提供 GDAL 讀取。");
        Reject(() => NativeVision.DecodeRaw([1, 2, 3], ImageReadMode.Unchanged).Dispose(), "損壞資料須回報解碼失敗。");
    }

    /// <summary>確認橋接回報無效模式或資料，並釋放意外成功的物件。</summary>
    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException(message);
    }

    /// <summary>讓自測報告指明未符合的可觀察行為。</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
