using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using VisionPro.Security;

namespace VisionPro
{
    /// <summary>管理員限定的離線資料根封存；來源只讀，還原先驗證隔離目錄再原子發布。</summary>
    internal static class DataRootBackup
    {
        private const string ManifestName = "DataRootManifest.xml";
        private const string Prefix       = "Data/";
        /// <summary>限定完整資料根備份可包含的產品資料區域。</summary>
        private static readonly HashSet<string> Areas = new(StringComparer.Ordinal)
        {
            "Config", "Recipes", "Subflows", "Calibration", "PlanarCalibration", "AI", "OCR", "Camera", "Communication", "Recovery",
            "Results", "Logs", "Licenses", "MultiCameraGroups", "ProductionBatches",
        };

        internal static Inventory Preview(string root, Func<bool> authorized, Func<bool> maintenanceReady, CancellationToken token = default(CancellationToken))
        {
            Require(authorized, maintenanceReady, token);
            return new Inventory(DateTimeOffset.UtcNow, Scan(Full(root), token).AsReadOnly());
        }

        internal static Inventory Create(string root, string archive, Func<bool> authorized, Func<bool> maintenanceReady, CancellationToken token = default(CancellationToken))
        {
            Require(authorized, maintenanceReady, token);
            root    = Full(root);
            archive = StorageMaintenanceSettings.FullPathWithoutShortNames(archive);

            if(!string.Equals(Path.GetExtension(archive), ".zip", StringComparison.OrdinalIgnoreCase) || Inside(archive, root))
            {
                throw new ArgumentException("ZIP 必須位於資料根之外。");
            }
            RequireNew(archive);
            PlainChain(Path.GetDirectoryName(archive)!);
            string temp     = archive + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string stage    = archive + "." + Guid.NewGuid().ToString("N") + ".verify";
            bool   ownsTemp = false, ownsStage = false;

            try
            {
                Inventory inventory = new(DateTimeOffset.UtcNow, Scan(root, token).AsReadOnly());
                Require(authorized, maintenanceReady, token);

                using(FileStream file = new(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    ownsTemp = true;

                    using(ZipArchive zip = new(file, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        foreach(Item item in inventory.Items)
                        {
                            token.ThrowIfCancellationRequested();
                            string source = Resolve(root, item.Path);

                            if(item.Directory)
                            {
                                PlainChain(source);
                                zip.CreateEntry(Prefix + item.Path + "/");
                            }
                            else
                            {
                                PlainChain(Path.GetDirectoryName(source)!);
                                Plain(source, false);
                                using FileStream input  = new(source, FileMode.Open, FileAccess.Read, FileShare.None);
                                using Stream     output = zip.CreateEntry(Prefix + item.Path, CompressionLevel.Optimal).Open();

                                if(CopyHash(input, output, item.Bytes, token) != item.Sha256)
                                {
                                    throw new InvalidDataException("備份期間檔案變更：" + item.Path);
                                }
                            }
                        }
                        using Stream manifest = zip.CreateEntry(ManifestName).Open();
                        byte[]       bytes    = RecipeXml.Serialize(Manifest(inventory));
                        manifest.Write(bytes);
                    }
                    file.Flush(true);
                }
                Require(authorized, maintenanceReady, token);

                // 重新讀取完整 ZIP，於隔離目錄使用現有 Repository 驗證，不觸發來源復原。
                RequireNew(stage);
                Directory.CreateDirectory(stage);
                ownsStage = true;

                using(ZipArchive zip = ZipFile.OpenRead(temp))
                {
                    Inventory actual = ReadArchive(zip, stage, token);

                    if(!actual.Items.SequenceEqual(inventory.Items))
                    {
                        throw new InvalidDataException("備份清單不一致。");
                    }
                    ValidateData(stage, root, actual, token);
                }
                Require(authorized, maintenanceReady, token);

                if(!Scan(root, token).SequenceEqual(inventory.Items))
                {
                    throw new InvalidDataException("備份期間資料根清單或內容變更，未發布備份。");
                }
                Require(authorized, maintenanceReady, token);
                AtomicFileMutation.RetryFileMutation(() => File.Move(temp, archive, false));
                ownsTemp = false;
                return inventory;
            }
            finally
            {
                if(ownsTemp && File.Exists(temp))
                {
                    File.Delete(temp);
                }

                if(ownsStage)
                {
                    RemoveOwnedStage(stage);
                }
            }
        }

        internal static Inventory Inspect(string archive, Func<bool> authorized, CancellationToken token = default(CancellationToken))
        {
            Require(authorized, () => true, token);
            archive = StorageMaintenanceSettings.FullPathWithoutShortNames(archive);
            PlainChain(Path.GetDirectoryName(archive)!);
            Plain(archive, false);
            using ZipArchive zip       = ZipFile.OpenRead(archive);
            Inventory        inventory = ReadArchive(zip, null, token);
            Require(authorized, () => true, token);
            return inventory;
        }

        /// <summary>授權後先預檢 ZIP 解壓總量與磁碟餘裕，再還原至全新資料根。</summary>
        internal static Inventory Restore(string archive, string destination, Func<bool> authorized, Func<bool> maintenanceReady, CancellationToken token = default(CancellationToken), long maximumBytes = ZipRestoreLimits.DefaultMaximumBytes, Func<string, long?>? freeBytes = null)
        {
            Require(authorized, maintenanceReady, token);
            archive     = StorageMaintenanceSettings.FullPathWithoutShortNames(archive);
            destination = Full(destination);
            RequireNew(destination);
            PlainChain(Path.GetDirectoryName(destination)!);
            PlainChain(Path.GetDirectoryName(archive)!);
            Plain(archive, false);
            string stage = destination + "." + Guid.NewGuid().ToString("N") + ".restore";
            RequireNew(stage);
            Directory.CreateDirectory(stage);
            bool published = false;

            try
            {
                Inventory inventory;

                using(ZipArchive zip = ZipFile.OpenRead(archive))
                {
                    inventory = ReadArchive(zip, stage, token, maximumBytes, freeBytes);
                }
                ValidateData(stage, destination, inventory, token);
                Require(authorized, maintenanceReady, token);
                RequireNew(destination);
                PlainChain(Path.GetDirectoryName(destination)!);
                AtomicFileMutation.RetryFileMutation(() => Directory.Move(stage, destination));
                published = true;
                return inventory;
            }
            finally
            {
                if(!published)
                {
                    RemoveOwnedStage(stage);
                }
            }
        }

        private static void Require(Func<bool> authorized, Func<bool> ready, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            if(!authorized())
            {
                throw new UnauthorizedAccessException("完整備份／還原僅限管理員。");
            }

            if(!ready())
            {
                throw new InvalidOperationException("必須停止生產及所有資料寫入，才能執行完整備份／還原。");
            }
        }

        /// <summary>解析完整資料根路徑，拒絕可能繞過界線比較的 8.3 短名元件。</summary>
        private static string Full(string path) => Path.TrimEndingDirectorySeparator(StorageMaintenanceSettings.FullPathWithoutShortNames(path));

        private static bool Inside(string path, string root) => string.Equals(path, root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        private static void RequireNew(string path)
        {
            try
            {
                _ = File.GetAttributes(path);
            }
            catch(FileNotFoundException)
            {
                return;
            }
            catch(DirectoryNotFoundException)
            {
                return;
            }
            throw new IOException("目的地已存在，禁止覆蓋：" + path);
        }

        private static void Plain(string path, bool directory)
        {
            FileAttributes attrs = File.GetAttributes(path);

            if((attrs & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || (attrs & FileAttributes.Directory) != 0 != directory)
            {
                throw new InvalidDataException("資料含重新解析點、裝置或不符的檔案型態：" + path);
            }
        }

        private static void PlainChain(string directory)
        {
            Stack<string> chain = new();

            for(DirectoryInfo? current = new(directory); current is not null; current = current.Parent)
            {
                chain.Push(current.FullName);
            }

            foreach(string path in chain)
            {
                Plain(path, true);
            }
        }

        private static string Resolve(string root, string relative)
        {
            string[] parts = relative.Split('/');

            if(parts.Length == 0 || !Areas.Contains(parts[0]))
            {
                throw new InvalidDataException("未知資料區：" + relative);
            }

            foreach(string part in parts)
            {
                string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();

                if(part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains('\\') || part.Contains(':') || part.Any(char.IsControl) || stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3])))
                {
                    throw new InvalidDataException("不安全備份路徑：" + relative);
                }
            }
            string result = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));

