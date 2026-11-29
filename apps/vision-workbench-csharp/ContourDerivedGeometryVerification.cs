using System.Globalization;

namespace VisionWorkbench;

/// <summary>由輪廓頂點驗證 AOI 疊繪衍生幾何及原輸入保護。</summary>
internal static class ContourDerivedGeometryVerification
{
    /// <summary>核對凸包、指定誤差的封閉近似及最小旋轉框輸出。</summary>
    internal static void Run()
    {
        Point[] concave = [new(0, 0), new(4, 0), new(4, 3), new(2, 1), new(0, 3)];
        Point[] original = concave.ToArray();

        ContourPoint[] hull = ContourDerivedGeometry.Create(concave, ContourOverlayMode.ConvexHull, 0);
        Require(hull.Length == 4 && hull.Select(ToPoint).ToHashSet().SetEquals(
            [new Point(0, 0), new Point(4, 0), new Point(4, 3), new Point(0, 3)]), "凹多邊形凸包頂點");

        ContourPoint[] simplified = ContourDerivedGeometry.Create(concave, ContourOverlayMode.ClosedApproximation, 0.01);
        Require(simplified.Select(ToPoint).SequenceEqual(concave), "封閉近似保留指定 epsilon 內頂點");
        Require(ContourDerivedGeometry.Create(concave, ContourOverlayMode.ClosedApproximation, 10).Length == 1,
            "封閉近似採用指定 epsilon");

        ContourPoint[] rectangle = ContourDerivedGeometry.Create(concave, ContourOverlayMode.MinimumAreaRectangle, 0);
        Require(rectangle.Length == 4 && rectangle.All(point =>
            new[] { new ContourPoint(0, 0), new(4, 0), new(4, 3), new(0, 3) }.Any(expected => Near(point, expected))),
            "凹多邊形最小矩形四角");

        Require(ContourDerivedGeometry.Create(concave, ContourOverlayMode.None, 0).Length == 0, "原始模式沒有衍生點");
        Point singleton = new(7, -3);
        foreach (ContourOverlayMode mode in new[] { ContourOverlayMode.ConvexHull, ContourOverlayMode.ClosedApproximation,
            ContourOverlayMode.MinimumAreaRectangle })
        {
            ContourPoint[] result = ContourDerivedGeometry.Create([singleton], mode, 0);
            Require(result.Length == (mode == ContourOverlayMode.MinimumAreaRectangle ? 4 : 1) &&
                result.All(point => Near(point, new ContourPoint(singleton.X, singleton.Y))), "單點衍生幾何");
        }

        Require(concave.SequenceEqual(original), "衍生運算不修改原始輪廓");
        Reject(() => ContourDerivedGeometry.Create(concave, ContourOverlayMode.ClosedApproximation, double.NaN));
        Reject(() => ContourDerivedGeometry.Create(concave, ContourOverlayMode.ClosedApproximation, -1));

        CheckDegenerateDrawing();
        CheckNegativeCsvCoordinates();
    }

    /// <summary>退化旋轉框重複四角仍須繪出像素或共線線段。</summary>
    private static void CheckDegenerateDrawing()
    {
        using var image = new Bitmap(10, 10);
        using Graphics graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
        using var pen = new Pen(Color.Yellow);
        using var point = new SolidBrush(Color.Yellow);

        graphics.Clear(Color.Black);
        ContourOverlayDrawing.Draw(graphics, pen, point, [new(3, 3), new(3, 3), new(3, 3), new(3, 3)]);
        Require(image.GetPixel(3, 3).ToArgb() == Color.Yellow.ToArgb(), "單一唯一角點必須繪出點");

        graphics.Clear(Color.Black);
        ContourOverlayDrawing.Draw(graphics, pen, point, [new(1, 5), new(1, 5), new(8, 5), new(8, 5)]);
        Require(image.GetPixel(4, 5).ToArgb() == Color.Yellow.ToArgb(), "兩個唯一角點必須繪出共線線段");
    }

    /// <summary>經過實際 CSV 寫入後仍可將負次像素座標讀回為數值。</summary>
    private static void CheckNegativeCsvCoordinates()
    {
        string path = Path.Combine(Path.GetTempPath(), $"workbench-contour-csv-{Guid.NewGuid():N}.csv");
        var contour = new ContourResult(Array.AsReadOnly(new[] { new Point(2, 4) }), -1, -1, -1, -1,
            new Rectangle(2, 4, 1, 1), 0, 0);
        var contours = new[] { contour };
        var derived = new[] { new[] { new ContourPoint(-12.125, -3.75) } };
        try
        {
            Csv.Write(path, ContourCsv.Rows(contours, derived, ContourOverlayMode.MinimumAreaRectangle));
            string[] lines = File.ReadAllLines(path);
            string[] header = lines[0].TrimStart('\uFEFF').Split(',');
            int recordColumn = Array.IndexOf(header, "記錄");
            int geometryColumn = Array.IndexOf(header, "衍生幾何");
            int xColumn = Array.IndexOf(header, "衍生X");
            int yColumn = Array.IndexOf(header, "衍生Y");
            string[] row = lines.Skip(1).Select(line => line.Split(','))
                .Single(fields => fields[recordColumn] == "衍生頂點");
            Require(row[geometryColumn] == "最小旋轉框" &&
                double.TryParse(row[xColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) && x == -12.125 &&
                double.TryParse(row[yColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) && y == -3.75,
                "負座標 CSV 數值往返及次像素精度");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static Point ToPoint(ContourPoint point) => new((int)point.X, (int)point.Y);
    private static bool Near(ContourPoint left, ContourPoint right) => Math.Abs(left.X - right.X) < 1e-4 && Math.Abs(left.Y - right.Y) < 1e-4;

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException($"輪廓衍生幾何驗收失敗：{name}。");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return; }
        throw new InvalidOperationException("輪廓衍生幾何未拒絕無效 epsilon。");
    }
}
