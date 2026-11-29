using System.Drawing;
using System.Runtime.InteropServices;

namespace VisionWorkbench;

/// <summary>保存 OpenCV 輪廓的空間矩、中心矩、正規化矩及 Hu 不變量。</summary>
internal sealed record ContourMomentResult(double[] Raw, double[] Central, double[] Normalized, double[] Hu);

/// <summary>保存 OpenCV 平面直線的單位方向及線上原圖座標點。</summary>
internal readonly record struct ContourFittedLine(ContourPoint Direction, ContourPoint Point);

/// <summary>對應 OpenCV DistanceTypes；本版 fitLine 不支援 C。</summary>
internal enum ContourDistance { L1 = 1, L2 = 2, C = 3, L12 = 4, Fair = 5, Welsch = 6, Huber = 7 }

/// <summary>OpenCV 三種二維橢圓擬合方法。</summary>
internal enum ContourEllipseMethod { Standard, AMS, Direct }

/// <summary>對 OpenCV 輪廓矩、平面直線及橢圓擬合提供受限的 P/Invoke 入口。</summary>
internal static class ContourFeatures
{
    /// <summary>回傳絕對座標 raw moments，及平移不變的中心、正規化和 Hu moments；空輸入回零。</summary>
    internal static ContourMomentResult Moments(IReadOnlyList<Point> points)
    {
        int[] xy = Flatten(points);
        var raw = new double[10];
        var central = new double[7];
        var normalized = new double[7];
        var hu = new double[7];
        NativeVision.Check(MomentsNative(xy, xy.Length, raw, raw.Length, central, central.Length,
            normalized, normalized.Length, hu, hu.Length));
        return new ContourMomentResult(raw, central, normalized, hu);
    }

    /// <summary>以 OpenCV 指定距離擬合平面直線；允許單點，距離參數須為有限非負值。</summary>
    internal static ContourFittedLine FitLine(IReadOnlyList<Point> points,
        ContourDistance distance = ContourDistance.L2, double param = 0, double reps = 0.01, double aeps = 0.01)
    {
        int[] xy = Flatten(points);
        if (xy.Length == 0)
            throw new ArgumentException("fitLine 至少需要一個頂點。", nameof(points));
        if (!Enum.IsDefined(distance))
            throw new ArgumentOutOfRangeException(nameof(distance), "未知的 OpenCV 距離型別。");
        if (distance == ContourDistance.C)
            throw new ArgumentException("本版 OpenCV fitLine 不支援 DIST_C (3)。", nameof(distance));
        ValidateParameter(param, nameof(param));
        ValidateParameter(reps, nameof(reps));
        ValidateParameter(aeps, nameof(aeps));
        var output = new double[4];
        NativeVision.Check(FitLineNative(xy, xy.Length, (int)distance, param, reps, aeps, output, output.Length));
        return new ContourFittedLine(new ContourPoint(output[0], output[1]), new ContourPoint(output[2], output[3]));
    }

    /// <summary>擬合至少五個整數頂點的橢圓，回傳中心、軸長及 OpenCV 角度。</summary>
    internal static ContourRotatedRect FitEllipse(IReadOnlyList<Point> points,
        ContourEllipseMethod method = ContourEllipseMethod.Standard)
    {
        int[] xy = Flatten(points);
        if (xy.Length / 2 < 5)
            throw new ArgumentException("橢圓擬合至少需要五個頂點。", nameof(points));
        if (!Enum.IsDefined(method))
            throw new ArgumentOutOfRangeException(nameof(method), "未知的橢圓擬合方法。");
        var output = new double[5];
        NativeVision.Check(FitEllipseNative(xy, xy.Length, (int)method, output, output.Length));
        return new ContourRotatedRect(new ContourPoint(output[0], output[1]), output[2], output[3], output[4]);
    }

    /// <summary>複製點座標並與原生橋接共用頂點數及 Float32 跨度限制。</summary>
    private static int[] Flatten(IReadOnlyList<Point> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        int count = points.Count;
        if (count > ContourGeometry.MaximumPointCount)
            throw new ArgumentException($"單次幾何運算最多接受 {ContourGeometry.MaximumPointCount:N0} 個頂點。", nameof(points));
        var xy = new int[checked(count * 2)];
        if (count == 0) return xy;
        int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        for (int index = 0; index < count; index++)
        {
            Point point = points[index];
            xy[index * 2] = point.X;
            xy[index * 2 + 1] = point.Y;
            minX = Math.Min(minX, point.X); maxX = Math.Max(maxX, point.X);
            minY = Math.Min(minY, point.Y); maxY = Math.Max(maxY, point.Y);
        }
        if ((long)maxX - minX > ContourGeometry.MaximumCoordinateSpan ||
            (long)maxY - minY > ContourGeometry.MaximumCoordinateSpan)
            throw new ArgumentException($"每軸頂點跨度不可超過 {ContourGeometry.MaximumCoordinateSpan:N0}。", nameof(points));
        return xy;
    }

    /// <summary>防止 double 轉 Float32 溢位並拒絕負的擬合參數。</summary>
    private static void ValidateParameter(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0 || value > float.MaxValue)
            throw new ArgumentOutOfRangeException(name, "fitLine 參數須為可表示的有限非負數值。");
    }

    [DllImport(NativeVision.Library, EntryPoint = "vw_contour_moments", CallingConvention = CallingConvention.Cdecl)]
    private static extern int MomentsNative(int[] xy, int xyCount,
        [Out] double[] raw, int rawCapacity, [Out] double[] central, int centralCapacity,
        [Out] double[] normalized, int normalizedCapacity, [Out] double[] hu, int huCapacity);

    [DllImport(NativeVision.Library, EntryPoint = "vw_contour_fit_line", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FitLineNative(int[] xy, int xyCount, int distance,
        double param, double reps, double aeps, [Out] double[] output, int capacity);

    [DllImport(NativeVision.Library, EntryPoint = "vw_contour_fit_ellipse", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FitEllipseNative(int[] xy, int xyCount, int method, [Out] double[] output, int capacity);
}
