using Opc.Ua;
using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Security.Cryptography;

namespace VisionPro
{
    internal static class OpcUaVerification
    {
        internal static void Run(string root) => Task.Run(() => RunAsync(root)).GetAwaiter().GetResult();

        internal static async Task RunAsync(string root)
        {
            string directory = Path.Combine(root, "opcua-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            using var         deadline   = new CancellationTokenSource(TimeSpan.FromSeconds(85));
            CancellationToken token      = deadline.Token;
            string            journal    = Path.Combine(directory, "journal");
            Guid              station    = Guid.NewGuid();
            int               executions = 0, authorized = 1;
            var               entered    = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var               release    = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task<InspectionProtocolResult> Inspect(Guid id, ushort sequence, CancellationToken ct)
            {
                Interlocked.Increment(ref executions);

                if(sequence == 1)
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(ct).ConfigureAwait(false);
                }

                if(sequence == 3)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                }

                if(sequence == 4)
                {
                    return new InspectionProtocolResult(Guid.NewGuid(), InspectionStatus.OK, "wrong id");
                }
                return new InspectionProtocolResult(id, sequence == 2 ? InspectionStatus.NG : InspectionStatus.OK, "fixture");
            }

            OpcUaLoopbackServer Create() => new(journal, station, Inspect, TimeSpan.FromSeconds(3), () => Volatile.Read(ref authorized) == 1);

            await using(OpcUaLoopbackServer server = Create())
            {
                await server.StartAsync(token).ConfigureAwait(false);
                OpcUaLoopbackServer.VerifyLoopbackListener(server.Port);
                await using OpcUaLoopbackClient client = await OpcUaLoopbackClient.ConnectAsync(server, token).ConfigureAwait(false);
                State(await client.ReadAsync(token).ConfigureAwait(false), 0, ready: true);
                await Reject(() => client.TriggerAsync(0, token), StatusCodes.BadOutOfRange);
                await Reject(() => client.TriggerAsync(2, token), StatusCodes.BadOutOfRange);
                await Reject(() => client.AckAsync(1, token),     StatusCodes.BadOutOfRange);
                await Reject(() => client.WriteAsync("Ready", 1, token));
                await client.TriggerAsync(1, token).ConfigureAwait(false);
                await entered.Task.WaitAsync(token).ConfigureAwait(false);

                try
                {
                    State(await client.ReadAsync(token).ConfigureAwait(false), 1, busy: true);
                    await client.TriggerAsync(1, token).ConfigureAwait(false);
                    await Reject(() => client.TriggerAsync(2, token), StatusCodes.BadInvalidState);
                    await Reject(() => client.AckAsync(1, token),     StatusCodes.BadInvalidState);
                    Require(executions == 1, "Busy 重跑。");

                    // A durable claim exists before execution finishes.
                    Require(InspectionRequestJournal.ReadOnlyEvidence(journal, RequestId(station, 1)) is { Reply: null }, "未先持久化請求。");
                }
                finally
                {
                    release.TrySetResult();
                }
                State(await WaitDone(client, token).ConfigureAwait(false), 1, done: true, ok: true);
                await client.TriggerAsync(1, token).ConfigureAwait(false);
                await Reject(() => client.TriggerAsync(2, token), StatusCodes.BadInvalidState);
                Require(executions == 1, "未 ACK 重跑。");
            }

            // Restart retains the unacknowledged terminal result and station sequence.
            await using(OpcUaLoopbackServer server = Create())
            {
                await server.StartAsync(token).ConfigureAwait(false);
                await using OpcUaLoopbackClient client = await OpcUaLoopbackClient.ConnectAsync(server, token).ConfigureAwait(false);
                State(await client.ReadAsync(token).ConfigureAwait(false), 1, done: true, ok: true);
                await client.TriggerAsync(1, token).ConfigureAwait(false);
                await client.AckAsync(1, token).ConfigureAwait(false);
                await client.AckAsync(1, token).ConfigureAwait(false);
                State(await client.ReadAsync(token).ConfigureAwait(false), 1, ready: true, ack: true);
                Require(InspectionRequestJournal.ReadOnlyEvidence(journal, RequestId(station, 1)) is { Acknowledged: true }, "ACK 未持久化。");
                await client.TriggerAsync(1, token).ConfigureAwait(false);
                Require(executions == 1, "重啟去重失敗。");
                Volatile.Write(ref authorized, 0);
                await Reject(() => client.TriggerAsync(2, token), StatusCodes.BadUserAccessDenied);
                Require(!(await client.ReadAsync(token).ConfigureAwait(false)).Ready, "撤權仍 Ready。");
                Volatile.Write(ref authorized, 1);
                await client.TriggerAsync(2, token).ConfigureAwait(false);
                State(await WaitDone(client, token).ConfigureAwait(false), 2, done: true, ng: true);
                await Reject(() => client.AckAsync(1, token), StatusCodes.BadOutOfRange);
                await client.AckAsync(2, token).ConfigureAwait(false);
                await client.TriggerAsync(3, token).ConfigureAwait(false);
                State(await WaitDone(client, token).ConfigureAwait(false), 3, done: true, error: true);
                await client.AckAsync(3, token).ConfigureAwait(false);
                await client.TriggerAsync(4, token).ConfigureAwait(false);
                State(await WaitDone(client, token).ConfigureAwait(false), 4, done: true, error: true);
                await client.AckAsync(4, token).ConfigureAwait(false);
                Require(executions == 4, "檢測次數錯誤。");
            }

            // Reproduce a crash after the next durable claim but before terminal commit.
            using(InspectionRequestJournal evidence = new(journal))
            {
                evidence.Claim(RequestId(station, 5), $"OpcUaLoopback/1/{station:N}/5");
            }

