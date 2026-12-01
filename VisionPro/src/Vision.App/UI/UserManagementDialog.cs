using VisionPro.Security;

namespace VisionPro.UI
{
    internal sealed partial class UserManagementDialog : Form
    {
        /// <summary>建立帳號管理對話框；先驗證工作階段具備管理帳號權限，再建立固定的帳號清單與操作按鈕。</summary>
        internal UserManagementDialog(SecurityStore store, AuthSession session)
        {
            store.Require(session, SecurityPermission.ManageUsers);
            InitializeComponent();
            DialogSizing.FitToWorkingArea(this);
            var form = this;
            SecurityUser? Selected() => grid.SelectedRows.Count == 1 ? grid.SelectedRows[0].Tag as SecurityUser : null;

            void RefreshUsers()
            {
                var users = store.ListUsers(session);
                grid.Rows.Clear();

                foreach(var user in users)
                {
                    int index = grid.Rows.Add(user.Username, SecurityDialogs.RoleText(user.Role), user.Enabled ? "啟用" : "停用", user.LockedUntil?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—");
                    grid.Rows[index].Tag = user;
                }
                enable.Enabled = reset.Enabled = Selected() is not null;
            }

            void Execute(Action action)
            {
                try
                {
                    action();

                    if(store.IsAuthorized(session, SecurityPermission.ManageUsers))
                    {
                        RefreshUsers();
                    }
                    else
                    {
                        form.Close();
                    }
                }
                catch(Exception ex)
                {
                    SecurityDialogs.ShowError(form, ex);

                    if(!store.IsAuthorized(session, SecurityPermission.ManageUsers))
                    {
                        form.Close();
                    }
                }
            }

            grid.SelectionChanged += (_, _) => enable.Enabled = reset.Enabled = Selected() is not null;

            add.Click += (_, _) => Execute(() =>
            {
                store.Require(session, SecurityPermission.ManageUsers);
                using var dialog = new CredentialDialog("新增帳號", "密碼至少 12 字元。請選擇帳號權限。", true, true, true);

                dialog.Submit = (user, password, role) =>
                {
                    store.CreateUser(session, user, password, role);
                    return true;
                };
                dialog.ShowDialog(form);
            });

            enable.Click += (_, _) => Execute(() =>
            {
                if(Selected() is not { } user)
                {
                    return;
                }
                store.Require(session, SecurityPermission.ManageUsers);
                string operation = user.Enabled ? "停用" : "啟用";

                if(MessageBox.Show(form, $"確定{operation}帳號 {user.Username}？", "確認", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    store.SetEnabled(session, user.Username, !user.Enabled);
                }
            });

            reset.Click += (_, _) => Execute(() =>
            {
                if(Selected() is not { } user)
                {
                    return;
                }
                store.Require(session, SecurityPermission.ManageUsers);
                string    hint   = user.Role == SecurityRole.Administrator ? "兩欄留空可取消密碼。" : "密碼至少 12 字元。";
                using var dialog = new CredentialDialog("重設密碼", $"重設 {user.Username} 的密碼會使原登入失效。{hint}", false, true);

                dialog.Submit = (_, password, _) =>
                {
                    store.ResetPassword(session, user.Username, password);
                    return true;
                };
                dialog.ShowDialog(form);
            });

            timer.Tick += (_, _) =>
            {
                if(!store.IsAuthorized(session, SecurityPermission.ManageUsers))
                {
                    form.Close();
                }
            };
            RefreshUsers();
            Shown      += (_, _) => timer.Start();
            FormClosed += (_, _) => timer.Stop();
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                timer?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
