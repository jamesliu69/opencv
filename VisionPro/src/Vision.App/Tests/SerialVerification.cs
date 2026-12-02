using System.IO.Pipes;
using System.IO.Ports;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace VisionPro
{
    /// <summary>僅使用本機匿名識別的 duplex named pipe fixture；絕不開啟或列舉 COM。</summary>
    internal static class SerialVerification
    {
        internal static void Run(string parent) => Task.Run(() => RunAsync(parent)).GetAwaiter().GetResult();

        private static async Task RunAsync(string parent)
        {
            string root   = Path.Combine(parent, "serial-" + Guid.NewGuid().ToString("N"));
            string source = Path.Combine(root,   "images");
            Directory.CreateDirectory(source);
            byte[] good = [.. "P5\n4 4\n255\n"u8, .. new byte[16]];
            byte[] bad  = [.. "P5\n4 4\n255\n"u8, .. Enumerable.Repeat((byte)255, 16)];
            File.WriteAllBytes(Path.Combine(source, "good.pgm"), good);
            File.WriteAllBytes(Path.Combine(source, "bad.pgm"),  bad);
            var settings = new SerialSettings("COM17", 115200, Parity.None, 8, StopBits.One, Handshake.None, 300, 300, 10000, source);
            var store    = new SerialSettingsStore(root);
            Require(store.Load() is null, "無設定時應回傳 null");
            store.Save(settings);
            Require(store.Load() == settings, "Serial XML 往返不一致");
            var changed = settings with { BaudRate = 9600, Parity = Parity.Even };
            store.Save(changed);
            Require(store.Load() == changed, "Serial 原子更新不符");
            Reject(() => store.Save(settings with { PortName = "\\\\.\\COM17" }),    "接受不合法 COM 名稱");
            Reject(() => store.Save(settings with { FrameTimeoutMilliseconds = 0 }), "接受無界 timeout");
            Reject(() => store.Save(settings with { Handshake = (Handshake)99 }),    "接受未知 handshake");
            string settingsPath = Path.Combine(root, "Communication", "Serial", "Settings.xml");
            byte[] saved        = File.ReadAllBytes(settingsPath);

            try
            {
                var xml = XElement.Load(settingsPath);
                xml.Element("BaudRate")!.Value = "19200";
                xml.Save(settingsPath);
                Reject(() => store.Load(),         "接受篡改設定");
                Reject(() => store.Save(settings), "覆蓋未驗證設定");
                File.WriteAllText(settingsPath, "<!DOCTYPE SerialSettings [<!ENTITY x SYSTEM 'file:///C:/Windows/win.ini'>]><SerialSettings>&x;</SerialSettings>");
                Reject(() => store.Load(), "接受外部 XML entity");
            }
            finally
            {
                File.WriteAllBytes(settingsPath, saved);
            }
            store.Save(settings);
            var repo    = new RecipeRepository(Path.Combine(root, "Recipes"));
            var tool    = new InspectionTool(Guid.NewGuid(), "bright", ToolKind.Bright, true, null, 128, 1, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
            var recipe  = repo.Publish(new Recipe(Guid.NewGuid(), 1, "Serial QA", "S", [tool]), null);
            var results = new ResultRepository(Path.Combine(root, "Results"));
            var runtime = new Runtime(results);
            var adapter = new SerialInspectionAdapter(root, settings, recipe, runtime);

            // 拒絕授權的實體入口，保證不執行 Open；本測試絕不呼叫已授權的入口。
            Reject(() => adapter.RunPortAsync(() => false), "未授權仍允許實體串口");
            Require(adapter.Diagnostics.State == SerialLinkState.Stopped, "建立 adapter 自動連線");
            InspectionProtocolRequest Request(string serial, string file) => InspectionProtocolRequest.Inspect(Guid.NewGuid(), serial, "LOT", recipe.Recipe.Id, recipe.Recipe.Version, file);
            var       okRequest = Request("OK", "good.pgm");
            var       ngRequest = Request("NG", "bad.pgm");
            using var overall   = new CancellationTokenSource(TimeSpan.FromSeconds(25));

            await using(var fixture = await Fixture.Open(adapter, overall.Token))
            {
                var status = await fixture.Exchange(InspectionProtocolRequest.Status(), overall.Token);
                Require(status.State == "Ready", "Serial Ready 交握錯誤");
                runtime.PauseAtBoundary();

                try
                {
                    Require((await fixture.Exchange(InspectionProtocolRequest.Status(), overall.Token)).State == "Busy", "Runtime Paused 未回覆 Busy");
                    Require((await fixture.Exchange(okRequest,                          overall.Token)).State == "Busy", "未 Ready 仍接受 Trigger");
                }
                finally
                {
                    runtime.ResumeFromPause();
                }

                // 實際切碎 UTF-8 frame；使用相同 protocol serializer。
                byte[] frame = await Encode(okRequest);
                await fixture.Client.WriteAsync(frame.AsMemory(0, 7), overall.Token);
                await Task.Delay(20, overall.Token);
                await fixture.Client.WriteAsync(frame.AsMemory(7), overall.Token);
                var ok = await fixture.Read(overall.Token);
                Require(ok.State == "Done" && ok.Result?.Status == InspectionStatus.OK && ok.Result.RecordId == okRequest.RequestId && !ok.Acknowledged, "真實 Serial OK 回覆不符");
                var duplicate = await fixture.Exchange(okRequest, overall.Token);
                Require(duplicate == ok, "相同 RequestId 重播不一致");
                var conflict = await fixture.Exchange(okRequest with { Serial = "DIFFERENT" }, overall.Token);
                Require(conflict.State == "Error" && conflict.Error == "DuplicateRequestContentMismatch", "相同 RequestId 不同內容未拒絕");
                var ack = await fixture.Exchange(InspectionProtocolRequest.Ack(okRequest.RequestId), overall.Token);
                Require(ack.Acknowledged && ack.Result == ok.Result,                                                              "ResultAck 未保存");
                Require((await fixture.Exchange(InspectionProtocolRequest.Ack(okRequest.RequestId), overall.Token)).Acknowledged, "重複 ACK 未 idempotent");
                var ng = await fixture.Exchange(ngRequest, overall.Token);
                Require(ng.State == "Done" && ng.Result?.Status == InspectionStatus.NG, "真實 Serial NG 回覆不符");
                var wrongRecipe = Request("RECIPE", "good.pgm") with { RecipeVersion = 99 };
                Require((await fixture.Exchange(wrongRecipe, overall.Token)).Error == "SelectedRecipeMismatch", "錯誤 Recipe 仍執行");
                var unsafeSource = Request("PATH", "../good.pgm");
                Require((await fixture.Exchange(unsafeSource,                                  overall.Token)).Error == "InvalidSourceFilename", "來源越界未拒絕");
                Require((await fixture.Exchange(InspectionProtocolRequest.Ack(Guid.NewGuid()), overall.Token)).Error == "UnknownRequestId",      "未知 ACK 未拒絕");

                // 同一次 transport read 可能收到多個 LF；不得吞掉後一筆。
                byte[] statusFrame = await Encode(InspectionProtocolRequest.Status());
                await fixture.Client.WriteAsync(statusFrame.Concat(statusFrame).ToArray(), overall.Token);
                Require((await fixture.Read(overall.Token)).State == "Ready" && (await fixture.Read(overall.Token)).State == "Ready", "相鄰 frame 邊界遺失");
                var d = adapter.Diagnostics;
                Require(d.Mode == "OfflineStream" && d.Accepted == 4 && d.Replayed == 1 && d.Acknowledged == 1 && d.ProtocolErrors >= 2, "Serial 診斷計數不符");

                // 明確斷線，無自動重連。
                fixture.Client.Dispose();
                await fixture.Completion.WaitAsync(overall.Token);
                Require(adapter.Diagnostics.State == SerialLinkState.Disconnected, "EOF 未進入 Disconnected");
            }

            // 全新 adapter 重啟後從 durable journal 重播，並確認原 Trigger/Record correlation。
            adapter = new SerialInspectionAdapter(root, settings, recipe, runtime);

            await using(var fixture = await Fixture.Open(adapter, overall.Token))
            {
                var replay = await fixture.Exchange(okRequest, overall.Token);
                Require(replay.State == "Done" && replay.Acknowledged && replay.Result?.RecordId == okRequest.RequestId, "重啟遺失結果／ACK");
                var replayNg = await fixture.Exchange(ngRequest, overall.Token);
                Require(replayNg.State == "Done" && replayNg.Result?.Status == InspectionStatus.NG,                               "重啟遺失未確認結果");
                Require((await fixture.Exchange(InspectionProtocolRequest.Ack(ngRequest.RequestId), overall.Token)).Acknowledged, "重啟 ACK 失敗");
            }
            Require(results.Query(new ResultRepository.Filter()).Count == 2, "重複請求產生重複檢測");

            foreach(var request in new[] { okRequest, ngRequest })
            {
                var record = results.Query(new ResultRepository.Filter(RequestId: request.RequestId)).Single();
                Require(record.TriggerId == request.RequestId && record.Frame?.RequestId == request.RequestId && record.Actor == "serial-offline", "Serial Trigger/Frame/fixture 追溯不符");
            }
            Require(!Directory.Exists(Path.Combine(root, "Recovery", "Requests", "Serial")), "離線測試污染正式日誌");

            // 中斷在 claim 後，重啟 journal 必須 terminal Error，而非再次觸發。
            var    interrupted = Request("INTERRUPTED", "good.pgm");
            string journalPath = Path.Combine(root, "Recovery", "Requests", "SerialOffline");

            using(var journal = new InspectionRequestJournal(journalPath))
                journal.Claim(interrupted.RequestId, JsonSerializer.Serialize(interrupted, VisionJson.Options));
            adapter = new SerialInspectionAdapter(root, settings, recipe, runtime);

            await using(var fixture = await Fixture.Open(adapter, overall.Token))
            {
                var reply = await fixture.Exchange(interrupted, overall.Token);
                Require(reply.State == "Error" && reply.Error!.StartsWith("Interrupted:", StringComparison.Ordinal), "未完成 claim 重啟後重新執行");
            }

            // 傳輸逾時時已完成的結果仍持久化；明確重連可取回原記錄。
            var lostReply = Request("LOST-REPLY", "good.pgm");
            adapter = new SerialInspectionAdapter(root, settings, recipe, runtime);

            await using(var fixture = await Fixture.Open(adapter, overall.Token, stallWrite: true))
            {
                await InspectionProtocol.WriteAsync(fixture.Client, lostReply, overall.Token);
                await fixture.ExpectFault<TimeoutException>(overall.Token);
                Require(adapter.Diagnostics.State == SerialLinkState.Faulted, "回覆逾時未停止");
            }
            adapter = new SerialInspectionAdapter(root, settings, recipe, runtime);

            await using(var fixture = await Fixture.Open(adapter, overall.Token))
            {
                var replay = await fixture.Exchange(lostReply, overall.Token);
                Require(replay.State == "Done" && replay.Result?.RecordId == lostReply.RequestId && adapter.Diagnostics.Accepted == 0 && adapter.Diagnostics.Replayed == 1, "回覆逾時後重新觸發或遺失結果");
            }

            // Frame timeout 與超限拒絕、明確取消 idle session，均不得觸發工件。
            adapter = new SerialInspectionAdapter(root, settings, recipe, runtime);

            await using(var fixture = await Fixture.Open(adapter, overall.Token))
            {
                await fixture.Client.WriteAsync("{"u8.ToArray(), overall.Token);
                await fixture.ExpectFault<TimeoutException>(overall.Token);
                Require(adapter.Diagnostics.ProtocolErrors == 1, "半包 timeout 診斷錯誤");
            }

            await using(var fixture = await Fixture.Open(adapter, overall.Token))
            {
                await fixture.Client.WriteAsync(Enumerable.Repeat((byte)'x', InspectionProtocol.MaxMessageBytes + 1).ToArray(), overall.Token);
                var error = await fixture.Read(overall.Token);
                Require(error.State == "Error" && error.Error == "InvalidMessage", "超長 frame 未拒絕");
                await fixture.ExpectFault<InvalidDataException>(overall.Token);
            }

            await using(var fixture = await Fixture.Open(adapter, overall.Token))
            {
                await fixture.Client.WriteAsync(new byte[] { 0xff, (byte)'\n' }, overall.Token);
                var error = await fixture.Read(overall.Token);
                Require(error.State == "Error" && error.Error == "InvalidMessage", "無效 UTF-8 未拒絕");
                await fixture.ExpectFault<InvalidDataException>(overall.Token);
            }

            await using(var fixture = await Fixture.Open(adapter, overall.Token))
            {
                fixture.Cancel();
                await fixture.Completion.WaitAsync(overall.Token);
                Require(adapter.Diagnostics.State == SerialLinkState.Stopped, "Idle cancellation 未停止");
            }
            Require(results.Query(new ResultRepository.Filter()).Count == 3, "異常 frame、未完成 claim 或 retry 產生額外檢測");
            results.CheckHealth();
            Console.WriteLine("PASS Serial duplex stream: settings, true Runtime OK/NG, Trigger/ACK, replay/restart, lost reply, timeout, bounded frame, cancel");
        }

        /// <summary>驗證 Serial 對話框固定控件及建立時不連線、不建立日誌的行為。</summary>
        internal static void RunUi(string parent)
        {
            string    root    = Path.Combine(parent, "serial-ui-" + Guid.NewGuid().ToString("N"));
            var       results = new ResultRepository(Path.Combine(root, "Results"));
            var       runtime = new Runtime(results);
            using var dialog  = new SerialDialog(root, null, runtime, () => true, (_, _, _) => { });
            Require(dialog.Controls.Count > 0 && !Directory.Exists(Path.Combine(root, "Recovery")), "Serial 對話框建立時連線或建立日誌");
            Reject(() => new SerialDialog(root, null, runtime, () => false, (_, _, _) => { }), "未授權可開啟 Serial 設定");
            Console.WriteLine("PASS Serial fixed dialog construction; no physical COM connection");
        }

        private static async Task<byte[]> Encode(InspectionProtocolRequest request)
        {
            using var buffer = new MemoryStream();
            await InspectionProtocol.WriteAsync(buffer, request, CancellationToken.None);
            return buffer.ToArray();
        }

        private static void Require(bool condition, string message)
        {
            if(!condition)
            {
                throw new InvalidDataException("Serial fixture：" + message);
            }
        }

        private static void Reject(Action action, string message)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException or XmlException)
            {
                return;
            }
            throw new InvalidDataException("Serial fixture 未拒絕：" + message);
        }

        private sealed class Fixture : IAsyncDisposable
        {
            private readonly SerialFrameReader       _reader;
            private readonly CancellationTokenSource _stop;
            private          bool                    _observedFault;

            private Fixture(NamedPipeClientStream client, Task completion, CancellationTokenSource stop)
            {
                Client     = client;
                Completion = completion;
                _stop      = stop;
                _reader    = new SerialFrameReader(client);
            }

            internal NamedPipeClientStream Client     { get; }
            internal Task                  Completion { get; }

            public async ValueTask DisposeAsync()
            {
                _stop.Cancel();
                Client.Dispose();
                _reader.Dispose();

                try
                {
                    await Completion.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch when(_observedFault)
                {
                }
                finally
                {
                    _stop.Dispose();
                }
            }

            internal static async Task<Fixture> Open(SerialInspectionAdapter adapter, CancellationToken token, bool stallWrite = false)
            {
                string name   = "VisionPro-serial-fixture-" + Guid.NewGuid().ToString("N");
                var    server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 16384, 16384);
                var    client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous                          | PipeOptions.CurrentUserOnly);
                var    stop   = CancellationTokenSource.CreateLinkedTokenSource(token);

                try
                {
                    var wait = server.WaitForConnectionAsync(stop.Token);
                    await client.ConnectAsync(stop.Token);
                    await wait;
                    return new Fixture(client, adapter.RunOfflineAsync(stallWrite ? new StalledWrite(server) : server, stop.Token), stop);
                }
                catch
                {
                    server.Dispose();
                    client.Dispose();
                    stop.Dispose();
                    throw;
                }
            }

            internal async Task<InspectionProtocolReply> Exchange(InspectionProtocolRequest request, CancellationToken token)
            {
                await InspectionProtocol.WriteAsync(Client, request, token);
                var reply = await Read(token);
                Require(reply.Version == InspectionProtocol.Version && reply.RequestId == request.RequestId, "Serial reply correlation 不符");
                return reply;
            }

            internal Task<InspectionProtocolReply> Read(CancellationToken token) => InspectionProtocol.ReadAsync<InspectionProtocolReply>(_reader, token);

            internal void Cancel() => _stop.Cancel();

            internal async Task ExpectFault<T>(CancellationToken token) where T : Exception
            {
                try
                {
                    await Completion.WaitAsync(token);
                }
                catch(T)
                {
                    _observedFault = true;
                    return;
                }
                throw new InvalidDataException("預期 Serial session fault 未出現：" + typeof(T).Name);
            }
        }

        // 由 cancellation-aware duplex pipe 提供輸入，輸出永遠等待 deadline；
        // 只模擬 transport 寫入阻塞，未替換 Runtime 或 journal。
        private sealed class StalledWrite(Stream inner) : Stream
        {
            public override bool           CanRead                                                                              { get => true; }
            public override bool           CanWrite                                                                             { get => true; }
            public override bool           CanSeek                                                                              { get => false; }
            public override long           Length                                                                               { get => throw new NotSupportedException(); }
            public override long           Position                                                                             { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default(CancellationToken)) => inner.ReadAsync(buffer, token);

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default(CancellationToken)) => await Task.Delay(Timeout.Infinite, token);

            public override void Flush()                                              => throw new NotSupportedException();
            public override int  Read(byte[]    buffer, int        offset, int count) => throw new NotSupportedException();
            public override long Seek(long      offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value)                         => throw new NotSupportedException();
            public override void Write(byte[]   buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if(disposing)
                {
                    inner.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
