#nullable enable
using System.ComponentModel;

namespace VisionPro;

partial class MaintenanceDialog
{
    private IContainer? components;
    private TableLayoutPanel _layout = null!;
    private Label _hint = null!, _auditProtectionLabel = null!, _status = null!;
    private TextBox _auditProtectionStatus = null!;
    private FlowLayoutPanel _actions = null!;
    private Button _refresh = null!, _compact = null!, _close = null!;
    private System.Windows.Forms.Timer _authorizationTimer = null!;

    private void InitializeComponent()
    {
        components = new Container();
        var resources = new ComponentResourceManager(typeof(MaintenanceDialog));
        _layout = new TableLayoutPanel();
        _hint = new Label();
        _auditProtectionLabel = new Label();
        _status = new Label();
        _auditProtectionStatus = new TextBox();
        _actions = new FlowLayoutPanel();
        _refresh = new Button();
        _compact = new Button();
        _close = new Button();
        _authorizationTimer = new System.Windows.Forms.Timer(components);
        SuspendLayout();
        _layout.Name = "_layout";
        _layout.Dock = DockStyle.Fill;
        _layout.Padding = new Padding(12);
        _layout.ColumnCount = 1;
        _layout.RowCount = 5;
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _hint.Name = "_hint";
        resources.ApplyResources(_hint, "_hint");
        _hint.AutoSize = true;
        _hint.Dock = DockStyle.Fill;
        _auditProtectionLabel.Name = "_auditProtectionLabel";
        resources.ApplyResources(_auditProtectionLabel, "_auditProtectionLabel");
        _auditProtectionLabel.AutoSize = true;
        _auditProtectionStatus.Name = "_auditProtectionStatus";
        _auditProtectionStatus.Dock = DockStyle.Fill;
        _auditProtectionStatus.Multiline = true;
        _auditProtectionStatus.ReadOnly = true;
        _auditProtectionStatus.ScrollBars = ScrollBars.Vertical;
        _status.Name = "_status";
        resources.ApplyResources(_status, "_status");
        _status.AutoSize = true;
        _status.Dock = DockStyle.Fill;
        _actions.Name = "_actions";
        _actions.Dock = DockStyle.Fill;
        _actions.AutoSize = true;
        _actions.FlowDirection = FlowDirection.RightToLeft;
        _refresh.Name = "_refresh";
        _compact.Name = "_compact";
        _close.Name = "_close";
        resources.ApplyResources(_refresh, "_refresh");
        resources.ApplyResources(_compact, "_compact");
        resources.ApplyResources(_close, "_close");
        _refresh.AutoSize = _compact.AutoSize = _close.AutoSize = true;
        _actions.Controls.AddRange(new Control[] { _close, _compact, _refresh });
        _layout.Controls.Add(_hint, 0, 0);
        _layout.Controls.Add(_auditProtectionLabel, 0, 1);
        _layout.Controls.Add(_auditProtectionStatus, 0, 2);
        _layout.Controls.Add(_status, 0, 3);
        _layout.Controls.Add(_actions, 0, 4);
        _refresh.Click += RefreshClicked;
        _compact.Click += CompactClicked;
        _close.Click += CloseClicked;
        _authorizationTimer.Interval = 1000;
        _authorizationTimer.Tick += AuthorizationTick;
        Controls.Add(_layout);
        resources.ApplyResources(this, "$this");
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Font = new Font("Microsoft JhengHei UI", 9F);
        ClientSize = new Size(700, 340);
        MinimumSize = new Size(520, 300);
        Name = "MaintenanceDialog";
        StartPosition = FormStartPosition.CenterParent;
        ResumeLayout(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) components?.Dispose();
        base.Dispose(disposing);
    }
}