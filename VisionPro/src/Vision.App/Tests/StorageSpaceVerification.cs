namespace VisionPro
{
    /// <summary>以注入的剩餘空間讀數驗證容量不足時不取像、不回報 OK，且警示只在等級變化時發出。</summary>
    internal static class StorageSpaceVerification
    {
        internal static void Run(string root) => Task.Run(() => RunAsync(root)).GetAwaiter().GetResult();

        private static async Task RunAsync(string root)
        {
            string work   = Path.Combine(root, "storage-space-" + Guid.NewGuid().ToString("N"));
            string frames = Path.Combine(work, "frames");
            Directory.CreateDirectory(frames);
            string good   = Path.Combine(frames, "01-good.pgm");
            string defect = Path.Combine(frames, "02-defect.ppm");
            File.WriteAllBytes(good,   [.. "P5\n4 2\n255\n"u8, 0, 0, 0, 0, 0, 0, 0, 0]);
            File.WriteAllBytes(defect, [.. "P6\n2 2\n255\n"u8, 255, 255, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
            var          tool       = new InspectionTool(Guid.NewGuid(), "亮區", ToolKind.Bright, true, null, 128, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var          recipes    = new RecipeRepository(Path.Combine(work, "recipes"));
            var          recipe     = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "Space", "S", [tool]), null);
            var          repository = new ResultRepository(Path.Combine(work, "results"));
            const long   plenty     = 1L << 40, warning = 2L << 30;
            long?        free       = plenty;
            Func<long?>? reading    = null;
            var          runtime    = new Runtime(repository, freeBytes: () => reading is null ? free : reading());
            var          records    = new List<InspectionRecord>();

            async Task<(InspectionRecord Record, bool HasOverlay)> Execute(string file, string label, bool render = false)
            {
                using var output = await runtime.InspectAsync(recipe, new FileImageSource(file, label), label, label, "SPACE", TimeSpan.FromSeconds(10), CancellationToken.None, render: render, requestId: Guid.NewGuid(), triggerId: Guid.NewGuid());
                var       record = output.Record;
                var       stored = repository.Query(new ResultRepository.Filter(RequestId: record.RequestId)).Single();
                Require(stored.Status == record.Status && stored.Detail == record.Detail && runtime.State == RuntimeState.Ready, label + ": persisted record or runtime state mismatch (" + record.Status + ")");
                records.Add(record);
                return (record, output.Overlay is not null);
            }

            var healthy = await Execute(good, "healthy");
            Require(healthy.Record.Status == InspectionStatus.OK && runtime.SpaceAlarmCount == 0, "容量充足時應正常檢測且不發警示。");
            free = 0;
            var blocked = await Execute(good, "blocked", render: true);
            Require(blocked.Record.Status == InspectionStatus.ERROR && blocked.Record.Detail.Contains("磁碟空間不足", StringComparison.Ordinal) && blocked.Record.Frame is null && blocked.Record.SourceHash == "" && !blocked.HasOverlay && blocked.Record.Tools.All(t => t.Status == InspectionStatus.NOT_INSPECTED && t.Detail == "未執行。") && repository.ReadSource(blocked.Record.RequestId) is null && repository.ReadOverlay(blocked.Record.RequestId) is null, "容量不足時不得取像或執行工具，應保存無影像的 ERROR 紀錄。");
            var blockedAgain = await Execute(good, "blocked-again");
            Require(blockedAgain.Record.Status == InspectionStatus.ERROR && runtime.SpaceAlarmCount == 1, "連續容量不足的請求都應為 ERROR，且警示只發一次。");
            free = warning;
            var warned = await Execute(good, "warned");
            Require(warned.Record.Status == InspectionStatus.OK && runtime.SpaceAlarmCount == 2, "預警等級應照常檢測，並在等級變化時警示。");
            free = plenty;
            var recovered = await Execute(good, "recovered");
            Require(recovered.Record.Status == InspectionStatus.OK && runtime.SpaceAlarmCount == 3, "容量恢復應記錄一次恢復。");

            // 第一讀充足、第二讀不足：模擬執行期間容量跌破門檻，已完成的 OK 判定不得回報。
            int calls = 0;
            reading = () => ++calls % 2 == 1 ? plenty : 0;
            var raced = await Execute(good, "raced", render: true);
            Require(raced.Record.Status == InspectionStatus.ERROR && raced.Record.Detail.Contains("不採計 OK 判定", StringComparison.Ordinal) && !raced.HasOverlay && raced.Record.SourceHash != "" && repository.ReadSource(raced.Record.RequestId) is not null && repository.ReadOverlay(raced.Record.RequestId) is null && runtime.SpaceAlarmCount == 4, "執行期間容量不足時 OK 應改記 ERROR，保留原圖但不保存疊圖。");
            var keptNg = await Execute(defect, "kept-ng");
            Require(keptNg.Record.Status == InspectionStatus.NG && runtime.SpaceAlarmCount == 6, "NG 不是成功判定，容量不足時應維持 NG。");
            reading = null;
            free    = null;
            var unknown = await Execute(good, "unknown");
            Require(unknown.Record.Status == InspectionStatus.OK && runtime.SpaceAlarmCount == 7, "讀不到容量時不得阻擋檢測。");
            repository.CheckHealth();
            Require(repository.Count(new ResultRepository.Filter()).Total == records.Count, "容量驗證的紀錄筆數不一致。");
            Console.WriteLine($"PASS StorageSpaceVerification: {records.Count} records, alarms={runtime.SpaceAlarmCount}");
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException("Storage space verification: " + message);
            }
        }
    }
}
