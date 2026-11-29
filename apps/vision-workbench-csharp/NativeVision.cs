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
    Open = 19, Close = 20, Triangle = 24, ResizeWithInterpolation = 25, ResizeByRatio = 26
}

/// <summary>對應現有離線建置可使用的 OpenCV ImreadModes。</summary>
[Flags]
internal enum ImageReadMode
{
    Unchanged = -1, Grayscale = 0, Bgr = 1, PreserveDepth = 2, AnyColor = 4,
    ReducedHalf = 16, ReducedQuarter = 32, ReducedEighth = 64, IgnoreOrientation = 128, Rgb = 256
}

/// <summary>對應 libpng 可接受的 OpenCV 壓縮策略。</summary>
internal enum PngStrategy { Default, Filtered, HuffmanOnly, Rle, Fixed }

/// <summary>對應 OpenCV 可選的 PNG 單列濾波或預設濾波組合。</summary>
internal enum PngFilter { None = 8, Sub = 16, Up = 32, Average = 64, Paeth = 128, Fast = 56, All = 248 }

/// <summary>指定單張 PNG 的編碼參數；空值沿用 OpenCV 的預設。</summary>
internal readonly record struct PngEncodingOptions(int? Compression = null,
    PngStrategy? Strategy = null, PngFilter? Filter = null, int? ZlibBufferSize = null, bool Bilevel = false);

/// <summary>對應工作台可從交錯位元組直接建立的 OpenCV 矩陣深度。</summary>
internal enum ImageDepth
{
    UInt8 = 0, Int8 = 1, UInt16 = 2, Int16 = 3, Int32 = 4, Float32 = 5, Float64 = 6,
    Float16 = 7, BFloat16 = 8, Boolean = 9, UInt64 = 10, Int64 = 11, UInt32 = 12,
    Float8E4M3Fn = 13, Float8E4M3Fnuz = 14
}

/// <summary>對應固定、自動和遮罩門檻共用的五種輸出模式。</summary>
internal enum ThresholdMode { Binary, BinaryInverse, Truncate, ToZero, ToZeroInverse }

/// <summary>指定門檻來源，固定值由呼叫端傳入，自動值由原生影像計算。</summary>
internal enum ThresholdMethod { Fixed = 0, Otsu = 8, Triangle = 16 }

/// <summary>對應 OpenCV 的侵蝕、膨脹及複合形態學操作。</summary>
internal enum MorphologyMode { Erode, Dilate, Open, Close, Gradient, TopHat, BlackHat, HitMiss }

/// <summary>對應 OpenCV 可依尺寸產生的四種形態學核心。</summary>
internal enum MorphologyShape { Rectangle, Cross, Ellipse, Diamond }

/// <summary>對應形態學可用的邊界延拓方式；Isolated 可與任一方式併用。</summary>
internal enum MorphologyBorder { Constant = 0, Replicate = 1, Reflect = 2, Reflect101 = 4, Isolated = 16 }

/// <summary>對應 cv::resize 可使用的七種插值方法。</summary>
internal enum ResizeInterpolation { Nearest, Linear, Cubic, Area, Lanczos4, LinearExact, NearestExact }

/// <summary>對應 OpenCV 的三個直角旋轉代碼。</summary>
internal enum RotateMode { Clockwise90, Rotate180, Counterclockwise90 }

/// <summary>指定灰階或三、四通道的原始像素排列。</summary>
internal enum ImageColorLayout { Gray, Bgr, Rgb, Bgra, Rgba }

/// <summary>指定 BGR16 位元像素的綠色位元數及對應的打包格式。</summary>
internal enum PackedColorFormat { Bgr555 = 5, Bgr565 = 6 }

/// <summary>標記三通道色彩分量的色彩空間，並辨識 8U 的兩種色相刻度。</summary>
internal enum ImageColorSpace { Hsv = 0, HsvFull = 1, Hls = 2, HlsFull = 3, Xyz = 4, YCrCb = 5, Yuv = 6 }

