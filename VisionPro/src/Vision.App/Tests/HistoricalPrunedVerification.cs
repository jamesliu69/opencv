using System.Drawing.Imaging;
using System.Globalization;
using VisionPro.Security;

namespace VisionPro
{
    /// <summary>Verifies historical metadata only. No product path may create a pruned marker or delete an original image.</summary>
    internal static class HistoricalPrunedVerification
    {
        internal static void Run(string testRoot)
        {
            string fixture = Path.Combine(testRoot, "historical-pruned-" + Guid.NewGuid().ToString("N"));
            string root    = Path.Combine(fixture,  "source");
            Directory.CreateDirectory(root);
            var    security = new SecurityStore(Path.Combine(root, "Config", "Users.xml"));
            string password = Guid.NewGuid().ToString("N") + "!Aa1";
            security.CreateFirstAdministrator("fixture-admin", password);
            var session = security.Login("fixture-admin", password)!;
            bool Authorized()                                        => security.IsAuthorized(session, SecurityPermission.ManageUsers);
            void Audit(string action, string target, string outcome) => security.Audit(session, action, target, outcome);
            var    recipes = new RecipeRepository(Path.Combine(root, "Recipes"));
            var    tool    = new InspectionTool(Guid.NewGuid(), "Bright", ToolKind.Bright, true, null, 200, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var    recipe  = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "Historical fixture", "TEST", [tool]), null);
            byte[] raw;

            using(var bitmap = new Bitmap(3, 2, PixelFormat.Format24bppRgb))
                using(var stream = new MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Png);
                    raw = stream.ToArray();
                }
            var now        = DateTimeOffset.UtcNow;
            var repository = new ResultRepository(Path.Combine(root, "Results"));

            InspectionRecord Insert(InspectionStatus status, string serial)
            {
                Guid           id        = Guid.NewGuid(), trigger = Guid.NewGuid();
                DateTimeOffset timestamp = now.AddDays(-400);
                var            record    = new InspectionRecord(id, serial, "LOT", timestamp, recipe.Recipe.Id, recipe.Recipe.Version, recipe.Hash, "fixture.png", ResultFileCodec.Hash(raw), status, 1, "fixture", []) { CameraId = "offline-file", TriggerId = trigger, Frame = new FrameMetadata("offline-file", Guid.NewGuid(), trigger, id, timestamp, FramePixelFormat.Bgr24, 3, 2, 9) };
                repository.Insert(record, raw, raw);
                return record;
            }

            string DirectoryOf(InspectionRecord record) => Directory.EnumerateFiles(Path.Combine(root, "Results"), "Record.xml", SearchOption.AllDirectories).Select(Path.GetDirectoryName).Single(path => Path.GetFileName(path)!.EndsWith(record.RequestId.ToString("N"), StringComparison.Ordinal))!;

