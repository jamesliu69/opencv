using System.Net;
using System.Net.Sockets;
using System.Text;

namespace VisionPro;

/// <summary>實際本機 TCP 與 XML 持久化請求日誌，使用可預測的測試回呼。</summary>
internal static class CommunicationVerification
{
    internal static async Task RunAsync(string root)
    {
        string directory = Path.Combine(root, "communication-" + Guid.NewGuid().ToString("N"));
        string sources = Path.Combine(directory, "sources");
        Directory.CreateDirectory(sources);
        foreach (string file in new[] { "good.png", "bad.png", "slow.png", "timeout.png", "disconnect.png" })
            File.WriteAllText(Path.Combine(sources, file), file);
        string journal = Path.Combine(directory, "Requests");
        Guid recipeId = Guid.NewGuid();
        int executions = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnectedEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnectedRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<InspectionProtocolResult> Inspect(InspectionProtocolRequest request, string source, CancellationToken token)
        {
            Interlocked.Increment(ref executions);
            Require(File.ReadAllText(source) == request.Filename, "wrong source file");
            switch (request.Filename)
            {
                case "slow.png":
                    entered.TrySetResult();
                    await release.Task.WaitAsync(token).ConfigureAwait(false);
                    break;
                case "disconnect.png":
                    disconnectedEntered.TrySetResult();
                    await disconnectedRelease.Task.WaitAsync(token).ConfigureAwait(false);
                    break;
                case "timeout.png":
                    await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
                    break;
            }
            return new(Guid.NewGuid(), request.Filename == "bad.png" ? InspectionStatus.NG : InspectionStatus.OK,
                request.Filename);
        }

        InspectionProtocolRequest Request(string file) =>
            InspectionProtocolRequest.Inspect(Guid.NewGuid(), "SERIAL", "LOT", recipeId, 1, file);
        LoopbackInspectionServer CreateServer() => new(sources, journal, recipeId, 1, Inspect, TimeSpan.FromSeconds(3));
        var request = Request("good.png");
        InspectionProtocolReply first;
        var timedOut = Request("timeout.png");
        InspectionProtocolReply timedReply;
        var disconnected = Request("disconnect.png");
        InspectionProtocolReply disconnectedReply;
        var interrupted = Request("good.png");
        using var total = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await using (var server = CreateServer())
        {
            server.Start();
            var client = new LoopbackInspectionClient(server.Port, TimeSpan.FromSeconds(10));
            Task<InspectionProtocolReply> Send(InspectionProtocolRequest r) => client.ExchangeAsync(r, total.Token);
            Require((await Send(InspectionProtocolRequest.Status()).ConfigureAwait(false)).State == "Ready", "initial Ready");
            first = await Send(request).ConfigureAwait(false);
            Require(first is { State: "Done", Result.Status: InspectionStatus.OK } && executions == 1, "actual result");
            Require(await Send(request).ConfigureAwait(false) == first && executions == 1, "exact duplicate");
            Require((await Send(request with { Serial = "CHANGED" }).ConfigureAwait(false)).Error == "DuplicateRequestContentMismatch",
                "changed duplicate rejected");
            var ack = await Send(InspectionProtocolRequest.Ack(request.RequestId)).ConfigureAwait(false);
            Require(ack == (first with { Acknowledged = true }), "ACK result");
            Require(await Send(InspectionProtocolRequest.Ack(request.RequestId)).ConfigureAwait(false) == ack, "idempotent ACK");
            Require(await Send(request).ConfigureAwait(false) == first, "ACK must not mutate original replay");
            Require((await Send(InspectionProtocolRequest.Ack(Guid.NewGuid())).ConfigureAwait(false)).Error == "UnknownRequestId", "unknown ACK");
            Require((await Send(Request("bad.png")).ConfigureAwait(false)) is { State: "Done", Result.Status: InspectionStatus.NG },
                "NG is a completed inspection");

            var slow = Request("slow.png");
            Task<InspectionProtocolReply> running = Send(slow);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(2), total.Token).ConfigureAwait(false);
                Require((await Send(InspectionProtocolRequest.Status()).ConfigureAwait(false)).State == "Busy", "status Busy");
                Require((await Send(slow).ConfigureAwait(false)).State == "Busy", "same request pending");
                Require((await Send(slow with { Lot = "CHANGED" }).ConfigureAwait(false)).Error == "DuplicateRequestContentMismatch",
                    "changed pending duplicate");
                Require((await Send(Request("good.png")).ConfigureAwait(false)).State == "Busy", "concurrent work must not queue");
                Require((await Send(InspectionProtocolRequest.Ack(slow.RequestId)).ConfigureAwait(false)).State == "Busy", "pending ACK");
                Require(executions == 3, "concurrent requests executed");
            }
            finally { release.TrySetResult(); }
            Require((await running.ConfigureAwait(false)).State == "Done", "slow completed");

