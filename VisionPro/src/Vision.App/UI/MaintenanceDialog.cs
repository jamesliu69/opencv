namespace VisionPro
{
    /// <summary>稽核保護與壓縮；一般備份、容量與保留管理使用主畫面既有正式入口。</summary>
    internal sealed partial class MaintenanceDialog : Form
    {
        private readonly Func<bool>             _authorized;
        private readonly Func<TimeSpan, string> _compactAudit;
        private readonly Func<string>           _readAuditProtectionStatus;
        private          bool                   _busy;

        internal MaintenanceDialog(Func<bool> authorized, Func<TimeSpan, string> compactAudit, Func<string> auditProtectionStatus)
        {
            _authorized                = authorized            ?? throw new ArgumentNullException(nameof(authorized));
            _compactAudit              = compactAudit          ?? throw new ArgumentNullException(nameof(compactAudit));
            _readAuditProtectionStatus = auditProtectionStatus ?? throw new ArgumentNullException(nameof(auditProtectionStatus));
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);
            UpdateControls();
        }

        private bool Authorized()
        {
            try
            {
                return _authorized();
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                return false;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            if(!Authorized())
            {
                Close();
                return;
            }
            _authorizationTimer.Start();
            _ = RefreshProtectionAsync();
        }

        private void AuthorizationTick(object? sender, EventArgs e)
        {
            if(!Authorized())
            {
                _auditProtectionStatus.Clear();
                _status.Text = "稽核管理權限已失效。";

                if(!_busy)
                {
                    Close();
                }
            }
            UpdateControls();
        }

        private void UpdateControls()
        {
            bool permitted                      = !_busy && Authorized();
            _refresh.Enabled = _compact.Enabled = permitted;
            _close.Enabled   = !_busy;
        }

        private async Task RefreshProtectionAsync()
        {
            if(_busy || !Authorized())
            {
                return;
            }
            _busy = true;
            UpdateControls();

            try
            {
                string status = await Task.Run(_readAuditProtectionStatus);

                if(Authorized())
                {
                    _auditProtectionStatus.Text = status;
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                if(Authorized())
                {
                    _status.Text = "稽核保護狀態讀取失敗：" + error.Message;
                }
            }
            finally
            {
                _busy = false;

                if(!Authorized())
                {
                    Close();
                }
                else
                {
                    UpdateControls();
                }
            }
        }

        private async void RefreshClicked(object? sender, EventArgs e) => await RefreshProtectionAsync();

        private async void CompactClicked(object? sender, EventArgs e)
        {
            if(_busy || !Authorized())
            {
                return;
            }

            if(MessageBox.Show(this, "確認壓縮超過 365 天的稽核紀錄？稽核完整性將先驗證，並保留保護標記。", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            if(!Authorized())
            {
                return;
            }
            _busy = true;
            UpdateControls();

            try
            {
                string summary = await Task.Run(() =>
                {
                    if(!Authorized())
                    {
                        throw new UnauthorizedAccessException("稽核管理權限已失效。");
                    }
                    return _compactAudit(TimeSpan.FromDays(365));
                });

                if(Authorized())
                {
                    _status.Text = "稽核壓縮完成：" + summary;
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                if(Authorized())
                {
                    _status.Text = "稽核壓縮失敗：" + error.Message;
                }
            }
            finally
            {
                _busy = false;

                if(!Authorized())
                {
                    Close();
                }
                else
                {
                    UpdateControls();
                }
            }

            if(Authorized() && !IsDisposed)
            {
                await RefreshProtectionAsync();
            }
        }

        private void CloseClicked(object? sender, EventArgs e) => Close();

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(_busy)
            {
                e.Cancel = true;
            }
            base.OnFormClosing(e);
        }
    }
}
