using System.Diagnostics;

namespace VisionPro
{
    internal sealed partial class BackupDialog : Form
    {
        private readonly Func<bool>                      _administratorAuthorized;
        private readonly Action<string, string, string>? _audit;
        private readonly string                          _dataRoot;
        private readonly Func<bool>                      _maintenanceReady;
        private readonly Func<IDisposable>?              _suspendLogging;
        private          bool                            _busy;
        private          CancellationTokenSource?        _cancellation;
        private          DataRootBackup.Inventory?       _inventory;
        private volatile bool                            _revoked;

        internal BackupDialog(string dataRoot, Func<bool> administratorAuthorized, Func<bool> maintenanceReady, Action<string, string, string>? audit = null, Func<IDisposable>? suspendLogging = null)
        {
            _dataRoot                = Path.GetFullPath(dataRoot);
            _administratorAuthorized = administratorAuthorized ?? throw new ArgumentNullException(nameof(administratorAuthorized));
            _maintenanceReady        = maintenanceReady        ?? throw new ArgumentNullException(nameof(maintenanceReady));
            _audit                   = audit;
            _suspendLogging          = suspendLogging;

            if(!Authorized())
            {
                throw new UnauthorizedAccessException("完整資料根備份僅限管理員。");
            }

            if(!Ready())
            {
                throw new InvalidOperationException("請先停止生產與資料寫入。");
            }
            InitializeComponent();
            _source.Text = _dataRoot;
            UpdateButtons();
        }

        private bool Authorized()
        {
            try
            {
                return !_revoked && _administratorAuthorized();
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                return false;
            }
        }

        private bool Ready()
        {
            try
            {
                AppLog.RequireBackupHealthy();
                return _maintenanceReady();
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                return false;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _authorizationTimer.Start();
            UpdateButtons();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(_busy)
            {
                e.Cancel = true;
                _cancellation?.Cancel();
            }
            base.OnFormClosing(e);
        }

        private void AuthorizationTick(object? sender, EventArgs e)
        {
            // 工作執行緒在檔案控制點檢查授權；不要同時對正被獨占讀取的 Users.xml 取得鎖。
            if(_busy)
            {
                return;
            }

            if(!Authorized())
            {
                _revoked = true;
                _cancellation?.Cancel();
                _grid.Visible = false;

                if(!_busy)
                {
                    Close();
                }
            }

            if(!_busy)
            {
                UpdateButtons();
            }
        }

        private void UpdateButtons()
        {
            bool enabled = !_busy && Authorized() && Ready();
            _preview.Enabled   = enabled;
            _backup.Enabled    = enabled && _sensitive.Checked;
            _inspect.Enabled   = enabled && _sensitive.Checked;
            _restore.Enabled   = enabled && _sensitive.Checked;
            _sensitive.Enabled = enabled;
            _close.Enabled     = !_busy;
            _cancel.Enabled    = _busy;
        }

        private void ConsentChanged(object? sender, EventArgs e) => UpdateButtons();
        private void CancelClicked(object?  sender, EventArgs e) => _cancellation?.Cancel();
        private void CloseClicked(object?   sender, EventArgs e) => Close();

        private void SetInventory(DataRootBackup.Inventory inventory, string action)
        {
            _inventory     = inventory;
            _grid.RowCount = inventory.Items.Count;
            _grid.Invalidate();
            _status.Text = $"{action}：{inventory.FileCount:N0} 個檔案；{inventory.Bytes / 1048576d:N2} MiB；" + $"UTC {inventory.CreatedUtc:yyyy-MM-dd HH:mm:ss}";
        }

        private void CellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(_inventory is null || e.RowIndex < 0 || e.RowIndex >= _inventory.Items.Count)
            {
                return;
            }
            var item = _inventory.Items[e.RowIndex];

            e.Value = e.ColumnIndex switch
                      {
                          0     => item.Path,
                          1     => item.Directory ? "目錄" : "檔案",
                          2     => item.Directory ? null : item.Bytes,
                          3     => item.Sha256,
                          4     => item.Path.StartsWith("Config/Users", StringComparison.Ordinal) || item.Path.StartsWith("Licenses", StringComparison.Ordinal) ? "帳號／授權敏感資料" : "",
                          var _ => null,
                      };
        }