            timedReply = await Send(timedOut).ConfigureAwait(false);
            Require(timedReply is { State: "Error", Error: "InspectionTimeout", Result: null }, "timeout must not pass");
            Require(await Send(timedOut).ConfigureAwait(false) == timedReply && executions == 4, "timeout replay");

            var impatient = new LoopbackInspectionClient(server.Port, TimeSpan.FromMilliseconds(500));
            Task<InspectionProtocolReply> abandoned = impatient.ExchangeAsync(disconnected, total.Token);
            try
            {
                await disconnectedEntered.Task.WaitAsync(TimeSpan.FromSeconds(2), total.Token).ConfigureAwait(false);
                try
                {
                    await abandoned.ConfigureAwait(false);
                    throw new InvalidOperationException("client deadline not enforced");
                }
                catch (TimeoutException) { }
                Require((await Send(disconnected).ConfigureAwait(false)).State == "Busy", "disconnect cancelled accepted work");
            }
            finally { disconnectedRelease.TrySetResult(); }
            do
            {
                disconnectedReply = await Send(disconnected).ConfigureAwait(false);
                if (disconnectedReply.State == "Busy") await Task.Delay(10, total.Token).ConfigureAwait(false);
            } while (disconnectedReply.State == "Busy");
            Require(disconnectedReply.State == "Done" && executions == 5, "disconnected result must replay");

            foreach (string file in new[] { "../good.png", "..\\good.png", "C:\\good.png", "good.png:stream", "NUL.png", "missing.png" })
                Require((await Send(Request(file)).ConfigureAwait(false)).State == "Error", "unsafe/missing source accepted: " + file);
            var wrongRecipe = await Send(Request("good.png") with { RecipeVersion = 2 }).ConfigureAwait(false);
            Require(wrongRecipe is { State: "Error", Error: "SelectedRecipeMismatch", Result: null },
                $"wrong recipe reply: {wrongRecipe.State}/{wrongRecipe.Error}");
            Require((await Send(request with { Version = 2 }).ConfigureAwait(false)).Error == "UnsupportedVersion", "version accepted");
            Require(executions == 5, "invalid requests executed");

