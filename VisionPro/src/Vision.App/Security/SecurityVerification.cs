using System.Xml.Linq;

namespace VisionPro.Security
{
    /// <summary>真實 XML/CSV 隔離驗證，不接觸產品資料。</summary>
    internal static class SecurityVerification
    {
        /// <summary>驗證帳號、角色、鎖定、稽核鏈、CSV、交易回復及拒絕損壞資料。</summary>
        internal static int Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "VisionPro-Security-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            try
            {
                string       path        = Path.Combine(root, "security.xml");
                var          clock       = new TestClock();
                var          store       = new SecurityStore(path, TimeSpan.FromMinutes(2), clock);
                const string password    = "test-only-A123456!";
                const string replacement = "test-only-B123456!";
                Check(store.NeedsSetup, "first run");
                Throws<ArgumentException>(() => store.CreateFirstAdministrator("admin", "short"));
                Check(store.InitializeDefaultAdministrator(), "first run creates default admin");
                Check(!store.NeedsSetup,                      "default initialization complete");
                var user = store.StartUserSession();
                Check(user.Username == "user" && store.IsAuthorized(user, SecurityPermission.Inspect) && !store.IsAuthorized(user, SecurityPermission.EditRecipes) && !store.IsAuthorized(user, SecurityPermission.ManageUsers), "passwordless built-in operator permissions");
                var defaultAdmin = store.SwitchToAdministrator() ?? throw new Exception("empty-password administrator switch");
                store.ResetPassword(defaultAdmin, "admin", "1234");
                Check(store.SwitchToAdministrator() is null, "configured admin password requires input");

                for(int i = 0; i < 5; i++)
                    Check(store.SwitchToAdministrator("incorrect") is null, "wrong admin password rejected");
                Check(store.SwitchToAdministrator("1234") is null, "locked admin rejects correct password");
                Check(store.IsAuthorized(user, SecurityPermission.Inspect), "failed admin switch preserves operator session");
                clock.Advance(TimeSpan.FromMinutes(5));
                defaultAdmin = store.SwitchToAdministrator("1234") ?? throw new Exception("admin lockout expires");
                for(int i = 0; i < 4; i++)
                    Check(store.SwitchToAdministrator("incorrect") is null, "wrong admin password after successful reset rejected");
                defaultAdmin = store.SwitchToAdministrator("1234") ?? throw new Exception("successful admin switch resets failure count");
                store.ResetPassword(defaultAdmin, "admin", "");
                defaultAdmin = store.SwitchToAdministrator() ?? throw new Exception("cleared admin password allows direct switch");
                store.ResetPassword(defaultAdmin, "admin", password);
                Check(store.Login("admin", "") is null,        "reset password replaces empty password");
                Check(!store.InitializeDefaultAdministrator(), "initialized account remains unchanged");
                Throws<InvalidOperationException>(() => store.CreateFirstAdministrator("other", password));
                var admin = store.Login("ADMIN", password) ?? throw new Exception("case-insensitive login");

                foreach(var p in Enum.GetValues<SecurityPermission>())
                    Check(store.IsAuthorized(admin, p), "admin " + p);
                Throws<InvalidOperationException>(() => store.SetEnabled(admin, "admin", false));
                store.CreateUser(admin, "engineer", password, SecurityRole.Engineer);
                store.CreateUser(admin, "operator", password, SecurityRole.Operator);
                store.CreateUser(admin, "viewer",   password, SecurityRole.Viewer);
                Throws<InvalidOperationException>(() => store.CreateUser(admin, "VIEWER", password, SecurityRole.Viewer));
                var engineer = store.Login("engineer", password)!;
                var op       = store.Login("operator", password)!;
                var viewer   = store.Login("viewer",   password)!;
                Check(store.IsAuthorized(engineer, SecurityPermission.EditRecipes) && !store.IsAuthorized(engineer, SecurityPermission.ManageUsers), "engineer permissions");
                Check(store.IsAuthorized(op,       SecurityPermission.Inspect)     && !store.IsAuthorized(op,       SecurityPermission.EditRecipes), "operator permissions");
                Check(store.IsAuthorized(viewer,   SecurityPermission.View)        && !store.IsAuthorized(viewer,   SecurityPermission.Inspect),     "viewer permissions");
                Throws<UnauthorizedAccessException>(() => store.CreateUser(op, "unauthorized", password, SecurityRole.Administrator));
                Check(!store.IsAuthorized(new AuthSession("admin", SecurityRole.Administrator), SecurityPermission.ManageUsers), "forged session");
                store.Audit(admin, "publish-recipe", "fixture", "success");

                // Each account has an independent random salt and a 32-byte derived hash.
                var users = XDocument.Load(path).Root!.Element("users")!.Elements("user").ToArray();
                Check(users.Length == 4 && users.Select(u => (string)u.Attribute("salt")!).Distinct().Count() == 4 && users.Select(u => (string)u.Attribute("hash")!).Distinct().Count() == 4 && users.All(u => Convert.FromBase64String((string)u.Attribute("hash")!).Length == 32), "salt and hash uniqueness");

                for(int i = 0; i < 5; i++)
                    Check(store.Login("viewer", "incorrect") is null, "wrong password");
                var reopened = new SecurityStore(path, TimeSpan.FromMinutes(2), clock);
                Check(!reopened.NeedsSetup,                                          "setup persists");
                Check(reopened.Login("viewer", password) is null,                    "lockout persists across store restart");
                Check(!reopened.IsAuthorized(admin, SecurityPermission.ManageUsers), "session cannot cross stores");
                clock.Advance(TimeSpan.FromMinutes(5));
                Check(!store.IsAuthorized(admin, SecurityPermission.View),  "idle timeout");
                Check(store.IsAuthorized(user, SecurityPermission.Inspect), "built-in user does not expire on idle");
                Check(AuditLog.ReadRecords(Path.Combine(root, "security.audit.log")).Any(e => e.Actor == "admin" && e.Action == "logout" && e.Target == "admin" && e.Outcome == "idle-timeout"), "idle timeout writes logout audit");
                Check(reopened.Login("viewer", password) is not null,       "lockout expires");
                admin = store.Login("admin", password)!;
                var admin2 = reopened.Login("admin", password)!;
                viewer = reopened.Login("viewer", password)!;
                store.ResetPassword(admin, "viewer", replacement);
                Check(!reopened.IsAuthorized(viewer, SecurityPermission.View), "reset revokes other-store session");
                Check(reopened.Login("viewer", password) is null,              "old password invalid");
                viewer = reopened.Login("viewer", replacement)!;
                Check(viewer is not null, "new password works");
                store.SetEnabled(admin, "viewer", false);
                Check(!reopened.IsAuthorized(viewer, SecurityPermission.View) && reopened.Login("viewer", replacement) is null, "disabled account denied");
                store.SetEnabled(admin, "viewer", true);
                viewer = store.Login("viewer", replacement)!;
                Check(viewer is not null, "reenabled account works");
                store.Logout(viewer);
                Check(!store.IsAuthorized(viewer, SecurityPermission.View), "logout revokes");
                store.CreateUser(admin, "admin2", password, SecurityRole.Administrator);
                var second = reopened.Login("admin2", password) ?? throw new Exception("second admin login failed");
                store.SetEnabled(admin, "admin", false);
                Check(!reopened.IsAuthorized(admin2, SecurityPermission.ManageUsers),                                             "self-disable revokes all sessions");
                Check(reopened.SwitchToAdministrator() is null && reopened.SwitchToAdministrator(password)?.Username == "admin2", "existing enabled administrator is used when the default account is unavailable");
                Throws<InvalidOperationException>(() => reopened.SetEnabled(second, "admin2", false));
                clock.Advance(TimeSpan.FromMinutes(1));
                Check(reopened.IsAuthorized(second, SecurityPermission.View, touch: true), "activity renews");
                clock.Advance(TimeSpan.FromMinutes(1.5));
                Check(reopened.IsAuthorized(second, SecurityPermission.View), "still active after renewal");
                clock.Advance(TimeSpan.FromSeconds(31));
                Check(!reopened.IsAuthorized(second, SecurityPermission.View), "polling does not renew");
                string        auditPath = Path.Combine(root, "security.audit.log");
                AuditRecord[] entries   = AuditLog.ReadRecords(auditPath).ToArray();
                Check(entries.Count(e => e.Action == "publish-recipe" && e.Actor == "admin" && e.Target == "fixture" && e.Outcome == "success") == 1,                    "durable operation audit");
                Check(entries.Count(e => e.Outcome == "denied")                                                                                 >= 10,                   "durable denied audit");
                Check(!File.ReadAllText(path).Contains(password, StringComparison.Ordinal) && !File.ReadAllText(auditPath).Contains(password, StringComparison.Ordinal), "no password in XML or audit");
                Check(reopened.VerifyAuditIntegrity().IsComplete,                                                                                                        "audit integrity");
                second = reopened.Login("admin2", password)!;
                string csv = reopened.ExportAuditCsv(second);
                Check(File.ReadAllText(csv).Contains("\"publish-recipe\",\"fixture\",\"success\"", StringComparison.Ordinal), "CSV audit export");
                reopened.Audit(second, "test", "=1+1,\"quoted\"", "success");
                Check(File.ReadAllText(reopened.ExportAuditCsv(second)).Contains("\"'=1+1,\"\"quoted\"\"\"", StringComparison.Ordinal), "CSV quoting and formula protection");

                // Keep the destination open without FileShare.Delete to force the atomic replacement to fail.
                using(var blocked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Throws<IOException>(() => reopened.CreateUser(second, "rollback", password, SecurityRole.Operator));
                Check(!reopened.ListUsers(second).Any(u => u.Username    == "rollback"), "atomic replacement failure rolls back user creation and audit");
                Check(!AuditLog.ReadRecords(auditPath).Any(e => e.Target == "rollback"), "failed replacement has no audit");

                // Competing stores must serialize the entire read/modify/write operation.
                var competing      = new SecurityStore(path, TimeSpan.FromMinutes(2), clock);
                var competingAdmin = competing.Login("admin2", password)!;
                Parallel.Invoke(() => reopened.CreateUser(second, "parallel1", password, SecurityRole.Operator), () => competing.CreateUser(competingAdmin, "parallel2", password, SecurityRole.Viewer));
                Check(reopened.ListUsers(second).Count(u => u.Username.StartsWith("parallel", StringComparison.Ordinal)) == 2, "concurrent stores retain both writes");
                var concurrentEntries = AuditLog.ReadRecords(auditPath);
                Check(concurrentEntries.Count(e => e.Target.StartsWith("parallel", StringComparison.Ordinal)) == 2, "concurrent audit retains both writes");

                // A malformed or missing store must not authorize or reopen as a first run.
                File.WriteAllText(path, "<security version=\"1\" initialized=\"true\"><users/></security>");
                Check(!reopened.IsAuthorized(second, SecurityPermission.View), "corrupt XML denies authorization");
                Throws<InvalidDataException>(() => new SecurityStore(path));
                File.Delete(path);
                Check(!competing.IsAuthorized(competingAdmin, SecurityPermission.View), "missing XML denies authorization");
                Throws<InvalidDataException>(() => new SecurityStore(path));
                Console.WriteLine("PASS SecurityVerification: XML/CSV, setup, roles, lockout, expiration, revocation, concurrent writes, audit atomicity, fail-closed");
                return 0;
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private static void Check(bool value, string name)
        {
            if(!value)
            {
                throw new InvalidOperationException("Security verification failed: " + name);
            }
        }

        private static void Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
            }
            catch(T)
            {
                return;
            }
            throw new InvalidOperationException("Expected exception: " + typeof(T).Name);
        }

        private sealed class TestClock : TimeProvider
        {
            private         long           _ticks;
            public override long           TimestampFrequency         { get => TimeSpan.TicksPerSecond; }
            public override long           GetTimestamp()             => _ticks;
            public override DateTimeOffset GetUtcNow()                => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(_ticks);
            internal        void           Advance(TimeSpan duration) => _ticks += duration.Ticks;
        }
    }
}
