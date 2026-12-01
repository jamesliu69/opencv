using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using VisionPro.Security;

namespace VisionPro
{
    /// <summary>驗證稽核長期成長、鏈完整性、DACL、fail-closed 遷移、授權、敏感欄位與受控壓縮。</summary>
    internal static class SecurityScaleVerification
    {
        private const           string Password    = "security-scale-only-A123!";
        private static readonly int[]  EntryCounts = [1_000, 100_000];

        /// <summary>在指定隔離根目錄建立大量正式格式資料並執行安全性規模測試。</summary>
        internal static void Run(string root)
        {
            string fullRoot = Path.GetFullPath(root);
            Directory.CreateDirectory(fullRoot);
            string    reportPath = Path.Combine(fullRoot, "security-scale.txt");
            using var report     = new StreamWriter(reportPath, false, new UTF8Encoding(false)) { AutoFlush = true };
            report.WriteLine($"Security scale verification; {DateTimeOffset.UtcNow:O}; {Environment.Version}; x64={Environment.Is64BitProcess}");

            try
            {
                var scaleResults = new List<ScaleResult>();

                foreach(int entries in EntryCounts)
                    scaleResults.Add(MeasureScale(Path.Combine(fullRoot, $"scale-{entries}"), entries, report));
                ScaleResult oneK     = scaleResults.Single(result => result.Entries == 1_000);
                ScaleResult hundredK = scaleResults.Single(result => result.Entries == 100_000);
                Require(hundredK.LoadMedianMs < oneK.LoadMedianMs * 10 && hundredK.AppendMedianMs < oneK.AppendMedianMs * 10, "100k 筆 Load 或附加相對 1k 筆超過 10 倍。");
                Require(hundredK.LoadMedianMs < 100                    && hundredK.AppendMedianMs < 100,                      "100k 筆 Load 或單筆附加絕對耗時達 100 ms。");
                report.WriteLine("PASS 長期增長：Load 與單筆附加時間界線");
                VerifyAcl(Path.Combine(fullRoot, "scale-100000", "Users.audit.log"));
                report.WriteLine("PASS DACL：Authenticated Users Read/AppendData（含 .NET 同步 I/O 所需 Synchronize），Administrators/System 完全控制");
                report.WriteLine("NOT_RUN: 以標準使用者實測僅附加（需第二個 Windows 帳號）");
                VerifyTampering(Path.Combine(fullRoot,                  "tampering"), report);
                VerifyMigration(Path.Combine(fullRoot,                  "migration"), report);
                VerifyCompaction(Path.Combine(fullRoot,                 "compaction"), report);
                VerifyReplacementFailureRecovery(Path.Combine(fullRoot, "replace-failure"), report);
                VerifySensitiveFieldFiltering(report);
                VerifyRestrictedDirectoryReplacement(Path.Combine(fullRoot, "restricted-acl"), report);
                report.WriteLine("PASS 所有安全性規模驗證");
            }
            catch(Exception ex)
            {
                report.WriteLine("FAIL " + ex);
                throw;
            }
        }

