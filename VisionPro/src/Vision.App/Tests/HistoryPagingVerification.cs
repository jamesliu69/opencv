using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace VisionPro
{
    /// <summary>以小型隔離 fixture 回歸驗證歷史批次快照、分頁、範圍、匯出與取消。</summary>
    internal static class HistoryPagingVerification
    {
        /// <summary>執行 250 筆歷史分頁與 Log 串流回歸，記錄各子檢查結果及耗時。</summary>
        internal static void Run(string root)
        {
            ArgumentNullException.ThrowIfNull(root);
            Directory.CreateDirectory(root);
            using var details    = new StreamWriter(Path.Combine(root, "history-paging-checks.txt"), false, new UTF8Encoding(false)) { AutoFlush = true };
            var       totalTimer = Stopwatch.StartNew();

            Action<bool, string> Require = (condition, message) =>
            {
                if(!condition)
                {
                    throw new InvalidOperationException(message);
                }
            };

            Action<string, Action> Check = (name, action) =>
            {
                var timer = Stopwatch.StartNew();

                try
                {
                    action();
                    timer.Stop();
                    details.WriteLine(FormattableString.Invariant($"PASS {name}; elapsed_ms={timer.Elapsed.TotalMilliseconds:F3}"));
                }
                catch(Exception error)
                {
                    timer.Stop();
                    details.WriteLine(FormattableString.Invariant($"FAIL {name}; elapsed_ms={timer.Elapsed.TotalMilliseconds:F3}; {error.GetType().Name}: {error.Message}"));
                    throw;
                }
            };
            const int recordCount  = 250;
            var       historyStart = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            Guid      recipeId     = Guid.ParseExact("a10147a680b54198842771e94e522c09", "N");
            Guid      toolId       = Guid.ParseExact("b20258b791c642a9953882fa5f633d1a", "N");

            InspectionRecord[] records = Enumerable.Range(0, recordCount)
                                                   .Select(index =>
                                                   {
                                                       InspectionStatus status = (index % 3) switch
                                                                                 {
                                                                                     0     => InspectionStatus.ERROR,
                                                                                     1     => InspectionStatus.TIMEOUT,
                                                                                     var _ => InspectionStatus.NOT_INSPECTED,
                                                                                 };
                                                       var            tool      = new ToolResult(toolId, "Paging measurement", status, 0.1, "Synthetic paging record", []) { Measurements = [new ImageMeasurement("Width", index, "px")] };
                                                       Guid           requestId = Guid.ParseExact((index + 1).ToString("x32", CultureInfo.InvariantCulture),    "N");
                                                       Guid           triggerId = Guid.ParseExact((index + 1001).ToString("x32", CultureInfo.InvariantCulture), "N");
                                                       DateTimeOffset timestamp = historyStart.AddDays(index / 84).AddMinutes(index % 84);
                                                       return new InspectionRecord(requestId, "PAGE-" + index.ToString("D3", CultureInfo.InvariantCulture), "PAGING", timestamp, recipeId, 1, new string('A', 64), "", "", status, 0.1, "History paging fixture", [tool]) { CameraId = "PagingCamera", TriggerId = triggerId };
                                                   })
                                                   .ToArray();
            string resultsRoot = Path.Combine(root, "Results");
            long   written     = 0;

            try
            {
                Check("批次快照建立 250 筆並分散於三個 UTC 日期", () =>
                {
                    written = ResultRepository.CreateBatchSnapshot(resultsRoot, records);
                    Require(written                                                                        == recordCount, $"批次快照回傳 {written}，預期 {recordCount}。");
                    Require(records.Select(record => record.Timestamp.UtcDateTime.Date).Distinct().Count() == 3,           "fixture 未分散於三個 UTC 日期。");
                });
                var repository = new ResultRepository(resultsRoot);

                Check("Count 狀態總數與 CheckHealth", () =>
                {
                    ResultRepository.Aggregate aggregate = repository.Count(new ResultRepository.Filter());
                    Require(aggregate.Total == recordCount && aggregate.ERROR == 84 && aggregate.TIMEOUT == 83 && aggregate.NOT_INSPECTED == 83 && aggregate.OK == 0 && aggregate.NG == 0, "Count 狀態分佈與輸入紀錄不符。");
                    repository.CheckHealth();
                });

                Check("QueryPages 100/100/50、最新在前且無重複遺漏", () =>
                {
                    int[] expectedSizes = [100, 100, 50];
                    var   seen          = new HashSet<Guid>();
                    int   pageIndex     = 0, visited = 0;

                    foreach(IReadOnlyList<InspectionRecord> page in repository.QueryPages(new ResultRepository.Filter(), 100))
                    {
                        Require(pageIndex < expectedSizes.Length && page.Count == expectedSizes[pageIndex], $"第 {pageIndex + 1} 頁筆數錯誤：{page.Count}。");

                        foreach(InspectionRecord record in page)
                        {
                            if(!record.Serial.StartsWith("PAGE-", StringComparison.Ordinal) || !int.TryParse(record.Serial.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index is < 0 or >= recordCount)
                            {
                                throw new InvalidDataException($"分頁序號無效：{record.Serial}");
                            }
                            Require(index == recordCount - 1 - visited,                                         $"分頁順序或筆數錯誤：讀到索引 {index}，位置 {visited}。");
                            Require(record.RequestId == records[index].RequestId && seen.Add(record.RequestId), $"分頁紀錄重複或內容不符：索引 {index}。");
                            visited++;
                        }
                        pageIndex++;
                    }
                    Require(pageIndex == expectedSizes.Length && visited == recordCount && seen.SetEquals(records.Select(record => record.RequestId)), $"分頁共 {pageIndex} 頁、{visited} 筆，未完整涵蓋 fixture。");
                });

                Check("QueryPages 頁大小 7 的頁數與尾頁筆數", () =>
                {
                    int pageCount = 0, visited = 0, lastPageSize = 0;

                    foreach(IReadOnlyList<InspectionRecord> page in repository.QueryPages(new ResultRepository.Filter(), 7))
                    {
                        Require(page.Count is > 0 and <= 7, $"頁大小 7 出現無效頁：{page.Count}。");
                        pageCount++;
                        visited      += page.Count;
                        lastPageSize =  page.Count;
                    }
                    Require(pageCount == 36 && visited == recordCount && lastPageSize == 5, $"頁大小 7 得到 {pageCount} 頁、{visited} 筆、尾頁 {lastPageSize} 筆。");
                });

                Check("時間範圍篩選只回傳 10 筆範圍內紀錄", () =>
                {
                    DateTimeOffset     from     = records[90].Timestamp;
                    DateTimeOffset     to       = records[100].Timestamp;
                    var                filter   = new ResultRepository.Filter(FromInclusive: from, ToExclusive: to);
                    InspectionRecord[] selected = repository.QueryPages(filter, 7).SelectMany(page => page).ToArray();
                    Require(selected.Length == 10 && selected.All(record => record.Timestamp >= from && record.Timestamp < to), $"時間範圍回傳 {selected.Length} 筆，預期 10 筆且全部位於半開區間。");
                });

                Check("全量 CSV 匯出 250 列加表頭", () =>
                {
                    string csv = Path.Combine(root, "history-export.csv");
                    repository.ExportCsv(csv, null, CancellationToken.None);
                    long lines = File.ReadLines(csv).LongCount();
                    Require(lines == recordCount + 1, $"CSV 行數 {lines}，預期 {recordCount + 1}。");
                });

                Check("預先取消 ExportCsv 拋出取消例外並清除輸出暫存", () =>
                {
                    string    csv          = Path.Combine(root, "cancelled-export.csv");
                    using var cancellation = new CancellationTokenSource();
                    cancellation.Cancel();
                    bool cancelled = false;

                    try
                    {
                        repository.ExportCsv(csv, null, cancellation.Token);
                    }
                    catch(OperationCanceledException)
                    {
                        cancelled = true;
                    }
                    Require(cancelled,                                                                                    "預先取消的匯出未拋出 OperationCanceledException。");
                    Require(!File.Exists(csv) && !Directory.EnumerateFiles(root, Path.GetFileName(csv) + ".*.tmp").Any(), "取消匯出留下輸出或暫存檔。");
                });

                Check("批次快照目的地已存在時拒絕覆寫", () =>
                {
                    bool rejected = false;

                    try
                    {
                        _ = ResultRepository.CreateBatchSnapshot(resultsRoot, records);
                    }
                    catch(IOException)
                    {
                        rejected = true;
                    }
                    Require(rejected, "批次快照接受了已存在的目的地。");
                });

                Action<InspectionRecord, string> RejectRecord = (record, name) =>
                {
                    string destination = Path.Combine(root, name);
                    bool   rejected    = false;

                    try
                    {
                        _ = ResultRepository.CreateBatchSnapshot(destination, [record]);
                    }
                    catch(IOException)
                    {
                        rejected = true;
                    }
                    Require(rejected, $"批次快照接受了無效紀錄：{name}。");
                };
                Check("無影像 OK 紀錄被拒絕",           () => RejectRecord(records[0] with { Status = InspectionStatus.OK },     "reject-ok"));
                Check("無影像 NG 紀錄被拒絕",           () => RejectRecord(records[1] with { Status = InspectionStatus.NG },     "reject-ng"));
                Check("含 SourceHash 的無影像紀錄被拒絕", () => RejectRecord(records[2] with { SourceHash = new string('B', 64) }, "reject-source-hash"));

                Check("Log Count/Query 與 Search 筆數一致", () =>
                {
                    string dataRoot  = Path.Combine(root,     "logs");
                    string directory = Path.Combine(dataRoot, "Logs", "Alarm");
                    Directory.CreateDirectory(directory);
                    DateTimeOffset                               start  = new(2025, 2, 3, 9, 0, 0, TimeSpan.Zero);
                    Func<DateTimeOffset, string, string, string> header = (timestamp, level, message) => timestamp.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture) + $" [{level}] [Paging] {message}";

                    File.WriteAllLines(Path.Combine(directory, "Alarm-20250203.txt"), [
                        header(start,               "ERR", "target A"), "stack detail",
                        header(start.AddMinutes(1), "INF", "not selected"),
                        header(start.AddMinutes(2), "WRN", "target B"),
                    ]);
                    DateTimeOffset                from    = start.AddMinutes(-1), to = start.AddMinutes(4);
                    const string                  keyword = "target";
                    IReadOnlyList<LogQuery.Entry> search  = LogQuery.Search(dataRoot, "Alarm", keyword, from, to, 10);
                    LogQuery.Entry[]              query   = LogQuery.Query(dataRoot, "Alarm", keyword, from, to).ToArray();
                    long                          count   = LogQuery.Count(dataRoot, "Alarm", keyword, from, to);
                    Require(search.Count == 2 && query.Length == search.Count && count == search.Count && query.All(entry => entry.Text.Contains(keyword, StringComparison.OrdinalIgnoreCase)), $"Log Search/Query/Count 筆數為 {search.Count}/{query.Length}/{count}。");
                });
            }
            finally
            {
                totalTimer.Stop();
                details.WriteLine(FormattableString.Invariant($"TOTAL elapsed_ms={totalTimer.Elapsed.TotalMilliseconds:F3}"));
            }

            if(totalTimer.Elapsed > TimeSpan.FromSeconds(10))
            {
                throw new InvalidOperationException($"歷史分頁回歸耗時 {totalTimer.Elapsed.TotalSeconds:F3} 秒，超過 10 秒。");
            }
        }
    }
}
