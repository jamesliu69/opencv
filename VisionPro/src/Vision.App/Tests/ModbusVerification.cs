using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using static VisionPro.ModbusLoopbackServer;

namespace VisionPro
{
    internal static class ModbusVerification
    {
        internal static void Run(string root) => RunAsync(root).GetAwaiter().GetResult();

        internal static async Task RunAsync(string root)
        {
            string directory = Path.Combine(root, "modbus-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string            journal    = Path.Combine(directory, "journal");
            Guid              station    = Guid.NewGuid();
            int               executions = 0;
            var               entered    = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var               release    = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var         total      = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            CancellationToken token      = total.Token;

            async Task<InspectionProtocolResult> Inspect(Guid id, ushort sequence, CancellationToken cancellation)
            {
                Interlocked.Increment(ref executions);

                switch(sequence)
                {
                    case 1:
                        entered.TrySetResult();
                        await release.Task.WaitAsync(cancellation).ConfigureAwait(false);
                        return new InspectionProtocolResult(id, InspectionStatus.OK, "known OK");
                    case 2:
                        return new InspectionProtocolResult(id, InspectionStatus.NG, "known NG");
                    case 3:
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation).ConfigureAwait(false);
                        throw new InvalidOperationException("unreachable");
                    case 4:
                        return new InspectionProtocolResult(Guid.NewGuid(), InspectionStatus.OK, "mismatched result");
                    case 5:
                        return new InspectionProtocolResult(id, InspectionStatus.ERROR, "known error");
                    default:
                        return new InspectionProtocolResult(id, InspectionStatus.OK, "OK");
                }
            }

            ModbusLoopbackServer Create()                            => new(journal, station, Inspect, TimeSpan.FromSeconds(3));
            ModbusLoopbackClient Client(ModbusLoopbackServer server) => new(server.Port, TimeSpan.FromSeconds(5));
            async Task<ushort[]> Read(ModbusLoopbackClient   c)      => await c.ReadAsync(0, RegisterCount, token).ConfigureAwait(false);

            await using(ModbusLoopbackServer server = Create())
            {
                server.Start();
                ModbusLoopbackClient client = Client(server);
                AssertState(await Read(client), 0, ready: true);
                await Reject(() => client.TriggerAsync(2, token),                     3);
                await Reject(() => client.TriggerAsync(0, token),                     3);
                await Reject(() => client.WriteAsync(Ready, 1, token),                2);
                await Reject(() => client.ReadAsync(9, 2, token),                     2);
                await Reject(() => client.WriteMultipleAsync(Trigger, [1, 1], token), 2);
                await Reject(() => client.AcknowledgeAsync(1, token),                 3);

                // 用原始 TCP 封包測試 MBAP、例外 PDU、分段傳輸及截斷 PDU，不共用服務端編碼器。
                using(TcpClient socket = await Connect(server.Port, token))
                {
                    using(NetworkStream stream = socket.GetStream())
                    {
                        byte[] request = Adu(0x1234, [0x03, 0, 0, 0, 1]);
                        await stream.WriteAsync(request.AsMemory(0, 3), token);
                        await stream.WriteAsync(request.AsMemory(3),    token);
                        Require((await RawRead(stream, token)).SequenceEqual(Adu(0x1234, [0x03, 2, 0, 1])), "MBAP 或分段傳輸錯誤");
                        await stream.WriteAsync(Adu(0x2345, [0x04, 0, 0, 0, 1]), token);
                        Require((await RawRead(stream, token)).SequenceEqual(Adu(0x2345, [0x84, 1])), "非法 function 未回 exception 01");
                        await stream.WriteAsync(Adu(0x3456, [0x06, 0, 8]), token);
                        Require((await RawRead(stream, token)).SequenceEqual(Adu(0x3456, [0x86, 3])), "短 PDU 未回 exception 03");
                        await stream.WriteAsync(Adu(0x4567, [0x10, 0, 8, 0, 1, 1, 1]), token);
                        Require((await RawRead(stream, token)).SequenceEqual(Adu(0x4567, [0x90, 3])), "不一致 byte count 未拒絕");
                    }
                }

                foreach(byte[] malformed in new byte[][]
                {
                    [0, 1, 0],                            // 截斷 MBAP
                    [0, 1, 0, 0, 0, 6, 1, 6, 0, 8],       // 宣告完整寫入，實際截斷
                    [0, 1, 0, 1, 0, 6, 1, 6, 0, 8, 0, 1], // protocol ID 非零
                    [0, 1, 0, 0, 0, 1, 1],                // 無 PDU
                    [0, 1, 0, 0, 1, 0, 1],                // 超過 ADU 上限
                    [0, 1, 0, 0, 0, 6, 2, 6, 0, 8, 0, 1], // 非指定 Unit
                })
                {
                    using TcpClient     socket = await Connect(server.Port, token);
                    using NetworkStream stream = socket.GetStream();
                    await stream.WriteAsync(malformed, token);
                    socket.Client.Shutdown(SocketShutdown.Send);

                    try
                    {
                        Require(await stream.ReadAsync(new byte[1], token) == 0, "無效 MBAP 回覆了有效資料");
                    }
                    catch(IOException ex) when(ex.InnerException is SocketException)
                    {
                    }
                }
                Require(executions == 0, "無效封包造成檢測執行");

                // 已送達的 Trigger 後立即斷線；不得取消工件或遺失未 ACK 結果。
                using(TcpClient socket = await Connect(server.Port, token))
                {
                    using(NetworkStream stream = socket.GetStream())
                    {
                        await stream.WriteAsync(Adu(0x5000, [6, 0, 8, 0, 1]), token);
                        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
                    }
                }

                try
                {
                    AssertState(await Read(client), 1, busy: true);
                    await client.TriggerAsync(1, token);
                    await Reject(() => client.TriggerAsync(2, token),     6);
                    await Reject(() => client.AcknowledgeAsync(1, token), 6);
                    Require(executions == 1, "Busy 重複或未 ACK 觸發造成重跑");
                }
                finally
                {
                    release.TrySetResult();
                }
                AssertState(await WaitDone(client, token), 1, done: true, ok: true);
                await client.TriggerAsync(1, token);
                await Reject(() => client.TriggerAsync(2, token),     6);
                await Reject(() => client.AcknowledgeAsync(2, token), 3);
                Require(executions == 1, "未 ACK 結果遺失或重複執行");
            }

            // 重啟時保留未確認結果；相同序號仍不執行。
            await using(ModbusLoopbackServer server = Create())
            {
                server.Start();
                ModbusLoopbackClient client = Client(server);
                AssertState(await Read(client), 1, done: true, ok: true);
                await client.TriggerAsync(1, token);
                await client.AcknowledgeAsync(1, token);
                await client.AcknowledgeAsync(1, token);
                AssertState(await Read(client), 1, ready: true, ack: true);
                await client.TriggerAsync(1, token);
                Require(executions == 1, "已 ACK 重複序號重跑");
                await Reject(() => client.TriggerAsync(3, token), 3);
                await client.WriteMultipleAsync(Trigger, [2], token);
                AssertState(await WaitDone(client, token), 2, done: true, ng: true);
                await Reject(() => client.TriggerAsync(1, token), 3);
                await client.WriteMultipleAsync(ResultAck, [2], token);
                await client.TriggerAsync(3, token);
                AssertState(await WaitDone(client, token), 3, done: true, error: true);
                await client.AcknowledgeAsync(3, token);
                await client.TriggerAsync(4, token);
                AssertState(await WaitDone(client, token), 4, done: true, error: true);
                await client.AcknowledgeAsync(4, token);
                await client.TriggerAsync(5, token);
                AssertState(await WaitDone(client, token), 5, done: true, error: true);
                await client.AcknowledgeAsync(5, token);
                Require(executions == 5, "檢測執行次數錯誤");
            }

            await using(ModbusLoopbackServer server = Create())
            {
                server.Start();
                ModbusLoopbackClient client = Client(server);
                AssertState(await Read(client), 5, ready: true, ack: true);
                await client.TriggerAsync(5, token);
                Require(executions == 5, "重啟後已 ACK 結果重跑");
            }
            await VerifyInterrupted(directory, token);
            await VerifyRealRuntime(directory, token);
            Console.WriteLine("PASS Modbus loopback: MBAP/03/06/10, fragmentation, malformed frames, Busy/Done/ACK, reconnect, journal, timeout and real Runtime");
        }

