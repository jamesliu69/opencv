using System.Globalization;

namespace VisionPro
{
    internal sealed partial class MesDialog : Form
    {
        private readonly MesAdapter                     _adapter;
        private readonly Action<string, string, string> _audit;
        private readonly Func<bool>                     _authorized;
        private readonly MesProductionOutbox            _production;
        private readonly ResultRepository               _results;
        private readonly MesSettingsStore               _store;
        private          CancellationTokenSource?       _operation;
        private          bool                           _revoked, _closing, _closeAllowed;
        private          Task?                          _work;

        internal MesDialog(string dataRoot, ResultRepository results, Func<bool> authorized, Action<string, string, string> audit)
        {
            _results    = results    ?? throw new ArgumentNullException(nameof(results));
            _authorized = authorized ?? throw new ArgumentNullException(nameof(authorized));
            _audit      = audit      ?? throw new ArgumentNullException(nameof(audit));
            _store      = new MesSettingsStore(dataRoot);
            _adapter    = new MesAdapter(dataRoot, results);
            _production = new MesProductionOutbox(dataRoot, results);
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);

            try
            {
                if(_store.Load() is { } settings)
                {
                    _station.Text        = settings.StationId;
                    _endpoint.Text       = settings.Endpoint;
                    _timeout.Value       = settings.TimeoutMilliseconds;
                    _attempts.Value      = settings.MaxAttempts;
                    _retryDelay.Value    = settings.RetryDelayMilliseconds;
                    _autoEnqueue.Checked = settings.AutoEnqueueEnabled;
                    ShowActivation(settings);
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                SetStatus("MES 設定讀取失敗：" + error.Message);
            }

            _recent.SelectedIndexChanged += (_, _) =>
            {
                if(_recent.SelectedItem is ResultChoice item)
                {
                    _request.Text = item.Id.ToString("D");
                }
            };

            _queueGrid.SelectionChanged += (_, _) =>
            {
                if(_queueGrid.CurrentRow?.Tag is MesDelivery item)
                {
                    _request.Text = item.RequestId.ToString("D");
                }
            };
            _save.Click        += (_, _) => Begin(SaveAsync);
            _loadRecent.Click  += (_, _) => Begin(LoadRecentAsync);
            _enqueue.Click     += (_, _) => Begin(EnqueueAsync);
            _refresh.Click     += (_, _) => Begin(RefreshAsync);
            _recover.Click     += (_, _) => Begin(RecoverAsync);
            _send.Click        += (_, _) => Begin(SendAsync);
            _sendPending.Click += (_, _) => Begin(SendPendingAsync);
            _cancel.Click      += (_, _) => _operation?.Cancel();
            _close.Click       += (_, _) => Close();

            _authorizationTimer.Tick += (_, _) =>
            {
                if(!CheckAuthorization())
                {
                    Revoke();
                }
            };
            _authorizationTimer.Start();
            Shown += (_, _) => Begin(RefreshAsync);
            UpdateControls();
        }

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
            throw new UnauthorizedAccessException("MES 通訊授權已失效。");
        }

        private void Revoke()
        {
            if(_revoked)
            {
                return;
            }
            _revoked = true;
            _operation?.Cancel();
            _authorizationTimer.Stop();
            SetStatus("授權失效；未確認結果保留在 outbox。");
            UpdateControls();
        }

