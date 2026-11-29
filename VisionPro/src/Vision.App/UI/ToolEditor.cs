using System;
using System.Drawing;
using System.Windows.Forms;

namespace VisionPro;

internal sealed partial class ToolEditor : Form
{

    private readonly Dictionary<Control, (Label Label, int Row)> _rows = [];

    public InspectionTool Value { get; private set; }

    /// <summary>以指定工具初始化編輯器；建立參數列與選項清單，並依工具種類顯示適用欄位。</summary>
    public ToolEditor(InspectionTool tool)
    {
        Value = tool;
        InitializeComponent();
        DialogSizing.FitToWorkingArea(this);
        _rows.Add(_name, (_nameLabel, 0));
        _rows.Add(_kind, (_kindLabel, 1));
        _rows.Add(_enabled, (_enabledLabel, 2));
        _rows.Add(_alignment, (_alignmentLabel, 3));
        _rows.Add(_threshold, (_thresholdLabel, 4));
        _rows.Add(_minArea, (_minAreaLabel, 5));
        _rows.Add(_minCount, (_minCountLabel, 6));
        _rows.Add(_maxCount, (_maxCountLabel, 7));
        _rows.Add(_maxArea, (_maxAreaLabel, 8));
        _rows.Add(_morphology, (_morphologyLabel, 9));
        _rows.Add(_kernel, (_kernelLabel, 10));
        _rows.Add(_qualityDepth, (_qualityDepthLabel, 11));
        _rows.Add(_minMean, (_minMeanLabel, 12));
        _rows.Add(_maxMean, (_maxMeanLabel, 13));
        _rows.Add(_minContrast, (_minContrastLabel, 14));
        _rows.Add(_minFocus, (_minFocusLabel, 15));
        _rows.Add(_minDecoded, (_minDecodedLabel, 16));
        _rows.Add(_maxDecoded, (_maxDecodedLabel, 17));
        _rows.Add(_expectedText, (_expectedTextLabel, 18));
        _rows.Add(_referenceX, (_referenceXLabel, 19));
        _rows.Add(_referenceY, (_referenceYLabel, 20));
        _rows.Add(_referenceWidth, (_referenceWidthLabel, 21));
        _rows.Add(_referenceHeight, (_referenceHeightLabel, 22));
        _rows.Add(_matchScore, (_matchScoreLabel, 23));
        _rows.Add(_peakGap, (_peakGapLabel, 24));
        _rows.Add(_caliperAxis, (_caliperAxisLabel, 25));
        _rows.Add(_edgePolarity, (_edgePolarityLabel, 26));
        _rows.Add(_minimumGradient, (_minimumGradientLabel, 27));
        _rows.Add(_measurePair, (_measurePairLabel, 28));
        _rows.Add(_minimumPx, (_minimumPxLabel, 29));
        _rows.Add(_maximumPx, (_maximumPxLabel, 30));
        _rows.Add(_wholeImage, (_wholeImageLabel, 31));
        _rows.Add(_x, (_xLabel, 32));
        _rows.Add(_y, (_yLabel, 33));
        _rows.Add(_width, (_widthLabel, 34));
        _rows.Add(_height, (_heightLabel, 35));
        FillChoice<ToolKind>(_kind);
        FillChoice<AlignmentMode>(_alignment);
        FillChoice<Morphology>(_morphology);
        FillChoice<CaliperAxis>(_caliperAxis);
        FillChoice<EdgePolarity>(_edgePolarity);
        _ok.Click += (_, _) => Accept();
        _wholeImage.CheckedChanged += (_, _) => UpdateRegion();
        _kind.SelectedIndexChanged += (_, _) => UpdateKind();
        _morphology.SelectedIndexChanged += (_, _) => _kernel.Enabled = _morphology.SelectedItem is not Morphology.None;
        _qualityDepth.Items.AddRange([8, 16]);
        _qualityDepth.SelectedIndexChanged += (_, _) =>
        {
            decimal max = _qualityDepth.SelectedItem is 16 ? 65535 : 255;
            _minMean.Maximum = max;
            _maxMean.Maximum = max;
            _maxMean.Value = max;
            _minContrast.Maximum = max;
        };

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
        var q = tool.Quality ?? new QualityLimits(8, 0, 255, 0, 0);
        _qualityDepth.SelectedItem = q.BitDepth;
        _minMean.Value = (decimal)q.MinMean;
        _maxMean.Value = (decimal)q.MaxMean;
        _minContrast.Value = (decimal)q.MinStdDev;
        _minFocus.Value = (decimal)q.MinLaplacianVariance;
        var qr = tool.Qr ?? new QrLimits(1, 1, "");
        _minDecoded.Value = qr.MinDecoded;
        _maxDecoded.Value = qr.MaxDecoded;
        _expectedText.Text = qr.ExpectedText;
        var template = tool.Template ?? new TemplateLimits(new Roi(0, 0, 16, 16), .8, .05);
        _referenceX.Value = template.ReferenceRegion.X;
        _referenceY.Value = template.ReferenceRegion.Y;
        _referenceWidth.Value = template.ReferenceRegion.Width;
        _referenceHeight.Value = template.ReferenceRegion.Height;
        _matchScore.Value = (decimal)template.MinimumScore;
        _peakGap.Value = (decimal)template.MinimumPeakGap;
        _matchScore.Increment = _peakGap.Increment = .01m;
        var caliper = tool.Caliper ?? new CaliperLimits(CaliperAxis.Horizontal, EdgePolarity.Rising, 20, true, 1, 100);
        _caliperAxis.SelectedItem = caliper.Axis;
        _edgePolarity.SelectedItem = caliper.FirstPolarity;
        _minimumGradient.Value = (decimal)caliper.MinimumGradient;
        _measurePair.Checked = caliper.MeasurePair;
        _minimumPx.Value = (decimal)caliper.MinimumPx;
        _maximumPx.Value = (decimal)caliper.MaximumPx;
        _wholeImage.Checked = tool.Region is null;
        if (tool.Region is { } region)
        {
            _x.Value = region.X; _y.Value = region.Y;
            _width.Value = region.Width; _height.Value = region.Height;
        }
        UpdateRegion();
        UpdateKind();
    }

