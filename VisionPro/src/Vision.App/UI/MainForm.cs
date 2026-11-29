using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using VisionPro.Security;
using VisionPro.UI;

namespace VisionPro;

internal sealed partial class MainForm : Form, IMessageFilter
{
    private const string ImageFilter = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm|所有檔案|*.*";

    private readonly RecipeRepository _recipes;
    private readonly ResultRepository _results;
    private readonly Runtime _runtime;
    private readonly string _dataRoot;
    private readonly SecurityStore _security;
    private readonly LicensePolicy _license;
    private AuthSession? _session;

    private bool _inputSeen;

    private readonly List<Control> _engineInputs = [];
    private readonly List<Control> _productionInputs = [];

    private readonly List<InspectionRecord> _history = [];

    private ResultRepository.Filter _appliedFilter = new();

    private Recipe _recipe = NewRecipe();
    private readonly List<InspectionTool> _tools = [];
    private byte[]? _golden;
    private string? _previewSource;
    private CancellationTokenSource? _job;
    private bool _loading;
    private bool _dirty;
    private bool _closeRequested;
    private bool _productionJob;
    private TaskCompletionSource<bool>? _pauseGate;
    private double? _lastCycleMs;
    private long _lastCpuTimestamp;
    private TimeSpan _lastProcessorTime;

