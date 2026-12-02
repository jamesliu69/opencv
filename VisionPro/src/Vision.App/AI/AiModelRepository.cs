using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal enum AiOutputKind
    {
        Logits,
        Probabilities,
        AnomalyScore,
    }

    internal enum AiTaskKind
    {
        Classification,
        ObjectDetection,
        SemanticSegmentation,
        AnomalyDetection,
    }

    internal sealed record AiModelSettings(string InputName, string OutputName, int Width, int Height, int Channels, float Scale, float Offset, AiOutputKind OutputKind, string LabelText)
    {
        internal AiTaskKind TaskKind { get; init; } = AiTaskKind.Classification;
        internal string[]   Labels   { get => LabelText.Split('\n'); }

        internal void Validate()
        {
            if(string.IsNullOrWhiteSpace(InputName) || InputName.Length > 512 || string.IsNullOrWhiteSpace(OutputName) || OutputName.Length > 512 || Width is < 1 or > 2048 || Height is < 1 or > 2048 || Channels is not (1 or 3) || (long)Width * Height * Channels > 12_582_912 || !float.IsFinite(Scale) || Scale == 0 || !float.IsFinite(Offset) || !float.IsFinite(255 * Scale + Offset) || !Enum.IsDefined(OutputKind) || !Enum.IsDefined(TaskKind) || (TaskKind == AiTaskKind.ObjectDetection && OutputKind != AiOutputKind.Probabilities) || ((TaskKind == AiTaskKind.AnomalyDetection) != (OutputKind == AiOutputKind.AnomalyScore)) || string.IsNullOrEmpty(LabelText) || LabelText.Length > 262144)
            {
                throw new InvalidDataException("AI 模型輸入或輸出規格無效。");
            }
            string[] labels = Labels;

            if(labels.Length < (TaskKind == AiTaskKind.ObjectDetection ? 1 : 2) || labels.Length > 4096 || (TaskKind == AiTaskKind.AnomalyDetection && labels.Length != 2) || labels.Any(l => string.IsNullOrWhiteSpace(l) || l.Length > 128 || l.Trim() != l || l.Any(char.IsControl)) || labels.Distinct(StringComparer.Ordinal).Count() != labels.Length)
            {
                throw new InvalidDataException("模型標籤須為不重複且非空白的名稱，每行一個（分類/分割至少 2，偵測至少 1，異常固定 2：正常、異常；最多 4096）。");
            }
        }
    }

    internal sealed record AiModelVersion(Guid Id, int Version, string Name, string Actor, DateTimeOffset CreatedUtc, string License, string Sha256, string ManifestSha256, AiModelSettings Settings)
    {
        public override string ToString() => $"{Name} / v{Version}";
    }

    /// <summary>以不可變版本目錄保存模型位元組與標準化 manifest，並驗證其雜湊。</summary>
    internal sealed class AiModelRepository
    {
        internal const          int          MaxModelBytes    = 512  * 1024 * 1024;
        internal const          int          MaxManifestBytes = 1024 * 1024;
        private static readonly UTF8Encoding Utf8             = new(false, true);
        private readonly        string       _root;

        internal AiModelRepository(string directory) => _root = Path.GetFullPath(directory);

        internal IReadOnlyList<AiModelVersion> List()
        {
            if(!Directory.Exists(_root))
            {
                return [];
            }
            var models = new List<AiModelVersion>();

            foreach(string directory in Directory.EnumerateDirectories(_root))
            {
                if(!Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid id) || id == Guid.Empty)
                {
                    throw new InvalidDataException("AI 模型目錄識別碼無效。");
                }

                foreach(int version in Versions(directory))
                    models.Add(Load(id, version));
            }
            return models.OrderBy(m => m.Name, StringComparer.CurrentCulture).ThenBy(m => m.Id).ThenByDescending(m => m.Version).ToArray();
        }

        /// <summary>驗證模型並寫入暫存目錄，提交版本目錄前檢查取消權杖及目前授權。</summary>
        internal AiModelVersion Import(Guid id, string name, string actor, string license, string modelPath, AiModelSettings settings, CancellationToken token = default(CancellationToken), Func<bool>? authorized = null)
        {
            if(id == Guid.Empty)
            {
                throw new ArgumentException("AI 模型識別碼不可為空。", nameof(id));
            }
            RequireAuthorization(authorized);
            settings.Validate();
            byte[] bytes = ReadModel(modelPath);
            token.ThrowIfCancellationRequested();

            // Byte-array loading deliberately rejects models that require external tensor files.
            AiClassifier.ValidateModel(bytes, settings);
            token.ThrowIfCancellationRequested();
            string directory = Path.Combine(_root, id.ToString("N"));
            Directory.CreateDirectory(directory);
            using FileStream lease  = new(Path.Combine(directory, ".publish.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            int              latest = 0;

            foreach(int v in Versions(directory))
            {
                _      = Load(id, v);
                latest = Math.Max(latest, v);
            }
            AiModelVersion model = new(id, checked(latest + 1), name, actor, DateTimeOffset.UtcNow, license.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), Hash(bytes), "", settings);
            Validate(model);
            XElement payload = Payload(model);
            string   hash    = Hash(Encode(payload));
            model = model with { ManifestSha256 = hash };
            string stage       = Path.Combine(directory, ".pending-" + Guid.NewGuid().ToString("N"));
            string destination = VersionDirectory(id, model.Version);
            Directory.CreateDirectory(stage);

            try
            {
                WriteNew(Path.Combine(stage, "model.onnx"),   bytes);
                WriteNew(Path.Combine(stage, "manifest.xml"), Encode(new XElement("AiModelEnvelope", new XAttribute("sha256", hash), payload)));

                // Verify the staged files prior to the atomic same-volume directory rename.
                _ = ReadSnapshot(stage, id, model.Version, out byte[] _);
                token.ThrowIfCancellationRequested();
                RequireAuthorization(authorized);
                token.ThrowIfCancellationRequested();
                Directory.Move(stage, destination);
            }
            finally
            {
                if(Directory.Exists(stage))
                {
                    Directory.Delete(stage, recursive: true);
                }
            }
            return model;
        }

        /// <summary>呼叫端提供授權回呼時，權限失效便拒絕模型匯入或發布。</summary>
        private static void RequireAuthorization(Func<bool>? authorized)
        {
            if(authorized is not null && !authorized())
            {
                throw new UnauthorizedAccessException("AI 模型操作權限已失效。");
            }
        }

        internal AiModelVersion Load(Guid id, int version) => ReadSnapshot(VersionDirectory(id, version), id, version, out byte[] _);

        internal byte[] ReadVerifiedModel(AiModelVersion expected)
        {
            AiModelVersion actual = ReadSnapshot(VersionDirectory(expected.Id, expected.Version), expected.Id, expected.Version, out byte[] bytes);

            if(actual != expected)
            {
                throw new InvalidDataException("AI 模型版本或設定與已鎖定資料不符。");
            }
            return bytes;
        }

        // A portable snapshot preserves identity, version, author, creation time, model and manifest hashes.
        internal (byte[] Manifest, byte[] Model) ExportSnapshot(AiModelVersion expected)
        {
            byte[] bytes = ReadVerifiedModel(expected);
            return (EncodeEnvelope(expected), bytes);
        }

        internal static AiModelVersion ValidateSnapshot(Guid id, int version, byte[] manifest, byte[] bytes)
        {
            if(manifest.Length is <= 0 or > MaxManifestBytes || bytes.Length is <= 0 or > MaxModelBytes)
            {
                throw new InvalidDataException("AI 快照大小無效。");
            }
            using MemoryStream stream = new(manifest, writable: false);
            AiModelVersion     model  = ReadManifest(stream, id, version);

            if(!manifest.AsSpan().SequenceEqual(EncodeEnvelope(model)) || Hash(bytes) != model.Sha256)
            {
                throw new InvalidDataException("AI 快照 manifest 或模型內容不符。");
            }
            AiClassifier.ValidateModel(bytes, model.Settings);
            return model;
        }

        // No write on conflict preflight. The same check is repeated under the publication lock.
        internal void CheckSnapshotConflict(AiModelVersion expected)
        {
            string destination = VersionDirectory(expected.Id, expected.Version);
            RejectReparsePath(destination);

            if(File.Exists(_root) || File.Exists(Path.GetDirectoryName(destination)!) || File.Exists(destination))
            {
                throw new IOException("AI 模型版本路徑已被其他檔案占用。");
            }

            if(Directory.Exists(destination) && Load(expected.Id, expected.Version) != expected)
            {
                throw new InvalidDataException("AI 模型版本已存在，但 manifest 或模型 SHA-256 不同。");
            }
        }

        internal AiModelVersion ImportSnapshot(Guid id, int version, byte[] manifest, byte[] bytes, CancellationToken token = default(CancellationToken))
        {
            token.ThrowIfCancellationRequested();
            AiModelVersion model     = ValidateSnapshot(id, version, manifest, bytes);
            string         directory = Path.Combine(_root, id.ToString("N"));
            RejectReparsePath(directory);
            Directory.CreateDirectory(directory);
            RejectReparsePath(directory);
            string lockPath = Path.Combine(directory, ".publish.lock");
            RejectReparsePath(lockPath);
            using FileStream lease = new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            CheckSnapshotConflict(model);
            string destination = VersionDirectory(id, version);

            if(Directory.Exists(destination))
            {
                return model;
            }
            string stage = Path.Combine(directory, ".pending-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);

            try
            {
                WriteNew(Path.Combine(stage, "model.onnx"),   bytes);
                WriteNew(Path.Combine(stage, "manifest.xml"), manifest);

                if(ReadSnapshot(stage, id, version, out byte[] _) != model)
                {
                    throw new InvalidDataException("AI 暫存快照不符。");
                }
                token.ThrowIfCancellationRequested();
                RejectReparsePath(destination);
                Directory.Move(stage, destination);
                return model;
            }
            finally
            {
                if(Directory.Exists(stage))
                {
                    RejectReparsePath(stage);

                    foreach(string file in new[] { Path.Combine(stage, "model.onnx"), Path.Combine(stage, "manifest.xml") })
                    {
                        RejectReparsePath(file);

                        if(File.Exists(file))
                        {
                            File.Delete(file);
                        }
                    }
                    Directory.Delete(stage, false);
                }
            }
        }

        private static byte[] EncodeEnvelope(AiModelVersion model) => Encode(new XElement("AiModelEnvelope", new XAttribute("sha256", model.ManifestSha256), Payload(model)));

        private static void RejectReparsePath(string path)
        {
            string? current = Path.GetFullPath(path);

            while(current is not null)
            {
                try
                {
                    if((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidDataException("AI 資源路徑禁止 reparse point：" + current);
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

        internal static byte[] ReadModel(string path)
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            if(stream.Length is <= 0 or > MaxModelBytes)
            {
                throw new InvalidDataException("ONNX 模型大小必須介於 1 byte 與 512 MiB。");
            }
            byte[] bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            return bytes;
        }

        private AiModelVersion ReadSnapshot(string directory, Guid id, int version, out byte[] bytes)
        {
            RejectReparsePath(directory);

            if(!Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(new[] { "manifest.xml", "model.onnx" }, StringComparer.Ordinal))
            {
                throw new InvalidDataException("AI 模型版本含未知或缺少必要資源。");
            }
            string manifestPath = Path.Combine(directory, "manifest.xml");
            string modelPath    = Path.Combine(directory, "model.onnx");
            RejectReparsePath(manifestPath);
            RejectReparsePath(modelPath);
            using FileStream stream = new(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            AiModelVersion   model  = ReadManifest(stream, id, version);
            bytes = ReadModel(modelPath);

            if(Hash(bytes) != model.Sha256)
            {
                throw new InvalidDataException("ONNX 模型 SHA-256 驗證失敗。");
            }
            return model;
        }

        private static AiModelVersion ReadManifest(Stream stream, Guid id, int version)
        {
            if(stream.Length is <= 0 or > MaxManifestBytes)
            {
                throw new InvalidDataException("AI manifest 大小無效。");
            }
            using XmlReader reader   = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxManifestBytes });
            XElement        envelope = XElement.Load(reader, LoadOptions.PreserveWhitespace);

            if(envelope.Name != "AiModelEnvelope" || envelope.Attributes().Count() != 1 || envelope.Elements().Count() != 1 || envelope.Element("Payload") is not { } payload || (string?)envelope.Attribute("sha256") is not { } hash || Hash(Encode(payload)) != hash)
            {
                throw new InvalidDataException("AI manifest XML 或 SHA-256 驗證失敗。");
            }
            AiModelVersion model = Parse(payload, hash);
            Validate(model);

            if(model.Id != id || model.Version != version || Hash(Encode(Payload(model))) != hash)
            {
                throw new InvalidDataException("AI manifest 版本或標準化內容不符。");
            }
            return model;
        }

        private string VersionDirectory(Guid id, int version)
        {
            if(id == Guid.Empty || version <= 0)
            {
                throw new ArgumentException("AI 模型識別碼或版本無效。");
            }
            return Path.Combine(_root, id.ToString("N"), version.ToString("D8", CultureInfo.InvariantCulture));
        }

        private static IEnumerable<int> Versions(string directory)
        {
            foreach(string path in Directory.EnumerateDirectories(directory))
            {
                string name = Path.GetFileName(path);

                if(name.StartsWith(".pending-", StringComparison.Ordinal) && Guid.TryParseExact(name[9..], "N", out Guid _))
                {
                    continue;
                }

                if(!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version <= 0 || version.ToString("D8", CultureInfo.InvariantCulture) != name)
                {
                    throw new InvalidDataException("AI 模型版本目錄名稱無效。");
                }
                yield return version;
            }
        }

        private static void WriteNew(string path, byte[] bytes)
        {
            using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        private static void Validate(AiModelVersion model)
        {
            model.Settings.Validate();

            if(model.Id == Guid.Empty || model.Version <= 0 || model.CreatedUtc.Offset != TimeSpan.Zero || string.IsNullOrWhiteSpace(model.Name) || model.Name.Length > 200 || model.Name.Any(char.IsControl) || string.IsNullOrWhiteSpace(model.Actor) || model.Actor.Length > 128 || model.Actor.Any(char.IsControl) || string.IsNullOrWhiteSpace(model.License) || model.License.Length > 2048 || model.License.Any(c => char.IsControl(c) && c is not ('\n' or '\t')) || model.Sha256.Length != 64 || !model.Sha256.All(char.IsAsciiHexDigitUpper))
            {
                throw new InvalidDataException("AI 模型名稱、版本、授權或來源資料無效。");
            }
        }

        private static byte[] Encode(XElement value) => Utf8.GetBytes(value.ToString(SaveOptions.DisableFormatting));
        private static string Hash(byte[]     bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        private static XElement Payload(AiModelVersion model) => new("Payload", new XAttribute("format", 1), new XElement("Id", model.Id.ToString("N")), new XElement("Version", model.Version), new XElement("Name", model.Name), new XElement("Actor", model.Actor), new XElement("CreatedUtc", model.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)), new XElement("License", model.License), new XElement("ModelSha256", model.Sha256), new XElement("InputName", model.Settings.InputName), new XElement("OutputName", model.Settings.OutputName), new XElement("Width", model.Settings.Width), new XElement("Height", model.Settings.Height), new XElement("Channels", model.Settings.Channels), new XElement("Scale", model.Settings.Scale.ToString("R", CultureInfo.InvariantCulture)), new XElement("Offset", model.Settings.Offset.ToString("R", CultureInfo.InvariantCulture)), new XElement("OutputKind", model.Settings.OutputKind.ToString()), model.Settings.TaskKind == AiTaskKind.Classification ? null : new XElement("TaskKind", model.Settings.TaskKind.ToString()), new XElement("Labels", model.Settings.Labels.Select(l => new XElement("Label", l))));

        private static AiModelVersion Parse(XElement payload, string hash)
        {
            string Get(string   name) => (string?)payload.Element(name) ?? throw new InvalidDataException("缺少 AI manifest 欄位：" + name);
            int    Int(string   name) => int.Parse(Get(name), NumberStyles.None, CultureInfo.InvariantCulture);
            float  Float(string name) => float.Parse(Get(name), NumberStyles.Float, CultureInfo.InvariantCulture);

            if((int?)payload.Attribute("format") != 1)
            {
                throw new InvalidDataException("未知 AI manifest 格式。");
            }
            XElement        labels   = payload.Element("Labels") ?? throw new InvalidDataException("缺少分類標籤。");
            AiModelSettings settings = new(Get("InputName"), Get("OutputName"), Int("Width"), Int("Height"), Int("Channels"), Float("Scale"), Float("Offset"), Enum.Parse<AiOutputKind>(Get("OutputKind"), ignoreCase: false), string.Join("\n", labels.Elements("Label").Select(l => l.Value))) { TaskKind = payload.Element("TaskKind") is { } task ? Enum.Parse<AiTaskKind>(task.Value, ignoreCase: false) : AiTaskKind.Classification };
            return new AiModelVersion(Guid.ParseExact(Get("Id"), "N"), Int("Version"), Get("Name"), Get("Actor"), DateTimeOffset.ParseExact(Get("CreatedUtc"), "O", CultureInfo.InvariantCulture), Get("License"), Get("ModelSha256"), hash, settings);
        }
    }
}
