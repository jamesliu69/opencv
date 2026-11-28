using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]

namespace VisionWorkbench;

/// <summary>固定對應 Python 影像處理選單的原生操作編號。</summary>
internal enum ImageOperation
{
    Crop = 0, Resize = 1, RotateRight = 2, RotateLeft = 3, Rotate180 = 4,
    FlipHorizontal = 5, FlipVertical = 6, Grayscale = 7, Invert = 8,
    Adjust = 9, Gamma = 10, Gaussian = 11, Median = 12, Canny = 13,
    Threshold = 14, Otsu = 15, Adaptive = 16, Erode = 17, Dilate = 18,
    Open = 19, Close = 20
}

/// <summary>持有獨立的 cv::Mat，並讓 P/Invoke 在呼叫期間保留其生命週期。</summary>
internal sealed class NativeImage : SafeHandle
{
    /// <summary>接管由橋接 DLL 配置的 cv::Mat；呼叫端不得再次釋放同一指標。</summary>
    private NativeImage(IntPtr pointer) : base(IntPtr.Zero, true) => SetHandle(pointer);

    /// <summary>指出此控點尚未持有原生影像。</summary>
    public override bool IsInvalid => handle == IntPtr.Zero;

    /// <summary>接管成功呼叫回傳的影像指標，供其他功能共用相同釋放方式。</summary>
    internal static NativeImage Adopt(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero)
            throw new InvalidOperationException("原生影像處理未回傳影像。");
        return new NativeImage(pointer);
    }

    /// <summary>將 Bitmap 正規化為 BGR 並複製像素，原生端不保留 GDI 記憶體。</summary>
    internal static NativeImage FromBitmap(Bitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var normalized = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(normalized))
        {
            graphics.Clear(Color.White);
            graphics.DrawImageUnscaled(source, 0, 0);
        }
        var data = normalized.LockBits(new Rectangle(0, 0, normalized.Width, normalized.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            NativeVision.Check(NativeVision.ImageFromBgr(data.Scan0, normalized.Width,
                normalized.Height, data.Stride, out var pointer));
            return Adopt(pointer);
        }
        finally
        {
            normalized.UnlockBits(data);
        }
    }

    /// <summary>複製原生影像為可由表單持有的 24 位元 Bitmap，灰階會轉為 BGR。</summary>
    internal Bitmap ToBitmap()
    {
        NativeVision.Check(NativeVision.ImageInfo(this, out var width, out var height));
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        try
        {
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                NativeVision.Check(NativeVision.ImageCopyBgr(this, data.Scan0, data.Stride));
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>由 SafeHandle 在 Dispose 或回收時釋放原生 cv::Mat。</summary>
    protected override bool ReleaseHandle()
    {
        NativeVision.ReleaseImage(handle);
        return true;
    }
}

/// <summary>將表單影像轉交自建 OpenCV DLL，並在原呼叫執行緒擷取錯誤。</summary>
internal static class NativeVision
{
    /// <summary>與部署在執行檔旁的自建原生程式庫名稱保持一致。</summary>
    internal const string Library = "WorkbenchVision";

    /// <summary>立即取得本執行緒的 UTF-8 錯誤；成功時不呼叫其他原生 API。</summary>
    internal static void Check(int code)
    {
        if (code != 0)
            throw new InvalidOperationException(Marshal.PtrToStringUTF8(LastError())
                ?? "原生影像處理失敗。");
    }

    /// <summary>套用一項處理並回傳獨立 Bitmap，輸入影像及其擁有權不會轉移。</summary>
    internal static Bitmap Process(Bitmap source, int operation,
        double a = 0, double b = 0, double c = 0, double d = 0)
    {
        using var input = NativeImage.FromBitmap(source);
        Check(ProcessImage(input, operation, a, b, c, d, out var pointer));
        using var output = NativeImage.Adopt(pointer);
        return output.ToBitmap();
    }

    /// <summary>從檔案位元組以 OpenCV 解碼，沿用 Python 版的 BGR 色彩和方向規則。</summary>
    internal static Bitmap Decode(byte[] bytes)
    {
        Check(DecodeImage(bytes, bytes.Length, out var pointer));
        using var image = NativeImage.Adopt(pointer);
        return image.ToBitmap();
    }

    /// <summary>以 OpenCV 回傳 PNG 或 JPEG 位元組，將原生向量的生命週期限於複製期間。</summary>
    internal static byte[] Encode(Bitmap source, bool jpeg, int level, bool progressive)
    {
        using var input = NativeImage.FromBitmap(source);
        Check(EncodeImage(input, jpeg ? 1 : 0, level, progressive ? 1 : 0, out var owner, out var bytes, out int length));
        try
        {
            var result = new byte[length];
            Marshal.Copy(bytes, result, 0, length);
            return result;
        }
        finally
        {
            ReleaseEncoded(owner);
        }
    }

    /// <summary>讀取同一執行緒最近一次失敗的 UTF-8 訊息，指標由 DLL 持有。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_last_error")]
    private static extern IntPtr LastError();

    /// <summary>由 BGR 像素與有號列距複製新的原生影像。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_from_bgr")]
    internal static extern int ImageFromBgr(IntPtr pixels, int width, int height, int stride,
        out IntPtr image);

    /// <summary>讀取影像尺寸，SafeHandle 保證原生呼叫期間不會釋放影像。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_info")]
    internal static extern int ImageInfo(NativeImage image, out int width, out int height);

    /// <summary>將原生影像複製到呼叫端提供的 BGR 像素區。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_copy_bgr")]
    internal static extern int ImageCopyBgr(NativeImage image, IntPtr pixels, int stride);

    /// <summary>釋放 DLL 配置的 cv::Mat；空指標亦可安全釋放。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_release")]
    internal static extern void ReleaseImage(IntPtr image);

    /// <summary>以固定編號及最多四個參數執行處理，成功時交出新影像指標。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_process")]
    private static extern int ProcessImage(NativeImage image, int operation,
        double a, double b, double c, double d, out IntPtr output);

    /// <summary>將受控制的檔案位元組傳給 OpenCV 圖檔解碼器。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_decode")]
    private static extern int DecodeImage([In] byte[] bytes, int length, out IntPtr output);

    /// <summary>取得編碼向量及其連續位元組，直到釋放擁有者前皆有效。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_encode")]
    private static extern int EncodeImage(NativeImage image, int jpeg, int level, int progressive,
        out IntPtr owner, out IntPtr bytes, out int length);

    /// <summary>由配置向量的原生 DLL 釋放編碼記憶體。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_encoded_release")]
    private static extern void ReleaseEncoded(IntPtr owner);
}
