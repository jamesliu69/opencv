using System.Runtime.InteropServices;

namespace VisionWorkbench;

/// <summary>由實際原生橋接驗證輪廓矩、直線擬合及三種橢圓擬合。</summary>
internal static class ContourFeaturesVerification
{
    /// <summary>核對矩的階數與絕對座標、擬合精度、退化及原生緩衝區契約。</summary>
    internal static void Run()
    {
        CheckMoments();
        CheckFitLine();
        CheckFitEllipse();
        CheckNativeBuffers();
    }

    private static void CheckMoments()
    {
        Point[] square = [new(0, 0), new(4, 0), new(4, 4), new(0, 4)];
        ContourMomentResult moments = ContourFeatures.Moments(square);
        Require(moments.Raw.Length == 10 && moments.Central.Length == 7 &&
            moments.Normalized.Length == 7 && moments.Hu.Length == 7, "輪廓矩數量與順序");
        Near(moments.Raw[0], 16, "m00");
        Near(moments.Raw[1], 32, "m10");
        Near(moments.Raw[2], 32, "m01");
        Near(moments.Raw[3], 256.0 / 3, "m20");
        Near(moments.Raw[4], 64, "m11");
        Near(moments.Raw[5], 256.0 / 3, "m02");
        Near(moments.Raw[6], 256, "m30");
        Near(moments.Raw[7], 512.0 / 3, "m21");
        Near(moments.Raw[8], 512.0 / 3, "m12");
        Near(moments.Raw[9], 256, "m03");
        Near(moments.Central[0], 64.0 / 3, "mu20");
        Near(moments.Central[1], 0, "mu11");
        Near(moments.Central[2], 64.0 / 3, "mu02");
        Near(moments.Central[3], 0, "mu30");
        Near(moments.Central[4], 0, "mu21");
        Near(moments.Central[5], 0, "mu12");
        Near(moments.Central[6], 0, "mu03");
        Near(moments.Normalized[0], 1.0 / 12, "nu20");
        Near(moments.Normalized[1], 0, "nu11");
        Near(moments.Normalized[2], 1.0 / 12, "nu02");
        for (int index = 3; index < 7; index++)
            NearTight(moments.Normalized[index], 0, $"三階正規化矩 {index}");
        Near(moments.Hu[0], 1.0 / 6, "Hu 1");
        Near(moments.Hu[1], 0, "Hu 2");
        for (int index = 2; index < 7; index++)
            NearTight(moments.Hu[index], 0, $"Hu {index + 1}");
        Require(moments.Normalized.All(double.IsFinite) && moments.Hu.All(double.IsFinite), "正規化矩及 Hu 須有限");

        Point origin = new(int.MaxValue - 4, int.MinValue + 4);
        Point[] shifted = square.Select(point => new Point(point.X + origin.X, point.Y + origin.Y)).ToArray();
        ContourMomentResult translated = ContourFeatures.Moments(shifted);
        double centerX = origin.X + 2, centerY = origin.Y + 2;
        Near(translated.Raw[0], 16, "平移後 m00");
        NearRelative(translated.Raw[1], 16 * centerX, "平移後絕對 m10");
        NearRelative(translated.Raw[2], 16 * centerY, "平移後絕對 m01");
        NearRelative(translated.Raw[3], 16 * (centerX * centerX + 4.0 / 3), "平移後絕對 m20");
        NearRelative(translated.Raw[4], 16 * centerX * centerY, "平移後絕對 m11");
        NearRelative(translated.Raw[5], 16 * (centerY * centerY + 4.0 / 3), "平移後絕對 m02");
        NearRelative(translated.Raw[6], 16 * (centerX * centerX * centerX + 4 * centerX), "平移後絕對 m30");
        NearRelative(translated.Raw[7], 16 * (centerX * centerX + 4.0 / 3) * centerY, "平移後絕對 m21");
        NearRelative(translated.Raw[8], 16 * centerX * (centerY * centerY + 4.0 / 3), "平移後絕對 m12");
        NearRelative(translated.Raw[9], 16 * (centerY * centerY * centerY + 4 * centerY), "平移後絕對 m03");
        for (int index = 0; index < 7; index++)
        {
            Near(translated.Central[index], moments.Central[index], $"平移不變中心矩 {index}");
            Near(translated.Normalized[index], moments.Normalized[index], $"平移不變正規化矩 {index}");
            Near(translated.Hu[index], moments.Hu[index], $"平移不變 Hu 矩 {index}");
        }

        Point[] asymmetric = [new(0, 0), new(5, 1), new(4, 6), new(1, 4)];
        ContourMomentResult baseMoments = ContourFeatures.Moments(asymmetric);
        Point extremeOrigin = new(int.MaxValue - 5, int.MinValue);
        Point[] shiftedAsymmetric = asymmetric.Select(point =>
            new Point(point.X + extremeOrigin.X, point.Y + extremeOrigin.Y)).ToArray();
        ContourMomentResult shiftedMoments = ContourFeatures.Moments(shiftedAsymmetric);
        double x0 = extremeOrigin.X, y0 = extremeOrigin.Y;
        double x02 = x0 * x0, y02 = y0 * y0;
        double[] translatedRaw =
        [
            baseMoments.Raw[0],
            baseMoments.Raw[1] + x0 * baseMoments.Raw[0],
            baseMoments.Raw[2] + y0 * baseMoments.Raw[0],
            baseMoments.Raw[3] + 2 * x0 * baseMoments.Raw[1] + x02 * baseMoments.Raw[0],
            baseMoments.Raw[4] + x0 * baseMoments.Raw[2] + y0 * baseMoments.Raw[1] + x0 * y0 * baseMoments.Raw[0],
            baseMoments.Raw[5] + 2 * y0 * baseMoments.Raw[2] + y02 * baseMoments.Raw[0],
            baseMoments.Raw[6] + 3 * x0 * baseMoments.Raw[3] + 3 * x02 * baseMoments.Raw[1] + x02 * x0 * baseMoments.Raw[0],
            baseMoments.Raw[7] + y0 * baseMoments.Raw[3] + 2 * x0 * baseMoments.Raw[4] + 2 * x0 * y0 * baseMoments.Raw[1]
                + x02 * baseMoments.Raw[2] + x02 * y0 * baseMoments.Raw[0],
            baseMoments.Raw[8] + x0 * baseMoments.Raw[5] + 2 * y0 * baseMoments.Raw[4] + 2 * x0 * y0 * baseMoments.Raw[2]
                + y02 * baseMoments.Raw[1] + x0 * y02 * baseMoments.Raw[0],
            baseMoments.Raw[9] + 3 * y0 * baseMoments.Raw[5] + 3 * y02 * baseMoments.Raw[2] + y02 * y0 * baseMoments.Raw[0]
        ];
        for (int index = 0; index < translatedRaw.Length; index++)
            NearRelative(shiftedMoments.Raw[index], translatedRaw[index], $"非對稱輪廓平移 raw moment {index}");
        for (int index = 0; index < 7; index++)
        {
            NearTight(shiftedMoments.Central[index], baseMoments.Central[index], $"非對稱輪廓平移 central moment {index}");
            NearTight(shiftedMoments.Normalized[index], baseMoments.Normalized[index], $"非對稱輪廓平移 normalized moment {index}");
            NearTight(shiftedMoments.Hu[index], baseMoments.Hu[index], $"非對稱輪廓平移 Hu moment {index}");
        }

        ContourMomentResult reversed = ContourFeatures.Moments(square.Reverse().ToArray());
        for (int index = 0; index < 10; index++)
            NearTight(reversed.Raw[index], moments.Raw[index], $"反向輪廓 raw moment {index}");
        for (int index = 0; index < 7; index++)
        {
            NearTight(reversed.Central[index], moments.Central[index], $"反向輪廓 central moment {index}");
            NearTight(reversed.Normalized[index], moments.Normalized[index], $"反向輪廓 normalized moment {index}");
            NearTight(reversed.Hu[index], moments.Hu[index], $"反向輪廓 Hu moment {index}");
        }
        ContourMomentResult zeroArea = ContourFeatures.Moments([Point.Empty, new Point(1, 1), new Point(2, 2)]);
        Require(zeroArea.Raw.Concat(zeroArea.Central).Concat(zeroArea.Normalized).Concat(zeroArea.Hu)
            .All(value => value == 0), "零面積共線輪廓矩回零");

        ContourMomentResult empty = ContourFeatures.Moments([]);
        Require(empty.Raw.Concat(empty.Central).Concat(empty.Normalized).Concat(empty.Hu).All(value => value == 0), "空輪廓矩回零");
        Point[] before = square.ToArray();
        _ = ContourFeatures.Moments(square);
        Require(square.SequenceEqual(before), "moments 不修改輸入");
        Reject(() => ContourFeatures.Moments(null!));
        Reject(() => ContourFeatures.Moments([Point.Empty, new Point(ContourGeometry.MaximumCoordinateSpan + 1, 0)]));
        Reject(() => ContourFeatures.Moments(new Point[ContourGeometry.MaximumPointCount + 1]));
    }