            foreach (string malformed in new[] { "{not-json}\n", new string('x', InspectionProtocol.MaxMessageBytes + 1) + "\n",
                "{\"version\":1,\"version\":1}\n" })
            {
                using var socket = new TcpClient(AddressFamily.InterNetwork);
                await socket.ConnectAsync(IPAddress.Loopback, server.Port, total.Token).ConfigureAwait(false);
                using var stream = socket.GetStream();
                await stream.WriteAsync(Encoding.UTF8.GetBytes(malformed), total.Token).ConfigureAwait(false);
                socket.Client.Shutdown(SocketShutdown.Send);
                var error = await InspectionProtocol.ReadAsync<InspectionProtocolReply>(stream, total.Token).ConfigureAwait(false);
                Require(error is { State: "Error", Error: "InvalidMessage" }, "malformed input accepted");
            }
            Require((await Send(InspectionProtocolRequest.Status()).ConfigureAwait(false)).State == "Ready", "service not recovered after malformed input");
        }

        // Simulate a process interruption after the durable claim but before terminal commit.
        using (var pending = new InspectionRequestJournal(journal))
            pending.Claim(interrupted.RequestId, System.Text.Json.JsonSerializer.Serialize(interrupted, VisionJson.Options));

        await using (var restarted = CreateServer())
        {
            restarted.Start();
            var client = new LoopbackInspectionClient(restarted.Port, TimeSpan.FromSeconds(10));
            Task<InspectionProtocolReply> Send(InspectionProtocolRequest r) => client.ExchangeAsync(r, total.Token);
            Require(await Send(request).ConfigureAwait(false) == first, "restart lost original reply");
            Require((await Send(InspectionProtocolRequest.Ack(request.RequestId)).ConfigureAwait(false)).Acknowledged, "restart lost ACK");
            Require(await Send(timedOut).ConfigureAwait(false) == timedReply, "restart lost timeout");
            Require(await Send(disconnected).ConfigureAwait(false) == disconnectedReply, "restart lost disconnected reply");
            var interruptedReply = await Send(interrupted).ConfigureAwait(false);
            Require(interruptedReply.State == "Error" && interruptedReply.Error!.StartsWith("Interrupted", StringComparison.Ordinal),
                "pending crash claim reexecuted");
            Require(await Send(interrupted).ConfigureAwait(false) == interruptedReply && executions == 5, "crash replay executed");
        }
        using (var persisted = new InspectionRequestJournal(journal))
        {
            Require(persisted.Find(request.RequestId) is { Acknowledged: true }, "ACK not persisted");
            Require(persisted.Find(interrupted.RequestId)?.Reply is { State: "Error" }, "interruption not persisted");
        }
        string corrupted = Path.Combine(journal, request.RequestId.ToString("N") + ".xml");
        File.WriteAllText(corrupted, "<Journal version=\"1\" sha256=\"invalid\">YWJj</Journal>");
        try
        {
            using var invalid = new InspectionRequestJournal(journal);
            throw new InvalidOperationException("Corrupted journal accepted");
        }
        catch (InvalidDataException) { }
        if (OperatingSystem.IsWindows()) await VerifyJournalLocksAsync(directory).ConfigureAwait(false);
    }

    private static async Task VerifyJournalLocksAsync(string root)
    {
        string directory = Path.Combine(root, "locked-journal");
        Guid temporaryId = Guid.NewGuid(), permanentId = Guid.NewGuid();
        var reply = new InspectionProtocolReply(1, temporaryId, "Done", new(temporaryId, InspectionStatus.OK, "lock test"), null, false);
        string EntryPath(Guid id) => Path.Combine(directory, id.ToString("N") + ".xml");
        using (var journal = new InspectionRequestJournal(directory))
        {
            journal.Claim(temporaryId, "temporary-lock");
            using (var held = new FileStream(EntryPath(temporaryId), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var release = Task.Run(async () => { await Task.Delay(300).ConfigureAwait(false); held.Dispose(); });
                try { journal.Complete(temporaryId, reply); }
                finally { await release.ConfigureAwait(false); }
            }
            Require(journal.Find(temporaryId)?.Reply == reply && journal.Acknowledge(temporaryId),
                "temporary sharing lock did not recover");
            journal.Claim(permanentId, "persistent-lock");
            using (var held = new FileStream(EntryPath(permanentId), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                bool blocked = false;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try { journal.Complete(permanentId, reply with { RequestId = permanentId, Result = new(permanentId, InspectionStatus.OK, "blocked") }); }
                catch (Exception error) when (AtomicFileMutation.IsTransientWindowsLock(error)) { blocked = true; }
                Require(blocked && clock.Elapsed < TimeSpan.FromSeconds(8) && journal.Find(permanentId)?.Reply is null,
                    "persistent sharing lock must fail closed and preserve the claim");
            }
        }
        using var recovered = new InspectionRequestJournal(directory);
        Require(recovered.Find(temporaryId) is { Acknowledged: true, Reply: not null } &&
            recovered.Find(permanentId)?.Reply is { State: "Error", Result: null } failed &&
            failed.Error!.StartsWith("Interrupted", StringComparison.Ordinal), "journal lock recovery replay mismatch");
        Require(Directory.EnumerateFiles(directory, "*.interrupted").Any(), "failed terminal evidence was not retained");
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException("Communication verification: " + detail);
    }
}
