using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;

namespace VisionWorkbench;

/// <summary>指定點、有限線段、軸對齊矩形、圓、軸對齊橢圓或簡單多邊形。</summary>
internal enum GeoKind { Point, Line, Rectangle, Circle, Ellipse, Polygon }

/// <summary>保存使用影像座標方向的雙精度座標，單位由工作台決定。</summary>
internal readonly record struct GeoPoint(double X, double Y);

/// <summary>保存已驗證的不可變輸入；圓使用圓心與圓周點，矩形與橢圓使用對角點。</summary>
internal sealed class GeoShape
{
    /// <summary>記錄建立時驗證的圖形種類。</summary>
    internal GeoKind Kind { get; }

    /// <summary>保存輸入副本，避免呼叫端後續修改破壞幾何有效性。</summary>
    internal IReadOnlyList<GeoPoint> Points { get; }

    /// <summary>指出圖形是否具有可進行面積布林運算的封閉內部。</summary>
    internal bool IsClosed => Kind is not (GeoKind.Point or GeoKind.Line);

    /// <summary>指出拓撲運算是否需要使用有明示偏差的曲線折線。</summary>
    internal bool IsCurved => Kind is GeoKind.Circle or GeoKind.Ellipse;

    /// <summary>只由已完成驗證的建立入口接收座標副本。</summary>
    private GeoShape(GeoKind kind, GeoPoint[] points)
    {
        Kind = kind;
        Points = Array.AsReadOnly(points);
    }

    /// <summary>拒絕非有限、過大、重複、退化或自交座標，並正規化對角點與多邊形閉合尾點。</summary>
    internal static GeoShape Create(GeoKind kind, IEnumerable<GeoPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (!Enum.IsDefined(kind))
            throw new ArgumentException("不支援的幾何圖形種類。");
        GeoPoint[] values = points.Take(GeoEngine.MaximumPolygonPoints + 2).ToArray();
        if (kind == GeoKind.Polygon && values.Length > 1 && values[0] == values[^1])
            values = values[..^1];
        int required = kind == GeoKind.Point ? 1 : 2;
        if (kind == GeoKind.Polygon ? values.Length is < 3 or > GeoEngine.MaximumPolygonPoints : values.Length != required)
            throw new ArgumentException(kind == GeoKind.Polygon ? $"多邊形需要 3–{GeoEngine.MaximumPolygonPoints} 個頂點。" : $"此圖形需要 {required} 個點。");
        if (values.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            Math.Abs(point.X) > GeoEngine.MaximumCoordinate || Math.Abs(point.Y) > GeoEngine.MaximumCoordinate))
            throw new ArgumentException($"座標須為有限數值，絕對值不得超過 {GeoEngine.MaximumCoordinate:G}。");
        if (values.Distinct().Count() != values.Length)
            throw new ArgumentException("圖形不得包含重複點或零長度邊。");
        if (kind is GeoKind.Rectangle or GeoKind.Ellipse)
        {
            if (values[0].X == values[1].X || values[0].Y == values[1].Y)
                throw new ArgumentException("矩形或橢圓的寬、高須大於零。");
            values = [new(Math.Min(values[0].X, values[1].X), Math.Min(values[0].Y, values[1].Y)),
                new(Math.Max(values[0].X, values[1].X), Math.Max(values[0].Y, values[1].Y))];
        }
        var shape = new GeoShape(kind, values);
        GeoEngine.ValidateShape(shape);
        return shape;
    }
}

/// <summary>保存圖形質心、面積、封閉周長、線段長度及橢圓周長的夾界誤差。</summary>
internal sealed record GeoMetrics(GeoPoint Center, double Area, double Perimeter, double? Length, double PerimeterErrorBound = 0);

/// <summary>保存集合最短距離、邊界交點與重疊邊；角度為兩線段的無方向銳角。</summary>
internal sealed record GeoPairMetrics(double CenterDistance, double MinimumDistance, double? AngleDegrees,
    IReadOnlyList<GeoPoint> Intersections, IReadOnlyList<IReadOnlyList<GeoPoint>> SharedSegments, bool Coincident,
    double ApproximationTolerance = 0);

/// <summary>保存一個有外環與零個以上內洞的結果區域，環的尾端不重複起點。</summary>
internal sealed record GeoPolygon(IReadOnlyList<GeoPoint> Outer, IReadOnlyList<IReadOnlyList<GeoPoint>> Holes);