    private static void CheckFitLine()
    {
        Point[] horizontal = [new(1, 2), new(3, 2), new(5, 2), new(7, 2)];
        foreach (ContourDistance distance in new[] { ContourDistance.L1, ContourDistance.L2, ContourDistance.L12,
            ContourDistance.Fair, ContourDistance.Welsch, ContourDistance.Huber })
        {
            ContourFittedLine line = ContourFeatures.FitLine(horizontal, distance, param: 0, reps: 0.01, aeps: 0.01);
            Near(Math.Abs(line.Direction.X), 1, $"{distance} 水平方向 X");
            Near(line.Direction.Y, 0, $"{distance} 水平方向 Y");
            Near(line.Point.Y, 2, $"{distance} 通過已知水平線");
            Require(double.IsFinite(line.Point.X), $"{distance} 線上點有限");
        }
        Point[] outlier = Enumerable.Range(-10, 21).Select(x => new Point(x, 0))
            .Append(new Point(0, 40)).ToArray();
        ContourFittedLine leastSquares = ContourFeatures.FitLine(outlier, ContourDistance.L2);
        Require(Math.Abs(leastSquares.Direction.Y) > 0.9, "L2 受離群點影響而偏向垂直");
        foreach (ContourDistance distance in new[] { ContourDistance.L1, ContourDistance.L12,
            ContourDistance.Fair, ContourDistance.Welsch, ContourDistance.Huber })
        {
            ContourFittedLine robust = ContourFeatures.FitLine(outlier, distance);
            Require(Math.Abs(robust.Direction.X) > 0.98 && Math.Abs(robust.Direction.Y) < 0.2,
                $"{distance} 穩健擬合保留水平主體");
        }
        Point[] repeated = [new(5, -2), new(5, -2), new(5, -2), new(5, -2), new(5, -2)];
        foreach (ContourDistance distance in new[] { ContourDistance.L1, ContourDistance.L2, ContourDistance.L12,
            ContourDistance.Fair, ContourDistance.Welsch, ContourDistance.Huber })
        {
            ContourFittedLine line = ContourFeatures.FitLine(repeated, distance);
            Require(double.IsFinite(line.Direction.X) && double.IsFinite(line.Direction.Y) &&
                double.IsFinite(line.Point.X) && double.IsFinite(line.Point.Y), $"{distance} 重複點直線保持有限");
        }

        ContourFittedLine single = ContourFeatures.FitLine([new Point(int.MaxValue, int.MinValue)]);
        Near(single.Direction.X, 1, "單點直線方向 X");
        Near(single.Direction.Y, 0, "單點直線方向 Y");
        Require(single.Point == new ContourPoint(int.MaxValue, int.MinValue), "單點直線通過原圖座標");

        Point offset = new(int.MinValue, int.MaxValue - 6);
        Point[] vertical = new[] { new Point(2, 0), new Point(2, 2), new Point(2, 6) }
            .Select(point => new Point(point.X + offset.X, point.Y + offset.Y)).ToArray();
        ContourFittedLine shifted = ContourFeatures.FitLine(vertical);
        Near(Math.Abs(shifted.Direction.Y), 1, "Int32 偏移後垂直方向 Y");
        Near(shifted.Direction.X, 0, "Int32 偏移後垂直方向 X");
        Near(shifted.Point.X, offset.X + 2, "Int32 偏移後線上 X");
        Near(shifted.Point.Y, offset.Y + 8.0 / 3, "Int32 偏移後線上 Y");

        Reject(() => ContourFeatures.FitLine([]));
        Reject(() => ContourFeatures.FitLine(horizontal, ContourDistance.C));
        Reject(() => ContourFeatures.FitLine(horizontal, (ContourDistance)99));
        Reject(() => ContourFeatures.FitLine(horizontal, param: double.NaN));
        Reject(() => ContourFeatures.FitLine(horizontal, reps: double.PositiveInfinity));
        Reject(() => ContourFeatures.FitLine(horizontal, aeps: -1));
    }

