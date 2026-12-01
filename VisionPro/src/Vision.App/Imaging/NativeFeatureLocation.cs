using System.Runtime.InteropServices;

namespace VisionPro
{
    internal enum FeatureDetectorKind
    {
        Orb,
        Sift,
    }

    internal enum FeatureMatcherKind
    {
        BruteForce,
        Flann,
    }

    /// <summary>
    ///     Homography maps global reference pixel centers to candidate pixel centers.
    ///     Corners are projected outer pixel edges. Coverage is inlier convex hull / ROI area.
    ///     InlierRatio is not a calibrated probability.
    /// </summary>
    internal sealed record FeatureLocation(int ReferenceFeatures, int CandidateFeatures, int Matches, int Inliers, double InlierRatio, double RmsErrorPx, double ReferenceCoverage, double CandidateCoverage, double CenterX, double CenterY, PointF[] Corners, double H00, double H01, double H02, double H10, double H11, double H12, double H20, double H21, double H22)
    {
        internal PointF Transform(double x, double y)
        {
            double d = H20 * x + H21 * y + H22;
            double u = (H00 * x + H01 * y + H02) / d, v = (H10 * x + H11 * y + H12) / d;

            if(!double.IsFinite(d) || Math.Abs(d) < 1e-9 || !float.IsFinite((float)u) || !float.IsFinite((float)v))
            {
                throw new InvalidDataException("Homography projection is invalid.");
            }
            return new PointF((float)u, (float)v);
        }
    }

    internal static class NativeFeatureLocation
    {
        /// <summary>
        ///     8-bit grayscale/BGR only; ORB+BF Hamming or SIFT+BF L2/FLANN KD-tree.
        ///     Mutual ratio, RANSAC, distributed spatial support, full projected bounds, appearance,
        ///     and competing-homography rejection. Does not transform downstream ROIs.
        /// </summary>
        internal static FeatureLocation Locate(VisionImage candidate, VisionImage reference, Roi? searchRoi, Roi? referenceRoi, FeatureDetectorKind detector, FeatureMatcherKind matcher, int maximumFeatures, double ratioThreshold, int minimumInliers, double minimumInlierRatio, double maximumReprojectionError)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            ArgumentNullException.ThrowIfNull(reference);
            _ = NativeInspector.AbiVersion;
            var search  = Region(candidate, searchRoi);
            var pattern = Region(reference, referenceRoi);
            var options = new Options { Detector = (int)detector, Matcher = (int)matcher, MaximumFeatures = maximumFeatures, MinimumInliers = minimumInliers, RatioThreshold = ratioThreshold, MinimumInlierRatio = minimumInlierRatio, MaximumReprojectionError = maximumReprojectionError };
            NativeMethods.Check(LocateNative(candidate.Handle, reference.Handle, in search, in pattern, in options, out var r));
            return new FeatureLocation(r.ReferenceFeatures, r.CandidateFeatures, r.Matches, r.Inliers, r.InlierRatio, r.RmsErrorPx, r.ReferenceCoverage, r.CandidateCoverage, r.CenterX, r.CenterY, [new PointF((float)r.X0, (float)r.Y0), new PointF((float)r.X1, (float)r.Y1), new PointF((float)r.X2, (float)r.Y2), new PointF((float)r.X3, (float)r.Y3)], r.H00, r.H01, r.H02, r.H10, r.H11, r.H12, r.H20, r.H21, r.H22);
        }

        private static NativeMethods.Rect Region(VisionImage image, Roi? roi)
        {
            Roi r = roi ?? new Roi(0, 0, image.Width, image.Height);
            return new NativeMethods.Rect { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height };
        }

        [DllImport("VisionPro.Native.dll", EntryPoint = "vp_feature_locate", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int LocateNative(ImageHandle candidate, ImageHandle reference, in NativeMethods.Rect search, in NativeMethods.Rect pattern, in Options options, out Result result);

        [StructLayout(LayoutKind.Sequential)]
        private struct Options
        {
            public int    Detector,       Matcher,            MaximumFeatures, MinimumInliers;
            public double RatioThreshold, MinimumInlierRatio, MaximumReprojectionError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Result
        {
            public int    ReferenceFeatures, CandidateFeatures, Matches,           Inliers;
            public double InlierRatio,       RmsErrorPx,        ReferenceCoverage, CandidateCoverage, CenterX, CenterY;
            public double X0,                Y0,                X1,                Y1,                X2,      Y2,  X3,  Y3;
            public double H00,               H01,               H02,               H10,               H11,     H12, H20, H21, H22;
        }
    }
}
