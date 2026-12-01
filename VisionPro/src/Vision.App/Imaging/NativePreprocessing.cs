using System.Runtime.InteropServices;

namespace VisionPro
{
    internal enum PreprocessingKind
    {
        Gray               = 0,
        Blue               = 1,
        Green              = 2,
        Red                = 3,
        BrightnessContrast = 4,
        Gamma              = 5,
        Normalize          = 6,
        GaussianBlur       = 7,
        MedianBlur         = 8,
        BilateralFilter    = 9,
        Sharpen            = 10,
        FixedThreshold     = 11,
        Otsu               = 12,
        AdaptiveMean       = 13,
        AdaptiveGaussian   = 14,
        Erode              = 15,
        Dilate             = 16,
        Open               = 17,
        Close              = 18,
        TopHat             = 19,
        BlackHat           = 20,
        Sobel              = 21,
        Scharr             = 22,
        Laplacian          = 23,
        Canny              = 24,
        HsvHue             = 25,
        HsvSaturation      = 26,
        HsvValue           = 27,
        HlsHue             = 28,
        HlsLightness       = 29,
        HlsSaturation      = 30,
        LabLightness       = 31,
        LabA               = 32,
        LabB               = 33,
        LuvLightness       = 34,
        LuvU               = 35,
        LuvV               = 36,
    }

    internal enum HistogramChannel
    {
        Gray  = 0,
        Blue  = 1,
        Green = 2,
        Red   = 3,
    }

    internal sealed record ImageHistogram(int BitDepth, HistogramChannel Channel, long PixelCount, long[] Counts)
    {
        internal int BinWidthDn { get => (1 << BitDepth) / Counts.Length; }
    }

    internal static class NativePreprocessing
    {
        internal static bool IsColorSpaceChannel(PreprocessingKind kind) => kind is >= PreprocessingKind.HsvHue and <= PreprocessingKind.LuvV;

        internal static bool OutputsMono(PreprocessingKind kind) => kind is PreprocessingKind.Gray or PreprocessingKind.Blue or PreprocessingKind.Green or PreprocessingKind.Red || IsColorSpaceChannel(kind);

        /// <summary>
        ///     回傳獨立擁有、可 Dispose 的影像；不變更原影像、尺寸、座標或位元深度。
        ///     Gray/Blue/Green/Red 限全圖；其餘僅處理 ROI，ROI 外保留原值。門檻與梯度限單通道。
        ///     未使用的參數必須為零。DN 為原始位元深度的數位值。
        ///     BrightnessContrast: gain, DN offset; Gamma: exponent; Normalize: low/high DN;
        ///     GaussianBlur: sigma, kernel; MedianBlur: kernel; BilateralFilter: sigmaColor DN, sigmaSpace px, kernel;
        ///     Sharpen: amount, kernel; FixedThreshold: threshold DN, inverse 0/1; Otsu: 0, inverse 0/1;
        ///     AdaptiveMean/AdaptiveGaussian: C DN, inverse 0/1, kernel; Morphology: kernel;
        ///     Sobel/Laplacian: kernel; Scharr: 無參數; Canny: low/high raw Sobel DN, kernel 3。
        ///     門檻與 Canny mask 為 0 或原生最大 DN；梯度絕對量飽和至原生範圍。
        ///     16-bit Canny 梯度縮放 1/8 並量化成 int16，門檻同步縮放。
        ///     HSV/HLS/Lab/Luv 僅接受 BGR8、全圖且無參數；單一 OpenCV 編碼通道 Mono8 輸出。
        ///     H=2°/DN (180 等同 0°)；S/V/HLS L=DN/255；Lab L*=100*DN/255，a*/b*=DN-128；
        ///     Luv L*=100*DN/255，u*=354*DN/255-134，v*=262*DN/255-140。
        ///     CIE 轉換採 OpenCV sRGB/D65 假定；輸出是通道樣本，不是 BGR 或實機校色。
        /// </summary>
        public static VisionImage Apply(VisionImage image, PreprocessingKind kind, Roi? roi = null, double parameter1 = 0, double parameter2 = 0, int kernelSize = 0)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            Roi region       = roi ?? new Roi(0, 0, image.Width, image.Height);
            var nativeRegion = new NativeMethods.Rect { X = region.X, Y = region.Y, Width = region.Width, Height = region.Height };
            int status       = PreprocessingMethods.Apply(image.Handle, in nativeRegion, (int)kind, parameter1, parameter2, kernelSize, out ImageHandle handle);

            try
            {
                NativeMethods.Check(status);

                if(handle.IsInvalid)
                {
                    throw new InvalidDataException("原生前處理回傳無效影像。");
                }
                var output = new VisionImage(handle);

                if(output.Width != image.Width || output.Height != image.Height || output.BitDepth != image.BitDepth || output.Channels != (OutputsMono(kind) ? 1 : image.Channels))
                {
                    output.Dispose();
                    throw new InvalidDataException("前處理影像尺寸、深度或通道不符合契約。");
                }
                return output;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        /// <summary>原始 Mono/BGR 影像或前處理通道的均勻 DN 分箱；不使用顯示預覽。</summary>
        internal static ImageHistogram Histogram(VisionImage image, Roi? roi = null, HistogramChannel channel = HistogramChannel.Gray, int bins = 256)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;

            if(image.BitDepth is not (8 or 16) || bins < 1 || bins > 1 << image.BitDepth || (bins & (bins - 1)) != 0 || !Enum.IsDefined(channel) || (channel != HistogramChannel.Gray && image.Channels != 3))
            {
                throw new ArgumentException("Histogram 通道、位元深度或分箱無效。");
            }
            Roi region = roi ?? new Roi(0, 0, image.Width, image.Height);

            if(!region.Fits(image.Width, image.Height))
            {
                throw new ArgumentException("Histogram ROI 超出影像。", nameof(roi));
            }
            var nativeRegion = new NativeMethods.Rect { X = region.X, Y = region.Y, Width = region.Width, Height = region.Height };
            var counts       = new long[bins];
            NativeMethods.Check(PreprocessingMethods.Histogram(image.Handle, in nativeRegion, (int)channel, bins, counts, counts.Length));
            long pixels = (long)region.Width * region.Height;

            if(counts.Any(c => c < 0 || c > pixels) || counts.Sum() != pixels)
            {
                throw new InvalidDataException("Histogram 計數與 ROI 像素數不符。");
            }
            return new ImageHistogram(image.BitDepth, channel, pixels, counts);
        }
    }

    internal static class PreprocessingMethods
    {
        [DllImport("VisionPro.Native.dll", EntryPoint = "vp_preprocess", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Apply(ImageHandle image, in NativeMethods.Rect roi, int kind, double parameter1, double parameter2, int kernelSize, out ImageHandle output);

        [DllImport("VisionPro.Native.dll", EntryPoint = "vp_image_histogram", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Histogram(ImageHandle image, in NativeMethods.Rect roi, int channel, int bins, [Out] long[] counts, int capacity);
    }
}
