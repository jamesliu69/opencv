using System.Globalization;
using static VisionPro.QualityStatistics;

namespace VisionPro
{
    internal sealed partial class SpcSettingsDialog : Form
    {
        private readonly Action<string, string, string>? _audit;
        private readonly Func<bool>                      _authorized;
        private readonly Dictionary<Guid, string>        _groups;
        private readonly MeasurementKey                  _key;
        private readonly string?                         _revision;
        private readonly SpcSample[]                     _samples;
        private readonly SpcSettingsStore                _store;

        internal SpcSettingsDialog(MeasurementKey key, IReadOnlyList<SpcSample> samples, SpcSettingsStore store, Func<bool> authorized, Action<string, string, string>? audit)
        {
            _key        = key;
            _samples    = samples.OrderBy(x => x.Timestamp).ThenBy(x => x.RequestId).ToArray();
            _store      = store;
            _authorized = authorized;
            _audit      = audit;

            if(!Allowed())
            {
                throw new UnauthorizedAccessException("目前沒有 SPC 設定權限。");
            }
            var snapshot = store.Load(key);
            _revision = snapshot?.Revision;
            _groups   = snapshot?.Specification.Subgroups?.ToDictionary(x => x.Key, x => x.Value) ?? [];
            InitializeComponent();
            _identity.Text = $"{key.Tool.ToolName} / {key.Measurement} ({key.Unit})\r\n" + $"Recipe {key.Tool.Recipe.RecipeId:D} / v{key.Tool.Recipe.RecipeVersion}　Tool {key.Tool.ToolId:D}\r\n" + $"SHA-256 {key.Tool.Recipe.RecipeHash}";

            if(snapshot?.Specification is { } spec)
            {
                _lower.Text           = spec.LowerLimit?.ToString("R", CultureInfo.InvariantCulture);
                _upper.Text           = spec.UpperLimit?.ToString("R", CultureInfo.InvariantCulture);
                _conditions.Text      = spec.MeasurementConditions;
                _confirmed.Checked    = spec.ConditionsConfirmed;
                _stable.Checked       = spec.ProcessStable;
                _distribution.Checked = spec.DistributionSuitable;
            }
            _samplesGrid.RowCount   =  _samples.Length;
            _conditions.TextChanged += (_, _) => _confirmed.Checked = _stable.Checked = _distribution.Checked = false;
            UpdateGroupStatus();
        }

        internal bool Saved { get; private set; }

        private bool Allowed()
        {
            try
            {
                return _authorized();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            if(!Allowed())
            {
                Close();
                return;
            }
            _authorizationTimer.Start();
        }

        private void CheckAuthorization(object? sender, EventArgs e)
        {
            if(!Allowed())
            {
                _authorizationTimer.Stop();
                Close();
            }
        }

        private void SampleValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
        {
            if(e.RowIndex < 0 || e.RowIndex >= _samples.Length)
            {
                return;
            }
            var x = _samples[e.RowIndex];

            e.Value = e.ColumnIndex switch
                      {
                          0     => x.Timestamp.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
                          1     => x.Serial,
                          2     => x.Lot,
                          3     => x.Value.ToString("R", CultureInfo.InvariantCulture),
                          4     => _groups.GetValueOrDefault(x.RequestId, ""),
                          5     => x.RequestId.ToString("D"),
                          var _ => null,
                      };
        }

        private void AssignClicked(object? sender, EventArgs e) => ModifyGroups(remove: false);
        private void RemoveClicked(object? sender, EventArgs e) => ModifyGroups(remove: true);

        private void ModifyGroups(bool remove)
        {
            if(!Allowed())
            {
                Close();
                return;
            }
            string name = _groupId.Text.Trim();

            if(!remove && (name.Length is < 1 or > 100 || name.Any(char.IsControl)))
            {
                ShowError("請填寫明確子組 ID（1～100 字）。");
                return;
            }
            var selected = _samplesGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).Where(i => i >= 0 && i < _samples.Length).Select(i => _samples[i].RequestId).Distinct().ToArray();

            if(selected.Length == 0)
            {
                ShowError("請先選取要修改的工件列。");
                return;
            }

            if(!remove)
            {
                var selectedSet = selected.ToHashSet();
                int total       = _groups.Count(x => x.Value == name && !selectedSet.Contains(x.Key)) + selected.Length;

                if(total > 10)
                {
                    ShowError("同一子組最多 10 件，包含目前篩選之外的既有工件。");
                    return;
                }
            }

            foreach(Guid id in selected)
            {
                if(remove)
                {
                    _groups.Remove(id);
                }
                else
                {
                    _groups[id] = name;
                }
            }
            _confirmed.Checked = _stable.Checked = _distribution.Checked = false;
            _samplesGrid.Invalidate();
            UpdateGroupStatus();
        }

        private void UpdateGroupStatus()
        {
            int assigned = _samples.Count(x => _groups.ContainsKey(x.RequestId));
            _groupStatus.Text = $"本篩選有效工件：{_samples.Length:N0}　已指派：{assigned:N0}　未指派：{_samples.Length - assigned:N0}　篩選外既有指派：{_groups.Count - assigned:N0}　（Ctrl / Shift 多選）";
        }

        private void SaveClicked(object? sender, EventArgs e)
        {
            if(!Allowed())
            {
                Close();
                return;
            }

            try
            {
                if(!double.TryParse(_lower.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double lower) || !double.TryParse(_upper.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double upper))
                {
                    throw new ArgumentException("規格上下限必須為數值，使用小數點 .（與量測單位相同）。");
                }
                var spec = new CapabilitySpecification(_key, lower, upper, _conditions.Text, _confirmed.Checked, _stable.Checked, _distribution.Checked, _groups, SubgroupMode.Explicit);
                SpcSettingsStore.Validate(spec);
                string target = $"{_key.Tool.Recipe.RecipeId:D}/v{_key.Tool.Recipe.RecipeVersion}/{_key.Tool.ToolId:D}/{_key.Measurement}/{_key.Unit}";
                _audit?.Invoke("SpcSettingsSave", target, "Requested");

                if(!Allowed())
                {
                    throw new UnauthorizedAccessException("SPC 設定權限已失效。");
                }
                _store.Save(spec, _revision);
                Saved = true;

                try
                {
                    _audit?.Invoke("SpcSettingsSave", target, "Success");
                }
                catch(Exception auditError) when(auditError is not OutOfMemoryException)
                {
                    AppLog.For("Alarm", "SPC", "AUDIT_FAULT").Error(auditError, "SPC 設定已儲存但稽核失敗");
                    ShowError("設定已儲存，但稽核記錄失敗：" + auditError.Message);
                }
                DialogResult = DialogResult.OK;
                Close();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                ShowError(ex.Message);
            }
        }

        private void ShowError(string message) => MessageBox.Show(this, message, "SPC 設定", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
