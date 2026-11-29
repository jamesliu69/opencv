using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace VisionPro;

/// <summary>Integer top-left location in original candidate coordinates; score is normalized grayscale correlation.
/// RunnerUpScore excludes the immediate one-pixel neighborhood, and tied adjacent positions are rejected.</summary>
internal sealed record TemplateLocation(int X, int Y, int Width, int Height, double Score, double? RunnerUpScore);
internal enum CaliperAxis { Horizontal, Vertical }
internal enum EdgePolarity { Rising, Falling }

/// <summary>Original X or Y coordinate in pixels; signed gradient in raw gray DN per pixel.</summary>
internal sealed record CaliperEdge(double PositionPx, double GradientDnPerPx);
internal sealed record CaliperMeasurement(CaliperEdge First, CaliperEdge? Second, double? DistancePx);

/// <summary>Orthogonal least-squares fit of supplied pixel points, with a unit direction vector.</summary>
internal sealed record LineFit(double PointX, double PointY, double DirectionX, double DirectionY, double RmsErrorPx);

/// <summary>Algebraic least-squares circle fit of supplied pixel points, with geometric radial RMS residual in pixels.</summary>
internal sealed record CircleFit(double CenterX, double CenterY, double RadiusPx, double RmsErrorPx);

internal static class NativeMeasurementTools
{
    /// <summary>Translation-only grayscale template matching at equal bit depth. Rejects invalid,
    /// flat, below-threshold and ambiguous matches with InvalidDataException.</summary>
    public static TemplateLocation LocateTemplate(VisionImage candidate, VisionImage reference,
        Roi? searchRoi = null, Roi? referenceRoi = null, double minimumScore = 0.8, double minimumPeakGap = 0.05)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(reference);
        _ = NativeInspector.AbiVersion;
        var search = GetRegion(candidate, searchRoi);
        var pattern = GetRegion(reference, referenceRoi);
        NativeMethods.Check(MeasurementMethods.Locate(candidate.Handle, reference.Handle, in search, in pattern,
            minimumScore, minimumPeakGap, out var result));
        return new TemplateLocation(result.X, result.Y, result.Width, result.Height,
            result.Score, result.HasRunnerUp != 0 ? result.RunnerUpScore : null);
    }

    /// <summary>Average the ROI perpendicular to the scan axis, then locate a unique gradient peak
    /// with subpixel interpolation. An optional pair must have the opposite polarity and follow
    /// the first edge. All distances are pixels; no physical calibration is applied.</summary>
    public static CaliperMeasurement MeasureCaliper(VisionImage image, Roi? roi, CaliperAxis axis,
        EdgePolarity firstPolarity, double minimumGradient, bool measurePair = false)
    {
        ArgumentNullException.ThrowIfNull(image);
        _ = NativeInspector.AbiVersion;
        var region = GetRegion(image, roi);
        NativeMethods.Check(MeasurementMethods.Caliper(image.Handle, in region, (int)axis,
            (int)firstPolarity, minimumGradient, measurePair ? 1 : 0, out var result));
        var first = new CaliperEdge(result.FirstPosition, result.FirstGradient);
        if (result.HasSecond == 0) return new CaliperMeasurement(first, null, null);
        return new CaliperMeasurement(first, new CaliperEdge(result.SecondPosition, result.SecondGradient), result.Distance);
    }

    public static LineFit FitLine(PointF[] points)
    {
        ArgumentNullException.ThrowIfNull(points);
        _ = NativeInspector.AbiVersion;
        var input = CopyPoints(points);
        NativeMethods.Check(MeasurementMethods.FitLine(input, input.Length, out var fit));
        return new LineFit(fit.X, fit.Y, fit.Dx, fit.Dy, fit.Rms);
    }

    public static CircleFit FitCircle(PointF[] points)
    {
        ArgumentNullException.ThrowIfNull(points);
        _ = NativeInspector.AbiVersion;
        var input = CopyPoints(points);
        NativeMethods.Check(MeasurementMethods.FitCircle(input, input.Length, out var fit));
        return new CircleFit(fit.X, fit.Y, fit.Radius, fit.Rms);
    }

    private static MeasurementMethods.Point[] CopyPoints(PointF[] points)
    {
        var input = new MeasurementMethods.Point[points.Length];
        for (int i = 0; i < points.Length; i++)
            input[i] = new MeasurementMethods.Point { X = points[i].X, Y = points[i].Y };
        return input;
    }

    private static NativeMethods.Rect GetRegion(VisionImage image, Roi? roi)
    {
        Roi region = roi ?? new Roi(0, 0, image.Width, image.Height);
        return new NativeMethods.Rect { X = region.X, Y = region.Y, Width = region.Width, Height = region.Height };
    }
}

internal static class MeasurementMethods
{
    private const string Library = "VisionPro.Native.dll";

    [StructLayout(LayoutKind.Sequential)]
    internal struct Template
    {
        public int X, Y, Width, Height;
        public double Score, RunnerUpScore;
        public int HasRunnerUp;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct CaliperResult
    {
        public double FirstPosition, FirstGradient, SecondPosition, SecondGradient, Distance;
        public int HasSecond;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { public float X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Line { public double X, Y, Dx, Dy, Rms; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Circle { public double X, Y, Radius, Rms; }

    [DllImport(Library, EntryPoint = "vp_template_locate", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int Locate(ImageHandle candidate, ImageHandle reference, in NativeMethods.Rect search,
        in NativeMethods.Rect pattern, double minimumScore, double minimumPeakGap, out Template result);
    [DllImport(Library, EntryPoint = "vp_caliper_measure", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int Caliper(ImageHandle image, in NativeMethods.Rect roi, int axis, int firstPolarity,
        double minimumGradient, int measurePair, out CaliperResult result);
    [DllImport(Library, EntryPoint = "vp_fit_line", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int FitLine([In] Point[] points, int count, out Line fit);
    [DllImport(Library, EntryPoint = "vp_fit_circle", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int FitCircle([In] Point[] points, int count, out Circle fit);
}
