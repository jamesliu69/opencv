using System.Diagnostics;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using VisionPro.Security;

namespace VisionPro
{
    /// <summary>在隔離目錄使用具已知真值的影像與正式檔案儲存，驗證公開執行路徑。</summary>
    internal static class Verification
    {
        /// <summary>依序執行隔離檔案、原生影像、Runtime 與安全回歸並輸出證據。</summary>
        internal static int Run(string reportPath, int cycles, string? fixtures = null)
        {
            if(cycles is < 1 or > 1_000_000)
            {
                throw new ArgumentOutOfRangeException(nameof(cycles));
            }
            string fullReport = Path.GetFullPath(reportPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullReport)!);
            string root = Path.Combine(Path.GetDirectoryName(fullReport)!, "run-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using var report  = new StreamWriter(fullReport, false, new UTF8Encoding(false)) { AutoFlush = true };
            int       passed  = 0, failed = 0;
            string    current = "（尚未開始）";
            TimeSpan  limit   = TimeSpan.FromMinutes(20) + TimeSpan.FromMilliseconds(5L * cycles);

            // 檢查若在主執行緒建立 WinForms 控件，會安裝沒有訊息迴圈的 SynchronizationContext，讓後續 await 的續體永不執行；
            // 看門狗讓卡死的自我測試仍留下 FAIL 行與退出碼，而不是無限期等待。
            var watchdog = new Thread(() =>
            {
                try
                {
                    Thread.Sleep(limit);
                }
                catch(ThreadInterruptedException)
                {
                    return;
                }
                report.WriteLine($"FAIL 看門狗：檢查「{current}」超過 {limit.TotalMinutes:F0} 分鐘未完成，已終止自我測試。");
                report.WriteLine($"TOTAL PASS={passed}; FAIL={failed + 1}");
                Environment.Exit(2);
            }) { IsBackground = true, Name = "VisionPro self-test watchdog" };
            watchdog.Start();

            void Check(string name, Action action)
            {
                SynchronizationContext.SetSynchronizationContext(null);
                current = name;

                try
                {
                    action();
                    report.WriteLine("PASS " + name);
                    passed++;
                }
                catch(Exception ex)
                {
                    report.WriteLine("FAIL " + name + ": " + ex);
                    failed++;
                }
            }

            report.WriteLine($"VisionPro verification; {DateTimeOffset.UtcNow:O}; {Environment.Version}; {Environment.OSVersion}; x64={Environment.Is64BitProcess}");
            report.WriteLine($"Fixture directory: {root}");
            string okPath = Path.Combine(root, "良品.png"), ngPath = Path.Combine(root, "不良品.png"), damagedPath = Path.Combine(root, "損壞.png");
            MakeImage(okPath, false);
            MakeImage(ngPath, true);
            File.WriteAllBytes(damagedPath, [0x41, 0x42, 0x43]);
            byte[]           okBytes   = File.ReadAllBytes(okPath);
            var              bright    = Tool("亮區異物", ToolKind.Bright);
            var              golden    = Tool("基準差異", ToolKind.GoldenDifference);
            var              recipe    = new Recipe(Guid.NewGuid(), 1, "測試產品", "VP-001", [bright, golden]);
            var              repo      = new RecipeRepository(Path.Combine(root, "recipes"));
            var              results   = new ResultRepository(Path.Combine(root, "Results"));
            var              runtime   = new Runtime(results);
            PublishedRecipe? published = null;

            Check("ABI 與真實原生 DLL", () =>
            {
                Require(Environment.Is64BitProcess && NativeInspector.AbiVersion == 2, "ABI 版本或架構錯誤");
                using var frame = NativeInspector.Open(okBytes);
                Require(frame.Width == 64 && frame.Height == 64 && frame.BitDepth == 8, "影像格式錯誤");
                using var preview = NativeInspector.Preview(frame);
                Require(preview.Width == 64 && preview.Height == 64, "原圖預覽尺寸錯誤");
            });

            Check("Mono16 原始樣本精度及有填補列距", () =>
            {
                byte[]    bytes = [0, 4, 1, 4, 0xAA, 0xBB, 2, 4, 3, 4, 0xCC, 0xDD];
                using var frame = NativeInspector.FromSamples(bytes, 2, 2, 6, PixelFormatKind.Mono16);
                Require(frame.BitDepth == 16, "16-bit 影像被降位元");
                var outcome = NativeInspector.Inspect(frame, null, bright with { Threshold = 1025, MinArea = 1 }, false);
                Require(!outcome.Passed && outcome.Findings.Length == 1 && outcome.Findings[0].Area == 2, "未依原始 16-bit 門檻檢測");
                Require(outcome.Overlay is null,                                                          "非顯示執行不應配置疊圖");
            });

            Check("原生 BGR/RGB/BGRA 色序與 stride", () =>
            {
                foreach((PixelFormatKind format, byte[] bytes, int stride) in new[] { (PixelFormatKind.Bgr24, new byte[] { 0, 0, 255, 0, 0, 0, 0xAA, 0xBB }, 8), (PixelFormatKind.Rgb24, new byte[] { 255, 0, 0, 0, 0, 0, 0xAA, 0xBB }, 8), (PixelFormatKind.Bgra32, new byte[] { 0, 0, 255, 255, 0, 0, 0, 255 }, 8) })
                {
                    using VisionImage frame   = NativeInspector.FromSamples(bytes, 2, 1, stride, format);
                    using Bitmap      preview = NativeInspector.Preview(frame);
                    Color             c       = preview.GetPixel(0, 0);
                    Require(c.R > 240 && c.G < 10 && c.B < 10, $"色序錯誤：{format}");
                }
            });

            Check("Golden Sample 全圖、有效 ROI 與配準邊界", () =>
            {
                const int w         = 96,              h       = 80, dx = 4, dy = 3;
                byte[]    reference = new byte[w * h], shifted = new byte[w * h];
                new Random(245).NextBytes(reference);

                for(int y = 0; y < h - dy; y++)
                {
                    Array.Copy(reference, y * w, shifted, (y + dy) * w + dx, w - dx);
                }
                using VisionImage first   = NativeInspector.FromSamples(reference, w, h, w, PixelFormatKind.Mono8);
                using VisionImage second  = NativeInspector.FromSamples(shifted,   w, h, w, PixelFormatKind.Mono8);
                InspectionTool    aligned = golden with { Threshold = 5, MinArea = 1, Alignment = AlignmentMode.Translation };
                ExpectFailure(() => NativeInspector.Inspect(second, first, aligned, false), "全圖配準缺少有效像素仍成功");
                NativeToolResult outcome = NativeInspector.Inspect(second, first, aligned with { Region = new Roi(8, 8, 64, 48) }, false);
                Require(outcome.Passed && outcome.Findings.Length == 0, "完整有效 ROI 配準應通過");
                ExpectFailure(() => NativeInspector.Inspect(second, first, aligned with { Region = new Roi(90, 75, 10, 8) }, false), "無效 ROI 應失敗");
            });

            Check("Recipe 草稿、發布、版本、基準圖、雜湊與不可變驗證", () =>
            {
                repo.SaveDraft(recipe, okBytes);
                PublishedRecipe draft = repo.LoadDraft(recipe.Id);
                Require(!draft.IsPublished && draft.Recipe.Tools.Length == 2 && draft.GoldenSample!.SequenceEqual(okBytes), "草稿往返不一致");
                PublishedRecipe v1 = repo.Publish(draft.Recipe,                        draft.GoldenSample);
                PublishedRecipe v2 = repo.Publish(recipe with { Product = "測試產品 v2" }, okBytes);
                published = repo.LoadPublished(recipe.Id, 1);
                Require(v1.Recipe.Version == 1 && v2.Recipe.Version == 2 && published.Hash == v1.Hash && v2.Hash != v1.Hash && repo.ListPublished().Count == 2 && repo.ListDrafts().Count == 1, "發布版本或快照雜湊不一致");
                Require(published.Recipe.Product == recipe.Product,                                                                                                                             "舊版本被覆寫");
                PublishedRecipe altered = repo.LoadPublished(recipe.Id, 1);
                altered.Recipe.Tools[0] = bright with { Threshold = 0 };
                ExpectFailure(() => RecipeRepository.VerifySnapshot(altered, true),                                "可變快照未被雜湊攔截");
                ExpectFailure(() => RecipeRepository.VerifySnapshot(draft,   true),                                "草稿可供正式量產");
                ExpectFailure(() => repo.Publish(recipe with { Tools = [bright with { Enabled = false }] }, null), "空流程可發布");
                ExpectFailure(() => repo.Publish(recipe,                                                    null), "缺少基準圖可發布");
                string tampered = Path.Combine(root, "recipes", "published", recipe.Id.ToString("N"), "00000002.xml");
                byte[] original = File.ReadAllBytes(tampered);

                try
                {
                    File.WriteAllText(tampered, "<RecipeEnvelope sha256=\"wrong\" />");
                    ExpectFailure(() => repo.LoadPublished(recipe.Id, 2), "損壞配方可載入");
                }
                finally
                {
                    File.WriteAllBytes(tampered, original);
                }
            });
            Check("Recipe XML 完整驗證",                      () => RecipeXmlVerification.Run(root, okBytes, Path.Combine(AppContext.BaseDirectory, "recipe-schema.xsd")));
            Check("多 ROI 配方與執行",                          () => MultiRoiVerification.Run(root, fixtures));
            Check("影像來源 ABI 2、有限重播、識別與取消",                () => Require(ImageSourceVerification.Run() == 0, "取像來源測試失敗"));
            Check("Runtime 影像識別、重播、逾時及 CSV/XML 完整往返",     () => FrameRuntimeVerification.Run(root));
            Check("正式紀錄 ErrorCode 分類、舊 XML/CSV 位元組相容與匯出", () => RecordErrorCodeVerification.Run(root));
            Check("儲存容量：空間不足不取像、不回報 OK、等級變化警示",           () => StorageSpaceVerification.Run(root));
            Check("棋盤校正、版本完整性、有效性與去畸變",                   () => CalibrationVerification.Run(root));
            Check("對稱／非對稱圓點及 ChArUco 原生校正、配方及真值",         () => CalibrationBoardsVerification.Run(root));
            Check("進階原生 ABI2 與真值",                        AdvancedToolsVerification.Run);
            Check("前處理原生 ABI2 真值",                        PreprocessingNativeVerification.Run);
            Check("HSV/HLS/Lab/Luv 通道及原始 8/16-bit 直方圖真值", ColorHistogramVerification.Run);
            Check("平面校正、獨立標準件及世界座標",                      () => PlanarCalibrationVerification.Run(root));
            Check("校正綁定：Recipe 參照、解析驗證、去畸變強制與公制量測",       () => CalibrationBindingVerification.Run(Path.Combine(root, "calibration-binding")));
            Check("幾何量測原語：放射與線帶邊緣取樣、圓/線擬合與離群值拒絕",         () => GeometryPrimitiveVerification.Run(Path.Combine(root,  "geometry-primitive")));
            Check("ONNX 模型版本、真實分類、偵測與語意分割",               AiVerification.Run);
            Check("ONNX 獨立空間標註真值、AP50/mAP50、mIoU 及未知格",   () => AiSpatialEvaluationVerification.Run(root));
            Check("AI 獨立資料集真值標註、驗證及原子建立",                 () => AiSpatialAnnotationVerification.Run(root));
            Check("進階工具、Recipe、Fixture、量測允收及持久化",         () => AdvancedPipelineVerification.Run(root));
            Check("複合量測原生真值、歧義與世界座標",                     CompositeMeasurementsVerification.Run);
            Check("複合量測 Recipe、XML/XSD、Runtime、疊圖及結果真值",  () => CompositePipelineVerification.Run(root));
            Check("前處理、世界 mm 量測、AI 三種任務及 Recipe 持久化端到端",  () => ExpandedPipelineVerification.Run(root));
            Check("Modbus TCP 本機真實封包、序號交握與重啟復原",          () => ModbusVerification.Run(root));

            Check("多工具 OK/NG、原圖和疊圖追溯、工件與結果一對一", () =>
            {
                Require(published is not null, "尚未發布配方");
                using InspectionOutput ok = Execute(runtime, published!, okPath, "OK-001");
                using InspectionOutput ng = Execute(runtime, published!, ngPath, "NG-001");
                Require(ok.Record.Status    == InspectionStatus.OK && ng.Record.Status == InspectionStatus.NG,                                                                             "良／不良判定錯誤");
                Require(ok.Record.RequestId != ng.Record.RequestId && ok.Record.Serial == "OK-001" && ng.Record.Serial == "NG-001" && ng.Record.Tools.Length == 2,                         "工件與工具結果錯配");
                Require(ng.Record.Tools.All(t => t.Status == InspectionStatus.NG && t.Findings.Length == 1 && t.Findings[0].Area == 36 && t.Findings[0].X == 20 && t.Findings[0].Y == 25), "缺陷數、面積或座標與真值不符");
                IReadOnlyList<InspectionRecord> records = results.Query(new ResultRepository.Filter(Serial: "NG-001", Lot: "TEST"));
                Require(records.Count == 1              && records[0].RequestId == ng.Record.RequestId,                                                                                                                                                                                                                       "歷史序號查詢失敗");
                Require(ng.Record.Frame is { } metadata && metadata.RequestId   == ng.Record.RequestId && metadata.CameraId == "offline-file" && metadata.Width == 64 && metadata.Height == 64 && records[0].Frame == metadata && records[0].TriggerId == metadata.TriggerId && ok.Record.Frame?.FrameId != metadata.FrameId, "影像 metadata 往返或工件關聯錯誤");
                byte[] raw = results.ReadSource(ng.Record.RequestId)!;
                Require(raw.SequenceEqual(File.ReadAllBytes(ngPath)) && ng.Record.SourceHash == Convert.ToHexString(SHA256.HashData(raw)), "原圖或雜湊不符");
                byte[]            overlay = results.ReadOverlay(ng.Record.RequestId)!;
                using VisionImage image   = NativeInspector.Open(overlay);
                Require(image.Width == 64 && image.Height == 64 && ng.Overlay is not null, "疊圖未保存");
                string csv = Path.Combine(root, "results.csv");
                results.ExportCsv(csv);
                Require(File.ReadAllText(csv).Contains("NG-001", StringComparison.Ordinal), "CSV 未包含實際紀錄");
            });

            Check("損壞影像、缺檔、取消與逾時不會誤判 OK", () =>
            {
                Require(published is not null, "尚未發布配方");
                using InspectionOutput        damaged   = Execute(runtime, published!, damagedPath,                       "CORRUPT");
                using InspectionOutput        missing   = Execute(runtime, published!, Path.Combine(root, "missing.png"), "MISSING");
                using InspectionOutput        timeout   = runtime.InspectAsync(published!, okPath, "TIMEOUT", "TEST", TimeSpan.FromTicks(1), CancellationToken.None).GetAwaiter().GetResult();
                using CancellationTokenSource cancelled = new();
                cancelled.Cancel();
                using InspectionOutput stopped = runtime.InspectAsync(published!, okPath, "STOPPED", "TEST", TimeSpan.FromSeconds(10), cancelled.Token).GetAwaiter().GetResult();
                Require(damaged.Record.Status == InspectionStatus.ERROR && missing.Record.Status == InspectionStatus.ERROR && timeout.Record.Status == InspectionStatus.TIMEOUT && stopped.Record.Status == InspectionStatus.NOT_INSPECTED, "失敗狀態未被正確分類");
                Require(new[] { damaged, missing, timeout, stopped }.All(o => o.Overlay is null),                                                                                                                                           "失敗沿用舊疊圖");
            });

            Check("ROI 越界、停用節點與多工具綜合判定", () =>
            {
                PublishedRecipe        invalid = repo.Publish(new Recipe(Guid.NewGuid(), 1, "ROI", "R", [bright with { Region = new Roi(50, 50, 20, 20) }]), null);
                using InspectionOutput bad     = Execute(runtime, invalid, okPath, "ROI");
                Require(bad.Record.Status == InspectionStatus.ERROR, "越界檢區未拒絕");

                PublishedRecipe mixed = repo.Publish(new Recipe(Guid.NewGuid(), 1, "停用", "D", [
                    bright with { Enabled = false }, golden with { Id = Guid.NewGuid(), Kind = ToolKind.Dark, Threshold = 0 },
                ]), null);
                using InspectionOutput check = Execute(runtime, mixed, okPath, "DISABLED");
                Require(check.Record.Tools[0].Status == InspectionStatus.NOT_INSPECTED && check.Record.Tools[1].Status == InspectionStatus.NG && check.Record.Status == InspectionStatus.NG, "停用工具或綜合判定錯誤");
            });

            Check("檔案寫入失敗停止量產、不可假復原、修復後可接收工件", () =>
            {
                string           faultPath    = Path.Combine(root, "fault-results");
                ResultRepository storage      = new(faultPath);
                Runtime          faultRuntime = new(storage);
                string           moved        = faultPath + "-saved";
                Directory.Move(faultPath, moved);
                File.WriteAllText(faultPath, "故障注入：阻擋結果目錄");

                try
                {
                    ExpectFailure(() => Execute(faultRuntime, published!, okPath, "STORAGEFAULT"), "儲存失敗卻回傳判定");
                    Require(faultRuntime.State == RuntimeState.Faulted, "儲存錯誤未進入 Faulted");
                    ExpectFailure(() => Execute(faultRuntime, published!, okPath, "BLOCKED"), "Faulted 仍接收請求");
                    ExpectFailure(faultRuntime.Recover,                                       "儲存未修復卻可復原");
                }
                finally
                {
                    File.Delete(faultPath);
                    Directory.Move(moved, faultPath);
                }
                faultRuntime.Recover();
                using InspectionOutput resumed = Execute(faultRuntime, published!, okPath, "RESUMED");
                Require(resumed.Record.Status == InspectionStatus.OK, "復原後未能檢測");
            });

            Check("影像品質：原始 DN、位元深度、允收規格、檔案量測往返", () =>
            {
                InspectionTool         q        = Tool("光度", ToolKind.ImageQuality) with { Quality = new QualityLimits(8, 0, 1, 0, 0) };
                PublishedRecipe        snapshot = repo.Publish(new Recipe(Guid.NewGuid(), 1, "品質", "Q", [q]), null);
                using InspectionOutput good     = Execute(runtime, snapshot, okPath, "Q-OK");
                using InspectionOutput bad      = Execute(runtime, snapshot, ngPath, "Q-NG");
                Require(good.Record.Status == InspectionStatus.OK && bad.Record.Status == InspectionStatus.NG, "品質允收未依實測灰階判定");
                ImageMeasurement[] metrics = bad.Record.Tools[0].Measurements!;
                Require(Math.Abs(metrics.Single(m => m.Name == "平均亮度").Value - 255d * 36 / 4096) < 1e-6, "平均亮度與已知真值不符");
                InspectionRecord persisted = results.Query(new ResultRepository.Filter(Serial: "Q-NG")).Single();
                Require(persisted.Tools[0].Measurements!.SequenceEqual(metrics), "量測資料未完整保存");
                using VisionImage   raw      = NativeInspector.FromSamples([0, 4, 1, 4, 2, 4, 3, 4], 2, 2, 4, PixelFormatKind.Mono16);
                ImageQualityMetrics measured = NativeQualityCodes.Measure(raw);
                Require(measured.BitDepth == 16 && Math.Abs(measured.Mean - 1025.5) < 1e-8, "16-bit 原始品質量測失真");
                ExpectFailure(() => ToolExecutor.Execute(raw, null, q, false), "品質位元深度錯誤仍允收");
            });

            Check("QR：真實解碼、內容/數量允收、缺碼/損壞拒絕及紀錄往返", () =>
            {
                string fixtureDir = fixtures ?? Path.Combine(AppContext.BaseDirectory, "examples");
                string qrPath     = Path.Combine(fixtureDir, "quality_codes_fixture.png");
                string brokenPath = Path.Combine(fixtureDir, "quality_codes_undecoded.png");
                Require(File.Exists(qrPath) && File.Exists(brokenPath), "缺少原生 CTest 生成的 QR 真值影像");
                InspectionTool         qr       = Tool("QR", ToolKind.QrCode) with { Qr = new QrLimits(1, 1, "VISIONPRO-QR-123") };
                PublishedRecipe        snapshot = repo.Publish(new Recipe(Guid.NewGuid(), 1, "QR", "QR", [qr]), null);
                using InspectionOutput valid    = Execute(runtime, snapshot, qrPath, "QR-OK");
                Require(valid.Record.Status == InspectionStatus.OK && valid.Record.Tools[0].Codes is [{ Text: "VISIONPRO-QR-123" }], "QR 真值內容未解碼");
                Require(valid.Record.Tools[0].Codes![0].Corners.Length == 4,                                                         "QR 原圖角點缺失");
                using InspectionOutput absent = Execute(runtime, snapshot, okPath,     "QR-ABSENT");
                using InspectionOutput broken = Execute(runtime, snapshot, brokenPath, "QR-BROKEN");
                Require(absent.Record.Status == InspectionStatus.NG && absent.Record.Tools[0].Codes!.Length == 0 && broken.Record.Status == InspectionStatus.NG && broken.Record.Tools[0].Codes!.Any(c => c.Text is null), "未解碼或無碼被誤判");
                PublishedRecipe        wrong    = repo.Publish(snapshot.Recipe with { Tools = [qr with { Qr = new QrLimits(1, 1, "OTHER") }] }, null);
                using InspectionOutput mismatch = Execute(runtime, wrong, qrPath, "QR-MISMATCH");
                Require(mismatch.Record.Status                                                                       == InspectionStatus.NG, "錯誤 QR 內容通過");
                Require(results.Query(new ResultRepository.Filter(Serial: "QR-OK")).Single().Tools[0].Codes![0].Text == "VISIONPRO-QR-123",  "QR 內容未持久化");
            });

            Check("模板定位與 Caliper：已知位置、次像素間距、無效配準與公差", () =>
            {
                const int w       = 64,                h         = 48, tw = 9, th = 8, tx = 28, ty = 19;
                byte[]    pattern = new byte[tw * th], candidate = new byte[w * h];
                new Random(17).NextBytes(pattern);

                for(int y = 0; y < th; y++)
                {
                    Array.Copy(pattern, y * tw, candidate, (ty + y) * w + tx, tw);
                }
                string patternPath = Path.Combine(root, "template.pgm"), scenePath = Path.Combine(root, "scene.pgm");
                WritePgm(patternPath, tw, th, pattern);
                WritePgm(scenePath,   w,  h,  candidate);
                InspectionTool         locate    = Tool("定位", ToolKind.TemplateLocation) with { Template = new TemplateLimits(new Roi(0, 0, tw, th), .9, .05), Region = new Roi(10, 6, 45, 35) };
                PublishedRecipe        locRecipe = repo.Publish(new Recipe(Guid.NewGuid(), 1, "定位", "LOC", [locate]), File.ReadAllBytes(patternPath));
                using InspectionOutput located   = Execute(runtime, locRecipe, scenePath, "LOC");
                Require(located.Record.Status == InspectionStatus.OK && located.Record.Tools[0].Measurements!.Single(m => m.Name == "定位 X").Value == tx && located.Record.Tools[0].Measurements!.Single(m => m.Name == "定位 Y").Value == ty, "定位結果不是原圖真值座標");

                for(int y = 0; y < th; y++)
                {
                    Array.Copy(pattern, y * tw, candidate, (10 + y) * w + 13, tw);
                }
                WritePgm(scenePath, w, h, candidate);
                using InspectionOutput ambiguous = Execute(runtime, locRecipe, scenePath, "LOC-DUPLICATE");
                Require(ambiguous.Record.Status == InspectionStatus.ERROR, "重複模板不可產生假通過");
                byte[] profile     = [10, 10, 10, 30, 110, 150, 150, 150, 150, 150, 110, 30, 10, 10, 10, 10, 10, 10, 10, 10];
                string caliperPath = Path.Combine(root, "caliper.pgm");
                WritePgm(caliperPath, 20, 6, Enumerable.Range(0, 6).SelectMany(_ => profile).ToArray());
                InspectionTool         caliper   = Tool("間距", ToolKind.Caliper) with { Region = new Roi(1, 1, 15, 4), Caliper = new CaliperLimits(CaliperAxis.Horizontal, EdgePolarity.Rising, 50, true, 6.79, 6.81) };
                PublishedRecipe        calRecipe = repo.Publish(new Recipe(Guid.NewGuid(), 1, "間距", "CAL", [caliper]), null);
                using InspectionOutput measured  = Execute(runtime, calRecipe, caliperPath, "CAL");
                Require(measured.Record.Status == InspectionStatus.OK && Math.Abs(measured.Record.Tools[0].Measurements!.Single(m => m.Name == "邊緣間距").Value - 6.8) < 1e-6, "次像素間距與已知真值不符");
                PublishedRecipe        outOfSpec = repo.Publish(calRecipe.Recipe with { Tools = [caliper with { Caliper = caliper.Caliper! with { MinimumPx = 7, MaximumPx = 8 } }] }, null);
                using InspectionOutput ng        = Execute(runtime, outOfSpec, caliperPath, "CAL-NG");
                Require(ng.Record.Status == InspectionStatus.NG, "公差外量測仍通過");
            });

            Check("新手樣本訓練、獨立驗證、重複/變更樣本拒絕", () =>
            {
                string   sampleRoot = Path.Combine(root, "samples");
                string[] folders    = ["train-good", "train-bad", "valid-good", "valid-bad"];

                foreach(string folder in folders)
                {
                    Directory.CreateDirectory(Path.Combine(sampleRoot, folder));
                }

                void Sample(string folder, byte background, byte defect)
                {
                    byte[] pixels = Enumerable.Repeat(background, 64 * 64).ToArray();

                    if(defect > 0)
                    {
                        for(int y = 20; y < 26; y++)
                        {
                            for(int x = 20; x < 26; x++)
                            {
                                pixels[y * 64 + x] = defect;
                            }
                        }
                    }
                    WritePgm(Path.Combine(sampleRoot, folder, "sample.pgm"), 64, 64, pixels);
                }

                Sample("train-good", 30, 0);
                Sample("train-bad",  40, 200);
                Sample("valid-good", 31, 0);
                Sample("valid-bad",  41, 210);
                string Folder(string name) => Path.Combine(sampleRoot, name);
                SampleTrainer.Dataset        data    = SampleTrainer.ReadDataset(Folder("train-good"), Folder("train-bad"), [SampleTrainer.Hash(okBytes)], CancellationToken.None);
                SampleTrainer.TrainingResult trained = SampleTrainer.Train(data, okBytes, bright with { Threshold = 100 }, 8, CancellationToken.None);
                Require(trained.Best is { GoodAccepted: 1, BadRejected: 1, Errors: 0 }, "樣本建議未依實際結果選擇");
                SampleTrainer.Dataset independent = SampleTrainer.ReadDataset(Folder("valid-good"), Folder("valid-bad"), data.Samples.Select(s => s.Hash).Append(SampleTrainer.Hash(okBytes)), CancellationToken.None);
                SampleTrainer.Score   score       = SampleTrainer.Validate(independent, okBytes, bright with { Threshold = trained.Best!.Threshold }, CancellationToken.None);
                Require(score is { GoodAccepted: 1, BadRejected: 1, Errors: 0 }, "獨立樣本判定錯誤");
                ExpectFailure(() => SampleTrainer.ReadDataset(Folder("train-good"), Folder("train-bad"), data.Samples.Select(s => s.Hash), CancellationToken.None), "重複訓練樣本未拒絕");
                Sample("valid-good", 32, 0);
                SampleTrainer.Score changed = SampleTrainer.Validate(independent, okBytes, bright with { Threshold = trained.Best!.Threshold }, CancellationToken.None);
                Require(changed.Errors == 1 && changed.GoodAccepted == 0, "已變更的驗證樣本被當成有效");
            });

            Check("配方可攜匯出/匯入、舊版本還原與雜湊防護", () =>
            {
                string        file    = Path.Combine(root, "transfer.vrecipe");
                RecipePackage package = new(repo, new AiModelRepository(Path.Combine(root, "package-ai")));
                package.ExportPublished(recipe.Id, 1, file, "test-engineer", _ => "本測試自行生成影像與配方，允許商用及再散布");
                PublishedRecipe imported = package.ImportDraft(file, "test-engineer", _ => true);
                Require(imported.Recipe.Id != recipe.Id && imported.Recipe.Version == 1 && !imported.IsPublished && imported.GoldenSample!.SequenceEqual(okBytes) && imported.Recipe.CreatedBy == "test-engineer", "匯入不是具有獨立識別碼的草稿");
                ExpectFailure(() => package.ExportPublished(recipe.Id, 1, file, "test-engineer", _ => "本測試自行生成影像與配方，允許商用及再散布"), "匯出覆寫既有檔案");
                ExpectFailure(() => repo.RestoreDraft(recipe.Id, 1, "test-engineer"),                                           "未確認覆寫草稿");
                string          oldHash  = repo.LoadPublished(recipe.Id, 2).Hash;
                PublishedRecipe restored = repo.RestoreDraft(recipe.Id, 1, "test-engineer", true);
                Require(restored.Recipe.Product == recipe.Product && !restored.IsPublished && repo.LoadPublished(recipe.Id, 2).Hash == oldHash, "還原破壞已發佈版本");
                string damaged = Path.Combine(root, "damaged.vrecipe");
                File.WriteAllText(damaged, "<RecipeEnvelope sha256=\"invalid\" />");
                ExpectFailure(() => package.ImportDraft(damaged, "test-engineer", _ => true), "損壞匯入檔被接受");
            });
            Check("自含 AI 配方 ZIP、版本鎖定、真實推論及資源衝突防護",               RecipePackageVerification.Run);
            Check("綁定校正自含配方 ZIP、資源雜湊與匯入衝突防護",                    () => BoundCalibrationPackageVerification.Run(root));
            Check("配方複製、草稿衝突、發佈者、版本差異與還原",                       () => RecipeManagementVerification.Run(root));
            Check("工業條碼八碼制、真實解碼、ROI、Mono8/16",                   IndustrialCodesVerification.RunBarcode);
            Check("條碼 Runtime、精確序號批號比對、XML/CSV 往返、OCR 缺資源拒絕",    () => IndustrialTextPipelineVerification.Run(root));
            Check("進階定位原生及受控角度比例網格",                             PatternLocationVerification.Run);
            Check("ORB/SIFT、BF/FLANN 特徵真值、Recipe、Runtime 及錯誤停止", () => FeatureLocationVerification.Run(root));
            Check("六種幾何影像變換、8/16-bit PNG 及安全矩陣",                 () => ImageGeometryVerification.Run(root));
            Check("原生像素讀取、16-bit、色序及獨立影像生命週期",                   ImageCanvasVerification.Run);
            Check("8 種原生幾何 ROI、排除遮罩與原始 DN 真值",                   RoiMaskNativeVerification.Run);
            Check("多形狀 ROI 配方、原生遮罩、Recipe ZIP、結果與階段影像",          () => RoiPipelineVerification.Run(root));
            Check("DAG 依賴、分支、平行階段隔離、複製及錯誤停止",                    () => FlowVerification.Run(root));
            Check("封閉子流程模板、資源鎖定、獨立展開及 DAG 執行",                   () => SubflowTemplateVerification.Run(root));
            Check("配方相機／光源規格、實際取像拒絕、封裝與歷史重檢",                    () => AcquisitionVerification.Run(root));
            Check("旋轉／比例定位、允收、歧義拒絕、Fixture 與結果往返",               () => PatternPipelineVerification.Run(root));
            Check("相位與 ECC 原生真值及歧義拒絕",                           RegistrationVerification.Run);
            Check("相位與 ECC Recipe、Runtime、位置允收及結果往返",            () => RegistrationPipelineVerification.Run(root));
            Check("歷史分頁、原始資料追溯、鎖定配方離線重檢",                        () => Require(HistoryReviewVerification.Run() == 0, "歷史重檢驗證失敗"));
            Check("歷史精確識別事件時間軸、MES ACK、通訊證據及權限",                 () => HistoryTimelineVerification.Run(root));
            Check("開結批計畫、已保存 RequestId、良率週期、停止故障與重試",            () => ProductionBatchVerification.Run(root));
            Check("Serial 本機雙向模擬、分包、工件與持久化 ACK",                 () => SerialVerification.Run(root));
            Check("OPC UA localhost 真實交握、持久化去重、ACK 與復原",         () => OpcUaVerification.Run(root));
            Check("多相機離線同工件群組、原子提交與完整備份",                        () => MultiCameraGroupVerification.Run(root));
            Check("完整資料根 ZIP 備份、授權、還原及原子驗證",                     () => DataRootBackupVerification.Run(root));
            Check("容量警告、提交前檢查、自動備份 ZIP 與重啟重試",                   () => StorageMaintenanceVerification.Run(root));
            Check("Runtime 容量不足拒絕新工件、Faulted 與受控復原",             () => RecipeManagementVerification.RunCapacity(root));
            Check("檔案交易、CSV 邊界、Recovery Journal 與完整性",           () => StorageVerification.Run(root));
            Check("歷史已裁切影像的完整性、無損保護及重檢拒絕",                       () => HistoricalPrunedVerification.Run(root));
            Check("歷史分頁：批次快照、串流分頁、匯出取消與範圍篩選",                    () => HistoryPagingVerification.Run(Path.Combine(root, "history-paging")));
            Check("品質統計、Pareto、量測、能力指標前提及 CSV",                  () => QualityStatisticsVerification.Run(root));
            Check("SPC 規格、樣本分組及持久化",                             () => SpcSettingsVerification.Run(root));
            Check("SPC 規格：XML 往返、非法輸入拒絕、Cpk 可用性與子組對應",           () => CapabilitySpecificationVerification.Run(Path.Combine(root, "capability-specs")));
            Check("相機模擬、設定、影像關聯與 Windows 影像讀取",                  () => Require(CameraVerification.Run()       == 0, "相機驗證失敗"));
            Check("MES 本機 HTTP、持久 Outbox、ACK、重送與復原",             () => Require(MesVerification.Run()          == 0, "MES 驗證失敗"));
            Check("MES 未確認資料及 Opt-in 缺口保留、完整清除前檢查",              () => Require(MesVerification.RunRetention() == 0, "MES retention 驗證失敗"));
            Check("影像及 CSV 保留、封存完整性、雙份復原及備份還原",                  () => ArtifactRetentionVerification.Run(root));
            Check("TXT Log 時間、關鍵字、多行例外與有界搜尋",                    () => LogQueryVerification.Run(root));
            Check("分類 Log 保留政策、預覽、稽核及安全清理",                      () => LogRetentionVerification.Run(root));
            Check("Results ZIP 拒絕指向資料根外部的 junction",                    () => StorageSafetyVerification.Run(root));

            Check("檔案完整統計、篩選 CSV 與一致性備份", () =>
            {
                ResultRepository.Filter    filter = new(Serial: "Q-NG", Status: InspectionStatus.NG);
                ResultRepository.Aggregate count  = results.Count(filter);
                Require(count.Total == 1 && count.NG == 1 && count.Yield == 0, "篩選統計與真值不符");
                QualityStatistics.Report quality = results.AnalyzeQuality(filter, TimeZoneInfo.Local);
                Require(quality.Totals.Total == count.Total && quality.Totals.NG == count.NG && quality.Totals.Yield == count.Yield, "品質報表與歷史篩選資料不一致");
                IReadOnlyList<InspectionRecord> snapshot = results.ReadQualitySnapshot(filter);
                Require(snapshot.Count == count.Total && QualityStatistics.Analyze(snapshot, TimeZoneInfo.Local).Totals.Total == count.Total, "品質報表讀取的鎖定快照與篩選計數不一致");
                ResultRepository.Aggregate empty = results.Count(new ResultRepository.Filter(Serial: "NO-SUCH-SERIAL"));
                Require(empty.Total == 0 && empty.Yield is null, "無樣本仍產出良率");
                string csv = Path.Combine(root, "filtered.csv");
                results.ExportCsv(csv, filter);
                string exported = File.ReadAllText(csv);
                Require(exported.Contains("Q-NG", StringComparison.Ordinal) && !exported.Contains("Q-OK", StringComparison.Ordinal) && exported.Contains("DN", StringComparison.Ordinal), "CSV 篩選或量測欄位錯誤");
                string backup = Path.Combine(root, "backup.zip");
                results.Backup(backup, () => true);
                string restoredPath = Path.Combine(root, "restored-results");
                ResultRepository.Restore(backup, restoredPath, () => true);
                ResultRepository restored = new(restoredPath);
                restored.CheckHealth();
                Require(restored.Count(new ResultRepository.Filter()).Total == results.Count(new ResultRepository.Filter()).Total, "備份紀錄數不一致");
                InspectionRecord record = results.Query(filter).Single();
                Require(restored.ReadSource(record.RequestId)!.SequenceEqual(results.ReadSource(record.RequestId)!) && restored.ReadOverlay(record.RequestId)!.SequenceEqual(results.ReadOverlay(record.RequestId)!), "備份未保存原始影像與疊圖");
                ExpectFailure(() => results.Backup(backup, () => true), "備份覆寫已存在檔案");
            });
            Check("真實本機 TCP、XML 去重/ACK/逾時及重啟",           () => CommunicationVerification.RunAsync(root).GetAwaiter().GetResult());
            Check("TCP 串接原生 Runtime、實際 OK/NG、相同請求不重複檢測", () => VerifyNativeLoopbackAsync(root, runtime, results, published!, okPath, ngPath).GetAwaiter().GetResult());

            Check("Runtime 工件邊界暫停、拒絕新請求及繼續", () =>
            {
                runtime.PauseAtBoundary();
                Require(runtime.State == RuntimeState.Paused, "未進入 Paused");

                ExpectFailure(() =>
                {
                    using InspectionOutput ignored = Execute(runtime, published!, okPath, "PAUSED");
                }, "暫停時竟接受工件");
                runtime.ResumeFromPause();
                Require(runtime.State == RuntimeState.Ready, "未恢復 Ready");
                using InspectionOutput output = Execute(runtime, published!, okPath, "RESUMED");
                Require(output.Record.Status == InspectionStatus.OK, "繼續後檢測失敗");
            });
            Check("安全性存放區：稽核雜湊鏈完整性、僅附加權限、遷移與長期增長", () => SecurityScaleVerification.Run(Path.Combine(root, "security-scale")));
            Check("本機帳號、角色、鎖定、逾時、稽核與復原",           () => Require(SecurityVerification.Run() == 0, "安全驗證失敗"));
            Check("離線 P-256 簽章授權、篡改、期限、裝置綁定及功能權限", () => Require(LicenseVerification.Run()  == 0, "授權驗證失敗"));

            if(failed == 0)
            {
                Check($"離線端到端循環 {cycles:N0} 次（64×64 PNG、2 工具、檔案原圖、無疊圖）", () =>
                {
                    double[]         stats        = new double[cycles];
                    ResultRepository benchmarkDb  = new(Path.Combine(root, "benchmark-results"));
                    Runtime          benchmark    = new(benchmarkDb);
                    using Process    process      = Process.GetCurrentProcess();
                    TimeSpan         startCpu     = process.TotalProcessorTime;
                    long             startPrivate = process.PrivateMemorySize64, startRss = process.WorkingSet64;
                    int              g0           = GC.CollectionCount(0),       g1       = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                    Stopwatch        stopwatch    = Stopwatch.StartNew();
                    HashSet<Guid>    identities   = new();

                    for(int i = 0; i < cycles; i++)
                    {
                        bool                   expectedNg = (i & 1) != 0;
                        Stopwatch              sw         = Stopwatch.StartNew();
                        using InspectionOutput output     = benchmark.InspectAsync(published!, expectedNg ? ngPath : okPath, $"BENCH-{i:D6}", "BENCH", TimeSpan.FromSeconds(30), CancellationToken.None, persist: true, render: false).GetAwaiter().GetResult();
                        stats[i] = sw.Elapsed.TotalMilliseconds;
                        Require(output.Record.Status == (expectedNg ? InspectionStatus.NG : InspectionStatus.OK) && output.Record.Serial == $"BENCH-{i:D6}" && identities.Add(output.Record.RequestId), $"循環 {i} 判定或工件識別錯誤");

                        if((i + 1) % 1000 == 0)
                        {
                            process.Refresh();
                            report.WriteLine($"BENCH progress={i + 1}; RSS={process.WorkingSet64}; private={process.PrivateMemorySize64}");
                        }
                    }
                    stopwatch.Stop();
                    process.Refresh();
                    ResultRepository.Aggregate total = benchmarkDb.Count(new ResultRepository.Filter(Lot: "BENCH"));
                    Require(total.Total == cycles && total.OK == (cycles + 1L) / 2 && total.NG == cycles / 2, "持久化紀錄筆數或判定錯誤");
                    Require(AppLog.WriteFailures == 0,                                                        "Log 寫入失敗");
                    Array.Sort(stats);
                    double Percentile(double q) => stats[Math.Max(0, (int)Math.Ceiling(q * stats.Length)                                                                                                                                                                                                                                                                                                                                                                                             - 1)];
                    report.WriteLine(FormattableString.Invariant($"BENCH total_s={stopwatch.Elapsed.TotalSeconds:F3}; mean_ms={stats.Average():F3}; p95_ms={Percentile(.95):F3}; p99_ms={Percentile(.99):F3}; max_ms={stats[^1]:F3}; CPU_s={(process.TotalProcessorTime - startCpu).TotalSeconds:F3}; start_RSS={startRss}; end_RSS={process.WorkingSet64}; peak_RSS={process.PeakWorkingSet64}; start_private={startPrivate}; end_private={process.PrivateMemorySize64}; GC0={GC.CollectionCount(0) - g0}; GC1={GC.CollectionCount(1) - g1}; GC2={GC.CollectionCount(2) - g2}; mismatched=0; persisted={cycles}"));
                });
            }
            else
            {
                report.WriteLine("NOT RUN benchmark: 功能驗收失敗");
            }
            report.WriteLine("NOT RUN 實體相機、PLC/MES、乾淨 Windows 安裝、10 分鐘新手驗收");
            watchdog.Interrupt();
            report.WriteLine($"TOTAL PASS={passed}; FAIL={failed}");
            return failed == 0 ? 0 : 1;
        }

