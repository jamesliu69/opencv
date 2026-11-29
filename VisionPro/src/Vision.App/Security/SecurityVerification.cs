using Microsoft.Data.Sqlite;

namespace VisionPro.Security;

/// <summary>真實 SQLite 隔離驗證，不接觸產品資料庫。</summary>
internal static class SecurityVerification
{
    internal static int Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "VisionPro-Security-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "security.sqlite");
            var clock = new TestClock();
            var store = new SecurityStore(path, TimeSpan.FromMinutes(2), clock);
            const string password = "test-only-A123456!";
            const string replacement = "test-only-B123456!";
            Check(store.NeedsSetup, "first run");
            Check(store.Login("admin", password) is null, "no default credentials");
            Throws<ArgumentException>(() => store.CreateFirstAdministrator("admin", "short"));
            store.CreateFirstAdministrator("admin", password);
            Check(!store.NeedsSetup, "setup complete");
            Throws<InvalidOperationException>(() => store.CreateFirstAdministrator("other", password));
            var admin = store.Login("ADMIN", password) ?? throw new Exception("case-insensitive login");
            foreach (var p in Enum.GetValues<SecurityPermission>())
                Check(store.IsAuthorized(admin, p), "admin " + p);
            Throws<InvalidOperationException>(() => store.SetEnabled(admin, "admin", false));
            store.CreateUser(admin, "engineer", password, SecurityRole.Engineer);
            store.CreateUser(admin, "operator", password, SecurityRole.Operator);
            store.CreateUser(admin, "viewer", password, SecurityRole.Viewer);
            Throws<InvalidOperationException>(() => store.CreateUser(admin, "VIEWER", password, SecurityRole.Viewer));
            var engineer = store.Login("engineer", password)!;
            var op = store.Login("operator", password)!;
            var viewer = store.Login("viewer", password)!;
            Check(store.IsAuthorized(engineer, SecurityPermission.EditRecipes) &&
                !store.IsAuthorized(engineer, SecurityPermission.ManageUsers), "engineer permissions");
            Check(store.IsAuthorized(op, SecurityPermission.Inspect) &&
                !store.IsAuthorized(op, SecurityPermission.EditRecipes), "operator permissions");
            Check(store.IsAuthorized(viewer, SecurityPermission.View) &&
                !store.IsAuthorized(viewer, SecurityPermission.Inspect), "viewer permissions");
            Throws<UnauthorizedAccessException>(() => store.CreateUser(op, "unauthorized", password, SecurityRole.Administrator));
            Check(!store.IsAuthorized(new AuthSession("admin", SecurityRole.Administrator), SecurityPermission.ManageUsers),
                "forged session");
            store.Audit(admin, "publish-recipe", "fixture", "success");

            // Each account has an independent random salt and a 32-byte derived hash.
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT count(DISTINCT hex(salt)),count(DISTINCT hex(password_hash)),min(length(password_hash)) FROM security_users";
            using (var reader = cmd.ExecuteReader())
            {
                Check(reader.Read() && reader.GetInt32(0) == 4 && reader.GetInt32(1) == 4 &&
                    reader.GetInt32(2) == 32, "salt and hash uniqueness");
            }

