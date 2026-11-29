using System.Drawing;
using System.Windows.Forms;

namespace VisionPro.UI;

partial class UserManagementDialog
{
    private System.Windows.Forms.Timer timer = null!;
    private DataGridView grid = null!;
    private DataGridViewTextBoxColumn userColumn = null!;
    private DataGridViewTextBoxColumn roleColumn = null!;
    private DataGridViewTextBoxColumn enabledColumn = null!;
    private DataGridViewTextBoxColumn lockedColumn = null!;
    private FlowLayoutPanel buttons = null!;
    private Button add = null!;
    private Button enable = null!;
    private Button reset = null!;
    private Button close = null!;

    private void InitializeComponent()
    {
        var resources = new System.ComponentModel.ComponentResourceManager(typeof(UserManagementDialog));
        timer = new System.Windows.Forms.Timer();
        grid = new DataGridView();
        userColumn = new DataGridViewTextBoxColumn();
        roleColumn = new DataGridViewTextBoxColumn();
        enabledColumn = new DataGridViewTextBoxColumn();
        lockedColumn = new DataGridViewTextBoxColumn();
        buttons = new FlowLayoutPanel();
        add = new Button();
        enable = new Button();
        reset = new Button();
        close = new Button();
        ((System.ComponentModel.ISupportInitialize)grid).BeginInit();
        buttons.SuspendLayout();
        SuspendLayout();
        timer.Interval = 1000;
        grid.Name = "grid";
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.RowHeadersVisible = false;
        userColumn.Name = "User";
        roleColumn.Name = "Role";
        enabledColumn.Name = "Enabled";
        lockedColumn.Name = "Locked";
        resources.ApplyResources(userColumn, "userColumn");
        resources.ApplyResources(roleColumn, "roleColumn");
        resources.ApplyResources(enabledColumn, "enabledColumn");
        resources.ApplyResources(lockedColumn, "lockedColumn");
        grid.Columns.AddRange(new DataGridViewColumn[] { userColumn, roleColumn, enabledColumn, lockedColumn });
        buttons.Name = "buttons";
        buttons.Dock = DockStyle.Bottom;
        buttons.Height = 58;
        buttons.Padding = new Padding(10);
        buttons.WrapContents = false;
        add.Name = "add";
        add.AutoSize = true;
        add.MinimumSize = new Size(88, 32);
        resources.ApplyResources(add, "add");
        enable.Name = "enable";
        enable.AutoSize = true;
        enable.MinimumSize = new Size(88, 32);
        resources.ApplyResources(enable, "enable");
        reset.Name = "reset";
        reset.AutoSize = true;
        reset.MinimumSize = new Size(88, 32);
        resources.ApplyResources(reset, "reset");
        close.Name = "close";
        close.AutoSize = true;
        close.MinimumSize = new Size(88, 32);
        resources.ApplyResources(close, "close");
        close.DialogResult = DialogResult.Cancel;
        buttons.Controls.AddRange(new Control[] { add, enable, reset, close });
        resources.ApplyResources(this, "$this");
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Microsoft JhengHei UI", 10F);
        ClientSize = new Size(740, 420);
        MinimumSize = new Size(600, 350);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        Name = "UserManagementDialog";
        Controls.Add(grid);
        Controls.Add(buttons);
        CancelButton = close;
        ((System.ComponentModel.ISupportInitialize)grid).EndInit();
        buttons.ResumeLayout(false);
        ResumeLayout(false);
    }
}