        internal static int RunOcr(string reportPath, string trainedDataPath, string expectedSha256, string licenseDeclaration)
        {
            string fullReport = Path.GetFullPath(reportPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullReport)!);
            string root = Path.Combine(Path.GetDirectoryName(fullReport)!, "ocr-run-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using StreamWriter report = new(fullReport, false, new UTF8Encoding(false)) { AutoFlush = true };
            int                passed = 0, failed = 0;

            void Check(string name, Action action)
            {
                try
                {
                    action();
                    report.WriteLine("PASS " + name);
                    passed++;
                }
                catch(Exception ex)
                {
                    report.WriteLine("FAIL " + name + ": " + ex);
                    failed++;
                }
            }

            report.WriteLine($"Explicit OCR verification; {DateTimeOffset.UtcNow:O}; {Environment.Version}; fixture SHA-256={expectedSha256}");
            report.WriteLine("Fixture rights declaration: " + licenseDeclaration);
            report.WriteLine("Test root: "                  + root);
            Check("OCR/OCV 實際辨識、信心與座標、版本鎖定及缺資源拒絕", () => IndustrialTextPipelineVerification.RunOcr(root, trainedDataPath, expectedSha256));
            Check("自含 OCR 語言資料配方套件、真實重檢及完整性",      () => RecipePackageVerification.RunOcr(trainedDataPath, expectedSha256, licenseDeclaration));
            Check("完整資料根 OCR 資源、鎖定引用、ZIP 還原及損壞拒絕", () => DataRootBackupVerification.RunOcr(root, trainedDataPath, expectedSha256));
            report.WriteLine($"TOTAL PASS={passed}; FAIL={failed}");
            return failed == 0 ? 0 : 1;
        }

