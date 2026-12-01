using System.Globalization;

namespace VisionPro
{
    /// <summary>以左側量測清單搭配右側單一固定輸入組編輯 SPC 規格。</summary>
    internal sealed partial class CapabilitySpecificationDialog : Form
    {
        /// <summary>依量測鍵暫存唯一固定輸入組的文字與確認狀態。</summary>
        private readonly Dictionary<QualityStatistics.MeasurementKey, EditorState>                               _editorStates = [];
        /// <summary>此編輯器可選取的 Recipe／工具／量測識別清單。</summary>
        private readonly QualityStatistics.MeasurementKey[]                                                      _measurementKeys;
        /// <summary>保存目前已載入與未顯示的規格，避免編輯可見項目時遺失其他 Recipe 項目。</summary>
        private readonly Dictionary<QualityStatistics.MeasurementKey, QualityStatistics.CapabilitySpecification> _specifications;
        /// <summary>追蹤唯一輸入組目前代表的量測，以在切換選取時保存原項目。</summary>
        private          QualityStatistics.MeasurementKey?                                                       _activeKey;
        /// <summary>避免程式載入欄位期間將控件變更事件誤存為使用者編輯。</summary>
        private          bool                                                                                    _loading;

        /// <summary>以量測項目及目前規格初始化編輯器，不讀寫任何檔案。</summary>
        internal CapabilitySpecificationDialog(IEnumerable<QualityStatistics.MeasurementKey> measurementKeys, IReadOnlyList<QualityStatistics.CapabilitySpecification>? specifications = null)
        {
            ArgumentNullException.ThrowIfNull(measurementKeys);
            var suppliedKeys = measurementKeys.ToArray();

            if(suppliedKeys.Any(key => key is null))
            {
                throw new ArgumentException("量測識別不可為空白。", nameof(measurementKeys));
            }
            _measurementKeys = suppliedKeys.Distinct().OrderBy(x => x.Tool.Recipe.RecipeId).ThenBy(x => x.Tool.Recipe.RecipeVersion).ThenBy(x => x.Tool.Recipe.RecipeHash, StringComparer.Ordinal).ThenBy(x => x.Tool.ToolId).ThenBy(x => x.Tool.ToolName, StringComparer.Ordinal).ThenBy(x => x.Measurement, StringComparer.Ordinal).ThenBy(x => x.Unit, StringComparer.Ordinal).ToArray();

            if(_measurementKeys.Length == 0)
            {
                throw new ArgumentException("至少須提供一個量測項目。", nameof(measurementKeys));
            }

            foreach(var key in _measurementKeys)
            {
                CapabilitySpecificationStore.ValidateSpecification(new QualityStatistics.CapabilitySpecification(key, 0, null, "", false, false, false, null));
            }
            _specifications = [];

            foreach(QualityStatistics.CapabilitySpecification specification in specifications ?? [])
            {
                CapabilitySpecificationStore.ValidateSpecification(specification);

                if(!_specifications.TryAdd(specification.Key, specification with { Subgroups = null }))
                {
                    throw new ArgumentException("目前規格包含重複量測項目。", nameof(specifications));
                }
            }

            foreach(QualityStatistics.MeasurementKey key in _measurementKeys)
            {
                if(!_specifications.TryGetValue(key, out QualityStatistics.CapabilitySpecification? specification))
                {
                    specification = new QualityStatistics.CapabilitySpecification(key, null, null, "", false, false, false, null);
                }
                _editorStates.Add(key, EditorState.From(specification));
            }
            _loading = true;
            InitializeComponent();

            // 單欄清單的欄寬隨可視寬度調整，避免固定欄寬大於清單寬度而出現水平捲軸。
            _measurements.ClientSizeChanged += (_, _) => _measurementColumn.Width = _measurements.ClientSize.Width;
            _measurementColumn.Width        =  _measurements.ClientSize.Width;

            foreach(QualityStatistics.MeasurementKey key in _measurementKeys)
            {
                _measurements.Items.Add(new ListViewItem(ListKey(key)) { Tag = key });
            }
            _measurements.Items[0].Selected = true;
            _loading                        = false;
            LoadEditor(_measurementKeys[0]);
            UpdateSubgroupInputs();
            _lowerLimit.AccessibleName    = _lowerLabel.Text;
            _upperLimit.AccessibleName    = _upperLabel.Text;
            _windowMinutes.AccessibleName = _windowMinutesLabel.Text;
            _anchorUtc.AccessibleName     = _anchorUtcLabel.Text;
            DialogSizing.FitToWorkingArea(this);
        }

        /// <summary>取得通過輸入驗證並由使用者確認的規格清單。</summary>
        internal IReadOnlyList<QualityStatistics.CapabilitySpecification> Specifications { get; private set; } = [];

