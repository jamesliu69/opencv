using System.Runtime.InteropServices;

namespace VisionPro
{
    /// <summary>
    ///     Integer top-left location in original candidate coordinates; score is normalized grayscale correlation.
    ///     RunnerUpScore excludes the immediate one-pixel neighborhood, and tied adjacent positions are rejected.
    /// </summary>
    internal sealed record TemplateLocation(int X, int Y, int Width, int Height, double Score, double? RunnerUpScore);

    internal enum CaliperAxis
    {
        Horizontal,
        Vertical,
    }

    internal enum EdgePolarity
    {
        Rising,
        Falling,
    }

    /// <summary>Original X or Y coordinate in pixels; signed gradient in raw gray DN per pixel.</summary>
    internal sealed record CaliperEdge(double PositionPx, double GradientDnPerPx);

    internal sealed record CaliperMeasurement(CaliperEdge First, CaliperEdge? Second, double? DistancePx);

    /// <summary>Orthogonal least-squares fit of supplied pixel points, with a unit direction vector.</summary>
    internal sealed record LineFit(double PointX, double PointY, double DirectionX, double DirectionY, double RmsErrorPx);

    /// <summary>Algebraic least-squares circle fit of supplied pixel points, with geometric radial RMS residual in pixels.</summary>
    internal sealed record CircleFit(double CenterX, double CenterY, double RadiusPx, double RmsErrorPx);

    /// <summary>放射邊緣量測的有效取樣點、圓擬合結果與像素誤差摘要。</summary>
    internal sealed record CircleEdgeMeasurement(IReadOnlyList<PointF> SamplePoints, int ValidPointCount, int RejectedPointCount, CircleFit? Fit, double? DiameterPx, double? MaximumRadiusDeviationPx, bool Passed);

    /// <summary>線帶邊緣量測的有效取樣點、線擬合結果與像素誤差摘要。</summary>
    internal sealed record LineEdgeMeasurement(IReadOnlyList<PointF> SamplePoints, int ValidPointCount, int RejectedPointCount, LineFit? Fit, double? AngleDegrees, double? RmsErrorPx, double? MaximumDeviationPx, bool Passed);

    internal static class NativeMeasurementTools
    {
        /// <summary>幾何取樣傳入原生緩衝區的固定點數上限。</summary>
        private const int MaximumSampleCapacity = 4096;

        /// <summary>
        ///     Translation-only grayscale template matching at equal bit depth. Rejects invalid,
        ///     flat, below-threshold and ambiguous matches with InvalidDataException.
        /// </summary>
        public static TemplateLocation LocateTemplate(VisionImage candidate, VisionImage reference, Roi? searchRoi = null, Roi? referenceRoi = null, double minimumScore = 0.8, double minimumPeakGap = 0.05)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            ArgumentNullException.ThrowIfNull(reference);
            _ = NativeInspector.AbiVersion;
            var search  = GetRegion(candidate, searchRoi);
            var pattern = GetRegion(reference, referenceRoi);
            NativeMethods.Check(MeasurementMethods.Locate(candidate.Handle, reference.Handle, in search, in pattern, minimumScore, minimumPeakGap, out var result));
            return new TemplateLocation(result.X, result.Y, result.Width, result.Height, result.Score, result.HasRunnerUp != 0 ? result.RunnerUpScore : null);
        }

        /// <summary>
        ///     Average the ROI perpendicular to the scan axis, then locate a unique gradient peak
        ///     with subpixel interpolation. An optional pair must have the opposite polarity and follow
        ///     the first edge. All distances are pixels; no physical calibration is applied.
        /// </summary>
        public static CaliperMeasurement MeasureCaliper(VisionImage image, Roi? roi, CaliperAxis axis, EdgePolarity firstPolarity, double minimumGradient, bool measurePair = false)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            var region = GetRegion(image, roi);
            NativeMethods.Check(MeasurementMethods.Caliper(image.Handle, in region, (int)axis, (int)firstPolarity, minimumGradient, measurePair ? 1 : 0, out var result));
            var first = new CaliperEdge(result.FirstPosition, result.FirstGradient);

            if(result.HasSecond == 0)
            {
                return new CaliperMeasurement(first, null, null);
            }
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

