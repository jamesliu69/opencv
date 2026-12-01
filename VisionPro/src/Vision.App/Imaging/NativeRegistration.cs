using System.Runtime.InteropServices;

namespace VisionPro
{
    internal enum RegistrationMode
    {
        PhaseCorrelation,
        EccTranslation,
        EccAffine,
    }

    /// <summary>
    ///     Reference-to-candidate affine map in full-image pixel coordinates.
    ///     Center offsets refer to the ROI center; confidence is bidirectional overlap
    ///     correlation, not a probability. PhaseResponse is the raw OpenCV response.
    /// </summary>
    internal sealed record RegistrationResult(double M00, double M01, double M02, double M10, double M11, double M12, double CenterOffsetX, double CenterOffsetY, double Correlation, double PhaseResponse, double PeakGap);

    internal static class NativeRegistration
    {
        /// <summary>
        ///     Bounded same-size, same-bit-depth registration. Throws InvalidDataException
        ///     for invalid geometry, ambiguous/weak matching, or displacement beyond the bound.
        ///     ROI coordinates are identical in both images. Affine ECC is local, not a global search.
        /// </summary>
        public static RegistrationResult Register(VisionImage candidate, VisionImage reference, Roi? roi, RegistrationMode mode, int maximumShiftPx = 16, double minimumCorrelation = .8, double minimumPeakGap = .04, double minimumPhaseResponse = .3)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            ArgumentNullException.ThrowIfNull(reference);
            _ = NativeInspector.AbiVersion;
            Roi r      = roi ?? new Roi(0, 0, reference.Width, reference.Height);
            var region = new NativeMethods.Rect { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height };
            NativeMethods.Check(RegisterNative(candidate.Handle, reference.Handle, in region, (int)mode, maximumShiftPx, minimumCorrelation, minimumPeakGap, minimumPhaseResponse, out var result));
            return new RegistrationResult(result.M00, result.M01, result.M02, result.M10, result.M11, result.M12, result.CenterOffsetX, result.CenterOffsetY, result.Correlation, result.PhaseResponse, result.PeakGap);
        }

        [DllImport("VisionPro.Native.dll", EntryPoint = "vp_register_images", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int RegisterNative(ImageHandle candidate, ImageHandle reference, in NativeMethods.Rect roi, int mode, int maximumShiftPx, double minimumCorrelation, double minimumPeakGap, double minimumPhaseResponse, out NativeResult result);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeResult
        {
            public double M00,           M01,           M02,         M10,           M11, M12;
            public double CenterOffsetX, CenterOffsetY, Correlation, PhaseResponse, PeakGap;
        }
    }
}
