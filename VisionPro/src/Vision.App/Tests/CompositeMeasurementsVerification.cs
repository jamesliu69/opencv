using System.Buffers.Binary;

namespace VisionPro
{
    /// <summary>Native ring/contour and actual multi-strip caliper geometry in the original pixel plane.</summary>
    internal static class CompositeMeasurementsVerification
    {
        internal static void Run()
        {
            Ring();
            Edges();
            ContourArea();
            Console.WriteLine("PASS composite ring, subpixel edge lines, finite segment geometry and planar contour area");
        }

        private static void Ring()
        {
            const int w      = 80, h = 70;
            using var image  = Mono16(w, h, (x, y) => (x - 38) * (x - 38) + (y - 35) * (y - 35) <= 625 && (x - 41) * (x - 41) + (y - 31) * (y - 31) > 100 ? (ushort)30001 : (ushort)30000);
            var       roi    = new Roi(8, 5, 64, 60);
            var       result = NativeCompositeMeasurements.MeasureRing(image, roi, 30000.5, false, 100, 1);
            Near(result.Outer.CenterX,                        38, .15);
            Near(result.Outer.CenterY,                        35, .15);
            Near(result.Inner.CenterX,                        41, .15);
            Near(result.Inner.CenterY,                        31, .15);
            Near(result.OuterDiameterPx,                      50, 1.5);
            Near(result.InnerDiameterPx,                      20, 1.5);
            Near(result.ConcentricityPx,                      5,  .2);
            Near(result.MaximumWallPx - result.MinimumWallPx, 2 * result.ConcentricityPx);
            Require(result.Outer.RmsErrorPx <= 1 && result.Inner.RmsErrorPx <= 1, "雙圓 RMS");
            Reject(() => NativeCompositeMeasurements.MeasureRing(image, roi,                    30000.5, false, 100, .001),       "RMS 超差");
            Reject(() => NativeCompositeMeasurements.MeasureRing(image, new Roi(20, 5, 50, 60), 30000.5, false, 100, 1),          "環形被裁切");
            Reject(() => NativeCompositeMeasurements.MeasureRing(image, roi,                    30000.5, false, 100, double.NaN), "非有限 RMS");
        }

