using System.Runtime.InteropServices;

namespace VisionPro
{
    /// <summary>Unsigned samples in the inspected image plane, never from the 8-bit display preview.</summary>
    internal readonly record struct ImagePixelSample(int BitDepth, int Channels, ushort Red, ushort Green, ushort Blue)
    {
        internal bool    IsMono { get => Channels == 1; }
        internal ushort? MonoDn { get => IsMono ? Red : null; }

        // BT.601 weighted luma in the original sample range (not photometric luminance).
        internal double BrightnessDn { get => IsMono ? Red : .299 * Red + .587 * Green + .114 * Blue; }
    }

    internal static class NativePixelAccess
    {
        private const string Library = "VisionPro.Native.dll";

        internal static VisionImage Retain(VisionImage image)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            NativeMethods.Check(RetainNative(image.Handle, out ImageHandle handle));
            return new VisionImage(handle);
        }

        internal static ImagePixelSample Read(VisionImage image, int x, int y)
        {
            ArgumentNullException.ThrowIfNull(image);

            if((uint)x >= (uint)image.Width || (uint)y >= (uint)image.Height)
            {
                throw new ArgumentOutOfRangeException(nameof(x), "像素座標超出影像。");
            }
            NativeMethods.Check(ReadNative(image.Handle, x, y, out int depth, out int channels, out ushort b, out ushort g, out ushort r));

            if(depth != image.BitDepth || channels != image.Channels || (depth == 8 && (b > 255 || g > 255 || r > 255)) || (channels == 1 && (r != g || g != b)))
            {
                throw new InvalidDataException("原生像素取樣與影像 metadata 不符。");
            }
            return new ImagePixelSample(depth, channels, r, g, b);
        }

        [DllImport(Library, EntryPoint = "vp_image_retain", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int RetainNative(ImageHandle image, out ImageHandle retained);

        [DllImport(Library, EntryPoint = "vp_read_pixel", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int ReadNative(ImageHandle image, int x, int y, out int depth, out int channels, out ushort b, out ushort g, out ushort r);
    }
}
