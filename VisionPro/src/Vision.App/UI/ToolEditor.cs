using System.Windows.Forms;

namespace VisionPro;

/// <summary>以對話框承載共用固定工具編輯器，保留原工具設定入口。</summary>
internal sealed partial class ToolEditor : Form
{
    /// <summary>回傳共用編輯器最後通過驗證的工具。</summary>
    public InspectionTool Value => _inspector.Value!;
    /// <summary>回傳共用編輯器目前選取的 ROI 索引。</summary>
    internal int SelectedRegionIndex => _inspector.SelectedRegionIndex;

    /// <summary>綁定工具與權限並將共用編輯器結果轉成對話框結果。</summary>
    public ToolEditor(InspectionTool tool, string? dataRoot = null, string? actor = null, Func<bool>? authorized = null,
        int selectedRegionIndex = 0, Func<bool>? confirmSingleRegion = null)
    {
        InitializeComponent();
        _inspector.Bind(tool, dataRoot, actor, authorized, selectedRegionIndex, confirmSingleRegion);
        _inspector.Applied += (_, _) => DialogResult = DialogResult.OK;
        _inspector.Cancelled += (_, _) => DialogResult = DialogResult.Cancel;
        AcceptButton = _inspector.ApplyButton;
        CancelButton = _inspector.CancelButton;
        DialogSizing.FitToWorkingArea(this);
    }

    /// <summary>沿用工程檢查器的工具種類顯示名稱。</summary>
    internal static string DisplayKind(ToolKind kind) => ToolInspector.DisplayKind(kind);

    /// <summary>供既有對話框驗證入口套用同一份欄位解析與 Recipe 驗證。</summary>
    private void Accept()
    {
        if (_inspector.TryApply(out string? error)) DialogResult = DialogResult.OK;
        else MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>驗證複合量測經由共用編輯器的完整參數往返。</summary>
    internal static void VerifyCompositeEditors()
    {
        var tool = new InspectionTool(Guid.NewGuid(), "UI composite", ToolKind.EdgePairMeasurement, true,
            new Roi(10, 5, 20, 30), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3)
        {
            Advanced = new(AdvancedMetric.MinimumDistance, false, 4, 3.9, 4.1),
            Composite = new(true, .01, new(new Roi(30, 5, 20, 30), CaliperAxis.Horizontal,
                EdgePolarity.Rising, CaliperAxis.Horizontal, EdgePolarity.Falling, 20, 6))
        };
        var fixtures = new[]
        {
            tool,
            tool with { Kind = ToolKind.RingMeasurement, Threshold = 128, MinArea = 10,
                Advanced = new(AdvancedMetric.InnerDiameter, false, 20, 19, 21), Composite = new(false, 1, null) },
            tool with { Kind = ToolKind.ContourArea, Threshold = 128, MinArea = 10,
                Advanced = new(AdvancedMetric.ContourArea, false, 23.2, 23.1, 23.3), Composite = new(true, 0, null) }
        };
        foreach (var fixture in fixtures)
        {
            using var editor = new ToolEditor(fixture);
            editor.CreateControl();
            editor.Accept();
            if (editor.DialogResult != DialogResult.OK || editor.Value != fixture)
                throw new InvalidDataException("複合量測固定編輯器未完整往返設定：" + fixture.Kind);
        }
    }

    /// <summary>驗證定位工具的中心位置允收參數往返。</summary>
    internal static void VerifyPositionEditors()
    {
        var tool = new InspectionTool(Guid.NewGuid(), "UI position", ToolKind.TemplateLocation, true,
            new Roi(0, 0, 100, 100), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3)
        {
            Template = new TemplateLimits(new Roi(10, 10, 20, 20), .9, .05),
            Position = new PositionAcceptance(19.5, 19.5, 1.25, 2.5)
        };
        using var editor = new ToolEditor(tool);
        editor.CreateControl();
        editor.Accept();
        if (editor.DialogResult != DialogResult.OK || editor.Value != tool)
            throw new InvalidDataException("中心位置允收固定編輯器未完整往返設定。");
    }

    /// <summary>驗證配準參數及共用窄版檢查器的載入與套用行為。</summary>
    internal static void VerifyRegistrationEditor()
    {
        ToolInspector.VerifyBindings();
        var tool = new InspectionTool(Guid.NewGuid(), "UI registration", ToolKind.Registration, true,
            new Roi(20, 16, 150, 128), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3)
        {
            Registration = new RegistrationLimits(RegistrationMode.EccAffine, 12, .85, .05, .35, 3.5)
        };
        using var editor = new ToolEditor(tool);
        editor.CreateControl();
        editor.Accept();
        if (editor.DialogResult != DialogResult.OK || editor.Value != tool)
            throw new InvalidDataException("影像配準固定編輯器未完整往返設定。");
    }
}