        /// <summary>建立指定筆數鏈並量測開啟、單筆附加、串流驗證及 CSV 匯出。</summary>
        private static ScaleResult MeasureScale(string root, int entries, StreamWriter report)
        {
            Directory.CreateDirectory(root);
            string xmlPath = Path.Combine(root, "Users.xml");
            var    store   = new SecurityStore(xmlPath);
            store.CreateFirstAdministrator("admin", Password);
            AuthSession admin       = store.Login("admin", Password) ?? throw new InvalidOperationException("規模測試管理員登入失敗。");
            long        baseEntries = store.VerifyAuditIntegrity().TotalEntries;
            store.ReplaceAuditBatchForVerification(admin, root, ScaleRecords(entries));
            AuditIntegrityResult seeded = store.VerifyAuditIntegrity();
            Require(seeded.IsComplete && seeded.TotalEntries == entries + baseEntries, $"正式格式批次資料筆數不正確：{seeded.TotalEntries}。");
            double                loadMedian   = Median(Enumerable.Range(0, 7).Select(sample => Time(() => { _ = new SecurityStore(xmlPath); })).ToArray());
            int                   appendNumber = 0;
            double                appendMedian = Median(Enumerable.Range(0, 7).Select(_ => Time(() => store.Audit(admin, "scale-append", (appendNumber++).ToString(CultureInfo.InvariantCulture), "success"))).ToArray());
            AuditIntegrityResult? verified     = null;

            (double heap, double workingSet) verifyMemory = MemoryDelta(() =>
            {
                verified = store.VerifyAuditIntegrity();
                Require(verified.IsComplete, "大量稽核完整性驗證失敗。");
            });
            Require(verified!.TotalEntries == entries + baseEntries + 7, "大量稽核驗證筆數不符。");
            string                           csvPath      = Path.Combine(root, "Users-audit.csv");
            (double heap, double workingSet) exportMemory = MemoryDelta(() => store.ExportAuditCsv(admin));
            Require(File.Exists(csvPath) && new FileInfo(csvPath).Length > entries * 20L, "串流 CSV 未輸出預期內容。");
            double verifyMs        = Time(() => Require(store.VerifyAuditIntegrity().IsComplete, "重複完整性驗證失敗。"));
            double exportMs        = Time(() => store.ExportAuditCsv(admin));
            double heapDelta       = Math.Max(verifyMemory.heap,       exportMemory.heap);
            double workingSetDelta = Math.Max(verifyMemory.workingSet, exportMemory.workingSet);
            Require(heapDelta < 32, $"串流驗證或匯出 heap 增量超過 32 MB：{heapDelta:F2}。");
            report.WriteLine(FormattableString.Invariant($"SCALE entries={entries} load_ms={loadMedian:F3} append_ms={appendMedian:F3} verify_ms={verifyMs:F3} export_ms={exportMs:F3} heap_delta_mb={heapDelta:F3} workingset_delta_mb={workingSetDelta:F3}"));
            report.Flush();
            return new ScaleResult(entries, loadMedian, appendMedian);
        }

        /// <summary>產生指定數量、欄位固定且不含敏感憑證的正式稽核列。</summary>
        private static IEnumerable<AuditRecord> ScaleRecords(int entries)
        {
            DateTimeOffset start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

            for(int index = 0; index < entries; index++)
                yield return AuditRecord.Create(start.AddTicks(index), "scale", "batch", index.ToString(CultureInfo.InvariantCulture), "success");
        }

        /// <summary>驗證稽核檔 DACL 中三個指定 SID 的明確權限集合。</summary>
        private static void VerifyAcl(string path)
        {
            FileSecurity security = new FileInfo(path).GetAccessControl();
            Require(security.AreAccessRulesProtected, "稽核檔仍有繼承 DACL。");
            var rules          = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
            var system         = new SecurityIdentifier(WellKnownSidType.LocalSystemSid,           null);
            var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var authenticated  = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid,     null);
            CheckExactRule(rules, system,         FileSystemRights.FullControl);
            CheckExactRule(rules, administrators, FileSystemRights.FullControl);
            CheckExactRule(rules, authenticated,  FileSystemRights.Read | FileSystemRights.AppendData | FileSystemRights.Synchronize);
            Require(rules.Length == 3, "DACL 含有未允許的額外存取規則。");
        }

        /// <summary>確認指定 SID 僅有一條明確 Allow 規則及完全相符的權限集合。</summary>
        private static void CheckExactRule(FileSystemAccessRule[] rules, SecurityIdentifier sid, FileSystemRights expected)
        {
            FileSystemAccessRule[] matching = rules.Where(rule => rule.IdentityReference == sid).ToArray();
            Require(matching.Length == 1 && matching[0].AccessControlType == AccessControlType.Allow && !matching[0].IsInherited && matching[0].FileSystemRights == expected, $"DACL SID 權限不符：{sid.Value}。");
        }

