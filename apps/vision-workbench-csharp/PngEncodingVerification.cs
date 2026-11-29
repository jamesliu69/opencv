using System.Buffers.Binary;
using System.IO.Compression;

namespace VisionWorkbench;

/// <summary>從 PNG 標頭和 zlib 資料驗證進階選項，並從 OpenCV 讀回像素。</summary>
internal static class PngEncodingVerification
{
    /// <summary>獨立生成的 33 × 16 灰階 PNG，含奇數寬度的黑白圖樣。</summary>
    private const string BlackAndWhite = "iVBORw0KGgoAAAANSUhEUgAAACEAAAAQCAAAAAC9qUm7AAAAIUlEQVR4nGP4/58BBPBQBBUwUK4AYhEhm+igYNS3DCgUANH8lmruj4+gAAAAAElFTkSuQmCC";

    /// <summary>以實際編碼流驗證五種策略、七種濾波值與緩衝區及黑白限制。</summary>
    internal static void Run()
    {
        byte[] fixture = Convert.FromBase64String(BlackAndWhite);
        using var input = NativeVision.DecodeRaw(fixture, ImageReadMode.Unchanged);
        byte[] expected = new byte[33 * 16];
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 33; x++)
                expected[y * 33 + x] = (x + y) % 7 < 2 ? (byte)255 : (byte)0;
        Require(input.CopySamples().AsSpan().SequenceEqual(expected), "黑白測試圖樣不符。");

        RoundTrip(input, NativeVision.EncodePng(input));
        Require(NativeVision.EncodePng(input, new(9)).AsSpan()
            .SequenceEqual(NativeVision.Encode(input, jpeg: false, level: 9, progressive: false)),
            "新入口的壓縮級別須相容於既有 PNG 編碼。");
        foreach (var filter in Enum.GetValues<PngFilter>())
        {
            byte[] encoded = NativeVision.EncodePng(input, new(9, Filter: filter));
            var (compressed, _) = ReadIdat(encoded);
            using var zlib = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
            byte[] row = new byte[34];
            for (int y = 0; y < 16; y++)
            {
                zlib.ReadExactly(row);
                Require(row[0] <= 4 && ((int)filter & (8 << row[0])) != 0, $"PNG 設定 {filter} 卻出現列濾波 {row[0]}。");
            }
            Require(zlib.ReadByte() == -1, "PNG 解壓列長度不符。");
            RoundTrip(input, encoded);
        }

        byte[] oneBit = NativeVision.EncodePng(input, new(9, Bilevel: true));
        Require(oneBit[24] == 1 && oneBit[25] == 0, "黑白模式輸出須為 1 位元灰階 PNG。");
        RoundTrip(input, oneBit);
        byte[] smallBuffer = NativeVision.EncodePng(input, new(9, ZlibBufferSize: 6));
        var (_, shortChunks) = ReadIdat(smallBuffer);
        Require(shortChunks.Length > 1 && shortChunks.Max() == 6, "PNG 未依 6 位元組限制分割 IDAT。");
        RoundTrip(input, smallBuffer);

        using var larger = new Bitmap(129, 129);
        byte[] largerBytes = NativeVision.Encode(larger, jpeg: false, level: 0, progressive: false);
        using var largerGray = NativeVision.DecodeRaw(largerBytes, ImageReadMode.Grayscale);
        byte[] defaultBuffer = NativeVision.EncodePng(largerGray, new(0));
        byte[] maximumBuffer = NativeVision.EncodePng(largerGray, new(0, ZlibBufferSize: 1048576));
        Require(ReadIdat(defaultBuffer).Lengths.Length > 1
            && ReadIdat(maximumBuffer).Lengths is [> 8192], "PNG 緩衝 1 MiB 須能合併超過預設 8 KiB 的 IDAT。");
        RoundTrip(largerGray, maximumBuffer);

        var strategies = Enum.GetValues<PngStrategy>().ToDictionary(strategy => strategy,
            strategy => NativeVision.EncodePng(input, new(9, strategy)));
        foreach (var encoded in strategies.Values)
            RoundTrip(input, encoded);
        Require(!strategies[PngStrategy.Default].AsSpan().SequenceEqual(strategies[PngStrategy.Filtered])
            && !strategies[PngStrategy.HuffmanOnly].AsSpan().SequenceEqual(strategies[PngStrategy.Rle]),
            "顯式策略須在壓縮級別之後生效。");

        using var ramp = new Bitmap(90, 60);
        for (int y = 0; y < ramp.Height; y++)
            for (int x = 0; x < ramp.Width; x++)
            {
                int value = (x * y + x + 3 * y) % 13;
                ramp.SetPixel(x, y, Color.FromArgb(value, value, value));
            }
        byte[] rampBytes = NativeVision.Encode(ramp, jpeg: false, level: 0, progressive: false);
        using var shades = NativeVision.DecodeRaw(rampBytes, ImageReadMode.Grayscale);
        byte[] dynamic = NativeVision.EncodePng(shades, new(9, PngStrategy.Default, PngFilter.None));
        byte[] fixedCodes = NativeVision.EncodePng(shades, new(9, PngStrategy.Fixed, PngFilter.None));
        Require(((ReadIdat(dynamic).Bytes[2] >> 1) & 3) == 2
            && ((ReadIdat(fixedCodes).Bytes[2] >> 1) & 3) == 1, "Fixed 策略未改用固定 Huffman 碼。");
        RoundTrip(shades, fixedCodes);
        using var color = NativeVision.DecodeRaw(fixture, ImageReadMode.Bgr);
        Reject(shades, new(Bilevel: true));
        Reject(color, new(Bilevel: true));
        foreach (PngEncodingOptions invalid in new PngEncodingOptions[]
        {
            new(-1), new(10), new(Strategy: (PngStrategy)5), new(Filter: (PngFilter)48),
            new(ZlibBufferSize: 5), new(ZlibBufferSize: 1048577)
        })
            Reject(input, invalid);
    }

    /// <summary>讀取逐塊 IDAT 長度及相連的 zlib 位元組，供獨立驗證編碼格式。</summary>
    private static (byte[] Bytes, int[] Lengths) ReadIdat(byte[] png)
    {
        using var idat = new MemoryStream();
        var lengths = new List<int>();
        for (int offset = 8; offset < png.Length;)
        {
            Require(png.Length - offset >= 12, "PNG 區塊標頭不完整。");
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            Require(length >= 0 && length <= png.Length - offset - 12, "PNG 區塊長度超出檔案。");
            if (png.AsSpan(offset + 4, 4).SequenceEqual("IDAT"u8))
            {
                idat.Write(png.AsSpan(offset + 8, length));
                lengths.Add(length);
            }
            offset = checked(offset + 12 + length);
        }
        return (idat.ToArray(), lengths.ToArray());
    }

    /// <summary>確認重編碼保持矩陣型別與原樣本。</summary>
    private static void RoundTrip(NativeImage original, byte[] png)
    {
        using var restored = NativeVision.DecodeRaw(png, ImageReadMode.Unchanged);
        Require(restored.Layout == original.Layout && restored.CopySamples().AsSpan().SequenceEqual(original.CopySamples()),
            "PNG 重編碼改變原始型別或樣本。");
    }

    /// <summary>確認無效參數或資料會在編碼邊界被拒絕。</summary>
    private static void Reject(NativeImage input, PngEncodingOptions options)
    {
        try { _ = NativeVision.EncodePng(input, options); }
        catch (ArgumentOutOfRangeException) { return; }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException($"無效的 PNG 選項或輸入被接受：{options}。");
    }

    /// <summary>把未符合的編碼行為寫入成品測試報告。</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