        private static InspectionTool Tool(string name, ToolKind kind) => new(Guid.NewGuid(), name, kind, true, null, 40, 4, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);

        private static InspectionOutput Execute(Runtime runtime, PublishedRecipe recipe, string path, string serial) => runtime.InspectAsync(recipe, path, serial, "TEST", TimeSpan.FromSeconds(10), CancellationToken.None).GetAwaiter().GetResult();

        private static void MakeImage(string path, bool defect)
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

        private static void WritePgm(string path, int width, int height, byte[] pixels)
        {
            Require(pixels.Length == width * height, "測試影像尺寸錯誤");
            using FileStream stream = File.Create(path);
            stream.Write(Encoding.ASCII.GetBytes($"P5\n{width} {height}\n255\n"));
            stream.Write(pixels);
        }

        private static async Task VerifyNativeLoopbackAsync(string root, Runtime runtime, ResultRepository results, PublishedRecipe recipe, string okPath, string ngPath)
        {
            string                        journal = Path.Combine(root, "native-tcp-requests");
            InspectionProtocolRequest     good    = InspectionProtocolRequest.Inspect(Guid.NewGuid(), "TCP-OK", "TCP-NATIVE", recipe.Recipe.Id, recipe.Recipe.Version, Path.GetFileName(okPath));
            InspectionProtocolRequest     bad     = InspectionProtocolRequest.Inspect(Guid.NewGuid(), "TCP-NG", "TCP-NATIVE", recipe.Recipe.Id, recipe.Recipe.Version, Path.GetFileName(ngPath));
            InspectionProtocolReply       first;
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));