        /// <summary>透過獨立副本驗證中介列竄改、刪列及尾端截斷的行號與原因。</summary>
        private static void VerifyTampering(string root, StreamWriter report)
        {
            Directory.CreateDirectory(root);
            string sourceXml = Path.Combine(root, "source", "Users.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(sourceXml)!);
            var source = new SecurityStore(sourceXml);
            source.CreateFirstAdministrator("admin", Password);
            AuthSession sourceAdmin = source.Login("admin", Password) ?? throw new InvalidOperationException("竄改測試管理員登入失敗。");
            source.ReplaceAuditBatchForVerification(sourceAdmin, root, ScaleRecords(8));
            string sourceAudit = Path.Combine(root, "source", "Users.audit.log");
            VerifyAcl(sourceAudit);
            string[] original = File.ReadAllLines(sourceAudit, Encoding.UTF8);
            Require(original.Length >= 8, "竄改測試鏈筆數不足。");
            int      changedIndex = original.Length / 2;
            string[] changed      = original.ToArray();
            string[] columns      = changed[changedIndex].Split('\t');
            char     first        = columns[2][0];
            columns[2]            = (first == 'A' ? "B" : "A") + columns[2][1..];
            changed[changedIndex] = string.Join('\t', columns);
            AuditIntegrityResult altered = VerifyCopy(root, "tampered", sourceXml, string.Join("\n", changed) + "\n");
            Require(!altered.IsComplete && altered.FirstMismatchLine == changedIndex + 1 && altered.FirstMismatchReason!.Contains("雜湊", StringComparison.Ordinal), $"中介列竄改未指出正確行號/原因：{altered.FirstMismatchLine} {altered.FirstMismatchReason}");
            int                  removeIndex = Math.Max(2, original.Length / 2);
            string[]             deleted     = original.Where((_, index) => index != removeIndex).ToArray();
            AuditIntegrityResult removed     = VerifyCopy(root, "deleted", sourceXml, string.Join("\n", deleted) + "\n");
            Require(!removed.IsComplete && removed.FirstMismatchLine == removeIndex + 1 && removed.FirstMismatchReason!.Contains("prevHash", StringComparison.Ordinal), $"刪列未指出正確行號/原因：{removed.FirstMismatchLine} {removed.FirstMismatchReason}");
            byte[] bytes               = File.ReadAllBytes(sourceAudit);
            string truncationDirectory = Path.Combine(root, "truncated");
            Directory.CreateDirectory(truncationDirectory);
            string truncationXml = Path.Combine(truncationDirectory, "Users.xml");
            File.Copy(sourceXml, truncationXml, overwrite: true);
            string truncationAudit = Path.Combine(truncationDirectory, "Users.audit.log");
            File.WriteAllBytes(truncationAudit, bytes[..^Math.Min(8, bytes.Length)]);
            var                  truncatedStore = new SecurityStore(truncationXml);
            AuditIntegrityResult truncated      = truncatedStore.VerifyAuditIntegrity();
            Require(!truncated.IsComplete && truncated.FirstMismatchLine == original.Length && truncated.FirstMismatchReason!.Contains("尾端截斷", StringComparison.Ordinal), $"尾端截斷未指出正確行號/原因：{truncated.FirstMismatchLine} {truncated.FirstMismatchReason}");
            report.WriteLine("PASS 完整性故障注入：中介列竄改、刪列、尾端截斷");
        }

        /// <summary>在獨立副本寫入指定稽核文字並回傳結構化完整性結果。</summary>
        private static AuditIntegrityResult VerifyCopy(string root, string name, string sourceXml, string auditText)
        {
            string directory = Path.Combine(root, name);
            Directory.CreateDirectory(directory);
            string xmlPath = Path.Combine(directory, "Users.xml");
            File.Copy(sourceXml, xmlPath, overwrite: true);
            File.WriteAllText(Path.Combine(directory, "Users.audit.log"), auditText, new UTF8Encoding(false));
            return new SecurityStore(xmlPath).VerifyAuditIntegrity();
        }

        /// <summary>驗證 v1 遷移順序、重入及拒絕覆寫不匹配 sidecar。</summary>
        private static void VerifyMigration(string root, StreamWriter report)
        {
            Directory.CreateDirectory(root);
            AuditRecord[] oldRows = Enumerable.Range(0, 4).Select(index => AuditRecord.Create(new DateTimeOffset(2024, 3, 1, 0, 0, index, TimeSpan.Zero), "legacy", "legacy-action", index.ToString(CultureInfo.InvariantCulture), "success")).ToArray();
            string        xmlPath = Path.Combine(root, "Users.xml");
            string        v1Xml   = VersionOneXml(oldRows);
            File.WriteAllText(xmlPath, v1Xml, new UTF8Encoding(false));
            var migrated = new SecurityStore(xmlPath);
            VerifyMigrationRows(xmlPath, oldRows);
            int firstCount = (int)migrated.VerifyAuditIntegrity().TotalEntries;
            Require((string?)XDocument.Load(xmlPath).Root!.Attribute("version") == "2", "v1 未轉成 v2。");
            _ = new SecurityStore(xmlPath);
            Require(new SecurityStore(xmlPath).VerifyAuditIntegrity().TotalEntries == firstCount, "v2 重開重複遷移稽核列。");
            string interruptedRoot = Path.Combine(root, "interrupted");
            Directory.CreateDirectory(interruptedRoot);
            string interruptedXml = Path.Combine(interruptedRoot, "Users.xml");
            File.WriteAllText(interruptedXml, v1Xml, new UTF8Encoding(false));
            _ = new SecurityStore(interruptedXml);
            File.WriteAllText(interruptedXml, v1Xml, new UTF8Encoding(false));
            var resumed = new SecurityStore(interruptedXml);
            VerifyMigrationRows(interruptedXml, oldRows);
            Require(resumed.VerifyAuditIntegrity().TotalEntries == firstCount, "v1 中斷重入後稽核列重複或遺失。");
            report.WriteLine("PASS v1 遷移：來源順序、v2 重開與已寫入 log 後中斷重入");
            string mismatchRoot = Path.Combine(root, "mismatched-sidecar");
            Directory.CreateDirectory(mismatchRoot);
            string mismatchXml = Path.Combine(mismatchRoot, "Users.xml");
            File.WriteAllText(mismatchXml, v1Xml, new UTF8Encoding(false));
            string mismatchAudit = Path.Combine(mismatchRoot, "Users.audit.log");

            AuditLog.ReplaceChain(mismatchAudit, [
                AuditRecord.Create(DateTimeOffset.UtcNow, "<system>", AuditLog.GenesisAction, "preexisting", "created"),
                AuditRecord.Create(DateTimeOffset.UtcNow, "legacy",   "unrelated-history",    "must-remain", "success"),
            ]);
            byte[] sidecarBefore = File.ReadAllBytes(mismatchAudit);
            Throws<InvalidDataException>(() => _ = new SecurityStore(mismatchXml), "v1 遷移竟接受或覆寫不相符的既有稽核檔。");
            Require(File.ReadAllBytes(mismatchAudit).SequenceEqual(sidecarBefore),          "拒絕不相符 sidecar 後其位元組仍被改動。");
            Require((string?)XDocument.Load(mismatchXml).Root!.Attribute("version") == "1", "拒絕不相符 sidecar 後 Users.xml 不再是 v1。");
            VerifyAcl(mismatchAudit);
            report.WriteLine("PASS v1 遷移 fail-closed：不相符 sidecar 位元組及 v1 Users.xml 保持不變");
        }

        /// <summary>確認遷移標記後的舊稽核欄位順序和值完全相同。</summary>
        private static void VerifyMigrationRows(string xmlPath, AuditRecord[] oldRows)
        {
            string        auditPath = Path.Combine(Path.GetDirectoryName(xmlPath)!, "Users.audit.log");
            AuditRecord[] migrated  = AuditLog.ReadRecords(auditPath).ToArray();
            Require(migrated.Length >= oldRows.Length + 1 && migrated[0].Action == AuditLog.MigrationAction && migrated[0].Outcome.Contains($"entries={oldRows.Length}", StringComparison.Ordinal) && migrated.Skip(1).Take(oldRows.Length).SequenceEqual(oldRows), "v1 稽核列遷移順序或內容不一致。");
            Require(new SecurityStore(xmlPath).VerifyAuditIntegrity().IsComplete,                                                                                                                                                                                   "遷移後鏈驗證失敗。");
        }

        /// <summary>產生測試用且沒有帳號的 version 1 XML，含傳入的舊稽核列。</summary>
        private static string VersionOneXml(IEnumerable<AuditRecord> records)
        {
            var root = new XElement("security", new XAttribute("version", "1"), new XAttribute("initialized", "false"), new XElement("users"), new XElement("audit", records.Select(record => new XElement("entry", new XAttribute("occurred_at", record.OccurredAt), new XAttribute("actor", record.Actor), new XAttribute("action", record.Action), new XAttribute("target", record.Target), new XAttribute("outcome", record.Outcome)))));
            return new XDocument(root).ToString();
        }

        /// <summary>驗證只有管理員可壓縮且期限內記錄保留、鏈仍完整。</summary>
        private static void VerifyCompaction(string root, StreamWriter report)
        {
            Directory.CreateDirectory(root);
            string xmlPath = Path.Combine(root, "Users.xml");
            var    store   = new SecurityStore(xmlPath);
            store.CreateFirstAdministrator("admin", Password);
            AuthSession admin = store.Login("admin", Password) ?? throw new InvalidOperationException("壓縮測試管理員登入失敗。");
            store.CreateUser(admin, "viewer", Password, SecurityRole.Viewer);
            AuthSession viewer = store.Login("viewer", Password) ?? throw new InvalidOperationException("壓縮測試 Viewer 登入失敗。");
            VerifyVerificationBatchAuthorization(store, admin, viewer, root, report);
            VerifyReservedAuditActions(store, admin, report);
            DateTimeOffset now = DateTimeOffset.UtcNow;

            store.ReplaceAuditBatchForVerification(admin, root, [
                AuditRecord.Create(now.AddDays(-400), "fixture", "old",    "remove-me", "success"),
                AuditRecord.Create(now.AddDays(-364), "fixture", "recent", "keep-me",   "success"),
            ]);
            Throws<UnauthorizedAccessException>(() => store.CompactAudit(viewer, TimeSpan.FromDays(365)), "非管理員竟可壓縮稽核檔。");
            AuditCompactSummary summary = store.CompactAudit(admin, TimeSpan.FromDays(365));
            AuditRecord[]       rows    = AuditLog.ReadRecords(Path.Combine(root, "Users.audit.log")).ToArray();
            Require(summary.RemovedEntries == 1 && summary.RetainedEntries >= 3 && rows.Any(row => row.Action == "recent" && row.Target == "keep-me") && !rows.Any(row => row.Action == "old" && row.Target == "remove-me") && rows.Any(row => row.Action == AuditLog.CompactionAction && row.Actor == "admin" && row.Target.Contains("removed=1", StringComparison.Ordinal)), "壓縮移除範圍、保留期限或 genesis 摘要不正確。");
            Require(store.VerifyAuditIntegrity().IsComplete,                                                                                                                                                                                                                                                                                                                   "壓縮後完整性驗證失敗。");
            VerifyAcl(Path.Combine(root, "Users.audit.log"));
            report.WriteLine(FormattableString.Invariant($"COMPACT removed={summary.RemovedEntries} retained={summary.RetainedEntries} bytes_before={summary.BytesBefore} bytes_after={summary.BytesAfter}"));
            report.WriteLine("PASS CompactAudit：角色拒絕、期限保留、摘要列、DACL 及完整性");
        }

        /// <summary>驗證大量寫入測試 API 受 ManageUsers 權限與指定隔離根目錄限制。</summary>
        private static void VerifyVerificationBatchAuthorization(SecurityStore store, AuthSession admin, AuthSession viewer, string root, StreamWriter report)
        {
            Throws<UnauthorizedAccessException>(() => store.ReplaceAuditBatchForVerification(viewer, root, []), "非管理員竟可呼叫驗證批次稽核 API。");
            string outsideRoot = Path.Combine(root, "outside-verification-root");
            Directory.CreateDirectory(outsideRoot);
            Throws<UnauthorizedAccessException>(() => store.ReplaceAuditBatchForVerification(admin, outsideRoot, []), "驗證批次稽核 API 接受隔離根目錄外的 Users.xml。");
            report.WriteLine("PASS ReplaceAuditBatchForVerification：ManageUsers 授權與驗證根目錄邊界拒絕");
        }

        /// <summary>確認一般 Audit 呼叫無法偽造永久保留的內部 marker action。</summary>
        private static void VerifyReservedAuditActions(SecurityStore store, AuthSession admin, StreamWriter report)
        {
            long countBefore = store.VerifyAuditIntegrity().TotalEntries;
            Throws<ArgumentException>(() => store.Audit(admin, AuditLog.GenesisAction,  "forged", "success"), "一般 Audit 接受 genesis marker action。");
            Throws<ArgumentException>(() => store.Audit(admin, "@VISIONPRO/compaction", "forged", "success"), "一般 Audit 接受大小寫變體的保留 action 前綴。");
            Require(store.VerifyAuditIntegrity().TotalEntries == countBefore, "拒絕保留 action 後稽核鏈筆數仍改變。");
            report.WriteLine("PASS Audit 拒絕保留 marker action 前綴及大小寫變體");
        }

        /// <summary>以不分享 Delete 的控制代碼故障注入 File.Replace，驗證舊鏈復原與後續壓縮。</summary>
        private static void VerifyReplacementFailureRecovery(string root, StreamWriter report)
        {
            Directory.CreateDirectory(root);
            string xmlPath = Path.Combine(root, "Users.xml");
            var    store   = new SecurityStore(xmlPath);
            store.CreateFirstAdministrator("admin", Password);
            AuthSession          admin              = store.Login("admin", Password) ?? throw new InvalidOperationException("替換失敗測試管理員登入失敗。");
            string               auditPath          = Path.Combine(root, "Users.audit.log");
            AuditIntegrityResult before             = store.VerifyAuditIntegrity();
            Exception?           replacementFailure = null;

            using(new FileStream(auditPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try
                {
                    _ = store.CompactAudit(admin, TimeSpan.Zero);
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
                {
                    replacementFailure = ex;
                }
            }
            Exception failure = replacementFailure ?? throw new InvalidOperationException("不分享 Delete 的稽核檔控制代碼未使 File.Replace 失敗。");
            Require(failure is not AuditAclRestoreException && (failure.HResult & 0xffff) == 32, $"故障注入未得到 Windows sharing violation (32)：{failure.GetType().Name}, 0x{failure.HResult:X8}");
            XElement failedState = XDocument.Load(xmlPath).Root!;
            Require(failedState.Element("auditCompactionPending") is null,                        "舊鏈完整且 DACL 已還原時仍殘留待壓縮旗標。");
            Require((string?)failedState.Attribute("auditAclStatus") == AuditLog.ProtectedStatus, "File.Replace 失敗後 Users.xml 未保存已還原的 DACL 狀態。");
            AuditIntegrityResult afterFailure = AuditLog.Verify(auditPath, before.ActualHead, before.TotalEntries);
            Require(afterFailure.IsComplete, "File.Replace 失敗後舊稽核鏈未保持完整。");
            VerifyAcl(auditPath);
            XDocument recoveryState = XDocument.Load(xmlPath);
            recoveryState.Root!.SetAttributeValue("auditAclStatus", AuditLog.AclRestoreFailurePrefix + "simulated");
            File.WriteAllText(xmlPath, recoveryState.ToString(), new UTF8Encoding(false));
            var recovered = new SecurityStore(xmlPath);
            Require(recovered.AuditProtectionStatus == AuditLog.ProtectedStatus, "Load 未先重套並讀回驗證稽核 DACL。");
            AuthSession recoveredAdmin = recovered.Login("admin", Password) ?? throw new InvalidOperationException("ACL 狀態復原後管理員登入失敗。");
            recovered.Audit(recoveredAdmin, "acl-restore-recovery", "load-reapplied-dacl", "success");
            AuditCompactSummary retry = recovered.CompactAudit(recoveredAdmin, TimeSpan.Zero);
            Require(retry.ProtectionStatus == AuditLog.ProtectedStatus && recovered.VerifyAuditIntegrity().IsComplete, "ACL 復原後 CompactAudit 未成功。");
            VerifyAcl(auditPath);
            report.WriteLine("PASS File.Replace sharing violation：舊鏈完整、pending 清理、Load 重套 DACL、後續 CompactAudit");
            report.WriteLine("NOT_RUN: ACL 還原失敗需提升權限才能重現");
        }

        /// <summary>驗證稽核欄位拒絕敏感指派與 PEM 私鑰標頭，且不誤拒 RecipeHash。</summary>
        private static void VerifySensitiveFieldFiltering(StreamWriter report)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;

            foreach(string value in new[] { "hash=abc123", "salt=abc123", "secret=abc123", "apikey=abc123" })
                Throws<InvalidDataException>(() => AuditRecord.Create(now, "actor", "action", value, "success"), $"敏感指派未拒絕：{value}");

            foreach(string value in new[] { "-----BEGIN ENCRYPTED PRIVATE KEY-----", "-----BEGIN OPENSSH PRIVATE KEY-----" })
                Throws<InvalidDataException>(() => AuditRecord.Create(now, "actor", "action", value, "success"), $"PEM 私鑰標頭未拒絕：{value}");
            _ = AuditRecord.Create(now, "actor", "action", "RecipeHash=abc123", "success");
            report.WriteLine("PASS 敏感稽核欄位拒絕：hash/salt/secret/apikey、Encrypted/OpenSSH key；RecipeHash 不誤拒");
        }

        /// <summary>在僅 Authenticated Users Modify 的父目錄驗證建立、遷移、附加、壓縮及替換。</summary>
        private static void VerifyRestrictedDirectoryReplacement(string root, StreamWriter report)
        {
            Directory.CreateDirectory(root);
            SetModifyOnlyDirectoryAcl(root);
            using WindowsIdentity identity         = WindowsIdentity.GetCurrent();
            bool                  elevated         = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            string                genesisDirectory = Path.Combine(root, "genesis");
            Directory.CreateDirectory(genesisDirectory);
            string usersPath = Path.Combine(genesisDirectory, "Users.xml");
            var    store     = new SecurityStore(usersPath);
            string auditPath = Path.Combine(genesisDirectory, "Users.audit.log");
            VerifyAcl(auditPath);
            store.CreateFirstAdministrator("admin", Password);
            AuthSession admin = store.Login("admin", Password) ?? throw new InvalidOperationException("受限目錄管理員登入失敗。");
            store.Audit(admin, "restricted-append", "append-test", "success");
            Require(store.VerifyAuditIntegrity().IsComplete, "受限目錄 genesis／Audit 後鏈不完整。");
            VerifyAcl(auditPath);
            string migrationDirectory = Path.Combine(root, "migration");
            Directory.CreateDirectory(migrationDirectory);
            string migrationPath = Path.Combine(migrationDirectory, "Users.xml");

            AuditRecord[] oldRows =
            [
                AuditRecord.Create(DateTimeOffset.UtcNow.AddDays(-1), "legacy", "legacy-action", "migration-test", "success"),
            ];
            File.WriteAllText(migrationPath, VersionOneXml(oldRows), new UTF8Encoding(false));
            var migrated = new SecurityStore(migrationPath);
            Require(migrated.VerifyAuditIntegrity().IsComplete, "受限目錄 v1 遷移鏈不完整。");
            VerifyAcl(Path.Combine(migrationDirectory, "Users.audit.log"));
            AuditCompactSummary compacted = store.CompactAudit(admin, TimeSpan.Zero);
            Require(compacted.RemovedEntries > 0 && store.VerifyAuditIntegrity().IsComplete, "受限目錄 CompactAudit 未成功或鏈不完整。");
            VerifyAcl(auditPath);

            AuditReplacementResult replacement = AuditLog.ReplaceChain(auditPath, [
                AuditRecord.Create(DateTimeOffset.UtcNow, "<system>", AuditLog.GenesisAction, "Users.audit.log", "replacement"),
                AuditRecord.Create(DateTimeOffset.UtcNow, "admin",    "replace-chain-test",   "restricted",      "success"),
            ]);
            Require(AuditLog.Verify(auditPath, replacement.Chain.HeadHash, replacement.Chain.Count).IsComplete, "受限目錄 ReplaceChain 驗證失敗。");
            VerifyAcl(auditPath);

            if(elevated)
            {
                report.WriteLine("NOT_RUN: 目前程序為提升權限，無法重現非提升權限的首次建立");
            }
            report.WriteLine("PASS 受限目錄：Modify 父目錄下 genesis、遷移、Audit、CompactAudit、ReplaceChain 與最終 DACL");
        }

        /// <summary>設定目錄 DACL 為 Authenticated Users Modify，並停用繼承。</summary>
        private static void SetModifyOnlyDirectoryAcl(string path)
        {
            var authenticated = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
            var security      = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(authenticated, FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(path).SetAccessControl(security);
            DirectorySecurity actual = new DirectoryInfo(path).GetAccessControl();
            var               rules  = actual.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();

            // Windows/.NET 讀回目錄的 Modify ACE 時會包含 Synchronize 位元；icacls 仍以 (M) 顯示。
            FileSystemRights modifyRights = FileSystemRights.Modify | FileSystemRights.Synchronize;
            Require(actual.AreAccessRulesProtected && rules.Length == 1 && rules[0].IdentityReference == authenticated && rules[0].AccessControlType == AccessControlType.Allow && rules[0].FileSystemRights == modifyRights, "受限測試目錄 DACL 不是僅 Authenticated Users Modify。");
        }

        /// <summary>以中位數回傳重複量測耗時，降低單次排程雜訊。</summary>
        private static double Median(double[] samples)
        {
            Array.Sort(samples);
            return samples[samples.Length / 2];
        }

        /// <summary>量測同步動作的毫秒耗時。</summary>
        private static double Time(Action action)
        {
            var stopwatch = Stopwatch.StartNew();
            action();
            stopwatch.Stop();
            return stopwatch.Elapsed.TotalMilliseconds;
        }

        /// <summary>先回收 GC，再量測串流動作前後 managed heap 與工作集增量。</summary>
        private static (double HeapMb, double WorkingSetMb) MemoryDelta(Action action)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long      heapBefore = GC.GetTotalMemory(false);
            using var process    = Process.GetCurrentProcess();
            process.Refresh();
            long workingSetBefore = process.WorkingSet64;
            action();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long heapAfter = GC.GetTotalMemory(false);
            process.Refresh();
            long workingSetAfter = process.WorkingSet64;
            return (Math.Max(0, heapAfter - heapBefore) / 1024d / 1024d, Math.Max(0, workingSetAfter - workingSetBefore) / 1024d / 1024d);
        }

        /// <summary>確認測試條件成立，失敗時由 self-test 記錄例外。</summary>
        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        /// <summary>驗證指定呼叫必須拋出預期例外。</summary>
        private static void Throws<T>(Action action, string message) where T : Exception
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

        /// <summary>保存 1k 或 100k 筆規模資料的中位量測。</summary>
        private sealed record ScaleResult(int Entries, double LoadMedianMs, double AppendMedianMs);
    }
}
