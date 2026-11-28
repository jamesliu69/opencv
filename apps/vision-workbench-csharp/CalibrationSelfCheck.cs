using System.Security.Cryptography;
using System.Text;

namespace VisionWorkbench;

/// <summary>以儲存庫棋盤樣本驗證 C# 到本機 OpenCV 的完整校正流程。</summary>
internal static class CalibrationSelfCheck
{
    /// <summary>檢查角點、誤差、來源保護、JSON 及退化資料，失敗時丟出例外。</summary>
    internal static string Run(string samplesPath)
    {
        Size board = new(9, 6);
        string[] paths = Directory.GetFiles(samplesPath, "left??.jpg")
            .Where(path => Path.GetFileName(path) is { Length: 10 } name && char.IsAsciiDigit(name[4]) && char.IsAsciiDigit(name[5]))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var photos = CalibrationCore.Inspect(paths, board);
        Require(photos.Count == 13 && photos.All(photo => photo.Issue.Length == 0 && photo.Size == new Size(640, 480)), "13 張棋盤角點或尺寸不符");
        CalibrationPhoto[] training = photos.Where(photo => Path.GetFileName(photo.Path) is not ("left01.jpg" or "left02.jpg")).ToArray();
        CalibrationResult result = CalibrationCore.Calibrate(training, board, 1);
        Require(result.Errors.Count == 11 && result.Rms < 1 && result.Errors.Values.All(error => error < 1), "校正 RMS 超過 1 px");
        Refuses(() => CalibrationCore.Calibrate(training[..4], board, 1), "至少需要");
        Refuses(() => CalibrationCore.Calibrate(Enumerable.Repeat(training[0], 5).ToArray(), board, 1), "重複");
        Refuses(() => CalibrationCore.Calibrate(training, board, double.NaN), "正數");
        Refuses(() => CalibrationCore.Inspect([], new Size(2, 6)), "3–100");
        var frontal = Enumerable.Range(0, 5).Select(view => new CalibrationPhoto($"frontal{view}.png", new Size(640, 480),
            Enumerable.Range(0, 54).Select(point => new PointF(point % 9 * 25 + 100 + view * 8, point / 9 * 25 + 100 + view * 4)).ToArray())).ToArray();
        Refuses(() => CalibrationCore.Calibrate(frontal, board, 1), "退化");

        string temporary = Path.Combine(Path.GetTempPath(), $"vision-calibration-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporary);
        try
        {
            string json = Path.Combine(temporary, "相機參數.json");
            CalibrationCore.Save(json, result.Parameters);
            CalibrationParameters loaded = CalibrationCore.Load(json);
            Require(loaded.Size == result.Parameters.Size && loaded.CameraMatrix.SequenceEqual(result.Parameters.CameraMatrix) &&
                loaded.DistCoeffs.SequenceEqual(result.Parameters.DistCoeffs), "JSON 往返遺失參數");
            using Bitmap original = ImageFiles.Open(photos[0].Path);
            byte[] before = Digest(original);
            using Bitmap corrected = CalibrationCore.Undistort(original, loaded);
            using Bitmap corners = CalibrationCore.DrawCorners(original, photos[0], board);
            Require(corrected.Size == original.Size && !Digest(corrected).SequenceEqual(before), "去畸變未產生同尺寸的校正圖");
            Require(!Digest(corners).SequenceEqual(before) && Digest(original).SequenceEqual(before), "角點或去畸變改動來源影像");
            using var small = new Bitmap(original, new Size(320, 240));
            Refuses(() => { using Bitmap invalid = CalibrationCore.Undistort(small, loaded); }, "解析度");
            string smallPath = Path.Combine(temporary, "不同尺寸.png"), brokenPath = Path.Combine(temporary, "損壞.png");
            ImageFiles.Save(small, smallPath);
            File.WriteAllText(brokenPath, "not an image");
            var mixed = CalibrationCore.Inspect([smallPath, paths[1], paths[2], brokenPath], board);
            Require(mixed[0].Issue.Contains("解析度") && mixed[1].Issue.Length == 0 && mixed[2].Issue.Length == 0 && mixed[3].Issue.Length > 0,
                "多數尺寸選擇或損壞影像排除失敗");
            var tie = CalibrationCore.Inspect([smallPath, paths[1]], board);
            Require(tie[0].Issue.Length == 0 && tie[1].Issue.Contains("解析度"), "同票解析度未採第一張");
            Refuses(() => CalibrationCore.Save(photos[0].Path, loaded, photos[0].Path), "來源");
            string valid = File.ReadAllText(json);
            string invalidJson = Path.Combine(temporary, "無效參數.json");
            foreach (string invalid in new[]
            {
                "[]", "{\"version\":1,\"version\":1}", valid.Replace("\"version\": 1", "\"version\": true", StringComparison.Ordinal),
                valid.Replace("640,", "640.0,", StringComparison.Ordinal), valid[..^1] + ",\"extra\":1}"
            })
            {
                File.WriteAllText(invalidJson, invalid, new UTF8Encoding(false));
                Refuses(() => CalibrationCore.Load(invalidJson));
            }
            File.WriteAllBytes(invalidJson, [0xff]);
            Refuses(() => CalibrationCore.Load(invalidJson), "UTF-8");
            File.WriteAllText(invalidJson, "preserve");
            Refuses(() => CalibrationCore.Save(invalidJson, loaded with { CameraMatrix = [1, 0] }));
            Require(File.ReadAllText(invalidJson) == "preserve", "無效參數覆寫既有輸出");
        }
        finally
        {
            foreach (string file in Directory.GetFiles(temporary))
                File.Delete(file);
            Directory.Delete(temporary);
        }
        return $"Calibration PASS: 13 張角點、11 張校正 RMS {result.Rms:F12} px、逐張最大 {result.Errors.Values.Max():F12} px、JSON、預覽、尺寸／重複／退化與來源保護。";
    }

    /// <summary>將完整像素內容編碼後取雜湊，確認處理前後的影像是否保持一致。</summary>
    private static byte[] Digest(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        return SHA256.HashData(stream.ToArray());
    }

    /// <summary>驗證負向案例確實拒絕，並在需要時檢查可供介面使用的原因。</summary>
    private static void Refuses(Action action, string? reason = null)
    {
        try { action(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException)
        {
            if (reason is not null)
                Require(error.Message.Contains(reason, StringComparison.Ordinal), $"拒絕原因未包含 {reason}：{error.Message}");
            return;
        }
        throw new InvalidOperationException("負向校正案例未被拒絕。");
    }

    /// <summary>將失敗的自檢條件轉成會讓執行程序失敗的明確訊息。</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
