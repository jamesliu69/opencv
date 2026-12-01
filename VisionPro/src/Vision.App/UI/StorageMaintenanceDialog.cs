namespace VisionPro
{
    internal sealed partial class StorageMaintenanceDialog : Form
    {
        private readonly Func<bool>                 _authorized;
        private readonly StorageMaintenanceSettings _original;
        private readonly StorageMaintenanceStore    _store;

        internal StorageMaintenanceDialog(StorageMaintenanceStore store, Func<bool> authorized)
        {
            _store      = store;
            _authorized = authorized;

            if(!_authorized())
            {
                throw new UnauthorizedAccessException("儲存維護設定僅限管理員。");
            }
            _original = _store.Load();
            InitializeComponent();
            _warning.Value    = _original.WarningMiB;
            _minimum.Value    = _original.MinimumMiB;
            _enabled.Checked  = _original.AutoBackupEnabled;
            _destination.Text = _original.DestinationDirectory;
            _hours.Value      = _original.IntervalHours;
            _retry.Value      = _original.RetryMinutes;
            _consent.Checked  = _original.AutoBackupEnabled;
            var status = _store.LoadStatus();
            _status.Text = status is null ? "尚無自動備份執行紀錄。" : $"最近執行 UTC {status.AttemptUtc:yyyy-MM-dd HH:mm:ss}：{status.Detail}\r\n" + $"最近成功：{status.LastSuccessUtc?.ToString("u") ?? "無"} {status.LastSuccessArchive}";
            var capacity = StorageCapacity.Evaluate(_original, StorageCapacity.ReadFreeBytes(_store.DataRoot));
            _capacity.Text = capacity.FreeBytes is long free ? $"可用容量 {free / (double)StorageMaintenanceSettings.MiB:N0} MiB ({capacity.Level})" : "無法取得容量";
        }

        private void BrowseClicked(object? sender, EventArgs e)
        {
            if(!_authorized())
            {
                Close();
                return;
            }
            using var picker = new FolderBrowserDialog { Description = "選擇既有受控備份目錄", UseDescriptionForTitle = true };

            if(picker.ShowDialog(this) == DialogResult.OK)
            {
                _destination.Text = picker.SelectedPath;
            }
        }

        private void SaveClicked(object? sender, EventArgs e)
        {
            try
            {
                if(!_authorized())
                {
                    throw new UnauthorizedAccessException("管理員授權已失效。");
                }

                if(_enabled.Checked && !_consent.Checked)
                {
                    throw new InvalidOperationException("請確認 ZIP 未加密及目的地資料保管責任。");
                }
                var value = new StorageMaintenanceSettings((int)_warning.Value, (int)_minimum.Value, _enabled.Checked, _destination.Text.Trim(), (int)_hours.Value, (int)_retry.Value);
                _store.Save(value, _original);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