        /// <summary>保存目前欄位狀態並載入新選取量測的既有欄位值。</summary>
        private void MeasurementSelectionChanged(object? sender, EventArgs e)
        {
            if(_loading)
            {
                return;
            }
            SaveCurrentEditor();
            LoadSelectedEditor();
        }

        /// <summary>將唯一輸入組內容暫存至目前量測，不變更其他量測規格。</summary>
        private void SaveCurrentEditor()
        {
            if(_activeKey is not QualityStatistics.MeasurementKey key)
            {
                return;
            }
            _editorStates[key] = new EditorState(_lowerLimit.Text, _upperLimit.Text, _conditions.Text, _conditionsConfirmed.Checked, _processStable.Checked, _distributionSuitable.Checked, _byLot.Checked ? SubgroupMode.ByLot : _byTimeWindow.Checked ? SubgroupMode.ByTimeWindow : SubgroupMode.None, _windowMinutes.Value.ToString(CultureInfo.InvariantCulture), _anchorUtc.Text);
        }

        /// <summary>將選取量測的暫存值載入同一組固定輸入控件。</summary>
        private void LoadSelectedEditor()
        {
            if(_measurements.SelectedItems.Count != 1)
            {
                _activeKey           = null;
                _editorPanel.Enabled = false;
                return;
            }
            QualityStatistics.MeasurementKey key = (QualityStatistics.MeasurementKey)_measurements.SelectedItems[0].Tag!;
            LoadEditor(key);
        }

        /// <summary>以指定量測鍵載入右側唯一一組欄位並更新目前編輯項目。</summary>
        private void LoadEditor(QualityStatistics.MeasurementKey key)
        {
            _editorPanel.Enabled = true;
            _activeKey           = key;
            EditorState state = _editorStates[key];
            _loading                      = true;
            _selectedMeasurement.Text     = DisplayKey(key);
            _lowerLimit.Text              = state.LowerLimit;
            _upperLimit.Text              = state.UpperLimit;
            _conditions.Text              = state.MeasurementConditions;
            _conditionsConfirmed.Checked  = state.ConditionsConfirmed;
            _processStable.Checked        = state.ProcessStable;
            _distributionSuitable.Checked = state.DistributionSuitable;
            _noSubgroups.Checked          = state.SubgroupMode == SubgroupMode.None;
            _byLot.Checked                = state.SubgroupMode == SubgroupMode.ByLot;
            _byTimeWindow.Checked         = state.SubgroupMode == SubgroupMode.ByTimeWindow;
            _windowMinutes.Value          = int.TryParse(state.WindowMinutes, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) && minutes >= 0 && minutes <= int.MaxValue ? minutes : 0;
            _anchorUtc.Text               = state.AnchorUtc;
            _loading                      = false;
            UpdateSubgroupInputs();
        }

        /// <summary>依目前子組 RadioButton 狀態啟用或停用時間窗欄位。</summary>
        private void SubgroupModeChanged(object? sender, EventArgs e)
        {
            if(!_loading)
            {
                UpdateSubgroupInputs();
            }
        }

        /// <summary>只在選取 ByTimeWindow 時啟用窗口及 UTC 錨點輸入。</summary>
        private void UpdateSubgroupInputs()
        {
            _windowMinutes.Enabled = _byTimeWindow.Checked;
            _anchorUtc.Enabled     = _byTimeWindow.Checked;
        }

