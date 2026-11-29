namespace VisionWorkbench;

/// <summary>列舉輪廓量測、原始頂點及選取幾何的衍生頂點供 CSV 匯出。</summary>
internal static class ContourCsv
{
    /// <summary>保留原本前 16 欄及其記錄，於末端附加具名衍生座標欄位。</summary>
    internal static IEnumerable<object?[]> Rows(ContourResult[] contours, ContourPoint[][] derived,
        ContourOverlayMode mode, ContourFeatureResult[]? features = null, ContourFitMode fitMode = ContourFitMode.None,
        ContourFitSettings? fitSettings = null)
    {
        ArgumentNullException.ThrowIfNull(contours);
        ArgumentNullException.ThrowIfNull(derived);
        if (contours.Length != derived.Length)
            throw new ArgumentException("每個輪廓都必須有一組對應的衍生頂點。", nameof(derived));
        if (features is not null && contours.Length != features.Length)
            throw new ArgumentException("每個輪廓都必須有一組對應的輪廓特徵。", nameof(features));
        if (fitSettings is not null && fitSettings.Mode != fitMode)
            throw new ArgumentException("CSV 擬合設定必須與選取的擬合模式一致。", nameof(fitSettings));
        ContourFitSettings settings = fitSettings ?? new ContourFitSettings(fitMode, ContourDistance.L2, 0, 0.01, 0.01);
        string geometryName = mode switch
        {
            ContourOverlayMode.None => "",
            ContourOverlayMode.ConvexHull => "凸包",
            ContourOverlayMode.ClosedApproximation => "封閉簡化",
            ContourOverlayMode.MinimumAreaRectangle => "最小旋轉框",
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        yield return ["記錄", "輪廓", "下一個", "上一個", "首個子輪廓", "父輪廓", "框X", "框Y", "寬", "高",
            "面積px²", "周長px", "點數", "頂點", "X", "Y", "衍生幾何", "衍生頂點", "衍生X", "衍生Y",
            "特徵", "特徵項目", "特徵值"];
        for (int index = 0; index < contours.Length; index++)
        {
            ContourResult item = contours[index];
            yield return ["輪廓", index, item.Next, item.Previous, item.FirstChild, item.Parent, item.Bounds.X,
                item.Bounds.Y, item.Bounds.Width, item.Bounds.Height, item.Area, item.Perimeter, item.Points.Count,
                null, null, null, null, null, null, null, null, null, null];
            for (int vertex = 0; vertex < item.Points.Count; vertex++)
            {
                Point point = item.Points[vertex];
                yield return ["頂點", index, null, null, null, null, null, null, null, null,
                    null, null, null, vertex, point.X, point.Y, null, null, null, null, null, null, null];
            }
            for (int vertex = 0; vertex < derived[index].Length; vertex++)
            {
                ContourPoint point = derived[index][vertex];
                // 使用數值型別，使 Csv.Cell 保留負座標的數字格式而不逸出成文字公式。
                yield return ["衍生頂點", index, null, null, null, null, null, null, null, null,
                    null, null, null, null, null, null, geometryName, vertex, point.X, point.Y, null, null, null];
            }
            if (features is not null)
                foreach (object?[] featureRow in FeatureRows(features[index], fitMode, settings))
                    yield return ["輪廓特徵", index, null, null, null, null, null, null, null, null,
                        null, null, null, null, null, null, null, null, null, null,
                        featureRow[0], featureRow[1], featureRow[2]];
        }
    }

    /// <summary>依 OpenCV Moments 欄位順序匯出原始、中心、正規化及 Hu 矩。</summary>
    private static IEnumerable<object?[]> FeatureRows(ContourFeatureResult feature, ContourFitMode fitMode,
        ContourFitSettings settings)
    {
        string[] rawNames = ["m00", "m10", "m01", "m20", "m11", "m02", "m30", "m21", "m12", "m03"];
        string[] centralNames = ["mu20", "mu11", "mu02", "mu30", "mu21", "mu12", "mu03"];
        string[] normalizedNames = ["nu20", "nu11", "nu02", "nu30", "nu21", "nu12", "nu03"];
        for (int index = 0; index < feature.Moments.Raw.Length; index++)
            yield return ["輪廓矩", rawNames[index], feature.Moments.Raw[index]];
        for (int index = 0; index < feature.Moments.Central.Length; index++)
            yield return ["輪廓矩", centralNames[index], feature.Moments.Central[index]];
        for (int index = 0; index < feature.Moments.Normalized.Length; index++)
            yield return ["輪廓矩", normalizedNames[index], feature.Moments.Normalized[index]];
        for (int index = 0; index < feature.Moments.Hu.Length; index++)
            yield return ["輪廓矩", $"hu{index + 1}", feature.Moments.Hu[index]];

        if (feature.Centroid is ContourPoint centroid)
        {
            yield return ["質心", "質心X", centroid.X];
            yield return ["質心", "質心Y", centroid.Y];
            yield return ["質心", "質心狀態", "完成"];
        }
        else
        {
            yield return ["質心", "質心狀態", "無法計算（m00=0）"];
        }

        if (fitMode == ContourFitMode.None) yield break;
        string featureName = fitMode == ContourFitMode.Line ? "直線擬合" : "橢圓擬合";
        yield return [featureName, "狀態", feature.FitStatus];
        if (fitMode == ContourFitMode.Line)
        {
            yield return [featureName, "距離", DistanceName(settings.Distance)];
            yield return [featureName, "距離參數", settings.Param];
            yield return [featureName, "r 刻度", settings.Reps];
            yield return [featureName, "角度刻度", settings.Aeps];
        }
        else
        {
            yield return [featureName, "方法", EllipseMethodName(fitMode)];
        }
        if (feature.Line is ContourFittedLine line)
        {
            yield return [featureName, "方向X", line.Direction.X];
            yield return [featureName, "方向Y", line.Direction.Y];
            yield return [featureName, "通過點X", line.Point.X];
            yield return [featureName, "通過點Y", line.Point.Y];
        }
        if (feature.Ellipse is ContourRotatedRect ellipse)
        {
            yield return [featureName, "中心X", ellipse.Center.X];
            yield return [featureName, "中心Y", ellipse.Center.Y];
            yield return [featureName, "寬", ellipse.Width];
            yield return [featureName, "高", ellipse.Height];
            yield return [featureName, "角度度", ellipse.AngleDegrees];
        }
    }

    /// <summary>以可讀演算法名稱輸出支援的直線距離類型。</summary>
    private static string DistanceName(ContourDistance distance) => distance switch
    {
        ContourDistance.L1 => "L1",
        ContourDistance.L2 => "L2",
        ContourDistance.L12 => "L12",
        ContourDistance.Fair => "Fair",
        ContourDistance.Welsch => "Welsch",
        ContourDistance.Huber => "Huber",
        _ => throw new ArgumentOutOfRangeException(nameof(distance))
    };

    /// <summary>以 CSV 使用的名稱表示所選橢圓擬合演算法。</summary>
    private static string EllipseMethodName(ContourFitMode fitMode) => fitMode switch
    {
        ContourFitMode.EllipseStandard => "標準",
        ContourFitMode.EllipseAms => "AMS",
        ContourFitMode.EllipseDirect => "Direct",
        _ => throw new ArgumentOutOfRangeException(nameof(fitMode))
    };
}
