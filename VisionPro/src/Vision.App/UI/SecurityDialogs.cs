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
        using var form = new Form
        {
            Text = "使用者管理", Font = new Font("Microsoft JhengHei UI", 10),
            ClientSize = new Size(740, 420), MinimumSize = new Size(600, 350),
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false
        };
        using var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
            AllowUserToDeleteRows = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, RowHeadersVisible = false
        };
        grid.Columns.Add("User", "帳號");
        grid.Columns.Add("Role", "角色");
        grid.Columns.Add("Enabled", "狀態");
        grid.Columns.Add("Locked", "登入鎖定至");
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 58, Padding = new Padding(10), WrapContents = false
        };
        var add = MakeButton("新增帳號");
        var enable = MakeButton("啟用／停用");
        var reset = MakeButton("重設密碼");
        var close = MakeButton("關閉");
        close.DialogResult = DialogResult.Cancel;
        buttons.Controls.AddRange([add, enable, reset, close]);
        form.Controls.Add(grid);
        form.Controls.Add(buttons);
        form.CancelButton = close;

        SecurityUser? Selected() => grid.SelectedRows.Count == 1 ? grid.SelectedRows[0].Tag as SecurityUser : null;
        void RefreshUsers()
        {
            var users = store.ListUsers(session);
            grid.Rows.Clear();
            foreach (var user in users)
            {
                int index = grid.Rows.Add(user.Username, RoleText(user.Role), user.Enabled ? "啟用" : "停用",
                    user.LockedUntil?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—");
                grid.Rows[index].Tag = user;
            }
            enable.Enabled = reset.Enabled = Selected() is not null;
        }

        void Execute(Action action)
        {
            try
            {
                action();
                if (store.IsAuthorized(session, SecurityPermission.ManageUsers)) RefreshUsers();
                else form.Close();
            }
            catch (Exception ex)
            {
                ShowError(form, ex);
                if (!store.IsAuthorized(session, SecurityPermission.ManageUsers)) form.Close();
            }
        }

        grid.SelectionChanged += (_, _) => enable.Enabled = reset.Enabled = Selected() is not null;
        add.Click += (_, _) => Execute(() =>
        {
            store.Require(session, SecurityPermission.ManageUsers);
            using var dialog = new CredentialDialog("新增帳號", "密碼至少 12 字元。請選擇帳號權限。", true, true, true);
            dialog.Submit = (user, password, role) => { store.CreateUser(session, user, password, role); return true; };
            dialog.ShowDialog(form);
        });
        enable.Click += (_, _) => Execute(() =>
        {
            if (Selected() is not { } user) return;
            store.Require(session, SecurityPermission.ManageUsers);
            string operation = user.Enabled ? "停用" : "啟用";
            if (MessageBox.Show(form, $"確定{operation}帳號 {user.Username}？", "確認",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                store.SetEnabled(session, user.Username, !user.Enabled);
        });
        reset.Click += (_, _) => Execute(() =>
        {
            if (Selected() is not { } user) return;
            store.Require(session, SecurityPermission.ManageUsers);
            using var dialog = new CredentialDialog("重設密碼", $"重設 {user.Username} 的密碼將使其既有登入失效。", false, true);
            dialog.Submit = (_, password, _) => { store.ResetPassword(session, user.Username, password); return true; };
            dialog.ShowDialog(form);
        });
        timer.Tick += (_, _) =>
        {
            if (!store.IsAuthorized(session, SecurityPermission.ManageUsers)) form.Close();
        };
        RefreshUsers();
        timer.Start();
        form.ShowDialog(owner);
        timer.Stop();
    }

    private static string RoleText(SecurityRole role) => role switch
    {
        SecurityRole.Administrator => "管理員",
        SecurityRole.Engineer => "工程師",
        SecurityRole.Operator => "操作員",
        SecurityRole.Viewer => "檢視者",
        _ => "未知"
    };

    private static Button MakeButton(string text) => new() { Text = text, AutoSize = true, MinimumSize = new Size(88, 32) };

    private static void ShowError(IWin32Window owner, Exception ex)
    {
        string message = ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException
            ? ex.Message : "安全資料庫操作失敗，請確認資料庫狀態與存取權限。";
        MessageBox.Show(owner, message, "安全驗證", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private sealed class CredentialDialog : Form
    {
        private readonly TextBox _user = new() { MaxLength = 64, Dock = DockStyle.Fill };
        private readonly TextBox _password = new() { UseSystemPasswordChar = true, MaxLength = 1024, Dock = DockStyle.Fill };
        private readonly TextBox _confirm = new() { UseSystemPasswordChar = true, MaxLength = 1024, Dock = DockStyle.Fill };
        private readonly ComboBox _role = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly bool _confirmPassword;
        internal Func<string, string, SecurityRole, bool>? Submit;

        internal CredentialDialog(string title, string description, bool showUser, bool confirmPassword, bool showRole = false)
        {
            _confirmPassword = confirmPassword;
            Text = title;
            Font = new Font("Microsoft JhengHei UI", 10);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ClientSize = new Size(510, 188 + (showUser ? 38 : 0) + (confirmPassword ? 38 : 0) + (showRole ? 38 : 0));
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, AutoScroll = true
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var hint = new Label { Text = description, AutoSize = false, Dock = DockStyle.Fill };
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 65));
            table.Controls.Add(hint, 0, 0);
            table.SetColumnSpan(hint, 2);
            int row = 1;
            void Add(string label, Control field)
            {
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
                table.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
                table.Controls.Add(field, 1, row++);
            }
            if (showUser) Add("帳號", _user);
            Add("密碼", _password);
            if (confirmPassword) Add("確認密碼", _confirm);
            if (showRole)
            {
                foreach (var role in Enum.GetValues<SecurityRole>()) _role.Items.Add(RoleText(role));
                _role.SelectedIndex = (int)SecurityRole.Viewer;
                Add("角色", _role);
            }
            var ok = MakeButton("確認");
            var cancel = MakeButton("取消");
            cancel.DialogResult = DialogResult.Cancel;
            var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            panel.Controls.AddRange([cancel, ok]);
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            table.Controls.Add(panel, 0, row);
            table.SetColumnSpan(panel, 2);
            Controls.Add(table);
            AcceptButton = ok;
            CancelButton = cancel;
            ActiveControl = showUser ? _user : _password;
            ok.Click += (_, _) =>
            {
                try
                {
                    if (_confirmPassword && _password.Text != _confirm.Text)
                        throw new ArgumentException("兩次輸入的密碼不一致。");
                    var role = showRole ? (SecurityRole)_role.SelectedIndex : SecurityRole.Administrator;
                    if (Submit?.Invoke(_user.Text, _password.Text, role) == true) DialogResult = DialogResult.OK;
                }
                catch (Exception ex) { ShowError(this, ex); }
                finally { _password.Clear(); _confirm.Clear(); }
            };
        }
    }
}
