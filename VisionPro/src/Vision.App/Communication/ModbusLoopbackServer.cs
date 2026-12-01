using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace VisionPro
{
    /// <summary>限本機、單工件的 Modbus TCP Holding Register 離線模擬器，不是實體 PLC 驅動程式。</summary>
    internal sealed class ModbusLoopbackServer : IAsyncDisposable
    {
        internal const          byte                                                                  UnitId     = 1;
        internal const          ushort                                                                Ready      = 0, Busy = 1, Done = 2, OK = 3, NG = 4, Error = 5, Ack = 6, Sequence = 7, Trigger = 8, ResultAck = 9, RegisterCount = 10;
        private const           int                                                                   MaxClients = 8;
        private static readonly TimeSpan                                                              IoTimeout  = TimeSpan.FromSeconds(5);
        private readonly        HashSet<Task>                                                         _clients   = [];
        private readonly        object                                                                _gate      = new();
        private readonly        Func<Guid, ushort, CancellationToken, Task<InspectionProtocolResult>> _inspect;
        private readonly        InspectionRequestJournal                                              _journal;
        private readonly        TcpListener                                                           _listener;
        private readonly        Func<RuntimeState>                                                    _runtimeState;
        private readonly        SemaphoreSlim                                                         _slots = new(MaxClients);
        private readonly        Guid                                                                  _stationId;
        private readonly        CancellationTokenSource                                               _stop = new();
        private readonly        TimeSpan                                                              _timeout;
        private                 Task?                                                                 _accept, _execution, _dispose;
        private                 bool                                                                  _acked,  _busy,      _faulted, _stopping, _slotsDisposed;
        private                 InspectionProtocolReply?                                              _result;
        private                 ushort                                                                _sequence;

        internal ModbusLoopbackServer(string sourcePath, string journalPath, Guid stationId, PublishedRecipe recipe, Runtime runtime, TimeSpan inspectionTimeout, int port = 0) : this(journalPath, stationId, BindRuntime(sourcePath, recipe, runtime, inspectionTimeout), inspectionTimeout, port, () => runtime.State)
        {
        }

        internal ModbusLoopbackServer(string journalPath, Guid stationId, Func<Guid, ushort, CancellationToken, Task<InspectionProtocolResult>> inspect, TimeSpan inspectionTimeout, int port = 0, Func<RuntimeState>? runtimeState = null)
        {
            if(stationId == Guid.Empty)
            {
                throw new ArgumentException("必須指定穩定的模擬站識別碼。", nameof(stationId));
            }

            if(inspectionTimeout <= TimeSpan.Zero || inspectionTimeout > TimeSpan.FromHours(1))
            {
                throw new ArgumentOutOfRangeException(nameof(inspectionTimeout));
            }
            _inspect      = inspect ?? throw new ArgumentNullException(nameof(inspect));
            _stationId    = stationId;
            _timeout      = inspectionTimeout;
            _runtimeState = runtimeState ?? (() => RuntimeState.Ready);
            _listener     = new TcpListener(IPAddress.Loopback, port);
            string path = LocalDirectory(journalPath, create: true);
            _journal = new InspectionRequestJournal(path);

            try
            {
                Restore(path);
            }
            catch
            {
                _journal.Dispose();
                throw;
            }
        }

        internal int Port { get => ((IPEndPoint)_listener.LocalEndpoint).Port; }

        public ValueTask DisposeAsync()
        {
            lock(_gate)
            {
                _stopping = true;
                return new ValueTask(_dispose ??= StopAsync());
            }
        }

        // stationId 必須跨程序保持不變，序號不允許 rollover；不同站不可共用日誌。
        private Guid RequestId(ushort sequence)
        {
            Span<byte> input = stackalloc byte[18];
            _stationId.TryWriteBytes(input);
            BinaryPrimitives.WriteUInt16BigEndian(input[16..], sequence);
            return new Guid(SHA256.HashData(input).AsSpan(0, 16));
        }

        private string RequestText(ushort sequence) => $"ModbusLoopback/1/{_stationId:N}/{sequence.ToString(CultureInfo.InvariantCulture)}";

        private void Restore(string path)
        {
            int count = Directory.EnumerateFiles(path, "*.xml").Count();

            if(count > ushort.MaxValue)
            {
                throw new InvalidDataException("Modbus 序號日誌超過上限。");
            }

            for(int i = 1; i <= count; i++)
            {
                ushort                         sequence = (ushort)i;
                Guid                           id       = RequestId(sequence);
                InspectionRequestJournal.Entry entry    = _journal.Find(id) ?? throw new InvalidDataException("Modbus 日誌站別或序號不連續。");

                if(entry.RequestJson != RequestText(sequence) || entry.Reply is null || (i < count && !entry.Acknowledged))
                {
                    throw new InvalidDataException("Modbus 日誌交握順序損壞。");
                }
                ValidateTerminal(id, entry.Reply);
                _sequence = sequence;
                _result   = entry.Reply;
                _acked    = entry.Acknowledged;
            }
        }

        private static void ValidateTerminal(Guid id, InspectionProtocolReply reply)
        {
            if(reply.RequestId != id || reply.State is not ("Done" or "Error") || (reply.Result is not null && reply.Result.RecordId != id) || (reply.State == "Done" && reply.Result?.Status is not (InspectionStatus.OK or InspectionStatus.NG)))
            {
                throw new InvalidDataException("Modbus 日誌結果不符。");
            }
        }

        private static Func<Guid, ushort, CancellationToken, Task<InspectionProtocolResult>> BindRuntime(string sourcePath, PublishedRecipe recipe, Runtime runtime, TimeSpan timeout)
        {
            ArgumentNullException.ThrowIfNull(runtime);
            PublishedRecipe snapshot = RecipeRepository.CopyPublishedSnapshot(recipe);
            string          full     = Path.GetFullPath(sourcePath);
            _ = LocalDirectory(Path.GetDirectoryName(full)!, create: false);

            return async (id, sequence, token) =>
            {
                _ = LocalDirectory(Path.GetDirectoryName(full)!, create: false);

                if(Path.GetExtension(full).ToLowerInvariant() is not (".png" or ".bmp" or ".jpg" or ".jpeg" or ".pgm" or ".ppm") || (File.GetAttributes(full) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                {
                    throw new InvalidDataException("無效的離線影像來源。");
                }
                using FileStream source = new(full, FileMode.Open, FileAccess.Read, FileShare.Read);

                if(source.Length is <= 0 or > RecipeRepository.MaxEncodedBytes)
                {
                    throw new InvalidDataException("離線影像大小無效。");
                }
                using InspectionOutput output = await runtime.InspectAsync(snapshot, full, $"MODBUS-{sequence:D5}", "MODBUS-LOOPBACK", timeout, token, persist: true, render: false, actor: "modbus-loopback", requestId: id).ConfigureAwait(false);
                return new InspectionProtocolResult(output.Record.RequestId, output.Record.Status, output.Record.Detail);
            };
        }

        private static string LocalDirectory(string path, bool create)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full)!;

            if(root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType != DriveType.Fixed)
            {
                throw new InvalidDataException("模擬器只允許本機固定磁碟路徑。");
            }
            Stack<DirectoryInfo> chain = new();

            for(DirectoryInfo? d = new(full); d is not null; d = d.Parent)
            {
                chain.Push(d);
            }

            foreach(DirectoryInfo d in chain)
            {
                if(create && !d.Exists)
                {
                    d.Create();
                }

                if((File.GetAttributes(d.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                {
                    throw new InvalidDataException("模擬器目錄不得為重新解析點。");
                }
            }
            return full;
        }

        internal void Start()
        {
            lock(_gate)
            {
                ObjectDisposedException.ThrowIf(_stopping, this);

                if(_accept is not null)
                {
                    throw new InvalidOperationException("Modbus 模擬器已啟動。");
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
                    Task task = HandleAsync(client);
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
                                _        = completed.Exception;
                                _faulted = true;
                            }
                            _clients.Remove(completed);

                            if(!_slotsDisposed)
                            {
                                _slots.Release();
                            }
                        }
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                catch(Exception ex) when(_stop.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    break;
                }
                catch(Exception ex) when(ex is not OutOfMemoryException)
                {
                    lock(_gate)
                    {
                        _faulted = true;
                    }
                    AppLog.For("Alarm", "ModbusLoopback", "LISTENER_FAULT").Error(ex, "Modbus listener fault");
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

        private async Task HandleAsync(TcpClient client)
        {
            using(client)
            {
                try
                {
                    using NetworkStream stream = client.GetStream();

                    while(!_stop.IsCancellationRequested)
                    {
                        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                        deadline.CancelAfter(IoTimeout);
                        ModbusLoopbackWire.Frame frame = await ModbusLoopbackWire.ReadAsync(stream, deadline.Token).ConfigureAwait(false);

                        if(frame.Unit != UnitId)
                        {
                            return;
                        }
                        byte[] response = Process(frame.Pdu);
                        await ModbusLoopbackWire.WriteAsync(stream, frame.Transaction, UnitId, response, deadline.Token).ConfigureAwait(false);
                    }
                }
                catch(Exception ex) when(ex is IOException or InvalidDataException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                    // 無完整 MBAP/PDU 則無寫入；已接收的請求不受 TCP 斷線影響。
                }
            }
        }

        private byte[] Process(byte[] pdu)
        {
            byte function = pdu[0];

            lock(_gate)
            {
                try
                {
                    switch(function)
                    {
                        case 0x03:
                            if(pdu.Length != 5)
                            {
                                return ExceptionPdu(function, 3);
                            }
                            ushort address = ModbusLoopbackWire.U16(pdu.AsSpan(1));
                            ushort count   = ModbusLoopbackWire.U16(pdu.AsSpan(3));

                            if(count is < 1 or > 125)
                            {
                                return ExceptionPdu(function, 3);
                            }

                            if(address + count > RegisterCount)
                            {
                                return ExceptionPdu(function, 2);
                            }
                            ushort[] registers = Registers();
                            byte[]   response  = new byte[2 + count * 2];
                            response[0] = function;
                            response[1] = (byte)(count * 2);

                            for(int i = 0; i < count; i++)
                            {
                                BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2 + 2 * i), registers[address + i]);
                            }
                            return response;
                        case 0x06:
                            if(pdu.Length != 5)
                            {
                                return ExceptionPdu(function, 3);
                            }
                            return WriteCommand(function, ModbusLoopbackWire.U16(pdu.AsSpan(1)), ModbusLoopbackWire.U16(pdu.AsSpan(3)), pdu);
                        case 0x10:
                            if(pdu.Length < 6)
                            {
                                return ExceptionPdu(function, 3);
                            }
                            ushort quantity = ModbusLoopbackWire.U16(pdu.AsSpan(3));

                            if(quantity is < 1 or > 123 || pdu[5] != quantity * 2 || pdu.Length != 6 + pdu[5])
                            {
                                return ExceptionPdu(function, 3);
                            }
                            ushort start = ModbusLoopbackWire.U16(pdu.AsSpan(1));

                            if(quantity != 1)
                            {
                                return ExceptionPdu(function, 2); // 兩個命令不能在同一 ADU 同時寫入。
                            }
                            return WriteCommand(function, start, ModbusLoopbackWire.U16(pdu.AsSpan(6)), pdu[..5]);
                        default:
                            return ExceptionPdu(function, 1);
                    }
                }
                catch(Exception ex) when(ex is not OutOfMemoryException)
                {
                    _faulted = true;
                    AppLog.For("Alarm", "ModbusLoopback", "JOURNAL_FAULT").Error(ex, "Modbus simulator fault");
                    return ExceptionPdu(function, 4);
                }
            }
        }

        private bool IsReady() => !_faulted && !_stopping && !_busy && (_result is null || _acked) && _sequence < ushort.MaxValue && _runtimeState() == RuntimeState.Ready;

        private ushort[] Registers()
        {
            bool error = _faulted || _runtimeState() == RuntimeState.Faulted || (!_acked && _result?.State == "Error");
            bool done  = !_busy && !_acked && _result is not null;

            return
            [
                (ushort)(IsReady() ? 1 : 0), (ushort)(_busy ? 1 : 0), (ushort)(done ? 1 : 0),
                (ushort)(done && !error && _result?.Result?.Status == InspectionStatus.OK ? 1 : 0),
                (ushort)(done && !error && _result?.Result?.Status == InspectionStatus.NG ? 1 : 0),
                (ushort)(error ? 1 : 0), (ushort)(_acked ? 1 : 0), _sequence, 0, 0,
            ];
        }

        private byte[] WriteCommand(byte function, ushort address, ushort sequence, byte[] response)
        {
            if(address is not (Trigger or ResultAck))
            {
                return ExceptionPdu(function, 2);
            }

            if(sequence == 0)
            {
                return ExceptionPdu(function, 3);
            }

            if(_faulted || _stopping)
            {
                return ExceptionPdu(function, 4);
            }

            if(address == ResultAck)
            {
                if(sequence != _sequence)
                {
                    return ExceptionPdu(function, 3);
                }

                if(_busy || _result is null)
                {
                    return ExceptionPdu(function, 6);
                }

                if(!_acked)
                {
                    if(!_journal.Acknowledge(RequestId(sequence)))
                    {
                        throw new InvalidDataException("Modbus ACK 持久化失敗。");
                    }
                    _acked = true;
                }
                return response;
            }

            if(sequence == _sequence)
            {
                return response; // 同一序號重送，不重跑、不改變目前結果。
            }

            if(_sequence == ushort.MaxValue || sequence != _sequence + 1)
            {
                return ExceptionPdu(function, 3);
            }

            if(!IsReady())
            {
                return ExceptionPdu(function, _runtimeState() == RuntimeState.Faulted ? (byte)4 : (byte)6);
            }
            Guid id = RequestId(sequence);
            _journal.Claim(id, RequestText(sequence));
            _sequence  = sequence;
            _acked     = false;
            _result    = null;
            _busy      = true;
            _execution = Task.Run(() => InspectAsync(id, sequence));
            return response;
        }

        private static byte[] ExceptionPdu(byte function, byte exception) => [(byte)(function | 0x80), exception];

        private async Task InspectAsync(Guid id, ushort sequence)
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            deadline.CancelAfter(_timeout);
            InspectionProtocolReply terminal;

            try
            {
                InspectionProtocolResult? result = await _inspect(id, sequence, deadline.Token).ConfigureAwait(false);

                if(result is null || result.RecordId != id || !Enum.IsDefined(result.Status))
                {
                    throw new InvalidDataException("檢測結果識別不符。");
                }
                result = result with { Detail = InspectionProtocol.LimitDetail(result.Detail) };

                if(deadline.IsCancellationRequested)
                {
                    terminal = new InspectionProtocolReply(1, id, "Error", result, "InspectionTimeoutOrStopping", false);
                }
                else if(result.Status is InspectionStatus.OK or InspectionStatus.NG)
                {
                    terminal = new InspectionProtocolReply(1, id, "Done", result, null, false);
                }
                else
                {
                    terminal = new InspectionProtocolReply(1, id, "Error", result, result.Status.ToString(), false);
                }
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
                    AppLog.For("Alarm", "ModbusLoopback", "RESULT_FAULT").Error(ex, "Modbus result journal fault");
                }
                finally
                {
                    _busy = false;
                }
            }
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
            Task?  execution;

            lock(_gate)
            {
                clients   = _clients.ToArray();
                execution = _execution;
            }

            try
            {
                await Task.WhenAll(clients).ConfigureAwait(false);

                if(execution is not null)
                {
                    await execution.ConfigureAwait(false);
                }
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
