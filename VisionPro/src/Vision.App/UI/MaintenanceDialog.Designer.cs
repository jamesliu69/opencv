using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace VisionPro;

partial class MaintenanceDialog
{
    /// <summary>承載對話框標題、權限、分頁與狀態列的根版面。</summary>
    private TableLayoutPanel _layout = null!;
    /// <summary>顯示維護對話框標題的固定標籤。</summary>
    private Label _title = null!;
    /// <summary>顯示登入角色可執行維護工作的固定標籤。</summary>
    private Label _permission = null!;
    /// <summary>顯示資料根磁碟可用容量與警示狀態的固定標籤。</summary>
    private Label _diskStatus = null!;
    /// <summary>顯示目前備份、還原、清理或設定操作狀態的固定標籤。</summary>
    private Label _status = null!;
    /// <summary>切換備份、還原及保留清理工作頁的固定分頁控制項。</summary>
    private TabControl _tabs = null!;
    /// <summary>提供手動及自動全資料根備份設定的分頁。</summary>
    private TabPage _backupTab = null!;
    /// <summary>提供 ZIP 驗證與隔離還原操作的分頁。</summary>
    private TabPage _restoreTab = null!;
    /// <summary>提供保留天數、預覽及受控清理操作的分頁。</summary>
    private TabPage _retentionTab = null!;
    /// <summary>分組手動全根 ZIP 目的路徑與建立按鈕的容器。</summary>
    private GroupBox _manualBackupGroup = null!;
    /// <summary>排列手動備份目的路徑、選擇與建立按鈕的固定版面。</summary>
    private TableLayoutPanel _manualBackupLayout = null!;
    /// <summary>輸入新手動 ZIP 備份目的完整路徑的文字欄位。</summary>
    private TextBox _backupPath = null!;
    /// <summary>開啟 ZIP 儲存對話框設定手動備份目的路徑的按鈕。</summary>
    private Button _chooseBackup = null!;
    /// <summary>建立並驗證手動全資料根 ZIP 的按鈕。</summary>
    private Button _createBackup = null!;
    /// <summary>分組每日自動備份時間、目的地及保留份數設定的容器。</summary>
    private GroupBox _automaticBackupGroup = null!;
    /// <summary>排列每日自動備份啟用、時間、目的地及保留份數欄位的版面。</summary>
    private TableLayoutPanel _automaticBackupLayout = null!;
    /// <summary>設定是否啟用每日自動備份的核取方塊。</summary>
    private CheckBox _automaticEnabled = null!;
    /// <summary>設定每日自動備份本機執行時間的時間選擇器。</summary>
    private DateTimePicker _automaticTime = null!;
    /// <summary>輸入每日自動備份 ZIP 目的資料夾的文字欄位。</summary>
    private TextBox _automaticDirectory = null!;
    /// <summary>開啟資料夾選擇器設定自動備份目的地的按鈕。</summary>
    private Button _chooseAutomaticDirectory = null!;
    /// <summary>設定自動備份目的資料夾保留份數的數值欄位。</summary>
    private NumericUpDown _automaticRetention = null!;
    /// <summary>保存每日自動備份與保留政策 XML 設定的按鈕。</summary>
    private Button _saveAutomaticSettings = null!;
    /// <summary>顯示 XML 自動備份設定讀取或保存狀態的固定標籤。</summary>
    private Label _automaticStatus = null!;
    /// <summary>排列 ZIP 選擇、驗證、還原目的地及還原按鈕的固定版面。</summary>
    private TableLayoutPanel _restoreLayout = null!;
    /// <summary>輸入要驗證或還原之 ZIP 備份路徑的文字欄位。</summary>
    private TextBox _archivePath = null!;
    /// <summary>開啟檔案選擇器指定要驗證或還原 ZIP 的按鈕。</summary>
    private Button _chooseArchive = null!;
    /// <summary>輸入隔離還原目的資料夾的文字欄位。</summary>
    private TextBox _restoreDestination = null!;
    /// <summary>開啟資料夾選擇器指定隔離還原目的地的按鈕。</summary>
    private Button _chooseRestoreDestination = null!;
    /// <summary>重新驗證所選 ZIP 清單與逐檔 SHA-256 的按鈕。</summary>
    private Button _verifyBackup = null!;
    /// <summary>將已驗證 ZIP 還原至新目錄的按鈕。</summary>
    private Button _restoreBackup = null!;
    /// <summary>排列各類 rolling Log 與結果影像保留天數欄位的固定版面。</summary>
    private TableLayoutPanel _retentionControls = null!;
    /// <summary>設定 Application rolling Log 保留天數的數值欄位。</summary>
    private NumericUpDown _applicationLogDays = null!;
    /// <summary>設定 Inspection rolling Log 保留天數的數值欄位。</summary>
    private NumericUpDown _inspectionLogDays = null!;
    /// <summary>設定 Camera rolling Log 保留天數的數值欄位。</summary>
    private NumericUpDown _cameraLogDays = null!;
    /// <summary>設定 Communication rolling Log 保留天數的數值欄位。</summary>
    private NumericUpDown _communicationLogDays = null!;
    /// <summary>設定 Alarm rolling Log 保留天數的數值欄位。</summary>
    private NumericUpDown _alarmLogDays = null!;
    /// <summary>顯示建議的 Audit Log 保留天數但禁止一般清理修改的數值欄位。</summary>
    private NumericUpDown _auditLogDays = null!;
    /// <summary>設定 OK 結果來源影像及疊圖保留天數的數值欄位。</summary>
    private NumericUpDown _okImageDays = null!;
    /// <summary>設定 NG 結果來源影像及疊圖保留天數的數值欄位。</summary>
    private NumericUpDown _ngImageDays = null!;
    /// <summary>顯示但不允許一般清理修改 Inspection CSV 保留設定的數值欄位。</summary>
    private NumericUpDown _inspectionCsvDays = null!;
    /// <summary>顯示但不允許一般清理修改 Measurement CSV 保留設定的數值欄位。</summary>
    private NumericUpDown _measurementCsvDays = null!;
    /// <summary>說明稽核、檢測 CSV 與配方歷史保留限制的固定標籤。</summary>
    private Label _retentionNote = null!;
    /// <summary>逐筆列出預覽清理路徑、類別、大小、時間及理由的清單。</summary>
    private ListView _cleanupList = null!;
    /// <summary>顯示清理候選相對路徑的清單欄位標題。</summary>
    private ColumnHeader _pathColumn = null!;
    /// <summary>顯示清理候選資料類別的清單欄位標題。</summary>
    private ColumnHeader _categoryColumn = null!;
    /// <summary>顯示清理候選檔案大小的清單欄位標題。</summary>
    private ColumnHeader _sizeColumn = null!;
    /// <summary>顯示清理候選最後寫入 UTC 時間的清單欄位標題。</summary>
    private ColumnHeader _lastWriteColumn = null!;
    /// <summary>顯示清理期限及略過原因的清單欄位標題。</summary>
    private ColumnHeader _reasonColumn = null!;
    /// <summary>顯示稽核鏈保護狀態與回呼摘要的固定容器。</summary>
    private TableLayoutPanel _auditProtectionLayout = null!;
    /// <summary>顯示稽核鏈保護狀態標題的固定標籤。</summary>
    private Label _auditProtectionLabel = null!;
    /// <summary>顯示稽核鏈保護狀態回呼內容的固定標籤。</summary>
    private Label _auditProtectionStatus = null!;
    /// <summary>顯示稽核狀態完整文字提示的固定 ToolTip 元件。</summary>
    private ToolTip _auditToolTip = null!;
    /// <summary>依目前保留政策產生唯讀清理預覽的按鈕。</summary>
    private Button _previewCleanup = null!;
    /// <summary>經再次確認後套用 Administrator 限定清理計畫的按鈕。</summary>
    private Button _applyCleanup = null!;
    /// <summary>提醒使用者清理角色限制與受保護資料類別的固定標籤。</summary>
    private Label _cleanupPermission = null!;
    /// <summary>關閉維護對話框的固定按鈕。</summary>
    private Button _close = null!;

