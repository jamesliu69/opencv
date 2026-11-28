namespace VisionWorkbench;

internal static class GeometryAnnotations
{
    /// <summary>取出可量測的既有標註並保留原圖座標，略過文字、手繪和退化圖形。</summary>
    internal static (GeoShape[] Shapes, int Skipped) Convert(IReadOnlyList<ImageAnnotation> annotations)
    {
        var shapes = new List<GeoShape>();
        foreach (ImageAnnotation annotation in annotations)
        {
            if (Kind(annotation.Tool) is not GeoKind kind)
            {
                continue;
            }

            try
            {
                shapes.Add(GeoShape.Create(kind, annotation.Points.Select(point => new GeoPoint(point.X, point.Y))));
            }
            catch (ArgumentException)
            {
                // 標註允許畫出退化或自交輪廓，幾何量測只接受有效圖形。
            }
        }

        return (shapes.ToArray(), annotations.Count - shapes.Count);
    }

    /// <summary>對應能保留幾何座標的標註工具，箭頭採用其中心線。</summary>
    internal static GeoKind? Kind(ImageAnnotationTool tool) => tool switch
    {
        ImageAnnotationTool.Line or ImageAnnotationTool.Arrow => GeoKind.Line,
        ImageAnnotationTool.Rectangle => GeoKind.Rectangle,
        ImageAnnotationTool.Ellipse => GeoKind.Ellipse,
        ImageAnnotationTool.Polygon => GeoKind.Polygon,
        _ => null
    };
}
