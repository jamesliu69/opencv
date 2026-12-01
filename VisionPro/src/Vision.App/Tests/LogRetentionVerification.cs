using System.Diagnostics;
using System.Xml;
using VisionPro.Security;

namespace VisionPro
{
    internal static class LogRetentionVerification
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
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or XmlException)
            {
                return;
            }
            throw new InvalidOperationException(message);
        }

        private static string CreateLog(string dir, string name, DateTimeOffset written)
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, name);
            File.WriteAllText(path, "synthetic log " + name);
            File.SetLastWriteTimeUtc(path, written.UtcDateTime);
            return path;
        }

        internal static void Run(string testRoot)
        {
            string root = Path.Combine(testRoot, "log-retention-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string users           = Path.Combine(root, "Config", "Users.xml");
            var    security        = new SecurityStore(users);
            string fixturePassword = Guid.NewGuid().ToString("N") + "!Aa1";
            security.CreateFirstAdministrator("fixture-admin", fixturePassword);
            var admin = security.Login("fixture-admin", fixturePassword)!;
            security.CreateUser(admin, "fixture-second", fixturePassword, SecurityRole.Administrator);
            var second = security.Login("fixture-second", fixturePassword)!;
            bool Authorized()                                        => security.IsAuthorized(admin,  SecurityPermission.ManageUsers);
            bool SecondAllowed()                                     => security.IsAuthorized(second, SecurityPermission.ManageUsers);
            void Audit(string action, string target, string outcome) => security.Audit(admin, action, target, outcome);
            bool ready = true;
            var  store = new LogRetentionPolicyStore(root);
            Require(store.Load() == LogRetentionPolicy.Default && LogRetentionPolicy.Suggested.Audit == 365, "預設須永久保留");
            var policy = new LogRetentionPolicy(1, 0, 1, 0, 0, 1);
            Reject(() => store.Save(policy, store.Load(), () => false, () => ready, Audit),                                                     "未授權保存");
            Reject(() => store.Save(policy, store.Load(), Authorized,  () => ready, (_, _, _) => throw new IOException("fixture audit error")), "稽核失敗仍保存");
            Require(store.Load() == LogRetentionPolicy.Default, "稽核失敗改寫政策");
            store.Save(policy, store.Load(), Authorized, () => ready, Audit);
            Require(new LogRetentionPolicyStore(root).Load() == policy, "政策往返失敗");
            Reject(() => store.Save(LogRetentionPolicy.Default, LogRetentionPolicy.Default, Authorized, () => ready, Audit), "stale policy write");
            var    clock    = new FixtureClock(new DateTimeOffset(2026, 11, 28, 16, 5, 0, TimeSpan.Zero));
            var    service  = new LogRetentionService(store, clock);
            var    old      = clock.Now.AddDays(-3);
            string app      = Path.Combine(root, "Logs", "Application");
            string auditDir = Path.Combine(root, "Logs", "Audit");
            string valid    = CreateLog(app,      "Application-20261126.txt",     old);
            string roll     = CreateLog(app,      "Application-20261126_001.txt", old);
            string auditLog = CreateLog(auditDir, "Audit-20261126.txt",           old);

            string[] retained =
            [
                CreateLog(app,                                      "Application-20261128.txt",      old), // cutoff equal, keep
                CreateLog(app,                                      "Application-20261129.txt",      old), // today local, keep
                CreateLog(app,                                      "Application-20261130.txt",      old), // future, keep
                CreateLog(app,                                      "Application-20260230.txt",      old),
                CreateLog(app,                                      "Application-20261126_000.txt",  old),
                CreateLog(app,                                      "Application-20261126_0001.txt", old),
                CreateLog(app,                                      "Application-20261126.txt.bak",  old),
                CreateLog(app,                                      "Application-20261125.txt",      clock.Now), // old name but recent content
                CreateLog(Path.Combine(root, "Logs", "Inspection"), "Inspection-20261126.txt",       old),
                CreateLog(auditDir,                                 "Users.xml",                     old),
            ];
            string    locked     = CreateLog(app, "Application-20261124.txt", old);
            using var lockFile   = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            string    outside    = Path.Combine(root, "outside-fixture");
            string    outsideLog = CreateLog(outside, "Camera-20261126.txt", old);
            string    pinProbe   = Path.Combine(root, "pin-fixture");
            Directory.CreateDirectory(pinProbe);

            using(LogRetentionFiles.PinDirectory(pinProbe))
                Reject(() => Directory.Move(pinProbe, pinProbe + "-renamed"), "已驗證的父目錄可被替換");
            Require(Directory.Exists(pinProbe), "目錄固定失敗");
            string hardLink = Path.Combine(app, "Application-20261123.txt");

            using(var process = Process.Start(new ProcessStartInfo { FileName = "cmd.exe", Arguments = $"/d /c mklink /H \"{hardLink}\" \"{outsideLog}\"", UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("fixture hard link failed"))
            {
                process.WaitForExit();
                Require(process.ExitCode == 0, "fixture hard link failed");
            }
            string camera = Path.Combine(root, "Logs", "Camera");

            using(var process = Process.Start(new ProcessStartInfo { FileName = "cmd.exe", Arguments = $"/d /c mklink /J \"{camera}\" \"{outside}\"", UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("fixture junction failed"))
            {
                process.WaitForExit();
                Require(process.ExitCode == 0, "fixture junction failed");
            }

            try
            {
                int leases = 0;

                IDisposable Suspend()
                {
                    leases++;
                    return new Lease(() => leases--);
                }

                var preview = service.Preview(policy, Authorized, () => ready);
                Require(preview.LocalToday == new DateOnly(2026, 11, 29)              && preview.EligibleCount == 3,                                              "本機日期、rolling、鎖定或 junction 判定錯誤：" + string.Join("; ", preview.Items.Select(i => i.Name + "=" + i.Reason)));
                Require(preview.Items.Any(i => i.Category == "Camera" && !i.Eligible) && !preview.Items.Single(i => i.Name == Path.GetFileName(locked)).Eligible, "不安全檔案未保護");
                Reject(() => service.ApplyConfirmed(preview, Authorized, () => ready, false, Audit, Suspend), "缺確認仍清除");
                ready = false;
                Reject(() => service.ApplyConfirmed(preview, Authorized, () => ready, true, Audit, Suspend), "非維護邊界可清除");
                ready = true;
                var    modified = File.GetLastWriteTimeUtc(valid);
                string original = File.ReadAllText(valid);
                File.WriteAllText(valid, new string('x', original.Length));
                File.SetLastWriteTimeUtc(valid, modified);
                var stale = service.ApplyConfirmed(preview, Authorized, () => ready, true, Audit, Suspend);
                Require(!stale.Completed && stale.Deleted.Count == 0 && File.Exists(valid), "同長度同時間內容替換未拒絕");
                File.WriteAllText(valid, original);
                File.SetLastWriteTimeUtc(valid, modified);
                preview = service.Preview(policy, SecondAllowed, () => ready);

                var revoked = service.ApplyConfirmed(preview, SecondAllowed, () => ready, true, (action, target, outcome) =>
                {
                    security.Audit(second, action, target, outcome);

                    if(action == "LogRetentionFile" && outcome == "Requested")
                    {
                        security.SetEnabled(admin, "fixture-second", false);
                    }
                }, Suspend);
                Require(!revoked.Completed && revoked.Deleted.Count == 0 && leases == 0 && File.Exists(valid) && File.Exists(roll) && File.Exists(auditLog), "角色撤權後仍清除");
                preview = service.Preview(policy, Authorized, () => ready);

                var failedAudit = service.ApplyConfirmed(preview, Authorized, () => ready, true, (action, target, outcome) =>
                {
                    if(action == "LogRetentionFile" && outcome == "Requested")
                    {
                        throw new IOException("fixture audit failure");
                    }
                    Audit(action, target, outcome);
                }, Suspend);
                Require(!failedAudit.Completed && failedAudit.Deleted.Count == 0 && File.Exists(valid) && leases == 0, "逐檔稽核失敗仍刪除");
                preview = service.Preview(policy, Authorized, () => ready);
                var success = service.ApplyConfirmed(preview, Authorized, () => ready, true, Audit, Suspend);
                Require(success.Completed   && success.Deleted.Count == 3 && leases == 0,                                                                                                                    "實際刪除失敗：" + success.Failure);
                Require(!File.Exists(valid) && !File.Exists(roll)         && !File.Exists(auditLog) && retained.All(File.Exists) && File.Exists(locked) && File.Exists(outsideLog) && File.Exists(hardLink), "清理集合不符");
                AuditRecord[] entries = AuditLog.ReadRecords(Path.Combine(Path.GetDirectoryName(users)!, "Users.audit.log")).ToArray();
                Require(entries.Count(e => e.Action == "LogRetentionFile" && e.Outcome == "Success") == 3 && entries.Any(e => e.Action == "disable-user"), "正式稽核遺失");
                File.WriteAllText(Path.Combine(root, "Config", "LogRetention.xml"), "<!DOCTYPE x [<!ENTITY y SYSTEM 'file:///invalid'>]><x>&y;</x>");
                Reject(() => store.Load(), "DTD 未禁止");
            }
            finally
            {
                Directory.Delete(camera);
            }
        }

        // Independent process only; tests real Serilog init, suspend and resume.
        internal static void VerifyLogging(string testRoot)
        {
            Require(!AppLog.IsInitialized, "獨立 logger fixture required");
            string root = Path.Combine(testRoot, "log-retention-live-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string dir      = Path.Combine(root, "Logs", "Audit");
            var    oldFiles = new List<string>();

            for(int i = 0; i < 131; i++)
            {
                var date = DateTimeOffset.Now.AddDays(-400 - i);
                oldFiles.Add(CreateLog(dir, $"Audit-{date:yyyyMMdd}.txt", date));
            }
            var    security        = new SecurityStore(Path.Combine(root, "Config", "Users.xml"));
            string fixturePassword = Guid.NewGuid().ToString("N") + "!Aa1";
            security.CreateFirstAdministrator("fixture-admin", fixturePassword);
            var session = security.Login("fixture-admin", fixturePassword)!;
            bool Authorized()                                        => security.IsAuthorized(session, SecurityPermission.ManageUsers);
            void Audit(string action, string target, string outcome) => security.Audit(session, action, target, outcome);
            var store = new LogRetentionPolicyStore(root);
            AppLog.Initialize(root);

            try
            {
                AppLog.For("Audit", "Fixture", "BEFORE").Information("fixture-before");

                using(AppLog.SuspendForBackup())
                    Require(oldFiles.All(File.Exists), "AppLog 啟動自動刪除歷史 Audit");
                AppLog.For("Audit", "Fixture", "AFTER").Information("fixture-after");

                using(AppLog.SuspendForBackup())
                    Require(oldFiles.All(File.Exists), "AppLog resume 自動刪除歷史 Audit");
                var active = Directory.EnumerateFiles(dir, "Audit-*.txt").Single(p => !oldFiles.Contains(p));
                Require(File.ReadAllText(active).Contains("fixture-before") && File.ReadAllText(active).Contains("fixture-after"), "Log 未正常 flush/resume");

                // Apply one small real cleanup using the real logger lease, without deleting 131 fixture logs.
                var candidate = CreateLog(Path.Combine(root, "Logs", "Application"), $"Application-{DateTime.Now.AddDays(-5):yyyyMMdd}.txt", DateTimeOffset.Now.AddDays(-5));
                var policy    = new LogRetentionPolicy(1, 0, 0, 0, 0, 0);
                store.Save(policy, store.Load(), Authorized, () => true, Audit);
                var service = new LogRetentionService(store);
                var preview = service.Preview(policy, Authorized, () => true);
                var report  = service.ApplyConfirmed(preview, Authorized, () => true, true, Audit, AppLog.SuspendForBackup);
                Require(report.Completed && report.Deleted.Count == 1 && !File.Exists(candidate) && oldFiles.All(File.Exists) && File.Exists(active), "真 logger lease 清理失敗：" + report.Failure);
                AppLog.For("Audit", "Fixture", "RESUMED").Information("fixture-resumed");

                using(AppLog.SuspendForBackup())
                    Require(File.ReadAllText(active).Contains("fixture-resumed"), "清理後 Logger 未恢復");
                Require(AppLog.WriteFailures == 0, "Logger 維護期間寫入失敗");
            }
            finally
            {
                AppLog.Close();
            }
        }

        internal static void VerifyUi(string testRoot)
        {
            string root = Path.Combine(testRoot, "log-retention-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var       store  = new LogRetentionPolicyStore(root);
            using var dialog = new LogRetentionDialog(store, new LogRetentionService(store), () => true, () => true, (_, _, _) => { }, () => new Lease(() => { }));
            Require(dialog.Controls.Find("_auditDays", true).Single() is NumericUpDown { Value: 0 } && !dialog.Controls.Find("_purge", true).Single().Enabled, "UI 預設不安全");
        }

        private sealed class FixtureClock(DateTimeOffset utc) : TimeProvider
        {
            internal DateTimeOffset Now { get; } = utc;

            public override TimeZoneInfo LocalTimeZone { get => TimeZoneInfo.CreateCustomTimeZone("fixture UTC+8", TimeSpan.FromHours(8), "fixture UTC+8", "fixture UTC+8"); }

            public override DateTimeOffset GetUtcNow() => Now;
        }

        private sealed class Lease(Action release) : IDisposable
        {
            private Action? _release = release;
            public  void    Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
        }
    }
}
