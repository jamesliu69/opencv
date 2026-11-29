using System.Globalization;

namespace VisionPro;

internal sealed partial class ResultRepository
{
    internal sealed record RecordArtifactStates(RetainedArtifact.State? Source,
        RetainedArtifact.State InspectionCsv, RetainedArtifact.State MeasurementCsv);

    internal sealed record ArtifactRetentionItem(string RelativePath, Guid? RequestId, InspectionStatus? Status,
        DateTimeOffset Timestamp, RetainedArtifact.Snapshot? Snapshot, bool Eligible, string Reason);

    internal sealed record ArtifactRetentionPreview(string Root, ArtifactRetentionPolicy Policy, RetentionPolicy WholePolicy,
        DateTimeOffset AsOf, IReadOnlyList<ArtifactRetentionItem> Items)
    {
        internal int EligibleCount => Items.Count(i => i.Eligible);
        internal long HotBytes => Items.Where(i => i.Eligible).Sum(i => i.Snapshot!.Bytes);
    }

    internal sealed record ArtifactRetentionReport(IReadOnlyList<string> Archived, string? Failure)
    {
        internal bool Completed => Failure is null;
    }

    private static bool DayIsSealed(string day) =>
        RetainedArtifact.HasArchive(Path.Combine(day, "Inspection.csv")) ||
        RetainedArtifact.HasArchive(Path.Combine(day, "Measurements.csv"));

    private static void RequireMutableDay(string day)
    {
        if (DayIsSealed(day))
            throw new InvalidOperationException("該 UTC 日 CSV 已封存，禁止補寫或清除已封存的歷史日期。");
    }

    private void RecoverArtifactStages()
    {
        foreach (string stage in Directory.EnumerateDirectories(RecoveryRoot, RetainedArtifact.StagePrefix + "*"))
        {
            _ = FlatFiles(stage);
            WriteText(Path.Combine(stage, "Recovery-" + Guid.NewGuid().ToString("N") + ".txt"),
                "個別封存交易中斷，暫存證據保留；正式資料不自動清理。");
            MoveDirectoryAtomic(stage, Path.Combine(RecoveryRoot, "ArtifactEvidence-" + Guid.NewGuid().ToString("N")));
        }
    }

    internal RecordArtifactStates? GetArtifactRetentionStates(Guid requestId)
    {
        lock (_gate)
        using (AcquireLock())
        {
            RequireLayout();
            string? path = FindLocked(requestId);
            if (path is null) return null;
            var s = LoadCommitted(path);
            var manifest = ReadArtifactHashes(path);
            return new(s.SourceFile is { } name
                ? IsHistoricalPruned(path, name) && !RetainedArtifact.Exists(Path.Combine(path, name))
                    ? RetainedArtifact.State.Pruned
                    : RetainedArtifact.Inspect(Path.Combine(path, name), s.Record.SourceHash).State
                : null,
                RetainedArtifact.Inspect(Path.Combine(path, "Inspection.csv"), manifest["Inspection.csv"]).State,
                RetainedArtifact.Inspect(Path.Combine(path, "Measurements.csv"), manifest["Measurements.csv"]).State);
        }
    }

    private static Dictionary<string, string> ReadArtifactHashes(string path) =>
        ResultFileCodec.ReadXml(Path.Combine(path, "Manifest.xml")).Elements("File").ToDictionary(
            f => (string)f.Attribute("name")!, f => (string)f.Attribute("sha256")!, StringComparer.Ordinal);

