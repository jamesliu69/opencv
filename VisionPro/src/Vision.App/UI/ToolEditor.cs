using System;
using System.Drawing;
using System.Windows.Forms;

namespace VisionPro;

/// <summary>編輯工具參數及有序 ROI 清單，並回傳已驗證的工具快照。</summary>
internal sealed partial class ToolEditor : Form
{

    private readonly Dictionary<Control, (Label Label, int Row)> _rows = [];
    /// <summary>依目前清單順序保存編輯中的 ROI，未保存前不修改來源工具。</summary>
    private readonly List<Roi> _regions = [];
    /// <summary>指出清單中目前與座標欄位同步的 ROI 索引。</summary>
    private int _activeRegionIndex = -1;
    /// <summary>載入或重建清單時抑制事件對編輯資料的回寫。</summary>
    private bool _updatingRegions;
    /// <summary>保存編輯期間最近一次接受的工具類型，以便使用者拒絕單 ROI 限制時還原選項。</summary>
    private ToolKind _previousKind;
    /// <summary>提供多 ROI 切換至單 ROI 工具類型時的確認回應；未注入時使用 Warning Yes/No 對話框。</summary>
    private readonly Func<bool>? _confirmSingleRegion;
    /// <summary>避免拒絕切換時還原 ComboBox 觸發第二次確認。</summary>
    private bool _restoringKind;

    public InspectionTool Value { get; private set; }
    /// <summary>回傳目前選取 ROI 的索引；尚無 ROI 時為 -1。</summary>
    internal int SelectedRegionIndex => _activeRegionIndex;

    /// <summary>載入工具 ROI 清單及選取索引，並依工具種類顯示欄位與處理單 ROI 類型轉換。</summary>
    public ToolEditor(InspectionTool tool, int selectedRegionIndex = 0, Func<bool>? confirmSingleRegion = null)
    {
        Value = tool;
        _previousKind = tool.Kind;
        _confirmSingleRegion = confirmSingleRegion;
        InitializeComponent();
        _regionList.AccessibleName = _regionsLabel.Text;
        _x.AccessibleName = _xLabel.Text;
        _y.AccessibleName = _yLabel.Text;
        _width.AccessibleName = _widthLabel.Text;
        _height.AccessibleName = _heightLabel.Text;
        _addRegionButton.AccessibleName = _addRegionButton.Text;
        _removeRegionButton.AccessibleName = _removeRegionButton.Text;
        _moveRegionUpButton.AccessibleName = _moveRegionUpButton.Text;
        _moveRegionDownButton.AccessibleName = _moveRegionDownButton.Text;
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
        _wholeImage.CheckedChanged += (_, _) => WholeImageChanged();
        _kind.SelectedIndexChanged += (_, _) => KindSelectionChanged();
        _morphology.SelectedIndexChanged += (_, _) => _kernel.Enabled = _morphology.SelectedItem is not Morphology.None;
        _regionList.SelectedIndexChanged += (_, _) => RegionSelectionChanged();
        _addRegionButton.Click += (_, _) => AddRegion();
        _removeRegionButton.Click += (_, _) => RemoveRegion();
        _moveRegionUpButton.Click += (_, _) => MoveRegion(-1);
        _moveRegionDownButton.Click += (_, _) => MoveRegion(1);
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
        _regions.AddRange(tool.Regions ?? (tool.Region is { } region ? [region] : []));
        int initialRegionIndex = _regions.Count == 0 ? -1 :
            selectedRegionIndex >= 0 && selectedRegionIndex < _regions.Count ? selectedRegionIndex : 0;
        _updatingRegions = true;
        try
        {
            _wholeImage.Checked = _regions.Count == 0;
            RefreshRegionList(initialRegionIndex);
            if (initialRegionIndex >= 0) LoadRegionFields(_regions[initialRegionIndex]);
        }
        finally { _updatingRegions = false; }
        UpdateRegion();
        UpdateKind();
    }