        private static async Task VerifyInterrupted(string directory, CancellationToken token)
        {
            string path    = Path.Combine(directory, "interrupted");
            Guid   station = Guid.NewGuid();
            byte[] bytes   = new byte[18];
            station.TryWriteBytes(bytes);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(16), 1);
            Guid id = new(SHA256.HashData(bytes).AsSpan(0, 16));

            using(InspectionRequestJournal journal = new(path))
            {
                journal.Claim(id, $"ModbusLoopback/1/{station:N}/1");
            }
            int count = 0;

            await using ModbusLoopbackServer server = new(path, station, (request, _, _) =>
            {
                count++;
                return Task.FromResult(new InspectionProtocolResult(request, InspectionStatus.OK, ""));
            }, TimeSpan.FromSeconds(2));
            server.Start();
            ModbusLoopbackClient client = new(server.Port, TimeSpan.FromSeconds(5));
            AssertState(await client.ReadAsync(0, RegisterCount, token), 1, done: true, error: true);
            await client.TriggerAsync(1, token);
            Require(count == 0, "中斷日誌重啟後重跑");
            await client.AcknowledgeAsync(1, token);
            await client.TriggerAsync(2, token);
            AssertState(await WaitDone(client, token), 2, done: true, ok: true);
            Require(count == 1, "復原後新工件未執行");
        }

