namespace VisionPro
{
    /// <summary>設定離線或 Windows 相機來源，並受目前使用者授權限制。</summary>
    internal sealed partial class CameraDialog : Form
    {
        /// <summary>為相機設定操作寫入呼叫端指定的稽核紀錄。</summary>
        private readonly Action<string, string, string>? _audit;
        private readonly Func<bool>               _authorized;
        private readonly bool                     _loading;
        private readonly CameraSettingsStore      _store;
        /// <summary>記錄視窗是否正在關閉、已允許關閉或已撤銷操作授權。</summary>
        private          bool                     _closing, _closeAllowed, _revoked;
        private          CameraDevice?            _device;
        /// <summary>目前相機作業的取消權杖來源。</summary>
        private          CancellationTokenSource? _operation;
        private          Task?                    _work;

        /// <summary>建立相機設定對話框並綁定設定存放區、授權及稽核回呼。</summary>
        internal CameraDialog(string dataRoot, Func<bool> authorized, Action<string, string, string>? audit = null)
        {
            _store      = new CameraSettingsStore(dataRoot);
            _authorized = authorized ?? throw new ArgumentNullException(nameof(authorized));
            _audit      = audit;
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);
            _loading = true;
            _mode.Items.AddRange("離線單檔模擬器", "離線資料夾 Replay 模擬器", "Windows 相機（連續串流預覽）");
            _mode.SelectedIndex = 0;

            try
            {
                if(_store.Load() is { } settings)
                {
                    _cameraId.Text      = settings.CameraId;
                    _mode.SelectedIndex = (int)settings.Mode;
                    _source.Text        = settings.Source;
                    _timeout.Value      = settings.TimeoutMilliseconds;
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                SetStatus("設定讀取失敗：" + error.Message);
            }
            _loading = false;

            _mode.SelectedIndexChanged += (_, _) =>
            {
                if(!_loading)
                {
                    _source.Clear();
                    _devices.Items.Clear();
                    ClearPreview();
                }
                UpdateControls();
            };
            _choose.Click   += (_, _) => ChooseSource();
            _discover.Click += (_, _) => BeginOperation(DiscoverAsync);

            _devices.SelectedIndexChanged += (_, _) =>
            {
                if(_devices.SelectedItem is WindowsCameraInfo info)
                {
                    _source.Text = info.SymbolicLink;
                }
                UpdateControls();
            };
            _save.Click       += (_, _) => BeginOperation(SaveAsync);
            _connect.Click    += (_, _) => BeginOperation(ConnectAsync);
            _disconnect.Click += (_, _) => BeginOperation(async _ => await DisconnectDeviceAsync());
            _capture.Click    += (_, _) => BeginOperation(token => PreviewAsync(false, token));
            _live.Click       += (_, _) => BeginOperation(token => PreviewAsync(true,  token));
            _stop.Click       += (_, _) => _operation?.Cancel();
            _close.Click      += (_, _) => Close();

            _authorizationTimer.Tick += (_, _) =>
            {
                if(_device is not null && !CheckAuthorization())
                {
                    Revoke();
                }
                UpdateControls();
            };
            _authorizationTimer.Start();
            UpdateControls();
        }

        private CameraMode Mode { get => (CameraMode)_mode.SelectedIndex; }

        private bool CheckAuthorization()
        {
            if(_revoked || _closing)
            {
                return false;
            }

            try
            {
                return _authorized();
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                return false;
            }
        }

        private void RequireAuthorization()
        {
            if(CheckAuthorization())
            {
                return;
            }
            Revoke();
            throw new UnauthorizedAccessException("相機操作授權已失效。");
        }

        private void Revoke()
        {
            if(_revoked)
            {
                return;
            }
            _revoked = true;
            _operation?.Cancel();
            SetStatus("授權已失效，停止相機工作階段。");

            if(!_closing && _operation is null && _device is not null)
            {
                BeginOperation(async _ => await DisconnectDeviceAsync(), checkAuthorization: false);
            }
        }

        private CameraSettings ReadSettings()
        {
            var settings = new CameraSettings(_cameraId.Text.Trim(), Mode, _source.Text, (int)_timeout.Value);
            settings.Validate();
            return settings;
        }

