using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VisionPro;

internal sealed class MainForm : Form
{
    private static readonly Color Accent = Color.FromArgb(20, 104, 147);
    private static readonly string[] ImageExtensions = [".png", ".bmp", ".jpg", ".jpeg", ".pgm", ".ppm"];
    private const string ImageFilter = "影像檔案|*.png;*.bmp;*.jpg;*.jpeg;*.pgm;*.ppm|所有檔案|*.*";

    private readonly RecipeRepository _recipes;
    private readonly ResultRepository _results;
    private readonly Runtime _runtime;

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage _enginePage = new("工程設定");
    private readonly TabPage _productionPage = new("離線生產");
    private readonly TabPage _historyPage = new("檢測歷史");
    private readonly Label _footer = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };

    private readonly ComboBox _drafts = Combo(250);
    private readonly ComboBox _enginePublished = Combo(250);
    private readonly TextBox _product = new() { Width = 170 };
    private readonly TextBox _part = new() { Width = 150 };
    private readonly Label _version = new() { AutoSize = true };
    private readonly Label _goldenLabel = new() { AutoSize = true, Text = "標準樣本：未設定" };
    private readonly Label _sourceLabel = new() { AutoSize = true, Text = "測試影像：未設定" };
    private readonly DataGridView _toolGrid = GridView();
    private readonly ImageCanvas _engineImage = new() { Dock = DockStyle.Fill };
    private readonly TextBox _engineResult = DetailsBox();
    private readonly Button _previewStop = ButtonFor("取消預覽");
    private readonly TabControl _engineViews = new() { Dock = DockStyle.Fill };
    private readonly ImageCanvas _previewImage = new() { Dock = DockStyle.Fill };

    private readonly ComboBox _productionRecipes = Combo(300);
    private readonly TextBox _serial = new() { Width = 150 };
    private readonly TextBox _lot = new() { Width = 120 };
    private readonly NumericUpDown _timeout = new() { Minimum = 1, Maximum = 600, Value = 30, Width = 75 };
    private readonly Label _productionStatus = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Font = new Font("Microsoft JhengHei UI", 14, FontStyle.Bold), Text = "待命" };
    private readonly Label _batchInfo = new() { AutoSize = true, Text = "尚未執行" };
    private readonly ProgressBar _progress = new() { Width = 180, Height = 22 };
    private readonly ImageCanvas _productionImage = new() { Dock = DockStyle.Fill };
    private readonly TextBox _productionResult = DetailsBox();
    private readonly Button _batchStop = ButtonFor("停止批次");
    private readonly Button _recover = ButtonFor("異常復原");
    private readonly List<Control> _engineInputs = [];
    private readonly List<Control> _productionInputs = [];

    private readonly DataGridView _historyGrid = GridView();
    private readonly TextBox _historyDetails = DetailsBox();
    private readonly ImageCanvas _historyImage = new() { Dock = DockStyle.Fill };
    private readonly List<InspectionRecord> _history = [];

    private Recipe _recipe = NewRecipe();
    private readonly List<InspectionTool> _tools = [];
    private byte[]? _golden;
    private string? _previewSource;
    private CancellationTokenSource? _job;
    private bool _loading;
    private bool _dirty;
    private bool _closeRequested;

    public MainForm() : this(null) { }

    internal MainForm(string? dataRoot)
    {
        Text = "VisionPro | AOI 檢測工作台";
        Font = new Font("Microsoft JhengHei UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1040, 740);
        Size = new Size(1450, 920);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(242, 245, 248);

        var root = dataRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VisionPro");
        _recipes = new RecipeRepository(Path.Combine(root, "recipes"));
        _results = new ResultRepository(Path.Combine(root, "results.db"));
        _runtime = new Runtime(_results);

        BuildLayout();
        LoadRecipe(_recipe, null);
        _product.TextChanged += (_, _) => MarkDirty();
        _part.TextChanged += (_, _) => MarkDirty();
        _engineImage.RegionDrawn += region => SetSelectedRegion(region);
        _toolGrid.SelectionChanged += (_, _) => ShowSelectedRegion();
        _toolGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) EditTool(); };
        _previewStop.Click += (_, _) => _job?.Cancel();
        _batchStop.Click += (_, _) => _job?.Cancel();
        _recover.Click += async (_, _) =>
        {
            _recover.Enabled = false;
            try
            {
                await Task.Run(_runtime.Recover);
                _productionStatus.Text = "待命";
                _productionStatus.ForeColor = Color.DarkSlateGray;
                SetFooter("資料庫及原生影像核心健檢通過。");
            }
            catch (Exception ex) { ReportError(ex); }
            finally { UpdateBusy(); }
        };
        _historyGrid.SelectionChanged += (_, _) => ShowHistorySelection(false);

        Shown += (_, _) => Safe(() =>
        {
            RefreshRecipes();
            RefreshHistory();
            SetFooter("離線模式 · 僅讀取影像檔案");
        });
        UpdateBusy();
    }

    private static Recipe NewRecipe() => new(Guid.NewGuid(), 1, "", "", []);

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1 };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        var header = new Label
        {
            Text = "  VISIONPRO    /    自動光學檢測", Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(25, 43, 59), ForeColor = Color.White,
            Font = new Font("Microsoft JhengHei UI", 16, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };
        _footer.Padding = new Padding(12, 0, 0, 0);
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(_tabs, 0, 1);
        root.Controls.Add(_footer, 0, 2);
        Controls.Add(root);
        _tabs.TabPages.AddRange([_enginePage, _productionPage, _historyPage]);
        BuildEngine();
        BuildProduction();
        BuildHistory();
    }

    private void BuildEngine()
    {
        var shell = PageLayout();
        var line1 = Flow();
        Add(line1, LabelFor("草稿"), _drafts,
            EngineButton("載入", () => LoadChoice(_drafts, true)), LabelFor("已發佈"), _enginePublished,
            EngineButton("編輯副本", () => LoadChoice(_enginePublished, false)),
            EngineButton("新配方", NewDraft), EngineButton("新手精靈", RunWizard, true));
        var line2 = Flow();
        Add(line2, LabelFor("產品"), _product, LabelFor("料號"), _part, _version,
            EngineButton("儲存草稿", SaveDraft), EngineButton("發佈版本", Publish, true));
        var line3 = Flow();
        Add(line3, EngineButton("載入測試影像", LoadPreviewImage), _sourceLabel,
            EngineButton("設定標準樣本", LoadGolden), EngineButton("清除樣本", ClearGolden), _goldenLabel);
        Add(shell, line1, line2, line3);

        var content = Split(400);
        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
        left.Controls.Add(SectionTitle("檢測工具（由上至下執行）"), 0, 0);
        ConfigureGrid(_toolGrid, ("#", 42), ("名稱", 132), ("類型", 108), ("啟用", 52), ("ROI", 120));
        left.Controls.Add(_toolGrid, 0, 1);
        var toolActions = Flow();
        Add(toolActions, EngineButton("新增", AddTool), EngineButton("編輯", EditTool),
            EngineButton("刪除", RemoveTool), EngineButton("上移", () => MoveTool(-1)),
            EngineButton("下移", () => MoveTool(1)), EngineButton("整張影像", () => SetSelectedRegion(null)));
        left.Controls.Add(toolActions, 0, 2);
        content.Panel1.Controls.Add(left);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 145));
        var bar = Flow();
        Add(bar, ActionButton("適合視窗", () => CurrentEngineCanvas().FitImage()),
            ActionButton("1:1", () => CurrentEngineCanvas().ActualSize()),
            LabelFor("左鍵拖曳選 ROI／滾輪縮放／右鍵平移"),
            EngineAsyncButton("執行預覽", PreviewAsync, true), _previewStop);
        right.Controls.Add(bar, 0, 0);

        var source = new TabPage("原始影像 / ROI");
        source.Controls.Add(_engineImage);
        var overlay = new TabPage("預覽結果");
        overlay.Controls.Add(_previewImage);
        _engineViews.TabPages.AddRange([source, overlay]);
        right.Controls.Add(_engineViews, 0, 1);
        right.Controls.Add(_engineResult, 0, 2);
        content.Panel2.Controls.Add(right);
        AddContent(shell, content);
        _enginePage.Controls.Add(shell);
        _engineInputs.AddRange([_drafts, _enginePublished, _product, _part, _toolGrid]);
    }

    private ImageCanvas CurrentEngineCanvas() => _engineViews.SelectedIndex == 0 ? _engineImage : _previewImage;

    private void BuildProduction()
    {
        var shell = PageLayout();
        var row1 = Flow();
        Add(row1, LabelFor("生產配方"), _productionRecipes,
            ActionButton("重新整理", RefreshRecipes), LabelFor("序號 / 前綴"), _serial,
            LabelFor("批號"), _lot, LabelFor("逾時（秒）"), _timeout);
        var row2 = Flow();
        var file = AsyncButton("檢測單張影像", () => SelectProductionAsync(false), true);
        var folder = AsyncButton("批次檢測資料夾", () => SelectProductionAsync(true), true);
        Add(row2, file, folder, _batchStop, _recover, _progress, _batchInfo);
        Add(shell, row1, row2);
        var content = Split(780);
        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var bar = Flow();
        Add(bar, ActionButton("適合視窗", _productionImage.FitImage), ActionButton("1:1", _productionImage.ActualSize),
            LabelFor("滾輪縮放／右鍵平移"));
        left.Controls.Add(bar, 0, 0);
        left.Controls.Add(_productionImage, 0, 1);
        content.Panel1.Controls.Add(left);
        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.Controls.Add(_productionStatus, 0, 0);
        right.Controls.Add(_productionResult, 0, 1);
        content.Panel2.Controls.Add(right);
        AddContent(shell, content);
        _productionPage.Controls.Add(shell);
        _productionInputs.AddRange([_productionRecipes, _serial, _lot, _timeout, file, folder]);
        _productionInputs.Add(row1.Controls[2]);
    }

    private void BuildHistory()
    {
        var shell = PageLayout();
        var bar = Flow();
        Add(bar, ActionButton("重新整理", RefreshHistory), ActionButton("匯出 CSV", ExportHistory),
            ActionButton("結果影像", () => ShowHistorySelection(false)), ActionButton("原始影像", () => ShowHistorySelection(true)),
            ActionButton("適合視窗", _historyImage.FitImage), ActionButton("1:1", _historyImage.ActualSize),
            LabelFor("最近 200 筆"));
        Add(shell, bar);

        var content = Split(660);
        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 65));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
        ConfigureGrid(_historyGrid, ("時間", 162), ("序號", 128), ("批號", 105),
            ("版本", 55), ("結果", 85), ("耗時 ms", 90));
        left.Controls.Add(_historyGrid, 0, 0);
        left.Controls.Add(_historyDetails, 0, 1);
        content.Panel1.Controls.Add(left);
        content.Panel2.Controls.Add(_historyImage);
        AddContent(shell, content);
        _historyPage.Controls.Add(shell);
    }

    private static TableLayoutPanel PageLayout() => new()
    {
        Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 0, Padding = new Padding(10), BackColor = Color.White
    };

    private static void Add(TableLayoutPanel panel, params Control[] rows)
    {
        foreach (var row in rows)
        {
            int index = panel.RowCount++;
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.Controls.Add(row, 0, index);
        }
    }

    private static void AddContent(TableLayoutPanel panel, Control content)
    {
        int index = panel.RowCount++;
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(content, 0, index);
    }

    private static FlowLayoutPanel Flow() => new()
    {
        Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = true, Padding = new Padding(0, 4, 0, 4)
    };

    private static void Add(FlowLayoutPanel panel, params Control[] controls) => panel.Controls.AddRange(controls);

    private static SplitContainer Split(int distance) => new()
    {
        Dock = DockStyle.Fill, Width = 1250, SplitterDistance = distance,
        Panel1MinSize = 230, Panel2MinSize = 220, SplitterWidth = 6
    };

    private static Label LabelFor(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(4, 9, 4, 3) };
    private static Label SectionTitle(string text) => new() { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Microsoft JhengHei UI", 11, FontStyle.Bold) };

    private static ComboBox Combo(int width) => new() { Width = width, DropDownStyle = ComboBoxStyle.DropDownList };
    private static Button ButtonFor(string text, bool primary = false)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(76, 32), Margin = new Padding(3) };
        if (primary)
        {
            button.BackColor = Accent;
            button.ForeColor = Color.White;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
        }
        return button;
    }

    private Button ActionButton(string text, Action action, bool primary = false)
    {
        var button = ButtonFor(text, primary);
        button.Click += (_, _) => Safe(action);
        return button;
    }

    private Button AsyncButton(string text, Func<Task> action, bool primary = false)
    {
        var button = ButtonFor(text, primary);
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception ex) { ReportError(ex); }
        };
        return button;
    }

    private Button EngineButton(string text, Action action, bool primary = false)
    {
        var button = ActionButton(text, action, primary);
        _engineInputs.Add(button);
        return button;
    }

    private Button EngineAsyncButton(string text, Func<Task> action, bool primary = false)
    {
        var button = AsyncButton(text, action, primary);
        _engineInputs.Add(button);
        return button;
    }

    private static TextBox DetailsBox() => new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both,
        WordWrap = false, BackColor = Color.White
    };

    private static DataGridView GridView() => new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        RowHeadersVisible = false, BackgroundColor = Color.White,
        BorderStyle = BorderStyle.FixedSingle, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None,
        RowTemplate = { Height = 30 }
    };

    private static void ConfigureGrid(DataGridView grid, params (string Text, int Width)[] columns)
    {
        foreach (var (text, width) in columns)
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = text, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable
            });
    }

    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex) { ReportError(ex); }
    }

    private void ReportError(Exception ex)
    {
        SetFooter("錯誤：" + ex.Message);
        MessageBox.Show(this, ex.Message, "操作失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void SetFooter(string text) => _footer.Text = "  " + text;
    private void MarkDirty()
    {
        if (_loading) return;
        _dirty = true;
        UpdateVersion();
    }

    private void UpdateVersion() => _version.Text = $"草稿 v{_recipe.Version} / {_recipe.Id.ToString("N")[..8]}" + (_dirty ? " · 未儲存" : "");
    private Recipe Snapshot() => new(_recipe.Id, _recipe.Version, _product.Text.Trim(), _part.Text.Trim(), _tools.ToArray());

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
        LoadRecipe(wizard.RecipeResult, wizard.GoldenResult);
        MarkDirty();
        SetFooter("已建立精靈草稿，請確認參數後儲存或發佈。");
    }

    private sealed record RecipeChoice(PublishedRecipe Item)
    {
        public override string ToString() => $"{Item.Recipe.Product} / {Item.Recipe.PartNumber} · v{Item.Recipe.Version} · {Item.Recipe.Id.ToString("N")[..8]}";
    }

    private static PublishedRecipe? SelectedRecipe(ComboBox box) => (box.SelectedItem as RecipeChoice)?.Item;

    private static void FillRecipes(ComboBox box, IReadOnlyList<PublishedRecipe> items)
    {
        var previous = SelectedRecipe(box);
        box.BeginUpdate();
        try
        {
            box.Items.Clear();
            foreach (var item in items) box.Items.Add(new RecipeChoice(item));
            int match = previous is null ? -1 : items.ToList().FindIndex(x =>
                x.Recipe.Id == previous.Recipe.Id && x.Recipe.Version == previous.Recipe.Version);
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
        var item = draft ? _recipes.LoadDraft(selected.Recipe.Id)
            : _recipes.LoadPublished(selected.Recipe.Id, selected.Recipe.Version);
        LoadRecipe(item.Recipe, item.GoldenSample);
        SetFooter(draft ? "已載入草稿" : "已載入已發佈版本的編輯副本");
    }

    private PublishedRecipe StoreDraft()
    {
        var recipe = Snapshot();
        _recipes.SaveDraft(recipe, _golden);
        var saved = _recipes.LoadDraft(recipe.Id);
        _recipe = saved.Recipe;
        _dirty = false;
        UpdateVersion();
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
        var published = _recipes.Publish(recipe, _golden);
        LoadRecipe(published.Recipe, published.GoldenSample);
        RefreshRecipes();
        SetFooter($"已發佈 v{published.Recipe.Version} · {published.Hash}");
    }

    private int SelectedToolIndex() => _toolGrid.CurrentRow?.Index ?? -1;

    private void RefreshToolGrid(int selection = -1)
    {
        _toolGrid.Rows.Clear();
        for (int i = 0; i < _tools.Count; i++)
        {
            var tool = _tools[i];
            var roi = tool.Region is { } r ? $"{r.X},{r.Y} / {r.Width}×{r.Height}" : "全圖";
            _toolGrid.Rows.Add(i + 1, tool.Name, tool.Kind, tool.Enabled ? "是" : "否", roi);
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
        _engineImage.EditRegion = _job is null && index >= 0 && index < _tools.Count;
    }

    private void AddTool()
    {
        var tool = new InspectionTool(Guid.NewGuid(), $"工具 {_tools.Count + 1}", ToolKind.Bright,
            true, null, 128, 5, 0, 0, -1, AlignmentMode.Fixed, Morphology.None, 3);
        using var dialog = new ToolEditor(tool);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _tools.Add(dialog.Value);
        RefreshToolGrid(_tools.Count - 1);
        MarkDirty();
    }

    private void EditTool()
    {
        if (_job is not null) return;
        int index = SelectedToolIndex();
        if (index < 0 || index >= _tools.Count) return;
        using var dialog = new ToolEditor(_tools[index]);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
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
        UpdateBusy();
        if (_closeRequested && !IsDisposed) BeginInvoke(new Action(Close));
    }

    private void UpdateBusy()
    {
        bool idle = _job is null;
        foreach (var control in _engineInputs) control.Enabled = idle;
        foreach (var control in _productionInputs) control.Enabled = idle && _runtime.State == RuntimeState.Ready;
        _recover.Enabled = idle && _runtime.State == RuntimeState.Faulted;
        _previewStop.Enabled = !idle && _tabs.SelectedTab == _enginePage;
        _batchStop.Enabled = !idle;
        ShowSelectedRegion();
    }

    private async Task PreviewAsync()
    {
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
        if (_job is not null) return;
        var selected = SelectedRecipe(_productionRecipes) ?? throw new InvalidOperationException("請先發佈並選擇生產配方。");
        var published = _recipes.LoadPublished(selected.Recipe.Id, selected.Recipe.Version);
        string[] files;
        if (batch)
        {
            using var dialog = new FolderBrowserDialog { Description = "選擇影像資料夾（僅檢測第一層）" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            files = Directory.EnumerateFiles(dialog.SelectedPath)
                .Where(x => ImageExtensions.Contains(Path.GetExtension(x), StringComparer.OrdinalIgnoreCase))
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0) throw new InvalidOperationException("資料夾內沒有支援的影像檔案。");
        }
        else
        {
            var file = SelectImage(this);
            if (file is null) return;
            files = [file];
        }

        var serial = _serial.Text.Trim();
        var lot = _lot.Text.Trim();
        var timeout = TimeSpan.FromSeconds((double)_timeout.Value);
        await RunProductionAsync(published, files, serial, lot, timeout);
    }

    private async Task RunProductionAsync(PublishedRecipe recipe, string[] files, string serialPrefix, string lot, TimeSpan timeout)
    {
        BeginJob();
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
                _batchInfo.Text = $"執行 {i + 1}/{files.Length} · {Path.GetFileName(files[i])}";
                var fileSerial = string.IsNullOrEmpty(serialPrefix) ? Path.GetFileNameWithoutExtension(files[i])
                    : files.Length == 1 ? serialPrefix : $"{serialPrefix}-{i + 1:D6}";
                _productionImage.SetImage(null);
                using var output = await _runtime.InspectAsync(recipe, files[i], fileSerial, lot, timeout, token, persist: true, render: true);
                done++;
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
            _batchInfo.Text = $"{done}/{files.Length} · OK {ok} / NG {ng} / 錯誤 {error}";
            EndJob();
            Safe(RefreshHistory);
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
            $"配方：{record.RecipeId} / v{record.RecipeVersion}",
            $"配方 SHA-256：{record.RecipeHash}",
            $"來源：{record.Source}",
            $"影像 SHA-256：{record.SourceHash}",
            $"Request ID：{record.RequestId}",
            record.Detail, "", "檢測工具"
        };
        foreach (var tool in record.Tools)
        {
            lines.Add($"{tool.Name} | {tool.Status} | {tool.ElapsedMs:F2} ms | {tool.Detail}");
            foreach (var finding in tool.Findings)
                lines.Add($"  ROI {finding.X},{finding.Y} {finding.Width}×{finding.Height}   面積 {finding.Area}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private void RefreshHistory()
    {
        var selected = _historyGrid.CurrentRow?.Tag as InspectionRecord;
        var records = _results.Query(200);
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
        using var dialog = new SaveFileDialog { Filter = "CSV 檔案|*.csv", FileName = $"VisionPro-{DateTime.Now:yyyyMMdd-HHmmss}.csv", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _results.ExportCsv(dialog.FileName, 10000);
        SetFooter("歷史資料已匯出（最多 10,000 筆）：" + dialog.FileName);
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
        else if (!CanReplaceDraft())
        {
            _closeRequested = false;
            e.Cancel = true;
        }
        base.OnFormClosing(e);
    }
}
