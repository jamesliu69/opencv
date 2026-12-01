using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace VisionPro
{
    /// <summary>Offline inspection endpoint. A single execution slot, durable deduplication and no external network binding.</summary>
    internal sealed class LoopbackInspectionServer : IAsyncDisposable
    {
        private const           int                                                                                        MaxClients = 16;
        private static readonly TimeSpan                                                                                   IoTimeout  = TimeSpan.FromSeconds(5);
        private readonly        HashSet<Task>                                                                              _clients   = [];
        private readonly        object                                                                                     _gate      = new();
        private readonly        Func<InspectionProtocolRequest, string, CancellationToken, Task<InspectionProtocolResult>> _inspect;
        private readonly        TimeSpan                                                                                   _inspectionTimeout;
        private readonly        InspectionRequestJournal                                                                   _journal;
        private readonly        TcpListener                                                                                _listener;
        private readonly        Guid                                                                                       _recipeId;
        private readonly        int                                                                                        _recipeVersion;
        private readonly        Func<RuntimeState>                                                                         _runtimeState;
        private readonly        SemaphoreSlim                                                                              _slots = new(MaxClients);
        private readonly        string                                                                                     _sourceDirectory;
        private readonly        CancellationTokenSource                                                                    _stop = new();
        private                 Task?                                                                                      _accept;
        private                 int                                                                                        _busy;
        private                 Task?                                                                                      _dispose;
        private                 int                                                                                        _faulted;
        private                 bool                                                                                       _slotsDisposed;

        internal LoopbackInspectionServer(string sourceDirectory, string journalPath, PublishedRecipe selectedRecipe, Runtime runtime, TimeSpan inspectionTimeout, int port = 0) : this(sourceDirectory, journalPath, selectedRecipe.Recipe.Id, selectedRecipe.Recipe.Version, BindRuntime(selectedRecipe, runtime, inspectionTimeout), inspectionTimeout, port, () => runtime.State)
        {
        }

        internal LoopbackInspectionServer(string sourceDirectory, string journalPath, Guid recipeId, int recipeVersion, Func<InspectionProtocolRequest, string, CancellationToken, Task<InspectionProtocolResult>> inspect, TimeSpan inspectionTimeout, int port = 0, Func<RuntimeState>? runtimeState = null)
        {
            if(recipeId == Guid.Empty || recipeVersion < 1)
            {
                throw new ArgumentException("必須選擇已發布配方。");
            }

            if(inspectionTimeout <= TimeSpan.Zero || inspectionTimeout > TimeSpan.FromHours(1))
            {
                throw new ArgumentOutOfRangeException(nameof(inspectionTimeout));
            }
            _sourceDirectory = LocalPath(sourceDirectory);
            CheckDirectory(_sourceDirectory);
            _inspect           = inspect ?? throw new ArgumentNullException(nameof(inspect));
            _recipeId          = recipeId;
            _recipeVersion     = recipeVersion;
            _inspectionTimeout = inspectionTimeout;
            _runtimeState      = runtimeState ?? (() => RuntimeState.Ready);
            _listener          = new TcpListener(IPAddress.Loopback, port);
            _journal           = new InspectionRequestJournal(PrepareJournalPath(journalPath));
        }

        internal int Port { get => ((IPEndPoint)_listener.LocalEndpoint).Port; }

        public ValueTask DisposeAsync()
        {
            lock(_gate)
            {
                return new ValueTask(_dispose ??= StopAsync());
            }
        }

        private static Func<InspectionProtocolRequest, string, CancellationToken, Task<InspectionProtocolResult>> BindRuntime(PublishedRecipe recipe, Runtime runtime, TimeSpan timeout)
        {
            ArgumentNullException.ThrowIfNull(runtime);
            PublishedRecipe snapshot = RecipeRepository.CopyPublishedSnapshot(recipe);

            return async (request, path, token) =>
            {
                using InspectionOutput output = await runtime.InspectAsync(snapshot, path, request.Serial, request.Lot, timeout, token, persist: true, render: false, actor: "loopback", requestId: request.RequestId).ConfigureAwait(false);
                return new InspectionProtocolResult(output.Record.RequestId, output.Record.Status, output.Record.Detail);
            };
        }

        internal void Start()
        {
            lock(_gate)
            {
                if(_dispose is not null)
                {
                    throw new ObjectDisposedException(nameof(LoopbackInspectionServer));
                }

                if(_accept is not null)
                {
                    throw new InvalidOperationException("服務已啟動。");
                }
                _listener.Start(MaxClients);
                _accept = AcceptAsync();
            }
        }

        private async Task AcceptAsync()
        {
            while(!_stop.IsCancellationRequested)
            {
                bool       slot   = false;
                TcpClient? client = null;

                try
                {
                    await _slots.WaitAsync(_stop.Token).ConfigureAwait(false);
                    slot   = true;
                    client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                    Task task = HandleClientAsync(client);
                    client = null;

                    lock(_gate)
                    {
                        _clients.Add(task);
                    }
                    slot = false;

                    _ = task.ContinueWith(completed =>
                    {
                        lock(_gate)
                        {
                            if(completed.IsFaulted)
                            {
                                _ = completed.Exception;
                                Volatile.Write(ref _faulted, 1);
                            }
                            _clients.Remove(completed);

                            if(!_slotsDisposed)
                            {
                                _slots.Release();
                            }
                        }
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                catch(Exception error) when(_stop.IsCancellationRequested && error is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    break;
                }
                catch(Exception)
                {
                    Volatile.Write(ref _faulted, 1);
                    break;
                }
                finally
                {
                    client?.Dispose();

                    if(slot)
                    {
                        _slots.Release();
                    }
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using(client)
            {
                NetworkStream stream;

                try
                {
                    stream = client.GetStream();
                }
                catch(Exception error) when(error is InvalidOperationException or SocketException or ObjectDisposedException)
                {
                    return;
                }
                using NetworkStream     ownedStream = stream;
                InspectionProtocolReply reply;

                using(CancellationTokenSource readDeadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                {
                    readDeadline.CancelAfter(IoTimeout);

                    try
                    {
                        InspectionProtocolRequest request = await InspectionProtocol.ReadAsync<InspectionProtocolRequest>(stream, readDeadline.Token).ConfigureAwait(false);
                        reply = await ProcessAsync(request).ConfigureAwait(false);
                    }
                    catch(Exception error) when(error is not OutOfMemoryException)
                    {
                        reply = Error(Guid.Empty, error is OperationCanceledException ? "ReadTimeout" : "InvalidMessage");
                    }
                }
                using CancellationTokenSource writeDeadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                writeDeadline.CancelAfter(IoTimeout);

                try
                {
                    await InspectionProtocol.WriteAsync(stream, reply, writeDeadline.Token).ConfigureAwait(false);

                    if(reply.Error == "InvalidMessage")
                    {
                        // On Windows, closing with unread oversized input can reset the socket
                        // before the peer receives the error. Send FIN, then boundedly drain.
                        client.Client.Shutdown(SocketShutdown.Send);
                        using CancellationTokenSource drainDeadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                        drainDeadline.CancelAfter(TimeSpan.FromMilliseconds(250));
                        byte[] discard = new byte[1024];

                        for(int remaining = InspectionProtocol.MaxMessageBytes; remaining > 0;)
                        {
                            int read = await stream.ReadAsync(discard.AsMemory(0, Math.Min(remaining, discard.Length)), drainDeadline.Token).ConfigureAwait(false);

                            if(read == 0)
                            {
                                break;
                            }
                            remaining -= read;
                        }
                    }
                }
                catch(Exception error) when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                    // The durable result remains available if the peer disconnects before receiving it.
                }
            }
        }

        private async Task<InspectionProtocolReply> ProcessAsync(InspectionProtocolRequest request)
        {
            Guid id = request.RequestId;

            if(request.Version != InspectionProtocol.Version)
            {
                return Error(id, "UnsupportedVersion");
            }

            if(request.Serial is null || request.Lot is null || request.Filename is null)
            {
                return Error(id, "InvalidFields");
            }

            try
            {
                if(Volatile.Read(ref _faulted) != 0)
                {
                    return Error(id, "JournalOrListenerFault");
                }

                if(request.Command == "Status")
                {
                    return id == Guid.Empty && EmptyPayload(request) ? CurrentState(id) : Error(id, "InvalidStatus");
                }

                if(id == Guid.Empty)
                {
                    return Error(id, "InvalidRequestId");
                }

                if(request.Command == "ResultAck")
                {
                    if(!EmptyPayload(request))
                    {
                        return Error(id, "InvalidAck");
                    }
                    InspectionRequestJournal.Entry? entry = _journal.Find(id);

                    if(entry is null)
                    {
                        return Error(id, "UnknownRequestId");
                    }

                    if(entry.Reply is null)
                    {
                        return Reply(id, "Busy");
                    }

                    if(!_journal.Acknowledge(id))
                    {
                        throw new InvalidDataException("ACK 持久化失敗。");
                    }
                    AppLog.For("Communication", "TCP", "RESULT_ACK").ForContext("RequestId", id).Information("結果已確認");
                    return entry.Reply with { Acknowledged = true };
                }

                if(request.Command != "Inspect" || string.IsNullOrWhiteSpace(request.Serial) || request.Serial.Length > 128 || request.Lot.Length > 128 || request.RecipeId == Guid.Empty || request.RecipeVersion < 1 || request.Filename.Length > 255 || string.IsNullOrWhiteSpace(request.Filename))
                {
                    return Error(id, "InvalidInspectionRequest");
                }
                string                          canonical = JsonSerializer.Serialize(request, VisionJson.Options);
                InspectionRequestJournal.Entry? existing  = _journal.Find(id);

                if(existing is not null)
                {
                    return Replay(id, canonical, existing);
                }

                if(Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
                {
                    return Reply(id, "Busy");
                }

                try
                {
                    // Recheck after acquiring the slot: another connection could have completed the same request.
                    existing = _journal.Find(id);

                    if(existing is not null)
                    {
                        return Replay(id, canonical, existing);
                    }

                    if(Volatile.Read(ref _faulted) != 0)
                    {
                        return Error(id, "JournalOrListenerFault");
                    }
                    RuntimeState state = _runtimeState();

                    if(state != RuntimeState.Ready)
                    {
                        return state == RuntimeState.Faulted ? Error(id, "RuntimeFault") : Reply(id, "Busy");
                    }

                    if(_stop.IsCancellationRequested)
                    {
                        return Error(id, "Stopping");
                    }
                    _journal.Claim(id, canonical);
                    AppLog.For("Communication", "TCP", "TRIGGER").ForContext("RequestId", id).Information("接受離線檢測請求");
                    InspectionProtocolReply       terminal;
                    using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    deadline.CancelAfter(_inspectionTimeout);

                    try
                    {
                        if(request.RecipeId != _recipeId || request.RecipeVersion != _recipeVersion)
                        {
                            throw new InvalidDataException("SelectedRecipeMismatch");
                        }
                        string path = ResolveSource(request.Filename);

                        // Hold a read handle so Windows prevents replacement/writes during the Runtime read.
                        using FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

                        if(source.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
                        {
                            throw new InvalidDataException("InvalidSourceSize");
                        }
                        InspectionProtocolResult? result = await _inspect(request, path, deadline.Token).ConfigureAwait(false);

                        if(result is null || result.RecordId == Guid.Empty || !Enum.IsDefined(result.Status))
                        {
                            throw new InvalidDataException("InvalidInspectionResult");
                        }
                        result = result with { Detail = InspectionProtocol.LimitDetail(result.Detail) };

                        if(deadline.IsCancellationRequested && result.Status is not InspectionStatus.TIMEOUT)
                        {
                            terminal = Error(id, _stop.IsCancellationRequested ? "Stopping" : "InspectionTimeout", result);
                        }
                        else if(result.Status is InspectionStatus.OK or InspectionStatus.NG)
                        {
                            terminal = Reply(id, "Done", result);
                        }
                        else
                        {
                            terminal = Error(id, result.Status.ToString(), result);
                        }
                    }
                    catch(Exception error) when(error is not OutOfMemoryException)
                    {
                        terminal = Error(id, deadline.IsCancellationRequested ? _stop.IsCancellationRequested ? "Stopping" : "InspectionTimeout" : InspectionProtocol.LimitDetail(error.Message));
                    }
                    _journal.Complete(id, terminal);
                    AppLog.For("Communication", "TCP", "RESULT").ForContext("RequestId", id).Information("檢測回覆 {State} {Status} {Error}", terminal.State, terminal.Result?.Status, terminal.Error);
                    return terminal;
                }
                finally
                {
                    Volatile.Write(ref _busy, 0);
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                Volatile.Write(ref _faulted, 1);
                AppLog.For("Alarm", "TCP", "JOURNAL_FAULT").ForContext("RequestId", id).Error(error, "通訊日誌故障，停止接受請求");
                return Error(id, "JournalFault: " + InspectionProtocol.LimitDetail(error.Message));
            }
        }

        private InspectionProtocolReply CurrentState(Guid id)
        {
            RuntimeState state = _runtimeState();

            if(state == RuntimeState.Faulted)
            {
                return Error(id, "RuntimeFault");
            }
            return Reply(id, Volatile.Read(ref _busy) != 0 || state != RuntimeState.Ready ? "Busy" : "Ready");
        }

        private static bool EmptyPayload(InspectionProtocolRequest request) => request.Serial == "" && request.Lot == "" && request.Filename == "" && request.RecipeId == Guid.Empty && request.RecipeVersion == 0;

        private static InspectionProtocolReply Replay(Guid id, string canonical, InspectionRequestJournal.Entry entry) => !string.Equals(canonical, entry.RequestJson, StringComparison.Ordinal) ? Error(id, "DuplicateRequestContentMismatch") : entry.Reply ?? Reply(id, "Busy");

        private static InspectionProtocolReply Reply(Guid id, string state, InspectionProtocolResult? result = null) => new(InspectionProtocol.Version, id, state, result, null, false);

        private static InspectionProtocolReply Error(Guid id, string error, InspectionProtocolResult? result = null) => new(InspectionProtocol.Version, id, "Error", result, error, false);

        private string ResolveSource(string filename)
        {
            if(filename is "." or ".." || filename.EndsWith('.') || filename.EndsWith(' ') || filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || filename.Contains('/') || filename.Contains('\\') || filename.Contains(':') || !string.Equals(filename, Path.GetFileName(filename), StringComparison.Ordinal))
            {
                throw new InvalidDataException("InvalidSourceFilename");
            }
            string stem = filename.Split('.')[0].TrimEnd().ToUpperInvariant();

            if(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3])))
            {
                throw new InvalidDataException("InvalidSourceFilename");
            }

            if(Path.GetExtension(filename).ToLowerInvariant() is not (".png" or ".bmp" or ".jpg" or ".jpeg" or ".pgm" or ".ppm"))
            {
                throw new InvalidDataException("UnsupportedSourceExtension");
            }
            CheckDirectory(_sourceDirectory);
            string         path       = Path.Combine(_sourceDirectory, filename);
            FileAttributes attributes = File.GetAttributes(path);

            if((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            {
                throw new InvalidDataException("InvalidSourceFile");
            }
            return path;
        }

        private static IEnumerable<DirectoryInfo> DirectoryChain(string path)
        {
            Stack<DirectoryInfo> directories = new();

            for(DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
            {
                directories.Push(directory);
            }
            return directories;
        }

        private static void CheckDirectory(string path, bool create = false)
        {
            foreach(DirectoryInfo directory in DirectoryChain(path))
            {
                if(create && !directory.Exists)
                {
                    directory.Create();
                }
                FileAttributes attributes = File.GetAttributes(directory.FullName);

                if((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException("來源目錄不得使用重新解析點。");
                }
            }
        }

        private static string PrepareJournalPath(string path)
        {
            string full = LocalPath(path);
            CheckDirectory(full, create: true);
            return full;
        }

        private static string LocalPath(string path)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full)!;

            if(root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType == DriveType.Network)
            {
                throw new InvalidDataException("離線服務僅接受本機磁碟路徑。");
            }
            return full;
        }

        private async Task StopAsync()
        {
            _stop.Cancel();
            _listener.Stop();

            if(_accept is not null)
            {
                await _accept.ConfigureAwait(false);
            }
            Task[] clients;

            lock(_gate)
            {
                clients = _clients.ToArray();
            }

            try
            {
                await Task.WhenAll(clients).ConfigureAwait(false);
            }
            finally
            {
                lock(_gate)
                {
                    _slotsDisposed = true;
                    _slots.Dispose();
                }
                _journal.Dispose();
                _stop.Dispose();
            }
        }
    }
}
