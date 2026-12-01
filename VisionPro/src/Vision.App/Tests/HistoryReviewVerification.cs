using System.Security.Cryptography;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>Real native Runtime and committed historical records; no hardware or network transmission.</summary>
    internal static class HistoryReviewVerification
    {
        /// <summary>執行歷史重檢及工具、量測異動配對回歸。</summary>
        internal static int Run() => Task.Run(RunAsync).GetAwaiter().GetResult();

        /// <summary>使用原生 Runtime 驗證歷史唯讀重檢及對應的差異文字。</summary>
        private static async Task<int> RunAsync()
        {
            string root = Path.Combine(Path.GetTempPath(), "VisionPro-HistoryReview-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            try
            {
                string recipeRoot  = Path.Combine(root, "Recipes");
                var    recipes     = new RecipeRepository(recipeRoot);
                var    results     = new ResultRepository(Path.Combine(root, "Results"));
                var    mes         = new MesProductionOutbox(root, results);
                var    mesSettings = new MesSettings("history-fixture", "http://127.0.0.1:1/results", 500, 1, 0) { AutoEnqueueEnabled = true };
                mes.SaveSettings(mesSettings);
                var    runtime = new Runtime(results, mes: mes);
                var    service = new HistoryReviewService(results, recipes, runtime);
                var    adapter = new MesAdapter(root, results);
                byte[] golden  = [.. "P5\n4 2\n65535\n"u8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
                byte[] raw     = [.. "P5\n4 2\n65535\n"u8, 4, 0, 4, 1, 4, 2, 4, 3, 0, 0, 0, 0, 0, 0, 0, 0];
                string path    = Path.Combine(root, "fixture.pgm");
                File.WriteAllBytes(path, raw);
                var tool       = new InspectionTool(Guid.NewGuid(), "歷史亮區", ToolKind.Bright, true, new Roi(0, 0, 4, 2), 1025, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
                var definition = new Recipe(Guid.NewGuid(), 1, "歷史產品", "HISTORY", [tool]);
                var v1         = recipes.Publish(definition,                                                    golden);
                var v2         = recipes.Publish(definition with { Tools = [tool with { Threshold = 65535 }] }, golden);
                Check(v1.Recipe.Version == 1 && v2.Recipe.Version == 2 && v1.Hash != v2.Hash, "distinct published versions");
                using var originalOutput = await runtime.InspectAsync(v1, path, "SN-001", "LOT-1", TimeSpan.FromSeconds(10), CancellationToken.None);
                var       original       = originalOutput.Record;
                Check(original.Status == InspectionStatus.NG && original.Frame is { PixelFormat: FramePixelFormat.Mono16 } && original.Tools.Single().Findings.Single().Area == 2 && originalOutput.Overlay is not null, "real original 16-bit production result");
                Check(adapter.Get(original.RequestId) is { Attempts: 0, Acknowledged: false },                                                                                                                           "production MES opt-in active");

                // A newer published version would pass the same input. Historical replay must use v1.
                using(var newer = await runtime.InspectAsync(v2, path, "SN-002", "LOT-1", TimeSpan.FromSeconds(10), CancellationToken.None, render: false))
                    Check(newer.Record.Status == InspectionStatus.OK, "new version deliberately differs");
                var all        = new ResultRepository.Filter(Lot: "LOT-1", CameraId: "offline-file");
                var firstPage  = await service.QueryAsync(all, 1);
                var secondPage = await service.QueryAsync(all, 1, 1);
                Check(firstPage.Records.Count == 1 && firstPage.HasMore && secondPage.Records.Count == 1 && !secondPage.HasMore && firstPage.Records[0].RequestId != secondPage.Records[0].RequestId && (await service.CountAsync(all)).Total == 2, "bounded pages and count");
                var filtered = await service.QueryAsync(all with { RecipeId = v1.Recipe.Id, RecipeVersion = 1, Serial = "SN-001", Status = InspectionStatus.NG, RequestId = original.RequestId });
                Check(filtered.Records.Single().RequestId == original.RequestId, "combined existing repository filters");
                var    details         = await service.LoadAsync(original.RequestId);
                byte[] originalOverlay = results.ReadOverlay(original.RequestId)!;
                Check(details.Record.RequestId == original.RequestId && details.Recipe.Hash == v1.Hash && details.Recipe.Recipe.Version == 1 && details.Recipe.Recipe.Tools.Single().Threshold == 1025 && details.Recipe.Recipe.Tools.Single().Region == tool.Region && details.GoldenBytes!.SequenceEqual(golden) && details.SourceBytes!.SequenceEqual(raw) && details.OverlayBytes!.SequenceEqual(originalOverlay) && details.CanReplay, "historical raw/overlay/golden/ROI/exact version");

                // Neither modified original input files nor caller-owned review arrays may affect replay.
                File.Delete(path);
                details.SourceBytes![^1]         ^= 0xff;
                details.Recipe.GoldenSample![^1] ^= 0xff;
                details.Recipe.Recipe.Tools[0]   =  tool with { Threshold = 65535 };
                int outboxCount = adapter.List().Count;

                using(var replay = await service.ReplayAsync(original.RequestId, TimeSpan.FromSeconds(10), actor: "reviewer"))
                {
                    var record = replay.Output.Record;
                    Check(!replay.IsProduction                                                        && replay.OriginalRequestId == original.RequestId && record.RequestId != original.RequestId && record.TriggerId != original.TriggerId && record.Frame is { PixelFormat: FramePixelFormat.Mono16 } frame && frame.RequestId == record.RequestId && frame.TriggerId == record.TriggerId && frame.FrameId != original.Frame!.FrameId && frame.Stride == 8 && frame.Width == 4 && frame.Height == 2 && record.CameraId == "history-replay" && record.SourceHash == original.SourceHash && record.RecipeHash == v1.Hash && record.RecipeVersion == 1 && record.Status == InspectionStatus.NG && record.Tools.Single().Findings.Single().Area == 2 && replay.Output.Overlay is not null && record.Actor == "reviewer", "historical native replay and independent identity");
                    Check(replay.Comparison.Contains(tool.Id.ToString("N"), StringComparison.Ordinal) && replay.Comparison.Contains("NG → NG", StringComparison.Ordinal),                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                              "native replay comparison uses immutable Tool ID");
                    var    measured    = new ImageMeasurement("長度", 1.25, "mm") { LowerLimit = 1, UpperLimit = 2, Nominal = 1.5, Result = InspectionStatus.OK };
                    var    oldTool     = original.Tools[0] with { Measurements = [measured] };
                    var    changedTool = oldTool with { Name = "更名工具", Status = InspectionStatus.NG, Measurements = [measured with { Value = 2.25, UpperLimit = 2.1, Result = InspectionStatus.NG }] };
                    string comparison  = HistoryReviewService.Compare(original with { Tools = [oldTool] }, record with { Tools = [changedTool] });
                    Check(comparison.Contains("有異動", StringComparison.Ordinal) && comparison.Contains("長度 (mm)", StringComparison.Ordinal) && comparison.Contains("值 1.25", StringComparison.Ordinal) && comparison.Contains("值 2.25", StringComparison.Ordinal) && comparison.Contains("上限 2.1", StringComparison.Ordinal), "status value and acceptance differences preserve units");
                    string duplicate = HistoryReviewService.Compare(original with { Tools = [oldTool with { Measurements = [measured, measured] }] }, record with { Tools = [changedTool] });
                    Check(duplicate.Contains("缺少或重複，無法唯一配對", StringComparison.Ordinal), "duplicate measurement names are never paired by row");
                    string unitChanged = HistoryReviewService.Compare(original with { Tools = [oldTool] }, record with { Tools = [changedTool with { Measurements = [measured with { Unit = "px" }] }] });
                    Check(unitChanged.Contains("長度 (mm)", StringComparison.Ordinal)                          && unitChanged.Contains("長度 (px)", StringComparison.Ordinal) && unitChanged.Contains("無紀錄", StringComparison.Ordinal), "different units remain separate measurements");
                    Check(results.Query(new ResultRepository.Filter(RequestId: record.RequestId)).Count == 0 && adapter.Get(record.RequestId) is null,                                                                              "replay never committed or enqueued MES");
                }
                Check(results.Count(all).Total == 2 && adapter.List().Count == outboxCount && results.ReadSource(original.RequestId)!.SequenceEqual(raw) && results.ReadOverlay(original.RequestId)!.SequenceEqual(originalOverlay) && results.Query(new ResultRepository.Filter(RequestId: original.RequestId)).Single().Frame == original.Frame, "original record/raw/overlay and counters unchanged");
                var mutable = (byte[])raw.Clone();
                var source  = new HistoryReplayImageSource(original, mutable);
                mutable[^1] = 255;
                var request = new ImageRequest(Guid.NewGuid(), Guid.NewGuid());

                using(var frame = await source.AcquireAsync(request, CancellationToken.None))
                    Check(frame.CopyEncodedBytes().SequenceEqual(raw) && frame.Metadata.PixelFormat == FramePixelFormat.Mono16 && frame.Metadata.Stride == frame.Image.Stride, "immutable encoded memory source");
                await ThrowsAsync<InvalidOperationException>(() => source.AcquireAsync(request, CancellationToken.None));
                Throws<InvalidDataException>(() => new HistoryReplayImageSource(original, mutable));

                using(var canceled = new CancellationTokenSource())
                {
                    canceled.Cancel();
                    await ThrowsAsync<OperationCanceledException>(() => service.QueryAsync(all, token: canceled.Token));
                    await ThrowsAsync<OperationCanceledException>(() => service.CountAsync(all, canceled.Token));
                    await ThrowsAsync<OperationCanceledException>(() => service.LoadAsync(original.RequestId, canceled.Token));
                    await ThrowsAsync<OperationCanceledException>(() => service.ReplayAsync(original.RequestId, TimeSpan.FromSeconds(2), canceled.Token));
                }
                runtime.PauseAtBoundary();

                try
                {
                    await ThrowsAsync<InvalidOperationException>(() => service.ReplayAsync(original.RequestId, TimeSpan.FromSeconds(2)));
                }
                finally
                {
                    runtime.ResumeFromPause();
                }
                await ThrowsAsync<FileNotFoundException>(() => service.LoadAsync(Guid.NewGuid()));

                // Valid internally checksummed replacement under the original version is still forbidden:
                // the historical record pins the exact recipe hash, not only ID/version.
                string v1Path = Path.Combine(recipeRoot, "published", v1.Recipe.Id.ToString("N"), "00000001.xml");
                byte[] v1File = File.ReadAllBytes(v1Path);

                try
                {
                    WriteHistoricalRecipe(v1Path, definition with { Tools = [tool with { Threshold = 65535 }] }, golden);
                    await ThrowsAsync<InvalidDataException>(() => service.LoadAsync(original.RequestId));
                    await ThrowsAsync<InvalidDataException>(() => service.ReplayAsync(original.RequestId, TimeSpan.FromSeconds(2)));
                }
                finally
                {
                    File.WriteAllBytes(v1Path, v1File);
                }

                // Historical version with expired embedded intrinsics, as if published in the past.
                var    now           = DateTimeOffset.UtcNow;
                var    model         = new CalibrationModel(4, 2, 3, 3, 1, [100, 0, 2, 0, 100, 1, 0, 0, 1], new double[5], 0, new double[5]);
                var    samples       = Enumerable.Range(0, 5).Select(i => new CalibrationSample($"sample-{i}.png", Convert.ToHexString(SHA256.HashData([(byte)i])), 0)).ToArray();
                var    calibration   = new CalibrationVersion(Guid.NewGuid(), 1, "expired", "fixture", now.AddDays(-3), now.AddDays(-1), model, samples);
                var    expiredRecipe = new Recipe(Guid.NewGuid(), 1, "Expired", "EXP", [tool with { Threshold = 128 }]) { Calibration = calibration };
                string expiredPath   = Path.Combine(recipeRoot, "published", expiredRecipe.Id.ToString("N"), "00000001.xml");
                Directory.CreateDirectory(Path.GetDirectoryName(expiredPath)!);
                string         expiredHash    = WriteHistoricalRecipe(expiredPath, expiredRecipe, null);
                byte[]         eight          = [.. "P5\n4 2\n255\n"u8, 0, 0, 0, 0, 0, 0, 0, 0];
                Guid           expiredId      = Guid.NewGuid(), expiredTrigger = Guid.NewGuid();
                DateTimeOffset historicalTime = now.AddDays(-2);
                var            expiredRecord  = new InspectionRecord(expiredId, "EXP-001", "LOT-OLD", historicalTime, expiredRecipe.Id, 1, expiredHash, "archived.pgm", ResultFileCodec.Hash(eight), InspectionStatus.OK, 1, "historical", []) { CameraId = "offline-file", TriggerId = expiredTrigger, Frame = new FrameMetadata("offline-file", Guid.NewGuid(), expiredTrigger, expiredId, historicalTime, FramePixelFormat.Mono8, 4, 2, 4) };
                results.Insert(expiredRecord, eight, null);
                HistoryReviewDetails expired = await service.LoadAsync(expiredId);
                Check(!expired.CanReplay && expired.ReplayBlockedReason!.Contains("過期", StringComparison.Ordinal) && expired.Recipe.Recipe.Calibration!.ExpiresUtc == calibration.ExpiresUtc && expired.SourceBytes!.SequenceEqual(eight), "expired calibration visible but replay blocked");
                await ThrowsAsync<InvalidOperationException>(() => service.ReplayAsync(expiredId, TimeSpan.FromSeconds(2)));

                // A failed original without captured bytes is reviewable, but cannot replay.
                Guid             emptyId = Guid.NewGuid();
                InspectionRecord empty   = new(emptyId, "EMPTY", "LOT-OLD", now, v1.Recipe.Id, 1, v1.Hash, "missing", "", InspectionStatus.ERROR, 1, "no image", []) { CameraId = "offline-file", TriggerId = Guid.NewGuid() };
                results.Insert(empty, null, null);
                HistoryReviewDetails missing = await service.LoadAsync(emptyId);
                Check(!missing.CanReplay && missing.SourceBytes is null, "missing original source blocks replay");
                await ThrowsAsync<InvalidOperationException>(() => service.ReplayAsync(emptyId, TimeSpan.FromSeconds(2)));
                Console.WriteLine("PASS HistoryReviewVerification: bounded query/count, exact published hash, immutable raw/Golden/ROI/overlay, native 16-bit replay, independent IDs, no result/MES commit, cancellation, expired calibration, missing source");
                return 0;
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private static string WriteHistoricalRecipe(string path, Recipe recipe, byte[]? golden)
        {
            XElement payload = RecipeXml.CreatePayload(recipe, golden);
            string   hash    = Convert.ToHexString(SHA256.HashData(RecipeXml.Serialize(payload)));
            File.WriteAllBytes(path, RecipeXml.Serialize(new XElement("RecipeEnvelope", new XAttribute("sha256", hash), payload)));
            return hash;
        }

        private static void Check(bool condition, string name)
        {
            if(!condition)
            {
                throw new InvalidOperationException("History review verification: " + name);
            }
        }

        private static void Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
            }
            catch(T)
            {
                return;
            }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
        {
            try
            {
                await action();
            }
            catch(T)
            {
                return;
            }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }
    }
}
