namespace VisionPro.UI
{
    internal sealed partial class LogViewer : Form
    {
        private readonly Func<string, bool>       _canRead;
        private readonly string                   _dataRoot;
        private          CancellationTokenSource? _search;

        /// <summary>建立記錄檢視器；只列出呼叫端授權讀取的類別，預設查詢區間為今日，並啟動授權定時檢查。</summary>
        internal LogViewer(string dataRoot, Func<string, bool> canRead)
        {
            _dataRoot = dataRoot;
            _canRead  = canRead;
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);

            foreach(string category in LogQuery.Categories.Where(canRead))
                _category.Items.Add(category);

            if(_category.Items.Count > 0)
            {
                _category.SelectedIndex = 0;
            }
            _from.Value = DateTime.Today;
            _to.Value   = DateTime.Today;
            _authorizationTimer.Start();
        }

        private async void Search_Click(object? sender, EventArgs e)
        {
            if(_search is not null || _category.SelectedItem is not string category)
            {
                return;
            }

            if(!_canRead(category))
            {
                Close();
                return;
            }
            using var search = new CancellationTokenSource();
            _search               = search;
            _searchButton.Enabled = false;
            _cancelButton.Enabled = true;
            _category.Enabled     = false;
            _results.Rows.Clear();
            _details.Clear();
            _status.Text = "搜尋中…";

            try
            {
                DateTimeOffset from    = new(_from.Value.Date);
                DateTimeOffset to      = new(_to.Value.Date.AddDays(1));
                string         keyword = _keyword.Text;
                var            entries = await Task.Run(() => LogQuery.Search(_dataRoot, category, keyword, from, to, 500, search.Token), search.Token);

                if(IsDisposed || search.IsCancellationRequested)
                {
                    return;
                }

                if(!_canRead(category))
                {
                    Close();
                    return;
                }

                foreach(var entry in entries)
                {
                    int index = _results.Rows.Add(entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff"), entry.Level, entry.Text.Split('\n', 2)[0].TrimEnd('\r'));
                    _results.Rows[index].Tag = entry;
                }
                _status.Text = $"顯示最近 {entries.Count:N0} 筆相符記錄（上限 500 筆）";
            }
            catch(OperationCanceledException)
            {
                if(!IsDisposed)
                {
                    _status.Text = "已取消";
                }
            }
            catch(Exception ex)
            {
                if(!IsDisposed)
                {
                    _status.Text = "搜尋失敗：" + ex.Message;
                }
            }
            finally
            {
                _search = null;

                if(!IsDisposed)
                {
                    _searchButton.Enabled = true;
                    _cancelButton.Enabled = false;
                    _category.Enabled     = true;
                }
            }
        }

        private void Cancel_Click(object? sender, EventArgs e) => _search?.Cancel();

        private void Results_SelectionChanged(object? sender, EventArgs e) => _details.Text = (_results.CurrentRow?.Tag as LogQuery.Entry)?.Text ?? "";

        private void Authorization_Tick(object? sender, EventArgs e)
        {
            if(_category.SelectedItem is string category && !_canRead(category))
            {
                _results.Rows.Clear();
                _details.Clear();
                Close();
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _authorizationTimer.Stop();
            _search?.Cancel();
            base.OnFormClosed(e);
        }
    }
}
