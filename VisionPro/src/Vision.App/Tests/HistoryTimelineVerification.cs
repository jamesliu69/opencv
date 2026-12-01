using Serilog;
using Serilog.Core;
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace VisionPro
{
    internal static class HistoryTimelineVerification
    {
        internal static void Run(string parent) => Task.Run(() => VerifyAsync(parent)).GetAwaiter().GetResult();

        private static async Task VerifyAsync(string parent)
        {
            string root = Path.Combine(parent, "timeline-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var       token    = deadline.Token;

            try
            {
                Guid       station      = Guid.NewGuid();
                Span<byte> stationBytes = stackalloc byte[18];
                station.TryWriteBytes(stationBytes);
                BinaryPrimitives.WriteUInt16BigEndian(stationBytes[16..], 1);
                Guid           id       = new(SHA256.HashData(stationBytes).AsSpan(0, 16));
                Guid           recipeId = Guid.NewGuid(), trigger = Guid.NewGuid(), frame = Guid.NewGuid();
                DateTimeOffset start    = new(2026, 11, 29, 10, 0, 0, TimeSpan.Zero);
                byte[]         image    = [.. "P5\n2 1\n255\n"u8, 0, 255];
                var            record   = new InspectionRecord(id, "SN", "LOT", start, recipeId, 2, "recipe-hash", "offline.pgm", ResultFileCodec.Hash(image), InspectionStatus.OK, 1, "done", []) { CameraId = "fixture-camera", TriggerId = trigger, Frame = new FrameMetadata("fixture-camera", frame, trigger, id, start, FramePixelFormat.Mono8, 2, 1, 2) };
                var            results  = new ResultRepository(Path.Combine(root, "Results"));
                results.Insert(record, image, null);
                var       committed = results.Query(new ResultRepository.Filter(RequestId: id)).Single();
                var       adapter   = new MesAdapter(root, results);
                using var receiver  = new TcpListener(IPAddress.Loopback, 0);
                receiver.Start();
                var settings = new MesSettings("station", $"http://127.0.0.1:{((IPEndPoint)receiver.LocalEndpoint).Port}/results", 3000, 1, 0);
                var queued   = adapter.EnqueueCommitted(id, settings, token);
                Check(queued.Attempts == 0 && !queued.Acknowledged, "actual pending MES entry");
                string    tcpDir     = Path.Combine(root,   "Recovery", "Requests");
                string    serialDir  = Path.Combine(tcpDir, "Serial");
                string    offlineDir = Path.Combine(tcpDir, "SerialOffline");
                string    modbusDir  = Path.Combine(root,   "Recovery", "Modbus", recipeId.ToString("N"), "2");
                string    canonical  = JsonSerializer.Serialize(InspectionProtocolRequest.Inspect(id, "SN", "LOT", recipeId, 2, "offline.pgm"), VisionJson.Options);
                using var tcp        = new InspectionRequestJournal(tcpDir);
                tcp.Claim(id, canonical);
                tcp.Complete(id, new InspectionProtocolReply(1, id, "Done", new InspectionProtocolResult(id, InspectionStatus.OK, "done"), null, false));
                Check(tcp.Acknowledge(id), "journal ACK");
                using InspectionRequestJournal serial = new(serialDir);
                serial.Claim(id, canonical); // deliberately uncompleted: read-only must not recover it
                using InspectionRequestJournal offline = new(offlineDir);
                offline.Claim(id, canonical);
                offline.Complete(id, new InspectionProtocolReply(1, id, "Done", new InspectionProtocolResult(id, InspectionStatus.OK, "done"), null, false));
                using InspectionRequestJournal modbus = new(modbusDir);
                modbus.Claim(id, $"ModbusLoopback/1/{station:N}/1");
                modbus.Complete(id, new InspectionProtocolReply(1, id, "Done", new InspectionProtocolResult(id, InspectionStatus.OK, "done"), null, false));
                string serialPath   = Path.Combine(serialDir, id.ToString("N") + ".xml");
                byte[] serialBefore = File.ReadAllBytes(serialPath);
                string Header(DateTimeOffset time, string module, string code, string recordId, string requestId, string msg, string level = "INF", string version = "2") => $"{time.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture)} [{level}] [{module}] EventId={code} RecordId={recordId} RequestId={requestId} FrameId= RecipeVersion={version} {msg}";

                string Log(string category, string suffix, params string[] lines)
                {
                    string dir = Path.Combine(root, "Logs", category);
                    Directory.CreateDirectory(dir);
                    string file = Path.Combine(dir, category + "-" + suffix + ".txt");
                    File.WriteAllLines(file, lines);
                    return file;
                }

                Guid   other         = Guid.NewGuid();
                string inspectionLog = Log("Inspection", "20261129", Header(start.AddSeconds(3), "Runtime", "FINISH", id.ToString("D"), id.ToString("N"), "finish"), Header(start.AddSeconds(1).ToOffset(TimeSpan.FromHours(8)), "Runtime", "BEGIN", "", id.ToString("D"), "begin"), Header(start.AddSeconds(2), "Runtime", "OTHER", other.ToString("D"), other.ToString("D"), "RecordId=" + id), Header(start.AddSeconds(2), "Runtime", "CONFLICT", id.ToString("D"), other.ToString("D"), "conflict"), Header(start.AddSeconds(2), "Runtime", "WRONG_VERSION", id.ToString("D"), "", "wrong version", version: "3"));
                Log("Communication", "20261129", Header(start.AddSeconds(1), "TCP",          "TRIGGER", id.ToString("N"), "",               "trigger"));
                Log("Alarm",         "20261129", Header(start.AddSeconds(2), "Runtime",      "FAULT",   "",               id.ToString("N"), "fault", level: "ERR"), "stack trace fixture");
                Log("Audit",         "20261129", Header(start.AddSeconds(4), "AuditFixture", "ACT",     "",               id.ToString("D"), "audit secret"),        Header(start.AddSeconds(5), "AuditFixture", "OTHER", "", "", "unstructured target " + id));

                // Verify the exact output template emitted by Serilog itself, not
                // merely handcrafted headers. This logger is local to the test.
                string actual = Path.Combine(root, "Logs", "Inspection", "Inspection-actual.txt");

                using(Logger logger = new LoggerConfiguration().WriteTo.File(actual, outputTemplate: "{Timestamp:yyyy-MM-ddTHH:mm:ss.fffzzz} [{Level:u3}] [{Module}] EventId={EventId} RecordId={RecordId} RequestId={RequestId} FrameId={FrameId} RecipeVersion={RecipeVersion} {Message:lj}{NewLine}{Exception}").CreateLogger())
                {
                    logger.ForContext("Module", "Actual").ForContext("EventId", "SERILOG").ForContext("RecordId", id).ForContext("RequestId", id).ForContext("FrameId", frame).ForContext("RecipeVersion", 2).Information("actual logger");
                }
                HistoryTimelineService service = new(root);
                HistoryTimelinePage    all     = await service.QueryAsync(committed, limit: 100, token: token);
                Check(all.Events.Count == 8 && all.Events.Any(e => e.Code == "SERILOG") && all.Events.All(e => e.Code is not ("OTHER" or "CONFLICT" or "WRONG_VERSION")),                                                                                                                                                                                                                   "exact ID matching and actual Serilog template");
                Check(all.Events.Zip(all.Events.Skip(1)).All(p => p.First.Timestamp <= p.Second.Timestamp),                                                                                                                                                                                                                                                                                 "absolute chronology including offsets");
                Check(all.Events.Single(e => e.Code     == "BEGIN").Timestamp       == start.AddSeconds(1)                         && all.Events.Single(e => e.Code == "OUTBOX_QUEUED").Timestamp                                                                                  == queued.QueuedUtc && all.Events.Single(e => e.Code == "FAULT").Detail.Contains("stack trace fixture"), "actual timestamps/multiline");
                Check(all.Evidence.Single(e => e.Source == "Logs/Inspection").State == HistoryEvidenceState.Incomplete             && all.Evidence.Count(e => e.Source.EndsWith(id.ToString("N") + ".xml", StringComparison.Ordinal) && e.State == HistoryEvidenceState.Available) == 5,                                                                                                    "journal and MES evidence; malformed conflicting header disclosed");
                Check(all.Evidence.Single(e => e.Source.Contains("/Serial/", StringComparison.Ordinal)).Detail.Contains("Claimed") && serial.Find(id)!.Reply is null && serialBefore.SequenceEqual(File.ReadAllBytes(serialPath)) && all.Events.All(e => e.Module is not ("Serial" or "Modbus" or "SerialOffline")),                                                                        "untimed journals are read-only evidence; no invented timestamps");
                List<HistoryTimelineEvent> gathered = new();
                HistoryTimelineCursor?     cursor   = null;

                do
                {
                    HistoryTimelinePage page = await service.QueryAsync(committed, limit: 2, after: cursor, token: token);
                    gathered.AddRange(page.Events);
                    cursor = page.NextCursor;
                } while(cursor is not null);
                Check(gathered.SequenceEqual(all.Events), "bounded stable cursor pagination");
                HistoryTimelinePage filtered = await service.QueryAsync(committed, new HistoryTimelineFilter("Alarm", "runtime", "ERR", "FAULT", "STACK TRACE"), token: token);
                Check(filtered.Events.Count == 1 && filtered.Events[0].Code == "FAULT", "all filters conjunctive");
                HistoryTimelinePage viewer = await service.QueryAsync(committed, allowedCategories: ["Inspection", "Communication", "Alarm"], token: token);
                Check(viewer.Events.All(e => e.Category != "Audit") && viewer.Evidence.All(e => e.Category != "Audit"), "audit permission isolation");

                try
                {
                    _ = await service.QueryAsync(committed, new HistoryTimelineFilter("Audit"), allowedCategories: ["Inspection"], token: token);
                    throw new Exception("Unauthorized audit query accepted");
                }
                catch(UnauthorizedAccessException)
                {
                }

                // >500 matching lines across one file: page memory stays bounded,
                // not an accidental first/last-500 prefilter.
                string              bulk      = Log("Inspection", "bulk", Enumerable.Range(0, 503).Select(i => Header(start.AddMinutes(1).AddMilliseconds(i), "Bulk", "BULK", "", id.ToString("N"), "item " + i)).ToArray());
                HistoryTimelinePage bulkFirst = await service.QueryAsync(committed, new HistoryTimelineFilter(Code: "BULK"), limit: 500, token: token);
                HistoryTimelinePage bulkLast  = await service.QueryAsync(committed, new HistoryTimelineFilter(Code: "BULK"), limit: 500, after: bulkFirst.NextCursor, token: token);
                Check(bulkFirst.Events.Count == 500 && bulkFirst.NextCursor is not null && bulkLast.Events.Count == 3 && bulkLast.NextCursor is null && bulkLast.Events[0].Detail == "item 500", "streaming page cap");
                File.Delete(bulk);

                // Only a real, matching loopback ACK may provide an ACK timestamp.
                Task              reply    = ReplyOnceAsync(receiver, queued, token);
                Task<MesDelivery> dispatch = adapter.DispatchAsync(id, settings, token);
                await Task.WhenAll(reply, dispatch);
                MesDelivery acknowledged = await dispatch;
                Check(acknowledged.Acknowledged && acknowledged.Attempts == 1 && acknowledged.LastAttemptUtc.HasValue && acknowledged.AckUtc.HasValue, "actual matching MES ACK fixture");
                HistoryTimelinePage delivered = await service.QueryAsync(committed, token: token);
                Check(delivered.Events.Single(e => e.Code == "OUTBOX_QUEUED").Timestamp == queued.QueuedUtc && delivered.Events.Single(e => e.Code == "OUTBOX_LAST_ATTEMPT").Timestamp == acknowledged.LastAttemptUtc && delivered.Events.Single(e => e.Code == "OUTBOX_ACK").Timestamp == acknowledged.AckUtc && delivered.Events.All(e => e.Code != "OUTBOX_LAST_ATTEMPT" || e.Level is null), "MES timestamps are persisted values, not inferred time or log severity");

                // Corruption must not invent an event or mutate the source.
                string mesPath   = Path.Combine(root, "Communication", "MES", "Outbox", id.ToString("N") + ".xml");
                byte[] mesBefore = File.ReadAllBytes(mesPath);
                File.WriteAllText(mesPath, "<broken/>");
                HistoryTimelinePage corrupt = await service.QueryAsync(committed, token: token);
                Check(corrupt.Events.All(e => e.Code != "OUTBOX_QUEUED") && corrupt.Evidence.Single(e => e.Source.StartsWith("Communication/MES/", StringComparison.Ordinal)).State == HistoryEvidenceState.Invalid, "corrupt MES evidence rejected");
                File.WriteAllBytes(mesPath, mesBefore);
                string offlinePath   = Path.Combine(offlineDir, id.ToString("N") + ".xml");
                byte[] offlineBefore = File.ReadAllBytes(offlinePath);
                File.WriteAllText(offlinePath, "<broken/>");
                HistoryTimelinePage badJournal = await service.QueryAsync(committed, token: token);
                Check(badJournal.Evidence.Single(e => e.Source.Contains("/SerialOffline/", StringComparison.Ordinal)).State == HistoryEvidenceState.Invalid, "corrupt journal rejected");
                File.WriteAllBytes(offlinePath, offlineBefore);
                string              emptyRoot = Path.Combine(root, "nonexistent");
                HistoryTimelinePage missing   = await new HistoryTimelineService(emptyRoot).QueryAsync(committed, token: token);
                Check(missing.Events.Count == 1 && missing.Events[0].Code == "RECORD_TIMESTAMP" && missing.Evidence.All(e => e.State == HistoryEvidenceState.Missing) && !Directory.Exists(emptyRoot), "missing sources do not create files or invent events");
                using CancellationTokenSource cancelled = new();
                cancelled.Cancel();

                try
                {
                    _ = await service.QueryAsync(committed, token: cancelled.Token);
                    throw new Exception("Cancellation ignored");
                }
                catch(OperationCanceledException)
                {
                }
                Console.WriteLine("PASS HistoryTimeline: exact structured IDs, actual Serilog, UTC sort/cursor, filters, MES and TCP/Modbus/Serial evidence, missing/corrupt/cancellation, read-only");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static async Task ReplyOnceAsync(TcpListener listener, MesDelivery expected, CancellationToken token)
        {
            using TcpClient     client = await listener.AcceptTcpClientAsync(token);
            using NetworkStream stream = client.GetStream();
            using MemoryStream  header = new();
            byte[]              one    = new byte[1];

            while(header.Length < 8192)
            {
                await stream.ReadExactlyAsync(one, token);
                header.WriteByte(one[0]);

                if(header.Length >= 4 && header.GetBuffer().AsSpan((int)header.Length - 4, 4).SequenceEqual("\r\n\r\n"u8))
                {
                    break;
                }
            }
            string[] lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Check(lines[0] == "POST /results HTTP/1.1", "local ACK request path");
            Dictionary<string, string> fields = lines.Skip(1).ToDictionary(x => x[..x.IndexOf(':')], x => x[(x.IndexOf(':') + 1)..].Trim(), StringComparer.OrdinalIgnoreCase);
            int                        size   = int.Parse(fields["Content-Length"], CultureInfo.InvariantCulture);
            Check(size > 0 && size <= 8 * 1024 * 1024, "local ACK payload size");
            byte[] bytes = new byte[size];
            await stream.ReadExactlyAsync(bytes, token);
            Check(Convert.ToHexString(SHA256.HashData(bytes)) == expected.PayloadHash && fields["X-Payload-SHA256"] == expected.PayloadHash, "local ACK matches exact queued payload");
            XElement ack  = new("MesAck", new XAttribute("version", 1), new XAttribute("requestId", expected.RequestId.ToString("N")), new XAttribute("sha256", expected.PayloadHash), new XAttribute("status", "Accepted"));
            byte[]   body = MesXml.Encode(ack);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/xml\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), token);
            await stream.WriteAsync(body,                                                                                                                                       token);
        }

        internal static void VerifyUi(string parent)
        {
            InspectionRecord            record = new(Guid.NewGuid(), "SN", "LOT", DateTimeOffset.UtcNow, Guid.NewGuid(), 1, "hash", "file", "", InspectionStatus.ERROR, 1, "", []);
            using HistoryTimelineDialog dialog = new(parent, record, category => category != "Audit");
            dialog.CreateControl();
            dialog.PerformLayout();
            ComboBox category = (ComboBox)dialog.Controls.Find("_category", true).Single();
            Check(!category.Items.Contains("Audit") && dialog.Controls.Find("_events", true).Single() is DataGridView, "fixed timeline UI and audit category isolation");
            using Bitmap bitmap = new(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(bitmap, dialog.ClientRectangle);
            Console.WriteLine("PASS HistoryTimeline UI initialization and permission filtering");
        }

        private static void Check(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException("Timeline verification: " + message);
            }
        }
    }
}
