using static VisionPro.AtomicFileMutation;

namespace VisionPro
{
    internal sealed partial class ResultRepository
    {
        /// <summary>以獨立標記、每日 CSV ZIP 或舊版殘留證據判定日期是否已封存。</summary>
        private static bool DayIsSealed(string day)
        {
            RequireExistingPlainChain(day);

            if(!Directory.Exists(day))
            {
                return false;
            }
            string inspection   = Path.Combine(day, "Inspection.csv");
            string measurements = Path.Combine(day, "Measurements.csv");
            bool   marker         = ExistsPlainFile(Path.Combine(day, DaySealName));
            bool   inspectionZip  = RetainedArtifact.HasArchive(inspection);
            bool   measurementsZip = RetainedArtifact.HasArchive(measurements);

            if(marker && (!inspectionZip || !measurementsZip))
            {
                throw new InvalidDataException("封存日標記存在，但必要的 Inspection.csv 或 Measurements.csv 留存 ZIP 遺失。");
            }
            if(marker && ReadText(Path.Combine(day, DaySealName)) != DaySealContent)
            {
                throw new InvalidDataException("封存日標記格式損壞。");
            }

            if(!marker && (!inspectionZip || !measurementsZip) && (!ExistsPlainFile(inspection) || !ExistsPlainFile(measurements)) && HasRetainedRecordArchive(day))
            {
                throw new InvalidDataException("舊版封存證據存在，但日 CSV 與其留存 ZIP 不完整。");
            }
            return marker || inspectionZip || measurementsZip;
        }

        /// <summary>檢查日目錄現存祖先，容許尚未建立的新 UTC 分區。</summary>
        private static void RequireExistingPlainChain(string path)
        {
            Stack<string> chain = new();

            for(DirectoryInfo? current = new(Path.GetFullPath(path)); current is not null; current = current.Parent)
            {
                chain.Push(current.FullName);
            }

            foreach(string entry in chain)
            {
                if(Directory.Exists(entry))
                {
                    RequirePlain(entry, true);
                }
                else if(File.Exists(entry))
                {
                    throw new InvalidDataException("UTC 日期分區祖先不是目錄：" + entry);
                }
            }
        }

        /// <summary>確認日分區中的每日 CSV 及封存標記為普通檔案。</summary>
        private static bool ExistsPlainFile(string path)
        {
            try
            {
                RequirePlain(path, false);
                return true;
            }
            catch(FileNotFoundException)
            {
                return false;
            }
            catch(DirectoryNotFoundException)
            {
                return false;
            }
        }