            await using(OpcUaLoopbackServer server = Create())
            {
                await server.StartAsync(token).ConfigureAwait(false);
                await using OpcUaLoopbackClient client = await OpcUaLoopbackClient.ConnectAsync(server, token).ConfigureAwait(false);
                State(await client.ReadAsync(token).ConfigureAwait(false), 5, done: true, error: true);
                await client.TriggerAsync(5, token).ConfigureAwait(false);
                Require(executions == 4, "中斷工件不應重跑。");
                await client.AckAsync(5, token).ConfigureAwait(false);
                State(await client.ReadAsync(token).ConfigureAwait(false), 5, ready: true, ack: true);
            }
            await VerifyRuntimeAsync(directory, token).ConfigureAwait(false);
            Console.WriteLine("PASS OPC UA real localhost sessions, sequence/ACK, durable claim, restart, de-duplication, denial, timeout, mismatch, interrupted recovery and non-production Runtime");
        }

        private static Guid RequestId(Guid station, ushort sequence)
        {
            Span<byte> bytes = stackalloc byte[19];
            bytes[0] = 0x55;
            station.TryWriteBytes(bytes[1..]);
            BinaryPrimitives.WriteUInt16BigEndian(bytes[17..], sequence);
            return new Guid(SHA256.HashData(bytes).AsSpan(0, 16));
        }

        private static async Task VerifyRuntimeAsync(string directory, CancellationToken token)
        {
            string image = Path.Combine(directory, "fixture.png");

            using(Bitmap bitmap = new(32, 32))
            {
                using(Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.Black);
                }
                bitmap.Save(image, ImageFormat.Png);
            }
            InspectionTool   tool       = new(Guid.NewGuid(), "Bright", ToolKind.Bright, true, null, 200, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            PublishedRecipe  recipe     = new RecipeRepository(Path.Combine(directory, "recipes")).Publish(new Recipe(Guid.NewGuid(), 1, "OPCUA", "TEST", [tool]), null);
            ResultRepository repository = new(Path.Combine(directory, "results"));
            Runtime          runtime    = new(repository);

            await using OpcUaLoopbackServer server = new(Path.Combine(directory, "runtime-journal"), Guid.NewGuid(), async (id, seq, ct) =>
            {
                using InspectionOutput output = await runtime.InspectAsync(recipe, image, $"OPCUA-{seq}", "TEST", TimeSpan.FromSeconds(5), ct, persist: false, render: false, actor: "fixture", requestId: id).ConfigureAwait(false);
                return new InspectionProtocolResult(output.Record.RequestId, output.Record.Status, output.Record.Detail);
            }, TimeSpan.FromSeconds(8), () => true, () => runtime.State);
            await server.StartAsync(token).ConfigureAwait(false);
            await using OpcUaLoopbackClient client = await OpcUaLoopbackClient.ConnectAsync(server, token).ConfigureAwait(false);
            await client.TriggerAsync(1, token).ConfigureAwait(false);
            State(await WaitDone(client, token).ConfigureAwait(false), 1, done: true, ok: true);
            await client.AckAsync(1, token).ConfigureAwait(false);
            Require(repository.Count(new ResultRepository.Filter()).Total == 0, "模擬檢測不得寫入量產。");
        }

        internal static void VerifyUi(string root)
        {
            string directory = Path.Combine(root, "opcua-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            InspectionTool            tool   = new(Guid.NewGuid(), "Bright", ToolKind.Bright, true, null, 200, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            PublishedRecipe           recipe = new RecipeRepository(Path.Combine(directory, "recipes")).Publish(new Recipe(Guid.NewGuid(), 1, "OPCUA", "TEST", [tool]), null);
            using OpcUaLoopbackDialog form   = new(Path.Combine(directory, "journal"), recipe, new Runtime(new ResultRepository(Path.Combine(directory, "results"))), TimeSpan.FromSeconds(5), () => true, (_, _, _) => { }, "fixture");

            foreach(string name in new[] { "_choose", "_start", "_stop", "_refresh", "_trigger", "_ack", "_port", "_registerText" })
            {
                Require(form.Controls.Find(name, true).Length == 1, "缺少固定控制項：" + name);
            }
            Require(form.Text.Contains("OPC UA", StringComparison.Ordinal), "資源未載入。");
            Console.WriteLine("PASS OPC UA Designer/resx UI construction");
        }

        private static async Task<OpcUaLoopbackServer.Handshake> WaitDone(OpcUaLoopbackClient client, CancellationToken token)
        {
            while(true)
            {
                OpcUaLoopbackServer.Handshake state = await client.ReadAsync(token).ConfigureAwait(false);

                if(state.Done)
                {
                    return state;
                }

                if(state.Error && !state.Busy)
                {
                    throw new InvalidOperationException("UA fault without terminal result");
                }
                await Task.Delay(30, token).ConfigureAwait(false);
            }
        }

        private static void State(OpcUaLoopbackServer.Handshake actual, ushort sequence, bool ready = false, bool busy = false, bool done = false, bool ok = false, bool ng = false, bool error = false, bool ack = false)
        {
            bool[] expected = [ready, busy, done, ok, ng, error, ack];
            Require(actual.Sequence == sequence && actual.Flags.SequenceEqual(expected), $"交握不符：#{actual.Sequence} [{string.Join(',', actual.Flags)}], expected #{sequence} [{string.Join(',', expected)}]");
        }

        private static async Task Reject(Func<Task> action, StatusCode? code = null)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch(ServiceResultException ex) when(code is null || ex.StatusCode == code.Value)
            {
                return;
            }
            throw new InvalidOperationException("UA 不合法寫入未拒絕。");
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