/// <summary>保存所有分離面積區域及其量測；相切的點或邊不視為面積區域。</summary>
internal sealed record GeoRegion(IReadOnlyList<GeoPolygon> Parts, double Area, double Perimeter, GeoPoint? Centroid,
    double ApproximationTolerance = 0);

/// <summary>指定兩個封閉圖形的交集、聯集或依輸入順序的差集 A−B。</summary>
internal enum GeoOperation { Intersection, Union, Difference }

/// <summary>以解析公式量測基本圖形，並使用向量拓撲保留布林結果的洞與分離區域。</summary>
internal static class GeoEngine
{
    /// <summary>限制輸入座標量級，避免平方、面積及交點計算發生數值溢位。</summary>
    internal const double MaximumCoordinate = 1e12;

    /// <summary>限制可接受的最小特徵尺寸；大座標另依其浮點解析度提高下限，排除平方下溢與近零退化。</summary>
    internal const double MinimumFeatureSize = 1e-9;

    /// <summary>限制單一多邊形的頂點數，避免介面輸入造成無界記憶體配置。</summary>
    internal const int MaximumPolygonPoints = 10000;

    /// <summary>曲線轉折線的目標最大偏差，單位與輸入座標相同；實際值由 ApproximationTolerance 回報。</summary>
    internal const double DefaultCurveTolerance = 0.01;

    /// <summary>限制極大曲線的折線段數；達上限時明示較大的實際偏差。</summary>
    private const int MaximumCurveSegments = 16384;

    /// <summary>以固定細分數夾住橢圓真實周長，避免高離心率時近似公式的隱藏誤差。</summary>
    private const int EllipsePerimeterSegments = 4096;

    /// <summary>只用於解析解的浮點端點與切點判斷，不把近接圖形吸附成同一個圖形。</summary>
    private const double RoundoffFactor = 1.4210854715202004e-14;

    /// <summary>共用無座標量化的平面幾何工廠；不轉換為像素遮罩。</summary>
    private static readonly GeometryFactory Factory = new();

    /// <summary>計算質心、面積與周長；線段只回報 Length，橢圓周長附有內外接多邊形的夾界誤差。</summary>
    internal static GeoMetrics Measure(GeoShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        if (shape.Kind == GeoKind.Point)
            return new(shape.Points[0], 0, 0, null);
        if (shape.Kind == GeoKind.Line)
            return new(Midpoint(shape.Points[0], shape.Points[1]), 0, 0, Distance(shape.Points[0], shape.Points[1]));
        if (shape.IsCurved)
        {
            var (center, rx, ry) = CurveAxes(shape);
            if (shape.Kind == GeoKind.Circle)
                return new(center, Math.PI * rx * rx, 2 * Math.PI * rx, null);
            IReadOnlyList<GeoPoint> outline = CurveOutline(center, rx, ry, EllipsePerimeterSegments);
            double lower = RingLength(outline), upper = lower / Math.Cos(Math.PI / EllipsePerimeterSegments);
            return new(center, Math.PI * rx * ry, (lower + upper) / 2, null, (upper - lower) / 2);
        }
        Geometry geometry = GeometryOf(shape);
        return new(ToPoint(geometry.Centroid.Coordinate), geometry.Area, geometry.Length, null);
    }

    /// <summary>取得不重複閉合尾點的渲染路徑，點與線段由呼叫端依種類保持開放。</summary>
    internal static IReadOnlyList<GeoPoint> Outline(GeoShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        if (shape.IsCurved)
        {
            var (center, rx, ry) = CurveAxes(shape);
            return CurveOutline(center, rx, ry, CurveSegments(Math.Max(rx, ry)));
        }
        if (shape.Kind == GeoKind.Rectangle)
        {
            GeoPoint p = shape.Points[0], q = shape.Points[1];
            return Array.AsReadOnly<GeoPoint>([p, new(q.X, p.Y), q, new(p.X, q.Y)]);
        }
        return shape.Points;
    }

    /// <summary>回報曲線與其折線之間的最大邊界偏差；非曲線回傳零，極大曲線受段數上限影響。</summary>
    internal static double ApproximationTolerance(GeoShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        if (!shape.IsCurved)
            return 0;
        var (_, rx, ry) = CurveAxes(shape);
        double radius = Math.Max(rx, ry), sine = Math.Sin(Math.PI / (2 * CurveSegments(radius)));
        return 2 * radius * sine * sine;
    }