        /// <summary>驗證全部可見規格，失敗時提示錯誤並留在編輯器。</summary>
        private void AcceptClicked(object? sender, EventArgs e)
        {
            if(!TryBuildSpecifications(out IReadOnlyList<QualityStatistics.CapabilitySpecification> result, out QualityStatistics.MeasurementKey? invalidKey, out string error))
            {
                if(invalidKey is not null)
                {
                    int index = Array.IndexOf(_measurementKeys, invalidKey);

                    if(index >= 0)
                    {
                        _measurements.Items[index].Selected = true;
                    }
                }
                MessageBox.Show(this, error, "SPC 規格輸入無效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _lowerLimit.Focus();
                return;
            }
            Specifications = result;
            DialogResult   = DialogResult.OK;
            Close();
        }

        /// <summary>建立完整回傳清單；同時保留目前清單未顯示的 Recipe 規格。</summary>
        private bool TryBuildSpecifications(out IReadOnlyList<QualityStatistics.CapabilitySpecification> result, out QualityStatistics.MeasurementKey? invalidKey, out string error)
        {
            SaveCurrentEditor();
            Dictionary<QualityStatistics.MeasurementKey, QualityStatistics.CapabilitySpecification> updated = new(_specifications);

            foreach(QualityStatistics.MeasurementKey key in _measurementKeys)
            {
                try
                {
                    updated[key] = CreateSpecification(key, _editorStates[key]);
                }
                catch(ArgumentException ex)
                {
                    result     = [];
                    invalidKey = key;
                    error      = $"{DisplayKey(key)}：{ex.Message}";
                    return false;
                }
            }
            result     = updated.Values.OrderBy(x => x.Key.Tool.Recipe.RecipeId).ThenBy(x => x.Key.Tool.Recipe.RecipeVersion).ThenBy(x => x.Key.Tool.Recipe.RecipeHash, StringComparer.Ordinal).ThenBy(x => x.Key.Tool.ToolId).ThenBy(x => x.Key.Measurement, StringComparer.Ordinal).ThenBy(x => x.Key.Unit, StringComparer.Ordinal).ToArray();
            invalidKey = null;
            error      = "";
            return true;
        }

        /// <summary>把目前項目的文字輸入解析成規格並套用共用持久化驗證。</summary>
        private QualityStatistics.CapabilitySpecification CreateSpecification(QualityStatistics.MeasurementKey key, EditorState state)
        {
            double? lower = ParseLimit(state.LowerLimit, "LSL");
            double? upper = ParseLimit(state.UpperLimit, "USL");

            if(lower is null && upper is null)
            {
                throw new ArgumentException("至少須輸入 LSL 或 USL。");
            }

            if(lower is double lsl && upper is double usl && lsl >= usl)
            {
                throw new ArgumentException("雙側規格須符合 LSL < USL。");
            }
            int?            windowMinutes = null;
            DateTimeOffset? anchor        = null;

            if(state.SubgroupMode == SubgroupMode.ByTimeWindow)
            {
                if(!int.TryParse(state.WindowMinutes, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) || minutes <= 0)
                {
                    throw new ArgumentException("時間窗分鐘數必須是大於零的整數。");
                }

                string[] formats =
                [
                    "yyyy-MM-dd'T'HH:mm:ss'Z'",
                    "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
                ];

                if(!DateTimeOffset.TryParseExact(state.AnchorUtc, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset utc) || utc.Offset != TimeSpan.Zero)
                {
                    throw new ArgumentException("時間窗錨點須是明確的 UTC ISO 8601 時間，結尾需為 Z。");
                }
                windowMinutes = minutes;
                anchor        = utc;
            }
            QualityStatistics.CapabilitySpecification specification = new(key, lower, upper, state.MeasurementConditions, state.ConditionsConfirmed, state.ProcessStable, state.DistributionSuitable, null, state.SubgroupMode, windowMinutes, anchor);
            CapabilitySpecificationStore.ValidateSpecification(specification);
            return specification;
        }

        /// <summary>依 invariant culture 解析一端可留空的有限規格數值。</summary>
        private static double? ParseLimit(string text, string name)
        {
            if(string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            if(!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                throw new ArgumentException($"{name} 必須是有限的 invariant 數值。");
            }
            return value;
        }

        /// <summary>組合 Recipe、工具、量測與單位識別供清單及錯誤訊息顯示。</summary>
        private static string DisplayKey(QualityStatistics.MeasurementKey key) => $"{key.Tool.Recipe.RecipeId:N} v{key.Tool.Recipe.RecipeVersion} / {key.Tool.ToolName} / {key.Measurement} ({key.Unit})";

        /// <summary>清單項目只顯示 Recipe 識別前 8 碼以免出現水平捲軸；完整識別顯示於右側已選項目。</summary>
        private static string ListKey(QualityStatistics.MeasurementKey key) => $"{key.Tool.Recipe.RecipeId.ToString("N")[..8]} v{key.Tool.Recipe.RecipeVersion} / {key.Tool.ToolName} / {key.Measurement} ({key.Unit})";

        /// <summary>保存一個量測項目在固定輸入控件中的原始編輯文字。</summary>
        private sealed record EditorState(string LowerLimit, string UpperLimit, string MeasurementConditions, bool ConditionsConfirmed, bool ProcessStable, bool DistributionSuitable, SubgroupMode SubgroupMode, string WindowMinutes, string AnchorUtc)
        {
            /// <summary>由已載入的規格建立可往返編輯的欄位狀態。</summary>
            internal static EditorState From(QualityStatistics.CapabilitySpecification specification) => new(specification.LowerLimit?.ToString("R", CultureInfo.InvariantCulture) ?? "", specification.UpperLimit?.ToString("R", CultureInfo.InvariantCulture) ?? "", specification.MeasurementConditions, specification.ConditionsConfirmed, specification.ProcessStable, specification.DistributionSuitable, specification.SubgroupMode, specification.SubgroupWindowMinutes?.ToString(CultureInfo.InvariantCulture) ?? "", specification.SubgroupAnchorUtc is DateTimeOffset anchor ? anchor.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture) : "");
        }
    }
}
