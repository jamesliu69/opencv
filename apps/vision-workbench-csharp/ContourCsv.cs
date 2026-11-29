namespace VisionWorkbench;

/// <summary>列舉輪廓量測、原始頂點及選取幾何的衍生頂點供 CSV 匯出。</summary>
internal static class ContourCsv
{
    /// <summary>保留原本前 16 欄及其記錄，於末端附加具名衍生座標欄位。</summary>
    internal static IEnumerable<object?[]> Rows(ContourResult[] contours, ContourPoint[][] derived,
        ContourOverlayMode mode)
    {
        ArgumentNullException.ThrowIfNull(contours);
        ArgumentNullException.ThrowIfNull(derived);
        if (contours.Length != derived.Length)
            throw new ArgumentException("每個輪廓都必須有一組對應的衍生頂點。", nameof(derived));
        string geometryName = mode switch
        {
            ContourOverlayMode.None => "",
            ContourOverlayMode.ConvexHull => "凸包",
            ContourOverlayMode.ClosedApproximation => "封閉簡化",
            ContourOverlayMode.MinimumAreaRectangle => "最小旋轉框",
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        yield return ["記錄", "輪廓", "下一個", "上一個", "首個子輪廓", "父輪廓", "框X", "框Y", "寬", "高",
            "面積px²", "周長px", "點數", "頂點", "X", "Y", "衍生幾何", "衍生頂點", "衍生X", "衍生Y"];
        for (int index = 0; index < contours.Length; index++)
        {
            ContourResult item = contours[index];
            yield return ["輪廓", index, item.Next, item.Previous, item.FirstChild, item.Parent, item.Bounds.X,
                item.Bounds.Y, item.Bounds.Width, item.Bounds.Height, item.Area, item.Perimeter, item.Points.Count,
                null, null, null, null, null, null, null];
            for (int vertex = 0; vertex < item.Points.Count; vertex++)
            {
                Point point = item.Points[vertex];
                yield return ["頂點", index, null, null, null, null, null, null, null, null,
                    null, null, null, vertex, point.X, point.Y, null, null, null, null];
            }
            for (int vertex = 0; vertex < derived[index].Length; vertex++)
            {
                ContourPoint point = derived[index][vertex];
                // 使用數值型別，使 Csv.Cell 保留負座標的數字格式而不逸出成文字公式。
                yield return ["衍生頂點", index, null, null, null, null, null, null, null, null,
                    null, null, null, null, null, null, geometryName, vertex, point.X, point.Y];
            }
        }
    }
}