    /// <summary>建立維護對話框所有固定控制項與其 Designer 版面。</summary>
    private void InitializeComponent()
    {
        var resources = new ComponentResourceManager(typeof(MaintenanceDialog));
        SuspendLayout();
        _layout = new TableLayoutPanel();
        _title = new Label();
        _permission = new Label();
        _diskStatus = new Label();
        _status = new Label();
        _tabs = new TabControl();
        _backupTab = new TabPage();
        _restoreTab = new TabPage();
        _retentionTab = new TabPage();
        _manualBackupGroup = new GroupBox();
        _manualBackupLayout = new TableLayoutPanel();
        _backupPath = new TextBox();
        _chooseBackup = new Button();
        _createBackup = new Button();
        _automaticBackupGroup = new GroupBox();
        _automaticBackupLayout = new TableLayoutPanel();
        _automaticEnabled = new CheckBox();
        _automaticTime = new DateTimePicker();
        _automaticDirectory = new TextBox();
        _chooseAutomaticDirectory = new Button();
        _automaticRetention = new NumericUpDown();
        _saveAutomaticSettings = new Button();
        _automaticStatus = new Label();
        _restoreLayout = new TableLayoutPanel();
        _archivePath = new TextBox();
        _chooseArchive = new Button();
        _restoreDestination = new TextBox();
        _chooseRestoreDestination = new Button();
        _verifyBackup = new Button();
        _restoreBackup = new Button();
        _retentionControls = new TableLayoutPanel();
        _applicationLogDays = new NumericUpDown();
        _inspectionLogDays = new NumericUpDown();
        _cameraLogDays = new NumericUpDown();
        _communicationLogDays = new NumericUpDown();
        _alarmLogDays = new NumericUpDown();
        _auditLogDays = new NumericUpDown();
        _okImageDays = new NumericUpDown();
        _ngImageDays = new NumericUpDown();
        _inspectionCsvDays = new NumericUpDown();
        _measurementCsvDays = new NumericUpDown();
        _retentionNote = new Label();
        _cleanupList = new ListView();
        _pathColumn = new ColumnHeader();
        _categoryColumn = new ColumnHeader();
        _sizeColumn = new ColumnHeader();
        _lastWriteColumn = new ColumnHeader();
        _reasonColumn = new ColumnHeader();
        _auditProtectionLayout = new TableLayoutPanel();
        _auditProtectionLabel = new Label();
        _auditProtectionStatus = new Label();
        _auditToolTip = new ToolTip();
        _previewCleanup = new Button();
        _applyCleanup = new Button();
        _cleanupPermission = new Label();
        _close = new Button();
        ((System.ComponentModel.ISupportInitialize)_automaticRetention).BeginInit();
        ((System.ComponentModel.ISupportInitialize)_applicationLogDays).BeginInit();
        ((System.ComponentModel.ISupportInitialize)_inspectionLogDays).BeginInit();
        ((System.ComponentModel.ISupportInitialize)_cameraLogDays).BeginInit();
        ((System.ComponentModel.ISupportInitialize)_communicationLogDays).BeginInit();
        ((System.ComponentModel.ISupportInitialize)_alarmLogDays).BeginInit();
        ((System.ComponentModel.ISupportInitialize)_auditLogDays).BeginInit();
        ((System.ComponentModel.ISupportInitialize)_okImageDays).BeginInit();
        ((System.ComponentModel.ISupportInitialize)_ngImageDays).BeginInit();
        ((System.ComponentModel.ISupportInitialize)_inspectionCsvDays).BeginInit();
        ((System.ComponentModel.ISupportInitialize)_measurementCsvDays).BeginInit();
        foreach (NumericUpDown input in new[]
        {
            _applicationLogDays, _inspectionLogDays, _cameraLogDays, _communicationLogDays,
            _alarmLogDays, _auditLogDays, _inspectionCsvDays, _measurementCsvDays
        })
        {
            input.Minimum = 1;
            input.Maximum = 36500;
            input.DecimalPlaces = 0;
            input.Increment = 1;
            input.Width = 72;
        }
        _applicationLogDays.Value = 90;
        _inspectionLogDays.Value = 180;
        _cameraLogDays.Value = 90;
        _communicationLogDays.Value = 90;
        _alarmLogDays.Value = 365;
        _auditLogDays.Value = 365;
        _inspectionCsvDays.Value = 365;
        _measurementCsvDays.Value = 365;
        foreach (NumericUpDown input in new[] { _okImageDays, _ngImageDays })
        {
            input.Minimum = 0;
            input.Maximum = 36500;
            input.DecimalPlaces = 0;
            input.Increment = 1;
            input.Width = 72;
        }
        _okImageDays.Value = 7;
        _ngImageDays.Value = 180;

        _layout.Dock = DockStyle.Fill;
        _layout.Padding = new Padding(12);
        _layout.ColumnCount = 1;
        _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _layout.RowCount = 4;
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
        _layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        _layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
        _layout.Controls.Add(_title, 0, 0);
        _layout.Controls.Add(_permission, 0, 1);
        _layout.Controls.Add(_tabs, 0, 2);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        footer.Controls.Add(_close);
        footer.Controls.Add(_diskStatus);
        footer.Controls.Add(_status);
        _layout.Controls.Add(footer, 0, 3);

        _title.Dock = DockStyle.Fill;
        _title.Text = resources.GetString("_title.Text")!;
        _title.Font = new Font("Microsoft JhengHei UI", 16F, FontStyle.Bold);
        _title.TextAlign = ContentAlignment.MiddleLeft;
        _permission.Dock = DockStyle.Fill;
        _permission.TextAlign = ContentAlignment.MiddleLeft;
        _permission.ForeColor = Color.FromArgb(88, 98, 110);
        _tabs.Dock = DockStyle.Fill;
        _tabs.Controls.AddRange([_backupTab, _restoreTab, _retentionTab]);
        _backupTab.Text = resources.GetString("_backupTab.Text")!;
        _restoreTab.Text = resources.GetString("_restoreTab.Text")!;
        _retentionTab.Text = resources.GetString("_retentionTab.Text")!;

        _manualBackupGroup.Text = resources.GetString("_manualBackupGroup.Text")!;
        _manualBackupGroup.Dock = DockStyle.Fill;
        _manualBackupGroup.Padding = new Padding(10);
        _manualBackupLayout.Dock = DockStyle.Top;
        _manualBackupLayout.AutoSize = true;
        _manualBackupLayout.ColumnCount = 3;
        _manualBackupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _manualBackupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120F));
        _manualBackupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150F));
        _manualBackupLayout.RowCount = 1;
        _manualBackupLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));
        _manualBackupLayout.Controls.Add(_backupPath, 0, 0);
        _manualBackupLayout.Controls.Add(_chooseBackup, 1, 0);
        _manualBackupLayout.Controls.Add(_createBackup, 2, 0);
        _backupPath.Dock = DockStyle.Fill;
        _backupPath.PlaceholderText = resources.GetString("_backupPath.PlaceholderText")!;
        _chooseBackup.Dock = DockStyle.Fill;
        _chooseBackup.Text = resources.GetString("_chooseBackup.Text")!;
        _chooseBackup.Click += ChooseBackupClicked;
        _createBackup.Dock = DockStyle.Fill;
        _createBackup.Text = resources.GetString("_createBackup.Text")!;
        _createBackup.Click += CreateBackupClicked;
        _manualBackupGroup.Controls.Add(_manualBackupLayout);

        _automaticBackupGroup.Text = resources.GetString("_automaticBackupGroup.Text")!;
        _automaticBackupGroup.Dock = DockStyle.Fill;
        _automaticBackupGroup.Padding = new Padding(10);
        _automaticBackupLayout.Dock = DockStyle.Fill;
        _automaticBackupLayout.ColumnCount = 6;
        _automaticBackupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _automaticBackupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _automaticBackupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105F));
        _automaticBackupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _automaticBackupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _automaticBackupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145F));
        _automaticBackupLayout.RowCount = 3;
        _automaticBackupLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
        _automaticBackupLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
        _automaticBackupLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
        _automaticBackupLayout.Controls.Add(_automaticEnabled, 0, 0);
        _automaticBackupLayout.Controls.Add(new Label
        {
            Text = resources.GetString("automaticTimeLabel.Text")!,
            AutoSize = true,
            Margin = new Padding(8, 9, 4, 0)
        }, 1, 0);
        _automaticBackupLayout.Controls.Add(_automaticTime, 2, 0);
        _automaticBackupLayout.Controls.Add(new Label
        {
            Text = resources.GetString("automaticRetentionLabel.Text")!,
            AutoSize = true,
            Margin = new Padding(8, 9, 4, 0)
        }, 3, 0);
        _automaticBackupLayout.Controls.Add(_automaticRetention, 4, 0);
        _automaticBackupLayout.Controls.Add(_saveAutomaticSettings, 5, 0);
        var autoDestinationLabel = new Label
        {
            Text = resources.GetString("automaticDestinationLabel.Text")!,
            AutoSize = true,
            Margin = new Padding(4, 10, 4, 0)
        };
        _automaticBackupLayout.Controls.Add(autoDestinationLabel, 0, 1);
        _automaticBackupLayout.SetColumnSpan(autoDestinationLabel, 2);
        _automaticBackupLayout.Controls.Add(_automaticDirectory, 2, 1);
        _automaticBackupLayout.SetColumnSpan(_automaticDirectory, 3);
        _automaticBackupLayout.Controls.Add(_chooseAutomaticDirectory, 5, 1);
        _automaticBackupLayout.Controls.Add(_automaticStatus, 0, 2);
        _automaticBackupLayout.SetColumnSpan(_automaticStatus, 6);
        _automaticEnabled.Text = resources.GetString("_automaticEnabled.Text")!;
        _automaticEnabled.AutoSize = true;
        _automaticEnabled.Margin = new Padding(4, 8, 4, 0);
        _automaticTime.Format = DateTimePickerFormat.Custom;
        _automaticTime.CustomFormat = resources.GetString("_automaticTime.CustomFormat")!;
        _automaticTime.ShowUpDown = true;
        _automaticTime.Width = 100;
        _automaticTime.Value = new DateTime(2000, 1, 1, 2, 0, 0);
        _automaticDirectory.Dock = DockStyle.Fill;
        _automaticDirectory.PlaceholderText = resources.GetString("_automaticDirectory.PlaceholderText")!;
        _chooseAutomaticDirectory.Dock = DockStyle.Fill;
        _chooseAutomaticDirectory.Text = resources.GetString("_chooseAutomaticDirectory.Text")!;
        _chooseAutomaticDirectory.Click += ChooseAutomaticDirectoryClicked;
        _automaticRetention.Minimum = 1;
        _automaticRetention.Maximum = 3650;
        _automaticRetention.Value = 14;
        _automaticRetention.Width = 90;
        _automaticStatus.Dock = DockStyle.Fill;
        _automaticStatus.Text = resources.GetString("_automaticStatus.Text")!;
        _automaticStatus.TextAlign = ContentAlignment.MiddleLeft;
        _saveAutomaticSettings.Dock = DockStyle.Fill;
        _saveAutomaticSettings.Text = resources.GetString("_saveAutomaticSettings.Text")!;
        _saveAutomaticSettings.Click += SaveAutomaticSettingsClicked;
        _automaticBackupGroup.Controls.Add(_automaticBackupLayout);

        var backupLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 1, RowCount = 2 };
        backupLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        backupLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 90F));
        backupLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        backupLayout.Controls.Add(_manualBackupGroup, 0, 0);
        backupLayout.Controls.Add(_automaticBackupGroup, 0, 1);
        _backupTab.Controls.Add(backupLayout);

        _restoreLayout.Dock = DockStyle.Top;
        _restoreLayout.Padding = new Padding(10);
        _restoreLayout.ColumnCount = 3;
        _restoreLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _restoreLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130F));
        _restoreLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150F));
        _restoreLayout.RowCount = 3;
        _restoreLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        _restoreLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        _restoreLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
        _restoreLayout.Controls.Add(_archivePath, 0, 0);
        _restoreLayout.Controls.Add(_chooseArchive, 1, 0);
        _restoreLayout.Controls.Add(_verifyBackup, 2, 0);
        _restoreLayout.Controls.Add(_restoreDestination, 0, 1);
        _restoreLayout.Controls.Add(_chooseRestoreDestination, 1, 1);
        _restoreLayout.Controls.Add(_restoreBackup, 2, 1);
        _archivePath.Dock = DockStyle.Fill;
        _archivePath.PlaceholderText = resources.GetString("_archivePath.PlaceholderText")!;
        _chooseArchive.Dock = DockStyle.Fill;
        _chooseArchive.Text = resources.GetString("_chooseArchive.Text")!;
        _chooseArchive.Click += ChooseArchiveClicked;
        _verifyBackup.Dock = DockStyle.Fill;
        _verifyBackup.Text = resources.GetString("_verifyBackup.Text")!;
        _verifyBackup.Click += VerifyBackupClicked;
        _restoreDestination.Dock = DockStyle.Fill;
        _restoreDestination.PlaceholderText = resources.GetString("_restoreDestination.PlaceholderText")!;
        _chooseRestoreDestination.Dock = DockStyle.Fill;
        _chooseRestoreDestination.Text = resources.GetString("_chooseRestoreDestination.Text")!;
        _chooseRestoreDestination.Click += ChooseRestoreDestinationClicked;
        _restoreBackup.Dock = DockStyle.Fill;
        _restoreBackup.Text = resources.GetString("_restoreBackup.Text")!;
        _restoreBackup.Click += RestoreBackupClicked;
        _restoreLayout.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = resources.GetString("restoreInformation.Text")!,
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 2);
        _restoreLayout.SetColumnSpan(_restoreLayout.GetControlFromPosition(0, 2)!, 3);
        _restoreTab.Controls.Add(_restoreLayout);

        _retentionControls.Dock = DockStyle.Fill;
        _retentionControls.ColumnCount = 2;
        _retentionControls.RowCount = 5;
        for (int column = 0; column < 2; column++)
            _retentionControls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        for (int row = 0; row < 5; row++)
            _retentionControls.RowStyles.Add(new RowStyle(SizeType.Percent, 20F));
        TableLayoutPanel[] policyCells =
        [
            new(), new(), new(), new(), new(), new(), new(), new(), new(), new()
        ];
        Label[] policyLabels =
        [
            new() { Text = resources.GetString("policyApplicationLog.Text")!, AutoSize = true },
            new() { Text = resources.GetString("policyInspectionLog.Text")!, AutoSize = true },
            new() { Text = resources.GetString("policyCameraLog.Text")!, AutoSize = true },
            new() { Text = resources.GetString("policyCommunicationLog.Text")!, AutoSize = true },
            new() { Text = resources.GetString("policyAlarmLog.Text")!, AutoSize = true },
            new() { Text = resources.GetString("policyAuditLog.Text")!, AutoSize = true },
            new() { Text = resources.GetString("policyOkImage.Text")!, AutoSize = true },
            new() { Text = resources.GetString("policyNgImage.Text")!, AutoSize = true },
            new() { Text = resources.GetString("policyInspectionCsv.Text")!, AutoSize = true },
            new() { Text = resources.GetString("policyMeasurementCsv.Text")!, AutoSize = true }
        ];
        NumericUpDown[] policyInputs =
        [
            _applicationLogDays, _inspectionLogDays, _cameraLogDays, _communicationLogDays,
            _alarmLogDays, _auditLogDays, _okImageDays, _ngImageDays, _inspectionCsvDays, _measurementCsvDays
        ];
        for (int index = 0; index < policyCells.Length; index++)
        {
            policyCells[index].Dock = DockStyle.Fill;
            policyCells[index].ColumnCount = 2;
            policyCells[index].RowCount = 1;
            policyCells[index].ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            policyCells[index].ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 78F));
            policyLabels[index].Dock = DockStyle.Fill;
            policyLabels[index].AutoSize = false;
            policyLabels[index].TextAlign = ContentAlignment.MiddleLeft;
            policyCells[index].Controls.Add(policyLabels[index], 0, 0);
            policyCells[index].Controls.Add(policyInputs[index], 1, 0);
            _retentionControls.Controls.Add(policyCells[index], index % 2, index / 2);
        }
        _auditLogDays.Enabled = false;
        _inspectionCsvDays.Enabled = false;
        _measurementCsvDays.Enabled = false;
        _retentionNote.Dock = DockStyle.Fill;
        _retentionNote.AutoEllipsis = true;
        _retentionNote.AutoSize = false;
        _retentionNote.Padding = new Padding(8);
        _retentionNote.Text = resources.GetString("_retentionNote.Text")!;
        _retentionNote.ForeColor = Color.FromArgb(88, 98, 110);
        _auditProtectionLayout.Dock = DockStyle.Fill;
        _auditProtectionLayout.ColumnCount = 1;
        _auditProtectionLayout.RowCount = 2;
        _auditProtectionLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
        _auditProtectionLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
        _auditProtectionLayout.Controls.Add(_auditProtectionLabel, 0, 0);
        _auditProtectionLayout.Controls.Add(_auditProtectionStatus, 0, 1);
        foreach (Label label in new[] { _auditProtectionLabel, _auditProtectionStatus })
        {
            label.Dock = DockStyle.Fill;
            label.AutoSize = false;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
        }
        _auditProtectionLabel.Text = resources.GetString("_auditProtectionLabel.Text")!;
        _auditProtectionStatus.Text = resources.GetString("_auditProtectionStatus.Text")!;
        var retentionNoticeLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1
        };
        retentionNoticeLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65F));
        retentionNoticeLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35F));
        retentionNoticeLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        retentionNoticeLayout.Controls.Add(_retentionNote, 0, 0);
        retentionNoticeLayout.Controls.Add(_auditProtectionLayout, 1, 0);
        _cleanupList.Dock = DockStyle.Fill;
        _cleanupList.View = View.Details;
        _cleanupList.FullRowSelect = true;
        _cleanupList.GridLines = true;
        _cleanupList.MultiSelect = false;
        _cleanupList.HideSelection = false;
        _pathColumn.Text = resources.GetString("_pathColumn.Text")!;
        _pathColumn.Width = 320;
        _categoryColumn.Text = resources.GetString("_categoryColumn.Text")!;
        _categoryColumn.Width = 130;
        _sizeColumn.Text = resources.GetString("_sizeColumn.Text")!;
        _sizeColumn.Width = 100;
        _lastWriteColumn.Text = resources.GetString("_lastWriteColumn.Text")!;
        _lastWriteColumn.Width = 165;
        _reasonColumn.Text = resources.GetString("_reasonColumn.Text")!;
        _reasonColumn.Width = 400;
        _cleanupList.Columns.AddRange([_pathColumn, _categoryColumn, _sizeColumn, _lastWriteColumn, _reasonColumn]);
        _previewCleanup.Text = resources.GetString("_previewCleanup.Text")!;
        _previewCleanup.AutoSize = true;
        _previewCleanup.MinimumSize = new Size(120, 34);
        _previewCleanup.Click += PreviewCleanupClicked;
        _applyCleanup.Text = resources.GetString("_applyCleanup.Text")!;
        _applyCleanup.AutoSize = true;
        _applyCleanup.MinimumSize = new Size(120, 34);
        _applyCleanup.Click += ApplyCleanupClicked;
        _cleanupPermission.Text = resources.GetString("_cleanupPermission.Text")!;
        _cleanupPermission.AutoSize = true;
        var cleanupButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true
        };
        cleanupButtons.Controls.AddRange([_previewCleanup, _applyCleanup, _cleanupPermission]);
        var retentionLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(6),
            ColumnCount = 1,
            RowCount = 4
        };
        retentionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        retentionLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 180F));
        retentionLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56F));
        retentionLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        retentionLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
        retentionLayout.Controls.Add(_retentionControls, 0, 0);
        retentionLayout.Controls.Add(retentionNoticeLayout, 0, 1);
        retentionLayout.Controls.Add(_cleanupList, 0, 2);
        retentionLayout.Controls.Add(cleanupButtons, 0, 3);
        _retentionTab.Controls.Add(retentionLayout);

        _status.Dock = DockStyle.Fill;
        _status.AutoSize = false;
        _status.Width = 380;
        _status.Height = 34;
        _status.AutoEllipsis = true;
        _status.Text = resources.GetString("_status.Text")!;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _diskStatus.AutoSize = false;
        _diskStatus.Width = 300;
        _diskStatus.Height = 34;
        _diskStatus.AutoEllipsis = true;
        _diskStatus.Margin = new Padding(12, 8, 12, 0);
        _diskStatus.Text = resources.GetString("_diskStatus.Text")!;
        _diskStatus.TextAlign = ContentAlignment.MiddleRight;
        _close.Text = resources.GetString("_close.Text")!;
        _close.Size = new Size(100, 34);
        _close.Click += (_, _) => Close();

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Font = new Font("Microsoft JhengHei UI", 9F);
        ClientSize = new Size(1180, 800);
        MinimumSize = new Size(900, 640);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        Controls.Add(_layout);
        ((System.ComponentModel.ISupportInitialize)_automaticRetention).EndInit();
        ((System.ComponentModel.ISupportInitialize)_measurementCsvDays).EndInit();
        ((System.ComponentModel.ISupportInitialize)_inspectionCsvDays).EndInit();
        ((System.ComponentModel.ISupportInitialize)_ngImageDays).EndInit();
        ((System.ComponentModel.ISupportInitialize)_okImageDays).EndInit();
        ((System.ComponentModel.ISupportInitialize)_auditLogDays).EndInit();
        ((System.ComponentModel.ISupportInitialize)_alarmLogDays).EndInit();
        ((System.ComponentModel.ISupportInitialize)_communicationLogDays).EndInit();
        ((System.ComponentModel.ISupportInitialize)_cameraLogDays).EndInit();
        ((System.ComponentModel.ISupportInitialize)_inspectionLogDays).EndInit();
        ((System.ComponentModel.ISupportInitialize)_applicationLogDays).EndInit();
        resources.ApplyResources(this, "$this");
        ResumeLayout(false);
    }

    /// <summary>釋放維護對話框持有的 ToolTip 元件及基底表單資源。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) _auditToolTip?.Dispose();
        base.Dispose(disposing);
    }

}
