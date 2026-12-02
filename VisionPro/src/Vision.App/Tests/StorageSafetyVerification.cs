using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Text;

namespace VisionPro
{
    /// <summary>驗證結果備份不會追蹤外部重新解析路徑。</summary>
    internal static class StorageSafetyVerification
    {
        /// <summary>確認指定作業拒絕執行，否則以原因使驗證失敗。</summary>
        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                return;
            }
            throw new InvalidOperationException(message);
        }

        /// <summary>檢查條件不成立時以指定原因中止驗證。</summary>
        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        /// <summary>在隔離 Results 建立外部 junction，確認備份拒絕且誘餌檔未變更。</summary>
        /// <summary>執行 Results junction、封存標記、ZIP 邊界、稽核及 Application Log 安全回歸。</summary>
        internal static void Run(string testRoot)
        {
            VerifyResultsJunction(testRoot);
            VerifyUnknownResultsItems(testRoot);
            VerifySealedDay(testRoot);
            VerifyResultRestoreLimits(testRoot);
            VerifyPurgeRevalidationAndAudit(testRoot);
            VerifyLogSummary(testRoot);
        }

        /// <summary>檢查 Results junction 備份拒絕及外部誘餌完整性。</summary>
        private static void VerifyResultsJunction(string testRoot)
        {
            if(!OperatingSystem.IsWindows())
            {
                Console.WriteLine("NOT_RUN: Results junction verification requires Windows.");
                return;
            }

            string fixture = Path.Combine(testRoot, "storage-safety-" + Guid.NewGuid().ToString("N"));
            string results = Path.Combine(fixture, "Results");
            string outside = Path.Combine(fixture, "outside");
            string link    = Path.Combine(results, "2030");
            string bait    = Path.Combine(outside, "decoy.bin");
            string backup  = Path.Combine(fixture, "results.zip");
            byte[] bytes   = [0x56, 0x50, 0x2D, 0x53, 0x41, 0x46, 0x45];
            Directory.CreateDirectory(outside);
            File.WriteAllBytes(bait, bytes);
            _ = new ResultRepository(results);

            if(!RunCommand($"/d /c mklink /J \"{link}\" \"{outside}\""))
            {
                Console.WriteLine("NOT_RUN: cmd /c mklink /J could not create the Results fixture.");
                return;
            }

            try
            {
                bool rejected = false;

                try
                {
                    new ResultRepository(results).Backup(backup, () => true);
                }
                catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
                {
                    rejected = true;
                }

                Require(rejected, "Results junction 指向外部資料仍允許備份。");
                Require(!File.Exists(backup), "拒絕外部 junction 後仍發布 ZIP。");
                Require(File.ReadAllBytes(bait).SequenceEqual(bytes), "備份改寫了外部誘餌位元組。");
            }
            finally
            {
                _ = RunCommand($"/d /c rmdir \"{link}\"");
            }
        }

        /// <summary>確認 Results 根目錄的未知檔案不會被靜默封存。</summary>
        private static void VerifyUnknownResultsItems(string testRoot)
        {
            string fixture = Path.Combine(testRoot, "storage-safety-unknown-" + Guid.NewGuid().ToString("N"));
            string results = Path.Combine(fixture, "Results");
            string backup  = Path.Combine(fixture, "results.zip");
            _ = new ResultRepository(results);
            File.WriteAllText(Path.Combine(results, "unexpected.txt"), "not part of Results/2");
            bool rejected = false;

            try
            {
                new ResultRepository(results).Backup(backup, () => true);
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                rejected = true;
            }
            Require(rejected && !File.Exists(backup), "Results 未識別檔案被靜默納入 ZIP。");
        }

        /// <summary>測試新封存標記、舊版 ZIP 相容及標記缺檔時的 fail-closed 行為。</summary>
        private static void VerifySealedDay(string testRoot)
        {
            string             fixture = Path.Combine(testRoot, "storage-safety-sealed-" + Guid.NewGuid().ToString("N"));
            string             root    = Path.Combine(fixture, "data");
            string             results = Path.Combine(root, "Results");
            DateTimeOffset     now     = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
            FixtureClock       clock   = new(now);
            ResultRepository   repository = new(results);
            ArtifactRetentionPolicyStore store = new(root, clock);
            byte[]             raw     = MakeImage();
            InspectionRecord   original = MakeRecord(Guid.NewGuid(), now.AddDays(-10), InspectionStatus.OK, raw, "sealed-old");
            repository.Insert(original, raw, null);
            store.Save(new ArtifactRetentionPolicy(1, 1, 1, 1), store.Load(), () => true, () => true, (_, _, _) => { });
            var preview = repository.PreviewArtifacts(store, () => true, () => true);
            var archived = repository.ApplyArtifacts(store, preview, () => true, () => true, true, (_, _, _) => { });
            string day = Path.Combine(results, original.Timestamp.ToUniversalTime().ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture));
            string marker = Path.Combine(day, "DaySeal.txt");
            string inspectionZip = Path.Combine(day, "Inspection.csv.retained.zip");
            string measurementZip = Path.Combine(day, "Measurements.csv.retained.zip");
            Require(archived.Completed && File.ReadAllText(marker) == "VisionPro.Results.DaySeal/1\n" && File.Exists(inspectionZip) && File.Exists(measurementZip), "封存未原子建立日標記或雙 CSV ZIP。");
            repository.CheckHealth();

            File.Delete(marker);
            InspectionRecord legacyInsert = MakeRecord(Guid.NewGuid(), now.AddDays(-10), InspectionStatus.OK, raw, "legacy-sealed");
            Reject(() => new ResultRepository(results).Insert(legacyInsert, raw, null), "修正前已有雙 ZIP 的封存日未被視為 sealed。");
            Require(File.Exists(inspectionZip) && File.Exists(measurementZip), "舊版封存檢查改動留存 ZIP。");

            byte[] measurementBytes = RetainedArtifact.ReadBytes(Path.Combine(day, "Measurements.csv"));
            byte[] measurementZipBytes = File.ReadAllBytes(measurementZip);
            File.Delete(Path.Combine(day, "Measurements.csv"));
            File.Delete(measurementZip);
            Reject(repository.CheckHealth, "舊版逐筆 ZIP 存在但日 CSV 與其 ZIP 同時缺失仍通過健康檢查。");
            File.WriteAllBytes(Path.Combine(day, "Measurements.csv"), measurementBytes);
            File.WriteAllBytes(measurementZip, measurementZipBytes);

            File.WriteAllText(marker, "VisionPro.Results.DaySeal/1\n");
            File.Delete(inspectionZip);
            File.Delete(measurementZip);
            InspectionRecord rejectedInsert = MakeRecord(Guid.NewGuid(), now.AddDays(-10), InspectionStatus.OK, raw, "sealed-missing-zips");
            Reject(() => new ResultRepository(results).Insert(rejectedInsert, raw, null), "標記存在但兩個日 CSV ZIP 遺失時仍允許回填。");
            Require(!File.Exists(Path.Combine(day, "Inspection.csv")) && File.ReadAllBytes(Path.Combine(day, "Measurements.csv")).SequenceEqual(measurementBytes), "被拒絕的回填改寫或建立了日 CSV。");
            Reject(repository.CheckHealth, "標記存在但必要 ZIP 遺失仍通過健康檢查。");
        }

        /// <summary>驗證 Result ZIP 的總量、磁碟餘裕、串流越界及目的地保護。</summary>
        private static void VerifyResultRestoreLimits(string testRoot)
        {
            string fixture = Path.Combine(testRoot, "storage-safety-restore-" + Guid.NewGuid().ToString("N"));
            string results = Path.Combine(fixture, "Results");
            string archive = Path.Combine(fixture, "results.zip");
            var repository = new ResultRepository(results);
            repository.Backup(archive, () => true);
            string overLimit = Path.Combine(fixture, "over-limit");
            Reject(() => ResultRepository.Restore(archive, overLimit, () => true, maximumBytes: 1, freeBytes: _ => long.MaxValue), "Result ZIP 總量上限未生效。");
            Require(!Directory.Exists(overLimit), "超過總量上限仍發布還原目錄。");
            string lowSpace = Path.Combine(fixture, "low-space");
            Reject(() => ResultRepository.Restore(archive, lowSpace, () => true, freeBytes: _ => 0), "模擬磁碟空間不足仍開始還原。");
            Require(!Directory.Exists(lowSpace), "磁碟空間不足仍發布還原目錄。");

            string malformed = Path.Combine(fixture, "declared-short.zip");
            File.Copy(archive, malformed);
            PatchCentralDirectoryLength(malformed, "Layout.txt", 1);
            string rejectedRestore = Path.Combine(fixture, "declared-short-restore");
            Reject(() => ResultRepository.Restore(malformed, rejectedRestore, () => true, maximumBytes: 1024, freeBytes: _ => long.MaxValue), "ZIP 實際解壓超過宣告單檔長度仍發布。");
            Require(!Directory.Exists(rejectedRestore) && !Directory.EnumerateDirectories(fixture, "declared-short-restore.*.tmp").Any(), "越界解壓後未清理暫存或發布目錄。");

            Reject(() => repository.Backup(Path.Combine(fixture, "unauthorized.zip"), () => false), "未授權 Results 備份仍成功。");
            Reject(() => ResultRepository.Restore(archive, Path.Combine(fixture, "unauthorized"), () => false), "未授權 Results 還原仍成功。");
            string outside = Path.Combine(fixture, "restore-outside");
            string junction = Path.Combine(fixture, "restore-junction");
            Directory.CreateDirectory(outside);

            if(RunCommand($"/d /c mklink /J \"{junction}\" \"{outside}\""))
            {
                try
                {
                    string linkDestination = Path.Combine(junction, "restored");
                    Reject(() => ResultRepository.Restore(archive, linkDestination, () => true), "Results 還原目的地祖先為 junction 仍被接受。");
                    Require(!Directory.Exists(linkDestination) && !Directory.EnumerateFileSystemEntries(outside).Any(), "junction 還原拒絕前建立了任何目的地內容。");
                }
                finally
                {
                    _ = RunCommand($"/d /c rmdir \"{junction}\"");
                }
            }
            else
            {
                Console.WriteLine("NOT_RUN: Restore destination junction fixture could not be created.");
            }

            Reject(() => new StorageMaintenanceSettings(5120, 1024, false, @"C:\VP~1\Backup", 24, 15), "儲存維護設定接受含短檔名的目的地。");
        }

        /// <summary>修改測試 ZIP 的中央目錄長度，模擬宣告短於實際解壓內容。</summary>
        private static void PatchCentralDirectoryLength(string archive, string entryName, uint declaredLength)
        {
            byte[] bytes = File.ReadAllBytes(archive);
            byte[] signature = [0x50, 0x4b, 0x01, 0x02];

            for(int offset = 0; offset <= bytes.Length - 46; offset++)
            {
                if(!bytes.AsSpan(offset, 4).SequenceEqual(signature))
                {
                    continue;
                }
                int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 28, 2));
                int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 30, 2));
                int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 32, 2));

                if(offset + 46 + nameLength + extraLength + commentLength > bytes.Length)
                {
                    continue;
                }
                string name = Encoding.UTF8.GetString(bytes, offset + 46, nameLength);

                if(name == entryName)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 24, 4), declaredLength);
                    File.WriteAllBytes(archive, bytes);
                    return;
                }
                offset += 45 + nameLength + extraLength + commentLength;
            }
            throw new InvalidDataException("測試 ZIP 找不到指定中央目錄項目：" + entryName);
        }

        /// <summary>驗證 purge 套用時重新檢查日期，並稽核部分已刪除數量。</summary>
        private static void VerifyPurgeRevalidationAndAudit(string testRoot)
        {
            string fixture = Path.Combine(testRoot, "storage-safety-purge-" + Guid.NewGuid().ToString("N"));
            string results = Path.Combine(fixture, "Results");
            var repository = new ResultRepository(results);
            byte[] raw = MakeImage();
            DateTimeOffset asOf = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
            InspectionRecord first = MakeRecord(Guid.NewGuid(), asOf.AddDays(-20), InspectionStatus.OK, raw, "purge-first");
            InspectionRecord second = MakeRecord(Guid.NewGuid(), asOf.AddDays(-10), InspectionStatus.OK, raw, "purge-second");
            repository.Insert(first, raw, null);
            repository.Insert(second, raw, null);
            RetentionPolicy policy = new(1, 1);
            ResultRepository.RetentionPreview preview = repository.PreviewRetention(policy, asOf);
            Reject(() => repository.ApplyRetention(preview, () => true, true, (_, _, _) => { }, asOf.AddDays(-1)), "Apply 未偵測 UTC 日期回撥。");
            Guid[] eligible = preview.Items.Where(i => i.Eligible).Select(i => i.RequestId!.Value).ToArray();
            Require(eligible.Length == 2, "purge fixture 未產生兩筆可清除資料。");
            string? summaryTarget = null;
            int     recordRequests = 0;
            var partial = repository.ApplyRetention(preview, () => true, true, (action, target, outcome) =>
            {
                if(action == "RetentionPurgeRecord" && outcome == "Requested" && ++recordRequests == 2)
                {
                    throw new IOException("fixture stops after one committed record");
                }
                if(action == "RetentionPurge" && outcome.StartsWith("Failed", StringComparison.Ordinal))
                {
                    summaryTarget = target;
                }
            }, asOf);
            Require(partial.Failure is not null && partial.OkRecords == 1 && partial.NgRecords == 0 && partial.Bytes > 0, "部分 purge 報告未保留已完成計數。");
            Require(summaryTarget is not null && summaryTarget.Contains("OK=1;NG=0;Bytes=", StringComparison.Ordinal) && !summaryTarget.Contains("confirmed-preview", StringComparison.Ordinal), "失敗稽核未包含部分已刪除數量。");
            Require(repository.Count(new ResultRepository.Filter()).Total == 1, "部分 purge 清除數量與報告不符。");
            repository.CheckHealth();
        }

        /// <summary>確認 Log 清理及工件封存摘要已寫入 Application Log 並含實際計數。</summary>
        private static void VerifyLogSummary(string testRoot)
        {
            if(!AppLog.IsInitialized)
            {
                throw new InvalidOperationException("自我測試 Application Log 尚未初始化。");
            }
            string fixture = Path.Combine(testRoot, "storage-safety-log-summary-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fixture);
            var store = new LogRetentionPolicyStore(fixture);
            store.Save(new LogRetentionPolicy(1, 0, 0, 0, 0, 0), store.Load(), () => true, () => true, (_, _, _) => { });
            DateTimeOffset now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
            var service = new LogRetentionService(store, new FixtureClock(now));
            string appLogs = Path.Combine(fixture, "Logs", "Application");
            Directory.CreateDirectory(appLogs);
            string candidate = Path.Combine(appLogs, "Application-20261120.txt");
            File.WriteAllText(candidate, "old application log");
            File.SetLastWriteTimeUtc(candidate, now.AddDays(-5).UtcDateTime);
            var preview = service.Preview(store.Load(), () => true, () => true);
            var report = service.ApplyConfirmed(preview, () => true, () => true, true, (_, _, _) => { }, () => new Lease(static () => { }));
            Require(report.Completed && report.Deleted.Count == 1 && !File.Exists(candidate), "Log 摘要測試未刪除預期檔案。");

            string logRoot = Path.Combine(Path.GetDirectoryName(testRoot)!, "test-logs", "Logs", "Application");

            using(AppLog.SuspendForBackup())
            {
                string text = string.Join(Environment.NewLine, Directory.EnumerateFiles(logRoot, "Application-*.txt").Select(File.ReadAllText));
                Require(text.Contains("EventId=RETENTION_SUMMARY", StringComparison.Ordinal) && text.Contains("刪除 1 檔", StringComparison.Ordinal) && text.Contains("bytes", StringComparison.Ordinal), "Application Log 缺少 Log 清理摘要或計數。");
                Require(text.Contains("[ArtifactRetention] EventId=RETENTION_SUMMARY", StringComparison.Ordinal), "Application Log 缺少工件封存摘要。");
            }
        }

        /// <summary>建立固定真值的小型 PNG 影像位元組。</summary>
        private static byte[] MakeImage()
        {
            using Bitmap bitmap = new(3, 2, PixelFormat.Format24bppRgb);
            using MemoryStream stream = new();
            bitmap.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }

        /// <summary>建立具一致 Trigger、Frame 及 Request 關聯的結果記錄。</summary>
        private static InspectionRecord MakeRecord(Guid id, DateTimeOffset timestamp, InspectionStatus status, byte[] raw, string serial)
        {
            Guid trigger = Guid.NewGuid();
            return new InspectionRecord(id, serial, "LOT", timestamp, Guid.NewGuid(), 1, "fixture-recipe-hash", "fixture.png", ResultFileCodec.Hash(raw), status, 1, "fixture", [])
            {
                CameraId = "offline-file",
                TriggerId = trigger,
                Frame = new FrameMetadata("offline-file", Guid.NewGuid(), trigger, id, timestamp, FramePixelFormat.Bgr24, 3, 2, 9),
            };
        }

        /// <summary>以隱藏的 cmd 子程序建立或移除 junction，回傳命令是否成功。</summary>
        private static bool RunCommand(string arguments)
        {
            try
            {
                using Process process = Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                }) ?? throw new InvalidOperationException("無法啟動 cmd.exe。");
                process.WaitForExit();
                return process.ExitCode == 0;
            }
            catch(Exception ex) when(ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        /// <summary>測試用可注入 UTC 時鐘，並以 UTC 作為本機日期來源。</summary>
        private sealed class FixtureClock(DateTimeOffset now) : TimeProvider
        {
            public override TimeZoneInfo LocalTimeZone { get => TimeZoneInfo.Utc; }
            public override DateTimeOffset GetUtcNow() => now;
        }

        /// <summary>確保暫停範圍結束時執行一次釋放回呼。</summary>
        private sealed class Lease(Action release) : IDisposable
        {
            private Action? _release = release;
            public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
        }
    }
}