    private static void FillChoice<T>(ComboBox box) where T : struct, Enum
    {
        foreach (var item in Enum.GetValues<T>()) box.Items.Add(item);
        box.FormattingEnabled = true;
        box.Format += (_, e) => e.Value = e.ListItem switch
        {
            ToolKind kind => DisplayKind(kind),
            AlignmentMode.Fixed => "固定位置",
            AlignmentMode.Translation => "平移配準",
            Morphology.None => "不處理",
            Morphology.Open => "去除雜點",
            Morphology.Close => "填補孔洞",
            CaliperAxis.Horizontal => "水平（沿 X）",
            CaliperAxis.Vertical => "垂直（沿 Y）",
            EdgePolarity.Rising => "暗 → 亮",
            EdgePolarity.Falling => "亮 → 暗",
            _ => e.ListItem?.ToString()
        };
    }

    internal static string DisplayKind(ToolKind kind) => kind switch
    {
        ToolKind.Bright => "亮區／亮點",
        ToolKind.Dark => "暗區／暗點",
        ToolKind.GoldenDifference => "標準樣本差異",
        ToolKind.ImageQuality => "影像品質",
        ToolKind.QrCode => "QR 辨識",
        ToolKind.TemplateLocation => "模板定位",
        ToolKind.Caliper => "像素邊緣量測",
        _ => kind.ToString()
    };

    private void ShowFields(bool visible, params Control[] controls)
    {
        foreach (var control in controls)
        {
            var row = _rows[control];
            row.Label.Visible = control.Visible = visible;
            _table.RowStyles[row.Row].Height = visible ? 34 : 0;
        }
    }

