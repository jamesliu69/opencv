using System.Collections.ObjectModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace VisionWorkbench;

/// <summary>對應 Python 工作台的七種原圖座標標註工具。</summary>
internal enum ImageAnnotationTool { Freehand, Line, Arrow, Rectangle, Ellipse, Polygon, Text }

/// <summary>保存複製後的座標與樣式，避免外部修改已提交的歷程。</summary>
internal sealed class ImageAnnotation
{
    /// <summary>型別、原圖座標、顏色及線寬共同決定重繪結果。</summary>
    internal ImageAnnotationTool Tool { get; }
    /// <summary>不可變的原圖整數像素座標。</summary>
    internal ReadOnlyCollection<Point> Points { get; }
    /// <summary>使用 GDI+ RGB 色彩，原圖保持不變。</summary>
    internal Color Color { get; }
    /// <summary>線條的像素寬度，文字使用八倍像素字級。</summary>
    internal int Width { get; }
    /// <summary>填滿僅用於矩形、橢圓及多邊形；文字可包含中文與換行。</summary>
    internal bool Fill { get; }
    /// <summary>僅文字工具使用的中文或多行內容。</summary>
    internal string Text { get; }

    /// <summary>立即複製輸入座標；少於完整形狀的點可供尚未提交的草稿顯示。</summary>
    internal ImageAnnotation(ImageAnnotationTool tool, IEnumerable<Point> points, Color color, int width, bool fill = false, string text = "")
    {
        Tool = tool; Points = Array.AsReadOnly(points.ToArray()); Color = color; Width = width; Fill = fill; Text = text;
    }

    /// <summary>正式提交前驗證工具、點數、線寬與文字資料。</summary>
    internal void Validate()
    {
        if (!Enum.IsDefined(Tool)) throw new ArgumentException("不支援的標註工具。");
        if (Width < 1 || Width > 100) throw new ArgumentException("線寬／字級須介於 1 到 100。");
        bool valid = Tool switch
        {
            ImageAnnotationTool.Freehand => Points.Count >= 1,
            ImageAnnotationTool.Polygon => Points.Count >= 3,
            ImageAnnotationTool.Text => Points.Count == 1 && Text is not null,
            _ => Points.Count == 2
        };
        if (!valid) throw new ArgumentException("標註座標數量或文字格式錯誤。");
    }
}

/// <summary>以原圖及不可變圖形歷程支援復原、重做、可復原的清除與 PNG 重繪。</summary>
internal sealed class ImageAnnotationDocument : IDisposable
{
    /// <summary>每一個狀態只保存標註參考，原圖像素不會加入歷程或被改寫。</summary>
    private readonly List<ImageAnnotation[]> _history = [[]];
    /// <summary>指向目前標註狀態；分支新增會移除其後的重做狀態。</summary>
    private int _index;
    /// <summary>文件獨占載入時的原圖副本，所有匯出都由此重繪。</summary>
    internal Bitmap Original { get; }
    /// <summary>來源路徑用於共用匯出入口的覆寫保護；空白影像沒有來源。</summary>
    internal string? SourcePath { get; }
    /// <summary>提供目前狀態的唯讀標註清單。</summary>
    internal IReadOnlyList<ImageAnnotation> Annotations => Array.AsReadOnly(_history[_index]);
    /// <summary>表示有較早或較晚的已提交狀態可切換。</summary>
    internal bool CanUndo => _index > 0;
    /// <summary>指出目前狀態之後仍有可重做的狀態。</summary>
    internal bool CanRedo => _index + 1 < _history.Count;

    /// <summary>複製完整原圖，解除與外部 Bitmap 壽命的相依。</summary>
    internal ImageAnnotationDocument(Bitmap source, string? sourcePath = null)
    {
        Original = ImageToolsRaster.Clone(source); SourcePath = sourcePath;
    }

