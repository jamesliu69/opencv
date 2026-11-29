using VisionPro.Security;

namespace VisionPro.UI;

internal static class SecurityDialogs
{
    /// <summary>顯示登入對話框，首次啟動時說明預設帳號與可自行重設密碼。</summary>
    internal static AuthSession? Login(IWin32Window? owner, SecurityStore store, bool showDefaultCredentials = false)
    {
        AuthSession? session = null;
        string hint = showDefaultCredentials
            ? "預設帳號：admin，密碼留空。登入後可透過帳號管理自行重設密碼。連續登入失敗將暫時鎖定帳號。"
            : "請輸入帳號與密碼。連續登入失敗將暫時鎖定帳號。";
        using var form = new CredentialDialog("登入 VisionPro", hint, true, false);
        form.Submit = (user, password, _) =>
        {
            session = store.Login(user, password);
            if (session is null) throw new UnauthorizedAccessException("登入失敗：帳號、密碼或帳號狀態不符。");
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
        SecurityRole.Engineer => "工程師",
        SecurityRole.Operator => "操作員",
        SecurityRole.Viewer => "檢視者",
        _ => "未知"
    };

    internal static void ShowError(IWin32Window owner, Exception ex)
    {
        string message = ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException
            ? ex.Message : "安全設定檔操作失敗，請確認檔案狀態與存取權限。";
        MessageBox.Show(owner, message, "安全驗證", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
