using System.IO.Ports;
using System.Text;
using System.Text.Json;

namespace VisionPro
{
    internal enum SerialLinkState
    {
        Stopped,
        Connecting,
        Ready,
        Busy,
        Disconnected,
        Faulted,
    }

    internal sealed record SerialDiagnostics(string Mode, SerialLinkState State, long Requests, long Responses, long Accepted, long Replayed, long Acknowledged, long ProtocolErrors, Guid? LastRequestId, string LastError);

    /// <summary>
    ///     持久化單工件 Serial endpoint。協定沿用 InspectionProtocol v1 的 UTF-8 JSON/LF；
    ///     主站必須一請求一回覆，不允許依賴平行交易；RequestId 同時是本協定的 TriggerId。
    ///     只使用已發布配方與明確指定的本機影像檔。實體串口需呼叫端明確授權啟動。
    /// </summary>
    internal sealed class SerialInspectionAdapter
    {
        private readonly string            _dataRoot;
        private readonly object            _gate = new();
        private readonly PublishedRecipe   _recipe;
        private readonly Runtime           _runtime;
        private readonly SerialSettings    _settings;
        private          SerialDiagnostics _diagnostics = new("None", SerialLinkState.Stopped, 0, 0, 0, 0, 0, 0, null, "");
        private          bool              _running;

        internal SerialInspectionAdapter(string dataRoot, SerialSettings settings, PublishedRecipe selectedRecipe, Runtime runtime)
        {
            _dataRoot = SerialPaths.LocalPath(dataRoot);
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _settings.Validate();
            ArgumentNullException.ThrowIfNull(selectedRecipe);
            _recipe  = RecipeRepository.CopyPublishedSnapshot(selectedRecipe);
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        }

        internal SerialDiagnostics Diagnostics
        {
            get
            {
                lock(_gate)
                    return _diagnostics;
            }
        }

        /// <summary>離線雙向 Stream fixture，adapter 取得 stream 所有權；不開啟任何 COM。</summary>
        internal Task RunOfflineAsync(Stream duplex, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(duplex);

            if(!duplex.CanRead || !duplex.CanWrite)
            {
                throw new ArgumentException("需要可讀寫雙向 Stream。", nameof(duplex));
            }
            return Start("OfflineStream", () => duplex, () => true, token, duplex);
        }

        /// <summary>僅供工程師已確認的手動啟動；不列舉、無自動開啟或重連。</summary>
        internal Task RunPortAsync(Func<bool> authorized, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(authorized);

            if(!authorized())
            {
                throw new UnauthorizedAccessException("未授權實體 Serial 連線。");
            }
            return Start("PhysicalPort", () => SerialPortTransport.Open(_settings), authorized, token);
        }