            for (int i = 0; i < 5; i++) Check(store.Login("viewer", "incorrect") is null, "wrong password");
            var reopened = new SecurityStore(path, TimeSpan.FromMinutes(2), clock);
            Check(!reopened.NeedsSetup, "setup persists");
            Check(reopened.Login("viewer", password) is null, "lockout persists across store restart");
            Check(!reopened.IsAuthorized(admin, SecurityPermission.ManageUsers), "session cannot cross stores");
            clock.Advance(TimeSpan.FromMinutes(5));
            Check(!store.IsAuthorized(admin, SecurityPermission.View), "idle timeout");
            Check(reopened.Login("viewer", password) is not null, "lockout expires");
            admin = store.Login("admin", password)!;
            var admin2 = reopened.Login("admin", password)!;
            viewer = reopened.Login("viewer", password)!;
            store.ResetPassword(admin, "viewer", replacement);
            Check(!reopened.IsAuthorized(viewer, SecurityPermission.View), "reset revokes other-store session");
            Check(reopened.Login("viewer", password) is null, "old password invalid");
            viewer = reopened.Login("viewer", replacement)!;
            Check(viewer is not null, "new password works");
            store.SetEnabled(admin, "viewer", false);
            Check(!reopened.IsAuthorized(viewer, SecurityPermission.View) &&
                reopened.Login("viewer", replacement) is null, "disabled account denied");
            store.SetEnabled(admin, "viewer", true);
            viewer = store.Login("viewer", replacement)!;
            Check(viewer is not null, "reenabled account works");
            store.Logout(viewer);
            Check(!store.IsAuthorized(viewer, SecurityPermission.View), "logout revokes");
            store.CreateUser(admin, "admin2", password, SecurityRole.Administrator);
            var second = reopened.Login("admin2", password) ?? throw new Exception("second admin login failed");
            store.SetEnabled(admin, "admin", false);
            Check(!reopened.IsAuthorized(admin2, SecurityPermission.ManageUsers), "self-disable revokes all sessions");
            Throws<InvalidOperationException>(() => reopened.SetEnabled(second, "admin2", false));
            clock.Advance(TimeSpan.FromMinutes(1));
            Check(reopened.IsAuthorized(second, SecurityPermission.View, touch: true), "activity renews");
            clock.Advance(TimeSpan.FromMinutes(1.5));
            Check(reopened.IsAuthorized(second, SecurityPermission.View), "still active after renewal");
            clock.Advance(TimeSpan.FromSeconds(31));
            Check(!reopened.IsAuthorized(second, SecurityPermission.View), "polling does not renew");

            cmd.CommandText = "SELECT count(*) FROM security_audit WHERE action='publish-recipe' AND actor='admin' AND target='fixture' AND outcome='success'";
            Check(Convert.ToInt64(cmd.ExecuteScalar()) == 1, "durable operation audit");
            cmd.CommandText = "SELECT count(*) FROM security_audit WHERE outcome='denied'";
            Check(Convert.ToInt64(cmd.ExecuteScalar()) >= 10, "durable denied audit");
            cmd.CommandText = "SELECT count(*) FROM security_audit WHERE instr(actor||action||target||outcome,$secret)>0";
            cmd.Parameters.AddWithValue("$secret", password);
            Check(Convert.ToInt64(cmd.ExecuteScalar()) == 0, "no password in audit");
            cmd.Parameters.Clear();

            // An audit write failure must roll back the accompanying privileged account change.
            second = reopened.Login("admin2", password)!;
            cmd.CommandText = "CREATE TRIGGER reject_audit BEFORE INSERT ON security_audit BEGIN SELECT RAISE(ABORT,'fixture failure'); END";
            cmd.ExecuteNonQuery();
            Throws<SqliteException>(() => reopened.CreateUser(second, "rollback", password, SecurityRole.Operator));
            cmd.CommandText = "SELECT count(*) FROM security_users WHERE username='rollback'";
            Check(Convert.ToInt64(cmd.ExecuteScalar()) == 0, "audit failure rolls back user creation");
            cmd.CommandText = "DROP TRIGGER reject_audit";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "DROP TABLE security_users";
            cmd.ExecuteNonQuery();
            Check(!reopened.IsAuthorized(second, SecurityPermission.View), "database failure denies authorization");
            Console.WriteLine("PASS SecurityVerification: isolated SQLite, setup, roles, lockout, expiration, revocation, audit atomicity");
            return 0;
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException("Security verification failed: " + name);
    }
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected exception: " + typeof(T).Name);
    }

    private sealed class TestClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(_ticks);
        internal void Advance(TimeSpan duration) => _ticks += duration.Ticks;
    }
}
