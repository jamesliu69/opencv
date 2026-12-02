using System.Drawing.Imaging;
using System.Globalization;
using System.Xml;
using VisionPro.Security;

namespace VisionPro
{
    internal static class ArtifactRetentionVerification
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
            catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or XmlException)
            {
                return;
            }
            throw new InvalidOperationException(message);
        }

        /// <summary>驗證工件封存、持久日標記、中斷復原、稽核及資料根備份還原。</summary>
        internal static void Run(string testRoot)
        {
            string fixture = Path.Combine(testRoot, "artifact-retention-" + Guid.NewGuid().ToString("N"));
            string root    = Path.Combine(fixture,  "source");
            Directory.CreateDirectory(root);
            var    security = new SecurityStore(Path.Combine(root, "Config", "Users.xml"));
            string password = Guid.NewGuid().ToString("N") + "!Aa1";
            security.CreateFirstAdministrator("fixture-admin", password);
            var session = security.Login("fixture-admin", password)!;
            bool Authorized() => security.IsAuthorized(session, SecurityPermission.ManageUsers);
            bool ready = true;
            void Audit(string action, string target, string outcome) => security.Audit(session, action, target, outcome);
            var    recipeRepository = new RecipeRepository(Path.Combine(root, "Recipes"));
            var    tool             = new InspectionTool(Guid.NewGuid(), "fixture-bright", ToolKind.Bright, true, null, 200, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var    recipe           = recipeRepository.Publish(new Recipe(Guid.NewGuid(), 1, "Fixture", "TEST", [tool]), null);
            byte[] raw;

            using(var bitmap = new Bitmap(3, 2, PixelFormat.Format24bppRgb))
                using(var stream = new MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Png);
                    raw = stream.ToArray();
                }
            string resultRoot = Path.Combine(root, "Results");
            var    repository = new ResultRepository(resultRoot);
            var    clock      = new FixtureClock(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
            var    store      = new ArtifactRetentionPolicyStore(root, clock);
            Require(store.Load() == ArtifactRetentionPolicy.Default, "預設應永久保留熱檔");

            InspectionRecord Make(InspectionStatus status, int age, string serial)
            {
                DateTimeOffset timestamp = clock.Now.AddDays(-age);
                Guid           id        = Guid.NewGuid(), trigger = Guid.NewGuid();
                var            result    = new ToolResult(tool.Id, "fixture-bright", status, 1, "fixture", []) { Measurements                                                                                                            = [new ImageMeasurement("Mean", 42, "DN")] };
                var            record    = new InspectionRecord(id, serial, "LOT", timestamp, recipe.Recipe.Id, recipe.Recipe.Version, recipe.Hash, "fixture.png", ResultFileCodec.Hash(raw), status, 2, "fixture", [result]) { CameraId = "offline-file", TriggerId = trigger, Frame = new FrameMetadata("offline-file", Guid.NewGuid(), trigger, id, timestamp, FramePixelFormat.Bgr24, 3, 2, 9) };
                repository.Insert(record, raw, raw);
                return record;
            }

            var oldOk           = Make(InspectionStatus.OK, 400, "old-ok");
            var oldNg           = Make(InspectionStatus.NG, 400, "old-ng");
            var recentOk        = Make(InspectionStatus.OK, 10,  "recent-ok");
            var recentNg        = Make(InspectionStatus.NG, 10,  "recent-ng");
            var today           = Make(InspectionStatus.OK, 0,   "today");
            var pending         = Make(InspectionStatus.OK, 401, "mes-pending");
            var sameDay         = Make(InspectionStatus.NG, 401, "mes-other");
            var protectedRecord = Make(InspectionStatus.OK, 402, "protected");
            var staleMes        = Make(InspectionStatus.OK, 403, "stale-mes");
            var cutoffEqual     = Make(InspectionStatus.OK, 7,   "cutoff-equal");
            var whole           = new RetentionPolicyStore(Path.Combine(root, "Config"));
            whole.Save(new RetentionPolicy(0, 0, [protectedRecord.RequestId]));
            var settings = new MesSettingsStore(root).Save(new MesSettings("fixture", "http://127.0.0.1:59999/results", 1000, 1, 0));
            var mes      = new MesAdapter(root, repository);
            _ = mes.EnqueueCommitted(pending.RequestId, settings);
            var defaultPreview = repository.PreviewArtifacts(store, Authorized, () => ready);
            Require(defaultPreview.EligibleCount == 0, "預設永久政策仍封存");
            var policy = ArtifactRetentionPolicy.Suggested;
            Reject(() => store.Save(policy, store.Load(), () => false, () => ready, Audit), "未授權變更政策");
            store.Save(policy, store.Load(), Authorized, () => ready, Audit);
            Require(new ArtifactRetentionPolicyStore(root).Load() == policy, "XML 往返不一致");
            var preview = repository.PreviewArtifacts(store, Authorized, () => ready);
            bool Eligible(ResultRepository.ArtifactRetentionPreview p, InspectionRecord record, string name) => p.Items.Single(i => i.RequestId == record.RequestId && Path.GetFileName(i.RelativePath) == name).Eligible;
            Require(Eligible(preview, recentOk, "Source.png") && !Eligible(preview, recentNg, "Source.png") && !Eligible(preview, recentOk, "Inspection.csv") && !Eligible(preview, cutoffEqual, "Source.png") && !Eligible(preview, today, "Source.png") && Eligible(preview, oldNg, "Source.png") && !Eligible(preview, pending, "Source.png") && !Eligible(preview, pending, "Inspection.csv") && !Eligible(preview, protectedRecord, "Source.png"), "獨立 OK/NG/CSV 天數或保護錯誤");
            string Day(InspectionRecord record) => record.Timestamp.ToUniversalTime().ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
            Require(preview.Items.Any(i => i.RequestId is null && i.RelativePath == Day(oldOk) + "/Inspection.csv" && i.Eligible) && preview.Items.Any(i => i.RequestId is null && i.RelativePath == Day(pending) + "/Inspection.csv" && !i.Eligible), "日 CSV 未依完整日 MES 保護");
            Reject(() => repository.ApplyArtifacts(store, preview, Authorized, () => ready, false, Audit), "未確認可封存");
            ready = false;
            Reject(() => repository.ApplyArtifacts(store, preview, Authorized, () => ready, true, Audit), "非維護邊界可封存");
            ready = true;
            _     = mes.EnqueueCommitted(staleMes.RequestId, settings);
            var stale = repository.ApplyArtifacts(store, preview, Authorized, () => ready, true, Audit);
            Require(!stale.Completed && stale.Archived.Count == 0, "MES 預覽後新增 pending 仍封存");
            preview = repository.PreviewArtifacts(store, Authorized, () => ready);
            string PathFor(ResultRepository.ArtifactRetentionItem item) => Path.Combine(resultRoot, Path.Combine(item.RelativePath.Split('/')));
            var expected       = preview.Items.Where(i => i.Eligible).ToDictionary(i => i.RelativePath, i => File.ReadAllBytes(PathFor(i)), StringComparer.Ordinal);
            var recordMetadata = Directory.EnumerateFiles(resultRoot, "Record.xml", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(resultRoot, "Manifest.xml", SearchOption.AllDirectories)).ToDictionary(x => x, File.ReadAllBytes, StringComparer.Ordinal);

            var interrupted = repository.ApplyArtifacts(store, preview, Authorized, () => ready, true, (action, target, outcome) =>
            {
                string relative = target.Split(';')[0];

                if(action == "ArtifactRetentionFile" && outcome == "ArchiveVerified" && relative.Count(c => c == '/') == 3 && relative.EndsWith("/Measurements.csv", StringComparison.Ordinal))
                {
                    throw new IOException("fixture interrupted after both daily CSV archives were published");
                }
                Audit(action, target, outcome);
            });
            Require(!interrupted.Completed && interrupted.Archived.Count == expected.Count - 1, "日 CSV ZIP 已發布時的封存中斷未留下可驗證的逐檔結果");
            var duplicates = expected.Keys.Select(p => Path.Combine(resultRoot, Path.Combine(p.Split('/')))).Where(p => File.Exists(p) && File.Exists(RetainedArtifact.ArchivePath(p))).ToArray();
            Require(duplicates.Length == 1, "中斷後原檔未保留或未留下已驗證 ZIP");
            var duplicate = RetainedArtifact.Inspect(duplicates[0]);
            Require(duplicate.State == RetainedArtifact.State.RetainedWithHotCopy, "雙份狀態不符");
            string evidence = Path.Combine(resultRoot, "_recovery", RetainedArtifact.StagePrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(evidence);
            File.WriteAllText(Path.Combine(evidence, "Artifact.zip"), "synthetic interrupted staging evidence");
            var reopened = new ResultRepository(resultRoot);
            reopened.CheckHealth();
            Require(!Directory.Exists(evidence) && Directory.EnumerateDirectories(Path.Combine(resultRoot, "_recovery"), "ArtifactEvidence-*").Any(p => File.Exists(Path.Combine(p, "Artifact.zip"))) && File.Exists(duplicates[0]), "復原遺失暫存證據或自動清理熱檔");
            preview = reopened.PreviewArtifacts(store, Authorized, () => ready);
            Require(preview.Items.Any(i => i.Snapshot?.State == RetainedArtifact.State.RetainedWithHotCopy && i.Eligible), "復原後雙份狀態不可確認");
            int remaining = preview.EligibleCount;
            var report = reopened.ApplyArtifacts(store, preview, Authorized, () => ready, true, Audit);
            Require(report.Completed && report.Archived.Count == remaining, "封存失敗：" + report.Failure);

            foreach(var pair in expected)
            {
                string path = Path.Combine(resultRoot, Path.Combine(pair.Key.Split('/')));
                Require(!File.Exists(path) && File.Exists(RetainedArtifact.ArchivePath(path)) && RetainedArtifact.ReadBytes(path).SequenceEqual(pair.Value), "原始檔案位元組不一致：" + pair.Key);
            }
            Require(recordMetadata.All(p => File.ReadAllBytes(p.Key).SequenceEqual(p.Value)),                                                                                                                                                                          "正式 XML 或 Manifest 被改寫");
            Require(reopened.Count(new ResultRepository.Filter()).Total == 10 && reopened.ReadSource(oldOk.RequestId)!.SequenceEqual(raw) && reopened.ReadOverlay(oldOk.RequestId)!.SequenceEqual(raw) && reopened.ReadSource(recentNg.RequestId)!.SequenceEqual(raw), "歷史查詢或影像讀取失敗");
            ResultRepository.RecordArtifactStates oldState    = reopened.GetArtifactRetentionStates(oldOk.RequestId)!;
            ResultRepository.RecordArtifactStates recentState = reopened.GetArtifactRetentionStates(recentOk.RequestId)!;
            Require(oldState.Source == RetainedArtifact.State.Retained && oldState.InspectionCsv == RetainedArtifact.State.Retained && oldState.MeasurementCsv == RetainedArtifact.State.Retained && recentState.Source == RetainedArtifact.State.Retained && recentState.InspectionCsv == RetainedArtifact.State.Hot, "retained 狀態未公開");
            reopened.CheckHealth();
            reopened.ExportCsv(Path.Combine(fixture, "export.csv"));
            Require(File.ReadAllText(Path.Combine(fixture, "export.csv")).Contains("old-ok"),                                                    "歷史 CSV export 遺失資料");
            Require(!reopened.PreviewRetention(new RetentionPolicy(1, 1), clock.Now).Items.Single(i => i.RequestId == oldOk.RequestId).Eligible, "整筆 purge 可破壞已封存資料");
            InspectionRecord backdated = oldOk with { RequestId = Guid.NewGuid(), TriggerId = Guid.NewGuid() };
            backdated = backdated with { Frame = backdated.Frame! with { RequestId = backdated.RequestId, TriggerId = backdated.TriggerId!.Value } };
            Reject(() => reopened.Insert(backdated, raw, null), "已封存日可直接背日期追加");
            Require(reopened.Query(new ResultRepository.Filter(RequestId: backdated.RequestId)).Count == 0, "拒絕追加仍發布紀錄");
            Make(InspectionStatus.OK, 0, "today-after");
            reopened.CheckHealth();
            string archive = Path.Combine(fixture, "data-root.zip");
            _ = DataRootBackup.Create(root, archive, Authorized, () => ready);
            string restoredRoot = Path.Combine(fixture, "restored");
            _ = DataRootBackup.Restore(archive, restoredRoot, Authorized, () => ready);
            ResultRepository restored = new(Path.Combine(restoredRoot, "Results"));
            restored.CheckHealth();
            Require(restored.Count(new ResultRepository.Filter()).Total == 11 && restored.ReadSource(oldNg.RequestId)!.SequenceEqual(raw) && restored.GetArtifactRetentionStates(oldNg.RequestId)!.Source == RetainedArtifact.State.Retained && new ArtifactRetentionPolicyStore(restoredRoot).Load() == policy, "全資料根 ZIP 還原封存或政策失敗");

            // Archive corruption must fail closed; original persisted XML and metadata remain unchanged.
            string sourcePath  = Path.Combine(resultRoot, Path.Combine(preview.Items.Single(i => i.RequestId == oldOk.RequestId && Path.GetFileName(i.RelativePath) == "Source.png").RelativePath.Split('/')));
            string corrupt     = RetainedArtifact.ArchivePath(sourcePath);
            byte[] originalZip = File.ReadAllBytes(corrupt);
            File.WriteAllBytes(corrupt, [1, 2, 3]);
            Reject(() => reopened.ReadSource(oldOk.RequestId), "損壞 ZIP 仍可讀取原圖");
            Reject(reopened.CheckHealth,                       "損壞 ZIP 仍通過健康");
            File.WriteAllBytes(corrupt, originalZip);
            reopened.CheckHealth();
            Require(mes.Get(pending.RequestId) is { Acknowledged: false } && reopened.GetArtifactRetentionStates(pending.RequestId)!.Source == RetainedArtifact.State.Hot && reopened.GetArtifactRetentionStates(sameDay.RequestId)!.Source == RetainedArtifact.State.Retained, "未確認 MES 內容受影響");
            AuditRecord[] auditEntries = AuditLog.ReadRecords(Path.Combine(root, "Config", "Users.audit.log")).ToArray();
            Require(auditEntries.Count(e => e.Action == "ArtifactRetentionFile" && e.Outcome == "Retained") == expected.Count, "正式逐檔稽核不完整");
            File.WriteAllText(Path.Combine(root, "Config", "ArtifactRetention.xml"), "<!DOCTYPE x [<!ENTITY y SYSTEM 'file:///invalid'>]><x>&y;</x>");
            Reject(() => store.Load(), "DTD 未禁止");
            Console.WriteLine("PASS artifact retention: independent policy, original bytes, manifest, day CSV, MES, crash evidence, audit, backup/restore, corruption");
        }

        internal static void VerifyUi(string testRoot)
        {
            string root = Path.Combine(testRoot, "artifact-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            ResultRepository              repository = new(Path.Combine(root, "Results"));
            ArtifactRetentionPolicyStore  store      = new(root);
            using ArtifactRetentionDialog dialog     = new(repository, store, () => true, () => true, (_, _, _) => { });
            Require(dialog.Controls.Find("_okDays", true).Single() is NumericUpDown { Value: 0 } && !dialog.Controls.Find("_archive", true).Single().Enabled, "UI 預設不安全");
            Reject(() => new ArtifactRetentionDialog(repository, store, () => false, () => true, (_, _, _) => { }), "未授權可開啟封存 UI");
        }

        private sealed class FixtureClock(DateTimeOffset now) : TimeProvider
        {
            internal        DateTimeOffset Now         { get; } = now;
            public override DateTimeOffset GetUtcNow() => Now;
        }
    }
}
