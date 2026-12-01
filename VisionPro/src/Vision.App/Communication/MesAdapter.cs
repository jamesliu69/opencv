using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    internal sealed record MesDelivery(Guid RequestId, string StationId, string Endpoint, string PayloadHash, bool Acknowledged, long Attempts, DateTimeOffset QueuedUtc, DateTimeOffset? LastAttemptUtc, DateTimeOffset? AckUtc, string LastError);

    /// <summary>
    ///     Durable at-least-once delivery. A result is confirmed only by matching explicit MES ACK.
    ///     An idempotent receiver must commit once per station/request ID and reject conflicting hashes.
    /// </summary>
    internal sealed class MesAdapter
    {
        private const    int              MaxPayloadBytes = 8  * 1024 * 1024;
        private const    int              MaxEntryBytes   = 16 * 1024 * 1024;
        private const    int              MaxAckBytes     = 4096;
        private readonly string           _directory;
        private readonly ResultRepository _results;
        private readonly MesSettingsStore _settingsStore;

        internal MesAdapter(string dataRoot, ResultRepository results)
        {
            _results = results ?? throw new ArgumentNullException(nameof(results));

            if(!string.Equals(_results.MesDataRoot, Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot)), StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("MES 必須使用相同資料根下的 Results 儲存庫。", nameof(results));
            }
            _directory     = Path.Combine(Path.GetFullPath(dataRoot), "Communication", "MES", "Outbox");
            _settingsStore = new MesSettingsStore(dataRoot);
            Directory.CreateDirectory(_directory);
        }

        private string EntryPath(Guid id) => Path.Combine(_directory, id.ToString("N") + ".xml");

        private FileStream Lock(Guid id) => new(Path.Combine(_directory, id.ToString("N") + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        internal static RetentionProtection AcquireRetentionProtection(string dataRoot, CancellationToken token = default(CancellationToken))
        {
            string directory = Path.Combine(dataRoot,  "Communication", "MES");
            string outbox    = Path.Combine(directory, "Outbox");
            string settings  = Path.Combine(directory, "Settings.xml");
            string leasePath = Path.Combine(directory, "Production.lock");
            CheckRetentionPath(directory, directory: true);
            CheckRetentionPath(leasePath, directory: false);
            MesSettingsStore store = new(dataRoot);
            FileStream       lease = store.AcquireLease(token);

            try
            {
                CheckRetentionPath(directory, directory: true);
                CheckRetentionPath(settings,  directory: false);
                CheckRetentionPath(outbox,    directory: true);
                MesSettingsState?             state       = store.ReadState();
                Dictionary<Guid, MesDelivery> deliveries  = new();
                HashSet<Guid>                 uncommitted = new();

                if(Directory.Exists(outbox))
                {
                    // No List(limit) here. Every durable entry and unfinished
                    // admission artifact is considered; unreadable data fails closed.
                    foreach(string path in Directory.EnumerateFileSystemEntries(outbox))
                    {
                        token.ThrowIfCancellationRequested();
                        string   name  = Path.GetFileName(path);
                        string[] parts = name.Split('.');

                        if(!Guid.TryParseExact(parts[0], "N", out Guid id) || id == Guid.Empty || parts[0] != id.ToString("N"))
                        {
                            throw new InvalidDataException("MES outbox 檔名無效，禁止清除。");
                        }

                        if(parts.Length == 2 && parts[1] == "xml")
                        {
                            CheckRetentionPath(path, directory: false);

                            if(!deliveries.TryAdd(id, ReadEntry(path, id).Delivery))
                            {
                                throw new InvalidDataException("MES outbox 重複 RequestId，禁止清除。");
                            }
                        }
                        else if((parts.Length == 2 && parts[1] == "lock") || (parts.Length == 4 && parts[1] == "xml" && parts[3] == "tmp" && Guid.TryParseExact(parts[2], "N", out Guid _)))
                        {
                            CheckRetentionPath(path, directory: false);
                            uncommitted.Add(id);
                        }
                        else
                        {
                            throw new InvalidDataException("MES outbox 含未知項目，禁止清除。");
                        }
                    }
                }
                else if(state is not null)
                {
                    throw new InvalidDataException("MES outbox 缺失，禁止清除。");
                }
                token.ThrowIfCancellationRequested();
                return new RetentionProtection(lease, state, deliveries, uncommitted);
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        private static void CheckRetentionPath(string path, bool directory)
        {
            string? current = Path.GetFullPath(path);

            while(current is not null)
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(current);

                    if((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || (attributes & FileAttributes.Directory) != 0 != directory)
                    {
                        throw new InvalidDataException("MES 保留檢查遇到不安全的檔案或目錄：" + current);
                    }
                }
                catch(FileNotFoundException)
                {
                }
                catch(DirectoryNotFoundException)
                {
                }
                current   = Path.GetDirectoryName(current);
                directory = true;
            }
        }

        internal MesDelivery EnqueueCommitted(Guid requestId, MesSettings settings, CancellationToken token = default(CancellationToken))
        {
            if(requestId == Guid.Empty)
            {
                throw new ArgumentException("Request ID 不可為空。", nameof(requestId));
            }
            settings.Validate();
            token.ThrowIfCancellationRequested();
            using FileStream production = _settingsStore.AcquireLease(token);
            MesSettings?     saved      = _settingsStore.Load();

            if(saved is not null && (saved.StationId != settings.StationId || saved.Endpoint != settings.Endpoint))
            {
                throw new InvalidOperationException("MES 站別或端點已變更；請重新讀取設定。");
            }
            Entry? existing = TryRead(requestId);

            // Already queued bytes are authoritative even if the original record was subsequently archived.
            if(existing is not null)
            {
                RequireDestination(existing.Delivery, settings);
                return existing.Delivery;
            }
            IReadOnlyList<InspectionRecord> records = _results.Query(new ResultRepository.Filter(RequestId: requestId), limit: 1, token: token);

            if(records.Count != 1 || records[0].RequestId != requestId)
            {
                throw new InvalidOperationException("找不到已提交的檢測結果，禁止產生 MES 訊息。");
            }
            return EnqueueKnownCommittedLocked(records[0], settings, token, out bool _);
        }

        // The caller holds the production lease and obtained record from committed repository Query.
        internal MesDelivery EnqueueKnownCommittedLocked(InspectionRecord record, MesSettings settings, CancellationToken token, out bool created)
        {
            settings.Validate();
            token.ThrowIfCancellationRequested();
            Guid   requestId = record.RequestId;
            Entry? existing  = TryRead(requestId);

            if(existing is not null)
            {
                if(!existing.Delivery.Acknowledged)
                {
                    RequireDestination(existing.Delivery, settings);
                }
                created = false;
                return existing.Delivery;
            }
            using FileStream lease   = Lock(requestId);
            byte[]           payload = EncodeResult(record, settings.StationId);
            token.ThrowIfCancellationRequested();
            MesDelivery item = new(requestId, settings.StationId, settings.Endpoint, Convert.ToHexString(SHA256.HashData(payload)), false, 0, DateTimeOffset.UtcNow, null, null, "");
            Save(new Entry(item, payload), replace: false);
            created = true;
            return item;
        }

        internal static void RequirePendingDestination(string directory, MesSettings settings)
        {
            if(!Directory.Exists(directory))
            {
                return;
            }

            foreach(string path in Directory.EnumerateFiles(directory, "*.xml"))
            {
                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out Guid id))
                {
                    throw new InvalidDataException("MES outbox 檔名無效。");
                }
                MesDelivery item = ReadEntry(path, id).Delivery;

                if(!item.Acknowledged)
                {
                    RequireDestination(item, settings);
                }
            }
        }

        internal IReadOnlyList<MesDelivery> List(int limit = 200, bool pendingOnly = false, CancellationToken token = default(CancellationToken))
        {
            if(limit is < 1 or > 1000)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }
            List<MesDelivery> items = new();

            foreach(string path in Directory.EnumerateFiles(_directory, "*.xml"))
            {
                token.ThrowIfCancellationRequested();

                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out Guid id))
                {
                    throw new InvalidDataException("MES outbox 檔名無效。");
                }

                // An atomic replace is protected from partial reads; no temporary file is ever a queue item.
                Entry entry = Read(id);

                if(!pendingOnly || !entry.Delivery.Acknowledged)
                {
                    items.Add(entry.Delivery);
                }

                if(items.Count == limit)
                {
                    break;
                }
            }
            return items.OrderBy(x => x.QueuedUtc).ThenBy(x => x.RequestId).ToArray();
        }

        internal MesDelivery? Get(Guid requestId)
        {
            if(requestId == Guid.Empty)
            {
                throw new ArgumentException("Request ID 不可為空。");
            }
            return TryRead(requestId)?.Delivery;
        }

        // Read the exact immutable payload associated with the selected result,
        // without constructing an adapter, creating folders or acquiring write locks.
        internal static MesDelivery? ReadOnlyEvidence(string dataRoot, InspectionRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);

            if(record.RequestId == Guid.Empty)
            {
                throw new ArgumentException("Request ID 不可為空。");
            }
            string path = Path.Combine(Path.GetFullPath(dataRoot), "Communication", "MES", "Outbox", record.RequestId.ToString("N") + ".xml");
            CheckRetentionPath(path, directory: false);
            Entry entry;

            try
            {
                entry = ReadEntry(path, record.RequestId);
            }
            catch(FileNotFoundException)
            {
                return null;
            }
            catch(DirectoryNotFoundException)
            {
                return null;
            }

            if(!EncodeResult(record, entry.Delivery.StationId).AsSpan().SequenceEqual(entry.Payload))
            {
                throw new InvalidDataException("MES outbox 與所選工件的實際 payload 不一致。");
            }
            return entry.Delivery;
        }

        internal async Task<MesDelivery> DispatchAsync(Guid requestId, MesSettings settings, CancellationToken token = default(CancellationToken), Func<CancellationToken, Task>? authorize = null)
        {
            if(requestId == Guid.Empty)
            {
                throw new ArgumentException("Request ID 不可為空。");
            }
            settings.Validate();
            token.ThrowIfCancellationRequested();
            using FileStream lease = Lock(requestId);
            Entry            entry = Read(requestId);
            RequireDestination(entry.Delivery, settings);

            if(entry.Delivery.Acknowledged)
            {
                return entry.Delivery;
            }
            using SocketsHttpHandler handler = new() { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
            using HttpClient         client  = new(handler) { Timeout    = Timeout.InfiniteTimeSpan };

            for(int attempt = 0; attempt < settings.MaxAttempts; attempt++)
            {
                token.ThrowIfCancellationRequested();

                if(authorize is not null)
                {
                    await authorize(token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                MesDelivery started = entry.Delivery with { Attempts = checked(entry.Delivery.Attempts + 1), LastAttemptUtc = DateTimeOffset.UtcNow, LastError = "尚未收到匹配 ACK" };
                entry = entry with { Delivery = started };
                Save(entry, replace: true); // Persist attempt before any network I/O.

                try
                {
                    await SendAsync(client, entry, settings, token).ConfigureAwait(false);
                }
                catch(OperationCanceledException) when(token.IsCancellationRequested)
                {
                    // A cancelled/ambiguous send stays pending, even if the receiver may have accepted it.
                    throw;
                }
                catch(Exception error) when(error is HttpRequestException or IOException or TimeoutException or XmlException or FormatException or InvalidDataException)
                {
                    MesDelivery failure = started with { LastError = LimitError(error.Message) };
                    entry = entry with { Delivery = failure };
                    Save(entry, replace: true);
                    AppLog.For("Communication", "MES", "DELIVERY_PENDING").ForContext("RequestId", requestId).Warning("MES attempt {Attempt} remains pending: {Error}", failure.Attempts, failure.LastError);

                    if(attempt + 1 < settings.MaxAttempts)
                    {
                        await Task.Delay(settings.RetryDelayMilliseconds, token).ConfigureAwait(false);
                    }
                    continue;
                }

                // A validated ACK is recorded before returning success. If this commit fails, retry the same immutable message.
                MesDelivery ack = started with { Acknowledged = true, AckUtc = DateTimeOffset.UtcNow, LastError = "" };
                Save(entry with { Delivery = ack }, replace: true);
                AppLog.For("Communication", "MES", "DELIVERY_ACK").ForContext("RequestId", requestId).Information("MES result acknowledgement persisted");
                return ack;
            }
            return entry.Delivery;
        }

        internal async Task<IReadOnlyList<MesDelivery>> DispatchPendingAsync(MesSettings settings, int limit = 20, CancellationToken token = default(CancellationToken), Func<CancellationToken, Task>? authorize = null)
        {
            settings.Validate();

            if(limit is < 1 or > 100)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }

            // Do not silently redirect a pending message. An incompatible destination must be restored explicitly.
            IReadOnlyList<MesDelivery> pending = List(limit, pendingOnly: true, token);

            foreach(MesDelivery item in pending)
            {
                RequireDestination(item, settings);
            }
            List<MesDelivery> results = new();

            foreach(MesDelivery item in pending)
            {
                results.Add(await DispatchAsync(item.RequestId, settings, token, authorize).ConfigureAwait(false));
            }
            return results;
        }

        private static string LimitError(string value)
        {
            string clean = new(value.Where(c => c is not '\r' and not '\n' && !char.IsControl(c)).Take(512).ToArray());
            return string.IsNullOrWhiteSpace(clean) ? "MES 通訊失敗" : clean;
        }

        private static void RequireDestination(MesDelivery item, MesSettings settings)
        {
            if(!string.Equals(item.StationId, settings.StationId, StringComparison.Ordinal) || !string.Equals(item.Endpoint, settings.Endpoint, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("此工件已綁定其他 MES 站別或端點；禁止改送。請恢復原設定。");
            }
        }

        private static byte[] EncodeResult(InspectionRecord record, string station)
        {
            ResultFileCodec.ValidateFrame(record);

            if(record.RecipeId == Guid.Empty || record.RecipeVersion <= 0 || !Enum.IsDefined(record.Status) || !double.IsFinite(record.ElapsedMs) || record.ElapsedMs < 0)
            {
                throw new InvalidDataException("MES 檢測紀錄欄位無效。");
            }

            // No local file path or raw image is sent; the exact source hash and frame identity remain traceable.
            XElement root  = new("MesInspectionResult", new XAttribute("version", 1), new XAttribute("stationId", station), new XAttribute("requestId", record.RequestId.ToString("N")), MesXml.SafeText("Serial", record.Serial), MesXml.SafeText("Lot", record.Lot), new XElement("Timestamp", record.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)), new XElement("RecipeId", record.RecipeId.ToString("N")), new XElement("RecipeVersion", record.RecipeVersion), new XElement("RecipeHash", record.RecipeHash), MesXml.SafeText("CameraId", record.CameraId!), new XElement("TriggerId", record.TriggerId!.Value.ToString("N")), new XElement("SourceHash", record.SourceHash), record.Frame is { } f ? new XElement("Frame", new XAttribute("id", f.FrameId.ToString("N")), new XAttribute("timestamp", f.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)), new XAttribute("pixelFormat", f.PixelFormat), new XAttribute("width", f.Width), new XAttribute("height", f.Height), new XAttribute("stride", f.Stride)) : null, new XElement("Result", record.Status), new XElement("ElapsedMs", record.ElapsedMs), MesXml.SafeText("Detail", record.Detail), new XElement("Tools", record.Tools.Select(t => new XElement("Tool", new XAttribute("id", t.ToolId.ToString("N")), MesXml.SafeText("Name", t.Name), new XElement("Result", t.Status), new XElement("ElapsedMs", t.ElapsedMs), new XElement("DefectCount", t.Findings.Length), new XElement("Measurements", (t.Measurements ?? []).Select(m => new XElement("Measurement", MesXml.SafeText("Name", m.Name), new XElement("Value", m.Value), MesXml.SafeText("Unit", m.Unit), m.Nominal.HasValue ? new XElement("Nominal", m.Nominal.Value) : null, m.LowerLimit.HasValue ? new XElement("LowerLimit", m.LowerLimit.Value) : null, m.UpperLimit.HasValue ? new XElement("UpperLimit", m.UpperLimit.Value) : null, m.Result.HasValue ? new XElement("Result", m.Result.Value) : null)))))));
            byte[]   bytes = MesXml.Encode(root);

            if(bytes.Length > MaxPayloadBytes)
            {
                throw new InvalidDataException("MES 訊息超過大小上限。");
            }
            return bytes;
        }

        private static async Task SendAsync(HttpClient client, Entry entry, MesSettings settings, CancellationToken token)
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(settings.TimeoutMilliseconds);
            using HttpRequestMessage request = new(HttpMethod.Post, settings.Address);
            string                   id      = entry.Delivery.RequestId.ToString("N");
            request.Headers.Add("Idempotency-Key",  entry.Delivery.StationId + "/" + id);
            request.Headers.Add("X-Payload-SHA256", entry.Delivery.PayloadHash);
            request.Content                     = new ByteArrayContent(entry.Payload);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };

            try
            {
                using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);

                if(!response.IsSuccessStatusCode)
                {
                    throw new IOException($"MES HTTP {(int)response.StatusCode}，尚未確認。");
                }

                if(response.Content.Headers.ContentType?.MediaType != "application/xml")
                {
                    throw new InvalidDataException("MES ACK Content-Type 無效。");
                }

                if(response.Content.Headers.ContentLength > MaxAckBytes)
                {
                    throw new InvalidDataException("MES ACK 過長。");
                }
                using Stream       stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                using MemoryStream bytes  = new();
                byte[]             buffer = new byte[1024];

                while(true)
                {
                    int read = await stream.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);

                    if(read == 0)
                    {
                        break;
                    }

                    if(bytes.Length + read > MaxAckBytes)
                    {
                        throw new InvalidDataException("MES ACK 過長。");
                    }
                    bytes.Write(buffer, 0, read);
                }
                XElement root = MesXml.Parse(bytes.ToArray(), MaxAckBytes);
                MesXml.RequireAttributes(root, "version", "requestId", "sha256", "status");

                if(root.Name != "MesAck" || root.Nodes().Any() || (string?)root.Attribute("version") != "1" || (string?)root.Attribute("requestId") != id || (string?)root.Attribute("sha256") != entry.Delivery.PayloadHash || (string?)root.Attribute("status") != "Accepted")
                {
                    throw new InvalidDataException("MES ACK 工件、雜湊、版本或確認狀態不符。");
                }
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested && deadline.IsCancellationRequested)
            {
                throw new TimeoutException("MES HTTP 回覆逾時；保留原訊息等待重送。");
            }
        }

        private Entry? TryRead(Guid id)
        {
            try
            {
                return Read(id);
            }
            catch(FileNotFoundException)
            {
                return null;
            }
        }

        private Entry Read(Guid id) => ReadEntry(EntryPath(id), id);

        private static Entry ReadEntry(string path, Guid id)
        {
            XElement envelope = MesXml.ReadFile(path, MaxEntryBytes);
            MesXml.RequireAttributes(envelope, "version", "sha256");

            if(envelope.Name != "MesOutboxEnvelope" || (string?)envelope.Attribute("version") != "1" || envelope.HasElements || envelope.Nodes().Any(n => n.GetType() != typeof(XText)))
            {
                throw new InvalidDataException("MES outbox 外層格式無效。");
            }
            byte[] state    = Convert.FromBase64String(envelope.Value);
            string expected = (string)envelope.Attribute("sha256")!;

            if(!string.Equals(expected, Convert.ToHexString(SHA256.HashData(state)), StringComparison.Ordinal))
            {
                throw new InvalidDataException("MES outbox 狀態完整性檢查失敗。");
            }
            XElement root = MesXml.Parse(state, MaxEntryBytes);
            MesXml.RequireAttributes(root, "version");
            XElement[] f = MesXml.RequireFields(root, "RequestId", "StationId", "Endpoint", "PayloadHash", "QueuedUtc", "Attempts", "LastAttemptUtc", "AckUtc", "LastError", "Payload");

            if(root.Name != "MesOutbox" || (string?)root.Attribute("version") != "1" || MesXml.Text(f[0]) != id.ToString("N"))
            {
                throw new InvalidDataException("MES outbox 識別不符。");
            }
            string station = MesXml.Text(f[1]), endpoint = MesXml.Text(f[2]), hash = MesXml.Text(f[3]);
            new MesSettings(station, endpoint, 100, 1, 0).Validate();
            byte[] payload = Convert.FromBase64String(MesXml.Text(f[9]));

            if(payload.Length == 0 || payload.Length > MaxPayloadBytes || !string.Equals(hash, Convert.ToHexString(SHA256.HashData(payload)), StringComparison.Ordinal))
            {
                throw new InvalidDataException("MES outbox 訊息雜湊不符。");
            }
            XElement payloadRoot = MesXml.Parse(payload, MaxPayloadBytes);
            MesXml.RequireAttributes(payloadRoot, "version", "stationId", "requestId");

            if(payloadRoot.Name != "MesInspectionResult" || (string?)payloadRoot.Attribute("version") != "1" || (string?)payloadRoot.Attribute("stationId") != station || (string?)payloadRoot.Attribute("requestId") != id.ToString("N"))
            {
                throw new InvalidDataException("MES outbox 內容識別不符。");
            }
            DateTimeOffset  queued   = ParseUtc(MesXml.Text(f[4]));
            long            attempts = XmlConvert.ToInt64(MesXml.Text(f[5]));
            DateTimeOffset? last     = OptionalUtc(MesXml.Text(f[6])), ack = OptionalUtc(MesXml.Text(f[7]));
            string          error    = MesXml.Text(f[8]);

            if(attempts < 0 || ((attempts == 0) != last is null) || (ack is not null && (last is null || error.Length != 0)) || error.Length > 512 || (attempts == 0 && error.Length != 0) || (attempts > 0 && ack is null && error.Length == 0))
            {
                throw new InvalidDataException("MES outbox 傳送狀態不一致。");
            }
            return new Entry(new MesDelivery(id, station, endpoint, hash, ack is not null, attempts, queued, last, ack, error), payload);
        }

        private static DateTimeOffset ParseUtc(string text)
        {
            DateTimeOffset utc = DateTimeOffset.ParseExact(text, "O", CultureInfo.InvariantCulture);

            if(utc.Offset != TimeSpan.Zero)
            {
                throw new InvalidDataException("MES 時間必須為 UTC。");
            }
            return utc;
        }

        private static DateTimeOffset? OptionalUtc(string  value) => value.Length == 0 ? null : ParseUtc(value);
        private static string          Utc(DateTimeOffset? value) => value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "";

        private void Save(Entry entry, bool replace)
        {
            MesDelivery d        = entry.Delivery;
            XElement    root     = new("MesOutbox", new XAttribute("version", 1), new XElement("RequestId", d.RequestId.ToString("N")), new XElement("StationId", d.StationId), new XElement("Endpoint", d.Endpoint), new XElement("PayloadHash", d.PayloadHash), new XElement("QueuedUtc", Utc(d.QueuedUtc)), new XElement("Attempts", d.Attempts), new XElement("LastAttemptUtc", Utc(d.LastAttemptUtc)), new XElement("AckUtc", Utc(d.AckUtc)), new XElement("LastError", d.LastError), new XElement("Payload", Convert.ToBase64String(entry.Payload)));
            byte[]      state    = MesXml.Encode(root);
            XElement    envelope = new("MesOutboxEnvelope", new XAttribute("version", 1), new XAttribute("sha256", Convert.ToHexString(SHA256.HashData(state))), Convert.ToBase64String(state));
            MesXml.WriteAtomic(EntryPath(d.RequestId), envelope, replace);
        }

        private sealed record Entry(MesDelivery Delivery, byte[] Payload);

        // An immutable, unbounded admission snapshot held under the same lease used
        // by all manual/automatic enqueues and activation changes. Dispatch only
        // moves a delivery from pending to ACK by atomic replace, so a concurrent
        // dispatch can at most make this snapshot conservatively stale.
        internal sealed class RetentionProtection : IDisposable
        {
            private readonly Dictionary<Guid, MesDelivery> _deliveries;
            private readonly FileStream                    _lease;
            private readonly MesSettingsState?             _state;
            private readonly HashSet<Guid>                 _uncommitted;

            internal RetentionProtection(FileStream lease, MesSettingsState? state, Dictionary<Guid, MesDelivery> deliveries, HashSet<Guid> uncommitted)
            {
                _lease       = lease;
                _state       = state;
                _deliveries  = deliveries;
                _uncommitted = uncommitted;
            }

            public void Dispose() => _lease.Dispose();

            internal string? ProtectionReason(InspectionRecord record)
            {
                // An absent settings file is normal before any MES use. Once
                // admission evidence exists, however, missing activation history
                // makes even an ACK's required destination indeterminate.
                if(_state is null && (_deliveries.Count != 0 || _uncommitted.Count != 0))
                {
                    return "MES 設定或啟用歷史缺失，禁止清除結果";
                }
                MesActivation? window = _state?.Activations.SingleOrDefault(w => w.Contains(record.Timestamp));

                if(_deliveries.TryGetValue(record.RequestId, out MesDelivery? delivery))
                {
                    if(!delivery.Acknowledged)
                    {
                        return "MES 尚未收到 ACK，禁止清除";
                    }

                    // An ACK for the same ID alone is insufficient: it must refer
                    // to this exact persisted record and required destination.
                    if((window is not null && (window.StationId != delivery.StationId || window.Endpoint != delivery.Endpoint)) || Convert.ToHexString(SHA256.HashData(EncodeResult(record, delivery.StationId))) != delivery.PayloadHash)
                    {
                        return "MES ACK 目的地或結果內容不符，禁止清除";
                    }
                    return null;
                }

                if(_uncommitted.Contains(record.RequestId))
                {
                    return "MES 尚有未完成入列證據，禁止清除";
                }

                if(window is not null)
                {
                    return "MES 啟用區間內結果尚未入列，請先復原及確認 ACK";
                }
                return null;
            }
        }
    }

    /// <summary>
    ///     Production opt-in bridge. The ResultRepository commit and the MES outbox write are
    ///     separate transactions. OnCommitted must propagate failures; Recover repairs the gap.
    ///     Recover and configuration changes require a quiescent production/retention boundary.
    ///     Neither method performs any network I/O.
    /// </summary>
    internal sealed class MesProductionOutbox
    {
        private readonly MesAdapter       _adapter;
        private readonly ResultRepository _results;
        private readonly MesSettingsStore _store;

        internal MesProductionOutbox(string dataRoot, ResultRepository results)
        {
            _results = results ?? throw new ArgumentNullException(nameof(results));
            _store   = new MesSettingsStore(dataRoot);
            _adapter = new MesAdapter(dataRoot, results);
        }

        // Runtime calls this only AFTER Insert returns successfully.
        internal MesDelivery? OnCommitted(InspectionRecord record, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(record);
            return OnCommitted(record.RequestId, token);
        }

        internal MesDelivery? OnCommitted(Guid requestId, CancellationToken token = default(CancellationToken))
        {
            if(requestId == Guid.Empty)
            {
                throw new ArgumentException("Request ID 不可為空。");
            }
            using FileStream  lease = _store.AcquireLease(token);
            MesSettingsState? state = _store.ReadState();

            if(state is null || state.Activations.Length == 0)
            {
                return null;
            }
            IReadOnlyList<InspectionRecord> records = _results.Query(new ResultRepository.Filter(RequestId: requestId), limit: 1, token: token);

            if(records.Count != 1 || records[0].RequestId != requestId)
            {
                throw new InvalidOperationException("MES 量產入列必須在結果提交成功後執行。");
            }
            InspectionRecord record = records[0];
            MesActivation?   window = state.Activations.SingleOrDefault(w => w.Contains(record.Timestamp));

            if(window is null)
            {
                return null;
            }
            return _adapter.EnqueueKnownCommittedLocked(record, window.Destination(state.Settings), token, out bool _);
        }

        internal int Recover(CancellationToken token = default(CancellationToken)) => Recover(token, 128);

        // Small page sizes allow exercising multiple actual Query pages in a short verification.
        internal int Recover(CancellationToken token, int pageSize)
        {
            if(pageSize is < 1 or > 1000)
            {
                throw new ArgumentOutOfRangeException(nameof(pageSize));
            }
            using FileStream lease = _store.AcquireLease(token);
            return RecoverLocked(_store.ReadState(), token, pageSize);
        }

        internal MesSettings SaveSettings(MesSettings requested, CancellationToken token = default(CancellationToken))
        {
            requested = requested with { AutoEnqueueFromUtc = null };
            requested.Validate();
            using FileStream  lease               = _store.AcquireLease(token);
            MesSettingsState? previous            = _store.ReadState();
            bool              changingDestination = previous is not null && (requested.StationId != previous.Settings.StationId || requested.Endpoint != previous.Settings.Endpoint);

            if(changingDestination && previous!.Settings.AutoEnqueueEnabled)
            {
                throw new InvalidOperationException("變更 MES 站別或端點前，請先關閉自動入列。");
            }

            // Before switching destination, close any commit/enqueue gaps in the old windows.
            // A recovered but unconfirmed result then blocks the change just like any pending item.
            if(changingDestination)
            {
                RecoverLocked(previous, token, 128);
            }
            token.ThrowIfCancellationRequested();
            return _store.SaveLocked(requested, previous, recovered: changingDestination);
        }

        private int RecoverLocked(MesSettingsState? state, CancellationToken token, int pageSize)
        {
            if(state is null || state.Activations.Length == 0)
            {
                return 0;
            }
            DateTimeOffset cutoff = DateTimeOffset.UtcNow;
            int            added  = 0;

            foreach(MesActivation window in state.Activations)
            {
                token.ThrowIfCancellationRequested();
                DateTimeOffset end = window.ToUtc is { } closed && closed < cutoff ? closed : cutoff;

                if(end <= window.FromUtc)
                {
                    continue;
                }
                ResultRepository.Filter filter   = new(FromInclusive: window.FromUtc, ToExclusive: end);
                int                     offset   = 0;
                MesSettings             settings = window.Destination(state.Settings);

                while(true)
                {
                    token.ThrowIfCancellationRequested();
                    IReadOnlyList<InspectionRecord> page = _results.Query(filter, pageSize, offset, token);

                    foreach(InspectionRecord record in page)
                    {
                        token.ThrowIfCancellationRequested();
                        _adapter.EnqueueKnownCommittedLocked(record, settings, token, out bool created);

                        if(created)
                        {
                            added = checked(added + 1);
                        }
                    }
                    offset = checked(offset + page.Count);

                    if(page.Count < pageSize)
                    {
                        break;
                    }
                }

                // Detect common concurrent insert/delete races with offset pagination. This is
                // not a snapshot guarantee; callers must run recovery at a quiescent boundary.
                if(_results.Count(filter, token).Total != offset)
                {
                    throw new InvalidOperationException("MES 復原期間檢測紀錄數量變更；請停止量產與保留清理後重新復原。");
                }
            }
            return added;
        }
    }
}
