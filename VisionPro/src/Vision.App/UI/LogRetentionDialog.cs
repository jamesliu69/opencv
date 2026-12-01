namespace VisionPro
{
    internal sealed partial class LogRetentionDialog : Form
    {
        private readonly Action<string, string, string>     _audit;
        private readonly Func<bool>                         _authorized;
        private readonly Func<bool>                         _maintenanceReady;
        private readonly LogRetentionService                _service;
        private readonly LogRetentionPolicyStore            _store;
        private readonly Func<IDisposable>                  _suspendLogging;
        private          bool                               _busy, _loading;
        private          LogRetentionService.PreviewResult? _preview;
        private volatile bool                               _revoked;
        private          LogRetentionPolicy                 _saved;

        internal LogRetentionDialog(LogRetentionPolicyStore store, LogRetentionService service, Func<bool> authorized, Func<bool> maintenanceReady, Action<string, string, string> audit, Func<IDisposable> suspendLogging)
        {
            _store            = store            ?? throw new ArgumentNullException(nameof(store));
            _service          = service          ?? throw new ArgumentNullException(nameof(service));
            _authorized       = authorized       ?? throw new ArgumentNullException(nameof(authorized));
            _maintenanceReady = maintenanceReady ?? throw new ArgumentNullException(nameof(maintenanceReady));
            _audit            = audit            ?? throw new ArgumentNullException(nameof(audit));
            _suspendLogging   = suspendLogging   ?? throw new ArgumentNullException(nameof(suspendLogging));
            LogRetentionPolicyStore.Require(Allowed, Ready);
            _saved = _store.Load();
            InitializeComponent();
            SetDraft(_saved);
            UpdateButtons();
        }

        private bool Allowed()
        {
            try
            {
                return !_revoked && _authorized();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        private bool Ready()
        {
            try
            {
                return _maintenanceReady();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        private LogRetentionPolicy Draft() => new((int)_applicationDays.Value, (int)_inspectionDays.Value, (int)_cameraDays.Value, (int)_communicationDays.Value, (int)_alarmDays.Value, (int)_auditDays.Value);

        private void SetDraft(LogRetentionPolicy policy)
        {
            _loading = true;

            try
            {
                _applicationDays.Value   = policy.Application;
                _inspectionDays.Value    = policy.Inspection;
                _cameraDays.Value        = policy.Camera;
                _communicationDays.Value = policy.Communication;
                _alarmDays.Value         = policy.Alarm;
                _auditDays.Value         = policy.Audit;
            }
            finally
            {
                _loading = false;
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
            }
            base.OnFormClosing(e);
        }

        private void AuthorizationTick(object? sender, EventArgs e)
        {
            if(_busy)
            {
                return;
            }

            if(!Allowed() || !Ready())
            {
                Revoke();
            }
            else
            {
                UpdateButtons();
            }
        }

        private void Revoke()
        {
            _revoked = true;
            _authorizationTimer.Stop();
            _grid.Visible = false;
            _summary.Text = "維護權限或工件邊界已失效。";
            UpdateButtons();

            if(!_busy)
            {
                Close();
            }
        }

        private void UpdateButtons()
        {
            bool enabled                                       = !_busy && Allowed() && Ready();
            _applicationDays.Enabled = _inspectionDays.Enabled = _cameraDays.Enabled = _communicationDays.Enabled = _alarmDays.Enabled = _auditDays.Enabled = enabled;
            _suggested.Enabled       = _forever.Enabled        = enabled;
            _save.Enabled            = enabled && Draft() != _saved;
            _previewButton.Enabled   = enabled && Draft() == _saved;
            _purge.Enabled           = enabled && Draft() == _saved && _preview is { EligibleCount: > 0 };
            _close.Enabled           = !_busy;
        }

        private void PolicyChanged(object? sender, EventArgs e)
        {
            if(_loading)
            {
                return;
            }
            InvalidatePreview("政策已編輯；請儲存後重新預覽。");
            UpdateButtons();
        }

        private void SuggestedClicked(object? sender, EventArgs e)
        {
            SetDraft(LogRetentionPolicy.Suggested);
            PolicyChanged(sender, e);
        }

        private void ForeverClicked(object? sender, EventArgs e)
        {
            SetDraft(LogRetentionPolicy.Default);
            PolicyChanged(sender, e);
        }

        private void InvalidatePreview(string text)
        {
            _preview       = null;
            _grid.RowCount = 0;
            _summary.Text  = text;
        }

        private async void SaveClicked(object? sender, EventArgs e)
        {
            if(_busy || !Allowed() || !Ready())
            {
                return;
            }
            var policy   = Draft();
            var expected = _saved;
            _busy = true;
            UpdateButtons();

            try
            {
                await Task.Run(() => _store.Save(policy, expected, Allowed, Ready, _audit));
                _saved = policy;
                InvalidatePreview("政策已儲存；尚未刪除任何 Log。");
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                Error(ex.Message);
            }
            finally
            {
                Finish();
            }
        }

        private async void PreviewClicked(object? sender, EventArgs e)
        {
            if(_busy || !Allowed() || !Ready() || Draft() != _saved)
            {
                return;
            }
            var policy = _saved;
            _busy = true;
            InvalidatePreview("正在檢查 rolling 檔名、日期、獨占狀態與 SHA-256…");
            UpdateButtons();

            try
            {
                var preview = await Task.Run(() => _service.Preview(policy, Allowed, Ready));

                if(!Allowed() || !Ready())
                {
                    return;
                }
                _preview       = preview;
                _grid.RowCount = preview.Items.Count;
                _grid.Invalidate();
                _summary.Text = $"本機日界 {preview.LocalToday:yyyy-MM-dd}；可清理 {preview.EligibleCount:N0} 檔，" + $"約 {preview.EligibleBytes / 1048576d:N2} MiB；保留 {preview.Items.Count - preview.EligibleCount:N0} 項。";
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                Error(ex.Message);
            }
            finally
            {
                Finish();
            }
        }

        private async void PurgeClicked(object? sender, EventArgs e)
        {
            if(_busy || !Allowed() || !Ready() || _preview is not { EligibleCount: > 0 } preview || Draft() != _saved)
            {
                return;
            }

            if(MessageBox.Show(this, $"確定永久刪除已預覽的 {preview.EligibleCount:N0} 個歷史 TXT？\r\n" + "無法復原，建議先備份；不清除正式 Users.xml 稽核。清理時將逐檔重新驗證。", "確認清理 Log", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }
            _busy = true;
            InvalidatePreview("正在重新驗證已確認清單…");
            UpdateButtons();

            try
            {
                var report = await Task.Run(() => _service.ApplyConfirmed(preview, Allowed, Ready, true, _audit, _suspendLogging));
                _summary.Text = $"已提交刪除 {report.Deleted.Count:N0} 檔。請重新預覽。";

                if(!report.Completed)
                {
                    Error($"清理已停止，已提交 {report.Deleted.Count:N0} 檔；其餘未提交。\r\n{report.Failure}");
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                Error(ex.Message);
            }
            finally
            {
                Finish();
            }
        }

        private void Finish()
        {
            _busy = false;

            if(!Allowed() || !Ready())
            {
                Revoke();
            }
            else
            {
                UpdateButtons();
            }
        }

        private void Error(string message)
        {
            if(Allowed())
            {
                MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void CloseClicked(object? sender, EventArgs e) => Close();

        private void CellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(_preview is null || e.RowIndex < 0 || e.RowIndex >= _preview.Items.Count)
            {
                return;
            }
            var item = _preview.Items[e.RowIndex];

            e.Value = e.ColumnIndex switch
                      {
                          0     => item.Eligible ? "清理" : "保留",
                          1     => item.Category,
                          2     => item.Name,
                          3     => item.Day?.ToString("yyyy-MM-dd"),
                          4     => item.Identity?.Bytes,
                          5     => item.Reason,
                          var _ => null,
                      };
        }
    }
}