            void Mark(string directory, params string[] names)
            {
                string path = Path.Combine(directory, "Manifest.xml");
                var    xml  = ResultFileCodec.ReadXml(path);

                foreach(string name in names)
                {
                    var file = xml.Elements("File").Single(e => (string?)e.Attribute("name") == name);
                    file.SetAttributeValue("pruned",   "true");
                    file.SetAttributeValue("prunedAt", now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                }

                // Only synthesize historical evidence in this unique isolated fixture.
                File.WriteAllBytes(path, RecipeXml.Serialize(xml));
            }

            var    missing    = Insert(InspectionStatus.OK, "pruned-missing");
            var    retained   = Insert(InspectionStatus.NG, "pruned-still-present");
            var    ordinary   = Insert(InspectionStatus.OK, "ordinary");
            string missingDir = DirectoryOf(missing), retainedDir = DirectoryOf(retained), ordinaryDir = DirectoryOf(ordinary);
            Mark(missingDir, "Source.png", "Overlay.png");
            File.Delete(Path.Combine(missingDir, "Source.png"));
            File.Delete(Path.Combine(missingDir, "Overlay.png"));
            Mark(retainedDir, "Source.png", "Overlay.png");
            var before = Directory.EnumerateFiles(missingDir).ToDictionary(path => Path.GetFileName(path)!, File.ReadAllBytes);
            repository.CheckHealth();
            Require(repository.GetArtifactRetentionStates(missing.RequestId)!.Source  == RetainedArtifact.State.Pruned && repository.ReadSource(missing.RequestId) is null              && repository.ReadOverlay(missing.RequestId) is null,              "歷史 pruned 原圖缺檔語義錯誤。");
            Require(repository.GetArtifactRetentionStates(retained.RequestId)!.Source == RetainedArtifact.State.Hot    && repository.ReadSource(retained.RequestId)!.SequenceEqual(raw) && repository.ReadOverlay(retained.RequestId)!.SequenceEqual(raw), "pruned 標記不得隱藏仍可驗證的影像。");
            var history = new HistoryReviewService(repository, recipes, new Runtime(repository));
            var details = history.LoadAsync(missing.RequestId).GetAwaiter().GetResult();
            Require(details.Record.RequestId == missing.RequestId && details.Record.SourceHash == missing.SourceHash && details.SourceBytes is null && details.OverlayBytes is null && !details.CanReplay && details.ReplayBlockedReason!.Contains("禁止重檢"), "歷史回顧未保留追溯或未禁止重檢。");
            Reject<InvalidOperationException>(() => history.ReplayAsync(missing.RequestId, TimeSpan.FromSeconds(2)).GetAwaiter().GetResult().Dispose(), "已修剪原圖可重檢。");
            var purge = repository.PreviewRetention(new RetentionPolicy(1, 1), now);
            Require(!purge.Items.Single(x => x.RequestId == missing.RequestId).Eligible && !purge.Items.Single(x => x.RequestId == retained.RequestId).Eligible, "整筆清除未保護歷史 pruned。");
            var artifactStore = new ArtifactRetentionPolicyStore(root);
            artifactStore.Save(new ArtifactRetentionPolicy(1, 1, 0, 0), artifactStore.Load(), Authorized, () => true, Audit);
            var preview = repository.PreviewArtifacts(artifactStore, Authorized, () => true);
            var item    = preview.Items.Single(i => i.RequestId == missing.RequestId && Path.GetFileName(i.RelativePath) == "Source.png");
            Require(!item.Eligible && item.Snapshot is null && item.Reason.Contains("歷史影像已修剪"),                                                "缺失 pruned 原圖誤列為可封存。");
            Require(preview.Items.Single(i => i.RequestId == retained.RequestId && Path.GetFileName(i.RelativePath) == "Source.png").Eligible, "仍在的 pruned 原圖無法由現行無損封存保護。");
            Require(before.All(x => File.ReadAllBytes(Path.Combine(missingDir, x.Key!)).SequenceEqual(x.Value)),                               "讀取／預覽修改正式歷史紀錄。");
            string ordinarySource = Path.Combine(ordinaryDir, "Source.png");
            File.Delete(ordinarySource);
            Reject<IOException>(() => repository.ReadSource(ordinary.RequestId),                      "未標記缺檔未拒絕讀取。");
            Reject<IOException>(() => repository.CheckHealth(),                                       "未標記缺檔通過健康檢查。");
            Reject<IOException>(() => history.LoadAsync(ordinary.RequestId).GetAwaiter().GetResult(), "未標記缺檔通過歷史回顧。");
            File.WriteAllBytes(ordinarySource, raw);
            string retainedSource = Path.Combine(retainedDir, "Source.png");
            File.WriteAllBytes(retainedSource, [1, 2, 3]);
            Reject<InvalidDataException>(() => repository.ReadSource(retained.RequestId), "pruned 標記掩蓋仍存在的損壞原圖。");
            Reject<InvalidDataException>(repository.CheckHealth,                          "損壞 pruned 原圖通過健康檢查。");
            File.WriteAllBytes(retainedSource, raw);
            repository.CheckHealth();

            // Archive actual remaining bytes through the only product maintenance route.
            preview = repository.PreviewArtifacts(artifactStore, Authorized, () => true);
            var report = repository.ApplyArtifacts(artifactStore, preview, Authorized, () => true, true, Audit);
            Require(report.Completed && report.Archived.Count == 2 && repository.GetArtifactRetentionStates(retained.RequestId)!.Source == RetainedArtifact.State.Retained && repository.ReadSource(retained.RequestId)!.SequenceEqual(raw) && repository.GetArtifactRetentionStates(missing.RequestId)!.Source == RetainedArtifact.State.Pruned, "歷史 pruned 與無損封存互操作失敗：" + report.Failure);
            string zip = Path.Combine(fixture, "snapshot.zip");
            _ = DataRootBackup.Create(root, zip, Authorized, () => true);
            string restored = Path.Combine(fixture, "restored");
            _ = DataRootBackup.Restore(zip, restored, Authorized, () => true);
            var restoredRepository = new ResultRepository(Path.Combine(restored, "Results"));
            restoredRepository.CheckHealth();
            Require(restoredRepository.Count(new ResultRepository.Filter()).Total == 3 && restoredRepository.GetArtifactRetentionStates(missing.RequestId)!.Source == RetainedArtifact.State.Pruned && restoredRepository.ReadSource(missing.RequestId) is null && restoredRepository.ReadSource(retained.RequestId)!.SequenceEqual(raw), "備份還原遺失歷史保留狀態。");
            Console.WriteLine("PASS HistoricalPruned: explicit historical absence, existing-byte hash checks, purge protection, replay denial, lossless archival, backup/restore");
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static void Reject<T>(Action action, string message) where T : Exception
        {
            try
            {
                action();
            }
            catch(T)
            {
                return;
            }
            throw new InvalidOperationException(message);
        }
    }
}
