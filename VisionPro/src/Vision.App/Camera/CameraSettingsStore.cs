using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed class CameraSettingsStore
    {
        private readonly string _path;

        internal CameraSettingsStore(string dataRoot)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
            _path = Path.Combine(Path.GetFullPath(dataRoot), "Camera", "Settings.xml");
        }

        internal CameraSettings? Load()
        {
            try
            {
                using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32768 });
                var       root   = XElement.Load(reader);
                string[]  names  = ["CameraId", "Mode", "Source", "TimeoutMilliseconds"];
                var       fields = root.Elements().ToArray();

                if(root.Name != "CameraSettings" || (string?)root.Attribute("version") != "1" || root.Attributes().Count() != 1 || fields.Length != names.Length || fields.Where((field, i) => field.Name != names[i] || field.HasAttributes || field.HasElements).Any() || !Enum.TryParse<CameraMode>(fields[1].Value, false, out var mode) || mode.ToString() != fields[1].Value)
                {
                    throw new InvalidDataException("相機設定 XML 格式無效。");
                }
                var settings = new CameraSettings(fields[0].Value, mode, fields[2].Value, XmlConvert.ToInt32(fields[3].Value));
                settings.Validate();
                return settings;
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

        internal void Save(CameraSettings settings)
        {
            settings.Validate();
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                using(var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var root = new XElement("CameraSettings", new XAttribute("version", 1), new XElement("CameraId", settings.CameraId), new XElement("Mode", settings.Mode), new XElement("Source", settings.Source), new XElement("TimeoutMilliseconds", settings.TimeoutMilliseconds));
                    root.Save(stream);
                    stream.Flush(true);
                }

                if(File.Exists(_path))
                {
                    File.Replace(temporary, _path, null);
                }
                else
                {
                    File.Move(temporary, _path);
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
    }
}
