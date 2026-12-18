namespace WorkSystemLauncher;

internal sealed class SettingsWindow : Form
{
    private readonly Accounts accounts;
    private readonly ComboBox system = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    private readonly TextBox id = new() { Dock = DockStyle.Top, MaxLength = 512 };
    private readonly TextBox password = PasswordBox();
    private readonly TextBox certificatePassword = PasswordBox();
    private readonly Label certificateLabel = new() { Text = "공통 인증서 암호", AutoSize = true };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(350, 0) };

    internal SettingsWindow(Accounts accounts)
    {
        this.accounts = accounts;
        Configure(this, "업무 시스템 설정", new Size(412, 395));
        var layout = CreateLayout();
        Controls.Add(layout);
        system.Items.AddRange(Service.All);
        certificatePassword.Text = accounts.CertificatePasswordForSettings;
        system.SelectedIndexChanged += (_, _) => LoadAccount();
        AddField(layout, "시스템", system);
        AddField(layout, "아이디", id);
        AddField(layout, "비밀번호", password);
        layout.Controls.Add(certificateLabel);
        layout.Controls.Add(certificatePassword);
        layout.Controls.Add(status);
        var startup = new CheckBox { Text = "Windows 시작 시 자동실행", Checked = Startup.Enabled, AutoSize = true };
        startup.CheckedChanged += (_, _) =>
        {
            try { Startup.Enabled = startup.Checked; }
            catch (Exception error)
            {
                status.Text = "자동실행 설정에 실패했습니다. " + error.Message;
            }
        };
        layout.Controls.Add(startup);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = false };
        var save = new Button { Text = "계정 저장", AutoSize = true };
        var change = new Button { Text = "설정 비밀번호 변경", AutoSize = true };
        var close = new Button { Text = "닫기", AutoSize = true, DialogResult = DialogResult.Cancel };
        save.Click += (_, _) =>
        {
            if (system.SelectedItem is not Service service) return;
            try
            {
                accounts.Save(service.Key, new Account(id.Text.Trim(), password.Text), certificatePassword.Text);
                status.Text = "선택한 사이트 설정과 공통 인증서 암호를 저장했습니다.";
            }
            catch (Exception error) { status.Text = "계정 저장에 실패했습니다. " + error.Message; }
        };
        change.Click += (_, _) => Prompt(this, accounts, create: true);
        actions.Controls.AddRange([save, change, close]);
        layout.Controls.Add(actions);
        AcceptButton = save;
        CancelButton = close;
        system.SelectedIndex = 0;
    }

    private void LoadAccount()
    {
        if (system.SelectedItem is not Service service) return;
        var account = accounts.Get(service.Key);
        id.Text = account?.Id ?? "";
        password.Text = account?.Password ?? "";
        id.Enabled = password.Enabled = service.Key is "onmail" or "message" or "overtime" or "learning";
        status.Text = service.Key switch
        {
            "onmail" or "sharing" => "인증서 로그인에는 공통 인증서 암호를 사용합니다.",
            "mail" => "공직자통합메일 인증서 암호는 사이트에서 직접 입력합니다.",
            "learning" => "Edge 확장이 저장된 계정을 입력합니다. 로그인 버튼을 눌러 진행하세요.",
            _ => "트레이의 Edge 확장 자동 등록에서 확장을 연결한 뒤 이 계정을 사용할 수 있습니다."
        };
    }

    internal static bool Unlock(IWin32Window owner, Accounts accounts) => Prompt(owner, accounts, !accounts.HasPassword);

    private static bool Prompt(IWin32Window owner, Accounts accounts, bool create)
    {
        using var dialog = new Form();
        Configure(dialog, create ? "설정 비밀번호 등록" : "설정 잠금 해제", new Size(366, create ? 250 : 185));
        var layout = CreateLayout();
        dialog.Controls.Add(layout);
        var password = PasswordBox();
        var repeat = PasswordBox();
        AddField(layout, create ? "새 설정 비밀번호 (8자 이상)" : "설정 비밀번호", password);
        if (create) AddField(layout, "새 설정 비밀번호 확인", repeat);
        var status = new Label { AutoSize = true, ForeColor = Color.DarkRed };
        layout.Controls.Add(status);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top };
        var confirm = new Button { Text = create ? "등록" : "잠금 해제", AutoSize = true };
        var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };
        confirm.Click += (_, _) =>
        {
            try
            {
                if (create && (password.Text.Length < 8 || password.Text != repeat.Text))
                {
                    status.Text = "8자 이상 입력하고 확인란에 같은 값을 입력하세요.";
                    return;
                }
                if (create) accounts.SetPassword(password.Text);
                else if (!accounts.Verify(password.Text))
                {
                    status.Text = "설정 비밀번호가 일치하지 않습니다.";
                    password.SelectAll();
                    password.Focus();
                    return;
                }
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception error) { status.Text = error.Message; }
        };
        actions.Controls.AddRange([confirm, cancel]);
        layout.Controls.Add(actions);
        dialog.AcceptButton = confirm;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }

    private static TextBox PasswordBox() => new() { Dock = DockStyle.Top, UseSystemPasswordChar = true, MaxLength = 512 };

    private static void Configure(Form dialog, string title, Size size)
    {
        dialog.Text = title;
        dialog.ClientSize = size;
        dialog.Font = new Font("맑은 고딕", 10);
        dialog.StartPosition = FormStartPosition.CenterParent;
        dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
        dialog.MinimizeBox = dialog.MaximizeBox = false;
        dialog.ShowInTaskbar = false;
        dialog.AutoScaleMode = AutoScaleMode.Font;
    }

    private static TableLayoutPanel CreateLayout() =>
        new() { ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(14), AutoScroll = true };

    private static void AddField(TableLayoutPanel layout, string title, Control control)
    {
        layout.Controls.Add(new Label { Text = title, AutoSize = true });
        layout.Controls.Add(control);
    }
}
