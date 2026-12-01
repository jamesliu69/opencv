using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>Explicitly local HTTP integration profile. No automatic external network access.</summary>
    internal sealed record MesSettings(string StationId, string Endpoint, int TimeoutMilliseconds, int MaxAttempts, int RetryDelayMilliseconds)
    {
        internal bool            AutoEnqueueEnabled { get; init; }
        internal DateTimeOffset? AutoEnqueueFromUtc { get; init; }

        internal Uri Address
        {
            get
            {
                if(!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp || uri.Host != "127.0.0.1" || uri.Port is < 1 or > 65535 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0 || uri.AbsolutePath == "/" || !string.Equals(Endpoint, uri.AbsoluteUri, StringComparison.Ordinal))
                {
                    throw new ArgumentException("MES 僅支援明確指定的本機 HTTP 127.0.0.1 URI（含結果接收路徑）。");
                }
                return uri;
            }
        }

        internal void Validate()
        {
            if(string.IsNullOrWhiteSpace(StationId) || StationId.Length > 64 || StationId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) || TimeoutMilliseconds is < 100 or > 60000 || MaxAttempts is < 1 or > 5 || RetryDelayMilliseconds is < 0 or > 30000)
            {
                throw new ArgumentException("MES 站別、逾時或重試設定無效。");
            }

            if(AutoEnqueueFromUtc is { } start && (start.Offset != TimeSpan.Zero || start == default(DateTimeOffset)))
            {
                throw new ArgumentException("MES 啟用起點必須為有效 UTC 時間。");
            }

            if(!AutoEnqueueEnabled && AutoEnqueueFromUtc.HasValue)
            {
                throw new ArgumentException("關閉自動入列時不可指定目前啟用起點。");
            }
            _ = Address;
        }
    }

    /// <summary>Historical opt-in windows remain immutable after closing, so a crash gap is recoverable even after disabling.</summary>
    internal sealed record MesActivation(string StationId, string Endpoint, DateTimeOffset FromUtc, DateTimeOffset? ToUtc)
    {
        internal bool Contains(DateTimeOffset time) => time >= FromUtc && (ToUtc is null || time < ToUtc.Value);

        internal MesSettings Destination(MesSettings current) => new(StationId, Endpoint, current.TimeoutMilliseconds, current.MaxAttempts, current.RetryDelayMilliseconds);
    }

    internal sealed record MesSettingsState(MesSettings Settings, MesActivation[] Activations);

    internal sealed class MesSettingsStore
    {
        private readonly string _directory;
        private readonly string _path;

        internal MesSettingsStore(string dataRoot)
        {
            _directory = Path.Combine(Path.GetFullPath(dataRoot), "Communication", "MES");
            _path      = Path.Combine(_directory,                 "Settings.xml");
        }

        // All setting changes and queue admissions share this lock across processes.
        // Network operations use only the per-entry lock and never hold this lease.
        internal FileStream AcquireLease(CancellationToken token = default(CancellationToken))
        {
            Directory.CreateDirectory(_directory);
            string    path    = Path.Combine(_directory, "Production.lock");
            Stopwatch started = Stopwatch.StartNew();

            while(true)
            {
                token.ThrowIfCancellationRequested();

                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch(IOException error) when((error.HResult & 0xffff) is 32 or 33 && started.Elapsed < TimeSpan.FromSeconds(10))
                {
                    Thread.Sleep(20);
                }
            }
        }

        internal MesSettings? Load() => ReadState()?.Settings;

        internal MesSettingsState? ReadState()
        {
            try
            {
                XElement root = MesXml.ReadFile(_path, 1024 * 1024);
                MesXml.RequireAttributes(root, "version");
                XElement[] fields = MesXml.RequireFields(root, "StationId", "Endpoint", "TimeoutMilliseconds", "MaxAttempts", "RetryDelayMilliseconds", "AutoEnqueueEnabled", "AutoEnqueueFromUtc", "Activations");

                if(root.Name != "MesSettings" || (string?)root.Attribute("version") != "2")
                {
                    throw new InvalidDataException("MES 設定版本無效。");
                }
                string enabledText = MesXml.Text(fields[5]);

                if(enabledText is not ("true" or "false"))
                {
                    throw new InvalidDataException("MES opt-in 無效。");
                }
                MesSettings result = new(MesXml.Text(fields[0]), MesXml.Text(fields[1]), XmlConvert.ToInt32(MesXml.Text(fields[2])), XmlConvert.ToInt32(MesXml.Text(fields[3])), XmlConvert.ToInt32(MesXml.Text(fields[4]))) { AutoEnqueueEnabled = enabledText == "true", AutoEnqueueFromUtc = OptionalUtc(MesXml.Text(fields[6])) };
                result.Validate();
                MesXml.RequireAttributes(fields[7]);

                if(fields[7].Nodes().Any(n => n is not XElement && (n.GetType() != typeof(XText) || !string.IsNullOrWhiteSpace(((XText)n).Value))))
                {
                    throw new InvalidDataException("MES 啟用區間格式無效。");
                }
                List<MesActivation> windows = new();

                foreach(XElement node in fields[7].Elements())
                {
                    MesXml.RequireAttributes(node, "stationId", "endpoint", "fromUtc", "toUtc");

                    if(node.Name != "Activation" || node.Nodes().Any())
                    {
                        throw new InvalidDataException("MES 啟用區間格式無效。");
                    }
                    string station = (string)node.Attribute("stationId")!, endpoint = (string)node.Attribute("endpoint")!;
                    new MesSettings(station, endpoint, 100, 1, 0).Validate();
                    MesActivation window = new(station, endpoint, ParseUtc((string)node.Attribute("fromUtc")!), OptionalUtc((string)node.Attribute("toUtc")!));

                    if(window.ToUtc <= window.FromUtc || (windows.Count > 0 && (windows[^1].ToUtc is null || windows[^1].ToUtc > window.FromUtc)))
                    {
                        throw new InvalidDataException("MES 啟用區間重疊或順序錯誤。");
                    }
                    windows.Add(window);
                }
                MesActivation? active = windows.LastOrDefault(w => w.ToUtc is null);

                if(result.AutoEnqueueEnabled != active is not null || (active is not null && (result.AutoEnqueueFromUtc != active.FromUtc || result.StationId != active.StationId || result.Endpoint != active.Endpoint)) || (active is null && result.AutoEnqueueFromUtc.HasValue))
                {
                    throw new InvalidDataException("MES 啟用狀態與區間不符。");
                }
                return new MesSettingsState(result, windows.ToArray());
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

        internal MesSettings Save(MesSettings settings)
        {
            using FileStream lease = AcquireLease();
            return SaveLocked(settings, ReadState());
        }

        // Caller owns the production lease. Destination changes with activation history must go
        // through MesProductionOutbox.SaveSettings so committed gaps are recovered first.
        internal MesSettings SaveLocked(MesSettings requested, MesSettingsState? previous, bool recovered = false)
        {
            requested = requested with { AutoEnqueueFromUtc = null };
            requested.Validate();
            MesSettings?        old                = previous?.Settings;
            List<MesActivation> windows            = previous?.Activations.ToList() ?? [];
            bool                destinationChanged = old is not null && (old.StationId != requested.StationId || old.Endpoint != requested.Endpoint);

            if(destinationChanged)
            {
                if(old!.AutoEnqueueEnabled)
                {
                    throw new InvalidOperationException("變更 MES 站別或端點前，請先關閉自動入列。");
                }

                if(windows.Count != 0 && !recovered)
                {
                    throw new InvalidOperationException("變更 MES 端點前必須透過量產 Outbox 完成缺口復原。");
                }
            }

            if(old is null || destinationChanged)
            {
                MesAdapter.RequirePendingDestination(Path.Combine(_directory, "Outbox"), requested);
            }
            DateTimeOffset now = DateTimeOffset.UtcNow;

            if(old?.AutoEnqueueEnabled == true)
            {
                if(!requested.AutoEnqueueEnabled)
                {
                    if(now <= windows[^1].FromUtc)
                    {
                        throw new InvalidOperationException("系統 UTC 時間未前進。");
                    }
                    windows[^1] = windows[^1] with { ToUtc = now };
                }
            }
            else if(requested.AutoEnqueueEnabled)
            {
                if(windows.Count > 0 && windows[^1].ToUtc > now)
                {
                    throw new InvalidOperationException("系統 UTC 時間早於最後停用時間。");
                }
                windows.Add(new MesActivation(requested.StationId, requested.Endpoint, now, null));
            }

            // The start is generated here, never accepted from an editable caller field.
            MesSettings result = requested with { AutoEnqueueFromUtc = requested.AutoEnqueueEnabled ? windows[^1].FromUtc : null };
            XElement    root   = new("MesSettings", new XAttribute("version", 2), new XElement("StationId", result.StationId), new XElement("Endpoint", result.Endpoint), new XElement("TimeoutMilliseconds", result.TimeoutMilliseconds), new XElement("MaxAttempts", result.MaxAttempts), new XElement("RetryDelayMilliseconds", result.RetryDelayMilliseconds), new XElement("AutoEnqueueEnabled", result.AutoEnqueueEnabled), new XElement("AutoEnqueueFromUtc", Utc(result.AutoEnqueueFromUtc)), new XElement("Activations", windows.Select(w => new XElement("Activation", new XAttribute("stationId", w.StationId), new XAttribute("endpoint", w.Endpoint), new XAttribute("fromUtc", Utc(w.FromUtc)), new XAttribute("toUtc", Utc(w.ToUtc))))));

            if(MesXml.Encode(root).Length > 512 * 1024)
            {
                throw new InvalidOperationException("MES 啟用歷史已達設定容量上限；請保留歷史並安排維護。");
            }
            MesXml.WriteAtomic(_path, root, replace: previous is not null);
            return result;
        }

        private static DateTimeOffset ParseUtc(string value)
        {
            DateTimeOffset parsed = DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture);

            if(parsed.Offset != TimeSpan.Zero || parsed == default(DateTimeOffset))
            {
                throw new InvalidDataException("MES 啟用時間必須為 UTC。");
            }
            return parsed;
        }

        private static DateTimeOffset? OptionalUtc(string  value) => value.Length == 0 ? null : ParseUtc(value);
        private static string          Utc(DateTimeOffset? value) => value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "";
    }

    internal static class MesXml
    {
        internal static XElement ReadFile(string path, int maxBytes)
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

            if(stream.Length is <= 0 || stream.Length > maxBytes)
            {
                throw new InvalidDataException("MES XML 大小無效。");
            }
            byte[] bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            return Parse(bytes, maxBytes);
        }

        internal static XElement Parse(byte[] bytes, int maxBytes)
        {
            if(bytes.Length is <= 0 || bytes.Length > maxBytes)
            {
                throw new InvalidDataException("MES XML 大小無效。");
            }
            using MemoryStream stream   = new(bytes, writable: false);
            using XmlReader    reader   = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = maxBytes });
            XDocument          document = XDocument.Load(reader);
            return document.Root ?? throw new InvalidDataException("缺少 MES XML 根節點。");
        }

        internal static void RequireAttributes(XElement element, params string[] names)
        {
            if(element.Attributes().Count() != names.Length || names.Any(n => element.Attribute(n) is null))
            {
                throw new InvalidDataException("MES XML 屬性無效。");
            }
        }

        internal static XElement[] RequireFields(XElement element, params string[] names)
        {
            XElement[] fields = element.Elements().ToArray();

            if(fields.Length != names.Length || fields.Where((field, index) => field.Name != names[index]).Any() || element.Nodes().Any(n => n is not XElement && (n.GetType() != typeof(XText) || !string.IsNullOrWhiteSpace(((XText)n).Value))))
            {
                throw new InvalidDataException("MES XML 欄位缺失、重複或順序不符。");
            }
            return fields;
        }

        internal static string Text(XElement element)
        {
            if(element.HasAttributes || element.HasElements || element.Nodes().Any(n => n.GetType() != typeof(XText)))
            {
                throw new InvalidDataException("MES XML 文字欄位無效。");
            }
            return element.Value;
        }

        internal static byte[] Encode(XElement root)
        {
            using MemoryStream output = new();

            using(XmlWriter writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = ResultFileCodec.Utf8, OmitXmlDeclaration = true, Indent = false, NewLineHandling = NewLineHandling.Entitize }))
            {
                root.WriteTo(writer);
            }
            return output.ToArray();
        }

        internal static void WriteAtomic(string path, XElement root, bool replace)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                ResultFileCodec.WriteXml(temp, root);

                AtomicFileMutation.RetryFileMutation(() =>
                {
                    if(replace)
                    {
                        File.Replace(temp, path, null);
                    }
                    else
                    {
                        File.Move(temp, path, false);
                    }
                });
            }
            finally
            {
                if(File.Exists(temp))
                {
                    AtomicFileMutation.RetryFileMutation(() => File.Delete(temp));
                }
            }
        }

        internal static XElement SafeText(string name, string value)
        {
            try
            {
                XmlConvert.VerifyXmlChars(value);
                return new XElement(name, value);
            }
            catch(XmlException)
            {
                return new XElement(name, new XAttribute("encoding", "base64"), Convert.ToBase64String(ResultFileCodec.Utf8.GetBytes(value)));
            }
        }
    }
}
