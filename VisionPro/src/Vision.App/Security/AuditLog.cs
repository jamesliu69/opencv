using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace VisionPro.Security
{
    /// <summary>保存一筆以 ISO 8601 時間及五個稽核欄位表示的記錄。</summary>
    internal sealed record AuditRecord(string OccurredAt, string Actor, string Action, string Target, string Outcome)
    {
        /// <summary>建立並驗證稽核欄位，不接受換行或可辨識的憑證內容。</summary>
        internal static AuditRecord Create(DateTimeOffset occurredAt, string actor, string action, string target, string outcome)
        {
            var record = new AuditRecord(occurredAt.ToString("O", CultureInfo.InvariantCulture), actor, action, target, outcome);
            AuditLog.ValidateRecord(record);
            return record;
        }
    }

    /// <summary>表示稽核鏈的末端雜湊與記錄數。</summary>
    internal sealed record AuditChainState(string HeadHash, long Count);

    /// <summary>回報稽核檔 DACL 套用結果及可供維護畫面顯示的狀態。</summary>
    internal sealed record AuditProtectionResult(bool IsProtected, string Status, string? FailureReason);

    /// <summary>保存串流驗證稽核鏈、檔案中繼資料及首個異常位置的結果。</summary>
    internal sealed record AuditIntegrityResult(long TotalEntries, DateTimeOffset? FirstEntryTime, DateTimeOffset? LastEntryTime, bool IsComplete, long? FirstMismatchLine, string? FirstMismatchReason, bool MetadataMatches, bool ChainValid, string ActualHead, long ExpectedCount, string ExpectedHead);

    /// <summary>回報原子重建稽核檔後的鏈狀態、權限狀態與檔案大小。</summary>
    internal sealed record AuditReplacementResult(AuditChainState Chain, string ProtectionStatus, long BytesBefore, long BytesAfter);

    /// <summary>摘要壓縮稽核檔時移除與保留的行數及檔案大小。</summary>
    internal sealed record AuditCompactSummary(long RemovedEntries, long RetainedEntries, long BytesBefore, long BytesAfter, string ProtectionStatus);

    /// <summary>表示原子替換失敗後無法讀回驗證目的檔正式 DACL 的錯誤與持久化狀態。</summary>
    internal sealed class AuditAclRestoreException : IOException
    {
        internal AuditAclRestoreException(string status, Exception innerException) : base("原子替換失敗且稽核 DACL 還原未通過讀回驗證：" + status, innerException) => Status = status;

        internal string Status { get; }
    }

    /// <summary>以單行 UTF-8 格式寫入並串流驗證 SHA-256 稽核鏈。</summary>
    internal static class AuditLog
    {
        internal const string GenesisAction           = "@visionpro/genesis";
        internal const string MigrationAction         = "@visionpro/migration";
        internal const string CompactionAction        = "@visionpro/compaction";
        internal const string AclFailureAction        = "@visionpro/acl-failure";
        internal const string ProtectedStatus         = "已保護";
        internal const string ProtectionFailurePrefix = "未能套用＋原因：";
        internal const string AclRestoreFailurePrefix = "ACL 還原失敗：";

        private const           string       LinePrefix           = "VPA1";
        private const           int          MaximumFieldBytes    = 16  * 1024;
        private const           int          MaximumLineBytes     = 128 * 1024;
        private const           uint         AppendDataAccess     = 0x00000004;
        private const           uint         SynchronizeAccess    = 0x00100000;
        private const           uint         OpenExisting         = 3;
        private const           uint         NormalFileAttributes = 0x00000080;
        private static readonly byte[]       ZeroHash             = new byte[32];
        private static readonly UTF8Encoding StrictUtf8           = new(false, true);
        private static readonly Regex        SensitiveAssignment  = new(@"(?i)\b(?:password|passwd|token|secret|hash|salt|api[\s_-]*key|access[\s_-]*key|client[\s_-]*secret|credential|private[\s_-]*key|authorization)\s*[:=]\s*\S+", RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex        JsonWebToken         = new(@"(?<![A-Za-z0-9_-])[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}\.[A-Za-z0-9_-]{16,}(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant                                                               | RegexOptions.Compiled);
        private static readonly Regex        PemPrivateKeyHeader  = new(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.IgnoreCase                                                                                                                             | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>回傳全零 SHA-256 前置值，做為新鏈的第一筆記錄前綴。</summary>
        internal static string EmptyHead { get; } = Convert.ToHexString(ZeroHash);

        /// <summary>追加一筆記錄並將該行與 Flush(true) 完成後的鏈狀態回傳。</summary>
        internal static AuditChainState Append(string path, string previousHead, long previousCount, AuditRecord record)
        {
            ValidateHash(previousHead);
            ValidateRecord(record);

            if(previousCount < 1)
            {
                throw new InvalidDataException("稽核鏈尚未建立 genesis 行。");
            }
            string    hash   = ComputeHash(previousHead, record);
            string    line   = EncodeLine(previousHead, hash, record);
            using var stream = OpenAppendStream(path);
            WriteLine(stream, line);
            stream.Flush(flushToDisk: true);
            return new AuditChainState(hash, checked(previousCount + 1));
        }

        /// <summary>以單一附加控制代碼批次寫入正式格式稽核列並只 Flush 一次。</summary>
        internal static AuditChainState AppendBatch(string path, string previousHead, long previousCount, IEnumerable<AuditRecord> records)
        {
            ValidateHash(previousHead);

            if(previousCount < 1)
            {
                throw new InvalidDataException("稽核鏈尚未建立 genesis 行。");
            }
            AuditChainState chain  = new(previousHead, previousCount);
            using var       stream = OpenAppendStream(path);

            foreach(AuditRecord record in records)
                chain = AppendToOpenStream(stream, chain, record);
            stream.Flush(flushToDisk: true);
            return chain;
        }

        /// <summary>以新檔、串流驗證、原子替換及重新套用 DACL 重建稽核鏈；createOnly 禁止覆寫既有目的檔。</summary>
        internal static AuditReplacementResult ReplaceChain(string path, IEnumerable<AuditRecord> records, Action<AuditChainState>? beforeReplace = null, bool createOnly = false)
        {
            string fullPath  = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(fullPath)!;
            Directory.CreateDirectory(directory);
            long            bytesBefore = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;
            string          temporary   = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            AuditChainState chain       = new(EmptyHead, 0);
            string          protectionStatus;

            try
            {
                using(new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                }
                AuditProtectionResult beforeWrite = ApplyAcl(temporary);

                using(var stream = OpenAppendStream(temporary))
                {
                    foreach(AuditRecord record in records)
                    {
                        if(chain.Count == 0 && record.Action is not (GenesisAction or MigrationAction or CompactionAction))
                        {
                            throw new InvalidDataException("稽核鏈第一行必須是 genesis、migration 或 compaction 標記。");
                        }
                        chain = AppendToOpenStream(stream, chain, record);
                    }

                    if(chain.Count == 0)
                    {
                        throw new InvalidDataException("稽核鏈不可為空。");
                    }

                    if(!beforeWrite.IsProtected)
                    {
                        chain = AppendToOpenStream(stream, chain, AclFailureRecord(beforeWrite.FailureReason!));
                    }
                    stream.Flush(flushToDisk: true);
                }
                AuditIntegrityResult candidate = Verify(temporary, chain.HeadHash, chain.Count);

                if(!candidate.IsComplete)
                {
                    throw new InvalidDataException($"新稽核檔驗證失敗：{candidate.FirstMismatchReason}");
                }
                beforeReplace?.Invoke(chain);
                ReplaceAtomically(temporary, fullPath, createOnly);
                AuditProtectionResult afterReplace = ApplyAcl(fullPath);

                if(!afterReplace.IsProtected)
                {
                    chain = Append(fullPath, chain.HeadHash, chain.Count, AclFailureRecord(afterReplace.FailureReason!));
                    beforeReplace?.Invoke(chain);
                }
                AuditIntegrityResult final = Verify(fullPath, chain.HeadHash, chain.Count);

                if(!final.IsComplete)
                {
                    throw new InvalidDataException($"替換後稽核檔驗證失敗：{final.FirstMismatchReason}");
                }
                protectionStatus = afterReplace.Status;
                return new AuditReplacementResult(chain, protectionStatus, bytesBefore, new FileInfo(fullPath).Length);
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    try
                    {
                        DeleteTemporary(temporary);
                    }
                    catch
                    {
                        _ = ApplyAcl(temporary);
                        throw;
                    }
                }
            }
        }

        /// <summary>以串流方式重算稽核鏈並比對可選的 Users.xml 末端雜湊及筆數。</summary>
        internal static AuditIntegrityResult Verify(string path, string? expectedHead = null, long? expectedCount = null)
        {
            long            total               = 0;
            DateTimeOffset? firstTime           = null, lastTime = null;
            long?           firstMismatchLine   = null;
            string?         firstMismatchReason = null;
            bool            chainValid          = true,      parseValid = true;
            string          previousHash        = EmptyHead, actualHead = EmptyHead;

            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var       lines  = new BoundedLineReader(stream);

                while(lines.TryReadLine(out AuditLine line))
                {
                    total++;

                    if(!line.Terminated)
                    {
                        MarkMismatch(total, "尾端截斷：最後一行缺少 LF 終止符。");
                    }

                    if(line.TooLong || line.InvalidByte)
                    {
                        parseValid = false;
                        MarkMismatch(total, line.TooLong ? "行格式錯誤：超過允許長度。" : "行格式錯誤：包含非 ASCII 位元組或 CR。");
                        continue;
                    }

                    if(!TryDecodeLine(line.Text, out string rowPrevious, out string rowHash, out AuditRecord? record, out string? error))
                    {
                        parseValid = false;
                        MarkMismatch(total, "行格式錯誤：" + error);
                        continue;
                    }

                    if(firstTime is null)
                    {
                        firstTime = ParseTime(record!.OccurredAt);
                    }
                    lastTime = ParseTime(record!.OccurredAt);

                    if(!string.Equals(rowPrevious, previousHash, StringComparison.Ordinal))
                    {
                        chainValid = false;
                        MarkMismatch(total, "prevHash 與前一行雜湊不一致。");
                    }
                    string calculated = ComputeHash(rowPrevious, record);

                    if(!string.Equals(rowHash, calculated, StringComparison.Ordinal))
                    {
                        chainValid = false;
                        MarkMismatch(total, "本行 SHA-256 雜湊不一致。");
                    }
                    previousHash = rowHash;
                    actualHead   = rowHash;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or FormatException or CryptographicException)
            {
                parseValid = false;
                MarkMismatch(total + 1, "讀取失敗：" + SafeFailure(ex.Message));
            }
            bool hasExpected     = expectedHead is not null || expectedCount is not null;
            bool metadataMatches = !hasExpected             || (expectedHead is not null && expectedCount is not null && total == expectedCount && string.Equals(actualHead, expectedHead, StringComparison.Ordinal));

            if(hasExpected && !metadataMatches)
            {
                long line = expectedCount is { } expected             && total < expected ? total + 1 : expectedCount is { } expectedMore && total > expectedMore ? expectedMore + 1 : Math.Max(1, total);
                MarkMismatch(line, expectedCount is { } expectedTotal && total < expectedTotal ? $"尾端截斷：實際 {total} 筆，Users.xml 記錄 {expectedCount} 筆。" : $"Users.xml 的 auditHead/auditCount 與檔案不一致（實際 {total} 筆）。");
            }
            bool complete = firstMismatchLine is null                                                                                                 && chainValid && parseValid && metadataMatches;
            return new AuditIntegrityResult(total, firstTime, lastTime, complete, firstMismatchLine, firstMismatchReason, metadataMatches, chainValid && parseValid, actualHead, expectedCount ?? total, expectedHead ?? actualHead);

            void MarkMismatch(long line, string reason)
            {
                if(firstMismatchLine is not null)
                {
                    return;
                }
                firstMismatchLine   = line;
                firstMismatchReason = reason;
            }
        }

        /// <summary>確認有效鏈的最後一筆是否為指定待提交記錄及前置雜湊。</summary>
        internal static bool MatchesPendingTail(string path, string previousHead, long previousCount, AuditRecord pending)
        {
            AuditIntegrityResult integrity = Verify(path);

            if(!integrity.ChainValid || integrity.TotalEntries != previousCount + 1)
            {
                return false;
            }
            return TryReadTail(path, out string? tailPrevious, out AuditRecord? last) && last == pending && string.Equals(tailPrevious, previousHead, StringComparison.Ordinal);
        }

        /// <summary>確認鏈尾是待壓縮中斷後可能追加的 ACL 失敗列。</summary>
        internal static bool MatchesAclFailureTail(string path, string previousHead, long previousCount)
        {
            AuditIntegrityResult integrity = Verify(path);
            return integrity.ChainValid && integrity.TotalEntries == previousCount + 1 && TryReadTail(path, out string? tailPrevious, out AuditRecord? last) && last?.Action == AclFailureAction && string.Equals(tailPrevious, previousHead, StringComparison.Ordinal);
        }

        /// <summary>串流列舉已解碼稽核記錄；遇到不完整行或格式錯誤時立即失敗。</summary>
        internal static IEnumerable<AuditRecord> ReadRecords(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var       lines  = new BoundedLineReader(stream);

            while(lines.TryReadLine(out AuditLine line))
            {
                string? error = null;

                if(!line.Terminated || line.TooLong || line.InvalidByte || !TryDecodeLine(line.Text, out var _, out var _, out AuditRecord? record, out error))
                {
                    throw new InvalidDataException("稽核行格式錯誤：" + (error ?? "行終止或長度無效。"));
                }
                yield return record!;
            }
        }

        /// <summary>先驗證完整鏈，再逐行匯出含公式注入防護的五欄 CSV。</summary>
        internal static string ExportCsv(string auditPath, string csvPath, string expectedHead, long expectedCount)
        {
            AuditIntegrityResult integrity = Verify(auditPath, expectedHead, expectedCount);

            if(!integrity.IsComplete)
            {
                throw new InvalidDataException($"稽核完整性驗證失敗：第 {integrity.FirstMismatchLine} 行，{integrity.FirstMismatchReason}");
            }

            AtomicWrite(csvPath, stream =>
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(true), 4096, leaveOpen: true);
                writer.WriteLine("occurred_at,actor,action,target,outcome");

                foreach(AuditRecord record in ReadRecords(auditPath))
                    writer.WriteLine(string.Join(",", new[] { record.OccurredAt, record.Actor, record.Action, record.Target, record.Outcome }.Select(CsvField)));
                writer.Flush();
            });
            return csvPath;
        }

        /// <summary>為既有稽核檔明確設定並讀回驗證指定的三組 Windows DACL。</summary>
        internal static AuditProtectionResult ApplyAcl(string path)
        {
            try
            {
                var system             = new SecurityIdentifier(WellKnownSidType.LocalSystemSid,           null);
                var administrators     = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid,     null);
                var security           = new FileSecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(system,             FileSystemRights.FullControl,                                                       AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(administrators,     FileSystemRights.FullControl,                                                       AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(authenticatedUsers, FileSystemRights.Read | FileSystemRights.AppendData | FileSystemRights.Synchronize, AccessControlType.Allow));
                new FileInfo(path).SetAccessControl(security);
                FileSecurity actual = new FileInfo(path).GetAccessControl();

                if(!HasExactRule(actual, system, FileSystemRights.FullControl) || !HasExactRule(actual, administrators, FileSystemRights.FullControl) || !HasExactRule(actual, authenticatedUsers, FileSystemRights.Read | FileSystemRights.AppendData | FileSystemRights.Synchronize))
                {
                    return new AuditProtectionResult(false, ProtectionFailurePrefix + "讀回 DACL 與要求不一致。", "讀回 DACL 與要求不一致。");
                }
                return new AuditProtectionResult(true, ProtectedStatus, null);
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                string reason = SafeFailure(ex.Message);
                return new AuditProtectionResult(false, ProtectionFailurePrefix + reason, reason);
            }
        }

        /// <summary>驗證欄位格式並拒絕敏感指派、JWT 或 PEM 私鑰標頭寫入稽核。</summary>
        internal static void ValidateRecord(AuditRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);

            if(!DateTimeOffset.TryParseExact(record.OccurredAt, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var _))
            {
                throw new InvalidDataException("稽核時間必須是 ISO 8601 round-trip 格式。");
            }

            foreach(string field in Fields(record))
            {
                if(field is null)
                {
                    throw new InvalidDataException("稽核欄位不可為 null。");
                }
                int byteCount;

                try
                {
                    byteCount = StrictUtf8.GetByteCount(field);
                }
                catch(EncoderFallbackException ex)
                {
                    throw new InvalidDataException("稽核欄位不是有效 UTF-8。", ex);
                }

                if(byteCount > MaximumFieldBytes || field.Contains('\r') || field.Contains('\n'))
                {
                    throw new InvalidDataException("稽核欄位超過限制或包含換行。");
                }

                if(SensitiveAssignment.IsMatch(field) || JsonWebToken.IsMatch(field) || PemPrivateKeyHeader.IsMatch(field))
                {
                    throw new InvalidDataException("稽核欄位疑似包含敏感憑證，已拒絕寫入。");
                }
            }
        }

        /// <summary>比較讀回的 DACL 是否僅包含所需 SID、權限、允許類型及明確規則。</summary>
        private static bool HasExactRule(FileSecurity security, SecurityIdentifier sid, FileSystemRights rights)
        {
            var matching = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Where(rule => rule.IdentityReference == sid).ToArray();
            return matching.Length == 1 && matching[0].AccessControlType == AccessControlType.Allow && matching[0].FileSystemRights == rights && !matching[0].IsInherited;
        }

        /// <summary>只暫授目前 SID 實測替換所需權限；失敗時 finally 盡力還原兩檔 DACL。</summary>
        private static void ReplaceAtomically(string temporary, string destination, bool createOnly)
        {
            if(createOnly)
            {
                GrantDeleteAccess(temporary);
                File.Move(temporary, destination);
                return;
            }

            if(!File.Exists(destination))
            {
                GrantDeleteAccess(temporary);
                File.Move(temporary, destination);
                return;
            }

            try
            {
                GrantReplacementAccess(temporary);
                GrantReplacementAccess(destination);
                File.Replace(temporary, destination, null);
            }
            catch(Exception replacementFailure)
            {
                string?                temporaryFailure       = null;
                AuditProtectionResult? destinationRestoration = null;

                try
                {
                    if(File.Exists(temporary))
                    {
                        try
                        {
                            DeleteTemporary(temporary);
                        }
                        catch(Exception ex)
                        {
                            temporaryFailure = "暫存檔清理失敗：" + SafeFailure(ex.Message);

                            if(File.Exists(temporary))
                            {
                                AuditProtectionResult tempRestoration = ApplyAcl(temporary);

                                if(!tempRestoration.IsProtected)
                                {
                                    temporaryFailure += "；暫存檔 DACL 還原失敗：" + tempRestoration.Status;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    if(File.Exists(destination))
                    {
                        destinationRestoration = ApplyAcl(destination);
                    }
                }

                if(destinationRestoration is { IsProtected: false })
                {
                    throw new AuditAclRestoreException(AclRestoreFailurePrefix + SafeFailure(destinationRestoration.Status + (temporaryFailure is null ? "" : "；" + temporaryFailure)), replacementFailure);
                }

                if(temporaryFailure?.Contains("DACL 還原失敗", StringComparison.Ordinal) == true)
                {
                    throw new AuditAclRestoreException(AclRestoreFailurePrefix + SafeFailure(temporaryFailure), replacementFailure);
                }

                if(temporaryFailure is not null)
                {
                    throw new IOException("原子替換失敗且" + temporaryFailure, replacementFailure);
                }
                throw;
            }
        }

        /// <summary>為目前 Windows SID 暫授 File.Replace 實測需要的資料、屬性寫入與 Delete 權限。</summary>
        private static void GrantReplacementAccess(string path)
        {
            GrantFileAccess(path, FileSystemRights.Delete | FileSystemRights.WriteData | FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes);
        }

        /// <summary>為目前 Windows SID 暫授刪除未提交暫存檔所需的單一 Delete 權限。</summary>
        private static void GrantDeleteAccess(string path) => GrantFileAccess(path, FileSystemRights.Delete);

        /// <summary>在指定檔案 DACL 設定目前 SID 的暫時權限 ACE。</summary>
        private static void GrantFileAccess(string path, FileSystemRights rights)
        {
            SecurityIdentifier sid      = WindowsIdentity.GetCurrent().User ?? throw new UnauthorizedAccessException("目前 Windows 使用者 SID 不可用。");
            FileSecurity       security = new FileInfo(path).GetAccessControl();
            security.SetAccessRule(new FileSystemAccessRule(sid, rights, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(security);
        }

        /// <summary>僅對未提交的暫存檔暫授 Delete 後刪除，並將失敗向上回報。</summary>
        private static void DeleteTemporary(string path)
        {
            GrantDeleteAccess(path);
            File.Delete(path);
        }

        /// <summary>以單行 ASCII-safe 表示法編碼欄位並計算其雜湊鏈結。</summary>
        private static AuditChainState AppendToOpenStream(FileStream stream, AuditChainState chain, AuditRecord record)
        {
            ValidateRecord(record);
            string hash = ComputeHash(chain.HeadHash, record);
            WriteLine(stream, EncodeLine(chain.HeadHash, hash, record));
            return new AuditChainState(hash, checked(chain.Count + 1));
        }

        /// <summary>以 FILE_APPEND_DATA 權限開啟稽核檔，避免要求 ACL 未授予的 WriteData。</summary>
        private static FileStream OpenAppendStream(string path)
        {
            SafeFileHandle handle = CreateFile(path, AppendDataAccess | SynchronizeAccess, (uint)FileShare.Read, IntPtr.Zero, OpenExisting, NormalFileAttributes, IntPtr.Zero);

            if(handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error, $"無法以僅附加權限開啟稽核檔：{path}");
            }
            return new FileStream(handle, FileAccess.Write, 4096, isAsync: false);
        }

        /// <summary>以 Windows append-only 存取權開啟既有檔案控制代碼。</summary>
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        /// <summary>串流至末行並回傳該列前置雜湊與欄位。</summary>
        private static bool TryReadTail(string path, out string? previousHash, out AuditRecord? record)
        {
            previousHash = null;
            record       = null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var       lines  = new BoundedLineReader(stream);

            while(lines.TryReadLine(out AuditLine line))
            {
                if(!line.Terminated || line.TooLong || line.InvalidByte || !TryDecodeLine(line.Text, out string rowPrevious, out var _, out AuditRecord? row, out var _))
                {
                    return false;
                }
                previousHash = rowPrevious;
                record       = row;
            }
            return record is not null;
        }

        /// <summary>建立記錄 ACL 失敗原因的內部稽核列。</summary>
        private static AuditRecord AclFailureRecord(string reason) => AuditRecord.Create(DateTimeOffset.UtcNow, "<system>", AclFailureAction, "Users.audit.log", SafeFailure(reason));

        /// <summary>計算 prevHash 與五個長度前綴欄位的 SHA-256。</summary>
        private static string ComputeHash(string previousHash, AuditRecord record)
        {
            ValidateHash(previousHash);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Convert.FromHexString(previousHash));
            Span<byte> length = stackalloc byte[sizeof(int)];

            foreach(string field in Fields(record))
            {
                byte[] bytes = StrictUtf8.GetBytes(field);
                BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
                hash.AppendData(length);
                hash.AppendData(bytes);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        /// <summary>以 Base64URL 欄位輸出單行鏈結記錄。</summary>
        private static string EncodeLine(string previousHash, string hash, AuditRecord record) => string.Join("\t", new[] { LinePrefix, previousHash, hash }.Concat(Fields(record).Select(EncodeField)));

        /// <summary>將欄位 UTF-8 位元組編碼成不含換行的 Base64URL 文字。</summary>
        private static string EncodeField(string value) => Convert.ToBase64String(StrictUtf8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>解碼並驗證單行欄位、雜湊表示法與 ISO 8601 時間。</summary>
        private static bool TryDecodeLine(string line, out string previousHash, out string hash, out AuditRecord? record, out string? error)
        {
            previousHash = hash = string.Empty;
            record       = null;
            error        = null;
            string[] parts = line.Split('\t');

            if(parts.Length != 8 || parts[0] != LinePrefix)
            {
                error = "欄位數或版本前綴錯誤。";
                return false;
            }

            try
            {
                ValidateHash(parts[1]);
                ValidateHash(parts[2]);

                if(parts[1] != parts[1].ToUpperInvariant() || parts[2] != parts[2].ToUpperInvariant())
                {
                    throw new InvalidDataException("雜湊必須使用大寫十六進位。");
                }
                var decoded = new string[5];

                for(int i = 0; i < decoded.Length; i++)
                    decoded[i] = DecodeField(parts[i + 3]);
                record = new AuditRecord(decoded[0], decoded[1], decoded[2], decoded[3], decoded[4]);
                ValidateRecord(record);
                previousHash = parts[1];
                hash         = parts[2];
                return true;
            }
            catch(Exception ex) when(ex is FormatException or InvalidDataException or DecoderFallbackException or ArgumentException or CryptographicException)
            {
                error = SafeFailure(ex.Message);
                return false;
            }
        }

        /// <summary>解碼 canonical Base64URL 欄位並以嚴格 UTF-8 還原文字。</summary>
        private static string DecodeField(string encoded)
        {
            if(encoded.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            {
                throw new FormatException("欄位不是 Base64URL。");
            }
            string base64 = encoded.Replace('-', '+').Replace('_', '/');

            base64 += (base64.Length % 4) switch
                      {
                          0     => "",
                          2     => "==",
                          3     => "=",
                          var _ => throw new FormatException("Base64URL 長度錯誤。"),
                      };
            return StrictUtf8.GetString(Convert.FromBase64String(base64));
        }

        /// <summary>確認雜湊為 32-byte SHA-256 的大寫十六進位表示。</summary>
        private static void ValidateHash(string value)
        {
            if(value.Length != 64 || value.Any(c => !char.IsAsciiHexDigit(c)))
            {
                throw new InvalidDataException("SHA-256 雜湊格式錯誤。");
            }
            _ = Convert.FromHexString(value);
        }

        /// <summary>取得稽核雜湊依序使用的五個欄位。</summary>
        private static string[] Fields(AuditRecord record) => [record.OccurredAt, record.Actor, record.Action, record.Target, record.Outcome];

        /// <summary>將一行以固定 LF 結尾寫入稽核檔。</summary>
        private static void WriteLine(Stream stream, string line)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(line + "\n");
            stream.Write(bytes);
        }

        /// <summary>解析 round-trip 時間欄位。</summary>
        private static DateTimeOffset ParseTime(string value) => DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None);

        /// <summary>將 CSV 欄位引號轉義，並對公式前綴加上單引號。</summary>
        private static string CsvField(string value)
        {
            if(value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' || value.StartsWith('\t') || value.StartsWith('\r') || value.StartsWith('\n'))
            {
                value = "'" + value;
            }
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>以暫存檔、Flush(true) 與原子替換寫入 CSV。</summary>
        private static void AtomicWrite(string path, Action<FileStream> write)
        {
            string fullPath = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                using(var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(stream);
                    stream.Flush(flushToDisk: true);
                }

                if(File.Exists(fullPath))
                {
                    File.Replace(temporary, fullPath, null);
                }
                else
                {
                    File.Move(temporary, fullPath);
                }
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        /// <summary>限制 DACL 錯誤文字長度，避免無界中繼資料。</summary>
        private static string SafeFailure(string reason) => string.IsNullOrWhiteSpace(reason) ? "未提供原因。" : reason.Replace('\r', ' ').Replace('\n', ' ')[..Math.Min(512, reason.Length)];

        /// <summary>表示讀取中的單行及其 LF、長度與位元組格式狀態。</summary>
        private readonly record struct AuditLine(string Text, bool Terminated, bool TooLong, bool InvalidByte);

        /// <summary>以固定大小緩衝區讀取稽核行，並限制單行最大配置量。</summary>
        private sealed class BoundedLineReader(Stream stream)
        {
            private readonly byte[] _buffer = new byte[8192];
            private          int    _offset, _available;

            /// <summary>讀取下一行；EOF 時回傳 false，未終止的尾行仍作為結果交由驗證。</summary>
            internal bool TryReadLine(out AuditLine result)
            {
                var  text   = new StringBuilder();
                bool any    = false, tooLong = false, invalid = false;
                int  length = 0;

                while(true)
                {
                    int value = ReadByte();

                    if(value < 0)
                    {
                        if(!any)
                        {
                            result = default(AuditLine);
                            return false;
                        }
                        result = new AuditLine(text.ToString(), false, tooLong, invalid);
                        return true;
                    }
                    any = true;

                    if(value == '\n')
                    {
                        result = new AuditLine(text.ToString(), true, tooLong, invalid);
                        return true;
                    }
                    length++;

                    if(value > 0x7f || value == '\r')
                    {
                        invalid = true;
                    }

                    if(length <= MaximumLineBytes)
                    {
                        text.Append((char)value);
                    }
                    else
                    {
                        tooLong = true;
                    }
                }
            }

            /// <summary>從固定大小緩衝區取得下一個位元組。</summary>
            private int ReadByte()
            {
                if(_offset >= _available)
                {
                    _available = stream.Read(_buffer, 0, _buffer.Length);
                    _offset    = 0;

                    if(_available == 0)
                    {
                        return -1;
                    }
                }
                return _buffer[_offset++];
            }
        }
    }
}