    private RetentionPolicyStore WholeRetentionStore(ArtifactRetentionPolicyStore store)
    {
        if (!string.Equals(_root, Path.Combine(store.DataRoot, "Results"), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("個別保留設定必須對應同一資料根 Results。");
        return new RetentionPolicyStore(Path.Combine(store.DataRoot, "Config"));
    }

    internal ArtifactRetentionPreview PreviewArtifacts(ArtifactRetentionPolicyStore store, Func<bool> authorized,
        Func<bool> maintenanceReady, CancellationToken token = default)
    {
        LogRetentionPolicyStore.Require(authorized, maintenanceReady);
        var wholeStore = WholeRetentionStore(store);
        var policy = store.Load();
        var whole = wholeStore.Load();
        var now = store.UtcNow;
        RequirePlainChain(_root);
        RequirePlain(Path.Combine(_root, "Storage.lock"), false);
        using var mes = MesAdapter.AcquireRetentionProtection(store.DataRoot, token);
        lock (_gate)
        using (AcquireLock())
        {
            var result = PreviewArtifactsLocked(policy, whole, now, mes, token);
            LogRetentionPolicyStore.Require(authorized, maintenanceReady);
            if (store.Load() != policy || wholeStore.Load() != whole || store.UtcNow.UtcDateTime.Date != now.UtcDateTime.Date)
                throw new InvalidOperationException("保留政策或日期已變更，請重新預覽。");
            return result;
        }
    }

    private ArtifactRetentionPreview PreviewArtifactsLocked(ArtifactRetentionPolicy policy, RetentionPolicy whole,
        DateTimeOffset now, MesAdapter.RetentionProtection mes, CancellationToken token)
    {
        policy.Validate();
        // Reuse the established full-directory, pending/recovery, index, day CSV,
        // protected RequestId and MES admission verification. No purge is called.
        var verified = PreviewRetentionLocked(new RetentionPolicy(1, 1, whole.ProtectedRequests),
            now, token, mes, forArchive: true);
        var items = new List<ArtifactRetentionItem>();
        var records = verified.Items.Where(i => i.RequestId is not null && i.Timestamp is not null).ToArray();
        DateTimeOffset today = new(now.UtcDateTime.Date, TimeSpan.Zero);

        void Add(string path, Guid? id, InspectionStatus? status, DateTimeOffset timestamp,
            string? expectedHash, bool eligible, string protection)
        {
            token.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(_root, path).Replace('\\', '/');
            try
            {
                string name = Path.GetFileName(path);
                string directory = Path.GetDirectoryName(path)!;
                if (id.HasValue && IsHistoricalPruned(directory, name) && !RetainedArtifact.Exists(path))
                {
                    items.Add(new(relative, id, status, timestamp, null, false, "歷史影像已修剪，原始位元組不存在"));
                    return;
                }
                var snapshot = RetainedArtifact.Inspect(path, expectedHash);
                int days = policy.Days(name, status);
                var cutoff = new DateTimeOffset(new DateTime(Math.Max(0, today.Ticks - (long)days * TimeSpan.TicksPerDay),
                    DateTimeKind.Utc));
                string reason = snapshot.State == RetainedArtifact.State.Retained ? "已封存，原始位元組永久保留" :
                    !eligible ? protection :
                    days == 0 ? "永久保留熱檔" :
                    timestamp >= cutoff ? "未達封存期限" :
                    snapshot.State == RetainedArtifact.State.RetainedWithHotCopy ?
                        "封存與熱檔一致；可確認釋放重複熱檔" : "可封存";
                bool allowed = reason is "可封存" or "封存與熱檔一致；可確認釋放重複熱檔";
                items.Add(new(relative, id, status, timestamp, snapshot, allowed, reason));
            }
            catch (Exception ex) when (RetentionProblem(ex))
            {
                items.Add(new(relative, id, status, timestamp, null, false, "檔案異常或鎖定：" + ex.Message));
            }
        }

        foreach (var item in records)
        {
            token.ThrowIfCancellationRequested();
            string path = ResolveRecord(item.RelativePath, item.RequestId!.Value);
            var s = LoadCommitted(path);
            var hashes = ReadArtifactHashes(path);
            if (s.SourceFile is { } name)
                Add(Path.Combine(path, name), item.RequestId, item.Status, item.Timestamp!.Value,
                    hashes[name], item.Eligible, item.Reason);
            Add(Path.Combine(path, "Inspection.csv"), item.RequestId, item.Status, item.Timestamp!.Value,
                hashes["Inspection.csv"], item.Eligible, item.Reason);
            Add(Path.Combine(path, "Measurements.csv"), item.RequestId, item.Status, item.Timestamp!.Value,
                hashes["Measurements.csv"], item.Eligible, item.Reason);
        }
        foreach (var day in records.GroupBy(i => i.RelativePath[..10], StringComparer.Ordinal))
        {
            // A day CSV contains all statuses. Seal it only after every record in the day
            // passed integrity and MES/protected-request checks, including non-OK/NG records.
            string directory = Path.Combine(_root, Path.Combine(day.Key.Split('/')));
            bool eligible = day.All(i => i.Eligible) &&
                !verified.Items.Any(i => (i.RelativePath == day.Key || i.RelativePath.StartsWith(day.Key + "/", StringComparison.Ordinal)) &&
                    (i.RequestId is null || i.Timestamp is null));
            var timestamp = day.Max(i => i.Timestamp!.Value);
            foreach (string name in new[] { "Inspection.csv", "Measurements.csv" })
                Add(Path.Combine(directory, name), null, null, timestamp, null, eligible,
                    "同日資料未通過完整性、MES 或指定保護檢查");
        }
        foreach (var blocked in verified.Items.Where(i => i.Timestamp is null))
            items.Add(new(blocked.RelativePath, blocked.RequestId, blocked.Status, default, null, false, blocked.Reason));
        return new(_root, policy, whole, now, items.OrderBy(i => i.RelativePath, StringComparer.Ordinal).ToArray());
    }

    internal ArtifactRetentionReport ApplyArtifacts(ArtifactRetentionPolicyStore store, ArtifactRetentionPreview preview,
        Func<bool> authorized, Func<bool> maintenanceReady, bool confirmed, Action<string, string, string> audit)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(audit);
        if (!confirmed) throw new UnauthorizedAccessException("封存需使用者明確確認。");
        LogRetentionPolicyStore.Require(authorized, maintenanceReady);
        var wholeStore = WholeRetentionStore(store);
        var archived = new List<string>();
        string? failure = null;
        try
        {
            using var pin = LogRetentionFiles.PinDirectory(Path.Combine(store.DataRoot, "Config"));
            using var policyLock = store.Acquire();
            using var wholeLock = wholeStore.Acquire();
            RequirePlainChain(_root);
            RequirePlain(Path.Combine(_root, "Storage.lock"), false);
            using var mes = MesAdapter.AcquireRetentionProtection(store.DataRoot);
            lock (_gate)
            using (AcquireLock())
            {
                void Require()
                {
                    LogRetentionPolicyStore.Require(authorized, maintenanceReady);
                    if (preview.Root != _root || preview.AsOf.UtcDateTime.Date != store.UtcNow.UtcDateTime.Date ||
                        preview.Policy != store.Load() || preview.WholePolicy != wholeStore.Load())
                        throw new InvalidOperationException("封存政策、日期或資料根已變更，請重新預覽。");
                }

                Require();
                var current = PreviewArtifactsLocked(preview.Policy, preview.WholePolicy, preview.AsOf, mes, default);
                if (!current.Items.SequenceEqual(preview.Items))
                    throw new InvalidOperationException("封存清單、檔案或 MES 保護狀態已變更，請重新預覽。");
                audit("ArtifactRetention", $"Count={current.EligibleCount};UTC={current.AsOf:O}", "Confirmed");
                // Process record fragments first, daily CSVs last. This never mutates XML,
                // record manifest, RequestId index or authoritative MES outbox.
                foreach (var item in current.Items.Where(i => i.Eligible).OrderByDescending(i => i.RequestId.HasValue))
                {
                    Require();
                    string path = Path.Combine(_root, Path.Combine(item.RelativePath.Split('/')));
                    var expected = item.Snapshot!;
                    string target = $"{item.RelativePath};SHA256={expected.Sha256};Bytes={expected.Bytes}";
                    audit("ArtifactRetentionFile", target, "Requested");
                    RetainedArtifact.Archive(path, RecoveryRoot, expected, Require,
                        () => audit("ArtifactRetentionFile", target, "ArchiveVerified"),
                        bytes => Capacity.RequireAvailable(bytes));
                    archived.Add(item.RelativePath);
                    audit("ArtifactRetentionFile", target, "Retained");
                }
                VerifyCommitted();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = $"{ex.GetType().Name}: {ex.Message}";
        }
        try
        {
            audit("ArtifactRetention", $"Retained={archived.Count}", failure is null ? "Success" : "Failed: " + failure);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = (failure is null ? "" : failure + "；") + "正式稽核回報失敗：" + ex.Message;
        }
        return new(archived.AsReadOnly(), failure);
    }
}
