using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WorkSystemLauncher;

internal record Service(string Key, string Name, string Emoji, string Address, int Tint, int Ink,
    string? CertificateButton = null)
{
    public override string ToString() => Name;
    internal static readonly Service[] All =
    [
        new("mail", "공직자메일", "📬", "https://mail.korea.kr/", 0xEDF5FF, 0x194678, "인증서 로그인"),
        new("message", "문자전송시스템", "💬", "http://109.1.0.113:12309/login.do", 0xEAF7F3, 0x175445),
        new("onmail", "온메일", "✉️", "https://onmail.go.kr/index.ds", 0xF4EFFB, 0x513478, "공동인증서 선택하기"),
        new("overtime", "초과근무시스템", "⏱️", "http://109.1.0.127/login", 0xFFF4E5, 0x704915)
    ];
}

internal static class Program
{
    private static readonly Lazy<Icon> SharedIcon = new(() =>
    {
        using var resource = typeof(Program).Assembly.GetManifestResourceStream("WorkSystemLauncher.AppIcon.ico");
        return resource is null ? SystemIcons.Application : new Icon(resource);
    });

    internal static Icon AppIcon => SharedIcon.Value;
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.FirstOrDefault() is string origin && origin.StartsWith("chrome-extension://", StringComparison.Ordinal))
        {
            EdgeLogin.RunHost(origin);
            return;
        }
        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(true, @"Local\WorkSystemLauncher-" + Environment.UserName, out var first);
        if (!first)
        {
            Launcher.RestoreExisting();
            return;
        }
        try
        {
            using var launcher = new Launcher(new Accounts(), args.Contains("--startup"));
            Application.Run(launcher);
        }
        catch (Exception error) { MessageBox.Show(error.Message, "업무 시스템 바로가기"); }
    }
}

internal static class Startup
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "WorkSystemLauncher";
    private static string Command => $"\"{Application.ExecutablePath}\" --startup";

    internal static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return string.Equals(key?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (value) key.SetValue(Name, Command);
            else key.DeleteValue(Name, throwOnMissingValue: false);
        }
    }
}

