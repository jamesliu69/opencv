namespace VisionPro
{
    internal sealed partial class ArtifactRetentionDialog : Form
    {
        private readonly Action<string, string, string>             _audit;
        private readonly Func<bool>                                 _authorized;
        private readonly Func<bool>                                 _maintenanceReady;
        private readonly ResultRepository                           _repository;
        private readonly ArtifactRetentionPolicyStore               _store;
        private          bool                                       _busy, _loading;
        private          ResultRepository.ArtifactRetentionPreview? _preview;
        private volatile bool                                       _revoked;
        private          ArtifactRetentionPolicy                    _saved;

        internal ArtifactRetentionDialog(ResultRepository repository, ArtifactRetentionPolicyStore store, Func<bool> authorized, Func<bool> maintenanceReady, Action<string, string, string> audit)
        {
            _repository       = repository       ?? throw new ArgumentNullException(nameof(repository));
            _store            = store            ?? throw new ArgumentNullException(nameof(store));
            _authorized       = authorized       ?? throw new ArgumentNullException(nameof(authorized));
            _maintenanceReady = maintenanceReady ?? throw new ArgumentNullException(nameof(maintenanceReady));
            _audit            = audit            ?? throw new ArgumentNullException(nameof(audit));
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

        private ArtifactRetentionPolicy Draft() => new((int)_okDays.Value, (int)_ngDays.Value, (int)_inspectionDays.Value, (int)_measurementDays.Value);

        private void SetDraft(ArtifactRetentionPolicy policy)
        {
            _loading = true;

            try
            {
                _okDays.Value          = policy.OkSourceDays;
                _ngDays.Value          = policy.NgSourceDays;
                _inspectionDays.Value  = policy.InspectionCsvDays;
                _measurementDays.Value = policy.MeasurementCsvDays;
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
            bool enabled                              = !_busy && Allowed() && Ready();
            _okDays.Enabled        = _ngDays.Enabled  = _inspectionDays.Enabled = _measurementDays.Enabled = enabled;
            _suggested.Enabled     = _forever.Enabled = enabled;
            _save.Enabled          = enabled && Draft() != _saved;
            _previewButton.Enabled = enabled && Draft() == _saved;
            _archive.Enabled       = enabled && Draft() == _saved && _preview is { EligibleCount: > 0 };
            _close.Enabled         = !_busy;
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
            SetDraft(ArtifactRetentionPolicy.Suggested);
            PolicyChanged(sender, e);
        }

        private void ForeverClicked(object? sender, EventArgs e)
        {
            SetDraft(ArtifactRetentionPolicy.Default);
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
                InvalidatePreview("政策已儲存；尚未封存任何檔案。");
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
            _busy = true;
            InvalidatePreview("正在檢查正式 XML、Manifest、MES、CSV 與封存 SHA-256…");
            UpdateButtons();

            try
            {
                var preview = await Task.Run(() => _repository.PreviewArtifacts(_store, Allowed, Ready));

                if(!Allowed() || !Ready())
                {
                    return;
                }

                if(preview.Policy != _saved)
                {
                    throw new InvalidOperationException("保留政策已變更，請重新開啟。");
                }
                _preview       = preview;
                _grid.RowCount = preview.Items.Count;
                _grid.Invalidate();
                _summary.Text = $"UTC {preview.AsOf:yyyy-MM-dd}；可封存／釋放重複熱檔 {preview.EligibleCount:N0} 檔，" + $"原始資料約 {preview.HotBytes / 1048576d:N2} MiB（不等於實際節省空間）。";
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

        private async void ArchiveClicked(object? sender, EventArgs e)
        {
            if(_busy || !Allowed() || !Ready() || _preview is not { EligibleCount: > 0 } preview || Draft() != _saved)
            {
                return;
            }

            if(MessageBox.Show(this, $"確定封存已預覽的 {preview.EligibleCount:N0} 個檔案？\r\n" + "先發布驗證通過的無損 ZIP，再釋放重複熱檔；XML、原始 SHA-256、RequestId、MES 與歷史內容保留。\r\n" + "封存歷史日 CSV 後，該 UTC 日期不可追加或整筆清除；建議先備份。", "確認個別資料封存", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }
            _busy = true;
            InvalidatePreview("正在重新驗證已確認清單並封存…");
            UpdateButtons();

            try
            {
                var report = await Task.Run(() => _repository.ApplyArtifacts(_store, preview, Allowed, Ready, true, _audit));
                _summary.Text = $"已完成 {report.Archived.Count:N0} 個封存／熱檔釋放。請重新預覽。";

                if(!report.Completed)
                {
                    Error($"封存停止，已完成 {report.Archived.Count:N0} 檔。其餘資料保留；請重新預覽。\r\n{report.Failure}");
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
                          0 => item.Eligible ? "可封存" : "保留",
                          1 => item.RelativePath,
                          2 => item.Snapshot?.State switch
                               {
                                   RetainedArtifact.State.Hot                 => "熱檔",
                                   RetainedArtifact.State.Retained            => "已封存",
                                   RetainedArtifact.State.RetainedWithHotCopy => "已封存＋熱檔",
                                   var _                                      => "未驗證",
                               },
                          3     => item.Snapshot?.Bytes,
                          4     => item.Reason,
                          var _ => null,
                      };
        }
    }
}
