using Serilog;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using VisionPro.Security;

namespace VisionPro
{
    internal static class DataRootBackupVerification
    {
        /// <summary>驗證完整資料根 ZIP、授權、解壓界線、原子還原與損壞拒絕。</summary>
        internal static void Run(string testRoot)
        {
            var    originalLogger = Log.Logger;
            string directory      = Path.Combine(testRoot,  "data-root-backup-" + Guid.NewGuid().ToString("N"));
            string root           = Path.Combine(directory, "source");
            Directory.CreateDirectory(root);
            var          security = new SecurityStore(Path.Combine(root, "Config", "Users.xml"));
            const string password = "Fixture-Only-Password-123";
            security.CreateFirstAdministrator("fixture-admin", password);
            var session = security.Login("fixture-admin", password)!;
            Require(security.IsAuthorized(session, SecurityPermission.ManageUsers), "fixture administrator");
            var retention = new RetentionPolicyStore(Path.Combine(root, "Config"));
            retention.Save(new RetentionPolicy(0, 0));
            var recipes = new RecipeRepository(Path.Combine(root, "Recipes"));
            var tool    = new InspectionTool(Guid.NewGuid(), "Bright", ToolKind.Bright, true, null, 200, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var recipe  = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "Backup fixture", "TEST", [tool]), null);
            recipes.SaveDraft(recipe.Recipe, null);
            byte[] raw;

            using(var bitmap = new Bitmap(3, 2, PixelFormat.Format24bppRgb))
                using(var stream = new MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Png);
                    raw = stream.ToArray();
                }
            DateTimeOffset now     = DateTimeOffset.UtcNow;
            Guid           request = Guid.NewGuid(), trigger = Guid.NewGuid();
            var            record  = new InspectionRecord(request, "SN-001", "LOT-001", now, recipe.Recipe.Id, recipe.Recipe.Version, recipe.Hash, "fixture.png", ResultFileCodec.Hash(raw), InspectionStatus.OK, 1, "fixture", []) { CameraId = "offline-file", TriggerId = trigger, Frame = new FrameMetadata("offline-file", Guid.NewGuid(), trigger, request, now, FramePixelFormat.Bgr24, 3, 2, 9) };
            var            results = new ResultRepository(Path.Combine(root, "Results"));
            results.Insert(record, raw, null);
            results.CheckHealth();
            var calibration = new CalibrationRepository(Path.Combine(root, "Calibration"));
            var cameraModel = new CalibrationModel(640, 480, 9, 6, 20, [500, 0, 320, 0, 500, 240, 0, 0, 1], [0, 0, 0, 0, 0], .1, [.1, .1, .1, .1, .1]);
            var cal         = calibration.Publish(Guid.NewGuid(), "Fixture", "fixture-admin", now, now.AddDays(1), cameraModel, Enumerable.Range(0, 5).Select(i => new CalibrationSample($"board{i}.png", ResultFileCodec.Hash([(byte)i]), .1)).ToArray());
            var planarPath  = Path.Combine(root, "PlanarCalibration");
            Directory.CreateDirectory(planarPath);

            // Actual AI model fixture authored by existing offline verification.
            string onnx = Path.Combine(directory, "fixture.onnx");
            File.WriteAllBytes(onnx, AiVerification.FlattenModel(1, 1, 2));
            var models = new AiModelRepository(Path.Combine(root, "AI"));
            var model  = models.Import(Guid.NewGuid(), "Fixture", "fixture-admin", "Self-authored fixture", onnx, new AiModelSettings("pixels", "scores", 2, 1, 1, 1f / 255, 0, AiOutputKind.Logits, "dark\nlight"));
            new CameraSettingsStore(root).Save(new CameraSettings("offline-file", CameraMode.SimulatorFile, Path.Combine(directory, "fixture.png"), 1000));
            var mesSettings = new MesSettingsStore(root).Save(new MesSettings("fixture", "http://127.0.0.1:59999/results", 1000, 1, 0));
            var mes         = new MesAdapter(root, results);
            _ = mes.EnqueueCommitted(request, mesSettings);
            string requests = Path.Combine(root, "Recovery", "Requests");

