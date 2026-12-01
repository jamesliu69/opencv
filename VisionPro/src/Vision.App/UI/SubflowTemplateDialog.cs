namespace VisionPro
{
    internal sealed partial class SubflowTemplateDialog : Form
    {
        private readonly string                 _actor;
        private readonly Func<bool>             _authorized;
        private readonly byte[]?                _golden;
        private readonly Recipe                 _recipe;
        private readonly SubflowTemplateService _service;
        private          bool                   _busy;

        internal SubflowTemplateDialog(string dataRoot, Recipe recipe, byte[]? golden, string actor, Func<bool> authorized)
        {
            _service    = new SubflowTemplateService(dataRoot);
            _recipe     = Value = recipe ?? throw new ArgumentNullException(nameof(recipe));
            _golden     = golden is null ? null : (byte[])golden.Clone();
            _actor      = actor;
            _authorized = authorized ?? throw new ArgumentNullException(nameof(authorized));
            RequireAuthorized();
            InitializeComponent();

            foreach(var tool in recipe.Tools)
                _tools.Items.Add(new ToolChoice(tool));
            _name.Text   = recipe.Product.Length <= 100 ? recipe.Product : recipe.Product[..100];
            _notice.Text = recipe.FlowParallelism.HasValue ? "勾選封閉 DAG：必須包含所選工具的所有依賴及來源。插入後為獨立工具，不保留外部模板引用。" : "目前為線性流程。請先轉換為明確 DAG；空白配方可直接插入模板。";
            UpdateControls();
        }

        internal Recipe Value { get; private set; }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _authorizationTimer.Start();
            await WorkAsync(async () => FillTemplates(await Task.Run(_service.List), null));
        }

        private void RequireAuthorized()
        {
            if(!_authorized())
            {
                throw new UnauthorizedAccessException("子流程模板操作權限已失效。");
            }
        }

        private void AuthorizationTick(object? sender, EventArgs e)
        {
            if(_busy)
            {
                return;
            }

            try
            {
                RequireAuthorized();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                _status.Text = ex.Message;
                Close();
            }
        }

        private void SelectAllClicked(object? sender, EventArgs e)
        {
            for(int i = 0; i < _tools.Items.Count; i++)
                _tools.SetItemChecked(i, true);
        }

        private void ClearClicked(object? sender, EventArgs e)
        {
            for(int i = 0; i < _tools.Items.Count; i++)
                _tools.SetItemChecked(i, false);
        }

        private async void SaveClicked(object? sender, EventArgs e)
        {
            if(_busy || _recipe.FlowParallelism is null)
            {
                return;
            }
            var    ids  = _tools.CheckedItems.Cast<ToolChoice>().Select(c => c.Tool.Id).ToArray();
            string name = _name.Text.Trim();

            await WorkAsync(async () =>
            {
                RequireAuthorized();
                var saved = await Task.Run(() => _service.Save(_recipe, _golden, ids, name, _actor, _authorized));
                RequireAuthorized();
                FillTemplates(await Task.Run(_service.List), saved.Id);
                _status.Text = $"已保存不可變模板：{saved.Name}；SHA-256 {saved.Sha256}";
            });
        }

        private async void InsertClicked(object? sender, EventArgs e)
        {
            if(_busy || _templates.SelectedItem is not SubflowTemplate selected)
            {
                return;
            }

            await WorkAsync(async () =>
            {
                var expanded = await Task.Run(() => _service.Insert(_recipe, _golden, selected.Id, selected.Sha256));
                RequireAuthorized();
                Value        = expanded;
                DialogResult = DialogResult.OK;
            });
        }

        private async void RefreshClicked(object? sender, EventArgs e)
        {
            Guid? selected = (_templates.SelectedItem as SubflowTemplate)?.Id;
            await WorkAsync(async () => FillTemplates(await Task.Run(_service.List), selected));
        }

        private async Task WorkAsync(Func<Task> action)
        {
            if(_busy)
            {
                return;
            }
            _busy = true;
            UpdateControls();
            _status.Text = "正在驗證工具與資源…";

            try
            {
                RequireAuthorized();
                await action();
            }
            catch(Exception ex)when(ex is not OutOfMemoryException)
            {
                _status.Text = ex.Message;
            }
            finally
            {
                _busy = false;
                UpdateControls();
            }
        }

        private void FillTemplates(IReadOnlyList<SubflowTemplate> templates, Guid? selected)
        {
            RequireAuthorized();
            _templates.Items.Clear();

            foreach(var template in templates)
            {
                int index = _templates.Items.Add(template);

                if(template.Id == selected)
                {
                    _templates.SelectedIndex = index;
                }
            }

            if(_templates.SelectedIndex < 0 && _templates.Items.Count > 0)
            {
                _templates.SelectedIndex = 0;
            }
            _status.Text = $"已驗證 {templates.Count} 份模板。";
            TemplateChanged(this, EventArgs.Empty);
        }

        private void TemplateChanged(object? sender, EventArgs e)
        {
            if(_templates.SelectedItem is not SubflowTemplate t)
            {
                _details.Clear();
                UpdateControls();
                return;
            }
            _details.Text = $"{t.Name} / {t.Id:N}\r\n建立者 {t.Actor}；{t.CreatedUtc:O}\r\nSHA-256 {t.Sha256}\r\n" + $"環境條件 SHA-256 {t.ContextSha256}\r\n基準圖 SHA-256 {t.GoldenSha256 ?? "不依賴"}\r\n" + $"來源平行數 {t.Definition.FlowParallelism}（插入既有 DAG 時沿用目標平行數）\r\n" + "工具與資源：\r\n" + string.Join("\r\n", t.Definition.Tools.Select(tool => $"{tool.Name} / {tool.Kind} / {tool.Id:N} / 群組 {tool.Flow!.Group}\r\n" + $"  依賴：{string.Join(", ", tool.Flow.Dependencies.Select(id => id.ToString("N")))}；影像 {tool.Flow.ImageInput}; Fixture {tool.Flow.FixtureInput}; 條件 {tool.Flow.Condition} {tool.Flow.ConditionInput}" + (tool.Ai is { } ai ? $"\r\n  AI {ai.ModelId:N} v{ai.ModelVersion} / {ai.ManifestSha256}" : "") + (tool.Ocr is { } ocr ? $"\r\n  OCR {ocr.Language} / {ocr.DataSha256} / {ocr.ManifestSha256}" : "")));
            UpdateControls();
        }

        private void UpdateControls()
        {
            bool dag                              = _recipe.FlowParallelism.HasValue;
            _tools.Enabled     = _name.Enabled    = _selectAll.Enabled = _clear.Enabled = _save.Enabled = !_busy && dag && _recipe.Tools.Length > 0;
            _templates.Enabled = _refresh.Enabled = _close.Enabled     = !_busy;
            _insert.Enabled    = !_busy && (_recipe.Tools.Length == 0 || dag) && _templates.SelectedItem is SubflowTemplate;
        }

        private void CloseClicked(object? sender, EventArgs e) => Close();

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(_busy && DialogResult != DialogResult.OK)
            {
                e.Cancel = true;
            }
            base.OnFormClosing(e);
        }

        private sealed record ToolChoice(InspectionTool Tool)
        {
            public override string ToString() => $"{Tool.Name} / {Tool.Kind}" + (Tool.Enabled ? "" : "（停用）") + (string.IsNullOrEmpty(Tool.Flow?.Group) ? "" : $" / {Tool.Flow.Group}");
        }
    }
}
