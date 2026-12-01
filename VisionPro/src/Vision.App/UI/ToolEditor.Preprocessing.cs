namespace VisionPro
{
    internal sealed partial class ToolEditor
    {
        /// <summary>保存此工具專用的有序前處理草稿，確認前不修改來源工具。</summary>
        private readonly List<PreprocessingSettings> _preprocessingSteps       = [];
        /// <summary>指出共用參數欄位正在編輯的步驟，-1 表示尚未加入清單。</summary>
        private          int                         _activePreprocessingIndex = -1;
        /// <summary>重建步驟清單期間抑制選取事件回寫。</summary>
        private          bool                        _updatingPreprocessing;

        /// <summary>載入既有工具步驟並連接固定清單及排序按鈕。</summary>
        private void InitializePreprocessingSequence(InspectionTool tool)
        {
            if(tool.PreprocessingSteps is { } steps)
            {
                _preprocessingSteps.AddRange(steps);
            }
            _preprocessingList.SelectedIndexChanged += (_, _) => SelectPreprocessingStep();
            _addPreprocessing.Click                 += (_, _) => AddPreprocessingStep();
            _applyPreprocessing.Click               += (_, _) => CommitPreprocessingStep();
            _removePreprocessing.Click              += (_, _) => RemovePreprocessingStep();
            _movePreprocessingUp.Click              += (_, _) => MovePreprocessingStep(-1);
            _movePreprocessingDown.Click            += (_, _) => MovePreprocessingStep(1);
            _automaticRoi.CheckedChanged            += (_, _) => UpdateRegion();
            RefreshPreprocessingSteps(_preprocessingSteps.Count > 0 ? 0 : -1);
        }

        /// <summary>由共用欄位建立並驗證單一步驟，無效時保留使用者輸入。</summary>
        private PreprocessingSettings? ReadPreprocessingStep()
        {
            var step = new PreprocessingSettings((PreprocessingKind)_preprocessKind.SelectedItem!, (double)_preprocessP1.Value, (double)_preprocessP2.Value, (int)_preprocessKernel.SelectedItem!) { ApplyToGolden = _preprocessGolden.Checked };

            try
            {
                PreprocessingRules.ValidateStep(step);
            }
            catch(ArgumentException error)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            return step;
        }

        /// <summary>將欄位提交至目前步驟，供切換、排序與確認共用。</summary>
        private bool CommitPreprocessingStep()
        {
            if(_activePreprocessingIndex < 0)
            {
                return true;
            }
            var step = ReadPreprocessingStep();

            if(step is null)
            {
                return false;
            }
            _preprocessingSteps[_activePreprocessingIndex] = step;
            _updatingPreprocessing                         = true;

            try
            {
                _preprocessingList.Items[_activePreprocessingIndex] = FormatPreprocessingStep(_activePreprocessingIndex, step);
            }
            finally
            {
                _updatingPreprocessing = false;
            }
            return true;
        }

        /// <summary>切換步驟前保存原欄位，驗證失敗時還原清單選取。</summary>
        private void SelectPreprocessingStep()
        {
            if(_updatingPreprocessing)
            {
                return;
            }
            int selected = _preprocessingList.SelectedIndex;

            if(!CommitPreprocessingStep())
            {
                _updatingPreprocessing = true;

                try
                {
                    _preprocessingList.SelectedIndex = _activePreprocessingIndex;
                }
                finally
                {
                    _updatingPreprocessing = false;
                }
                return;
            }
            _activePreprocessingIndex = selected;

            if(selected >= 0)
            {
                LoadPreprocessingStep(_preprocessingSteps[selected]);
            }
            UpdatePreprocessingSequenceControls();
        }

        /// <summary>將已驗證步驟載入共用運算、參數與基準圖欄位。</summary>
        private void LoadPreprocessingStep(PreprocessingSettings step)
        {
            _preprocessKind.SelectedItem = step.Kind;
            ConfigurePreprocessing(true);
            _preprocessP1.Value            = (decimal)step.Parameter1;
            _preprocessP2.Value            = (decimal)step.Parameter2;
            _preprocessKernel.SelectedItem = step.Kernel;
            _preprocessGolden.Checked      = step.ApplyToGolden;
        }

        /// <summary>依執行順序呈現步驟、參數及基準圖套用狀態。</summary>
        private static string FormatPreprocessingStep(int index, PreprocessingSettings step) => $"{index + 1}. {PreprocessingRules.Describe(step.Kind).Name}  ({step.Parameter1:g}, {step.Parameter2:g}, K={step.Kernel})" + (step.ApplyToGolden ? "  含基準圖" : "");

        /// <summary>重建有序步驟清單並載入指定編輯目標。</summary>
        private void RefreshPreprocessingSteps(int selected)
        {
            _updatingPreprocessing = true;
            _preprocessingList.BeginUpdate();

            try
            {
                _preprocessingList.Items.Clear();

                for(int index = 0; index < _preprocessingSteps.Count; index++)
                    _preprocessingList.Items.Add(FormatPreprocessingStep(index, _preprocessingSteps[index]));
                _preprocessingList.SelectedIndex = selected;
                _activePreprocessingIndex        = selected;
            }
            finally
            {
                _preprocessingList.EndUpdate();
                _updatingPreprocessing = false;
            }

            if(selected >= 0)
            {
                LoadPreprocessingStep(_preprocessingSteps[selected]);
            }
            UpdatePreprocessingSequenceControls();
        }

        /// <summary>將目前參數加入清單，步數受共用模型上限約束。</summary>
        private void AddPreprocessingStep()
        {
            if(_preprocessingSteps.Count >= PreprocessingRules.MaximumSteps || !CommitPreprocessingStep())
            {
                return;
            }
            var step = ReadPreprocessingStep();

            if(step is null)
            {
                return;
            }
            _preprocessingSteps.Add(step);
            RefreshPreprocessingSteps(_preprocessingSteps.Count - 1);
        }

        /// <summary>明確移除選取步驟，允許刪除正在修正的無效輸入。</summary>
        private void RemovePreprocessingStep()
        {
            if(_activePreprocessingIndex < 0)
            {
                return;
            }
            int selected = _activePreprocessingIndex;
            _preprocessingSteps.RemoveAt(selected);
            RefreshPreprocessingSteps(Math.Min(selected, _preprocessingSteps.Count - 1));
        }

        /// <summary>保存編輯內容後調整選取步驟的執行順序。</summary>
        private void MovePreprocessingStep(int delta)
        {
            int target = _activePreprocessingIndex + delta;

            if(_activePreprocessingIndex < 0 || target < 0 || target >= _preprocessingSteps.Count || !CommitPreprocessingStep())
            {
                return;
            }
            (_preprocessingSteps[_activePreprocessingIndex], _preprocessingSteps[target]) = (_preprocessingSteps[target], _preprocessingSteps[_activePreprocessingIndex]);
            RefreshPreprocessingSteps(target);
        }

        /// <summary>獨立節點使用單一參數，其他工具展開專用步驟清單及可用操作。</summary>
        private void UpdatePreprocessingSequenceControls()
        {
            bool sequence                                                          = _kind.SelectedItem is not ToolKind.Preprocess;
            _preprocessingList.Visible           = _preprocessingListLabel.Visible = _preprocessingActions.Visible = sequence;
            _preprocessTable.RowStyles[0].Height = sequence ? 120 : 0;
            _preprocessTable.RowStyles[1].Height = sequence ? 42 : 0;
            _addPreprocessing.Enabled            = _preprocessingSteps.Count < PreprocessingRules.MaximumSteps;
            bool selected                                                 = _activePreprocessingIndex >= 0;
            _applyPreprocessing.Enabled    = _removePreprocessing.Enabled = selected;
            _movePreprocessingUp.Enabled   = selected && _activePreprocessingIndex > 0;
            _movePreprocessingDown.Enabled = selected && _activePreprocessingIndex < _preprocessingSteps.Count - 1;
            _preprocessUnavailable.Visible = sequence && _preprocessingSteps.Count == 0;
        }

        /// <summary>保留已勾選的自動 ROI 設定供明確解除，並提示不相容的工具或檢區。</summary>
        private void UpdateAutomaticRoi()
        {
            bool supported       = _kind.SelectedItem is ToolKind kind && AdvancedToolRules.SupportsSegmentation(kind);
            bool singleRectangle = Value.Shapes is null                && _regions.Count <= 1;
            ShowFields(supported || _automaticRoi.Checked, _automaticRoi);
            _automaticRoi.Enabled = supported       && singleRectangle || _automaticRoi.Checked;
            _automaticRoi.Text    = singleRectangle && supported ? "依篩選後物件外框建立 ROI" : "請先解除自動 ROI，或改用支援的單一矩形／全圖";
        }

        /// <summary>驗證工具專用步驟的往返、編輯、排序、刪增及獨立節點相容性。</summary>
        internal static void VerifyPreprocessingEditor()
        {
            PreprocessingSettings[] steps =
            [
                new(PreprocessingKind.GaussianBlur, 0, 0, 3),
                new(PreprocessingKind.FixedThreshold, 128, 0, 0) { ApplyToGolden = true },
            ];
            var              tool   = new InspectionTool(Guid.NewGuid(), "工具前處理 UI", ToolKind.BlobAnalysis, true, new Roi(2, 3, 20, 30), 128, 5, 0, -1, -1, AlignmentMode.Fixed, Morphology.None, 3) { Advanced = new AdvancedLimits(AdvancedMetric.Count, false, 1, 0, 10) { CandidateMaximumArea = 500 }, AutomaticRoi = true, PreprocessingSteps = steps };
            using ToolEditor editor = new(tool);
            editor.CreateControl();
            editor.Accept();

            if(editor.DialogResult != DialogResult.OK || editor.Value.AutomaticRoi != tool.AutomaticRoi || editor.Value.Advanced != tool.Advanced || !editor.Value.PreprocessingSteps!.SequenceEqual(steps))
            {
                throw new InvalidDataException("工具自有前處理、自動 ROI 或候選面積上限未完整往返。");
            }
            editor._preprocessingList.SelectedIndex = 1;
            editor._preprocessP1.Value              = 140;
            editor.MovePreprocessingStep(-1);

            if(editor._preprocessingSteps[0] != steps[1] with { Parameter1 = 140 } || editor._preprocessingSteps[1] != steps[0])
            {
                throw new InvalidDataException("前處理步驟編輯或排序未保存。");
            }
            editor.RemovePreprocessingStep();
            editor.AddPreprocessingStep();

            if(editor._preprocessingSteps.Count != 2 || editor._preprocessingSteps.Any(step => step != steps[0]))
            {
                throw new InvalidDataException("前處理刪增步驟未依選取參數保存。");
            }
            editor._automaticRoi.Checked = false;
            editor._kind.SelectedItem    = ToolKind.LineFit;

            if(editor._preprocessingSteps.Count != 2)
            {
                throw new InvalidDataException("切換量測工具遺失工具前處理。");
            }
            InspectionTool   standalone = tool with { Kind = ToolKind.Preprocess, Advanced = null, AutomaticRoi = false, Threshold = 0, MinArea = 1, PreprocessingSteps = null, Preprocessing = steps[0] };
            using ToolEditor nodeEditor = new(standalone);
            nodeEditor.CreateControl();
            nodeEditor.Accept();

            if(nodeEditor.DialogResult != DialogResult.OK || nodeEditor.Value.Preprocessing != standalone.Preprocessing || nodeEditor.Value.PreprocessingSteps is not null)
            {
                throw new InvalidDataException("獨立前處理節點未維持單一步驟設定。");
            }
        }
    }
}
