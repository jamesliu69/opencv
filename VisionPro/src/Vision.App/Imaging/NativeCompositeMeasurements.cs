using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace VisionPro
{
    /// <summary>環形物件的擬合圓（原始影像 px）；壁厚為擬合雙圓的幾何推論，非逐點實測。</summary>
    internal sealed record RingMeasurement(CircleFit Outer, CircleFit Inner, double ConcentricityPx, double MinimumWallPx, double MaximumWallPx)
    {
        internal double OuterDiameterPx { get => Outer.RadiusPx * 2; }
        internal double InnerDiameterPx { get => Inner.RadiusPx * 2; }
    }

    internal sealed record EdgeLineSettings(Roi                    Region,  CaliperAxis Axis, EdgePolarity Polarity, double MinimumGradient, int Samples, double MaximumRmsPx);
    internal readonly record struct MeasurementSegment(PlanarPoint Start,   PlanarPoint End);
    internal sealed record EdgeLineMeasurement(MeasurementSegment  Segment, LineFit     Fit, PlanarPoint[] Samples);

    /// <summary>有限線段最短距離、中心間距、無方向夾角（0–90°）。平行／重疊無唯一交點。</summary>
    internal sealed record SegmentComparison(string Unit, double MinimumDistance, double MidpointDistance, double AngleDegrees, PlanarPoint? LineIntersection, PlanarPoint? SegmentIntersection);

    internal sealed record EdgePairMeasurement(EdgeLineMeasurement First, EdgeLineMeasurement Second, SegmentComparison Geometry);

    /// <summary>外輪廓減孔的多邊形面積；輪廓是原始像素中心座標，並非前景像素計數。</summary>
    internal sealed record ContourAreaMeasurement(string Unit, double Area, double OuterArea, double HoleArea, int HoleCount, PlanarPoint[][] Contours);

    internal static class NativeCompositeMeasurements
    {
        internal static RingMeasurement MeasureRing(VisionImage image, Roi? roi, double threshold, bool dark, int minimumArea, double maximumRmsPx)
        {
            ArgumentNullException.ThrowIfNull(image);
            _ = NativeInspector.AbiVersion;
            var region = Region(image, roi);
            NativeMethods.Check(CompositeMethods.Ring(image.Handle, in region, threshold, dark ? 1 : 0, minimumArea, maximumRmsPx, out var result));
            CircleFit Convert(CompositeMethods.Circle c) => new(c.X, c.Y, c.Radius, c.Rms);
            var ring = new RingMeasurement(Convert(result.Outer), Convert(result.Inner), result.Concentricity, result.MinimumWall, result.MaximumWall);

            if(!ValidCircle(ring.Outer) || !ValidCircle(ring.Inner) || !double.IsFinite(ring.ConcentricityPx) || ring.ConcentricityPx < 0 || !double.IsFinite(ring.MinimumWallPx) || ring.MinimumWallPx <= 0 || !double.IsFinite(ring.MaximumWallPx) || ring.MaximumWallPx < ring.MinimumWallPx)
            {
                throw new InvalidDataException("原生環形量測結果無效。");
            }
            return ring;
        }

        private static bool ValidCircle(CircleFit c) => double.IsFinite(c.CenterX) && double.IsFinite(c.CenterY) && double.IsFinite(c.RadiusPx) && c.RadiusPx > 0 && double.IsFinite(c.RmsErrorPx) && c.RmsErrorPx >= 0;

        /// <summary>
        ///     將矩形 ROI 沿垂直於掃描軸方向分為不重疊 strips；
        ///     每 strip 必須找到唯一指定極性 subpixel edge，取 strip 中心及邊緣位置。
        ///     PCA 擬合後以實際採樣點的投影極值建立有限線段；RMS 以 px 計。
        /// </summary>
        internal static EdgeLineMeasurement MeasureEdgeLine(VisionImage image, EdgeLineSettings settings)
        {
            ArgumentNullException.ThrowIfNull(image);
            ArgumentNullException.ThrowIfNull(settings);
            var r = settings.Region;

            if(r is null || !r.Fits(image.Width, image.Height) || !Enum.IsDefined(settings.Axis) || !Enum.IsDefined(settings.Polarity) || settings.Samples is < 3 or > 64 || !double.IsFinite(settings.MinimumGradient) || settings.MinimumGradient <= 0 || settings.MinimumGradient > (image.BitDepth == 16 ? 65535 : 255) || !double.IsFinite(settings.MaximumRmsPx) || settings.MaximumRmsPx <= 0 || settings.MaximumRmsPx > 16384)
            {
                throw new ArgumentException("邊緣線量測 ROI、極性、梯度、取樣數或 RMS 無效。");
            }
            bool horizontal    = settings.Axis == CaliperAxis.Horizontal;
            int  perpendicular = horizontal ? r.Height : r.Width;

            if((horizontal ? r.Width : r.Height) < 4 || perpendicular < settings.Samples)
            {
                throw new ArgumentException("邊緣線取樣需要足夠的掃描長度和獨立 strips。");
            }
            var samples   = new PlanarPoint[settings.Samples];
            var fitPoints = new PointF[samples.Length];

            for(int i = 0; i < samples.Length; i++)
            {
                int    start  = perpendicular * i       / samples.Length;
                int    end    = perpendicular * (i + 1) / samples.Length;
                var    strip  = horizontal ? new Roi(r.X, r.Y + start, r.Width, end - start) : new Roi(r.X + start, r.Y, end - start, r.Height);
                var    edge   = NativeMeasurementTools.MeasureCaliper(image, strip, settings.Axis, settings.Polarity, settings.MinimumGradient).First;
                double center = (start + end - 1) / 2.0;
                var    point  = horizontal ? new PlanarPoint(edge.PositionPx, r.Y + center) : new PlanarPoint(r.X + center, edge.PositionPx);

                if(!Finite(point) || point.X < r.X || point.Y < r.Y || point.X >= r.X + r.Width || point.Y >= r.Y + r.Height)
                {
                    throw new InvalidDataException("邊緣取樣點超出 ROI。");
                }
                samples[i]   = point;
                fitPoints[i] = new PointF((float)point.X, (float)point.Y);
            }
            var fit = NativeMeasurementTools.FitLine(fitPoints);

            if(!double.IsFinite(fit.RmsErrorPx) || fit.RmsErrorPx < 0 || fit.RmsErrorPx > settings.MaximumRmsPx)
            {
                throw new InvalidDataException("邊緣線擬合超出允許 RMS。");
            }
            var origin    = new PlanarPoint(fit.PointX,     fit.PointY);
            var direction = new PlanarPoint(fit.DirectionX, fit.DirectionY);

            if(!Finite(origin) || !Finite(direction) || Math.Abs(Length(direction) - 1) > 1e-6)
            {
                throw new InvalidDataException("邊緣線擬合方向無效。");
            }
            double[] projections = samples.Select(p => Dot(Subtract(p, origin), direction)).ToArray();
            var      segment     = new MeasurementSegment(Add(origin, Scale(direction, projections.Min())), Add(origin, Scale(direction, projections.Max())));
            ValidateSegment(segment);

            // Fitted endpoints must remain inside the image; do not extrapolate a clipped fit.
            if(!InsideImage(image, segment.Start) || !InsideImage(image, segment.End))
            {
                throw new InvalidDataException("擬合線段超出影像。");
            }
            return new EdgeLineMeasurement(segment, fit, samples);
        }

        internal static EdgePairMeasurement MeasureEdgePair(VisionImage image, EdgeLineSettings first, EdgeLineSettings second, PlanarModel? planar = null)
        {
            ArgumentNullException.ThrowIfNull(image);
            CheckDimensions(image, planar);
            var a = MeasureEdgeLine(image, first);
            var b = MeasureEdgeLine(image, second);

            if(planar is not null)
            {
                // All actual supporting samples, not only the fitted endpoints, must be calibrated.
                foreach(var p in a.Samples.Concat(b.Samples))
                    _ = planar.Map(p);
            }
            return new EdgePairMeasurement(a, b, CompareSegments(a.Segment, b.Segment, planar));
        }

        /// <summary>
        ///     若提供已驗證適用的 PlanarModel，先映射所有端點，再計算 mm 幾何。
        ///     LineIntersection 是延伸直線交點，可能在觀測線段之外，不代表實際邊緣存在。
        ///     SegmentIntersection 只在有限線段有唯一交點時回傳。平行／近乎平行無延伸交點。
        /// </summary>
        internal static SegmentComparison CompareSegments(MeasurementSegment first, MeasurementSegment second, PlanarModel? planar = null)
        {
            ValidateSegment(first);
            ValidateSegment(second);

            if(planar is not null)
            {
                first  = new MeasurementSegment(planar.Map(first.Start),  planar.Map(first.End));
                second = new MeasurementSegment(planar.Map(second.Start), planar.Map(second.End));
                ValidateSegment(first);
                ValidateSegment(second);
            }
            PlanarPoint  p                = first.Start;
            PlanarPoint  q                = second.Start;
            PlanarPoint  u                = Subtract(first.End,  p);
            PlanarPoint  v                = Subtract(second.End, q);
            PlanarPoint  delta            = Subtract(q,          p);
            double       ul               = Length(u), vl = Length(v);
            double       cross            = Cross(u, v);
            double       angle            = Math.Atan2(Math.Abs(cross), Math.Abs(Dot(u, v))) * 180 / Math.PI;
            PlanarPoint? lineIntersection = null, segmentIntersection = null;
            double       min              = Math.Min(Math.Min(PointDistance(first.Start, second), PointDistance(first.End, second)), Math.Min(PointDistance(second.Start, first), PointDistance(second.End, first)));

            if(cross != 0)
            {
                double t = Cross(delta, v) / cross;
                double s = Cross(delta, u) / cross;

                if(Math.Abs(cross) > 1e-8 * ul * vl)
                {
                    PlanarPoint point = Add(p, Scale(u, t));

                    if(Finite(point))
                    {
                        lineIntersection = point;
                    }
                }

                if(t >= 0 && t <= 1 && s >= 0 && s <= 1)
                {
                    PlanarPoint point = Add(p, Scale(u, t));

                    if(!Finite(point))
                    {
                        throw new InvalidDataException("線段交點無效。");
                    }
                    segmentIntersection = point;
                    min                 = 0;
                }
            }
            double midpoint = Length(Subtract(Add(first.Start, Scale(u, .5)), Add(second.Start, Scale(v, .5))));

            if(!double.IsFinite(min) || !double.IsFinite(midpoint) || !double.IsFinite(angle))
            {
                throw new InvalidDataException("複合線段量測無效。");
            }
            return new SegmentComparison(planar is null ? "px" : "mm", min, midpoint, angle, lineIntersection, segmentIntersection);
        }

        /// <summary>
        ///     外輪廓減孔輪廓的多邊形面積。mm² 必須映射每一輪廓頂點，
        ///     並由 PlanarModel 驗證凸包、簡單多邊形及投影；不以 px² 乘固定比例。
        ///     呼叫端應先驗證校正版本、影像平面及有效期限。
        /// </summary>
        internal static ContourAreaMeasurement MeasureContourArea(VisionImage image, Roi? roi, double threshold, bool dark, int minimumArea, PlanarModel? planar = null)
        {
            ArgumentNullException.ThrowIfNull(image);
            CheckDimensions(image, planar);
            _ = NativeInspector.AbiVersion;
            NativeMethods.Rect region = Region(image, roi);
            int                status = CompositeMethods.Contours(image.Handle, in region, threshold, dark ? 1 : 0, minimumArea, out CompositeContourHandle handle, out int count);

            using(handle)
            {
                NativeMethods.Check(status);

                if(handle.IsInvalid || count is < 1 or > 65)
                {
                    throw new InvalidDataException("原生輪廓數無效。");
                }
                PlanarPoint[][] contours = new PlanarPoint[count][];
                double[]        areas    = new double[count];
                int             total    = 0;

                for(int i = 0; i < count; i++)
                {
                    NativeMethods.Check(CompositeMethods.Info(handle, i, out int length, out double area));

                    if(length is < 3 or > 2048 || !double.IsFinite(area) || area <= 0 || (total += length) > 8192)
                    {
                        throw new InvalidDataException("原生輪廓點數或面積無效。");
                    }
                    CompositeMethods.Point[] raw = new CompositeMethods.Point[length];
                    NativeMethods.Check(CompositeMethods.Copy(handle, i, raw, raw.Length));
                    PlanarPoint[] points = raw.Select(p => new PlanarPoint(p.X, p.Y)).ToArray();

                    if(points.Any(p => !InsideImage(image, p) || p.X < region.X || p.X >= region.X + region.Width || p.Y < region.Y || p.Y >= region.Y + region.Height))
                    {
                        throw new InvalidDataException("原生輪廓點超出 ROI。");
                    }
                    contours[i] = points;
                    areas[i]    = planar is null ? area : planar.Area(points);
                }
                double holes = areas.Skip(1).Sum();
                double net   = areas[0] - holes;

                if(!double.IsFinite(net) || net <= 0)
                {
                    throw new InvalidDataException("輪廓扣除孔洞後面積無效。");
                }
                return new ContourAreaMeasurement(planar is null ? "px²" : "mm²", net, areas[0], holes, count - 1, contours);
            }
        }

        private static NativeMethods.Rect Region(VisionImage image, Roi? roi)
        {
            Roi r = roi ?? new Roi(0, 0, image.Width, image.Height);

            if(!r.Fits(image.Width, image.Height))
            {
                throw new ArgumentException("量測 ROI 超出影像。", nameof(roi));
            }
            return new NativeMethods.Rect { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height };
        }

        private static void CheckDimensions(VisionImage image, PlanarModel? planar)
        {
            if(planar is not null && (planar.Width != image.Width || planar.Height != image.Height))
            {
                throw new InvalidDataException("平面校正與影像尺寸不符。");
            }
        }

        private static bool InsideImage(VisionImage image, PlanarPoint p) => Finite(p) && p.X >= 0 && p.Y >= 0 && p.X <= image.Width - 1 && p.Y <= image.Height - 1;

        private static bool Finite(PlanarPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

        private static void ValidateSegment(MeasurementSegment segment)
        {
            if(!Finite(segment.Start) || !Finite(segment.End) || Math.Abs(segment.Start.X) > 1e7 || Math.Abs(segment.Start.Y) > 1e7 || Math.Abs(segment.End.X) > 1e7 || Math.Abs(segment.End.Y) > 1e7 || Length(Subtract(segment.End, segment.Start)) <= 1e-8)
            {
                throw new ArgumentException("線段點座標或長度無效。");
            }
        }

        private static double PointDistance(PlanarPoint p, MeasurementSegment segment)
        {
            PlanarPoint direction = Subtract(segment.End, segment.Start);
            double      t         = Math.Clamp(Dot(Subtract(p, segment.Start), direction) / Dot(direction, direction), 0, 1);
            return Length(Subtract(p, Add(segment.Start, Scale(direction, t))));
        }

        private static PlanarPoint Add(PlanarPoint      a, PlanarPoint b) => new(a.X + b.X, a.Y + b.Y);
        private static PlanarPoint Subtract(PlanarPoint a, PlanarPoint b) => new(a.X - b.X, a.Y - b.Y);
        private static PlanarPoint Scale(PlanarPoint    p, double      f) => new(p.X * f, p.Y * f);
        private static double      Dot(PlanarPoint      a, PlanarPoint b) => a.X * b.X + a.Y * b.Y;
        private static double      Cross(PlanarPoint    a, PlanarPoint b) => a.X * b.Y - a.Y * b.X;
        private static double      Length(PlanarPoint   p) => double.Hypot(p.X, p.Y);
    }

    internal sealed class CompositeContourHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public CompositeContourHandle() : base(true)
        {
        }

        protected override bool ReleaseHandle()
        {
            CompositeMethods.Release(handle);
            return true;
        }
    }

    internal static class CompositeMethods
    {
        private const string Library = "VisionPro.Native.dll";

        [DllImport(Library, EntryPoint = "vp_measure_ring", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Ring(ImageHandle image, in NativeMethods.Rect roi, double threshold, int dark, int minimumArea, double maximumRms, out RingResult result);

        [DllImport(Library, EntryPoint = "vp_composite_contours", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Contours(ImageHandle image, in NativeMethods.Rect roi, double threshold, int dark, int minimumArea, out CompositeContourHandle contours, out int count);

        [DllImport(Library, EntryPoint = "vp_composite_contour_info", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Info(CompositeContourHandle contours, int index, out int pointCount, out double area);

        [DllImport(Library, EntryPoint = "vp_composite_contour_copy", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int Copy(CompositeContourHandle contours, int index, [Out] Point[] points, int capacity);

        [DllImport(Library, EntryPoint = "vp_composite_contours_release", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void Release(IntPtr contours);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Circle
        {
            public double X, Y, Radius, Rms;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RingResult
        {
            public Circle Outer,         Inner;
            public double Concentricity, MinimumWall, MaximumWall;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Point
        {
            public float X, Y;
        }
    }
}
