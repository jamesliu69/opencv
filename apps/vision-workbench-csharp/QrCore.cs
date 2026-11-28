using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace VisionWorkbench;

/// <summary>保存一個 QR 框與可用的 UTF-8 文字，未解碼的文字保留 null。</summary>
internal sealed record QrHit(string? Text, PointF[] Corners);

/// <summary>保存單張來源圖片的全部 QR 框、掃描狀態與補充說明。</summary>
internal sealed record QrResult(string Path, string Status, IReadOnlyList<QrHit> Hits, string Detail = "");

internal static class QrScanner
{
    /// <summary>嚴格解讀 QR 原始位元組，避免用替換字元冒充已還原的內容。</summary>
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    /// <summary>依目前層圖檔順序逐張掃描，讀取失敗保留結果並繼續下一張。</summary>
    internal static IReadOnlyList<QrResult> ScanFolder(string folder, Action<int, int>? progress = null)
    {
        string[] paths = ImageFiles.Folder(folder);
        var results = new List<QrResult>();
        progress?.Invoke(0, paths.Length);
        foreach (string path in paths)
        {
            try
            {
                using Bitmap image = ImageFiles.Open(path);
                results.Add(Scan(image, path));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or ExternalException or InvalidOperationException)
            {
                results.Add(new QrResult(path, "read_error", [], $"{path}：{error.Message}"));
            }
            progress?.Invoke(results.Count, paths.Length);
        }
        return results;
    }

    /// <summary>透過原生 OpenCV 偵測多碼並保留無法解碼或不是有效 UTF-8 的框。</summary>
    internal static QrResult Scan(Bitmap bitmap, string path)
    {
        using NativeImage image = NativeImage.FromBitmap(bitmap);
        var hits = new List<QrHit>();
        var notes = new List<string>();
        int unsupported = 0;
        Exception? callbackError = null;
        QrReceiver receive = (kind, coordinates, data, length, _) =>
        {
            try
            {
                var bytes = new byte[length];
                if (length > 0)
                    Marshal.Copy(data, bytes, 0, length);
                if (kind == 1)
                {
                    notes.Add(Encoding.UTF8.GetString(bytes));
                    return;
                }
                var xy = new float[8];
                Marshal.Copy(coordinates, xy, 0, xy.Length);
                string? text = null;
                if (length > 0)
                {
                    try { text = StrictUtf8.GetString(bytes); }
                    catch (DecoderFallbackException) { unsupported++; }
                }
                hits.Add(new QrHit(text, Enumerable.Range(0, 4).Select(i => new PointF(xy[i * 2], xy[i * 2 + 1])).ToArray()));
            }
            catch (Exception error)
            {
                // 回呼例外不可跨過原生堆疊，回到受控端後再回報。
                callbackError ??= error;
            }
        };
        NativeVision.Check(ScanNative(image, receive, IntPtr.Zero));
        GC.KeepAlive(receive);
        if (callbackError is not null)
            throw new InvalidOperationException("無法接收原生 QR 解碼結果。", callbackError);
        if (unsupported > 0)
            notes.Add($"{unsupported} 個 QR 內容不是有效 UTF-8，未轉換或替換原始文字。");
        int readable = hits.Count(hit => hit.Text is not null);
        if (readable < hits.Count)
            notes.Add("部分框未傳回文字；空項也可能是 Structured Append 的非首碼。");
        string status = hits.Count == 0 ? "not_detected" : readable == hits.Count ? "decoded" : readable > 0 ? "partial" : "detected";
        return new QrResult(path, status, hits, string.Join(" ", notes));
    }

    /// <summary>在副本畫框與序號，完整 Unicode 文字保留在結果明細。</summary>
    internal static Bitmap Annotate(Bitmap source, QrResult result)
    {
        var annotated = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        try
        {
            using Graphics graphics = Graphics.FromImage(annotated);
            graphics.DrawImageUnscaled(source, 0, 0);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var font = new Font(FontFamily.GenericSansSerif, 11, FontStyle.Bold);
            for (int index = 0; index < result.Hits.Count; index++)
            {
                QrHit hit = result.Hits[index];
                Color color = hit.Text is null ? Color.DarkOrange : Color.ForestGreen;
                using var pen = new Pen(color, 2);
                using var brush = new SolidBrush(color);
                graphics.DrawPolygon(pen, hit.Corners);
                float x = Math.Max(0, hit.Corners.Min(point => point.X));
                float y = Math.Max(0, hit.Corners.Min(point => point.Y) - font.Height - 4);
                graphics.DrawString($"QR {index + 1}" + (hit.Text is null ? " ?" : ""), font, brush, x, y);
            }
            return annotated;
        }
        catch { annotated.Dispose(); throw; }
    }

    /// <summary>以 UTF-8 BOM 匯出逐碼資料，無框與失敗圖片保留一列並保護全部來源。</summary>
    internal static void Export(string destination, IEnumerable<QrResult> source)
    {
        QrResult[] results = source.ToArray();
        var rows = new List<IEnumerable<object?>> { new object?[] { "檔案路徑", "狀態", "QR序號", "文字", "四角座標", "說明" } };
        foreach (QrResult result in results)
        {
            for (int index = 0; index < result.Hits.Count; index++)
            {
                QrHit hit = result.Hits[index];
                rows.Add(new object?[] { result.Path, result.Status, index + 1, hit.Text ?? "",
                    JsonSerializer.Serialize(hit.Corners.Select(point => new[] { point.X, point.Y })), result.Detail });
            }
            if (result.Hits.Count == 0)
                rows.Add(new object?[] { result.Path, result.Status, "", "", "", result.Detail });
        }
        Csv.Write(destination, rows, results.Select(result => result.Path).ToArray());
    }

    /// <summary>同步接收原生 QR 的四角座標、文字位元組或解碼說明。</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void QrReceiver(int kind, IntPtr corners, IntPtr bytes, int length, IntPtr state);

    /// <summary>呼叫本機 OpenCV 的多碼偵測與解碼流程。</summary>
    [DllImport(NativeVision.Library, EntryPoint = "vw_qr_scan", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ScanNative(NativeImage image, QrReceiver receiver, IntPtr state);
}
