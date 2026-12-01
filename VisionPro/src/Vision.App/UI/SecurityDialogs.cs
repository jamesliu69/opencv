using VisionPro.Security;

namespace VisionPro.UI
{
    internal static class SecurityDialogs
    {
        /// <summary>切換至管理員；只有管理員已設定密碼時才顯示密碼欄位。</summary>
        internal static AuthSession? SwitchToAdministrator(IWin32Window owner, SecurityStore store)
        {
            var session = store.SwitchToAdministrator();

            if(session is not null)
            {
                return session;
            }
            using var form = new CredentialDialog("切換為 admin", "請輸入管理員密碼。", false, false);

            form.Submit = (_, password, _) =>
            {
                session = store.SwitchToAdministrator(password);

                if(session is null)
                {
                    throw new UnauthorizedAccessException("管理員密碼不正確。");
                }
                return true;
            };
            return form.ShowDialog(owner) == DialogResult.OK ? session : null;
        }

        internal static void ManageUsers(IWin32Window? owner, SecurityStore store, AuthSession session)
        {
            store.Require(session, SecurityPermission.ManageUsers);
            using var form = new UserManagementDialog(store, session);
            form.ShowDialog(owner);
        }

        internal static string RoleText(SecurityRole role) => role switch
                                                              {
                                                                  SecurityRole.Administrator => "管理員",
                                                                  SecurityRole.Engineer      => "工程師",
                                                                  SecurityRole.Operator      => "操作員",
                                                                  SecurityRole.Viewer        => "檢視者",
                                                                  var _                      => "未知",
                                                              };

        internal static void ShowError(IWin32Window owner, Exception ex)
        {
            string message = ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException ? ex.Message : "安全設定檔操作失敗，請確認檔案狀態與存取權限。";
            MessageBox.Show(owner, message, "安全驗證", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
