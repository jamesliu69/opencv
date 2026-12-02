using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.Xml;

namespace VisionPro
{
    internal static class StorageVerification
    {
        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or XmlException or ArgumentException)
            {
                return;
            }
            throw new InvalidOperationException(message);
        }

        /// <summary>驗證正式結果交易、重建、CSV 投影、保留、備份與損壞拒絕。</summary>
        internal static void Run(string testRoot)
        {
            string root       = Path.Combine(testRoot, "storage-verification-" + Guid.NewGuid().ToString("N"));
            var    repository = new ResultRepository(root);
            byte[] raw;

            using(var bitmap = new Bitmap(3, 2, PixelFormat.Format24bppRgb))
                using(var stream = new MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Png);
                    raw = stream.ToArray();
                }

            var tool = new ToolResult(Guid.NewGuid(), "工具, \"中文\"", InspectionStatus.NG, 1.25, "第一行\r\n第二行", [new Finding(1, 2, 3, 4, 12)])
            {
                Measurements = [new ImageMeasurement("平均值", -1.25, "DN")], Codes =
                [
                    new CodeObservation("QR\u0001\r\n\"中文", [new CodeCorner(0.25f, 1.5f)]),
                    new CodeObservation(null,               []),
                ],
            };
            DateTimeOffset date  = new(2026, 1, 2, 0, 30, 0, TimeSpan.FromHours(8));
            var            first = new InspectionRecord(Guid.NewGuid(), "=工件,\"甲\"\r\n乙", "批次", date, Guid.NewGuid(), 1, "recipe-hash", "original.png", ResultFileCodec.Hash(raw), InspectionStatus.NG, 1.25, "結果\r\n第二行", [tool]) { Actor = "工程師", CameraId = "offline-file" };
            first = ForRequest(first, first.RequestId, date);
            var second = ForRequest(first, Guid.NewGuid(), date.AddDays(1)) with { Serial = "OK-2", Status = InspectionStatus.OK, Tools = [] };
            repository.Insert(first,  raw, raw);
            repository.Insert(second, raw, null);
            var reopened = new ResultRepository(root);
            reopened.CheckHealth();
            var restored = reopened.Query(new ResultRepository.Filter(RequestId: first.RequestId)).Single();
            Require(restored.Serial == first.Serial                          && restored.Timestamp.EqualsExact(first.Timestamp)                                                   && restored.Detail == first.Detail && restored.Actor == first.Actor && restored.Frame == first.Frame && restored.TriggerId == first.TriggerId && restored.Tools.Single().Codes![0].Text == tool.Codes![0].Text && restored.Tools.Single().Codes![1].Text is null && restored.Tools.Single().Measurements!.Single().Value == -1.25, "XML 往返遺失文字、時區或工具結果");
            Require(reopened.ReadSource(first.RequestId)!.SequenceEqual(raw) && reopened.ReadOverlay(first.RequestId)!.SequenceEqual(raw)                                         && reopened.ReadOverlay(second.RequestId) is null,                                                                                                                                                                                                                                                                                 "影像往返失敗");
            Require(reopened.Query(1).Single().RequestId == second.RequestId && reopened.Query(new ResultRepository.Filter(), 1, offset: 1).Single().RequestId == first.RequestId && reopened.Count(new ResultRepository.Filter(FromInclusive: date, ToExclusive: date.AddDays(1))).NG == 1 && reopened.Count(new ResultRepository.Filter(CameraId: "offline-file")).Total == 2 && reopened.Count(new ResultRepository.Filter(Serial: "missing")).Yield is null,                                                     "篩選、排序或分頁不正確");
            Reject(() => reopened.Insert(first with { Timestamp = date.AddDays(3) },                            raw, null), "跨日重複 RequestId 未拒絕");
            Reject(() => reopened.Insert(ForRequest(first, Guid.NewGuid(), date) with { SourceHash = "wrong" }, raw, null), "來源雜湊不符未拒絕");
            InspectionRecord invalid = ForRequest(first, Guid.NewGuid(), date);
            Reject(() => reopened.Insert(invalid with { Frame = invalid.Frame! with { RequestId = Guid.NewGuid() } }, raw, null), "Frame RequestId 錯配未拒絕");
            Reject(() => reopened.Insert(invalid with { Frame = null },                                               raw, null), "缺少 Frame 的完成紀錄未拒絕");
            Require(!Directory.EnumerateDirectories(Path.Combine(root, "_pending")).Any(), "無效 metadata 留下 pending");
            Require(reopened.Count(new ResultRepository.Filter()).Total == 2,              "重複或無效提交造成多計數");
            string firstDay       = Path.Combine(root, "2026", "01", "01");
            string firstDirectory = Directory.EnumerateDirectories(Path.Combine(firstDay, "NG")).Single();
            string firstRelative  = Path.GetRelativePath(root, firstDirectory).Replace('\\', '/');
            string dayCsv         = Path.Combine(firstDay, "Inspection.csv");
            Require(File.ReadAllText(dayCsv).Contains("'=工件", StringComparison.Ordinal),                                          "CSV 公式防護未生效");
            Require(File.ReadAllText(Path.Combine(firstDay, "Measurements.csv")).Contains("\"-1.25\"", StringComparison.Ordinal), "負值量測被轉換成文字");
            string export = root + "-export.csv";
            reopened.ExportCsv(export, new ResultRepository.Filter(RequestId: first.RequestId));
            Require(File.ReadAllText(export).Contains("DN", StringComparison.Ordinal) && !File.ReadAllText(export).Contains(second.Serial, StringComparison.Ordinal), "CSV 匯出篩選或量測缺少");

            // 模擬原子目錄已提交，但日 CSV 只寫入部分資料即中斷。
            string committedPending = Path.Combine(root, "_pending", first.RequestId.ToString("N"));
            Directory.CreateDirectory(committedPending);
            File.WriteAllText(Path.Combine(committedPending, "Journal.txt"), firstRelative);
            File.AppendAllText(dayCsv, "\"partial");
            reopened = new ResultRepository(root);
            reopened.CheckHealth();
            Require(reopened.Count(new ResultRepository.Filter()).Total == 2 && !File.ReadAllText(dayCsv).Contains("partial", StringComparison.Ordinal), "已提交交易復原未修復 CSV 或重複計數");
            Require(Directory.EnumerateDirectories(Path.Combine(root, "_recovery")).Any(),                                                               "復原記錄未保留");

            // 模擬日誌已落盤但索引寫到一半；提交尚未發生，必須保留暫存並撤銷索引。
            InspectionRecord interrupted   = ForRequest(first, Guid.NewGuid(), date);
            string           interruptedId = interrupted.RequestId.ToString("N");
            string           pending       = Path.Combine(root, "_pending", interruptedId);
            Directory.CreateDirectory(Path.Combine(pending,     "Payload"));
            string interruptedRelative = "2026/01/01/NG/" + date.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) + "-" + interruptedId;
            File.WriteAllText(Path.Combine(pending, "Journal.txt"),             interruptedRelative);
            File.WriteAllText(Path.Combine(pending, "Payload", "evidence.txt"), "保留");
            string index = Path.Combine(root,       "_index",  interruptedId[..2], interruptedId + ".txt");
            Directory.CreateDirectory(Path.GetDirectoryName(index)!);
            File.WriteAllText(index, interruptedRelative[..10]);
            reopened = new ResultRepository(root);
            Require(!File.Exists(index) && reopened.Query(new ResultRepository.Filter(RequestId: interrupted.RequestId)).Count == 0 && Directory.EnumerateFiles(Path.Combine(root, "_recovery"), "evidence.txt", SearchOption.AllDirectories).Any(), "未提交交易未隔離或索引未撤銷");
            reopened.Insert(interrupted, raw, null);

            if(OperatingSystem.IsWindows())
            {
                VerifyWindowsFileLocks(root, first, raw);
            }

            // 不同 repository 實例的平行寫入共享檔案鎖。
            ResultRepository another = new(root);

            Parallel.For(0, 12, i =>
            {
                InspectionRecord item = ForRequest(second, Guid.NewGuid(), second.Timestamp) with { Serial = $"parallel-{i}" };
                (i % 2 == 0 ? reopened : another).Insert(item, raw, null);
            });
            reopened.CheckHealth();
            Require(reopened.Count(new ResultRepository.Filter()).Total == 15, "多執行緒寫入發生遺失或重複");
            string backup = root + "-backup.zip";
            reopened.Backup(backup, () => true);
            string destination = root + "-restored";
            ResultRepository.Restore(backup, destination, () => true);
            ResultRepository copy = new(destination);
            copy.CheckHealth();
            Require(copy.Count(new ResultRepository.Filter()).Total == 15 && copy.ReadSource(first.RequestId)!.SequenceEqual(raw) && copy.Query(new ResultRepository.Filter(RequestId: first.RequestId)).Single().Frame == first.Frame && copy.ReadOverlay(first.RequestId)!.SequenceEqual(raw), "ZIP 還原遺失資料");
            Reject(() => reopened.Backup(backup, () => true),                       "備份不應覆寫既有檔案");
            Reject(() => ResultRepository.Restore(backup, destination, () => true), "還原不應覆寫既有資料目錄");
            string damagedImage = Path.Combine(firstDirectory, "Source.png");
            File.AppendAllText(damagedImage, "tampered");
            Reject(() => reopened.ReadSource(first.RequestId), "影像 SHA-256 損壞未偵測");
            Reject(reopened.CheckHealth,                       "健康檢查未偵測影像損壞");
            File.WriteAllBytes(damagedImage, raw);
            reopened.CheckHealth();
            File.AppendAllText(dayCsv, "\"partial");
            Reject(reopened.CheckHealth, "無提交日誌的 CSV 尾端損壞未偵測");
            VerifyRetention(root, first, second, raw, date);
            Console.WriteLine("PASS file storage: XML/CSV/UTC partition/dedup/recovery/concurrency/backup/integrity");
        }

        /// <summary>保留政策：依 OK/NG 天數整日清除、永久保留、中斷復原、清除後健康與備份仍一致。</summary>
        private static void VerifyRetention(string root, InspectionRecord first, InspectionRecord second, byte[] raw, DateTimeOffset date)
        {
            string           retentionRoot = root + "-retention";
            ResultRepository repository    = new(retentionRoot);

            // day-10：OK + NG；day-3：OK + NG；今天：OK + NG（今天永不清除）。
            DateTimeOffset   today    = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
            InspectionRecord old      = ForRequest(first,  Guid.NewGuid(), today.AddDays(-10)) with { Status = InspectionStatus.OK, Tools = [] };
            InspectionRecord oldNg    = ForRequest(first,  Guid.NewGuid(), today.AddDays(-10)) with { Status = InspectionStatus.NG, Tools = [] };
            InspectionRecord recent   = ForRequest(second, Guid.NewGuid(), today.AddDays(-3)) with { Status = InspectionStatus.OK };
            InspectionRecord recentNg = ForRequest(first,  Guid.NewGuid(), today.AddDays(-3)) with { Status = InspectionStatus.NG, Tools = [] };
            InspectionRecord todayOk  = ForRequest(second, Guid.NewGuid(), today.AddHours(-1)) with { Status = InspectionStatus.OK };

            foreach(InspectionRecord record in new[] { old, oldNg, recent, recentNg, todayOk })
            {
                repository.Insert(record, raw, null);
            }
            Require(repository.Count(new ResultRepository.Filter()).Total == 5, "保留測試前置資料不正確");

            // 政策：OK 7 天、NG 5 天 → 只清除 day-10 的 OK 與 NG；day-3 兩者保留。
            RetentionPolicy                   policy  = new(7, 5);
            ResultRepository.RetentionPreview preview = repository.PreviewRetention(policy, today);
            Require(preview.OkRecords == 1 && preview.NgRecords == 1 && preview.ProtectedCount == 3 && repository.Count(new ResultRepository.Filter()).Total == 5, "預覽改變資料或清除範圍不符");
             Reject(() => repository.ApplyRetention(preview, () => false, true, (_, _, _) => { }, today),  "未授權清除成功");
             Reject(() => repository.ApplyRetention(preview, () => true, false, (_, _, _) => { }, today), "未確認清除成功");
            ResultRepository.RetentionPreview guarded = repository.PreviewRetention(new RetentionPolicy(7, 5, [old.RequestId]), today);
            Require(guarded.OkRecords == 0 && guarded.NgRecords == 1 && guarded.Items.Single(x => x.RequestId == old.RequestId).Reason.Contains("指定保護"), "指定保護仍可清除");
            string lockedFile = Path.Combine(retentionRoot, preview.Items.Single(x => x.RequestId == old.RequestId).RelativePath, "Source.png");

            if(OperatingSystem.IsWindows())
            {
                using FileStream                  hold   = new(lockedFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                ResultRepository.RetentionPreview locked = repository.PreviewRetention(policy, today);
                Require(locked.OkRecords == 0 && locked.NgRecords == 0 && locked.Items.Any(x => x.Reason.Contains("鎖定")), "正在使用的資料仍可清除");
                 Reject(() => repository.ApplyRetention(preview, () => true, true, (_, _, _) => { }, today), "預覽後資料鎖定仍可清除");
            }
            ResultRepository.PurgeReport report = repository.ApplyRetention(preview, () => true, true, (_, _, _) => { }, today);
            Require(report.OkRecords == 1 && report.NgRecords == 1 && report.Bytes > 0, "清除報告計數或位元組不正確");
            repository.CheckHealth();
            Require(repository.Count(new ResultRepository.Filter()).Total                         == 3 && repository.Count(new ResultRepository.Filter(Status: InspectionStatus.OK)).Total              == 2 && repository.Count(new ResultRepository.Filter(Status: InspectionStatus.NG)).Total == 1, "保留政策清除範圍不正確");
            Require(repository.Query(new ResultRepository.Filter(RequestId: old.RequestId)).Count == 0 && repository.Query(new ResultRepository.Filter(RequestId: recent.RequestId)).Single().RequestId == recent.RequestId,                                                                           "清除後已刪紀錄仍可查詢或未刪紀錄遺失");
            string oldDay = Path.Combine(retentionRoot, today.AddDays(-10).UtcDateTime.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture));
            Require(!Directory.EnumerateDirectories(Path.Combine(oldDay, "OK")).Any() && !Directory.EnumerateDirectories(Path.Combine(oldDay, "NG")).Any(), "清除後日狀態目錄結構不正確");
            Reject(() => repository.Insert(old, raw, null),                    "清除後 RequestId 可重複提交");
             Reject(() => repository.ApplyRetention(preview, () => true, true, (_, _, _) => { }, today), "過期預覽可重複清除");

            // 永久保留：0 天不清除任何資料。
             Require(repository.ApplyRetention(repository.PreviewRetention(new RetentionPolicy(0, 0), today), () => true, true, (_, _, _) => { }, today) is { OkRecords: 0, NgRecords: 0 }, "永久保留仍清除資料");
            Require(repository.Count(new ResultRepository.Filter()).Total == 3,                                                                                   "永久保留改變資料");

            // 中斷復原：模擬逐筆原子搬移已提交，永久 tombstone 尚未建立。
            ResultRepository reopened        = new(retentionRoot);
            string           dayDirectory    = Path.Combine(retentionRoot, today.AddDays(-3).UtcDateTime.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture));
            string           statusDirectory = Path.Combine(dayDirectory,  "OK");
            string           holding         = Path.Combine(retentionRoot, "_recovery", "Purged-" + recent.RequestId.ToString("N"));
            Directory.Move(Directory.EnumerateDirectories(statusDirectory).Single(), holding);
            reopened = new ResultRepository(retentionRoot);
            reopened.CheckHealth();
            Require(!Directory.Exists(holding) && reopened.Count(new ResultRepository.Filter()).Total == 2 && Directory.Exists(Path.Combine(dayDirectory, "NG")), "清除中斷後未完成 tombstone／CSV 重建，或誤刪其他狀態");
            Reject(() => reopened.Insert(recent, raw, null), "清除復原後 RequestId 可重複提交");

            // 清除後備份/還原仍然有效。
            string backup = retentionRoot + "-backup.zip";
            reopened.Backup(backup, () => true);
            string destination = retentionRoot + "-restored";
            ResultRepository.Restore(backup, destination, () => true);
            ResultRepository copy = new(destination);
            copy.CheckHealth();
            Require(copy.Count(new ResultRepository.Filter()).Total == 2, "清除後備份還原資料不一致");
            Reject(() => copy.Insert(old,    raw, null), "備份還原遺失永久 tombstone");
            Reject(() => copy.Insert(recent, raw, null), "備份還原遺失復原 tombstone");

            // 已建立 tombstone、清除部分檔案且日投影重建中斷時，重新啟動必須可重入。
            string interruptedPath    = Directory.EnumerateDirectories(Path.Combine(dayDirectory, "NG")).Single();
            string interruptedHolding = Path.Combine(retentionRoot, "_recovery", "Purged-"                                                               + recentNg.RequestId.ToString("N"));
            string indexPath          = Path.Combine(retentionRoot, "_index",    recentNg.RequestId.ToString("N")[..2], recentNg.RequestId.ToString("N") + ".txt");
            string oldIndex           = File.ReadAllText(indexPath);
            Directory.Move(interruptedPath, interruptedHolding);
            File.WriteAllText(indexPath, "PURGED/1\n" + oldIndex);
            File.Delete(Path.Combine(interruptedHolding,             "Source.png"));
            string incompleteProjection = Path.Combine(dayDirectory, "Inspection.csv." + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(incompleteProjection, "partial");
            reopened = new ResultRepository(retentionRoot);
            reopened.CheckHealth();
            Require(reopened.Count(new ResultRepository.Filter()).Total == 1 && !Directory.Exists(interruptedHolding) && !File.Exists(incompleteProjection), "tombstone／部分刪除／CSV 暫存復原失敗");
            Reject(() => reopened.Insert(recentNg, raw, null), "部分清除復原後 RequestId 可重複提交");

            // 異常狀態及明確保護的過期工件永不進入清除。
            string           guardedRoot  = root + "-retention-guarded";
            ResultRepository guardedRepo  = new(guardedRoot);
            InspectionRecord protectedOld = ForRequest(old, Guid.NewGuid(), today.AddDays(-20));
            InspectionRecord errorOld     = ForRequest(oldNg, Guid.NewGuid(), today.AddDays(-20)) with { Status = InspectionStatus.ERROR };
            InspectionRecord removable    = ForRequest(old, Guid.NewGuid(), today.AddDays(-20));

            foreach(InspectionRecord record in new[] { protectedOld, errorOld, removable })
            {
                guardedRepo.Insert(record, raw, null);
            }
            RetentionPolicy                   guardedPolicy  = new(1, 1, [protectedOld.RequestId]);
            ResultRepository.RetentionPreview guardedPreview = guardedRepo.PreviewRetention(guardedPolicy, today);
            Require(guardedPreview.OkRecords == 1 && guardedPreview.ProtectedCount == 2 && guardedPreview.Items.Single(x => x.RequestId == errorOld.RequestId).Reason.Contains("異常"), "異常結果未保護");
            string outside = root + "-retention-outside";
            Directory.CreateDirectory(outside);
            string sentinel = Path.Combine(outside, "sentinel.txt");
            File.WriteAllText(sentinel, "must survive");
            string junction = Path.Combine(guardedRoot, "2019");

            if(OperatingSystem.IsWindows())
            {
                using Process process = Process.Start(new ProcessStartInfo { FileName = "cmd.exe", Arguments = $"/d /c mklink /J \"{junction}\" \"{outside}\"", UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("無法建立測試 junction。");
                process.WaitForExit();
                Require(process.ExitCode == 0, "建立測試 junction 失敗");
            }
            else
            {
                Directory.CreateSymbolicLink(junction, outside);
            }

            try
            {
                ResultRepository.RetentionPreview withLink = guardedRepo.PreviewRetention(guardedPolicy, today);
                Require(withLink.Items.Any(x => x.RelativePath == "2019" && !x.Eligible && x.Reason.Contains("不安全")), "未識別重新解析點");
                 guardedRepo.ApplyRetention(withLink, () => true, true, (_, _, _) => { }, today);
                Require(File.ReadAllText(sentinel) == "must survive" && Directory.Exists(junction), "清除追蹤 junction 或刪除外部資料");
            }
            finally
            {
                Directory.Delete(junction);
            }
            guardedRepo.CheckHealth();
            Require(guardedRepo.Count(new ResultRepository.Filter()).Total == 2 && guardedRepo.Query(new ResultRepository.Filter(RequestId: protectedOld.RequestId)).Count == 1 && guardedRepo.Query(new ResultRepository.Filter(RequestId: errorOld.RequestId)).Count == 1, "已保護或異常資料遭清除");

            // 政策存取往返。
            RetentionPolicyStore store = new(retentionRoot + "-config");
            Require(store.Load() == new RetentionPolicy(0, 0), "未設定時整筆結果必須永久保留");
            RetentionPolicy saved = new(30, 365, [todayOk.RequestId]);
            store.Save(saved);
            Require(new RetentionPolicyStore(retentionRoot + "-config").Load() == saved, "政策存取往返失敗");
             Reject(() => store.ApplyConfirmed(reopened, reopened.PreviewRetention(policy, today), () => true, true, (_, _, _) => { }, today), "舊政策預覽可執行清除");
            store.Save(new RetentionPolicy(0, 0), saved);
            Require(File.Exists(retentionRoot + "-config\\Retention.xml.bak"), "保留政策缺少原版本備份");
            Reject(() => store.Save(policy, saved),      "過期政策設定覆蓋新設定");
            Reject(() => new RetentionPolicy(-1, 10),    "負數保留天數未拒絕");
            Reject(() => new RetentionPolicy(0,  36501), "超限保留天數未拒絕");
            File.WriteAllText(retentionRoot + "-config\\Retention.xml", "<RetentionPolicy version=\"1\"><OkDays>abc</OkDays><NgDays>5</NgDays></RetentionPolicy>");
            Reject(() => new RetentionPolicyStore(retentionRoot + "-config").Load(), "損壞政策檔未拒絕");
            Console.WriteLine("PASS retention: day purge/keep-forever/interrupted recovery/health/backup/policy store");
        }

        internal static void VerifyRetentionUi(string testRoot)
        {
            string                root   = Path.Combine(testRoot, "retention-ui-" + Guid.NewGuid().ToString("N"));
            ResultRepository      repo   = new(Path.Combine(root, "results"));
            RetentionPolicyStore  store  = new(Path.Combine(root, "config"));
            using RetentionDialog dialog = new(repo, store, () => true);
            dialog.CreateControl();
            dialog.PerformLayout();
            Control Find(string name) => dialog.Controls.Find(name, true).Single();
            CheckBox ok = (CheckBox)Find("_okEnabled");
            CheckBox ng = (CheckBox)Find("_ngEnabled");
            Require(!ok.Checked && !ng.Checked && !Find("_purge").Enabled && Find("_previewButton").Enabled && !Find("_save").Enabled, "未設定的 UI 不應啟用清除");
            ok.Checked = true;
            Require(Find("_okDays").Enabled && !Find("_ngDays").Enabled && Find("_save").Enabled && !Find("_previewButton").Enabled && !Find("_purge").Enabled, "未儲存政策不應可預覽或清除");
            using Bitmap bitmap = new(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(bitmap, dialog.ClientRectangle);
            Require(repo.Count(new ResultRepository.Filter()).Total == 0 && store.Load() == new RetentionPolicy(0, 0), "僅開啟或修改視窗即變更正式政策");
            Reject(() => new RetentionDialog(repo, store, () => false), "未授權可開啟清除視窗");
            Console.WriteLine("PASS retention UI: STA initialization, default disabled, dirty policy gates, unauthorized rejection");
        }

        private static InspectionRecord ForRequest(InspectionRecord record, Guid request, DateTimeOffset timestamp)
        {
            Guid trigger = Guid.NewGuid();
            return record with { RequestId = request, Timestamp = timestamp, TriggerId = trigger, Frame = new FrameMetadata(record.CameraId!, Guid.NewGuid(), trigger, request, timestamp, FramePixelFormat.Bgr24, 3, 2, 9) };
        }

        private static bool IsWindowsLockFailure(Exception error) => error is IOException or UnauthorizedAccessException && error.HResult is unchecked((int)0x80070005) or unchecked((int)0x80070020) or unchecked((int)0x80070021);

        private static void VerifyWindowsFileLocks(string root, InspectionRecord template, byte[] raw)
        {
            // 真實 Windows handle，不允許 FILE_SHARE_DELETE，確保目錄搬移確實受阻。
            string probe       = root + "-rename-probe";
            string source      = Path.Combine(probe, "Payload");
            string destination = Path.Combine(probe, "Committed");
            Directory.CreateDirectory(source);
            string file = Path.Combine(source, "Source.png");
            File.WriteAllBytes(file, raw);

            using(FileStream held = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                bool blocked = false;

                try
                {
                    Directory.Move(source, destination);
                }
                catch(Exception error) when(IsWindowsLockFailure(error))
                {
                    blocked = true;
                }
                Require(blocked && Directory.Exists(source) && !Directory.Exists(destination), "Windows 實際檔案鎖未阻止目錄搬移");

                Task release = Task.Run(() =>
                {
                    Thread.Sleep(300);
                    held.Dispose();
                });

                try
                {
                    ResultRepository.MoveDirectoryAtomic(source, destination);
                }
                finally
                {
                    release.GetAwaiter().GetResult();
                }
            }
            Require(!Directory.Exists(source) && File.ReadAllBytes(Path.Combine(destination, "Source.png")).SequenceEqual(raw), "暫時鎖定解除後未完成原子搬移");

            // 永久鎖定模擬真正的未提交交易：重試耗盡必須拋出，保留暫存證據，
            // 解除鎖定後再復原並重送同 RequestId，驗證索引與 CSV 不會重複。
            string recoveryRoot = root + "-locked-recovery";
            _ = new ResultRepository(recoveryRoot);
            InspectionRecord record  = ForRequest(template, Guid.NewGuid(), template.Timestamp);
            string           id      = record.RequestId.ToString("N");
            string           pending = Path.Combine(recoveryRoot, "_pending", id);
            string           payload = Path.Combine(pending,      "Payload");
            Directory.CreateDirectory(payload);
            string evidence = Path.Combine(payload, "Source.png");
            File.WriteAllBytes(evidence, raw);
            string relative = record.Timestamp.ToUniversalTime().ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) + "/" + record.Status + "/" + record.Timestamp.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) + "-" + id;
            File.WriteAllText(Path.Combine(pending,   "Journal.txt"), relative);
            string index = Path.Combine(recoveryRoot, "_index", id[..2], id + ".txt");
            Directory.CreateDirectory(Path.GetDirectoryName(index)!);
            File.WriteAllText(index, relative);

            using(FileStream held = new(evidence, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                bool      rejected = false;
                Stopwatch timer    = Stopwatch.StartNew();

                try
                {
                    _ = new ResultRepository(recoveryRoot);
                }
                catch(Exception error) when(IsWindowsLockFailure(error))
                {
                    rejected = true;
                }
                Require(rejected              && timer.Elapsed >= TimeSpan.FromSeconds(2)          && timer.Elapsed < TimeSpan.FromSeconds(10),                                       "永久鎖定未於有限重試後回報原始錯誤");
                Require(File.Exists(evidence) && File.Exists(Path.Combine(pending, "Journal.txt")) && !Directory.Exists(Path.Combine(recoveryRoot, relative)) && !File.Exists(index), "永久鎖定破壞未提交資料、日誌或索引");
            }
            ResultRepository recovered = new(recoveryRoot);
            Require(recovered.Count(new ResultRepository.Filter()).Total == 0 && !Directory.Exists(pending) && Directory.EnumerateFiles(Path.Combine(recoveryRoot, "_recovery"), "Source.png", SearchOption.AllDirectories).Any(path => File.ReadAllBytes(path).SequenceEqual(raw)), "鎖定解除後未能隔離未提交資料");
            recovered.Insert(record, raw, null);
            Reject(() => recovered.Insert(record, raw, null), "鎖定復原後重複 RequestId 未拒絕");
            recovered.CheckHealth();
            Require(recovered.Count(new ResultRepository.Filter()).Total == 1, "鎖定復原後重複或遺失紀錄");
        }
    }
}
