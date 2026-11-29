using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro;

internal sealed record GroupCameraInput(string CameraId, PublishedRecipe Recipe, string FilePath);
internal enum GroupHistoryState { Committed, Pending, Aborted }
internal sealed record GroupHistoryItem(Guid GroupId, GroupHistoryState State, DateTimeOffset ModifiedUtc);
internal sealed record CameraGroupResult(Guid GroupId, string Serial, string Lot, string Actor,
    DateTimeOffset StartedUtc, DateTimeOffset FinishedUtc, InspectionStatus Status,
    InspectionStatus BoundaryStatus, IReadOnlyList<InspectionRecord> Cameras);

/// <summary>Offline workpiece-level inspection with a separate, immutable group archive.
/// Individual cameras reuse production Runtime validation but never enter the production Results/MES store.
/// A group directory is visible as committed only after every expected child and the SHA manifest validate.</summary>
internal sealed class MultiCameraGroupService
{
    private const string Layout = "VisionPro.MultiCameraGroups/1";
    private const string Manifest = "Manifest.xml";
    private const string Children = "CameraResults";
    private readonly string _root;
    private readonly AiModelRepository _models;
    private readonly OcrDataRepository _ocr;
    private readonly Func<StorageMaintenanceSettings> _capacity;
    private readonly Func<string, long?> _freeBytes;
    private string Pending => Path.Combine(_root, "Pending");
    private string Committed => Path.Combine(_root, "Committed");
    private string Aborted => Path.Combine(_root, "Aborted");
    private sealed record Member(string Camera, Guid RequestId, Guid RecipeId, int RecipeVersion,
        string RecipeHash, string Source);
    private sealed record Plan(Guid GroupId, string Serial, string Lot, string Actor,
        DateTimeOffset StartedUtc, Member[] Members);
    private sealed record Evidence(string Relative, long Bytes, string Sha256);
    private sealed record Verified(CameraGroupResult Result, Dictionary<Guid, (string Directory, ResultFileCodec.Stored Stored)> Records);

    internal MultiCameraGroupService(string dataRoot, Func<StorageMaintenanceSettings>? capacity = null,
        Func<string, long?>? freeBytes = null)
    {
        dataRoot = Path.GetFullPath(dataRoot);
        _root = Path.Combine(dataRoot, "MultiCameraGroups");
        _models = new AiModelRepository(Path.Combine(dataRoot, "AI"));
        _ocr = new OcrDataRepository(Path.Combine(dataRoot, "OCR"));
        _capacity = capacity ?? new StorageMaintenanceStore(dataRoot).Load;
        _freeBytes = freeBytes ?? StorageCapacity.ReadFreeBytes;
    }

