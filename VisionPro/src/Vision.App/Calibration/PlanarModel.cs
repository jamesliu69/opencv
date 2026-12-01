namespace VisionPro
{
    internal enum PlanarImagePlane
    {
        Raw         = 0,
        Undistorted = 1,
    }

    internal sealed record PlanarStandard(string Id, PlanarPoint StartPixel, PlanarPoint EndPixel, double KnownMm, double ToleranceMm);

    internal sealed record PlanarStandardResult(PlanarStandard Standard, double MeasuredMm)
    {
        internal double ErrorMm { get => MeasuredMm - Standard.KnownMm; }
        internal bool   Passed  { get => Math.Abs(ErrorMm) <= Standard.ToleranceMm; }
    }

    /// <summary>不可變的像素至同一實體平面 mm 映射，只允許校正點凸包內插值。</summary>
    internal sealed class PlanarModel
    {
        private readonly PlanarPoint[]          _hull;
        private readonly double[]               _matrix;
        private readonly PlanarCorrespondence[] _points;

        internal PlanarModel(int width, int height, double[] matrix, double rmsMm, double maximumErrorMm, PlanarCorrespondence[] points)
        {
            ArgumentNullException.ThrowIfNull(matrix);
            ArgumentNullException.ThrowIfNull(points);

            if(width is < 2 or > 16384 || height is < 2 or > 16384 || (long)width * height > 40000000 || matrix.Length != 9 || !matrix.All(double.IsFinite) || !double.IsFinite(rmsMm) || rmsMm < 0 || !double.IsFinite(maximumErrorMm) || maximumErrorMm < 0 || rmsMm > maximumErrorMm + 1e-10 || points.Length is < 4 or > 512)
            {
                throw new InvalidDataException("平面校正模型或誤差無效。");
            }
            Width          = width;
            Height         = height;
            _matrix        = (double[])matrix.Clone();
            _points        = (PlanarCorrespondence[])points.Clone();
            RmsMm          = rmsMm;
            MaximumErrorMm = maximumErrorMm;

            foreach(var point in _points)
                if(!ValidPixel(point.Pixel) || !Finite(point.World) || Math.Abs(point.World.X) > 1e6 || Math.Abs(point.World.Y) > 1e6)
                {
                    throw new InvalidDataException("校正對應點超出有效範圍。");
                }
            _hull = Hull(_points.Select(p => p.Pixel));

            if(_hull.Length < 3)
            {
                throw new InvalidDataException("校正點沒有有效的平面凸包。");
            }
            var denominators = _hull.Select(p => Denominator(p)).ToArray();

            if(denominators.Any(d => Math.Sign(d) != Math.Sign(denominators[0])))
            {
                throw new InvalidDataException("校正區內存在投影奇異點。");
            }
            double[] errors = _points.Select(p => DistanceBetween(Project(p.Pixel), p.World)).ToArray();
            double   rms    = Math.Sqrt(errors.Average(e => e * e));

            if(!NearlyEqual(rms, RmsMm) || !NearlyEqual(errors.Max(), MaximumErrorMm))
            {
                throw new InvalidDataException("平面校正誤差與對應點不一致。");
            }
        }

        internal int                    Width          { get; }
        internal int                    Height         { get; }
        internal double[]               Matrix         { get => (double[])_matrix.Clone(); }
        internal PlanarCorrespondence[] Points         { get => (PlanarCorrespondence[])_points.Clone(); }
        internal PlanarPoint[]          ValidHull      { get => (PlanarPoint[])_hull.Clone(); }
        internal double                 RmsMm          { get; }
        internal double                 MaximumErrorMm { get; }

        internal bool Contains(PlanarPoint pixel)
        {
            if(!ValidPixel(pixel))
            {
                return false;
            }

            for(int i = 0; i < _hull.Length; i++)
            {
                var a = _hull[i];
                var b = _hull[(i + 1) % _hull.Length];

                if(Cross(a, b, pixel) < -1e-7 * DistanceBetween(a, b))
                {
                    return false;
                }
            }
            return true;
        }

        internal PlanarPoint Map(PlanarPoint pixel)
        {
            if(!Contains(pixel))
            {
                throw new InvalidDataException("量測點超出校正點凸包，禁止外插。");
            }
            return Project(pixel);
        }

        internal double Distance(PlanarPoint first, PlanarPoint second) => DistanceBetween(Map(first), Map(second));

        /// <summary>簡單封閉多邊形的實體平面面積；依序輸入不同頂點，不重複首點。</summary>
        internal double Area(PlanarPoint[] polygon)
        {
            ArgumentNullException.ThrowIfNull(polygon);

            if(polygon.Length is < 3 or > 2048)
            {
                throw new ArgumentException("面積量測需要 3–2048 個依序排列的多邊形頂點。", nameof(polygon));
            }
            var pixels = (PlanarPoint[])polygon.Clone();
            var world  = pixels.Select(Map).ToArray();

            for(int i = 0; i < pixels.Length; i++)
            {
                int next = (i + 1) % pixels.Length;

                if(DistanceBetween(pixels[i], pixels[next]) <= 1e-7)
                {
                    throw new InvalidDataException("多邊形含重複或過近頂點。");
                }

                for(int j = i + 1; j < pixels.Length; j++)
                {
                    int otherNext = (j + 1) % pixels.Length;

                    if(next == j || otherNext == i)
                    {
                        continue;
                    }

                    if(SegmentsIntersect(pixels[i], pixels[next], pixels[j], pixels[otherNext]))
                    {
                        throw new InvalidDataException("多邊形含自相交或重疊邊。");
                    }
                }
            }
            double twice = 0;

            for(int i = 1; i < world.Length - 1; i++)
                twice += Cross(world[0], world[i], world[i + 1]);
            double area = Math.Abs(twice) / 2;

            if(!double.IsFinite(area) || area <= 0)
            {
                throw new InvalidDataException("無效的實體平面面積。");
            }
            return area;
        }

        internal PlanarStandardResult Verify(PlanarStandard standard)
        {
            ArgumentNullException.ThrowIfNull(standard);

            if(string.IsNullOrWhiteSpace(standard.Id) || standard.Id.Length > 200 || !double.IsFinite(standard.KnownMm) || standard.KnownMm <= 0 || !double.IsFinite(standard.ToleranceMm) || standard.ToleranceMm <= 0 || standard.ToleranceMm >= standard.KnownMm || DistanceBetween(standard.StartPixel, standard.EndPixel) <= 1e-7 || _points.Any(p => DistanceBetween(p.Pixel, standard.StartPixel) <= 1e-6 || DistanceBetween(p.Pixel, standard.EndPixel) <= 1e-6))
            {
                throw new InvalidDataException("標準件識別、已知長度、允收差或獨立驗證點無效；不可重用擬合點。");
            }
            return new PlanarStandardResult(standard, Distance(standard.StartPixel, standard.EndPixel));
        }

        // 保存／載入時重算同一組原始對應點，拒絕不符的矩陣。
        internal void VerifyFit()
        {
            var fitted = NativePlanarCalibration.Solve(Width, Height, _points);
            var other  = fitted.Matrix;

            if(!_matrix.Zip(other).All(pair => NearlyEqual(pair.First, pair.Second)) || !NearlyEqual(RmsMm, fitted.RmsMm) || !NearlyEqual(MaximumErrorMm, fitted.MaximumErrorMm))
            {
                throw new InvalidDataException("平面校正矩陣與原始對應點的重新擬合不符。");
            }
        }

        private PlanarPoint Project(PlanarPoint p)
        {
            double d      = Denominator(p);
            var    result = new PlanarPoint((_matrix[0] * p.X + _matrix[1] * p.Y + _matrix[2]) / d, (_matrix[3] * p.X + _matrix[4] * p.Y + _matrix[5]) / d);

            if(!Finite(result))
            {
                throw new InvalidDataException("世界座標投影無效。");
            }
            return result;
        }

        private double Denominator(PlanarPoint p)
        {
            double a      = _matrix[6] * p.X, b     = _matrix[7] * p.Y, c = _matrix[8];
            double result = a + b + c,        bound = Math.Abs(a) + Math.Abs(b) + Math.Abs(c);

            if(!double.IsFinite(result) || bound <= 0 || Math.Abs(result) <= 1e-9 * bound)
            {
                throw new InvalidDataException("世界座標投影分母接近零。");
            }
            return result;
        }

        private bool ValidPixel(PlanarPoint p) => Finite(p) && p.X >= 0 && p.Y >= 0 && p.X <= Width - 1 && p.Y <= Height - 1;

        private static bool Finite(PlanarPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

        private static bool NearlyEqual(double a, double b) => double.IsFinite(a) && double.IsFinite(b) && Math.Abs(a - b) <= 1e-8 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));

        private static double DistanceBetween(PlanarPoint a, PlanarPoint b) => double.Hypot(a.X - b.X, a.Y - b.Y);

        private static double Cross(PlanarPoint a, PlanarPoint b, PlanarPoint c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        private static PlanarPoint[] Hull(IEnumerable<PlanarPoint> points)
        {
            var sorted = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToArray();

            static List<PlanarPoint> Half(IEnumerable<PlanarPoint> sequence)
            {
                var half = new List<PlanarPoint>();

                foreach(var p in sequence)
                {
                    while(half.Count >= 2 && Cross(half[^2], half[^1], p) <= 0)
                        half.RemoveAt(half.Count - 1);
                    half.Add(p);
                }
                return half;
            }

            var lower = Half(sorted);
            var upper = Half(sorted.Reverse());
            return lower.Take(lower.Count - 1).Concat(upper.Take(upper.Count - 1)).ToArray();
        }

        private static bool SegmentsIntersect(PlanarPoint a, PlanarPoint b, PlanarPoint c, PlanarPoint d)
        {
            static int  Sign(double    value)                           => value > 1e-8 ? 1 : value                  < -1e-8 ? -1 : 0;
            static bool On(PlanarPoint p, PlanarPoint q, PlanarPoint r) => r.X   >= Math.Min(p.X, q.X) - 1e-7 && r.X <= Math.Max(p.X, q.X) + 1e-7 && r.Y >= Math.Min(p.Y, q.Y) - 1e-7 && r.Y <= Math.Max(p.Y, q.Y) + 1e-7;
            int s1 = Sign(Cross(a, b, c)), s2 = Sign(Cross(a, b, d));
            int s3 = Sign(Cross(c, d, a)), s4 = Sign(Cross(c, d, b));
            return s1 * s2 < 0 && s3 * s4 < 0 || s1 == 0 && On(a, b, c) || s2 == 0 && On(a, b, d) || s3 == 0 && On(c, d, a) || s4 == 0 && On(c, d, b);
        }
    }
}
