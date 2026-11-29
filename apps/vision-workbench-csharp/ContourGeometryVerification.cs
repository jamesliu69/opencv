using System.Runtime.InteropServices;

namespace VisionWorkbench;

/// <summary>由成品 P/Invoke 入口驗證 OpenCV 多邊形幾何及數值邊界。</summary>
internal static class ContourGeometryVerification
{
    /// <summary>核對凹輪廓、開放端點、凸包方向與索引、矩形四角及拒絕輸入。</summary>
    internal static void Run()
    {
        Point[] concave = [new(0, 0), new(2, 0), new(4, 0), new(4, 3), new(2, 1), new(0, 3)];
        Point[] before = concave.ToArray();
        Point[] polygon = [new(0, 0), new(4, 0), new(4, 3), new(2, 1), new(0, 3)];
        Require(ContourGeometry.ApproxPolyDP(concave, 0.01, true).SequenceEqual(polygon), "封閉凹輪廓近似頂點");
        Require(ContourGeometry.ApproxPolyDP(concave, 0.01, false).SequenceEqual(polygon), "開放凹折線近似頂點");
        Require(ContourGeometry.ApproxPolyDP(concave, 10, false).SequenceEqual(new[] { concave[0], concave[^1] }), "開放折線保留兩端");
        Require(ContourGeometry.ApproxPolyDP(concave, 10, true).Length == 1, "封閉輪廓使用封閉近似");
        Point[] largeTurn = [new(0, 0), new(100000, 100000), new(1, 1)];
        Require(ContourGeometry.ApproxPolyDP(largeTurn, 0, false).SequenceEqual(largeTurn), "大整數距離不可溢位而刪掉折返點");

        foreach (bool clockwise in new[] { false, true })
        {
            Point[] hull = ContourGeometry.ConvexHull(concave, clockwise);
            int[] indices = ContourGeometry.ConvexHullIndices(concave, clockwise);
            Require(hull.Length == 4 && indices.Length == 4 && indices.All(index => index >= 0 && index < concave.Length), "凸包頂點及原索引數量");
            Require(hull.SequenceEqual(indices.Select(index => concave[index])), "凸包索引須對應原輸入及相同方向");
            Require(hull.ToHashSet().SetEquals(new[] { concave[0], concave[2], concave[3], concave[5] }), "凸包排除凹點及邊上的中間點");
            Require(clockwise ? SignedArea(hull) < 0 : SignedArea(hull) > 0, "凸包的 OpenCV 座標方向");
        }

        ContourRotatedRect rectangle = ContourGeometry.MinAreaRect(concave);
        Near(rectangle.Center.X, 2, "凹輪廓矩形中心 X");
        Near(rectangle.Center.Y, 1.5, "凹輪廓矩形中心 Y");
        Near(rectangle.Width * rectangle.Height, 12, "凹輪廓最小矩形面積");
        Require(rectangle.AngleDegrees >= -90 && rectangle.AngleDegrees < 0, "本版 OpenCV 矩形角度範圍");
        Corners(rectangle, [new(0, 0), new(4, 0), new(4, 3), new(0, 3)]);

        Point[] rotated = [new(0, 0), new(6, 8), new(2, 11), new(-4, 3)];
        ContourRotatedRect oblique = ContourGeometry.MinAreaRect(rotated);
        Near(oblique.Width * oblique.Height, 50, "旋轉矩形面積");
        Corners(oblique, rotated.Select(point => new ContourPoint(point.X, point.Y)).ToArray());
        ContourPoint[] direct = ContourGeometry.BoxPoints(new(new(12.25, -6.5), 6, 4, 0));
        Require(direct.SequenceEqual(new[] { new ContourPoint(9.25, -4.5), new(9.25, -8.5), new(15.25, -8.5), new(15.25, -4.5) }),
            "boxPoints 的四角及原生順序");
        Require(concave.SequenceEqual(before), "運算不可修改來源頂點");

        CheckDegenerate();
        CheckExtremeCoordinates(concave, polygon);
        CheckRejectedInputs();
    }