    private static void CheckFitEllipse()
    {
        Point[] ellipse = CreateRotatedEllipse(10, -5);
        Point[] fivePoints = [ellipse[0], ellipse[2], ellipse[4], ellipse[6], ellipse[8]];
        ContourRotatedRect fivePointFit = ContourFeatures.FitEllipse(fivePoints, ContourEllipseMethod.Standard);
        CheckKnownEllipse(fivePointFit, "Standard 五點路徑");
        foreach (ContourEllipseMethod method in Enum.GetValues<ContourEllipseMethod>())
        {
            ContourRotatedRect fit = ContourFeatures.FitEllipse(ellipse, method);
            double tolerance = method == ContourEllipseMethod.AMS ? 0.5 : 0.025;
            CheckKnownEllipse(fit, $"{method} 旋轉橢圓", tolerance);
        }

        Point origin = new(int.MaxValue - 51, int.MinValue + 41);
        Point[] shiftedPoints = ellipse.Select(point => new Point(point.X + origin.X, point.Y + origin.Y)).ToArray();
        ContourRotatedRect shifted = ContourFeatures.FitEllipse(shiftedPoints, ContourEllipseMethod.Direct);
        Near(shifted.Center.X, origin.X + 10, "極端 Int32 偏移橢圓中心 X");
        Near(shifted.Center.Y, origin.Y - 5, "極端 Int32 偏移橢圓中心 Y");

        Point[] before = ellipse.ToArray();
        _ = ContourFeatures.FitEllipse(ellipse);
        Require(ellipse.SequenceEqual(before), "橢圓擬合不修改輸入");
        Reject(() => ContourFeatures.FitEllipse(ellipse[..4]));
        Reject(() => ContourFeatures.FitEllipse(ellipse, (ContourEllipseMethod)99));
        CheckDegenerateEllipse(Enumerable.Repeat(new Point(8, -4), 6).ToArray(), "重複點橢圓");
        CheckDegenerateEllipse(Enumerable.Range(0, 7).Select(index => new Point(index - 3, 2 * index + 1)).ToArray(), "共線橢圓");
        Reject(() => ContourFeatures.FitEllipse(new Point[ContourGeometry.MaximumPointCount + 1]));
        Reject(() => ContourFeatures.FitEllipse([Point.Empty, new Point(ContourGeometry.MaximumCoordinateSpan + 1, 0),
            new(0, 1), new(1, 0), new(1, 1)]));
    }

