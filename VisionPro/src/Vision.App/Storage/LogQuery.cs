using System.Globalization;
using System.Text;

namespace VisionPro;

/// <summary>逐筆讀取現有 TXT Log，保留例外堆疊；搜尋結果有界，不修改記錄檔。</summary>
internal static partial class LogQuery
{
    internal static readonly string[] Categories = ["Application", "Inspection", "Camera", "Communication", "Alarm", "Audit"];
    internal sealed record Entry(DateTimeOffset Timestamp, string Category, string Level, string Text);
    private const int MaxEntryCharacters = 64 * 1024;
    private const string TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffzzz";

    /// <summary>從指定時間範圍與類別中保留符合關鍵字的最新有限筆 Log。</summary>
    internal static IReadOnlyList<Entry> Search(string dataRoot, string category, string keyword,
        DateTimeOffset from, DateTimeOffset toExclusive, int limit, CancellationToken token = default)
    {
        if (!Categories.Contains(category, StringComparer.Ordinal)) throw new ArgumentException("無效的 Log 類型。", nameof(category));
        if (toExclusive <= from) throw new ArgumentException("Log 查詢結束時間須晚於起始時間。");
        if (limit is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(limit));
        keyword ??= "";
        string directory = Path.Combine(dataRoot, "Logs", category);
        if (!Directory.Exists(directory)) return [];
        var results = new PriorityQueue<Entry, DateTimeOffset>();
        foreach (string path in Directory.EnumerateFiles(directory, category + "-*.txt"))
        {
            token.ThrowIfCancellationRequested();
            string filename = Path.GetFileNameWithoutExtension(path);
            string suffix = filename[(category.Length + 1)..];
            if (suffix.Length >= 8 && DateTime.TryParseExact(suffix[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
                (day.Date < from.LocalDateTime.Date.AddDays(-1) || day.Date > toExclusive.LocalDateTime.Date.AddDays(1))) continue;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, true);
            DateTimeOffset timestamp = default;
            string? level = null;
            var message = new StringBuilder();
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                token.ThrowIfCancellationRequested();
                if (TryHeader(line, out var currentTime, out var currentLevel))
                {
                    if (CreateEntry(timestamp, category, level, message, keyword, from, toExclusive) is { } entry)
                    {
                        results.Enqueue(entry, entry.Timestamp);
                        if (results.Count > limit) results.Dequeue();
                    }
                    timestamp = currentTime;
                    level = currentLevel;
                    message.Clear();
                }
                if (level is not null && message.Length < MaxEntryCharacters)
                {
                    int remaining = MaxEntryCharacters - message.Length;
                    if (message.Length > 0 && remaining > Environment.NewLine.Length)
                    {
                        message.AppendLine();
                        remaining = MaxEntryCharacters - message.Length;
                    }
                    message.Append(line.AsSpan(0, Math.Min(line.Length, remaining)));
                }
            }
            if (CreateEntry(timestamp, category, level, message, keyword, from, toExclusive) is { } last)
            {
                results.Enqueue(last, last.Timestamp);
                if (results.Count > limit) results.Dequeue();
            }
        }
        return results.UnorderedItems.Select(x => x.Element).OrderByDescending(x => x.Timestamp).ToArray();
    }

    private static bool TryHeader(string line, out DateTimeOffset timestamp, out string level)
    {
        timestamp = default;
        level = "";
        if (line.Length < 36 || line[29] != ' ' || line[30] != '[' || line[34] != ']') return false;
        string candidate = line.Substring(31, 3);
        if (candidate is not ("VRB" or "DBG" or "INF" or "WRN" or "ERR" or "FTL")) return false;
        if (!DateTimeOffset.TryParseExact(line.AsSpan(0, 29), TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out timestamp)) return false;
        level = candidate;
        return true;
    }
}