        /// <summary>沿等角放射線取第一個次像素邊緣，並以 MAD 離群值拒絕後擬合圓；結果只使用影像像素座標。</summary>
        public static CircleEdgeMeasurement MeasureCircle(VisionImage image, double centerX, double centerY, double minimumRadius, double maximumRadius, int rayCount, EdgePolarity polarity, double minimumGradient, int minimumSamples)
        {
            ArgumentNullException.ThrowIfNull(image);

            if(rayCount is < 4 or > MaximumSampleCapacity)
            {
                throw new ArgumentOutOfRangeException(nameof(rayCount), "射線數必須介於 4 與 4096。");
            }

            if(minimumSamples is < 3 or > MaximumSampleCapacity)
            {
                throw new ArgumentOutOfRangeException(nameof(minimumSamples), "圓擬合樣本數必須介於 3 與 4096。");
            }

            if(polarity is not (EdgePolarity.Rising or EdgePolarity.Falling))
            {
                throw new ArgumentOutOfRangeException(nameof(polarity));
            }

            if(!double.IsFinite(minimumGradient) || minimumGradient <= 0 || minimumGradient > (image.BitDepth == 16 ? 65535 : 255))
            {
                throw new ArgumentOutOfRangeException(nameof(minimumGradient));
            }

            if(!double.IsFinite(centerX) || !double.IsFinite(centerY))
            {
                throw new ArgumentOutOfRangeException(nameof(centerX), "圓心必須是有限的影像像素座標。");
            }

            if(!double.IsFinite(minimumRadius) || !double.IsFinite(maximumRadius) || minimumRadius < 0 || maximumRadius <= minimumRadius || maximumRadius - minimumRadius < 3)
            {
                throw new ArgumentOutOfRangeException(nameof(maximumRadius), "半徑區間必須遞增且至少涵蓋 3 px。");
            }

            if(centerX - maximumRadius < 0 || centerY - maximumRadius < 0 || centerX + maximumRadius > image.Width - 1 || centerY + maximumRadius > image.Height - 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maximumRadius), "完整外圓必須位於影像像素座標範圍內。");
            }
            _ = NativeInspector.AbiVersion;
            var buffer = new MeasurementMethods.Point[MaximumSampleCapacity];
            NativeMethods.Check(MeasurementMethods.SampleRadialEdges(image.Handle, centerX, centerY, minimumRadius, maximumRadius, rayCount, (int)polarity, minimumGradient, buffer, buffer.Length, out int count));
            PointF[] sampled = ReadSamplePoints(buffer, count);

            if(sampled.Length < minimumSamples)
            {
                return new CircleEdgeMeasurement(Array.AsReadOnly(sampled), sampled.Length, 0, null, null, null, false);
            }
            CircleFit initial        = FitCircle(sampled);
            double[]  residuals      = CircleResiduals(sampled, initial);
            double    medianResidual = Median(residuals);
            double    limit          = 3 * MedianAbsoluteDeviation(residuals);
            limit = Math.Max(limit, 0.5);
            var retained = new List<PointF>(sampled.Length);
            int rejected = 0;

            for(int i = 0; i < sampled.Length; i++)
            {
                // 先以殘差中位數置中，避免初擬合的整體偏移讓正常點全被剔除。
                if(Math.Abs(residuals[i] - medianResidual) > limit)
                {
                    rejected++;
                }
                else
                {
                    retained.Add(sampled[i]);
                }
            }
            PointF[] inliers = retained.ToArray();

            if(inliers.Length < minimumSamples)
            {
                return new CircleEdgeMeasurement(Array.AsReadOnly(inliers), inliers.Length, rejected, null, null, null, false);
            }
            CircleFit fit              = FitCircle(inliers);
            double    maximumDeviation = CircleResiduals(inliers, fit).Max();
            return new CircleEdgeMeasurement(Array.AsReadOnly(inliers), inliers.Length, rejected, fit, 2 * fit.RadiusPx, maximumDeviation, true);
        }

        /// <summary>沿線帶 ROI 的多條剖面取第一個次像素邊緣，並以 MAD 拒絕離群點後擬合線。</summary>
        public static LineEdgeMeasurement MeasureLine(VisionImage image, Roi band, CaliperAxis axis, EdgePolarity polarity, double minimumGradient, int stride, int minimumSamples)
        {
            ArgumentNullException.ThrowIfNull(image);
            ArgumentNullException.ThrowIfNull(band);

            if(axis is not (CaliperAxis.Horizontal or CaliperAxis.Vertical))
            {
                throw new ArgumentOutOfRangeException(nameof(axis));
            }

            if(polarity is not (EdgePolarity.Rising or EdgePolarity.Falling))
            {
                throw new ArgumentOutOfRangeException(nameof(polarity));
            }

            if(!band.Fits(image.Width, image.Height))
            {
                throw new ArgumentException("線帶 ROI 必須完整位於影像內。", nameof(band));
            }

            if(!double.IsFinite(minimumGradient) || minimumGradient <= 0 || minimumGradient > (image.BitDepth == 16 ? 65535 : 255))
            {
                throw new ArgumentOutOfRangeException(nameof(minimumGradient));
            }

            if(stride < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(stride));
            }

            if(minimumSamples is < 2 or > MaximumSampleCapacity)
            {
                throw new ArgumentOutOfRangeException(nameof(minimumSamples), "線擬合樣本數必須介於 2 與 4096。");
            }
            int  perpendicularLength = axis == CaliperAxis.Horizontal ? band.Height : band.Width;
            long profileCount        = ((long)perpendicularLength - 1) / stride + 1;

            if(profileCount is < 1 or > MaximumSampleCapacity)
            {
                throw new ArgumentOutOfRangeException(nameof(stride), "線帶剖面數必須介於 1 與 4096。");
            }
            _ = NativeInspector.AbiVersion;
            var buffer = new MeasurementMethods.Point[MaximumSampleCapacity];
            NativeMethods.Check(MeasurementMethods.SampleBandEdges(image.Handle, new NativeMethods.Rect { X = band.X, Y = band.Y, Width = band.Width, Height = band.Height }, (int)axis, (int)polarity, minimumGradient, stride, buffer, buffer.Length, out int count));
            PointF[] sampled = ReadSamplePoints(buffer, count);

            if(sampled.Length < minimumSamples)
            {
                return new LineEdgeMeasurement(Array.AsReadOnly(sampled), sampled.Length, 0, null, null, null, null, false);
            }
            LineFit  initial        = FitLine(sampled);
            double[] residuals      = LineResiduals(sampled, initial);
            double   medianResidual = Median(residuals);
            double   limit          = Math.Max(3 * MedianAbsoluteDeviation(residuals), 0.5);
            var      retained       = new List<PointF>(sampled.Length);
            int      rejected       = 0;

            for(int i = 0; i < sampled.Length; i++)
            {
                // 先以殘差中位數置中，避免初擬合的整體偏移讓正常點全被剔除。
                if(Math.Abs(residuals[i] - medianResidual) > limit)
                {
                    rejected++;
                }
                else
                {
                    retained.Add(sampled[i]);
                }
            }
            PointF[] inliers = retained.ToArray();

            if(inliers.Length < minimumSamples)
            {
                return new LineEdgeMeasurement(Array.AsReadOnly(inliers), inliers.Length, rejected, null, null, null, null, false);
            }
            LineFit  fit            = FitLine(inliers);
            double[] finalResiduals = LineResiduals(inliers, fit);
            double   angle          = Math.Atan2(fit.DirectionY, fit.DirectionX) * 180 / Math.PI;

            while(angle <= -90)
                angle += 180;

            while(angle > 90)
                angle -= 180;
            return new LineEdgeMeasurement(Array.AsReadOnly(inliers), inliers.Length, rejected, fit, angle, fit.RmsErrorPx, finalResiduals.Max(), true);
        }

        /// <summary>將原生緩衝區中已確認數量的有限像素座標複製為受唯讀包裝的點陣列。</summary>
        private static PointF[] ReadSamplePoints(MeasurementMethods.Point[] points, int count)
        {
            if(count < 0 || count > points.Length)
            {
                throw new InvalidDataException("Native geometry sampler returned an invalid point count.");
            }
            var result = new PointF[count];

            for(int i = 0; i < count; i++)
            {
                float x = points[i].X, y = points[i].Y;

                if(!float.IsFinite(x) || !float.IsFinite(y))
                {
                    throw new InvalidDataException("Native geometry sampler returned a nonfinite point.");
                }
                result[i] = new PointF(x, y);
            }
            return result;
        }

        /// <summary>計算點到擬合圓周的絕對徑向殘差。</summary>
        private static double[] CircleResiduals(PointF[] points, CircleFit fit)
        {
            var residuals = new double[points.Length];

            for(int i = 0; i < points.Length; i++)
                residuals[i] = Math.Abs(Math.Sqrt(Math.Pow(points[i].X - fit.CenterX, 2) + Math.Pow(points[i].Y - fit.CenterY, 2)) - fit.RadiusPx);
            return residuals;
        }

        /// <summary>計算點到單位方向擬合線的絕對垂直距離。</summary>
        private static double[] LineResiduals(PointF[] points, LineFit fit)
        {
            var residuals = new double[points.Length];

            for(int i = 0; i < points.Length; i++)
                residuals[i] = Math.Abs(-fit.DirectionY * (points[i].X - fit.PointX) + fit.DirectionX * (points[i].Y - fit.PointY));
            return residuals;
        }

        /// <summary>回傳排序後資料的中位數，偶數筆時取中央兩值平均。</summary>
        private static double Median(double[] values)
        {
            var sorted = (double[])values.Clone();
            Array.Sort(sorted);
            int middle = sorted.Length / 2;
            return (sorted.Length & 1) == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
        }

        /// <summary>計算殘差相對其中位數的中位絕對偏差。</summary>
        private static double MedianAbsoluteDeviation(double[] residuals)
        {
            double median     = Median(residuals);
            var    deviations = new double[residuals.Length];

            for(int i = 0; i < residuals.Length; i++)
                deviations[i] = Math.Abs(residuals[i] - median);
            return Median(deviations);
        }

        private static MeasurementMethods.Point[] CopyPoints(PointF[] points)
        {
            var input = new MeasurementMethods.Point[points.Length];

            for(int i = 0; i < points.Length; i++)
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

        [DllImport(Library, EntryPoint = "vp_template_locate", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Locate(ImageHandle candidate, ImageHandle reference, in NativeMethods.Rect search, in NativeMethods.Rect pattern, double minimumScore, double minimumPeakGap, out Template result);

        [DllImport(Library, EntryPoint = "vp_caliper_measure", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Caliper(ImageHandle image, in NativeMethods.Rect roi, int axis, int firstPolarity, double minimumGradient, int measurePair, out CaliperResult result);

        /// <summary>在影像像素座標中放射取樣，並將次像素邊緣點寫入呼叫端提供的固定容量陣列。</summary>
        [DllImport(Library, EntryPoint = "vp_sample_radial_edges", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int SampleRadialEdges(ImageHandle image, double centerX, double centerY, double minimumRadius, double maximumRadius, int rayCount, int polarity, double minimumGradient, [Out] Point[] points, int capacity, out int outputCount);

        /// <summary>在 ROI 內逐列或逐欄取樣，並將次像素邊緣點寫入呼叫端提供的固定容量陣列。</summary>
        [DllImport(Library, EntryPoint = "vp_sample_band_edges", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int SampleBandEdges(ImageHandle image, in NativeMethods.Rect roi, int axis, int polarity, double minimumGradient, int stride, [Out] Point[] points, int capacity, out int outputCount);

        [DllImport(Library, EntryPoint = "vp_fit_line", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int FitLine([In] Point[] points, int count, out Line fit);

        [DllImport(Library, EntryPoint = "vp_fit_circle", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int FitCircle([In] Point[] points, int count, out Circle fit);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Template
        {
            public int    X,     Y, Width, Height;
            public double Score, RunnerUpScore;
            public int    HasRunnerUp;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct CaliperResult
        {
            public double FirstPosition, FirstGradient, SecondPosition, SecondGradient, Distance;
            public int    HasSecond;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Point
        {
            public float X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Line
        {
            public double X, Y, Dx, Dy, Rms;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Circle
        {
            public double X, Y, Radius, Rms;
        }
    }
}