        private Task AuthorizeAttemptAsync(CancellationToken token) => InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            RequireAuthorization();
        }, CancellationToken.None);

        private MesSettings ReadSettings()
        {
            var settings = new MesSettings(_station.Text.Trim(), _endpoint.Text.Trim(), (int)_timeout.Value, (int)_attempts.Value, (int)_retryDelay.Value) { AutoEnqueueEnabled = _autoEnqueue.Checked };
            settings.Validate();
            return settings;
        }

        private MesSettings SavedSettings()
        {
            var settings = ReadSettings();
            var saved    = _store.Load();

            if(saved is null || saved with { AutoEnqueueFromUtc = null } != settings)
            {
                throw new InvalidOperationException("請先儲存目前的 MES 設定。");
            }
            return saved;
        }

        private Guid RequestId()
        {
            if(!Guid.TryParse(_request.Text, out Guid id) || id == Guid.Empty)
            {
                throw new ArgumentException("請選擇已提交結果或輸入有效 Request ID。");
            }
            return id;
        }

        private async Task SaveAsync(CancellationToken token)
        {
            var settings = ReadSettings();
            RequireAuthorization();
            _audit("MES.Settings", settings.StationId, "requested");
            var saved = await Task.Run(() => _production.SaveSettings(settings, token), token);
            ShowActivation(saved);
            AuditResult("MES.Settings", settings.StationId, "success");
            SetStatus(saved.AutoEnqueueEnabled ? "自動入列已啟用：僅保存啟用後的檢測結果；不會自動連線或傳送。" : "自動入列已關閉；既有待確認結果及歷史啟用區間均保留。");
        }

        private void ShowActivation(MesSettings settings) => _autoStart.Text = settings.AutoEnqueueFromUtc is { } start ? start.ToString("O", CultureInfo.InvariantCulture) : "目前停用";

        private async Task RecoverAsync(CancellationToken token)
        {
            var settings = SavedSettings();
            RequireAuthorization();
            _audit("MES.Recover", settings.StationId, "requested");
            int count = await Task.Run(() => _production.Recover(token), token);
            AuditResult("MES.Recover", settings.StationId, $"queued={count}");
            await RefreshAsync(token);
            SetStatus($"已補入列 {count} 筆歷史啟用區間的已提交結果；未執行網路傳送。");
        }

        private async Task LoadRecentAsync(CancellationToken token)
        {
            var records = await Task.Run(() => _results.Query(new ResultRepository.Filter(), token: token), token);
            token.ThrowIfCancellationRequested();
            _recent.Items.Clear();
            _recent.Items.AddRange(records.Select(r => new ResultChoice(r.RequestId, r.Serial, r.Status)).ToArray());

            if(_recent.Items.Count > 0)
            {
                _recent.SelectedIndex = 0;
            }
            SetStatus($"已載入最近 {records.Count} 筆已提交結果。");
        }

        private async Task EnqueueAsync(CancellationToken token)
        {
            MesSettings settings = SavedSettings();
            Guid        id       = RequestId();
            RequireAuthorization();
            _audit("MES.Enqueue", id.ToString("D"), "requested");
            MesDelivery item = await Task.Run(() => _adapter.EnqueueCommitted(id, settings, token), token);
            AuditResult("MES.Enqueue", id.ToString("D"), item.Acknowledged ? "already-acknowledged" : "queued");
            await RefreshAsync(token);
            _request.Text = id.ToString("D");
            SetStatus(item.Acknowledged ? "此工件已收到 ACK。" : "結果已持久化入列，尚未傳送。");
        }

        private async Task SendAsync(CancellationToken token)
        {
            MesSettings settings = SavedSettings();
            Guid        id       = RequestId();
            RequireAuthorization();
            _audit("MES.Send", id.ToString("D"), "requested");
            MesDelivery item = await Task.Run(() => _adapter.DispatchAsync(id, settings, token, AuthorizeAttemptAsync), token);
            AuditResult("MES.Send", id.ToString("D"), item.Acknowledged ? "acknowledged" : "pending");
            await RefreshAsync(token);
            _request.Text = id.ToString("D");
            SetStatus(item.Acknowledged ? "收到匹配 MES ACK，確認已保存。" : "尚未確認，結果保留：" + item.LastError);
        }

        private async Task SendPendingAsync(CancellationToken token)
        {
            MesSettings settings = SavedSettings();
            RequireAuthorization();
            _audit("MES.SendPending", settings.StationId, "requested");
            IReadOnlyList<MesDelivery> items        = await Task.Run(() => _adapter.DispatchPendingAsync(settings, 20, token, AuthorizeAttemptAsync), token);
            int                        acknowledged = items.Count(x => x.Acknowledged);
            AuditResult("MES.SendPending", settings.StationId, $"acknowledged={acknowledged};pending={items.Count - acknowledged}");
            await RefreshAsync(token);
            SetStatus($"本次處理 {items.Count} 筆：確認 {acknowledged}、仍待確認 {items.Count - acknowledged}。");
        }

        private async Task RefreshAsync(CancellationToken token)
        {
            bool                       pendingOnly = _pendingOnly.Checked;
            IReadOnlyList<MesDelivery> items       = await Task.Run(() => _adapter.List(200, pendingOnly, token), token);
            token.ThrowIfCancellationRequested();
            string selected = _request.Text;
            _queueGrid.Rows.Clear();

            foreach(MesDelivery item in items)
            {
                int index = _queueGrid.Rows.Add(item.RequestId.ToString("D"), item.StationId, item.Acknowledged ? "ACK" : "Pending", item.Attempts, item.QueuedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), item.AckUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "", item.LastError, item.Endpoint);
                _queueGrid.Rows[index].Tag = item;
            }
            _request.Text = selected;
            SetStatus($"已載入 {items.Count} 筆 outbox 紀錄（最多 200 筆）。");
        }

        private void AuditResult(string action, string target, string outcome)
        {
            try
            {
                _audit(action, target, outcome);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                AppLog.For("Audit", "MES", "AUDIT_FAILED").Error(error, "MES audit write failed");
                Revoke();
            }
        }

        private void Begin(Func<CancellationToken, Task> action)
        {
            if(_operation is not null || _closing)
            {
                return;
            }

            if(!CheckAuthorization())
            {
                Revoke();
                return;
            }
            CancellationTokenSource cancellation = new();
            _operation = cancellation;
            UpdateControls();
            _work = RunAsync(action, cancellation);
        }

        private async Task RunAsync(Func<CancellationToken, Task> action, CancellationTokenSource cancellation)
        {
            await Task.Yield();

            try
            {
                RequireAuthorization();
                await action(cancellation.Token);
            }
            catch(OperationCanceledException)
            {
                SetStatus("操作已取消；尚未確認的結果保留。");
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                SetStatus("MES 操作失敗：" + error.Message);
            }
            finally
            {
                _operation = null;
                cancellation.Dispose();
                UpdateControls();
            }
        }

        private void SetStatus(string message) => _status.Text = message;

        private void UpdateControls()
        {
            bool allowed                           = !_closing && !_revoked && _operation is null;
            _station.Enabled = _endpoint.Enabled   = _timeout.Enabled     = _attempts.Enabled  = _retryDelay.Enabled = _autoEnqueue.Enabled = allowed;
            _recent.Enabled  = _request.Enabled    = _pendingOnly.Enabled = _queueGrid.Enabled = allowed;
            _save.Enabled    = _loadRecent.Enabled = _enqueue.Enabled     = _refresh.Enabled   = _recover.Enabled = _send.Enabled = _sendPending.Enabled = allowed;
            _cancel.Enabled  = !_closing && _operation is not null;
            _close.Enabled   = !_closing;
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
            _ = CloseAfterDrainAsync();
        }

        private async Task CloseAfterDrainAsync()
        {
            await Task.Yield();

            try
            {
                if(_work is not null)
                {
                    await _work;
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                SetStatus(error.Message);
            }
            _closeAllowed = true;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                _authorizationTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed record ResultChoice(Guid Id, string Serial, InspectionStatus Status)
        {
            public override string ToString() => $"{Serial} / {Status} / {Id:D}";
        }
    }
}
