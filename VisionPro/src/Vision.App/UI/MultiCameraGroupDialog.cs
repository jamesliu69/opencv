namespace VisionPro
{
    internal sealed partial class MultiCameraGroupDialog : Form
    {
        private readonly string                   _actor;
        private readonly Func<bool>               _canInspect, _canView, _canRecover;
        private readonly List<GroupCameraInput>   _inputs = [];
        private readonly RecipeRepository         _recipes;
        private readonly MultiCameraGroupService  _service;
        private          bool                     _closing;
        private          CancellationTokenSource? _job;
        private          CameraGroupResult?       _loaded;

        internal MultiCameraGroupDialog(string dataRoot, RecipeRepository recipes, string actor, Func<bool> canInspect, Func<bool> canView, Func<bool>? canRecover = null)
        {
            _service    = new MultiCameraGroupService(dataRoot);
            _recipes    = recipes ?? throw new ArgumentNullException(nameof(recipes));
            _actor      = actor;
            _canInspect = canInspect ?? throw new ArgumentNullException(nameof(canInspect));
            _canView    = canView    ?? throw new ArgumentNullException(nameof(canView));
            _canRecover = canRecover ?? (() => false);

            if(!Allowed(_canView))
            {
                throw new UnauthorizedAccessException("沒有群組歷史檢視權限。");
            }
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);

            foreach(var recipe in _recipes.ListPublished())
                _recipe.Items.Add(new RecipeChoice(recipe));

            if(_recipe.Items.Count > 0)
            {
                _recipe.SelectedIndex = 0;
            }
            UpdateControls();
        }

        private static bool Allowed(Func<bool> check)
        {
            try
            {
                return check();
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                return false;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _permissionTimer.Start();

            if(Allowed(_canView))
            {
                _ = RefreshHistory();
            }
        }

        private void PermissionTick(object? sender, EventArgs e)
        {
            if(!Allowed(_canView))
            {
                ClearLoaded();
                _history.Items.Clear();
                _inputs.Clear();
                _inputGrid.Rows.Clear();
                _closing = true;
                _job?.Cancel();

                if(_job is null)
                {
                    Close();
                }
            }
            else if(_job is not null && !Allowed(_canInspect) && _tabs.SelectedTab == _runTab)
            {
                _job.Cancel();
            }
            UpdateControls();
        }

        private void UpdateControls()
        {
            bool idle                             = _job is null && !_closing;
            bool inspect                          = idle         && Allowed(_canView) && Allowed(_canInspect);
            bool view                             = idle         && Allowed(_canView);
            _camera.Enabled     = _recipe.Enabled = _source.Enabled  = _browse.Enabled = _add.Enabled = inspect;
            _serial.Enabled     = _lot.Enabled    = _timeout.Enabled = inspect;
            _remove.Enabled     = inspect && _inputGrid.CurrentRow is not null;
            _run.Enabled        = inspect && _inputs.Count is >= 2 and <= 8;
            _stop.Enabled       = _job is not null;
            _refresh.Enabled    = _history.Enabled = view;
            _load.Enabled       = view && _history.SelectedItem is HistoryChoice { Item.State: GroupHistoryState.Committed };
            _quarantine.Enabled = view && Allowed(_canRecover) && _history.SelectedItem is HistoryChoice { Item.State: GroupHistoryState.Pending };
            _original.Enabled   = _overlay.Enabled = view && _loaded is not null && _cameraResults.CurrentRow is not null;
            _tabs.Enabled       = idle || !_closing;
        }

        private void BrowseClicked(object? sender, EventArgs e)
        {
            if(!Allowed(_canInspect))
            {
                return;
            }
            using var picker = new OpenFileDialog { Filter = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm;*.tif;*.tiff;*.pnm|所有檔案|*.*", CheckFileExists = true, Multiselect = false };

            if(picker.ShowDialog(this) == DialogResult.OK)
            {
                _source.Text = picker.FileName;
            }
        }

        private void AddClicked(object? sender, EventArgs e)
        {
            try
            {
                if(!Allowed(_canInspect))
                {
                    throw new UnauthorizedAccessException("沒有群組檢測權限。");
                }

                if(_inputs.Count >= 8 || _recipe.SelectedItem is not RecipeChoice choice || string.IsNullOrWhiteSpace(_camera.Text) || !File.Exists(_source.Text))
                {
                    throw new InvalidOperationException("請輸入相機識別、已發布配方及獨立影像檔案（最多 8 台）。");
                }
                string id = _camera.Text.Trim(), source = Path.GetFullPath(_source.Text);

                if(_inputs.Any(x => string.Equals(x.CameraId, id, StringComparison.OrdinalIgnoreCase) || string.Equals(x.FilePath, source, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException("相機識別與來源檔案不可重複。");
                }
                var recipe = _recipes.LoadPublished(choice.Recipe.Id, choice.Recipe.Version);
                AcquisitionRules.CheckCamera(recipe.Recipe.Acquisition, id);
                _inputs.Add(new GroupCameraInput(id, recipe, source));
                _inputGrid.Rows.Add(id, choice.ToString(), source);
                _camera.Clear();
                _source.Clear();
                _status.Text = $"已設定 {_inputs.Count} 台離線相機。";
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                _status.Text = error.Message;
            }
            UpdateControls();
        }

        private void RemoveClicked(object? sender, EventArgs e)
        {
            if(!Allowed(_canInspect) || _inputGrid.CurrentRow is not { } row)
            {
                return;
            }
            _inputs.RemoveAt(row.Index);
            _inputGrid.Rows.RemoveAt(row.Index);
            UpdateControls();
        }

        private async void RunClicked(object? sender, EventArgs e)
        {
            if(!Allowed(_canInspect))
            {
                return;
            }
            GroupCameraInput[] input   = _inputs.ToArray();
            string             serial  = _serial.Text.Trim(), lot = _lot.Text.Trim();
            TimeSpan           timeout = TimeSpan.FromSeconds((double)_timeout.Value);
            Guid               groupId = Guid.NewGuid();

            await RunJob(async token =>
            {
                _status.Text = $"執行離線群組 {groupId:N}；每台相機使用獨立影像與配方。";
                CameraGroupResult result = await _service.InspectAsync(groupId, serial, lot, _actor, input, timeout, () => Allowed(_canView) && Allowed(_canInspect), token);

                if(!Allowed(_canView))
                {
                    return;
                }
                _status.Text = $"群組 {result.GroupId:N} 已提交：{result.Status}；相機數 {result.Cameras.Count}。";
                await PopulateHistory(token);

                if(token.IsCancellationRequested)
                {
                    return;
                }

                for(int i = 0; i < _history.Items.Count; i++)
                {
                    if(_history.Items[i] is HistoryChoice entry && entry.Item.GroupId == result.GroupId)
                    {
                        _history.SelectedIndex = i;
                        break;
                    }
                }
                ShowResult(result);
                _tabs.SelectedTab = _historyTab;
            });
        }

        private async Task RunJob(Func<CancellationToken, Task> action)
        {
            if(_job is not null || _closing || !Allowed(_canView))
            {
                return;
            }
            using CancellationTokenSource token = new();
            _job = token;
            UpdateControls();

            try
            {
                await action(token.Token);
            }
            catch(OperationCanceledException)
            {
                _status.Text = "已停止；未提交的群組保留待隔離證據。";
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                _status.Text = "群組作業未完成：" + error.Message;
            }
            finally
            {
                _job = null;

                if(_closing || !Allowed(_canView))
                {
                    Close();
                }
                else
                {
                    UpdateControls();
                }
            }
        }

        private async Task PopulateHistory(CancellationToken token)
        {
            IReadOnlyList<GroupHistoryItem> items = await Task.Run(() => _service.History(), token);

            if(token.IsCancellationRequested || !Allowed(_canView))
            {
                return;
            }
            ClearLoaded();
            _history.Items.Clear();

            foreach(GroupHistoryItem item in items)
            {
                _history.Items.Add(new HistoryChoice(item));
            }

            if(_history.Items.Count > 0)
            {
                _history.SelectedIndex = 0;
            }
        }

        private Task RefreshHistory() => RunJob(async token =>
        {
            await PopulateHistory(token);

            if(!token.IsCancellationRequested)
            {
                _status.Text = $"歷史清單 {_history.Items.Count} 筆；點選已提交群組驗證 SHA。";
            }
        });

        private async void RefreshClicked(object? sender, EventArgs e) => await RefreshHistory();

        private void SelectionChanged(object? sender, EventArgs e)
        {
            ClearLoaded();
            UpdateControls();
        }

        private void CameraSelectionChanged(object? sender, EventArgs e)
        {
            ClearPicture();

            if(_loaded is { } group && _cameraResults.CurrentRow is { } row && row.Index < group.Cameras.Count)
            {
                InspectionRecord r = group.Cameras[row.Index];
                _details.Text = $"RequestId: {r.RequestId:N}\r\nTriggerId: {r.TriggerId:N}\r\nFrameId: {r.Frame?.FrameId:N}\r\n" + $"Recipe: {r.RecipeId:N} v{r.RecipeVersion}\r\nRecipe SHA: {r.RecipeHash}\r\n" + $"Source SHA: {r.SourceHash}\r\nSource: {r.Source}\r\n" + $"Frame: {r.Frame?.Width}×{r.Frame?.Height} {r.Frame?.PixelFormat} stride={r.Frame?.Stride} {r.Frame?.Timestamp:O}\r\n" + r.Detail + "\r\n" + string.Join("\r\n", r.Tools.Select(t => $"{t.Name}: {t.Status} | {t.Detail}"));
            }
            else
            {
                _details.Clear();
            }
            UpdateControls();
        }

        private void InputSelectionChanged(object? sender, EventArgs e) => UpdateControls();

        private async void LoadClicked(object? sender, EventArgs e)
        {
            if(_history.SelectedItem is not HistoryChoice { Item.State: GroupHistoryState.Committed } selection)
            {
                return;
            }
            ClearLoaded();

            await RunJob(async token =>
            {
                CameraGroupResult group = await Task.Run(() => _service.Read(selection.Item.GroupId), token);

                if(token.IsCancellationRequested || !Allowed(_canView))
                {
                    return;
                }
                ShowResult(group);
                _status.Text = "已驗證群組 manifest、配方、相機結果及影像 SHA。";
            });
        }

        private void ShowResult(CameraGroupResult group)
        {
            ClearLoaded();
            _loaded     = group;
            _group.Text = $"群組 {group.GroupId:N} | {group.Serial} / {group.Lot} | {group.Status} | {group.Cameras.Count} 台 | {group.FinishedUtc:O}";

            foreach(InspectionRecord r in group.Cameras)
            {
                _cameraResults.Rows.Add(r.CameraId ?? "", r.Status, r.RecipeVersion, r.RequestId.ToString("N"), r.Frame?.FrameId.ToString("N") ?? "未取像");
            }

            if(_cameraResults.Rows.Count > 0)
            {
                _cameraResults.CurrentCell = _cameraResults.Rows[0].Cells[0];
            }
            CameraSelectionChanged(this, EventArgs.Empty);
        }

        private async void OriginalClicked(object? sender, EventArgs e) => await ReadImage(false);
        private async void OverlayClicked(object?  sender, EventArgs e) => await ReadImage(true);

        private Task ReadImage(bool overlay)
        {
            if(_loaded is not { } group || _cameraResults.CurrentRow is not { } row)
            {
                return Task.CompletedTask;
            }
            Guid request = group.Cameras[row.Index].RequestId;
            ClearPicture();

            return RunJob(async token =>
            {
                Bitmap? bitmap = await Task.Run(() =>
                {
                    byte[]? bytes = _service.ReadImage(group.GroupId, request, overlay);

                    if(bytes is null)
                    {
                        return null;
                    }
                    using VisionImage image = NativeInspector.Open(bytes);
                    return NativeInspector.Preview(image);
                }, token);

                if(token.IsCancellationRequested || !Allowed(_canView) || _loaded?.GroupId != group.GroupId || _cameraResults.CurrentRow?.Index != row.Index)
                {
                    bitmap?.Dispose();
                    return;
                }
                _picture.Image = bitmap;
                _status.Text   = bitmap is null ? "此相機未保存該影像。" : $"相機 {group.Cameras[row.Index].CameraId}：{(overlay ? "疊圖" : "原圖")}。";
            });
        }

        private async void QuarantineClicked(object? sender, EventArgs e)
        {
            if(!Allowed(_canRecover) || _history.SelectedItem is not HistoryChoice { Item.State: GroupHistoryState.Pending } selection)
            {
                return;
            }

            if(MessageBox.Show(this, "隔離未完成群組並保留所有暫存證據？此群組不會產生正式判定，GroupId 不可重用。", "確認隔離", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }

            await RunJob(async token =>
            {
                await Task.Run(() => _service.Quarantine(selection.Item.GroupId, _actor, () => Allowed(_canView) && Allowed(_canRecover), true), token);
                await PopulateHistory(token);
                _status.Text = "已隔離未完成群組；證據保留。";
            });
        }

        private void StopClicked(object?  sender, EventArgs e) => _job?.Cancel();
        private void CloseClicked(object? sender, EventArgs e) => Close();

        private void ClearPicture()
        {
            Image? previous = _picture.Image;
            _picture.Image = null;
            previous?.Dispose();
        }

        private void ClearLoaded()
        {
            _loaded     = null;
            _group.Text = "";
            _cameraResults.Rows.Clear();
            _details.Clear();
            ClearPicture();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(_job is not null)
            {
                _closing = true;
                _job.Cancel();
                e.Cancel = true;
            }
            else
            {
                _permissionTimer.Stop();
                ClearPicture();
            }
            base.OnFormClosing(e);
        }

        private sealed record RecipeChoice(RecipeSummary Recipe)
        {
            public override string ToString() => $"{Recipe.Product} / {Recipe.PartNumber} / v{Recipe.Version} / {Recipe.Id:N}";
        }

        private sealed record HistoryChoice(GroupHistoryItem Item)
        {
            public override string ToString() => $"{Item.ModifiedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} | {Item.State} | {Item.GroupId:N}";
        }
    }
}