/// <summary>對應 OpenCV 會依建置及色彩轉換路徑解讀的演算法提示。</summary>
internal enum ColorAlgorithmHint { Default = 0, Accurate = 1, Approximate = 2 }

/// <summary>描述原生矩陣的尺寸、OpenCV 深度代碼、通道數及每通道樣本的位元組數。</summary>
internal readonly record struct ImageSampleLayout(int Width, int Height, int Depth, int Channels, int SampleBytes);

/// <summary>持有獨立的 cv::Mat，並讓 P/Invoke 在呼叫期間保留其生命週期。</summary>
internal sealed class NativeImage : SafeHandle
{
    /// <summary>辨識 RGB／RGBA 樣本，避免以 BGR／BGRA 解讀後預覽或編碼。</summary>
    internal bool IsRgb { get; }

    /// <summary>標記轉換後的三通道色彩分量，避免預覽或編碼按 BGR 解讀。</summary>
    internal ImageColorSpace? ColorSpace { get; }

    /// <summary>接管由橋接 DLL 配置的 cv::Mat；呼叫端不得再次釋放同一指標。</summary>
    private NativeImage(IntPtr pointer, bool rgb, ImageColorSpace? colorSpace) : base(IntPtr.Zero, true)
    {
        IsRgb = rgb;
        ColorSpace = colorSpace;
        SetHandle(pointer);
    }

    /// <summary>指出此控點尚未持有原生影像。</summary>
    public override bool IsInvalid => handle == IntPtr.Zero;

