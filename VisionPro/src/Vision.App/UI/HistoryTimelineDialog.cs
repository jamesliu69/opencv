using System.Globalization;

namespace VisionPro
{
    internal sealed partial class HistoryTimelineDialog : Form
    {
        private readonly string[]                 _allowed;
        private readonly Func<string, bool>       _canRead;
        private readonly InspectionRecord         _record;
        private readonly HistoryTimelineService   _service;
        private          HistoryTimelineFilter?   _activeFilter;
        private          bool                     _closing;
        private          HistoryTimelinePage?     _page;
        private          bool                     _revoked;
        private          CancellationTokenSource? _search;

        internal HistoryTimelineDialog(string dataRoot, InspectionRecord record, Func<string, bool> canRead)
        {
            _service = new HistoryTimelineService(dataRoot);
            _record  = record  ?? throw new ArgumentNullException(nameof(record));
            _canRead = canRead ?? throw new ArgumentNullException(nameof(canRead));
            _allowed = HistoryTimelineService.Categories.Where(Allowed).ToArray();

            if(!_allowed.Contains("Inspection", StringComparer.Ordinal))
            {
                throw new UnauthorizedAccessException("沒有歷史工件檢視權限。");
            }
            InitializeComponent();
            _identity.Text = $"RequestId / RecordId：{record.RequestId:D}；配方 {record.RecipeId:D} v{record.RecipeVersion}；狀態 {record.Status}";
            _category.Items.Add("全部授權類別");
            _category.Items.AddRange(_allowed.Cast<object>().ToArray());
            _category.SelectedIndex = 0;
            _level.Items.AddRange("不限", "VRB", "DBG", "INF", "WRN", "ERR", "FTL");
            _level.SelectedIndex = 0;
            UpdateControls();
        }

        private bool Allowed(string category)
        {
            try
            {
                return _canRead(category);
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        private bool StillAuthorized() => !_revoked && _allowed.All(Allowed);

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _authorizationTimer.Start();
            _ = SearchAsync(false);
        }

        private void AuthorizationTick(object? sender, EventArgs e)
        {
            if(!StillAuthorized())
            {
                Revoke();
            }
        }

        private void Revoke()
        {
            _revoked = true;
            _authorizationTimer.Stop();
            _page            = null;
            _events.RowCount = 0;
            _details.Clear();
            _evidence.Clear();
            _search?.Cancel();
            _status.Text = "檢視權限已失效。";
            _closing     = true;
            UpdateControls();

            if(_search is null)
            {
                Close();
            }
        }

        private async void SearchClicked(object? sender, EventArgs e) => await SearchAsync(false);
        private async void NextClicked(object?   sender, EventArgs e) => await SearchAsync(true);
        private       void CancelClicked(object? sender, EventArgs e) => _search?.Cancel();
        private       void CloseClicked(object?  sender, EventArgs e) => Close();

        private void FilterChanged(object? sender, EventArgs e)
        {
            _activeFilter = null;
            UpdateControls();
        }

        private HistoryTimelineFilter CurrentFilter() => new(_category.SelectedIndex > 0 ? _category.SelectedItem as string : null, _module.Text.Trim(), _level.SelectedIndex > 0 ? _level.SelectedItem as string : null, _code.Text.Trim(), _keyword.Text.Trim());

        private async Task SearchAsync(bool next)
        {
            if(_search is not null || _closing)
            {
                return;
            }

            if(!StillAuthorized())
            {
                Revoke();
                return;
            }
            var filter = CurrentFilter();

            if(next && (_activeFilter != filter || _page?.NextCursor is null))
            {
                return;
            }
            var       cursor = next ? _page!.NextCursor : null;
            using var search = new CancellationTokenSource();
            _search = search;
            UpdateControls();
            _status.Text = "讀取保存的日誌與已關聯證據…";

            try
            {
                var page = await _service.QueryAsync(_record, filter, 200, cursor, search.Token, _allowed);

                if(search.IsCancellationRequested || _closing)
                {
                    return;
                }

                if(!StillAuthorized())
                {
                    Revoke();
                    return;
                }
                _page            = page;
                _activeFilter    = filter;
                _events.RowCount = page.Events.Count;
                _events.Invalidate();
                _details.Clear();
                _evidence.Text = string.Join("\r\n\r\n", page.Evidence.Select(x => $"{x.State} | {x.Source}\r\n{x.Detail}"));
                _status.Text   = $"本頁 {page.Events.Count:N0} 筆（UTC 升冪）；" + (page.NextCursor is null ? "沒有下一頁。" : "尚有後續事件。") + " 跨頁讀取可能受日誌輪替影響；證據缺失不代表事件未發生。";
            }
            catch(OperationCanceledException)
            {
                if(!_revoked)
                {
                    _status.Text = "已取消，未修改任何歷史資料。";
                }
            }
            catch(Exception ex)when(ex is not OutOfMemoryException)
            {
                if(!_revoked)
                {
                    _status.Text = "讀取失敗：" + ex.Message;
                }
            }
            finally
            {
                _search = null;

                if(!_closing && !StillAuthorized())
                {
                    Revoke();
                }
                else
                {
                    UpdateControls();

                    if(_closing)
                    {
                        Close();
                    }
                }
            }
        }

        private void UpdateControls()
        {
            bool idle                          = _search is null && !_revoked && !_closing;
            _category.Enabled = _level.Enabled = _module.Enabled = _code.Enabled = _keyword.Enabled = _searchButton.Enabled = idle;
            _next.Enabled     = idle                && _activeFilter is not null && _page?.NextCursor is not null;
            _cancel.Enabled   = _search is not null && !_revoked;
        }

        private void EventValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(_page is null || e.RowIndex < 0 || e.RowIndex >= _page.Events.Count)
            {
                return;
            }
            var x = _page.Events[e.RowIndex];

            e.Value = e.ColumnIndex switch
                      {
                          0     => x.Timestamp.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.fffffff 'UTC'", CultureInfo.InvariantCulture),
                          1     => x.Category,
                          2     => x.Module,
                          3     => x.Level ?? "—",
                          4     => x.Code,
                          5     => x.Source,
                          6     => x.Detail.Split('\n', 2)[0],
                          var _ => null,
                      };
        }

        private void EventSelected(object? sender, EventArgs e)
        {
            int index = _events.CurrentCell?.RowIndex ?? -1;

            if(_page is null || index < 0 || index >= _page.Events.Count)
            {
                _details.Clear();
                return;
            }
            var x = _page.Events[index];
            _details.Text = $"{x.Timestamp:O} | {x.Category}/{x.Module}/{x.Code}\r\n{x.Source} / #{x.Ordinal}\r\n{x.Detail}";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(_search is not null)
            {
                _closing = true;
                _search.Cancel();
                e.Cancel = true;
            }
            base.OnFormClosing(e);
        }
    }
}
