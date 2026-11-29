#nullable enable
namespace VisionPro.UI;

partial class LogViewer
{
    private System.ComponentModel.IContainer? components;
    private TableLayoutPanel _layout = null!;
    private FlowLayoutPanel _filters = null!;
    private Label _categoryLabel = null!, _fromLabel = null!, _toLabel = null!, _keywordLabel = null!, _status = null!;
    private ComboBox _category = null!;
    private DateTimePicker _from = null!, _to = null!;
    private TextBox _keyword = null!, _details = null!;
    private Button _searchButton = null!, _cancelButton = null!;
    private SplitContainer _split = null!;
    private DataGridView _results = null!;
    private DataGridViewTextBoxColumn _timeColumn = null!, _levelColumn = null!, _messageColumn = null!;
    private System.Windows.Forms.Timer _authorizationTimer = null!;

    protected override void Dispose(bool disposing)
    {
        if (disposing) components?.Dispose();
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        var resources = new System.ComponentModel.ComponentResourceManager(typeof(LogViewer));
        _layout = new TableLayoutPanel();
        _filters = new FlowLayoutPanel();
        _categoryLabel = new Label(); _fromLabel = new Label(); _toLabel = new Label(); _keywordLabel = new Label();
        _status = new Label(); _category = new ComboBox(); _from = new DateTimePicker(); _to = new DateTimePicker();
        _keyword = new TextBox(); _details = new TextBox(); _searchButton = new Button(); _cancelButton = new Button();
        _split = new SplitContainer(); _results = new DataGridView();
        _timeColumn = new DataGridViewTextBoxColumn(); _levelColumn = new DataGridViewTextBoxColumn(); _messageColumn = new DataGridViewTextBoxColumn();
        _authorizationTimer = new System.Windows.Forms.Timer(components);
        SuspendLayout();
        _layout.SuspendLayout(); _filters.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)_split).BeginInit(); _split.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)_results).BeginInit();
        _layout.Name = "_layout"; _layout.Dock = DockStyle.Fill; _layout.ColumnCount = 1; _layout.RowCount = 3;
        _layout.Padding = new Padding(10);
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _filters.Name = "_filters"; _filters.Dock = DockStyle.Fill; _filters.AutoSize = true; _filters.WrapContents = true;
        _categoryLabel.Name = "_categoryLabel"; _categoryLabel.AutoSize = true; _categoryLabel.Margin = new Padding(3, 8, 3, 3);
        resources.ApplyResources(_categoryLabel, "_categoryLabel");
        _fromLabel.Name = "_fromLabel"; _fromLabel.AutoSize = true; _fromLabel.Margin = new Padding(3, 8, 3, 3);
        resources.ApplyResources(_fromLabel, "_fromLabel");
        _toLabel.Name = "_toLabel"; _toLabel.AutoSize = true; _toLabel.Margin = new Padding(3, 8, 3, 3);
        resources.ApplyResources(_toLabel, "_toLabel");
        _keywordLabel.Name = "_keywordLabel"; _keywordLabel.AutoSize = true; _keywordLabel.Margin = new Padding(3, 8, 3, 3);
        resources.ApplyResources(_keywordLabel, "_keywordLabel");
        _category.Name = "_category"; _category.DropDownStyle = ComboBoxStyle.DropDownList; _category.Width = 135;
        _from.Name = "_from"; _from.Format = DateTimePickerFormat.Short; _from.Width = 120;
        _to.Name = "_to"; _to.Format = DateTimePickerFormat.Short; _to.Width = 120;
        _keyword.Name = "_keyword"; _keyword.Width = 180; _keyword.MaxLength = 512;
        _searchButton.Name = "_searchButton"; _searchButton.AutoSize = true; resources.ApplyResources(_searchButton, "_searchButton");
        _cancelButton.Name = "_cancelButton"; _cancelButton.AutoSize = true; _cancelButton.Enabled = false; resources.ApplyResources(_cancelButton, "_cancelButton");
        _filters.Controls.AddRange([_categoryLabel, _category, _fromLabel, _from, _toLabel, _to, _keywordLabel, _keyword, _searchButton, _cancelButton]);
        _split.Name = "_split"; _split.Dock = DockStyle.Fill; _split.Orientation = Orientation.Horizontal; _split.Size = new Size(1000, 500);
        _split.SplitterDistance = 300; _split.Panel1MinSize = 100; _split.Panel2MinSize = 100;
        _results.Name = "_results"; _results.Dock = DockStyle.Fill; _results.ReadOnly = true;
        _results.AllowUserToAddRows = false; _results.AllowUserToDeleteRows = false; _results.MultiSelect = false;
        _results.SelectionMode = DataGridViewSelectionMode.FullRowSelect; _results.RowHeadersVisible = false;
        _timeColumn.Name = "_timeColumn"; _timeColumn.Width = 190; resources.ApplyResources(_timeColumn, "_timeColumn");
        _levelColumn.Name = "_levelColumn"; _levelColumn.Width = 70; resources.ApplyResources(_levelColumn, "_levelColumn");
        _messageColumn.Name = "_messageColumn"; _messageColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill; resources.ApplyResources(_messageColumn, "_messageColumn");
        _results.Columns.AddRange([_timeColumn, _levelColumn, _messageColumn]);
        _details.Name = "_details"; _details.Dock = DockStyle.Fill; _details.Multiline = true; _details.ReadOnly = true;
        _details.ScrollBars = ScrollBars.Both; _details.WordWrap = false;
        _split.Panel1.Controls.Add(_results); _split.Panel2.Controls.Add(_details);
        _status.Name = "_status"; _status.AutoSize = true; _status.Dock = DockStyle.Fill; _status.Padding = new Padding(3, 5, 3, 5);
        resources.ApplyResources(_status, "_status");
        _layout.Controls.Add(_filters, 0, 0); _layout.Controls.Add(_split, 0, 1); _layout.Controls.Add(_status, 0, 2);
        _authorizationTimer.Interval = 1000; _authorizationTimer.Tick += Authorization_Tick;
        _searchButton.Click += Search_Click; _cancelButton.Click += Cancel_Click; _results.SelectionChanged += Results_SelectionChanged;
        AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1080, 650); MinimumSize = new Size(760, 450); StartPosition = FormStartPosition.CenterParent;
        resources.ApplyResources(this, "$this"); Controls.Add(_layout); Name = "LogViewer";
        ((System.ComponentModel.ISupportInitialize)_results).EndInit(); _split.ResumeLayout(false);
        ((System.ComponentModel.ISupportInitialize)_split).EndInit(); _filters.ResumeLayout(false); _filters.PerformLayout();
        _layout.ResumeLayout(false); _layout.PerformLayout(); ResumeLayout(false);
    }
}
