using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace WorkSystemLauncher;

internal static class OnmailCertificateInput
{
    private static int active;
    internal static bool IsActive => Volatile.Read(ref active) != 0;
    internal static readonly Uri PublicMailbox = new("https://kmmbox.korea.kr/mail/mainframe");

    internal static void Start(Uri target, Account? account, Action? openLogin = null)
    {
        if (Interlocked.Exchange(ref active, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var timer = Stopwatch.StartNew();
                var opened = false;
                var storageSelected = false;
                var onmailLoginClicked = false;
                while (timer.Elapsed < TimeSpan.FromSeconds(30))
                {
                    if (openLogin is not null)
                    {
                        var mailbox = ReadPublicMailbox(out var acknowledgedLogout);
                        if (mailbox == true && timer.Elapsed >= TimeSpan.FromSeconds(2)) return;
                        if (acknowledgedLogout)
                        {
                            await Task.Delay(700);
                            if (ReadPublicMailbox(out _, acknowledgeLogout: false) is not null)
                                openLogin();
                            openLogin = null;
                        }
                        else if (mailbox == false && timer.Elapsed >= TimeSpan.FromSeconds(8))
                        {
                            openLogin();
                            openLogin = null;
                        }
                    }
                    if (TrySubmit(target, account, ref opened, ref storageSelected, ref onmailLoginClicked)) return;
                    await Task.Delay(350);
                }
            }
            catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException
                or COMException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                // The certificate dialog remains available for manual entry.
            }
            finally { Interlocked.Exchange(ref active, 0); }
        });
    }

    internal static bool TryOpenFromSaeol(string linkName) =>
        TryOpenFromSaeol(new PropertyCondition(AutomationElement.NameProperty, linkName));

    internal static bool TryOpenElectronicDocumentsFromSaeol() =>
        TryOpenFromSaeol(Condition.TrueCondition, name =>
            System.Text.RegularExpressions.Regex.IsMatch(name,
                @"^\s*결재\s*대기\s*(?:[:：]?\s*[\[(]?\s*[\d,]+\s*건?\s*[\])]?)?\s*(?:[ (]*새\s*창(?:\s*열기)?\)?)?\s*$"));

    private static bool TryOpenFromSaeol(Condition nameCondition, Func<string, bool>? matchesName = null)
    {
        var portal = new Uri("http://109.1.0.25:3100/ntis/pegasusLogOn.do");
        var browserWindows = new List<IntPtr>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle)) return true;
            var title = new System.Text.StringBuilder(256);
            GetWindowText(handle, title, title.Capacity);
            if (!title.ToString().Contains("새올 행정시스템", StringComparison.Ordinal)) return true;
            GetWindowThreadProcessId(handle, out var pid);
            if (pid == 0) return true;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (process.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase))
                    browserWindows.Add(handle);
            }
            catch (ArgumentException) { }
            return true;
        }, IntPtr.Zero);

        AutomationElement? candidate = null;
        var candidateWindow = IntPtr.Zero;
        foreach (var handle in browserWindows)
        {
            var window = AutomationElement.FromHandle(handle);
            if (!IsAtAddress(window, portal)) continue;

            var matches = window.FindAll(TreeScope.Descendants, new AndCondition(
                nameCondition,
                new PropertyCondition(AutomationElement.IsEnabledProperty, true)));
            var links = matches.Cast<AutomationElement>().Where(element =>
                (element.Current.ControlType == ControlType.Hyperlink || element.Current.ControlType == ControlType.Button) &&
                (matchesName is null || matchesName(element.Current.Name))).ToArray();
            if (links.Length == 0) continue;
            if (links.Length != 1 || candidate is not null) return false;
            candidate = links[0];
            candidateWindow = handle;
        }
        if (candidate is null) return false;
        var visible = RevealSaeolLink(candidate, candidateWindow);
        if (candidate.TryGetCurrentPattern(InvokePattern.Pattern, out var action) && action is InvokePattern invoke)
        {
            try
            {
                invoke.Invoke();
                return true;
            }
            catch (InvalidOperationException) { }
            catch (COMException) { }
        }

        // Keyboard activation requires the verified link to be on screen.
        if (!visible) return false;
        if (GetForegroundWindow() != candidateWindow) SetForegroundWindow(candidateWindow);
        if (GetForegroundWindow() != candidateWindow) return false;
        candidate.SetFocus();
        if (GetForegroundWindow() != candidateWindow || !candidate.Current.HasKeyboardFocus) return false;
        SendKeys.SendWait("{ENTER}");
        return true;
    }

    private static bool RevealSaeolLink(AutomationElement link, IntPtr window)
    {
        if (!link.Current.IsOffscreen && !link.Current.BoundingRectangle.IsEmpty) return true;

        if (link.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var action) && action is ScrollItemPattern scroll)
        {
            try { scroll.ScrollIntoView(); }
            catch (InvalidOperationException) { }
            catch (COMException) { }
            if (WaitForLinkOnScreen(link)) return true;
        }

        // In IE mode restoring focus to a link can scroll its frame into view.
        if (GetForegroundWindow() != window) SetForegroundWindow(window);
        if (GetForegroundWindow() != window) return false;
        link.SetFocus();
        return WaitForLinkOnScreen(link);
    }

    private static bool WaitForLinkOnScreen(AutomationElement link)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (!link.Current.IsOffscreen && !link.Current.BoundingRectangle.IsEmpty) return true;
            Thread.Sleep(100);
        }
        return false;
    }

    private static bool? ReadPublicMailbox(out bool acknowledgedLogout, bool acknowledgeLogout = true)
    {
        acknowledgedLogout = false;
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero) return null;
        GetWindowThreadProcessId(handle, out var pid);
        if (pid == 0) return null;
        using var process = Process.GetProcessById((int)pid);
        if (!process.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase)) return null;
        var window = AutomationElement.FromHandle(handle);
        if (acknowledgeLogout && TryAcknowledgePublicMailLogout(window, handle))
        {
            acknowledgedLogout = true;
            return null;
        }
        if (!IsAtAddress(window, PublicMailbox)) return null;

        return window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, "top-logo-image"),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false))) is not null;
    }
    private static bool TryAcknowledgePublicMailLogout(AutomationElement window, IntPtr handle)
    {
        var noticeText = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
        var notices = window.FindAll(TreeScope.Descendants, noticeText).Cast<AutomationElement>()
            .Where(element => GetDocument(element) is null &&
                element.Current.Name.Contains("자동 로그아웃", StringComparison.Ordinal) &&
                element.Current.Name.Contains("재로그인", StringComparison.Ordinal)).ToArray();
        if (notices.Length != 1) return false;

        var confirm = new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "확인"),
                new PropertyCondition(AutomationElement.NameProperty, "OK")),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true));
        var walker = TreeWalker.RawViewWalker;
        for (var scope = walker.GetParent(notices[0]); scope is not null; scope = walker.GetParent(scope))
        {
            var buttons = scope.FindAll(TreeScope.Descendants, confirm).Cast<AutomationElement>()
                .Where(button => GetDocument(button) is null).ToArray();
            if (buttons.Length > 1) return false;
            if (buttons.Length == 1)
            {
                var source = scope.Current.Name.Contains(PublicMailbox.Host, StringComparison.OrdinalIgnoreCase) ||
                    scope.FindAll(TreeScope.Descendants, noticeText).Cast<AutomationElement>()
                        .Any(element => GetDocument(element) is null &&
                            element.Current.Name.StartsWith(PublicMailbox.Host, StringComparison.OrdinalIgnoreCase));
                if (source && GetForegroundWindow() == handle) return InvokeUnique(buttons[0]);
            }
            if (Equals(scope, window)) break;
        }
        return false;
    }
    private static bool TrySubmit(Uri target, Account? account, ref bool opened, ref bool storageSelected, ref bool onmailLoginClicked)
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero) return false;
        GetWindowThreadProcessId(handle, out var pid);
        if (pid == 0) return false;
        using var process = Process.GetProcessById((int)pid);
        if (!process.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase)) return false;

        var window = AutomationElement.FromHandle(handle);
        if (!IsAtAddress(window, target)) return false;
        var sharing = target.Host == "next.share.go.kr";
        var publicMail = target.Host == "mail.korea.kr";
        if (sharing && !storageSelected)
        {
            if (TrySelectHardDisk(window, handle, target)) storageSelected = true;
            else if (!opened) opened = InvokeUnique(FindUnique(window, "btnLoginPki", ControlType.Button));
            return false;
        }
        var field = FindUnique(window, publicMail ? "xwup_certselect_tek_input1" : "input_cert_pw", ControlType.Edit);
        if (sharing && field is null) field = FindSharingPassword(window);
        if (field is null)
        {
            if (!opened && !sharing)
            {
                opened = publicMail ? TryOpenPublicMailCertificate(window) : TryOpenCertificate(window, handle, target, account?.Id);
                if (!opened && !publicMail && !onmailLoginClicked && TryClickOnmailLogin(window, handle, target, out var signedIn))
                {
                    onmailLoginClicked = true;
                    return signedIn;
                }
            }
            return false;
        }

        // Public mail requires its own keyboard-security input flow.
        if (publicMail) return true;
        var password = account?.CertificatePassword;
        if (string.IsNullOrEmpty(password)) return true;
        if (!field.Current.IsPassword ||
            !field.TryGetCurrentPattern(ValuePattern.Pattern, out var value) ||
            value is not ValuePattern input || input.Current.IsReadOnly ||
            !IsCertificateField(field, target))
            return false;

        field.SetFocus();
        if (GetForegroundWindow() != handle || !field.Current.HasKeyboardFocus ||
            !IsAtAddress(window, target) || !IsCertificateField(field, target))
            return false;

        input.SetValue(password);
        Thread.Sleep(500);
        ConfirmCertificate(window, handle, field, target);
        return true;
    }

    private static void ConfirmCertificate(AutomationElement window, IntPtr handle, AutomationElement field, Uri target)
    {
        var document = GetDocument(field);
        if (document is null) return;
        var confirm = new AndCondition(
            new OrCondition(new PropertyCondition(AutomationElement.NameProperty, "확인"),
                new PropertyCondition(AutomationElement.NameProperty, "OK")),
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink)),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true));
        var walker = TreeWalker.RawViewWalker;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (GetForegroundWindow() != handle || !IsAtAddress(window, target) ||
                !IsCertificateField(field, target)) return;

            for (var scope = walker.GetParent(field); scope is not null; scope = walker.GetParent(scope))
            {
                var buttons = scope.FindAll(TreeScope.Descendants, confirm).Cast<AutomationElement>()
                    .Where(button => Equals(GetDocument(button), document)).ToArray();
                if (buttons.Length > 1) return;
                if (buttons.Length == 1 && InvokeUnique(buttons[0])) return;
                if (Equals(scope, document)) break;
            }
            Thread.Sleep(250);
        }
    }

    private static bool TrySelectHardDisk(AutomationElement window, IntPtr handle, Uri target)
    {
        var elements = window.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem))));
        var candidates = elements.Cast<AutomationElement>().Where(item =>
        {
            var name = string.Concat(item.Current.Name.Where(character => !char.IsWhiteSpace(character) && character != '/'));
            return name is "하드디스크이동식" or "하드디스크이동식선택됨";
        }).ToArray();
        if (candidates.Length != 1 || GetForegroundWindow() != handle || !IsAtAddress(window, target)) return false;
        var disk = candidates[0];
        if (disk.Current.Name.Contains("선택됨", StringComparison.Ordinal)) return true;
        if (disk.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var value) && value is SelectionItemPattern selection)
        {
            if (!selection.Current.IsSelected) selection.Select();
            return true;
        }
        return InvokeUnique(disk);
    }

    private static AutomationElement? FindSharingPassword(AutomationElement window)
    {
        var fields = window.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.IsPasswordProperty, true),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
        var matches = fields.Cast<AutomationElement>().Where(field => field.Current.Name.Trim() is
            "인증서 비밀번호" or "인증서 비밀번호 입력" or "비밀번호를 입력하시오.").ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool InvokeUnique(AutomationElement? element)
    {
        if (element is null || !element.TryGetCurrentPattern(InvokePattern.Pattern, out var value) ||
            value is not InvokePattern invoke)
            return false;
        invoke.Invoke();
        return true;
    }

    private static bool TryOpenPublicMailCertificate(AutomationElement window)
    {
        var controls = window.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, "인증서 로그인"),
            new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
        if (controls.Count != 1 ||
            !controls[0].TryGetCurrentPattern(InvokePattern.Pattern, out var action) ||
            action is not InvokePattern invoke)
            return false;
        invoke.Invoke();
        return true;
    }

    private static bool TryClickOnmailLogin(AutomationElement window, IntPtr handle, Uri target, out bool signedIn)
    {
        signedIn = false;
        if (target.Host != "onmail.go.kr" || FindUnique(window, "btnGpki", ControlType.Button) is not null)
            return false;

        var buttons = window.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, "로그인"),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink))));
        var candidates = buttons.Cast<AutomationElement>().Where(button => GetDocument(button) is not null).ToArray();
        if (candidates.Length != 1) return false;
        var document = GetDocument(candidates[0]);
        if (document is null || (TryReadUri(document, out var uri) && uri is not null && !SameOrigin(uri, target)))
            return false;

        var text = document.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) && pattern is TextPattern readable
            ? readable.DocumentRange.GetText(4096) : "";
        if (!text.Contains("되어있습니다", StringComparison.Ordinal) && !text.Contains("되었습니다", StringComparison.Ordinal))
        {
            var labels = document.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            text += " " + string.Join(" ", labels.Cast<AutomationElement>().Select(label => label.Current.Name));
        }
        var compact = string.Concat(text.Where(character => !char.IsWhiteSpace(character)));
        signedIn = compact.Contains("로그인되어있습니다", StringComparison.Ordinal);
        var signedOut = compact.Contains("정상적으로로그아웃되었습니다", StringComparison.Ordinal) ||
            compact.Contains("정상적으로로그아웃되었읍니다", StringComparison.Ordinal);
        return signedIn != signedOut && GetForegroundWindow() == handle && IsAtAddress(window, target) &&
            InvokeUnique(candidates[0]);
    }

    private static bool SameOrigin(Uri first, Uri second) =>
        first.Scheme == second.Scheme && first.Host == second.Host && first.Port == second.Port && first.UserInfo.Length == 0;
    private static bool TryOpenCertificate(AutomationElement window, IntPtr handle, Uri target, string? accountId)
    {
        var button = FindUnique(window, "btnGpki", ControlType.Button);
        if (button is null || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var action) ||
            action is not InvokePattern invoke)
            return false;

        var user = FindUnique(window, "gpkiInputId", ControlType.Edit);
        if (user is null || user.Current.IsPassword ||
            !user.TryGetCurrentPattern(ValuePattern.Pattern, out var value) || value is not ValuePattern input)
            return false;

        if (GetForegroundWindow() != handle || !IsAtAddress(window, target)) return false;
        if (!string.IsNullOrWhiteSpace(accountId) && input.Current.Value != accountId)
        {
            if (input.Current.IsReadOnly) return false;
            input.SetValue(accountId);
        }
        if (string.IsNullOrWhiteSpace(input.Current.Value) || GetForegroundWindow() != handle ||
            !IsAtAddress(window, target))
            return false;

        invoke.Invoke();
        return true;
    }

    private static bool IsCertificateField(AutomationElement field, Uri target)
    {
        var document = GetDocument(field);
        if (document is null) return false;
        // Edge providers can omit the iframe URL. The foreground Edge tab's address
        // has already been checked in that case, together with the unique protected control.
        if (!TryReadUri(document, out var uri) || uri is null) return true;
        return uri.GetLeftPart(UriPartial.Authority) == target.GetLeftPart(UriPartial.Authority) &&
            (target.Host is "next.share.go.kr" or "onmail.go.kr" || uri.AbsolutePath == "/gpkisecureweb/client/GPKIWeb/Child.html" ||
                uri.AbsolutePath == target.AbsolutePath);
    }

    private static AutomationElement? GetDocument(AutomationElement element)
    {
        var walker = TreeWalker.RawViewWalker;
        for (var current = walker.GetParent(element); current is not null; current = walker.GetParent(current))
        {
            if (current.Current.ControlType == ControlType.Document) return current;
        }
        return null;
    }

    private static bool IsAtAddress(AutomationElement window, Uri target)
    {
        var address = FindUnique(window, "view_1017", ControlType.Edit)
            ?? FindUnique(window, "addressEditBox", ControlType.Edit)
            ?? FindUnique(window, "omnibox", ControlType.Edit);
        if (address is null || !address.TryGetCurrentPattern(ValuePattern.Pattern, out var value) ||
            value is not ValuePattern pattern)
            return false;

        var displayed = pattern.Current.Value.Trim();
        if (target.Host is "next.share.go.kr" or "onmail.go.kr")
        {
            if (displayed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(displayed, UriKind.Absolute, out var absolute))
                return SameOrigin(absolute, target);

            // Edge can hide the scheme in the address bar. Confirm it on the active document.
            if (!displayed.Equals(target.Authority, StringComparison.OrdinalIgnoreCase) &&
                !displayed.StartsWith(target.Authority + "/", StringComparison.OrdinalIgnoreCase))
                return false;
            var documents = window.FindAll(TreeScope.Descendants,
                new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            return documents.Cast<AutomationElement>().Any(document =>
                TryReadUri(document, out var uri) && uri is not null &&
                uri.Scheme == Uri.UriSchemeHttps && uri.Authority == target.Authority);
        }
        if (string.Equals(displayed, target.Authority + target.AbsolutePath, StringComparison.OrdinalIgnoreCase))
            return true;
        return Uri.TryCreate(displayed, UriKind.Absolute, out var uri) &&
            uri.GetLeftPart(UriPartial.Path) == target.GetLeftPart(UriPartial.Path);
    }

    private static bool TryReadUri(AutomationElement element, out Uri? uri)
    {
        uri = null;
        return element.TryGetCurrentPattern(ValuePattern.Pattern, out var value) &&
            value is ValuePattern pattern && Uri.TryCreate(pattern.Current.Value, UriKind.Absolute, out uri);
    }

    private static AutomationElement? FindUnique(AutomationElement root, string id, ControlType type)
    {
        var condition = new AndCondition(
            new PropertyCondition(AutomationElement.AutomationIdProperty, id),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true));
        var matches = root.FindAll(TreeScope.Descendants, condition);
        return matches.Count == 1 ? matches[0] : null;
    }

    private delegate bool EnumerateWindows(IntPtr window, IntPtr context);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumerateWindows callback, IntPtr context);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder title, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}