        /// <summary>找出沒有日 CSV 封存 ZIP 卻仍保有逐筆留存 ZIP 的舊版封存證據。</summary>
        private static bool HasRetainedRecordArchive(string day)
        {
            foreach(InspectionStatus status in Enum.GetValues<InspectionStatus>())
            {
                string statusDirectory = Path.Combine(day, status.ToString());

                if(!Directory.Exists(statusDirectory))
                {
                    continue;
                }
                RequirePlainChain(statusDirectory);

                foreach(string record in Directory.EnumerateDirectories(statusDirectory))
                {
                    RequirePlainChain(record);

                    foreach(string entry in Directory.EnumerateFileSystemEntries(record))
                    {
                        FileAttributes attributes = File.GetAttributes(entry);

                        if((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) != 0)
                        {
                            throw new InvalidDataException("逐筆封存證據含非普通檔案：" + entry);
                        }

                        if(Path.GetFileName(entry).EndsWith(RetainedArtifact.Suffix, StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        /// <summary>以同目錄暫存、落盤及原子移動建立日期封存標記。</summary>
        private static void EnsureDaySealMarker(string day)
        {
            RequirePlainChain(day);
            string marker = Path.Combine(day, DaySealName);

            if(ExistsPlainFile(marker))
            {
                if(ReadText(marker) != DaySealContent)
                {
                    throw new InvalidDataException("封存日標記格式損壞。");
                }
                return;
            }

            string temporary = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                WriteText(temporary, DaySealContent);

                if(ReadText(temporary) != DaySealContent)
                {
                    throw new InvalidDataException("封存日標記回讀驗證失敗。");
                }
                RetryFileMutation(() => File.Move(temporary, marker, overwrite: false));
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    RetryFileMutation(() => File.Delete(temporary));
                }
            }
        }

        /// <summary>拒絕寫入、回填或清除已封存或封存證據不完整的 UTC 日期。</summary>
        private static void RequireMutableDay(string day)
        {
            if(DayIsSealed(day))
            {
                throw new InvalidOperationException("該 UTC 日 CSV 已封存，禁止補寫或清除已封存的歷史日期。");
            }
        }

        private void RecoverArtifactStages()
        {
            foreach(string stage in Directory.EnumerateDirectories(RecoveryRoot, RetainedArtifact.StagePrefix + "*"))
            {
                _ = FlatFiles(stage);
                WriteText(Path.Combine(stage,                         "Recovery-"         + Guid.NewGuid().ToString("N") + ".txt"), "個別封存交易中斷，暫存證據保留；正式資料不自動清理。");
                MoveDirectoryAtomic(stage, Path.Combine(RecoveryRoot, "ArtifactEvidence-" + Guid.NewGuid().ToString("N")));
            }
        }

        /// <summary>回傳指定結果的原圖與兩份逐筆 CSV 留存狀態。</summary>
        internal RecordArtifactStates? GetArtifactRetentionStates(Guid requestId)
        {
            lock(_gate)
            {
                using(AcquireLock())
                {
                    RequireLayout();
                    string? path = FindLocked(requestId);

                    if(path is null)
                    {
                        return null;
                    }
                    var s        = LoadCommitted(path);
                    var manifest = ReadArtifactHashes(path);
                    return new RecordArtifactStates(s.SourceFile is { } name ? IsHistoricalPruned(path, name) && !RetainedArtifact.Exists(Path.Combine(path, name)) ? RetainedArtifact.State.Pruned : RetainedArtifact.Inspect(Path.Combine(path, name), s.Record.SourceHash).State : null, RetainedArtifact.Inspect(Path.Combine(path, "Inspection.csv"), manifest["Inspection.csv"]).State, RetainedArtifact.Inspect(Path.Combine(path, "Measurements.csv"), manifest["Measurements.csv"]).State);
                }
            }
        }

        private static Dictionary<string, string> ReadArtifactHashes(string path) => ResultFileCodec.ReadXml(Path.Combine(path, "Manifest.xml")).Elements("File").ToDictionary(f => (string)f.Attribute("name")!, f => (string)f.Attribute("sha256")!, StringComparer.Ordinal);

        private RetentionPolicyStore WholeRetentionStore(ArtifactRetentionPolicyStore store)
        {
            if(!string.Equals(_root, Path.Combine(store.DataRoot, "Results"), StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("個別保留設定必須對應同一資料根 Results。");
            }
            return new RetentionPolicyStore(Path.Combine(store.DataRoot, "Config"));
        }

        /// <summary>在鎖定結果與 MES 保護狀態後建立逐檔封存預覽。</summary>
        internal ArtifactRetentionPreview PreviewArtifacts(ArtifactRetentionPolicyStore store, Func<bool> authorized, Func<bool> maintenanceReady, CancellationToken token = default(CancellationToken))
        {
            LogRetentionPolicyStore.Require(authorized, maintenanceReady);
            RetentionPolicyStore    wholeStore = WholeRetentionStore(store);
            ArtifactRetentionPolicy policy     = store.Load();
            RetentionPolicy         whole      = wholeStore.Load();
            DateTimeOffset          now        = store.UtcNow;
            RequirePlainChain(_root);
            RequirePlain(Path.Combine(_root, "Storage.lock"), false);
            using MesAdapter.RetentionProtection mes = MesAdapter.AcquireRetentionProtection(store.DataRoot, token);

            lock(_gate)
            {
                using(AcquireLock())
                {
                    ArtifactRetentionPreview result = PreviewArtifactsLocked(policy, whole, now, mes, token);
                    LogRetentionPolicyStore.Require(authorized, maintenanceReady);

                    if(store.Load() != policy || wholeStore.Load() != whole || store.UtcNow.UtcDateTime.Date != now.UtcDateTime.Date)
                    {
                        throw new InvalidOperationException("保留政策或日期已變更，請重新預覽。");
                    }
                    return result;
                }
            }
        }

        private ArtifactRetentionPreview PreviewArtifactsLocked(ArtifactRetentionPolicy policy, RetentionPolicy whole, DateTimeOffset now, MesAdapter.RetentionProtection mes, CancellationToken token)
        {
            policy.Validate();

            // Reuse the established full-directory, pending/recovery, index, day CSV,
            // protected RequestId and MES admission verification. No purge is called.
            RetentionPreview            verified = PreviewRetentionLocked(new RetentionPolicy(1, 1, whole.ProtectedRequests), now, token, mes, forArchive: true);
            List<ArtifactRetentionItem> items    = new();
            RetentionItem[]             records  = verified.Items.Where(i => i.RequestId is not null && i.Timestamp is not null).ToArray();
            DateTimeOffset              today    = new(now.UtcDateTime.Date, TimeSpan.Zero);

            void Add(string path, Guid? id, InspectionStatus? status, DateTimeOffset timestamp, string? expectedHash, bool eligible, string protection)
            {
                token.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(_root, path).Replace('\\', '/');

                try
                {
                    string name      = Path.GetFileName(path);
                    string directory = Path.GetDirectoryName(path)!;

                    if(id.HasValue && IsHistoricalPruned(directory, name) && !RetainedArtifact.Exists(path))
                    {
                        items.Add(new ArtifactRetentionItem(relative, id, status, timestamp, null, false, "歷史影像已修剪，原始位元組不存在"));
                        return;
                    }
                    RetainedArtifact.Snapshot snapshot = RetainedArtifact.Inspect(path, expectedHash);
                    int                       days     = policy.Days(name, status);
                    DateTimeOffset            cutoff   = new(new DateTime(Math.Max(0, today.Ticks - days * TimeSpan.TicksPerDay), DateTimeKind.Utc));
                    string                    reason   = snapshot.State == RetainedArtifact.State.Retained ? "已封存，原始位元組永久保留" : !eligible ? protection : days == 0 ? "永久保留熱檔" : timestamp >= cutoff ? "未達封存期限" : snapshot.State == RetainedArtifact.State.RetainedWithHotCopy ? "封存與熱檔一致；可確認釋放重複熱檔" : "可封存";
                    bool                      allowed  = reason is "可封存" or "封存與熱檔一致；可確認釋放重複熱檔";
                    items.Add(new ArtifactRetentionItem(relative, id, status, timestamp, snapshot, allowed, reason));
                }
                catch(Exception ex) when(RetentionProblem(ex))
                {
                    items.Add(new ArtifactRetentionItem(relative, id, status, timestamp, null, false, "檔案異常或鎖定：" + ex.Message));
                }
            }

            foreach(RetentionItem item in records)
            {
                token.ThrowIfCancellationRequested();
                string                     path   = ResolveRecord(item.RelativePath, item.RequestId!.Value);
                ResultFileCodec.Stored     s      = LoadCommitted(path);
                Dictionary<string, string> hashes = ReadArtifactHashes(path);

                if(s.SourceFile is { } name)
                {
                    Add(Path.Combine(path, name), item.RequestId, item.Status, item.Timestamp!.Value, hashes[name], item.Eligible, item.Reason);
                }
                Add(Path.Combine(path, "Inspection.csv"),   item.RequestId, item.Status, item.Timestamp!.Value, hashes["Inspection.csv"],   item.Eligible, item.Reason);
                Add(Path.Combine(path, "Measurements.csv"), item.RequestId, item.Status, item.Timestamp!.Value, hashes["Measurements.csv"], item.Eligible, item.Reason);
            }

            foreach(IGrouping<string, RetentionItem> day in records.GroupBy(i => i.RelativePath[..10], StringComparer.Ordinal))
            {
                // A day CSV contains all statuses. Seal it only after every record in the day
                // passed integrity and MES/protected-request checks, including non-OK/NG records.
                string         directory = Path.Combine(_root, Path.Combine(day.Key.Split('/')));
                bool           eligible  = day.All(i => i.Eligible) && !verified.Items.Any(i => (i.RelativePath == day.Key || i.RelativePath.StartsWith(day.Key + "/", StringComparison.Ordinal)) && (i.RequestId is null || i.Timestamp is null));
                DateTimeOffset timestamp = day.Max(i => i.Timestamp!.Value);

                foreach(string name in new[] { "Inspection.csv", "Measurements.csv" })
                {
                    Add(Path.Combine(directory, name), null, null, timestamp, null, eligible, "同日資料未通過完整性、MES 或指定保護檢查");
                }
            }

            foreach(RetentionItem blocked in verified.Items.Where(i => i.Timestamp is null))
            {
                items.Add(new ArtifactRetentionItem(blocked.RelativePath, blocked.RequestId, blocked.Status, default(DateTimeOffset), null, false, blocked.Reason));
            }
            return new ArtifactRetentionPreview(_root, policy, whole, now, items.OrderBy(i => i.RelativePath, StringComparer.Ordinal).ToArray());
        }

        /// <summary>重驗封存預覽、先持久化每日封存標記，再逐檔完成無損封存。</summary>
        internal ArtifactRetentionReport ApplyArtifacts(ArtifactRetentionPolicyStore store, ArtifactRetentionPreview preview, Func<bool> authorized, Func<bool> maintenanceReady, bool confirmed, Action<string, string, string> audit)
        {
            ArgumentNullException.ThrowIfNull(preview);
            ArgumentNullException.ThrowIfNull(audit);

            if(!confirmed)
            {
                throw new UnauthorizedAccessException("封存需使用者明確確認。");
            }
            LogRetentionPolicyStore.Require(authorized, maintenanceReady);
            RetentionPolicyStore wholeStore = WholeRetentionStore(store);
            List<string>         archived   = new();
            string?              failure    = null;
            long                 archivedBytes = 0;
            int                  skipped = 0;

            try
            {
                using IDisposable pin        = LogRetentionFiles.PinDirectory(Path.Combine(store.DataRoot, "Config"));
                using FileStream  policyLock = store.Acquire();
                using FileStream  wholeLock  = wholeStore.Acquire();
                RequirePlainChain(_root);
                RequirePlain(Path.Combine(_root, "Storage.lock"), false);
                using MesAdapter.RetentionProtection mes = MesAdapter.AcquireRetentionProtection(store.DataRoot);

                lock(_gate)
                {
                    using(AcquireLock())
                    {
                        void Require()
                        {
                            LogRetentionPolicyStore.Require(authorized, maintenanceReady);

                            if(preview.Root != _root || preview.AsOf.UtcDateTime.Date != store.UtcNow.UtcDateTime.Date || preview.Policy != store.Load() || preview.WholePolicy != wholeStore.Load())
                            {
                                throw new InvalidOperationException("封存政策、日期或資料根已變更，請重新預覽。");
                            }
                        }

                        Require();
                        ArtifactRetentionPreview current = PreviewArtifactsLocked(preview.Policy, preview.WholePolicy, preview.AsOf, mes, default(CancellationToken));

                        if(!current.Items.SequenceEqual(preview.Items))
                        {
                            throw new InvalidOperationException("封存清單、檔案或 MES 保護狀態已變更，請重新預覽。");
                        }
                        audit("ArtifactRetention", $"Count={current.EligibleCount};UTC={current.AsOf:O}", "Confirmed");
                        skipped = current.Items.Count(i => !i.Eligible);

                        foreach(IGrouping<string, ArtifactRetentionItem> group in current.Items.Where(i => i.RequestId is null && (Path.GetFileName(i.RelativePath) is "Inspection.csv" or "Measurements.csv")).GroupBy(i => Path.GetDirectoryName(i.RelativePath)!.Replace('\\', '/'), StringComparer.Ordinal))
                        {
                            ArtifactRetentionItem[] daily = group.ToArray();

                            if(daily.Length == 2 && daily.All(i => i.Eligible || i.Snapshot?.State is RetainedArtifact.State.Retained or RetainedArtifact.State.RetainedWithHotCopy))
                            {
                                string day = Path.Combine(_root, Path.Combine(group.Key.Split('/')));
                                EnsureDaySealMarker(day);
                            }
                        }

                        // Process record fragments first, daily CSVs last. This never mutates XML,
                        // record manifest, RequestId index or authoritative MES outbox.
                        foreach(ArtifactRetentionItem item in current.Items.Where(i => i.Eligible).OrderByDescending(i => i.RequestId.HasValue))
                        {
                            Require();
                            string                    path     = Path.Combine(_root, Path.Combine(item.RelativePath.Split('/')));
                            RetainedArtifact.Snapshot expected = item.Snapshot!;
                            string                    target   = $"{item.RelativePath};SHA256={expected.Sha256};Bytes={expected.Bytes}";
                            audit("ArtifactRetentionFile", target, "Requested");
                            RetainedArtifact.Archive(path, RecoveryRoot, expected, Require, () => audit("ArtifactRetentionFile", target, "ArchiveVerified"), bytes => Capacity.RequireAvailable(bytes));
                            archived.Add(item.RelativePath);
                            archivedBytes = checked(archivedBytes + expected.Bytes);
                            audit("ArtifactRetentionFile", target, "Retained");
                        }
                        VerifyCommitted();
                    }
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                failure = $"{ex.GetType().Name}: {ex.Message}";
            }

            try
            {
                audit("ArtifactRetention", $"Retained={archived.Count}", failure is null ? "Success" : "Failed: " + failure);
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                failure = (failure is null ? "" : failure + "；") + "正式稽核回報失敗：" + ex.Message;
            }
            try
            {
                AppLog.For("Application", "ArtifactRetention", "RETENTION_SUMMARY").Information("結果工件封存摘要：封存 {Count} 檔、{Bytes} bytes、略過 {Skipped} 檔、失敗 {Failures} 次", archived.Count, archivedBytes, skipped, failure is null ? 0 : 1);
            }
            catch(Exception)
            {
                // 診斷 Log 失敗不得覆蓋已完成或部分完成的封存報告。
            }
            return new ArtifactRetentionReport(archived.AsReadOnly(), failure);
        }

        internal sealed record RecordArtifactStates(RetainedArtifact.State? Source, RetainedArtifact.State InspectionCsv, RetainedArtifact.State MeasurementCsv);

        internal sealed record ArtifactRetentionItem(string RelativePath, Guid? RequestId, InspectionStatus? Status, DateTimeOffset Timestamp, RetainedArtifact.Snapshot? Snapshot, bool Eligible, string Reason);

        internal sealed record ArtifactRetentionPreview(string Root, ArtifactRetentionPolicy Policy, RetentionPolicy WholePolicy, DateTimeOffset AsOf, IReadOnlyList<ArtifactRetentionItem> Items)
        {
            internal int  EligibleCount { get => Items.Count(i => i.Eligible); }
            internal long HotBytes      { get => Items.Where(i => i.Eligible).Sum(i => i.Snapshot!.Bytes); }
        }

        internal sealed record ArtifactRetentionReport(IReadOnlyList<string> Archived, string? Failure)
        {
            internal bool Completed { get => Failure is null; }
        }
    }
}
