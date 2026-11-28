namespace VisionWorkbench;

internal static class GeoVerification
{
    /// <summary>以已知解析答案和帶洞結果驗收幾何工具的共用運算。</summary>
    internal static void Run()
    {
        CheckMeasurements();
        CheckIntersections();
        CheckRegions();
        CheckAnnotationTransfer();
    }

    /// <summary>驗證長度、周長、面積及中心在各自的幾何模型中有一致定義。</summary>
    private static void CheckMeasurements()
    {
        var point = GeoEngine.Measure(GeoShape.Create(GeoKind.Point, [new(2, 3)]));
        Require(point.Center == new GeoPoint(2, 3) && point.Area == 0, "單點座標");
        var line = GeoEngine.Measure(Shape(GeoKind.Line, 0, 0, 3, 4));
        Near(line.Length ?? 0, 5, "3-4-5 線段長");
        Require(line.Center == new GeoPoint(1.5, 2), "線段中點");

        var circle = GeoEngine.Measure(Shape(GeoKind.Circle, 3, 4, 8, 4));
        Near(circle.Area, Math.PI * 25, "圓面積");
        Near(circle.Perimeter, Math.PI * 10, "圓周長");
        Require(circle.Center == new GeoPoint(3, 4), "圓心");

        var ellipse = GeoEngine.Measure(Shape(GeoKind.Ellipse, -5, -3, 5, 3));
        Near(ellipse.Area, Math.PI * 15, "橢圓面積");
        Near(ellipse.Perimeter, 25.52699886339813, "橢圓周長", 0.0001);
        Require(ellipse.Center == new GeoPoint(0, 0), "橢圓中心");

        var concave = GeoShape.Create(GeoKind.Polygon, [new(0, 0), new(10, 0), new(10, 4),
            new(4, 4), new(4, 10), new(0, 10)]);
        var polygon = GeoEngine.Measure(concave);
        Near(polygon.Area, 64, "凹多邊形面積");
        Near(polygon.Perimeter, 40, "凹多邊形周長");
        Near(polygon.Center.X, 3.875, "凹多邊形質心 X");
        Near(polygon.Center.Y, 3.875, "凹多邊形質心 Y");
        Reject(() => GeoShape.Create(GeoKind.Polygon, [new(0, 0), new(10, 10), new(0, 10), new(10, 0)]),
            "自交多邊形");
        Reject(() => Shape(GeoKind.Line, 1, 2, 1, 2), "零長度線段");
    }

    /// <summary>驗證交點、切點、重疊線段、夾角和最短距離。</summary>
    private static void CheckIntersections()
    {
        var a = Shape(GeoKind.Line, -10, 0, 10, 0);
        var perpendicular = GeoEngine.Compare(a, Shape(GeoKind.Line, 0, -6, 0, 6));
        Require(perpendicular.Intersections.SequenceEqual(new[] { new GeoPoint(0, 0) }), "線段交點");
        Near(perpendicular.AngleDegrees ?? 0, 90, "線段夾角");
        var overlap = GeoEngine.Compare(a, Shape(GeoKind.Line, 2, 0, 12, 0));
        Require(overlap.SharedSegments.Count == 1, "共線重疊段");
        Near(overlap.MinimumDistance, 0, "共線重疊距離");
        var parallel = GeoEngine.Compare(a, Shape(GeoKind.Line, -10, 3, 10, 3));
        Near(parallel.MinimumDistance, 3, "平行線段最短距離");
        Near(parallel.CenterDistance, 3, "平行線段中心距離");

        var circle = Shape(GeoKind.Circle, 0, 0, 5, 0);
        var circleCuts = GeoEngine.Compare(a, circle).Intersections.OrderBy(point => point.X).ToArray();
        Require(circleCuts.Length == 2, "線段穿圓交點數");
        Near(circleCuts[0].X, -5, "穿圓左交點");
        Near(circleCuts[1].X, 5, "穿圓右交點");
        var tangent = GeoEngine.Compare(circle, Shape(GeoKind.Circle, 6, 8, 11, 8));
        Require(tangent.Intersections.Count == 1, "不在軸線上的兩圓切點");
        Near(tangent.Intersections[0].X, 3, "圓切點 X");
        Near(tangent.Intersections[0].Y, 4, "圓切點 Y");
        Require(GeoEngine.Compare(circle, Shape(GeoKind.Circle, 0, 0, 0, 5)).Coincident,
            "同心同半徑圓重合");

        var ellipse = Shape(GeoKind.Ellipse, -5, -3, 5, 3);
        var ellipseTangent = GeoEngine.Compare(Shape(GeoKind.Line, -10, 3, 10, 3), ellipse);
        Require(ellipseTangent.Intersections.Count == 1, "橢圓切線相交一次");
        Near(ellipseTangent.Intersections[0].Y, 3, "橢圓切點");
        var cornerCircle = Shape(GeoKind.Circle, 10, 10, 11, 10);
        var insetEllipse = Shape(GeoKind.Ellipse, 10, 10, 30, 30);
        var cornerComparison = GeoEngine.Compare(cornerCircle, insetEllipse);
        Require(cornerComparison.Intersections.Count == 0 && cornerComparison.MinimumDistance > 3,
            "圓位於橢圓外接矩形角落時仍與橢圓分離");
    }

