using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>Lossless cold representation of one logical file. The original record manifest never changes.</summary>
    internal static class RetainedArtifact
    {
        internal const string Suffix      = ".retained.zip";
        internal const string StagePrefix = "ArtifactStage-";

        internal static bool IsArchivable(string name) => name is "Inspection.csv" or "Measurements.csv" || (name != null && ResultFileCodec.SafeSourceName(name));

        internal static string ArchivePath(string path) => path + Suffix;

        private static bool ExistsPlain(string path)
        {
            try
            {
                var attributes = File.GetAttributes(path);

                if((attributes & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) != 0)
                {
                    throw new InvalidDataException("封存資料不是普通檔案：" + path);
                }
                return true;
            }
            catch(FileNotFoundException)
            {
                return false;
            }
            catch(DirectoryNotFoundException)
            {
                return false;
            }
        }

        internal static bool HasArchive(string path) => ExistsPlain(ArchivePath(path));
        internal static bool Exists(string     path) => ExistsPlain(path) || HasArchive(path);

        private static XElement Manifest(string name, long length, string hash) => new("RetainedArtifact", new XAttribute("version", 1), new XAttribute("name", name), new XAttribute("bytes", length), new XAttribute("sha256", hash));

        private static (string Hash, bool CompleteTail) HashStream(Stream stream, long expectedLength)
        {
            using var hash   = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[]    buffer = new byte[128 * 1024];
            long      total  = 0;
            byte      last   = 0, penultimate = 0;

            for(int read; (read = stream.Read(buffer, 0, buffer.Length)) > 0;)
            {
                total = checked(total + read);

                if(total > expectedLength)
                {
                    throw new InvalidDataException("封存資料超出宣告長度。");
                }
                hash.AppendData(buffer, 0, read);
                penultimate = read >= 2 ? buffer[read - 2] : last;
                last        = buffer[read - 1];
            }

            if(total != expectedLength)
            {
                throw new InvalidDataException("封存資料長度不完整。");
            }
            return (Convert.ToHexString(hash.GetHashAndReset()), total == 0 || (total >= 2 && penultimate == 13 && last == 10));
        }

        internal static Snapshot Inspect(string path, string? expectedHash = null)
        {
            using var reader   = new Reader(path, expectedHash);
            var       snapshot = reader.Inspect();

            if(expectedHash is not null && snapshot.Sha256 != expectedHash)
            {
                throw new InvalidDataException("正式資料 SHA-256 不符：" + path);
            }
            return snapshot;
        }

        internal static byte[] ReadBytes(string path, string? expectedHash = null)
        {
            using var reader = new Reader(path, expectedHash);
            using var input  = reader.Open();
            using var output = new MemoryStream();
            input.CopyTo(output);
            byte[] bytes = output.ToArray();

            if(expectedHash is not null && ResultFileCodec.Hash(bytes) != expectedHash)
            {
                throw new InvalidDataException("正式資料 SHA-256 不符：" + path);
            }
            return bytes;
        }

        internal static void Archive(string path, string recoveryRoot, Snapshot expected, Action require, Action archiveVerified, Action<long> requireCapacity)
        {
            string directory = Path.GetDirectoryName(path)!;
            string name      = Path.GetFileName(path);

            if(!IsArchivable(name) || expected.State == State.Retained)
            {
                throw new InvalidOperationException("檔案不可再次封存。");
            }
            using var pin         = LogRetentionFiles.PinDirectory(directory);
            using var recoveryPin = LogRetentionFiles.PinDirectory(recoveryRoot);
            require();

            if(Inspect(path) != expected)
            {
                throw new InvalidOperationException("檔案或封存已變更，請重新預覽。");
            }
            string archive = ArchivePath(path);

            if(expected.State == State.Hot)
            {
                requireCapacity(checked(expected.Bytes + 65536));
                string stage = Path.Combine(recoveryRoot, StagePrefix + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stage);
                string zipPath = Path.Combine(stage, "Artifact.zip");

                // A crash or exception before publication leaves the hot source untouched and the
                // stage as evidence. Recovery quarantines it rather than deleting customer data.
                using(var output = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    using(var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        using(var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                            using(var payload = zip.CreateEntry("Payload", CompressionLevel.Optimal).Open())
                            {
                                if(input.Length != expected.Bytes)
                                {
                                    throw new InvalidDataException("原檔長度已改變。");
                                }
                                input.CopyTo(payload);
                            }
                        using var manifest = zip.CreateEntry("Manifest.xml").Open();
                        manifest.Write(RecipeXml.Serialize(Manifest(name, expected.Bytes, expected.Sha256)));
                    }
                    output.Flush(true);
                }

                // Validate before publication using the identical reader and expected logical name.
                string stagedLogical = Path.Combine(stage, name);
                File.Move(zipPath, ArchivePath(stagedLogical), overwrite: false);
                var staged = Inspect(stagedLogical, expected.Sha256);

                if(staged.State != State.Retained || staged.Bytes != expected.Bytes)
                {
                    throw new InvalidDataException("封存回讀驗證失敗。");
                }
                require();
                AtomicFileMutation.RetryFileMutation(() => File.Move(ArchivePath(stagedLogical), archive, overwrite: false));

                // Only this empty staging directory is removed; it contains no customer data.
                Directory.Delete(stage);
            }

            // Keep the verified ZIP open (no share-delete/write) until the identical hot file
            // is released through its own exclusive handle. An interrupted transaction leaves
            // two validated copies; only another explicitly confirmed operation can release it.
            using var retained = new Reader(path, expected.Sha256);

            if(retained.StorageState != State.RetainedWithHotCopy || retained.VerifiedLength != expected.Bytes)
            {
                throw new InvalidDataException("封存與原檔狀態不一致。");
            }

            if(expected.ArchiveSha256 is not null && retained.Inspect().ArchiveSha256 != expected.ArchiveSha256)
            {
                throw new InvalidDataException("既有封存已變更。");
            }
            using var original = new LogRetentionFiles.LockedFile(path);

            if(original.Identity.Sha256 != expected.Sha256 || original.Identity.Bytes != expected.Bytes)
            {
                throw new InvalidDataException("原檔已變更，禁止釋放。");
            }
            archiveVerified();
            require();
            original.DeleteConfirmed();
        }

        // Pruned is historical metadata only: no verified original bytes remain.
        internal enum State
        {
            Hot,
            Retained,
            RetainedWithHotCopy,
            Pruned,
        }

        internal sealed record Snapshot(State State, long Bytes, string Sha256, string? ArchiveSha256);

        internal sealed class Reader : IDisposable
        {
            private readonly FileStream?      _archive;
            private readonly bool             _hot;
            private readonly string           _path;
            private readonly ZipArchiveEntry? _payload;
            private readonly ZipArchive?      _zip;

            internal Reader(string path, string? expectedHash = null)
            {
                _path = path;
                _hot  = ExistsPlain(path);
                bool archived = HasArchive(path);

                if(!archived)
                {
                    if(!_hot)
                    {
                        throw new FileNotFoundException("缺少正式資料檔案", path);
                    }
                    return;
                }

                if(!IsArchivable(Path.GetFileName(path)))
                {
                    throw new InvalidDataException("不允許封存的檔案：" + path);
                }
                _archive = new FileStream(ArchivePath(path), FileMode.Open, FileAccess.Read, FileShare.Read);

                try
                {
                    _zip = new ZipArchive(_archive, ZipArchiveMode.Read, leaveOpen: true);

                    if(_zip.Entries.Count != 2 || _zip.Entries.Count(e => e.FullName == "Manifest.xml") != 1 || _zip.Entries.Count(e => e.FullName == "Payload") != 1)
                    {
                        throw new InvalidDataException("封存 ZIP 結構不符：" + path);
                    }
                    XElement xml;

                    using(var input = _zip.GetEntry("Manifest.xml")!.Open())
                        using(var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4096 }))
                            xml = XElement.Load(reader);

                    if(!long.TryParse((string?)xml.Attribute("bytes"), NumberStyles.None, CultureInfo.InvariantCulture, out long length) || length < 0 || (string?)xml.Attribute("sha256") is not string hash || hash.Length != 64 || !hash.All(Uri.IsHexDigit) || !XNode.DeepEquals(xml, Manifest(Path.GetFileName(path), length, hash)) || (expectedHash is not null && hash != expectedHash))
                    {
                        throw new InvalidDataException("封存清單或原始 SHA-256 不符：" + path);
                    }
                    _payload = _zip.GetEntry("Payload")!;

                    if(_payload.Length != length)
                    {
                        throw new InvalidDataException("封存長度不符：" + path);
                    }

                    using(var input = _payload.Open())
                    {
                        var actual = HashStream(input, length);

                        if(actual.Hash != hash)
                        {
                            throw new InvalidDataException("封存原始內容 SHA-256 不符：" + path);
                        }
                        ArchiveHasCompleteTail = actual.CompleteTail;
                    }

                    if(_hot)
                    {
                        using var input = File.OpenRead(path);

                        if(input.Length != length || Convert.ToHexString(SHA256.HashData(input)) != hash)
                        {
                            throw new InvalidDataException("封存與仍存在的原檔不一致：" + path);
                        }
                    }
                    VerifiedLength = length;
                    VerifiedHash   = hash;
                }
                catch
                {
                    _zip?.Dispose();
                    _archive.Dispose();
                    throw;
                }
            }

            internal State   StorageState           { get => _zip is null ? State.Hot : _hot ? State.RetainedWithHotCopy : State.Retained; }
            internal long?   VerifiedLength         { get; }
            internal string? VerifiedHash           { get; }
            internal bool    ArchiveHasCompleteTail { get; }

            public void Dispose()
            {
                _zip?.Dispose();
                _archive?.Dispose();
            }

            internal Stream Open() => _payload is null ? File.OpenRead(_path) : _payload.Open();

            internal Snapshot Inspect()
            {
                if(_archive is not null)
                {
                    _archive.Position = 0;
                    return new Snapshot(StorageState, VerifiedLength!.Value, VerifiedHash!, Convert.ToHexString(SHA256.HashData(_archive)));
                }
                using FileStream stream = File.OpenRead(_path);
                return new Snapshot(State.Hot, stream.Length, Convert.ToHexString(SHA256.HashData(stream)), null);
            }
        }
    }
}