            using(var journal = new InspectionRequestJournal(requests))
            {
                journal.Claim(request, "fixture");
                journal.Complete(request, new InspectionProtocolReply(1, request, "Done", new InspectionProtocolResult(request, InspectionStatus.OK, "fixture"), null, false));
                Require(journal.Acknowledge(request), "fixture ACK");
            }
            string logs = Path.Combine(root, "Logs", "Application");
            Directory.CreateDirectory(logs);
            string log = Path.Combine(logs, "Application-fixture.txt");
            File.WriteAllText(log, "Synthetic log for backup verification.");
            Directory.CreateDirectory(Path.Combine(root, "Licenses"));
            byte[] license;

            using(ECDsa issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            {
                LicenseClaims claims = new(Guid.NewGuid(), LicenseEdition.Professional, now, now.AddDays(1), [LicenseFeature.Inspect]);
                license = OfflineLicense.EncodeDocument(claims, issuer.SignData(OfflineLicense.EncodePayload(claims), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            }
            File.WriteAllBytes(Path.Combine(root,                              "Licenses", "License.xml"), license);
            string                   archive         = Path.Combine(directory, "backup.zip");
            string                   applicationLock = Path.Combine(root,      "Application.lock");
            using FileStream         runtimeLease    = new(applicationLock, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            DataRootBackup.Inventory preview         = DataRootBackup.Preview(root, () => true, () => true);
            Require(preview.Items.Any(x => x.Path  == "Config/Users.xml") && preview.Items.Any(x => x.Path == "Licenses/License.xml") && preview.Items.Any(x => x.Path == "PlanarCalibration" && x.Directory), "完整清單缺少敏感資料或空目錄");
            Require(!preview.Items.Any(x => x.Path == "Application.lock"),                                                                                                                                     "執行程序鎖不應進入備份");
            Reject(() => DataRootBackup.Create(root, archive, () => false, () => true),  "非管理員可備份");
            Reject(() => DataRootBackup.Create(root, archive, () => true,  () => false), "運行中可備份");

            using(FileStream locked = new(log, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                Reject(() => DataRootBackup.Create(root, archive, () => true, () => true), "正在寫入的 Log 可備份");
            }
            Require(!File.Exists(archive), "失敗後發布 ZIP");
            int checkpoint = 0;

            Reject(() => DataRootBackup.Create(root, archive, () => true, () =>
            {
                if(++checkpoint == 2)
                {
                    File.AppendAllText(log, " changed");
                }
                return true;
            }), "來源於掃描後變更仍可備份");
            Require(!File.Exists(archive), "變更後發布 ZIP");
            File.WriteAllText(log, "Synthetic log for backup verification.");
            DataRootBackup.Inventory backup    = DataRootBackup.Create(root, archive, () => true, () => true);
            DataRootBackup.Inventory inspected = DataRootBackup.Inspect(archive, () => true);
            Require(backup.Items.SequenceEqual(preview.Items) && inspected.Items.SequenceEqual(backup.Items), "清單或 SHA-256 不一致");
            Require(DataRootBackup.Preview(root, () => true, () => true).Items.SequenceEqual(preview.Items),  "備份改變來源資料");
            Reject(() => DataRootBackup.Create(root, archive, () => true, () => true), "覆蓋既有 ZIP");
            string restored = Path.Combine(directory, "restored");
            Reject(() => DataRootBackup.Restore(archive, restored, () => false, () => true), "非管理員可還原");
            Require(!Directory.Exists(restored), "拒絕後建立還原目錄");
            DataRootBackup.Inventory restore = DataRootBackup.Restore(archive, restored, () => true, () => true);
            Require(restore.Items.SequenceEqual(backup.Items)                && DataRootBackup.Preview(restored, () => true, () => true).Items.SequenceEqual(backup.Items), "還原內容不完整");
            Require(!File.Exists(Path.Combine(restored, "Application.lock")) && File.Exists(applicationLock),                                                               "還原包含 runtime lock 或修改來源鎖");
            string tooLarge = Path.Combine(directory, "restore-too-large");
            Reject(() => DataRootBackup.Restore(archive, tooLarge, () => true, () => true, maximumBytes: 1, freeBytes: _ => long.MaxValue), "完整資料根 ZIP 超過注入總量上限仍解壓");
            Require(!Directory.Exists(tooLarge), "完整資料根總量上限拒絕後仍發布還原目錄");
            string noSpace = Path.Combine(directory, "restore-no-space");
            Reject(() => DataRootBackup.Restore(archive, noSpace, () => true, () => true, freeBytes: _ => 0), "完整資料根還原未檢查目的磁碟保留空間");
            Require(!Directory.Exists(noSpace), "完整資料根磁碟空間不足仍發布還原目錄");
            Reject(() => DataRootBackup.Restore(archive, restored, () => true, () => true), "覆蓋既有目錄");
            VerifyJunctionIsolation(directory, root, archive);
            ResultRepository restoredResults = new(Path.Combine(restored, "Results"));
            restoredResults.CheckHealth();
            Require(restoredResults.Query(new ResultRepository.Filter(RequestId: request)).Single().RecipeHash == recipe.Hash && restoredResults.ReadSource(request)!.SequenceEqual(raw), "檢測資料還原失敗");
            Reject(() => restoredResults.Insert(record, raw, null), "還原遺失去重");
            Require(new RecipeRepository(Path.Combine(restored, "Recipes")).LoadPublished(recipe.Recipe.Id, recipe.Recipe.Version).Hash == recipe.Hash && new CalibrationRepository(Path.Combine(restored, "Calibration")).Load(cal.Id, cal.Version).Id == cal.Id && new AiModelRepository(Path.Combine(restored, "AI")).Load(model.Id, model.Version).Sha256 == model.Sha256 && new MesAdapter(restored, restoredResults).Get(request) is not null && File.ReadAllBytes(Path.Combine(restored, "Licenses", "License.xml")).SequenceEqual(license), "配方/校正/AI/MES/授權還原失敗");
            Require(new SecurityStore(Path.Combine(restored, "Config", "Users.xml")).Login("fixture-admin", password) is not null,                                                                                                                                                                                                                                                                                                                                                                                                                  "帳號無法還原登入");

            // Archive content corruption and an added path traversal entry must be rejected before publishing.
            string tampered = Path.Combine(directory, "tampered.zip");
            File.Copy(archive, tampered);

            using(ZipArchive zip = ZipFile.Open(tampered, ZipArchiveMode.Update))
            {
                ZipArchiveEntry entry  = zip.GetEntry("Data/Logs/Application/Application-fixture.txt")!;
                using Stream    stream = entry.Open();
                stream.SetLength(0);
                stream.WriteByte(1);
            }
            Reject(() => DataRootBackup.Inspect(tampered, () => true), "ZIP 損壞未偵測");
            string traversal = Path.Combine(directory, "traversal.zip");
            File.Copy(archive, traversal);

            using(ZipArchive zip = ZipFile.Open(traversal, ZipArchiveMode.Update))
            {
                zip.CreateEntry("../escape.txt");
            }
            string invalidTarget = Path.Combine(directory, "invalid");
            Reject(() => DataRootBackup.Restore(traversal, invalidTarget, () => true, () => true), "ZIP 路徑越界未拒絕");
            Require(!Directory.Exists(invalidTarget) && !File.Exists(Path.Combine(directory, "escape.txt")), "非法 ZIP 寫入目的地");
            string corrupt = Directory.GetFiles(Path.Combine(root, "Recipes", "published"), "*.xml", SearchOption.AllDirectories).Single();
            byte[] before  = File.ReadAllBytes(corrupt);

            try
            {
                File.AppendAllText(corrupt, "corrupt");
                Reject(() => DataRootBackup.Create(root, Path.Combine(directory, "bad-recipe.zip"), () => true, () => true), "損壞配方仍可建立完整備份");
            }
            finally
            {
                File.WriteAllBytes(corrupt, before);
            }
            string pending = Path.Combine(root, "Results", "_pending", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(pending);
            Reject(() => DataRootBackup.Create(root, Path.Combine(directory, "pending.zip"), () => true, () => true), "未提交交易可備份");
            Require(Directory.Exists(pending), "備份擅自復原或刪除未提交交易");
            Directory.Delete(pending);

            using(InspectionRequestJournal journal = new(requests))
            {
                journal.Claim(Guid.NewGuid(), "unfinished");
            }
            Reject(() => DataRootBackup.Create(root, Path.Combine(directory, "unfinished.zip"), () => true, () => true), "未完成通訊日誌可備份");
            Require(ReferenceEquals(originalLogger, Log.Logger), "備份測試不得替換或關閉全域 Log");
            Console.WriteLine("PASS DataRootBackup: complete ZIP, repository validation, accounts, license bytes, before/after, locks, tamper, traversal, no overwrite");
        }

        private static void VerifyJunctionIsolation(string fixture, string root, string archive)
        {
            string outside = Path.Combine(fixture, "junction-target");
            Directory.CreateDirectory(outside);
            string sentinel = Path.Combine(outside, "sentinel.txt");
            File.WriteAllText(sentinel, "fixture");

            void Check(string name, string target, Action<string> action)
            {
                string        link    = Path.Combine(fixture, name);
                using Process process = Process.Start(new ProcessStartInfo { FileName = "cmd.exe", Arguments = $"/d /c mklink /J \"{link}\" \"{target}\"", UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("無法建立隔離 junction fixture");
                process.WaitForExit();
                Require(process.ExitCode == 0 && (File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, "junction fixture 建立失敗");

                try
                {
                    try
                    {
                        action(link);
                    }
                    catch(InvalidDataException ex) when(ex.Message.Contains("重新解析點", StringComparison.Ordinal))
                    {
                        return;
                    }
                    throw new InvalidOperationException("完整備份／還原未拒絕 junction：" + name);
                }
                finally
                {
                    Directory.Delete(link);
                }
            }

            string blockedArchive = Path.Combine(fixture, "junction-source.zip");
            Check("junction-source",        root,    link => DataRootBackup.Create(link, blockedArchive, () => true, () => true));
            Check("junction-destination",   outside, link => DataRootBackup.Restore(archive, Path.Combine(link, "restored"), () => true, () => true));
            Check("junction-backup-parent", outside, link => DataRootBackup.Create(root, Path.Combine(link,     "backup.zip"), () => true, () => true));
            Require(!File.Exists(blockedArchive) && File.ReadAllText(sentinel) == "fixture" && Directory.EnumerateFileSystemEntries(outside).SequenceEqual(new[] { sentinel }), "junction 拒絕後仍寫入外部目錄");
        }

        internal static void VerifyUi(string testRoot)
        {
            ILogger            originalLogger = Log.Logger;
            using BackupDialog dialog         = new(testRoot, () => true, () => true);
            dialog.CreateControl();
            dialog.PerformLayout();
            Control Find(string name) => dialog.Controls.Find(name, true).Single();
            Require(!Find("_backup").Enabled && !Find("_restore").Enabled && Find("_preview").Enabled, "敏感操作預設啟用");
            ((CheckBox)Find("_sensitive")).Checked = true;
            Require(Find("_backup").Enabled && Find("_restore").Enabled, "明確同意後操作未啟用");
            using Bitmap bitmap = new(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(bitmap, dialog.ClientRectangle);
            Reject(() => new BackupDialog(testRoot, () => false, () => true),  "非管理員可開啟");
            Reject(() => new BackupDialog(testRoot, () => true,  () => false), "生產運行中可開啟");
            Require(ReferenceEquals(originalLogger, Log.Logger), "視窗初始化不得替換全域 Log");
            Console.WriteLine("PASS DataRootBackup UI: STA, sensitive consent, role and maintenance gates");
        }

        internal static void RunOcr(string testRoot, string trainedDataPath, string expectedSha256)
        {
            string directory = Path.Combine(testRoot,  "ocr-backup-" + Guid.NewGuid().ToString("N"));
            string root      = Path.Combine(directory, "source");
            Directory.CreateDirectory(root);

            using(FileStream stream = File.OpenRead(trainedDataPath))
            {
                Require(Convert.ToHexString(SHA256.HashData(stream)) == expectedSha256, "OCR 測試資料 SHA-256 不符");
            }
            SecurityStore security = new(Path.Combine(root, "Config", "Users.xml"));
            security.CreateFirstAdministrator("fixture-admin", "Fixture-Only-Password-123");
            _ = new ResultRepository(Path.Combine(root, "Results"));
            OcrDataRepository ocr       = new(Path.Combine(root, "OCR"));
            OcrDataVersion    version   = ocr.Import(trainedDataPath, "eng", "Local verification fixture; no redistribution", "QA");
            RecipeRepository  recipes   = new(Path.Combine(root, "Recipes"), ocr: ocr);
            InspectionTool    tool      = new(Guid.NewGuid(), "OCR", ToolKind.OcrText, true, null, 0, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3) { Ocr = new OcrInspectionLimits("eng", version.DataSha256, version.ManifestSha256, OcrLayout.Block, "LOT", .5, true) };
            PublishedRecipe   published = recipes.Publish(new Recipe(Guid.NewGuid(), 1, "OCR fixture", "TEST", [tool]), null);
            recipes.SaveDraft(published.Recipe, null);

            // 真實巢狀 ZIP 路徑超過 native MAX_PATH；資料根本身仍可由 Tesseract 直接開啟。
            string archiveDirectory = Path.Combine(directory, new string('a', 90), new string('b', 90));
            Directory.CreateDirectory(archiveDirectory);
            string archive      = Path.Combine(archiveDirectory, "full.zip");
            string relativeData = Path.Combine("OCR",            "eng", version.DataSha256, "eng.traineddata");
            Require(Path.Combine(root, relativeData).Length < 260 && archive.Length >= 260, "巢狀 OCR 備份測試未覆蓋長 ZIP／短資料根條件");
            IndustrialOcr.ValidateLanguageData(version.DataDirectory, version.Language, version.DataSha256);
            DataRootBackup.Inventory before   = DataRootBackup.Preview(root, () => true, () => true);
            DataRootBackup.Inventory snapshot = DataRootBackup.Create(root, archive, () => true, () => true);
            Require(snapshot.Items.Any(x => x.Path == $"OCR/eng/{version.DataSha256}/eng.traineddata" && x.Sha256 == expectedSha256), "完整備份未保存 OCR 資料及原始 hash");

            // 選擇原生仍可使用的目的地，但 GUID.restore 暫存必然超過 260。
            const string restorePrefix = "restored-";
            int          padding       = 250 - Path.Combine(directory, restorePrefix, relativeData).Length;
            Require(padding >= 0, "OCR 測試資料根過長，無法建立有效的邊界還原 fixture");
            string restored = Path.Combine(directory, restorePrefix + new string('r', padding));
            Require(Path.Combine(restored, relativeData).Length == 250 && Path.Combine(restored + "." + new string('0', 32) + ".restore", relativeData).Length >= 260, "還原暫存路徑測試未覆蓋 native 路徑限制");
            _ = DataRootBackup.Restore(archive, restored, () => true, () => true);
            OcrDataRepository restoredOcr = new(Path.Combine(restored, "OCR"));
            OcrDataVersion    loaded      = restoredOcr.Load("eng", version.DataSha256);
            Require(loaded.ManifestSha256 == version.ManifestSha256 && new RecipeRepository(Path.Combine(restored, "Recipes"), ocr: restoredOcr).LoadPublished(published.Recipe.Id, published.Recipe.Version).Hash == published.Hash, "OCR 版本或 Recipe 鎖定 manifest 遺失");
            IndustrialOcr.ValidateLanguageData(loaded.DataDirectory, loaded.Language, loaded.DataSha256);
            Require(DataRootBackup.Preview(root, () => true, () => true).Items.SequenceEqual(before.Items) && DataRootBackup.Preview(restored, () => true, () => true).Items.SequenceEqual(snapshot.Items), "長路徑備份／還原變更原始或還原資料");
            string tooLongDestination = Path.Combine(archiveDirectory, "unusable-root");
            Require(Path.Combine(tooLongDestination, relativeData).Length >= 260, "超限正式 OCR 目的地 fixture 無效");
            Reject(() => DataRootBackup.Restore(archive, tooLongDestination, () => true, () => true), "原生 OCR 無法開啟的正式還原目錄可發布");
            Require(!Directory.Exists(tooLongDestination) && DataRootBackup.Inspect(archive, () => true).Items.SequenceEqual(snapshot.Items), "拒絕超限還原時留下正式目錄或修改 ZIP");
            string rehashed = Path.Combine(directory, "rehashed-ocr.zip");
            File.Copy(archive, rehashed);

            using(ZipArchive zip = ZipFile.Open(rehashed, ZipArchiveMode.Update))
            {
                string relative = $"OCR/eng/{version.DataSha256}/eng.traineddata";
                byte[] changed;

                using(Stream stream = zip.GetEntry("Data/" + relative)!.Open())
                {
                    using MemoryStream buffer = new();
                    stream.CopyTo(buffer);
                    changed         =  buffer.ToArray();
                    changed[0]      ^= 0xff;
                    stream.Position =  0;
                    stream.Write(changed);
                }

                using(Stream stream = zip.GetEntry("DataRootManifest.xml")!.Open())
                {
                    XElement manifestXml = XElement.Load(stream);
                    manifestXml.Elements("File").Single(e => (string?)e.Attribute("path") == relative).SetAttributeValue("sha256", Convert.ToHexString(SHA256.HashData(changed)));
                    stream.SetLength(0);
                    stream.Position = 0;
                    stream.Write(RecipeXml.Serialize(manifestXml));
                }
            }

            // 外層 SHA 正確仍不代表 OCR 版本完整；還原必須使用內層 repository 驗證。
            _ = DataRootBackup.Inspect(rehashed, () => true);
            string rejectedRestore = Path.Combine(directory, "rejected-restore");
            Reject(() => DataRootBackup.Restore(rehashed, rejectedRestore, () => true, () => true), "重算外層 SHA 的損壞 OCR 版本可還原");
            Require(!Directory.Exists(rejectedRestore), "OCR 驗證失敗後仍發布還原目錄");
            string data             = Path.Combine(version.DataDirectory, "eng.traineddata");
            string manifest         = Path.Combine(version.DataDirectory, "manifest.xml");
            byte[] originalManifest = File.ReadAllBytes(manifest);

            try
            {
                File.AppendAllText(manifest, "corrupt");
                Reject(() => DataRootBackup.Create(root, Path.Combine(directory, "manifest.zip"), () => true, () => true), "損壞 OCR manifest 可建立備份");
            }
            finally
            {
                File.WriteAllBytes(manifest, originalManifest);
            }

            // 修改內容但保留長度，外層 ZIP SHA-256 重新計算也不能掩蓋 OCR 內層版本失配。
            byte originalByte;

            using(FileStream file = new(data, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                originalByte  = (byte)file.ReadByte();
                file.Position = 0;
                file.WriteByte((byte)(originalByte ^ 0xff));
                file.Flush(true);
            }

            try
            {
                Reject(() => DataRootBackup.Create(root, Path.Combine(directory, "bad-data.zip"), () => true, () => true), "OCR 資料 hash 損壞可備份");
            }
            finally
            {
                using FileStream file = new(data, FileMode.Open, FileAccess.Write, FileShare.None);
                file.WriteByte(originalByte);
                file.Flush(true);
            }

            // 版本資料存在但 draft 引用了錯誤 manifest hash，也不允許封存為完整快照。
            recipes.SaveDraft(published.Recipe with { Tools = [tool with { Ocr = tool.Ocr! with { ManifestSha256 = new string('0', 64) } }] }, null);
            Reject(() => DataRootBackup.Create(root, Path.Combine(directory, "bad-reference.zip"), () => true, () => true), "錯誤 OCR Recipe manifest 參照可備份");
            recipes.SaveDraft(published.Recipe, null);
            string incomplete = Path.Combine(root, "OCR", "eng", ".import-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(incomplete);
            Reject(() => DataRootBackup.Create(root, Path.Combine(directory, "pending-ocr.zip"), () => true, () => true), "未完成 OCR 匯入可備份");
            Require(Directory.Exists(incomplete), "備份修改未完成 OCR 資料");
            Console.WriteLine("PASS DataRootBackup OCR: real traineddata, exact manifest/recipe refs, corruption and interrupted import");
        }

        // 僅允許在獨立測試程序中執行，不可取代其他 self-test 的 global logger。
        internal static void VerifyLoggingAndApplicationLock(string testRoot)
        {
            Require(!AppLog.IsInitialized, "此測試必須使用獨立未初始化 Log 的程序");
            string           root        = Path.Combine(testRoot, "backup-log-" + Guid.NewGuid().ToString("N"));
            using FileStream application = Program.AcquireApplicationLease(root);
            Reject(() => Program.AcquireApplicationLease(root), "第二個程序鎖可重複取得");
            _ = new ResultRepository(Path.Combine(root, "Results"));
            _ = new RecipeRepository(Path.Combine(root, "Recipes"));
            SecurityStore security = new(Path.Combine(root, "Config", "Users.xml"));
            security.CreateFirstAdministrator("fixture-admin", "Fixture-Only-Password-123");
            AuthSession session = security.Login("fixture-admin", "Fixture-Only-Password-123")!;
            AppLog.Initialize(root);

            try
            {
                AppLog.For("Audit", "Fixture", "BEFORE").Information("audit-before-suspension");
                security.Audit(session, "DataRootBackup", "fixture", "Requested");

                using(IDisposable lease = AppLog.SuspendForBackup())
                {
                    Reject(() => AppLog.SuspendForBackup(), "巢狀維護租約被允許");
                    string logDirectory = Path.Combine(root, "Logs", "Audit");
                    string activeLog    = Directory.GetFiles(logDirectory, "*.txt").Single();

                    using(FileStream read = new(activeLog, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        using(StreamReader reader = new(read))
                        {
                            Require(reader.ReadToEnd().Contains("audit-before-suspension"), "維護租約未 flush/release 日誌");
                        }
                    }

                    for(int i = 0; i < 130; i++)
                    {
                        string history = Path.Combine(logDirectory, $"Audit-{DateTime.Today.AddDays(-400 - i):yyyyMMdd}.txt");
                        File.WriteAllText(history, "preserve-history-" + i);
                        File.SetLastWriteTimeUtc(history, DateTime.UtcNow.AddDays(-400 - i));
                    }
                    string archive = root + ".zip";

                    DataRootBackup.Inventory backup = DataRootBackup.Create(root, archive, () => security.IsAuthorized(session, SecurityPermission.ManageUsers), () =>
                    {
                        AppLog.RequireBackupHealthy();
                        return true;
                    });
                    Require(backup.Items.Count(x => x.Path.StartsWith("Logs/Audit/", StringComparison.Ordinal) && !x.Directory) == 131, "暫停租約中的完整備份缺少 Audit 歷史檔");
                    int failures = AppLog.WriteFailures;
                    _ = AppLog.For("Audit", "Fixture", "UNEXPECTED");
                    Require(AppLog.WriteFailures == failures + 1, "維護中的意外寫入未計數");
                    Reject(AppLog.RequireBackupHealthy, "意外 Log 寫入仍允許發布");
                }
                int afterResume = AppLog.WriteFailures;
                Require(afterResume > 0, "resume 重置寫入錯誤計數");
                AppLog.For("Audit", "Fixture", "AFTER").Information("audit-after-suspension");
                security.Audit(session, "DataRootBackup", "fixture", "Success");

                using(AppLog.SuspendForBackup())
                {
                    string logDirectory = Path.Combine(root, "Logs", "Audit");
                    Require(Directory.GetFiles(logDirectory, "*.txt").Length == 131,                                                                                                                       "resume 執行 retention 刪除歷史日誌");
                    Require(File.ReadAllText(Directory.GetFiles(logDirectory, "*.txt").Single(f => Path.GetFileName(f).Contains(DateTime.Today.ToString("yyyyMMdd")))).Contains("audit-after-suspension"), "resume 後 Audit Log 未正常寫入");
                    Require(AppLog.WriteFailures == afterResume,                                                                                                                                           "重複 suspend/resume 重置錯誤計數");
                    XElement audit = XElement.Load(Path.Combine(root, "Config", "Users.xml")).Element("audit")!;
                    Require(audit.Elements("entry").Count(e => (string?)e.Attribute("action") == "DataRootBackup" && (string?)e.Attribute("target") == "fixture") == 2, "Requested/Success 正式稽核遺失");
                }
            }
            finally
            {
                AppLog.Close();
            }
            application.Dispose();
            using FileStream reopened = Program.AcquireApplicationLease(root);

            if(OperatingSystem.IsWindows())
            {
                string outside = root + "-outside";
                Directory.CreateDirectory(outside);
                string junction = root + "-junction";
                MakeJunction(junction, outside);

                try
                {
                    Reject(() => Program.AcquireApplicationLease(junction), "資料根 junction 被允許");
                    Require(!File.Exists(Path.Combine(outside, "Application.lock")), "資料根 junction 寫入外部鎖");
                }
                finally
                {
                    Directory.Delete(junction);
                }
                string otherRoot = root + "-other";
                Directory.CreateDirectory(otherRoot);
                string junctionLock = Path.Combine(otherRoot, "Application.lock");
                MakeJunction(junctionLock, outside);

                try
                {
                    Reject(() => Program.AcquireApplicationLease(otherRoot), "Application.lock junction 被允許");
                }
                finally
                {
                    Directory.Delete(junctionLock);
                }
            }
            Console.WriteLine("PASS backup log lease: flush, no retention on resume, failure counter, audit, exclusive application lock");
        }

        private static void MakeJunction(string junction, string target)
        {
            using Process process = Process.Start(new ProcessStartInfo { FileName = "cmd.exe", Arguments = $"/d /c mklink /J \"{junction}\" \"{target}\"", UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("無法建立測試 junction。");
            process.WaitForExit();
            Require(process.ExitCode == 0, "建立測試 junction 失敗");
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException or XmlException)
            {
                return;
            }
            throw new InvalidOperationException(message);
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
