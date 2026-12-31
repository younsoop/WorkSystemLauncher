using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WorkSystemLauncher;

internal record Service(string Key, string Name, string Emoji, string Address, int Tint, int Ink,
    string? CertificateButton = null, string? SaeolLink = null)
{
    public override string ToString() => Name;
    internal bool SupportsSavedLogin => Key is "onmail" or "message" or "overtime" or "sharing";
    internal static readonly Service[] All =
    [
        new("onmail", "온메일", "✉️", "https://onmail.go.kr/index.ds", 0xF4EFFB, 0x513478, "공동인증서 선택하기", "온메일"),
        new("mail", "공직자통합메일", "📬", "https://mail.korea.kr/", 0xEDF5FF, 0x194678, "인증서 로그인", "공직자통합메일"),
        new("message", "문자전송시스템", "💬", "http://109.1.0.113:12309/login.do", 0xEAF7F3, 0x175445),
        new("overtime", "초과근무시스템", "⏱️", "http://109.1.0.127/login", 0xFFF4E5, 0x704915),
        new("sharing", "행정정보공동이용", "📁", "https://next.share.go.kr/", 0xE8F3F8, 0x245668, "인증서 로그인", SaeolLink: "행정정보공동이용"),
        new("learning", "사이버학습센터", "🎓", "https://jeonju.ubob.com/Account/Login", 0xEEF3DF, 0x3E5720)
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
    private readonly TrackBar opacitySlider = new();
    private bool quitting;
    private bool startHidden;
    private bool positionLocked;
    private readonly CheckBox positionPin = new();
    private readonly ToolStripMenuItem trayPin = new("창 위치 고정");
    private const string AppearanceKey = @"Software\WorkSystemLauncher\Appearance";
    private const string PreferencesKey = @"Software\WorkSystemLauncher\Updates";
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 5000 };
    private readonly CancellationTokenSource updateLifetime = new();
    private bool checkingUpdates;
    private bool autoInstallUpdates;
    private Version? dismissedUpdate;

    internal Launcher(Accounts accounts, bool startHidden)
    {
        this.accounts = accounts;
        this.startHidden = startHidden;
        Text = $"시스템 바로가기 v{ReleaseUpdates.CurrentVersion.ToString(3)}";
        Icon = Program.AppIcon;
        Font = new Font("맑은 고딕", 9);
        BackColor = Color.White;
        ClientSize = new Size(220, 76 + (Service.All.Length + 1) * 33);
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        ShowInTaskbar = false;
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
        menu.Items.Add("창 모양…", null, (_, _) => { RestoreWindow(); opacitySlider.Focus(); });
        trayPin.Checked = positionLocked;
        trayPin.Click += (_, _) => SetPositionLocked(!positionLocked);
        menu.Items.Add(trayPin);
        var startup = new ToolStripMenuItem("Windows 시작 시 자동실행");
        startup.Click += (_, _) => TryAction(() => Startup.Enabled = !Startup.Enabled);
        menu.Items.Add(startup);
        menu.Opening += (_, _) => TryAction(() => startup.Checked = Startup.Enabled);
        menu.Items.Add("Edge 확장 자동 등록", null, async (_, _) => await RegisterEdgeExtensionAsync());
        using (var key = Registry.CurrentUser.OpenSubKey(PreferencesKey))
            autoInstallUpdates = key?.GetValue("AutoInstall") is 1;
        menu.Items.Add("설치 및 업데이트 관리", null, (_, _) => OpenUpdateManagement());
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Stop();
            if (!Enabled)
            {
                updateTimer.Start();
                return;
            }
            ReleaseUpdates.CleanCache();
            await CheckUpdatesAsync();
        };
        updateTimer.Enabled = ReleaseUpdates.IsInstalled;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => { quitting = true; Close(); });
        tray = new NotifyIcon { Icon = Icon, Text = Text, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => RestoreWindow();

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = Service.All.Length + 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.Controls.Add(CreateAppearanceControls(), 0, 0);
        for (var i = 0; i < Service.All.Length; i++)
        {
            var service = Service.All[i];
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / (Service.All.Length + 1)));
            var button = new Button
            {
                AccessibleName = service.Name,
                Dock = DockStyle.Fill, Margin = new Padding(7, 2, 7, 1), Padding = new Padding(5, 0, 0, 0),
                TextAlign = ContentAlignment.MiddleLeft, FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(service.Tint | unchecked((int)0xff000000)),
                ForeColor = Color.FromArgb(service.Ink | unchecked((int)0xff000000)),
                Font = new Font(Font.FontFamily, 9, FontStyle.Bold)
            };
            button.FlatAppearance.BorderColor = Color.FromArgb(210, 220, 231);
            button.Paint += (_, e) => DrawShortcut(e.Graphics, button, service.Emoji, service.Name, "↗");
            button.Click += async (_, _) => await OpenServiceAsync(service);
            layout.Controls.Add(button, 0, i + 1);
        }
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / (Service.All.Length + 1)));
        var broadcast = new Button
        {
            AccessibleName = "의회방송 채널 선택",
            Dock = DockStyle.Fill, Margin = new Padding(7, 2, 7, 1), Padding = new Padding(5, 0, 0, 0),
            TextAlign = ContentAlignment.MiddleLeft, FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(236, 240, 255), ForeColor = Color.FromArgb(46, 60, 117),
            Font = new Font(Font.FontFamily, 9, FontStyle.Bold)
        };
        broadcast.FlatAppearance.BorderColor = Color.FromArgb(210, 220, 231);
        var channels = new ContextMenuStrip();
        foreach (var (name, address) in new (string Name, string Address)[]
        {
            ("복지환경위원회", "http://109.1.33.5/main.php?gubun=L"),
            ("본회의ㆍ행정ㆍ예결위원회", "http://109.1.33.4/main.php?gubun=L"),
            ("문화경제위원회", "http://109.1.33.2/main.php?gubun=L"),
            ("도시건설위원회", "http://109.1.33.3/main.php?gubun=L")
        })
        {
            channels.Items.Add(name, null, (_, _) => TryAction(() => OpenInEdge(new Uri(address))));
        }
        broadcast.Disposed += (_, _) => channels.Dispose();
        broadcast.Paint += (_, e) => DrawShortcut(e.Graphics, broadcast, "📺", "시의회방송", "▾");
        broadcast.Click += (_, _) => channels.Show(broadcast, new Point(0, broadcast.Height));
        layout.Controls.Add(broadcast, 0, Service.All.Length + 1);

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(6, 3, 6, 4) };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var close = new Button { Text = "창 닫기", Dock = DockStyle.Fill, Margin = new Padding(1) };
        var settings = new Button { Text = "설정", Dock = DockStyle.Fill, Margin = new Padding(1) };
        close.Click += (_, _) => Close();
        settings.Click += (_, _) => OpenSettings();
        actions.Controls.Add(settings, 0, 0);
        actions.Controls.Add(close, 1, 0);
        layout.Controls.Add(actions, 0, Service.All.Length + 2);
        Controls.Add(layout);
    }

    private static void DrawShortcut(Graphics graphics, Button button, string icon, string caption, string arrow)
    {
        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        var dpi = button.DeviceDpi / 96f;
        var left = (int)Math.Round(8 * dpi);
        var textStart = (int)Math.Round(30 * dpi);
        var arrowWidth = (int)Math.Round(23 * dpi);
        var arrowStart = button.ClientSize.Width - arrowWidth;
        var height = button.ClientSize.Height;
        TextRenderer.DrawText(graphics, icon, button.Font, new Rectangle(left, 0, textStart - left, height),
            button.ForeColor, flags);
        var textEnd = arrowStart - (int)Math.Round(7 * dpi);
        DrawDistributedText(graphics, button, caption,
            new Rectangle(textStart, 0, Math.Max(0, textEnd - textStart), height), flags);
        TextRenderer.DrawText(graphics, arrow, button.Font, new Rectangle(arrowStart, 0, arrowWidth, height),
            button.ForeColor, flags | TextFormatFlags.HorizontalCenter);
    }

    private static void DrawDistributedText(Graphics graphics, Button button, string text,
        Rectangle bounds, TextFormatFlags flags)
    {
        if (text.Length == 0 || bounds.Width <= 0) return;

        var indexes = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        if (indexes.Length == 1)
        {
            TextRenderer.DrawText(graphics, text, button.Font, bounds, button.ForeColor,
                flags | TextFormatFlags.HorizontalCenter);
            return;
        }

        var glyphs = new string[indexes.Length];
        var widths = new int[indexes.Length];
        var totalWidth = 0;
        for (int i = 0; i < indexes.Length; i++)
        {
            var end = i + 1 < indexes.Length ? indexes[i + 1] : text.Length;
            glyphs[i] = text[indexes[i]..end];
            widths[i] = TextRenderer.MeasureText(graphics, glyphs[i], button.Font, Size.Empty, flags).Width;
            totalWidth += widths[i];
        }

        if (totalWidth > bounds.Width)
        {
            TextRenderer.DrawText(graphics, text, button.Font, bounds, button.ForeColor,
                flags | TextFormatFlags.EndEllipsis);
            return;
        }

        var spacing = (bounds.Width - totalWidth) / (double)(glyphs.Length - 1);
        var usedWidth = 0;
        for (int i = 0; i < glyphs.Length; i++)
        {
            var x = bounds.Left + usedWidth + (int)Math.Round(i * spacing);
            TextRenderer.DrawText(graphics, glyphs[i], button.Font,
                new Rectangle(x, bounds.Top, widths[i], bounds.Height), button.ForeColor, flags);
            usedWidth += widths[i];
        }
    }

    private Control CreateAppearanceControls()
    {
        var appearance = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty,
            Padding = new Padding(5, 2, 5, 1), BackColor = Color.FromArgb(245, 245, 245)
        };
        appearance.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        appearance.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        appearance.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        appearance.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        opacitySlider.Minimum = 40;
        opacitySlider.Maximum = 100;
        opacitySlider.Value = (int)Math.Round(Opacity * 100);
        opacitySlider.TickStyle = TickStyle.None;
        opacitySlider.AutoSize = false;
        opacitySlider.Dock = DockStyle.Fill;
        opacitySlider.Margin = Padding.Empty;
        opacitySlider.AccessibleName = "창 투명도";
        var value = new Label
        {
            Text = $"투명도 {opacitySlider.Value}%", AutoSize = true, Margin = Padding.Empty,
            Font = new Font(Font.FontFamily, 8)
        };
        opacitySlider.ValueChanged += (_, _) => TryAction(() =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(AppearanceKey);
            key.SetValue("Opacity", opacitySlider.Value);
            Opacity = opacitySlider.Value / 100d;
            value.Text = $"투명도 {opacitySlider.Value}%";
        });
        positionPin.Text = "창고정";
        positionPin.AccessibleName = "창 위치 고정";
        positionPin.Checked = positionLocked;
        positionPin.AutoSize = true;
        positionPin.Anchor = AnchorStyles.Left;
        positionPin.Margin = new Padding(3, 0, 1, 0);
        positionPin.Font = new Font(Font.FontFamily, 8);
        positionPin.Click += (_, _) => SetPositionLocked(positionPin.Checked);
        appearance.Controls.Add(value, 0, 0);
        appearance.SetColumnSpan(value, 2);
        appearance.Controls.Add(opacitySlider, 0, 1);
        appearance.Controls.Add(positionPin, 1, 1);
        return appearance;
    }

    private void SetPositionLocked(bool locked)
    {
        TryAction(() =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(AppearanceKey);
            key.SetValue("Left", Left);
            key.SetValue("Top", Top);
            key.SetValue("PositionLocked", locked ? 1 : 0);
            positionLocked = locked;
        });
        positionPin.Checked = trayPin.Checked = positionLocked;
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

    private bool openingSaeolLink;

    private async Task OpenServiceAsync(Service service)
    {
        var target = new Uri(service.Address, UriKind.Absolute);
        if (service.Key == "mail")
        {
            TryAction(() =>
            {
                OpenInEdge(OnmailCertificateInput.PublicMailbox);
                OnmailCertificateInput.Start(target, null, () => OpenInEdge(target));
            });
            return;
        }
        if (service.SaeolLink is { } link)
        {
            if (openingSaeolLink) return;
            openingSaeolLink = true;
            try
            {
                if (!await Task.Run(() => OnmailCertificateInput.TryOpenFromSaeol(link)))
                    OpenInEdge(target);

                if (service.CertificateButton is not null)
                    OnmailCertificateInput.Start(target, service.SupportsSavedLogin ? accounts.Get(service.Key) : null);
            }
            catch (Exception error)
            {
                if (!IsDisposed)
                    MessageBox.Show(this, $"새올의 ‘{link}’ 링크를 열 수 없습니다.\n{error.Message}", Text);
            }
            finally { openingSaeolLink = false; }
            return;
        }

        TryAction(() => OpenInEdge(EdgeLogin.CreateLaunchAddress(service, target)));
    }

    private static void OpenInEdge(Uri address)
    {
        using var process = Process.Start(new ProcessStartInfo("microsoft-edge:" + address.AbsoluteUri)
        {
            UseShellExecute = true
        });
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
            var edge = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles,
                    Environment.SpecialFolder.LocalApplicationData }
                .Select(place => Path.Combine(Environment.GetFolderPath(place), "Microsoft", "Edge", "Application", "msedge.exe"))
                .FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("Microsoft Edge를 찾을 수 없습니다.");
            var launch = new ProcessStartInfo(edge) { UseShellExecute = false };
            launch.ArgumentList.Add("--profile-directory=" + profile);
            launch.ArgumentList.Add("--new-window");
            launch.ArgumentList.Add("edge://extensions/");
            var existingWindows = EdgeExtensionSetup.SnapshotWindows();
            using var browser = Process.Start(launch) ?? throw new InvalidOperationException("Edge를 시작할 수 없습니다.");
            var result = await EdgeExtensionSetup.TryOpenPickerAsync(folder, profile, existingWindows);
            if (IsDisposed) return;
            var message = result switch
            {
                0 => $"Edge 자동 로그인 확장 v{ReleaseUpdates.CurrentVersion.ToString(3)} 등록을 확인했습니다.",
                2 => "Edge에서 ‘압축을 푼 확장 프로그램 로드’를 실행할 수 없습니다. 개발자 모드가 허용되는 환경이면 해당 옵션을 켜고 다시 실행하세요.",
                _ => "Edge에서 새 버전 등록을 확인하지 못했습니다. WorkSystemLauncher 카드의 새로 고침을 누르거나 아래 폴더를 선택하세요.\n\n" + folder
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

    private void OpenUpdateManagement()
    {
        if (!ReleaseUpdates.IsInstalled)
        {
            MessageBox.Show(this, $"현재 버전 v{ReleaseUpdates.CurrentVersion.ToString(3)}\n설치본에서 업데이트를 관리할 수 있습니다.", Text);
            return;
        }

        using var dialog = new Form
        {
            Text = "설치 및 업데이트 관리", Font = Font, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        using var layout = new FlowLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new Padding(12),
            WrapContents = false
        };
        var automatic = new CheckBox { Text = "새 정식 버전 자동 설치", Checked = autoInstallUpdates, AutoSize = true };
        automatic.Click += (_, _) =>
        {
            TryAction(() =>
            {
                using var key = Registry.CurrentUser.CreateSubKey(PreferencesKey);
                key.SetValue("AutoInstall", automatic.Checked ? 1 : 0);
                autoInstallUpdates = automatic.Checked;
            });
            automatic.Checked = autoInstallUpdates;
        };
        var status = new Label { Text = "새 버전을 확인하는 중입니다.", AutoSize = true, MaximumSize = new Size(400, 0) };
        var close = new Button { Text = "닫기", AutoSize = true, DialogResult = DialogResult.Cancel };
        layout.Controls.AddRange([
            new Label { Text = $"현재 버전 v{ReleaseUpdates.CurrentVersion.ToString(3)}", AutoSize = true },
            new Label { Text = "프로그램을 시작할 때 새 버전을 확인합니다.", AutoSize = true },
            automatic, status, close]);
        dialog.Controls.Add(layout);
        dialog.CancelButton = close;
        dialog.Shown += async (_, _) => await CheckUpdatesAsync(status);
        RestoreWindow();
        dialog.ShowDialog(this);
    }

    private async Task CheckUpdatesAsync(Label? status = null)
    {
        if (IsDisposed || quitting || !ReleaseUpdates.IsInstalled) return;
        if (checkingUpdates)
        {
            if (status is not null) status.Text = "이미 업데이트를 확인하거나 설치하는 중입니다.";
            return;
        }
        checkingUpdates = true;
        var approved = false;
        var token = updateLifetime.Token;
        void Report(string message)
        {
            if (status is { IsDisposed: false }) status.Text = message;
        }

        try
        {
            var update = await ReleaseUpdates.CheckAsync(token);
            if (token.IsCancellationRequested || quitting || status is { IsDisposed: true }) return;
            if (update is null)
            {
                Report("최신 버전을 사용하고 있습니다.");
                return;
            }
            Report($"새 버전 v{update.Version.ToString(3)}이 있습니다.");
            if (status is null && (dismissedUpdate == update.Version || !Enabled)) return;
            var unattended = status is null && autoInstallUpdates;
            var message = $"v{update.Version.ToString(3)}이 있습니다. 지금 다운로드하고 설치할까요?\n" +
                "다운로드가 완료되면 바로가기 프로그램을 다시 시작합니다. Edge 탭은 그대로 열려 있습니다.";
            if (!unattended && MessageBox.Show(status?.FindForm() ?? this, message, "WorkSystemLauncher 업데이트",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                dismissedUpdate = update.Version;
                return;
            }
            approved = true;
            tray.ShowBalloonTip(3000, Text, "업데이트 설치 파일을 다운로드합니다.", ToolTipIcon.Info);
            var installer = await ReleaseUpdates.DownloadAsync(update, token);
            if (token.IsCancellationRequested || quitting) return;
            if (unattended && (!autoInstallUpdates || !Enabled))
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
            Application.Exit();
        }
        catch (UpdateRateLimitedException)
        {
            if (token.IsCancellationRequested || quitting) return;
            Report("GitHub 요청 한도로 새 버전을 확인하지 못했습니다.");
            updateTimer.Interval = (int)TimeSpan.FromMinutes(30).TotalMilliseconds;
            updateTimer.Start();
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && !quitting)
            {
                Report("업데이트를 진행할 수 없습니다. " + error.Message);
                if (approved)
                    MessageBox.Show(this, "업데이트를 진행할 수 없습니다.\n" + error.Message, Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally { checkingUpdates = false; }
    }

    private void TryAction(Action action)
    {
        try { action(); }
        catch (Exception error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