    /// <summary>比較填滿集合的距離與邊界交點；解析線段對曲線及圓對圓，其他曲線組合使用明示偏差的折線。</summary>
    internal static GeoPairMetrics Compare(GeoShape a, GeoShape b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        Geometry first = GeometryOf(a), second = GeometryOf(b);
        var points = new List<GeoPoint>();
        var segments = new List<IReadOnlyList<GeoPoint>>();
        bool coincident;
        if (a.Kind == GeoKind.Circle && b.Kind == GeoKind.Circle)
            coincident = CircleIntersections(a, b, points);
        else if (a.IsCurved && b.IsCurved && SameCurve(a, b))
            coincident = true;
        else
        {
            coincident = !a.IsCurved && !b.IsCurved && first.EqualsTopologically(second);
            if (a.IsCurved && !b.IsCurved)
                CurveIntersections(a, b, points);
            else if (b.IsCurved && !a.IsCurved)
                CurveIntersections(b, a, points);
            else
                CollectBoundary(OverlayNGRobust.Overlay(BoundaryOf(a, first), BoundaryOf(b, second), SpatialFunction.Intersection), points, segments);
        }
        double minimum = first.Distance(second);
        if (a.Kind == GeoKind.Point && b.Kind == GeoKind.Point)
            minimum = Distance(a.Points[0], b.Points[0]);
        else if (a.Kind == GeoKind.Circle && b.Kind == GeoKind.Circle)
        {
            var (ac, ar, _) = CurveAxes(a);
            var (bc, br, _) = CurveAxes(b);
            minimum = Math.Max(0, Distance(ac, bc) - ar - br);
        }
        else if (a.Kind == GeoKind.Circle && b.Kind != GeoKind.Ellipse)
            minimum = CircleDistance(a, second);
        else if (b.Kind == GeoKind.Circle && a.Kind != GeoKind.Ellipse)
            minimum = CircleDistance(b, first);
        if (points.Count > 0 || segments.Count > 0 || coincident ||
            (a.IsCurved && ContainsPoint(a, b.Kind == GeoKind.Ellipse ? CurveAxes(b).Center : b.Points[0])) ||
            (b.IsCurved && ContainsPoint(b, a.Kind == GeoKind.Ellipse ? CurveAxes(a).Center : a.Points[0])))
            minimum = 0;
        GeoMetrics am = Measure(a), bm = Measure(b);
        double? angle = null;
        if (a.Kind == GeoKind.Line && b.Kind == GeoKind.Line)
        {
            double ax = a.Points[1].X - a.Points[0].X, ay = a.Points[1].Y - a.Points[0].Y;
            double bx = b.Points[1].X - b.Points[0].X, by = b.Points[1].Y - b.Points[0].Y;
            angle = Math.Atan2(Math.Abs(Cross(ax, ay, bx, by)), Math.Abs(ax * bx + ay * by)) * 180 / Math.PI;
        }
        return new(Distance(am.Center, bm.Center), minimum, angle, Array.AsReadOnly(points.ToArray()),
            Array.AsReadOnly(segments.ToArray()), coincident, ApproximationTolerance(a) + ApproximationTolerance(b));
    }