    /// <summary>接管成功呼叫回傳的影像指標，供其他功能共用相同釋放方式。</summary>
    internal static NativeImage Adopt(IntPtr pointer, bool rgb = false, ImageColorSpace? colorSpace = null)
    {
        if (pointer == IntPtr.Zero)
            throw new InvalidOperationException("原生影像處理未回傳影像。");
        return new NativeImage(pointer, rgb, colorSpace);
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

    /// <summary>複製 Windows x64 小端序交錯樣本。布林樣本用 0 或 1；可明確標示 RGB／RGBA 或色彩空間。</summary>
    internal static NativeImage FromSamples(byte[] samples, int width, int height, ImageDepth depth, int channels,
        bool rgb = false, ImageColorSpace? colorSpace = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (rgb && channels is not (3 or 4))
            throw new ArgumentException("RGB 或 RGBA 標記須搭配三或四通道。", nameof(channels));
        if (colorSpace is ImageColorSpace space)
        {
            bool supportedDepth = depth is ImageDepth.UInt8 or ImageDepth.Float32 ||
                (depth == ImageDepth.UInt16 && space is ImageColorSpace.Xyz or ImageColorSpace.YCrCb or ImageColorSpace.Yuv);
            if (!Enum.IsDefined(space) || rgb || channels != 3 || !supportedDepth)
                throw new ArgumentException("色彩空間標記須搭配該空間支援的三通道深度。", nameof(colorSpace));
        }
        NativeVision.Check(NativeVision.ImageFromSamples(samples, samples.Length, width, height, depth, channels, out var pointer));
        return Adopt(pointer, rgb, colorSpace);
    }

    /// <summary>預覽、編碼及 BGR 通道運算共用的色彩空間防護。</summary>
    internal void RequireBasicColorLayout()
    {
        if (ColorSpace.HasValue)
            throw new InvalidOperationException("色彩分量須先轉回 BGR、RGB、BGRA 或 RGBA。");
    }

    /// <summary>將 8 位元灰階或 BGR 複製為表單用的 24 位元 Bitmap。</summary>
    internal Bitmap ToBitmap()
    {
        RequireBasicColorLayout();
        if (IsRgb)
            throw new InvalidOperationException("RGB 原始樣本須先轉成 BGR 才能使用此預覽入口。");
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

    /// <summary>讀取矩陣的原生深度及通道，供呼叫端解讀樣本。</summary>
    internal ImageSampleLayout Layout
    {
        get
        {
            NativeVision.Check(NativeVision.SampleLayout(this, out int width, out int height,
                out int depth, out int channels, out int sampleBytes));
            return new ImageSampleLayout(width, height, depth, channels, sampleBytes);
        }
    }

    /// <summary>逐列複製原生樣本，保留交錯通道、深度和 Windows x64 的小端序，省去列尾填補。</summary>
    internal byte[] CopySamples()
    {
        ImageSampleLayout layout = Layout;
        var samples = new byte[checked(layout.Width * layout.Height * layout.Channels * layout.SampleBytes)];
        NativeVision.CopySamples(this, samples);
        return samples;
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

    /// <summary>依讀取旗標解碼原生像素；由呼叫端釋放影像，指定 RGB 時保留該色序。</summary>
    internal static NativeImage DecodeRaw(byte[] bytes, ImageReadMode mode)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        Check(DecodeImageWithMode(bytes, bytes.Length, mode, out var pointer));
        return NativeImage.Adopt(pointer, mode != ImageReadMode.Unchanged && (mode & ImageReadMode.Rgb) != 0);
    }

    /// <summary>以受控陣列的實際長度限制原生樣本複製。</summary>
    internal static void CopySamples(NativeImage image, byte[] samples) =>
        Check(CopySampleBuffer(image, samples, samples.Length));

    /// <summary>轉換灰階或彩色通道排列，保留深度，並更新結果的 RGB／RGBA 標記。</summary>
    internal static NativeImage ConvertColor(NativeImage input, ImageColorLayout target)
    {
        ArgumentNullException.ThrowIfNull(input);
        input.RequireBasicColorLayout();
        var (channels, rgb) = ColorChannels(target);
        Check(ConvertColorImage(input, input.IsRgb ? 1 : 0, channels, rgb ? 1 : 0, out var pointer));
        return NativeImage.Adopt(pointer, rgb);
    }

    /// <summary>將 8U 色彩或灰階打包成每像素兩個交錯位元組，格式由呼叫端保存。</summary>
    internal static NativeImage PackColor(NativeImage input, PackedColorFormat format)
    {
        ArgumentNullException.ThrowIfNull(input);
        input.RequireBasicColorLayout();
        Check(ConvertPackedColor(input, format, input.IsRgb ? 1 : 0, 2, 0, out var pointer));
        return NativeImage.Adopt(pointer);
    }

    /// <summary>以指定 BGR565／BGR555 解讀原始位元組，展開成可預覽或轉換的 8U 色彩或灰階。</summary>
    internal static NativeImage UnpackColor(NativeImage input, PackedColorFormat format, ImageColorLayout target)
    {
        ArgumentNullException.ThrowIfNull(input);
        var (channels, rgb) = ColorChannels(target);
        Check(ConvertPackedColor(input, format, input.IsRgb ? 1 : 0, channels, rgb ? 1 : 0, out var pointer));
        return NativeImage.Adopt(pointer, rgb);
    }

    /// <summary>依來源深度、色序及演算法提示取得有標記的三通道色彩分量。</summary>
    internal static NativeImage ToColorSpace(NativeImage input, ImageColorSpace colorSpace,
        ColorAlgorithmHint hint = ColorAlgorithmHint.Default)
    {
        ArgumentNullException.ThrowIfNull(input);
        input.RequireBasicColorLayout();
        Check(ConvertImageColorSpace(input, colorSpace, 0, input.IsRgb ? 1 : 0, 3, hint, out var pointer));
        return NativeImage.Adopt(pointer, colorSpace: colorSpace);
    }

    /// <summary>依樣本標記還原三或四通道色彩，新增的不透明通道由 OpenCV 填入。</summary>
    internal static NativeImage FromColorSpace(NativeImage input, ImageColorLayout target,
        ColorAlgorithmHint hint = ColorAlgorithmHint.Default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ImageColorSpace space = input.ColorSpace ??
            throw new ArgumentException("來源須具有色彩空間標記。", nameof(input));
        var (channels, rgb) = ColorChannels(target);
        Check(ConvertImageColorSpace(input, space, 1, rgb ? 1 : 0, channels, hint, out var pointer));
        return NativeImage.Adopt(pointer, rgb);
    }

    /// <summary>將具名色序轉為橋接層使用的通道數與紅、藍排列。</summary>
    private static (int Channels, bool Rgb) ColorChannels(ImageColorLayout target) => target switch
    {
        ImageColorLayout.Gray => (1, false),
        ImageColorLayout.Bgr => (3, false),
        ImageColorLayout.Rgb => (3, true),
        ImageColorLayout.Bgra => (4, false),
        ImageColorLayout.Rgba => (4, true),
        _ => throw new ArgumentOutOfRangeException(nameof(target), "不支援指定的像素排列。")
    };

    /// <summary>旋轉原始樣本。90 度會交換影像寬高，結果保留通道順序及深度。</summary>
    internal static NativeImage RotateRaw(NativeImage input, RotateMode mode) =>
        Orient(input, (int)mode, flip: false);

    /// <summary>翻轉原始樣本。零值上下翻轉，正值左右翻轉，負值同時翻轉兩軸。</summary>
    internal static NativeImage FlipRaw(NativeImage input, int flipCode) =>
        Orient(input, flipCode, flip: true);

    /// <summary>保留來源的 RGB 標記，並接管旋轉或翻轉產生的新矩陣。</summary>
    private static NativeImage Orient(NativeImage input, int value, bool flip)
    {
        ArgumentNullException.ThrowIfNull(input);
        Check(OrientImage(input, flip ? 1 : 0, value, out var pointer));
        return NativeImage.Adopt(pointer, input.IsRgb, input.ColorSpace);
    }

    /// <summary>依指定輸出尺寸調整原生影像，保留來源的深度及通道順序。</summary>
    internal static NativeImage ResizeRaw(NativeImage input, Size size, ResizeInterpolation interpolation = ResizeInterpolation.Linear)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (size.Width <= 0 || size.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(size), "縮放尺寸須為正整數。");
        Check(ResizeImage(input, size.Width, size.Height, 0, 0, interpolation, out var pointer));
        return NativeImage.Adopt(pointer, input.IsRgb, input.ColorSpace);
    }

    /// <summary>讓 OpenCV 依 X／Y 比例計算輸出尺寸並取樣，結果由呼叫端釋放。</summary>
    internal static NativeImage ResizeRaw(NativeImage input, double scaleX, double scaleY,
        ResizeInterpolation interpolation = ResizeInterpolation.Linear)
    {
        ArgumentNullException.ThrowIfNull(input);
        Check(ResizeImage(input, 0, 0, scaleX, scaleY, interpolation, out var pointer));
        return NativeImage.Adopt(pointer, input.IsRgb, input.ColorSpace);
    }

    /// <summary>執行門檻並回傳使用的數值。可用目的初值保留遮罩外樣本，產生的獨立影像由呼叫端釋放。</summary>
    internal static (double Threshold, NativeImage? Image) ThresholdRaw(NativeImage input, double cutoff, double maximum,
        ThresholdMode mode, ThresholdMethod method = ThresholdMethod.Fixed, NativeImage? mask = null, bool dryRun = false,
        NativeImage? initialDestination = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (initialDestination is not null &&
            (initialDestination.IsRgb != input.IsRgb || initialDestination.ColorSpace != input.ColorSpace))
            throw new ArgumentException("目的初值須與來源的通道順序相同。", nameof(initialDestination));
        bool borrowed = false;
        try
        {
            mask?.DangerousAddRef(ref borrowed);
            IntPtr maskPointer = mask?.DangerousGetHandle() ?? IntPtr.Zero;
            int dryRunFlag = dryRun ? 1 : 0;
            int status = initialDestination is null
                ? ThresholdImage(input, maskPointer, cutoff, maximum, mode, method, dryRunFlag, out double measured, out var pointer)
                : ThresholdSeededImage(input, maskPointer, initialDestination, cutoff, maximum, mode, method,
                    dryRunFlag, out measured, out pointer);
            Check(status);
            return (measured, dryRun ? null : NativeImage.Adopt(pointer, input.IsRgb, input.ColorSpace));
        }
        finally
        {
            if (borrowed)
                mask!.DangerousRelease();
        }
    }

    /// <summary>產生 8 位元單通道核心；十字的橫線與直線通過指定錨點。</summary>
    internal static NativeImage CreateMorphologyKernel(MorphologyShape shape, Size size, Point? anchor = null)
    {
        Point origin = anchor ?? new Point(-1, -1);
        Check(MorphologyKernel(shape, size.Width, size.Height, origin.X, origin.Y, out var pointer));
        return NativeImage.Adopt(pointer);
    }

    /// <summary>套用 morphologyEx。省略核心時以內建 3 × 3 矩形配合指定錨點運算。</summary>
    internal static NativeImage MorphologyRaw(NativeImage input, MorphologyMode mode, NativeImage? kernel = null,
        Point? anchor = null, int iterations = 1, MorphologyBorder border = MorphologyBorder.Constant,
        (double First, double Second, double Third, double Fourth)? borderValue = null) =>
        ApplyMorphology(input, mode, kernel, anchor, iterations, border, borderValue, direct: false);

    /// <summary>直接使用 OpenCV 侵蝕，省略核心時由 OpenCV 將預設矩形置中。</summary>
    internal static NativeImage ErodeRaw(NativeImage input, NativeImage? kernel = null,
        Point? anchor = null, int iterations = 1, MorphologyBorder border = MorphologyBorder.Constant,
        (double First, double Second, double Third, double Fourth)? borderValue = null) =>
        ApplyMorphology(input, MorphologyMode.Erode, kernel, anchor, iterations, border, borderValue, direct: true);

    /// <summary>直接使用 OpenCV 膨脹，省略核心時由 OpenCV 將預設矩形置中。</summary>
    internal static NativeImage DilateRaw(NativeImage input, NativeImage? kernel = null,
        Point? anchor = null, int iterations = 1, MorphologyBorder border = MorphologyBorder.Constant,
        (double First, double Second, double Third, double Fourth)? borderValue = null) =>
        ApplyMorphology(input, MorphologyMode.Dilate, kernel, anchor, iterations, border, borderValue, direct: true);

    /// <summary>保留可省略的核心與來源，並把跨呼叫的原生結果交給 SafeHandle。</summary>
    private static NativeImage ApplyMorphology(NativeImage input, MorphologyMode mode, NativeImage? kernel,
        Point? anchor, int iterations, MorphologyBorder border,
        (double First, double Second, double Third, double Fourth)? borderValue, bool direct)
    {
        ArgumentNullException.ThrowIfNull(input);
        Point origin = anchor ?? new Point(-1, -1);
        var value = borderValue ?? (double.MaxValue, double.MaxValue, double.MaxValue, double.MaxValue);
        bool borrowed = false;
        try
        {
            kernel?.DangerousAddRef(ref borrowed);
            IntPtr kernelPointer = kernel?.DangerousGetHandle() ?? IntPtr.Zero;
            int status = direct
                ? MorphologyPrimitive(input, kernelPointer, mode, origin.X, origin.Y, iterations, border,
                    value.First, value.Second, value.Third, value.Fourth, out var pointer)
                : MorphologyImage(input, kernelPointer, mode, origin.X, origin.Y, iterations, border,
                    value.First, value.Second, value.Third, value.Fourth, out pointer);
            Check(status);
            return NativeImage.Adopt(pointer, input.IsRgb, input.ColorSpace);
        }
        finally
        {
            if (borrowed)
                kernel!.DangerousRelease();
        }
    }

    /// <summary>以處理頁既有的 BGR 轉灰階規則計算門檻；只量測時不建立結果 Bitmap。</summary>
    internal static (double Threshold, Bitmap? Image) ThresholdBitmap(Bitmap source, double cutoff, double maximum,
        ThresholdMode mode, ThresholdMethod method, bool dryRun)
    {
        using var color = NativeImage.FromBitmap(source);
        Check(ProcessImage(color, (int)ImageOperation.Grayscale, 0, 0, 0, 0, out var grayPointer));
        using var gray = NativeImage.Adopt(grayPointer);
        var result = ThresholdRaw(gray, cutoff, maximum, mode, method, dryRun: dryRun);
        using var output = result.Image;
        return (result.Threshold, output?.ToBitmap());
    }

    /// <summary>將表單的 8 位元 Bitmap 轉成 BGR，再由 OpenCV 編碼。</summary>
    internal static byte[] Encode(Bitmap source, bool jpeg, int level, bool progressive)
    {
        using var input = NativeImage.FromBitmap(source);
        return Encode(input, jpeg, level, progressive);
    }

    /// <summary>以原生深度及通道編碼 PNG，或由 8 位元灰階、BGR 編碼 JPEG。</summary>
    internal static byte[] Encode(NativeImage input, bool jpeg, int level, bool progressive)
    {
        ArgumentNullException.ThrowIfNull(input);
        input.RequireBasicColorLayout();
        if (input.IsRgb)
            throw new InvalidOperationException("RGB 原始樣本須先轉成 BGR 才能編碼。");
        Check(EncodeImage(input, jpeg ? 1 : 0, level, progressive ? 1 : 0, out var owner, out var bytes, out int length));
        return CopyEncoded(owner, bytes, length);
    }

    /// <summary>以指定 PNG 參數編碼原生矩陣；明確選用的值由橋接檢查範圍。</summary>
    internal static byte[] EncodePng(NativeImage input, PngEncodingOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        input.RequireBasicColorLayout();
        if (input.IsRgb)
            throw new InvalidOperationException("RGB 原始樣本須先轉成 BGR 才能編碼。");
        if (options.Compression < 0 || (int?)options.Strategy < 0 || (int?)options.Filter < 0 || options.ZlibBufferSize < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "PNG 參數若指定須為非負值。");
        Check(EncodePngImage(input, options.Compression ?? -1, (int?)options.Strategy ?? -1,
            (int?)options.Filter ?? -1, options.ZlibBufferSize ?? -1, options.Bilevel ? 1 : 0,
            out var owner, out var bytes, out int length));
        return CopyEncoded(owner, bytes, length);
    }

    /// <summary>複製編碼內容並釋放原生向量，即使受控配置或複製失敗。</summary>
    private static byte[] CopyEncoded(IntPtr owner, IntPtr bytes, int length)
    {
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

    /// <summary>以實際陣列長度限制原生矩陣建構。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_from_samples")]
    internal static extern int ImageFromSamples([In] byte[] samples, int length, int width, int height,
        ImageDepth depth, int channels, out IntPtr image);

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

    /// <summary>傳遞可空的遮罩指標，呼叫期間由 ThresholdRaw 保留遮罩的 SafeHandle。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_threshold_raw")]
    private static extern int ThresholdImage(NativeImage image, IntPtr mask, double cutoff, double maximum,
        ThresholdMode mode, ThresholdMethod method, int dryRun, out double measured, out IntPtr output);

    /// <summary>在遮罩門檻呼叫期間保留來源與目的初值的 SafeHandle。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_threshold_raw_seeded")]
    private static extern int ThresholdSeededImage(NativeImage image, IntPtr mask, NativeImage initialDestination,
        double cutoff, double maximum, ThresholdMode mode, ThresholdMethod method, int dryRun,
        out double measured, out IntPtr output);

    /// <summary>接收 OpenCV 產生的核心矩陣。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_morphology_kernel")]
    private static extern int MorphologyKernel(MorphologyShape shape, int width, int height, int anchorX, int anchorY,
        out IntPtr output);

    /// <summary>把可省略的核心及四分量邊界值傳給 morphologyEx。核心由 ApplyMorphology 保留。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_morphology_raw")]
    private static extern int MorphologyImage(NativeImage image, IntPtr kernel, MorphologyMode mode,
        int anchorX, int anchorY, int iterations, MorphologyBorder border, double first, double second,
        double third, double fourth, out IntPtr output);

    /// <summary>以相同資料配置直接呼叫 OpenCV 的侵蝕或膨脹。核心由 ApplyMorphology 保留。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_morphology_primitive")]
    private static extern int MorphologyPrimitive(NativeImage image, IntPtr kernel, MorphologyMode mode,
        int anchorX, int anchorY, int iterations, MorphologyBorder border, double first, double second,
        double third, double fourth, out IntPtr output);

    /// <summary>將受控制的檔案位元組傳給 OpenCV 圖檔解碼器。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_decode")]
    private static extern int DecodeImage([In] byte[] bytes, int length, out IntPtr output);

    /// <summary>把 C# 選取的 ImreadModes 傳入 OpenCV 並接管解碼影像。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_decode_mode")]
    private static extern int DecodeImageWithMode([In] byte[] bytes, int length, ImageReadMode mode, out IntPtr output);

    /// <summary>讀取矩陣的型別與緊密樣本排列需要的尺寸。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_sample_layout")]
    internal static extern int SampleLayout(NativeImage image, out int width, out int height,
        out int depth, out int channels, out int sampleBytes);

    /// <summary>將所有原生樣本寫入供應的受控緩衝區，複製後不保留參考。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_sample_copy")]
    private static extern int CopySampleBuffer(NativeImage image, [Out] byte[] samples, int length);

    /// <summary>尺寸與比例使用不同參數欄位，由原生端依呼叫模式執行取樣。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_resize_raw")]
    private static extern int ResizeImage(NativeImage input, int width, int height, double scaleX, double scaleY,
        ResizeInterpolation interpolation, out IntPtr output);

    /// <summary>依旗標解讀旋轉代碼或翻轉方向，結果由呼叫端接管。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_orient_raw")]
    private static extern int OrientImage(NativeImage input, int flip, int value, out IntPtr output);

    /// <summary>把來源與目的的通道順序交給 OpenCV，並接管回傳的原生矩陣。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_color_layout")]
    private static extern int ConvertColorImage(NativeImage input, int sourceRgb, int targetChannels, int targetRgb,
        out IntPtr output);

    /// <summary>呼叫 OpenCV 的打包或展開轉換，目的通道數為二時產生打包像素。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_color_packed")]
    private static extern int ConvertPackedColor(NativeImage input, PackedColorFormat format, int sourceRgb,
        int targetChannels, int targetRgb, out IntPtr output);

    /// <summary>將色彩空間、轉換方向、RGB 順序及演算法提示交給 OpenCV。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_color_space")]
    private static extern int ConvertImageColorSpace(NativeImage input, ImageColorSpace space, int reverse,
        int rgb, int targetChannels, ColorAlgorithmHint hint, out IntPtr output);

    /// <summary>取得編碼向量及其連續位元組，直到釋放擁有者前皆有效。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_encode")]
    private static extern int EncodeImage(NativeImage image, int jpeg, int level, int progressive,
        out IntPtr owner, out IntPtr bytes, out int length);

    /// <summary>傳遞 libpng 專用選項；-1 表示未指定的可選數值。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_image_encode_png")]
    private static extern int EncodePngImage(NativeImage image, int compression, int strategy, int filter,
        int zlibBufferSize, int bilevel, out IntPtr owner, out IntPtr bytes, out int length);

    /// <summary>由配置向量的原生 DLL 釋放編碼記憶體。</summary>
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "vw_encoded_release")]
    private static extern void ReleaseEncoded(IntPtr owner);
}
