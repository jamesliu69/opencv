using System;
using System.Drawing;
using System.Windows.Forms;

namespace VisionPro;

internal sealed class ToolEditor : Form
{
    private readonly TextBox _name = new();
    private readonly ComboBox _kind = Choice<ToolKind>();
    private readonly CheckBox _enabled = new() { Text = "啟用", AutoSize = true };
    private readonly ComboBox _alignment = Choice<AlignmentMode>();
    private readonly ComboBox _morphology = Choice<Morphology>();
    private readonly NumericUpDown _threshold = Number(0, 65535);
    private readonly NumericUpDown _minArea = Number(1, int.MaxValue);
    private readonly NumericUpDown _minCount = Number(0, int.MaxValue);
    private readonly NumericUpDown _maxCount = Number(-1, int.MaxValue);
    private readonly NumericUpDown _maxArea = Number(-1, int.MaxValue);
    private readonly ComboBox _kernel = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly CheckBox _wholeImage = new() { Text = "整張影像", AutoSize = true };
    private readonly NumericUpDown _x = Number(0, int.MaxValue);
    private readonly NumericUpDown _y = Number(0, int.MaxValue);
    private readonly NumericUpDown _width = Number(1, int.MaxValue);
    private readonly NumericUpDown _height = Number(1, int.MaxValue);

    public InspectionTool Value { get; private set; }

    public ToolEditor(InspectionTool tool)
    {
        Value = tool;
        Text = "檢測工具設定";
        Font = new Font("Microsoft JhengHei UI", 10);
        ClientSize = new Size(500, 675);
        MinimumSize = new Size(450, 600);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2,
            AutoScroll = true, RowCount = 0
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Add(table, "工具名稱", _name);
        Add(table, "類型", _kind);
        Add(table, "狀態", _enabled);
        Add(table, "定位方式", _alignment);
        Add(table, "亮度／差異門檻 (8/16-bit)", _threshold);
        Add(table, "最小有效面積 (px²)", _minArea);
        Add(table, "最少物件數", _minCount);
        Add(table, "最多物件數（-1 不限）", _maxCount);
        Add(table, "最大面積（-1 不限）", _maxArea);
        Add(table, "雜點／孔洞處理", _morphology);
        Add(table, "處理尺寸 (px)", _kernel);
        Add(table, "範圍", _wholeImage);
        Add(table, "ROI X", _x);
        Add(table, "ROI Y", _y);
        Add(table, "ROI 寬", _width);
        Add(table, "ROI 高", _height);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
            Height = 52, Padding = new Padding(8), WrapContents = false
        };
        var ok = new Button { Text = "確定", AutoSize = true, MinimumSize = new Size(90, 30) };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(90, 30) };
        actions.Controls.Add(ok);
        actions.Controls.Add(cancel);
        Controls.Add(table);
        Controls.Add(actions);
        AcceptButton = ok;
        CancelButton = cancel;
        ok.Click += (_, _) => Accept();
        _wholeImage.CheckedChanged += (_, _) => UpdateRegion();
        _kind.SelectedIndexChanged += (_, _) =>
        {
            _alignment.Enabled = _kind.SelectedItem is ToolKind.GoldenDifference;
            if (!_alignment.Enabled) _alignment.SelectedItem = AlignmentMode.Fixed;
        };
        _morphology.SelectedIndexChanged += (_, _) => _kernel.Enabled = (Morphology)_morphology.SelectedItem! != Morphology.None;

        _name.Text = tool.Name;
        _kind.SelectedItem = tool.Kind;
        _enabled.Checked = tool.Enabled;
        _alignment.SelectedItem = tool.Alignment;
        _threshold.Value = tool.Threshold;
        _minArea.Value = tool.MinArea;
        _minCount.Value = tool.MinCount;
        _maxCount.Value = tool.MaxCount;
        _maxArea.Value = tool.MaxItemArea;
        _morphology.SelectedItem = tool.Morphology;
        for (int i = 3; i <= 31; i += 2) _kernel.Items.Add(i);
        if (!_kernel.Items.Contains(tool.KernelSize)) _kernel.Items.Add(tool.KernelSize);
        _kernel.SelectedItem = tool.KernelSize;
        _wholeImage.Checked = tool.Region is null;
        if (tool.Region is { } region)
        {
            _x.Value = region.X; _y.Value = region.Y;
            _width.Value = region.Width; _height.Value = region.Height;
        }
        UpdateRegion();
    }

    private static ComboBox Choice<T>() where T : struct, Enum
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        foreach (var item in Enum.GetValues<T>()) box.Items.Add(item);
        return box;
    }

    private static NumericUpDown Number(int min, int max) => new()
    {
        Minimum = min, Maximum = max, Value = min, ThousandsSeparator = true, Dock = DockStyle.Fill
    };

    private static void Add(TableLayoutPanel panel, string text, Control editor)
    {
        int row = panel.RowCount++;
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        panel.Controls.Add(new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
        editor.Dock = DockStyle.Fill;
        panel.Controls.Add(editor, 1, row);
    }

    private void UpdateRegion()
    {
        _x.Enabled = _y.Enabled = _width.Enabled = _height.Enabled = !_wholeImage.Checked;
    }

    private void Accept()
    {
        if (string.IsNullOrWhiteSpace(_name.Text) ||
            (_maxCount.Value != -1 && _minCount.Value > _maxCount.Value) ||
            (_maxArea.Value != -1 && _minArea.Value > _maxArea.Value))
        {
            MessageBox.Show(this, "請輸入工具名稱，並確認最小值不大於最大值。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!_wholeImage.Checked && (_x.Value + _width.Value > int.MaxValue || _y.Value + _height.Value > int.MaxValue))
        {
            MessageBox.Show(this, "ROI 座標超出有效範圍。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var region = _wholeImage.Checked ? (Roi?)null : new Roi((int)_x.Value, (int)_y.Value, (int)_width.Value, (int)_height.Value);
        Value = new InspectionTool(Value.Id, _name.Text.Trim(), (ToolKind)_kind.SelectedItem!,
            _enabled.Checked, region, (int)_threshold.Value, (int)_minArea.Value,
            (int)_minCount.Value, (int)_maxCount.Value, (int)_maxArea.Value,
            (AlignmentMode)_alignment.SelectedItem!, (Morphology)_morphology.SelectedItem!, (int)_kernel.SelectedItem!);
        DialogResult = DialogResult.OK;
    }
}