        private static void Edges()
        {
            const int w      = 64, h = 48;
            using var image  = Mono16(w, h, (x, y) => x >= 20 && x < 40 ? (ushort)30001 : (ushort)30000);
            var       first  = new EdgeLineSettings(new Roi(10, 5, 20, 30), CaliperAxis.Horizontal, EdgePolarity.Rising,  .5, 6, .01);
            var       second = new EdgeLineSettings(new Roi(30, 5, 20, 30), CaliperAxis.Horizontal, EdgePolarity.Falling, .5, 6, .01);
            var       pair   = NativeCompositeMeasurements.MeasureEdgePair(image, first, second);
            Require(pair.Geometry.Unit == "px" && pair.First.Samples.Length == 6 && pair.Second.Samples.Length == 6, "量測單位／取樣數");

            foreach(var p in pair.First.Samples)
                Near(p.X, 19.5);

            foreach(var p in pair.Second.Samples)
                Near(p.X, 39.5);
            Near(pair.Geometry.MinimumDistance,  20);
            Near(pair.Geometry.MidpointDistance, 20);
            Near(pair.Geometry.AngleDegrees,     0);
            Near(pair.First.Fit.RmsErrorPx,      0);
            Require(pair.Geometry.LineIntersection is null && pair.Geometry.SegmentIntersection is null, "平行邊無唯一交點");
            var model = Model(w, h, p => new PlanarPoint(.2 * p.X + 5, .5 * p.Y - 2));
            var world = NativeCompositeMeasurements.MeasureEdgePair(image, first, second, model);
            Require(world.Geometry.Unit == "mm", "世界單位");
            Near(world.Geometry.MinimumDistance,  4);
            Near(world.Geometry.MidpointDistance, 4);
            Near(world.Geometry.AngleDegrees,     0);
            Reject(() => NativeCompositeMeasurements.MeasureEdgeLine(image, first with { Polarity = EdgePolarity.Falling }), "錯誤極性");
            Reject(() => NativeCompositeMeasurements.MeasureEdgeLine(image, first with { Samples = 31 }),                    "取樣不足");
            Reject(() => NativeCompositeMeasurements.MeasureEdgeLine(image, first with { Region = new Roi(0, 0, 65, 30) }),  "越界");

            // Each scan line is straight locally, but the fitted aggregate is not straight.
            using var crooked = Mono16(w, h, (x, y) => x >= (y == 20 ? 24 : 20) ? (ushort)30001 : (ushort)30000);
            Reject(() => NativeCompositeMeasurements.MeasureEdgeLine(crooked, first with { Samples = 30, MaximumRmsPx = .01 }), "歪曲線擬合超差");

            // Two rising edges in every strip are ambiguous.
            using var multiple = Mono16(w, h, (x, y) => x >= 14 && x < 18 || x >= 22 && x < 26 ? (ushort)30001 : (ushort)30000);
            Reject(() => NativeCompositeMeasurements.MeasureEdgeLine(multiple, first), "多邊緣歧義");
            var                horizontal = new MeasurementSegment(new PlanarPoint(5, 10), new PlanarPoint(25, 10));
            MeasurementSegment vertical   = new(new PlanarPoint(15,                   5), new PlanarPoint(15,  25));
            SegmentComparison  cross      = NativeCompositeMeasurements.CompareSegments(horizontal, vertical);
            Near(cross.AngleDegrees,    90);
            Near(cross.MinimumDistance, 0);
            Require(cross.SegmentIntersection is { } point && point == new PlanarPoint(15, 10) && cross.LineIntersection == cross.SegmentIntersection, "有限線段交點");
            SegmentComparison extended = NativeCompositeMeasurements.CompareSegments(horizontal, new MeasurementSegment(new PlanarPoint(15, 20), new PlanarPoint(15, 30)));
            Near(extended.MinimumDistance, 10);
            Require(extended.LineIntersection == new PlanarPoint(15, 10) && extended.SegmentIntersection is null, "延伸交點不可冒充實際交點");
            SegmentComparison overlap = NativeCompositeMeasurements.CompareSegments(horizontal, new MeasurementSegment(new PlanarPoint(15, 10), new PlanarPoint(35, 10)));
            Near(overlap.MinimumDistance, 0);
            Require(overlap.LineIntersection is null && overlap.SegmentIntersection is null, "重疊無唯一交點");
            PlanarModel       shear      = Model(w, h, p => new PlanarPoint(2 * p.X + p.Y, 3 * p.Y));
            SegmentComparison worldCross = NativeCompositeMeasurements.CompareSegments(horizontal, vertical, shear);
            Near(worldCross.AngleDegrees,                 Math.Atan2(3, 1) * 180 / Math.PI);
            Near(worldCross.SegmentIntersection!.Value.X, 40);
            Near(worldCross.SegmentIntersection!.Value.Y, 30);
            Reject(() => NativeCompositeMeasurements.CompareSegments(horizontal, new MeasurementSegment(new PlanarPoint(0,          0), new PlanarPoint(0,  0))), "退化線段");
            Reject(() => NativeCompositeMeasurements.CompareSegments(horizontal, new MeasurementSegment(new PlanarPoint(double.NaN, 0), new PlanarPoint(1,  1))), "非法線段");
            PlanarModel narrow = NativePlanarCalibration.Solve(w, h, new[] { new PlanarPoint(20,                                    0), new PlanarPoint(50, 0), new PlanarPoint(50, 47), new PlanarPoint(20, 47) }.Select(p => new PlanarCorrespondence(p, p)).ToArray());
            Reject(() => NativeCompositeMeasurements.MeasureEdgePair(image, first, second, narrow), "支撐點超出校正凸包");
        }

