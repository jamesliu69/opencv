namespace VisionPro
{
    internal sealed partial class MaintenanceDialog
    {
        internal static void VerifyUi(Action<bool, string> check)
        {
            bool allowed = true;
            int  calls   = 0;

            using var administrator = new MaintenanceDialog(() => allowed, _ =>
            {
                calls++;
                return "壓縮摘要";
            }, () => "已保護");
            administrator.CreateControl();
            check(administrator._compact.Enabled && administrator._refresh.Enabled && administrator._auditProtectionStatus.ReadOnly, "管理員稽核維護固定控件");
            allowed = false;
            administrator.UpdateControls();
            check(!administrator._compact.Enabled && !administrator._refresh.Enabled && calls == 0, "權限撤銷立即停用稽核維護，未執行壓縮");
        }
    }
}