    /// <summary>驗證空集合、重複單點、兩點及共線集合的明確結果。</summary>
    private static void CheckDegenerate()
    {
        Require(ContourGeometry.ApproxPolyDP([], 0, false).Length == 0 && ContourGeometry.ApproxPolyDP([], 0, true).Length == 0
            && ContourGeometry.ConvexHull([]).Length == 0 && ContourGeometry.ConvexHullIndices([], true).Length == 0, "空集合近似及凸包");
        Reject(() => ContourGeometry.MinAreaRect([]));
        Point point = new(int.MaxValue, int.MinValue);
        foreach (Point[] repeated in new[] { new[] { point }, new[] { point, point, point } })
        {
            foreach (bool flag in new[] { false, true })
            {
                Require(ContourGeometry.ApproxPolyDP(repeated, 0, flag).SequenceEqual(new[] { point }), "單點或重複點近似");
                Require(ContourGeometry.ConvexHull(repeated, flag).SequenceEqual(new[] { point }), "單點或重複點凸包");
                int index = ContourGeometry.ConvexHullIndices(repeated, flag).Single();
                Require(index >= 0 && index < repeated.Length && repeated[index] == point, "重複點原索引");
            }
            ContourRotatedRect rectangle = ContourGeometry.MinAreaRect(repeated);
            Require(rectangle.Center == new ContourPoint(point.X, point.Y) && rectangle.Width == 0 && rectangle.Height == 0, "退化單點矩形");
            Require(ContourGeometry.BoxPoints(rectangle).All(corner => corner == rectangle.Center), "單點矩形四角");
        }
        foreach (Point[] line in new[] { new Point[] { new(0, 0), new(4, 4) }, new Point[] { new(2, 2), new(0, 0), new(4, 4), new(2, 2) } })
        {
            Require(ContourGeometry.ConvexHull(line).ToHashSet().SetEquals(new[] { new Point(0, 0), new Point(4, 4) }), "共線凸包兩端");
            ContourRotatedRect rectangle = ContourGeometry.MinAreaRect(line);
            Require(rectangle.Width == 0 || rectangle.Height == 0, "共線矩形零面積");
            Near(Math.Max(rectangle.Width, rectangle.Height), Math.Sqrt(32), "共線矩形長度");
            Corners(rectangle, [new(0, 0), new(0, 0), new(4, 4), new(4, 4)]);
        }
    }

    /// <summary>驗證完整 Int32 絕對偏移、半像素中心與最大可接受跨度。</summary>
    private static void CheckExtremeCoordinates(Point[] source, Point[] polygon)
    {
        foreach (Point origin in new[] { new Point(int.MinValue, int.MinValue), new Point(int.MaxValue - 4, int.MaxValue - 3) })
        {
            Point[] shifted = source.Select(point => new Point(point.X + origin.X, point.Y + origin.Y)).ToArray();
            Point[] expected = polygon.Select(point => new Point(point.X + origin.X, point.Y + origin.Y)).ToArray();
            Require(ContourGeometry.ApproxPolyDP(shifted, 0.01, true).SequenceEqual(expected), "Int32 邊界保留原圖近似頂點");
            foreach (bool clockwise in new[] { false, true })
            {
                Point[] hull = ContourGeometry.ConvexHull(shifted, clockwise);
                Require(hull.SequenceEqual(ContourGeometry.ConvexHullIndices(shifted, clockwise).Select(index => shifted[index])), "Int32 邊界凸包原索引");
            }
            ContourRotatedRect rectangle = ContourGeometry.MinAreaRect(shifted);
            Near(rectangle.Center.X - origin.X, 2, "Int32 偏移後中心 X");
            Near(rectangle.Center.Y - origin.Y, 1.5, "Int32 偏移後半像素中心 Y");
            Corners(rectangle, [new(origin.X, origin.Y), new((double)origin.X + 4, origin.Y),
                new((double)origin.X + 4, (double)origin.Y + 3), new(origin.X, (double)origin.Y + 3)]);
        }
        int span = ContourGeometry.MaximumCoordinateSpan;
        Point[] widest = [new(int.MaxValue - span, int.MinValue), new(int.MaxValue, int.MinValue),
            new(int.MaxValue, int.MinValue + 8), new(int.MaxValue - span, int.MinValue + 8)];
        Require(ContourGeometry.ApproxPolyDP(widest, 0, true).Length == 4 && ContourGeometry.ConvexHull(widest).Length == 4, "最大合法跨度");
        Near(ContourGeometry.MinAreaRect(widest).Width * ContourGeometry.MinAreaRect(widest).Height, (double)span * 8, "最大合法跨度矩形面積");
    }