    /// <summary>執行向量面積布林，保留每個多邊形的洞；點與線的相切不產生面積，差集固定為 A−B。</summary>
    internal static GeoRegion Combine(GeoShape a, GeoShape b, GeoOperation operation)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (!a.IsClosed || !b.IsClosed)
            throw new ArgumentException("布林運算只接受封閉圖形；點與線段請使用兩圖量測。");
        SpatialFunction function = operation switch
        {
            GeoOperation.Intersection => SpatialFunction.Intersection,
            GeoOperation.Union => SpatialFunction.Union,
            GeoOperation.Difference => SpatialFunction.Difference,
            _ => throw new ArgumentException("不支援的布林運算種類。")
        };
        Geometry result = OverlayNGRobust.Overlay(GeometryOf(a), GeometryOf(b), function);
        var polygons = new List<Polygon>();
        CollectPolygons(result, polygons);
        Geometry areaResult = Factory.CreateMultiPolygon(polygons.ToArray());
        var parts = polygons.Select(polygon => new GeoPolygon(RingPoints(polygon.ExteriorRing),
            Array.AsReadOnly(Enumerable.Range(0, polygon.NumInteriorRings).Select(index => RingPoints(polygon.GetInteriorRingN(index))).ToArray()))).ToArray();
        return new(Array.AsReadOnly(parts), areaResult.Area, areaResult.Length,
            areaResult.IsEmpty ? null : ToPoint(areaResult.Centroid.Coordinate), ApproximationTolerance(a) + ApproximationTolerance(b));
    }

    /// <summary>依座標量級排除過小特徵，並驗證封閉圖形的正面積與簡單邊界。</summary>
    internal static void ValidateShape(GeoShape shape)
    {
        if (shape.Kind == GeoKind.Point)
            return;
        double magnitude = shape.Points.Max(point => Math.Max(Math.Abs(point.X), Math.Abs(point.Y)));
        double resolution = Math.Max(MinimumFeatureSize, magnitude * RoundoffFactor);
        if (shape.IsCurved)
        {
            var (_, rx, ry) = CurveAxes(shape);
            if (Math.Min(rx, ry) < resolution)
                throw new ArgumentException($"曲線半軸或半徑須至少為 {resolution:G8}，以保留可運算的數值解析度。");
        }
        else
        {
            IReadOnlyList<GeoPoint> points = Outline(shape);
            int edges = shape.IsClosed ? points.Count : points.Count - 1;
            for (int index = 0; index < edges; index++)
                if (Distance(points[index], points[(index + 1) % points.Count]) < resolution)
                    throw new ArgumentException($"線段或多邊形邊長須至少為 {resolution:G8}，以保留可運算的數值解析度。");
        }
        if (!shape.IsClosed)
            return;
        Geometry geometry = GeometryOf(shape);
        if (!geometry.IsValid || !double.IsFinite(geometry.Area) || geometry.Area <= 0 || !double.IsFinite(geometry.Length))
            throw new ArgumentException("封閉圖形不可自交、退化或超出雙精度可表示範圍。");
        if (geometry.Area / geometry.Length < resolution / 2)
            throw new ArgumentException($"封閉圖形過於狹窄，低於 {resolution:G8} 的可運算特徵尺寸。");
    }

    /// <summary>依圖形種類建立點、線或填滿多邊形，封閉環由此處補回起點。</summary>
    private static Geometry GeometryOf(GeoShape shape)
    {
        IReadOnlyList<GeoPoint> points = Outline(shape);
        Coordinate[] coordinates = points.Select(point => new Coordinate(point.X, point.Y)).ToArray();
        if (shape.Kind == GeoKind.Point)
            return Factory.CreatePoint(coordinates[0]);
        if (shape.Kind == GeoKind.Line)
            return Factory.CreateLineString(coordinates);
        return Factory.CreatePolygon([.. coordinates, coordinates[0].Copy()]);
    }

    /// <summary>面積圖形取邊界，點與線則使用自身，避免把填滿交集當成邊界交點。</summary>
    private static Geometry BoundaryOf(GeoShape shape, Geometry geometry) => shape.IsClosed ? geometry.Boundary : geometry;

    /// <summary>求圓或軸對齊橢圓的中心與兩半軸；圓的第二點只提供半徑。</summary>
    private static (GeoPoint Center, double RadiusX, double RadiusY) CurveAxes(GeoShape shape)
    {
        if (shape.Kind == GeoKind.Circle)
        {
            double radius = Distance(shape.Points[0], shape.Points[1]);
            return (shape.Points[0], radius, radius);
        }
        return (Midpoint(shape.Points[0], shape.Points[1]),
            (shape.Points[1].X - shape.Points[0].X) / 2, (shape.Points[1].Y - shape.Points[0].Y) / 2);
    }

    /// <summary>依最大半軸的圓弓高決定四的倍數段數，使橢圓也符合相同最大偏差界。</summary>
    private static int CurveSegments(double radius)
    {
        double ratio = Math.Min(1, DefaultCurveTolerance / (2 * radius));
        double requested = Math.Ceiling(Math.PI / (2 * Math.Asin(Math.Sqrt(ratio))));
        return (int)Math.Clamp(4 * Math.Ceiling(requested / 4), 32, MaximumCurveSegments);
    }

    /// <summary>均分參數角產生內接折線，四個軸端點直接指定以避免三角函數微小殘值。</summary>
    private static IReadOnlyList<GeoPoint> CurveOutline(GeoPoint center, double rx, double ry, int count)
    {
        var points = new GeoPoint[count];
        for (int index = 0; index < count; index++)
        {
            var (sine, cosine) = Math.SinCos(2 * Math.PI * index / count);
            if (index % (count / 4) == 0)
                (sine, cosine) = (index / (count / 4)) switch { 0 => (0d, 1d), 1 => (1d, 0d), 2 => (0d, -1d), _ => (-1d, 0d) };
            points[index] = new(center.X + rx * cosine, center.Y + ry * sine);
        }
        return Array.AsReadOnly(points);
    }

    /// <summary>逐邊解析直線段與曲線邊界的交點；點圖形則檢查是否位於邊界。</summary>
    private static void CurveIntersections(GeoShape curve, GeoShape other, List<GeoPoint> intersections)
    {
        var (center, rx, ry) = CurveAxes(curve);
        if (other.Kind == GeoKind.Point)
        {
            GeoPoint point = other.Points[0];
            double x = (point.X - center.X) / rx, y = (point.Y - center.Y) / ry;
            if (Math.Abs(x * x + y * y - 1) <= RoundoffFactor * Math.Max(1, x * x + y * y))
                AddPoint(intersections, point);
            return;
        }
        IReadOnlyList<GeoPoint> outline = Outline(other);
        int edges = other.IsClosed ? outline.Count : outline.Count - 1;
        for (int index = 0; index < edges; index++)
            SegmentCurveIntersections(outline[index], outline[(index + 1) % outline.Count], center, rx, ry, intersections);
    }

    /// <summary>把橢圓縮放成單位圓，以投影與弦半長求有限線段交點，切點只回傳一次。</summary>
    private static void SegmentCurveIntersections(GeoPoint start, GeoPoint end, GeoPoint center, double rx, double ry, List<GeoPoint> result)
    {
        double px = (start.X - center.X) / rx, py = (start.Y - center.Y) / ry;
        double vx = (end.X - start.X) / rx, vy = (end.Y - start.Y) / ry;
        double squared = vx * vx + vy * vy;
        double projection = -(px * vx + py * vy) / squared;
        double cross = Cross(px, py, vx, vy), distanceSquared = cross * cross / squared;
        double remainder = 1 - distanceSquared;
        if (remainder < -RoundoffFactor * Math.Max(1, distanceSquared))
            return;
        if (Math.Abs(remainder) <= RoundoffFactor * Math.Max(1, distanceSquared))
            remainder = 0;
        double delta = Math.Sqrt(Math.Max(0, remainder) / squared);
        AddSegmentParameter(start, end, projection - delta, result);
        if (delta > 0)
            AddSegmentParameter(start, end, projection + delta, result);
    }

    /// <summary>只接受線段範圍內的解析參數，端點浮點殘差會夾回零或一。</summary>
    private static void AddSegmentParameter(GeoPoint start, GeoPoint end, double parameter, List<GeoPoint> result)
    {
        if (!double.IsFinite(parameter) || parameter < -RoundoffFactor || parameter > 1 + RoundoffFactor)
            return;
        double t = Math.Clamp(parameter, 0, 1);
        AddPoint(result, new(Math.FusedMultiplyAdd(t, end.X - start.X, start.X), Math.FusedMultiplyAdd(t, end.Y - start.Y, start.Y)));
    }

    /// <summary>解析圓對圓的兩交點、內外切點及完全重合；重合圓以旗標表示無限多交點。</summary>
    private static bool CircleIntersections(GeoShape a, GeoShape b, List<GeoPoint> points)
    {
        var (ac, ar, _) = CurveAxes(a);
        var (bc, br, _) = CurveAxes(b);
        double distance = Distance(ac, bc);
        if (ac == bc)
            return ar == br;
        double tolerance = RoundoffFactor * Math.Max(distance, Math.Max(ar, br));
        if (distance > ar + br + tolerance || distance < Math.Abs(ar - br) - tolerance)
            return false;
        double along = (distance + (ar - br) * (ar + br) / distance) / 2;
        double heightSquared = (ar - along) * (ar + along);
        if (heightSquared < -tolerance * Math.Max(ar, Math.Abs(along)))
            return false;
        if (Math.Abs(heightSquared) <= tolerance * Math.Max(ar, Math.Abs(along)))
            heightSquared = 0;
        double height = Math.Sqrt(Math.Max(0, heightSquared));
        double ux = (bc.X - ac.X) / distance, uy = (bc.Y - ac.Y) / distance;
        GeoPoint middle = new(ac.X + along * ux, ac.Y + along * uy);
        AddPoint(points, new(middle.X - height * uy, middle.Y + height * ux));
        if (height > 0)
            AddPoint(points, new(middle.X + height * uy, middle.Y - height * ux));
        return false;
    }

    /// <summary>以中心與半軸判斷同一圓或橢圓，不把僅僅接近的邊界當成完全重合。</summary>
    private static bool SameCurve(GeoShape a, GeoShape b) => CurveAxes(a) == CurveAxes(b);

    /// <summary>解析判斷點是否位於圓或橢圓的填滿內部，用來補足內接折線的邊界差。</summary>
    private static bool ContainsPoint(GeoShape curve, GeoPoint point)
    {
        var (center, rx, ry) = CurveAxes(curve);
        double x = (point.X - center.X) / rx, y = (point.Y - center.Y) / ry;
        return x * x + y * y <= 1;
    }

    /// <summary>利用中心到另一集合的最短距離減去半徑，精確計算圓到點、線或多邊形的集合距離。</summary>
    private static double CircleDistance(GeoShape circle, Geometry other)
    {
        var (center, radius, _) = CurveAxes(circle);
        return Math.Max(0, Factory.CreatePoint(new Coordinate(center.X, center.Y)).Distance(other) - radius);
    }

    /// <summary>遞迴保留拓撲交集中的離散點與重疊線；重疊線端點也列入交點清單。</summary>
    private static void CollectBoundary(Geometry geometry, List<GeoPoint> points, List<IReadOnlyList<GeoPoint>> segments)
    {
        if (geometry.IsEmpty)
            return;
        if (geometry is NetTopologySuite.Geometries.Point point)
            AddPoint(points, ToPoint(point.Coordinate));
        else if (geometry is LineString line)
        {
            GeoPoint[] coordinates = line.Coordinates.Select(ToPoint).ToArray();
            segments.Add(Array.AsReadOnly(coordinates));
            AddPoint(points, coordinates[0]);
            AddPoint(points, coordinates[^1]);
        }
        else if (geometry is GeometryCollection collection)
            for (int index = 0; index < collection.NumGeometries; index++)
                CollectBoundary(collection.GetGeometryN(index), points, segments);
    }

    /// <summary>只收集布林結果中的面積多邊形，排除零面積相切點與共邊。</summary>
    private static void CollectPolygons(Geometry geometry, List<Polygon> polygons)
    {
        if (geometry.IsEmpty)
            return;
        if (geometry is Polygon polygon)
            polygons.Add(polygon);
        else if (geometry is GeometryCollection collection)
            for (int index = 0; index < collection.NumGeometries; index++)
                CollectPolygons(collection.GetGeometryN(index), polygons);
    }

    /// <summary>移除 NTS 環的重複尾點，回傳不允許外部修改的結果座標。</summary>
    private static IReadOnlyList<GeoPoint> RingPoints(LineString ring) =>
        Array.AsReadOnly(ring.Coordinates.Take(ring.NumPoints - 1).Select(ToPoint).ToArray());

    /// <summary>抑制同一端點由兩條相鄰邊重複回報，同時依座標的浮點解析度保留相異交點。</summary>
    private static void AddPoint(List<GeoPoint> points, GeoPoint point)
    {
        const double tolerance = 1.7763568394002505e-15;
        if (!points.Any(existing => existing == point || Distance(existing, point) <= tolerance * Math.Max(1, Math.Max(Math.Abs(point.X), Math.Abs(point.Y)))))
            points.Add(point);
    }

    /// <summary>補償兩個乘積相減的捨入誤差，改善相切及近共線交點的穩定性。</summary>
    private static double Cross(double ax, double ay, double bx, double by)
    {
        double first = ax * by, second = ay * bx;
        return (first - second) + (Math.FusedMultiplyAdd(ax, by, -first) - Math.FusedMultiplyAdd(ay, bx, -second));
    }

    /// <summary>累加環的所有邊長，包含最後一點回到起點的邊。</summary>
    private static double RingLength(IReadOnlyList<GeoPoint> points)
    {
        double length = 0;
        for (int index = 0; index < points.Count; index++)
            length += Distance(points[index], points[(index + 1) % points.Count]);
        return length;
    }

    /// <summary>在受限座標範圍內計算歐氏距離，保留微小非零線段。</summary>
    private static double Distance(GeoPoint a, GeoPoint b) => double.Hypot(a.X - b.X, a.Y - b.Y);

    /// <summary>使用差值求中點，避免兩個同號座標直接相加。</summary>
    private static GeoPoint Midpoint(GeoPoint a, GeoPoint b) => new(a.X + (b.X - a.X) / 2, a.Y + (b.Y - a.Y) / 2);

    /// <summary>把 NTS 的平面座標轉回工作台的雙精度點。</summary>
    private static GeoPoint ToPoint(Coordinate coordinate) => new(coordinate.X, coordinate.Y);
}
