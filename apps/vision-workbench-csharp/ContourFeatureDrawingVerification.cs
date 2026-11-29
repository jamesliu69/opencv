namespace VisionWorkbench;

/// <summary>以輸出 Bitmap 像素驗證質心、直線及旋轉橢圓的實際疊繪。</summary>
internal static class ContourFeatureDrawingVerification
{
    /// <summary>缺少繪製入口時先使驗收失敗；入口就緒後檢查明確像素。</summary>
    internal static void Run()
    {
        using var image = new Bitmap(64, 64);
        using Graphics graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
        using var centroidPen = new Pen(Color.HotPink);
        using var linePen = new Pen(Color.LimeGreen);
        using var ellipsePen = new Pen(Color.DodgerBlue);

        graphics.Clear(Color.Black);
        ContourFitDrawing.DrawCentroid(graphics, new ContourPoint(32, 32), centroidPen, 4f);
        Require(image.GetPixel(32, 32).ToArgb() == Color.HotPink.ToArgb() &&
            image.GetPixel(28, 32).ToArgb() == Color.HotPink.ToArgb(), "質心標記中心與水平刻線");

        graphics.Clear(Color.Black);
        var line = new ContourFittedLine(new ContourPoint(1, 0), new ContourPoint(32, 32));
        ContourFitDrawing.DrawLine(graphics, line, image.Size, linePen);
        Require(image.GetPixel(8, 32).ToArgb() == Color.LimeGreen.ToArgb() &&
            image.GetPixel(56, 32).ToArgb() == Color.LimeGreen.ToArgb(), "擬合直線延伸至畫布邊界");

        graphics.Clear(Color.Black);
        ContourFitDrawing.DrawEllipse(graphics,
            new ContourRotatedRect(new ContourPoint(32, 32), 20, 10, 0), ellipsePen);
        Require(image.GetPixel(42, 32).ToArgb() == Color.DodgerBlue.ToArgb() &&
            image.GetPixel(32, 37).ToArgb() == Color.DodgerBlue.ToArgb(), "擬合橢圓中心與旋轉外緣");

        graphics.Clear(Color.Black);
        ContourFitDrawing.DrawEllipse(graphics,
            new ContourRotatedRect(new ContourPoint(32, 32), 20, 10, 90), ellipsePen);
        Require(image.GetPixel(32, 42).ToArgb() == Color.DodgerBlue.ToArgb() &&
            image.GetPixel(27, 32).ToArgb() == Color.DodgerBlue.ToArgb() &&
            image.GetPixel(42, 32).ToArgb() == Color.Black.ToArgb(), "90 度擬合橢圓的旋轉軸端及原長軸位置");

        CheckCsvRows();
    }

    /// <summary>所有原始、衍生及矩與橢圓特徵記錄維持相同 CSV 欄數。</summary>
    private static void CheckCsvRows()
    {
        Point[] points = [new(30, 20), new(38, 24), new(38, 36), new(30, 40), new(22, 36), new(22, 24)];
        var contour = new ContourResult(Array.AsReadOnly(points), -1, -1, -1, -1,
            new Rectangle(22, 20, 17, 21), 160, 53);
        ContourFeatureResult feature = ContourFeatureAnalysis.Analyze(points,
            ContourFitMode.EllipseStandard, ContourDistance.L2, 0, 0.01, 0.01);
        object?[][] rows = ContourCsv.Rows([contour], [[]], ContourOverlayMode.None,
            [feature], ContourFitMode.EllipseStandard).ToArray();
        Require(rows.Length > 1 && rows.All(row => row.Length == rows[0].Length), "CSV 所有記錄的欄數一致");
        int featureColumn = Array.IndexOf(rows[0].Select(Convert.ToString).ToArray(), "特徵");
        int itemColumn = Array.IndexOf(rows[0].Select(Convert.ToString).ToArray(), "特徵項目");
        int valueColumn = Array.IndexOf(rows[0].Select(Convert.ToString).ToArray(), "特徵值");
        Require(rows.Skip(1).Any(row => Equals(row[featureColumn], "輪廓矩") && Equals(row[itemColumn], "m00")) &&
            rows.Skip(1).Any(row => Equals(row[featureColumn], "質心") && Equals(row[itemColumn], "質心X")) &&
            rows.Skip(1).Any(row => Equals(row[featureColumn], "橢圓擬合") && Equals(row[itemColumn], "角度度")) &&
            rows.Skip(1).Any(row => Equals(row[featureColumn], "橢圓擬合") &&
                Equals(row[itemColumn], "方法") && Equals(row[valueColumn], "標準")),
            "CSV 匯出矩、質心及橢圓擬合數值");

        ContourFeatureResult lineFeature = ContourFeatureAnalysis.Analyze(points,
            ContourFitMode.Line, ContourDistance.Huber, 2.5, 0.125, 0.25);
        object?[][] lineRows = ContourCsv.Rows([contour], [[]], ContourOverlayMode.None,
            [lineFeature], ContourFitMode.Line,
            new ContourFitSettings(ContourFitMode.Line, ContourDistance.Huber, 2.5, 0.125, 0.25)).ToArray();
        Require(lineRows.Any(row => Equals(row[featureColumn], "直線擬合") &&
                Equals(row[itemColumn], "距離") && Equals(row[valueColumn], "Huber")) &&
            lineRows.Any(row => Equals(row[featureColumn], "直線擬合") &&
                Equals(row[itemColumn], "距離參數") && Equals(row[valueColumn], 2.5)) &&
            lineRows.Any(row => Equals(row[featureColumn], "直線擬合") &&
                Equals(row[itemColumn], "r 刻度") && Equals(row[valueColumn], 0.125)) &&
            lineRows.Any(row => Equals(row[featureColumn], "直線擬合") &&
                Equals(row[itemColumn], "角度刻度") && Equals(row[valueColumn], 0.25)),
            "CSV 記錄直線演算法與參數");
    }

    private static void Require(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException($"輪廓特徵疊繪驗收失敗：{description}。");
    }
}
