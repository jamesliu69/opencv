using Microsoft.VisualBasic.FileIO;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace VisionPro
{
    /// <summary>建立正式檔案格式的隔離歷史資料，量測結果與 TXT Log 的百萬筆查詢路徑。</summary>
    internal static class HistoryScaleVerification
    {
        /// <summary>百萬筆 fixture 使用的最低 Log 行數。</summary>
        private const           int            MinimumLogRows                 = 1_000_000;
        /// <summary>逐筆寫入估算超過此值時改用原子批次快照產生結果 fixture。</summary>
        private const           long           BatchThresholdMilliseconds     = 20 * 60 * 1000;
        /// <summary>全量查詢驗證時每頁保留的紀錄上限。</summary>
        private const           int            PageSize                       = 10_000;
        /// <summary>取消查詢或匯出的最長接受延遲。</summary>
        private const           double         MaximumCancelDelayMilliseconds = 5_000;
        /// <summary>歷史紀錄時間戳記的固定 UTC 起點。</summary>
        private static readonly DateTimeOffset HistoryStart                   = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        /// <summary>量測 fixture 交替使用的第一個 Recipe 識別。</summary>
        private static readonly Guid           RecipeA                        = Guid.ParseExact("b21447a680b54198842771e94e522c09", "N");
        /// <summary>量測 fixture 交替使用的第二個 Recipe 識別。</summary>
        private static readonly Guid           RecipeB                        = Guid.ParseExact("c32558b791c642a9953882fa5f633d1a", "N");
        /// <summary>量測 fixture 共用的 Tool 識別。</summary>
        private static readonly Guid           MeasurementToolId              = Guid.ParseExact("d43669c8a2d743ba8649930b60744e2b", "N");

        /// <summary>執行指定筆數的檢測紀錄與至少百萬行 Log 隔離驗證並保留報告及 fixture。</summary>
        internal static int Run(string reportPath, int rows)
        {
            if(rows < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(rows));
            }
            string reportFile = Path.GetFullPath(reportPath);
            Directory.CreateDirectory(Path.GetDirectoryName(reportFile)!);
            using var report          = new StreamWriter(reportFile, false, new UTF8Encoding(false)) { AutoFlush = true };
            int       passed          = 0, failed     = 0;
            long      countMs         = 0, queryMs    = 0, filterMs   = 0, pageMs      = 0, exportMs = 0;
            long      cancelMs        = 0, logCountMs = 0, logQueryMs = 0, logExportMs = 0;
            double    generateSeconds = 0;
            long      peakWorkingSet  = 0;
            string    generationMode  = "NOT_RUN";
            double    singleInsertMs  = 0, estimatedInsertSeconds = 0;
            using var process         = Process.GetCurrentProcess();
            process.Refresh();
            peakWorkingSet = process.WorkingSet64;

            using var sampler = new System.Threading.Timer(_ =>
            {
                try
                {
                    process.Refresh();
                    UpdatePeakWorkingSet(ref peakWorkingSet, process.WorkingSet64);
                }
                catch(InvalidOperationException)
                {
                }
            }, null, 100, 100);

            try
            {
                Check(report, "程序以 x64 執行", () => Require(Environment.Is64BitProcess, "程序不是 x64。"), ref passed, ref failed);
                string projectRoot  = FindProjectRoot();
                string evidenceRoot = Path.Combine(projectRoot, ".build", "evidence", "K1M");
                Directory.CreateDirectory(evidenceRoot);
                string fixtureRoot = Path.Combine(evidenceRoot, "history-scale-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(fixtureRoot);
                string resultsRoot     = Path.Combine(fixtureRoot, "Results");
                string calibrationRoot = Path.Combine(fixtureRoot, "insert-calibration", "Results");
                string logsRoot        = fixtureRoot;
                int    logRows         = Math.Max(rows, MinimumLogRows);
                report.WriteLine($"FIXTURE root={fixtureRoot}; result_rows={rows}; log_rows={logRows}; images=0");
                report.WriteLine("BUDGET 百萬筆查詢／匯出沒有明文時間或記憶體預算；只比對功能正確性並記錄實測值。");
                bool calibrationPassed = false;

                var calibration = Measure(() =>
                {
                    var repository = new ResultRepository(calibrationRoot);
                    var timer      = Stopwatch.StartNew();
                    repository.Insert(CreateRecord(0), null, null);
                    timer.Stop();
                    singleInsertMs         = timer.Elapsed.TotalMilliseconds;
                    estimatedInsertSeconds = singleInsertMs * rows / 1000d;
                    calibrationPassed      = true;
                });
                WriteCheck(report, "正式 Insert 單筆成本校準", calibration, ref passed, ref failed);
                ResultRepository? resultRepository = null;

                long resultGenerateMs = Check(report, "結果歷史 fixture 產生", () =>
                {
                    if(!calibrationPassed)
                    {
                        throw new InvalidOperationException("單筆成本校準未完成。");
                    }

                    if(estimatedInsertSeconds > BatchThresholdMilliseconds / 1000d)
                    {
                        generationMode = "ResultRepository.CreateBatchSnapshot";
                        long written = ResultRepository.CreateBatchSnapshot(resultsRoot, CreateRecords(rows));

                        if(written != rows)
                        {
                            throw new InvalidDataException($"批次快照筆數錯誤：{written} != {rows}");
                        }
                    }
                    else
                    {
                        generationMode   = "ResultRepository.Insert";
                        resultRepository = new ResultRepository(resultsRoot);

                        for(int index = 0; index < rows; index++)
                            resultRepository.Insert(CreateRecord(index), null, null);
                    }
                    resultRepository ??= new ResultRepository(resultsRoot);
                }, ref passed, ref failed);
                DateTimeOffset logTimestamp  = new(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero);
                long           logGenerateMs = Check(report, "Log 歷史 fixture 至少百萬行產生", () => { GenerateLogFixture(logsRoot, logRows, logTimestamp); }, ref passed, ref failed);
                generateSeconds = (resultGenerateMs + logGenerateMs) / 1000d;
                report.WriteLine(FormattableString.Invariant($"GENERATION mode={generationMode}; single_insert_ms={singleInsertMs:F3}; sequential_estimate_s={estimatedInsertSeconds:F3}; result_rows_per_s={(resultGenerateMs == 0 ? 0 : rows * 1000d / resultGenerateMs):F1}; log_rows_per_s={(logGenerateMs == 0 ? 0 : logRows * 1000d / logGenerateMs):F1}"));

                countMs = Check(report, "結果 Count 總筆數與狀態總數", () =>
                {
                    var aggregate = GetRepository(resultRepository).Count(new ResultRepository.Filter());
                    Require(aggregate.Total == rows,                                                                                                                                                                                $"Count={aggregate.Total}，預期 {rows}。");
                    Require(aggregate.ERROR == CountResidue(0, rows, 3, 0) && aggregate.TIMEOUT == CountResidue(0, rows, 3, 1) && aggregate.NOT_INSPECTED == CountResidue(0, rows, 3, 2) && aggregate.OK == 0 && aggregate.NG == 0, "Count 狀態分佈與資料產生器不符。");
                }, ref passed, ref failed);

                var queryResult = Measure(() =>
                {
                    long visited = 0;

                    foreach(IReadOnlyList<InspectionRecord> page in GetRepository(resultRepository).QueryPages(new ResultRepository.Filter()))
                    {
                        Require(page.Count is > 0 and <= PageSize, "Query 頁面大小無效。");

                        foreach(InspectionRecord record in page)
                        {
                            int expectedIndex = checked(rows - 1 - (int)visited);
                            ValidateRecord(record, expectedIndex);
                            visited++;
                        }
                    }
                    Require(visited == rows, $"Query 走訪 {visited} 筆，預期 {rows}。");
                });
                queryMs = queryResult.ElapsedMs;
                pageMs  = queryResult.ElapsedMs;
                WriteCheck(report, "全量 Query 結果筆數與內容正確", queryResult, ref passed, ref failed);
                WriteCheck(report, "分頁走訪全量紀錄無重複或遺漏",     queryResult, ref passed, ref failed);
                int            windowStart = rows / 3;
                int            windowEnd   = Math.Min(rows, windowStart + 10_000);
                DateTimeOffset from        = HistoryStart.AddMinutes(windowStart);
                DateTimeOffset to          = HistoryStart.AddMinutes(windowEnd);

                filterMs += Check(report, "時間範圍篩選結果", () =>
                {
                    long actual = GetRepository(resultRepository).Count(new ResultRepository.Filter(FromInclusive: from, ToExclusive: to)).Total;
                    Require(actual == windowEnd - windowStart, $"時間範圍 Count={actual}，預期 {windowEnd - windowStart}。");
                }, ref passed, ref failed);

                filterMs += Check(report, "狀態篩選結果", () =>
                {
                    long actual   = GetRepository(resultRepository).Count(new ResultRepository.Filter(FromInclusive: from, ToExclusive: to, Status: InspectionStatus.TIMEOUT)).Total;
                    long expected = CountResidue(windowStart, windowEnd, 3, 1);
                    Require(actual == expected, $"狀態 Count={actual}，預期 {expected}。");
                }, ref passed, ref failed);

                filterMs += Check(report, "Recipe 篩選結果", () =>
                {
                    long actual   = GetRepository(resultRepository).Count(new ResultRepository.Filter(FromInclusive: from, ToExclusive: to, RecipeId: RecipeB)).Total;
                    long expected = CountResidue(windowStart, windowEnd, 2, 1);
                    Require(actual == expected, $"Recipe Count={actual}，預期 {expected}。");
                }, ref passed, ref failed);
                string resultCsv = Path.Combine(fixtureRoot, "result-export.csv");
                int    gc0Before = 0, gc1Before = 0, gc2Before     = 0, gc0After     = 0, gc1After       = 0, gc2After = 0;
                long   wsBefore  = 0, wsAfter   = 0, managedBefore = 0, managedAfter = 0, resultCsvBytes = 0;

                exportMs = Check(report, "結果全量 CSV 匯出列數與完整讀回", () =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    process.Refresh();
                    gc0Before     = GC.CollectionCount(0);
                    gc1Before     = GC.CollectionCount(1);
                    gc2Before     = GC.CollectionCount(2);
                    wsBefore      = process.WorkingSet64;
                    managedBefore = GC.GetTotalMemory(false);

                    try
                    {
                        GetRepository(resultRepository).ExportCsv(resultCsv);
                        long actual = CountCsvRows(resultCsv, "RecordId");
                        resultCsvBytes = new FileInfo(resultCsv).Length;
                        Require(actual == rows, $"CSV 列數={actual}，預期 {rows}。");
                    }
                    finally
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                        process.Refresh();
                        gc0After     = GC.CollectionCount(0);
                        gc1After     = GC.CollectionCount(1);
                        gc2After     = GC.CollectionCount(2);
                        wsAfter      = process.WorkingSet64;
                        managedAfter = GC.GetTotalMemory(false);
                        report.WriteLine(FormattableString.Invariant($"MEMORY result_export gc_before={gc0Before}/{gc1Before}/{gc2Before}; gc_after={gc0After}/{gc1After}/{gc2After}; ws_before={wsBefore}; ws_after={wsAfter}; managed_before={managedBefore}; managed_after={managedAfter}; csv_bytes={resultCsvBytes}; peakWS={Interlocked.Read(ref peakWorkingSet)}; streaming=true"));
                    }
                }, ref passed, ref failed);
                string resultCancelCsv     = Path.Combine(fixtureRoot, "result-cancelled-export.csv");
                double resultQueryCancelMs = 0, resultExportCancelMs = 0;

                Check(report, "結果 Query CancellationToken 延遲", () =>
                {
                    resultQueryCancelMs = CancelResultQuery(GetRepository(resultRepository));
                    Require(resultQueryCancelMs <= MaximumCancelDelayMilliseconds, $"Query 取消延遲 {resultQueryCancelMs:F3} ms 超過上限。");
                }, ref passed, ref failed);

                Check(report, "結果 Export CancellationToken 延遲", () =>
                {
                    resultExportCancelMs = CancelResultExport(GetRepository(resultRepository), resultCancelCsv, rows);
                    Require(resultExportCancelMs <= MaximumCancelDelayMilliseconds,                $"Export 取消延遲 {resultExportCancelMs:F3} ms 超過上限。");
                    Require(!File.Exists(resultCancelCsv) && !HasTemporaryExport(resultCancelCsv), "取消後仍留下結果 CSV 或暫存檔。");
                }, ref passed, ref failed);
                DateTimeOffset logFrom     = logTimestamp.AddMinutes(-1);
                DateTimeOffset logTo       = logTimestamp.AddMinutes(1);
                const string   logKeyword  = "scalelog";
                string         logCategory = "Alarm";
                string         logCsv      = Path.Combine(fixtureRoot, "log-export.csv");

                logCountMs = Check(report, "Log Count 百萬行總數", () =>
                {
                    long actual = LogQuery.Count(logsRoot, logCategory, logKeyword, logFrom, logTo);
                    Require(actual == logRows, $"Log Count={actual}，預期 {logRows}。");
                }, ref passed, ref failed);

                logQueryMs = Check(report, "Log 串流 Query 全量筆數與內容", () =>
                {
                    long visited = 0;

                    foreach(LogQuery.Entry entry in LogQuery.Query(logsRoot, logCategory, logKeyword, logFrom, logTo))
                    {
                        Require(entry.Category == logCategory && entry.Level == "INF" && entry.Text.Contains($"ScaleLog={visited:D10}", StringComparison.Ordinal), $"Log Query 第 {visited} 筆內容或類別錯誤。");
                        visited++;
                    }
                    Require(visited == logRows, $"Log Query={visited}，預期 {logRows}。");
                }, ref passed, ref failed);

                logExportMs = Check(report, "Log CSV 匯出列數與完整讀回", () =>
                {
                    LogQuery.ExportCsv(logCsv, logsRoot, logCategory, logKeyword, logFrom, logTo);
                    long actual = CountCsvRows(logCsv, "Timestamp");
                    Require(actual == logRows, $"Log CSV 列數={actual}，預期 {logRows}。");
                }, ref passed, ref failed);
                double logQueryCancelMs = 0, logExportCancelMs = 0;

                Check(report, "Log Query CancellationToken 延遲", () =>
                {
                    logQueryCancelMs = CancelLogQuery(logsRoot, logCategory, logKeyword, logFrom, logTo);
                    Require(logQueryCancelMs <= MaximumCancelDelayMilliseconds, $"Log Query 取消延遲 {logQueryCancelMs:F3} ms 超過上限。");
                }, ref passed, ref failed);
                string logCancelCsv = Path.Combine(fixtureRoot, "log-cancelled-export.csv");

                Check(report, "Log Export CancellationToken 延遲", () =>
                {
                    logExportCancelMs = CancelLogExport(logsRoot, logCategory, logKeyword, logFrom, logTo, logCancelCsv);
                    Require(logExportCancelMs <= MaximumCancelDelayMilliseconds,             $"Log Export 取消延遲 {logExportCancelMs:F3} ms 超過上限。");
                    Require(!File.Exists(logCancelCsv) && !HasTemporaryExport(logCancelCsv), "取消後仍留下 Log CSV 或暫存檔。");
                }, ref passed, ref failed);
                cancelMs = (long)Math.Ceiling(Math.Max(Math.Max(resultQueryCancelMs, resultExportCancelMs), Math.Max(logQueryCancelMs, logExportCancelMs)));
                report.WriteLine(FormattableString.Invariant($"CANCEL result_query_ms={resultQueryCancelMs:F3}; result_export_ms={resultExportCancelMs:F3}; log_query_ms={logQueryCancelMs:F3}; log_export_ms={logExportCancelMs:F3}; limit_ms={MaximumCancelDelayMilliseconds:F0}"));
            }
            catch(Exception error)
            {
                WriteCheck(report, "scale 驗證執行", (false, 0, error), ref passed, ref failed);
            }
            finally
            {
                sampler.Dispose();
                process.Refresh();
                UpdatePeakWorkingSet(ref peakWorkingSet, process.WorkingSet64);
                report.WriteLine(FormattableString.Invariant($"SCALE rows={rows} generate_s={generateSeconds:F3} count_ms={countMs} query_ms={queryMs} filter_ms={filterMs} page_ms={pageMs} export_ms={exportMs} cancel_ms={cancelMs} log_count_ms={logCountMs} log_query_ms={logQueryMs} log_export_ms={logExportMs} peakWS={Interlocked.Read(ref peakWorkingSet)} PASS={passed}; FAIL={failed}"));
                report.WriteLine($"TOTAL PASS={passed}; FAIL={failed}");
            }
            return failed == 0 ? 0 : 1;
        }

        /// <summary>量測一項驗證並將結果及耗時附加至報告。</summary>
        private static long Check(StreamWriter report, string name, Action action, ref int passed, ref int failed)
        {
            (bool Passed, long ElapsedMs, Exception? Error) result = Measure(action);
            WriteCheck(report, name, result, ref passed, ref failed);
            return result.ElapsedMs;
        }

        /// <summary>執行一次驗證並保留例外與經過時間供報告使用。</summary>
        private static (bool Passed, long ElapsedMs, Exception? Error) Measure(Action action)
        {
            Stopwatch timer = Stopwatch.StartNew();

            try
            {
                action();
                timer.Stop();
                return (true, timer.ElapsedMilliseconds, null);
            }
            catch(Exception error)
            {
                timer.Stop();
                return (false, timer.ElapsedMilliseconds, error);
            }
        }

        /// <summary>輸出一項驗證結果並更新總通過與失敗數。</summary>
        private static void WriteCheck(StreamWriter report, string name, (bool Passed, long ElapsedMs, Exception? Error) result, ref int passed, ref int failed)
        {
            if(result.Passed)
            {
                passed++;
                report.WriteLine($"PASS {name} ({result.ElapsedMs} ms)");
            }
            else
            {
                failed++;
                string message = (result.Error?.ToString() ?? "驗證失敗").Replace('\r', ' ').Replace('\n', ' ');
                report.WriteLine($"FAIL {name} ({result.ElapsedMs} ms) {message}");
            }
        }

        /// <summary>定位含 VisionPro.sln 的副本根目錄，供 fixture 固定存於證據目錄。</summary>
        private static string FindProjectRoot()
        {
            foreach(string start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            {
                DirectoryInfo? current = new(Path.GetFullPath(start));

                while(current is not null)
                {
                    if(File.Exists(Path.Combine(current.FullName, "VisionPro.sln")))
                    {
                        return current.FullName;
                    }
                    current = current.Parent;
                }
            }
            throw new DirectoryNotFoundException("無法從目前目錄或執行檔位置定位 VisionPro.sln。");
        }

        /// <summary>要求結果儲存庫已由 fixture 建立，否則回報前置條件失敗。</summary>
        private static ResultRepository GetRepository(ResultRepository? repository) => repository ?? throw new InvalidOperationException("結果 fixture 未完成。");

        /// <summary>逐筆產生時間遞增的檢測與量測紀錄供正式儲存編碼器寫入。</summary>
        private static IEnumerable<InspectionRecord> CreateRecords(int rows)
        {
            for(int index = 0; index < rows; index++)
            {
                yield return CreateRecord(index);
            }
        }

        /// <summary>以序號、Recipe、狀態及量測值建立可預測且不含影像的單筆紀錄。</summary>
        private static InspectionRecord CreateRecord(int index)
        {
            InspectionStatus status = StatusFor(index);
            ToolResult       tool   = new(MeasurementToolId, "Scale measurement", status, 0.25, "Synthetic scale measurement", []) { Measurements = [new ImageMeasurement("Width", MeasurementValue(index), "px")] };
            return new InspectionRecord(RequestId(index), "SCALE-" + (index + 1).ToString("D10", CultureInfo.InvariantCulture), "SCALE", HistoryStart.AddMinutes(index), RecipeFor(index), index % 2 + 1, new string('A', 64), "", "", status, 0.25, "百萬筆歷史量測 fixture", [tool]) { CameraId = "ScaleCamera", TriggerId = RequestId(index) };
        }

        /// <summary>檢查查詢紀錄與資料產生器的識別、日期、篩選欄位及量測值一致。</summary>
        private static void ValidateRecord(InspectionRecord record, int index)
        {
            Require(record.RequestId == RequestId(index) && record.Timestamp == HistoryStart.AddMinutes(index) && record.Status == StatusFor(index) && record.RecipeId == RecipeFor(index) && record.RecipeVersion == index % 2 + 1 && record.TriggerId == RequestId(index) && record.Tools.Length == 1 && record.Tools[0].Measurements is { Length: 1 } measurements && measurements[0].Name == "Width" && measurements[0].Value == MeasurementValue(index) && record.Source.Length == 0 && record.SourceHash.Length == 0, $"歷史紀錄 index={index} 與預期資料不符。");
        }

        /// <summary>將零起始資料索引映射成固定、唯一且非空的 RequestId。</summary>
        private static Guid RequestId(int index) => Guid.ParseExact((index + 1).ToString("x32", CultureInfo.InvariantCulture), "N");

        /// <summary>依資料索引產生三種可無影像保存的正式狀態之一。</summary>
        private static InspectionStatus StatusFor(int index) => (index % 3) switch
                                                                {
                                                                    0     => InspectionStatus.ERROR,
                                                                    1     => InspectionStatus.TIMEOUT,
                                                                    var _ => InspectionStatus.NOT_INSPECTED,
                                                                };

        /// <summary>依資料索引交替選取兩個固定 Recipe 識別。</summary>
        private static Guid RecipeFor(int index) => index % 2 == 0 ? RecipeA : RecipeB;

        /// <summary>依資料索引計算可往返 XML 與 CSV 的固定量測數值。</summary>
        private static double MeasurementValue(int index) => index % 1_000_000 / 1000d;

        /// <summary>計算半開索引區間中符合指定模數餘數的筆數。</summary>
        private static long CountResidue(int start, int end, int modulus, int residue)
        {
            int first = start + (residue - start % modulus + modulus) % modulus;
            return first >= end ? 0 : 1L + (end - 1L - first) / modulus;
        }

        /// <summary>建立至少百萬筆單行 TXT Log，並以正式 Log 檔名與標頭格式保存。</summary>
        private static void GenerateLogFixture(string dataRoot, int rows, DateTimeOffset timestamp)
        {
            string directory = Path.Combine(dataRoot, "Logs", "Alarm");
            Directory.CreateDirectory(directory);
            string           path   = Path.Combine(directory, "Alarm-" + timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".txt");
            using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

            using(StreamWriter writer = new(stream, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\r\n" })
            {
                string header = timestamp.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture) + " [INF] [Scale] ";

                for(int index = 0; index < rows; index++)
                {
                    writer.WriteLine(header + "ScaleLog=" + index.ToString("D10", CultureInfo.InvariantCulture));
                }
                writer.Flush();
            }
            stream.Flush(true);
        }

        /// <summary>逐筆解析 CSV 並檢查表頭與每列欄位數，回傳資料列總數。</summary>
        private static long CountCsvRows(string path, string expectedFirstHeader)
        {
            using TextFieldParser parser = new(path, Encoding.UTF8) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
            parser.SetDelimiters(",");
            string[] header = parser.ReadFields() ?? throw new InvalidDataException("CSV 缺少表頭。");
            Require(header.Length > 1 && header[0] == expectedFirstHeader, "CSV 表頭錯誤。");
            long count = 0;

            while(!parser.EndOfData)
            {
                string[] fields = parser.ReadFields() ?? throw new InvalidDataException("CSV 中途無法讀取資料列。");
                Require(fields.Length == header.Length, $"CSV 第 {count + 1} 列欄位數錯誤。");
                count++;
            }
            return count;
        }

        /// <summary>在讀取第一個結果頁後取消後續查詢並回報取消呼叫至中止的耗時。</summary>
        private static double CancelResultQuery(ResultRepository repository)
        {
            using CancellationTokenSource                      cancellation = new();
            using IEnumerator<IReadOnlyList<InspectionRecord>> pages        = repository.QueryPages(new ResultRepository.Filter(), 1, cancellation.Token).GetEnumerator();
            Require(pages.MoveNext(), "取消測試沒有可讀取的結果頁。");
            Stopwatch timer = Stopwatch.StartNew();
            cancellation.Cancel();

            try
            {
                _ = pages.MoveNext();
            }
            catch(OperationCanceledException)
            {
                return timer.Elapsed.TotalMilliseconds;
            }
            throw new InvalidOperationException("結果 Query 未回應取消要求。");
        }

        /// <summary>取消完整結果 CSV 匯出並量測中止延遲，檢查取消期間不發布輸出。</summary>
        private static double CancelResultExport(ResultRepository repository, string path, int rows)
        {
            using CancellationTokenSource cancellation = new();

            if(rows < 100_000)
            {
                cancellation.Cancel();
            }
            long cancelledAt = 0;

            using System.Threading.Timer? timer = rows < 100_000
                ? null
                : new System.Threading.Timer(_ =>
                {
                    Interlocked.Exchange(ref cancelledAt, Stopwatch.GetTimestamp());
                    cancellation.Cancel();
                }, null, 100, Timeout.Infinite);

            try
            {
                repository.ExportCsv(path, null, cancellation.Token);
            }
            catch(OperationCanceledException)
            {
                if(rows < 100_000)
                {
                    return 0;
                }
                long started = Interlocked.Read(ref cancelledAt);
                Require(started != 0, "結果 Export 在取消計時器觸發前已完成。");
                return (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency;
            }
            throw new InvalidOperationException("結果 Export 未回應取消要求。");
        }

        /// <summary>在讀取第一筆 Log 後取消後續查詢並回報取消呼叫至中止的耗時。</summary>
        private static double CancelLogQuery(string dataRoot, string category, string keyword, DateTimeOffset from, DateTimeOffset toExclusive)
        {
            using CancellationTokenSource     cancellation = new();
            using IEnumerator<LogQuery.Entry> entries      = LogQuery.Query(dataRoot, category, keyword, from, toExclusive, cancellation.Token).GetEnumerator();
            Require(entries.MoveNext(), "取消測試沒有可讀取的 Log。");
            Stopwatch timer = Stopwatch.StartNew();
            cancellation.Cancel();

            try
            {
                _ = entries.MoveNext();
            }
            catch(OperationCanceledException)
            {
                return timer.Elapsed.TotalMilliseconds;
            }
            throw new InvalidOperationException("Log Query 未回應取消要求。");
        }

        /// <summary>延遲取消百萬行 Log CSV 匯出並量測取消至中止的耗時。</summary>
        private static double CancelLogExport(string dataRoot, string category, string keyword, DateTimeOffset from, DateTimeOffset toExclusive, string path)
        {
            using CancellationTokenSource cancellation = new();
            long                          cancelledAt  = 0;

            using System.Threading.Timer timer = new(_ =>
            {
                Interlocked.Exchange(ref cancelledAt, Stopwatch.GetTimestamp());
                cancellation.Cancel();
            }, null, 100, Timeout.Infinite);

            try
            {
                LogQuery.ExportCsv(path, dataRoot, category, keyword, from, toExclusive, cancellation.Token);
            }
            catch(OperationCanceledException)
            {
                long started = Interlocked.Read(ref cancelledAt);
                Require(started != 0, "Log Export 在取消計時器觸發前已完成。");
                return (Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency;
            }
            throw new InvalidOperationException("Log Export 未回應取消要求。");
        }

        /// <summary>確認匯出取消時目的 CSV 與同名前綴的暫存檔都不存在。</summary>
        private static bool HasTemporaryExport(string path)
        {
            string directory = Path.GetDirectoryName(path)!;
            string pattern   = Path.GetFileName(path) + ".*.tmp";
            return Directory.EnumerateFiles(directory, pattern).Any();
        }

        /// <summary>以原子比較交換保存目前程序工作集的最大觀測值。</summary>
        private static void UpdatePeakWorkingSet(ref long peak, long sample)
        {
            long previous;

            while(sample > (previous = Interlocked.Read(ref peak)) && Interlocked.CompareExchange(ref peak, sample, previous) != previous)
            {
            }
        }

        /// <summary>在條件不成立時以具體原因中止目前驗證項目。</summary>
        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException(message);
            }
        }
    }
}
