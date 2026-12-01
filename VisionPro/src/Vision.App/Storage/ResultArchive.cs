using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>備份以 ZIP 及逐檔 SHA-256 清單驗證；還原只發布通過完整性檢查的獨立目錄。</summary>
    internal static class ResultArchive
    {
        private const string ManifestName = "BackupManifest.xml";

        internal static void Create(string root, string destination)
        {
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                using(var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    using(var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        var manifest = new XElement("Backup", new XAttribute("format", 1));

                        foreach(string path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                        {
                            string name = Path.GetRelativePath(root, path).Replace('\\', '/');

                            if(name == "Storage.lock")
                            {
                                continue;
                            }
                            var       entry  = zip.CreateEntry(name, CompressionLevel.Optimal);
                            using var source = File.OpenRead(path);

                            using(var output = entry.Open())
                                source.CopyTo(output);
                            source.Position = 0;
                            manifest.Add(new XElement("File", new XAttribute("path", name), new XAttribute("sha256", Convert.ToHexString(SHA256.HashData(source)))));
                        }
                        using var manifestStream = zip.CreateEntry(ManifestName).Open();
                        using var writer         = XmlWriter.Create(manifestStream, new XmlWriterSettings { Encoding = ResultFileCodec.Utf8 });
                        manifest.Save(writer);
                    }
                    stream.Flush(true);
                }

                // 不只依賴 ZIP CRC：重新讀取每個項目並核對 SHA-256。
                using(var zip = ZipFile.OpenRead(temporary))
                    Verify(zip, destination: null);
                File.Move(temporary, destination, overwrite: false);
            }
            finally
            {
                if(File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        internal static void Restore(string archive, string destination)
        {
            if(!string.Equals(Path.GetExtension(archive), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("備份副檔名必須為 ZIP。");
            }
            string parent = Path.GetDirectoryName(destination) ?? throw new ArgumentException("還原目的地無效。");
            Directory.CreateDirectory(parent);
            string stage = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            Directory.CreateDirectory(stage);

            try
            {
                using(var zip = ZipFile.OpenRead(archive))
                    Verify(zip, stage);
                Directory.CreateDirectory(Path.Combine(stage, "_index"));
                Directory.CreateDirectory(Path.Combine(stage, "_pending"));
                Directory.CreateDirectory(Path.Combine(stage, "_recovery"));
                var restored = new ResultRepository(stage);
                restored.CheckHealth();
                Directory.Move(stage, destination);
            }
            finally
            {
                if(Directory.Exists(stage))
                {
                    Directory.Delete(stage, recursive: true);
                }
            }
        }

        private static void Verify(ZipArchive zip, string? destination)
        {
            var entries = zip.Entries.ToDictionary(entry => entry.FullName, StringComparer.OrdinalIgnoreCase);

            if(!entries.Remove(ManifestName, out var manifestEntry))
            {
                throw new InvalidDataException("備份缺少 SHA-256 清單。");
            }
            XElement manifest;

            using(var stream = manifestEntry.Open())
                using(var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 512L * 1024 * 1024 }))
                    manifest = XElement.Load(reader);

            if(manifest.Name != "Backup" || (string?)manifest.Attribute("format") != "1")
            {
                throw new InvalidDataException("備份格式無效。");
            }

            foreach(var file in manifest.Elements("File"))
            {
                string   name  = (string?)file.Attribute("path")   ?? throw new InvalidDataException("備份清單缺少路徑。");
                string   hash  = (string?)file.Attribute("sha256") ?? throw new InvalidDataException("備份清單缺少 SHA-256。");
                string[] parts = name.Split('/');

                if(parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.Contains('\\') || p.EndsWith('.') || p.EndsWith(' ')) || string.Equals(name, "Storage.lock", StringComparison.OrdinalIgnoreCase) || !entries.Remove(name, out var entry) || entry.FullName != name)
                {
                    throw new InvalidDataException("備份路徑不安全、重複或不存在。");
                }
                using var input = entry.Open();

                if(destination is null)
                {
                    if(Convert.ToHexString(SHA256.HashData(input)) != hash)
                    {
                        throw new InvalidDataException($"備份 SHA-256 不符：{name}");
                    }
                }
                else
                {
                    string path = Path.Combine(destination, Path.Combine(parts));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                    using(var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        input.CopyTo(output);
                        output.Flush(true);
                    }

                    if(ResultFileCodec.HashFile(path) != hash)
                    {
                        throw new InvalidDataException($"備份 SHA-256 不符：{name}");
                    }
                }
            }

            if(entries.Count != 0)
            {
                throw new InvalidDataException("備份含有未列入清單的檔案。");
            }
        }
    }
}
