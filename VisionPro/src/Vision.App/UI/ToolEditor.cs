namespace VisionPro
{
    /// <summary>編輯工具參數及有序 ROI 清單，並回傳已驗證的工具快照。</summary>
    internal sealed partial class ToolEditor : Form
    {
        private readonly string?     _actor;
        private readonly Func<bool>? _authorized;
        /// <summary>提供多 ROI 切換至單 ROI 工具類型時的確認回應；未注入時使用 Warning Yes/No 對話框。</summary>
        private readonly Func<bool>? _confirmSingleRegion;

        private readonly string?              _dataRoot;
        /// <summary>依目前清單順序保存編輯中的 ROI，未保存前不修改來源工具。</summary>
        private readonly List<Roi>            _regions           = [];
        /// <summary>指出清單中目前與座標欄位同步的 ROI 索引。</summary>
        private          int                  _activeRegionIndex = -1;
        private          AiInspectionLimits?  _aiSelection;
        private          AiTaskKind?          _aiTask;
        private          OcrInspectionLimits? _ocrSelection;
        /// <summary>保存編輯期間最近一次接受的工具類型，以便使用者拒絕單 ROI 限制時還原選項。</summary>
        private          ToolKind             _previousKind;
        /// <summary>避免拒絕切換時還原 ComboBox 觸發第二次確認。</summary>
        private          bool                 _restoringKind;
        /// <summary>載入或重建清單時抑制事件對編輯資料的回寫。</summary>
        private          bool                 _updatingRegions;

        /// <summary>載入工具 ROI 清單及選取索引，並依工具種類顯示欄位與處理單 ROI 類型轉換。</summary>
        public ToolEditor(InspectionTool tool, string? dataRoot = null, string? actor = null, Func<bool>? authorized = null, int selectedRegionIndex = 0, Func<bool>? confirmSingleRegion = null)
        {
            Value                = tool;
            _dataRoot            = dataRoot;
            _actor               = actor;
            _authorized          = authorized;
            _previousKind        = tool.Kind;
            _confirmSingleRegion = confirmSingleRegion;
            InitializeComponent();
            _regionList.AccessibleName           = _regionsLabel.Text;
            _x.AccessibleName                    = _xLabel.Text;
            _y.AccessibleName                    = _yLabel.Text;
            _width.AccessibleName                = _widthLabel.Text;
            _height.AccessibleName               = _heightLabel.Text;
            _addRegionButton.AccessibleName      = _addRegionButton.Text;
            _removeRegionButton.AccessibleName   = _removeRegionButton.Text;
            _moveRegionUpButton.AccessibleName   = _moveRegionUpButton.Text;
            _moveRegionDownButton.AccessibleName = _moveRegionDownButton.Text;
            DialogSizing.FitToWorkingArea(this);
            FillChoice<RegistrationMode>(_registrationMode);
            var registration = tool.Registration ?? new RegistrationLimits(RegistrationMode.PhaseCorrelation, 16, .8, .04, .3, 2);
            _registrationMode.SelectedItem = registration.Mode;
            _registrationShift.Value       = registration.MaximumShiftPx;
            _registrationCorrelation.Value = (decimal)registration.MinimumCorrelation;
            _registrationPeakGap.Value     = (decimal)registration.MinimumPeakGap;
            _registrationResponse.Value    = (decimal)registration.MinimumPhaseResponse;
            _registrationAccept.Value      = (decimal)registration.AcceptedMaximumShift;
            FillChoice<CaliperAxis>(_secondAxis);
            FillChoice<EdgePolarity>(_secondPolarity);
            _secondAxis.SelectedItem     = tool.Composite?.Edges?.SecondAxis     ?? CaliperAxis.Horizontal;
            _secondPolarity.SelectedItem = tool.Composite?.Edges?.SecondPolarity ?? EdgePolarity.Falling;
            _compositeRms.Value          = (decimal)(tool.Composite?.MaximumRmsPx is > 0 ? tool.Composite.MaximumRmsPx : 1);
            _edgeSamples.Value           = tool.Composite?.Edges?.Samples ?? 6;
            FillChoice<ToolKind>(_kind);
            FillChoice<FeatureDetectorKind>(_featureDetector);
            FillChoice<FeatureMatcherKind>(_featureMatcher);
            var feature = tool.Feature ?? new FeatureLocationLimits(new Roi(0, 0, 64, 64), FeatureDetectorKind.Orb, FeatureMatcherKind.BruteForce, 2000, .8, 18, .5, 3);
            _featureDetector.SelectedItem = feature.Detector;
            _featureMatcher.SelectedItem  = feature.Matcher;
            _featureCount.Value           = feature.MaximumFeatures;
            _featureRatio.Value           = (decimal)feature.RatioThreshold;
            _featureInliers.Value         = feature.MinimumInliers;
            _featureInlierRatio.Value     = (decimal)feature.MinimumInlierRatio;
            _featureRms.Value             = (decimal)feature.MaximumReprojectionError;
            FillChoice<AlignmentMode>(_alignment);
            FillChoice<Morphology>(_morphology);
            FillChoice<CaliperAxis>(_caliperAxis);
            FillChoice<EdgePolarity>(_edgePolarity);
            FillChoice<PreprocessingKind>(_preprocessKind);
            FillChoice<IndustrialCodeKind>(_barcodeKind);
            FillChoice<CodeMatchMode>(_barcodeMatch);
            FillChoice<OcrLayout>(_ocrLayout);
            _barcodeKind.SelectedItem  = tool.Barcode?.Kind         ?? IndustrialCodeKind.Code128;
            _barcodeMatch.SelectedItem = tool.Barcode?.Match        ?? CodeMatchMode.Any;
            _barcodeText.Text          = tool.Barcode?.ExpectedText ?? "";
            _ocrSelection              = tool.Ocr;
            _ocrLayout.SelectedItem    = tool.Ocr?.Layout ?? OcrLayout.SingleLine;
            _ocrConfidence.Value       = (decimal)(tool.Ocr?.MinimumConfidence ?? .8);
            _ocrExact.Checked          = tool.Ocr?.ExactText    ?? false;
            _ocrText.Text              = tool.Ocr?.ExpectedText ?? "";
            _ocrData.Enabled           = _dataRoot is not null && _actor is not null && _authorized is not null;

            if(_ocrSelection is { } selectedOcr)
            {
                _ocrData.Text = $"{selectedOcr.Language} / {selectedOcr.DataSha256[..12]}";
            }
            _ocrData.Click                       += (_, _) => SelectOcrData();
            _barcodeMatch.SelectedIndexChanged   += (_, _) => UpdateTextFields();
            _ocrExact.CheckedChanged             += (_, _) => UpdateTextFields();
            _preprocessKind.SelectedIndexChanged += (_, _) => ConfigurePreprocessing(true);
            _preprocessKind.SelectedItem         =  PreprocessingKind.Gray;
            _aiModel.Click                       += (_, _) => SelectAiModel();
            _aiModel.Enabled                     =  _dataRoot is not null && _actor is not null && _authorized is not null;
            _aiSelection                         =  tool.Ai;
            _aiTask                              =  AiToolRules.IsAi(tool.Kind) ? AiToolRules.Task(tool.Kind) : null;
            _aiConfidence.Value                  =  (decimal)(tool.Kind == ToolKind.AiAnomalyDetection ? tool.Ai?.MaximumAnomalyScore ?? .5 : tool.Ai?.MinimumConfidence ?? .8);
            _aiMinCount.Value                    =  tool.Ai?.Count?.Minimum ?? 1;
            _aiMaxCount.Value                    =  tool.Ai?.Count?.Maximum ?? 1;
            _aiNms.Value                         =  (decimal)(tool.Ai?.Count?.NmsThreshold ?? .45);
            _aiMinCoverage.Value                 =  (decimal)(tool.Ai?.Coverage?.Minimum   ?? 0);
            _aiMaxCoverage.Value                 =  (decimal)(tool.Ai?.Coverage?.Maximum   ?? 1);

            if(tool.Ai is { } ai)
            {
                _aiModel.Text = $"{ai.ModelId:N} / v{ai.ModelVersion}";
                _aiClass.Items.Add(new ClassChoice(ai.AcceptedClass, "既有允收類別"));
                _aiClass.SelectedIndex = 0;
            }
            _advancedMetric.FormattingEnabled = true;

            _advancedMetric.Format += (_, e) =>
            {
                if(e.ListItem is AdvancedMetric metric && _kind.SelectedItem is ToolKind kind)
                {
                    var description = AdvancedToolRules.Describe(metric, kind, kind is ToolKind.EdgePairMeasurement or ToolKind.ContourArea && _worldLength.Checked);
                    e.Value = $"{description.Name} ({description.Unit})";
                }
            };
            _ok.Click                        += (_, _) => Accept();
            _wholeImage.CheckedChanged       += (_, _) => WholeImageChanged();
            _kind.SelectedIndexChanged       += (_, _) => KindSelectionChanged();
            _morphology.SelectedIndexChanged += (_, _) => _kernel.Enabled = _morphology.SelectedItem is not Morphology.None;
            _regionList.SelectedIndexChanged += (_, _) => RegionSelectionChanged();
            _addRegionButton.Click           += (_, _) => AddRegion();
            _removeRegionButton.Click        += (_, _) => RemoveRegion();
            _moveRegionUpButton.Click        += (_, _) => MoveRegion(-1);
            _moveRegionDownButton.Click      += (_, _) => MoveRegion(1);
            InitializePreprocessingSequence(tool);
            _qualityDepth.Items.AddRange(8, 16);

            _qualityDepth.SelectedIndexChanged += (_, _) =>
            {
                decimal max = _qualityDepth.SelectedItem is 16 ? 65535 : 255;
                _minMean.Maximum     = max;
                _maxMean.Maximum     = max;
                _maxMean.Value       = max;
                _minContrast.Maximum = max;
            };
            _name.Text         = tool.Name;
            _kind.SelectedItem = tool.Kind;

            if(tool.Preprocessing is { } preprocessing)
            {
                _preprocessKind.SelectedItem = preprocessing.Kind;
                ConfigurePreprocessing(true);
                _preprocessP1.Value            = (decimal)preprocessing.Parameter1;
                _preprocessP2.Value            = (decimal)preprocessing.Parameter2;
                _preprocessKernel.SelectedItem = preprocessing.Kernel;
                _preprocessGolden.Checked      = preprocessing.ApplyToGolden;
            }
            _enabled.Checked            = tool.Enabled;
            _alignment.SelectedItem     = tool.Alignment;
            _threshold.Value            = tool.Threshold;
            _minArea.Value              = tool.MinArea;
            _candidateMaximumArea.Value = tool.Advanced?.CandidateMaximumArea ?? -1;
            _automaticRoi.Checked       = tool.AutomaticRoi;
            _minCount.Value             = tool.MinCount;
            _maxCount.Value             = tool.MaxCount;
            _maxArea.Value              = tool.MaxItemArea;
            _morphology.SelectedItem    = tool.Morphology;

            for(int i = 3; i <= 31; i += 2)
                _kernel.Items.Add(i);

            if(!_kernel.Items.Contains(tool.KernelSize))
            {
                _kernel.Items.Add(tool.KernelSize);
            }
            _kernel.SelectedItem = tool.KernelSize;
            var q = tool.Quality ?? new QualityLimits(8, 0, 255, 0, 0);
            _qualityDepth.SelectedItem = q.BitDepth;
            _minMean.Value             = (decimal)q.MinMean;
            _maxMean.Value             = (decimal)q.MaxMean;
            _minContrast.Value         = (decimal)q.MinStdDev;
            _minFocus.Value            = (decimal)q.MinLaplacianVariance;
            var qr = tool.Qr ?? new QrLimits(1, 1, "");
            _minDecoded.Value  = qr.MinDecoded;
            _maxDecoded.Value  = qr.MaxDecoded;
            _expectedText.Text = qr.ExpectedText;
            var template = tool.Template ?? new TemplateLimits(tool.Composite?.Edges?.SecondRegion ?? feature.ReferenceRegion, .8, .05);
            _referenceX.Value      = template.ReferenceRegion.X;
            _referenceY.Value      = template.ReferenceRegion.Y;
            _referenceWidth.Value  = template.ReferenceRegion.Width;
            _referenceHeight.Value = template.ReferenceRegion.Height;
            _matchScore.Value      = (decimal)template.MinimumScore;
            _peakGap.Value         = (decimal)template.MinimumPeakGap;
            var pattern = template.Pattern ?? new PatternSearchLimits(-10, 10, 5, .9, 1.1, .1, -10, 10, .9, 1.1);
            _patternEnabled.Checked          =  template.Pattern is not null;
            _patternMinAngle.Value           =  (decimal)pattern.MinimumAngle;
            _patternMaxAngle.Value           =  (decimal)pattern.MaximumAngle;
            _patternAngleStep.Value          =  (decimal)pattern.AngleStep;
            _patternMinScale.Value           =  (decimal)pattern.MinimumScale;
            _patternMaxScale.Value           =  (decimal)pattern.MaximumScale;
            _patternScaleStep.Value          =  (decimal)pattern.ScaleStep;
            _patternAcceptMinAngle.Value     =  (decimal)pattern.AcceptedMinimumAngle;
            _patternAcceptMaxAngle.Value     =  (decimal)pattern.AcceptedMaximumAngle;
            _patternAcceptMinScale.Value     =  (decimal)pattern.AcceptedMinimumScale;
            _patternAcceptMaxScale.Value     =  (decimal)pattern.AcceptedMaximumScale;
            _patternEnabled.CheckedChanged   += (_, _) => UpdatePatternFields();
            _patternMinAngle.ValueChanged    += (_, _) => UpdatePatternFields();
            _patternMaxAngle.ValueChanged    += (_, _) => UpdatePatternFields();
            _patternMinScale.ValueChanged    += (_, _) => UpdatePatternFields();
            _patternMaxScale.ValueChanged    += (_, _) => UpdatePatternFields();
            _establishFixture.Checked        =  template.EstablishFixture;
            _positionEnabled.Checked         =  tool.Position is not null;
            _positionNominalX.Value          =  (decimal)(tool.Position?.NominalX   ?? template.ReferenceRegion.X + (template.ReferenceRegion.Width  - 1) / 2d);
            _positionNominalY.Value          =  (decimal)(tool.Position?.NominalY   ?? template.ReferenceRegion.Y + (template.ReferenceRegion.Height - 1) / 2d);
            _positionToleranceX.Value        =  (decimal)(tool.Position?.ToleranceX ?? 2);
            _positionToleranceY.Value        =  (decimal)(tool.Position?.ToleranceY ?? 2);
            _positionEnabled.CheckedChanged  += (_, _) => UpdatePositionFields();
            _establishFixture.CheckedChanged += (_, _) => UpdatePositionFields();

            if(tool.Advanced is { } advanced)
            {
                _advancedMetric.SelectedItem = advanced.Metric;
                _advancedDark.Checked        = advanced.Dark;
                _advancedNominal.Value       = (decimal)advanced.Nominal;
                _advancedMinimum.Value       = (decimal)advanced.Minimum;
                _advancedMaximum.Value       = (decimal)advanced.Maximum;
            }
            else
            {
                _advancedNominal.Value = 1;
                _advancedMinimum.Value = 0;
                _advancedMaximum.Value = 1;
            }
            _matchScore.Increment = _peakGap.Increment = .01m;
            var caliper                                = tool.Caliper ?? new CaliperLimits(CaliperAxis.Horizontal, EdgePolarity.Rising, 20, true, 1, 100);
            _caliperAxis.SelectedItem  = tool.Composite?.Edges?.FirstAxis     ?? caliper.Axis;
            _edgePolarity.SelectedItem = tool.Composite?.Edges?.FirstPolarity ?? caliper.FirstPolarity;
            _minimumGradient.Value     = (decimal)(tool.Composite?.Edges?.MinimumGradient ?? caliper.MinimumGradient);
            _measurePair.Checked       = caliper.MeasurePair;
            _minimumPx.Value           = (decimal)caliper.MinimumPx;
            _maximumPx.Value           = (decimal)caliper.MaximumPx;
            _worldLength.Checked       = caliper.World is not null || tool.Composite?.World == true;
            _worldNominal.Value        = (decimal)(caliper.World?.Nominal ?? 1);
            _worldMinimum.Value        = (decimal)(caliper.World?.Minimum ?? 0);
            _worldMaximum.Value        = (decimal)(caliper.World?.Maximum ?? 2);

            _worldLength.CheckedChanged += (_, _) =>
            {
                UpdateCaliperFields();
                UpdateAdvancedUnits();
            };
            _advancedMetric.SelectedIndexChanged += (_, _) => UpdateAdvancedUnits();
            _regions.AddRange(tool.Regions ?? (tool.Region is { } region ? [region] : []));
            int initialRegionIndex = _regions.Count == 0 ? -1 : selectedRegionIndex >= 0 && selectedRegionIndex < _regions.Count ? selectedRegionIndex : 0;
            _updatingRegions = true;

            try
            {
                _wholeImage.Checked = _regions.Count == 0;
                RefreshRegionList(initialRegionIndex);

                if(initialRegionIndex >= 0)
                {
                    LoadRegionFields(_regions[initialRegionIndex]);
                }
            }
            finally
            {
                _updatingRegions = false;
            }
            UpdateRegion();
            _useFixture.Checked = tool.UseFixture && !_wholeImage.Checked && !RecipeRepository.RequiresGolden(tool.Kind);
            UpdateKind();
        }

        public InspectionTool Value { get; private set; }

        /// <summary>回傳目前選取 ROI 的索引；尚無 ROI 時為 -1。</summary>
        internal int SelectedRegionIndex { get => _activeRegionIndex; }

        /// <summary>切換工具種類時，對不支援多 ROI 的類型確認是否只保留目前選取項。</summary>
        private void KindSelectionChanged()
        {
            if(_kind.SelectedItem is not ToolKind kind)
            {
                return;
            }

            if(_restoringKind)
            {
                UpdateKind();
                UpdateRegion();
                return;
            }

            if(_previousKind != ToolKind.Preprocess && (!CommitPreprocessingStep() || kind == ToolKind.Preprocess && _preprocessingSteps.Count > 0))
            {
                if(kind == ToolKind.Preprocess && _preprocessingSteps.Count > 0)
                {
                    MessageBox.Show(this, "請先在影像前處理頁明確移除工具自有步驟，再切換為獨立前處理工具。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                _restoringKind = true;

                try
                {
                    _kind.SelectedItem = _previousKind;
                }
                finally
                {
                    _restoringKind = false;
                }
                return;
            }

            if(!RecipeRepository.SupportsOrderedRegions(kind) && _regions.Count > 1)
            {
                bool keepSelectedRegion = _confirmSingleRegion?.Invoke() ?? MessageBox.Show(this, "此工具類型僅支援單一 ROI。要保留目前選取的 ROI 並移除其餘 ROI 嗎？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1) == DialogResult.Yes;

                if(!keepSelectedRegion)
                {
                    _restoringKind = true;

                    try
                    {
                        _kind.SelectedItem = _previousKind;
                    }
                    finally
                    {
                        _restoringKind = false;
                    }
                    UpdateKind();
                    UpdateRegion();
                    return;
                }
                CommitActiveRegion();
                int selectedIndex  = _activeRegionIndex >= 0 && _activeRegionIndex < _regions.Count ? _activeRegionIndex : 0;
                Roi selectedRegion = _regions[selectedIndex];
                _regions.Clear();
                _regions.Add(selectedRegion);
                _updatingRegions = true;

                try
                {
                    _wholeImage.Checked = false;
                }
                finally
                {
                    _updatingRegions = false;
                }
                RefreshRegionList(0);
                LoadRegionFields(selectedRegion);
            }
            _previousKind = kind;
            UpdateKind();
            UpdateRegion();
        }

        private static void FillChoice<T>(ComboBox box) where T : struct, Enum
        {
            foreach(var item in Enum.GetValues<T>())
                box.Items.Add(item);
            box.FormattingEnabled = true;

            box.Format += (_, e) => e.Value = e.ListItem switch
                                              {
                                                  ToolKind kind                   => DisplayKind(kind),
                                                  AlignmentMode.Fixed             => "固定位置",
                                                  AlignmentMode.Translation       => "平移配準",
                                                  Morphology.None                 => "不處理",
                                                  Morphology.Open                 => "去除雜點",
                                                  Morphology.Close                => "填補孔洞",
                                                  CaliperAxis.Horizontal          => "水平（沿 X）",
                                                  CaliperAxis.Vertical            => "垂直（沿 Y）",
                                                  EdgePolarity.Rising             => "暗 → 亮",
                                                  EdgePolarity.Falling            => "亮 → 暗",
                                                  PreprocessingKind preprocessing => PreprocessingRules.Describe(preprocessing).Name,
                                                  CodeMatchMode.Any               => "任意非空解碼",
                                                  CodeMatchMode.Literal           => "指定文字",
                                                  CodeMatchMode.Serial            => "比對工件序號",
                                                  CodeMatchMode.Lot               => "比對工件批號",
                                                  OcrLayout.SingleLine            => "單行文字",
                                                  OcrLayout.SingleWord            => "單字",
                                                  OcrLayout.Block                 => "多行文字區塊",
                                                  var _                           => e.ListItem?.ToString(),
                                              };
        }

        internal static string DisplayKind(ToolKind kind) => kind switch
                                                             {
                                                                 ToolKind.Bright              => "亮區／亮點",
                                                                 ToolKind.Dark                => "暗區／暗點",
                                                                 ToolKind.GoldenDifference    => "標準樣本差異",
                                                                 ToolKind.ImageQuality        => "影像品質",
                                                                 ToolKind.QrCode              => "QR 辨識",
                                                                 ToolKind.TemplateLocation    => "模板定位",
                                                                 ToolKind.FeatureLocation     => "特徵定位（ORB／SIFT）",
                                                                 ToolKind.Registration        => "相位／ECC 影像配準",
                                                                 ToolKind.Caliper             => "像素邊緣量測",
                                                                 ToolKind.BlobAnalysis        => "Blob 區域與輪廓",
                                                                 ToolKind.LineFit             => "直線擬合",
                                                                 ToolKind.CircleFit           => "圓形擬合",
                                                                 ToolKind.EllipseFit          => "橢圓擬合",
                                                                 ToolKind.ColorDifference     => "Lab 色差 ΔE76",
                                                                 ToolKind.RingMeasurement     => "環形內外徑／中心偏差",
                                                                 ToolKind.EdgePairMeasurement => "雙邊緣線段量測",
                                                                 ToolKind.ContourArea         => "輪廓淨面積",
                                                                 ToolKind.Preprocess          => "影像前處理",
                                                                 ToolKind.AiClassification    => "AI 影像分類",
                                                                 ToolKind.AiObjectDetection   => "AI 物件偵測",
                                                                 ToolKind.AiSegmentation      => "AI 語意分割",
                                                                 ToolKind.AiAnomalyDetection  => "AI 異常檢測",
                                                                 ToolKind.Barcode             => "工業條碼辨識／比對",
                                                                 ToolKind.OcrText             => "OCR／OCV 文字檢測",
                                                                 var _                        => kind.ToString(),
                                                             };

        /// <summary>依欄位所在頁籤收合或展開整列，避免隱藏欄位留下空白。</summary>
        private void ShowFields(bool visible, params Control[] controls)
        {
            foreach(var control in controls)
            {
                var table                       = (TableLayoutPanel)control.Parent!;
                int row                         = table.GetRow(control);
                var label                       = table.Controls.OfType<Label>().First(label => table.GetRow(label) == row);
                label.Visible = control.Visible = visible;
                int height                      = control is TextBox { Multiline: true } ? 80 : 30;
                table.RowStyles[row].Height = visible ? height : 0;
            }
        }

        /// <summary>依工具種類更新各頁籤適用的欄位、預設值與操作限制。</summary>
        private void UpdateKind()
        {
            bool quality   = _kind.SelectedItem is ToolKind.ImageQuality;
            bool qr        = _kind.SelectedItem is ToolKind.QrCode;
            bool template  = _kind.SelectedItem is ToolKind.TemplateLocation;
            bool caliper   = _kind.SelectedItem is ToolKind.Caliper;
            bool blob      = _kind.SelectedItem is ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference;
            var  kind      = _kind.SelectedItem is ToolKind selectedKind ? selectedKind : ToolKind.Bright;
            bool advanced  = AdvancedToolRules.IsAdvanced(kind);
            bool composite = CompositeToolRules.IsComposite(kind);
            bool edgePair  = kind == ToolKind.EdgePairMeasurement;
            bool segmented = advanced && kind is not (ToolKind.ColorDifference or ToolKind.EdgePairMeasurement);
            _thresholdUnavailable.Visible = !(blob || segmented);
            ShowFields(blob                        || segmented,        _threshold, _minArea);
            ShowFields(AdvancedToolRules.SupportsSegmentation(kind),    _candidateMaximumArea);
            ShowFields(blob,                                            _minCount, _maxCount, _maxArea, _morphology, _kernel);
            ShowFields(_kind.SelectedItem is ToolKind.GoldenDifference, _alignment);
            ShowFields(quality,                                         _qualityDepth, _minMean,    _maxMean, _minContrast, _minFocus);
            ShowFields(qr,                                              _minDecoded,   _maxDecoded, _expectedText);
            UpdateTextFields();
            bool feature = kind == ToolKind.FeatureLocation;
            ShowFields(template || feature || edgePair, _referenceX, _referenceY, _referenceWidth, _referenceHeight);
            _referenceXLabel.Text      = edgePair ? "第二邊檢區 X (px)" : "標準圖模板 X (px)";
            _referenceYLabel.Text      = edgePair ? "第二邊檢區 Y (px)" : "標準圖模板 Y (px)";
            _referenceWidthLabel.Text  = edgePair ? "第二邊檢區寬 (px)" : "模板寬 (px)";
            _referenceHeightLabel.Text = edgePair ? "第二邊檢區高 (px)" : "模板高 (px)";
            ShowFields(template,                                     _matchScore,       _peakGap);
            ShowFields(feature,                                      _featureDetector,  _featureMatcher,    _featureCount,            _featureRatio,        _featureInliers,       _featureInlierRatio, _featureRms);
            ShowFields(kind == ToolKind.Registration,                _registrationMode, _registrationShift, _registrationCorrelation, _registrationPeakGap, _registrationResponse, _registrationAccept);
            ShowFields(caliper || edgePair,                          _caliperAxis,      _edgePolarity,      _minimumGradient);
            ShowFields(caliper,                                      _measurePair);
            ShowFields(edgePair,                                     _edgeSamples, _secondAxis, _secondPolarity);
            ShowFields(edgePair || kind == ToolKind.RingMeasurement, _compositeRms);
            UpdateCaliperFields();
            ShowFields(template, _establishFixture);
            UpdatePatternFields();
            UpdatePositionFields();
            ShowFields(!RecipeRepository.RequiresGolden(kind) && !composite, _useFixture);
            ShowFields(advanced,                                             _advancedMetric, _advancedNominal, _advancedMinimum, _advancedMaximum);
            ShowFields(segmented,                                            _advancedDark);
            bool preprocessing = kind == ToolKind.Preprocess;
            _preprocessUnavailable.Visible  = !preprocessing && _preprocessingSteps.Count == 0;
            _measurementUnavailable.Visible = preprocessing;
            ShowFields(true, _preprocessKind, _preprocessGolden);
            UpdatePreprocessingSequenceControls();
            ConfigurePreprocessing(false);
            bool ai = AiToolRules.IsAi(kind);
            ShowFields(ai,                                        _aiModel, _aiConfidence);
            ShowFields(ai && kind != ToolKind.AiAnomalyDetection, _aiClass);
            _aiConfidenceLabel.Text = kind == ToolKind.AiAnomalyDetection ? "最高允收異常分數 (0–1)" : "最低信心 (0–1)";
            ShowFields(kind == ToolKind.AiObjectDetection, _aiMinCount,    _aiMaxCount, _aiNms);
            ShowFields(kind == ToolKind.AiSegmentation,    _aiMinCoverage, _aiMaxCoverage);

            if(ai && _aiTask != AiToolRules.Task(kind))
            {
                _aiSelection = null;
                _aiTask      = AiToolRules.Task(kind);
                _aiClass.Items.Clear();
                _aiModel.Text = "選擇／匯入 ONNX 模型";
            }

            if(advanced)
            {
                var prior     = _advancedMetric.SelectedItem;
                var available = AdvancedToolRules.Available(kind);
                _advancedMetric.BeginUpdate();

                try
                {
                    _advancedMetric.Items.Clear();
                    _advancedMetric.Items.AddRange(available.Cast<object>().ToArray());
                    _advancedMetric.SelectedItem = prior is AdvancedMetric p && available.Contains(p) ? p : available[0];
                }
                finally
                {
                    _advancedMetric.EndUpdate();
                }
            }

            if(RecipeRepository.RequiresGolden(kind) || composite)
            {
                _useFixture.Checked = false;
            }
            UpdateAdvancedUnits();

            if(_kind.SelectedItem is not ToolKind.GoldenDifference)
            {
                _alignment.SelectedItem = AlignmentMode.Fixed;
            }
            UpdateRegion();
        }

        private void UpdateCaliperFields()
        {
            bool caliper   = _kind.SelectedItem is ToolKind.Caliper;
            bool composite = _kind.SelectedItem is ToolKind.EdgePairMeasurement or ToolKind.ContourArea;
            ShowFields(caliper || composite, _worldLength);
            _worldLength.Text = composite ? "使用已校正的世界座標" : "使用已校正的 mm 間距";
            ShowFields(caliper && !_worldLength.Checked, _minimumPx,    _maximumPx);
            ShowFields(caliper && _worldLength.Checked,  _worldNominal, _worldMinimum, _worldMaximum);
            _measurePair.Enabled = !_worldLength.Checked || !caliper;

            if(caliper && _worldLength.Checked)
            {
                _measurePair.Checked = true;
            }
        }

        private void UpdateAdvancedUnits()
        {
            if(_kind.SelectedItem is not ToolKind kind || _advancedMetric.SelectedItem is not AdvancedMetric metric)
            {
                return;
            }
            (string _, string unit)    = AdvancedToolRules.Describe(metric, kind, kind is ToolKind.EdgePairMeasurement or ToolKind.ContourArea && _worldLength.Checked);
            _advancedNominalLabel.Text = $"標稱值 ({unit})";
            _advancedMinimumLabel.Text = $"最小允收 ({unit})";
            _advancedMaximumLabel.Text = $"最大允收 ({unit})";
            _advancedMetric.Refresh();
        }

        /// <summary>依文字辨識工具及比對方式更新可編輯的欄位。</summary>
        private void UpdateTextFields()
        {
            bool barcode        = _kind.SelectedItem is ToolKind.Barcode;
            bool ocr            = _kind.SelectedItem is ToolKind.OcrText;
            bool barcodeLiteral = barcode && _barcodeMatch.SelectedItem is CodeMatchMode.Literal;
            bool ocrLiteral     = ocr     && _ocrExact.Checked;
            ShowFields(barcode,        _barcodeKind, _barcodeMatch);
            ShowFields(barcodeLiteral, _barcodeText);
            ShowFields(ocr,            _ocrData, _ocrLayout, _ocrConfidence, _ocrExact);
            ShowFields(ocrLiteral,     _ocrText);
        }

        private void UpdatePatternFields()
        {
            bool template = _kind.SelectedItem is ToolKind.TemplateLocation;
            bool pattern  = template && _patternEnabled.Checked;
            ShowFields(template, _patternEnabled);
            ShowFields(pattern,  _patternMinAngle, _patternMaxAngle, _patternAngleStep, _patternMinScale, _patternMaxScale, _patternScaleStep, _patternAcceptMinAngle, _patternAcceptMaxAngle, _patternAcceptMinScale, _patternAcceptMaxScale);
            bool translationOnly = !pattern || (_patternMinAngle.Value == 0 && _patternMaxAngle.Value == 0 && _patternMinScale.Value == 1 && _patternMaxScale.Value == 1);
            _establishFixture.Enabled = translationOnly;

            if(!translationOnly)
            {
                _establishFixture.Checked = false;
            }
        }

        private void UpdatePositionFields()
        {
            bool supported = _kind.SelectedItem is ToolKind.TemplateLocation or ToolKind.FeatureLocation;
            bool available = supported && !(_kind.SelectedItem is ToolKind.TemplateLocation && _establishFixture.Checked);
            ShowFields(supported, _positionEnabled);
            _positionEnabled.Enabled = available;

            if(!available)
            {
                _positionEnabled.Checked = false;
            }
            ShowFields(available && _positionEnabled.Checked, _positionNominalX, _positionNominalY, _positionToleranceX, _positionToleranceY);
        }

        private void SelectOcrData()
        {
            if(_dataRoot is null || _actor is null || _authorized?.Invoke() != true)
            {
                return;
            }
            using OcrDataDialog dialog = new(new OcrDataRepository(Path.Combine(_dataRoot, "OCR")), _actor, _authorized);

            if(dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedVersion is not { } version || _authorized?.Invoke() != true)
            {
                return;
            }
            _ocrSelection = new OcrInspectionLimits(version.Language, version.DataSha256, version.ManifestSha256, (OcrLayout)_ocrLayout.SelectedItem!, "", (double)_ocrConfidence.Value, false);
            _ocrData.Text = $"{version.Language} / {version.DataSha256[..12]}";
        }

        /// <summary>依全圖模式與清單選取狀態更新 ROI 欄位及清單操作按鈕。</summary>
        private void UpdateRegion()
        {
            UpdateAutomaticRoi();

            if(Value.Shapes is { } shapes)
            {
                _wholeImage.Checked      = true;
                _wholeImage.Enabled      = false;
                _wholeImage.Text         = $"多形狀 ROI（{shapes.Length} 個，請由流程編輯）";
                _x.Enabled               = _y.Enabled = _width.Enabled = _height.Enabled = _useFixture.Enabled = false;
                _useFixture.Checked      = false;
                _kind.Enabled            = _alignment.Enabled = false;
                _alignment.SelectedItem  = AlignmentMode.Fixed;
                _regionList.Enabled      = false;
                _addRegionButton.Enabled = _removeRegionButton.Enabled = _moveRegionUpButton.Enabled = _moveRegionDownButton.Enabled = false;
                return;
            }
            bool wholeOnly = _kind.SelectedItem is ToolKind.Preprocess && _preprocessKind.SelectedItem is PreprocessingKind p && PreprocessingRules.WholeImageOnly(p);
            bool edgePair  = _kind.SelectedItem is ToolKind.EdgePairMeasurement;
            _wholeImage.Enabled = !wholeOnly && !edgePair;

            if(edgePair)
            {
                _wholeImage.Checked = false;
            }

            if(wholeOnly)
            {
                _wholeImage.Checked = true;
            }
            bool selected                    = !_wholeImage.Checked && _activeRegionIndex >= 0;
            _x.Enabled          = _y.Enabled = _width.Enabled = _height.Enabled = selected;
            _regionList.Enabled = !_wholeImage.Checked;
            bool supportsMultipleRegions = _kind.SelectedItem is ToolKind kind && RecipeRepository.SupportsOrderedRegions(kind);
            _addRegionButton.Enabled    = supportsMultipleRegions && _regions.Count < 64 && !_automaticRoi.Checked;
            _removeRegionButton.Enabled = _moveRegionUpButton.Enabled = _moveRegionDownButton.Enabled = selected;

            if(selected)
            {
                _moveRegionUpButton.Enabled   &= _activeRegionIndex > 0;
                _moveRegionDownButton.Enabled &= _activeRegionIndex < _regions.Count - 1;
            }
            _useFixture.Enabled = !_wholeImage.Checked;

            if(_wholeImage.Checked)
            {
                _useFixture.Checked = false;
            }
        }

        /// <summary>依選取運算更新共用前處理參數的範圍、核大小與適用欄位。</summary>
        private void ConfigurePreprocessing(bool reset)
        {
            if(_preprocessKind.SelectedItem is not PreprocessingKind kind)
            {
                return;
            }
            PreprocessingRules.Definition definition = PreprocessingRules.Describe(kind);
            bool                          visible    = true;
            SetParameter(_preprocessP1, _preprocessP1Label, definition.First);
            SetParameter(_preprocessP2, _preprocessP2Label, definition.Second);
            ShowFields(visible && definition.Kernels is not null, _preprocessKernel);

            if(reset || _preprocessKernel.Items.Count == 0)
            {
                _preprocessKernel.Items.Clear();
                int[] kernels = definition.Kernels ?? [0];
                _preprocessKernel.Items.AddRange(kernels.Cast<object>().ToArray());
                _preprocessKernel.SelectedIndex = 0;
            }
            UpdateRegion();

            void SetParameter(NumericUpDown input, Label label, PreprocessingRules.Parameter? parameter)
            {
                ShowFields(visible && parameter is not null, input);

                if(parameter is null)
                {
                    input.Minimum = input.Maximum = 0;
                    input.Value   = 0;
                    return;
                }
                label.Text          = parameter.Name;
                input.Minimum       = parameter.Minimum;
                input.Maximum       = parameter.Maximum;
                input.DecimalPlaces = parameter.Decimals;
                input.Increment     = parameter.Decimals == 0 ? 1 : .01m;

                if(reset)
                {
                    input.Value = parameter.Initial;
                }
            }
        }

        private void SelectAiModel()
        {
            if(_dataRoot is null || _actor is null || _authorized?.Invoke() != true)
            {
                return;
            }

            if(_kind.SelectedItem is not ToolKind kind || !AiToolRules.IsAi(kind))
            {
                return;
            }
            AiTaskKind          task   = AiToolRules.Task(kind);
            using AiModelDialog dialog = new(_dataRoot, _actor, _authorized, allowRecipeBinding: true, bindingTask: task);

            if(dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedModel is not { } model || _authorized?.Invoke() != true)
            {
                return;
            }

            if(model.Settings.TaskKind != task)
            {
                MessageBox.Show(this, "請選擇與目前 AI 工具相符的模型任務。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            AiInspectionLimits? previous = _aiSelection;
            int                 index    = previous?.ModelId == model.Id && previous.ModelVersion == model.Version ? Math.Clamp(previous.AcceptedClass, 0, model.Settings.Labels.Length - 1) : 0;
            _aiTask       = task;
            _aiSelection  = new AiInspectionLimits(model.Id, model.Version, model.ManifestSha256, index, (double)_aiConfidence.Value);
            _aiModel.Text = $"{model.Name} / v{model.Version}";
            _aiClass.Items.Clear();
            _aiClass.Items.AddRange(model.Settings.Labels.Select((label, i) => (object)new ClassChoice(i, label)).ToArray());
            _aiClass.SelectedIndex = index;
        }

        /// <summary>切換全圖範圍時清空 ROI，或建立一個可編輯的新區域。</summary>
        private void WholeImageChanged()
        {
            if(_updatingRegions)
            {
                return;
            }

            if(_wholeImage.Checked)
            {
                _regions.Clear();
                _activeRegionIndex = -1;
                RefreshRegionList(-1);
            }
            else if(_regions.Count == 0)
            {
                _regions.Add(ReadRegionFields());
                RefreshRegionList(0);
            }
            UpdateRegion();
        }

        /// <summary>提交目前欄位後切換清單選取，並載入新選取 ROI 的座標。</summary>
        private void RegionSelectionChanged()
        {
            if(_updatingRegions)
            {
                return;
            }
            CommitActiveRegion();
            int selected = _regionList.SelectedIndex;
            _activeRegionIndex = selected;

            if(selected >= 0)
            {
                _updatingRegions = true;

                try
                {
                    _wholeImage.Checked = false;
                    LoadRegionFields(_regions[selected]);
                }
                finally
                {
                    _updatingRegions = false;
                }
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

                for(int i = 0; i < _regions.Count; i++)
                {
                    _regionList.Items.Add(FormatRegion(i, _regions[i]));
                }
                _regionList.SelectedIndex = selection >= 0 && selection < _regions.Count ? selection : -1;
                _activeRegionIndex        = _regionList.SelectedIndex;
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
            _x.Value      = region.X;
            _y.Value      = region.Y;
            _width.Value  = region.Width;
            _height.Value = region.Height;
        }

        /// <summary>建立目前座標欄位表示的 ROI。</summary>
        private Roi ReadRegionFields() => new((int)_x.Value, (int)_y.Value, (int)_width.Value, (int)_height.Value);

        /// <summary>將目前欄位寫回選取 ROI，並同步清單項目文字。</summary>
        private void CommitActiveRegion()
        {
            if(_wholeImage.Checked || _activeRegionIndex < 0 || _activeRegionIndex >= _regions.Count)
            {
                return;
            }
            Roi region = ReadRegionFields();
            _regions[_activeRegionIndex] = region;
            bool wasUpdating = _updatingRegions;
            _updatingRegions = true;

            try
            {
                _regionList.Items[_activeRegionIndex] = FormatRegion(_activeRegionIndex, region);
            }
            finally
            {
                _updatingRegions = wasUpdating;
            }
        }

        /// <summary>格式化含 1 起算索引及像素範圍的 ROI 清單項目。</summary>
        private static string FormatRegion(int index, Roi region) => $"ROI {index + 1}：X={region.X}, Y={region.Y}, {region.Width}×{region.Height}";

        /// <summary>新增預設或複製目前 ROI，並將新增項目設為編輯目標。</summary>
        private void AddRegion()
        {
            if(_regions.Count >= 64)
            {
                MessageBox.Show(this, "每個工具最多可設定 64 個 ROI。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            CommitActiveRegion();
            Roi region = _activeRegionIndex >= 0 ? _regions[_activeRegionIndex] : ReadRegionFields();
            _regions.Add(region);
            _updatingRegions = true;

            try
            {
                _wholeImage.Checked = false;
            }
            finally
            {
                _updatingRegions = false;
            }
            RefreshRegionList(_regions.Count - 1);
            LoadRegionFields(region);
            UpdateRegion();
        }

        /// <summary>刪除目前選取 ROI，並選取相鄰區域或切換為全圖。</summary>
        private void RemoveRegion()
        {
            if(_activeRegionIndex < 0 || _activeRegionIndex >= _regions.Count)
            {
                return;
            }
            CommitActiveRegion();
            int selection = _activeRegionIndex;
            _regions.RemoveAt(selection);

            if(_regions.Count == 0)
            {
                _updatingRegions = true;

                try
                {
                    _wholeImage.Checked = true;
                }
                finally
                {
                    _updatingRegions = false;
                }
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

            if(_activeRegionIndex < 0 || target < 0 || target >= _regions.Count)
            {
                return;
            }
            (_regions[_activeRegionIndex], _regions[target]) = (_regions[target], _regions[_activeRegionIndex]);
            RefreshRegionList(target);
            LoadRegionFields(_regions[target]);
            UpdateRegion();
        }

        /// <summary>驗證工具欄位及 ROI 清單，並回傳符合模型規則的工具。</summary>
        private void Accept()
        {
            ToolKind kind = (ToolKind)_kind.SelectedItem!;

            if(kind != ToolKind.Preprocess && !CommitPreprocessingStep())
            {
                return;
            }
            bool blob      = kind is ToolKind.Bright or ToolKind.Dark or ToolKind.GoldenDifference;
            bool advanced  = AdvancedToolRules.IsAdvanced(kind);
            bool composite = CompositeToolRules.IsComposite(kind);
            bool segmented = advanced && kind is not (ToolKind.ColorDifference or ToolKind.EdgePairMeasurement);

            if(string.IsNullOrWhiteSpace(_name.Text) || (blob && ((_maxCount.Value != -1 && _minCount.Value > _maxCount.Value) || (_maxArea.Value != -1 && _minArea.Value > _maxArea.Value))) || (kind == ToolKind.ImageQuality && _minMean.Value > _maxMean.Value) || (kind == ToolKind.QrCode && _maxDecoded.Value != -1 && _minDecoded.Value > _maxDecoded.Value))
            {
                MessageBox.Show(this, "請輸入工具名稱，並確認最小值不大於最大值。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if(!_wholeImage.Checked && (_x.Value + _width.Value > int.MaxValue || _y.Value + _height.Value > int.MaxValue))
            {
                MessageBox.Show(this, "ROI 座標超出有效範圍。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            CommitActiveRegion();
            Roi? region = _wholeImage.Checked || _regions.Count == 0 ? null : _regions[0];

            InspectionTool updated = new(Value.Id, _name.Text.Trim(), kind, _enabled.Checked, region, blob || segmented ? (int)_threshold.Value : 0, blob || segmented ? (int)_minArea.Value : 1, blob ? (int)_minCount.Value : 0, blob ? (int)_maxCount.Value : -1, blob ? (int)_maxArea.Value : -1, (AlignmentMode)_alignment.SelectedItem!, blob ? (Morphology)_morphology.SelectedItem! : Morphology.None, (int)_kernel.SelectedItem!)
            {
                UseFixture = !RecipeRepository.RequiresGolden(kind) && !composite && _useFixture.Checked, Shapes = Value.Shapes, Feature = kind == ToolKind.FeatureLocation ? new FeatureLocationLimits(new Roi((int)_referenceX.Value, (int)_referenceY.Value, (int)_referenceWidth.Value, (int)_referenceHeight.Value), (FeatureDetectorKind)_featureDetector.SelectedItem!, (FeatureMatcherKind)_featureMatcher.SelectedItem!, (int)_featureCount.Value, (double)_featureRatio.Value, (int)_featureInliers.Value, (double)_featureInlierRatio.Value, (double)_featureRms.Value) : null, Position = kind is ToolKind.TemplateLocation or ToolKind.FeatureLocation && _positionEnabled.Checked ? new PositionAcceptance((double)_positionNominalX.Value, (double)_positionNominalY.Value, (double)_positionToleranceX.Value, (double)_positionToleranceY.Value) : null, Regions = _regions.Count > 1 ? _regions.ToArray() : null, Registration = kind == ToolKind.Registration ? new RegistrationLimits((RegistrationMode)_registrationMode.SelectedItem!, (int)_registrationShift.Value, (double)_registrationCorrelation.Value, (double)_registrationPeakGap.Value, (double)_registrationResponse.Value, (double)_registrationAccept.Value) : null, Quality = kind == ToolKind.ImageQuality ? new QualityLimits((int)_qualityDepth.SelectedItem!, (double)_minMean.Value, (double)_maxMean.Value, (double)_minContrast.Value, (double)_minFocus.Value) : null, Qr = kind == ToolKind.QrCode ? new QrLimits((int)_minDecoded.Value, (int)_maxDecoded.Value, _expectedText.Text) : null, Template = kind == ToolKind.TemplateLocation ? new TemplateLimits(new Roi((int)_referenceX.Value, (int)_referenceY.Value, (int)_referenceWidth.Value, (int)_referenceHeight.Value), (double)_matchScore.Value, (double)_peakGap.Value) { EstablishFixture = _establishFixture.Checked, Pattern = _patternEnabled.Checked ? new PatternSearchLimits((double)_patternMinAngle.Value, (double)_patternMaxAngle.Value, (double)_patternAngleStep.Value, (double)_patternMinScale.Value, (double)_patternMaxScale.Value, (double)_patternScaleStep.Value, (double)_patternAcceptMinAngle.Value, (double)_patternAcceptMaxAngle.Value, (double)_patternAcceptMinScale.Value, (double)_patternAcceptMaxScale.Value) : null } : null, Caliper = kind                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                             == ToolKind.Caliper ? new CaliperLimits((CaliperAxis)_caliperAxis.SelectedItem!, (EdgePolarity)_edgePolarity.SelectedItem!, (double)_minimumGradient.Value, _measurePair.Checked, _worldLength.Checked ? 0 : (double)_minimumPx.Value, _worldLength.Checked ? 16384 : (double)_maximumPx.Value) { World = _worldLength.Checked ? new WorldLengthLimits((double)_worldNominal.Value, (double)_worldMinimum.Value, (double)_worldMaximum.Value) : null } : null,
                Advanced   = advanced ? new AdvancedLimits((AdvancedMetric)_advancedMetric.SelectedItem!, segmented && _advancedDark.Checked, (double)_advancedNominal.Value, (double)_advancedMinimum.Value, (double)_advancedMaximum.Value) { CandidateMaximumArea                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                = AdvancedToolRules.SupportsSegmentation(kind) && _candidateMaximumArea.Value >= 0 ? (int)_candidateMaximumArea.Value : null } : null, Composite                                                                                                                                                                                                                                                                                                                            = composite ? new CompositeSettings(kind != ToolKind.RingMeasurement && _worldLength.Checked, kind == ToolKind.ContourArea ? 0 : (double)_compositeRms.Value, kind == ToolKind.EdgePairMeasurement ? new EdgePairSettings(new Roi((int)_referenceX.Value, (int)_referenceY.Value, (int)_referenceWidth.Value, (int)_referenceHeight.Value), (CaliperAxis)_caliperAxis.SelectedItem!, (EdgePolarity)_edgePolarity.SelectedItem!, (CaliperAxis)_secondAxis.SelectedItem!, (EdgePolarity)_secondPolarity.SelectedItem!, (double)_minimumGradient.Value, (int)_edgeSamples.Value) : null) : null, Preprocessing = kind == ToolKind.Preprocess ? new PreprocessingSettings((PreprocessingKind)_preprocessKind.SelectedItem!, (double)_preprocessP1.Value, (double)_preprocessP2.Value, (int)_preprocessKernel.SelectedItem!) { ApplyToGolden                                                                                    = _preprocessGolden.Checked } : null, PreprocessingSteps = kind != ToolKind.Preprocess && _preprocessingSteps.Count > 0 ? _preprocessingSteps.ToArray() : null, AutomaticRoi = _automaticRoi.Checked, Ai = AiToolRules.IsAi(kind) && _aiSelection is { } ai && _aiTask == AiToolRules.Task(kind) && (kind == ToolKind.AiAnomalyDetection || _aiClass.SelectedItem is ClassChoice) ? ai with { AcceptedClass = kind == ToolKind.AiAnomalyDetection ? 0 : ((ClassChoice)_aiClass.SelectedItem!).Index, MinimumConfidence = kind == ToolKind.AiAnomalyDetection ? 0 : (double)_aiConfidence.Value, MaximumAnomalyScore = kind == ToolKind.AiAnomalyDetection ? (double)_aiConfidence.Value : null, Count = kind == ToolKind.AiObjectDetection ? new AiCountLimits((int)_aiMinCount.Value, (int)_aiMaxCount.Value, (double)_aiNms.Value) : null, Coverage = kind == ToolKind.AiSegmentation ? new AiCoverageLimits((double)_aiMinCoverage.Value, (double)_aiMaxCoverage.Value) : null } : null, Barcode = kind == ToolKind.Barcode ? new BarcodeLimits((IndustrialCodeKind)_barcodeKind.SelectedItem!, (CodeMatchMode)_barcodeMatch.SelectedItem!, _barcodeMatch.SelectedItem is CodeMatchMode.Literal ? _barcodeText.Text : "") : null, Ocr = kind == ToolKind.OcrText && _ocrSelection is { } ocr ? ocr with { Layout = (OcrLayout)_ocrLayout.SelectedItem!, ExpectedText = _ocrExact.Checked ? _ocrText.Text.Replace("\r\n", "\n", StringComparison.Ordinal) : "", MinimumConfidence = (double)_ocrConfidence.Value, ExactText = _ocrExact.Checked } : null,
            };

            try
            {
                RecipeRepository.Validate(new Recipe(Guid.NewGuid(), 1, "工具驗證", "", [updated]), null, false);
            }
            catch(ArgumentException ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Value        = updated with { Flow = Value.Flow };
            DialogResult = DialogResult.OK;
        }

        internal static void VerifyCompositeEditors()
        {
            InspectionTool   tool     = new(Guid.NewGuid(), "UI composite", ToolKind.EdgePairMeasurement, true, new Roi(10, 5, 20, 30), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Advanced = new AdvancedLimits(AdvancedMetric.MinimumDistance, false, 4, 3.9, 4.1), Composite = new CompositeSettings(true, .01, new EdgePairSettings(new Roi(30, 5, 20, 30), CaliperAxis.Horizontal, EdgePolarity.Rising, CaliperAxis.Horizontal, EdgePolarity.Falling, 20, 6)) };
            InspectionTool[] fixtures = new[] { tool, tool with { Kind = ToolKind.RingMeasurement, Threshold = 128, MinArea = 10, Advanced = new AdvancedLimits(AdvancedMetric.InnerDiameter, false, 20, 19, 21), Composite = new CompositeSettings(false, 1, null) }, tool with { Kind = ToolKind.ContourArea, Threshold = 128, MinArea = 10, Advanced = new AdvancedLimits(AdvancedMetric.ContourArea, false, 23.2, 23.1, 23.3), Composite = new CompositeSettings(true, 0, null) } };

            foreach(InspectionTool fixture in fixtures)
            {
                using ToolEditor editor = new(fixture);
                editor.CreateControl();
                editor.Accept();

                if(editor.DialogResult != DialogResult.OK || editor.Value != fixture)
                {
                    throw new InvalidDataException("複合量測固定編輯器未完整往返設定：" + fixture.Kind);
                }
            }
        }

        internal static void VerifyPositionEditors()
        {
            InspectionTool   tool   = new(Guid.NewGuid(), "UI position", ToolKind.TemplateLocation, true, new Roi(0, 0, 100, 100), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Template = new TemplateLimits(new Roi(10, 10, 20, 20), .9, .05), Position = new PositionAcceptance(19.5, 19.5, 1.25, 2.5) };
            using ToolEditor editor = new(tool);
            editor.CreateControl();
            editor.Accept();

            if(editor.DialogResult != DialogResult.OK || editor.Value != tool)
            {
                throw new InvalidDataException("中心位置允收固定編輯器未完整往返設定。");
            }
        }

        internal static void VerifyRegistrationEditor()
        {
            InspectionTool   tool   = new(Guid.NewGuid(), "UI registration", ToolKind.Registration, true, new Roi(20, 16, 150, 128), 0, 1, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Registration = new RegistrationLimits(RegistrationMode.EccAffine, 12, .85, .05, .35, 3.5) };
            using ToolEditor editor = new(tool);
            editor.CreateControl();
            editor.Accept();

            if(editor.DialogResult != DialogResult.OK || editor.Value != tool)
            {
                throw new InvalidDataException("影像配準固定編輯器未完整往返設定。");
            }
        }

        private sealed record ClassChoice(int Index, string Label)
        {
            public override string ToString() => $"{Index}: {Label}";
        }
    }
}
