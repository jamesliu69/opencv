using System.Drawing.Drawing2D;
using System.Globalization;

namespace VisionWorkbench;

/// <summary>以 GDI+ 產生不含來源影像的 AOI 統計圖，可直接另存 PNG。</summary>
internal static class AoiCharts
{
    /// <summary>繪製面積直方圖或逐張件數；Error 畫叉且中斷折線。</summary>
    internal static Bitmap Draw(IReadOnlyList<AoiBatchResult> results, bool counts)
    {
        var image = new Bitmap(1000, 600);
        using var graphics = Graphics.FromImage(image);
        graphics.Clear(Color.FromArgb(252, 251, 249));
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var title = new Font("Segoe UI", 19);
        using var font = new Font("Segoe UI", 10);
        using var small = new Font("Segoe UI", 8);
        using var ink = new SolidBrush(Color.FromArgb(39, 58, 65));
        using var bars = new SolidBrush(Color.FromArgb(24, 116, 132));
        using var grid = new Pen(Color.FromArgb(230, 226, 220));
        using var line = new Pen(Color.FromArgb(24, 116, 132), 2);
        using var errorPen = new Pen(Color.Firebrick, 2);
        graphics.DrawString("AOI 批次統計", title, ink, 35, 22);
        graphics.DrawString($"影像：{results.Count}    OK：{results.Count(i => i.Status == "OK")}    NG：{results.Count(i => i.Status == "NG")}    Error：{results.Count(i => i.Status == "Error")}", font, ink, 35, 68);
        graphics.DrawString(counts ? "逐張區域數趨勢" : "連通區面積分布（px²）", font, ink, 85, 114);
        const float left = 85, top = 155, right = 945, bottom = 490;
        double[] values = counts ? results.Where(r => r.Status != "Error").Select(r => (double)r.Items.Length).ToArray()
            : results.SelectMany(r => r.Items).Select(i => (double)i.Area).ToArray();
        int bins = Math.Min(10, values.Length);
        double minimum = values.Length == 0 ? 0 : values.Min(), maximum = values.Length == 0 ? 1 : values.Max();
        if (minimum == maximum) { minimum -= .5; maximum += .5; }
        var frequencies = new int[bins];
        if (!counts && bins > 0)
            foreach (double value in values) frequencies[Math.Clamp((int)((value - minimum) / (maximum - minimum) * bins), 0, bins - 1)]++;
        double peak = Math.Max(1, counts ? (values.Length == 0 ? 0 : values.Max()) : (bins == 0 ? 0 : frequencies.Max()));
        float Y(double value) => bottom - (float)(value / peak * (bottom - top));
        for (int step = 0; step <= 4; step++)
        {
            double value = peak * step / 4;
            float y = Y(value);
            graphics.DrawLine(grid, left, y, right, y);
            graphics.DrawString(value.ToString("0.##", CultureInfo.InvariantCulture), small, ink, 24, y - 6);
        }
        graphics.DrawLine(Pens.DimGray, left, top, left, bottom);
        graphics.DrawLine(Pens.DimGray, left, bottom, right, bottom);
        if (counts)
        {
            PointF? previous = null;
            int stride = Math.Max(1, (results.Count + 9) / 10);
            for (int i = 0; i < results.Count; i++)
            {
                float x = left + i * (right - left) / Math.Max(1, results.Count - 1);
                var result = results[i];
                if (result.Status == "Error")
                {
                    graphics.DrawLine(errorPen, x - 5, bottom - 5, x + 5, bottom + 5);
                    graphics.DrawLine(errorPen, x - 5, bottom + 5, x + 5, bottom - 5);
                    previous = null;
                }
                else
                {
                    var point = new PointF(x, Y(result.Items.Length));
                    if (previous is PointF last) graphics.DrawLine(line, last, point);
                    graphics.FillEllipse(result.Status == "OK" ? Brushes.ForestGreen : Brushes.DarkOrange, x - 4, point.Y - 4, 8, 8);
                    previous = point;
                }
                if (i % stride == 0 || i == results.Count - 1) graphics.DrawString((i + 1).ToString(), small, ink, x - 4, bottom + 10);
            }
        }
        else
        {
            for (int i = 0; i < bins; i++)
            {
                float x = left + i * (right - left) / bins;
                float width = (right - left) / bins;
                float y = Y(frequencies[i]);
                if (frequencies[i] > 0) graphics.FillRectangle(bars, x + 2, y, width - 4, bottom - y);
                graphics.DrawString(frequencies[i].ToString(), small, ink, x + 4, Math.Max(top, y - 18));
                graphics.DrawString((minimum + (maximum - minimum) * i / bins).ToString("G3", CultureInfo.InvariantCulture), small, ink, x, bottom + 10);
            }
            if (bins > 0) graphics.DrawString(maximum.ToString("G3", CultureInfo.InvariantCulture), small, ink, right - 30, bottom + 10);
        }
        if (values.Length == 0) graphics.DrawString(counts ? "尚無成功檢測的影像" : "沒有檢出區域", title, ink, 355, 300);
        graphics.DrawString(counts ? "影像順序與 CSV 相同；紅叉代表 Error，不代表零區域。" : "面積使用連通像素，只統計成功完成檢測的影像。", font, ink, 160, 546);
        graphics.DrawString("件數依配方及 ROI 計算；請使用實際生產樣本確認門檻。", small, ink, 280, 581);
        return image;
    }
}