        private static async Task VerifyRealRuntime(string directory, CancellationToken token)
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
            PublishedRecipe  recipe     = new RecipeRepository(Path.Combine(directory, "recipes")).Publish(new Recipe(Guid.NewGuid(), 1, "Modbus", "MB", [tool]), null);
            ResultRepository repository = new(Path.Combine(directory, "results"));
            Runtime          runtime    = new(repository);
            string           journal    = Path.Combine(directory, "real-journal");
            Guid             station    = Guid.NewGuid();

            await using(ModbusLoopbackServer server = new(image, journal, station, recipe, runtime, TimeSpan.FromSeconds(5)))
            {
                server.Start();
                ModbusLoopbackClient client = new(server.Port, TimeSpan.FromSeconds(5));
                await client.TriggerAsync(1, token);
                AssertState(await WaitDone(client, token), 1, done: true, ok: true);
                await client.TriggerAsync(1, token);
                await client.AcknowledgeAsync(1, token);
                Require(repository.Count(new ResultRepository.Filter()).Total == 1 && repository.Count(new ResultRepository.Filter()).OK == 1, "Runtime OK 或去重紀錄錯誤");

                using(Bitmap bitmap = new(32, 32))
                {
                    using(Graphics graphics = Graphics.FromImage(bitmap))
                    {
                        graphics.Clear(Color.White);
                    }
                    bitmap.Save(image, ImageFormat.Png);
                }
                await client.TriggerAsync(2, token);
                AssertState(await WaitDone(client, token), 2, done: true, ng: true);
                await client.AcknowledgeAsync(2, token);
                Require(repository.Count(new ResultRepository.Filter()).Total == 2 && repository.Count(new ResultRepository.Filter()).NG == 1, "Runtime NG 紀錄錯誤");
                repository.CheckHealth();
            }
        }

        private static async Task<ushort[]> WaitDone(ModbusLoopbackClient client, CancellationToken token)
        {
            while(true)
            {
                ushort[] values = await client.ReadAsync(0, RegisterCount, token);

                if(values[Done] != 0)
                {
                    return values;
                }

                if(values[Error] != 0 && values[Busy] == 0)
                {
                    throw new InvalidOperationException("Modbus simulator fault without durable result");
                }
                await Task.Delay(10, token);
            }
        }

        private static void AssertState(ushort[] actual, ushort sequence, bool ready = false, bool busy = false, bool done = false, bool ok = false, bool ng = false, bool error = false, bool ack = false)
        {
            ushort[] expected =
            [
                (ushort)(ready ? 1 : 0), (ushort)(busy ? 1 : 0), (ushort)(done ? 1 : 0),
                (ushort)(ok ? 1 : 0), (ushort)(ng ? 1 : 0), (ushort)(error ? 1 : 0), (ushort)(ack ? 1 : 0), sequence, 0, 0,
            ];
            Require(actual.SequenceEqual(expected), $"交握不符：expected {string.Join(',', expected)} actual {string.Join(',', actual)}");
        }

        private static async Task Reject(Func<Task> action, byte code)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch(ModbusLoopbackException ex) when(ex.ExceptionCode == code)
            {
                return;
            }
            throw new InvalidOperationException($"未收到 Modbus exception {code}。");
        }

        private static async Task<TcpClient> Connect(int port, CancellationToken token)
        {
            TcpClient client = new(AddressFamily.InterNetwork);

            try
            {
                await client.ConnectAsync(IPAddress.Loopback, port, token);
                return client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private static byte[] Adu(ushort transaction, byte[] pdu)
        {
            byte[] bytes = [(byte)(transaction >> 8), (byte)transaction, 0, 0, 0, (byte)(pdu.Length + 1), 1, .. pdu];
            return bytes;
        }

        private static async Task<byte[]> RawRead(Stream stream, CancellationToken token)
        {
            byte[] header = new byte[7];
            await stream.ReadExactlyAsync(header, token);
            int length = header[4] * 256 + header[5];
            Require(length is >= 2 and <= 254, "MBAP response length");
            byte[] data = new byte[length - 1];
            await stream.ReadExactlyAsync(data, token);
            return [.. header, .. data];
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