    internal MainForm(string dataRoot, SecurityStore security, AuthSession session, LicensePolicy license)
    {
        _license = license;
        InitializeComponent();
        Text = "VisionPro | AOI 檢測工作台 | " + _license.Display;

        _security = security;
        _session = session;
        _security.Require(_session, SecurityPermission.View);
        var root = _dataRoot = Path.GetFullPath(dataRoot);
        _recipes = new RecipeRepository(Path.Combine(root, "Recipes"));
        _results = new ResultRepository(Path.Combine(root, "Results"));
        _runtime = new Runtime(_results);

        _engineInputs.AddRange([_loadDraftButton, _editCopyButton, _newRecipeButton, _wizardButton, _saveDraftButton, _publishButton, _loadPreviewButton, _loadGoldenButton, _clearGoldenButton, _importRecipeButton, _exportRecipeButton, _restoreRecipeButton, _addToolButton, _editToolButton, _removeToolButton, _moveUpButton, _moveDownButton, _wholeImageButton, _previewButton, _drafts, _enginePublished, _product, _part, _toolGrid]);
        _productionInputs.AddRange([_productionRecipes, _serial, _lot, _timeout, _inspectFileButton, _inspectFolderButton, _loopbackButton, _refreshRecipesButton]);
        _engineInputs.Add(_calibrationButton);
        _productionInputs.Add(_modbusButton);
        _historyStatus.Items.Add("全部判定");
        foreach (var status in Enum.GetValues<InspectionStatus>()) _historyStatus.Items.Add(status);
        _historyStatus.SelectedIndex = 0;
        LoadRecipe(_recipe, null);
        _product.TextChanged += (_, _) => MarkDirty();
        _part.TextChanged += (_, _) => MarkDirty();
        _engineImage.RegionDrawn += region => SetSelectedRegion(region);
        _toolGrid.SelectionChanged += (_, _) => ShowSelectedRegion();
        _toolGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) Safe(EditTool); };
        _previewStop.Click += (_, _) => _job?.Cancel();
        _batchStop.Click += (_, _) => _job?.Cancel();
        _recover.Click += async (_, _) =>
        {
            _recover.Enabled = false;
            try
            {
                Require(SecurityPermission.Inspect);
                Audit("runtime-recover", "runtime", "requested");
                await Task.Run(_runtime.Recover);
                _productionStatus.Text = "待命";
                _productionStatus.ForeColor = Color.DarkSlateGray;
                SetFooter("檢測資料檔及原生影像核心健檢通過。");
            }
            catch (Exception ex) { ReportError(ex); }
            finally { UpdateBusy(); }
        };
        _historyGrid.SelectionChanged += (_, _) => ShowHistorySelection(false);

        _sessionButton.Click += (_, _) => Safe(ChangeSession);
        _usersButton.Click += (_, _) => Safe(() =>
        {
            Require(SecurityPermission.ManageUsers);
            SecurityDialogs.ManageUsers(this, _security, _session!);
            CheckSession();
        });
        _sessionTimer.Tick += (_, _) => Safe(() => { CheckSession(); UpdateSystemStatus(); });
        Shown += (_, _) => Safe(() =>
        {
            Application.AddMessageFilter(this);
            _sessionTimer.Start();
            RefreshRecipes();
            RefreshHistory();
            ApplySession();
            SetFooter("離線模式 · 僅讀取影像檔案");
            UpdateSystemStatus();
        });
        UpdateBusy();
    }

    private static Recipe NewRecipe() => new(Guid.NewGuid(), 1, "", "", []);

    private ImageCanvas CurrentEngineCanvas() => _engineViews.SelectedIndex == 0 ? _engineImage : _previewImage;

    private void _loadDraftButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); LoadChoice(_drafts, true); });

    private void _editCopyButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); LoadChoice(_enginePublished, false); });

    private void _newRecipeButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); NewDraft(); });

    private void _wizardButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); RunWizard(); });

    private void _saveDraftButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); SaveDraft(); });

    private void _publishButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); Publish(); });

    private void _loadPreviewButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); LoadPreviewImage(); });

    private void _loadGoldenButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); LoadGolden(); });

    private void _clearGoldenButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); ClearGolden(); });

    private void _importRecipeButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); ImportRecipe(); });

    private void _exportRecipeButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); ExportRecipe(); });

    private void _restoreRecipeButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); RestoreRecipe(); });

    private void _calibrationButton_Click(object? sender, EventArgs e) => Safe(() =>
    {
        Require(SecurityPermission.EditRecipes);
        var session = _session!;
        using var dialog = new CalibrationDialog(_dataRoot, session.Username, () =>
            ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.EditRecipes) &&
            _security.IsAuthorized(session, SecurityPermission.EditRecipes));
        dialog.ShowDialog(this);
    });

    private void _addToolButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); AddTool(); });

    private void _editToolButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); EditTool(); });

    private void _removeToolButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); RemoveTool(); });

    private void _moveUpButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); MoveTool(-1); });

    private void _moveDownButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); MoveTool(1); });

    private void _wholeImageButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); SetSelectedRegion(null); });

    private void _engineFitButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); CurrentEngineCanvas().FitImage(); });

    private void _engineActualButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); CurrentEngineCanvas().ActualSize(); });

    private async void _previewButton_Click(object? sender, EventArgs e)
    {
        try { Require(SecurityPermission.View); Require(SecurityPermission.EditRecipes); await PreviewAsync(); }
        catch (Exception ex) { ReportError(ex); }
    }

    private void _refreshRecipesButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); RefreshRecipes(); });

    private async void _inspectFileButton_Click(object? sender, EventArgs e)
    {
        try { Require(SecurityPermission.View); await SelectProductionAsync(false); }
        catch (Exception ex) { ReportError(ex); }
    }

    private async void _inspectFolderButton_Click(object? sender, EventArgs e)
    {
        try { Require(SecurityPermission.View); await SelectProductionAsync(true); }
        catch (Exception ex) { ReportError(ex); }
    }

    private void _loopbackButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); OpenLoopback(); });

    private void _modbusButton_Click(object? sender, EventArgs e) => Safe(() =>
    {
        Require(SecurityPermission.Inspect);
        _license.Require(LicenseFeature.Communication);
        if (_runtime.State != RuntimeState.Ready || _job is not null)
            throw new InvalidOperationException("目前執行核心無法開始新的離線服務。");
        var selected = SelectedRecipe(_productionRecipes) ?? throw new InvalidOperationException("請先選擇已發佈配方。");
        var recipe = _recipes.LoadPublished(selected.Id, selected.Version);
        var session = _session!;
        // 每個不可變配方版本具有獨立且固定的本機站別日誌。
        string journal = Path.Combine(_dataRoot, "Recovery", "Modbus", selected.Id.ToString("N"),
            selected.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var dialog = new ModbusLoopbackDialog(journal, recipe, _runtime,
            TimeSpan.FromSeconds((double)_timeout.Value),
            () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.Communication) &&
                _license.Allows(LicenseFeature.Inspect) && _security.IsAuthorized(session, SecurityPermission.Inspect),
            (action, target, outcome) => _security.Audit(session, action, target, outcome), session.Username);
        dialog.ShowDialog(this);
        UpdateBusy();
        if (_session is not null) RefreshHistory();
    });

    private void _productionFitButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); _productionImage.FitImage(); });

    private void _productionActualButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); _productionImage.ActualSize(); });

    private void _queryHistoryButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); ApplyHistoryFilter(); });

    private void _resetHistoryButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); ResetHistoryFilter(); });

    private void _refreshHistoryButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); RefreshHistory(); });

    private void _exportHistoryButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); ExportHistory(); });

    private void _backupHistoryButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); BackupHistory(); });

    private async void _restoreHistoryButton_Click(object? sender, EventArgs e)
    {
        try { await RestoreHistoryAsync(); }
        catch (Exception ex) { ReportError(ex); }
    }

    private void _batchPause_Click(object? sender, EventArgs e) => Safe(() =>
    {
        Require(SecurityPermission.Inspect);
        if (!_productionJob || _job is null || _job.IsCancellationRequested) return;
        if (_pauseGate is null)
        {
            _pauseGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _batchPause.Text = "繼續";
            SetFooter("已要求暫停；當前工件完成保存後暫停。");
        }
        else
        {
            var signal = _pauseGate;
            _pauseGate = null;
            _batchPause.Text = "暫停";
            signal.TrySetResult(true);
            SetFooter("繼續檢測。");
        }
    });

    private async void _qualityReportButton_Click(object? sender, EventArgs e)
    {
        try { await ShowQualityAsync(); }
        catch (OperationCanceledException) { SetFooter("品質報表已取消"); }
        catch (Exception ex) { ReportError(ex); }
    }

    private void _auditExportButton_Click(object? sender, EventArgs e) => Safe(() =>
    {
        Require(SecurityPermission.ManageUsers);
        _license.Require(LicenseFeature.ExportResults);
        SetFooter("已匯出操作稽核：" + _security.ExportAuditCsv(_session!));
    });

    private void _logViewerButton_Click(object? sender, EventArgs e) => Safe(() =>
    {
        Require(SecurityPermission.View);
        bool CanRead(string category) => _license.IsValid && _security.IsAuthorized(_session,
            category == "Audit" ? SecurityPermission.ManageUsers : SecurityPermission.View, false);
        using var dialog = new LogViewer(_dataRoot, CanRead);
        dialog.ShowDialog(this);
    });

    private void _resultImageButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); ShowHistorySelection(false); });

    private void _originalImageButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); ShowHistorySelection(true); });

    private void _historyFitButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); _historyImage.FitImage(); });

    private void _historyActualButton_Click(object? sender, EventArgs e) => Safe(() => { Require(SecurityPermission.View); _historyImage.ActualSize(); });

    private bool _fullscreen;
    private FormWindowState _previousWindowState;
    private FormBorderStyle _previousBorderStyle;
    private Rectangle _previousBounds;

    private void Fullscreen_Click(object? sender, EventArgs e) => SetFullscreen(!_fullscreen);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F11 || (keyData == Keys.Escape && _fullscreen))
        {
            SetFullscreen(!_fullscreen);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void SetFullscreen(bool enabled)
    {
        if (_fullscreen == enabled) return;
        if (enabled)
        {
            var screen = Screen.FromControl(this);
            _previousWindowState = WindowState;
            _previousBorderStyle = FormBorderStyle;
            _previousBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screen.Bounds;
        }
        else
        {
            WindowState = FormWindowState.Normal;
            FormBorderStyle = _previousBorderStyle;
            Bounds = _previousBounds;
            WindowState = _previousWindowState;
        }
        _fullscreen = enabled;
        _fullscreenButton.Text = enabled ? "離開全螢幕 (Esc)" : "全螢幕 (F11)";
    }

    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex) { ReportError(ex); }
    }

    private void ReportError(Exception ex)
    {
        AppLog.For("Alarm", nameof(MainForm), "UI_ERROR").Error(ex, "操作失敗");
        SetFooter("錯誤：" + ex.Message);
        _footer.ForeColor = Color.Firebrick;
    }

    private void SetFooter(string text)
    {
        _footer.ForeColor = Color.DarkSlateGray;
        _footer.Text = "  " + text;
    }

    private void UpdateSystemStatus()
    {
        using var process = Process.GetCurrentProcess();
        long now = Stopwatch.GetTimestamp();
        TimeSpan cpu = process.TotalProcessorTime;
        double? percent = _lastCpuTimestamp == 0 ? null : Math.Clamp(
            (cpu - _lastProcessorTime).TotalSeconds / Math.Max(0.001, Stopwatch.GetElapsedTime(_lastCpuTimestamp, now).TotalSeconds) /
            Environment.ProcessorCount * 100, 0, 100);
        _lastCpuTimestamp = now;
        _lastProcessorTime = cpu;
        var recipe = SelectedRecipe(_productionRecipes);
        string cycle = _lastCycleMs is double ms ? $"{ms:F1} ms" : "—";
        string disk = _results.FreeBytes is long free ? $"{free / (1024d * 1024 * 1024):F1} GiB" : "未知";
        string cpuText = percent is double usage ? $"{usage:F1}%" : "—";
        _systemStatus.Text = $"相機：離線檔案 | PLC/MES：未連接 | Runtime：{_runtime.State} | Recipe：{(recipe is null ? "—" : $"v{recipe.Version}")} | Cycle：{cycle} | 程序 CPU：{cpuText} | RAM：{process.WorkingSet64 / (1024d * 1024):F0} MiB | 磁碟：{disk} | {DateTime.Now:HH:mm:ss}";
        if (AppLog.WriteFailures != 0) _systemStatus.Text += $" | Log 寫入異常：{AppLog.WriteFailures}";
        _systemStatus.ForeColor = AppLog.WriteFailures != 0 || _runtime.State == RuntimeState.Faulted ? Color.Firebrick : Color.DarkSlateGray;
    }

    private void Require(SecurityPermission permission)
    {
        _security.Require(_session, permission);
        _license.RequireValid();
        if (permission == SecurityPermission.Inspect) _license.Require(LicenseFeature.Inspect);
        if (permission == SecurityPermission.EditRecipes) _license.Require(LicenseFeature.EditRecipes);
        if (permission == SecurityPermission.ManageUsers) _license.Require(LicenseFeature.UserManagement);
    }
    private void Audit(string action, string target, string outcome)
    {
        if (_session is null) throw new UnauthorizedAccessException("請先登入。");
        _security.Audit(_session, action, target, outcome);
    }

    public bool PreFilterMessage(ref Message message)
    {
        if (message.Msg is 0x0100 or 0x0104 or 0x0200 or 0x0201 or 0x0204 or 0x020A)
            _inputSeen = true;
        return false;
    }

    private void CheckSession()
    {
        bool touch = _inputSeen;
        _inputSeen = false;
        if (!_license.IsValid)
        {
            // Allow the accepted workpiece to finish; new work is rejected at cycle boundaries.
            Text = "VisionPro | " + _license.Display;
            SetFooter("授權失效；不再接受新工件或設定變更。請更新授權後重新啟動。");
            UpdateBusy();
        }
        if (_session is not null && !_security.IsAuthorized(_session, SecurityPermission.View, touch))
        {
            _session = null;
            _job?.Cancel();
            ClearLockedData();
            ApplySession();
            SetFooter("登入已失效，已鎖定工作台；請重新登入。");
        }
    }

    private void ClearLockedData()
    {
        LoadRecipe(NewRecipe(), null);
        _previewSource = null;
        _sourceLabel.Text = "測試影像：未設定";
        _engineImage.SetImage(null);
        _productionImage.SetImage(null);
        _historyImage.SetImage(null);
        _productionResult.Clear();
        _historyDetails.Clear();
        _history.Clear();
        _historyGrid.Rows.Clear();
        _historySerial.Clear();
        _historyLot.Clear();
        _historyFrom.Checked = _historyTo.Checked = false;
        _historyStatus.SelectedIndex = 0;
        _appliedFilter = new();
        _historySummary.Text = "";
    }

    private void ApplySession()
    {
        bool signedIn = _session is not null;
        bool canEdit = signedIn && _license.Allows(LicenseFeature.EditRecipes) && _security.IsAuthorized(_session, SecurityPermission.EditRecipes);
        if (canEdit && !_tabs.TabPages.Contains(_enginePage)) _tabs.TabPages.Insert(0, _enginePage);
        else if (!canEdit) _tabs.TabPages.Remove(_enginePage);
        _tabs.Visible = signedIn;
        _account.Text = signedIn ? $"{_session!.Username} · {_session.Role}" : "工作台已鎖定";
        _sessionButton.Text = signedIn ? "登出" : "登入";
        _usersButton.Visible = signedIn && _license.Allows(LicenseFeature.UserManagement) && _security.IsAuthorized(_session, SecurityPermission.ManageUsers);
        UpdateBusy();
    }

    private void ChangeSession()
    {
        if (_job is not null) throw new InvalidOperationException("請先停止檢測，再切換帳號。");
        if (_session is not null)
        {
            if (!CanReplaceDraft()) return;
            var previous = _session;
            _session = null;
            try { _security.Logout(previous); }
            finally { ClearLockedData(); ApplySession(); }
            SetFooter("已登出。");
        }
        else
        {
            _session = SecurityDialogs.Login(this, _security);
            ApplySession();
            if (_session is not null)
            {
                RefreshRecipes();
                RefreshHistory();
                SetFooter("已登入。");
            }
        }
    }
    private void MarkDirty()
    {
        if (_loading) return;
        _dirty = true;
        UpdateVersion();
    }

    private void UpdateVersion() => _version.Text = $"草稿 v{_recipe.Version} / {_recipe.Id.ToString("N")[..8]}" + (_dirty ? " · 未儲存" : "");
    private Recipe Snapshot() => _recipe with { Product = _product.Text.Trim(), PartNumber = _part.Text.Trim(), Tools = _tools.ToArray() };

    private Recipe Stamp(Recipe recipe)
    {
        string actor = _session?.Username ?? throw new UnauthorizedAccessException("請先登入。");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return recipe with { CreatedBy = recipe.CreatedBy ?? actor, CreatedAt = recipe.CreatedAt ?? now,
            ModifiedBy = actor, ModifiedAt = now };
    }

    private bool CanReplaceDraft() => !_dirty || MessageBox.Show(this, "目前有未儲存變更，確定捨棄？",
        "配方編輯", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;

    private void LoadRecipe(Recipe recipe, byte[]? golden)
    {
        _loading = true;
        try
        {
            _recipe = recipe;
            _product.Text = recipe.Product;
            _part.Text = recipe.PartNumber;
            _tools.Clear();
            _tools.AddRange(recipe.Tools);
            _golden = golden?.ToArray();
            UpdateGoldenLabel();
            RefreshToolGrid();
            _previewImage.SetImage(null);
            _engineResult.Clear();
            _dirty = false;
            UpdateVersion();
        }
        finally { _loading = false; }
    }

    private void NewDraft()
    {
        if (CanReplaceDraft()) LoadRecipe(NewRecipe(), null);
    }

    private void RunWizard()
    {
        if (!CanReplaceDraft()) return;
        using var wizard = new QuickSetupWizard();
        if (wizard.ShowDialog(this) != DialogResult.OK || wizard.RecipeResult is null) return;
        Require(SecurityPermission.EditRecipes);
        LoadRecipe(wizard.RecipeResult, wizard.GoldenResult);
        MarkDirty();
        SetFooter("已建立精靈草稿，請確認參數後儲存或發佈。");
    }

    private void ImportRecipe()
    {
        if (!CanReplaceDraft()) return;
        using var dialog = new OpenFileDialog { Filter = "VisionPro 配方|*.vrecipe", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Require(SecurityPermission.EditRecipes);
        Audit("recipe-import", "portable-recipe", "requested");
        var item = _recipes.ImportDraft(dialog.FileName, _session!.Username);
        Audit("recipe-import", item.Recipe.Id.ToString("N"), "success");
        LoadRecipe(item.Recipe, item.GoldenSample);
        RefreshRecipes();
        SetFooter("配方完整性驗證通過，已匯入為新識別碼的草稿；尚未發佈。");
    }

    private void ExportRecipe()
    {
        var item = SelectedRecipe(_enginePublished) ?? throw new InvalidOperationException("請先選擇已發佈版本。");
        using var dialog = new SaveFileDialog { Filter = "VisionPro 配方|*.vrecipe", FileName = $"{item.Id:N}-v{item.Version}.vrecipe", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Require(SecurityPermission.EditRecipes);
        Audit("recipe-export", $"{item.Id:N}/v{item.Version}", "requested");
        _recipes.ExportPublished(item.Id, item.Version, dialog.FileName);
        Audit("recipe-export", $"{item.Id:N}/v{item.Version}", "success");
        SetFooter("已匯出含 SHA-256 與內嵌標準樣本的配方。");
    }

    private void RestoreRecipe()
    {
        var item = SelectedRecipe(_enginePublished) ?? throw new InvalidOperationException("請先選擇已發佈版本。");
        if (!CanReplaceDraft()) return;
        if (MessageBox.Show(this, "將選定版本保存為同一配方的草稿，可能覆寫現有草稿。所有已發佈版本均會保留。確定？",
            "還原草稿", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        Require(SecurityPermission.EditRecipes);
        Audit("recipe-restore", $"{item.Id:N}/v{item.Version}", "requested");
        var restored = _recipes.RestoreDraft(item.Id, item.Version, _session!.Username, overwriteDraft: true);
        Audit("recipe-restore", $"{item.Id:N}/v{item.Version}", "success");
        LoadRecipe(restored.Recipe, restored.GoldenSample);
        RefreshRecipes();
        SetFooter("已還原草稿；生產版本未變更。");
    }

    private sealed record RecipeChoice(RecipeSummary Item)
    {
        public override string ToString() => $"{Item.Product} / {Item.PartNumber} · v{Item.Version} · {Item.Id.ToString("N")[..8]}";
    }

    private static RecipeSummary? SelectedRecipe(ComboBox box) => (box.SelectedItem as RecipeChoice)?.Item;

    private static void FillRecipes(ComboBox box, IReadOnlyList<RecipeSummary> items)
    {
        var previous = SelectedRecipe(box);
        box.BeginUpdate();
        try
        {
            box.Items.Clear();
            foreach (var item in items) box.Items.Add(new RecipeChoice(item));
            int match = previous is null ? -1 : items.ToList().FindIndex(x =>
                x.Id == previous.Id && x.Version == previous.Version);
            box.SelectedIndex = match >= 0 ? match : (box.Items.Count > 0 ? 0 : -1);
        }
        finally { box.EndUpdate(); }
    }

    private void RefreshRecipes()
    {
        var drafts = _recipes.ListDrafts();
        var published = _recipes.ListPublished();
        FillRecipes(_drafts, drafts);
        FillRecipes(_enginePublished, published);
        FillRecipes(_productionRecipes, published);
    }

    private void LoadChoice(ComboBox source, bool draft)
    {
        var selected = SelectedRecipe(source) ?? throw new InvalidOperationException("請先選擇配方。");
        if (!CanReplaceDraft()) return;
        Require(SecurityPermission.EditRecipes);
        var item = draft ? _recipes.LoadDraft(selected.Id)
            : _recipes.LoadPublished(selected.Id, selected.Version);
        LoadRecipe(item.Recipe, item.GoldenSample);
        SetFooter(draft ? "已載入草稿" : "已載入已發佈版本的編輯副本");
    }

    private PublishedRecipe StoreDraft()
    {
        Require(SecurityPermission.EditRecipes);
        var recipe = Stamp(Snapshot());
        Audit("recipe-save", recipe.Id.ToString("N"), "requested");
        _recipes.SaveDraft(recipe, _golden);
        var saved = _recipes.LoadDraft(recipe.Id);
        _recipe = saved.Recipe;
        _dirty = false;
        UpdateVersion();
        Audit("recipe-save", recipe.Id.ToString("N"), "success");
        return saved;
    }

    private void SaveDraft()
    {
        StoreDraft();
        RefreshRecipes();
        SetFooter("草稿已儲存");
    }

    private void Publish()
    {
        var recipe = Snapshot();
        if (MessageBox.Show(this, "發佈後此版本將鎖定，後續變更需發佈新版本。確定發佈？",
            "發佈配方", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        PublishCore(recipe);
    }

    private PublishedRecipe PublishCore(Recipe recipe)
    {
        Require(SecurityPermission.EditRecipes);
        _license.Require(LicenseFeature.PublishRecipes);
        recipe = Stamp(recipe);
        Audit("recipe-publish", recipe.Id.ToString("N"), "requested");
        var published = _recipes.Publish(recipe, _golden);
        Audit("recipe-publish", $"{recipe.Id:N}/v{published.Recipe.Version}", "success");
        LoadRecipe(published.Recipe, published.GoldenSample);
        RefreshRecipes();
        SetFooter($"已發佈 v{published.Recipe.Version} · {published.Hash}");
        return published;
    }

    private int SelectedToolIndex() => _toolGrid.CurrentRow?.Index ?? -1;

    private void RefreshToolGrid(int selection = -1)
    {
        _toolGrid.Rows.Clear();
        for (int i = 0; i < _tools.Count; i++)
        {
            var tool = _tools[i];
            var roi = tool.Region is { } r ? $"{r.X},{r.Y} / {r.Width}×{r.Height}" : "全圖";
            _toolGrid.Rows.Add(i + 1, tool.Name, ToolEditor.DisplayKind(tool.Kind), tool.Enabled ? "是" : "否", roi);
        }
        if (_tools.Count > 0)
        {
            selection = Math.Clamp(selection, 0, _tools.Count - 1);
            _toolGrid.CurrentCell = _toolGrid.Rows[selection].Cells[0];
        }
        ShowSelectedRegion();
    }

    private void ShowSelectedRegion()
    {
        var index = SelectedToolIndex();
        _engineImage.InspectionRegion = index >= 0 && index < _tools.Count ? _tools[index].Region : null;
        _engineImage.EditRegion = _session?.Role is SecurityRole.Administrator or SecurityRole.Engineer &&
            _job is null && index >= 0 && index < _tools.Count;
    }

    private void AddTool()
    {
        var tool = new InspectionTool(Guid.NewGuid(), $"工具 {_tools.Count + 1}", ToolKind.Bright,
            true, null, 128, 5, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
        using var dialog = new ToolEditor(tool);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Require(SecurityPermission.EditRecipes);
        _tools.Add(dialog.Value);
        RefreshToolGrid(_tools.Count - 1);
        MarkDirty();
    }

    private void EditTool()
    {
        if (_job is not null) return;
        Require(SecurityPermission.EditRecipes);
        int index = SelectedToolIndex();
        if (index < 0 || index >= _tools.Count) return;
        using var dialog = new ToolEditor(_tools[index]);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Require(SecurityPermission.EditRecipes);
        _tools[index] = dialog.Value;
        RefreshToolGrid(index);
        MarkDirty();
    }

    private void RemoveTool()
    {
        int index = SelectedToolIndex();
        if (index < 0 || index >= _tools.Count) return;
        _tools.RemoveAt(index);
        RefreshToolGrid(index);
        MarkDirty();
    }

    private void MoveTool(int delta)
    {
        int index = SelectedToolIndex();
        int target = index + delta;
        if (index < 0 || target < 0 || target >= _tools.Count) return;
        (_tools[index], _tools[target]) = (_tools[target], _tools[index]);
        RefreshToolGrid(target);
        MarkDirty();
    }

    private void SetSelectedRegion(Roi? region)
    {
        if (_job is not null) return;
        if (!_license.Allows(LicenseFeature.EditRecipes) || !_security.IsAuthorized(_session, SecurityPermission.EditRecipes, touch: true)) return;
        int index = SelectedToolIndex();
        if (index < 0 || index >= _tools.Count) return;
        _tools[index] = _tools[index] with { Region = region };
        RefreshToolGrid(index);
        MarkDirty();
    }

    private static string? SelectImage(IWin32Window owner)
    {
        using var dialog = new OpenFileDialog { Filter = ImageFilter, CheckFileExists = true };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    private void LoadPreviewImage()
    {
        var file = SelectImage(this);
        if (file is null) return;
        Require(SecurityPermission.EditRecipes);
        var bytes = Runtime.ReadImageBytes(file);
        using var native = NativeInspector.Open(bytes);
        _engineImage.SetImage(NativeInspector.Preview(native));
        _previewImage.SetImage(null);
        _engineViews.SelectedIndex = 0;
        _engineResult.Clear();
        _previewSource = file;
        _sourceLabel.Text = "測試影像：" + Path.GetFileName(file);
        ShowSelectedRegion();
    }

    private void LoadGolden()
    {
        var file = SelectImage(this);
        if (file is null) return;
        Require(SecurityPermission.EditRecipes);
        var bytes = Runtime.ReadImageBytes(file);
        using var native = NativeInspector.Open(bytes);
        _golden = bytes;
        UpdateGoldenLabel();
        MarkDirty();
    }

    private void ClearGolden()
    {
        if (_golden is null) return;
        _golden = null;
        UpdateGoldenLabel();
        MarkDirty();
    }

    private void UpdateGoldenLabel() => _goldenLabel.Text = _golden is null
        ? "標準樣本：未設定" : $"標準樣本：已載入 ({_golden.Length:N0} bytes)";

    private void BeginJob()
    {
        if (_job is not null) throw new InvalidOperationException("已有檢測執行中。");
        _job = new CancellationTokenSource();
        UpdateBusy();
    }

    private void EndJob()
    {
        _job?.Dispose();
        _job = null;
        if (_session is null) ClearLockedData();
        UpdateBusy();
        if (_closeRequested && !IsDisposed) BeginInvoke(new Action(Close));
    }

    private void UpdateBusy()
    {
        bool idle = _job is null;
        bool canEdit = _license.Allows(LicenseFeature.EditRecipes) && _session?.Role is SecurityRole.Administrator or SecurityRole.Engineer;
        bool canInspect = _license.Allows(LicenseFeature.Inspect) && _session?.Role is SecurityRole.Administrator or SecurityRole.Engineer or SecurityRole.Operator;
        foreach (var control in _engineInputs) control.Enabled = idle && canEdit;
        foreach (var control in _productionInputs) control.Enabled = idle && canInspect && _runtime.State == RuntimeState.Ready;
        _recover.Enabled = idle && canInspect && _runtime.State == RuntimeState.Faulted;
        _sessionButton.Enabled = idle;
        _usersButton.Enabled = idle;
        _qualityReportButton.Enabled = idle && _session is not null && _license.Allows(LicenseFeature.ExportResults);
        _auditExportButton.Enabled = idle && _session?.Role == SecurityRole.Administrator && _license.Allows(LicenseFeature.ExportResults);
        _backupHistoryButton.Enabled = idle && _session?.Role == SecurityRole.Administrator;
        _restoreHistoryButton.Enabled = idle && _session?.Role == SecurityRole.Administrator;
        _batchPause.Enabled = _productionJob && !idle && _job?.IsCancellationRequested == false;
        _previewStop.Enabled = !idle && _tabs.SelectedTab == _enginePage;
        _batchStop.Enabled = !idle;
        ShowSelectedRegion();
    }

    private async Task PreviewAsync()
    {
        Require(SecurityPermission.EditRecipes);
        _license.Require(LicenseFeature.Inspect);
        if (_previewSource is null) throw new InvalidOperationException("請先載入測試影像。");
        var draft = RecipeRepository.CreatePreview(Snapshot(), _golden);
        BeginJob();
        _engineResult.Text = "預覽中（不儲存草稿、不寫入生產歷史）…";
        _previewImage.SetImage(null);
        try
        {
            using var output = await _runtime.InspectAsync(draft, _previewSource, "PREVIEW", "", TimeSpan.FromSeconds(30),
                _job!.Token, persist: false, render: true);
            _previewImage.SetImage(output.Overlay is null ? null : new Bitmap(output.Overlay));
            _engineViews.SelectedIndex = 1;
            _engineResult.Text = FormatRecord(output.Record);
            SetFooter($"預覽完成：{output.Record.Status}");
        }
        catch (OperationCanceledException) when (_job!.IsCancellationRequested)
        {
            _engineResult.Text = "預覽已取消";
            SetFooter("預覽已取消");
        }
        finally { EndJob(); }
    }

    private async Task SelectProductionAsync(bool batch)
    {
        Require(SecurityPermission.Inspect);
        if (_job is not null) return;
        var selected = SelectedRecipe(_productionRecipes) ?? throw new InvalidOperationException("請先發佈並選擇生產配方。");
        var published = _recipes.LoadPublished(selected.Id, selected.Version);
        string[] files;
        IImageSource source;
        if (batch)
        {
            using var dialog = new FolderBrowserDialog { Description = "選擇影像資料夾（僅檢測第一層）" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var replay = new FolderReplayImageSource(dialog.SelectedPath);
            files = replay.Paths.ToArray();
            source = replay;
            if (files.Length == 0) throw new InvalidOperationException("資料夾內沒有支援的影像檔案。");
        }
        else
        {
            var file = SelectImage(this);
            if (file is null) return;
            files = [file];
            source = new FileImageSource(file);
        }

        var serial = _serial.Text.Trim();
        var lot = _lot.Text.Trim();
        var timeout = TimeSpan.FromSeconds((double)_timeout.Value);
        await RunProductionAsync(published, source, files, serial, lot, timeout);
    }

    private void OpenLoopback()
    {
        Require(SecurityPermission.Inspect);
        _license.Require(LicenseFeature.Communication);
        if (_runtime.State != RuntimeState.Ready || _job is not null)
            throw new InvalidOperationException("目前執行核心無法開始新的離線服務。");
        var selected = SelectedRecipe(_productionRecipes) ?? throw new InvalidOperationException("請先選擇已發佈配方。");
        var recipe = _recipes.LoadPublished(selected.Id, selected.Version);
        var actorSession = _session!;
        using var dialog = new LoopbackDialog(Path.Combine(_dataRoot, "Recovery", "Requests"), recipe, _runtime,
            TimeSpan.FromSeconds((double)_timeout.Value),
            () => ReferenceEquals(_session, actorSession) && _license.Allows(LicenseFeature.Communication) &&
                _license.Allows(LicenseFeature.Inspect) && _security.IsAuthorized(actorSession, SecurityPermission.Inspect),
            (action, target, outcome) => _security.Audit(actorSession, action, target, outcome), actorSession.Username);
        dialog.ShowDialog(this);
        UpdateBusy();
        if (_session is not null) RefreshHistory();
    }

    private async Task RunProductionAsync(PublishedRecipe recipe, IImageSource source, string[] files,
        string serialPrefix, string lot, TimeSpan timeout)
    {
        Require(SecurityPermission.Inspect);
        Audit("inspection-batch", $"{recipe.Recipe.Id:N}/v{recipe.Recipe.Version}", "requested");
        string actor = _session!.Username;
        BeginJob();
        _productionJob = true;
        UpdateBusy();
        var token = _job!.Token;
        int ok = 0, ng = 0, error = 0, done = 0;
        _progress.Maximum = files.Length;
        _progress.Value = 0;
        _productionImage.SetImage(null);
        _productionResult.Clear();
        _productionStatus.ForeColor = Color.DarkSlateGray;
        _productionStatus.Text = "檢測中";
        try
        {
            for (int i = 0; i < files.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                while (_pauseGate is { } gate)
                {
                    _runtime.PauseAtBoundary();
                    try
                    {
                        _productionStatus.Text = "已暫停";
                        _productionStatus.ForeColor = Color.DarkOrange;
                        UpdateSystemStatus();
                        await gate.Task.WaitAsync(token);
                    }
                    finally { _runtime.ResumeFromPause(); }
                    token.ThrowIfCancellationRequested();
                }
                _license.Require(LicenseFeature.Inspect);
                _security.Require(_session, SecurityPermission.Inspect, touch: false);
                _batchInfo.Text = $"執行 {i + 1}/{files.Length} · {Path.GetFileName(files[i])}";
                var fileSerial = string.IsNullOrEmpty(serialPrefix) ? Path.GetFileNameWithoutExtension(files[i])
                    : files.Length == 1 ? serialPrefix : $"{serialPrefix}-{i + 1:D6}";
                _productionImage.SetImage(null);
                _productionStatus.Text = "檢測中";
                _productionStatus.ForeColor = Color.DarkSlateGray;
                using var output = await _runtime.InspectAsync(recipe, source, files[i], fileSerial, lot, timeout, token,
                    persist: true, render: true, actor: actor);
                done++;
                _lastCycleMs = output.Record.ElapsedMs;
                var status = output.Record.Status;
                if (status == InspectionStatus.OK) ok++;
                else if (status == InspectionStatus.NG) ng++;
                else error++;
                _productionImage.SetImage(output.Overlay is null ? null : new Bitmap(output.Overlay));
                _productionResult.Text = FormatRecord(output.Record);
                _productionStatus.Text = status.ToString();
                _productionStatus.ForeColor = StatusColor(status);
                _progress.Value = done;
                _batchInfo.Text = $"{done}/{files.Length} · OK {ok} / NG {ng} / 錯誤 {error}";
                if (status is not (InspectionStatus.OK or InspectionStatus.NG))
                {
                    SetFooter($"檢測異常，批次已停止：{status}");
                    break;
                }
            }
            if (token.IsCancellationRequested)
            {
                _productionStatus.Text = "已停止";
                _productionStatus.ForeColor = Color.DarkOrange;
                SetFooter($"批次已停止，完成 {done}/{files.Length}");
            }
            else if (done == files.Length && error == 0)
            {
                SetFooter($"批次完成：OK {ok} / NG {ng}");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _productionStatus.Text = "已停止";
            _productionStatus.ForeColor = Color.DarkOrange;
            SetFooter($"批次已停止，完成 {done}/{files.Length}");
        }
        catch (Exception ex)
        {
            _productionStatus.Text = "ERROR";
            _productionStatus.ForeColor = Color.Firebrick;
            _productionResult.Text = ex.Message;
            throw;
        }
        finally
        {
            _productionJob = false;
            _pauseGate = null;
            _batchPause.Text = "暫停";
            _batchInfo.Text = $"{done}/{files.Length} · OK {ok} / NG {ng} / 錯誤 {error}";
            EndJob();
            if (_session is not null) Safe(RefreshHistory);
        }
    }

    private static Color StatusColor(InspectionStatus status) => status switch
    {
        InspectionStatus.OK => Color.SeaGreen,
        InspectionStatus.NG => Color.Firebrick,
        _ => Color.DarkOrange
    };

    private static string FormatRecord(InspectionRecord record)
    {
        var lines = new List<string>
        {
            $"結果：{record.Status}   耗時：{record.ElapsedMs:F2} ms",
            $"時間：{record.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}",
            $"序號：{record.Serial}   批號：{record.Lot}",
            $"操作者：{record.Actor ?? "未記錄"}",
            $"配方：{record.RecipeId} / v{record.RecipeVersion}",
            $"配方 SHA-256：{record.RecipeHash}",
            $"來源：{record.Source}",
            $"影像 SHA-256：{record.SourceHash}",
            $"Request ID：{record.RequestId}",
            $"來源識別：{record.CameraId ?? "未記錄"} / Trigger ID：{record.TriggerId?.ToString() ?? "未記錄"}",
            record.Frame is { } frame ? $"Frame ID：{frame.FrameId} · {frame.Width}×{frame.Height} · {frame.PixelFormat} · Stride {frame.Stride}" : "未取得有效影像 Frame",
            record.Detail, "", "檢測工具"
        };
        foreach (var tool in record.Tools)
        {
            lines.Add($"{tool.Name} | {tool.Status} | {tool.ElapsedMs:F2} ms | {tool.Detail}");
            foreach (var finding in tool.Findings)
                lines.Add($"  ROI {finding.X},{finding.Y} {finding.Width}×{finding.Height}   面積 {finding.Area}");
            foreach (var measurement in tool.Measurements ?? [])
                lines.Add($"  {measurement.Name}: {measurement.Value:G9} {measurement.Unit}");
            foreach (var code in tool.Codes ?? [])
                lines.Add($"  QR: {code.Text ?? "未解碼"}  角點 {string.Join(" / ", code.Corners.Select(p => $"({p.X:F2},{p.Y:F2})"))}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private void RefreshHistory()
    {
        if (_session is null) return;
        var selected = _historyGrid.CurrentRow?.Tag as InspectionRecord;
        var records = _results.Query(_appliedFilter, 200);
        var counts = _results.Count(_appliedFilter);
        _historySummary.Text = $"符合 {counts.Total:N0} 筆（顯示最近 {records.Count:N0}） · OK {counts.OK:N0} / NG {counts.NG:N0} / ERROR {counts.ERROR:N0} / TIMEOUT {counts.TIMEOUT:N0} / 未檢測 {counts.NOT_INSPECTED:N0} · 良率（OK+NG）{(counts.Yield.HasValue ? counts.Yield.Value.ToString("P2") : "無有效樣本")}";
        _storageInfo.Text = _results.FreeBytes is long free ? $"磁碟可用 {free / (1024d * 1024 * 1024):F1} GiB" : "磁碟容量無法取得";
        _history.Clear();
        _history.AddRange(records);
        _historyGrid.Rows.Clear();
        int index = -1;
        foreach (var record in _history)
        {
            int i = _historyGrid.Rows.Add(record.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), record.Serial,
                record.Lot, record.RecipeVersion, record.Status, record.ElapsedMs.ToString("F2"));
            _historyGrid.Rows[i].Tag = record;
            _historyGrid.Rows[i].Cells[4].Style.ForeColor = StatusColor(record.Status);
            if (record.RequestId == selected?.RequestId) index = i;
        }
        if (_historyGrid.Rows.Count > 0) _historyGrid.CurrentCell = _historyGrid.Rows[Math.Max(index, 0)].Cells[0];
        ShowHistorySelection(false);
    }

    private void ApplyHistoryFilter()
    {
        string? serial = string.IsNullOrWhiteSpace(_historySerial.Text) ? null : _historySerial.Text.Trim();
        string? lot = string.IsNullOrWhiteSpace(_historyLot.Text) ? null : _historyLot.Text.Trim();
        DateTimeOffset? from = _historyFrom.Checked ? new DateTimeOffset(_historyFrom.Value.Date) : null;
        DateTimeOffset? to = _historyTo.Checked ? new DateTimeOffset(_historyTo.Value.Date.AddDays(1)) : null;
        if (from >= to) throw new ArgumentException("起日不得晚於迄日。");
        _appliedFilter = new ResultRepository.Filter(from, to, Serial: serial, Lot: lot,
            Status: _historyStatus.SelectedItem is InspectionStatus status ? status : null);
        RefreshHistory();
    }

    private void ResetHistoryFilter()
    {
        _historySerial.Clear();
        _historyLot.Clear();
        _historyFrom.Checked = _historyTo.Checked = false;
        _historyStatus.SelectedIndex = 0;
        _appliedFilter = new();
        RefreshHistory();
    }

    private void ShowHistorySelection(bool original)
    {
        _historyImage.SetImage(null);
        var record = _historyGrid.CurrentRow?.Tag as InspectionRecord;
        if (record is null)
        {
            _historyDetails.Clear();
            return;
        }
        _historyDetails.Text = FormatRecord(record);
        try
        {
            var bytes = original ? _results.ReadSource(record.RequestId) : _results.ReadOverlay(record.RequestId);
            if (bytes is null || bytes.Length == 0)
            {
                _historyDetails.AppendText(Environment.NewLine + "無儲存的影像。");
                return;
            }
            using var native = NativeInspector.Open(bytes);
            _historyImage.SetImage(NativeInspector.Preview(native));
        }
        catch (Exception ex)
        {
            _historyDetails.AppendText(Environment.NewLine + "影像讀取失敗：" + ex.Message);
        }
    }

    private void ExportHistory()
    {
        using var dialog = new SaveFileDialog { Filter = "CSV 檔案|*.csv", FileName = $"VisionPro-{DateTime.Now:yyyyMMdd-HHmmss}.csv", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Require(SecurityPermission.View);
        _license.Require(LicenseFeature.ExportResults);
        Audit("history-export", "CSV", "requested");
        _results.ExportCsv(dialog.FileName, _appliedFilter);
        SetFooter("已匯出符合目前篩選條件的完整歷史資料：" + dialog.FileName);
        Audit("history-export", "CSV", "success");
    }

    private async Task ShowQualityAsync()
    {
        Require(SecurityPermission.View);
        _license.Require(LicenseFeature.ExportResults);
        if (_job is not null) throw new InvalidOperationException("請先停止檢測。");
        var filter = _appliedFilter;
        var session = _session!;
        BeginJob();
        var token = _job!.Token;
        try
        {
            SetFooter("品質報表計算中…");
            var report = await Task.Run(() => _results.AnalyzeQuality(filter, TimeZoneInfo.Local, token), token);
            token.ThrowIfCancellationRequested();
            Require(SecurityPermission.View);
            _license.Require(LicenseFeature.ExportResults);
            using var dialog = new QualityReportDialog(report,
                () => ReferenceEquals(_session, session) && _license.Allows(LicenseFeature.ExportResults) &&
                    _security.IsAuthorized(session, SecurityPermission.View),
                (action, target, outcome) => _security.Audit(session, action, target, outcome));
            SetFooter("品質報表完成：" + report.Totals.Total.ToString("N0") + " 筆資料。");
            dialog.ShowDialog(this);
        }
        finally { EndJob(); }
    }

    private void BackupHistory()
    {
        Require(SecurityPermission.ManageUsers);
        using var dialog = new SaveFileDialog { Filter = "檢測資料 ZIP 備份|*.zip", FileName = $"VisionPro-results-{DateTime.Now:yyyyMMdd-HHmmss}.zip", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Require(SecurityPermission.ManageUsers);
        Audit("history-backup", "Results", "requested");
        _results.Backup(dialog.FileName);
        Audit("history-backup", "Results", "success");
        SetFooter("已完成檢測資料 ZIP 備份及完整性檢查。");
    }

    private async Task RestoreHistoryAsync()
    {
        Require(SecurityPermission.ManageUsers);
        if (_job is not null) throw new InvalidOperationException("請先停止檢測。");
        using var archive = new OpenFileDialog { Filter = "檢測資料 ZIP 備份|*.zip", CheckFileExists = true };
        if (archive.ShowDialog(this) != DialogResult.OK) return;
        using var folder = new FolderBrowserDialog { Description = "選擇還原上層資料夾；將建立新目錄，不覆寫現有資料" };
        if (folder.ShowDialog(this) != DialogResult.OK) return;
        Require(SecurityPermission.ManageUsers);
        string destination = Path.Combine(folder.SelectedPath, $"VisionPro-Restored-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        string activeRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(_dataRoot, "Results")));
        if (Path.GetFullPath(destination).StartsWith(activeRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("還原目錄不可位於現行 Results 內。");
        Audit("history-restore", Path.GetFileName(archive.FileName), "requested");
        BeginJob();
        try
        {
            SetFooter("正在驗證備份及還原至新目錄…");
            await Task.Run(() => ResultRepository.Restore(archive.FileName, destination));
            AppLog.For("Application", nameof(MainForm), "RESTORE_COMPLETE").Information("檢測資料還原完成：{Destination}", destination);
            Audit("history-restore", Path.GetFileName(destination), "success");
            SetFooter("已驗證並還原至：" + destination);
        }
        finally { EndJob(); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_job is not null)
        {
            e.Cancel = true;
            _closeRequested = true;
            _job.Cancel();
            SetFooter("正在取消檢測，結束後關閉。");
        }
        else if (_session is not null && !CanReplaceDraft())
        {
            _closeRequested = false;
            e.Cancel = true;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _sessionTimer.Stop();
        _sessionTimer.Dispose();
        Application.RemoveMessageFilter(this);
        if (_session is not null)
        {
            try { _security.Logout(_session); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            _session = null;
        }
        base.OnFormClosed(e);
    }
}