internal sealed class Launcher : Form
{
    private static readonly uint RestoreMessage = RegisterWindowMessage("WorkSystemLauncher.Restore");
    private readonly Accounts accounts;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new();
    private bool quitting;
    private bool startHidden;
    private bool positionLocked;
    private const string AppearanceKey = @"Software\WorkSystemLauncher\Appearance";
    private const string PreferencesKey = @"Software\WorkSystemLauncher\Updates";
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 5000 };
    private readonly CancellationTokenSource updateLifetime = new();
    private bool checkingUpdates;
    private bool autoCheckUpdates = true;
    private bool autoInstallUpdates;
    private Version? dismissedUpdate;

    internal Launcher(Accounts accounts, bool startHidden)
    {
        this.accounts = accounts;
        this.startHidden = startHidden;
        Text = "시스템 바로가기";
        Icon = Program.AppIcon;
        Font = new Font("맑은 고딕", 9);
        BackColor = Color.White;
        ClientSize = new Size(181, 200);
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        using (var appearanceKey = Registry.CurrentUser.OpenSubKey(AppearanceKey))
        {
            positionLocked = appearanceKey?.GetValue("PositionLocked") is 1;
            Opacity = Math.Clamp(appearanceKey?.GetValue("Opacity") as int? ?? 100, 40, 100) / 100d;
            if (positionLocked && appearanceKey?.GetValue("Left") is int x && appearanceKey.GetValue("Top") is int y)
            {
                var screen = Screen.FromPoint(new Point(x, y)).WorkingArea;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - Width)),
                    Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - Height)));
            }
        }

        menu.Items.Add("창 열기", null, (_, _) => RestoreWindow());
        menu.Items.Add("설정", null, (_, _) => { RestoreWindow(); OpenSettings(); });
        var appearance = new ContextMenuStrip();
        var lockItem = new ToolStripMenuItem("창 위치 고정") { Checked = positionLocked };
        lockItem.Click += (_, _) => TryAction(() =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(AppearanceKey);
            var next = !positionLocked;
            key.SetValue("Left", Left);
            key.SetValue("Top", Top);
            key.SetValue("PositionLocked", next ? 1 : 0);
            positionLocked = lockItem.Checked = next;
        });
        appearance.Items.Add(lockItem);
        var opacityMenu = new ToolStripMenuItem("메인창 투명도");
        foreach (var percent in new[] { 100, 90, 80, 70, 60, 50, 40 })
        {
            var item = new ToolStripMenuItem($"{percent}%") { Tag = percent };
            item.Click += (_, _) => TryAction(() =>
            {
                using var key = Registry.CurrentUser.CreateSubKey(AppearanceKey);
                key.SetValue("Opacity", percent);
                Opacity = percent / 100d;
            });
            opacityMenu.DropDownItems.Add(item);
        }
        opacityMenu.DropDownOpening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in opacityMenu.DropDownItems)
                item.Checked = (int)item.Tag! == (int)Math.Round(Opacity * 100);
        };
        appearance.Items.Add(opacityMenu);
        ContextMenuStrip = appearance;
        menu.Items.Add("창 모양…", null, (_, _) =>
        {
            RestoreWindow();
            appearance.Show(this, new Point(0, ClientSize.Height));
        });
        var startup = new ToolStripMenuItem("Windows 시작 시 자동실행");
        startup.Click += (_, _) => TryAction(() => Startup.Enabled = !Startup.Enabled);
        menu.Items.Add(startup);
        menu.Opening += (_, _) => TryAction(() => startup.Checked = Startup.Enabled);
        menu.Items.Add("Edge 확장 자동 등록", null, async (_, _) => await RegisterEdgeExtensionAsync());
        var updates = new ToolStripMenuItem("업데이트");
        var checkNow = new ToolStripMenuItem("업데이트 확인");
        checkNow.Click += async (_, _) => await CheckUpdatesAsync(manual: true);
        using (var key = Registry.CurrentUser.OpenSubKey(PreferencesKey))
        {
            autoCheckUpdates = key?.GetValue("AutoCheck") is not 0;
            autoInstallUpdates = key?.GetValue("AutoInstall") is 1;
        }
        var autoCheck = new ToolStripMenuItem("새 버전 자동 확인") { Checked = autoCheckUpdates };
        autoCheck.Click += (_, _) => TryAction(() =>
        {
            var enabled = !autoCheckUpdates;
            using var key = Registry.CurrentUser.CreateSubKey(PreferencesKey);
            key.SetValue("AutoCheck", enabled ? 1 : 0);
            autoCheck.Checked = autoCheckUpdates = enabled;
            updateTimer.Interval = 5000;
            updateTimer.Enabled = enabled && ReleaseUpdates.IsInstalled;
        });
        updates.DropDownItems.Add(checkNow);
        updates.DropDownItems.Add(autoCheck);
        var autoInstall = new ToolStripMenuItem("프로그램 자동 설치") { Checked = autoInstallUpdates };
        autoInstall.Click += (_, _) => TryAction(() =>
        {
            var enabled = !autoInstallUpdates;
            using var key = Registry.CurrentUser.CreateSubKey(PreferencesKey);
            key.SetValue("AutoInstall", enabled ? 1 : 0);
            autoInstall.Checked = autoInstallUpdates = enabled;
            if (enabled && autoCheckUpdates && ReleaseUpdates.IsInstalled) updateTimer.Interval = 5000;
        });
        updates.DropDownItems.Add(autoInstall);
        menu.Items.Add(updates);
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Interval = (int)TimeSpan.FromHours(6).TotalMilliseconds;
            ReleaseUpdates.CleanCache();
            await CheckUpdatesAsync(manual: false);
        };
        updateTimer.Enabled = autoCheckUpdates && ReleaseUpdates.IsInstalled;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => { quitting = true; Close(); });
        tray = new NotifyIcon { Icon = Icon, Text = Text, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => RestoreWindow();

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.Controls.Add(new Label
        {
            Text = Text, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(9, 0, 0, 0),
            TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.White,
            BackColor = Color.FromArgb(23, 49, 79), Font = new Font(Font.FontFamily, 11, FontStyle.Bold)
        }, 0, 0);
        for (var i = 0; i < Service.All.Length; i++)
        {
            var service = Service.All[i];
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
            var button = new Button
            {
                Text = $"{service.Emoji}  {service.Name}  ↗", AccessibleName = service.Name,
                Dock = DockStyle.Fill, Margin = new Padding(7, 2, 7, 1), Padding = new Padding(5, 0, 0, 0),
                TextAlign = ContentAlignment.MiddleLeft, FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(service.Tint | unchecked((int)0xff000000)),
                ForeColor = Color.FromArgb(service.Ink | unchecked((int)0xff000000)),
                Font = new Font(Font.FontFamily, 9, FontStyle.Bold)
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(210, 220, 231);
            button.Click += (_, _) => TryAction(() => OpenService(service));
            layout.Controls.Add(button, 0, i + 1);
        }
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(6, 3, 6, 4) };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        var close = new Button { Text = "창 닫기", Dock = DockStyle.Fill, Margin = new Padding(1) };
        var settings = new Button { Text = "설정", Dock = DockStyle.Fill, Margin = new Padding(1) };
        var display = new Button { Text = "창 모양", Dock = DockStyle.Fill, Margin = new Padding(1) };
        close.Click += (_, _) => Close();
        settings.Click += (_, _) => OpenSettings();
        display.Click += (_, _) => appearance.Show(display, new Point(0, display.Height));
        actions.Controls.Add(display, 0, 0);
        actions.Controls.Add(settings, 1, 0);
        actions.Controls.Add(close, 2, 0);
        layout.Controls.Add(actions, 0, 5);
        Controls.Add(layout);
    }

    protected override void SetVisibleCore(bool value)
    {
        if (value && startHidden)
        {
            startHidden = false;
            _ = Handle;
            value = false;
        }
        base.SetVisibleCore(value);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!quitting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            updateTimer.Dispose();
            updateLifetime.Cancel();
            updateLifetime.Dispose();
            tray.Dispose();
            menu.Dispose();
            ContextMenuStrip?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void RestoreWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void WndProc(ref Message message)
    {
        const int SystemCommand = 0x0112;
        const int MoveCommand = 0xF010;
        if (positionLocked && message.Msg == SystemCommand && (message.WParam.ToInt64() & 0xfff0) == MoveCommand)
            return;
        if (RestoreMessage != 0 && message.Msg == RestoreMessage) RestoreWindow();
        base.WndProc(ref message);
    }

    internal static void RestoreExisting()
    {
        if (RestoreMessage != 0) PostMessage(new IntPtr(0xffff), RestoreMessage, IntPtr.Zero, IntPtr.Zero);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private void OpenService(Service service)
    {
        var target = new Uri(service.Address, UriKind.Absolute);
        if (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("업무 시스템 주소 형식이 올바르지 않습니다.");
        using var process = Process.Start(new ProcessStartInfo("microsoft-edge:" + EdgeLogin.CreateLaunchAddress(service, target).AbsoluteUri)
        {
            UseShellExecute = true
        });
        if (service.Key == "onmail")
            OnmailCertificateInput.Start(target, accounts.Get(service.Key)?.CertificatePassword);
    }

    private bool registeringEdgeExtension;

    private async Task RegisterEdgeExtensionAsync()
    {
        if (registeringEdgeExtension) return;
        registeringEdgeExtension = true;
        try
        {
            var folder = EdgeLogin.PrepareExtension();
            var profile = EdgeExtensionSetup.ReadCurrentProfile();
            if (EdgeExtensionSetup.HasRegisteredFolder(folder, profile))
            {
                MessageBox.Show(this, "현재 Edge 프로필에 자동 로그인 확장이 등록되어 있습니다.", Text);
                return;
            }
            var edge = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles,
                    Environment.SpecialFolder.LocalApplicationData }
                .Select(place => Path.Combine(Environment.GetFolderPath(place), "Microsoft", "Edge", "Application", "msedge.exe"))
                .FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("Microsoft Edge를 찾을 수 없습니다.");
            var launch = new ProcessStartInfo(edge) { UseShellExecute = false };
            launch.ArgumentList.Add("--profile-directory=" + profile);
            launch.ArgumentList.Add("--new-window");
            launch.ArgumentList.Add("edge://extensions/");
            using var browser = Process.Start(launch) ?? throw new InvalidOperationException("Edge를 시작할 수 없습니다.");
            var result = await EdgeExtensionSetup.TryOpenPickerAsync(folder, profile);
            if (IsDisposed) return;
            var message = result switch
            {
                0 => "Edge 자동 로그인 확장을 등록했습니다.",
                2 => "Edge에서 ‘압축을 푼 확장 프로그램 로드’를 실행할 수 없습니다. 개발자 모드가 허용되는 환경이면 해당 옵션을 켜고 다시 실행하세요.",
                _ => "Edge에서 등록을 확인하지 못했습니다. 확장 페이지에서 아래 폴더를 직접 선택할 수 있습니다.\n\n" + folder
            };
            MessageBox.Show(this, message, Text);
        }
        catch (Exception error)
        {
            if (!IsDisposed) MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { registeringEdgeExtension = false; }
    }

    private void OpenSettings() => TryAction(() =>
    {
        if (!SettingsWindow.Unlock(this, accounts)) return;
        using var settings = new SettingsWindow(accounts);
        settings.ShowDialog(this);
    });

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (IsDisposed || quitting) return;
        if (checkingUpdates)
        {
            if (manual) MessageBox.Show(this, "업데이트를 확인하거나 다운로드하는 중입니다.", Text);
            return;
        }
        if (!manual && (!autoCheckUpdates || !Enabled)) return;
        checkingUpdates = true;
        var approved = false;
        var token = updateLifetime.Token;
        try
        {
            var update = await ReleaseUpdates.CheckAsync(token);
            if (token.IsCancellationRequested || quitting) return;
            if (update is null)
            {
                if (manual) MessageBox.Show(this, $"현재 설치된 버전은 v{ReleaseUpdates.CurrentVersion.ToString(3)}이며 새 버전이 없습니다.", Text);
                return;
            }
            if (!ReleaseUpdates.IsInstalled)
            {
                if (manual) MessageBox.Show(this, $"v{update.Version.ToString(3)}이 있습니다. 설치본에서 자동 업데이트를 사용할 수 있습니다.", Text);
                return;
            }
            if (!manual && (dismissedUpdate == update.Version || !Enabled || !autoCheckUpdates)) return;
            var unattended = !manual && autoInstallUpdates;
            var message = $"v{update.Version.ToString(3)}이 있습니다. 지금 다운로드하고 설치할까요?\n" +
                "다운로드가 완료되면 바로가기 프로그램을 다시 시작합니다. Edge 탭은 그대로 열려 있습니다.";
            if (!unattended && MessageBox.Show(this, message, "WorkSystemLauncher 업데이트",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                dismissedUpdate = update.Version;
                return;
            }
            approved = true;
            tray.ShowBalloonTip(3000, Text, "업데이트 설치 파일을 다운로드합니다.", ToolTipIcon.Info);
            var installer = await ReleaseUpdates.DownloadAsync(update, token);
            if (token.IsCancellationRequested || quitting) return;
            if (unattended && (!autoCheckUpdates || !autoInstallUpdates || !Enabled))
            {
                File.Delete(installer);
                return;
            }
            var details = FileVersionInfo.GetVersionInfo(installer);
            var installerVersion = new Version(details.FileMajorPart, details.FileMinorPart, details.FileBuildPart, details.FilePrivatePart);
            if (installerVersion != update.Version)
            {
                File.Delete(installer);
                throw new InvalidDataException("설치 파일 버전이 GitHub 릴리스와 다릅니다.");
            }
            var start = new ProcessStartInfo(installer) { UseShellExecute = false };
            start.ArgumentList.Add("--upgrade");
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var updateProcess = Process.Start(start) ?? throw new InvalidOperationException("업데이트 설치 프로그램을 시작할 수 없습니다.");
            quitting = true;
            Close();
        }
        catch (UpdateRateLimitedException limit)
        {
            if (!manual || token.IsCancellationRequested || quitting) return;
            var detail = limit.Latest is Version version
                ? $"GitHub에 v{version.ToString(3)}이 있습니다."
                : "GitHub 요청 한도로 최신 버전을 확인하지 못했습니다.";
            if (MessageBox.Show(this, detail + "\nGitHub 릴리스 페이지를 열까요?",
                "WorkSystemLauncher 업데이트", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                TryAction(() =>
                {
                    using var page = Process.Start(new ProcessStartInfo(ReleaseUpdates.LatestReleasePage.AbsoluteUri)
                    { UseShellExecute = true });
                });
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && !quitting && (manual || approved))
                MessageBox.Show(this, "업데이트를 진행할 수 없습니다.\n" + error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { checkingUpdates = false; }
    }

    private void TryAction(Action action)
    {
        try { action(); }
        catch (Exception error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
