using System.Runtime.InteropServices;

namespace VisionPro
{
    /// <summary>
    ///     Reference-to-candidate similarity transform in original pixel-center coordinates.
    ///     Corners are the transformed outer pixel edges of the reference ROI in TL/TR/BR/BL order.
    ///     Angle is positive counterclockwise (OpenCV image convention).
    /// </summary>
    internal sealed record PatternLocation(double CenterX, double CenterY, double AngleDegrees, double Scale, double Score, double? RunnerUpScore, PointF[] Corners, double M00, double M01, double M02, double M10, double M11, double M12)
    {
        public PointF Transform(double x, double y) => new((float)(M00 * x + M01 * y + M02), (float)(M10 * x + M11 * y + M12));
    }

    internal static class NativePatternLocation
    {
        /// <summary>
        ///     Finite inclusive angle/scale grid with masked grayscale normalized correlation.
        ///     All other poses and same-pose translations outside the immediate one-pixel neighborhood
        ///     compete with the winner. Invalid ranges, ambiguous matches and boundary matches fail closed.
        ///     No downstream ROI is transformed automatically.
        /// </summary>
        public static PatternLocation Locate(VisionImage candidate, VisionImage reference, Roi? searchRoi, Roi? referenceRoi, double minimumAngle, double maximumAngle, double angleStep, double minimumScale, double maximumScale, double scaleStep, double minimumScore, double minimumPeakGap)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            ArgumentNullException.ThrowIfNull(reference);
            _ = NativeInspector.AbiVersion;
            var search  = Region(candidate, searchRoi);
            var pattern = Region(reference, referenceRoi);
            var options = new Options { MinimumAngle = minimumAngle, MaximumAngle = maximumAngle, AngleStep = angleStep, MinimumScale = minimumScale, MaximumScale = maximumScale, ScaleStep = scaleStep, MinimumScore = minimumScore, MinimumPeakGap = minimumPeakGap };
            NativeMethods.Check(LocateNative(candidate.Handle, reference.Handle, in search, in pattern, in options, out var r));
            return new PatternLocation(r.CenterX, r.CenterY, r.AngleDegrees, r.Scale, r.Score, r.HasRunnerUp != 0 ? r.RunnerUpScore : null, new PointF[] { new((float)r.X0, (float)r.Y0), new((float)r.X1, (float)r.Y1), new((float)r.X2, (float)r.Y2), new((float)r.X3, (float)r.Y3) }, r.M00, r.M01, r.M02, r.M10, r.M11, r.M12);
        }

        private static NativeMethods.Rect Region(VisionImage image, Roi? roi)
        {
            var region = roi ?? new Roi(0, 0, image.Width, image.Height);
            return new NativeMethods.Rect { X = region.X, Y = region.Y, Width = region.Width, Height = region.Height };
        }

        [DllImport("VisionPro.Native.dll", EntryPoint = "vp_pattern_locate", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int LocateNative(ImageHandle candidate, ImageHandle reference, in NativeMethods.Rect search, in NativeMethods.Rect pattern, in Options options, out Result result);

        [StructLayout(LayoutKind.Sequential)]
        private struct Options
        {
            public double MinimumAngle, MaximumAngle, AngleStep;
            public double MinimumScale, MaximumScale, ScaleStep;
            public double MinimumScore, MinimumPeakGap;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Result
        {
            public double CenterX, CenterY, AngleDegrees, Scale, Score, RunnerUpScore;
            public double X0,      Y0,      X1,           Y1,    X2,    Y2, X3, Y3;
            public double M00,     M01,     M02,          M10,   M11,   M12;
            public int    HasRunnerUp;
        }
    }
}
