using System.Globalization;
using System.IO.Ports;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>設定不代表連線；沒有自動開啟實體串口的旗標。</summary>
    internal sealed record SerialSettings(string PortName, int BaudRate, Parity Parity, int DataBits, StopBits StopBits, Handshake Handshake, int FrameTimeoutMilliseconds, int WriteTimeoutMilliseconds, int InspectionTimeoutMilliseconds, string SourceDirectory)
    {
        internal void Validate()
        {
            if(PortName is null || !PortName.StartsWith("COM", StringComparison.Ordinal) || !int.TryParse(PortName.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number is < 1 or > 4096 || PortName != $"COM{number}" || BaudRate is < 300 or > 4000000 || !Enum.IsDefined(Parity) || DataBits is < 7 or > 8 || StopBits is not (StopBits.One or StopBits.Two) || !Enum.IsDefined(Handshake) || FrameTimeoutMilliseconds is < 100 or > 60000 || WriteTimeoutMilliseconds is < 100 or > 60000 || InspectionTimeoutMilliseconds is < 100 or > 3600000 || string.IsNullOrWhiteSpace(SourceDirectory) || SourceDirectory.Length > 1024 || !Path.IsPathFullyQualified(SourceDirectory))
            {
                throw new ArgumentException("Serial 參數、逾時或離線影像來源目錄無效。");
            }
            _ = SerialPaths.LocalPath(SourceDirectory);
        }
    }

    internal sealed class SerialSettingsStore
    {
        private readonly string _directory;
        private readonly string _path;

        internal SerialSettingsStore(string dataRoot)
        {
            _directory = Path.Combine(SerialPaths.LocalPath(dataRoot), "Communication", "Serial");
            _path      = Path.Combine(_directory,                      "Settings.xml");
        }

        internal SerialSettings? Load()
        {
            SerialPaths.CheckExistingChain(_path);

            try
            {
                var root = MesXml.ReadFile(_path, 65536);
                MesXml.RequireAttributes(root, "format");

                if(root.Name != "SerialSettings" || (string?)root.Attribute("format") != "1")
                {
                    throw new InvalidDataException("Serial XML 版本無效。");
                }
                var fields = MesXml.RequireFields(root, "PortName", "BaudRate", "Parity", "DataBits", "StopBits", "Handshake", "FrameTimeoutMilliseconds", "WriteTimeoutMilliseconds", "InspectionTimeoutMilliseconds", "SourceDirectory", "Sha256");
                string T(int        i)                            => MesXml.Text(fields[i]);
                TEnum  E<TEnum>(int i) where TEnum : struct, Enum => Enum.TryParse<TEnum>(T(i), false, out var value) && Enum.IsDefined(value) && value.ToString() == T(i) ? value : throw new InvalidDataException("Serial XML enum 無效。");
                var value = new SerialSettings(T(0), XmlConvert.ToInt32(T(1)), E<Parity>(2), XmlConvert.ToInt32(T(3)), E<StopBits>(4), E<Handshake>(5), XmlConvert.ToInt32(T(6)), XmlConvert.ToInt32(T(7)), XmlConvert.ToInt32(T(8)), T(9));
                value.Validate();

                // RequireFields 已驗證結構；以欄位的正規化文字與 hash 比對，
                // 不依賴 LINQ to XML 內部 text node 表示（格式化寫入／讀回）。
                if(!fields.Select(MesXml.Text).SequenceEqual(Encode(value).Elements().Select(MesXml.Text), StringComparer.Ordinal))
                {
                    throw new InvalidDataException("Serial XML 欄位或 SHA-256 不符。");
                }
                return value;
            }
            catch(FileNotFoundException)
            {
                return null;
            }
            catch(DirectoryNotFoundException)
            {
                return null;
            }
        }

        internal void Save(SerialSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            settings.Validate();
            SerialPaths.EnsureDirectory(_directory);
            string lockPath = Path.Combine(_directory, "Settings.lock");
            SerialPaths.CheckExistingChain(lockPath);
            using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            SerialPaths.CheckExistingChain(_path);
            bool replace = File.Exists(_path);

            // 不覆蓋未經驗證的設定檔。
            if(replace)
            {
                _ = Load();
            }
            MesXml.WriteAtomic(_path, Encode(settings), replace);

            if(Load() != settings)
            {
                throw new InvalidDataException("Serial 設定回讀不一致。");
            }
        }

        private static XElement Encode(SerialSettings s)
        {
            var root = new XElement("SerialSettings", new XAttribute("format", 1), new XElement("PortName", s.PortName), new XElement("BaudRate", s.BaudRate), new XElement("Parity", s.Parity), new XElement("DataBits", s.DataBits), new XElement("StopBits", s.StopBits), new XElement("Handshake", s.Handshake), new XElement("FrameTimeoutMilliseconds", s.FrameTimeoutMilliseconds), new XElement("WriteTimeoutMilliseconds", s.WriteTimeoutMilliseconds), new XElement("InspectionTimeoutMilliseconds", s.InspectionTimeoutMilliseconds), new XElement("SourceDirectory", s.SourceDirectory));
            root.Add(new XElement("Sha256",           ResultFileCodec.Hash(MesXml.Encode(root))));
            return root;
        }
    }

    internal static class SerialPaths
    {
        internal static string LocalPath(string path)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full)!;

            if(root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType == DriveType.Network)
            {
                throw new InvalidDataException("Serial 僅支援本機離線影像及日誌路徑。");
            }
            return full;
        }

        internal static void CheckExistingChain(string path)
        {
            string? current = LocalPath(path);

            while(current is not null)
            {
                try
                {
                    if((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                    {
                        throw new InvalidDataException("Serial 路徑不可含 reparse point 或裝置。");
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

        internal static void EnsureDirectory(string path)
        {
            CheckExistingChain(path);
            Directory.CreateDirectory(path);
            CheckExistingChain(path);
        }

        internal static string ResolveSource(string directory, string filename)
        {
            if(string.IsNullOrWhiteSpace(filename) || filename.Length > 255 || filename is "." or ".." || filename.EndsWith('.') || filename.EndsWith(' ') || filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || filename != Path.GetFileName(filename) || Path.GetExtension(filename).ToLowerInvariant() is not (".png" or ".bmp" or ".jpg" or ".jpeg" or ".pgm" or ".ppm" or ".tif" or ".tiff"))
            {
                throw new InvalidDataException("InvalidSourceFilename");
            }
            string stem = filename.Split('.')[0].TrimEnd().ToUpperInvariant();

            if(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3])))
            {
                throw new InvalidDataException("InvalidSourceFilename");
            }
            string path = Path.Combine(directory, filename);
            CheckExistingChain(path);

            if((File.GetAttributes(path) & FileAttributes.Directory) != 0)
            {
                throw new InvalidDataException("InvalidSourceFile");
            }
            return path;
        }
    }
}