            if(!Inside(result, root) || result == root)
            {
                throw new InvalidDataException("備份路徑越界。");
            }

            if(parts.Any(p => p.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || p.StartsWith(".pending-", StringComparison.OrdinalIgnoreCase) || p.StartsWith(".import-", StringComparison.OrdinalIgnoreCase)) || (parts.Length > 2 && parts[0] == "Results" && (parts[1] == "_pending" || (parts[1] == "_recovery" && (parts[2].StartsWith("Purged-", StringComparison.Ordinal) || parts[2].StartsWith(RetainedArtifact.StagePrefix, StringComparison.Ordinal))))))
            {
                throw new InvalidDataException("尚有未完成交易：" + relative);
            }

            // 產品只需要客戶授權文件；絕不封存簽發者私鑰。
            if(parts[0] == "Licenses" && parts.Length > 1 && (parts.Length != 2 || parts[1] != "License.xml"))
            {
                throw new InvalidDataException("Licenses 含非客戶授權文件，請先核對：" + relative);
            }
            return result;
        }

        private static List<Item> Scan(string root, CancellationToken token)
        {
            PlainChain(root);
            List<Item>      items = new();
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            Walk(root);
            return items.OrderBy(x => x.Path, StringComparer.Ordinal).ToList();

            void Walk(string directory)
            {
                foreach(string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    string relative = Path.GetRelativePath(root, path).Replace('\\', '/');

                    // Application.lock 由現用程序持有，非持久資料；不讀取、不封存。
                    if(relative.Equals("Application.lock", StringComparison.OrdinalIgnoreCase))
                    {
                        Plain(path, false);
                        continue;
                    }
                    _ = Resolve(root, relative);

                    if(!names.Add(relative))
                    {
                        throw new InvalidDataException("備份路徑重複：" + relative);
                    }
                    bool isDirectory = (File.GetAttributes(path) & FileAttributes.Directory) != 0;
                    Plain(path, isDirectory);

                    if(isDirectory)
                    {
                        items.Add(new Item(relative, true, 0, ""));
                        Walk(path);
                    }
                    else
                    {
                        using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.None);
                        long             size  = input.Length;
                        items.Add(new Item(relative, false, size, CopyHash(input, null, size, token)));
                    }
                }
            }
        }

        /// <summary>串流複製並雜湊，逐段限制清單宣告長度與解壓總量。</summary>
        private static string CopyHash(Stream input, Stream? output, long length, CancellationToken token, ZipRestoreLimits.Counter? counter = null)
        {
            using IncrementalHash hash   = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[]                buffer = new byte[128 * 1024];
            long                  total  = 0;

            for(int read; (read = input.Read(buffer, 0, buffer.Length)) != 0;)
            {
                token.ThrowIfCancellationRequested();
                total = checked(total + read);

                if(total > length)
                {
                    throw new InvalidDataException("檔案長度超出清單。");
                }
                counter?.Add(read, length, total);
                hash.AppendData(buffer, 0, read);
                output?.Write(buffer, 0, read);
            }

            if(total != length)
            {
                throw new InvalidDataException("檔案長度與清單不符。");
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        private static XElement Manifest(Inventory inventory) => new("DataRootBackup", new XAttribute("version", 1), new XAttribute("createdUtc", inventory.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)), new XAttribute("sensitive", true), inventory.Items.Select(item => item.Directory ? new XElement("Directory", new XAttribute("path", item.Path)) : new XElement("File", new XAttribute("path", item.Path), new XAttribute("bytes", item.Bytes), new XAttribute("sha256", item.Sha256))));

        /// <summary>讀取並驗證資料根 ZIP，還原時先預檢長度及磁碟餘裕再解壓。</summary>
        private static Inventory ReadArchive(ZipArchive zip, string? stage, CancellationToken token, long? maximumBytes = null, Func<string, long?>? freeBytes = null)
        {
            Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.OrdinalIgnoreCase);

            foreach(ZipArchiveEntry entry in zip.Entries)
            {
                if(!entries.TryAdd(entry.FullName, entry) || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException("ZIP 含重複路徑或重新解析點。");
                }
            }

            if(!entries.Remove(ManifestName, out ZipArchiveEntry? manifest) || manifest.FullName != ManifestName || manifest.Length > 512L * 1024 * 1024)
            {
                throw new InvalidDataException("缺少完整資料根備份清單。");
            }
            long? declaredTotal = maximumBytes is long limit
                ? ZipRestoreLimits.Preflight(entries.Values.Select(entry => entry.Length).Append(manifest.Length), stage!, limit, freeBytes, checkSpace: true)
                : null;
            XElement root;

            using(Stream stream = manifest.Open())
            {
                using(XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 512L * 1024 * 1024 }))
                {
                    root = XElement.Load(reader);
                }
            }

            if(root.Name != "DataRootBackup" || (string?)root.Attribute("version") != "1" || (bool?)root.Attribute("sensitive") != true)
            {
                throw new InvalidDataException("備份格式不符。");
            }
            DateTimeOffset created = DateTimeOffset.ParseExact((string)root.Attribute("createdUtc")!, "O", CultureInfo.InvariantCulture);

            if(created.Offset != TimeSpan.Zero)
            {
                throw new InvalidDataException("備份時間必須為 UTC。");
            }
            List<Item>      items          = new();
            HashSet<string> names          = new(StringComparer.OrdinalIgnoreCase);
            string          validationRoot = stage ?? Full(Path.GetTempPath());

            foreach(XElement element in root.Elements())
            {
                token.ThrowIfCancellationRequested();
                string path = (string?)element.Attribute("path") ?? throw new InvalidDataException("備份缺少路徑。");
                _ = Resolve(validationRoot, path);
                bool directory = element.Name == "Directory";

                if((!directory && element.Name != "File") || !names.Add(path))
                {
                    throw new InvalidDataException("清單含重複路徑或未知項目。");
                }
                long   size = directory ? 0 : (long)element.Attribute("bytes")!;
                string sha  = directory ? "" : (string)element.Attribute("sha256")!;

                if(size < 0 || (!directory && (sha.Length != 64 || !sha.All(char.IsAsciiHexDigitUpper))))
                {
                    throw new InvalidDataException("備份長度或 SHA-256 無效。");
                }
                string name = Prefix + path + (directory ? "/" : "");

                if(!entries.Remove(name, out ZipArchiveEntry? entry) || entry.FullName != name || entry.Length != size)
                {
                    throw new InvalidDataException("ZIP 與清單不一致：" + path);
                }
                items.Add(new Item(path, directory, size, sha));
            }
            Inventory inventory = new(created, items.AsReadOnly());

            if(entries.Count != 0 || !XNode.DeepEquals(root, Manifest(inventory)) || !items.SequenceEqual(items.OrderBy(x => x.Path, StringComparer.Ordinal)))
            {
                throw new InvalidDataException("ZIP 清單含未識別或非標準項目。");
            }
            Dictionary<string, Item> paths = items.ToDictionary(x => x.Path, StringComparer.Ordinal);

            foreach(Item item in items)
            {
                int slash = item.Path.LastIndexOf('/');

                if(slash < 0 ? !item.Directory : !paths.TryGetValue(item.Path[..slash], out Item? parent) || !parent.Directory)
                {
                    throw new InvalidDataException("備份缺少父目錄或資料區不是目錄。");
                }
            }

            ZipRestoreLimits.Counter? budget = maximumBytes is long maximum
                ? new ZipRestoreLimits.Counter(declaredTotal!.Value, maximum)
                : null;

            budget?.Add(checked((int)manifest.Length), manifest.Length, 0);

            foreach(Item item in items)
            {
                token.ThrowIfCancellationRequested();
                ZipArchiveEntry entry = zip.GetEntry(Prefix + item.Path + (item.Directory ? "/" : ""))!;

                if(item.Directory)
                {
                    if(stage is not null)
                    {
                        Directory.CreateDirectory(Resolve(stage, item.Path));
                    }
                    continue;
                }
                using Stream input = entry.Open();

                if(stage is null)
                {
                    if(CopyHash(input, null, item.Bytes, token) != item.Sha256)
                    {
                        throw new InvalidDataException("備份 SHA-256 不符：" + item.Path);
                    }
                }
                else
                {
                    string path = Resolve(stage, item.Path);
                    PlainChain(Path.GetDirectoryName(path)!);
                    using FileStream output = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

                    if(CopyHash(input, output, item.Bytes, token, budget) != item.Sha256)
                    {
                        throw new InvalidDataException("備份 SHA-256 不符：" + item.Path);
                    }
                    output.Flush(true);
                }
            }
            budget?.RequireComplete();
            return inventory;
        }

        private static void ValidateData(string stage, string liveRoot, Inventory inventory, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            if(!Scan(stage, token).SequenceEqual(inventory.Items))
            {
                throw new InvalidDataException("隔離快照與清單不一致。");
            }
            string Area(string name) => Path.Combine(stage, name);

            if(!Directory.Exists(Area("Results")) || !Directory.Exists(Area("Recipes")) || !File.Exists(Path.Combine(Area("Config"), "Users.xml")))
            {
                throw new InvalidDataException("完整備份缺少 Results、Recipes 或帳號設定。");
            }

            if(Directory.Exists(Area("Results")))
            {
                if(!File.Exists(Path.Combine(Area("Results"), "Layout.txt")))
                {
                    throw new InvalidDataException("Results 缺少格式識別。");
                }
                new ResultRepository(Area("Results")).CheckHealth();
            }

            if(Directory.Exists(Area("MultiCameraGroups")))
            {
                MultiCameraGroupService.ValidateArchive(stage, token);
            }
            ProductionBatchRepository.ValidateArchive(stage);

            // 封存解壓路徑可能遠長於實際資料根。以 .NET 驗證原始 XML/資料 hash，
            // 再於獨立短路徑初始化原生 OCR；實際來源／還原目的地仍須符合引擎限制。
            Dictionary<(string Language, string DataSha256), OcrDataVersion> ocrVersions      = new OcrDataRepository(Area("OCR")).ListArchiveVersions().ToDictionary(v => (v.Language, v.DataSha256));
            HashSet<string>                                                  expectedOcrFiles = new(StringComparer.Ordinal);

            foreach(OcrDataVersion version in ocrVersions.Values)
            {
                token.ThrowIfCancellationRequested();
                _ = IndustrialOcr.CheckEnginePath(Path.Combine(liveRoot, "OCR", version.Language, version.DataSha256), version.Language);
                IndustrialOcr.ValidateArchivedLanguageData(version, token);
                expectedOcrFiles.Add(Path.GetRelativePath(stage, Path.Combine(version.DataDirectory, "manifest.xml")).Replace('\\', '/'));
                expectedOcrFiles.Add(Path.GetRelativePath(stage, Path.Combine(version.DataDirectory, version.Language + ".traineddata")).Replace('\\', '/'));
            }

            if(!expectedOcrFiles.SetEquals(inventory.Items.Where(i => !i.Directory && i.Path.StartsWith("OCR/", StringComparison.Ordinal)).Select(i => i.Path)))
            {
                throw new InvalidDataException("OCR 備份含未識別或不完整的版本檔案。");
            }

            void ValidateOcrReference(InspectionTool tool)
            {
                OcrInspectionLimits limits = tool.Ocr ?? throw new InvalidDataException("Recipe 缺少 OCR 設定。");

                if(!ocrVersions.TryGetValue((limits.Language, limits.DataSha256), out OcrDataVersion? version) || version.ManifestSha256 != limits.ManifestSha256)
                {
                    throw new InvalidDataException("Recipe 鎖定的 OCR 語言資料或 manifest 不符。");
                }
            }

            if(Directory.Exists(Area("Recipes")))
            {
                AiModelRepository      models       = new(Area("AI"));
                CalibrationRepository? calibrations = Directory.Exists(Area("Calibration")) ? new CalibrationRepository(Area("Calibration")) : null;
                RecipeRepository       recipes      = new(Area("Recipes"), models, calibrations: calibrations);

                foreach(RecipeSummary draft in recipes.ListDrafts())
                {
                    PublishedRecipe recipe = recipes.LoadDraft(draft.Id);

                    foreach(InspectionTool tool in recipe.Recipe.Tools.Where(t => t.Kind == ToolKind.OcrText))
                    {
                        ValidateOcrReference(tool);
                    }
                }

                foreach(RecipeSummary summary in recipes.ListPublished())
                {
                    PublishedRecipe recipe = recipes.LoadPublishedForArchive(summary.Id, summary.Version);

                    foreach(InspectionTool tool in recipe.Recipe.Tools.Where(t => t.Enabled && AiToolRules.IsAi(t.Kind)))
                    {
                        _ = AiToolRules.Resolve(models, tool);
                    }

                    foreach(InspectionTool tool in recipe.Recipe.Tools.Where(t => t.Kind == ToolKind.OcrText))
                    {
                        ValidateOcrReference(tool);
                    }
                }
            }

            if(Directory.Exists(Area("Calibration")))
            {
                _ = new CalibrationRepository(Area("Calibration")).List();
            }

            if(Directory.Exists(Area("Subflows")))
            {
                _ = new SubflowTemplateService(stage).List();
            }

            if(Directory.Exists(Area("PlanarCalibration")))
            {
                _ = new PlanarCalibrationRepository(Area("PlanarCalibration")).List();
            }

            if(Directory.Exists(Area("AI")))
            {
                _ = new AiModelRepository(Area("AI")).List();
            }
            string config = Area("Config");

            if(File.Exists(Path.Combine(config, "Users.xml")))
            {
                SecurityStore security = new(Path.Combine(config, "Users.xml"));

                if(security.NeedsSetup)
                {
                    throw new InvalidDataException("帳號設定尚未初始化。");
                }
                AuditIntegrityResult audit = security.VerifyAuditIntegrity();

                if(!audit.IsComplete || !audit.MetadataMatches || !audit.ChainValid)
                {
                    throw new InvalidDataException("正式稽核鏈或 Users.xml 中繼資料不一致。");
                }
            }
            else if(File.Exists(Path.Combine(config, "Users.xml.lock.txt")))
            {
                throw new InvalidDataException("安全設定遺失。");
            }

            if(File.Exists(Path.Combine(config, "Retention.xml")))
            {
                _ = new RetentionPolicyStore(config).Load();
            }
            _ = new LogRetentionPolicyStore(stage).Load();
            _ = new ArtifactRetentionPolicyStore(stage).Load();

            // 驗證設定及上一筆已結束的排程狀態，不觸碰備份目的地。
            StorageMaintenanceStore storageMaintenance = new(stage);
            _ = storageMaintenance.Load();
            _ = storageMaintenance.LoadStatus();
            string specifications = Path.Combine(config, "Specifications");

            if(Directory.Exists(specifications))
            {
                CapabilitySpecificationStore store = new(stage);

                foreach(string path in Directory.EnumerateFileSystemEntries(specifications))
                {
                    token.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(path);

                    if(name == "Specifications.lock")
                    {
                        Plain(path, false);
                        continue;
                    }

                    if(Path.GetExtension(name) != ".xml" || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out Guid id) || id == Guid.Empty || name != id.ToString("N") + ".xml")
                    {
                        throw new InvalidDataException("SPC 規格備份含未知檔案：" + name);
                    }
                    Plain(path, false);
                    _ = store.Load(id);
                }
            }
            string spc = Path.Combine(config, "Spc");

            if(Directory.Exists(spc))
            {
                SpcSettingsStore settings = new(spc);

                foreach(string path in Directory.EnumerateFiles(spc, "*.xml"))
                {
                    using FileStream                 stream      = File.OpenRead(path);
                    using XmlReader                  reader      = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 128L * 1024 * 1024 });
                    XElement                         key         = XElement.Load(reader).Element("Payload")?.Element("Key") ?? throw new InvalidDataException("SPC 設定缺少量測識別。");
                    QualityStatistics.MeasurementKey measurement = new(new QualityStatistics.ToolKey(new QualityStatistics.RecipeKey(Guid.ParseExact((string)key.Attribute("recipeId")!, "N"), (int)key.Attribute("version")!, (string)key.Attribute("recipeHash")!), Guid.ParseExact((string)key.Attribute("toolId")!, "N"), (string)key.Element("ToolName")!), (string)key.Element("Measurement")!, (string)key.Element("Unit")!);

                    if(Path.GetFileNameWithoutExtension(path) != ResultFileCodec.Hash(RecipeXml.Serialize(key)) || settings.Load(measurement) is null)
                    {
                        throw new InvalidDataException("SPC 設定檔名或內容不符。");
                    }
                }
            }

            if(Directory.Exists(Area("Camera")))
            {
                _ = new CameraSettingsStore(stage).Load();
            }

            if(File.Exists(Path.Combine(Area("Communication"), "Serial", "Settings.xml")) && new SerialSettingsStore(stage).Load() is null)
            {
                throw new InvalidDataException("Serial 設定遺失。");
            }

            if(Directory.Exists(Path.Combine(Area("Communication"), "MES")))
            {
                _ = new MesSettingsStore(stage).Load();
                string outbox = Path.Combine(Area("Communication"), "MES", "Outbox");

                if(Directory.Exists(outbox))
                {
                    if(!Directory.Exists(Area("Results")))
                    {
                        throw new InvalidDataException("MES outbox 缺少 Results。");
                    }
                    MesAdapter mes = new(stage, new ResultRepository(Area("Results")));

                    foreach(string file in Directory.EnumerateFiles(outbox, "*.xml"))
                    {
                        if(mes.Get(Guid.ParseExact(Path.GetFileNameWithoutExtension(file), "N")) is null)
                        {
                            throw new InvalidDataException("MES outbox 遺失紀錄。");
                        }
                    }
                }
            }

            foreach(Item item in inventory.Items.Where(x => !x.Directory && x.Path.StartsWith("Recovery/", StringComparison.Ordinal) && x.Path.EndsWith("/ownership.lock", StringComparison.Ordinal)))
            {
                using InspectionRequestJournal journal = new(Path.GetDirectoryName(Resolve(stage, item.Path))!);
            }

            foreach(Item item in inventory.Items.Where(x => !x.Directory && x.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && (x.Path.StartsWith("Recovery/Requests/", StringComparison.Ordinal) || x.Path.StartsWith("Recovery/Modbus/", StringComparison.Ordinal) || x.Path.StartsWith("Recovery/OpcUa/", StringComparison.Ordinal))))
            {
                if(!File.Exists(Path.Combine(Path.GetDirectoryName(Resolve(stage, item.Path))!, "ownership.lock")))
                {
                    throw new InvalidDataException("通訊復原日誌缺少所有權標記：" + item.Path);
                }
            }

            // Repository 驗證若修復了中斷狀態或新增遺失索引，代表原備份並非一致快照，拒絕發布。
            if(!Scan(stage, token).SequenceEqual(inventory.Items))
            {
                throw new InvalidDataException("資料驗證發現未完成提交或不完整資料。");
            }
        }

        private static void RemoveOwnedStage(string stage)
        {
            if(!Directory.Exists(stage))
            {
                return;
            }
            PlainChain(stage);

            foreach(string path in Directory.EnumerateFileSystemEntries(stage))
            {
                bool directory = (File.GetAttributes(path) & FileAttributes.Directory) != 0;
                Plain(path, directory);

                if(directory)
                {
                    RemoveOwnedStage(path);
                }
                else
                {
                    File.Delete(path);
                }
            }
            Directory.Delete(stage);
        }

        internal sealed record Item(string Path, bool Directory, long Bytes, string Sha256);

        internal sealed record Inventory(DateTimeOffset CreatedUtc, IReadOnlyList<Item> Items)
        {
            internal long FileCount { get => Items.LongCount(x => !x.Directory); }
            internal long Bytes     { get => Items.Where(x => !x.Directory).Sum(x => x.Bytes); }
        }
    }
}
