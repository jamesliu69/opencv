using System.Globalization;
using System.IO.Ports;

namespace VisionPro
{
    /// <summary>管理 Serial 離線影像檢測設定與明確確認後的實體連線。</summary>
    internal sealed partial class SerialDialog : Form
    {
        /// <summary>為 Serial 設定及連線操作寫入呼叫端指定的稽核紀錄。</summary>
        private readonly Action<string, string, string> _audit;
        private readonly Func<bool>               _authorized;
        private readonly string                   _dataRoot;
        private readonly Runtime                  _runtime;
        private readonly PublishedRecipe?         _selectedRecipe;
        private readonly SerialSettingsStore      _store;
        private          SerialInspectionAdapter? _adapter;
        private          bool                     _closing;
        /// <summary>稽核寫入失敗後阻止後續 Serial 操作。</summary>
        private          bool                     _auditFaulted;
        /// <summary>目前實體 Serial 檢測工作階段的停止權杖。</summary>
        private          CancellationTokenSource? _stop;

        /// <summary>建立 Serial 對話框並綁定設定、已發布配方、Runtime、授權及稽核回呼。</summary>
        internal SerialDialog(string dataRoot, PublishedRecipe? selectedRecipe, Runtime runtime, Func<bool> authorized, Action<string, string, string> audit)
        {
            _dataRoot       = SerialPaths.LocalPath(dataRoot);
            _store          = new SerialSettingsStore(_dataRoot);
            _selectedRecipe = selectedRecipe;
            _runtime        = runtime    ?? throw new ArgumentNullException(nameof(runtime));
            _authorized     = authorized ?? throw new ArgumentNullException(nameof(authorized));
            _audit          = audit      ?? throw new ArgumentNullException(nameof(audit));

            if(!_authorized())
            {
                throw new UnauthorizedAccessException("Serial 設定權限不足。");
            }
            InitializeComponent();
            _parity.Items.AddRange(Enum.GetNames<Parity>());
            _handshake.Items.AddRange(Enum.GetNames<Handshake>());
            _stopBits.Items.AddRange(nameof(StopBits.One), nameof(StopBits.Two));
            _dataBits.Items.AddRange("7", "8");
            _parity.SelectedItem    = nameof(Parity.None);
            _handshake.SelectedItem = nameof(Handshake.None);
            _stopBits.SelectedItem  = nameof(StopBits.One);
            _dataBits.SelectedItem  = "8";
            _recipe.Text            = selectedRecipe is { IsPublished: true } ? $"已發布配方：{selectedRecipe.Recipe.Product} / v{selectedRecipe.Recipe.Version}" : "未選擇已發布配方，不能啟動。";

            try
            {
                if(_store.Load() is { } settings)
                {
                    ShowSettings(settings);
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                _status.Text = "設定讀取失敗：" + ex.Message;
            }
            _browse.Click     += (_,       _) => Browse();
            _save.Click       += (_,       _) => SaveSettings();
            _start.Click      += async (_, _) => await StartAsync();
            _disconnect.Click += (_,       _) => _stop?.Cancel();
            _close.Click      += (_,       _) => Close();

            _timer.Tick += (_, _) =>
            {
                if(!CheckAuthorization())
                {
                    _stop?.Cancel();
                }
                RefreshDiagnostics();
                UpdateControls();
            };

            FormClosing += (_, e) =>
            {
                if(_stop is not null)
                {
                    _closing = true;
                    e.Cancel = true;
                    _stop.Cancel();
                    _status.Text = "等待 Serial 停止及已接受工件持久化。";
                }
            };
            _timer.Start();
            UpdateControls();
        }

        /// <summary>確認目前操作者仍有權操作 Serial，且本視窗尚未因稽核故障停用。</summary>
        private bool CheckAuthorization()
        {
            try
            {
                return !_auditFaulted && _authorized();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        private void RequireAuthorization()
        {
            if(!CheckAuthorization())
            {
                throw new UnauthorizedAccessException("Serial 設定／檢測授權已失效。");
            }
        }

        private void ShowSettings(SerialSettings settings)
        {
            _port.Text               = settings.PortName;
            _baud.Value              = settings.BaudRate;
            _parity.SelectedItem     = settings.Parity.ToString();
            _dataBits.SelectedItem   = settings.DataBits.ToString(CultureInfo.InvariantCulture);
            _stopBits.SelectedItem   = settings.StopBits.ToString();
            _handshake.SelectedItem  = settings.Handshake.ToString();
            _frameTimeout.Value      = settings.FrameTimeoutMilliseconds;
            _writeTimeout.Value      = settings.WriteTimeoutMilliseconds;
            _inspectionTimeout.Value = settings.InspectionTimeoutMilliseconds;
            _source.Text             = settings.SourceDirectory;
        }

        private SerialSettings ReadSettings()
        {
            var value = new SerialSettings(_port.Text.Trim(), (int)_baud.Value, Enum.Parse<Parity>((string)_parity.SelectedItem!), int.Parse((string)_dataBits.SelectedItem!, CultureInfo.InvariantCulture), Enum.Parse<StopBits>((string)_stopBits.SelectedItem!), Enum.Parse<Handshake>((string)_handshake.SelectedItem!), (int)_frameTimeout.Value, (int)_writeTimeout.Value, (int)_inspectionTimeout.Value, _source.Text.Trim());
            value.Validate();
            return value;
        }

        private void Browse()
        {
            if(!CheckAuthorization())
            {
                return;
            }
            using var dialog = new FolderBrowserDialog { Description = "選擇本機離線影像來源目錄", UseDescriptionForTitle = true, ShowNewFolderButton = false };

            if(dialog.ShowDialog(this) == DialogResult.OK)
            {
                _source.Text = dialog.SelectedPath;
            }
        }

        /// <summary>稽核後保存已驗證的 Serial XML 設定，且不開啟實體串口。</summary>
        private void SaveSettings()
        {
            try
            {
                RequireAuthorization();

                if(_stop is not null)
                {
                    throw new InvalidOperationException("先停止 Serial。");
                }
                SerialSettings settings = ReadSettings();
                const string action = "Serial.Settings";
                RecordAudit(action, settings.PortName, "requested");

                try
                {
                    _store.Save(settings);
                }
                catch(Exception error) when(error is not OutOfMemoryException)
                {
                    RecordAudit(action, settings.PortName, "error");
                    throw;
                }
                RecordAudit(action, settings.PortName, "success");
                _status.Text = "Serial XML 設定已保存；未開啟任何串口。";
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                _status.Text = "錯誤：" + ex.Message;
            }
        }

        /// <summary>稽核並執行使用者確認的實體 Serial 檢測連線。</summary>
        private async Task StartAsync()
        {
            if(_stop is not null)
            {
                return;
            }

            bool          auditRequested = false;
            string?       auditTarget    = null;
            const string  auditAction    = "Serial.Connect";

            try
            {
                RequireAuthorization();
                var settings = ReadSettings();

                if(_store.Load() != settings)
                {
                    throw new InvalidOperationException("請先保存目前設定。");
                }

                if(_selectedRecipe is not { IsPublished: true })
                {
                    throw new InvalidOperationException("未選擇已發布配方。");
                }

                if(_runtime.State != RuntimeState.Ready)
                {
                    throw new InvalidOperationException("Runtime 尚未 Ready。");
                }

                // 只有這個明確的使用者操作才可能開啟真實 COM，設定保存與視窗開啟不會連線。
                if(MessageBox.Show(this, $"即將手動開啟實體 {settings.PortName}，僅依外部 JSON/LF 請求執行本機影像檢測及回覆。\r\n" + "請先確認現場設備、接線、通訊參數及操作授權。是否啟動？", "確認實體 Serial 連線", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    return;
                }
                RequireAuthorization();
                auditTarget = settings.PortName;
                RecordAudit(auditAction, auditTarget, "requested");
                auditRequested = true;
                _adapter = new SerialInspectionAdapter(_dataRoot, settings, _selectedRecipe, _runtime);
                using var stop = new CancellationTokenSource();
                _stop = stop;
                UpdateControls();
                await _adapter.RunPortAsync(CheckAuthorization, stop.Token);
                RecordAudit(auditAction, auditTarget, "success");
                _status.Text = "Serial session 已停止；未確認結果保留在日誌。";
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                if(auditRequested)
                {
                    try
                    {
                        RecordAudit(auditAction, auditTarget!, "error");
                    }
                    catch(Exception auditError) when(auditError is not OutOfMemoryException)
                    {
                        _status.Text = "Serial 稽核失敗：" + auditError.Message;
                        return;
                    }
                }
                _status.Text = "Serial 停止：" + ex.Message;
            }
            finally
            {
                _stop = null;
                RefreshDiagnostics();
                UpdateControls();

                if(_closing && !IsDisposed)
                {
                    Close();
                }
            }
        }

        /// <summary>寫入 Serial 操作稽核；失敗時記錄 Alarm 並停止目前工作階段。</summary>
        private void RecordAudit(string action, string target, string outcome)
        {
            try
            {
                _audit(action, target, outcome);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                _auditFaulted = true;
                _stop?.Cancel();
                AppLog.For("Alarm", "Serial", "AUDIT_FAULT").Error(error, "Serial 操作稽核失敗");
                throw new InvalidOperationException("安全稽核寫入失敗，已停止操作。", error);
            }
        }

        private void RefreshDiagnostics()
        {
            if(_adapter is null)
            {
                return;
            }
            var d = _adapter.Diagnostics;
            _diagnostics.Text = $"模式：{d.Mode}    連線：{d.State}    Runtime：{_runtime.State}\r\n" + $"請求 {d.Requests}／回覆 {d.Responses}／接受 {d.Accepted}／重播 {d.Replayed}／ACK {d.Acknowledged}／協定錯誤 {d.ProtocolErrors}\r\n" + $"最後 RequestId：{d.LastRequestId}\r\n最後錯誤：{d.LastError}";
        }

        private void UpdateControls()
        {
            bool authorized                          = CheckAuthorization();
            bool active                              = _stop is not null;
            _settings.Enabled   = _sourceRow.Enabled = !active && authorized;
            _save.Enabled       = !active && authorized;
            _start.Enabled      = !active && authorized && _selectedRecipe is { IsPublished: true } && _runtime.State == RuntimeState.Ready;
            _disconnect.Enabled = active;
            _close.Enabled      = true;
        }
    }
}