    private FileStream Acquire()
    {
        Directory.CreateDirectory(_root);
        RequirePlain(_root);
        var guard = new FileStream(Path.Combine(_root, "Group.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        try
        {
            string marker = Path.Combine(_root, "Layout.txt");
            if (!File.Exists(marker))
            {
                if (Directory.EnumerateFileSystemEntries(_root).Any(x => Path.GetFileName(x) != "Group.lock"))
                    throw new InvalidDataException("群組目錄非空且缺少格式識別。");
                Directory.CreateDirectory(Pending);
                Directory.CreateDirectory(Committed);
                Directory.CreateDirectory(Aborted);
                ResultFileCodec.WriteFile(marker, ResultFileCodec.Utf8.GetBytes(Layout));
            }
            RequirePlain(marker);
            if (File.ReadAllText(marker, ResultFileCodec.Utf8) != Layout)
                throw new InvalidDataException("群組資料格式不符。");
            foreach (string dir in new[] { Pending, Committed, Aborted })
            {
                if (!Directory.Exists(dir)) throw new InvalidDataException("群組目錄不完整。");
                RequirePlain(dir);
            }
            return guard;
        }
        catch { guard.Dispose(); throw; }
    }

    private static void RequirePlain(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("群組資料不允許 reparse point：" + path);
    }

    private void RequireCapacity(long additional = 0) =>
        StorageCapacity.Evaluate(_capacity(), _freeBytes(_root)).RequireAvailable(additional);

    internal async Task<CameraGroupResult> InspectAsync(Guid groupId, string serial, string lot, string actor,
        IReadOnlyList<GroupCameraInput> cameras, TimeSpan timeout, Func<bool> authorized,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(authorized);
        if (groupId == Guid.Empty || cameras.Count is < 2 or > 8 ||
            timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(10))
            throw new ArgumentException("群組須含 2–8 台相機、非空 GroupId 及 0–600 秒總時限。");
        CheckText(serial, 200, false);
        CheckText(lot, 200, true);
        CheckText(actor, 128, false);
        if (!authorized()) throw new UnauthorizedAccessException("沒有群組檢測權限。");
        token.ThrowIfCancellationRequested();
        // Deep-copy snapshots before admission; the published payload hash must remain identical.
        var input = cameras.Select(x =>
        {
            if (x is null || string.IsNullOrWhiteSpace(x.CameraId) || x.CameraId.Length > 128 ||
                x.CameraId.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_')))
                throw new ArgumentException("相機識別僅接受 1–128 個 ASCII 英數、點、連字號及底線。");
            RecipeRepository.VerifySnapshot(x.Recipe, true);
            var snapshot = RecipeRepository.CreatePreview(x.Recipe.Recipe, x.Recipe.GoldenSample) with { IsPublished = true };
            if (snapshot.Hash != x.Recipe.Hash) throw new InvalidDataException("群組配方快照已變更。");
            AcquisitionRules.CheckCamera(snapshot.Recipe.Acquisition, x.CameraId);
            ArgumentException.ThrowIfNullOrWhiteSpace(x.FilePath);
            string path = Path.GetFullPath(x.FilePath);
            CheckText(path, 32767, false);
            return new GroupCameraInput(x.CameraId, snapshot, path);
        }).ToArray();
        if (input.Select(x => x.CameraId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != input.Length ||
            input.Select(x => x.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != input.Length)
            throw new ArgumentException("每個相機必須具備唯一識別及獨立來源檔案。");
        // No physical acquisition: each member is a newly constructed single-file offline source.
        return await Task.Run(async () =>
        {
            using var guard = Acquire();
            if (!authorized()) throw new UnauthorizedAccessException("沒有群組檢測權限。");
            token.ThrowIfCancellationRequested();
            string key = groupId.ToString("N");
            string stage = Path.Combine(Pending, key), destination = Path.Combine(Committed, key);
            if (Directory.Exists(stage) || Directory.Exists(destination) || Directory.Exists(Path.Combine(Aborted, key)))
                throw new InvalidOperationException("GroupId 已接受，不得重複使用。");
            if (Directory.EnumerateFileSystemEntries(Pending).Any())
                throw new InvalidOperationException("有未完成的群組交易；請管理員先隔離復原。");
            RequireCapacity();
            var members = input.Select(x => new Member(x.CameraId, Guid.NewGuid(), x.Recipe.Recipe.Id,
                x.Recipe.Recipe.Version, x.Recipe.Hash, x.FilePath)).ToArray();
            var plan = new Plan(groupId, serial, lot, actor, DateTimeOffset.UtcNow, members);
            var timer = Stopwatch.StartNew();
            Directory.CreateDirectory(stage);
            var log = AppLog.For("Inspection", "MultiCameraGroup", "GROUP_INSPECTION").ForContext("GroupId", groupId);
            log.Information("開始離線多相機群組 {Count}，Serial={Serial} Lot={Lot}", members.Length, serial, lot);
            try
            {
                ResultFileCodec.WriteXml(Path.Combine(stage, "Plan.xml"), EncodePlan(plan));
                for (int i = 0; i < members.Length; i++)
                {
                    var recipe = input[i].Recipe;
                    byte[] payload = RecipeXml.Serialize(RecipeXml.CreatePayload(recipe.Recipe, recipe.GoldenSample));
                    if (ResultFileCodec.Hash(payload) != members[i].RecipeHash)
                        throw new InvalidDataException("群組配方證據與快照雜湊不符。");
                    RequireCapacity(payload.LongLength);
                    ResultFileCodec.WriteFile(RecipePath(stage, members[i]), payload);
                }
                var repo = new ResultRepository(Path.Combine(stage, Children), _capacity, _freeBytes);
                var runtime = new Runtime(repo, _models, null, _ocr);
                var results = new List<InspectionRecord>(members.Length);
                InspectionStatus Boundary() => token.IsCancellationRequested || !authorized()
                    ? InspectionStatus.NOT_INSPECTED
                    : timer.Elapsed >= timeout ? InspectionStatus.TIMEOUT : InspectionStatus.OK;
                for (int i = 0; i < members.Length; i++)
                {
                    var m = members[i];
                    var boundary = Boundary();
                    InspectionRecord record;
                    if (boundary != InspectionStatus.OK)
                    {
                        record = new InspectionRecord(m.RequestId, serial, lot, DateTimeOffset.UtcNow,
                            m.RecipeId, m.RecipeVersion, m.RecipeHash, m.Source, "", boundary, 0,
                            "群組已停止或逾時；此相機未取像、未執行檢測。",
                            input[i].Recipe.Recipe.Tools.Select(t => new ToolResult(t.Id, t.Name,
                                InspectionStatus.NOT_INSPECTED, 0, "未執行。", [])).ToArray())
                        { Actor = actor, CameraId = m.Camera, TriggerId = groupId };
                        repo.Insert(record, null, null);
                    }
                    else
                    {
                        TimeSpan remaining = timeout - timer.Elapsed;
                        using var result = await runtime.InspectAsync(input[i].Recipe,
                            new FileImageSource(m.Source, m.Camera), m.Source, serial, lot,
                            remaining > TimeSpan.Zero ? remaining : TimeSpan.FromTicks(1), token,
                            persist: true, render: true, actor: actor, requestId: m.RequestId, triggerId: groupId)
                            .ConfigureAwait(false);
                        record = result.Record;
                    }
                    CheckMember(plan, m, record);
                    results.Add(record);
                    log.ForContext("RequestId", m.RequestId).Information("相機 {CameraId} {Status}", m.Camera, record.Status);
                }
                repo.CheckHealth();
                if (repo.Count(new ResultRepository.Filter()).Total != members.Length)
                    throw new InvalidDataException("群組相機子紀錄數目不符。");
                var boundaryStatus = Boundary();
                var status = Aggregate(results, boundaryStatus);
                ResultFileCodec.WriteXml(Path.Combine(stage, "Summary.xml"), new XElement("GroupSummary",
                    new XAttribute("format", 1), new XAttribute("groupId", key),
                    new XAttribute("finishedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)),
                    new XAttribute("boundary", boundaryStatus), new XAttribute("status", status)));
                var inventory = Inventory(stage);
                RequireCapacity(65536);
                ResultFileCodec.WriteXml(Path.Combine(stage, Manifest), new XElement("GroupManifest",
                    new XAttribute("format", 1), new XAttribute("groupId", key),
                    inventory.Select(x => new XElement("File", new XAttribute("path", x.Relative),
                        new XAttribute("bytes", x.Bytes), new XAttribute("sha256", x.Sha256)))));
                var verified = Verify(stage, groupId);
                // Do not publish an OK/NG if authorization/cancellation/deadline changed during hashing.
                // Preserve the staging transaction for explicit recovery instead of rewriting evidence.
                if (boundaryStatus == InspectionStatus.OK && Boundary() != InspectionStatus.OK)
                    throw new OperationCanceledException("群組於提交前停止；未發布判定，保留暫存證據。");
                ResultRepository.MoveDirectoryAtomic(stage, destination);
                log.Information("已原子提交離線多相機群組 {Status}", verified.Result.Status);
                return verified.Result;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log.Error(ex, "群組未完成提交；保留 Pending 證據，不得視為完成工件");
                throw;
            }
        }).ConfigureAwait(false);
    }

    private static void CheckText(string value, int max, bool allowEmpty)
    {
        ArgumentNullException.ThrowIfNull(value);
        if ((!allowEmpty && string.IsNullOrWhiteSpace(value)) || value.Length > max || value.Any(char.IsControl))
            throw new ArgumentException("群組文字欄位無效。");
        XmlConvert.VerifyXmlChars(value);
    }

    private static string RecipePath(string group, Member m) => Path.Combine(group, m.RequestId.ToString("N") + ".recipe.xml");
    private static XElement EncodePlan(Plan p) => new("GroupPlan", new XAttribute("format", 1),
        new XAttribute("groupId", p.GroupId.ToString("N")),
        new XAttribute("startedUtc", p.StartedUtc.ToString("O", CultureInfo.InvariantCulture)),
        new XElement("Serial", p.Serial), new XElement("Lot", p.Lot), new XElement("Actor", p.Actor),
        new XElement("Cameras", p.Members.Select(m => new XElement("Camera",
            new XAttribute("id", m.Camera), new XAttribute("requestId", m.RequestId.ToString("N")),
            new XAttribute("recipeId", m.RecipeId.ToString("N")), new XAttribute("recipeVersion", m.RecipeVersion),
            new XAttribute("recipeHash", m.RecipeHash), new XElement("Source", m.Source)))));

    private static string Attr(XElement e, string key) => (string?)e.Attribute(key)
        ?? throw new InvalidDataException("群組 XML 缺少 " + key);
    private static string Value(XElement e, string key) => e.Elements(key).SingleOrDefault()?.Value
        ?? throw new InvalidDataException("群組 XML 缺少 " + key);
    private static Guid Id(XElement e, string key)
    {
        Guid id = Guid.ParseExact(Attr(e, key), "N");
        return id != Guid.Empty ? id : throw new InvalidDataException("群組識別不可為空。");
    }
    private static DateTimeOffset Time(XElement e, string key) =>
        DateTimeOffset.ParseExact(Attr(e, key), "O", CultureInfo.InvariantCulture);
    private static InspectionStatus ParseStatus(XElement e, string key)
    {
        string value = Attr(e, key);
        return Enum.TryParse<InspectionStatus>(value, false, out var status) && Enum.IsDefined(status) &&
            status.ToString() == value ? status : throw new InvalidDataException("群組狀態無效。");
    }
    private static void Header(XElement root, string name, Guid id)
    {
        if (root.Name != name || Attr(root, "format") != "1" || Id(root, "groupId") != id)
            throw new InvalidDataException("群組 XML 格式或 GroupId 不一致。");
    }

    private static Plan ReadPlan(string directory, Guid groupId)
    {
        var root = ResultFileCodec.ReadXml(Path.Combine(directory, "Plan.xml"));
        Header(root, "GroupPlan", groupId);
        var cameras = root.Elements("Cameras").Single().Elements("Camera").Select(x =>
            new Member(Attr(x, "id"), Id(x, "requestId"), Id(x, "recipeId"),
                XmlConvert.ToInt32(Attr(x, "recipeVersion")), Attr(x, "recipeHash"), Value(x, "Source"))).ToArray();
        if (cameras.Length is < 2 or > 8 ||
            cameras.Select(x => x.RequestId).Distinct().Count() != cameras.Length ||
            cameras.Select(x => x.Camera).Distinct(StringComparer.OrdinalIgnoreCase).Count() != cameras.Length ||
            cameras.Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() != cameras.Length)
            throw new InvalidDataException("群組預期相機數量或識別重複。");
        return new Plan(groupId, Value(root, "Serial"), Value(root, "Lot"), Value(root, "Actor"),
            Time(root, "startedUtc"), cameras);
    }

    private static void CheckMember(Plan plan, Member m, InspectionRecord r)
    {
        if (r.RequestId != m.RequestId || r.TriggerId != plan.GroupId || r.CameraId != m.Camera ||
            r.RecipeId != m.RecipeId || r.RecipeVersion != m.RecipeVersion || r.RecipeHash != m.RecipeHash ||
            r.Serial != plan.Serial || r.Lot != plan.Lot || r.Actor != plan.Actor ||
            !string.Equals(r.Source, m.Source, StringComparison.OrdinalIgnoreCase) ||
            r.Timestamp < plan.StartedUtc)
            throw new InvalidDataException("群組相機的 Request/Recipe/Frame 關聯不一致。");
        ResultFileCodec.ValidateFrame(r);
    }

    private static InspectionStatus Aggregate(IEnumerable<InspectionRecord> cameras, InspectionStatus boundary)
    {
        var status = cameras.Select(x => x.Status).Append(boundary).ToArray();
        foreach (var value in new[] { InspectionStatus.ERROR, InspectionStatus.TIMEOUT,
            InspectionStatus.NOT_INSPECTED, InspectionStatus.NG })
            if (status.Contains(value)) return value;
        return InspectionStatus.OK;
    }

    private static Evidence[] Inventory(string root)
    {
        var files = new List<Evidence>();
        void Scan(string directory)
        {
            RequirePlain(directory);
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                RequirePlain(path);
                if (Directory.Exists(path)) { Scan(path); continue; }
                string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (relative == Manifest) continue;
                files.Add(new(relative, new FileInfo(path).Length, ResultFileCodec.HashFile(path)));
                if (files.Count > 1024) throw new InvalidDataException("群組資料檔案數超過限制。");
            }
        }
        Scan(root);
        return files.OrderBy(x => x.Relative, StringComparer.Ordinal).ToArray();
    }

    private static Verified Verify(string directory, Guid id)
    {
        RequirePlain(directory);
        string manifestPath = Path.Combine(directory, Manifest);
        RequirePlain(manifestPath);
        var manifest = ResultFileCodec.ReadXml(manifestPath);
        Header(manifest, "GroupManifest", id);
        var expected = manifest.Elements("File").Select(x => new Evidence(Attr(x, "path"),
            XmlConvert.ToInt64(Attr(x, "bytes")), Attr(x, "sha256"))).ToArray();
        var actual = Inventory(directory);
        if (!expected.SequenceEqual(actual))
            throw new InvalidDataException("群組 SHA-256 manifest 與實際檔案不一致。");
        Plan plan = ReadPlan(directory, id);
        var summary = ResultFileCodec.ReadXml(Path.Combine(directory, "Summary.xml"));
        Header(summary, "GroupSummary", id);
        var finished = Time(summary, "finishedUtc");
        var boundary = ParseStatus(summary, "boundary");
        if (finished < plan.StartedUtc || boundary is not (InspectionStatus.OK or InspectionStatus.TIMEOUT or InspectionStatus.NOT_INSPECTED))
            throw new InvalidDataException("群組完成邊界無效。");
        string childRoot = Path.Combine(directory, Children);
        var records = new Dictionary<Guid, (string Directory, ResultFileCodec.Stored Stored)>();
        foreach (string path in Directory.EnumerateFiles(childRoot, "Record.xml", SearchOption.AllDirectories))
        {
            var stored = ResultFileCodec.Decode(ResultFileCodec.ReadXml(path));
            if (!records.TryAdd(stored.Record.RequestId, (Path.GetDirectoryName(path)!, stored)))
                throw new InvalidDataException("群組存在重複相機 RequestId。");
        }
        if (records.Count != plan.Members.Length)
            throw new InvalidDataException("群組缺少預期相機成果。");
        var ordered = new List<InspectionRecord>();
        var frames = new HashSet<Guid>();
        foreach (var member in plan.Members)
        {
            if (!records.TryGetValue(member.RequestId, out var child))
                throw new InvalidDataException("群組缺少預期 RequestId。");
            var r = child.Stored.Record;
            CheckMember(plan, member, r);
            if (r.Timestamp > finished || r.Frame is { } frame &&
                (frame.Timestamp > finished || !frames.Add(frame.FrameId)))
                throw new InvalidDataException("群組 FrameId 重複或時間超出群組邊界。");
            if (ResultFileCodec.HashFile(RecipePath(directory, member)) != member.RecipeHash)
                throw new InvalidDataException("群組配方證據雜湊不符。");
            if (!ResultFileCodec.SafeSourceName(child.Stored.SourceFile) ||
                child.Stored.OverlayFile is not (null or "Overlay.png"))
                throw new InvalidDataException("群組影像檔名無效。");
            if (child.Stored.SourceFile is { } raw)
            {
                if (ResultFileCodec.HashFile(Path.Combine(child.Directory, raw)) != r.SourceHash)
                    throw new InvalidDataException("群組原始影像雜湊不符。");
            }
            else if (r.SourceHash.Length != 0 || r.Status is InspectionStatus.OK or InspectionStatus.NG)
                throw new InvalidDataException("群組缺少原始影像。");
            if (child.Stored.OverlayFile is { } overlay &&
                ResultFileCodec.HashFile(Path.Combine(child.Directory, overlay)) != child.Stored.OverlayHash)
                throw new InvalidDataException("群組疊圖雜湊不符。");
            ordered.Add(r);
        }
        var status = Aggregate(ordered, boundary);
        if (ParseStatus(summary, "status") != status)
            throw new InvalidDataException("群組總判定與完整相機結果不一致。");
        return new(new CameraGroupResult(id, plan.Serial, plan.Lot, plan.Actor, plan.StartedUtc,
            finished, status, boundary, ordered.AsReadOnly()), records);
    }

    internal CameraGroupResult Read(Guid groupId)
    {
        using var guard = Acquire();
        return Verify(Path.Combine(Committed, groupId.ToString("N")), groupId).Result;
    }

    internal byte[]? ReadImage(Guid groupId, Guid requestId, bool overlay)
    {
        using var guard = Acquire();
        var verified = Verify(Path.Combine(Committed, groupId.ToString("N")), groupId);
        if (!verified.Records.TryGetValue(requestId, out var child))
            throw new InvalidDataException("此 RequestId 不屬於群組。");
        string? name = overlay ? child.Stored.OverlayFile : child.Stored.SourceFile;
        if (name is null) return null;
        byte[] bytes = File.ReadAllBytes(Path.Combine(child.Directory, name));
        if (ResultFileCodec.Hash(bytes) != (overlay ? child.Stored.OverlayHash : child.Stored.Record.SourceHash))
            throw new InvalidDataException("群組影像於讀取時變更。");
        return bytes;
    }

    internal IReadOnlyList<GroupHistoryItem> History(int limit = 200)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        using var guard = Acquire();
        var rows = new List<GroupHistoryItem>();
        foreach (var (root, state) in new[] { (Committed, GroupHistoryState.Committed),
            (Pending, GroupHistoryState.Pending), (Aborted, GroupHistoryState.Aborted) })
            foreach (string directory in Directory.EnumerateFileSystemEntries(root))
            {
                RequirePlain(directory);
                if (!Directory.Exists(directory) || !Guid.TryParseExact(Path.GetFileName(directory), "N", out var id) || id == Guid.Empty)
                    throw new InvalidDataException("群組歷史目錄格式錯誤。");
                rows.Add(new(id, state, new DateTimeOffset(Directory.GetLastWriteTimeUtc(directory))));
            }
        return rows.OrderByDescending(x => x.State == GroupHistoryState.Pending)
            .ThenByDescending(x => x.ModifiedUtc).ThenBy(x => x.GroupId).Take(limit).ToArray();
    }

    /// <summary>Never promotes a partial group. Acknowledgement preserves all evidence and prevents ID reuse.</summary>
    internal void Quarantine(Guid groupId, string actor, Func<bool> authorized, bool confirmed)
    {
        if (!confirmed || !authorized()) throw new UnauthorizedAccessException("隔離未完成群組需要管理員確認。");
        CheckText(actor, 128, false);
        using var guard = Acquire();
        if (!authorized()) throw new UnauthorizedAccessException("隔離權限已失效。");
        string key = groupId.ToString("N"), source = Path.Combine(Pending, key);
        if (!Directory.Exists(source)) throw new InvalidOperationException("找不到待隔離群組。");
        RequirePlain(source);
        RequireCapacity(4096);
        // Separate acknowledgement from any existing partial manifest; never edit captured evidence.
        string audit = Path.Combine(source, "Quarantine-" + Guid.NewGuid().ToString("N") + ".xml");
        ResultFileCodec.WriteXml(audit, new XElement("GroupQuarantine", new XAttribute("groupId", key),
            new XAttribute("actor", actor), new XAttribute("utc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture))));
        if (!authorized()) throw new UnauthorizedAccessException("隔離權限已失效。");
        ResultRepository.MoveDirectoryAtomic(source, Path.Combine(Aborted, key));
        AppLog.For("Audit", "MultiCameraGroup", "GROUP_QUARANTINE").ForContext("GroupId", groupId)
            .Information("管理員 {Actor} 隔離未完成群組（無正式判定）", actor);
    }
}