        private async void PreviewClicked(object? sender, EventArgs e)
        {
            await RunAsync("備份預覽", _dataRoot, pauseLogs: true, token => DataRootBackup.Preview(_dataRoot, Authorized, Ready, token), audit: false);
        }

        private async void BackupClicked(object? sender, EventArgs e)
        {
            if(!Authorized() || !Ready() || !_sensitive.Checked || _busy)
            {
                return;
            }
            using var picker = new SaveFileDialog { Filter = "完整資料根 ZIP|*.zip", FileName = $"VisionPro-Data-{DateTime.Now:yyyyMMdd-HHmmss}.zip", OverwritePrompt = false };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            if(MessageBox.Show(this, "完整備份包含帳號雜湊、稽核、授權及客戶資料。ZIP 未加密，請存放於受控位置。確定建立？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }
            await RunAsync("完整備份", picker.FileName, pauseLogs: true, token => DataRootBackup.Create(_dataRoot, picker.FileName, Authorized, Ready, token));
        }

        private string? ChooseArchive()
        {
            using var picker = new OpenFileDialog { Filter = "完整資料根 ZIP|*.zip", CheckFileExists = true };
            return picker.ShowDialog(this) == DialogResult.OK ? picker.FileName : null;
        }

        private async void InspectClicked(object? sender, EventArgs e)
        {
            if(!Authorized() || !Ready() || !_sensitive.Checked || _busy)
            {
                return;
            }

            if(ChooseArchive() is not { } archive)
            {
                return;
            }
            await RunAsync("ZIP 清單與雜湊驗證", archive, pauseLogs: false, token => DataRootBackup.Inspect(archive, Authorized, token), audit: false);
        }

        private async void RestoreClicked(object? sender, EventArgs e)
        {
            if(!Authorized() || !Ready() || !_sensitive.Checked || _busy)
            {
                return;
            }

            if(ChooseArchive() is not { } archive)
            {
                return;
            }
            using var picker = new FolderBrowserDialog { Description = "選擇還原父目錄；會建立新的獨立子目錄。", UseDescriptionForTitle = true };

            if(picker.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            string destination = Path.Combine(picker.SelectedPath, $"VisionPro-Restored-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
            string active      = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_dataRoot));

            if(destination.StartsWith(active + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "還原目錄不可位於現用資料根內。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if(MessageBox.Show(this, $"將還原所有資料至新目錄：\r\n{destination}\r\n不切換目前資料根、不覆蓋任何資料。\r\n" + "授權仍須依目標設備重新驗證。確定還原？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }
            await RunAsync("完整還原", destination, pauseLogs: false, token => DataRootBackup.Restore(archive, destination, Authorized, Ready, token));
        }

        private async Task RunAsync(string action, string target, bool pauseLogs, Func<CancellationToken, DataRootBackup.Inventory> operation, bool audit = true)
        {
            if(_busy || !Authorized() || !Ready())
            {
                return;
            }
            _busy = true;
            using var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            UpdateButtons();
            _status.Text = action + "中…";

            try
            {
                if(audit)
                {
                    _audit?.Invoke("DataRootBackup", target, action + " Requested");
                }

                if(!Authorized() || !Ready())
                {
                    throw new UnauthorizedAccessException("維護權限或工件邊界已變更。");
                }
                DataRootBackup.Inventory inventory;

                // 由 host 提供只在受控維護期間有效的 logger lease。
                // 此視窗與測試均不得自行關閉／重新初始化全域 Serilog。
                using(var lease = pauseLogs ? _suspendLogging?.Invoke() : null)
                {
                    inventory = await Task.Run(() => operation(cancellation.Token), cancellation.Token);
                }

                if(audit)
                {
                    _audit?.Invoke("DataRootBackup", target, action + " Success");
                }

                if(!_revoked)
                {
                    SetInventory(inventory, action + "完成");
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                _status.Text = action + "未完成：" + error.Message;

                if(audit && Authorized())
                {
                    try
                    {
                        _audit?.Invoke("DataRootBackup", target, action + " Failed: " + error.Message);
                    }
                    catch(Exception auditError) when(auditError is not OutOfMemoryException)
                    {
                        Trace.TraceError(auditError.ToString());
                    }
                }

                if(!_revoked)
                {
                    MessageBox.Show(this, _status.Text, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                _cancellation = null;
                _busy         = false;

                if(!Authorized())
                {
                    Close();
                }
                else
                {
                    UpdateButtons();
                }
            }
        }
    }
}
