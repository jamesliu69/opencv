using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace VisionPro
{
    internal sealed record HistoryTimelineFilter(string?        Category = null, string? Module = null, string? Level = null, string? Code = null, string? Keyword = null);
    internal sealed record HistoryTimelineCursor(DateTimeOffset Timestamp,       string  Source,        long    Ordinal);

    internal sealed record HistoryTimelineEvent(DateTimeOffset Timestamp, string Category, string Module, string? Level, string Code, string Source, long Ordinal, string Detail)
    {
        internal HistoryTimelineCursor Cursor { get => new(Timestamp, Source, Ordinal); }
    }

    internal enum HistoryEvidenceState
    {
        Available,
        Missing,
        Incomplete,
        Invalid,
    }

    internal sealed record HistoryTimelineEvidence(string                          Category, string                 Source,     HistoryEvidenceState                   State, string Detail);
    internal sealed record HistoryTimelinePage(IReadOnlyList<HistoryTimelineEvent> Events,   HistoryTimelineCursor? NextCursor, IReadOnlyList<HistoryTimelineEvidence> Evidence);

    /// <summary>
    ///     Exact-ID diagnostic read; bounded chronological pages across all retained log files.
    ///     Durable sources without a recorded timestamp are evidence only, never fabricated events.
    /// </summary>
    internal sealed class HistoryTimelineService
    {
        internal const           int      MaximumPageSize = 500;
        private const            int      MaxEntryChars   = 64 * 1024;
        internal static readonly string[] Categories      = ["Inspection", "Communication", "Alarm", "Audit"];
        private static readonly  Regex    Header          = new(@"\A(?<time>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}[+-]\d{2}:\d{2}) \[(?<level>VRB|DBG|INF|WRN|ERR|FTL)\] \[(?<module>[^\]\r\n]{1,128})\] EventId=(?<code>[^\s]{1,128}) RecordId=(?<record>[^\s]*) RequestId=(?<request>[^\s]*) FrameId=(?<frame>[^\s]*) RecipeVersion=(?<version>[^\s]*)(?: (?<message>.*))?\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        private static readonly  Regex    HeaderStart     = new(@"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}[+-]\d{2}:\d{2} \[", RegexOptions.CultureInvariant                                                                                                                                                                                                                                                   | RegexOptions.NonBacktracking);
        private static readonly IComparer<HistoryTimelineCursor> CursorOrder = Comparer<HistoryTimelineCursor>.Create((a, b) =>
        {
            int order = a.Timestamp.CompareTo(b.Timestamp);

            if(order == 0)
            {
                order = StringComparer.Ordinal.Compare(a.Source, b.Source);
            }
            return order == 0 ? a.Ordinal.CompareTo(b.Ordinal) : order;
        });
        private readonly string _root;

        internal HistoryTimelineService(string dataRoot) => _root = Path.GetFullPath(dataRoot);

        internal Task<HistoryTimelinePage> QueryAsync(InspectionRecord record, HistoryTimelineFilter? filter = null, int limit = 200, HistoryTimelineCursor? after = null, CancellationToken token = default(CancellationToken), IReadOnlyCollection<string>? allowedCategories = null)
        {
            ArgumentNullException.ThrowIfNull(record);

            if(record.RequestId == Guid.Empty || record.RecipeId == Guid.Empty || record.RecipeVersion <= 0)
            {
                throw new ArgumentException("歷史工件識別無效。", nameof(record));
            }

            if(limit is < 1 or > MaximumPageSize)
            {
                throw new ArgumentOutOfRangeException(nameof(limit));
            }
            filter ??= new HistoryTimelineFilter();
            HashSet<string> allowed = (allowedCategories ?? Categories).ToHashSet(StringComparer.Ordinal);

            if(allowed.Any(c => !Categories.Contains(c, StringComparer.Ordinal)) || (filter.Category is { Length: > 0 } category && !allowed.Contains(category)))
            {
                throw new UnauthorizedAccessException("未授權的歷史日誌類別。");
            }

            if(filter.Module?.Length > 128 || filter.Code?.Length > 128 || filter.Level?.Length > 16 || filter.Keyword?.Length > 4096)
            {
                throw new ArgumentException("時間軸篩選條件過長。");
            }
            return Task.Run(() => Query(record, filter, limit, after, allowed, token), token);
        }

        private HistoryTimelinePage Query(InspectionRecord record, HistoryTimelineFilter filter, int limit, HistoryTimelineCursor? after, HashSet<string> allowed, CancellationToken token)
        {
            PriorityQueue<HistoryTimelineEvent, HistoryTimelineCursor> events   = new(Comparer<HistoryTimelineCursor>.Create((a, b) => CursorOrder.Compare(b, a)));
            List<HistoryTimelineEvidence>                              evidence = new();

            void Add(HistoryTimelineEvent item)
            {
                token.ThrowIfCancellationRequested();

                if(after is not null && CursorOrder.Compare(item.Cursor, after) <= 0)
                {
                    return;
                }

                if(!Matches(item.Category, filter.Category) || !Matches(item.Module, filter.Module) || !Matches(item.Level, filter.Level) || !Matches(item.Code, filter.Code) || (!string.IsNullOrEmpty(filter.Keyword) && !item.Detail.Contains(filter.Keyword, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }
                events.Enqueue(item, item.Cursor);

                if(events.Count > limit + 1)
                {
                    events.Dequeue();
                }
            }

            if(allowed.Contains("Inspection"))
            {
                Add(new HistoryTimelineEvent(record.Timestamp, "Inspection", "ResultRepository", null, "RECORD_TIMESTAMP", "Results/Record.xml", 0, $"正式結果記錄時間（Runtime 開始檢測時間，非提交時間）；{record.Status}；配方 {record.RecipeId:D} v{record.RecipeVersion}。"));
            }

            foreach(string category in Categories.Where(allowed.Contains))
            {
                token.ThrowIfCancellationRequested();
                ScanLogs(category, record, Add, evidence, token);
            }

            if(allowed.Contains("Communication"))
            {
                ReadMes(record, Add, evidence, token);
                ReadJournal(record, "TCP",           Path.Combine(_root, "Recovery", "Requests"),                                                                                             evidence, token);
                ReadJournal(record, "Modbus",        Path.Combine(_root, "Recovery", "Modbus",   record.RecipeId.ToString("N"), record.RecipeVersion.ToString(CultureInfo.InvariantCulture)), evidence, token);
                ReadJournal(record, "Serial",        Path.Combine(_root, "Recovery", "Requests", "Serial"),                                                                                   evidence, token);
                ReadJournal(record, "SerialOffline", Path.Combine(_root, "Recovery", "Requests", "SerialOffline"),                                                                            evidence, token);
            }
            token.ThrowIfCancellationRequested();
            HistoryTimelineEvent[] sorted = events.UnorderedItems.Select(x => x.Element).OrderBy(x => x.Cursor, CursorOrder).ToArray();
            HistoryTimelineEvent[] page   = sorted.Take(limit).ToArray();
            return new HistoryTimelinePage(Array.AsReadOnly(page), sorted.Length > limit ? page[^1].Cursor : null, evidence.AsReadOnly());
        }

        private static bool Matches(string? actual, string? filter) => string.IsNullOrWhiteSpace(filter) || string.Equals(actual, filter.Trim(), StringComparison.OrdinalIgnoreCase);

        private void ScanLogs(string category, InspectionRecord selected, Action<HistoryTimelineEvent> add, List<HistoryTimelineEvidence> evidence, CancellationToken token)
        {
            string directory = Path.Combine(_root, "Logs", category);
            string source    = "Logs/" + category;
            long   files     = 0, matched = 0, malformed = 0, unreadable = 0;

            try
            {
                RequirePlainPath(directory, true);

                if(!Directory.Exists(directory))
                {
                    evidence.Add(new HistoryTimelineEvidence(category, source, HistoryEvidenceState.Missing, "沒有保留此類別的 Log 目錄。"));
                    return;
                }

                foreach(string path in Directory.EnumerateFiles(directory, category + "-*.txt"))
                {
                    token.ThrowIfCancellationRequested();
                    files++;

                    try
                    {
                        RequirePlainPath(path, false);
                        string           relative = source + "/" + Path.GetFileName(path);
                        using FileStream stream   = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

                        // Capture the current byte length so continuously appending writers
                        // cannot prolong this query indefinitely.
                        using StreamReader    reader     = new(new PrefixStream(stream, stream.Length), new UTF8Encoding(false, true), false);
                        HistoryTimelineEvent? current    = null;
                        StringBuilder         body       = new();
                        bool                  truncated  = false;
                        long                  lineNumber = 0;

                        void Flush()
                        {
                            if(current is not null)
                            {
                                matched++;
                                add(current with { Detail = body + (truncated ? "\n[內容已達顯示上限]" : "") });
                            }
                            current = null;
                            body.Clear();
                            truncated = false;
                        }

                        foreach(BoundedLine line in BoundedLines(reader, token))
                        {
                            lineNumber++;
                            string text = line.Text;

                            if(HeaderStart.IsMatch(text))
                            {
                                Flush();
                                Match header = Header.Match(text);

                                if(!line.Terminated || !header.Success || !DateTimeOffset.TryParseExact(header.Groups["time"].Value, "yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset timestamp))
                                {
                                    malformed++;
                                    continue;
                                }
                                string recordId = header.Groups["record"].Value, requestId = header.Groups["request"].Value;

                                if(!ParseId(recordId, out Guid? record) || !ParseId(requestId, out Guid? request) || (record.HasValue && request.HasValue && record != request))
                                {
                                    malformed++;
                                    continue;
                                }

                                if((record ?? request) != selected.RequestId)
                                {
                                    continue;
                                }
                                string versionText = header.Groups["version"].Value;

                                if((versionText.Length != 0 && (!int.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version != selected.RecipeVersion)) || !ParseId(header.Groups["frame"].Value, out Guid? frame) || (frame.HasValue && selected.Frame is { } metadata && frame != metadata.FrameId))
                                {
                                    malformed++;
                                    continue;
                                }
                                current = new HistoryTimelineEvent(timestamp, category, header.Groups["module"].Value.Trim('"'), header.Groups["level"].Value, header.Groups["code"].Value.Trim('"'), relative, lineNumber, "");
                                Append(header.Groups["message"].Value, line.Truncated);
                            }
                            else if(current is not null)
                            {
                                // Ignore an uncommitted final line, but disclose the gap.
                                if(!line.Terminated)
                                {
                                    truncated = true;
                                    continue;
                                }
                                Append(text, line.Truncated);
                            }
                        }
                        Flush();

                        void Append(string line, bool clipped)
                        {
                            if(body.Length > 0 && body.Length < MaxEntryChars)
                            {
                                body.Append('\n');
                            }
                            int take = Math.Min(line.Length, MaxEntryChars - body.Length);
                            body.Append(line.AsSpan(0, take));
                            truncated |= clipped || take < line.Length;
                        }
                    }
                    catch(Exception error) when(EvidenceError(error))
                    {
                        unreadable++;
                    }
                }
            }
            catch(Exception error) when(EvidenceError(error))
            {
                evidence.Add(new HistoryTimelineEvidence(category, source, HistoryEvidenceState.Invalid, "Log 目錄無法安全讀取：" + error.Message));
                return;
            }
            evidence.Add(new HistoryTimelineEvidence(category, source, unreadable > 0 || malformed > 0 ? HistoryEvidenceState.Incomplete : matched == 0 ? HistoryEvidenceState.Missing : HistoryEvidenceState.Available, $"掃描 {files:N0} 檔；精確 ID 關聯 {matched:N0} 筆；不可讀檔 {unreadable:N0}；不完整／衝突標頭 {malformed:N0}。" + (matched == 0 ? " 沒有可證明的關聯；不代表從未發生事件。" : "")));
        }

        private static bool ParseId(string text, out Guid? value)
        {
            value = null;

            if(text.Length == 0)
            {
                return true;
            }

            if(!Guid.TryParseExact(text, "D", out Guid id) && !Guid.TryParseExact(text, "N", out id))
            {
                return false;
            }

            if(id == Guid.Empty)
            {
                return false;
            }
            value = id;
            return true;
        }

        private void ReadMes(InspectionRecord record, Action<HistoryTimelineEvent> add, List<HistoryTimelineEvidence> evidence, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string source = "Communication/MES/Outbox/" + record.RequestId.ToString("N") + ".xml";

            try
            {
                MesDelivery? d = MesAdapter.ReadOnlyEvidence(_root, record);

                if(d is null)
                {
                    evidence.Add(new HistoryTimelineEvidence("Communication", source, HistoryEvidenceState.Missing, "沒有可證明的 MES outbox 項目；不推測是否已送達。"));
                    return;
                }
                evidence.Add(new HistoryTimelineEvidence("Communication", source, HistoryEvidenceState.Available, $"已驗證 payload SHA-256 {d.PayloadHash}；站別 {d.StationId}；嘗試 {d.Attempts} 次；" + (d.Acknowledged ? "已持久化 ACK。" : "尚無持久化 ACK。")));
                add(new HistoryTimelineEvent(d.QueuedUtc, "Communication", "MES", null, "OUTBOX_QUEUED", source, 1, $"入列時間（持久化 outbox）；站別 {d.StationId}；SHA-256 {d.PayloadHash}"));

                if(d.LastAttemptUtc is { } last)
                {
                    add(new HistoryTimelineEvent(last, "Communication", "MES", null, "OUTBOX_LAST_ATTEMPT", source, 2, $"最後一次已記錄的傳送嘗試開始時間；累計 {d.Attempts} 次；目前最後錯誤：{d.LastError}"));
                }

                if(d.AckUtc is { } ack)
                {
                    add(new HistoryTimelineEvent(ack, "Communication", "MES", null, "OUTBOX_ACK", source, 3, "已持久化匹配 ACK。"));
                }
            }
            catch(Exception error) when(EvidenceError(error))
            {
                evidence.Add(new HistoryTimelineEvidence("Communication", source, HistoryEvidenceState.Invalid, "MES 證據驗證失敗：" + error.Message));
            }
        }

        private void ReadJournal(InspectionRecord record, string module, string directory, List<HistoryTimelineEvidence> evidence, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string source = Path.GetRelativePath(_root, Path.Combine(directory, record.RequestId.ToString("N") + ".xml")).Replace('\\', '/');

            try
            {
                InspectionRequestJournal.Entry? entry = InspectionRequestJournal.ReadOnlyEvidence(directory, record.RequestId);

                if(entry is null)
                {
                    evidence.Add(new HistoryTimelineEvidence("Communication", source, HistoryEvidenceState.Missing, $"{module} 沒有可證明的 journal 項目。"));
                    return;
                }
                string requestDetail;

                if(module == "Modbus")
                {
                    string[] parts = entry.RequestJson.Split('/');

                    if(parts.Length != 4 || parts[0] != "ModbusLoopback" || parts[1] != "1" || !Guid.TryParseExact(parts[2], "N", out Guid station) || station == Guid.Empty || !ushort.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out ushort sequence) || sequence == 0)
                    {
                        throw new InvalidDataException("Modbus journal 請求格式不符。");
                    }
                    Span<byte> bytes = stackalloc byte[18];
                    station.TryWriteBytes(bytes);
                    BinaryPrimitives.WriteUInt16BigEndian(bytes[16..], sequence);

                    if(new Guid(SHA256.HashData(bytes).AsSpan(0, 16)) != record.RequestId)
                    {
                        throw new InvalidDataException("Modbus station/sequence 與 RequestId 不符。");
                    }
                    requestDetail = $"站別 {station:D}；序號 {sequence}";
                }
                else
                {
                    InspectionProtocolRequest? request = JsonSerializer.Deserialize<InspectionProtocolRequest>(entry.RequestJson, VisionJson.Options);

                    if(request is null || request.Version != InspectionProtocol.Version || request.Command != "Inspect" || request.RequestId != record.RequestId || request.RecipeId != record.RecipeId || request.RecipeVersion != record.RecipeVersion || request.Serial != record.Serial || request.Lot != record.Lot)
                    {
                        throw new InvalidDataException("journal 原始請求與工件／配方不符。");
                    }
                    requestDetail = $"RequestId {request.RequestId:D}；配方 v{request.RecipeVersion}";
                }

                if(entry.Reply?.Result is { } result && (result.RecordId != record.RequestId || result.Status != record.Status))
                {
                    throw new InvalidDataException("journal 回覆的 RecordId 或狀態與正式工件不符。");
                }
                string detail = $"{module}：{requestDetail}；狀態 {entry.Reply?.State ?? "Claimed / 未完成"}；" + (entry.Acknowledged ? "已確認。" : "尚無確認。") + (entry.Reply?.Error is { Length: > 0 } error ? " 回覆錯誤：" + error : "") + " Journal 未記錄事件時間，僅呈現已驗證狀態，不列入時間排序。";
                evidence.Add(new HistoryTimelineEvidence("Communication", source, HistoryEvidenceState.Available, detail));
            }
            catch(Exception error) when(EvidenceError(error))
            {
                evidence.Add(new HistoryTimelineEvidence("Communication", source, HistoryEvidenceState.Invalid, $"{module} journal 證據驗證失敗：" + error.Message));
            }
        }

        private static bool EvidenceError(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or XmlException or JsonException or FormatException or ArgumentException or InvalidOperationException or OverflowException;

        private static void RequirePlainPath(string path, bool directory)
        {
            for(string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current), directory = true)
            {
                try
                {
                    FileAttributes attr = File.GetAttributes(current);

                    if((attr & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || (attr & FileAttributes.Directory) != 0 != directory)
                    {
                        throw new InvalidDataException("歷史來源不是一般檔案或目錄。");
                    }
                }
                catch(FileNotFoundException)
                {
                }
                catch(DirectoryNotFoundException)
                {
                }
            }
        }

        private static IEnumerable<BoundedLine> BoundedLines(TextReader reader, CancellationToken token)
        {
            char[]        buffer  = new char[8192];
            StringBuilder line    = new();
            bool          clipped = false;
            int           count;

            while((count = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();

                for(int i = 0; i < count; i++)
                {
                    char c = buffer[i];

                    if(c == '\n')
                    {
                        if(line.Length > 0 && line[^1] == '\r')
                        {
                            line.Length--;
                        }
                        yield return new BoundedLine(line.ToString(), clipped, true);
                        line.Clear();
                        clipped = false;
                    }
                    else if(line.Length < MaxEntryChars)
                    {
                        line.Append(c);
                    }
                    else
                    {
                        clipped = true;
                    }
                }
            }

            if(line.Length > 0 || clipped)
            {
                yield return new BoundedLine(line.ToString(), clipped, false);
            }
        }

        private sealed record BoundedLine(string Text, bool Truncated, bool Terminated);

        // A read-only fixed-length stream over the open file; the owner disposes it.
        private sealed class PrefixStream(Stream input, long remaining) : Stream
        {
            public override bool CanRead  { get => true; }
            public override bool CanSeek  { get => false; }
            public override bool CanWrite { get => false; }
            public override long Length   { get => throw new NotSupportedException(); }
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = input.Read(buffer, offset, (int)Math.Min(count, remaining));
                remaining -= n;
                return n;
            }

            public override void Flush()                                   => throw new NotSupportedException();
            public override long Seek(long      offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value)                         => throw new NotSupportedException();
            public override void Write(byte[]   buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