    /// <summary>建立與 Python 相同的黑色空白畫布，配置前限制總像素。</summary>
    internal static Bitmap CreateBlank(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 40_000_000)
            throw new ArgumentException("空白影像尺寸須為正整數，且總像素不可超過 4,000 萬。");
        return new Bitmap(width, height, PixelFormat.Format24bppRgb);
    }

    /// <summary>驗證後新增標註並捨棄目前狀態之後的重做分支。</summary>
    internal void Add(ImageAnnotation annotation)
    {
        annotation.Validate();
        ImageAnnotation[] next = [.. _history[_index], annotation];
        Commit(next);
    }

    /// <summary>清除是可復原的狀態；已經空白時不新增歷程。</summary>
    internal void Clear()
    {
        if (_history[_index].Length > 0) Commit([]);
    }

    /// <summary>提交新的標註集合，原圖保持不變。</summary>
    private void Commit(ImageAnnotation[] annotations)
    {
        _history.RemoveRange(_index + 1, _history.Count - _index - 1);
        _history.Add(annotations); _index++;
    }

    /// <summary>退回上一個已提交狀態。</summary>
    internal void Undo() { if (CanUndo) _index--; }

    /// <summary>前進到下一個仍保留的狀態。</summary>
    internal void Redo() { if (CanRedo) _index++; }

    /// <summary>以原始尺寸重繪全部標註，回傳呼叫端擁有的新影像。</summary>
    internal Bitmap Render()
    {
        Bitmap image = ImageToolsRaster.Clone(Original);
        try
        {
            using var graphics = Graphics.FromImage(image);
            foreach (ImageAnnotation annotation in _history[_index]) ImageAnnotationDrawing.Draw(graphics, annotation);
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    /// <summary>釋放文件獨占的原圖像素。</summary>
    public void Dispose() => Original.Dispose();
}

/// <summary>將圖形與繁體中文文字直接繪製到原圖像素座標，預覽可共用相同繪圖。</summary>
internal static class ImageAnnotationDrawing
{
    /// <summary>繪製完整圖形或未完成草稿；多邊形草稿可保留開放邊。</summary>
    internal static void Draw(Graphics graphics, ImageAnnotation annotation, bool draft = false, bool openPolygon = false)
    {
        if (annotation.Points.Count == 0) return;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        Color color = draft && annotation.Fill ? Color.FromArgb(120, annotation.Color) : annotation.Color;
        using var pen = new Pen(color, annotation.Width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        Point[] points = annotation.Points.ToArray();
        Point first = points[0];
        if (annotation.Tool == ImageAnnotationTool.Text)
        {
            using var font = new Font("Microsoft JhengHei UI", Math.Max(8, annotation.Width * 8), FontStyle.Regular, GraphicsUnit.Pixel);
            using var format = StringFormat.GenericTypographic;
            graphics.DrawString(annotation.Text, font, brush, first, format);
            return;
        }
        if (points.Length == 1)
        {
            float radius = Math.Max(1, annotation.Width / 2f);
            graphics.FillEllipse(brush, first.X - radius, first.Y - radius, radius * 2, radius * 2);
            return;
        }
        Point last = points[^1];
        var bounds = new Rectangle(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y),
            Math.Max(1, Math.Abs(last.X - first.X)), Math.Max(1, Math.Abs(last.Y - first.Y)));
        switch (annotation.Tool)
        {
            case ImageAnnotationTool.Freehand:
            case ImageAnnotationTool.Line:
                graphics.DrawLines(pen, points);
                break;
            case ImageAnnotationTool.Arrow:
                graphics.DrawLine(pen, first, last);
                double angle = Math.Atan2(last.Y - first.Y, last.X - first.X);
                double length = Math.Sqrt(Math.Pow(last.X - first.X, 2) + Math.Pow(last.Y - first.Y, 2)) * .2;
                var left = new PointF((float)(last.X - length * Math.Cos(angle - Math.PI / 6)), (float)(last.Y - length * Math.Sin(angle - Math.PI / 6)));
                var right = new PointF((float)(last.X - length * Math.Cos(angle + Math.PI / 6)), (float)(last.Y - length * Math.Sin(angle + Math.PI / 6)));
                graphics.DrawLines(pen, [left, last, right]);
                break;
            case ImageAnnotationTool.Rectangle:
                if (annotation.Fill) graphics.FillRectangle(brush, bounds); else graphics.DrawRectangle(pen, bounds);
                break;
            case ImageAnnotationTool.Ellipse:
                if (annotation.Fill) graphics.FillEllipse(brush, bounds); else graphics.DrawEllipse(pen, bounds);
                break;
            case ImageAnnotationTool.Polygon:
                if (points.Length >= 3 && annotation.Fill) graphics.FillPolygon(brush, points);
                if (points.Length < 3 || openPolygon) graphics.DrawLines(pen, points); else graphics.DrawPolygon(pen, points);
                break;
        }
    }
}
