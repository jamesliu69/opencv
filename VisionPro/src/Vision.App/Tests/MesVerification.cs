using System.Drawing.Imaging;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>Actual localhost HTTP exchange with an idempotent fixture receiver; no external MES is contacted.</summary>
    internal static class MesVerification
    {
        internal static int Run() => Task.Run(RunAsync).GetAwaiter().GetResult();

        internal static int RunRetention() => Task.Run(RunRetentionAsync).GetAwaiter().GetResult();

        /// <summary>驗證 MES 啟用區間、ACK 及未入列保護與整筆清除的交互限制。</summary>
        private static async Task<int> RunRetentionAsync()
        {
            string root = Path.Combine(Path.GetTempPath(), "VisionPro-MES-Retention-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var       token  = budget.Token;

            try
            {
                using var receiver   = new Receiver();
                var       settings   = new MesSettings("fixture-station", $"http://127.0.0.1:{receiver.Port}/results", 500, 1, 0);
                var       repository = new ResultRepository(Path.Combine(root, "Results"));
                var       production = new MesProductionOutbox(root, repository);
                var       adapter    = new MesAdapter(root, repository);
                var       store      = new RetentionPolicyStore(Path.Combine(root, "Config"));
                var       policy     = new RetentionPolicy(1, 1);
                store.Save(policy);

                // Future preview cutoff avoids changing timestamps or activation history.
                DateTimeOffset asOf    = DateTimeOffset.UtcNow.AddDays(3);
                var            outside = MakeRecord(repository, InspectionStatus.OK);
                var            manual  = MakeRecord(repository, InspectionStatus.NG);
                production.SaveSettings(settings, token);
                adapter.EnqueueCommitted(manual.RequestId, settings, token);
                var beforeOptIn = repository.PreviewRetention(policy, asOf, token);
                Check(beforeOptIn.Items.Single(i => i.RequestId == outside.RequestId).Eligible && !beforeOptIn.Items.Single(i => i.RequestId == manual.RequestId).Eligible, "manual pending before opt-in protected");
                production.SaveSettings(settings with { AutoEnqueueEnabled = true }, token);
                var gap     = MakeRecord(repository, InspectionStatus.OK);
                var pending = MakeRecord(repository, InspectionStatus.NG);
                var ack     = MakeRecord(repository, InspectionStatus.OK);
                production.OnCommitted(pending, token);
                production.OnCommitted(ack,     token);
                receiver.Next(Reply.Valid);
                Check((await adapter.DispatchAsync(ack.RequestId, settings, token)).Acknowledged, "actual loopback ACK");
                production.SaveSettings(settings, token);
                var afterOptOut = MakeRecord(repository, InspectionStatus.OK);
                var stale       = repository.PreviewRetention(policy, asOf, token);
                Check(stale.Items.Single(i => i.RequestId == gap.RequestId).Reason.Contains("尚未入列") && stale.Items.Single(i => i.RequestId == pending.RequestId).Reason.Contains("ACK") && stale.Items.Single(i => i.RequestId == ack.RequestId).Eligible && stale.Items.Single(i => i.RequestId == afterOptOut.RequestId).Eligible, "closed activation gap and pending protected; exact ACK and opt-out eligible");
                Check(production.Recover(token) == 1,                                                                                                                                                                                                                                                                                "retention did not remove commit/enqueue gap");
                Throws<InvalidOperationException>(() => store.ApplyConfirmed(repository, stale, () => true, true, (_, _, _) => { }, asOf));

                // Model a durable outbox larger than the UI page cap without doing
                // 1000 image commits. These are valid synthetic pending envelopes.
                // No external messages sent.
                string outbox       = Path.Combine(root,   "Communication", "MES", "Outbox");
                string ackPath      = Path.Combine(outbox, ack.RequestId.ToString("N") + ".xml");
                var    envelope     = XElement.Load(ackPath);
                byte[] stateBytes   = Convert.FromBase64String(envelope.Value);
                byte[] pendingState = Convert.FromBase64String(XElement.Load(Path.Combine(outbox, pending.RequestId.ToString("N") + ".xml")).Value);
                var    syntheticIds = new List<Guid>();

                for(int i = 0; i < 1001; i++)
                {
                    token.ThrowIfCancellationRequested();
                    Guid id = Guid.NewGuid();
                    syntheticIds.Add(id);
                    XElement state = MesXml.Parse(pendingState, 16 * 1024 * 1024);
                    state.Element("RequestId")!.Value = id.ToString("N");
                    XElement payload = MesXml.Parse(Convert.FromBase64String(state.Element("Payload")!.Value), 8 * 1024 * 1024);
                    payload.SetAttributeValue("requestId", id.ToString("N"));
                    byte[] payloadBytes = MesXml.Encode(payload);
                    state.Element("PayloadHash")!.Value = Convert.ToHexString(SHA256.HashData(payloadBytes));
                    state.Element("Payload")!.Value     = Convert.ToBase64String(payloadBytes);
                    byte[] bytes           = MesXml.Encode(state);
                    var    fixtureEnvelope = new XElement("MesOutboxEnvelope", new XAttribute("version", 1), new XAttribute("sha256", Convert.ToHexString(SHA256.HashData(bytes))), Convert.ToBase64String(bytes));
                    File.WriteAllBytes(Path.Combine(outbox, id.ToString("N") + ".xml"), MesXml.Encode(fixtureEnvelope));
                }
                var limited = adapter.List(1000).Select(x => x.RequestId).ToHashSet();
                Check(Directory.EnumerateFiles(outbox, "*.xml").Count() > 1000 && limited.Count == 1000, "outbox exceeds display cap");

                // Select a request actually omitted by List(1000), then give it a
                // committed opt-out result. A truncated scan would purge it.
                Guid beyondPage = syntheticIds.First(id => !limited.Contains(id));
                var  beyond     = MakeRecord(repository, InspectionStatus.OK, beyondPage);
                var  preview    = repository.PreviewRetention(policy, asOf, token);
                Check(!preview.Items.Single(i => i.RequestId == gap.RequestId).Eligible && !preview.Items.Single(i => i.RequestId == pending.RequestId).Eligible && !preview.Items.Single(i => i.RequestId == manual.RequestId).Eligible && !preview.Items.Single(i => i.RequestId == beyond.RequestId).Eligible && preview.Items.Single(i => i.RequestId == ack.RequestId).Eligible, "uncapped protection");

                // Exact payload mismatches are fail-closed even when the outbox
                // record carries a syntactically valid ACK for the same request.
                XElement mismatched   = MesXml.Parse(stateBytes,                                                     16 * 1024 * 1024);
                XElement wrongPayload = MesXml.Parse(Convert.FromBase64String(mismatched.Element("Payload")!.Value), 8  * 1024 * 1024);
                wrongPayload.Element("Serial")!.Value = "another result";
                byte[] wrongBytes = MesXml.Encode(wrongPayload);
                mismatched.Element("PayloadHash")!.Value = Convert.ToHexString(SHA256.HashData(wrongBytes));
                mismatched.Element("Payload")!.Value     = Convert.ToBase64String(wrongBytes);
                byte[] wrongState    = MesXml.Encode(mismatched);
                var    wrongEnvelope = new XElement("MesOutboxEnvelope", new XAttribute("version", 1), new XAttribute("sha256", Convert.ToHexString(SHA256.HashData(wrongState))), Convert.ToBase64String(wrongState));
                byte[] originalAck   = File.ReadAllBytes(ackPath);
                File.WriteAllBytes(ackPath, MesXml.Encode(wrongEnvelope));
                Check(!repository.PreviewRetention(policy, asOf, token).Items.Single(i => i.RequestId == ack.RequestId).Eligible, "wrong payload ACK protected");
                Throws<InvalidOperationException>(() => repository.ApplyRetention(preview, () => true, true, (_, _, _) => { }, asOf));
                File.WriteAllBytes(ackPath, originalAck);
                string corrupt = Path.Combine(outbox, Guid.NewGuid().ToString("N") + ".xml");
                File.WriteAllText(corrupt, "<broken/>");
                Throws<InvalidDataException>(() => repository.PreviewRetention(policy, asOf, token));
                Throws<InvalidDataException>(() => repository.ApplyRetention(preview, () => true, true, (_, _, _) => { }, asOf));
                File.Delete(corrupt);

                // A queued result outside activation may become protected after a
                // preview. Applying that preview must fail before any purge.
                adapter.EnqueueCommitted(outside.RequestId, settings, token);
                Throws<InvalidOperationException>(() => repository.ApplyRetention(preview, () => true, true, (_, _, _) => { }, asOf));
                var safe   = repository.PreviewRetention(policy, asOf, token);
                var report = store.ApplyConfirmed(repository, safe, () => true, true, (_, _, _) => { }, asOf);
                Check(report.OkRecords == 2                    && report.NgRecords == 0 && repository.Query(new ResultRepository.Filter(RequestId: ack.RequestId)).Count == 0 && repository.Query(new ResultRepository.Filter(RequestId: afterOptOut.RequestId)).Count == 0 && new[] { outside, manual, pending, gap, beyond }.All(r => repository.Query(new ResultRepository.Filter(RequestId: r.RequestId)).Count == 1), "only exact ACK or non-opted-in records purged");
                Check(adapter.Get(ack.RequestId)!.Acknowledged && adapter.Get(gap.RequestId) is { Acknowledged: false },                                                                                                                                                                                                                                                                                                   "outbox evidence survives purge");

                // Missing historical configuration cannot be mistaken for a
                // deliberate opt-out when durable MES admission evidence remains.
                receiver.Next(Reply.Valid);
                Check((await adapter.DispatchAsync(manual.RequestId, settings, token)).Acknowledged,                                "manual ACK");
                Check(repository.PreviewRetention(policy, asOf, token).Items.Single(i => i.RequestId == manual.RequestId).Eligible, "manual ACK eligible with intact configuration");
                string settingsPath = Path.Combine(root, "Communication", "MES", "Settings.xml");
                string heldSettings = settingsPath + ".test-held";
                File.Move(settingsPath, heldSettings);

                try
                {
                    var missing = repository.PreviewRetention(policy, asOf, token);
                    Check(missing.Items.All(i => !i.Eligible) && missing.Items.Single(i => i.RequestId == manual.RequestId).Reason.Contains("歷史缺失"), "missing MES activation history protects even acknowledged records");
                }
                finally
                {
                    File.Move(heldSettings, settingsPath);
                }

                // While another actor owns the MES lease, retention must wait
                // without acquiring the result gate or Storage.lock. An insert
                // should still finish under that lease, proving the lock order.
                Task<ResultRepository.RetentionPreview> waiting;
                var                                     entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                using(var heldLease = new MesSettingsStore(root).AcquireLease(token))
                {
                    waiting = Task.Run(() =>
                    {
                        entered.SetResult();
                        return repository.PreviewRetention(policy, asOf, token);
                    }, token);
                    await entered.Task.WaitAsync(token);
                    await Task.Delay(100, token);
                    Check(!waiting.IsCompleted, "retention waits for MES lease");
                    var committedWhileWaiting = await Task.Run(() => MakeRecord(repository, InspectionStatus.OK), token).WaitAsync(TimeSpan.FromSeconds(3), token);
                    Check(repository.Query(new ResultRepository.Filter(RequestId: committedWhileWaiting.RequestId)).Count == 1, "result lock stays available while retention waits on MES lease");
                }
                _ = await waiting.WaitAsync(token);
                await VerifyRuntimeEnqueueAsync(Path.Combine(root, "Runtime"), receiver, settings, token);
                Console.WriteLine("PASS MES retention: manual pending, closed opt-in gap, real loopback ACK, >1000 outbox, stale preview, payload mismatch, corruption, exact purge, missing history, MES->result lock order");
                return 0;
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        // Use the actual native inspection/commit path, not a fabricated result.
        // Locking one outbox entry injects the real commit-to-enqueue failure.
        private static async Task VerifyRuntimeEnqueueAsync(string root, Receiver receiver, MesSettings settings, CancellationToken token)
        {
            var    results    = new ResultRepository(Path.Combine(root, "Results"));
            var    production = new MesProductionOutbox(root, results);
            var    adapter    = new MesAdapter(root, results);
            byte[] raw        = [.. "P5\n4 2\n65535\n"u8, 4, 0, 4, 1, 4, 2, 4, 3, 0, 0, 0, 0, 0, 0, 0, 0];
            string imagePath  = Path.Combine(root, "runtime-fixture.pgm");
            File.WriteAllBytes(imagePath, raw);
            var tool   = new InspectionTool(Guid.NewGuid(), "MES runtime bright", ToolKind.Bright, true, new Roi(0, 0, 4, 2), 1025, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var recipe = new RecipeRepository(Path.Combine(root, "Recipes")).Publish(new Recipe(Guid.NewGuid(), 1, "MES runtime", "MES-RUNTIME", [tool]), null);
            production.SaveSettings(settings, token);
            var runtime = new Runtime(results, mes: production);
            Check(runtime.State == RuntimeState.Ready, "runtime ready before opt-in");
            async Task<InspectionOutput> Inspect(Runtime target, Guid request, bool persist) => await target.InspectAsync(recipe, imagePath, "MES-" + request.ToString("N"), "RUNTIME-FIXTURE", TimeSpan.FromSeconds(10), token, persist: persist, render: false, requestId: request);

            void CheckNativeResult(InspectionRecord record, ResultRepository repository)
            {
                Check(record.Status == InspectionStatus.NG && record.Frame is { PixelFormat: FramePixelFormat.Mono16 } && record.Tools.Single().Findings.Single().Area == 2 && record.RecipeHash == recipe.Hash && record.SourceHash == ResultFileCodec.Hash(raw) && repository.ReadSource(record.RequestId)!.SequenceEqual(raw), "real native committed inspection");
            }

            void CheckOutbox(InspectionRecord record, MesAdapter target)
            {
                var delivery = target.Get(record.RequestId);
                Check(delivery is { Attempts: 0, Acknowledged: false } && delivery.StationId == settings.StationId && delivery.Endpoint == settings.Endpoint && receiver.Requests(record.RequestId) == 0, "runtime admission is durable and does not send HTTP");
                string entryPath    = Path.Combine(root, "Communication", "MES", "Outbox", record.RequestId.ToString("N") + ".xml");
                var    state        = MesXml.Parse(Convert.FromBase64String(XElement.Load(entryPath).Value), 16 * 1024 * 1024);
                byte[] payloadBytes = Convert.FromBase64String(state.Element("Payload")!.Value);
                var    payload      = MesXml.Parse(payloadBytes, 8 * 1024 * 1024);
                Check(Convert.ToHexString(SHA256.HashData(payloadBytes)) == delivery!.PayloadHash && (string?)payload.Attribute("requestId") == record.RequestId.ToString("N") && payload.Element("RecipeHash")?.Value == recipe.Hash && payload.Element("SourceHash")?.Value == record.SourceHash && payload.Element("Result")?.Value == "NG" && payload.Element("Tools")?.Element("Tool")?.Element("DefectCount")?.Value == "1", "outbox contains actual committed native result");
            }

            Guid beforeId = Guid.NewGuid();

            using(var before = await Inspect(runtime, beforeId, true))
                CheckNativeResult(before.Record, results);
            Check(adapter.Get(beforeId) is null, "persisted runtime result before opt-in is not queued");
            production.SaveSettings(settings with { AutoEnqueueEnabled = true }, token);
            Guid previewId = Guid.NewGuid();

            using(var preview = await Inspect(runtime, previewId, false))
                Check(preview.Record.Status == InspectionStatus.NG && preview.Record.Tools.Single().Findings.Single().Area == 2, "preview actually executes native inspection");
            Check(results.Count(new ResultRepository.Filter()).Total == 1 && adapter.Get(previewId) is null && results.Query(new ResultRepository.Filter(RequestId: previewId)).Count == 0, "persist=false preview neither committed nor enqueued");
            Guid normalId = Guid.NewGuid();

            using(InspectionOutput normal = await Inspect(runtime, normalId, true))
            {
                CheckNativeResult(normal.Record, results);
                CheckOutbox(normal.Record, adapter);
            }

            async Task<InspectionRecord> InjectGap(Runtime target, Guid id)
            {
                string entryLock = Path.Combine(root, "Communication", "MES", "Outbox", id.ToString("N") + ".lock");

                using(FileStream held = new(entryLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    try
                    {
                        using InspectionOutput unexpected = await Inspect(target, id, true);
                        throw new Exception("Runtime accepted a failed mandatory MES admission.");
                    }
                    catch(InvalidOperationException error)
                    {
                        Check(error.InnerException is IOException && error.Message.Contains("MES"), "injected MES enqueue failure surfaced after commit");
                    }
                    Check(target.State == RuntimeState.Faulted && adapter.Get(id) is null, "runtime fails closed when required outbox write fails");
                }
                InspectionRecord committed = results.Query(new ResultRepository.Filter(RequestId: id)).Single();
                CheckNativeResult(committed, results);
                return committed;
            }

            InspectionRecord recoverGap = await InjectGap(runtime, Guid.NewGuid());
            runtime.Recover();
            Check(runtime.State == RuntimeState.Ready, "runtime recovery returns Ready");
            CheckOutbox(recoverGap, adapter);
            InspectionRecord    restartGap         = await InjectGap(runtime, Guid.NewGuid());
            ResultRepository    reopenedResults    = new(Path.Combine(root, "Results"));
            MesProductionOutbox reopenedProduction = new(root, reopenedResults);
            MesAdapter          reopenedAdapter    = new(root, reopenedResults);
            Runtime             restarted          = new(reopenedResults, mes: reopenedProduction);
            Check(restarted.State == RuntimeState.Ready, "runtime constructor recovers committed gap");
            CheckNativeResult(reopenedResults.Query(new ResultRepository.Filter(RequestId: restartGap.RequestId)).Single(), reopenedResults);
            CheckOutbox(restartGap, reopenedAdapter);
            Check(reopenedProduction.Recover(token) == 0 && reopenedResults.Count(new ResultRepository.Filter()).Total == 4 && reopenedAdapter.List().Count == 3 && reopenedAdapter.Get(previewId) is null && reopenedAdapter.Get(beforeId) is null, "restart recovery idempotent and excludes preview/pre-opt-in");
            Console.WriteLine("PASS MES Runtime: real native persist=true automatic admission, persist=false preview isolation, injected post-commit fault, Recover and startup recovery, no HTTP");
        }

        private static async Task<int> RunAsync()
        {
            string root = Path.Combine(Path.GetTempPath(), "VisionPro-MES-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using CancellationTokenSource budget = new(TimeSpan.FromSeconds(30));
            CancellationToken             token  = budget.Token;

            try
            {
                using Receiver   receiver = new();
                MesSettings      settings = new("fixture-station", $"http://127.0.0.1:{receiver.Port}/results", 500, 1, 0);
                MesSettingsStore config   = new(root);
                Check(config.Load() is null, "no implicit settings");
                config.Save(settings);
                Check(config.Load() == settings, "XML settings roundtrip");
                config.Save(settings with { MaxAttempts = 2 });
                Check(config.Load()!.MaxAttempts == 2, "XML settings replace");
                Throws<ArgumentException>(() => config.Save(settings with { Endpoint = "https://example.com/results" }));
                string settingsPath = Path.Combine(root, "Communication", "MES", "Settings.xml");
                string configXml    = File.ReadAllText(settingsPath);
                File.WriteAllText(settingsPath, "<!DOCTYPE x [<!ENTITY e 'bad'>]><x>&e;</x>");
                Throws<XmlException>(() => config.Load());
                File.WriteAllText(settingsPath, configXml.Replace("</MesSettings>", "<StationId>dup</StationId></MesSettings>"));
                Throws<InvalidDataException>(() => config.Load());
                File.WriteAllText(settingsPath, configXml);
                ResultRepository repository = new(Path.Combine(root, "Results"));
                MesAdapter       adapter    = new(root, repository);
                Throws<InvalidOperationException>(() => adapter.EnqueueCommitted(Guid.NewGuid(), settings, token));
                InspectionRecord first   = MakeRecord(repository, InspectionStatus.NG);
                InspectionRecord second  = MakeRecord(repository, InspectionStatus.ERROR);
                InspectionRecord third   = MakeRecord(repository, InspectionStatus.NOT_INSPECTED);
                InspectionRecord fourth  = MakeRecord(repository, InspectionStatus.TIMEOUT);
                MesDelivery      pending = adapter.EnqueueCommitted(first.RequestId, settings, token);
                Check(!pending.Acknowledged && pending.Attempts == 0,                                                                                       "durable queued state");
                Check(adapter.EnqueueCommitted(first.RequestId,                                   settings,                              token) == pending, "same ID queue is idempotent");
                Throws<InvalidOperationException>(() => adapter.EnqueueCommitted(first.RequestId, settings with { StationId = "other" }, token));
                adapter.EnqueueCommitted(second.RequestId, settings, token);
                adapter.EnqueueCommitted(third.RequestId,  settings, token);
                adapter.EnqueueCommitted(fourth.RequestId, settings, token);

                // First accepted payload deliberately loses ACK; the sender must retain it.
                receiver.Next(Reply.DropAfterCommit);
                MesDelivery interrupted = await adapter.DispatchAsync(first.RequestId, settings, token);
                Check(!interrupted.Acknowledged && interrupted.Attempts == 1 && receiver.CommitCount(first.RequestId) == 1, "lost ACK remains pending");
                MesAdapter reopened = new(root, new ResultRepository(Path.Combine(root, "Results")));
                Check(reopened.Get(first.RequestId) == interrupted, "restart restores pending state");
                receiver.Next(Reply.Valid);
                MesDelivery ack = await reopened.DispatchAsync(first.RequestId, settings, token);
                Check(ack.Acknowledged && ack.Attempts   == 2 && ack.AckUtc.HasValue && receiver.CommitCount(first.RequestId) == 1, "retransmission acknowledged without second receiver commit");
                Check(receiver.Requests(first.RequestId) >= 2 && receiver.AllPayloadsEqual(first.RequestId),                        "same idempotency key and exact bytes");
                int requests = receiver.Requests(first.RequestId);
                Check(await reopened.DispatchAsync(first.RequestId, settings, token) == ack && receiver.Requests(first.RequestId) == requests, "acknowledged item never resent");
                Check(reopened.Get(first.RequestId) == ack,                                                                                    "durable ack");
                receiver.Next(Reply.WrongAck);
                MesDelivery wrong = await reopened.DispatchAsync(second.RequestId, settings, token);
                Check(!wrong.Acknowledged && wrong.Attempts == 1 && wrong.LastError.Length > 0, "wrong ACK rejected");
                receiver.Next(Reply.Http500);
                receiver.Next(Reply.Valid);
                MesDelivery recovered = await reopened.DispatchAsync(second.RequestId, settings with { MaxAttempts = 2 }, token);
                Check(recovered.Acknowledged && recovered.Attempts == 3, "bounded retry after HTTP failure");
                Check(receiver.CommitCount(second.RequestId) == 1,       "error result accepted exactly once");
                receiver.Next(Reply.Timeout);
                MesDelivery timeout = await reopened.DispatchAsync(third.RequestId, settings with { TimeoutMilliseconds = 100 }, token);
                Check(!timeout.Acknowledged && timeout.LastError.Contains("逾時"), "timeout keeps pending");
                Throws<InvalidOperationException>(() => reopened.EnqueueCommitted(third.RequestId, settings with { Endpoint = $"http://127.0.0.1:{receiver.Port}/other" }, token));
                await ThrowsAsync<InvalidOperationException>(() => reopened.DispatchAsync(third.RequestId, settings with { Endpoint = $"http://127.0.0.1:{receiver.Port}/other" }, token));
                int before = receiver.Requests(fourth.RequestId);
                await ThrowsAsync<UnauthorizedAccessException>(() => reopened.DispatchAsync(fourth.RequestId, settings, token, _ => throw new UnauthorizedAccessException("revoked")));
                Check(reopened.Get(fourth.RequestId)!.Attempts == 0 && receiver.Requests(fourth.RequestId) == before, "authorization before send");
                receiver.Next(Reply.Valid);
                receiver.Next(Reply.Valid);
                IReadOnlyList<MesDelivery> drained = await reopened.DispatchPendingAsync(settings, 20, token);
                Check(drained.Count                         == 2 && drained.All(x => x.Acknowledged) && reopened.List(pendingOnly: true).Count == 0, "pending batch drains with matching ACKs");
                Check(receiver.CommitCount(third.RequestId) == 1 && receiver.CommitCount(fourth.RequestId)                                     == 1, "all terminal results delivered exactly once");

                // Corruption must never turn a pending/result into an acknowledged message.
                string   path      = Path.Combine(root, "Communication", "MES", "Outbox", first.RequestId.ToString("N") + ".xml");
                string   content   = File.ReadAllText(path);
                XElement envelope  = XElement.Parse(content);
                byte[]   state     = Convert.FromBase64String(envelope.Value);
                string   stateText = Encoding.UTF8.GetString(state);
                Check(stateText.Contains("<Attempts>2</Attempts>", StringComparison.Ordinal), "fixture state");
                envelope.Value = Convert.ToBase64String(Encoding.UTF8.GetBytes(stateText.Replace("<Attempts>2</Attempts>", "<Attempts>9</Attempts>")));
                File.WriteAllText(path, envelope.ToString());
                Throws<InvalidDataException>(() => reopened.Get(first.RequestId));
                File.WriteAllText(path, content);
                Check(reopened.Get(first.RequestId)!.Acknowledged, "restored entry integrity");
                await VerifyProductionAsync(Path.Combine(root, "Production"), receiver, settings, token);
                Console.WriteLine("PASS MesVerification: committed records, XML, durable outbox, exact retry, lost/wrong ACK, HTTP failure, timeout, authorization, idempotent receiver, restart and corruption");
                return 0;
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private static async Task VerifyProductionAsync(string root, Receiver receiver, MesSettings settings, CancellationToken token)
        {
            ResultRepository    repository = new(Path.Combine(root, "Results"));
            MesProductionOutbox production = new(root, repository);
            MesAdapter          adapter    = new(root, repository);
            MesSettingsStore    config     = new(root);
            InspectionRecord    before     = MakeRecord(repository, InspectionStatus.ERROR);
            Check(production.OnCommitted(before, token) is null                && production.Recover(token) == 0,                          "missing configuration defaults to disabled");
            Check(!production.SaveSettings(settings, token).AutoEnqueueEnabled && production.OnCommitted(before.RequestId, token) is null, "saved opt-out remains disabled");
            MesSettings enabled = production.SaveSettings(settings with { AutoEnqueueEnabled = true }, token);
            Check(enabled.AutoEnqueueFromUtc.HasValue && config.Load() == enabled, "persisted UTC opt-in");
            MesSettings same = production.SaveSettings(enabled with { MaxAttempts = 2 }, token);
            Check(same.AutoEnqueueFromUtc == enabled.AutoEnqueueFromUtc, "saving settings preserves start");
            Throws<InvalidOperationException>(() => production.OnCommitted(Guid.NewGuid(), token));
            Check(production.OnCommitted(before,                                           token) is null, "pre-opt-in committed result excluded");
            InspectionRecord first  = MakeRecord(repository, InspectionStatus.ERROR);
            MesDelivery?     queued = production.OnCommitted(first, token);
            Check(queued is { Acknowledged: false, Attempts: 0 } && production.OnCommitted(first.RequestId, token) == queued, "production idempotent local enqueue");
            InspectionRecord crashGap    = MakeRecord(repository, InspectionStatus.NOT_INSPECTED);
            InspectionRecord lockFailure = MakeRecord(repository, InspectionStatus.TIMEOUT);
            string           lockPath    = Path.Combine(root, "Communication", "MES", "Outbox", lockFailure.RequestId.ToString("N") + ".lock");

            using(FileStream locked = new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                Throws<IOException>(() => production.OnCommitted(lockFailure, token));
                Check(repository.Query(new ResultRepository.Filter(RequestId: lockFailure.RequestId)).Count == 1, "enqueue failure propagated without rolling back committed result");
            }
            InspectionRecord more = MakeRecord(repository, InspectionStatus.ERROR);
            Check(adapter.Get(crashGap.RequestId) is null && adapter.Get(lockFailure.RequestId) is null, "commit-to-outbox crash gap fixture");
            MesProductionOutbox restarted = new(root, new ResultRepository(Path.Combine(root, "Results")));
            Check(restarted.Recover(token, pageSize: 2) == 3 && restarted.Recover(token, pageSize: 2) == 0,                                                                                                                     "paged restart recovers only missing records");
            Check(adapter.Get(before.RequestId) is null      && new[] { first, crashGap, lockFailure, more }.All(r => adapter.Get(r.RequestId) is { Attempts: 0, Acknowledged: false } && receiver.Requests(r.RequestId) == 0), "automatic enqueue and recovery perform no network I/O");
            receiver.Next(Reply.Valid);
            MesDelivery ack  = await adapter.DispatchAsync(first.RequestId, enabled, token);
            int         sent = receiver.Requests(first.RequestId);
            Check(ack.Acknowledged && restarted.Recover(token) == 0 && adapter.Get(first.RequestId) == ack && receiver.Requests(first.RequestId) == sent, "recovery preserves ACK and does not resend");
            MesSettings other = settings with { Endpoint = $"http://127.0.0.1:{receiver.Port}/other" };
            Throws<InvalidOperationException>(() => restarted.SaveSettings(other, token));
            InspectionRecord lastGap  = MakeRecord(repository, InspectionStatus.ERROR);
            MesSettings      disabled = restarted.SaveSettings(settings, token);
            Check(!disabled.AutoEnqueueEnabled && disabled.AutoEnqueueFromUtc is null, "explicit disable");
            InspectionRecord disabledRecord = MakeRecord(repository, InspectionStatus.ERROR);
            Check(restarted.OnCommitted(disabledRecord, token) is null, "disabled period excluded");
            Throws<InvalidOperationException>(() => restarted.SaveSettings(other, token));
            Check(config.Load() == disabled && adapter.Get(lastGap.RequestId) is { Acknowledged: false, Attempts: 0 } && adapter.Get(disabledRecord.RequestId) is null, "endpoint change recovers old gaps and preserves destination");

            foreach(InspectionRecord record in new[] { crashGap, lockFailure, more, lastGap })
            {
                receiver.Next(Reply.Valid);
                Check((await adapter.DispatchAsync(record.RequestId, settings, token)).Acknowledged, "manual ACK");
            }
            Check(restarted.SaveSettings(other, token).Endpoint == other.Endpoint, "endpoint change after all ACKs");
            MesSettings reenabled = restarted.SaveSettings(other with { AutoEnqueueEnabled = true }, token);
            Check(reenabled.AutoEnqueueFromUtc > enabled.AutoEnqueueFromUtc, "re-enable creates new UTC interval");
            InspectionRecord final = MakeRecord(repository, InspectionStatus.ERROR);
            Check(restarted.OnCommitted(final, token) is { Attempts: 0 } delivery && delivery.Endpoint == other.Endpoint && restarted.Recover(token) == 0 && adapter.Get(disabledRecord.RequestId) is null && receiver.Requests(final.RequestId) == 0, "re-enable uses new destination without backfill of disabled period");
            Console.WriteLine("PASS MesProductionOutbox: opt-in/disable, stable UTC windows, durable commit gap, fault propagation, paged restart, destination protection, no automatic network");
        }

        private static InspectionRecord MakeRecord(ResultRepository repository, InspectionStatus status, Guid? requestId = null)
        {
            Guid           id        = requestId ?? Guid.NewGuid(), trigger = Guid.NewGuid();
            DateTimeOffset timestamp = DateTimeOffset.UtcNow;
            byte[]?        raw       = null;
            FrameMetadata? frame     = null;

            if(status is InspectionStatus.OK or InspectionStatus.NG)
            {
                using Bitmap       bitmap = new(3, 2);
                using MemoryStream stream = new();
                bitmap.Save(stream, ImageFormat.Png);
                raw = stream.ToArray();
                using VisionImage image = NativeInspector.Open(raw);
                frame = new FrameMetadata("fixture-camera", Guid.NewGuid(), trigger, id, timestamp, FramePixelFormat.Bgr24, image.Width, image.Height, image.Stride);
            }
            ToolResult       tool   = new(Guid.NewGuid(), "尺寸", status, 1, "detail", []) { Measurements                                                                                                                                = [new ImageMeasurement("寬度", 1.25, "mm")] };
            InspectionRecord record = new(id, "SN,中文", "LOT-1", timestamp, Guid.NewGuid(), 1, "recipe-hash", "private-local-source.png", raw is null ? "" : ResultFileCodec.Hash(raw), status, 2, "result\r\ntext", [tool]) { CameraId = "fixture-camera", TriggerId = trigger, Frame = frame };
            repository.Insert(record, raw, null);
            return record;
        }

        private static void Check(bool value, string name)
        {
            if(!value)
            {
                throw new InvalidOperationException("MES verification failed: " + name);
            }
        }

        private static void Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
            }
            catch(T)
            {
                return;
            }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
        {
            try
            {
                await action();
            }
            catch(T)
            {
                return;
            }
            throw new InvalidOperationException("Expected " + typeof(T).Name);
        }

        private enum Reply
        {
            Valid,
            DropAfterCommit,
            WrongAck,
            Http500,
            Timeout,
        }

        private sealed class Receiver : IDisposable
        {
            private readonly Task                           _accept;
            private readonly Dictionary<Guid, string>       _committed = new();
            private readonly object                         _gate      = new();
            private readonly List<Task>                     _handlers  = new();
            private readonly TcpListener                    _listener  = new(IPAddress.Loopback, 0);
            private readonly Dictionary<Guid, List<byte[]>> _received  = new();
            private readonly Queue<Reply>                   _replies   = new();
            private readonly CancellationTokenSource        _stop      = new();

            internal Receiver()
            {
                _listener.Start();
                _accept = AcceptAsync();
            }

            internal int Port { get => ((IPEndPoint)_listener.LocalEndpoint).Port; }

            public void Dispose()
            {
                _stop.Cancel();
                _listener.Stop();
                _accept.GetAwaiter().GetResult();
                Task.WhenAll(_handlers).GetAwaiter().GetResult();
                _stop.Dispose();
            }

            internal void Next(Reply reply)
            {
                lock(_gate)
                {
                    _replies.Enqueue(reply);
                }
            }

            internal int CommitCount(Guid id)
            {
                lock(_gate)
                {
                    return _committed.ContainsKey(id) ? 1 : 0;
                }
            }

            internal int Requests(Guid id)
            {
                lock(_gate)
                {
                    return _received.TryGetValue(id, out List<byte[]>? l) ? l.Count : 0;
                }
            }

            internal bool AllPayloadsEqual(Guid id)
            {
                lock(_gate)
                {
                    return _received[id].All(x => x.SequenceEqual(_received[id][0]));
                }
            }

            private async Task AcceptAsync()
            {
                try
                {
                    while(!_stop.IsCancellationRequested)
                    {
                        TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);

                        lock(_gate)
                        {
                            _handlers.Add(HandleAsync(client));
                        }
                    }
                }
                catch(OperationCanceledException) when(_stop.IsCancellationRequested)
                {
                }
                catch(SocketException) when(_stop.IsCancellationRequested)
                {
                }
            }

            private async Task HandleAsync(TcpClient client)
            {
                using(client)
                {
                    try
                    {
                        using NetworkStream stream = client.GetStream();
                        string              head   = await ReadHeaders(stream, _stop.Token);
                        string[]            lines  = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                        Check(lines[0] == "POST /results HTTP/1.1", "actual HTTP request path");
                        Dictionary<string, string> headers = lines.Skip(1).ToDictionary(l => l[..l.IndexOf(':')], l => l[(l.IndexOf(':') + 1)..].Trim(), StringComparer.OrdinalIgnoreCase);
                        int                        length  = int.Parse(headers["Content-Length"], CultureInfo.InvariantCulture);
                        Check(length is > 0 and < 1024 * 1024, "HTTP payload size");
                        byte[] bytes = new byte[length];
                        await stream.ReadExactlyAsync(bytes, _stop.Token);
                        string   hash = Convert.ToHexString(SHA256.HashData(bytes));
                        XElement xml  = MesXml.Parse(bytes, 1024 * 1024);
                        Guid     id   = Guid.ParseExact((string)xml.Attribute("requestId")!, "N");
                        Check((string)xml.Attribute("stationId")! == "fixture-station" && headers["Idempotency-Key"] == "fixture-station/" + id.ToString("N") && headers["X-Payload-SHA256"] == hash && xml.Element("Serial")?.Value == "SN,中文" && xml.Element("Tools")?.Element("Tool")?.Element("Measurements")?.Element("Measurement")?.Element("Value")?.Value == "1.25" && !Encoding.UTF8.GetString(bytes).Contains("private-local-source.png", StringComparison.Ordinal), "MES payload identity/data minimization");
                        Reply reply;

                        lock(_gate)
                        {
                            if(!_received.TryGetValue(id, out List<byte[]>? list))
                            {
                                _received.Add(id, list = []);
                            }
                            list.Add(bytes);
                            reply = _replies.Count == 0 ? Reply.Http500 : _replies.Dequeue();

                            if(reply is Reply.Valid or Reply.DropAfterCommit or Reply.WrongAck)
                            {
                                if(_committed.TryGetValue(id, out string? existing))
                                {
                                    Check(existing == hash, "idempotency hash conflict");
                                }
                                else
                                {
                                    _committed.Add(id, hash);
                                }
                            }
                        }

                        if(reply == Reply.DropAfterCommit)
                        {
                            return;
                        }

                        if(reply == Reply.Timeout)
                        {
                            await Task.Delay(2000, _stop.Token);
                            return;
                        }

                        if(reply == Reply.Http500)
                        {
                            await stream.WriteAsync("HTTP/1.1 500 Server Error\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), _stop.Token);
                            return;
                        }
                        XElement ack      = new("MesAck", new XAttribute("version", 1), new XAttribute("requestId", (reply == Reply.WrongAck ? Guid.NewGuid() : id).ToString("N")), new XAttribute("sha256", hash), new XAttribute("status", "Accepted"));
                        byte[]   body     = MesXml.Encode(ack);
                        byte[]   response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/xml\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(response, _stop.Token);
                        await stream.WriteAsync(body,     _stop.Token);
                    }
                    catch(OperationCanceledException) when(_stop.IsCancellationRequested)
                    {
                    }
                    catch(IOException)
                    {
                    } // sender may time out and close its local socket
                }
            }

            private static async Task<string> ReadHeaders(Stream stream, CancellationToken token)
            {
                using MemoryStream buffer = new();
                byte[]             next   = new byte[1];

                while(buffer.Length < 8192)
                {
                    await stream.ReadExactlyAsync(next, token);
                    buffer.WriteByte(next[0]);

                    if(buffer.Length >= 4 && buffer.GetBuffer().AsSpan((int)buffer.Length - 4, 4).SequenceEqual("\r\n\r\n"u8))
                    {
                        return Encoding.ASCII.GetString(buffer.ToArray());
                    }
                }
                throw new InvalidDataException("HTTP fixture headers too long");
            }
        }
    }
}