    private static Point[] CreateRotatedEllipse(int centerX, int centerY)
    {
        // 將半徑 25×50 的橢圓以 cos=3/5、sin=4/5 旋轉，採用整數格點上的精確橢圓點。
        Point[] local =
        [
            new(25, 0), new(15, 40), new(0, 50), new(-15, 40), new(-25, 0), new(-20, 30),
            new(0, -50), new(20, -30), new(15, -40), new(-15, -40), new(-20, -30), new(20, 30)
        ];
        return local.Select(point => new Point(centerX + (3 * point.X - 4 * point.Y) / 5,
            centerY + (4 * point.X + 3 * point.Y) / 5)).ToArray();
    }

    private static void CheckKnownEllipse(ContourRotatedRect fit, string name, double pixelTolerance = 0.025)
    {
        Near(fit.Center.X, 10, $"{name} 中心 X", pixelTolerance);
        Near(fit.Center.Y, -5, $"{name} 中心 Y", pixelTolerance);
        double shortAxisAngle = 53.13010235415598;
        double longAxisAngle = 143.13010235415598;
        bool widthIsShortAxis = fit.Width <= fit.Height;
        Near(fit.Width, widthIsShortAxis ? 50 : 100, $"{name} 寬軸", pixelTolerance);
        Near(fit.Height, widthIsShortAxis ? 100 : 50, $"{name} 高軸", pixelTolerance);
        double expectedWidthAngle = widthIsShortAxis ? shortAxisAngle : longAxisAngle;
        double angleError = AngularDistanceModulo180(fit.AngleDegrees, expectedWidthAngle);
        Require(double.IsFinite(fit.AngleDegrees) && angleError <= 1,
            $"{name} 寬軸方向須符合旋轉後的橢圓軸（誤差 {angleError:F3}°）");
    }

