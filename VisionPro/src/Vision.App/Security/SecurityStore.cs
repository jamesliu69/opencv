using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro.Security
{
    internal enum SecurityRole
    {
        Administrator,
        Engineer,
        Operator,
        Viewer,
    }

    internal enum SecurityPermission
    {
        View,
        Inspect,
        EditRecipes,
        ManageUsers,
    }

    internal sealed record SecurityUser(string Username, SecurityRole Role, bool Enabled, DateTimeOffset? LockedUntil);

    internal sealed class AuthSession
    {
        internal AuthSession(string username, SecurityRole role) => (Username, Role) = (username, role);
        internal string       Username { get; }
        internal SecurityRole Role     { get; }
    }

    /// <summary>以 Users.xml 保存帳號與小型中繼資料，並將稽核鏈存於相鄰附加檔。</summary>
    internal sealed class SecurityStore
    {
        private const           int      Iterations  = 600_000;
        private const           int      MaxFailures = 5;
        private static readonly TimeSpan Lockout     = TimeSpan.FromMinutes(5);

        private static readonly string[]                              AuditFields = ["occurred_at", "actor", "action", "target", "outcome"];
        /// <summary>同目錄稽核鏈檔案路徑，與 Users.xml 的帳號資料分離。</summary>
        private readonly        string                                _auditPath;
        private readonly        TimeProvider                          _clock;
        private readonly        byte[]                                _dummySalt = RandomNumberGenerator.GetBytes(32);
        private readonly        object                                _gate      = new();
        private readonly        string                                _lockPath;
        private readonly        string                                _path;
        private readonly        Dictionary<AuthSession, SessionState> _sessions = new();
        private readonly        TimeSpan                              _timeout;

        /// <summary>初始化安全存放區，必要時建立 v2 帳號檔及具 ACL 的 genesis 稽核鏈。</summary>
        internal SecurityStore(string xmlPath, TimeSpan? inactivityTimeout = null, TimeProvider? clock = null)
        {
            _timeout = inactivityTimeout ?? TimeSpan.FromMinutes(15);

            if(_timeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(inactivityTimeout));
            }
            _clock     = clock ?? TimeProvider.System;
            _path      = Path.GetFullPath(xmlPath);
            _auditPath = Path.Combine(Path.GetDirectoryName(_path)!, Path.GetFileNameWithoutExtension(_path) + ".audit.log");
            _lockPath  = _path + ".lock.txt";
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using var lease = Acquire();

            if(!File.Exists(_path))
            {
                if(lease.Length != 0 || File.Exists(_auditPath))
                {
                    throw new InvalidDataException("安全設定遺失，禁止重新初始化。");
                }
                var                    state   = new State();
                AuditReplacementResult created = AuditLog.ReplaceChain(_auditPath, [AuditRecord.Create(_clock.GetUtcNow(), "<system>", AuditLog.GenesisAction, Path.GetFileName(_auditPath), "created")]);
                state.AuditHead      = created.Chain.HeadHash;
                state.AuditCount     = created.Chain.Count;
                state.AuditAclStatus = created.ProtectionStatus;
                SaveMetadata(state);
            }
            else
            {
                Load();
            }

            if(lease.Length == 0)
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

        /// <summary>回傳 Users.xml 保存的稽核檔 DACL 套用狀態。</summary>
        internal string AuditProtectionStatus
        {
            get
            {
                using var lease = Acquire();
                return Load().AuditAclStatus;
            }
        }

        /// <summary>只在尚未初始化的空存放區建立預設管理員，並以同一把檔案鎖保護重入。</summary>
        internal bool InitializeDefaultAdministrator()
        {
            lock(_gate)
            {
                using var lease = Acquire();
                var       state = Load();

                if(state.Initialized)
                {
                    return false;
                }

                if(state.Users.Count != 0)
                {
                    throw InvalidStore();
                }
                InsertUser(state, "admin", "", SecurityRole.Administrator);
                state.Initialized = true;
                WriteAudit(state, "admin", "setup", "admin", "success");
                Save(state);
                return true;
            }
        }

        internal void CreateFirstAdministrator(string username, string password)
        {
            lock(_gate)
            {
                using var lease = Acquire();
                var       state = Load();

                try
                {
                    if(state.Initialized)
                    {
                        throw new InvalidOperationException("已完成初始化。");
                    }
                    ValidateUsername(username);
                    ValidatePassword(password);
                }
                catch(Exception ex) when(ex is ArgumentException or InvalidOperationException)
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

        /// <summary>以固定操作員權限建立免密碼的內建 user 工作階段。</summary>
        internal AuthSession StartUserSession()
        {
            lock(_gate)
            {
                using var lease = Acquire();
                var       state = Load();

                if(!state.Initialized)
                {
                    throw InvalidStore();
                }
                return CompleteLogin(state, "user", SecurityRole.Operator, null);
            }
        }

        /// <summary>依管理員帳號套用與一般登入相同的鎖定、失敗計數及成功重設；未提供密碼時只探查空密碼。</summary>
        internal AuthSession? SwitchToAdministrator(string? password = null)
        {
            lock(_gate)
            {
                using var lease          = Acquire();
                var       state          = Load();
                PruneSessions(state);
                var       administrators = state.Users.Values.Where(a => a.Enabled && a.Role == SecurityRole.Administrator);
                var       account        = administrators.FirstOrDefault(a => a.Username.Equals("admin", StringComparison.OrdinalIgnoreCase)) ?? administrators.MinBy(a => a.Username, StringComparer.OrdinalIgnoreCase) ?? throw InvalidStore();

                return Authenticate(state, account, account.Username, password ?? "", password is not null);
            }
        }

        /// <summary>依帳號 salt/hash 驗證登入，並更新失敗鎖定狀態與稽核鏈。</summary>
        internal AuthSession? Login(string username, string password)
        {
            lock(_gate)
            {
                using var lease   = Acquire();
                var       state   = Load();
                PruneSessions(state);
                Account?  account = ValidUsername(username) && state.Initialized ? ReadAccount(state, username) : null;
                return Authenticate(state, account, username, password, countFailure: true);
            }
        }

        /// <summary>共用帳號密碼驗證、失敗鎖定、稽核與成功後重設計數的登入流程。</summary>
        private AuthSession? Authenticate(State state, Account? account, string username, string password, bool countFailure)
        {
            long now    = _clock.GetUtcNow().ToUnixTimeMilliseconds();
            bool valid  = password.Length <= 1024 && Verify(password, account?.Salt ?? _dummySalt, account?.Hash ?? new byte[32]);
            bool locked = account is not null && account.LockedUntil > now;

            if(account is null || !account.Enabled || locked || !valid)
            {
                if(countFailure && account is { Enabled: true } && !locked)
                {
                    int  failures = (account.LockedUntil == 0 ? account.Failures : 0) + 1;
                    long until    = failures >= MaxFailures ? checked(now + (long)Lockout.TotalMilliseconds) : 0;
                    state.Users[account.Username] = account with { Failures = failures, LockedUntil = until };
                }

                if(countFailure)
                {
                    WriteAudit(state, account?.Username ?? "<unknown>", "login", SafeTarget(username), "denied");
                    Save(state);
                }
                return null;
            }
            state.Users[account.Username] = account with { Failures = 0, LockedUntil = 0 };
            return CompleteLogin(state, account.Username, account.Role, account.Revision);
        }

        /// <summary>成功寫入登入稽核後，在目前存放區登記有效工作階段。</summary>
        private AuthSession CompleteLogin(State state, string username, SecurityRole role, long? revision)
        {
            WriteAudit(state, username, "login", username, "success");
            Save(state);
            var session = new AuthSession(username, role);
            _sessions.Add(session, new SessionState(revision, _clock.GetTimestamp()));
            return session;
        }

        internal bool IsAuthorized(AuthSession? session, SecurityPermission permission, bool touch = false)
        {
            lock(_gate)
            {
                try
                {
                    using var lease = Acquire();
                    return Authorized(Load(), session, permission, touch);
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or XmlException or InvalidDataException or FormatException or OverflowException)
                {
                    if(session is not null)
                    {
                        _sessions.Remove(session);
                    }
                    return false;
                }
            }
        }

        internal void Require(AuthSession? session, SecurityPermission permission, bool touch = true)
        {
            lock(_gate)
            {
                using var lease = Acquire();
                var       state = Load();

                if(Authorized(state, session, permission, touch))
                {
                    return;
                }
                WriteAudit(state, session?.Username ?? "<unknown>", "authorization", permission.ToString(), "denied");
                Save(state);
                throw new UnauthorizedAccessException("登入已失效或權限不足，請重新登入。");
            }
        }

        internal void Logout(AuthSession? session)
        {
            if(session is null)
            {
                return;
            }

            lock(_gate)
            {
                if(!_sessions.Remove(session))
                {
                    return;
                }
                using var lease = Acquire();
                var       state = Load();
                WriteAudit(state, session.Username, "logout", session.Username, "success");
                Save(state);
            }
        }

        internal IReadOnlyList<SecurityUser> ListUsers(AuthSession session)
        {
            lock(_gate)
            {
                using var lease = Acquire();
                var       state = Load();

                if(!Authorized(state, session, SecurityPermission.ManageUsers, true))
                {
                    throw new UnauthorizedAccessException("帳號管理權限不足。");
                }
                long now = _clock.GetUtcNow().ToUnixTimeMilliseconds();
                return state.Users.Values.OrderBy(a => a.Username, StringComparer.OrdinalIgnoreCase).Select(a => new SecurityUser(a.Username, a.Role, a.Enabled, a.LockedUntil > now ? DateTimeOffset.FromUnixTimeMilliseconds(a.LockedUntil) : null)).ToArray();
            }
        }

        internal void CreateUser(AuthSession session, string username, string password, SecurityRole role) => AdminChange(session, "create-user", username, state =>
        {
            ValidateUsername(username);
            ValidatePassword(password);

            if(!Enum.IsDefined(role))
            {
                throw new ArgumentException("角色無效。");
            }

            if(ReadAccount(state, username) is not null)
            {
                throw new InvalidOperationException("帳號已存在。");
            }
            InsertUser(state, username, password, role);
        });

        internal void SetEnabled(AuthSession session, string username, bool enabled) => AdminChange(session, enabled ? "enable-user" : "disable-user", username, state =>
        {
            Account account = ReadAccount(state, username) ?? throw new InvalidOperationException("帳號不存在。");

            if(account.Enabled == enabled)
            {
                return;
            }

            if(!enabled && account.Role == SecurityRole.Administrator && state.Users.Values.Count(a => a.Role == SecurityRole.Administrator && a.Enabled) <= 1)
            {
                throw new InvalidOperationException("至少需要保留一個啟用中的管理員帳號。");
            }
            state.Users[account.Username] = account with { Enabled = enabled, Revision = checked(account.Revision + 1) };
        });

        /// <summary>更換帳號密碼並撤銷舊工作階段；管理員可將密碼設為空白。</summary>
        internal void ResetPassword(AuthSession session, string username, string password) => AdminChange(session, "reset-password", username, state =>
        {
            Account account = ReadAccount(state, username) ?? throw new InvalidOperationException("帳號不存在。");

            if(account.Role != SecurityRole.Administrator)
            {
                ValidatePassword(password);
            }
            else if(password is not { Length: <= 1024 })
            {
                throw new ArgumentException("管理員密碼最多 1024 個字元。");
            }
            long   revision = checked(account.Revision + 1);
            byte[] salt     = RandomNumberGenerator.GetBytes(32);
            state.Users[account.Username] = account with { Salt = salt, Hash = Derive(password, salt), Failures = 0, LockedUntil = 0, Revision = revision };
        });

        /// <summary>拒絕保留 marker action 後，驗證登入狀態並附加稽核列及更新 Users.xml 鏈中繼資料。</summary>
        internal void Audit(AuthSession session, string action, string target, string outcome)
        {
            ArgumentNullException.ThrowIfNull(action);

            if(action.StartsWith("@visionpro/", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("稽核 action 不可使用保留前綴。", nameof(action));
            }

            lock(_gate)
            {
                using var lease = Acquire();
                var       state = Load();

                if(!Authorized(state, session, SecurityPermission.View, false))
                {
                    WriteAudit(state, session?.Username ?? "<unknown>", "audit-denied", "", "denied");
                    Save(state);
                    throw new UnauthorizedAccessException("登入已失效。");
                }
                WriteAudit(state, session.Username, action, target, outcome);
                Save(state);
            }
        }

        /// <summary>以串流方式驗證稽核鏈並原子匯出五欄 CSV。</summary>
        internal string ExportAuditCsv(AuthSession session)
        {
            lock(_gate)
            {
                using var lease = Acquire();
                var       state = Load();

                if(!Authorized(state, session, SecurityPermission.ManageUsers, true))
                {
                    throw new UnauthorizedAccessException("帳號管理權限不足。");
                }
                string path = Path.Combine(Path.GetDirectoryName(_path)!, Path.GetFileNameWithoutExtension(_path) + "-audit.csv");
                return AuditLog.ExportCsv(_auditPath, path, state.AuditHead, state.AuditCount);
            }
        }

        /// <summary>串流驗證稽核雜湊鏈及 Users.xml 中繼資料的一致性。</summary>
        internal AuditIntegrityResult VerifyAuditIntegrity()
        {
            using var lease = Acquire();
            State     state = Load();
            return AuditLog.Verify(_auditPath, state.AuditHead, state.AuditCount);
        }

        /// <summary>僅管理員可壓縮稽核鏈，保留期限內記錄並回報移除及位元組摘要。</summary>
        internal AuditCompactSummary CompactAudit(AuthSession session, TimeSpan retention)
        {
            if(retention < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(retention));
            }

            lock(_gate)
            {
                using var lease = Acquire();
                State     state = Load();

                if(!Authorized(state, session, SecurityPermission.ManageUsers, true))
                {
                    WriteAudit(state, session?.Username ?? "<unknown>", "compact-audit", "retention", "denied");
                    Save(state);
                    throw new UnauthorizedAccessException("僅管理員可壓縮稽核檔。");
                }
                AuditIntegrityResult before = AuditLog.Verify(_auditPath, state.AuditHead, state.AuditCount);

                if(!before.IsComplete)
                {
                    throw new InvalidDataException($"稽核完整性驗證失敗，拒絕壓縮：第 {before.FirstMismatchLine} 行，{before.FirstMismatchReason}");
                }
                DateTimeOffset cutoff       = _clock.GetUtcNow() - retention;
                long           removed      = 0,    retained    = 0;
                string?        firstRemoved = null, lastRemoved = null;

                foreach(AuditRecord entry in AuditLog.ReadRecords(_auditPath))
                {
                    if(!IsProtectedMarker(entry.Action) && ParseAuditTime(entry.OccurredAt) < cutoff)
                    {
                        removed++;
                        firstRemoved ??= entry.OccurredAt;
                        lastRemoved  =   entry.OccurredAt;
                    }
                    else
                    {
                        retained++;
                    }
                }
                string                   markerTarget = $"removed={removed};first={firstRemoved ?? "none"};last={lastRemoved ?? "none"}";
                var                      marker       = AuditRecord.Create(_clock.GetUtcNow(), session.Username, AuditLog.CompactionAction, markerTarget, $"removed={removed};retained={retained}");
                IEnumerable<AuditRecord> compacted    = CompactedRecords(marker, _auditPath, cutoff);
                AuditReplacementResult   replaced;

                try
                {
                    replaced = AuditLog.ReplaceChain(_auditPath, compacted, chain =>
                    {
                        state.PendingCompaction = chain;
                        SaveMetadata(state);
                    });
                }
                catch(AuditAclRestoreException restoreFailure)
                {
                    state.AuditAclStatus = restoreFailure.Status;
                    SaveMetadata(state);
                    throw;
                }
                catch
                {
                    if(state.PendingCompaction is not null)
                    {
                        AuditIntegrityResult current = AuditLog.Verify(_auditPath);

                        if(current.ChainValid && current.TotalEntries == state.AuditCount && current.ActualHead == state.AuditHead)
                        {
                            AuditProtectionResult restored = AuditLog.ApplyAcl(_auditPath);

                            if(!restored.IsProtected)
                            {
                                state.AuditAclStatus = AuditLog.AclRestoreFailurePrefix + restored.Status;
                                SaveMetadata(state);
                                throw new UnauthorizedAccessException("壓縮失敗後稽核 DACL 還原失敗，保留復原旗標並拒絕繼續。");
                            }
                            state.AuditAclStatus    = restored.Status;
                            state.PendingCompaction = null;
                            SaveMetadata(state);
                        }
                        else if(current.ChainValid && current.ActualHead == state.PendingCompaction.HeadHash && current.TotalEntries == state.PendingCompaction.Count)
                        {
                            AuditProtectionResult restored = AuditLog.ApplyAcl(_auditPath);

                            if(!restored.IsProtected)
                            {
                                state.AuditAclStatus = AuditLog.AclRestoreFailurePrefix + restored.Status;
                                SaveMetadata(state);
                                throw new UnauthorizedAccessException("壓縮替換後稽核 DACL 還原失敗，保留復原旗標並拒絕繼續。");
                            }
                            state.AuditHead         = current.ActualHead;
                            state.AuditCount        = current.TotalEntries;
                            state.AuditAclStatus    = restored.Status;
                            state.PendingCompaction = null;
                            SaveMetadata(state);
                        }
                    }
                    throw;
                }
                state.AuditHead         = replaced.Chain.HeadHash;
                state.AuditCount        = replaced.Chain.Count;
                state.AuditAclStatus    = replaced.ProtectionStatus;
                state.PendingCompaction = null;
                SaveMetadata(state);
                return new AuditCompactSummary(removed, retained, replaced.BytesBefore, replaced.BytesAfter, state.AuditAclStatus);
            }
        }

        /// <summary>僅供隔離驗證根目錄產生大量正式格式稽核列；須有 ManageUsers 權限且 Users.xml 位於指定根目錄內。</summary>
        internal AuditChainState ReplaceAuditBatchForVerification(AuthSession session, string verificationRoot, IEnumerable<AuditRecord> records)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(verificationRoot);
            ArgumentNullException.ThrowIfNull(records);
            string fullRoot = Path.GetFullPath(verificationRoot);

            if(!Directory.Exists(fullRoot))
            {
                throw new ArgumentException("隔離驗證根目錄必須已存在。", nameof(verificationRoot));
            }

            if(!IsWithinDirectory(_path, fullRoot))
            {
                throw new UnauthorizedAccessException("安全性存放區不在指定的隔離驗證根目錄內。");
            }

            lock(_gate)
            {
                using var lease = Acquire();
                State     state = Load();

                if(!Authorized(state, session, SecurityPermission.ManageUsers, true))
                {
                    throw new UnauthorizedAccessException("僅管理員可在隔離驗證根目錄重建稽核列。");
                }
                AuditChainState appended = AuditLog.AppendBatch(_auditPath, state.AuditHead, state.AuditCount, records);
                state.AuditHead  = appended.HeadHash;
                state.AuditCount = appended.Count;
                SaveMetadata(state);
                return appended;
            }
        }

        private void AdminChange(AuthSession session, string action, string username, Action<State> change)
        {
            lock(_gate)
            {
                using var lease = Acquire();
                var       state = Load();

                try
                {
                    if(!Authorized(state, session, SecurityPermission.ManageUsers, true))
                    {
                        throw new UnauthorizedAccessException("帳號管理權限不足。");
                    }
                    change(state);
                }
                catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
                {
                    WriteAudit(state, session?.Username ?? "<unknown>", action, SafeTarget(username), "denied");
                    Save(state);
                    throw;
                }
                WriteAudit(state, session.Username, action, SafeTarget(username), "success");
                Save(state);
            }
        }

        /// <summary>確認工作階段、帳號版本及角色權限，並依操作更新具帳號版本的登入活動時間。</summary>
        private bool Authorized(State data, AuthSession? session, SecurityPermission permission, bool touch)
        {
            PruneSessions(data);

            if(session is null || !_sessions.TryGetValue(session, out var state))
            {
                return false;
            }

            if(state.Revision is long revision && (ReadAccount(data, session.Username) is not { Enabled: true } account || account.Revision != revision || account.Role != session.Role))
            {
                _sessions.Remove(session);
                return false;
            }

            bool allowed = permission switch
                           {
                               SecurityPermission.View        => Enum.IsDefined(session.Role),
                               SecurityPermission.Inspect     => session.Role is SecurityRole.Administrator or SecurityRole.Engineer or SecurityRole.Operator,
                               SecurityPermission.EditRecipes => session.Role is SecurityRole.Administrator or SecurityRole.Engineer,
                               SecurityPermission.ManageUsers => session.Role is SecurityRole.Administrator,
                               var _                          => false,
                           };

            if(allowed && touch && state.Revision is not null)
            {
                _sessions[session] = state with { LastActivity = _clock.GetTimestamp() };
            }
            return allowed;
        }

        /// <summary>稽核並移除閒置逾時的具名帳號工作階段，內建 user 持續可用。</summary>
        private void PruneSessions(State state)
        {
            foreach(var pair in _sessions.ToArray())
                if(pair.Value.Revision is not null && _clock.GetElapsedTime(pair.Value.LastActivity) >= _timeout)
                {
                    WriteAudit(state, pair.Key.Username, "logout", pair.Key.Username, "idle-timeout");
                    Save(state);
                    _sessions.Remove(pair.Key);
                }
        }

        private static bool ValidUsername(string? value) => value is { Length: >= 1 and <= 64 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

        private static void ValidateUsername(string username)
        {
            if(!ValidUsername(username))
            {
                throw new ArgumentException("帳號限 1–64 個英數字、句點、底線或連字號。");
            }
        }

        private static void ValidatePassword(string password)
        {
            if(password is not { Length: >= 12 and <= 1024 } || string.IsNullOrWhiteSpace(password))
            {
                throw new ArgumentException("密碼須為 12–1024 個字元，且不可全部為空白。");
            }
        }

        private static string SafeTarget(string? username) => ValidUsername(username) ? username! : "<invalid>";

        /// <summary>確認完整路徑相對於指定根目錄不會向上逸出。</summary>
        private static bool IsWithinDirectory(string path, string root)
        {
            string relative = Path.GetRelativePath(root, path);
            return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
        }

        private static byte[] Derive(string password, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);

        private static bool Verify(string password, byte[] salt, byte[] expected)
        {
            byte[] actual = Derive(password, salt);

            try
            {
                return CryptographicOperations.FixedTimeEquals(actual, expected);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(actual);
            }
        }

        private static void InsertUser(State state, string username, string password, SecurityRole role)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(32);
            state.Users.Add(username, new Account(username, role, true, salt, Derive(password, salt), 0, 0, 1));
        }

        private static Account? ReadAccount(State state, string username) => username is not null && state.Users.TryGetValue(username, out var account) ? account : null;

        /// <summary>將一筆待提交稽核列放入 Users.xml 中繼資料供 Save 完成跨檔提交。</summary>
        private void WriteAudit(State state, string actor, string action, string target, string outcome)
        {
            if(state.PendingAudit is not null)
            {
                throw new InvalidOperationException("同一安全性交易已有待提交稽核列。");
            }
            state.PendingAudit = AuditRecord.Create(_clock.GetUtcNow(), actor, action, target, outcome);
        }

        private FileStream Acquire()
        {
            var elapsed = Stopwatch.StartNew();

            while(true)
            {
                try
                {
                    return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch(IOException) when(elapsed.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Thread.Sleep(25);
                }
            }
        }

        private static InvalidDataException InvalidStore() => new("安全 XML 格式或資料不一致。");

        private static string Required(XElement element, string name) => (string?)element.Attribute(name) ?? throw InvalidStore();

        /// <summary>載入小型帳號 XML；舊版轉入稽核檔，並完成中斷交易的重入復原。</summary>
        private State Load()
        {
            XElement root;

            using(var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using(var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    root = XDocument.Load(reader).Root ?? throw InvalidStore();

            if(root.Name != "security")
            {
                throw InvalidStore();
            }
            string version = Required(root, "version");

            if(version == "1")
            {
                return MigrateV1(root);
            }

            if(version != "2")
            {
                throw InvalidStore();
            }
            var state = new State { Initialized = ReadBoolean(root, "initialized"), AuditHead = Required(root, "auditHead"), AuditCount = XmlConvert.ToInt64(Required(root, "auditCount")), AuditAclStatus = Required(root, "auditAclStatus") };

            if(!IsHash(state.AuditHead) || state.AuditCount < 1 || state.AuditAclStatus.Length > 1024)
            {
                throw InvalidStore();
            }
            XElement[] sections = root.Elements().ToArray();

            if(sections.Length is < 1 or > 3 || sections[0].Name != "users")
            {
                throw InvalidStore();
            }
            ParseUsers(state, sections[0]);

            foreach(XElement section in sections.Skip(1))
            {
                if(section.Name == "auditPending" && state.PendingAudit is null && state.PendingCompaction is null && !section.HasElements && section.Attributes().Count() == AuditFields.Length)
                {
                    state.PendingAudit = ReadAuditRecord(section);
                }
                else if(section.Name == "auditCompactionPending" && state.PendingAudit is null && state.PendingCompaction is null && !section.HasElements && section.Attributes().Count() == 2)
                {
                    string head  = Required(section, "head");
                    long   count = XmlConvert.ToInt64(Required(section, "count"));

                    if(!IsHash(head) || count < 1)
                    {
                        throw InvalidStore();
                    }
                    state.PendingCompaction = new AuditChainState(head, count);
                }
                else
                {
                    throw InvalidStore();
                }
            }
            ValidateInitialized(state);

            if(state.AuditAclStatus != AuditLog.ProtectedStatus)
            {
                EnsureAuditAcl(state);
            }

            if(state.PendingAudit is not null)
            {
                RecoverPendingAudit(state);
            }

            if(state.PendingCompaction is not null)
            {
                RecoverPendingCompaction(state);
            }
            return state;
        }

        /// <summary>非已保護狀態先重套並讀回驗證正式 DACL；失敗時持久化狀態並阻止後續交易。</summary>
        private void EnsureAuditAcl(State state)
        {
            AuditProtectionResult protection = AuditLog.ApplyAcl(_auditPath);

            if(!protection.IsProtected)
            {
                state.AuditAclStatus = AuditLog.AclRestoreFailurePrefix + protection.Status;
                SaveMetadata(state);
                throw new UnauthorizedAccessException("稽核檔 DACL 還原未通過讀回驗證，拒絕繼續：" + protection.Status);
            }
            state.AuditAclStatus = protection.Status;
            SaveMetadata(state);
        }

        /// <summary>讀取舊版 v1 文件；只在 sidecar 不存在時建立遷移鏈，既有不匹配 sidecar 一律拒絕後才寫入 v2。</summary>
        private State MigrateV1(XElement root)
        {
            bool       initialized = ReadBoolean(root, "initialized");
            XElement[] sections    = root.Elements().ToArray();

            if(sections.Length != 2 || sections[0].Name != "users" || sections[1].Name != "audit")
            {
                throw InvalidStore();
            }
            var state = new State { Initialized = initialized };
            ParseUsers(state, sections[0]);
            ValidateInitialized(state);
            var records = new List<AuditRecord>();

            foreach(XElement entry in sections[1].Elements())
            {
                if(entry.Name != "entry" || entry.HasElements || AuditFields.Any(field => entry.Attribute(field) is null))
                {
                    throw InvalidStore();
                }
                records.Add(ReadAuditRecord(entry));
            }
            var             marker = AuditRecord.Create(_clock.GetUtcNow(), "<system>", AuditLog.MigrationAction, Path.GetFileName(_path), $"source=Users.xml;version=1;entries={records.Count}");
            AuditChainState chain;

            if(File.Exists(_auditPath))
            {
                if(!MigrationLogMatches(_auditPath, Path.GetFileName(_path), records))
                {
                    throw new InvalidDataException("既有稽核檔與 Users.xml v1 來源不相符，拒絕覆寫或遺失既有資料。");
                }
                AuditIntegrityResult previous = AuditLog.Verify(_auditPath);
                chain = new AuditChainState(previous.ActualHead, previous.TotalEntries);
                AuditProtectionResult acl = AuditLog.ApplyAcl(_auditPath);
                state.AuditAclStatus = acl.Status;

                if(!acl.IsProtected)
                {
                    chain = AuditLog.Append(_auditPath, chain.HeadHash, chain.Count, AuditRecord.Create(_clock.GetUtcNow(), "<system>", AuditLog.AclFailureAction, "Users.audit.log", acl.FailureReason!));
                }
            }
            else
            {
                AuditReplacementResult migrated = AuditLog.ReplaceChain(_auditPath, MigrationRecords(marker, records), createOnly: true);
                chain                = migrated.Chain;
                state.AuditAclStatus = migrated.ProtectionStatus;
            }
            state.AuditHead  = chain.HeadHash;
            state.AuditCount = chain.Count;
            AuditIntegrityResult verification = AuditLog.Verify(_auditPath, state.AuditHead, state.AuditCount);

            if(!verification.IsComplete)
            {
                throw new InvalidDataException($"v1 稽核遷移驗證失敗：第 {verification.FirstMismatchLine} 行，{verification.FirstMismatchReason}");
            }
            SaveMetadata(state);
            return state;
        }

        /// <summary>確認既有側檔是同一 v1 來源的完整遷移，避免中斷重入時重複或替換歷史列。</summary>
        private static bool MigrationLogMatches(string path, string sourceName, IReadOnlyList<AuditRecord> source)
        {
            AuditIntegrityResult integrity = AuditLog.Verify(path);

            if(!integrity.IsComplete)
            {
                return false;
            }
            using IEnumerator<AuditRecord> records = AuditLog.ReadRecords(path).GetEnumerator();

            if(!records.MoveNext())
            {
                return false;
            }
            AuditRecord marker = records.Current;

            if(marker.Action != AuditLog.MigrationAction || marker.Target != sourceName || marker.Outcome != $"source=Users.xml;version=1;entries={source.Count}")
            {
                return false;
            }

            foreach(AuditRecord expected in source)
                if(!records.MoveNext() || records.Current != expected)
                {
                    return false;
                }

            while(records.MoveNext())
                if(records.Current.Action != AuditLog.AclFailureAction)
                {
                    return false;
                }
            return true;
        }

        /// <summary>驗證並載入 XML 使用者列，維持既有帳號雜湊與鎖定資料規則。</summary>
        private static void ParseUsers(State state, XElement users)
        {
            foreach(XElement user in users.Elements())
            {
                if(user.Name != "user" || user.HasElements)
                {
                    throw InvalidStore();
                }
                string username = Required(user, "username");
                int    role     = XmlConvert.ToInt32(Required(user, "role"));
                string enabled  = Required(user, "enabled");
                byte[] salt     = Convert.FromBase64String(Required(user, "salt"));
                byte[] hash     = Convert.FromBase64String(Required(user, "hash"));
                int    failures = XmlConvert.ToInt32(Required(user,       "failures"));
                long   until    = XmlConvert.ToInt64(Required(user,       "locked_until"));
                long   revision = XmlConvert.ToInt64(Required(user,       "revision"));

                if(!ValidUsername(username) || !Enum.IsDefined((SecurityRole)role) || enabled is not ("true" or "false") || salt.Length != 32 || hash.Length != 32 || failures is < 0 or > MaxFailures || until < 0 || until > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() || ((failures == MaxFailures) != (until != 0)) || revision < 1 || !state.Users.TryAdd(username, new Account(username, (SecurityRole)role, enabled == "true", salt, hash, failures, until, revision)))
                {
                    throw InvalidStore();
                }
            }
        }

        /// <summary>檢查 initialized 與帳號集合符合首次設定及管理員保留規則。</summary>
        private static void ValidateInitialized(State state)
        {
            if((!state.Initialized && state.Users.Count != 0) || (state.Initialized && !state.Users.Values.Any(a => a.Enabled && a.Role == SecurityRole.Administrator)))
            {
                throw InvalidStore();
            }
        }

        /// <summary>以 Users.xml 寫入 v2 帳號與少量稽核中繼資料。</summary>
        private void SaveMetadata(State state)
        {
            var root = new XElement("security", new XAttribute("version", "2"), new XAttribute("initialized", state.Initialized), new XAttribute("auditHead", state.AuditHead), new XAttribute("auditCount", state.AuditCount), new XAttribute("auditAclStatus", state.AuditAclStatus), new XElement("users", state.Users.Values.OrderBy(a => a.Username, StringComparer.OrdinalIgnoreCase).Select(account => new XElement("user", new XAttribute("username", account.Username), new XAttribute("role", (int)account.Role), new XAttribute("enabled", account.Enabled), new XAttribute("salt", Convert.ToBase64String(account.Salt)), new XAttribute("hash", Convert.ToBase64String(account.Hash)), new XAttribute("failures", account.Failures), new XAttribute("locked_until", account.LockedUntil), new XAttribute("revision", account.Revision)))));

            if(state.PendingAudit is { } pending)
            {
                root.Add(new XElement("auditPending", new XAttribute("occurred_at", pending.OccurredAt), new XAttribute("actor", pending.Actor), new XAttribute("action", pending.Action), new XAttribute("target", pending.Target), new XAttribute("outcome", pending.Outcome)));
            }

            if(state.PendingCompaction is { } compact)
            {
                root.Add(new XElement("auditCompactionPending", new XAttribute("head", compact.HeadHash), new XAttribute("count", compact.Count)));
            }
            var document = new XDocument(root);
            AtomicWrite(_path, file => document.Save(file));
        }

        /// <summary>先持久化待提交列，再附加並 Flush(true)，最後更新鏈中繼資料。</summary>
        private void Save(State state)
        {
            if(state.PendingAudit is not { } pending)
            {
                SaveMetadata(state);
                return;
            }
            SaveMetadata(state);
            AuditChainState appended = AuditLog.Append(_auditPath, state.AuditHead, state.AuditCount, pending);
            state.AuditHead    = appended.HeadHash;
            state.AuditCount   = appended.Count;
            state.PendingAudit = null;
            SaveMetadata(state);
        }

        /// <summary>僅在存在待提交列時完整掃描稽核鏈以重入復原，成本為 O(N)；正常載入與附加不掃描全鏈。</summary>
        private void RecoverPendingAudit(State state)
        {
            AuditRecord          pending = state.PendingAudit!;
            AuditIntegrityResult current = AuditLog.Verify(_auditPath);

            if(!current.ChainValid)
            {
                throw new InvalidDataException("待提交稽核期間稽核鏈已損壞，拒絕繼續。");
            }

            if(current.TotalEntries == state.AuditCount && current.ActualHead == state.AuditHead)
            {
                AuditChainState appended = AuditLog.Append(_auditPath, state.AuditHead, state.AuditCount, pending);
                state.AuditHead  = appended.HeadHash;
                state.AuditCount = appended.Count;
            }
            else if(AuditLog.MatchesPendingTail(_auditPath, state.AuditHead, state.AuditCount, pending))
            {
                state.AuditHead  = current.ActualHead;
                state.AuditCount = current.TotalEntries;
            }
            else
            {
                throw new InvalidDataException("待提交稽核列與稽核檔尾端不一致，拒絕重複或遺失資料。");
            }
            state.PendingAudit = null;
            SaveMetadata(state);
        }

        /// <summary>僅在有待壓縮標記時完整掃描稽核鏈以重入復原，成本為 O(N)；正常載入與附加不掃描全鏈。</summary>
        private void RecoverPendingCompaction(State state)
        {
            AuditChainState      pending = state.PendingCompaction!;
            AuditIntegrityResult current = AuditLog.Verify(_auditPath);

            if(!current.ChainValid)
            {
                throw new InvalidDataException("待壓縮期間稽核鏈損壞，拒絕繼續。");
            }

            if(current.TotalEntries == state.AuditCount && current.ActualHead == state.AuditHead)
            {
                AuditProtectionResult restored = AuditLog.ApplyAcl(_auditPath);

                if(!restored.IsProtected)
                {
                    state.AuditAclStatus = AuditLog.AclRestoreFailurePrefix + restored.Status;
                    SaveMetadata(state);
                    throw new UnauthorizedAccessException("待壓縮復原期間稽核 DACL 還原失敗，保留復原旗標。");
                }
                state.AuditAclStatus    = restored.Status;
                state.PendingCompaction = null;
                SaveMetadata(state);
                return;
            }
            bool replaced     = current.TotalEntries == pending.Count && current.ActualHead == pending.HeadHash;
            bool aclEventTail = AuditLog.MatchesAclFailureTail(_auditPath, pending.HeadHash, pending.Count);

            if(!replaced && !aclEventTail)
            {
                throw new InvalidDataException("待壓縮狀態與稽核檔不一致，拒絕繼續。");
            }
            state.AuditHead  = current.ActualHead;
            state.AuditCount = current.TotalEntries;
            AuditProtectionResult acl = AuditLog.ApplyAcl(_auditPath);

            if(!acl.IsProtected)
            {
                state.AuditAclStatus = AuditLog.AclRestoreFailurePrefix + acl.Status;
                SaveMetadata(state);
                throw new UnauthorizedAccessException("待壓縮替換後稽核 DACL 還原失敗，保留復原旗標。");
            }
            state.AuditAclStatus    = acl.Status;
            state.PendingCompaction = null;
            SaveMetadata(state);
        }

        /// <summary>建立 v1 遷移記錄與舊列的串流順序。</summary>
        private static IEnumerable<AuditRecord> MigrationRecords(AuditRecord marker, IEnumerable<AuditRecord> records)
        {
            yield return marker;

            foreach(AuditRecord record in records)
                yield return record;
        }

        /// <summary>建立壓縮標記並只列舉保留期限內或受保護的歷史列。</summary>
        private static IEnumerable<AuditRecord> CompactedRecords(AuditRecord marker, string path, DateTimeOffset cutoff)
        {
            yield return marker;

            foreach(AuditRecord record in AuditLog.ReadRecords(path))
                if(IsProtectedMarker(record.Action) || ParseAuditTime(record.OccurredAt) >= cutoff)
                {
                    yield return record;
                }
        }

        /// <summary>識別不得由保留期限清除的鏈起始、遷移、壓縮與 ACL 記錄。</summary>
        private static bool IsProtectedMarker(string action) => action is AuditLog.GenesisAction or AuditLog.MigrationAction or AuditLog.CompactionAction or AuditLog.AclFailureAction;

        /// <summary>以 round-trip 格式解析稽核列時間。</summary>
        private static DateTimeOffset ParseAuditTime(string value) => DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None);

        /// <summary>解碼 v1 或 v2 pending 稽核列的五個 XML 屬性。</summary>
        private static AuditRecord ReadAuditRecord(XElement element)
        {
            var record = new AuditRecord(Required(element, "occurred_at"), Required(element, "actor"), Required(element, "action"), Required(element, "target"), Required(element, "outcome"));
            AuditLog.ValidateRecord(record);
            return record;
        }

        /// <summary>解析 XML 布林屬性，拒絕非 canonical true/false 值。</summary>
        private static bool ReadBoolean(XElement element, string name) => Required(element, name) switch
                                                                          {
                                                                              "true"  => true,
                                                                              "false" => false,
                                                                              var _   => throw InvalidStore(),
                                                                          };

        /// <summary>驗證 Users.xml 雜湊中繼資料為 SHA-256 十六進位值。</summary>
        private static bool IsHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit) && value == value.ToUpperInvariant();

        /// <summary>透過暫存檔、磁碟 Flush 與原子替換寫入帳號 XML。</summary>
        private static void AtomicWrite(string path, Action<FileStream> write)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                using(var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(stream);
                    stream.Flush(flushToDisk: true);
                }

                if(File.Exists(path))
                {
                    File.Replace(temp, path, null);
                }
                else
                {
                    File.Move(temp, path);
                }
            }
            finally
            {
                if(File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }

        /// <summary>記錄登入時的帳號版本與最後操作時間；內建 user 沒有持久化帳號版本。</summary>
        private sealed record SessionState(long? Revision, long LastActivity);

        private sealed record Account(string Username, SecurityRole Role, bool Enabled, byte[] Salt, byte[] Hash, int Failures, long LockedUntil, long Revision);

        /// <summary>保存一次安全存放區交易讀取或待提交的狀態。</summary>
        private sealed class State
        {
            /// <summary>依大小寫不敏感帳號名稱索引的持久化帳號資料。</summary>
            internal readonly Dictionary<string, Account> Users          = new(StringComparer.OrdinalIgnoreCase);
            /// <summary>最近一次稽核檔 DACL 套用結果。</summary>
            internal          string                      AuditAclStatus = AuditLog.ProtectionFailurePrefix + "尚未建立。";
            /// <summary>Users.xml 中與稽核檔一致的總行數。</summary>
            internal          long                        AuditCount;
            /// <summary>Users.xml 中與稽核檔一致的末端 SHA-256。</summary>
            internal          string                      AuditHead = AuditLog.EmptyHead;
            /// <summary>標記首次管理員設定是否已完成。</summary>
            internal          bool                        Initialized;
            /// <summary>跨檔案提交期間暫存、供中斷後重入的稽核列。</summary>
            internal          AuditRecord?                PendingAudit;
            /// <summary>原子壓縮期間預期的新鏈狀態。</summary>
            internal          AuditChainState?            PendingCompaction;
        }
    }
}