        private static void ContourArea()
        {
            const int              w     = 40, h = 35;
            using VisionImage      image = Mono16(w, h, (x, y) => x >= 10 && x <= 29 && y >= 10 && y <= 24 && !(x >= 16 && x <= 20 && y >= 15 && y <= 19) ? (ushort)30001 : (ushort)30000);
            Roi                    roi   = new(5, 5, 30, 25);
            ContourAreaMeasurement pixel = NativeCompositeMeasurements.MeasureContourArea(image, roi, 30000.5, false, 10);
            Require(pixel.Unit == "px²" && pixel.HoleCount == 1 && pixel.Contours.Length == 2 && pixel.Contours[0].Length == 4 && pixel.Contours[1].Length == 8, "輪廓點／孔洞");
            Near(pixel.OuterArea, 266);
            Near(pixel.HoleArea,  34);
            Near(pixel.Area,      232);
            PlanarModel            scaled = Model(w, h, p => new PlanarPoint(.2 * p.X + 5, .5 * p.Y - 2));
            ContourAreaMeasurement world  = NativeCompositeMeasurements.MeasureContourArea(image, roi, 30000.5, false, 10, scaled);
            Require(world.Unit == "mm²", "輪廓世界單位");
            Near(world.Area,      23.2);
            Near(world.OuterArea, 26.6);
            Near(world.HoleArea,  3.4);
            Require(world.Contours[0].SequenceEqual(pixel.Contours[0]), "疊圖輪廓原圖座標");

            // Non-affine homography: compare to independently transformed known vertices,
            // not a scalar area conversion or the measured contour-derived coordinates.
            static PlanarPoint Project(PlanarPoint p) => new(p.X / (1 + .01 * p.X), p.Y / (1 + .01 * p.X));
            PlanarModel            perspective = Model(w, h, Project);
            ContourAreaMeasurement projected   = NativeCompositeMeasurements.MeasureContourArea(image, roi, 30000.5, false, 10, perspective);
            PlanarPoint[]          outer       = [new(10, 10), new(29, 10), new(29, 24), new(10, 24)];

            PlanarPoint[] hole =
            [
                new(15, 15), new(16, 14), new(20, 14), new(21, 15),
                new(21, 19), new(20, 20), new(16, 20), new(15, 19),
            ];

            static double PolygonArea(PlanarPoint[] points)
            {
                PlanarPoint[] mapped = points.Select(Project).ToArray();
                return Math.Abs(Enumerable.Range(0, mapped.Length).Sum(i => mapped[i].X * mapped[(i + 1) % mapped.Length].Y - mapped[i].Y * mapped[(i + 1) % mapped.Length].X)) / 2;
            }

            Near(projected.Area, PolygonArea(outer) - PolygonArea(hole));
            Reject(() => NativeCompositeMeasurements.MeasureContourArea(image, new Roi(10, 5, 25, 25), 30000.5, false, 10), "輪廓裁切");
            PlanarModel narrow = NativePlanarCalibration.Solve(w, h, new[] { new PlanarPoint(11, 0), new PlanarPoint(39, 0), new PlanarPoint(39, 34), new PlanarPoint(11, 34) }.Select(p => new PlanarCorrespondence(p, p)).ToArray());
            Reject(() => NativeCompositeMeasurements.MeasureContourArea(image, roi, 30000.5, false, 10, narrow), "輪廓超出校正凸包");
        }

        private static PlanarModel Model(int width, int height, Func<PlanarPoint, PlanarPoint> map)
        {
            PlanarPoint[] points = [new(0, 0), new(width - 1, 0), new(width - 1, height - 1), new(0, height - 1)];
            return NativePlanarCalibration.Solve(width, height, points.Select(p => new PlanarCorrespondence(p, map(p))).ToArray());
        }

        private static VisionImage Mono16(int width, int height, Func<int, int, ushort> value)
        {
            int    stride = width           * 2 + 8;
            byte[] bytes  = new byte[stride * height];

            for(int y = 0; y < height; y++)
            {
                for(int x = 0; x < width; x++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(y * stride + x * 2, 2), value(x, y));
                }
            }
            return NativeInspector.FromSamples(bytes, width, height, stride, PixelFormatKind.Mono16);
        }

        private static void Near(double actual, double expected, double tolerance = 1e-6) => Require(double.IsFinite(actual) && Math.Abs(actual - expected) <= tolerance, $"真值 {expected:R}，實際 {actual:R}");

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("複合量測：" + message);
            }
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception error) when(error is ArgumentException or InvalidDataException)
            {
                return;
            }
            throw new InvalidDataException("複合量測未拒絕：" + message);
        }
    }
}