    private void UpdateKind()
    {
        bool quality = _kind.SelectedItem is ToolKind.ImageQuality;
        bool qr = _kind.SelectedItem is ToolKind.QrCode;
        bool template = _kind.SelectedItem is ToolKind.TemplateLocation;
        bool caliper = _kind.SelectedItem is ToolKind.Caliper;
        bool blob = _kind.SelectedItem is ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference;
        ShowFields(blob, _threshold, _minArea, _minCount, _maxCount, _maxArea, _morphology, _kernel);
        ShowFields(_kind.SelectedItem is ToolKind.GoldenDifference, _alignment);
        ShowFields(quality, _qualityDepth, _minMean, _maxMean, _minContrast, _minFocus);
        ShowFields(qr, _minDecoded, _maxDecoded, _expectedText);
        ShowFields(template, _referenceX, _referenceY, _referenceWidth, _referenceHeight, _matchScore, _peakGap);
        ShowFields(caliper, _caliperAxis, _edgePolarity, _minimumGradient, _measurePair, _minimumPx, _maximumPx);
        if (_kind.SelectedItem is not ToolKind.GoldenDifference) _alignment.SelectedItem = AlignmentMode.Fixed;
    }

    private void UpdateRegion()
    {
        _x.Enabled = _y.Enabled = _width.Enabled = _height.Enabled = !_wholeImage.Checked;
    }

    private void Accept()
    {
        var kind = (ToolKind)_kind.SelectedItem!;
        bool blob = kind is ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference;
        if (string.IsNullOrWhiteSpace(_name.Text) ||
            (blob && ((_maxCount.Value != -1 && _minCount.Value > _maxCount.Value) ||
            (_maxArea.Value != -1 && _minArea.Value > _maxArea.Value))) ||
            (kind == ToolKind.ImageQuality && _minMean.Value > _maxMean.Value) ||
            (kind == ToolKind.QrCode && _maxDecoded.Value != -1 && _minDecoded.Value > _maxDecoded.Value))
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
        var updated = new InspectionTool(Value.Id, _name.Text.Trim(), kind,
            _enabled.Checked, region, blob ? (int)_threshold.Value : 0, blob ? (int)_minArea.Value : 1,
            blob ? (int)_minCount.Value : 0, blob ? (int)_maxCount.Value : -1, blob ? (int)_maxArea.Value : -1,
            (AlignmentMode)_alignment.SelectedItem!, blob ? (Morphology)_morphology.SelectedItem! : Morphology.None, (int)_kernel.SelectedItem!)
        {
            Quality = kind == ToolKind.ImageQuality ? new QualityLimits((int)_qualityDepth.SelectedItem!,
                (double)_minMean.Value, (double)_maxMean.Value, (double)_minContrast.Value, (double)_minFocus.Value) : null,
            Qr = kind == ToolKind.QrCode ? new QrLimits((int)_minDecoded.Value,
                (int)_maxDecoded.Value, _expectedText.Text) : null,
            Template = kind == ToolKind.TemplateLocation ? new TemplateLimits(
                new Roi((int)_referenceX.Value, (int)_referenceY.Value, (int)_referenceWidth.Value, (int)_referenceHeight.Value),
                (double)_matchScore.Value, (double)_peakGap.Value) : null,
            Caliper = kind == ToolKind.Caliper ? new CaliperLimits((CaliperAxis)_caliperAxis.SelectedItem!,
                (EdgePolarity)_edgePolarity.SelectedItem!, (double)_minimumGradient.Value, _measurePair.Checked,
                (double)_minimumPx.Value, (double)_maximumPx.Value) : null
        };
        try { RecipeRepository.Validate(new Recipe(Guid.NewGuid(), 1, "工具驗證", "", [updated]), null, false); }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Value = updated;
        DialogResult = DialogResult.OK;
    }
}
