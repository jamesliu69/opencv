using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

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
    private readonly string _path;
    private readonly string _lockPath;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<AuthSession, SessionState> _sessions = new();
    private readonly byte[] _dummySalt = RandomNumberGenerator.GetBytes(32);
    private sealed record SessionState(long Revision, long LastActivity);
    private sealed record Account(string Username, SecurityRole Role, bool Enabled, byte[] Salt,
        byte[] Hash, int Failures, long LockedUntil, long Revision);
    private sealed class State
    {
        internal bool Initialized;
        internal readonly Dictionary<string, Account> Users = new(StringComparer.OrdinalIgnoreCase);
        internal readonly List<XElement> Audit = new();
    }

    internal SecurityStore(string xmlPath, TimeSpan? inactivityTimeout = null, TimeProvider? clock = null)
    {
        _timeout = inactivityTimeout ?? TimeSpan.FromMinutes(15);
        if (_timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(inactivityTimeout));
        _clock = clock ?? TimeProvider.System;
        _path = Path.GetFullPath(xmlPath);
        _lockPath = _path + ".lock.txt";
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var lease = Acquire();
        if (!File.Exists(_path))
        {
            if (lease.Length != 0) throw new InvalidDataException("安全設定遺失，禁止重新初始化。");
            Save(new State());
        }
        else Load();
        if (lease.Length == 0)
        {
            lease.WriteByte(1);
            lease.Flush(flushToDisk: true);
        }
    }

    internal bool NeedsSetup
    {
        get
        {
            using var lease = Acquire();
            return !Load().Initialized;
        }
    }

    internal void CreateFirstAdministrator(string username, string password)
    {
        lock (_gate)
        {
            using var lease = Acquire();
            var state = Load();
            try
            {
                if (state.Initialized) throw new InvalidOperationException("已完成初始化。");
                ValidateUsername(username);
                ValidatePassword(password);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                WriteAudit(state, "<setup>", "setup", SafeTarget(username), "denied");
                Save(state);
                throw;
            }
            InsertUser(state, username, password, SecurityRole.Administrator);
            state.Initialized = true;
            WriteAudit(state, username, "setup", username, "success");
            Save(state);
        }
    }

    internal AuthSession? Login(string username, string password)
    {
        lock (_gate)
        {
            PruneSessions();
            using var lease = Acquire();
            var state = Load();
            Account? account = ValidUsername(username) && state.Initialized ? ReadAccount(state, username) : null;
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
                    state.Users[account.Username] = account with { Failures = failures, LockedUntil = until };
                }
                WriteAudit(state, account?.Username ?? "<unknown>", "login", SafeTarget(username), "denied");
                Save(state);
                return null;
            }
            state.Users[account.Username] = account with { Failures = 0, LockedUntil = 0 };
            WriteAudit(state, account.Username, "login", account.Username, "success");
            Save(state);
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
                using var lease = Acquire();
                return Authorized(Load(), session, permission, touch);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException
                or InvalidDataException or FormatException or OverflowException)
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
            using var lease = Acquire();
            var state = Load();
            if (Authorized(state, session, permission, touch)) return;
            WriteAudit(state, session?.Username ?? "<unknown>", "authorization", permission.ToString(), "denied");
            Save(state);
            throw new UnauthorizedAccessException("登入已失效或權限不足，請重新登入。");
        }
    }

    internal void Logout(AuthSession? session)
    {
        if (session is null) return;
        lock (_gate)
        {
            if (!_sessions.Remove(session)) return;
            using var lease = Acquire();
            var state = Load();
            WriteAudit(state, session.Username, "logout", session.Username, "success");
            Save(state);
        }
    }

    internal IReadOnlyList<SecurityUser> ListUsers(AuthSession session)
    {
        lock (_gate)
        {
            using var lease = Acquire();
            var state = Load();
            if (!Authorized(state, session, SecurityPermission.ManageUsers, true))
                throw new UnauthorizedAccessException("帳號管理權限不足。");
            long now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
            return state.Users.Values.OrderBy(a => a.Username, StringComparer.OrdinalIgnoreCase)
                .Select(a => new SecurityUser(a.Username, a.Role, a.Enabled,
                    a.LockedUntil > now ? DateTimeOffset.FromUnixTimeMilliseconds(a.LockedUntil) : null)).ToArray();
        }
    }

    internal void CreateUser(AuthSession session, string username, string password, SecurityRole role) =>
        AdminChange(session, "create-user", username, state =>
        {
            ValidateUsername(username);
            ValidatePassword(password);
            if (!Enum.IsDefined(role)) throw new ArgumentException("角色無效。");
            if (ReadAccount(state, username) is not null) throw new InvalidOperationException("帳號已存在。");
            InsertUser(state, username, password, role);
        });

    internal void SetEnabled(AuthSession session, string username, bool enabled) =>
        AdminChange(session, enabled ? "enable-user" : "disable-user", username, state =>
        {
            Account account = ReadAccount(state, username) ?? throw new InvalidOperationException("帳號不存在。");
            if (account.Enabled == enabled) return;
            if (!enabled && account.Role == SecurityRole.Administrator &&
                state.Users.Values.Count(a => a.Role == SecurityRole.Administrator && a.Enabled) <= 1)
                throw new InvalidOperationException("至少需要保留一個啟用中的管理員帳號。");
            state.Users[account.Username] = account with { Enabled = enabled, Revision = checked(account.Revision + 1) };
        });

    internal void ResetPassword(AuthSession session, string username, string password) =>
        AdminChange(session, "reset-password", username, state =>
        {
            ValidatePassword(password);
            Account account = ReadAccount(state, username) ?? throw new InvalidOperationException("帳號不存在。");
            long revision = checked(account.Revision + 1);
            byte[] salt = RandomNumberGenerator.GetBytes(32);
            state.Users[account.Username] = account with
            {
                Salt = salt, Hash = Derive(password, salt), Failures = 0, LockedUntil = 0, Revision = revision
            };
        });

    internal void Audit(AuthSession session, string action, string target, string outcome)
    {
        lock (_gate)
        {
            using var lease = Acquire();
            var state = Load();
            if (!Authorized(state, session, SecurityPermission.View, false))
            {
                WriteAudit(state, session?.Username ?? "<unknown>", "audit-denied", "", "denied");
                Save(state);
                throw new UnauthorizedAccessException("登入已失效。");
            }
            WriteAudit(state, session.Username, action, target, outcome);
            Save(state);
        }
    }

    // The XML is authoritative; export is a consistent, atomic snapshot of the committed audit.
    internal string ExportAuditCsv(AuthSession session)
    {
        lock (_gate)
        {
            using var lease = Acquire();
            var state = Load();
            if (!Authorized(state, session, SecurityPermission.ManageUsers, true))
                throw new UnauthorizedAccessException("帳號管理權限不足。");
            string path = Path.Combine(Path.GetDirectoryName(_path)!, Path.GetFileNameWithoutExtension(_path) + "-audit.csv");
            AtomicWrite(path, stream =>
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(true), leaveOpen: true);
                writer.WriteLine("occurred_at,actor,action,target,outcome");
                foreach (var entry in state.Audit)
                    writer.WriteLine(string.Join(",", AuditFields.Select(f => CsvField(Required(entry, f)))));
            });
            return path;
        }
    }

    private static string CsvField(string value)
    {
        if (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' ||
            value.StartsWith('\t') || value.StartsWith('\r') || value.StartsWith('\n'))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private void AdminChange(AuthSession session, string action, string username, Action<State> change)
    {
        lock (_gate)
        {
            using var lease = Acquire();
            var state = Load();
            try
            {
                if (!Authorized(state, session, SecurityPermission.ManageUsers, true))
                    throw new UnauthorizedAccessException("帳號管理權限不足。");
                change(state);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
            {
                WriteAudit(state, session?.Username ?? "<unknown>", action, SafeTarget(username), "denied");
                Save(state);
                throw;
            }
            WriteAudit(state, session.Username, action, SafeTarget(username), "success");
            Save(state);
        }
    }

    private bool Authorized(State data, AuthSession? session, SecurityPermission permission, bool touch)
    {
        PruneSessions();
        if (session is null || !_sessions.TryGetValue(session, out var state)) return false;
        Account? account = ReadAccount(data, session.Username);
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

    private static void InsertUser(State state, string username, string password, SecurityRole role)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(32);
        state.Users.Add(username, new Account(username, role, true, salt, Derive(password, salt), 0, 0, 1));
    }

    private static Account? ReadAccount(State state, string username) =>
        username is not null && state.Users.TryGetValue(username, out var account) ? account : null;

    private static readonly string[] AuditFields = ["occurred_at", "actor", "action", "target", "outcome"];
    private void WriteAudit(State state, string actor, string action, string target, string outcome) =>
        state.Audit.Add(new XElement("entry", new XAttribute("occurred_at", _clock.GetUtcNow().ToString("O")),
            new XAttribute("actor", actor), new XAttribute("action", action),
            new XAttribute("target", target), new XAttribute("outcome", outcome)));

    private FileStream Acquire()
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (elapsed.Elapsed < TimeSpan.FromSeconds(5)) { Thread.Sleep(25); }
        }
    }

    private static InvalidDataException InvalidStore() => new("安全 XML 格式或資料不一致。");
    private static string Required(XElement element, string name) =>
        (string?)element.Attribute(name) ?? throw InvalidStore();

    private State Load()
    {
        using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XDocument.Load(reader).Root ?? throw InvalidStore();
        if (root.Name != "security" || Required(root, "version") != "1") throw InvalidStore();
        string initialized = Required(root, "initialized");
        if (initialized is not ("true" or "false")) throw InvalidStore();
        var state = new State { Initialized = initialized == "true" };
        var sections = root.Elements().ToArray();
        if (sections.Length != 2 || sections[0].Name != "users" || sections[1].Name != "audit")
            throw InvalidStore();
        foreach (var user in sections[0].Elements())
        {
            if (user.Name != "user" || user.HasElements) throw InvalidStore();
            string username = Required(user, "username");
            int role = XmlConvert.ToInt32(Required(user, "role"));
            string enabled = Required(user, "enabled");
            byte[] salt = Convert.FromBase64String(Required(user, "salt"));
            byte[] hash = Convert.FromBase64String(Required(user, "hash"));
            int failures = XmlConvert.ToInt32(Required(user, "failures"));
            long until = XmlConvert.ToInt64(Required(user, "locked_until"));
            long revision = XmlConvert.ToInt64(Required(user, "revision"));
            if (!ValidUsername(username) || !Enum.IsDefined((SecurityRole)role) || enabled is not ("true" or "false") ||
                salt.Length != 32 || hash.Length != 32 || failures is < 0 or > MaxFailures ||
                until < 0 || until > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() ||
                ((failures == MaxFailures) != (until != 0)) || revision < 1 ||
                !state.Users.TryAdd(username, new Account(username, (SecurityRole)role, enabled == "true",
                    salt, hash, failures, until, revision)))
                throw InvalidStore();
        }
        if ((!state.Initialized && state.Users.Count != 0) ||
            (state.Initialized && !state.Users.Values.Any(a => a.Enabled && a.Role == SecurityRole.Administrator)))
            throw InvalidStore();
        foreach (var entry in sections[1].Elements())
        {
            if (entry.Name != "entry" || entry.HasElements ||
                AuditFields.Any(f => entry.Attribute(f) is null) ||
                !DateTimeOffset.TryParseExact(Required(entry, "occurred_at"), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _))
                throw InvalidStore();
            state.Audit.Add(entry);
        }
        return state;
    }

    private void Save(State state)
    {
        var document = new XDocument(new XElement("security", new XAttribute("version", "1"),
            new XAttribute("initialized", state.Initialized),
            new XElement("users", state.Users.Values.OrderBy(a => a.Username, StringComparer.OrdinalIgnoreCase)
                .Select(a => new XElement("user", new XAttribute("username", a.Username),
                    new XAttribute("role", (int)a.Role), new XAttribute("enabled", a.Enabled),
                    new XAttribute("salt", Convert.ToBase64String(a.Salt)),
                    new XAttribute("hash", Convert.ToBase64String(a.Hash)),
                    new XAttribute("failures", a.Failures), new XAttribute("locked_until", a.LockedUntil),
                    new XAttribute("revision", a.Revision)))),
            new XElement("audit", state.Audit)));
        AtomicWrite(_path, stream => document.Save(stream));
    }

    private static void AtomicWrite(string path, Action<FileStream> write)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
