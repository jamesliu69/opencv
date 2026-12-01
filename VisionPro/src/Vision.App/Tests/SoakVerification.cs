using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace VisionPro
{
    /// <summary>單一程序連續離線驗收；每次執行使用隔離資料目錄及已知真值影像。</summary>
    internal static partial class SoakVerification
    {
        [LibraryImport("user32.dll")]
        private static partial uint GetGuiResources(IntPtr process, uint flags);

        internal static int Run(string reportPath, TimeSpan duration)
        {
            if(duration < TimeSpan.FromSeconds(1) || duration > TimeSpan.FromHours(48))
            {
                throw new ArgumentOutOfRangeException(nameof(duration));
            }
            string reportFile = Path.GetFullPath(reportPath);
            Directory.CreateDirectory(Path.GetDirectoryName(reportFile)!);
            string root = Path.Combine(Path.GetDirectoryName(reportFile)!, "soak-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using var report = new StreamWriter(reportFile, false, new UTF8Encoding(false)) { AutoFlush = true };
            report.WriteLine($"SOAK start={DateTimeOffset.UtcNow:O}; duration_s={duration.TotalSeconds}; root={root}; SDK runtime={Environment.Version}; x64={Environment.Is64BitProcess}");

            try
            {
                string ok = Path.Combine(root, "OK.png"), ng = Path.Combine(root, "NG.png");
                CreateImage(ok, false);
                CreateImage(ng, true);
                var              bright     = new InspectionTool(Guid.NewGuid(), "亮區", ToolKind.Bright, true, null, 40, 4, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
                var              golden     = bright with { Id = Guid.NewGuid(), Name = "基準差異", Kind = ToolKind.GoldenDifference };
                var              recipe     = new RecipeRepository(Path.Combine(root, "Recipes")).Publish(new Recipe(Guid.NewGuid(), 1, "Soak fixture", "SOAK", [bright, golden]), File.ReadAllBytes(ok));
                ResultRepository repository = new(Path.Combine(root, "Results"));
                Runtime          runtime    = new(repository);
                using Process    process    = Process.GetCurrentProcess();
                process.Refresh();
                long     initialRss = process.WorkingSet64, initialPrivate = process.PrivateMemorySize64;
                uint     initialGdi = GetGuiResources(process.Handle, 0);
                int      initialGc0 = GC.CollectionCount(0), initialGc1 = GC.CollectionCount(1), initialGc2 = GC.CollectionCount(2);
                TimeSpan cpuStart   = process.TotalProcessorTime;
                long     cycles     = 0, maxRss = initialRss, maxPrivate = initialPrivate;
                uint     maxGdi     = initialGdi;
                double   sum        = 0, maximum = 0;

                // 固定大小、1 ms 區間的直方圖；報告百分位上界，不累積每次檢測的記憶體。
                const int lastBucket = 60_000;
                long[]    histogram  = new long[lastBucket + 1];
                Stopwatch timer      = Stopwatch.StartNew();
                TimeSpan  nextSample = TimeSpan.FromSeconds(30);

                using(StreamWriter timings = new(Path.Combine(root, "CycleTimes.csv"), false, new UTF8Encoding(false)))
                {
                    timings.WriteLine("Cycle,RequestId,Timestamp,Expected,Actual,CycleTimeMs");

                    while(timer.Elapsed < duration)
                    {
                        bool                   expectedNg = (cycles & 1) != 0;
                        InspectionStatus       expected   = expectedNg ? InspectionStatus.NG : InspectionStatus.OK;
                        Guid                   request    = Guid.NewGuid();
                        string                 serial     = "SOAK-" + cycles.ToString("D10", CultureInfo.InvariantCulture);
                        Stopwatch              cycle      = Stopwatch.StartNew();
                        using InspectionOutput output     = runtime.InspectAsync(recipe, expectedNg ? ng : ok, serial, "SOAK", TimeSpan.FromSeconds(30), CancellationToken.None, persist: true, render: false, requestId: request).GetAwaiter().GetResult();
                        double                 elapsed    = cycle.Elapsed.TotalMilliseconds;

                        if(output.Record.Status != expected || output.Record.Serial != serial || output.Record.RequestId != request || runtime.State != RuntimeState.Ready || AppLog.WriteFailures != 0)
                        {
                            throw new InvalidDataException($"循環 {cycles} 檢測錯配、故障或 Log 寫入失敗。");
                        }
                        histogram[Math.Min(lastBucket, (int)Math.Ceiling(elapsed))]++;
                        sum     += elapsed;
                        maximum =  Math.Max(maximum, elapsed);
                        cycles++;
                        timings.WriteLine(FormattableString.Invariant($"{cycles},{request:N},{output.Record.Timestamp:O},{expected},{output.Record.Status},{elapsed:R}"));

                        if(timer.Elapsed >= nextSample)
                        {
                            timings.Flush();
                            process.Refresh();
                            maxRss     = Math.Max(maxRss,     process.WorkingSet64);
                            maxPrivate = Math.Max(maxPrivate, process.PrivateMemorySize64);
                            maxGdi     = Math.Max(maxGdi,     GetGuiResources(process.Handle, 0));
                            report.WriteLine(FormattableString.Invariant($"SAMPLE elapsed_s={timer.Elapsed.TotalSeconds:F3}; cycles={cycles}; RSS={process.WorkingSet64}; private={process.PrivateMemorySize64}; GDI={GetGuiResources(process.Handle, 0)}"));
                            nextSample = timer.Elapsed + TimeSpan.FromSeconds(30);
                        }
                    }
                    timings.Flush();
                }
                timer.Stop();
                process.Refresh();
                maxRss     = Math.Max(maxRss,     process.WorkingSet64);
                maxPrivate = Math.Max(maxPrivate, process.PrivateMemorySize64);
                maxGdi     = Math.Max(maxGdi,     GetGuiResources(process.Handle, 0));

                long Percentile(double q)
                {
                    long target = (long)Math.Ceiling(q * cycles), count = 0;

                    for(int i = 0; i < histogram.Length; i++)
                    {
                        if((count += histogram[i]) >= target)
                        {
                            return i;
                        }
                    }
                    throw new InvalidDataException("循環統計不一致。");
                }

                ResultRepository.Aggregate aggregate = repository.Count(new ResultRepository.Filter(Lot: "SOAK"));
                repository.CheckHealth();

                if(cycles == 0 || aggregate.Total != cycles || aggregate.NG != cycles / 2 || aggregate.OK != cycles - cycles / 2)
                {
                    throw new InvalidDataException("持久化循環數或 OK/NG 計數不一致。");
                }

                if(AppLog.WriteFailures != 0)
                {
                    throw new IOException("偵測到診斷 Log 寫入錯誤。");
                }
                report.WriteLine(FormattableString.Invariant($"SOAK elapsed_s={timer.Elapsed.TotalSeconds:F3}; cycles={cycles}; mean_ms={sum / cycles:F3}; p95_upper_ms={Percentile(.95)}; p99_upper_ms={Percentile(.99)}; max_ms={maximum:F3}; CPU_s={(process.TotalProcessorTime - cpuStart).TotalSeconds:F3}; initial_RSS={initialRss}; sampled_max_RSS={maxRss}; end_RSS={process.WorkingSet64}; initial_private={initialPrivate}; sampled_max_private={maxPrivate}; end_private={process.PrivateMemorySize64}; initial_GDI={initialGdi}; sampled_max_GDI={maxGdi}; end_GDI={GetGuiResources(process.Handle, 0)}; GC0={GC.CollectionCount(0) - initialGc0}; GC1={GC.CollectionCount(1) - initialGc1}; GC2={GC.CollectionCount(2) - initialGc2}; mismatch=0; persisted={aggregate.Total}"));
                report.WriteLine("PASS 單程序離線循環及檔案一致性。實體產線、客戶節拍及長時間記憶體趨勢仍需獨立驗收。");
                return 0;
            }
            catch(Exception ex)
            {
                report.WriteLine("FAIL " + ex);
                return 1;
            }
        }

        private static void CreateImage(string path, bool defect)
        {
            using Bitmap bitmap = new(64, 64, PixelFormat.Format24bppRgb);

            using(Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Black);

                if(defect)
                {
                    graphics.FillRectangle(Brushes.White, 20, 25, 6, 6);
                }
            }
            bitmap.Save(path, ImageFormat.Png);
        }
    }
}