    private static double AngularDistanceModulo180(double actual, double expected)
    {
        double difference = Math.Abs((actual - expected) % 180);
        return Math.Min(difference, 180 - difference);
    }

    private static void CheckDegenerateEllipse(Point[] points, string name)
    {
        ContourRotatedRect result;
        try
        {
            result = ContourFeatures.FitEllipse(points);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            // OpenCV 對奇異點集可拒絕；橋接不得讓非有限參數進入呼叫端。
            return;
        }
        Require(double.IsFinite(result.Center.X) && double.IsFinite(result.Center.Y) &&
            double.IsFinite(result.Width) && result.Width >= 0 && double.IsFinite(result.Height) && result.Height >= 0 &&
            double.IsFinite(result.AngleDegrees), $"{name} 若成功必須回傳有限非負參數");
    }

    private static void CheckNativeBuffers()
    {
        int[] square = [0, 0, 4, 0, 4, 4, 0, 4];
        double[] raw = Enumerable.Repeat(-123.0, 10).ToArray();
        double[] central = Enumerable.Repeat(-123.0, 7).ToArray();
        double[] normalized = Enumerable.Repeat(-123.0, 7).ToArray();
        double[] hu = Enumerable.Repeat(-123.0, 7).ToArray();
        Require(MomentsNative(square, square.Length, raw, 9, central, central.Length, normalized,
            normalized.Length, hu, hu.Length) != 0 &&
            raw.Concat(central).Concat(normalized).Concat(hu).All(value => value == -123), "moments 容量不足時不寫入任何輸出");

        double[] line = Enumerable.Repeat(-123.0, 4).ToArray();
        Require(FitLineNative(square, square.Length, (int)ContourDistance.L2, 0, 0, 0, line, 3) != 0 && line.All(value => value == -123),
            "fitLine 容量不足時不寫入");
        double[] ellipse = Enumerable.Repeat(-123.0, 5).ToArray();
        Require(FitEllipseNative(square, square.Length, (int)ContourEllipseMethod.Standard, ellipse, 4) != 0 &&
            ellipse.All(value => value == -123), "橢圓擬合容量不足時不寫入");

        Require(FitLineNative(square, square.Length, (int)ContourDistance.C, 0, 0, 0, line, line.Length) != 0 &&
            line.All(value => value == -123), "原生入口拒絕 DIST_C 且保留輸出緩衝");
        Require(FitEllipseNative(square, square.Length, 0, ellipse, ellipse.Length) != 0 &&
            ellipse.All(value => value == -123), "原生入口拒絕少於五點且保留輸出緩衝");
    }

    private static void Near(double actual, double expected, string name, double tolerance = 0.025)
    {
        if (!double.IsFinite(actual) || Math.Abs(actual - expected) > tolerance)
            throw new InvalidOperationException($"輪廓矩及擬合驗收失敗：{name}，實際 {actual:R}，預期 {expected:R}。");
    }

    private static void NearRelative(double actual, double expected, string name)
    {
        double tolerance = Math.Max(1e-8, Math.Abs(expected) * 2e-14);
        if (!double.IsFinite(actual) || Math.Abs(actual - expected) > tolerance)
            throw new InvalidOperationException($"輪廓矩及擬合驗收失敗：{name}，實際 {actual:R}，預期 {expected:R}。");
    }

    private static void NearTight(double actual, double expected, string name)
    {
        if (!double.IsFinite(actual) || Math.Abs(actual - expected) > 1e-10)
            throw new InvalidOperationException($"輪廓矩及擬合驗收失敗：{name}，實際 {actual:R}，預期 {expected:R}。");
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException($"輪廓矩及擬合驗收失敗：{name}。");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return; }
        throw new InvalidOperationException("輪廓矩及擬合未拒絕無效輸入。");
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
