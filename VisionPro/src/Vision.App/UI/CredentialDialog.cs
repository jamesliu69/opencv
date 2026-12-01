using VisionPro.Security;

namespace VisionPro.UI
{
    internal sealed partial class CredentialDialog : Form
    {
        private readonly bool                                      _confirmPassword;
        internal         Func<string, string, SecurityRole, bool>? Submit;

        /// <summary>建立帳號憑證對話框；依旗標顯示帳號、確認密碼與角色欄位並調整高度，提交時驗證密碼一致再轉交呼叫端的 Submit。</summary>
        internal CredentialDialog(string title, string description, bool showUser, bool confirmPassword, bool showRole = false)
        {
            _confirmPassword = confirmPassword;
            InitializeComponent();
            Text                       = title;
            _hint.Text                 = description;
            _user.Visible              = _userLabel.Visible    = showUser;
            _confirm.Visible           = _confirmLabel.Visible = confirmPassword;
            _role.Visible              = _roleLabel.Visible    = showRole;
            _table.RowStyles[1].Height = showUser ? 38 : 0;
            _table.RowStyles[3].Height = confirmPassword ? 38 : 0;
            _table.RowStyles[4].Height = showRole ? 38 : 0;
            ClientSize                 = new Size(510, 188 + (showUser ? 38 : 0) + (confirmPassword ? 38 : 0) + (showRole ? 38 : 0));

            if(showRole)
            {
                foreach(var role in Enum.GetValues<SecurityRole>())
                    _role.Items.Add(SecurityDialogs.RoleText(role));
                _role.SelectedIndex = (int)SecurityRole.Viewer;
            }
            ActiveControl = showUser ? _user : _password;
            DialogSizing.FitToWorkingArea(this);

            _ok.Click += (_, _) =>
            {
                try
                {
                    if(_confirmPassword && _password.Text != _confirm.Text)
                    {
                        throw new ArgumentException("兩次輸入的密碼不一致。");
                    }
                    var role = showRole ? (SecurityRole)_role.SelectedIndex : SecurityRole.Administrator;

                    if(Submit?.Invoke(_user.Text, _password.Text, role) == true)
                    {
                        DialogResult = DialogResult.OK;
                    }
                }
                catch(Exception ex)
                {
                    SecurityDialogs.ShowError(this, ex);
                }
                finally
                {
                    _password.Clear();
                    _confirm.Clear();
                }
            };
        }
    }
}
