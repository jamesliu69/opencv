using System.Runtime.InteropServices;

namespace VisionPro
{
    internal readonly record struct PlanarPoint(double               X,     double      Y);
    internal readonly record struct PlanarCorrespondence(PlanarPoint Pixel, PlanarPoint World);

    /// <summary>平面像素至世界 mm 的 DLT 擬合；不可推論高度、深度或物理量測精度。</summary>
    internal static class NativePlanarCalibration
    {
        internal static PlanarModel Solve(int width, int height, PlanarCorrespondence[] points)
        {
            ArgumentNullException.ThrowIfNull(points);

            if(points.Length is < 4 or > 512)
            {
                throw new ArgumentException("平面校正需要 4–512 組對應點。", nameof(points));
            }
            _ = NativeInspector.AbiVersion;
            var snapshot = (PlanarCorrespondence[])points.Clone();
            var input    = snapshot.Select(p => new PlanarMethods.Pair { PixelX = p.Pixel.X, PixelY = p.Pixel.Y, WorldX = p.World.X, WorldY = p.World.Y }).ToArray();
            NativeMethods.Check(PlanarMethods.Solve(width, height, input, input.Length, out var fit));
            return new PlanarModel(width, height, fit.Matrix, fit.RmsMm, fit.MaximumErrorMm, snapshot);
        }
    }

    internal static class PlanarMethods
    {
        [DllImport("VisionPro.Native.dll", EntryPoint = "vp_planar_solve", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Solve(int width, int height, [In] Pair[] points, int count, out Fit fit);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Pair
        {
            public double PixelX, PixelY, WorldX, WorldY;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Fit
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 9)]
            public double[] Matrix;
            public double RmsMm, MaximumErrorMm;
        }
    }
}
