using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace VisionPro.Security;

internal enum SecurityRole { Administrator, Engineer, Operator, Viewer }
internal enum SecurityPermission { View, Inspect, EditRecipes, ManageUsers }
internal sealed record SecurityUser(string Username, SecurityRole Role, bool Enabled, DateTimeOffset? LockedUntil);
internal sealed class AuthSession
{
    internal AuthSession(string username, SecurityRole role) => (Username, Role) = (username, role);
    internal string Username { get; }
    internal SecurityRole Role { get; }
}

internal sealed class SecurityStore
{
    private const int Iterations = 600_000;
    private const int MaxFailures = 5;
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(5);
    private readonly string _connectionString;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<AuthSession, SessionState> _sessions = new();
    private readonly byte[] _dummySalt = RandomNumberGenerator.GetBytes(32);
    private sealed record SessionState(long Revision, long LastActivity);
    private sealed record Account(string Username, SecurityRole Role, bool Enabled, byte[] Salt,
        byte[] Hash, int Failures, long LockedUntil, long Revision);

    internal SecurityStore(string databasePath, TimeSpan? inactivityTimeout = null, TimeProvider? clock = null)
    {
        _timeout = inactivityTimeout ?? TimeSpan.FromMinutes(15);
        if (_timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(inactivityTimeout));
        _clock = clock ?? TimeProvider.System;
        string path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 5
        }.ToString();
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        Execute(db, tx, """
            CREATE TABLE IF NOT EXISTS security_users (
                username TEXT PRIMARY KEY COLLATE NOCASE,
                role INTEGER NOT NULL CHECK(role BETWEEN 0 AND 3),
                enabled INTEGER NOT NULL CHECK(enabled IN (0,1)),
                salt BLOB NOT NULL CHECK(length(salt)=32),
                password_hash BLOB NOT NULL CHECK(length(password_hash)=32),
                failures INTEGER NOT NULL DEFAULT 0 CHECK(failures BETWEEN 0 AND 5),
                locked_until INTEGER NOT NULL DEFAULT 0,
                revision INTEGER NOT NULL DEFAULT 1
            );
            CREATE TABLE IF NOT EXISTS security_setup (
                id INTEGER PRIMARY KEY CHECK(id=1)
            );
            CREATE TABLE IF NOT EXISTS security_audit (
                id INTEGER PRIMARY KEY,
                occurred_at TEXT NOT NULL,
                actor TEXT NOT NULL,
                action TEXT NOT NULL,
                target TEXT NOT NULL,
                outcome TEXT NOT NULL
            );
            """);
        tx.Commit();
    }

    internal bool NeedsSetup
    {
        get
        {
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: true);
            bool initialized = Scalar(db, tx, "SELECT count(*) FROM security_setup") != 0;
            long users = Scalar(db, tx, "SELECT count(*) FROM security_users");
            if ((!initialized && users != 0) || (initialized && users == 0))
                throw new InvalidDataException("安全資料庫初始化狀態不一致。");
            tx.Commit();
            return !initialized;
        }
    }

    internal void CreateFirstAdministrator(string username, string password)
    {
        lock (_gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);
            try
            {
                if (Scalar(db, tx, "SELECT count(*) FROM security_setup") != 0 ||
                    Scalar(db, tx, "SELECT count(*) FROM security_users") != 0)
                    throw new InvalidOperationException("已完成初始化。");
                ValidateUsername(username);
                ValidatePassword(password);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                WriteAudit(db, tx, "<setup>", "setup", SafeTarget(username), "denied");
                tx.Commit();
                throw;
            }
            InsertUser(db, tx, username, password, SecurityRole.Administrator);
            Execute(db, tx, "INSERT INTO security_setup(id) VALUES(1)");
            WriteAudit(db, tx, username, "setup", username, "success");
            tx.Commit();
        }
    }

    internal AuthSession? Login(string username, string password)
    {
        lock (_gate)
        {
            PruneSessions();
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);
            Account? account = ValidUsername(username) &&
                Scalar(db, tx, "SELECT count(*) FROM security_setup") == 1 ? ReadAccount(db, tx, username) : null;
            long now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
            bool valid = password is { Length: > 0 and <= 1024 } &&
                Verify(password, account?.Salt ?? _dummySalt, account?.Hash ?? new byte[32]);
            bool locked = account is not null && account.LockedUntil > now;
            if (account is null || !account.Enabled || locked || !valid)
            {
                if (account is { Enabled: true } && !locked)
                {
                    int failures = (account.LockedUntil == 0 ? account.Failures : 0) + 1;
                    long until = failures >= MaxFailures ? checked(now + (long)Lockout.TotalMilliseconds) : 0;
                    Execute(db, tx, "UPDATE security_users SET failures=$fail,locked_until=$until WHERE username=$user",
                        ("$fail", failures), ("$until", until), ("$user", account.Username));
                }
                WriteAudit(db, tx, account?.Username ?? "<unknown>", "login", SafeTarget(username), "denied");
                tx.Commit();
                return null;
            }
            Execute(db, tx, "UPDATE security_users SET failures=0,locked_until=0 WHERE username=$user",
                ("$user", account.Username));
            WriteAudit(db, tx, account.Username, "login", account.Username, "success");
            tx.Commit();
            var session = new AuthSession(account.Username, account.Role);
            _sessions.Add(session, new SessionState(account.Revision, _clock.GetTimestamp()));
            return session;
        }
    }

    internal bool IsAuthorized(AuthSession? session, SecurityPermission permission, bool touch = false)
    {
        lock (_gate)
        {
            try
            {
                using var db = Open();
                using var tx = db.BeginTransaction(deferred: true);
                bool allowed = Authorized(db, tx, session, permission, touch);
                tx.Commit();
                return allowed;
            }
            catch (SqliteException)
            {
                if (session is not null) _sessions.Remove(session);
                return false;
            }
        }
    }

    internal void Require(AuthSession? session, SecurityPermission permission, bool touch = true)
    {
        lock (_gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);
            if (Authorized(db, tx, session, permission, touch))
            {
                tx.Commit();
                return;
            }
            WriteAudit(db, tx, session?.Username ?? "<unknown>", "authorization", permission.ToString(), "denied");
            tx.Commit();
            throw new UnauthorizedAccessException("登入已失效或權限不足，請重新登入。");
        }
    }

    internal void Logout(AuthSession? session)
    {
        if (session is null) return;
        lock (_gate)
        {
            if (!_sessions.Remove(session)) return;
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);
            WriteAudit(db, tx, session.Username, "logout", session.Username, "success");
            tx.Commit();
        }
    }

    internal IReadOnlyList<SecurityUser> ListUsers(AuthSession session)
    {
        lock (_gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: true);
            if (!Authorized(db, tx, session, SecurityPermission.ManageUsers, true))
                throw new UnauthorizedAccessException("帳號管理權限不足。");
            using var cmd = Command(db, tx, "SELECT username,role,enabled,locked_until FROM security_users ORDER BY username");
            var users = new List<SecurityUser>();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    long until = reader.GetInt64(3);
                    users.Add(new SecurityUser(reader.GetString(0), (SecurityRole)reader.GetInt32(1),
                        reader.GetBoolean(2), until > _clock.GetUtcNow().ToUnixTimeMilliseconds()
                            ? DateTimeOffset.FromUnixTimeMilliseconds(until) : null));
                }
            }
            tx.Commit();
            return users;
        }
    }

    internal void CreateUser(AuthSession session, string username, string password, SecurityRole role) =>
        AdminChange(session, "create-user", username, (db, tx) =>
        {
            ValidateUsername(username);
            ValidatePassword(password);
            if (!Enum.IsDefined(role)) throw new ArgumentException("角色無效。");
            if (ReadAccount(db, tx, username) is not null) throw new InvalidOperationException("帳號已存在。");
            InsertUser(db, tx, username, password, role);
        });

    internal void SetEnabled(AuthSession session, string username, bool enabled) =>
        AdminChange(session, enabled ? "enable-user" : "disable-user", username, (db, tx) =>
        {
            Account account = ReadAccount(db, tx, username) ?? throw new InvalidOperationException("帳號不存在。");
            if (account.Enabled == enabled) return;
            if (!enabled && account.Role == SecurityRole.Administrator &&
                Scalar(db, tx, "SELECT count(*) FROM security_users WHERE role=0 AND enabled=1") <= 1)
                throw new InvalidOperationException("至少需要保留一個啟用中的管理員帳號。");
            Execute(db, tx, "UPDATE security_users SET enabled=$enabled,revision=revision+1 WHERE username=$user",
                ("$enabled", enabled ? 1 : 0), ("$user", account.Username));
        });

    internal void ResetPassword(AuthSession session, string username, string password) =>
        AdminChange(session, "reset-password", username, (db, tx) =>
        {
            ValidatePassword(password);
            Account account = ReadAccount(db, tx, username) ?? throw new InvalidOperationException("帳號不存在。");
            byte[] salt = RandomNumberGenerator.GetBytes(32);
            byte[] hash = Derive(password, salt);
            try
            {
                Execute(db, tx, """
                    UPDATE security_users SET salt=$salt,password_hash=$hash,failures=0,locked_until=0,
                    revision=revision+1 WHERE username=$user
                    """, ("$salt", salt), ("$hash", hash), ("$user", account.Username));
            }
            finally { CryptographicOperations.ZeroMemory(hash); }
        });

    internal void Audit(AuthSession session, string action, string target, string outcome)
    {
        lock (_gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);
            if (!Authorized(db, tx, session, SecurityPermission.View, false))
            {
                WriteAudit(db, tx, session?.Username ?? "<unknown>", "audit-denied", "", "denied");
                tx.Commit();
                throw new UnauthorizedAccessException("登入已失效。");
            }
            WriteAudit(db, tx, session.Username, action, target, outcome);
            tx.Commit();
        }
    }

    private void AdminChange(AuthSession session, string action, string username,
        Action<SqliteConnection, SqliteTransaction> change)
    {
        lock (_gate)
        {
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);
            try
            {
                if (!Authorized(db, tx, session, SecurityPermission.ManageUsers, true))
                    throw new UnauthorizedAccessException("帳號管理權限不足。");
                change(db, tx);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
            {
                WriteAudit(db, tx, session?.Username ?? "<unknown>", action, SafeTarget(username), "denied");
                tx.Commit();
                throw;
            }
            WriteAudit(db, tx, session.Username, action, SafeTarget(username), "success");
            tx.Commit();
        }
    }

    private bool Authorized(SqliteConnection db, SqliteTransaction tx, AuthSession? session,
        SecurityPermission permission, bool touch)
    {
        PruneSessions();
        if (session is null || !_sessions.TryGetValue(session, out var state)) return false;
        Account? account = ReadAccount(db, tx, session.Username);
        if (account is null || !account.Enabled || account.Revision != state.Revision || account.Role != session.Role)
        {
            _sessions.Remove(session);
            return false;
        }
        bool allowed = permission switch
        {
            SecurityPermission.View => Enum.IsDefined(account.Role),
            SecurityPermission.Inspect => account.Role is SecurityRole.Administrator or SecurityRole.Engineer or SecurityRole.Operator,
            SecurityPermission.EditRecipes => account.Role is SecurityRole.Administrator or SecurityRole.Engineer,
            SecurityPermission.ManageUsers => account.Role is SecurityRole.Administrator,
            _ => false
        };
        if (allowed && touch) _sessions[session] = state with { LastActivity = _clock.GetTimestamp() };
        return allowed;
    }

    private void PruneSessions()
    {
        foreach (var pair in _sessions.ToArray())
            if (_clock.GetElapsedTime(pair.Value.LastActivity) >= _timeout) _sessions.Remove(pair.Key);
    }

    private static bool ValidUsername(string? value) => value is { Length: >= 1 and <= 64 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');
    private static void ValidateUsername(string username)
    {
        if (!ValidUsername(username)) throw new ArgumentException("帳號限 1–64 個英數字、句點、底線或連字號。");
    }
    private static void ValidatePassword(string password)
    {
        if (password is not { Length: >= 12 and <= 1024 } || string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("密碼須為 12–1024 個字元，且不可全部為空白。");
    }
    private static string SafeTarget(string? username) => ValidUsername(username) ? username! : "<invalid>";
    private static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
    private static bool Verify(string password, byte[] salt, byte[] expected)
    {
        byte[] actual = Derive(password, salt);
        try { return CryptographicOperations.FixedTimeEquals(actual, expected); }
        finally { CryptographicOperations.ZeroMemory(actual); }
    }

    private static void InsertUser(SqliteConnection db, SqliteTransaction tx, string username, string password, SecurityRole role)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(32);
        byte[] hash = Derive(password, salt);
        try
        {
            Execute(db, tx, "INSERT INTO security_users(username,role,enabled,salt,password_hash) VALUES($user,$role,1,$salt,$hash)",
                ("$user", username), ("$role", (int)role), ("$salt", salt), ("$hash", hash));
        }
        finally { CryptographicOperations.ZeroMemory(hash); }
    }

    private static Account? ReadAccount(SqliteConnection db, SqliteTransaction tx, string username)
    {
        using var cmd = Command(db, tx,
            "SELECT username,role,enabled,salt,password_hash,failures,locked_until,revision FROM security_users WHERE username=$user",
            ("$user", username));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new Account(reader.GetString(0), (SecurityRole)reader.GetInt32(1), reader.GetBoolean(2),
            (byte[])reader[3], (byte[])reader[4], reader.GetInt32(5), reader.GetInt64(6), reader.GetInt64(7)) : null;
    }

    private void WriteAudit(SqliteConnection db, SqliteTransaction tx, string actor, string action, string target, string outcome) =>
        Execute(db, tx, "INSERT INTO security_audit(occurred_at,actor,action,target,outcome) VALUES($at,$actor,$action,$target,$outcome)",
            ("$at", _clock.GetUtcNow().ToString("O")), ("$actor", actor), ("$action", action), ("$target", target), ("$outcome", outcome));

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "PRAGMA synchronous=FULL;";
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }
    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object Value)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }
    private static void Execute(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object Value)[] args)
    {
        using var cmd = Command(db, tx, sql, args);
        cmd.ExecuteNonQuery();
    }
    private static long Scalar(SqliteConnection db, SqliteTransaction tx, string sql)
    {
        using var cmd = Command(db, tx, sql);
        return (long)cmd.ExecuteScalar()!;
    }
}
