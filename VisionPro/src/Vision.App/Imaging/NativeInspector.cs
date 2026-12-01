using Microsoft.Win32.SafeHandles;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]

namespace VisionPro
{
    internal enum PixelFormatKind
    {
        Mono8,
        Mono16,
        Bgr24,
        Rgb24,
        Bgra32,
    }

    internal sealed class ImageHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ImageHandle() : base(true)
        {
        }

        protected override bool ReleaseHandle()
        {
            NativeMethods.ImageRelease(handle);
            return true;
        }
    }

    internal sealed class ResultHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ResultHandle() : base(true)
        {
        }

        protected override bool ReleaseHandle()
        {
            NativeMethods.ResultRelease(handle);
            return true;
        }
    }

    internal sealed class VisionImage : IDisposable
    {
        internal VisionImage(ImageHandle handle)
        {
            try
            {
                NativeMethods.Check(NativeMethods.ImageInfo(handle, out int width, out int height, out int depth, out int channels, out int stride));

                if(width <= 0 || height <= 0 || depth is not (8 or 16) || channels is not (1 or 3) || stride < (long)width * channels * (depth / 8))
                {
                    throw new InvalidDataException("原生影像 metadata 無效。");
                }
                Handle   = handle;
                Width    = width;
                Height   = height;
                BitDepth = depth;
                Channels = channels;
                Stride   = stride;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        internal ImageHandle Handle   { get; }
        public   int         Width    { get; }
        public   int         Height   { get; }
        public   int         BitDepth { get; }
        public   int         Channels { get; }
        public   int         Stride   { get; }

        public void Dispose() => Handle.Dispose();
    }

    internal static class NativeInspector
    {
        static NativeInspector()
        {
        }

        public static int AbiVersion { get; } = ValidateAbi();

        private static int ValidateAbi()
        {
            int version = NativeMethods.Version();
            return version == 2 ? version : throw new InvalidOperationException($"不相容的 VisionPro.Native ABI：{version}，需要 ABI 2。");
        }

        public static VisionImage Open(byte[] encoded)
        {
            ArgumentNullException.ThrowIfNull(encoded);
            int status = NativeMethods.Open(encoded, encoded.Length, out ImageHandle handle);
            return Adopt(status, handle);
        }

        // Mono16 contains unsigned little-endian samples, matching the Windows x64 ABI.
        public static VisionImage FromSamples(byte[] samples, int width, int height, int stride, PixelFormatKind format)
        {
            ArgumentNullException.ThrowIfNull(samples);
            int status = NativeMethods.Samples(samples, samples.Length, width, height, stride, (int)format, out ImageHandle handle);
            return Adopt(status, handle);
        }

        public static Bitmap Preview(VisionImage image)
        {
            ArgumentNullException.ThrowIfNull(image);
            var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format24bppRgb);

            try
            {
                BitmapData data = bitmap.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);

                try
                {
                    if(data.Stride <= 0)
                    {
                        throw new InvalidDataException("預覽影像列距無效。");
                    }
                    NativeMethods.Check(NativeMethods.Preview(image.Handle, data.Scan0, checked(data.Stride * image.Height), data.Stride));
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

        public static NativeToolResult Inspect(VisionImage candidate, VisionImage? reference, InspectionTool tool, bool render)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            ArgumentNullException.ThrowIfNull(tool);
            var    options = new NativeMethods.Options { Kind = (int)tool.Kind, Threshold = tool.Threshold, MinArea = tool.MinArea, MinCount = tool.MinCount, MaxCount = tool.MaxCount, MaxItemArea = tool.MaxItemArea, Alignment = (int)tool.Alignment, Morphology = (int)tool.Morphology, KernelSize = tool.KernelSize };
            IntPtr region  = IntPtr.Zero;

            try
            {
                if(tool.Region is Roi roi)
                {
                    region = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMethods.Rect>());
                    Marshal.StructureToPtr(new NativeMethods.Rect { X = roi.X, Y = roi.Y, Width = roi.Width, Height = roi.Height }, region, false);
                }
                int          status;
                ResultHandle result;

                if(reference is null)
                {
                    status = NativeMethods.InspectWithoutReference(candidate.Handle, IntPtr.Zero, ref options, region, render ? 1 : 0, out result);
                }
                else
                {
                    status = NativeMethods.Inspect(candidate.Handle, reference.Handle, ref options, region, render ? 1 : 0, out result);
                }

                using(result)
                {
                    NativeMethods.Check(status);

                    if(result.IsInvalid)
                    {
                        throw new InvalidDataException("Native inspection returned an invalid result.");
                    }
                    NativeMethods.Check(NativeMethods.ResultInfo(result, out int passed, out int count));

                    if(count < 0)
                    {
                        throw new InvalidDataException("Native inspection returned an invalid finding count.");
                    }
                    string note           = Marshal.PtrToStringUTF8(NativeMethods.ResultNote(result)) ?? string.Empty;
                    var    nativeFindings = new NativeMethods.Item[count];
                    NativeMethods.Check(NativeMethods.ResultFindings(result, nativeFindings, count));
                    var findings = new Finding[count];

                    for(int i = 0; i < count; i++)
                    {
                        var item = nativeFindings[i];
                        findings[i] = new Finding(item.X, item.Y, item.Width, item.Height, item.Area);
                    }
                    Bitmap? overlay = null;

                    if(render)
                    {
                        int               overlayStatus = NativeMethods.ResultOverlay(result, out ImageHandle handle);
                        using VisionImage image         = Adopt(overlayStatus, handle);
                        overlay = Preview(image);
                    }
                    return new NativeToolResult(passed != 0, note, findings, overlay);
                }
            }
            finally
            {
                if(region != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(region);
                }
            }
        }

        private static VisionImage Adopt(int status, ImageHandle handle)
        {
            try
            {
                NativeMethods.Check(status);

                if(handle.IsInvalid)
                {
                    throw new InvalidDataException("Native code returned an invalid image.");
                }
                return new VisionImage(handle);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
    }

    internal static class NativeMethods
    {
        private const string Library = "VisionPro.Native.dll";

        internal static void Check(int status)
        {
            if(status != 0)
            {
                throw new InvalidDataException(Marshal.PtrToStringUTF8(Error()) ?? "Native vision operation failed.");
            }
        }

        [DllImport(Library, EntryPoint = "vp_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Version();

        [DllImport(Library, EntryPoint = "vp_error", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern IntPtr Error();

        [DllImport(Library, EntryPoint = "vp_open", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Open([In] byte[] bytes, int length, out ImageHandle handle);

        [DllImport(Library, EntryPoint = "vp_samples", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Samples([In] byte[] bytes, int length, int width, int height, int stride, int format, out ImageHandle handle);

        [DllImport(Library, EntryPoint = "vp_image_release", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void ImageRelease(IntPtr image);

        [DllImport(Library, EntryPoint = "vp_image_info", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int ImageInfo(ImageHandle image, out int width, out int height, out int depth, out int channels, out int stride);

        [DllImport(Library, EntryPoint = "vp_preview", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Preview(ImageHandle image, IntPtr bytes, int length, int stride);

        [DllImport(Library, EntryPoint = "vp_inspect", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Inspect(ImageHandle candidate, ImageHandle reference, ref Options options, IntPtr roi, int render, out ResultHandle result);

        [DllImport(Library, EntryPoint = "vp_inspect", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int InspectWithoutReference(ImageHandle candidate, IntPtr reference, ref Options options, IntPtr roi, int render, out ResultHandle result);

        [DllImport(Library, EntryPoint = "vp_result_info", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int ResultInfo(ResultHandle result, out int passed, out int count);

        [DllImport(Library, EntryPoint = "vp_result_note", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr ResultNote(ResultHandle result);

        [DllImport(Library, EntryPoint = "vp_result_findings", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int ResultFindings(ResultHandle result, [Out] Item[] findings, int capacity);

        [DllImport(Library, EntryPoint = "vp_result_overlay", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int ResultOverlay(ResultHandle result, out ImageHandle overlay);

        [DllImport(Library, EntryPoint = "vp_result_release", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void ResultRelease(IntPtr result);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect
        {
            public int X, Y, Width, Height;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Options
        {
            public int Kind, Threshold, MinArea, MinCount, MaxCount, MaxItemArea, Alignment, Morphology, KernelSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Item
        {
            public int X, Y, Width, Height, Area;
        }
    }
}