        private void ChooseSource()
        {
            if(!CheckAuthorization())
            {
                Revoke();
                return;
            }

            if(Mode == CameraMode.SimulatorFile)
            {
                using var dialog = new OpenFileDialog { Filter = "影像檔|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm;*.pbm;*.pnm;*.tif;*.tiff|所有檔案|*.*", CheckFileExists = true, Multiselect = false };

                if(dialog.ShowDialog(this) == DialogResult.OK)
                {
                    _source.Text = Path.GetFullPath(dialog.FileName);
                }
            }
            else if(Mode == CameraMode.SimulatorFolder)
            {
                using var dialog = new FolderBrowserDialog();

                if(dialog.ShowDialog(this) == DialogResult.OK)
                {
                    _source.Text = Path.GetFullPath(dialog.SelectedPath);
                }
            }
            UpdateControls();
        }

        private async Task DiscoverAsync(CancellationToken token)
        {
            // Discovery only on an explicit user click; it does not activate a camera.
            var found = await Task.Run(MfCameraSession.Discover);
            token.ThrowIfCancellationRequested();
            RequireAuthorization();
            _devices.Items.Clear();
            _devices.Items.AddRange(found);

            if(found.Length > 0)
            {
                _devices.SelectedIndex = 0;
            }
            SetStatus($"找到 {found.Length} 個 Windows 影像裝置。");
        }

        /// <summary>稽核相機設定請求並保存經驗證的 XML 設定。</summary>
        private async Task SaveAsync(CancellationToken token)
        {
            var settings = ReadSettings();
            RequireAuthorization();
            const string action = "Camera.Settings";
            RecordAudit(action, settings.CameraId, "requested");

            try
            {
                await Task.Run(() => _store.Save(settings), token);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                RecordAudit(action, settings.CameraId, "error");
                throw;
            }
            RecordAudit(action, settings.CameraId, "success");
            SetStatus("相機 XML 設定已儲存。");
        }

        /// <summary>寫入相機設定稽核；失敗時記錄 Alarm 並停止目前操作。</summary>
        private void RecordAudit(string action, string target, string outcome)
        {
            try
            {
                (_audit ?? throw new InvalidOperationException("未設定相機設定稽核回呼。"))(action, target, outcome);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                _revoked = true;
                _operation?.Cancel();
                AppLog.For("Alarm", "Camera", "AUDIT_FAULT").Error(error, "相機設定操作稽核失敗");
                throw new InvalidOperationException("安全稽核寫入失敗，已停止操作。", error);
            }
        }

        private async Task ConnectAsync(CancellationToken token)
        {
            var settings = ReadSettings();
            RequireAuthorization();
            ClearPreview();
            _device = CameraDevice.Create(settings);

            try
            {
                SetStatus("連線中...");
                await _device.ConnectAsync(token);
                RequireAuthorization();
                SetStatus("已連線；尚未開始預覽。");
            }
            catch
            {
                await DisconnectDeviceAsync();
                throw;
            }
        }

        private async Task PreviewAsync(bool continuous, CancellationToken token)
        {
            var device = _device ?? throw new InvalidOperationException("相機尚未連線。");

            do
            {
                token.ThrowIfCancellationRequested();
                RequireAuthorization();
                var       request = new ImageRequest(Guid.NewGuid(), Guid.NewGuid());
                using var frame   = await device.CaptureAsync(request, token);
                token.ThrowIfCancellationRequested();
                RequireAuthorization();
                var image    = NativeInspector.Preview(frame.Image);
                var previous = _preview.Image;
                _preview.Image = image;
                previous?.Dispose();
                var m = frame.Metadata;
                _metadata.Text = $"Camera: {m.CameraId}\r\nFrame: {m.FrameId:D}\r\nRequest: {m.RequestId:D}\r\nTrigger: {m.TriggerId:D}\r\nUTC: {m.Timestamp:O}\r\n{m.PixelFormat}  {m.Width} × {m.Height}  Stride={m.Stride}";
                SetStatus(Mode == CameraMode.WindowsPreview ? "連續串流預覽：Request/Trigger ID 為軟體預覽識別，非硬體同步證據。" : "離線模擬影格已擷取。");

                if(continuous)
                {
                    await Task.Delay(50, token);
                }
            } while(continuous);
        }

