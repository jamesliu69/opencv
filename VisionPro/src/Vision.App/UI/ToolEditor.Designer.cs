using System.Drawing;
using System.Windows.Forms;

namespace VisionPro;

partial class ToolEditor
{
    private ToolInspector _inspector = null!;

    private void InitializeComponent()
    {
        var resources = new System.ComponentModel.ComponentResourceManager(typeof(ToolEditor));
        _inspector = new ToolInspector();
        SuspendLayout();
        _inspector.Dock = DockStyle.Fill;
        _inspector.Compact = false;
        _inspector.Name = "_inspector";
        _inspector.TabIndex = 0;
        resources.ApplyResources(this, "$this");
        Font = new Font("Microsoft JhengHei UI", 9F);
        BackColor = Color.FromArgb(29, 31, 36);
        ForeColor = Color.FromArgb(226, 230, 236);
        ClientSize = new Size(620, 720);
        MinimumSize = new Size(450, 600);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        Controls.Add(_inspector);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Name = "ToolEditor";
        ResumeLayout(false);
    }
}