    /// <summary>拒絕非有限參數、超界跨度、超量點與不正確的原生 ABI 緩衝。</summary>
    private static void CheckRejectedInputs()
    {
        foreach (double epsilon in new[] { -1, double.NaN, double.PositiveInfinity, 1e30 })
            Reject(() => ContourGeometry.ApproxPolyDP([Point.Empty], epsilon, true));
        foreach (Point[] points in new[] { new[] { new Point(int.MinValue, 0), new Point(int.MaxValue, 0) },
            new[] { Point.Empty, new Point(0, ContourGeometry.MaximumCoordinateSpan + 1) } })
        {
            Reject(() => ContourGeometry.ApproxPolyDP(points, 0, true));
            Reject(() => ContourGeometry.ConvexHull(points));
            Reject(() => ContourGeometry.ConvexHullIndices(points));
            Reject(() => ContourGeometry.MinAreaRect(points));
        }
        Reject(() => ContourGeometry.ConvexHull(null!));
        Reject(() => ContourGeometry.ConvexHull(new Point[ContourGeometry.MaximumPointCount + 1]));
        foreach (ContourRotatedRect rectangle in new[] { new ContourRotatedRect(new(double.NaN, 0), 1, 1, 0),
            new(new(0, 0), -1, 1, 0), new(new(0, 0), 1, double.PositiveInfinity, 0),
            new(new(0, 0), 1, 1, double.NaN), new(new(0, 0), 1, 1, double.MaxValue),
            new(new(0, 0), ContourGeometry.MaximumCoordinateSpan * 2.0 + 1, 1, 0) })
            Reject(() => ContourGeometry.BoxPoints(rectangle));

        int[] untouched = [-123, -123];
        Require(ApproxNative([0, 0], 2, 0, 1, untouched, 1, out _) != 0 && untouched.All(value => value == -123), "原生不足容量不可寫入");
        Require(ApproxNative([0], 1, 0, 1, untouched, 2, out _) != 0, "原生奇數座標拒絕");
        Require(ApproxNative([0, 0], 2, 0, 2, untouched, 2, out _) != 0, "原生無效布林旗標拒絕");
        Require(ApproxNative([0, 0], 2 * (ContourGeometry.MaximumPointCount + 1), 0, 1, untouched, 2, out _) != 0, "原生超量點拒絕");
    }

    /// <summary>以平移後的 double 差值核對凸包方向，避免測試自己的整數溢位。</summary>
    private static double SignedArea(Point[] points) => Enumerable.Range(0, points.Length).Sum(index =>
        ((double)points[index].X - points[0].X) * ((double)points[(index + 1) % points.Length].Y - points[0].Y)
        - ((double)points[index].Y - points[0].Y) * ((double)points[(index + 1) % points.Length].X - points[0].X)) / 2;

    /// <summary>四角以集合容差比較，退化矩形亦須保留四個輸出。</summary>
    private static void Corners(ContourRotatedRect rectangle, ContourPoint[] expected)
    {
        ContourPoint[] actual = ContourGeometry.BoxPoints(rectangle);
        Require(actual.Length == 4 && actual.All(point => expected.Any(value => Math.Abs(point.X - value.X) < 1e-4 && Math.Abs(point.Y - value.Y) < 1e-4))
            && expected.All(point => actual.Any(value => Math.Abs(point.X - value.X) < 1e-4 && Math.Abs(point.Y - value.Y) < 1e-4)), "旋轉矩形四角");
    }

    /// <summary>拒絕不符合數值容差的幾何量。</summary>
    private static void Near(double actual, double expected, string name) => Require(double.IsFinite(actual) && Math.Abs(actual - expected) < 1e-4, name);

    /// <summary>在可重跑自測中回報失敗的契約。</summary>
    private static void Require(bool result, string name)
    {
        if (!result)
            throw new InvalidOperationException($"輪廓幾何驗收失敗：{name}。");
    }

    /// <summary>確認無效輸入會由正式入口明確拒絕。</summary>
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return; }
        throw new InvalidOperationException("無效輪廓幾何輸入未被拒絕。");
    }

    /// <summary>直接檢查原生信任邊界，使用與正式入口相同的 C ABI。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_contour_approx", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ApproxNative(int[] xy, int xyCount, double epsilon, int closed,
        [Out] int[] output, int capacity, out int count);
}
