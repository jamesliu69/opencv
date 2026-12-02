using System.Globalization;

namespace VisionPro
{
    /// <summary>資料維護視窗；預覽不清除，只有明確確認後才執行。</summary>
    internal sealed partial class RetentionDialog : Form
    {
        private readonly Action<string, string, string>?    _audit;
        private readonly Func<bool>                         _authorized;
        private readonly HashSet<Guid>                      _protected;
        private readonly ResultRepository                   _repository;
        private readonly RetentionPolicyStore               _store;
        private          bool                               _busy, _valid;
        private          ResultRepository.RetentionPreview? _preview;
        private volatile bool                               _revoked;
        private          RetentionPolicy                    _saved;

        internal RetentionDialog(ResultRepository repository, RetentionPolicyStore store, Func<bool> authorized, Action<string, string, string>? audit = null)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _store      = store      ?? throw new ArgumentNullException(nameof(store));
            _authorized = authorized ?? throw new ArgumentNullException(nameof(authorized));
            _audit      = audit;

            if(!Allowed())
            {
                throw new UnauthorizedAccessException("目前沒有資料保留維護權限。");
            }
            _saved     = store.Load();
            _protected = _saved.ProtectedRequests.ToHashSet();
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);
            _okEnabled.Checked = _saved.OkDays != 0;
            _ngEnabled.Checked = _saved.NgDays != 0;
            _okDays.Value      = _saved.OkDays == 0 ? 365 : _saved.OkDays;
            _ngDays.Value      = _saved.NgDays == 0 ? 365 : _saved.NgDays;
            _okDays.Enabled    = _okEnabled.Checked;
            _ngDays.Enabled    = _ngEnabled.Checked;
            _summary.Text      = "請先預覽，確認所有待清除及保留的項目；MES 未入列／未確認 ACK 的結果會自動保留。";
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

