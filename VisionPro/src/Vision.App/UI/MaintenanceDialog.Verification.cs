using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Resources;
using VisionPro.Security;

namespace VisionPro;

internal sealed partial class MaintenanceDialog
{
    /// <summary>不顯示視窗地驗證維護對話框的角色權限與固定操作按鈕狀態。</summary>
    internal static void VerifyUi(Action<bool, string> check)
    {
        ArgumentNullException.ThrowIfNull(check);
        VerifyResourceStrings(check);
        var resources = new ComponentResourceManager(typeof(MaintenanceDialog));
        using var administrator = new MaintenanceDialog("K06-ui-data-root", SecurityRole.Administrator);
        administrator.CreateControl();
        check(administrator._createBackup.Enabled && administrator._verifyBackup.Enabled &&
            administrator._restoreBackup.Enabled && administrator._previewCleanup.Enabled &&
            administrator._applyCleanup.Enabled, "MaintenanceDialog Administrator 可執行全部維護操作");

        using var engineer = new MaintenanceDialog("K06-ui-data-root", SecurityRole.Engineer);
        engineer.CreateControl();
        check(engineer._createBackup.Enabled && engineer._verifyBackup.Enabled &&
            engineer._restoreBackup.Enabled && engineer._previewCleanup.Enabled &&
            !engineer._applyCleanup.Enabled, "MaintenanceDialog Engineer 可備份/驗證/還原/預覽且不可執行清理");

        using var operatorDialog = new MaintenanceDialog("K06-ui-data-root", SecurityRole.Operator);
        operatorDialog.CreateControl();
        check(!operatorDialog._createBackup.Enabled && !operatorDialog._verifyBackup.Enabled &&
            !operatorDialog._restoreBackup.Enabled && !operatorDialog._previewCleanup.Enabled &&
            !operatorDialog._applyCleanup.Enabled && operatorDialog._permission.Text.Contains("不具備", StringComparison.Ordinal),
            "MaintenanceDialog Operator 操作停用並顯示權限原因");

        using var viewer = new MaintenanceDialog("K06-ui-data-root", SecurityRole.Viewer);
        viewer.CreateControl();
        check(!viewer._createBackup.Enabled && !viewer._verifyBackup.Enabled &&
            !viewer._restoreBackup.Enabled && !viewer._applyCleanup.Enabled,
            "MaintenanceDialog Viewer 操作停用");

        using var auditCallbacks = new MaintenanceDialog("K06-ui-data-root", SecurityRole.Administrator,
            _ => "壓縮摘要", () => "稽核鏈有效");
        auditCallbacks.Size = auditCallbacks.MinimumSize;
        auditCallbacks.CreateControl();
        auditCallbacks.PerformLayout();
        string longAuditStatus = new('稽', 300);
        auditCallbacks._auditProtectionStatus.Text = longAuditStatus;
        auditCallbacks._auditToolTip.SetToolTip(auditCallbacks._auditProtectionStatus, longAuditStatus);
        Control noticeParent = auditCallbacks._retentionNote.Parent!;
        check(auditCallbacks._readAuditProtectionStatus is not null &&
            auditCallbacks._auditProtectionLabel.Text == resources.GetString("_auditProtectionLabel.Text") &&
            auditCallbacks._auditProtectionLayout.Parent == noticeParent &&
            !auditCallbacks._retentionNote.Bounds.IntersectsWith(auditCallbacks._auditProtectionLayout.Bounds) &&
            noticeParent.ClientRectangle.Contains(auditCallbacks._retentionNote.Bounds) &&
            noticeParent.ClientRectangle.Contains(auditCallbacks._auditProtectionLayout.Bounds) &&
            auditCallbacks._auditProtectionStatus.AutoEllipsis &&
            auditCallbacks._auditToolTip.GetToolTip(auditCallbacks._auditProtectionStatus) == longAuditStatus,
            "MaintenanceDialog 稽核回呼及固定狀態標籤已設定");
        using var noAuditCallbacks = new MaintenanceDialog("K06-ui-data-root", SecurityRole.Administrator);
        noAuditCallbacks.CreateControl();
        check(noAuditCallbacks._readAuditProtectionStatus is null &&
            noAuditCallbacks._auditProtectionLayout.Visible == false &&
            noAuditCallbacks._retentionNote.Text.Contains(
                resources.GetString("AuditCompactionUnavailable")!, StringComparison.Ordinal),
            "MaintenanceDialog 缺少稽核回呼時顯示入口未提供且隱藏狀態標籤");
    }

    /// <summary>切到保留清理頁、放入一列範例並回報清理清單的欄寬總和與可視寬度，供 UI 測試確認不出現水平捲軸並留下截圖。</summary>
    internal (int ColumnsWidth, int VisibleWidth) SelectRetentionTabForVerification()
    {
        _tabs.SelectedTab = _retentionTab;
        _cleanupList.Items.Add(new ListViewItem(["Logs/Application/Application-2026-11-01.txt", "Application Log",
            "20 MiB", "2026-11-01 09:00:00", "已超過 90 天保留期限"]));
        PerformLayout();
        int columnsWidth = 0;
        foreach (ColumnHeader column in _cleanupList.Columns) columnsWidth += column.Width;
        return (columnsWidth, _cleanupList.ClientSize.Width);
    }

    /// <summary>逐一確認 MaintenanceDialog.resx 的每個資源鍵都能解析成非空白字串。</summary>
    private static void VerifyResourceStrings(Action<bool, string> check)
    {
        var resources = new ComponentResourceManager(typeof(MaintenanceDialog));
        ResourceSet? resourceSet = resources.GetResourceSet(CultureInfo.InvariantCulture,
            createIfNotExists: true, tryParents: true);
        if (resourceSet is null)
        {
            check(false, "MaintenanceDialog.resx 可載入");
            return;
        }
        int count = 0;
        foreach (DictionaryEntry entry in resourceSet)
        {
            string key = (string)entry.Key;
            string? value = resources.GetString(key, CultureInfo.InvariantCulture);
            check(!string.IsNullOrWhiteSpace(value), $"MaintenanceDialog.resx 資源鍵 {key} 可解析為非空白字串");
            count++;
        }
        check(count > 0, "MaintenanceDialog.resx 含有資源鍵");
    }

}
