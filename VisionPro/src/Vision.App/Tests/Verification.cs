using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace VisionPro;

/// <summary>在隔離目錄使用具已知真值的影像與真實 SQLite，驗證公開執行路徑。</summary>
internal static class Verification
{
    internal static int Run(string reportPath, int cycles)
    {
        if (cycles is < 1 or > 1_000_000) throw new ArgumentOutOfRangeException(nameof(cycles));
        string fullReport = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullReport)!);
        string root = Path.Combine(Path.GetDirectoryName(fullReport)!, "run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var report = new StreamWriter(fullReport, false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        int passed = 0, failed = 0;
        void Check(string name, Action action)
        {
            try { action(); report.WriteLine("PASS " + name); passed++; }
            catch (Exception ex) { report.WriteLine("FAIL " + name + ": " + ex); failed++; }
        }

        report.WriteLine($"VisionPro verification; {DateTimeOffset.UtcNow:O}; {Environment.Version}; {Environment.OSVersion}; x64={Environment.Is64BitProcess}");
        report.WriteLine($"Fixture directory: {root}");
        string okPath = Path.Combine(root, "良品.png"), ngPath = Path.Combine(root, "不良品.png"),
            damagedPath = Path.Combine(root, "損壞.png");
        MakeImage(okPath, false); MakeImage(ngPath, true); File.WriteAllBytes(damagedPath, [0x41, 0x42, 0x43]);
        byte[] okBytes = File.ReadAllBytes(okPath);
        var bright = Tool("亮區異物", ToolKind.Bright);
        var golden = Tool("基準差異", ToolKind.GoldenDifference);
        var recipe = new Recipe(Guid.NewGuid(), 1, "測試產品", "VP-001", [bright, golden]);
        var repo = new RecipeRepository(Path.Combine(root, "recipes"));
        var results = new ResultRepository(Path.Combine(root, "results.sqlite"));
        var runtime = new Runtime(results);
        PublishedRecipe? published = null;

        Check("ABI 與真實原生 DLL", () =>
        {
            Require(Environment.Is64BitProcess && NativeInspector.AbiVersion == 1, "ABI 版本或架構錯誤");
            using var frame = NativeInspector.Open(okBytes);
            Require(frame.Width == 64 && frame.Height == 64 && frame.BitDepth == 8, "影像格式錯誤");
            using var preview = NativeInspector.Preview(frame);
            Require(preview.Width == 64 && preview.Height == 64, "原圖預覽尺寸錯誤");
        });
        Check("Mono16 原始樣本精度及有填補列距", () =>
        {
            byte[] bytes = [0, 4, 1, 4, 0xAA, 0xBB, 2, 4, 3, 4, 0xCC, 0xDD];
            using var frame = NativeInspector.FromSamples(bytes, 2, 2, 6, PixelFormatKind.Mono16);
            Require(frame.BitDepth == 16, "16-bit 影像被降位元");
            var outcome = NativeInspector.Inspect(frame, null, bright with { Threshold = 1025, MinArea = 1 }, false);
            Require(!outcome.Passed && outcome.Findings.Length == 1 && outcome.Findings[0].Area == 2,
                "未依原始 16-bit 門檻檢測");
            Require(outcome.Overlay is null, "非顯示執行不應配置疊圖");
        });
        Check("原生 BGR/RGB/BGRA 色序與 stride", () =>
        {
            foreach (var (format, bytes, stride) in new[]
            {
                (PixelFormatKind.Bgr24, new byte[] {0,0,255,0,0,0,0xAA,0xBB}, 8),
                (PixelFormatKind.Rgb24, new byte[] {255,0,0,0,0,0,0xAA,0xBB}, 8),
                (PixelFormatKind.Bgra32, new byte[] {0,0,255,255,0,0,0,255}, 8)
            })
            {
                using var frame = NativeInspector.FromSamples(bytes, 2, 1, stride, format);
                using var preview = NativeInspector.Preview(frame);
                Color c = preview.GetPixel(0, 0);
                Require(c.R > 240 && c.G < 10 && c.B < 10, $"色序錯誤：{format}");
            }
        });
        Check("Golden Sample 全圖、有效 ROI 與配準邊界", () =>
        {
            const int w = 96, h = 80, dx = 4, dy = 3;
            byte[] reference = new byte[w * h], shifted = new byte[w * h];
            new Random(245).NextBytes(reference);
            for (int y = 0; y < h - dy; y++)
                Array.Copy(reference, y * w, shifted, (y + dy) * w + dx, w - dx);
            using var first = NativeInspector.FromSamples(reference, w, h, w, PixelFormatKind.Mono8);
            using var second = NativeInspector.FromSamples(shifted, w, h, w, PixelFormatKind.Mono8);
            var aligned = golden with { Threshold = 5, MinArea = 1, Alignment = AlignmentMode.Translation };
            ExpectFailure(() => NativeInspector.Inspect(second, first, aligned, false), "全圖配準缺少有效像素仍成功");
            var outcome = NativeInspector.Inspect(second, first, aligned with { Region = new Roi(8, 8, 64, 48) }, false);
            Require(outcome.Passed && outcome.Findings.Length == 0, "完整有效 ROI 配準應通過");
            ExpectFailure(() => NativeInspector.Inspect(second, first, aligned with { Region = new Roi(90, 75, 10, 8) }, false),
                "無效 ROI 應失敗");
        });
        Check("Recipe 草稿、發布、版本、基準圖、雜湊與不可變驗證", () =>
        {
            repo.SaveDraft(recipe, okBytes);
            var draft = repo.LoadDraft(recipe.Id);
            Require(!draft.IsPublished && draft.Recipe.Tools.Length == 2 && draft.GoldenSample!.SequenceEqual(okBytes),
                "草稿往返不一致");
            var v1 = repo.Publish(draft.Recipe, draft.GoldenSample);
            var v2 = repo.Publish(recipe with { Product = "測試產品 v2" }, okBytes);
            published = repo.LoadPublished(recipe.Id, 1);
            Require(v1.Recipe.Version == 1 && v2.Recipe.Version == 2 && published.Hash == v1.Hash &&
                v2.Hash != v1.Hash && repo.ListPublished().Count == 2 && repo.ListDrafts().Count == 1,
                "發布版本或快照雜湊不一致");
            Require(published.Recipe.Product == recipe.Product, "舊版本被覆寫");
            var altered = repo.LoadPublished(recipe.Id, 1);
            altered.Recipe.Tools[0] = bright with { Threshold = 0 };
            ExpectFailure(() => RecipeRepository.VerifySnapshot(altered, true), "可變快照未被雜湊攔截");
            ExpectFailure(() => RecipeRepository.VerifySnapshot(draft, true), "草稿可供正式量產");
            ExpectFailure(() => repo.Publish(recipe with { Tools = [bright with { Enabled = false }] }, null), "空流程可發布");
            ExpectFailure(() => repo.Publish(recipe, null), "缺少基準圖可發布");
            string tampered = Path.Combine(root, "recipes", "published", recipe.Id.ToString("N"), "00000002.json");
            byte[] original = File.ReadAllBytes(tampered);
            try
            {
                File.WriteAllText(tampered, "{\"sha256\":\"wrong\",\"payload\":\"YWJj\"}");
                ExpectFailure(() => repo.LoadPublished(recipe.Id, 2), "損壞配方可載入");
            }
            finally { File.WriteAllBytes(tampered, original); }
        });
        Check("多工具 OK/NG、原圖和疊圖追溯、工件與結果一對一", () =>
        {
            Require(published is not null, "尚未發布配方");
            using var ok = Execute(runtime, published!, okPath, "OK-001");
            using var ng = Execute(runtime, published!, ngPath, "NG-001");
            Require(ok.Record.Status == InspectionStatus.OK && ng.Record.Status == InspectionStatus.NG, "良／不良判定錯誤");
            Require(ok.Record.RequestId != ng.Record.RequestId && ok.Record.Serial == "OK-001" &&
                ng.Record.Serial == "NG-001" && ng.Record.Tools.Length == 2, "工件與工具結果錯配");
            Require(ng.Record.Tools.All(t => t.Status == InspectionStatus.NG && t.Findings.Length == 1 &&
                t.Findings[0].Area == 36 && t.Findings[0].X == 20 && t.Findings[0].Y == 25),
                "缺陷數、面積或座標與真值不符");
            var records = results.QueryFiltered("NG-001", "TEST", null, null);
            Require(records.Count == 1 && records[0].RequestId == ng.Record.RequestId, "歷史序號查詢失敗");
            byte[] raw = results.ReadSource(ng.Record.RequestId)!;
            Require(raw.SequenceEqual(File.ReadAllBytes(ngPath)) &&
                ng.Record.SourceHash == Convert.ToHexString(SHA256.HashData(raw)), "原圖或雜湊不符");
            byte[] overlay = results.ReadOverlay(ng.Record.RequestId)!;
            using var image = NativeInspector.Open(overlay);
            Require(image.Width == 64 && image.Height == 64 && ng.Overlay is not null, "疊圖未保存");
            string csv = Path.Combine(root, "results.csv");
            results.ExportCsv(csv);
            Require(File.ReadAllText(csv).Contains("NG-001", StringComparison.Ordinal), "CSV 未包含實際紀錄");
        });
        Check("損壞影像、缺檔、取消與逾時不會誤判 OK", () =>
        {
            Require(published is not null, "尚未發布配方");
            using var damaged = Execute(runtime, published!, damagedPath, "CORRUPT");
            using var missing = Execute(runtime, published!, Path.Combine(root, "missing.png"), "MISSING");
            using var timeout = runtime.InspectAsync(published!, okPath, "TIMEOUT", "TEST", TimeSpan.FromTicks(1),
                CancellationToken.None).GetAwaiter().GetResult();
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            using var stopped = runtime.InspectAsync(published!, okPath, "STOPPED", "TEST", TimeSpan.FromSeconds(10),
                cancelled.Token).GetAwaiter().GetResult();
            Require(damaged.Record.Status == InspectionStatus.ERROR && missing.Record.Status == InspectionStatus.ERROR &&
                timeout.Record.Status == InspectionStatus.TIMEOUT && stopped.Record.Status == InspectionStatus.NOT_INSPECTED,
                "失敗狀態未被正確分類");
            Require(new[] {damaged, missing, timeout, stopped}.All(o => o.Overlay is null), "失敗沿用舊疊圖");
        });
        Check("ROI 越界、停用節點與多工具綜合判定", () =>
        {
            var invalid = repo.Publish(new(Guid.NewGuid(), 1, "ROI", "R", [bright with { Region = new(50, 50, 20, 20) }]), null);
            using var bad = Execute(runtime, invalid, okPath, "ROI");
            Require(bad.Record.Status == InspectionStatus.ERROR, "越界檢區未拒絕");
            var mixed = repo.Publish(new(Guid.NewGuid(), 1, "停用", "D", [
                bright with { Enabled = false }, golden with { Id = Guid.NewGuid(), Kind = ToolKind.Dark, Threshold = 0 }
            ]), null);
            using var check = Execute(runtime, mixed, okPath, "DISABLED");
            Require(check.Record.Tools[0].Status == InspectionStatus.NOT_INSPECTED &&
                check.Record.Tools[1].Status == InspectionStatus.NG && check.Record.Status == InspectionStatus.NG,
                "停用工具或綜合判定錯誤");
        });
        Check("SQLite 寫入失敗停止量產、不可假復原、修復後可接收工件", () =>
        {
            string faultPath = Path.Combine(root, "fault.sqlite");
            var storage = new ResultRepository(faultPath);
            var faultRuntime = new Runtime(storage);
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = faultPath, Pooling = false }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "DROP TABLE inspection_results;";
                command.ExecuteNonQuery();
            }
            ExpectFailure(() => Execute(faultRuntime, published!, okPath, "DBFAULT"), "資料庫失敗卻回傳判定");
            Require(faultRuntime.State == RuntimeState.Faulted, "資料庫錯誤未進入 Faulted");
            ExpectFailure(() => Execute(faultRuntime, published!, okPath, "BLOCKED"), "Faulted 仍接收請求");
            ExpectFailure(faultRuntime.Recover, "資料庫未修復卻可復原");
            _ = new ResultRepository(faultPath);
            faultRuntime.Recover();
            using var resumed = Execute(faultRuntime, published!, okPath, "RESUMED");
            Require(resumed.Record.Status == InspectionStatus.OK, "復原後未能檢測");
        });

        if (failed == 0)
            Check($"離線端到端循環 {cycles:N0} 次（64×64 PNG、2 工具、SQLite 原圖、無疊圖）", () =>
            {
                var stats = new double[cycles];
                var benchmarkDb = new ResultRepository(Path.Combine(root, "benchmark.sqlite"));
                var benchmark = new Runtime(benchmarkDb);
                using var process = Process.GetCurrentProcess();
                var startCpu = process.TotalProcessorTime;
                long startPrivate = process.PrivateMemorySize64, startRss = process.WorkingSet64;
                int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                var stopwatch = Stopwatch.StartNew();
                var identities = new HashSet<Guid>();
                for (int i = 0; i < cycles; i++)
                {
                    bool expectedNg = (i & 1) != 0;
                    var sw = Stopwatch.StartNew();
                    using var output = benchmark.InspectAsync(published!, expectedNg ? ngPath : okPath,
                        $"BENCH-{i:D6}", "BENCH", TimeSpan.FromSeconds(30), CancellationToken.None,
                        persist: true, render: false).GetAwaiter().GetResult();
                    stats[i] = sw.Elapsed.TotalMilliseconds;
                    Require(output.Record.Status == (expectedNg ? InspectionStatus.NG : InspectionStatus.OK) &&
                        output.Record.Serial == $"BENCH-{i:D6}" && identities.Add(output.Record.RequestId),
                        $"循環 {i} 判定或工件識別錯誤");
                    if ((i + 1) % 1000 == 0)
                    {
                        process.Refresh();
                        report.WriteLine($"BENCH progress={i + 1}; RSS={process.WorkingSet64}; private={process.PrivateMemorySize64}");
                    }
                }
                stopwatch.Stop(); process.Refresh();
                Require(benchmarkDb.Query(Math.Min(cycles, 100000)).Count == Math.Min(cycles, 100000),
                    "持久化紀錄筆數錯誤");
                Array.Sort(stats);
                double Percentile(double q) => stats[Math.Max(0, (int)Math.Ceiling(q * stats.Length) - 1)];
                report.WriteLine(FormattableString.Invariant(
                    $"BENCH total_s={stopwatch.Elapsed.TotalSeconds:F3}; mean_ms={stats.Average():F3}; p95_ms={Percentile(.95):F3}; p99_ms={Percentile(.99):F3}; max_ms={stats[^1]:F3}; CPU_s={(process.TotalProcessorTime - startCpu).TotalSeconds:F3}; start_RSS={startRss}; end_RSS={process.WorkingSet64}; peak_RSS={process.PeakWorkingSet64}; start_private={startPrivate}; end_private={process.PrivateMemorySize64}; GC0={GC.CollectionCount(0)-g0}; GC1={GC.CollectionCount(1)-g1}; GC2={GC.CollectionCount(2)-g2}; mismatched=0; persisted={cycles}"));
            });
        else report.WriteLine("NOT RUN benchmark: 功能驗收失敗");
        report.WriteLine("NOT RUN 8h/24h、實體相機、PLC/MES、乾淨 Windows 安裝、10 分鐘新手驗收");
        report.WriteLine($"TOTAL PASS={passed}; FAIL={failed}");
        return failed == 0 ? 0 : 1;
    }

    private static InspectionTool Tool(string name, ToolKind kind) => new(Guid.NewGuid(), name, kind, true, null,
        40, 4, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);

    private static InspectionOutput Execute(Runtime runtime, PublishedRecipe recipe, string path, string serial) =>
        runtime.InspectAsync(recipe, path, serial, "TEST", TimeSpan.FromSeconds(10), CancellationToken.None).GetAwaiter().GetResult();

    private static void MakeImage(string path, bool defect)
    {
        using var bitmap = new Bitmap(64, 64, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Black);
            if (defect) graphics.FillRectangle(Brushes.White, 20, 25, 6, 6);
        }
        bitmap.Save(path, ImageFormat.Png);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void ExpectFailure(Action action, string message)
    {
        try { action(); }
        catch (Exception error) when (error is not OutOfMemoryException) { return; }
        throw new InvalidOperationException(message);
    }
}
