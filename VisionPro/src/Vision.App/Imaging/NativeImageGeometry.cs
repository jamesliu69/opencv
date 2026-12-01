using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace VisionPro
{
    internal enum GeometryInterpolation
    {
        Nearest = 0,
        Linear  = 1,
    }

    internal enum GeometryFlip
    {
        Horizontal = 0,
        Vertical   = 1,
        Both       = 2,
    }

    /// <summary>工程用獨立影像變換。輸出使用新像素座標；禁止直接繼承原校正與檢區。</summary>
    internal static class NativeImageGeometry
    {
        internal static VisionImage Resize(VisionImage image, int width, int height, GeometryInterpolation interpolation = GeometryInterpolation.Linear) => Transform(image, new GeometryMethods.Options { Kind = 0, Width = width, Height = height, Interpolation = (int)interpolation }, [], width, height);

        /// <summary>正角逆時針，以像素中心 ((w-1)/2,(h-1)/2) 旋轉；固定畫布、裁切與零填邊。</summary>
        internal static VisionImage Rotate(VisionImage image, double degrees, GeometryInterpolation interpolation = GeometryInterpolation.Linear)
        {
            ArgumentNullException.ThrowIfNull(image);
            return Transform(image, new GeometryMethods.Options { Kind = 1, Degrees = degrees, Interpolation = (int)interpolation }, [], image.Width, image.Height);
        }

        internal static VisionImage Flip(VisionImage image, GeometryFlip direction)
        {
            ArgumentNullException.ThrowIfNull(image);
            return Transform(image, new GeometryMethods.Options { Kind = 2, Flip = (int)direction }, [], image.Width, image.Height);
        }

        internal static VisionImage Crop(VisionImage image, Roi region)
        {
            ArgumentNullException.ThrowIfNull(image);
            ArgumentNullException.ThrowIfNull(region);
            return Transform(image, new GeometryMethods.Options { Kind = 3, X = region.X, Y = region.Y, Width = region.Width, Height = region.Height }, [], region.Width, region.Height);
        }

        /// <summary>2×3 row-major pixel-center source→destination matrix; constant border zero.</summary>
        internal static VisionImage Affine(VisionImage image, int width, int height, double[] matrix, GeometryInterpolation interpolation = GeometryInterpolation.Linear) => Warp(image, width, height, matrix, 6, 4, interpolation);

        /// <summary>3×3 row-major homogeneous pixel-center source→destination matrix; constant border zero.</summary>
        internal static VisionImage Perspective(VisionImage image, int width, int height, double[] matrix, GeometryInterpolation interpolation = GeometryInterpolation.Linear) => Warp(image, width, height, matrix, 9, 5, interpolation);

        private static VisionImage Warp(VisionImage image, int width, int height, double[] matrix, int length, int kind, GeometryInterpolation interpolation)
        {
            ArgumentNullException.ThrowIfNull(matrix);

            if(matrix.Length != length)
            {
                throw new ArgumentException("幾何矩陣長度不符。", nameof(matrix));
            }
            return Transform(image, new GeometryMethods.Options { Kind = kind, Width = width, Height = height, Interpolation = (int)interpolation }, (double[])matrix.Clone(), width, height);
        }

        private static VisionImage Transform(VisionImage image, GeometryMethods.Options options, double[] matrix, int width, int height)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            int status = GeometryMethods.Transform(image.Handle, in options, matrix, matrix.Length, out ImageHandle handle);

            try
            {
                NativeMethods.Check(status);

                if(handle.IsInvalid)
                {
                    throw new InvalidDataException("幾何變換回傳空影像。");
                }
                VisionImage result = new(handle);

                if(result.Width != width || result.Height != height || result.BitDepth != image.BitDepth || result.Channels != image.Channels)
                {
                    result.Dispose();
                    throw new InvalidDataException("幾何變換輸出格式不符。");
                }
                return result;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        internal static byte[] EncodePng(VisionImage image)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            int status = GeometryMethods.Encode(image.Handle, out GeometryPngHandle encoded, out int length);

            using(encoded)
            {
                NativeMethods.Check(status);

                if(encoded.IsInvalid || length is <= 0 or > 128 * 1024 * 1024)
                {
                    throw new InvalidDataException("PNG 原生編碼結果無效。");
                }
                byte[] bytes = new byte[length];
                NativeMethods.Check(GeometryMethods.Copy(encoded, bytes, bytes.Length));
                return bytes;
            }
        }

        /// <summary>原生無損編碼，絕不覆寫既有檔案；同目錄原子發布。</summary>
        internal static void SavePng(VisionImage image, string path)
        {
            string full = Path.GetFullPath(path);

            if(!string.Equals(Path.GetExtension(full), ".png", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("衍生影像僅支援 .png 無損輸出。", nameof(path));
            }

            if(File.Exists(full) || Directory.Exists(full))
            {
                throw new IOException("衍生影像目的地已存在，禁止覆寫。");
            }
            byte[] bytes = EncodePng(image);
            string temp  = Path.Combine(Path.GetDirectoryName(full)!, ".vp-geometry-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool   owns  = false;

            try
            {
                using(FileStream stream = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    owns = true;
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                File.Move(temp, full, overwrite: false);
                owns = false;
            }
            finally
            {
                if(owns && File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
    }

    internal sealed class GeometryPngHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public GeometryPngHandle() : base(true)
        {
        }

        protected override bool ReleaseHandle()
        {
            GeometryMethods.Release(handle);
            return true;
        }
    }

    internal static class GeometryMethods
    {
        private const string Library = "VisionPro.Native.dll";

        [DllImport(Library, EntryPoint = "vp_geometry_transform", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Transform(ImageHandle image, in Options options, [In] double[] matrix, int matrixCount, out ImageHandle result);

        [DllImport(Library, EntryPoint = "vp_geometry_png", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Encode(ImageHandle image, out GeometryPngHandle encoded, out int length);

        [DllImport(Library, EntryPoint = "vp_geometry_png_copy", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Copy(GeometryPngHandle encoded, [Out] byte[] bytes, int capacity);

        [DllImport(Library, EntryPoint = "vp_geometry_png_release", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Release(IntPtr encoded);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Options
        {
            public int    Kind, Width, Height, X, Y, Interpolation, Flip;
            public double Degrees;
        }
    }
}
