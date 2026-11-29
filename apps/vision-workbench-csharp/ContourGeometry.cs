using System.Runtime.InteropServices;

namespace VisionWorkbench;

/// <summary>以 double 保存原圖絕對座標，避免大整數偏移吞掉 OpenCV 的次像素結果。</summary>
internal readonly record struct ContourPoint(double X, double Y);

/// <summary>保存原圖中心、Float32 精度的邊長及 OpenCV 角度；退化集合可有零邊長。</summary>
internal readonly record struct ContourRotatedRect(ContourPoint Center, double Width, double Height, double AngleDegrees);

/// <summary>以原圖整數頂點呼叫 OpenCV 幾何；近似及旋轉矩形在相對座標使用 Float32 精度。</summary>
internal static class ContourGeometry
{
    /// <summary>限制單次配置及 OpenCV 頂點索引的數量。</summary>
    internal const int MaximumPointCount = 1_000_000;
    /// <summary>限制每軸跨度，使平移後的所有整數頂點都能由 Float32 精確表示。</summary>
    internal const int MaximumCoordinateSpan = 1 << 24;

    /// <summary>近似開放折線或封閉輪廓，回傳原始整數頂點；epsilon 須為 [0, 1e30)，空輸入回空。</summary>
    internal static Point[] ApproxPolyDP(IReadOnlyList<Point> points, double epsilon, bool closed)
    {
        int[] xy = Flatten(points);
        var output = new int[xy.Length];
        NativeVision.Check(ApproxNative(xy, xy.Length, epsilon, closed ? 1 : 0, output, output.Length, out int count));
        return Points(output, count);
    }

    /// <summary>回傳凸包的原圖整數頂點；clockwise 依 OpenCV 的 X 向右、Y 向上座標定義，空輸入回空。</summary>
    internal static Point[] ConvexHull(IReadOnlyList<Point> points, bool clockwise = false)
    {
        int[] xy = Flatten(points);
        var output = new int[xy.Length];
        NativeVision.Check(HullNative(xy, xy.Length, clockwise ? 1 : 0, 0, output, output.Length, out int count));
        return Points(output, count);
    }

    /// <summary>回傳凸包在原輸入中的零起算索引；重複座標由 OpenCV 選取其中一個原索引。</summary>
    internal static int[] ConvexHullIndices(IReadOnlyList<Point> points, bool clockwise = false)
    {
        int[] xy = Flatten(points);
        var output = new int[xy.Length / 2];
        NativeVision.Check(HullNative(xy, xy.Length, clockwise ? 1 : 0, 1, output, output.Length, out int count));
        return output[..count];
    }

    /// <summary>求非空點集合的最小面積旋轉矩形；單點、重複或共線集合保留 OpenCV 的零面積結果。</summary>
    internal static ContourRotatedRect MinAreaRect(IReadOnlyList<Point> points)
    {
        int[] xy = Flatten(points);
        var output = new double[5];
        NativeVision.Check(RectangleNative(xy, xy.Length, output, output.Length));
        return new ContourRotatedRect(new ContourPoint(output[0], output[1]), output[2], output[3], output[4]);
    }

    /// <summary>以 cv::boxPoints 的原生順序回傳四角；中心須有限，邊長為 [0, 2×最大跨度]，角度須可表示為有限 Float32。</summary>
    internal static ContourPoint[] BoxPoints(ContourRotatedRect rectangle)
    {
        var output = new double[8];
        NativeVision.Check(BoxNative(rectangle.Center.X, rectangle.Center.Y, rectangle.Width, rectangle.Height,
            rectangle.AngleDegrees, output, output.Length));
        return Enumerable.Range(0, 4).Select(index => new ContourPoint(output[index * 2], output[index * 2 + 1])).ToArray();
    }

    /// <summary>複製完整 Int32 原圖座標為交錯 x、y；原生端另以 Int64 核對每軸跨度。</summary>
    private static int[] Flatten(IReadOnlyList<Point> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        int count = points.Count;
        if (count > MaximumPointCount)
            throw new ArgumentException($"單次幾何運算最多接受 {MaximumPointCount:N0} 個頂點。", nameof(points));
        var xy = new int[checked(count * 2)];
        for (int index = 0; index < count; index++)
        {
            Point point = points[index];
            xy[index * 2] = point.X;
            xy[index * 2 + 1] = point.Y;
        }
        return xy;
    }

    /// <summary>將橋接回傳的交錯整數還原為原圖頂點。</summary>
    private static Point[] Points(int[] xy, int count) =>
        Enumerable.Range(0, count).Select(index => new Point(xy[index * 2], xy[index * 2 + 1])).ToArray();

    /// <summary>在原生相對座標呼叫 cv::approxPolyDP，並複製原圖整數頂點。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_contour_approx", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ApproxNative(int[] xy, int xyCount, double epsilon, int closed,
        [Out] int[] output, int capacity, out int count);

    /// <summary>呼叫 cv::convexHull 的頂點或原輸入索引模式。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_contour_hull", CallingConvention = CallingConvention.Cdecl)]
    private static extern int HullNative(int[] xy, int xyCount, int clockwise, int indices,
        [Out] int[] output, int capacity, out int count);

    /// <summary>呼叫 cv::minAreaRect，回傳絕對中心、邊長及角度。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_contour_min_area_rect", CallingConvention = CallingConvention.Cdecl)]
    private static extern int RectangleNative(int[] xy, int xyCount, [Out] double[] output, int capacity);

    /// <summary>在零中心呼叫 cv::boxPoints 後，以 double 加回原圖中心。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_contour_box_points", CallingConvention = CallingConvention.Cdecl)]
    private static extern int BoxNative(double centerX, double centerY, double width, double height, double angle,
        [Out] double[] output, int capacity);
}
