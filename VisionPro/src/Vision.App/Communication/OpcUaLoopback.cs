using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Server.Fluent;
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace VisionPro
{
    /// <summary>Real OPC UA TCP localhost simulator; no hardware or production endpoints.</summary>
    internal sealed class OpcUaLoopbackServer : IAsyncDisposable
    {
        internal const           string                                                                NamespaceUri = "urn:visionpro:opcua:loopback:1";
        internal static readonly string[]                                                              StateNames   = ["Ready", "Busy", "Done", "OK", "NG", "Error", "Ack"];
        private readonly         Func<bool>                                                            _authorized;
        private readonly         object                                                                _gate = new();
        private readonly         Func<Guid, ushort, CancellationToken, Task<InspectionProtocolResult>> _inspect;
        private readonly         InspectionRequestJournal                                              _journal;
        private readonly         string                                                                _pki;
        private readonly         Func<RuntimeState>                                                    _runtimeState;
        private readonly         Guid                                                                  _station;
        private readonly         CancellationTokenSource                                               _stop = new();
        private readonly         TimeSpan                                                              _timeout;
        private                  bool                                                                  _busy,      _acked, _faulted, _stopping, _started;
        private                  Task?                                                                 _execution, _dispose;
        private                  IHost?                                                                _host;
        private                  InspectionProtocolReply?                                              _result;
        private                  uint                                                                  _revision;
        private                  ushort                                                                _sequence;

        internal OpcUaLoopbackServer(string journalPath, Guid stationId, Func<Guid, ushort, CancellationToken, Task<InspectionProtocolResult>> inspect, TimeSpan inspectionTimeout, Func<bool> authorized, Func<RuntimeState>? runtimeState = null, int port = 0)
        {
            if(stationId == Guid.Empty)
            {
                throw new ArgumentException("站別 ID 不可為空。");
            }

            if(inspectionTimeout <= TimeSpan.Zero || inspectionTimeout > TimeSpan.FromHours(1))
            {
                throw new ArgumentOutOfRangeException(nameof(inspectionTimeout));
            }

            if(port is < 0 or > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(port));
            }
            _station      = stationId;
            _inspect      = inspect      ?? throw new ArgumentNullException(nameof(inspect));
            _authorized   = authorized   ?? throw new ArgumentNullException(nameof(authorized));
            _runtimeState = runtimeState ?? (() => RuntimeState.Ready);
            _timeout      = inspectionTimeout;
            Port          = port == 0 ? ReservePort() : port;
            RequirePortAvailable(Port);
            string journal = LocalDirectory(journalPath, create: true);
            _pki = NewPrivatePki();

            try
            {
                _journal = new InspectionRequestJournal(journal);

                try
                {
                    Restore(journal);
                }
                catch
                {
                    _journal.Dispose();
                    throw;
                }
            }
            catch
            {
                RemoveOwnedPki(_pki);
                throw;
            }
        }

        internal int    Port     { get; }
        internal string Endpoint { get => $"opc.tcp://127.0.0.1:{Port}/VisionPro"; }

        private bool Ready { get => !_stopping && !_faulted && !_busy && (_result is null || _acked) && _sequence < ushort.MaxValue && _runtimeState() == RuntimeState.Ready && Allowed(); }

        public ValueTask DisposeAsync()
        {
            lock(_gate)
            {
                _stopping = true;
                _revision++;
                return new ValueTask(_dispose ??= Task.Run(StopAsync));
            }
        }

        internal static int ReservePort()
        {
            TcpListener listener = new(IPAddress.Loopback, 0);

            try
            {
                listener.Start();
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        internal static string LocalDirectory(string path, bool create)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full)!;

            if(root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType != DriveType.Fixed)
            {
                throw new InvalidDataException("僅限本機固定磁碟。");
            }
            Stack<DirectoryInfo> chain = new();

            for(DirectoryInfo? directory = new(full); directory is not null; directory = directory.Parent)
            {
                chain.Push(directory);
            }

            foreach(DirectoryInfo directory in chain)
            {
                if(create && !directory.Exists)
                {
                    directory.Create();
                }

                if((File.GetAttributes(directory.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != FileAttributes.Directory)
                {
                    throw new InvalidDataException("禁止重新解析點或不安全目錄。");
                }
            }
            return full;
        }

        internal static string NewPrivatePki()
        {
            string temp = LocalDirectory(Path.GetTempPath(), create: false);
            string path = Path.Combine(temp, "VisionPro-OpcUa-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        internal static void RemoveOwnedPki(string path)
        {
            // SDK-generated ephemeral keys only; never inside customer data or certificate stores.
            if(!Directory.Exists(path))
            {
                return;
            }

            try
            {
                _ = LocalDirectory(path, create: false);

                if(!Path.GetFileName(path).StartsWith("VisionPro-OpcUa-", StringComparison.Ordinal))
                {
                    return;
                }

                // Refuse recursive removal if any reparse point has appeared.
                void Remove(string dir)
                {
                    foreach(string entry in Directory.EnumerateFileSystemEntries(dir))
                    {
                        FileAttributes attr = File.GetAttributes(entry);

                        if((attr & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                        {
                            throw new IOException("模擬憑證目錄含不安全項目。");
                        }

                        if((attr & FileAttributes.Directory) != 0)
                        {
                            Remove(entry);
                        }
                        else
                        {
                            File.Delete(entry);
                        }
                    }
                    Directory.Delete(dir);
                }

                Remove(path);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                AppLog.For("Alarm", "OpcUaLoopback", "PKI_CLEANUP").Warning(ex, "模擬暫存憑證未能清理");
            }
        }

        private static void RequirePortAvailable(int port)
        {
            if(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port))
            {
                throw new IOException("模擬埠已被使用。");
            }
        }

        internal static void VerifyLoopbackListener(int port)
        {
            IPEndPoint[] matches = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == port).ToArray();

            if(matches.Length != 1 || !matches[0].Address.Equals(IPAddress.Loopback))
            {
                throw new InvalidOperationException("OPC UA 必須只監聽 IPv4 127.0.0.1。");
            }
        }

        internal static HostApplicationBuilder CreateHost()
        {
            HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
            builder.Logging.ClearProviders();
            return builder;
        }

        internal async Task StartAsync(CancellationToken token = default(CancellationToken))
        {
            lock(_gate)
            {
                if(_started || _stopping)
                {
                    throw new InvalidOperationException("模擬器已啟動或停止。");
                }

                if(!Allowed())
                {
                    throw new UnauthorizedAccessException("未授權模擬。");
                }
                _started = true;
            }
            TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

            try
            {
                RequirePortAvailable(Port);
                HostApplicationBuilder builder = CreateHost();

                builder.Services.AddOpcUa()
                       .AddServer(options =>
                       {
                           options.ApplicationName = "VisionPro OPC UA Loopback Server";
                           options.ApplicationUri  = "urn:localhost:VisionPro:OpcUa:Server";
                           options.ProductUri      = NamespaceUri;
                           options.EndpointUrls.Add(Endpoint);
                           options.PkiRoot = _pki;

                           // Only this in-process localhost simulation uses anonymous, None security.
                           options.IncludeUnsecurePolicyNone       = true;
                           options.IncludeSignAndEncryptPolicies   = false;
                           options.IncludeEccPolicies              = false;
                           options.AutoAcceptUntrustedCertificates = false;
                           options.OperationTimeoutMs              = 5000;
                       })
                       .AddNodeManager(NamespaceUri, ConfigureNodes)
                       .AddStartupTask((_, _, _) =>
                       {
                           ready.TrySetResult();
                           return ValueTask.CompletedTask;
                       });
                _host = builder.Build();
                using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token, _host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
                deadline.CancelAfter(TimeSpan.FromSeconds(25));
                await _host.StartAsync(deadline.Token).ConfigureAwait(false);
                await ready.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
                VerifyLoopbackListener(Port);

                if(!Allowed())
                {
                    throw new UnauthorizedAccessException("模擬授權已失效。");
                }
            }
            catch
            {
                await DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        private void ConfigureNodes(INodeManagerBuilder builder)
        {
            void Add<T>(string name, Func<T> read, Action<T>? write = null)
            {
                IVariableBuilder<T> node = builder.AddVariable<T>(name, ObjectIds.ObjectsFolder);
                node.Node.NodeId = new NodeId(name, builder.DefaultNamespaceIndex);

                node.Node.Value = read() switch
                                  {
                                      bool flag       => new Variant(flag),
                                      ushort sequence => new Variant(sequence),
                                      uint revision   => new Variant(revision),
                                      var _           => throw new InvalidOperationException("不支援的交握節點型別。"),
                                  };
                node.Node.StatusCode  = StatusCodes.Good;
                node.Node.AccessLevel = node.Node.UserAccessLevel = write is null ? AccessLevels.CurrentRead : AccessLevels.CurrentReadOrWrite;
                node.OnRead(read);

                if(write is not null)
                {
                    node.OnWrite(write);
                }
            }

            for(int index = 0; index < StateNames.Length; index++)
            {
                int i = index;
                Add(StateNames[i], () => Snapshot().Flags[i]);
            }
            Add("Sequence",      () => Snapshot().Sequence);
            Add("StateRevision", () => Snapshot().Revision);
            Add("Trigger",       () => (ushort)0, seq => Write(seq, ack: false));
            Add("ResultAck",     () => (ushort)0, seq => Write(seq, ack: true));
        }

        private Guid RequestId(ushort sequence)
        {
            // Domain-separated identity, never collides with the Modbus station request namespace.
            Span<byte> bytes = stackalloc byte[19];
            bytes[0] = 0x55;
            _station.TryWriteBytes(bytes[1..]);
            BinaryPrimitives.WriteUInt16BigEndian(bytes[17..], sequence);
            return new Guid(SHA256.HashData(bytes).AsSpan(0, 16));
        }

        private string RequestText(ushort sequence) => $"OpcUaLoopback/1/{_station:N}/{sequence.ToString(CultureInfo.InvariantCulture)}";

        private void Restore(string path)
        {
            int count = Directory.EnumerateFiles(path, "*.xml").Count();

            if(count > ushort.MaxValue)
            {
                throw new InvalidDataException("OPC UA 序號超過上限。");
            }

            for(int i = 1; i <= count; i++)
            {
                ushort                         sequence = (ushort)i;
                Guid                           id       = RequestId(sequence);
                InspectionRequestJournal.Entry entry    = _journal.Find(id) ?? throw new InvalidDataException("OPC UA 日誌站別或序號不連續。");

                if(entry.RequestJson != RequestText(sequence) || entry.Reply is null || (i < count && !entry.Acknowledged) || entry.Reply.RequestId != id || entry.Reply.State is not ("Done" or "Error") || (entry.Reply.Result is { } result && result.RecordId != id) || (entry.Reply.State == "Done" && entry.Reply.Result?.Status is not (InspectionStatus.OK or InspectionStatus.NG)))
                {
                    throw new InvalidDataException("OPC UA 日誌交握順序或結果不符。");
                }
                _sequence = sequence;
                _result   = entry.Reply;
                _acked    = entry.Acknowledged;
            }
        }

        private bool Allowed()
        {
            try
            {
                return _authorized();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        private Handshake Snapshot()
        {
            lock(_gate)
            {
                bool error = _faulted || _runtimeState() == RuntimeState.Faulted || (!_acked && _result?.State == "Error");
                bool done  = !_busy && !_acked && _result is not null;

                return new Handshake(_revision, _sequence, [
                    Ready, _busy, done,
                    done && !error && _result?.Result?.Status == InspectionStatus.OK,
                    done && !error && _result?.Result?.Status == InspectionStatus.NG, error, _acked,
                ]);
            }
        }

        private void Write(ushort sequence, bool ack)
        {
            lock(_gate)
            {
                if(!Allowed())
                {
                    throw new ServiceResultException(StatusCodes.BadUserAccessDenied);
                }

                if(_stopping || _faulted)
                {
                    throw new ServiceResultException(StatusCodes.BadInvalidState);
                }

                if(sequence == 0)
                {
                    throw new ServiceResultException(StatusCodes.BadOutOfRange);
                }

                if(ack)
                {
                    if(sequence != _sequence)
                    {
                        throw new ServiceResultException(StatusCodes.BadOutOfRange);
                    }

                    if(_busy || _result is null)
                    {
                        throw new ServiceResultException(StatusCodes.BadInvalidState);
                    }

                    if(_acked)
                    {
                        return;
                    }

                    Persist(() =>
                    {
                        if(!_journal.Acknowledge(RequestId(sequence)))
                        {
                            throw new InvalidDataException("ACK 持久化失敗。");
                        }
                        _acked = true;
                        _revision++;
                    });
                    return;
                }

                if(sequence == _sequence)
                {
                    return;
                }

                if(_sequence == ushort.MaxValue || sequence != _sequence + 1)
                {
                    throw new ServiceResultException(StatusCodes.BadOutOfRange);
                }

                if(!Ready)
                {
                    throw new ServiceResultException(StatusCodes.BadInvalidState);
                }
                Guid id = RequestId(sequence);

                Persist(() =>
                {
                    _journal.Claim(id, RequestText(sequence));
                    _sequence = sequence;
                    _acked    = false;
                    _result   = null;
                    _busy     = true;
                    _revision++;
                    _execution = Task.Run(() => InspectAsync(id, sequence));
                });
            }
        }

        private void Persist(Action action)
        {
            try
            {
                action();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                _faulted = true;
                _revision++;
                AppLog.For("Alarm", "OpcUaLoopback", "JOURNAL_FAULT").Error(ex, "OPC UA journal fault");
                throw new ServiceResultException(StatusCodes.BadInternalError, "交握日誌持久化失敗。");
            }
        }

        private async Task InspectAsync(Guid id, ushort sequence)
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            deadline.CancelAfter(_timeout);
            InspectionProtocolReply terminal;

            try
            {
                if(!Allowed())
                {
                    throw new UnauthorizedAccessException("AuthorizationExpired");
                }
                InspectionProtocolResult? result = await _inspect(id, sequence, deadline.Token).ConfigureAwait(false);

                if(result is null || result.RecordId != id || !Enum.IsDefined(result.Status))
                {
                    throw new InvalidDataException("檢測結果識別不符。");
                }
                result   = result with { Detail = InspectionProtocol.LimitDetail(result.Detail) };
                terminal = !deadline.IsCancellationRequested && Allowed() && result.Status is InspectionStatus.OK or InspectionStatus.NG ? new InspectionProtocolReply(1, id, "Done", result, null, false) : new InspectionProtocolReply(1, id, "Error", result, "InspectionErrorOrStopping", false);
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                terminal = new InspectionProtocolReply(1, id, "Error", null, InspectionProtocol.LimitDetail(ex.Message), false);
            }

            lock(_gate)
            {
                try
                {
                    _journal.Complete(id, terminal);
                    _result = terminal;
                }
                catch(Exception ex) when(ex is not OutOfMemoryException)
                {
                    _faulted = true;
                    AppLog.For("Alarm", "OpcUaLoopback", "RESULT_FAULT").Error(ex, "OPC UA result journal fault");
                }
                finally
                {
                    _busy = false;
                    _revision++;
                }
            }
        }

        private async Task StopAsync()
        {
            _stop.Cancel();

            try
            {
                if(_host is not null)
                {
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

                    try
                    {
                        await _host.StopAsync(timeout.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        _host.Dispose();
                    }
                }
            }
            finally
            {
                try
                {
                    if(_execution is not null)
                    {
                        await _execution.ConfigureAwait(false);
                    }
                }
                finally
                {
                    _journal.Dispose();
                    _stop.Dispose();
                    RemoveOwnedPki(_pki);
                }
            }
        }

        internal sealed record Handshake(uint Revision, ushort Sequence, bool[] Flags)
        {
            internal bool Ready { get => Flags[0]; }
            internal bool Busy  { get => Flags[1]; }
            internal bool Done  { get => Flags[2]; }
            internal bool OK    { get => Flags[3]; }
            internal bool NG    { get => Flags[4]; }
            internal bool Error { get => Flags[5]; }
            internal bool Ack   { get => Flags[6]; }
        }
    }

    /// <summary>Client uses the SDK's actual session, and only the owned local simulator endpoint.</summary>
    internal sealed class OpcUaLoopbackClient : IAsyncDisposable
    {
        private readonly IHost          _host;
        private readonly ushort         _namespace;
        private readonly string         _pki;
        private readonly ManagedSession _session;
        private          int            _disposed;

        private OpcUaLoopbackClient(IHost host, ManagedSession session, string pki)
        {
            _host    = host;
            _session = session;
            _pki     = pki;
            int index = session.NamespaceUris.GetIndex(OpcUaLoopbackServer.NamespaceUri);

            if(index is <= 0 or > ushort.MaxValue)
            {
                throw new InvalidDataException("OPC UA namespace 不符。");
            }
            _namespace = (ushort)index;
        }

        public async ValueTask DisposeAsync()
        {
            if(Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                await _session.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

                try
                {
                    await _host.StopAsync(timeout.Token).ConfigureAwait(false);
                }
                finally
                {
                    _host.Dispose();
                    OpcUaLoopbackServer.RemoveOwnedPki(_pki);
                }
            }
        }

        internal static async Task<OpcUaLoopbackClient> ConnectAsync(OpcUaLoopbackServer server, CancellationToken token = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(server);
            OpcUaLoopbackServer.VerifyLoopbackListener(server.Port);
            string          pki     = OpcUaLoopbackServer.NewPrivatePki();
            IHost?          host    = null;
            ManagedSession? session = null;

            try
            {
                HostApplicationBuilder builder = OpcUaLoopbackServer.CreateHost();

                builder.Services.AddOpcUa()
                       .AddClient(options =>
                       {
                           options.ApplicationName                 = "VisionPro OPC UA Loopback Client";
                           options.ApplicationUri                  = "urn:localhost:VisionPro:OpcUa:Client";
                           options.ProductUri                      = OpcUaLoopbackServer.NamespaceUri;
                           options.PkiRoot                         = pki;
                           options.AutoAcceptUntrustedCertificates = false;
                           options.Session                         = new ManagedSessionOptions { ReconnectPolicy = new ReconnectPolicyOptions { MaxRetries = 0 } };
                       })
                       .AddDiscoveryAndConnect(options =>
                       {
                           options.DiscoveryUrl      = server.Endpoint;
                           options.SecurityMode      = MessageSecurityMode.None;
                           options.SecurityPolicyUri = SecurityPolicies.None;
                       });
                host = builder.Build();
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                await host.StartAsync(timeout.Token).ConfigureAwait(false);
                Func<CancellationToken, Task<ManagedSession>> connect = host.Services.GetRequiredService<Func<CancellationToken, Task<ManagedSession>>>();
                session = await connect(timeout.Token).ConfigureAwait(false);

                if(session.ConfiguredEndpoint?.EndpointUrl?.ToString() != server.Endpoint)
                {
                    throw new InvalidDataException("OPC UA session endpoint 不符。");
                }
                return new OpcUaLoopbackClient(host, session, pki);
            }
            catch
            {
                try
                {
                    if(session is not null)
                    {
                        await session.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    if(host is not null)
                    {
                        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));

                        try
                        {
                            await host.StopAsync(stop.Token).ConfigureAwait(false);
                        }
                        finally
                        {
                            host.Dispose();
                        }
                    }
                    OpcUaLoopbackServer.RemoveOwnedPki(pki);
                }
                throw;
            }
        }

        private NodeId Node(string name) => new(name, _namespace);

        private async Task<T> ReadValue<T>(string name, CancellationToken token) where T : struct
        {
            DataValue value = await _session.ReadValueAsync(Node(name), token).ConfigureAwait(false);

            if(StatusCode.IsBad(value.StatusCode) || value.WrappedValue.AsBoxedObject() is not T result)
            {
                throw new InvalidDataException("OPC UA 讀取失敗或型別錯誤：" + name + " " + value.StatusCode);
            }
            return result;
        }

        internal async Task<OpcUaLoopbackServer.Handshake> ReadAsync(CancellationToken token = default(CancellationToken))
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));

            for(int attempt = 0; attempt < 5; attempt++)
            {
                uint   revision = await ReadValue<uint>("StateRevision", deadline.Token).ConfigureAwait(false);
                ushort sequence = await ReadValue<ushort>("Sequence", deadline.Token).ConfigureAwait(false);
                bool[] flags    = new bool[OpcUaLoopbackServer.StateNames.Length];

                for(int i = 0; i < flags.Length; i++)
                {
                    flags[i] = await ReadValue<bool>(OpcUaLoopbackServer.StateNames[i], deadline.Token).ConfigureAwait(false);
                }

                if(revision == await ReadValue<uint>("StateRevision", deadline.Token).ConfigureAwait(false))
                {
                    return new OpcUaLoopbackServer.Handshake(revision, sequence, flags);
                }
            }
            throw new IOException("交握狀態正在變更，請重新讀取。");
        }

        internal Task TriggerAsync(ushort sequence, CancellationToken token = default(CancellationToken)) => WriteAsync("Trigger",   sequence, token);
        internal Task AckAsync(ushort     sequence, CancellationToken token = default(CancellationToken)) => WriteAsync("ResultAck", sequence, token);

        internal async Task WriteAsync(string node, ushort value, CancellationToken token = default(CancellationToken))
        {
            // Restricted to the known simulator namespace; read-only writes are useful for negative tests.
            if(node is not ("Trigger" or "ResultAck" or "Ready"))
            {
                throw new ArgumentException("未知模擬節點。");
            }
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            WriteResponse response = await _session.WriteAsync(null, new WriteValue[] { new() { NodeId = Node(node), AttributeId = Attributes.Value, Value = new DataValue(new Variant(value)) } }, deadline.Token).ConfigureAwait(false);

            if(StatusCode.IsBad(response.Results[0]))
            {
                throw new ServiceResultException(response.Results[0]);
            }
        }
    }
}