    /// <summary>切換工具種類時，對不支援多 ROI 的類型確認是否只保留目前選取項。</summary>
    private void KindSelectionChanged()
    {
        if (_kind.SelectedItem is not ToolKind kind) return;
        if (_restoringKind)
        {
            UpdateKind();
            UpdateRegion();
            return;
        }
        if ((kind is ToolKind.Caliper or ToolKind.TemplateLocation) && _regions.Count > 1)
        {
            bool keepSelectedRegion = _confirmSingleRegion?.Invoke() ??
                MessageBox.Show(this,
                    "此工具類型僅支援單一 ROI。要保留目前選取的 ROI 並移除其餘 ROI 嗎？",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1)
                == DialogResult.Yes;
            if (!keepSelectedRegion)
            {
                _restoringKind = true;
                try { _kind.SelectedItem = _previousKind; }
                finally { _restoringKind = false; }
                UpdateKind();
                UpdateRegion();
                return;
            }

            CommitActiveRegion();
            int selectedIndex = _activeRegionIndex >= 0 && _activeRegionIndex < _regions.Count
                ? _activeRegionIndex : 0;
            Roi selectedRegion = _regions[selectedIndex];
            _regions.Clear();
            _regions.Add(selectedRegion);
            _updatingRegions = true;
            try { _wholeImage.Checked = false; }
            finally { _updatingRegions = false; }
            RefreshRegionList(0);
            LoadRegionFields(selectedRegion);
        }
        _previousKind = kind;
        UpdateKind();
        UpdateRegion();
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
            _table.RowStyles[row.Row].Height = visible ? 30 : 0;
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

    /// <summary>依全圖模式與清單選取狀態更新 ROI 欄位及清單操作按鈕。</summary>
    private void UpdateRegion()
    {
        bool selected = !_wholeImage.Checked && _activeRegionIndex >= 0;
        _x.Enabled = _y.Enabled = _width.Enabled = _height.Enabled = selected;
        _regionList.Enabled = !_wholeImage.Checked;
        bool supportsMultipleRegions = _kind.SelectedItem is not
            (ToolKind.Caliper or ToolKind.TemplateLocation);
        _addRegionButton.Enabled = supportsMultipleRegions && _regions.Count < 64;
        _removeRegionButton.Enabled = _moveRegionUpButton.Enabled = _moveRegionDownButton.Enabled = selected;
        if (selected)
        {
            _moveRegionUpButton.Enabled &= _activeRegionIndex > 0;
            _moveRegionDownButton.Enabled &= _activeRegionIndex < _regions.Count - 1;
        }
    }

    /// <summary>切換全圖範圍時清空 ROI，或建立一個可編輯的新區域。</summary>
    private void WholeImageChanged()
    {
        if (_updatingRegions) return;
        if (_wholeImage.Checked)
        {
            _regions.Clear();
            _activeRegionIndex = -1;
            RefreshRegionList(-1);
        }
        else if (_regions.Count == 0)
        {
            _regions.Add(ReadRegionFields());
            RefreshRegionList(0);
        }
        UpdateRegion();
    }

    /// <summary>提交目前欄位後切換清單選取，並載入新選取 ROI 的座標。</summary>
    private void RegionSelectionChanged()
    {
        if (_updatingRegions) return;
        CommitActiveRegion();
        int selected = _regionList.SelectedIndex;
        _activeRegionIndex = selected;
        if (selected >= 0)
        {
            _updatingRegions = true;
            try
            {
                _wholeImage.Checked = false;
                LoadRegionFields(_regions[selected]);
            }
            finally { _updatingRegions = false; }
        }
        UpdateRegion();
    }

    /// <summary>依目前 ROI 清單更新可讀索引文字，並選取指定項目。</summary>
    private void RefreshRegionList(int selection)
    {
        _updatingRegions = true;
        _regionList.BeginUpdate();
        try
        {
            _regionList.Items.Clear();
            for (int i = 0; i < _regions.Count; i++)
                _regionList.Items.Add(FormatRegion(i, _regions[i]));
            _regionList.SelectedIndex = selection >= 0 && selection < _regions.Count ? selection : -1;
            _activeRegionIndex = _regionList.SelectedIndex;
        }
        finally
        {
            _regionList.EndUpdate();
            _updatingRegions = false;
        }
    }

    /// <summary>將 ROI 座標欄位載入指定區域。</summary>
    private void LoadRegionFields(Roi region)
    {
        _x.Value = region.X;
        _y.Value = region.Y;
        _width.Value = region.Width;
        _height.Value = region.Height;
    }

    /// <summary>建立目前座標欄位表示的 ROI。</summary>
    private Roi ReadRegionFields() =>
        new((int)_x.Value, (int)_y.Value, (int)_width.Value, (int)_height.Value);

    /// <summary>將目前欄位寫回選取 ROI，並同步清單項目文字。</summary>
    private void CommitActiveRegion()
    {
        if (_wholeImage.Checked || _activeRegionIndex < 0 || _activeRegionIndex >= _regions.Count) return;
        var region = ReadRegionFields();
        _regions[_activeRegionIndex] = region;
        bool wasUpdating = _updatingRegions;
        _updatingRegions = true;
        try { _regionList.Items[_activeRegionIndex] = FormatRegion(_activeRegionIndex, region); }
        finally { _updatingRegions = wasUpdating; }
    }

    /// <summary>格式化含 1 起算索引及像素範圍的 ROI 清單項目。</summary>
    private static string FormatRegion(int index, Roi region) =>
        $"ROI {index + 1}：X={region.X}, Y={region.Y}, {region.Width}×{region.Height}";

    /// <summary>新增預設或複製目前 ROI，並將新增項目設為編輯目標。</summary>
    private void AddRegion()
    {
        if (_regions.Count >= 64)
        {
            MessageBox.Show(this, "每個工具最多可設定 64 個 ROI。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        CommitActiveRegion();
        var region = _activeRegionIndex >= 0 ? _regions[_activeRegionIndex] : ReadRegionFields();
        _regions.Add(region);
        _updatingRegions = true;
        try { _wholeImage.Checked = false; }
        finally { _updatingRegions = false; }
        RefreshRegionList(_regions.Count - 1);
        LoadRegionFields(region);
        UpdateRegion();
    }

    /// <summary>刪除目前選取 ROI，並選取相鄰區域或切換為全圖。</summary>
    private void RemoveRegion()
    {
        if (_activeRegionIndex < 0 || _activeRegionIndex >= _regions.Count) return;
        CommitActiveRegion();
        int selection = _activeRegionIndex;
        _regions.RemoveAt(selection);
        if (_regions.Count == 0)
        {
            _updatingRegions = true;
            try { _wholeImage.Checked = true; }
            finally { _updatingRegions = false; }
            RefreshRegionList(-1);
        }
        else
        {
            selection = Math.Min(selection, _regions.Count - 1);
            RefreshRegionList(selection);
            LoadRegionFields(_regions[selection]);
        }
        UpdateRegion();
    }

    /// <summary>調整目前 ROI 在執行清單中的順序。</summary>
    private void MoveRegion(int delta)
    {
        CommitActiveRegion();
        int target = _activeRegionIndex + delta;
        if (_activeRegionIndex < 0 || target < 0 || target >= _regions.Count) return;
        (_regions[_activeRegionIndex], _regions[target]) = (_regions[target], _regions[_activeRegionIndex]);
        RefreshRegionList(target);
        LoadRegionFields(_regions[target]);
        UpdateRegion();
    }

    /// <summary>驗證工具欄位及 ROI 清單，並回傳符合模型規則的工具。</summary>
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
        CommitActiveRegion();
        var region = _wholeImage.Checked || _regions.Count == 0 ? (Roi?)null : _regions[0];
        var updated = new InspectionTool(Value.Id, _name.Text.Trim(), kind,
            _enabled.Checked, region, blob ? (int)_threshold.Value : 0, blob ? (int)_minArea.Value : 1,
            blob ? (int)_minCount.Value : 0, blob ? (int)_maxCount.Value : -1, blob ? (int)_maxArea.Value : -1,
            (AlignmentMode)_alignment.SelectedItem!, blob ? (Morphology)_morphology.SelectedItem! : Morphology.None, (int)_kernel.SelectedItem!)
        {
            Regions = _regions.Count > 1 ? _regions.ToArray() : null,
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
