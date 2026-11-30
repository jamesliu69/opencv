using System;
using System.Drawing;
using System.Windows.Forms;

namespace VisionPro;

/// <summary>共用固定工具欄位、ROI 清單及驗證，供工程檢查器與工具對話框使用。</summary>
internal sealed partial class ToolInspector : UserControl
{

    /// <summary>對應欄位、標籤及固定列索引，供工具類型切換時顯示欄位。</summary>
    private readonly Dictionary<Control, (Label Label, int Row)> _rows = [];
    /// <summary>提供模型與 OCR 資料版本的儲存根目錄。</summary>
    private string? _dataRoot;
    /// <summary>提供模型與 OCR 匯入操作的稽核使用者。</summary>
    private string? _actor;
    /// <summary>在開啟及接受模型或 OCR 選擇時重新檢查權限。</summary>
    private Func<bool>? _authorized;
    /// <summary>保存目前選取的 AI 模型版本與允收設定。</summary>
    private AiInspectionLimits? _aiSelection;
    /// <summary>記錄目前 AI 模型對應任務，供種類切換時清除不相容選擇。</summary>
    private AiTaskKind? _aiTask;
    /// <summary>保存目前選取的 OCR 語言資料版本。</summary>
    private OcrInspectionLimits? _ocrSelection;
    /// <summary>將 AI 類別索引與顯示名稱放入同一選項。</summary>
    private sealed record ClassChoice(int Index, string Label)
    {
        /// <summary>顯示可追溯至模型輸出索引的類別名稱。</summary>
        public override string ToString() => $"{Index}: {Label}";
    }
    /// <summary>依目前清單順序保存編輯中的 ROI，未保存前不修改來源工具。</summary>
    private readonly List<Roi> _regions = [];
    /// <summary>指出清單中目前與座標欄位同步的 ROI 索引。</summary>
    private int _activeRegionIndex = -1;
    /// <summary>載入或重建清單時抑制事件對編輯資料的回寫。</summary>
    private bool _updatingRegions;
    /// <summary>保存編輯期間最近一次接受的工具類型，以便使用者拒絕單 ROI 限制時還原選項。</summary>
    private ToolKind _previousKind;
    /// <summary>提供多 ROI 切換至單 ROI 工具類型時的確認回應；未注入時使用 Warning Yes/No 對話框。</summary>
    private Func<bool>? _confirmSingleRegion;
    /// <summary>避免拒絕切換時還原 ComboBox 觸發第二次確認。</summary>
    private bool _restoringKind;

    /// <summary>保存最後載入或通過驗證的工具；尚未綁定時為 null。</summary>
    public InspectionTool? Value { get; private set; }
    /// <summary>回傳目前選取 ROI 的索引；尚無 ROI 時為 -1。</summary>
    internal int SelectedRegionIndex => _activeRegionIndex;

    /// <summary>抑制 Bind 載入過程的事件回寫與未套用狀態。</summary>
    private bool _binding;
    /// <summary>切換右欄窄版與既有對話框列高度，不重建控制項。</summary>
    private bool _compact = true;

    /// <summary>指出欄位或 ROI 清單自上次載入或套用後曾被修改。</summary>
    internal bool IsDirty { get; private set; }
    /// <summary>使用者按下套用且通過原工具驗證後通知宿主。</summary>
    internal event EventHandler? Applied;
    /// <summary>使用者要求取消目前編輯時通知宿主。</summary>
    internal event EventHandler? Cancelled;
    /// <summary>ROI 清單切換完成後通知宿主同步影像畫布的選取。</summary>
    internal event EventHandler? SelectedRegionChanged;
    /// <summary>提供宿主對話框的預設套用按鈕。</summary>
    internal Button ApplyButton => _ok;
    /// <summary>提供宿主對話框的 Escape 取消按鈕。</summary>
    internal Button CancelButton => _cancel;