            await using(LoopbackInspectionServer server = new(root, journal, recipe, runtime, TimeSpan.FromSeconds(10)))
            {
                server.Start();
                LoopbackInspectionClient client = new(server.Port, TimeSpan.FromSeconds(15));
                first = await client.ExchangeAsync(good, deadline.Token).ConfigureAwait(false);
                Require(first is { State: "Done", Result.Status: InspectionStatus.OK },                                                                  "TCP 真實良品結果錯誤");
                Require(await client.ExchangeAsync(good, deadline.Token).ConfigureAwait(false) == first,                                                 "TCP 重複請求未原樣回傳");
                Require(await client.ExchangeAsync(bad,  deadline.Token).ConfigureAwait(false) is { State: "Done", Result.Status: InspectionStatus.NG }, "TCP 真實不良品結果錯誤");
                Require((await client.ExchangeAsync(InspectionProtocolRequest.Ack(good.RequestId), deadline.Token).ConfigureAwait(false)).Acknowledged,  "TCP 結果 ACK 未保存");
            }

            await using(LoopbackInspectionServer server = new(root, journal, recipe, runtime, TimeSpan.FromSeconds(10)))
            {
                server.Start();
                LoopbackInspectionClient client = new(server.Port, TimeSpan.FromSeconds(15));
                Require(await client.ExchangeAsync(good, deadline.Token).ConfigureAwait(false) == first, "重啟後 TCP 未持久化去重");
            }
            Require(results.Count(new ResultRepository.Filter(Lot: "TCP-NATIVE")).Total == 2,                                                                                                                  "重複 Request ID 導致真實 Runtime 多執行");
            Require(first.Result!.RecordId == good.RequestId && results.Query(new ResultRepository.Filter(Lot: "TCP-NATIVE")).Select(x => x.RequestId).ToHashSet().SetEquals([good.RequestId, bad.RequestId]), "TCP Request ID 與實際檢測紀錄識別不一致");
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void ExpectFailure(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                return;
            }
            throw new InvalidOperationException(message);
        }
    }
}
