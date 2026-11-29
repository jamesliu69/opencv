using System.ComponentModel;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VisionWorkbench;

internal static class ImageFiles
{
    /// <summary>解碼單張影像並解除對來源檔案的持續佔用。</summary>
    internal static Bitmap Open(string path)
    {
        _ = Format(path);
        var bytes = File.ReadAllBytes(path);
        try
        {
            return NativeVision.Decode(bytes);
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException("讀取影像失敗。 " + exception.Message, exception);
        }
    }

    /// <summary>依格式寫出影像，並保護流程讀取的來源檔案。</summary>
    internal static void Save(Bitmap image, string path, params string[] protectedPaths)
    {
        ImageFormat format = Format(path);
        OutputFile.Write(path, stream => image.Save(stream, format), protectedPaths);
    }

    /// <summary>選用 OpenCV 單張編碼器，按格式驗證 PNG 壓縮級別或 JPEG 品質，再由原子輸出保護來源。</summary>
    internal static void SaveWithOpenCv(Bitmap image, string path, int level, bool progressive, params string[] protectedPaths)
    {
        bool jpeg = Format(path).Equals(ImageFormat.Jpeg);
        if (level < 0 || level > (jpeg ? 100 : 9))
            throw new ArgumentOutOfRangeException(nameof(level), jpeg ? "JPEG 品質須在 0～100。" : "PNG 壓縮級別須在 0～9。");
        if (!jpeg && progressive)
            throw new ArgumentException("漸進式設定僅適用於 JPEG。", nameof(progressive));
        OutputFile.Write(path, stream => stream.Write(NativeVision.Encode(image, jpeg, level, progressive)), protectedPaths);
    }

    /// <summary>以原始樣本重新編碼來源，並保護所選來源與已開啟的文件。</summary>
    internal static void SaveOriginalPng(string source, string path, int level, params string[] protectedPaths)
    {
        _ = Format(source);
        if (!Format(path).Equals(ImageFormat.Png))
            throw new ArgumentException("保留原始樣本時請輸出 PNG。", nameof(path));
        OutputFile.Write(path, stream =>
        {
            using var image = NativeVision.DecodeRaw(File.ReadAllBytes(source), ImageReadMode.Unchanged);
            stream.Write(NativeVision.Encode(image, jpeg: false, level, progressive: false));
        }, [source, .. protectedPaths]);
    }

    /// <summary>列出資料夾這一層支援的圖檔，供批次按固定順序處理。</summary>
    internal static string[] Folder(string path) => Directory.EnumerateFiles(path)
        .Where(file => Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")
        .OrderBy(file => file, StringComparer.OrdinalIgnoreCase).ThenBy(file => file, StringComparer.Ordinal).ToArray();

    /// <summary>由副檔名取得對應的 GDI+ 編解碼格式。</summary>
    private static ImageFormat Format(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => ImageFormat.Png,
        ".jpg" or ".jpeg" => ImageFormat.Jpeg,
        _ => throw new ArgumentException("請選擇 PNG 或 JPEG 檔。", nameof(path))
    };
}

internal static class Csv
{
    /// <summary>以 UTF-8 BOM 寫出表格，保留數字格式並逸出字串公式。</summary>
    internal static void Write(string path, IEnumerable<IEnumerable<object?>> rows, params string[] protectedPaths)
    {
        OutputFile.Write(path, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(true), leaveOpen: true);
            foreach (var row in rows)
            {
                writer.WriteLine(string.Join(',', row.Select(Cell)));
            }
        }, protectedPaths);
    }

    /// <summary>將單一欄位轉成可由 CSV 讀取器還原的文字。</summary>
    private static string Cell(object? value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        if (value is string)
        {
            var trimmed = text.AsSpan().TrimStart();
            if ((!trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠') ||
                (text.Length > 0 && text[0] is '\t' or '\r' or '\n'))
            {
                text = "'" + text;
            }
        }

        return text.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}

internal static class OutputFile
{
    /// <summary>在同一目錄先寫暫存檔，完整寫入後才替換既有輸出。</summary>
    internal static void Write(string path, Action<Stream> produce, params string[] protectedPaths)
    {
        string target = Path.GetFullPath(path);
        if (protectedPaths.Any(original => SamePath(original, target)))
        {
            throw new IOException("請選擇其他輸出路徑，以免覆寫來源。");
        }

        string temp = Path.Combine(Path.GetDirectoryName(target)!, $".workbench-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                produce(stream);
            }

            File.Move(temp, target, overwrite: true);
            created = false;
        }
        finally
        {
            if (created)
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>用 Windows 路徑規則比較輸出與來源，包括經由目錄連結存取同一檔案的情況。</summary>
    internal static bool SamePath(string path1, string path2)
    {
        string first = Path.GetFullPath(path1);
        string second = Path.GetFullPath(path2);
        return StringComparer.OrdinalIgnoreCase.Equals(first, second) ||
            (File.Exists(first) && File.Exists(second) &&
             StringComparer.OrdinalIgnoreCase.Equals(Canonical(first), Canonical(second)));
    }

    /// <summary>向 Windows 取得現有檔案實際開啟的正規化路徑。</summary>
    private static string Canonical(string path)
    {
        if (path.Length >= 260 && !path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            path = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        }

        const uint shareReadWriteDelete = 7;
        const uint openExisting = 3;
        using var handle = OpenForPath(path, 0, shareReadWriteDelete, IntPtr.Zero, openExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw new IOException("無法查詢輸出或來源檔案的路徑。", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        char[] buffer = new char[512];
        uint length = FinalPath(handle, buffer, (uint)buffer.Length, 0);
        if (length >= buffer.Length)
        {
            buffer = new char[checked((int)length)];
            length = FinalPath(handle, buffer, (uint)buffer.Length, 0);
        }

        if (length is 0 || length >= buffer.Length)
        {
            throw new IOException("無法確認輸出與來源是否為同一檔案。",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }

        return new string(buffer, 0, (int)length);
    }

    /// <summary>只為查詢路徑開啟 Windows 檔案控點，允許查詢正在被其他程式獨占的檔案。</summary>
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode,
        SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle OpenForPath(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    /// <summary>解析現有 Windows 檔案的路徑，包括目錄接合與符號連結。</summary>
    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode,
        SetLastError = true, ExactSpelling = true)]
    private static extern uint FinalPath(SafeFileHandle handle, [Out] char[] path, uint capacity, uint flags);
}