    /// <summary>以相同固定欄位配合窄版右欄或既有寬版對話框。</summary>
    [System.ComponentModel.DefaultValue(true)]
    public bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            _table.ColumnStyles[0].SizeType = value ? SizeType.Percent : SizeType.Absolute;
            _table.ColumnStyles[0].Width = value ? 43 : 190;
            _regionActions.WrapContents = value;
            foreach (Button action in _regionActions.Controls)
                action.MinimumSize = new Size(value ? 120 : 76, 30);
            _table.RowStyles[14].Height = value ? 72 : 36;
            if (Value is not null) UpdateKind();
        }
    }

    /// <summary>記錄使用者編輯，載入工具或切換 ROI 座標時不標記。</summary>
    private void MarkDirty(object? sender, EventArgs e)
    {
        if (!_binding && !_updatingRegions && Value is not null) IsDirty = true;
    }

    /// <summary>沿用共用解析與 Recipe 驗證，成功後通知宿主保存快照。</summary>
    private void ApplyClicked(object? sender, EventArgs e)
    {
        if (_compact && !IsDirty) return;
        if (!TryApply(out string? error))
        {
            MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Applied?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>只建立固定 Designer 控制項及事件，待 Bind 載入工具。</summary>
    public ToolInspector()
    {
        InitializeComponent();
        _rows.Add(_name, (_nameLabel, 0));
        _rows.Add(_kind, (_kindLabel, 1));
        _rows.Add(_enabled, (_enabledLabel, 2));
        _rows.Add(_alignment, (_alignmentLabel, 15));
        _rows.Add(_threshold, (_thresholdLabel, 16));
        _rows.Add(_minArea, (_minAreaLabel, 17));
        _rows.Add(_minCount, (_minCountLabel, 18));
        _rows.Add(_maxCount, (_maxCountLabel, 19));
        _rows.Add(_maxArea, (_maxAreaLabel, 20));
        _rows.Add(_morphology, (_morphologyLabel, 21));
        _rows.Add(_kernel, (_kernelLabel, 22));
        _rows.Add(_qualityDepth, (_qualityDepthLabel, 23));
        _rows.Add(_minMean, (_minMeanLabel, 24));
        _rows.Add(_maxMean, (_maxMeanLabel, 25));
        _rows.Add(_minContrast, (_minContrastLabel, 26));
        _rows.Add(_minFocus, (_minFocusLabel, 27));
        _rows.Add(_minDecoded, (_minDecodedLabel, 28));
        _rows.Add(_maxDecoded, (_maxDecodedLabel, 29));
        _rows.Add(_expectedText, (_expectedTextLabel, 30));
        _rows.Add(_referenceX, (_referenceXLabel, 31));
        _rows.Add(_referenceY, (_referenceYLabel, 32));
        _rows.Add(_referenceWidth, (_referenceWidthLabel, 33));
        _rows.Add(_referenceHeight, (_referenceHeightLabel, 34));
        _rows.Add(_matchScore, (_matchScoreLabel, 35));
        _rows.Add(_peakGap, (_peakGapLabel, 36));
        _rows.Add(_caliperAxis, (_caliperAxisLabel, 37));
        _rows.Add(_edgePolarity, (_edgePolarityLabel, 38));
        _rows.Add(_minimumGradient, (_minimumGradientLabel, 39));
        _rows.Add(_measurePair, (_measurePairLabel, 40));
        _rows.Add(_minimumPx, (_minimumPxLabel, 41));
        _rows.Add(_maximumPx, (_maximumPxLabel, 42));
        _rows.Add(_wholeImage, (_wholeImageLabel, 8));
        _rows.Add(_x, (_xLabel, 10));
        _rows.Add(_y, (_yLabel, 11));
        _rows.Add(_width, (_widthLabel, 12));
        _rows.Add(_height, (_heightLabel, 13));
        _rows.Add(_establishFixture, (_establishFixtureLabel, 43));
        _rows.Add(_useFixture, (_useFixtureLabel, 44));
        _rows.Add(_advancedMetric, (_advancedMetricLabel, 3));
        _rows.Add(_advancedDark, (_advancedDarkLabel, 7));
        _rows.Add(_advancedNominal, (_advancedNominalLabel, 4));
        _rows.Add(_advancedMinimum, (_advancedMinimumLabel, 5));
        _rows.Add(_advancedMaximum, (_advancedMaximumLabel, 6));
        _rows.Add(_preprocessKind, (_preprocessKindLabel, 45));
        _rows.Add(_preprocessP1, (_preprocessP1Label, 46));
        _rows.Add(_preprocessP2, (_preprocessP2Label, 47));
        _rows.Add(_preprocessKernel, (_preprocessKernelLabel, 48));
        _rows.Add(_preprocessGolden, (_preprocessGoldenLabel, 49));
        _rows.Add(_aiModel, (_aiModelLabel, 50));
        _rows.Add(_aiClass, (_aiClassLabel, 51));
        _rows.Add(_aiConfidence, (_aiConfidenceLabel, 52));
        _rows.Add(_aiMinCount, (_aiMinCountLabel, 53));
        _rows.Add(_aiMaxCount, (_aiMaxCountLabel, 54));
        _rows.Add(_aiNms, (_aiNmsLabel, 55));
        _rows.Add(_aiMinCoverage, (_aiMinCoverageLabel, 56));
        _rows.Add(_aiMaxCoverage, (_aiMaxCoverageLabel, 57));
        _rows.Add(_worldLength, (_worldLengthLabel, 58));
        _rows.Add(_worldNominal, (_worldNominalLabel, 59));
        _rows.Add(_worldMinimum, (_worldMinimumLabel, 60));
        _rows.Add(_worldMaximum, (_worldMaximumLabel, 61));
        _rows.Add(_barcodeKind, (_barcodeKindLabel, 62));
        _rows.Add(_barcodeMatch, (_barcodeMatchLabel, 63));
        _rows.Add(_barcodeText, (_barcodeTextLabel, 64));
        _rows.Add(_ocrData, (_ocrDataLabel, 65));
        _rows.Add(_ocrLayout, (_ocrLayoutLabel, 66));
        _rows.Add(_ocrConfidence, (_ocrConfidenceLabel, 67));
        _rows.Add(_ocrExact, (_ocrExactLabel, 68));
        _rows.Add(_ocrText, (_ocrTextLabel, 69));
        _rows.Add(_patternEnabled, (_patternEnabledLabel, 70));
        _rows.Add(_patternMinAngle, (_patternMinAngleLabel, 71));
        _rows.Add(_patternMaxAngle, (_patternMaxAngleLabel, 72));
        _rows.Add(_patternAngleStep, (_patternAngleStepLabel, 73));
        _rows.Add(_patternMinScale, (_patternMinScaleLabel, 74));
        _rows.Add(_patternMaxScale, (_patternMaxScaleLabel, 75));
        _rows.Add(_patternScaleStep, (_patternScaleStepLabel, 76));
        _rows.Add(_patternAcceptMinAngle, (_patternAcceptMinAngleLabel, 77));
        _rows.Add(_patternAcceptMaxAngle, (_patternAcceptMaxAngleLabel, 78));
        _rows.Add(_patternAcceptMinScale, (_patternAcceptMinScaleLabel, 79));
        _rows.Add(_patternAcceptMaxScale, (_patternAcceptMaxScaleLabel, 80));
        _rows.Add(_featureDetector, (_featureDetectorLabel, 81));
        _rows.Add(_featureMatcher, (_featureMatcherLabel, 82));
        _rows.Add(_featureCount, (_featureCountLabel, 83));
        _rows.Add(_featureRatio, (_featureRatioLabel, 84));
        _rows.Add(_featureInliers, (_featureInliersLabel, 85));
        _rows.Add(_featureInlierRatio, (_featureInlierRatioLabel, 86));
        _rows.Add(_featureRms, (_featureRmsLabel, 87));
        _rows.Add(_compositeRms, (_compositeRmsLabel, 88));
        _rows.Add(_edgeSamples, (_edgeSamplesLabel, 89));
        _rows.Add(_secondAxis, (_secondAxisLabel, 90));
        _rows.Add(_secondPolarity, (_secondPolarityLabel, 91));
        _rows.Add(_positionEnabled, (_positionEnabledLabel, 92));
        _rows.Add(_positionNominalX, (_positionNominalXLabel, 93));
        _rows.Add(_positionNominalY, (_positionNominalYLabel, 94));
        _rows.Add(_positionToleranceX, (_positionToleranceXLabel, 95));
        _rows.Add(_positionToleranceY, (_positionToleranceYLabel, 96));
        _rows.Add(_registrationMode, (_registrationModeLabel, 97));
        _rows.Add(_registrationShift, (_registrationShiftLabel, 98));
        _rows.Add(_registrationCorrelation, (_registrationCorrelationLabel, 99));
        _rows.Add(_registrationPeakGap, (_registrationPeakGapLabel, 100));
        _rows.Add(_registrationResponse, (_registrationResponseLabel, 101));
        _rows.Add(_registrationAccept, (_registrationAcceptLabel, 102));
        FillChoice<RegistrationMode>(_registrationMode);
        FillChoice<CaliperAxis>(_secondAxis);
        FillChoice<EdgePolarity>(_secondPolarity);
        FillChoice<ToolKind>(_kind);
        FillChoice<FeatureDetectorKind>(_featureDetector);
        FillChoice<FeatureMatcherKind>(_featureMatcher);
        FillChoice<AlignmentMode>(_alignment);
        FillChoice<Morphology>(_morphology);
        FillChoice<CaliperAxis>(_caliperAxis);
        FillChoice<EdgePolarity>(_edgePolarity);
        FillChoice<PreprocessingKind>(_preprocessKind);
        FillChoice<IndustrialCodeKind>(_barcodeKind);
        FillChoice<CodeMatchMode>(_barcodeMatch);
        FillChoice<OcrLayout>(_ocrLayout);
        _regionList.AccessibleName = _regionsLabel.Text;
        _x.AccessibleName = _xLabel.Text;
        _y.AccessibleName = _yLabel.Text;
        _width.AccessibleName = _widthLabel.Text;
        _height.AccessibleName = _heightLabel.Text;
        _addRegionButton.AccessibleName = _addRegionButton.Text;
        _removeRegionButton.AccessibleName = _removeRegionButton.Text;
        _moveRegionUpButton.AccessibleName = _moveRegionUpButton.Text;
        _moveRegionDownButton.AccessibleName = _moveRegionDownButton.Text;
        _advancedMetric.FormattingEnabled = true;
        _qualityDepth.Items.AddRange([8, 16]);
        for (int i = 3; i <= 31; i += 2) _kernel.Items.Add(i);
        _ocrData.Click += (_, _) => SelectOcrData();
        _barcodeMatch.SelectedIndexChanged += (_, _) => UpdateTextFields();
        _ocrExact.CheckedChanged += (_, _) => UpdateTextFields();
        _preprocessKind.SelectedIndexChanged += (_, _) => ConfigurePreprocessing(true);
        _aiModel.Click += (_, _) => SelectAiModel();
        _advancedMetric.Format += (_, e) =>
        {
            if (e.ListItem is AdvancedMetric metric && _kind.SelectedItem is ToolKind kind)
            {
                var description = AdvancedToolRules.Describe(metric, kind,
                    kind is ToolKind.EdgePairMeasurement or ToolKind.ContourArea && _worldLength.Checked);
                e.Value = $"{description.Name} ({description.Unit})";
            }
        };
        _ok.Click += ApplyClicked;
        _wholeImage.CheckedChanged += (_, _) => WholeImageChanged();
        _kind.SelectedIndexChanged += (_, _) => KindSelectionChanged();
        _morphology.SelectedIndexChanged += (_, _) => _kernel.Enabled = _morphology.SelectedItem is not Morphology.None;
        _regionList.SelectedIndexChanged += (_, _) => RegionSelectionChanged();
        _addRegionButton.Click += (_, _) => AddRegion();
        _removeRegionButton.Click += (_, _) => RemoveRegion();
        _moveRegionUpButton.Click += (_, _) => MoveRegion(-1);
        _moveRegionDownButton.Click += (_, _) => MoveRegion(1);
        _qualityDepth.SelectedIndexChanged += (_, _) =>
        {
            decimal max = _qualityDepth.SelectedItem is 16 ? 65535 : 255;
            _minMean.Maximum = max;
            _maxMean.Maximum = max;
            _maxMean.Value = max;
            _minContrast.Maximum = max;
        };
        _patternEnabled.CheckedChanged += (_, _) => UpdatePatternFields();
        _patternMinAngle.ValueChanged += (_, _) => UpdatePatternFields();
        _patternMaxAngle.ValueChanged += (_, _) => UpdatePatternFields();
        _patternMinScale.ValueChanged += (_, _) => UpdatePatternFields();
        _patternMaxScale.ValueChanged += (_, _) => UpdatePatternFields();
        _positionEnabled.CheckedChanged += (_, _) => UpdatePositionFields();
        _establishFixture.CheckedChanged += (_, _) => UpdatePositionFields();
        _worldLength.CheckedChanged += (_, _) =>
        {
            UpdateCaliperFields();
            UpdateAdvancedUnits();
        };
        _advancedMetric.SelectedIndexChanged += (_, _) => UpdateAdvancedUnits();
        _cancel.Click += (_, _) => Cancelled?.Invoke(this, EventArgs.Empty);
        foreach (Control control in _rows.Keys)
        {
            switch (control)
            {
                case NumericUpDown number: number.ValueChanged += MarkDirty; break;
                case TextBox text: text.TextChanged += MarkDirty; break;
                case ComboBox choice: choice.SelectedIndexChanged += MarkDirty; break;
                case CheckBox check: check.CheckedChanged += MarkDirty; break;
            }
        }
        _addRegionButton.Click += MarkDirty;
        _removeRegionButton.Click += MarkDirty;
        _moveRegionUpButton.Click += MarkDirty;
        _moveRegionDownButton.Click += MarkDirty;
        Enabled = false;
    }

    /// <summary>清除目前工具與未套用狀態，停用欄位供宿主顯示空選取。</summary>
    internal void ClearBinding()
    {
        _binding = true;
        try
        {
            Value = null;
            _regions.Clear();
            _activeRegionIndex = -1;
            _regionList.Items.Clear();
            _name.Clear();
            IsDirty = false;
            Enabled = false;
        }
        finally { _binding = false; }
    }

    /// <summary>切換既有 ROI 並保留尚未套用的其他欄位，供畫布選取同步。</summary>
    internal void SelectRegion(int selectedRegionIndex)
    {
        if (selectedRegionIndex >= 0 && selectedRegionIndex < _regions.Count)
            _regionList.SelectedIndex = selectedRegionIndex;
    }

    /// <summary>載入工具及權限相依，重設尚未套用的編輯，不修改來源工具。</summary>
    internal void Bind(InspectionTool tool, string? dataRoot = null, string? actor = null, Func<bool>? authorized = null,
        int selectedRegionIndex = 0, Func<bool>? confirmSingleRegion = null)
    {
        _binding = true;
        SuspendLayout();
        try
        {
            Value = tool;
            _regions.Clear();
            _activeRegionIndex = -1;
            _aiClass.Items.Clear();
            _aiModel.Text = "選擇／匯入 ONNX 模型";
            _ocrData.Text = "選擇／匯入 OCR 語言資料";
            _wholeImage.Text = "整張影像";
            _kind.Enabled = _alignment.Enabled = _wholeImage.Enabled = true;
            _dataRoot = dataRoot;
            _actor = actor;
            _authorized = authorized;
            _previousKind = tool.Kind;
            _confirmSingleRegion = confirmSingleRegion;
            var registration = tool.Registration ?? new RegistrationLimits(RegistrationMode.PhaseCorrelation, 16, .8, .04, .3, 2);
            _registrationMode.SelectedItem = registration.Mode;
            _registrationShift.Value = registration.MaximumShiftPx;
            _registrationCorrelation.Value = (decimal)registration.MinimumCorrelation;
            _registrationPeakGap.Value = (decimal)registration.MinimumPeakGap;
            _registrationResponse.Value = (decimal)registration.MinimumPhaseResponse;
            _registrationAccept.Value = (decimal)registration.AcceptedMaximumShift;
            _secondAxis.SelectedItem = tool.Composite?.Edges?.SecondAxis ?? CaliperAxis.Horizontal;
            _secondPolarity.SelectedItem = tool.Composite?.Edges?.SecondPolarity ?? EdgePolarity.Falling;
            _compositeRms.Value = (decimal)(tool.Composite?.MaximumRmsPx is > 0 ? tool.Composite.MaximumRmsPx : 1);
            _edgeSamples.Value = tool.Composite?.Edges?.Samples ?? 6;
            var feature = tool.Feature ?? new FeatureLocationLimits(new Roi(0, 0, 64, 64),
                FeatureDetectorKind.Orb, FeatureMatcherKind.BruteForce, 2000, .8, 18, .5, 3);
            _featureDetector.SelectedItem = feature.Detector;
            _featureMatcher.SelectedItem = feature.Matcher;
            _featureCount.Value = feature.MaximumFeatures;
            _featureRatio.Value = (decimal)feature.RatioThreshold;
            _featureInliers.Value = feature.MinimumInliers;
            _featureInlierRatio.Value = (decimal)feature.MinimumInlierRatio;
            _featureRms.Value = (decimal)feature.MaximumReprojectionError;
            _barcodeKind.SelectedItem = tool.Barcode?.Kind ?? IndustrialCodeKind.Code128;
            _barcodeMatch.SelectedItem = tool.Barcode?.Match ?? CodeMatchMode.Any;
            _barcodeText.Text = tool.Barcode?.ExpectedText ?? "";
            _ocrSelection = tool.Ocr;
            _ocrLayout.SelectedItem = tool.Ocr?.Layout ?? OcrLayout.SingleLine;
            _ocrConfidence.Value = (decimal)(tool.Ocr?.MinimumConfidence ?? .8);
            _ocrExact.Checked = tool.Ocr?.ExactText ?? false;
            _ocrText.Text = tool.Ocr?.ExpectedText ?? "";
            _ocrData.Enabled = _dataRoot is not null && _actor is not null && _authorized is not null;
            if (_ocrSelection is { } selectedOcr)
                _ocrData.Text = $"{selectedOcr.Language} / {selectedOcr.DataSha256[..12]}";
            _preprocessKind.SelectedItem = PreprocessingKind.Gray;
            _aiModel.Enabled = _dataRoot is not null && _actor is not null && _authorized is not null;
            _aiSelection = tool.Ai;
            _aiTask = AiToolRules.IsAi(tool.Kind) ? AiToolRules.Task(tool.Kind) : null;
            _aiConfidence.Value = (decimal)(tool.Kind == ToolKind.AiAnomalyDetection
                ? tool.Ai?.MaximumAnomalyScore ?? .5 : tool.Ai?.MinimumConfidence ?? .8);
            _aiMinCount.Value = tool.Ai?.Count?.Minimum ?? 1;
            _aiMaxCount.Value = tool.Ai?.Count?.Maximum ?? 1;
            _aiNms.Value = (decimal)(tool.Ai?.Count?.NmsThreshold ?? .45);
            _aiMinCoverage.Value = (decimal)(tool.Ai?.Coverage?.Minimum ?? 0);
            _aiMaxCoverage.Value = (decimal)(tool.Ai?.Coverage?.Maximum ?? 1);
            if (tool.Ai is { } ai)
            {
                _aiModel.Text = $"{ai.ModelId:N} / v{ai.ModelVersion}";
                _aiClass.Items.Add(new ClassChoice(ai.AcceptedClass, "既有允收類別"));
                _aiClass.SelectedIndex = 0;
            }

            _name.Text = tool.Name;
            _kind.SelectedItem = tool.Kind;
            UpdateKind();
            if (tool.Preprocessing is { } preprocessing)
            {
                _preprocessKind.SelectedItem = preprocessing.Kind;
                ConfigurePreprocessing(true);
                _preprocessP1.Value = (decimal)preprocessing.Parameter1;
                _preprocessP2.Value = (decimal)preprocessing.Parameter2;
                _preprocessKernel.SelectedItem = preprocessing.Kernel;
                _preprocessGolden.Checked = preprocessing.ApplyToGolden;
            }
            _enabled.Checked = tool.Enabled;
            _alignment.SelectedItem = tool.Alignment;
            _threshold.Value = tool.Threshold;
            _minArea.Value = tool.MinArea;
            _minCount.Value = tool.MinCount;
            _maxCount.Value = tool.MaxCount;
            _maxArea.Value = tool.MaxItemArea;
            _morphology.SelectedItem = tool.Morphology;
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
            var template = tool.Template ?? new TemplateLimits(tool.Composite?.Edges?.SecondRegion ?? feature.ReferenceRegion, .8, .05);
            _referenceX.Value = template.ReferenceRegion.X;
            _referenceY.Value = template.ReferenceRegion.Y;
            _referenceWidth.Value = template.ReferenceRegion.Width;
            _referenceHeight.Value = template.ReferenceRegion.Height;
            _matchScore.Value = (decimal)template.MinimumScore;
            _peakGap.Value = (decimal)template.MinimumPeakGap;
            var pattern = template.Pattern ?? new PatternSearchLimits(-10, 10, 5, .9, 1.1, .1, -10, 10, .9, 1.1);
            _patternEnabled.Checked = template.Pattern is not null;
            _patternMinAngle.Value = (decimal)pattern.MinimumAngle;
            _patternMaxAngle.Value = (decimal)pattern.MaximumAngle;
            _patternAngleStep.Value = (decimal)pattern.AngleStep;
            _patternMinScale.Value = (decimal)pattern.MinimumScale;
            _patternMaxScale.Value = (decimal)pattern.MaximumScale;
            _patternScaleStep.Value = (decimal)pattern.ScaleStep;
            _patternAcceptMinAngle.Value = (decimal)pattern.AcceptedMinimumAngle;
            _patternAcceptMaxAngle.Value = (decimal)pattern.AcceptedMaximumAngle;
            _patternAcceptMinScale.Value = (decimal)pattern.AcceptedMinimumScale;
            _patternAcceptMaxScale.Value = (decimal)pattern.AcceptedMaximumScale;
            _establishFixture.Checked = template.EstablishFixture;
            _positionEnabled.Checked = tool.Position is not null;
            _positionNominalX.Value = (decimal)(tool.Position?.NominalX ?? template.ReferenceRegion.X + (template.ReferenceRegion.Width - 1) / 2d);
            _positionNominalY.Value = (decimal)(tool.Position?.NominalY ?? template.ReferenceRegion.Y + (template.ReferenceRegion.Height - 1) / 2d);
            _positionToleranceX.Value = (decimal)(tool.Position?.ToleranceX ?? 2);
            _positionToleranceY.Value = (decimal)(tool.Position?.ToleranceY ?? 2);
            if (tool.Advanced is { } advanced)
            {
                _advancedMetric.SelectedItem = advanced.Metric;
                _advancedDark.Checked = advanced.Dark;
                _advancedNominal.Value = (decimal)advanced.Nominal;
                _advancedMinimum.Value = (decimal)advanced.Minimum;
                _advancedMaximum.Value = (decimal)advanced.Maximum;
            }
            else
            {
                _advancedNominal.Value = 1;
                _advancedMinimum.Value = 0;
                _advancedMaximum.Value = 1;
            }
            _matchScore.Increment = _peakGap.Increment = .01m;
            var caliper = tool.Caliper ?? new CaliperLimits(CaliperAxis.Horizontal, EdgePolarity.Rising, 20, true, 1, 100);
            _caliperAxis.SelectedItem = tool.Composite?.Edges?.FirstAxis ?? caliper.Axis;
            _edgePolarity.SelectedItem = tool.Composite?.Edges?.FirstPolarity ?? caliper.FirstPolarity;
            _minimumGradient.Value = (decimal)(tool.Composite?.Edges?.MinimumGradient ?? caliper.MinimumGradient);
            _measurePair.Checked = caliper.MeasurePair;
            _minimumPx.Value = (decimal)caliper.MinimumPx;
            _maximumPx.Value = (decimal)caliper.MaximumPx;
            _worldLength.Checked = caliper.World is not null || tool.Composite?.World == true;
            _worldNominal.Value = (decimal)(caliper.World?.Nominal ?? 1);
            _worldMinimum.Value = (decimal)(caliper.World?.Minimum ?? 0);
            _worldMaximum.Value = (decimal)(caliper.World?.Maximum ?? 2);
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
            _useFixture.Checked = tool.UseFixture && !_wholeImage.Checked && !RecipeRepository.RequiresGolden(tool.Kind);
            UpdateKind();
            Enabled = true;
            IsDirty = false;
        }
        finally
        {
            _binding = false;
            ResumeLayout(true);
        }
    }


    /// <summary>切換工具種類時，對不支援多 ROI 的類型確認是否只保留目前選取項。</summary>
    private void KindSelectionChanged()
    {
        if (_binding || _kind.SelectedItem is not ToolKind kind) return;
        if (_restoringKind)
        {
            UpdateKind();
            UpdateRegion();
            return;
        }
        if (!RecipeRepository.SupportsOrderedRegions(kind) && _regions.Count > 1)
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

    /// <summary>填入列舉選項，並提供工具及量測設定的中文顯示名稱。</summary>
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
            PreprocessingKind preprocessing => PreprocessingRules.Describe(preprocessing).Name,
            CodeMatchMode.Any => "任意非空解碼",
            CodeMatchMode.Literal => "指定文字",
            CodeMatchMode.Serial => "比對工件序號",
            CodeMatchMode.Lot => "比對工件批號",
            OcrLayout.SingleLine => "單行文字",
            OcrLayout.SingleWord => "單字",
            OcrLayout.Block => "多行文字區塊",
            _ => e.ListItem?.ToString()
        };
    }

    /// <summary>將工具種類轉成工程畫面顯示名稱。</summary>
    internal static string DisplayKind(ToolKind kind) => kind switch
    {
        ToolKind.Bright => "亮區／亮點",
        ToolKind.Dark => "暗區／暗點",
        ToolKind.GoldenDifference => "標準樣本差異",
        ToolKind.ImageQuality => "影像品質",
        ToolKind.QrCode => "QR 辨識",
        ToolKind.TemplateLocation => "模板定位",
        ToolKind.FeatureLocation => "特徵定位（ORB／SIFT）",
        ToolKind.Registration => "相位／ECC 影像配準",
        ToolKind.Caliper => "像素邊緣量測",
        ToolKind.BlobAnalysis => "Blob 區域與輪廓",
        ToolKind.LineFit => "直線擬合",
        ToolKind.CircleFit => "圓形擬合",
        ToolKind.EllipseFit => "橢圓擬合",
        ToolKind.ColorDifference => "Lab 色差 ΔE76",
        ToolKind.RingMeasurement => "環形內外徑／中心偏差",
        ToolKind.EdgePairMeasurement => "雙邊緣線段量測",
        ToolKind.ContourArea => "輪廓淨面積",
        ToolKind.Preprocess => "影像前處理",
        ToolKind.AiClassification => "AI 影像分類",
        ToolKind.AiObjectDetection => "AI 物件偵測",
        ToolKind.AiSegmentation => "AI 語意分割",
        ToolKind.AiAnomalyDetection => "AI 異常檢測",
        ToolKind.Barcode => "工業條碼辨識／比對",
        ToolKind.OcrText => "OCR／OCV 文字檢測",
        _ => kind.ToString()
    };

    /// <summary>同步欄位、標籤與固定列高度的顯示狀態。</summary>
    private void ShowFields(bool visible, params Control[] controls)
    {
        foreach (var control in controls)
        {
            var row = _rows[control];
            row.Label.Visible = control.Visible = visible;
            _table.RowStyles[row.Row].Height = visible ? (_compact && row.Row > 7 ? 36 : 30) : 0;
        }
    }

    /// <summary>依工具種類顯示適用欄位並清除不相容的模型與定位選項。</summary>
    private void UpdateKind()
    {
        bool quality = _kind.SelectedItem is ToolKind.ImageQuality;
        bool qr = _kind.SelectedItem is ToolKind.QrCode;
        bool template = _kind.SelectedItem is ToolKind.TemplateLocation;
        bool caliper = _kind.SelectedItem is ToolKind.Caliper;
        bool blob = _kind.SelectedItem is ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference;
        var kind = _kind.SelectedItem is ToolKind selectedKind ? selectedKind : ToolKind.Bright;
        bool advanced = AdvancedToolRules.IsAdvanced(kind);
        bool composite = CompositeToolRules.IsComposite(kind);
        bool edgePair = kind == ToolKind.EdgePairMeasurement;
        bool segmented = advanced && kind is not (ToolKind.ColorDifference or ToolKind.EdgePairMeasurement);
        ShowFields(blob || segmented, _threshold, _minArea);
        ShowFields(blob, _minCount, _maxCount, _maxArea, _morphology, _kernel);
        ShowFields(_kind.SelectedItem is ToolKind.GoldenDifference, _alignment);
        ShowFields(quality, _qualityDepth, _minMean, _maxMean, _minContrast, _minFocus);
        ShowFields(qr, _minDecoded, _maxDecoded, _expectedText);
        UpdateTextFields();
        bool feature = kind == ToolKind.FeatureLocation;
        ShowFields(template || feature || edgePair, _referenceX, _referenceY, _referenceWidth, _referenceHeight);
        _referenceXLabel.Text = edgePair ? "第二邊檢區 X (px)" : "標準圖模板 X (px)";
        _referenceYLabel.Text = edgePair ? "第二邊檢區 Y (px)" : "標準圖模板 Y (px)";
        _referenceWidthLabel.Text = edgePair ? "第二邊檢區寬 (px)" : "模板寬 (px)";
        _referenceHeightLabel.Text = edgePair ? "第二邊檢區高 (px)" : "模板高 (px)";
        ShowFields(template, _matchScore, _peakGap);
        ShowFields(feature, _featureDetector, _featureMatcher, _featureCount, _featureRatio, _featureInliers, _featureInlierRatio, _featureRms);
        ShowFields(kind == ToolKind.Registration, _registrationMode, _registrationShift, _registrationCorrelation,
            _registrationPeakGap, _registrationResponse, _registrationAccept);
        ShowFields(caliper || edgePair, _caliperAxis, _edgePolarity, _minimumGradient);
        ShowFields(caliper, _measurePair);
        ShowFields(edgePair, _edgeSamples, _secondAxis, _secondPolarity);
        ShowFields(edgePair || kind == ToolKind.RingMeasurement, _compositeRms);
        UpdateCaliperFields();
        ShowFields(template, _establishFixture);
        UpdatePatternFields();
        UpdatePositionFields();
        ShowFields(!RecipeRepository.RequiresGolden(kind) && !composite, _useFixture);
        ShowFields(advanced, _advancedMetric, _advancedNominal, _advancedMinimum, _advancedMaximum);
        ShowFields(segmented, _advancedDark);
        bool preprocessing = kind == ToolKind.Preprocess;
        ShowFields(preprocessing, _preprocessKind, _preprocessGolden);
        ConfigurePreprocessing(false);
        bool ai = AiToolRules.IsAi(kind);
        ShowFields(ai, _aiModel, _aiConfidence);
        ShowFields(ai && kind != ToolKind.AiAnomalyDetection, _aiClass);
        _aiConfidenceLabel.Text = kind == ToolKind.AiAnomalyDetection ? "最高允收異常分數 (0–1)" : "最低信心 (0–1)";
        ShowFields(kind == ToolKind.AiObjectDetection, _aiMinCount, _aiMaxCount, _aiNms);
        ShowFields(kind == ToolKind.AiSegmentation, _aiMinCoverage, _aiMaxCoverage);
        if (ai && _aiTask != AiToolRules.Task(kind))
        {
            _aiSelection = null;
            _aiTask = AiToolRules.Task(kind);
            _aiClass.Items.Clear();
            _aiModel.Text = "選擇／匯入 ONNX 模型";
        }
        if (advanced)
        {
            var prior = _advancedMetric.SelectedItem;
            var available = AdvancedToolRules.Available(kind);
            _advancedMetric.BeginUpdate();
            try
            {
                _advancedMetric.Items.Clear();
                _advancedMetric.Items.AddRange(available.Cast<object>().ToArray());
                _advancedMetric.SelectedItem = prior is AdvancedMetric p && available.Contains(p) ? p : available[0];
            }
            finally { _advancedMetric.EndUpdate(); }
        }
        if (RecipeRepository.RequiresGolden(kind) || composite) _useFixture.Checked = false;
        UpdateAdvancedUnits();
        if (_kind.SelectedItem is not ToolKind.GoldenDifference) _alignment.SelectedItem = AlignmentMode.Fixed;
        UpdateRegion();
    }

    /// <summary>依像素或實體量測模式切換卡尺欄位。</summary>
    private void UpdateCaliperFields()
    {
        bool caliper = _kind.SelectedItem is ToolKind.Caliper;
        bool composite = _kind.SelectedItem is ToolKind.EdgePairMeasurement or ToolKind.ContourArea;
        ShowFields(caliper || composite, _worldLength);
        _worldLength.Text = composite ? "使用已校正的世界座標" : "使用已校正的 mm 間距";
        ShowFields(caliper && !_worldLength.Checked, _minimumPx, _maximumPx);
        ShowFields(caliper && _worldLength.Checked, _worldNominal, _worldMinimum, _worldMaximum);
        _measurePair.Enabled = !_worldLength.Checked || !caliper;
        if (caliper && _worldLength.Checked) _measurePair.Checked = true;
    }

    /// <summary>依量測項目與世界座標模式更新標稱值及允收單位。</summary>
    private void UpdateAdvancedUnits()
    {
        if (_kind.SelectedItem is not ToolKind kind || _advancedMetric.SelectedItem is not AdvancedMetric metric) return;
        var (_, unit) = AdvancedToolRules.Describe(metric, kind,
            kind is ToolKind.EdgePairMeasurement or ToolKind.ContourArea && _worldLength.Checked);
        _advancedNominalLabel.Text = $"標稱值 ({unit})";
        _advancedMinimumLabel.Text = $"最小允收 ({unit})";
        _advancedMaximumLabel.Text = $"最大允收 ({unit})";
        _advancedMetric.Refresh();
    }

    /// <summary>依條碼或 OCR 比對模式顯示文字輸入欄位。</summary>
    private void UpdateTextFields()
    {
        bool barcode = _kind.SelectedItem is ToolKind.Barcode;
        bool ocr = _kind.SelectedItem is ToolKind.OcrText;
        bool barcodeLiteral = barcode && _barcodeMatch.SelectedItem is CodeMatchMode.Literal;
        bool ocrLiteral = ocr && _ocrExact.Checked;
        ShowFields(barcode, _barcodeKind, _barcodeMatch);
        ShowFields(barcodeLiteral, _barcodeText);
        ShowFields(ocr, _ocrData, _ocrLayout, _ocrConfidence, _ocrExact);
        ShowFields(ocrLiteral, _ocrText);
        if (barcodeLiteral) _table.RowStyles[_rows[_barcodeText].Row].Height = 80;
        if (ocrLiteral) _table.RowStyles[_rows[_ocrText].Row].Height = 80;
    }

    /// <summary>切換模板角度尺度搜尋欄位並限制 Fixture 建立條件。</summary>
    private void UpdatePatternFields()
    {
        bool template = _kind.SelectedItem is ToolKind.TemplateLocation;
        bool pattern = template && _patternEnabled.Checked;
        ShowFields(template, _patternEnabled);
        ShowFields(pattern, _patternMinAngle, _patternMaxAngle, _patternAngleStep,
            _patternMinScale, _patternMaxScale, _patternScaleStep,
            _patternAcceptMinAngle, _patternAcceptMaxAngle, _patternAcceptMinScale, _patternAcceptMaxScale);
        bool translationOnly = !pattern ||
            (_patternMinAngle.Value == 0 && _patternMaxAngle.Value == 0 &&
             _patternMinScale.Value == 1 && _patternMaxScale.Value == 1);
        _establishFixture.Enabled = translationOnly;
        if (!translationOnly) _establishFixture.Checked = false;
    }

    /// <summary>依定位工具及 Fixture 狀態顯示中心位置允收欄位。</summary>
    private void UpdatePositionFields()
    {
        bool supported = _kind.SelectedItem is ToolKind.TemplateLocation or ToolKind.FeatureLocation;
        bool available = supported && !(_kind.SelectedItem is ToolKind.TemplateLocation && _establishFixture.Checked);
        ShowFields(supported, _positionEnabled);
        _positionEnabled.Enabled = available;
        if (!available) _positionEnabled.Checked = false;
        ShowFields(available && _positionEnabled.Checked, _positionNominalX, _positionNominalY, _positionToleranceX, _positionToleranceY);
    }

    /// <summary>檢查權限並選取受管理的 OCR 語言資料版本。</summary>
    private void SelectOcrData()
    {
        if (_dataRoot is null || _actor is null || _authorized?.Invoke() != true) return;
        using var dialog = new OcrDataDialog(new OcrDataRepository(Path.Combine(_dataRoot, "OCR")), _actor, _authorized);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedVersion is not { } version ||
            _authorized?.Invoke() != true) return;
        _ocrSelection = new OcrInspectionLimits(version.Language, version.DataSha256, version.ManifestSha256,
            (OcrLayout)_ocrLayout.SelectedItem!, "", (double)_ocrConfidence.Value, false);
        _ocrData.Text = $"{version.Language} / {version.DataSha256[..12]}";
        MarkDirty(this, EventArgs.Empty);
    }

    /// <summary>依全圖模式與清單選取狀態更新 ROI 欄位及清單操作按鈕。</summary>
    private void UpdateRegion()
    {
        if (Value?.Shapes is { } shapes)
        {
            _wholeImage.Checked = true;
            _wholeImage.Enabled = false;
            _wholeImage.Text = $"多形狀 ROI（{shapes.Length} 個，請由流程編輯）";
            _x.Enabled = _y.Enabled = _width.Enabled = _height.Enabled = _useFixture.Enabled = false;
            _useFixture.Checked = false;
            _kind.Enabled = _alignment.Enabled = false;
            _alignment.SelectedItem = AlignmentMode.Fixed;
            _regionList.Enabled = false;
            _addRegionButton.Enabled = _removeRegionButton.Enabled = _moveRegionUpButton.Enabled = _moveRegionDownButton.Enabled = false;
            return;
        }
        bool wholeOnly = _kind.SelectedItem is ToolKind.Preprocess &&
            _preprocessKind.SelectedItem is PreprocessingKind p && PreprocessingRules.WholeImageOnly(p);
        bool edgePair = _kind.SelectedItem is ToolKind.EdgePairMeasurement;
        _wholeImage.Enabled = !wholeOnly && !edgePair;
        if (edgePair) _wholeImage.Checked = false;
        if (wholeOnly) _wholeImage.Checked = true;
        bool selected = !_wholeImage.Checked && _activeRegionIndex >= 0;
        _x.Enabled = _y.Enabled = _width.Enabled = _height.Enabled = selected;
        _regionList.Enabled = !_wholeImage.Checked;
        bool supportsMultipleRegions = _kind.SelectedItem is ToolKind kind &&
            RecipeRepository.SupportsOrderedRegions(kind);
        _addRegionButton.Enabled = supportsMultipleRegions && _regions.Count < 64;
        _removeRegionButton.Enabled = _moveRegionUpButton.Enabled = _moveRegionDownButton.Enabled = selected;
        if (selected)
        {
            _moveRegionUpButton.Enabled &= _activeRegionIndex > 0;
            _moveRegionDownButton.Enabled &= _activeRegionIndex < _regions.Count - 1;
        }
        _useFixture.Enabled = !_wholeImage.Checked;
        if (_wholeImage.Checked) _useFixture.Checked = false;
    }

    /// <summary>依前處理定義設定參數範圍、預設值與全圖限制。</summary>
    private void ConfigurePreprocessing(bool reset)
    {
        if (_preprocessKind.SelectedItem is not PreprocessingKind kind) return;
        var definition = PreprocessingRules.Describe(kind);
        bool visible = _kind.SelectedItem is ToolKind.Preprocess;
        SetParameter(_preprocessP1, _preprocessP1Label, definition.First);
        SetParameter(_preprocessP2, _preprocessP2Label, definition.Second);
        ShowFields(visible && definition.Kernels is not null, _preprocessKernel);
        if (reset || _preprocessKernel.Items.Count == 0)
        {
            _preprocessKernel.Items.Clear();
            var kernels = definition.Kernels ?? [0];
            _preprocessKernel.Items.AddRange(kernels.Cast<object>().ToArray());
            _preprocessKernel.SelectedIndex = 0;
        }
        UpdateRegion();

        /// <summary>套用前處理定義的單一參數範圍，必要時載入初始值。</summary>
        void SetParameter(NumericUpDown input, Label label, PreprocessingRules.Parameter? parameter)
        {
            ShowFields(visible && parameter is not null, input);
            if (parameter is null)
            {
                input.Minimum = input.Maximum = 0;
                input.Value = 0;
                return;
            }
            label.Text = parameter.Name;
            input.Minimum = parameter.Minimum;
            input.Maximum = parameter.Maximum;
            input.DecimalPlaces = parameter.Decimals;
            input.Increment = parameter.Decimals == 0 ? 1 : .01m;
            if (reset) input.Value = parameter.Initial;
        }
    }

    /// <summary>檢查權限並綁定與目前工具任務相符的 AI 模型版本。</summary>
    private void SelectAiModel()
    {
        if (_dataRoot is null || _actor is null || _authorized?.Invoke() != true) return;
        if (_kind.SelectedItem is not ToolKind kind || !AiToolRules.IsAi(kind)) return;
        var task = AiToolRules.Task(kind);
        using var dialog = new AiModelDialog(_dataRoot, _actor, _authorized, allowRecipeBinding: true, bindingTask: task);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedModel is not { } model ||
            _authorized?.Invoke() != true) return;
        if (model.Settings.TaskKind != task)
        {
            MessageBox.Show(this, "請選擇與目前 AI 工具相符的模型任務。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var previous = _aiSelection;
        int index = previous?.ModelId == model.Id && previous.ModelVersion == model.Version
            ? Math.Clamp(previous.AcceptedClass, 0, model.Settings.Labels.Length - 1) : 0;
        _aiTask = task;
        _aiSelection = new AiInspectionLimits(model.Id, model.Version, model.ManifestSha256, index,
            (double)_aiConfidence.Value);
        _aiModel.Text = $"{model.Name} / v{model.Version}";
        _aiClass.Items.Clear();
        _aiClass.Items.AddRange(model.Settings.Labels.Select((label, i) => (object)new ClassChoice(i, label)).ToArray());
        _aiClass.SelectedIndex = index;
        MarkDirty(this, EventArgs.Empty);
    }

    /// <summary>切換全圖範圍時清空 ROI，或建立一個可編輯的新區域。</summary>
    private void WholeImageChanged()
    {
        if (_binding || _updatingRegions) return;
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
        if (_binding || _updatingRegions) return;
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
        SelectedRegionChanged?.Invoke(this, EventArgs.Empty);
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
    internal bool TryApply(out string? error)
    {
        error = null;
        if (Value is not { } source)
        {
            error = "請先選擇檢測工具。";
            return false;
        }
        var kind = (ToolKind)_kind.SelectedItem!;
        bool blob = kind is ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference;
        bool advanced = AdvancedToolRules.IsAdvanced(kind);
        bool composite = CompositeToolRules.IsComposite(kind);
        bool segmented = advanced && kind is not (ToolKind.ColorDifference or ToolKind.EdgePairMeasurement);
        if (string.IsNullOrWhiteSpace(_name.Text) ||
            (blob && ((_maxCount.Value != -1 && _minCount.Value > _maxCount.Value) ||
            (_maxArea.Value != -1 && _minArea.Value > _maxArea.Value))) ||
            (kind == ToolKind.ImageQuality && _minMean.Value > _maxMean.Value) ||
            (kind == ToolKind.QrCode && _maxDecoded.Value != -1 && _minDecoded.Value > _maxDecoded.Value))
        {
            error = "請輸入工具名稱，並確認最小值不大於最大值。";
            return false;
        }
        if (!_wholeImage.Checked && (_x.Value + _width.Value > int.MaxValue || _y.Value + _height.Value > int.MaxValue))
        {
            error = "ROI 座標超出有效範圍。";
            return false;
        }
        CommitActiveRegion();
        var region = _wholeImage.Checked || _regions.Count == 0 ? (Roi?)null : _regions[0];
        var updated = new InspectionTool(source.Id, _name.Text.Trim(), kind,
            _enabled.Checked, region, blob || segmented ? (int)_threshold.Value : 0, blob || segmented ? (int)_minArea.Value : 1,
            blob ? (int)_minCount.Value : 0, blob ? (int)_maxCount.Value : -1, blob ? (int)_maxArea.Value : -1,
            (AlignmentMode)_alignment.SelectedItem!, blob ? (Morphology)_morphology.SelectedItem! : Morphology.None, (int)_kernel.SelectedItem!)
        {
            UseFixture = !RecipeRepository.RequiresGolden(kind) && !composite && _useFixture.Checked,
            Shapes = source.Shapes,
            Feature = kind == ToolKind.FeatureLocation ? new FeatureLocationLimits(
                new Roi((int)_referenceX.Value, (int)_referenceY.Value, (int)_referenceWidth.Value, (int)_referenceHeight.Value),
                (FeatureDetectorKind)_featureDetector.SelectedItem!, (FeatureMatcherKind)_featureMatcher.SelectedItem!,
                (int)_featureCount.Value, (double)_featureRatio.Value, (int)_featureInliers.Value,
                (double)_featureInlierRatio.Value, (double)_featureRms.Value) : null,
            Position = kind is ToolKind.TemplateLocation or ToolKind.FeatureLocation && _positionEnabled.Checked
                ? new PositionAcceptance((double)_positionNominalX.Value, (double)_positionNominalY.Value,
                    (double)_positionToleranceX.Value, (double)_positionToleranceY.Value) : null,
            Regions = _regions.Count > 1 ? _regions.ToArray() : null,
            Registration = kind == ToolKind.Registration ? new RegistrationLimits((RegistrationMode)_registrationMode.SelectedItem!,
                (int)_registrationShift.Value, (double)_registrationCorrelation.Value, (double)_registrationPeakGap.Value,
                (double)_registrationResponse.Value, (double)_registrationAccept.Value) : null,
            Quality = kind == ToolKind.ImageQuality ? new QualityLimits((int)_qualityDepth.SelectedItem!,
                (double)_minMean.Value, (double)_maxMean.Value, (double)_minContrast.Value, (double)_minFocus.Value) : null,
            Qr = kind == ToolKind.QrCode ? new QrLimits((int)_minDecoded.Value,
                (int)_maxDecoded.Value, _expectedText.Text) : null,
            Template = kind == ToolKind.TemplateLocation ? new TemplateLimits(
                new Roi((int)_referenceX.Value, (int)_referenceY.Value, (int)_referenceWidth.Value, (int)_referenceHeight.Value),
                (double)_matchScore.Value, (double)_peakGap.Value)
                {
                    EstablishFixture = _establishFixture.Checked,
                    Pattern = _patternEnabled.Checked ? new PatternSearchLimits(
                        (double)_patternMinAngle.Value, (double)_patternMaxAngle.Value, (double)_patternAngleStep.Value,
                        (double)_patternMinScale.Value, (double)_patternMaxScale.Value, (double)_patternScaleStep.Value,
                        (double)_patternAcceptMinAngle.Value, (double)_patternAcceptMaxAngle.Value,
                        (double)_patternAcceptMinScale.Value, (double)_patternAcceptMaxScale.Value) : null
                } : null,
            Caliper = kind == ToolKind.Caliper ? new CaliperLimits((CaliperAxis)_caliperAxis.SelectedItem!,
                (EdgePolarity)_edgePolarity.SelectedItem!, (double)_minimumGradient.Value, _measurePair.Checked,
                _worldLength.Checked ? 0 : (double)_minimumPx.Value, _worldLength.Checked ? 16384 : (double)_maximumPx.Value)
            {
                World = _worldLength.Checked ? new WorldLengthLimits((double)_worldNominal.Value,
                    (double)_worldMinimum.Value, (double)_worldMaximum.Value) : null
            } : null,
            Advanced = advanced ? new AdvancedLimits((AdvancedMetric)_advancedMetric.SelectedItem!,
                segmented && _advancedDark.Checked, (double)_advancedNominal.Value,
                (double)_advancedMinimum.Value, (double)_advancedMaximum.Value) : null,
            Composite = composite ? new CompositeSettings(
                kind != ToolKind.RingMeasurement && _worldLength.Checked,
                kind == ToolKind.ContourArea ? 0 : (double)_compositeRms.Value,
                kind == ToolKind.EdgePairMeasurement ? new EdgePairSettings(
                    new Roi((int)_referenceX.Value, (int)_referenceY.Value, (int)_referenceWidth.Value, (int)_referenceHeight.Value),
                    (CaliperAxis)_caliperAxis.SelectedItem!, (EdgePolarity)_edgePolarity.SelectedItem!,
                    (CaliperAxis)_secondAxis.SelectedItem!, (EdgePolarity)_secondPolarity.SelectedItem!,
                    (double)_minimumGradient.Value, (int)_edgeSamples.Value) : null) : null,
            Preprocessing = kind == ToolKind.Preprocess ? new PreprocessingSettings(
                (PreprocessingKind)_preprocessKind.SelectedItem!, (double)_preprocessP1.Value,
                (double)_preprocessP2.Value, (int)_preprocessKernel.SelectedItem!) { ApplyToGolden = _preprocessGolden.Checked } : null,
            Ai = AiToolRules.IsAi(kind) && _aiSelection is { } ai && _aiTask == AiToolRules.Task(kind) &&
                (kind == ToolKind.AiAnomalyDetection || _aiClass.SelectedItem is ClassChoice)
                ? ai with { AcceptedClass = kind == ToolKind.AiAnomalyDetection ? 0 : ((ClassChoice)_aiClass.SelectedItem!).Index,
                    MinimumConfidence = kind == ToolKind.AiAnomalyDetection ? 0 : (double)_aiConfidence.Value,
                    MaximumAnomalyScore = kind == ToolKind.AiAnomalyDetection ? (double)_aiConfidence.Value : null,
                    Count = kind == ToolKind.AiObjectDetection ? new AiCountLimits((int)_aiMinCount.Value,
                        (int)_aiMaxCount.Value, (double)_aiNms.Value) : null,
                    Coverage = kind == ToolKind.AiSegmentation ? new AiCoverageLimits((double)_aiMinCoverage.Value,
                        (double)_aiMaxCoverage.Value) : null } : null,
            Barcode = kind == ToolKind.Barcode ? new BarcodeLimits((IndustrialCodeKind)_barcodeKind.SelectedItem!,
                (CodeMatchMode)_barcodeMatch.SelectedItem!, _barcodeMatch.SelectedItem is CodeMatchMode.Literal ? _barcodeText.Text : "") : null,
            Ocr = kind == ToolKind.OcrText && _ocrSelection is { } ocr
                ? ocr with { Layout = (OcrLayout)_ocrLayout.SelectedItem!,
                    ExpectedText = _ocrExact.Checked ? _ocrText.Text.Replace("\r\n", "\n", StringComparison.Ordinal) : "",
                    MinimumConfidence = (double)_ocrConfidence.Value, ExactText = _ocrExact.Checked } : null
        };
        try { RecipeRepository.Validate(new Recipe(Guid.NewGuid(), 1, "工具驗證", "", [updated]), null, false); }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
        Value = updated with { Flow = source.Flow };
        IsDirty = false;
        return true;
    }

    /// <summary>驗證窄版檢查器反覆綁定、ROI 同步、圓擬合套用與失敗時保留快照。</summary>
    internal static void VerifyBindings()
    {
        var first = new Roi(10, 12, 60, 60);
        var second = new Roi(90, 15, 70, 70);
        var circle = new InspectionTool(Guid.NewGuid(), "圓擬合檢查器", ToolKind.CircleFit, true,
            first, 128, 10, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3)
        {
            Advanced = new(AdvancedMetric.Major, true, 25, 24, 26),
            Flow = new([], null, null, FlowCondition.Always, null, "圓量測")
        };
        using var inspector = new ToolInspector();
        if (inspector.Enabled || inspector.Value is not null || inspector.IsDirty)
            throw new InvalidDataException("尚未綁定的檢查器必須停用。");
        inspector.Bind(circle);
        int applied = 0;
        inspector.Applied += (_, _) => applied++;
        inspector.ApplyClicked(inspector, EventArgs.Empty);
        if (applied != 0)
            throw new InvalidDataException("窄版未修改欄位時不得產生套用事件。");
        if (inspector.IsDirty || !inspector.TryApply(out _) || inspector.Value != circle)
            throw new InvalidDataException("圓擬合檢查器未完整往返參數。");
        inspector._threshold.Value = 140;
        inspector._advancedNominal.Value = 25.5m;
        if (!inspector.IsDirty || !inspector.TryApply(out _) ||
            inspector.Value is not { Threshold: 140, Advanced.Nominal: 25.5 } || inspector.IsDirty ||
            inspector.Value.Flow != circle.Flow || circle.Threshold != 128)
            throw new InvalidDataException("圓擬合套用未保存允收欄位或修改了來源快照。");
        var accepted = inspector.Value;
        inspector._advancedMinimum.Value = 27;
        if (inspector.TryApply(out var error) || string.IsNullOrWhiteSpace(error) || inspector.Value != accepted)
            throw new InvalidDataException("允收失敗必須保留先前已驗證快照並提供錯誤。");
        var regions = circle with { Kind = ToolKind.Bright, Regions = new[] { first, second }, Advanced = null,
            Threshold = 100, MinCount = 0, MaxCount = 1 };
        inspector.Bind(regions, selectedRegionIndex: 1);
        inspector._name.Text = "保留未套用名稱";
        inspector.SelectRegion(0);
        if (inspector.SelectedRegionIndex != 0 || inspector._x.Value != first.X ||
            inspector._name.Text != "保留未套用名稱")
            throw new InvalidDataException("畫布 ROI 同步不得重新載入其他編輯欄位。");
        inspector.Bind(circle with { Advanced = new(AdvancedMetric.Rms, false, .5, 0, 1) });
        if (inspector.IsDirty || !inspector.TryApply(out _) || inspector.Value?.Advanced?.Metric != AdvancedMetric.Rms)
            throw new InvalidDataException("反覆綁定必須清除未套用欄位並還原量測項目。");
        inspector.ClearBinding();
        if (inspector.Enabled || inspector.Value is not null || inspector.IsDirty || inspector.TryApply(out _))
            throw new InvalidDataException("清除綁定後不得套用上一個工具。");
    }

}
