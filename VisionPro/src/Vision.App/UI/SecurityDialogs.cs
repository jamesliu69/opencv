using VisionPro.Security;

namespace VisionPro.UI;

internal static class SecurityDialogs
{
    internal static bool Setup(IWin32Window? owner, SecurityStore store)
    {
        using var form = new CredentialDialog("首次使用：建立管理員", "請建立本機管理員帳號，系統沒有預設密碼。", true, true);
        form.Submit = (user, password, _) => { store.CreateFirstAdministrator(user, password); return true; };
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    internal static AuthSession? Login(IWin32Window? owner, SecurityStore store)
    {
        AuthSession? session = null;
        using var form = new CredentialDialog("登入 VisionPro", "請輸入帳號與密碼。連續登入失敗將暫時鎖定帳號。", true, false);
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
