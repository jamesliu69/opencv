namespace VisionPro
{
    internal enum CameraMode
    {
        SimulatorFile,
        SimulatorFolder,
        WindowsPreview,
    }

    internal enum CameraDeviceState
    {
        Disconnected,
        Connecting,
        Connected,
        Capturing,
        Disconnecting,
        Faulted,
    }

    internal sealed record CameraSettings(string CameraId, CameraMode Mode, string Source, int TimeoutMilliseconds)
    {
        internal TimeSpan Timeout { get => TimeSpan.FromMilliseconds(TimeoutMilliseconds); }

        internal void Validate()
        {
            if(string.IsNullOrWhiteSpace(CameraId) || CameraId.Length > 128 || !Enum.IsDefined(Mode) || string.IsNullOrWhiteSpace(Source) || Source.Length > 8192 || TimeoutMilliseconds is < 100 or > 60000)
            {
                throw new ArgumentException("相機 ID、來源或逾時設定無效。");
            }

            if(Mode != CameraMode.WindowsPreview && !Path.IsPathFullyQualified(Source))
            {
                throw new ArgumentException("模擬影像來源必須為絕對路徑。");
            }
        }
    }

    internal sealed record WindowsCameraInfo(string Name, string SymbolicLink)
    {
        public override string ToString() => Name;
    }

    internal interface ICameraSession : IDisposable
    {
        Task<ImageFrame> CaptureAsync(ImageRequest request, CancellationToken token);
    }

    internal interface ICameraDevice : IAsyncDisposable
    {
        string            CameraId { get; }
        CameraDeviceState State    { get; }
        Task              ConnectAsync(CancellationToken token                            = default(CancellationToken));
        Task<ImageFrame>  CaptureAsync(ImageRequest      request, CancellationToken token = default(CancellationToken));
        Task              DisconnectAsync();
    }

    /// <summary>One admitted operation; disconnect cancels and drains the operation before disposing its session.</summary>
    internal class CameraDevice : ICameraDevice
    {
        private readonly object                   _gate = new();
        private readonly Func<ICameraSession>     _open;
        private readonly CameraSettings           _settings;
        private          Task?                    _active, _disconnect;
        private          bool                     _disposed;
        private          CancellationTokenSource? _lifetime;
        private          ICameraSession?          _session;
        private          CameraDeviceState        _state;

        internal CameraDevice(CameraSettings settings, Func<ICameraSession> open)
        {
            settings.Validate();
            _settings = settings;
            _open     = open ?? throw new ArgumentNullException(nameof(open));
        }

        public string CameraId { get => _settings.CameraId; }

        public CameraDeviceState State
        {
            get
            {
                lock(_gate)
                {
                    return _state;
                }
            }
        }

        public Task ConnectAsync(CancellationToken token = default(CancellationToken))
        {
            lock(_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                token.ThrowIfCancellationRequested();

                if(_state != CameraDeviceState.Disconnected)
                {
                    throw new InvalidOperationException("請先斷開目前相機工作階段。");
                }
                _lifetime   = new CancellationTokenSource();
                _disconnect = null;
                _state      = CameraDeviceState.Connecting;
                return _active = Task.Run(() => ConnectCore(token, _lifetime.Token));
            }
        }

        public Task<ImageFrame> CaptureAsync(ImageRequest request, CancellationToken token = default(CancellationToken))
        {
            if(request.RequestId == Guid.Empty || request.TriggerId == Guid.Empty)
            {
                throw new ArgumentException("Request ID 與 Trigger ID 不得為空。");
            }

            lock(_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                token.ThrowIfCancellationRequested();

                if(_state != CameraDeviceState.Connected || _session is null)
                {
                    throw new InvalidOperationException("相機未連線或正在取像。");
                }
                _state = CameraDeviceState.Capturing;
                Task<ImageFrame> task = Task.Run(() => CaptureCoreAsync(_session, request, token, _lifetime!.Token));
                _active = task;
                return task;
            }
        }

        public Task DisconnectAsync()
        {
            lock(_gate)
            {
                if(_disconnect is not null)
                {
                    return _disconnect;
                }

                if(_state == CameraDeviceState.Disconnected)
                {
                    return Task.CompletedTask;
                }
                _state = CameraDeviceState.Disconnecting;
                Task?                   active   = _active;
                CancellationTokenSource lifetime = _lifetime!;
                lifetime.Cancel();

                return _disconnect = Task.Run(async () =>
                {
                    try
                    {
                        if(active is not null)
                        {
                            await active.ConfigureAwait(false);
                        }
                    }
                    catch(Exception error) when(error is not OutOfMemoryException)
                    {
                        // The caller of the cancelled/faulted operation receives its original exception.
                        AppLog.For("Camera", "CameraDevice", "DRAIN").Debug(error, "取像工作已結束");
                    }
                    finally
                    {
                        try
                        {
                            _session?.Dispose();
                        }
                        finally
                        {
                            lifetime.Dispose();

                            lock(_gate)
                            {
                                _session  = null;
                                _active   = null;
                                _lifetime = null;
                                _state    = CameraDeviceState.Disconnected;
                            }
                        }
                    }
                });
            }
        }

        public async ValueTask DisposeAsync()
        {
            lock(_gate)
            {
                _disposed = true;
            }
            await DisconnectAsync().ConfigureAwait(false);
        }

        internal static CameraDevice Create(CameraSettings settings) => settings.Mode switch
                                                                        {
                                                                            CameraMode.SimulatorFile or CameraMode.SimulatorFolder => new SimulatorCameraDevice(settings),
                                                                            CameraMode.WindowsPreview                              => new CameraDevice(settings, () => MfCameraSession.OpenDevice(settings.CameraId, settings.Source)),
                                                                            var _                                                  => throw new ArgumentOutOfRangeException(nameof(settings)),
                                                                        };

        private void ConnectCore(CancellationToken token, CancellationToken lifetime)
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
            deadline.CancelAfter(_settings.Timeout);
            ICameraSession? session = null;

            try
            {
                deadline.Token.ThrowIfCancellationRequested();
                session = _open();
                deadline.Token.ThrowIfCancellationRequested();

                lock(_gate)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    _session = session;
                    session  = null;

                    if(_state == CameraDeviceState.Connecting)
                    {
                        _state = CameraDeviceState.Connected;
                    }
                }
            }
            catch(Exception error)
            {
                lock(_gate)
                {
                    if(_state != CameraDeviceState.Disconnecting)
                    {
                        _state = CameraDeviceState.Faulted;
                    }
                }

                if(deadline.IsCancellationRequested && !token.IsCancellationRequested && !lifetime.IsCancellationRequested)
                {
                    throw new TimeoutException("相機連線逾時（等待原生連線呼叫返回後清理）。", error);
                }
                throw;
            }
            finally
            {
                session?.Dispose();
            }
        }

        private async Task<ImageFrame> CaptureCoreAsync(ICameraSession session, ImageRequest request, CancellationToken token, CancellationToken lifetime)
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
            deadline.CancelAfter(_settings.Timeout);
            ImageFrame? frame = null;

            try
            {
                deadline.Token.ThrowIfCancellationRequested();
                frame = await session.CaptureAsync(request, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                FrameMetadata m = frame.Metadata;

                if(m.CameraId != CameraId || m.RequestId != request.RequestId || m.TriggerId != request.TriggerId || m.FrameId == Guid.Empty)
                {
                    throw new InvalidDataException("相機回傳影像識別不符。");
                }

                lock(_gate)
                {
                    deadline.Token.ThrowIfCancellationRequested();

                    if(_state != CameraDeviceState.Capturing)
                    {
                        throw new OperationCanceledException(lifetime);
                    }
                    _state = CameraDeviceState.Connected;
                }
                ImageFrame result = frame;
                frame = null;
                return result;
            }
            catch(Exception error)
            {
                lock(_gate)
                {
                    if(_state != CameraDeviceState.Disconnecting)
                    {
                        _state = error is EndOfStreamException ? CameraDeviceState.Connected : CameraDeviceState.Faulted;
                    }
                }

                if(deadline.IsCancellationRequested && !token.IsCancellationRequested && !lifetime.IsCancellationRequested)
                {
                    throw new TimeoutException("相機取像逾時；請斷線後重新連線。", error);
                }
                throw;
            }
            finally
            {
                frame?.Dispose();
            }
        }
    }

    /// <summary>
    ///     Only the explicit simulator implements IImageSource. A free-running Windows preview is not a production
    ///     trigger source.
    /// </summary>
    internal sealed class SimulatorCameraDevice : CameraDevice, IImageSource
    {
        private readonly ReplayPlan _plan;

        internal SimulatorCameraDevice(CameraSettings settings) : this(new ReplayPlan(settings))
        {
        }

        private SimulatorCameraDevice(ReplayPlan plan) : base(plan.Settings, plan.Open)
        {
            if(plan.Settings.Mode is not (CameraMode.SimulatorFile or CameraMode.SimulatorFolder))
            {
                throw new ArgumentException("模擬器模式無效。");
            }
            _plan = plan;
        }

        Task<ImageFrame> IImageSource.AcquireAsync(ImageRequest request, CancellationToken token) => CaptureAsync(request, token);

        /// <summary>Snapshot used by the currently connected replay session, not a second directory enumeration.</summary>
        internal string[] CopyPaths()
        {
            if(State != CameraDeviceState.Connected)
            {
                throw new InvalidOperationException("請先連線模擬相機。");
            }
            return _plan.Paths.ToArray();
        }

        private sealed class ReplayPlan(CameraSettings settings)
        {
            internal CameraSettings Settings { get; }              = settings;
            internal string[]       Paths    { get; private set; } = [];

            internal ICameraSession Open()
            {
                IImageSource source;

                if(Settings.Mode == CameraMode.SimulatorFile)
                {
                    string path = Path.GetFullPath(Settings.Source);

                    if(!File.Exists(path))
                    {
                        throw new FileNotFoundException("模擬影像不存在。", path);
                    }
                    source = new FileImageSource(path, Settings.CameraId);
                    Paths  = [path];
                }
                else
                {
                    FolderReplayImageSource folder = new(Settings.Source, Settings.CameraId);

                    if(folder.Paths.Count == 0)
                    {
                        throw new EndOfStreamException("模擬資料夾無可播放影像。");
                    }
                    source = folder;
                    Paths  = folder.Paths.ToArray();
                }
                return new ReplaySession(source);
            }
        }

        private sealed class ReplaySession(IImageSource source) : ICameraSession
        {
            public Task<ImageFrame> CaptureAsync(ImageRequest request, CancellationToken token) => source.AcquireAsync(request, token);

            public void Dispose()
            {
            }
        }
    }
}
