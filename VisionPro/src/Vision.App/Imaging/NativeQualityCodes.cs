using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace VisionPro
{
    /// <summary>
    ///     Gray mean, population standard deviation and extrema are raw digital numbers (DN).
    ///     LaplacianVariance is the population variance (DN²) of the four-neighbor
    ///     discrete Laplacian with unit pixel spacing and an isolated REFLECT_101 ROI border.
    ///     Scores from different bit depths are not directly comparable.
    /// </summary>
    internal sealed record ImageQualityMetrics(int BitDepth, double Mean, double StandardDeviation, double Minimum, double Maximum, double LaplacianVariance);

    internal enum QrDetectionStatus
    {
        Absent,
        Undecoded,
        Decoded,
    }

    /// <summary>Text is null when a code is detected but cannot be decoded; corners use original image coordinates.</summary>
    internal sealed record QrCodeDetection(string? Text, PointF[] Corners)
    {
        public bool IsDecoded { get => !string.IsNullOrEmpty(Text); }
    }

    /// <summary>Decoded means every detected QR has nonempty text. Undecoded means at least one has no text.</summary>
    internal sealed record QrDetectionResult(QrDetectionStatus Status, QrCodeDetection[] Codes);

    internal static class NativeQualityCodes
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        public static ImageQualityMetrics Measure(VisionImage image, Roi? roi = null)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            var region = GetRegion(image, roi);
            NativeMethods.Check(QualityCodesMethods.Measure(image.Handle, in region, out var value));
            return new ImageQualityMetrics(value.BitDepth, value.Mean, value.StandardDeviation, value.Minimum, value.Maximum, value.LaplacianVariance);
        }

        /// <summary>Only 8-bit Mono or BGR images are supported; native errors throw InvalidDataException.</summary>
        public static QrDetectionResult DetectQr(VisionImage image, Roi? roi = null)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            var region = GetRegion(image, roi);
            int status = QualityCodesMethods.Detect(image.Handle, in region, out QrResultHandle handle);

            using(handle)
            {
                NativeMethods.Check(status);

                if(handle.IsInvalid)
                {
                    throw new InvalidDataException("Native QR detector returned an invalid result.");
                }
                NativeMethods.Check(QualityCodesMethods.Count(handle, out int count));

                if(count < 0)
                {
                    throw new InvalidDataException("Native QR detector returned an invalid count.");
                }
                var codes = new QrCodeDetection[count];

                for(int i = 0; i < count; i++)
                {
                    NativeMethods.Check(QualityCodesMethods.Item(handle, i, out var item));

                    if(item.TextLength < 0)
                    {
                        throw new InvalidDataException("Native QR detector returned an invalid text length.");
                    }
                    string? decoded = null;

                    if(item.TextLength != 0)
                    {
                        var bytes = new byte[item.TextLength];
                        NativeMethods.Check(QualityCodesMethods.Text(handle, i, bytes, bytes.Length));

                        try
                        {
                            decoded = StrictUtf8.GetString(bytes);
                        }
                        catch(DecoderFallbackException ex)
                        {
                            throw new InvalidDataException("QR content is not valid UTF-8 text.", ex);
                        }
                    }
                    codes[i] = new QrCodeDetection(decoded, new PointF[] { new(item.X0, item.Y0), new(item.X1, item.Y1), new(item.X2, item.Y2), new(item.X3, item.Y3) });
                }
                return new QrDetectionResult(count == 0 ? QrDetectionStatus.Absent : codes.All(code => code.IsDecoded) ? QrDetectionStatus.Decoded : QrDetectionStatus.Undecoded, codes);
            }
        }

        /// <summary>Returns an owned original-coordinate preview. Caller must dispose it.</summary>
        public static Bitmap RenderQr(VisionImage image, QrDetectionResult result)
        {
            ArgumentNullException.ThrowIfNull(image);
            ArgumentNullException.ThrowIfNull(result);
            Bitmap bitmap = NativeInspector.Preview(image);

            try
            {
                using var graphics  = Graphics.FromImage(bitmap);
                using var decoded   = new Pen(Color.LimeGreen, 2);
                using var undecoded = new Pen(Color.OrangeRed, 2);

                foreach(QrCodeDetection code in result.Codes)
                {
                    if(code.Corners.Length != 4 || code.Corners.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) || p.X < 0 || p.Y < 0 || p.X >= image.Width || p.Y >= image.Height))
                    {
                        throw new InvalidDataException("QR corner coordinates are invalid for this image.");
                    }
                    graphics.DrawPolygon(code.IsDecoded ? decoded : undecoded, code.Corners);
                }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private static NativeMethods.Rect GetRegion(VisionImage image, Roi? roi)
        {
            Roi region = roi ?? new Roi(0, 0, image.Width, image.Height);
            return new NativeMethods.Rect { X = region.X, Y = region.Y, Width = region.Width, Height = region.Height };
        }
    }

    internal sealed class QrResultHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public QrResultHandle() : base(true)
        {
        }

        protected override bool ReleaseHandle()
        {
            QualityCodesMethods.Release(handle);
            return true;
        }
    }

    internal static class QualityCodesMethods
    {
        private const string Library = "VisionPro.Native.dll";

        [DllImport(Library, EntryPoint = "vp_quality_measure", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Measure(ImageHandle image, in NativeMethods.Rect roi, out Quality output);

        [DllImport(Library, EntryPoint = "vp_qr_detect", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Detect(ImageHandle image, in NativeMethods.Rect roi, out QrResultHandle output);

        [DllImport(Library, EntryPoint = "vp_qr_count", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Count(QrResultHandle result, out int count);

        [DllImport(Library, EntryPoint = "vp_qr_item", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Item(QrResultHandle result, int index, out QrItem output);

        [DllImport(Library, EntryPoint = "vp_qr_text", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Text(QrResultHandle result, int index, [Out] byte[] bytes, int capacity);

        [DllImport(Library, EntryPoint = "vp_qr_release", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Release(IntPtr result);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Quality
        {
            public double Mean, StandardDeviation, Minimum, Maximum, LaplacianVariance;
            public int    BitDepth;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct QrItem
        {
            public float X0, Y0, X1, Y1, X2, Y2, X3, Y3;
            public int   TextLength;
        }
    }
}
