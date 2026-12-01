using System.IO.Compression;
using System.Xml;
using VisionPro.Security;

namespace VisionPro
{
    internal static class StorageMaintenanceVerification
    {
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

        internal static void Run(string testRoot)
        {
            string fixture = Path.Combine(testRoot, "maintenance-" + Guid.NewGuid().ToString("N"));
            string root    = Path.Combine(fixture,  "source");
            string target  = Path.Combine(fixture,  "archives");
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(target);
            var store = new StorageMaintenanceStore(root);
            Require(store.Load() == StorageMaintenanceSettings.Default && !store.Load().AutoBackupEnabled, "自動備份預設必須關閉");
            var settings = new StorageMaintenanceSettings(128, 64, true, target, 2, 5);
            store.Save(settings);
            Require(new StorageMaintenanceStore(root).Load() == settings, "XML 往返不一致");
            Reject<ArgumentException>(() => new StorageMaintenanceSettings(64, 128, false, "", 1, 5),              "預警小於保留量");
            Reject<ArgumentException>(() => store.Save(new StorageMaintenanceSettings(128, 64, true, root, 2, 5)), "備份目的地位於資料根內");
            long             min  = 64 * StorageMaintenanceSettings.MiB;
            long?            free = min - 1;
            ResultRepository repo = new(Path.Combine(root, "Results"), store.Load, _ => free);
            Require(repo.Capacity.Level == StorageCapacityLevel.Critical, "低容量未觸發 critical");
            Reject<IOException>(repo.RequireAdmission, "低容量接受新工件");
            free = null;
            Require(repo.Capacity.Level == StorageCapacityLevel.Unknown, "未知容量未辨識");
            Reject<IOException>(repo.RequireAdmission, "未知容量接受新工件");
            free = min;
            Require(repo.Capacity.Level == StorageCapacityLevel.Warning, "門檻等值未分類");
            repo.RequireAdmission();
            free = 128 * StorageMaintenanceSettings.MiB;
            Require(repo.Capacity.Level == StorageCapacityLevel.Normal, "正常容量分類錯誤");
            SecurityStore security = new(Path.Combine(root, "Config", "Users.xml"));
            security.CreateFirstAdministrator("fixture-admin", "Fixture-Only-Password-123");
            _ = new RecipeRepository(Path.Combine(root, "Recipes"));
            DateTimeOffset   now     = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            InspectionRecord record  = new(Guid.NewGuid(), "fixture", "lot", now, Guid.NewGuid(), 1, "fixture-hash", "", "", InspectionStatus.ERROR, 0, "fixture", []) { CameraId = "offline-fixture", TriggerId = Guid.NewGuid() };
            int              calls   = 0;
            ResultRepository falling = new(Path.Combine(root, "Results"), store.Load, _ => ++calls == 1 ? min + 1024 * 1024 : min - 1);
            Reject<IOException>(() => falling.Insert(record, null, null), "提交前容量不足仍成功");
            Require(calls                                           == 2,                            "缺少提交前第二次容量查詢");
            Require(repo.Count(new ResultRepository.Filter()).Total == 0,                            "低容量發布了紀錄");
            Require(Directory.EnumerateDirectories(Path.Combine(root, "Results", "_pending")).Any(), "失敗 pending 證據遺失");
            repo.CheckHealth();
            Require(!Directory.EnumerateDirectories(Path.Combine(root, "Results", "_pending")).Any(), "pending 未復原");
            repo.Insert(record, null, null);
            Require(repo.Count(new ResultRepository.Filter()).Total == 1, "容量恢復後未能提交");
            FixtureClock          clock       = new(now);
            AutoBackupCoordinator coordinator = new(store, clock);
            bool                  maintenance = false, suspended = false;
            int                   attempts    = 0;

            IDisposable? Acquire()
            {
                Require(!maintenance, "重複維護租約");
                maintenance = true;

                return new Lease(() =>
                {
                    Require(!suspended, "logger 尚未恢復");
                    maintenance = false;
                });
            }

            IDisposable Suspend()
            {
                Require(maintenance && !suspended, "logger suspend 不在維護邊界");
                attempts++;
                suspended = true;
                return new Lease(() => suspended = false);
            }

            Require(coordinator.IsDue,                                                                                   "新啟用應到期");
            Require(coordinator.TryRunDue(() => false, Acquire,    () => maintenance, Suspend) is null && attempts == 0, "未授權執行備份");
            Require(coordinator.TryRunDue(() => true,  () => null, () => false,       Suspend) is null && attempts == 0, "非 quiescent 執行備份");
            AutoBackupStatus? result = coordinator.TryRunDue(() => true, Acquire, () => maintenance, Suspend);
            Require(result is { Succeeded: true } && File.Exists(result.ArchivePath), "實際 ZIP 建立失敗：" + result?.Detail);
            DataRootBackup.Inventory inventory = DataRootBackup.Inspect(result!.ArchivePath, () => true);
            Require(inventory.Items.Any(x => x.Path == "Config/StorageMaintenance.xml") && !inventory.Items.Any(x => x.Path == "Config/AutoBackupStatus.xml"),     "首次封存不可含尚在執行的狀態");
            Require(!maintenance                                                        && !suspended && new StorageMaintenanceStore(root).LoadStatus() == result, "維護結束狀態未持久化");
            AutoBackupCoordinator restarted = new(new StorageMaintenanceStore(root), clock);
            Require(!restarted.IsDue, "重啟後成功間隔遺失");
            clock.Now = now.AddMinutes(-1);
            Require(restarted.IsDue, "時鐘倒退不得無限延後排程");
            clock.Now = now.AddHours(2);
            Require(restarted.IsDue, "成功間隔到期未觸發");

            // Existing ZIP remains untouched; failure is induced by a lost maintenance boundary.
            AutoBackupStatus? failed = restarted.TryRunDue(() => true, Acquire, () => maintenance && !suspended, Suspend);
            Require(failed is { Succeeded: false } && failed.LastSuccessArchive == result.ArchivePath && failed.LastSuccessUtc == result.AttemptUtc && File.Exists(result.ArchivePath), "失敗狀態或前次成功遺失");
            Require(!new AutoBackupCoordinator(store, clock).IsDue,                                                                                                                     "重啟後失敗立即重試");
            clock.Now = clock.Now.AddMinutes(5);
            Require(restarted.IsDue, "重試時間未到期");
            AutoBackupStatus? retry = restarted.TryRunDue(() => true, Acquire, () => maintenance, Suspend);
            Require(retry is { Succeeded: true } && retry.ArchivePath != result.ArchivePath && Directory.EnumerateFiles(target, "*.zip").Count() == 2, "重試覆寫或未發布唯一 ZIP：" + retry?.Detail);
            DataRootBackup.Inventory retryInventory = DataRootBackup.Inspect(retry!.ArchivePath, () => true);
            Require(retryInventory.Items.Any(x => x.Path == "Config/AutoBackupStatus.xml"), "歷史狀態未封存");

            // No automatic retention or partial ZIP: preserve even archive-like user files.
            string userArchive = Path.Combine(target, "VisionPro-Auto-20200101-000000-user.zip");
            byte[] userBytes   = [1, 2, 3, 4];
            File.WriteAllBytes(userArchive, userBytes);
            string blocked = Path.Combine(root, "Config", "ordinary.dat");
            File.WriteAllText(blocked, "fixture");
            clock.Now = clock.Now.AddHours(2);

            using(FileStream file = new(blocked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                AutoBackupStatus? incomplete = restarted.TryRunDue(() => true, Acquire, () => maintenance, Suspend);
                Require(incomplete is { Succeeded: false } && incomplete.LastSuccessArchive == retry.ArchivePath && string.IsNullOrEmpty(incomplete.ArchivePath), "普通檔案無法備份仍發布部分 ZIP");
            }
            Require(Directory.EnumerateFiles(target, "*.zip").Count() == 3, "不完整備份發布了 ZIP");
            clock.Now = clock.Now.AddMinutes(5);
            AutoBackupStatus? recovered = restarted.TryRunDue(() => true, Acquire, () => maintenance, Suspend);
            Require(recovered is { Succeeded: true } && Directory.EnumerateFiles(target, "*.zip").Count() == 4 && File.Exists(result.ArchivePath) && File.Exists(retry.ArchivePath) && File.ReadAllBytes(userArchive).SequenceEqual(userBytes), "重試後既有備份或客戶檔案遺失");
            store.Save(new StorageMaintenanceSettings(128, 64, false, target, 2, 5));
            Require(!restarted.IsDue, "停用後仍到期");
            File.WriteAllText(Path.Combine(root, "Config", "StorageMaintenance.xml"), "<!DOCTYPE x [<!ENTITY y SYSTEM 'file:///invalid'>]><x>&y;</x>");
            Reject<XmlException>(() => store.Load(), "DTD 未禁止");
        }

        internal static void VerifyUi(string testRoot)
        {
            string                         uiRoot = Path.Combine(testRoot, "maintenance-ui-" + Guid.NewGuid().ToString("N"));
            using StorageMaintenanceDialog dialog = new(new StorageMaintenanceStore(uiRoot), () => true);
            Require(dialog.Controls.Find("_warning", true).Length == 1 && dialog.Controls.Find("_save", true).Length == 1, "Designer controls missing");
        }

        internal static void VerifyLogging(string testRoot)
        {
            Require(!AppLog.IsInitialized, "獨立 logger fixture required");
            string           root        = Path.Combine(testRoot, "maintenance-log-" + Guid.NewGuid().ToString("N"));
            using FileStream application = Program.AcquireApplicationLease(root);
            string           target      = root + "-archives";
            Directory.CreateDirectory(target);
            _ = new ResultRepository(Path.Combine(root, "Results"));
            _ = new RecipeRepository(Path.Combine(root, "Recipes"));
            SecurityStore security        = new(Path.Combine(root, "Config", "Users.xml"));
            string        fixturePassword = Guid.NewGuid().ToString("N") + "!Aa1";
            security.CreateFirstAdministrator("fixture-admin", fixturePassword);
            AuthSession             session = security.Login("fixture-admin", fixturePassword)!;
            StorageMaintenanceStore store   = new(root);
            store.Save(new StorageMaintenanceSettings(128, 64, true, target, 2, 5));
            AppLog.Initialize(root);

            try
            {
                AppLog.For("Application", "Fixture", "BEFORE").Information("auto-backup-before");
                bool held = false;

                AutoBackupStatus? result = new AutoBackupCoordinator(store).TryRunDue(() => security.IsAuthorized(session, SecurityPermission.ManageUsers), () =>
                {
                    held = true;
                    return new Lease(() => held = false);
                }, () => held, AppLog.SuspendForBackup);
                Require(result is { Succeeded: true },      "實際 AppLog lease 備份失敗：" + result?.Detail);
                Require(!held && AppLog.WriteFailures == 0, "維護租約或 Log 錯誤");

                using(ZipArchive zip = ZipFile.OpenRead(result!.ArchivePath))
                {
                    ZipArchiveEntry    entry  = zip.Entries.Single(e => e.FullName.StartsWith("Data/Logs/Application/") && e.FullName.EndsWith(".txt"));
                    using StreamReader reader = new(entry.Open());
                    Require(reader.ReadToEnd().Contains("auto-backup-before"), "備份未 flush logger");
                }
                AppLog.For("Application", "Fixture", "AFTER").Information("auto-backup-after");

                using(AppLog.SuspendForBackup())
                {
                    Require(Directory.EnumerateFiles(Path.Combine(root, "Logs", "Application"), "*.txt").Any(p => File.ReadAllText(p).Contains("auto-backup-after")), "備份後 logger 未恢復");
                }
            }
            finally
            {
                AppLog.Close();
            }
        }

        private sealed class FixtureClock(DateTimeOffset now) : TimeProvider
        {
            internal        DateTimeOffset Now         { get; set; } = now;
            public override DateTimeOffset GetUtcNow() => Now;
        }

        private sealed class Lease(Action release) : IDisposable
        {
            private Action? _release = release;
            public  void    Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
        }
    }
}