    /// <summary>驗證封閉圖形交集、聯集和差集，保留孔洞與離散輪廓。</summary>
    private static void CheckRegions()
    {
        var a = Shape(GeoKind.Rectangle, 0, 0, 10, 10);
        var b = Shape(GeoKind.Rectangle, 5, 0, 15, 10);
        Near(GeoEngine.Combine(a, b, GeoOperation.Intersection).Area, 50, "重疊面積");
        Near(GeoEngine.Combine(a, b, GeoOperation.Union).Area, 150, "聯集面積");
        Near(GeoEngine.Combine(a, b, GeoOperation.Difference).Area, 50, "差集面積");

        var inner = Shape(GeoKind.Rectangle, 2, 2, 8, 8);
        var cutout = GeoEngine.Combine(a, inner, GeoOperation.Difference);
        Require(cutout.Parts.Count == 1 && cutout.Parts[0].Holes.Count == 1, "差集保留內孔");
        Near(cutout.Area, 64, "扣除內孔面積");
        Near(cutout.Perimeter, 64, "外圈和內孔的邊界長度");
        Require(cutout.Centroid is GeoPoint center && center == new GeoPoint(5, 5), "差集質心");
        Require(GeoEngine.Combine(inner, a, GeoOperation.Difference).Parts.Count == 0, "反向差集為空集合");
        Require(GeoEngine.Combine(a, Shape(GeoKind.Rectangle, 20, 20, 23, 23), GeoOperation.Union)
            .Parts.Count == 2, "聯集保留分離區域");

        var touching = Shape(GeoKind.Rectangle, 10, 0, 20, 10);
        Near(GeoEngine.Combine(a, touching, GeoOperation.Intersection).Area, 0, "共邊不產生重疊面積");
        Require(GeoEngine.Compare(a, touching).SharedSegments.Count > 0, "仍回報共邊");
        Reject(() => GeoEngine.Combine(a, Shape(GeoKind.Line, 0, 0, 10, 10), GeoOperation.Union),
            "線段無法當成封閉區域");

        var disk = Shape(GeoKind.Circle, 0, 0, 5, 0);
        var half = Shape(GeoKind.Rectangle, 0, -5, 5, 5);
        Near(GeoEngine.Combine(disk, half, GeoOperation.Intersection).Area, Math.PI * 25 / 2,
            "半圓折線交集面積", 0.25);
    }

    /// <summary>驗證標註轉入使用原圖座標，略過不具有效幾何的項目。</summary>
    private static void CheckAnnotationTransfer()
    {
        ImageAnnotation[] annotations =
        [
            new(ImageAnnotationTool.Arrow, [new(1, 2), new(5, 7)], Color.Red, 3),
            new(ImageAnnotationTool.Rectangle, [new(2, 3), new(12, 8)], Color.Blue, 3),
            new(ImageAnnotationTool.Text, [new(7, 8)], Color.Green, 3, text: "標題"),
            new(ImageAnnotationTool.Line, [new(3, 3), new(3, 3)], Color.Red, 1)
        ];
        var (shapes, skipped) = GeometryAnnotations.Convert(annotations);
        Require(shapes.Length == 2 && skipped == 2 && shapes[0].Kind == GeoKind.Line, "標註轉入數量");
        Require(shapes[0].Points.SequenceEqual(new[] { new GeoPoint(1, 2), new GeoPoint(5, 7) }), "轉入保留原圖座標");
        Near(GeoEngine.Measure(shapes[1]).Area, 50, "轉入矩形的面積");
        using var canvas = new Bitmap(20, 16);
        using var page = new GeometryPane();
        page.ImportAnnotations(canvas, null, shapes, skipped);
        Require(page.HasShapes, "幾何分頁完成轉入");
        var scale = (TextBox)page.Controls.Find("GeometryPixelsPerMm", true).Single();
        scale.Text = "2";
        page.ImportAnnotations(canvas, null, [shapes[1]]);
        Require(page.Controls.Find("GeometryShapes", true).Single() is ListBox { Items.Count: 1 },
            "單一轉入圖形能替代舊的 A/B 配對");
        Require(scale.Text.Length == 0, "轉入新的底圖時清除舊比例");
        page.ImportAnnotations(canvas, null, []);
        Require(!page.HasShapes, "空畫布清除舊圖形及運算對象");
    }

    /// <summary>將兩個座標轉為幾何工具的正式輸入。</summary>
    private static GeoShape Shape(GeoKind kind, double x1, double y1, double x2, double y2) =>
        GeoShape.Create(kind, [new(x1, y1), new(x2, y2)]);

    /// <summary>核對浮點結果和已知解的容差。</summary>
    private static void Near(double value, double expected, string label, double tolerance = 1e-8)
    {
        Require(double.IsFinite(value) && Math.Abs(value - expected) <= tolerance,
            $"{label}，實際 {value:R}，預期 {expected:R}。");
    }

    /// <summary>驗證輸入邊界會拒絕無效的幾何運算。</summary>
    private static void Reject(Action operation, string label)
    {
        try
        {
            operation();
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException($"幾何工具接受了不支援的輸入。{label}");
    }

    /// <summary>以明確的檢查項目指出任何不符。</summary>
    private static void Require(bool passed, string label)
    {
        if (!passed)
        {
            throw new InvalidOperationException(label);
        }
    }
}