        private async Task DisconnectDeviceAsync()
        {
            var device = _device;

            if(device is null)
            {
                return;
            }

            try
            {
                await device.DisposeAsync();
            }
            finally
            {
                _device = null;
                ClearPreview();
            }
            SetStatus("已斷線。");
        }

        private void ClearPreview()
        {
            var previous = _preview.Image;
            _preview.Image = null;
            previous?.Dispose();
            _metadata.Clear();
        }

        private void BeginOperation(Func<CancellationToken, Task> action, bool checkAuthorization = true)
        {
            if(_operation is not null || _closing)
            {
                return;
            }

            if(checkAuthorization && !CheckAuthorization())
            {
                Revoke();
                return;
            }
            var cancellation = new CancellationTokenSource();
            _operation = cancellation;
            UpdateControls();
            _work = RunOperationAsync(action, cancellation);
        }

        private async Task RunOperationAsync(Func<CancellationToken, Task> action, CancellationTokenSource cancellation)
        {
            // Always return to the message pump before invoking the operation.
            await Task.Yield();

            try
            {
                await action(cancellation.Token);
            }
            catch(EndOfStreamException)
            {
                ClearPreview();
                SetStatus(Mode == CameraMode.WindowsPreview ? "串流已結束，請斷線後重新連線。" : "離線播放已結束；重新連線可開始新的播放。");
            }
            catch(OperationCanceledException)
            {
                SetStatus("操作已取消。");
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                SetStatus(error.Message);
            }
            finally
            {
                try
                {
                    if(_revoked || cancellation.IsCancellationRequested || _device?.State == CameraDeviceState.Faulted)
                    {
                        await DisconnectDeviceAsync();
                    }
                }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    SetStatus("斷線失敗：" + error.Message);
                }
                _operation = null;
                cancellation.Dispose();
                UpdateControls();
            }
        }

        private void SetStatus(string message) => _status.Text = message;

        /// <summary>依授權、作業狀態、來源模式及稽核回呼更新相機控制項。</summary>
        private void UpdateControls()
        {
            bool allowed                            = !_closing && !_revoked && _operation is null;
            bool idle                               = allowed   && _device is null;
            bool connected                          = allowed   && _device?.State == CameraDeviceState.Connected;
            bool hardware                           = Mode == CameraMode.WindowsPreview;
            _mode.Enabled       = _cameraId.Enabled = _timeout.Enabled = idle;
            _choose.Enabled     = idle && !hardware;
            _discover.Enabled   = _devices.Enabled = idle && hardware;
            _save.Enabled       = idle && _audit is not null && _source.TextLength > 0;
            _connect.Enabled    = idle && _source.TextLength > 0;
            _disconnect.Enabled = allowed && _device is not null;
            _capture.Enabled    = _live.Enabled = connected;
            _stop.Enabled       = !_closing && _operation is not null;
            _close.Enabled      = !_closing;
            _state.Text         = _device?.State.ToString() ?? CameraDeviceState.Disconnected.ToString();
            _capabilities.Text  = hardware ? "Windows Media Foundation：驅動預設解析度/幀率、RGB32 轉 BGR24。僅串流預覽；無硬體 Trigger、曝光/Gain/ROI 控制及 GigE/USB3 Vision 驗收。" : "離線模擬：每次軟體請求讀取一張來源影像，保留原始位元深度；Replay 不循環。";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);

            if(_closeAllowed || e.Cancel)
            {
                return;
            }
            e.Cancel = true;

            if(_closing)
            {
                return;
            }
            _closing = true;
            _authorizationTimer.Stop();
            _operation?.Cancel();
            UpdateControls();
            _ = CloseAfterStopAsync();
        }

        private async Task CloseAfterStopAsync()
        {
            await Task.Yield();

            try
            {
                if(_work is not null)
                {
                    await _work;
                }
                await DisconnectDeviceAsync();
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                SetStatus("關閉清理失敗：" + error.Message);
            }
            _closeAllowed = true;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                _authorizationTimer.Dispose();
                var image = _preview.Image;
                _preview.Image = null;
                image?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
