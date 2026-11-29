namespace VisionPro;

internal static class LogQueryVerification
{
    internal static void Run(string root)
    {
        string dataRoot = Path.Combine(root, "LogQuery");
        string logs = Path.Combine(dataRoot, "Logs", "Alarm");
        Directory.CreateDirectory(logs);
        File.WriteAllLines(Path.Combine(logs, "Alarm-20261128.txt"),
            ["2026-11-28T09:00:00.000+08:00 [ERR] [Runtime] EventId=TEST 工件 A", "例外堆疊 sample",
             "2026-11-28T10:00:00.000+08:00 [INF] [Runtime] EventId=TEST 工件 B"]);
        File.WriteAllLines(Path.Combine(logs, "Alarm-20261129.txt"),
            ["2026-11-29T09:00:00.000+08:00 [WRN] [Runtime] EventId=TEST 工件 C", "2026-11-29T10:00:00.000+08:00 [ERR] [Runtime] EventId=TEST 工件 D"]);
        var from = new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.FromHours(8));
        var entries = LogQuery.Search(dataRoot, "Alarm", "工件", from, from.AddDays(2), 2);
        if (entries.Count != 2 || !entries[0].Text.Contains("工件 D") || !entries[1].Text.Contains("工件 C"))
            throw new InvalidOperationException("Log 最新筆數或排序錯誤。");
        entries = LogQuery.Search(dataRoot, "Alarm", "SAMPLE", from, from.AddDays(1), 10);
        if (entries.Count != 1 || entries[0].Level != "ERR" || !entries[0].Text.Contains("工件 A"))
            throw new InvalidOperationException("Log 多行或關鍵字搜尋錯誤。");
        if (LogQuery.Search(dataRoot, "Camera", "", from, from.AddDays(2), 1).Count != 0)
            throw new InvalidOperationException("Log 類型未隔離。");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try { LogQuery.Search(dataRoot, "Alarm", "", from, from.AddDays(2), 1, cancellation.Token); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Log 查詢未支援取消。");
    }
}