        private Task Start(string mode, Func<Stream> connect, Func<bool> authorized, CancellationToken token, Stream? unconnectedFixture = null)
        {
            lock(_gate)
            {
                if(_running)
                {
                    throw new InvalidOperationException("Serial session 已啟動。");
                }
                _running     = true;
                _diagnostics = new SerialDiagnostics(mode, SerialLinkState.Connecting, 0, 0, 0, 0, 0, 0, null, "");
            }

            // Windows SerialPort.BaseStream 非所有驅動都遵守 async cancellation；
            // 實體 transport 使用有界同步 Read/WriteTimeout，執行於背景執行緒。
            return Task.Run(async () =>
            {
                Stream? stream = unconnectedFixture;

                try
                {
                    token.ThrowIfCancellationRequested();
                    RequireAuthorization(authorized);

                    if(!Directory.Exists(_settings.SourceDirectory))
                    {
                        throw new DirectoryNotFoundException("Serial 離線來源目錄不存在。");
                    }
                    SerialPaths.CheckExistingChain(_settings.SourceDirectory);

                    if(_runtime.State != RuntimeState.Ready)
                    {
                        throw new InvalidOperationException("Runtime 尚未 Ready，不可啟動 Serial。");
                    }

                    // 離線 fixture 與正式通訊 journal 分開，不共用測試 ACK 或 replay。
                    string journalPath = Path.Combine(_dataRoot, "Recovery", "Requests", mode == "PhysicalPort" ? "Serial" : "SerialOffline");
                    SerialPaths.EnsureDirectory(journalPath);

                    foreach(string entry in Directory.EnumerateFileSystemEntries(journalPath))
                    {
                        SerialPaths.CheckExistingChain(entry);
                    }
                    using InspectionRequestJournal journal = new(journalPath);
                    token.ThrowIfCancellationRequested();
                    RequireAuthorization(authorized);
                    stream ??= connect();
                    using SerialFrameReader framing = new(stream);
                    Update(d => d with { State = SerialLinkState.Ready });
                    AppLog.For("Communication", "Serial", "SESSION_OPEN").Information("Serial session {Mode} started", mode);

                    while(!token.IsCancellationRequested)
                    {
                        // Idle 不視為失敗；首個 byte 抵達後才啟動完整 frame deadline。
                        if(!await framing.PrimeAsync(token).ConfigureAwait(false))
                        {
                            Update(d => d with { State = SerialLinkState.Disconnected });
                            return;
                        }
                        RequireAuthorization(authorized);
                        InspectionProtocolRequest request;

                        using(CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                        {
                            deadline.CancelAfter(_settings.FrameTimeoutMilliseconds);

                            try
                            {
                                request = await InspectionProtocol.ReadAsync<InspectionProtocolRequest>(framing, deadline.Token).ConfigureAwait(false);
                            }
                            catch(OperationCanceledException) when(!token.IsCancellationRequested)
                            {
                                Update(d => d with { ProtocolErrors = d.ProtocolErrors + 1 });
                                throw new TimeoutException("Serial frame timeout；請明確重新連線。");
                            }
                            catch(Exception ex) when(ex is InvalidDataException or JsonException or DecoderFallbackException)
                            {
                                Update(d => d with { ProtocolErrors = d.ProtocolErrors + 1 });

                                // 無可靠 RequestId；不嘗試消耗未定義長度的殘餘資料。
                                await WriteReplyAsync(stream, Error(Guid.Empty, "InvalidMessage"), token).ConfigureAwait(false);
                                throw new InvalidDataException("Serial frame invalid；請明確重新連線。", ex);
                            }
                        }
                        Update(d => d with { Requests = d.Requests + 1, LastRequestId = request.RequestId });
                        RequireAuthorization(authorized);
                        InspectionProtocolReply reply = await ProcessAsync(journal, request, mode, token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        RequireAuthorization(authorized);
                        await WriteReplyAsync(stream, reply, token).ConfigureAwait(false);
                        Update(d => d with { Responses = d.Responses + 1 });
                    }
                    token.ThrowIfCancellationRequested();
                }
                catch(OperationCanceledException) when(token.IsCancellationRequested)
                {
                    Update(d => d with { State = SerialLinkState.Stopped });
                }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    Update(d => d with { State = SerialLinkState.Faulted, LastError = InspectionProtocol.LimitDetail(error.Message) });
                    AppLog.For("Alarm", "Serial", "SESSION_FAULT").Error(error, "Serial session stopped; explicit reconnect required");
                    throw;
                }
                finally
                {
                    try
                    {
                        stream?.Dispose();
                    }
                    catch(Exception error) when(error is not OutOfMemoryException)
                    {
                        Update(d => d with { State = SerialLinkState.Faulted, LastError = InspectionProtocol.LimitDetail(error.Message) });
                        throw;
                    }
                    finally
                    {
                        lock(_gate)
                        {
                            _running = false;
                        }
                    }
                }
            });
        }

        private async Task<InspectionProtocolReply> ProcessAsync(InspectionRequestJournal journal, InspectionProtocolRequest request, string mode, CancellationToken stop)
        {
            Guid id = request.RequestId;

            if(request.Version != InspectionProtocol.Version)
            {
                return Invalid(id, "UnsupportedVersion");
            }

            if(request.Serial is null || request.Lot is null || request.Filename is null)
            {
                return Invalid(id, "InvalidFields");
            }

            if(request.Command == "Status")
            {
                if(id != Guid.Empty || !EmptyPayload(request))
                {
                    return Invalid(id, "InvalidStatus");
                }

                return _runtime.State switch
                       {
                           RuntimeState.Ready   => Reply(id, "Ready"),
                           RuntimeState.Faulted => Error(id, "RuntimeFault"),
                           var _                => Reply(id, "Busy"),
                       };
            }

            if(id == Guid.Empty)
            {
                return Invalid(id, "InvalidRequestId");
            }

            if(request.Command == "ResultAck")
            {
                if(!EmptyPayload(request))
                {
                    return Invalid(id, "InvalidAck");
                }
                InspectionRequestJournal.Entry? entry = journal.Find(id);

                if(entry is null)
                {
                    return Invalid(id, "UnknownRequestId");
                }

                if(entry.Reply is null)
                {
                    return Reply(id, "Busy");
                }

                if(!journal.Acknowledge(id))
                {
                    throw new InvalidDataException("Serial ACK 持久化失敗。");
                }

                if(!entry.Acknowledged)
                {
                    Update(d => d with { Acknowledged = d.Acknowledged + 1 });
                }
                return entry.Reply with { Acknowledged = true };
            }

            if(request.Command != "Inspect" || string.IsNullOrWhiteSpace(request.Serial) || request.Serial.Length > 128 || request.Lot.Length > 128 || request.RecipeId == Guid.Empty || request.RecipeVersion < 1 || string.IsNullOrWhiteSpace(request.Filename) || request.Filename.Length > 255)
            {
                return Invalid(id, "InvalidInspectionRequest");
            }
            string                          canonical = JsonSerializer.Serialize(request, VisionJson.Options);
            InspectionRequestJournal.Entry? existing  = journal.Find(id);

            if(existing is not null)
            {
                if(!string.Equals(existing.RequestJson, canonical, StringComparison.Ordinal))
                {
                    return Invalid(id, "DuplicateRequestContentMismatch");
                }
                Update(d => d with { Replayed = d.Replayed + 1 });
                return existing.Reply is { } previous ? previous with { Acknowledged = existing.Acknowledged } : Reply(id, "Busy");
            }

            if(_runtime.State != RuntimeState.Ready)
            {
                return _runtime.State == RuntimeState.Faulted ? Error(id, "RuntimeFault") : Reply(id, "Busy");
            }
            stop.ThrowIfCancellationRequested();

            // 與 TCP 相同：先 claim，任何重啟不確定狀態由 journal 轉為 Interrupted Error。
            journal.Claim(id, canonical);
            Update(d => d with { State = SerialLinkState.Busy, Accepted = d.Accepted + 1 });
            AppLog.For("Communication", "Serial", "TRIGGER").ForContext("RequestId", id).Information("接受離線影像檢測請求");
            InspectionProtocolReply       terminal;
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            TimeSpan                      timeout  = TimeSpan.FromMilliseconds(_settings.InspectionTimeoutMilliseconds);
            deadline.CancelAfter(timeout);

            try
            {
                if(request.RecipeId != _recipe.Recipe.Id || request.RecipeVersion != _recipe.Recipe.Version)
                {
                    throw new InvalidDataException("SelectedRecipeMismatch");
                }
                string           path   = SerialPaths.ResolveSource(_settings.SourceDirectory, request.Filename);
                using FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

                if(source.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
                {
                    throw new InvalidDataException("InvalidSourceSize");
                }
                using InspectionOutput output = await _runtime.InspectAsync(_recipe, path, request.Serial, request.Lot, timeout, deadline.Token, persist: true, render: false, actor: mode == "PhysicalPort" ? "serial" : "serial-offline", requestId: id).ConfigureAwait(false);

                if(output.Record.RequestId != id || output.Record.TriggerId != id || !Enum.IsDefined(output.Record.Status))
                {
                    throw new InvalidDataException("InvalidInspectionResult");
                }
                InspectionProtocolResult result = new(id, output.Record.Status, InspectionProtocol.LimitDetail(output.Record.Detail));
                terminal = deadline.IsCancellationRequested && result.Status is not InspectionStatus.TIMEOUT ? Error(id, stop.IsCancellationRequested ? "Stopping" : "InspectionTimeout", result) : result.Status is InspectionStatus.OK or InspectionStatus.NG ? Reply(id, "Done", result) : Error(id, result.Status.ToString(), result);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                terminal = Error(id, deadline.IsCancellationRequested ? stop.IsCancellationRequested ? "Stopping" : "InspectionTimeout" : InspectionProtocol.LimitDetail(error.Message));
            }

            // 即使連線已失去或取消，先保存已 claim 的 terminal 再允許重連。
            journal.Complete(id, terminal);
            Update(d => d with { State = SerialLinkState.Ready });
            AppLog.For("Communication", "Serial", "RESULT").ForContext("RequestId", id).Information("Serial result {State} {Status}", terminal.State, terminal.Result?.Status);
            return terminal;
        }

        private async Task WriteReplyAsync(Stream stream, InspectionProtocolReply reply, CancellationToken stop)
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(_settings.WriteTimeoutMilliseconds);

            try
            {
                using MemoryStream frame = new();
                await InspectionProtocol.WriteAsync(frame, reply, deadline.Token).ConfigureAwait(false);
                await stream.WriteAsync(frame.ToArray(), deadline.Token).ConfigureAwait(false);
                await stream.FlushAsync(deadline.Token).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(!stop.IsCancellationRequested)
            {
                throw new TimeoutException("Serial reply timeout；以相同 RequestId 重新連線查詢。");
            }
        }

        private InspectionProtocolReply Invalid(Guid id, string error)
        {
            Update(d => d with { ProtocolErrors = d.ProtocolErrors + 1 });
            return Error(id, error);
        }

        private static void RequireAuthorization(Func<bool> authorized)
        {
            if(!authorized())
            {
                throw new UnauthorizedAccessException("Serial 授權已失效。");
            }
        }

        private void Update(Func<SerialDiagnostics, SerialDiagnostics> change)
        {
            lock(_gate)
            {
                _diagnostics = change(_diagnostics);
            }
        }

        private static bool EmptyPayload(InspectionProtocolRequest request) => request.Serial == "" && request.Lot == "" && request.Filename == "" && request.RecipeId == Guid.Empty && request.RecipeVersion == 0;

        private static InspectionProtocolReply Reply(Guid id, string state, InspectionProtocolResult? result = null) => new(InspectionProtocol.Version, id, state, result, null, false);

        private static InspectionProtocolReply Error(Guid id, string error, InspectionProtocolResult? result = null) => new(InspectionProtocol.Version, id, "Error", result, error, false);
    }

    /// <summary>Serial Stream 沒有 TCP connection 的訊息邊界：保留 LF 之後已讀的資料，重用 InspectionProtocol。</summary>
    internal sealed class SerialFrameReader(Stream source) : Stream
    {
        private readonly byte[] _buffer = new byte[1024];
        private          int    _start, _end;

        public override bool CanRead  { get => true; }
        public override bool CanWrite { get => false; }
        public override bool CanSeek  { get => false; }
        public override long Length   { get => throw new NotSupportedException(); }
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        internal async ValueTask<bool> PrimeAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            if(_start < _end)
            {
                return true;
            }
            _start = 0;
            _end   = await source.ReadAsync(_buffer.AsMemory(), token).ConfigureAwait(false);
            return _end > 0;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken token = default(CancellationToken))
        {
            if(destination.IsEmpty)
            {
                return 0;
            }

            if(!await PrimeAsync(token).ConfigureAwait(false))
            {
                return 0;
            }
            int count   = Math.Min(destination.Length, _end - _start);
            int newline = Array.IndexOf(_buffer, (byte)'\n', _start, count);

            if(newline >= 0)
            {
                count = newline - _start + 1;
            }
            _buffer.AsMemory(_start, count).CopyTo(destination);
            _start += count;
            return count;
        }

        public override void Flush()                                              => throw new NotSupportedException();
        public override int  Read(byte[]    buffer, int        offset, int count) => throw new NotSupportedException();
        public override long Seek(long      offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value)                         => throw new NotSupportedException();
        public override void Write(byte[]   buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>僅實體連線時建立，不使用未可靠取消的 BaseStream.ReadAsync。</summary>
    internal sealed class SerialPortTransport : Stream
    {
        private readonly SerialPort _port;
        private SerialPortTransport(SerialPort port) => _port = port;

        public override bool CanRead  { get => _port.IsOpen; }
        public override bool CanWrite { get => _port.IsOpen; }
        public override bool CanSeek  { get => false; }
        public override long Length   { get => throw new NotSupportedException(); }
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        internal static SerialPortTransport Open(SerialSettings settings)
        {
            settings.Validate();
            SerialPort port = new(settings.PortName, settings.BaudRate, settings.Parity, settings.DataBits, settings.StopBits) { Handshake = settings.Handshake, ReadTimeout = 100, WriteTimeout = settings.WriteTimeoutMilliseconds, DtrEnable = false };

            try
            {
                port.Open();
                return new SerialPortTransport(port);
            }
            catch
            {
                port.Dispose();
                throw;
            }
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default(CancellationToken))
        {
            if(buffer.IsEmpty)
            {
                return ValueTask.FromResult(0);
            }
            byte[] bytes = new byte[buffer.Length];

            while(true)
            {
                token.ThrowIfCancellationRequested();

                try
                {
                    int count = _port.Read(bytes, 0, bytes.Length);
                    bytes.AsMemory(0, count).CopyTo(buffer);
                    token.ThrowIfCancellationRequested();
                    return ValueTask.FromResult(count);
                }
                catch(TimeoutException)
                {
                }
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default(CancellationToken))
        {
            token.ThrowIfCancellationRequested();
            byte[] bytes = buffer.ToArray();
            _port.Write(bytes, 0, bytes.Length);
            token.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }

        public override Task FlushAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            // SerialPort.Write 已依 driver timeout 提交；不呼叫可能無界的 BaseStream.Flush。
            return Task.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                _port.Dispose();
            }
            base.Dispose(disposing);
        }

        public override void Flush()                                              => throw new NotSupportedException();
        public override int  Read(byte[]    buffer, int        offset, int count) => throw new NotSupportedException();
        public override long Seek(long      offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value)                         => throw new NotSupportedException();
        public override void Write(byte[]   buffer, int offset, int count) => throw new NotSupportedException();
    }
}