        private RetentionPolicy Draft() => new(_okEnabled.Checked ? (int)_okDays.Value : 0, _ngEnabled.Checked ? (int)_ngDays.Value : 0, _protected);

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            if(!Allowed())
            {
                Revoke();
                return;
            }
            _authorizationTimer.Start();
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
            if(!Allowed())
            {
                Revoke();
            }
        }

        private void Revoke()
        {
            _revoked = true;
            _authorizationTimer.Stop();
            _grid.Visible = false;
            _summary.Text = "資料維護權限已失效。未開始的清除交易將停止。";
            UpdateButtons();

            if(!_busy)
            {
                Close();
            }
        }

        private void UpdateButtons()
        {
            bool allowed                                = !_busy && Allowed();
            _okEnabled.Enabled     = _ngEnabled.Enabled = allowed;
            _okDays.Enabled        = allowed && _okEnabled.Checked;
            _ngDays.Enabled        = allowed && _ngEnabled.Checked;
            _save.Enabled          = allowed && Draft() != _saved;
            _previewButton.Enabled = allowed && Draft() == _saved;
            _protect.Enabled       = _unprotect.Enabled = allowed && _preview is not null && _grid.SelectedRows.Count > 0;
            _purge.Enabled         = allowed && _valid && _preview is { } p && p.OkRecords + p.NgRecords > 0 && Draft() == _saved;
            _close.Enabled         = !_busy;
        }

        private void PolicyChanged(object? sender, EventArgs e)
        {
            _valid        = false;
            _summary.Text = "政策已編輯，請先儲存，再重新預覽。";
            UpdateButtons();
        }

        private void SelectionChanged(object? sender, EventArgs e) => UpdateButtons();
        private void CloseClicked(object?     sender, EventArgs e) => Close();

        private void ProtectClicked(object?   sender, EventArgs e) => ChangeProtection(true);
        private void UnprotectClicked(object? sender, EventArgs e) => ChangeProtection(false);

        private void ChangeProtection(bool protect)
        {
            if(!Allowed() || _busy || _preview is null)
            {
                return;
            }

            foreach(DataGridViewRow row in _grid.SelectedRows)
            {
                var item = _preview.Items[row.Index];

                if(item.RequestId is Guid id && item.Status is InspectionStatus.OK or InspectionStatus.NG && item.ManifestHash.Length != 0)
                {
                    if(protect)
                    {
                        _protected.Add(id);
                    }
                    else
                    {
                        _protected.Remove(id);
                    }
                }
            }
            PolicyChanged(this, EventArgs.Empty);
            _grid.Invalidate();
        }

        private async void SaveClicked(object? sender, EventArgs e)
        {
            if(!Allowed() || _busy)
            {
                return;
            }
            var policy   = Draft();
            var expected = _saved;
            _busy = true;
            UpdateButtons();

            try
            {
                _audit?.Invoke("RetentionPolicySave", "Retention.xml", "Requested");

                if(!Allowed())
                {
                    throw new UnauthorizedAccessException("資料維護權限已失效。");
                }

                await Task.Run(() =>
                {
                    if(!Allowed())
                    {
                        throw new UnauthorizedAccessException("資料維護權限已失效。");
                    }
                    _store.Save(policy, expected);
                });
                _saved        = policy;
                _valid        = false;
                _summary.Text = "政策已儲存，尚未清除資料。請重新預覽。";
                _audit?.Invoke("RetentionPolicySave", "Retention.xml", "Success");
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                ShowError(ex.Message);
            }
            finally
            {
                FinishWork();
            }
        }

        private async void PreviewClicked(object? sender, EventArgs e)
        {
            if(!Allowed() || _busy || Draft() != _saved)
            {
                return;
            }
            _busy         = true;
            _valid        = false;
            _summary.Text = "正在核對資料、雜湊與保護狀態…";
            UpdateButtons();

            try
            {
                var policy = _saved;

                var preview = await Task.Run(() =>
                {
                    if(_store.Load() != policy)
                    {
                        throw new InvalidOperationException("保留政策已變更，請重新開啟設定。");
                    }
                    return _repository.PreviewRetention(policy, DateTimeOffset.UtcNow);
                });

                if(_revoked)
                {
                    return;
                }
                _preview       = preview;
                _grid.RowCount = preview.Items.Count;
                _grid.Invalidate();
                _valid        = true;
                _summary.Text = $"待清除 OK {preview.OkRecords:N0}、NG {preview.NgRecords:N0}，保留／異常項目 {preview.ProtectedCount:N0}\r\n" + $"資料大小約 {preview.Bytes / 1048576d:N2} MiB；可用磁碟 {DiskText(preview.FreeBytes)}；UTC {preview.AsOf:yyyy-MM-dd HH:mm:ss}。\r\n" + "MES 未確認或尚未入列結果不受人工解除保護影響；若需清除，請先完成 MES 復原及 ACK。";
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                _summary.Text = "無法完成安全預覽，沒有清除任何資料。";
                ShowError(ex.Message);
            }
            finally
            {
                FinishWork();
            }
        }

        /// <summary>執行已確認預覽並顯示逐筆清除中斷時的已提交計數。</summary>
        private async void PurgeClicked(object? sender, EventArgs e)
        {
            if(!Allowed() || _busy || !_valid || _preview is not { } preview || Draft() != _saved || preview.OkRecords + preview.NgRecords == 0)
            {
                return;
            }

            if(MessageBox.Show(this, $"確定永久清除預覽中的 OK {preview.OkRecords:N0} 筆與 NG {preview.NgRecords:N0} 筆？\r\n" + "包含該筆結果、原圖、疊圖及 CSV 投影；RequestId 去重證據將永久保存。\r\n" + "清除無法復原，建議先完成備份。只有本次預覽中符合條件的資料會被清除。", "確認永久清除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            if(!Allowed())
            {
                Revoke();
                return;
            }
            _busy         = true;
            _valid        = false;
            _summary.Text = "正在重新核對預覽並執行已確認的清除…";
            UpdateButtons();

            try
            {
                var report = await Task.Run(() => _store.ApplyConfirmed(_repository, preview, Allowed, confirmed: true, _audit ?? throw new InvalidOperationException("整筆清除必須啟用正式稽核。")));
                _preview       = null;
                _grid.RowCount = 0;
                _summary.Text  = report.Failure is null
                    ? $"已清除 OK {report.OkRecords:N0}、NG {report.NgRecords:N0} 筆；請重新預覽剩餘資料。"
                    : $"清除已中止；已提交 OK {report.OkRecords:N0}、NG {report.NgRecords:N0} 筆，{report.Bytes:N0} bytes。請先檢查儲存健康狀態並重新預覽。";

                if(report.Failure is not null)
                {
                    ShowError(report.Failure);
                }
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                _preview       = null;
                _grid.RowCount = 0;
                _summary.Text = "清除未完整完成；可能已有部分紀錄提交，請先檢查儲存健康狀態並重新預覽。";

                try
                {
                    _audit?.Invoke("RetentionPurge", $"RequestedOK={preview.OkRecords};RequestedNG={preview.NgRecords};DeletedOK=0;DeletedNG=0;Bytes=0;UTC={preview.AsOf:O}", "Failed before purge: " + ex.Message);
                }
                catch(Exception auditError) when(auditError is not OutOfMemoryException)
                {
                    AppLog.For("Alarm", "Retention", "AUDIT_FAULT").Error(auditError, "清除稽核失敗");
                }
                ShowError(ex.Message);
            }
            finally
            {
                FinishWork();
            }
        }

        private void FinishWork()
        {
            _busy = false;

            if(!Allowed())
            {
                Revoke();
            }
            else
            {
                UpdateButtons();
            }
        }

        private static string DiskText(long? bytes) => bytes.HasValue ? $"{bytes.Value / 1073741824d:N2} GiB" : "未知";

        private void ShowError(string message)
        {
            if(!_revoked)
            {
                MessageBox.Show(this, message, "資料保留", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void CellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(_preview is null || e.RowIndex < 0 || e.RowIndex >= _preview.Items.Count)
            {
                return;
            }
            var  item            = _preview.Items[e.RowIndex];
            bool protectedByUser = item.RequestId is Guid id && _protected.Contains(id);

            e.Value = e.ColumnIndex switch
                      {
                          0     => !_valid ? "待重查" : item.Eligible ? "清除" : "保留",
                          1     => item.Status?.ToString(),
                          2     => item.Timestamp?.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                          3     => item.Serial,
                          4     => item.Lot,
                          5     => protectedByUser ? "是" : "",
                          6     => item.Reason,
                          7     => item.Bytes,
                          8     => item.RequestId?.ToString("D"),
                          9     => item.RelativePath,
                          var _ => null,
                      };
        }
    }
}
