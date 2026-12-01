using Serilog;
using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed record GroupCameraInput(string CameraId, PublishedRecipe Recipe, string FilePath);

    internal enum GroupHistoryState
    {
        Committed,
        Pending,
        Aborted,
    }

    internal sealed record GroupHistoryItem(Guid  GroupId, GroupHistoryState State,  DateTimeOffset ModifiedUtc);
    internal sealed record CameraGroupResult(Guid GroupId, string            Serial, string         Lot, string Actor, DateTimeOffset StartedUtc, DateTimeOffset FinishedUtc, InspectionStatus Status, InspectionStatus BoundaryStatus, IReadOnlyList<InspectionRecord> Cameras);

    /// <summary>
    ///     Offline workpiece-level inspection with a separate, immutable group archive.
    ///     Individual cameras reuse production Runtime validation but never enter the production Results/MES store.
    ///     A group directory is visible as committed only after every expected child and the SHA manifest validate.
    /// </summary>
    internal sealed class MultiCameraGroupService
    {
        private const    string                           Layout   = "VisionPro.MultiCameraGroups/1";
        private const    string                           Manifest = "Manifest.xml";
        private const    string                           Children = "CameraResults";
        private readonly CalibrationRepository            _calibrations;
        private readonly Func<StorageMaintenanceSettings> _capacity;
        private readonly Func<string, long?>              _freeBytes;
        private readonly AiModelRepository                _models;
        private readonly OcrDataRepository                _ocr;
        private readonly string                           _root;

        internal MultiCameraGroupService(string dataRoot, Func<StorageMaintenanceSettings>? capacity = null, Func<string, long?>? freeBytes = null)
        {
            dataRoot      = Path.GetFullPath(dataRoot);
            _root         = Path.Combine(dataRoot, "MultiCameraGroups");
            _models       = new AiModelRepository(Path.Combine(dataRoot,     "AI"));
            _ocr          = new OcrDataRepository(Path.Combine(dataRoot,     "OCR"));
            _calibrations = new CalibrationRepository(Path.Combine(dataRoot, "Calibration"));
            _capacity     = capacity  ?? new StorageMaintenanceStore(dataRoot).Load;
            _freeBytes    = freeBytes ?? StorageCapacity.ReadFreeBytes;
        }

        private string Pending   { get => Path.Combine(_root, "Pending"); }
        private string Committed { get => Path.Combine(_root, "Committed"); }
        private string Aborted   { get => Path.Combine(_root, "Aborted"); }

        private FileStream Acquire()
        {
            Directory.CreateDirectory(_root);
            RequirePlain(_root);
            var guard = new FileStream(Path.Combine(_root, "Group.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

            try
            {
                string marker = Path.Combine(_root, "Layout.txt");

                if(!File.Exists(marker))
                {
                    if(Directory.EnumerateFileSystemEntries(_root).Any(x => Path.GetFileName(x) != "Group.lock"))
                    {
                        throw new InvalidDataException("群組目錄非空且缺少格式識別。");
                    }
                    Directory.CreateDirectory(Pending);
                    Directory.CreateDirectory(Committed);
                    Directory.CreateDirectory(Aborted);
                    ResultFileCodec.WriteFile(marker, ResultFileCodec.Utf8.GetBytes(Layout));
                }
                RequirePlain(marker);

                if(File.ReadAllText(marker, ResultFileCodec.Utf8) != Layout)
                {
                    throw new InvalidDataException("群組資料格式不符。");
                }

                foreach(string dir in new[] { Pending, Committed, Aborted })
                {
                    if(!Directory.Exists(dir))
                    {
                        throw new InvalidDataException("群組目錄不完整。");
                    }
                    RequirePlain(dir);
                }
                return guard;
            }
            catch
            {
                guard.Dispose();
                throw;
            }
        }

        private static void RequirePlain(string path)
        {
            if((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            {
                throw new InvalidDataException("群組資料不允許 reparse point 或裝置：" + path);
            }
        }

        private void RequireCapacity(long additional = 0) => StorageCapacity.Evaluate(_capacity(), _freeBytes(_root)).RequireAvailable(additional);

        internal async Task<CameraGroupResult> InspectAsync(Guid groupId, string serial, string lot, string actor, IReadOnlyList<GroupCameraInput> cameras, TimeSpan timeout, Func<bool> authorized, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(cameras);
            ArgumentNullException.ThrowIfNull(authorized);

            if(groupId == Guid.Empty || cameras.Count is < 2 or > 8 || timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(10))
            {
                throw new ArgumentException("群組須含 2–8 台相機、非空 GroupId 及 0–600 秒總時限。");
            }
            CheckText(serial, 200, false);
            CheckText(lot,    200, true);
            CheckText(actor,  128, false);

            if(!authorized())
            {
                throw new UnauthorizedAccessException("沒有群組檢測權限。");
            }
            token.ThrowIfCancellationRequested();

            // Deep-copy snapshots before admission; the published payload hash must remain identical.
            GroupCameraInput[] input = cameras.Select(x =>
                                              {
                                                  if(x is null || string.IsNullOrWhiteSpace(x.CameraId) || x.CameraId.Length > 128 || x.CameraId.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_')))
                                                  {
                                                      throw new ArgumentException("相機識別僅接受 1–128 個 ASCII 英數、點、連字號及底線。");
                                                  }
                                                  RecipeRepository.VerifySnapshot(x.Recipe, true);
                                                  PublishedRecipe snapshot = RecipeRepository.CreatePreview(x.Recipe.Recipe, x.Recipe.GoldenSample) with { IsPublished = true };

                                                  if(snapshot.Hash != x.Recipe.Hash)
                                                  {
                                                      throw new InvalidDataException("群組配方快照已變更。");
                                                  }

                                                  if(snapshot.Recipe.CalibrationReference is not null)
                                                  {
                                                      snapshot = CalibrationBinding.Resolve(snapshot, _calibrations, DateTimeOffset.UtcNow);

                                                      if(x.Recipe.Calibration is { } supplied && snapshot.Calibration is { } resolved && !RecipeXml.Serialize(CalibrationRepository.Payload(supplied)).AsSpan().SequenceEqual(RecipeXml.Serialize(CalibrationRepository.Payload(resolved))))
                                                      {
                                                          throw new InvalidDataException("群組配方校正快照與已發布版本不符。");
                                                      }
                                                  }
                                                  AcquisitionRules.CheckCamera(snapshot.Recipe.Acquisition, x.CameraId);
                                                  ArgumentException.ThrowIfNullOrWhiteSpace(x.FilePath);
                                                  string path = Path.GetFullPath(x.FilePath);
                                                  CheckText(path, 32767, false);
                                                  return new GroupCameraInput(x.CameraId, snapshot, path);
                                              })
                                              .ToArray();

            if(input.Select(x => x.CameraId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != input.Length || input.Select(x => x.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != input.Length)
            {
                throw new ArgumentException("每個相機必須具備唯一識別及獨立來源檔案。");
            }

            // No physical acquisition: each member is a newly constructed single-file offline source.
            return await Task.Run(async () =>
                             {
                                 using FileStream guard = Acquire();

                                 if(!authorized())
                                 {
                                     throw new UnauthorizedAccessException("沒有群組檢測權限。");
                                 }
                                 token.ThrowIfCancellationRequested();
                                 string key   = groupId.ToString("N");
                                 string stage = Path.Combine(Pending, key), destination = Path.Combine(Committed, key);

                                 if(Directory.Exists(stage) || Directory.Exists(destination) || Directory.Exists(Path.Combine(Aborted, key)))
                                 {
                                     throw new InvalidOperationException("GroupId 已接受，不得重複使用。");
                                 }

                                 if(Directory.EnumerateFileSystemEntries(Pending).Any())
                                 {
                                     throw new InvalidOperationException("有未完成的群組交易；請管理員先隔離復原。");
                                 }
                                 RequireCapacity();
                                 Member[]  members = input.Select(x => new Member(x.CameraId, Guid.NewGuid(), x.Recipe.Recipe.Id, x.Recipe.Recipe.Version, x.Recipe.Hash, x.FilePath)).ToArray();
                                 Plan      plan    = new(groupId, serial, lot, actor, DateTimeOffset.UtcNow, members);
                                 Stopwatch timer   = Stopwatch.StartNew();
                                 Directory.CreateDirectory(stage);
                                 ILogger log = AppLog.For("Inspection", "MultiCameraGroup", "GROUP_INSPECTION").ForContext("GroupId", groupId);
                                 log.Information("開始離線多相機群組 {Count}，Serial={Serial} Lot={Lot}", members.Length, serial, lot);

                                 try
                                 {
                                     ResultFileCodec.WriteXml(Path.Combine(stage, "Plan.xml"), EncodePlan(plan));

                                     for(int i = 0; i < members.Length; i++)
                                     {
                                         PublishedRecipe recipe  = input[i].Recipe;
                                         byte[]          payload = RecipeXml.Serialize(RecipeXml.CreatePayload(recipe.Recipe, recipe.GoldenSample));

                                         if(ResultFileCodec.Hash(payload) != members[i].RecipeHash)
                                         {
                                             throw new InvalidDataException("群組配方證據與快照雜湊不符。");
                                         }
                                         RequireCapacity(payload.LongLength);
                                         ResultFileCodec.WriteFile(RecipePath(stage, members[i]), payload);

                                         if(recipe.Recipe.CalibrationReference is not null)
                                         {
                                             CalibrationVersion calibration = recipe.Calibration ?? throw new InvalidDataException("群組校正未解析。");
                                             byte[]             bytes       = RecipeXml.Serialize(CalibrationRepository.Payload(calibration));
                                             RequireCapacity(bytes.LongLength);
                                             ResultFileCodec.WriteFile(CalibrationPath(stage, members[i]), bytes);
                                         }
                                     }
                                     ResultRepository       repo    = new(Path.Combine(stage, Children), _capacity, _freeBytes);
                                     Runtime                runtime = new(repo, _models, null, _ocr);
                                     List<InspectionRecord> results = new(members.Length);
                                     InspectionStatus Boundary() => token.IsCancellationRequested || !authorized() ? InspectionStatus.NOT_INSPECTED : timer.Elapsed >= timeout ? InspectionStatus.TIMEOUT : InspectionStatus.OK;

                                     for(int i = 0; i < members.Length; i++)
                                     {
                                         Member           m        = members[i];
                                         InspectionStatus boundary = Boundary();
                                         InspectionRecord record;

                                         if(boundary != InspectionStatus.OK)
                                         {
                                             record = new InspectionRecord(m.RequestId, serial, lot, DateTimeOffset.UtcNow, m.RecipeId, m.RecipeVersion, m.RecipeHash, m.Source, "", boundary, 0, "群組已停止或逾時；此相機未取像、未執行檢測。", input[i].Recipe.Recipe.Tools.Select(t => new ToolResult(t.Id, t.Name, InspectionStatus.NOT_INSPECTED, 0, "未執行。", [])).ToArray()) { Actor = actor, CameraId = m.Camera, TriggerId = groupId };
                                             repo.Insert(record, null, null);
                                         }
                                         else
                                         {
                                             TimeSpan               remaining = timeout - timer.Elapsed;
                                             using InspectionOutput result    = await runtime.InspectAsync(input[i].Recipe, new FileImageSource(m.Source, m.Camera), m.Source, serial, lot, remaining > TimeSpan.Zero ? remaining : TimeSpan.FromTicks(1), token, persist: true, render: true, actor: actor, requestId: m.RequestId, triggerId: groupId).ConfigureAwait(false);
                                             record = result.Record;
                                         }
                                         CheckMember(plan, m, record);
                                         results.Add(record);
                                         log.ForContext("RequestId", m.RequestId).Information("相機 {CameraId} {Status}", m.Camera, record.Status);
                                     }
                                     repo.CheckHealth();

                                     if(repo.Count(new ResultRepository.Filter()).Total != members.Length)
                                     {
                                         throw new InvalidDataException("群組相機子紀錄數目不符。");
                                     }
                                     InspectionStatus boundaryStatus = Boundary();
                                     InspectionStatus status         = Aggregate(results, boundaryStatus);
                                     ResultFileCodec.WriteXml(Path.Combine(stage, "Summary.xml"), new XElement("GroupSummary", new XAttribute("format", 1), new XAttribute("groupId", key), new XAttribute("finishedUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)), new XAttribute("boundary", boundaryStatus), new XAttribute("status", status)));
                                     Evidence[] inventory = Inventory(stage);
                                     RequireCapacity(65536);
                                     ResultFileCodec.WriteXml(Path.Combine(stage, Manifest), new XElement("GroupManifest", new XAttribute("format", 1), new XAttribute("groupId", key), inventory.Select(x => new XElement("File", new XAttribute("path", x.Relative), new XAttribute("bytes", x.Bytes), new XAttribute("sha256", x.Sha256)))));
                                     Verified verified = Verify(stage, groupId);

                                     // Do not publish an OK/NG if authorization/cancellation/deadline changed during hashing.
                                     // Preserve the staging transaction for explicit recovery instead of rewriting evidence.
                                     if(boundaryStatus == InspectionStatus.OK && Boundary() != InspectionStatus.OK)
                                     {
                                         throw new OperationCanceledException("群組於提交前停止；未發布判定，保留暫存證據。");
                                     }
                                     ResultRepository.MoveDirectoryAtomic(stage, destination);
                                     log.Information("已原子提交離線多相機群組 {Status}", verified.Result.Status);
                                     return verified.Result;
                                 }
                                 catch(Exception ex) when(ex is not OutOfMemoryException)
                                 {
                                     log.Error(ex, "群組未完成提交；保留 Pending 證據，不得視為完成工件");
                                     throw;
                                 }
                             })
                             .ConfigureAwait(false);
        }

        private static void CheckText(string value, int max, bool allowEmpty)
        {
            ArgumentNullException.ThrowIfNull(value);

            if((!allowEmpty && string.IsNullOrWhiteSpace(value)) || value.Length > max || value.Any(char.IsControl))
            {
                throw new ArgumentException("群組文字欄位無效。");
            }
            XmlConvert.VerifyXmlChars(value);
        }

        private static string RecipePath(string      group, Member m) => Path.Combine(group, m.RequestId.ToString("N") + ".recipe.xml");
        private static string CalibrationPath(string group, Member m) => Path.Combine(group, m.RequestId.ToString("N") + ".calibration.xml");

        private static Recipe ReadRecipeEvidence(string path)
        {
            using FileStream stream = File.OpenRead(path);

            if(stream.Length > RecipeXml.MaxDocumentBytes)
            {
                throw new InvalidDataException("群組配方證據超過 XML 上限。");
            }
            using XmlReader                       reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = RecipeXml.MaxDocumentBytes });
            (Recipe Recipe, byte[]? GoldenSample) parsed = RecipeXml.ParsePayload(XElement.Load(reader, LoadOptions.PreserveWhitespace));
            RecipeRepository.Validate(parsed.Recipe, parsed.GoldenSample, true);
            return parsed.Recipe;
        }

        private static XElement EncodePlan(Plan p) => new("GroupPlan", new XAttribute("format", 1), new XAttribute("groupId", p.GroupId.ToString("N")), new XAttribute("startedUtc", p.StartedUtc.ToString("O", CultureInfo.InvariantCulture)), new XElement("Serial", p.Serial), new XElement("Lot", p.Lot), new XElement("Actor", p.Actor), new XElement("Cameras", p.Members.Select(m => new XElement("Camera", new XAttribute("id", m.Camera), new XAttribute("requestId", m.RequestId.ToString("N")), new XAttribute("recipeId", m.RecipeId.ToString("N")), new XAttribute("recipeVersion", m.RecipeVersion), new XAttribute("recipeHash", m.RecipeHash), new XElement("Source", m.Source)))));

        private static string Attr(XElement e, string key) => (string?)e.Attribute(key) ?? throw new InvalidDataException("群組 XML 缺少 " + key);

        private static string Value(XElement e, string key) => e.Elements(key).SingleOrDefault()?.Value ?? throw new InvalidDataException("群組 XML 缺少 " + key);

        private static Guid Id(XElement e, string key)
        {
            Guid id = Guid.ParseExact(Attr(e, key), "N");
            return id != Guid.Empty ? id : throw new InvalidDataException("群組識別不可為空。");
        }

        private static DateTimeOffset Time(XElement e, string key) => DateTimeOffset.ParseExact(Attr(e, key), "O", CultureInfo.InvariantCulture);

        private static InspectionStatus ParseStatus(XElement e, string key)
        {
            string value = Attr(e, key);
            return Enum.TryParse<InspectionStatus>(value, false, out InspectionStatus status) && Enum.IsDefined(status) && status.ToString() == value ? status : throw new InvalidDataException("群組狀態無效。");
        }

        private static void Header(XElement root, string name, Guid id)
        {
            if(root.Name != name || Attr(root, "format") != "1" || Id(root, "groupId") != id)
            {
                throw new InvalidDataException("群組 XML 格式或 GroupId 不一致。");
            }
        }

        private static Plan ReadPlan(string directory, Guid groupId)
        {
            XElement root = ResultFileCodec.ReadXml(Path.Combine(directory, "Plan.xml"));
            Header(root, "GroupPlan", groupId);
            Member[] cameras = root.Elements("Cameras").Single().Elements("Camera").Select(x => new Member(Attr(x, "id"), Id(x, "requestId"), Id(x, "recipeId"), XmlConvert.ToInt32(Attr(x, "recipeVersion")), Attr(x, "recipeHash"), Value(x, "Source"))).ToArray();

            if(cameras.Length is < 2 or > 8 || cameras.Select(x => x.RequestId).Distinct().Count() != cameras.Length || cameras.Select(x => x.Camera).Distinct(StringComparer.OrdinalIgnoreCase).Count() != cameras.Length || cameras.Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() != cameras.Length)
            {
                throw new InvalidDataException("群組預期相機數量或識別重複。");
            }
            return new Plan(groupId, Value(root, "Serial"), Value(root, "Lot"), Value(root, "Actor"), Time(root, "startedUtc"), cameras);
        }

        private static void CheckMember(Plan plan, Member m, InspectionRecord r)
        {
            if(r.RequestId != m.RequestId || r.TriggerId != plan.GroupId || r.CameraId != m.Camera || r.RecipeId != m.RecipeId || r.RecipeVersion != m.RecipeVersion || r.RecipeHash != m.RecipeHash || r.Serial != plan.Serial || r.Lot != plan.Lot || r.Actor != plan.Actor || !string.Equals(r.Source, m.Source, StringComparison.OrdinalIgnoreCase) || r.Timestamp < plan.StartedUtc)
            {
                throw new InvalidDataException("群組相機的 Request/Recipe/Frame 關聯不一致。");
            }
            ResultFileCodec.ValidateFrame(r);
        }

        private static InspectionStatus Aggregate(IEnumerable<InspectionRecord> cameras, InspectionStatus boundary)
        {
            InspectionStatus[] status = cameras.Select(x => x.Status).Append(boundary).ToArray();

            foreach(InspectionStatus value in new[] { InspectionStatus.ERROR, InspectionStatus.TIMEOUT, InspectionStatus.NOT_INSPECTED, InspectionStatus.NG })
            {
                if(status.Contains(value))
                {
                    return value;
                }
            }
            return InspectionStatus.OK;
        }

        private static Evidence[] Inventory(string root, CancellationToken token = default(CancellationToken))
        {
            List<Evidence> files = new();

            void Scan(string directory)
            {
                RequirePlain(directory);

                foreach(string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    RequirePlain(path);

                    if(Directory.Exists(path))
                    {
                        Scan(path);
                        continue;
                    }
                    string relative = Path.GetRelativePath(root, path).Replace('\\', '/');

                    if(relative == Manifest)
                    {
                        continue;
                    }
                    files.Add(new Evidence(relative, new FileInfo(path).Length, ResultFileCodec.HashFile(path)));

                    if(files.Count > 1024)
                    {
                        throw new InvalidDataException("群組資料檔案數超過限制。");
                    }
                }
            }

            Scan(root);
            return files.OrderBy(x => x.Relative, StringComparer.Ordinal).ToArray();
        }

        private static Verified Verify(string directory, Guid id, CancellationToken token = default(CancellationToken))
        {
            RequirePlain(directory);
            string manifestPath = Path.Combine(directory, Manifest);
            RequirePlain(manifestPath);
            XElement manifest = ResultFileCodec.ReadXml(manifestPath);
            Header(manifest, "GroupManifest", id);
            Evidence[] expected = manifest.Elements("File").Select(x => new Evidence(Attr(x, "path"), XmlConvert.ToInt64(Attr(x, "bytes")), Attr(x, "sha256"))).ToArray();
            Evidence[] actual   = Inventory(directory, token);

            if(!expected.SequenceEqual(actual))
            {
                throw new InvalidDataException("群組 SHA-256 manifest 與實際檔案不一致。");
            }
            Plan     plan    = ReadPlan(directory, id);
            XElement summary = ResultFileCodec.ReadXml(Path.Combine(directory, "Summary.xml"));
            Header(summary, "GroupSummary", id);
            DateTimeOffset   finished = Time(summary, "finishedUtc");
            InspectionStatus boundary = ParseStatus(summary, "boundary");

            if(finished < plan.StartedUtc || boundary is not (InspectionStatus.OK or InspectionStatus.TIMEOUT or InspectionStatus.NOT_INSPECTED))
            {
                throw new InvalidDataException("群組完成邊界無效。");
            }
            string                                                              childRoot = Path.Combine(directory, Children);
            Dictionary<Guid, (string Directory, ResultFileCodec.Stored Stored)> records   = new();

            foreach(string path in Directory.EnumerateFiles(childRoot, "Record.xml", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                ResultFileCodec.Stored stored = ResultFileCodec.Decode(ResultFileCodec.ReadXml(path));

                if(!records.TryAdd(stored.Record.RequestId, (Path.GetDirectoryName(path)!, stored)))
                {
                    throw new InvalidDataException("群組存在重複相機 RequestId。");
                }
            }

            if(records.Count != plan.Members.Length)
            {
                throw new InvalidDataException("群組缺少預期相機成果。");
            }
            List<InspectionRecord> ordered = new();
            HashSet<Guid>          frames  = new();

            foreach(Member member in plan.Members)
            {
                token.ThrowIfCancellationRequested();

                if(!records.TryGetValue(member.RequestId, out (string Directory, ResultFileCodec.Stored Stored) child))
                {
                    throw new InvalidDataException("群組缺少預期 RequestId。");
                }
                InspectionRecord r = child.Stored.Record;
                CheckMember(plan, member, r);

                if(r.Timestamp > finished || r.Frame is { } frame && (frame.Timestamp > finished || !frames.Add(frame.FrameId)))
                {
                    throw new InvalidDataException("群組 FrameId 重複或時間超出群組邊界。");
                }
                string recipePath = RecipePath(directory, member);

                if(ResultFileCodec.HashFile(recipePath) != member.RecipeHash)
                {
                    throw new InvalidDataException("群組配方證據雜湊不符。");
                }
                Recipe recipe = ReadRecipeEvidence(recipePath);

                if(recipe.Id != member.RecipeId || recipe.Version != member.RecipeVersion)
                {
                    throw new InvalidDataException("群組配方證據識別或版本不符。");
                }
                string calibrationPath = CalibrationPath(directory, member);

                if(recipe.CalibrationReference is { } calibrationReference)
                {
                    CalibrationVersion calibration = CalibrationRepository.Parse(ResultFileCodec.ReadXml(calibrationPath));
                    CalibrationRepository.Validate(calibration);

                    if(calibration.Id != calibrationReference.Id || calibration.Version != calibrationReference.Version || ResultFileCodec.Hash(RecipeXml.Serialize(CalibrationRepository.Payload(calibration))) != ResultFileCodec.HashFile(calibrationPath))
                    {
                        throw new InvalidDataException("群組校正證據識別、版本或標準化內容不符。");
                    }
                }
                else if(File.Exists(calibrationPath))
                {
                    throw new InvalidDataException("群組含未綁定的獨立校正證據。");
                }

                if(!ResultFileCodec.SafeSourceName(child.Stored.SourceFile) || child.Stored.OverlayFile is not (null or "Overlay.png"))
                {
                    throw new InvalidDataException("群組影像檔名無效。");
                }

                if(child.Stored.SourceFile is { } raw)
                {
                    if(ResultFileCodec.HashFile(Path.Combine(child.Directory, raw)) != r.SourceHash)
                    {
                        throw new InvalidDataException("群組原始影像雜湊不符。");
                    }
                }
                else if(r.SourceHash.Length != 0 || r.Status is InspectionStatus.OK or InspectionStatus.NG)
                {
                    throw new InvalidDataException("群組缺少原始影像。");
                }

                if(child.Stored.OverlayFile is { } overlay && ResultFileCodec.HashFile(Path.Combine(child.Directory, overlay)) != child.Stored.OverlayHash)
                {
                    throw new InvalidDataException("群組疊圖雜湊不符。");
                }
                ordered.Add(r);
            }
            InspectionStatus status = Aggregate(ordered, boundary);

            if(ParseStatus(summary, "status") != status)
            {
                throw new InvalidDataException("群組總判定與完整相機結果不一致。");
            }
            return new Verified(new CameraGroupResult(id, plan.Serial, plan.Lot, plan.Actor, plan.StartedUtc, finished, status, boundary, ordered.AsReadOnly()), records);
        }

        internal CameraGroupResult Read(Guid groupId)
        {
            using FileStream guard = Acquire();
            return Verify(Path.Combine(Committed, groupId.ToString("N")), groupId).Result;
        }

        internal byte[]? ReadImage(Guid groupId, Guid requestId, bool overlay)
        {
            using FileStream guard    = Acquire();
            Verified         verified = Verify(Path.Combine(Committed, groupId.ToString("N")), groupId);

            if(!verified.Records.TryGetValue(requestId, out (string Directory, ResultFileCodec.Stored Stored) child))
            {
                throw new InvalidDataException("此 RequestId 不屬於群組。");
            }
            string? name = overlay ? child.Stored.OverlayFile : child.Stored.SourceFile;

            if(name is null)
            {
                return null;
            }
            byte[] bytes = File.ReadAllBytes(Path.Combine(child.Directory, name));

            if(ResultFileCodec.Hash(bytes) != (overlay ? child.Stored.OverlayHash : child.Stored.Record.SourceHash))
            {
                throw new InvalidDataException("群組影像於讀取時變更。");
            }
            return bytes;
        }

        internal IReadOnlyList<GroupHistoryItem> History(int limit = 200)
        {
            if(limit is < 1 or > 1000)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }
            using FileStream       guard = Acquire();
            List<GroupHistoryItem> rows  = new();

            foreach((string root, GroupHistoryState state) in new[] { (Committed, GroupHistoryState.Committed), (Pending, GroupHistoryState.Pending), (Aborted, GroupHistoryState.Aborted) })
            {
                foreach(string directory in Directory.EnumerateFileSystemEntries(root))
                {
                    RequirePlain(directory);

                    if(!Directory.Exists(directory) || !Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid id) || id == Guid.Empty)
                    {
                        throw new InvalidDataException("群組歷史目錄格式錯誤。");
                    }
                    rows.Add(new GroupHistoryItem(id, state, new DateTimeOffset(Directory.GetLastWriteTimeUtc(directory))));
                }
            }
            return rows.OrderByDescending(x => x.State == GroupHistoryState.Pending).ThenByDescending(x => x.ModifiedUtc).ThenBy(x => x.GroupId).Take(limit).ToArray();
        }

        /// <summary>完整備份驗證：唯讀取得既有群組鎖、驗證所有已提交群組，不受歷史畫面分頁限制。</summary>
        internal static void ValidateArchive(string dataRoot, CancellationToken token = default(CancellationToken))
        {
            token.ThrowIfCancellationRequested();
            string root = Path.Combine(Path.GetFullPath(dataRoot), "MultiCameraGroups");
            RequirePlain(root);

            if(!Directory.Exists(root))
            {
                throw new InvalidDataException("群組資料根不是目錄。");
            }
            HashSet<string> required = new(StringComparer.Ordinal) { "Group.lock", "Layout.txt", "Committed", "Pending", "Aborted" };

            foreach(string path in Directory.EnumerateFileSystemEntries(root))
            {
                token.ThrowIfCancellationRequested();
                RequirePlain(path);

                if(!required.Remove(Path.GetFileName(path)))
                {
                    throw new InvalidDataException("群組資料根含未識別的項目：" + path);
                }
            }

            if(required.Count != 0)
            {
                throw new InvalidDataException("群組資料根不完整。");
            }
            using FileStream guard = new(Path.Combine(root, "Group.lock"), FileMode.Open, FileAccess.Read, FileShare.None);

            if(File.ReadAllText(Path.Combine(root, "Layout.txt"), ResultFileCodec.Utf8) != Layout)
            {
                throw new InvalidDataException("群組資料格式不符。");
            }
            HashSet<Guid> ids = new();

            foreach(string state in new[] { "Committed", "Pending", "Aborted" })
            {
                string folder = Path.Combine(root, state);

                if(!Directory.Exists(folder))
                {
                    throw new InvalidDataException("群組狀態目錄不完整。");
                }

                foreach(string path in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested();
                    RequirePlain(path);

                    if(!Directory.Exists(path) || !Guid.TryParseExact(Path.GetFileName(path), "N", out Guid id) || id == Guid.Empty || !ids.Add(id))
                    {
                        throw new InvalidDataException("群組歷史目錄無效或 GroupId 重複。");
                    }

                    if(state == "Pending")
                    {
                        throw new InvalidDataException("有未完成的群組交易，不能視為完整備份。");
                    }

                    if(state == "Committed")
                    {
                        _ = Verify(path, id, token);
                    }

                    // Aborted 保留全部不完整證據；不得把它當成正常判定或修復其內容。
                    else
                    {
                        _ = Inventory(path, token);
                    }
                }
            }
        }

        /// <summary>Never promotes a partial group. Acknowledgement preserves all evidence and prevents ID reuse.</summary>
        internal void Quarantine(Guid groupId, string actor, Func<bool> authorized, bool confirmed)
        {
            if(!confirmed || !authorized())
            {
                throw new UnauthorizedAccessException("隔離未完成群組需要管理員確認。");
            }
            CheckText(actor, 128, false);
            using FileStream guard = Acquire();

            if(!authorized())
            {
                throw new UnauthorizedAccessException("隔離權限已失效。");
            }
            string key = groupId.ToString("N"), source = Path.Combine(Pending, key);

            if(!Directory.Exists(source))
            {
                throw new InvalidOperationException("找不到待隔離群組。");
            }
            RequirePlain(source);
            RequireCapacity(4096);

            // Separate acknowledgement from any existing partial manifest; never edit captured evidence.
            string audit = Path.Combine(source, "Quarantine-" + Guid.NewGuid().ToString("N") + ".xml");
            ResultFileCodec.WriteXml(audit, new XElement("GroupQuarantine", new XAttribute("groupId", key), new XAttribute("actor", actor), new XAttribute("utc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture))));

            if(!authorized())
            {
                throw new UnauthorizedAccessException("隔離權限已失效。");
            }
            ResultRepository.MoveDirectoryAtomic(source, Path.Combine(Aborted, key));
            AppLog.For("Audit", "MultiCameraGroup", "GROUP_QUARANTINE").ForContext("GroupId", groupId).Information("管理員 {Actor} 隔離未完成群組（無正式判定）", actor);
        }

        private sealed record Member(string Camera, Guid RequestId, Guid RecipeId, int RecipeVersion, string RecipeHash, string Source);

        private sealed record Plan(Guid GroupId, string Serial, string Lot, string Actor, DateTimeOffset StartedUtc, Member[] Members);

        private sealed record Evidence(string            Relative, long                                                                Bytes, string Sha256);
        private sealed record Verified(CameraGroupResult Result,   Dictionary<Guid, (string Directory, ResultFileCodec.Stored Stored)> Records);
    }
}
