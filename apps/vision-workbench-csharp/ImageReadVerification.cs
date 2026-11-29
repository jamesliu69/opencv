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

    /// <summary>兩個獨立產生的 16 位元 RGBA 像素，第二個像素透明但仍含色彩。</summary>
    private const string Rgba16 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABEAYAAACksqPJAAAAGUlEQVR4nGNgYGRhOFH9b+f//0ImDEwMDAAv1QVGCfgm/wAAAABJRU5ErkJggg==";

    /// <summary>原生矩陣建立及讀回須保留所有公開深度的位元，包含半精度浮點特殊值。</summary>
    internal static void VerifySampleDepths()
    {
        (ImageDepth Depth, int SampleBytes)[] types =
        [
            (ImageDepth.UInt8, 1), (ImageDepth.Int8, 1), (ImageDepth.UInt16, 2), (ImageDepth.Int16, 2),
            (ImageDepth.Int32, 4), (ImageDepth.Float32, 4), (ImageDepth.Float64, 8), (ImageDepth.Float16, 2),
            (ImageDepth.BFloat16, 2), (ImageDepth.Boolean, 1), (ImageDepth.UInt64, 8), (ImageDepth.Int64, 8),
            (ImageDepth.UInt32, 4), (ImageDepth.Float8E4M3Fn, 1), (ImageDepth.Float8E4M3Fnuz, 1)
        ];
        for (int code = 0; code < types.Length; code++)
        {
            var (depth, sampleBytes) = types[code];
            byte[] expected = new byte[18 * sampleBytes];
            for (int index = 0; index < expected.Length; index++)
                expected[index] = depth == ImageDepth.Boolean ? (byte)(index % 2) : unchecked((byte)(index * 61 + code));
            if (depth is ImageDepth.Float16 or ImageDepth.BFloat16)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(expected, 0x8000);
                BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(2), depth == ImageDepth.Float16 ? (ushort)0x7E01 : (ushort)0x7FC1);
            }
            byte[] input = (byte[])expected.Clone();
            using var image = NativeImage.FromSamples(input, 3, 2, depth, 3);
            Require(image.Layout == new ImageSampleLayout(3, 2, code, 3, sampleBytes),
                $"深度 {depth} 的尺寸、通道、代碼或樣本長度不符。");
            Array.Clear(input);
            Require(image.CopySamples().AsSpan().SequenceEqual(expected), $"深度 {depth} 的交錯樣本位元不符。");
        }
        byte[] channels = Enumerable.Range(0, 128).Select(value => (byte)(255 - value)).ToArray();
        using var wide = NativeImage.FromSamples(channels, 1, 1, ImageDepth.Float8E4M3Fnuz, 128);
        Require(wide.Layout.Channels == 128 && wide.CopySamples().AsSpan().SequenceEqual(channels),
            "原生矩陣的最大通道數或通道樣本不符。");
        Reject(() => NativeImage.FromSamples([0], 1, 1, (ImageDepth)15, 1).Dispose(), "保留的深度代碼被接受。");
        Reject(() => NativeImage.FromSamples(new byte[129], 1, 1, ImageDepth.UInt8, 129).Dispose(), "超出最大通道數。");
        Reject(() => NativeImage.FromSamples(new byte[15], 2, 1, ImageDepth.UInt64, 1).Dispose(), "樣本缺少一個位元組。");
        Reject(() => NativeImage.FromSamples(new byte[17], 2, 1, ImageDepth.UInt64, 1).Dispose(), "樣本多出一個位元組。");
    }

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

    /// <summary>往返六種原生 PNG 型別，並驗證從檔案匯出時的來源與失敗保護。</summary>
    internal static void RunOriginalPng(string fixtures)
    {
        byte[] gray = Convert.FromBase64String(Gray16);
        byte[] rgba = Convert.FromBase64String(Rgba8);
        byte[] rgba16 = Convert.FromBase64String(Rgba16);
        foreach (var (input, mode, depth, channels) in new[]
        {
            (gray, ImageReadMode.Grayscale, 0, 1),
            (rgba, ImageReadMode.Bgr, 0, 3),
            (rgba, ImageReadMode.Unchanged, 0, 4),
            (gray, ImageReadMode.Unchanged, 2, 1),
            (gray, ImageReadMode.PreserveDepth | ImageReadMode.Bgr, 2, 3),
            (rgba16, ImageReadMode.Unchanged, 2, 4)
        })
        {
            using var original = NativeVision.DecodeRaw(input, mode);
            Require(original.Layout.Depth == depth && original.Layout.Channels == channels, "原始 PNG 測試型別不符。");
            var samples = original.CopySamples();
            if (channels == 4 && depth == 2)
                Require(samples.AsSpan().SequenceEqual(Convert.FromHexString("7BC800040100B9FE02003412FFFF0000")), "16 位元 BGRA 測試樣本不符。");
            foreach (int level in new[] { 0, 9 })
            {
                var encoded = NativeVision.Encode(original, jpeg: false, level, progressive: false);
                using var restored = NativeVision.DecodeRaw(encoded, ImageReadMode.Unchanged);
                Require(restored.Layout == original.Layout && restored.CopySamples().AsSpan().SequenceEqual(samples),
                    $"PNG 往返改變型別或樣本：深度 {depth}、通道 {channels}、壓縮 {level}。");
            }
        }

        using var rgb = NativeVision.DecodeRaw(rgba, ImageReadMode.Rgb);
        Reject(() => NativeVision.Encode(rgb, jpeg: false, level: 9, progressive: false), "PNG 編碼不得將 RGB 當成 BGR。");
        using var bgra = NativeVision.DecodeRaw(rgba, ImageReadMode.Unchanged);
        Reject(() => NativeVision.Encode(bgra, jpeg: true, level: 90, progressive: false), "JPEG 編碼應拒絕會捨棄 alpha 的輸入。");
        byte[] hdr = [.. "#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 2\n"u8, 128, 64, 32, 129, 0, 0, 0, 0];
        using var floating = NativeVision.DecodeRaw(hdr, ImageReadMode.Unchanged);
        Require(floating.Layout.Depth == 5, "HDR 測試資料應解碼成 32F。");
        Reject(() => NativeVision.Encode(floating, jpeg: false, level: 9, progressive: false), "PNG 編碼應拒絕會失去精度的浮點輸入。");

        var inputPath = Path.Combine(fixtures, "來源 16 位元.png");
        var outputPath = Path.Combine(fixtures, "來源另存.png");
        File.WriteAllBytes(inputPath, rgba16);
        var options = new PngEncodingOptions(9);
        ImageFiles.SaveOriginalPng(inputPath, outputPath, options);
        byte[] saved = File.ReadAllBytes(outputPath);
        using var fileResult = NativeVision.DecodeRaw(saved, ImageReadMode.Unchanged);
        Require(fileResult.Layout == new ImageSampleLayout(2, 1, 2, 4, 2)
            && fileResult.CopySamples().AsSpan().SequenceEqual(Convert.FromHexString("7BC800040100B9FE02003412FFFF0000")),
            "Unicode 路徑的原始樣本 PNG 輸出內容不符。");
        foreach (string protectedPath in new[] { inputPath, outputPath })
        {
            try
            {
                ImageFiles.SaveOriginalPng(inputPath, protectedPath, options, outputPath);
                throw new InvalidOperationException("原始 PNG 匯出應保護來源與已開啟的文件。");
            }
            catch (IOException exception) when (exception.Message == "請選擇其他輸出路徑，以免覆寫來源。") { }
        }
        var damaged = Path.Combine(fixtures, "損壞來源.png");
        File.WriteAllBytes(damaged, [1, 2, 3]);
        Reject(() => ImageFiles.SaveOriginalPng(damaged, outputPath, options), "損壞的來源不能取代已存在的輸出。");
        Require(File.ReadAllBytes(inputPath).AsSpan().SequenceEqual(rgba16)
            && File.ReadAllBytes(outputPath).AsSpan().SequenceEqual(saved)
            && !Directory.EnumerateFiles(fixtures, ".workbench-*.tmp").Any(),
            "拒絕覆寫或編碼失敗後必須保留檔案並清理暫存。");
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
