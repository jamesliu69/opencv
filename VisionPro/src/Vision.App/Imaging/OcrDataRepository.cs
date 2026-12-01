using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>Immutable content-addressed OCR language data and declared commercial-use rights.</summary>
    internal sealed record OcrDataVersion(string Language, string DataSha256, string ManifestSha256, string DataDirectory, string LicenseDeclaration, string Actor, DateTimeOffset CreatedUtc, string SourceFileName)
    {
        public override string ToString() => $"{Language} / {DataSha256[..12]} / {CreatedUtc.ToLocalTime():yyyy-MM-dd}";
    }

    internal sealed class OcrDataRepository
    {
        internal const          long         MaximumDataBytes     = 512L * 1024 * 1024;
        internal const          int          MaximumManifestBytes = 65536;
        private static readonly UTF8Encoding Utf8                 = new(false, true);
        private readonly        string       _root;

        internal OcrDataRepository(string directory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directory);
            _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            RejectReparsePath(_root);
        }

        internal OcrDataVersion Import(string sourcePath, string language, string licenseDeclaration, string actor)
        {
            CheckLanguage(language);
            CheckDeclaration(licenseDeclaration, actor);
            string source = Path.GetFullPath(sourcePath);
            RejectReparsePath(source);
            string name = Path.GetFileName(source);

            if(!name.EndsWith(".traineddata", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("請選擇 .traineddata 語言資料。", nameof(sourcePath));
            }
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(input.Length is <= 0 or > MaximumDataBytes)
            {
                throw new InvalidDataException("OCR 語言資料大小無效。");
            }
            string sha = Convert.ToHexString(SHA256.HashData(input));
            input.Position = 0;
            string parent      = Path.Combine(_root,  language);
            string destination = Path.Combine(parent, sha);
            _ = IndustrialOcr.CheckEnginePath(destination, language);
            RejectReparsePath(parent);
            Directory.CreateDirectory(parent);
            RejectReparsePath(parent);
            RejectReparsePath(destination);

            if(Directory.Exists(destination) || File.Exists(destination))
            {
                throw new InvalidOperationException("相同語言資料版本已存在，禁止覆寫。");
            }
            string stage = Path.Combine(parent, ".import-" + Guid.NewGuid().ToString("N"));
            _ = IndustrialOcr.CheckEnginePath(stage, language);
            Directory.CreateDirectory(stage);
            RejectReparsePath(stage);
            string dataFile = Path.Combine(stage, language + ".traineddata");
            string manifest = Path.Combine(stage, "manifest.xml");
            bool   moved    = false;

            try
            {
                using(var output = new FileStream(dataFile, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    input.CopyTo(output);
                    output.Flush(true);
                    output.Position = 0;

                    if(Convert.ToHexString(SHA256.HashData(output)) != sha)
                    {
                        throw new IOException("OCR 語言資料暫存檔 SHA-256 驗證失敗。");
                    }
                }

                // 使用正式的原生 Tesseract engine 真實初始化，拒絕無效或不支援 LSTM 的資料。
                IndustrialOcr.ValidateLanguageData(stage, language, sha);
                var draft    = new OcrDataVersion(language, sha, "", stage, licenseDeclaration, actor, DateTimeOffset.UtcNow, name);
                var payload  = Payload(draft);
                var envelope = new XElement("OcrDataEnvelope", new XAttribute("sha256", Hash(payload)), payload);
                RecipeRepository.WriteAtomic(manifest, Encode(envelope), replace: false);
                _ = ReadVersion(stage, language, sha);
                RejectReparsePath(destination);
                Directory.Move(stage, destination);
                moved = true;
                return Load(language, sha);
            }
            finally
            {
                if(!moved)
                {
                    // 僅清理本次匯入專用暫存檔；不遞迴刪除或修改任何既有版本。
                    RejectReparsePath(stage);
                    RejectReparsePath(dataFile);
                    RejectReparsePath(manifest);

                    if(File.Exists(dataFile))
                    {
                        File.Delete(dataFile);
                    }

                    if(File.Exists(manifest))
                    {
                        File.Delete(manifest);
                    }
                    Directory.Delete(stage, false);
                }
            }
        }

        internal OcrDataVersion Load(string language, string dataSha256)
        {
            CheckLanguage(language);
            CheckSha256(dataSha256);
            string directory = Path.Combine(_root, language, dataSha256);
            _ = IndustrialOcr.CheckEnginePath(directory, language);
            return ReadVersion(directory, language, dataSha256);
        }

        internal IReadOnlyList<OcrDataVersion> List() => ListCore(requireEnginePath: true);

        // 僅供隔離封存驗證：完整檢查 XML、SHA-256、檔案及 reparse point，
        // 但解壓目錄不是正式 Tesseract datapath。不得直接用於 Recognize。
        internal IReadOnlyList<OcrDataVersion> ListArchiveVersions() => ListCore(requireEnginePath: false);

        private IReadOnlyList<OcrDataVersion> ListCore(bool requireEnginePath)
        {
            RejectReparsePath(_root);

            if(!Directory.Exists(_root))
            {
                return [];
            }
            var versions = new List<OcrDataVersion>();

            foreach(string languageDirectory in Directory.EnumerateDirectories(_root))
            {
                RejectReparsePath(languageDirectory);
                string language = Path.GetFileName(languageDirectory);
                CheckLanguage(language);

                foreach(string versionDirectory in Directory.EnumerateDirectories(languageDirectory))
                {
                    RejectReparsePath(versionDirectory);
                    string sha = Path.GetFileName(versionDirectory);

                    // 若程序崩潰，尚未原子移動的暫存版本永不被列為可使用版本。
                    if(sha.StartsWith(".import-", StringComparison.Ordinal) && Guid.TryParseExact(sha[8..], "N", out var _))
                    {
                        continue;
                    }
                    CheckSha256(sha);
                    versions.Add(requireEnginePath ? Load(language, sha) : ReadVersion(versionDirectory, language, sha));
                }
            }
            return versions.OrderBy(v => v.Language, StringComparer.Ordinal).ThenByDescending(v => v.CreatedUtc).ToArray();
        }

        internal (byte[] Manifest, byte[] Data) ExportSnapshot(OcrDataVersion expected)
        {
            ArgumentNullException.ThrowIfNull(expected);
            var actual = Load(expected.Language, expected.DataSha256);
            RequireSameVersion(expected, actual);
            byte[] manifest = ReadBytes(Path.Combine(actual.DataDirectory, "manifest.xml"),                   MaximumManifestBytes);
            byte[] data     = ReadBytes(IndustrialOcr.CheckEnginePath(actual.DataDirectory, actual.Language), MaximumDataBytes);
            RequireSameVersion(actual, ParseSnapshot(actual.Language, actual.DataSha256, manifest, data));
            return (manifest, data);
        }

        /// <summary>驗證精確快照與原生語言模型；僅使用隔離暫存，不修改任何 OCR repository。</summary>
        internal static OcrDataVersion ValidateSnapshot(string language, string dataSha256, byte[] manifest, byte[] data)
        {
            var    value = ParseSnapshot(language, dataSha256, manifest, data);
            string stage = Path.Combine(Path.GetTempPath(), "vp-ocr-" + Guid.NewGuid().ToString("N"));
            string file  = IndustrialOcr.CheckEnginePath(stage, language);
            RejectReparsePath(stage);
            Directory.CreateDirectory(stage);

            try
            {
                RejectReparsePath(stage);
                WriteNew(file, data);
                IndustrialOcr.ValidateLanguageData(stage, language, dataSha256);
                return value;
            }
            finally
            {
                CleanStage(stage, file);
            }
        }

        /// <summary>無寫入的衝突檢查；相同內容與 manifest 可重複匯入。</summary>
        internal void CheckSnapshotConflict(OcrDataVersion expected)
        {
            ArgumentNullException.ThrowIfNull(expected);
            CheckLanguage(expected.Language);
            CheckSha256(expected.DataSha256);
            CheckSha256(expected.ManifestSha256);
            string destination = Path.Combine(_root, expected.Language, expected.DataSha256);
            _ = IndustrialOcr.CheckEnginePath(destination, expected.Language);
            RejectReparsePath(destination);

            if(File.Exists(destination))
            {
                throw new IOException("OCR 版本路徑已被其他檔案占用。");
            }

            if(Directory.Exists(destination))
            {
                RequireSameVersion(expected, Load(expected.Language, expected.DataSha256));
            }
        }

        internal OcrDataVersion ImportSnapshot(string language, string dataSha256, byte[] manifest, byte[] data, CancellationToken token = default(CancellationToken))
        {
            token.ThrowIfCancellationRequested();

            // 呼叫者保有 byte[]；先建立本次作業的穩定快照，禁止驗證後被修改。
            ArgumentNullException.ThrowIfNull(manifest);
            ArgumentNullException.ThrowIfNull(data);

            if(manifest.LongLength > MaximumManifestBytes || data.LongLength > MaximumDataBytes)
            {
                throw new InvalidDataException("OCR 快照大小無效。");
            }
            manifest = (byte[])manifest.Clone();
            data     = (byte[])data.Clone();
            OcrDataVersion expected = ParseSnapshot(language, dataSha256, manifest, data);
            CheckSnapshotConflict(expected);
            string parent      = Path.Combine(_root,  language);
            string destination = Path.Combine(parent, dataSha256);

            if(Directory.Exists(destination))
            {
                OcrDataVersion existing = Load(language, dataSha256);
                RequireSameVersion(expected, existing);
                IndustrialOcr.ValidateLanguageData(existing.DataDirectory, language, dataSha256);
                return existing;
            }
            RejectReparsePath(parent);
            Directory.CreateDirectory(parent);
            RejectReparsePath(parent);
            string stage        = Path.Combine(parent, ".import-" + Guid.NewGuid().ToString("N"));
            string dataFile     = IndustrialOcr.CheckEnginePath(stage, language);
            string manifestFile = Path.Combine(stage, "manifest.xml");
            Directory.CreateDirectory(stage);

            try
            {
                RejectReparsePath(stage);
                WriteNew(dataFile,     data);
                WriteNew(manifestFile, manifest);
                RequireSameVersion(expected, ReadVersion(stage, language, dataSha256));
                IndustrialOcr.ValidateLanguageData(stage, language, dataSha256);
                token.ThrowIfCancellationRequested();
                CheckSnapshotConflict(expected);

                if(!Directory.Exists(destination))
                {
                    try
                    {
                        Directory.Move(stage, destination);
                    }
                    catch(IOException) when(Directory.Exists(destination))
                    {
                        // 另一個合法發布者可能先完成；僅相同快照允許 idempotent 成功。
                        CheckSnapshotConflict(expected);
                    }
                }
                OcrDataVersion imported = Load(language, dataSha256);
                RequireSameVersion(expected, imported);
                return imported;
            }
            finally
            {
                if(Directory.Exists(stage))
                {
                    CleanStage(stage, dataFile, manifestFile);
                }
            }
        }

        private static void RequireSameVersion(OcrDataVersion expected, OcrDataVersion actual)
        {
            if(expected.Language != actual.Language || expected.DataSha256 != actual.DataSha256 || expected.ManifestSha256 != actual.ManifestSha256)
            {
                throw new InvalidDataException("OCR 語言資料版本已存在，但資料或 manifest SHA-256 不同。");
            }
        }

        private static OcrDataVersion ParseSnapshot(string language, string sha, byte[] manifest, byte[] data)
        {
            CheckLanguage(language);
            CheckSha256(sha);
            ArgumentNullException.ThrowIfNull(manifest);
            ArgumentNullException.ThrowIfNull(data);

            if(manifest.LongLength is <= 0 or > MaximumManifestBytes || data.LongLength is <= 0 or > MaximumDataBytes || Convert.ToHexString(SHA256.HashData(data)) != sha)
            {
                throw new InvalidDataException("OCR 快照大小或資料 SHA-256 不符。");
            }
            return ReadManifest(manifest, "", language, sha);
        }

        private static byte[] ReadBytes(string file, long maximum)
        {
            RejectReparsePath(file);
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(stream.Length <= 0 || stream.Length > maximum)
            {
                throw new InvalidDataException("OCR 快照檔案大小無效。");
            }
            byte[] bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            return bytes;
        }

        private static void WriteNew(string file, byte[] bytes)
        {
            RejectReparsePath(file);
            using FileStream stream = new(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            stream.Write(bytes);
            stream.Flush(true);
            stream.Position = 0;

            if(!SHA256.HashData(stream).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
            {
                throw new IOException("OCR 快照寫入完整性驗證失敗。");
            }
        }

        private static void CleanStage(string stage, params string[] files)
        {
            RejectReparsePath(stage);

            foreach(string file in files)
            {
                RejectReparsePath(file);

                if(File.Exists(file))
                {
                    File.Delete(file);
                }
            }
            Directory.Delete(stage, false);
        }

        private static OcrDataVersion ReadVersion(string directory, string language, string sha)
        {
            RejectReparsePath(directory);
            string manifest = Path.Combine(directory, "manifest.xml");
            string dataFile = Path.Combine(directory, language + ".traineddata");
            RejectReparsePath(manifest);
            RejectReparsePath(dataFile);
            HashSet<string> expectedFiles = new(StringComparer.Ordinal) { "manifest.xml", language + ".traineddata" };

            if(!expectedFiles.SetEquals(Directory.EnumerateFileSystemEntries(directory).Select(path => Path.GetFileName(path))))
            {
                throw new InvalidDataException("OCR 版本目錄包含非預期資料或缺少必要檔案。");
            }
            OcrDataVersion   value = ReadManifest(ReadBytes(manifest, MaximumManifestBytes), directory, language, sha);
            using FileStream data  = new(dataFile, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(data.Length is <= 0 or > MaximumDataBytes || Convert.ToHexString(SHA256.HashData(data)) != sha)
            {
                throw new InvalidDataException("OCR 語言資料 SHA-256 驗證失敗。");
            }
            return value;
        }

        private static OcrDataVersion ReadManifest(byte[] bytes, string directory, string language, string sha)
        {
            using MemoryStream stream   = new(bytes, writable: false);
            using XmlReader    reader   = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumManifestBytes });
            XElement           envelope = XElement.Load(reader, LoadOptions.PreserveWhitespace);

            if(envelope.Name != "OcrDataEnvelope" || envelope.Attributes().Count() != 1 || envelope.Elements().Count() != 1 || envelope.Element("Payload") is not { } payload || (string?)envelope.Attribute("sha256") is not { } manifestSha || manifestSha != Hash(payload))
            {
                throw new InvalidDataException("OCR manifest SHA-256 或 XML 格式不符。");
            }
            string Field(string key) => payload.Element(key)?.Value ?? throw new InvalidDataException("OCR manifest 缺少欄位：" + key);

            if((int?)payload.Attribute("format") != 1 || Field("Language") != language || Field("DataSha256") != sha)
            {
                throw new InvalidDataException("OCR 語言、資料 SHA-256 或格式不符。");
            }
            OcrDataVersion value = new(language, sha, manifestSha, directory, Field("LicenseDeclaration"), Field("Actor"), DateTimeOffset.ParseExact(Field("CreatedUtc"), "O", CultureInfo.InvariantCulture), Field("SourceFileName"));
            CheckDeclaration(value.LicenseDeclaration, value.Actor);

            if(value.CreatedUtc.Offset != TimeSpan.Zero || string.IsNullOrWhiteSpace(value.SourceFileName) || value.SourceFileName != Path.GetFileName(value.SourceFileName) || !value.SourceFileName.EndsWith(".traineddata", StringComparison.OrdinalIgnoreCase) || manifestSha != Hash(Payload(value)) || !bytes.AsSpan().SequenceEqual(Encode(new XElement("OcrDataEnvelope", new XAttribute("sha256", manifestSha), Payload(value)))))
            {
                throw new InvalidDataException("OCR manifest 非標準內容。");
            }
            return value;
        }

        private static XElement Payload(OcrDataVersion v) => new("Payload", new XAttribute("format", 1), new XElement("Language", v.Language), new XElement("DataSha256", v.DataSha256), new XElement("LicenseDeclaration", v.LicenseDeclaration), new XElement("Actor", v.Actor), new XElement("CreatedUtc", v.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)), new XElement("SourceFileName", v.SourceFileName));

        private static byte[] Encode(XElement element) => Utf8.GetBytes(element.ToString(SaveOptions.DisableFormatting));
        private static string Hash(XElement   element) => Convert.ToHexString(SHA256.HashData(Encode(element)));

        internal static void CheckLanguage(string language)
        {
            if(string.IsNullOrEmpty(language) || language.Length > 64 || language[0] is < 'a' or > 'z' || !language.All(c => c is >= 'a' and <= 'z' || char.IsAsciiDigit(c) || c == '_') || language is "con" or "prn" or "aux" or "nul" || (language.Length == 4 && (language.StartsWith("com", StringComparison.Ordinal) || language.StartsWith("lpt", StringComparison.Ordinal)) && char.IsAsciiDigit(language[3])))
            {
                throw new ArgumentException("OCR 語言識別僅允許小寫英數及底線，並以小寫英文字母開頭。", nameof(language));
            }
        }

        internal static void CheckSha256(string sha)
        {
            if(sha is null || sha.Length != 64 || !sha.All(char.IsAsciiHexDigitUpper))
            {
                throw new ArgumentException("OCR SHA-256 必須為 64 位大寫十六進位。", nameof(sha));
            }
        }

        private static void CheckDeclaration(string declaration, string actor)
        {
            if(string.IsNullOrWhiteSpace(declaration) || declaration.Length > 4000 || string.IsNullOrWhiteSpace(actor) || actor.Length > 128)
            {
                throw new ArgumentException("OCR 需要使用者提供商用授權聲明及匯入者。");
            }
        }

        // 拒絕現有路徑元件的 junction/symlink。資料根需由應用程式權限及 ACL 保護，
        // 此檢查不是面對同權限惡意程序的檔案系統 sandbox。
        internal static void RejectReparsePath(string path)
        {
            string? current = Path.GetFullPath(path);

            while(current is not null)
            {
                try
                {
                    if((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException("OCR 資料路徑禁止 reparse point：" + current);
                    }
                }
                catch(FileNotFoundException)
                {
                }
                catch(DirectoryNotFoundException)
                {
                }
                current = Path.GetDirectoryName(current);
            }
        }
    }
}
