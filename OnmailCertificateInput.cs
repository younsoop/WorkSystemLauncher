using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace WorkSystemLauncher;

internal static class OnmailCertificateInput
{
    private static int active;

    internal static void Start(Uri target, Account? account)
    {
        if (Interlocked.Exchange(ref active, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var timer = Stopwatch.StartNew();
                var opened = false;
                var storageSelected = false;
                while (timer.Elapsed < TimeSpan.FromSeconds(30))
                {
                    if (TrySubmit(target, account, ref opened, ref storageSelected)) return;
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

    internal static bool TryOpenFromSaeol(string linkName)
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
                new PropertyCondition(AutomationElement.NameProperty, linkName),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true)));
            var links = matches.Cast<AutomationElement>().Where(element =>
                element.Current.ControlType == ControlType.Hyperlink || element.Current.ControlType == ControlType.Button).ToArray();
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

    private static bool TrySubmit(Uri target, Account? account, ref bool opened, ref bool storageSelected)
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
                opened = publicMail ? TryOpenPublicMailCertificate(window) : TryOpenCertificate(window, handle, target, account?.Id);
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

        // Match the working Python integration: write via UI Automation to this protected edit.
        input.SetValue(password);
        Thread.Sleep(500);
        if (GetForegroundWindow() != handle || !field.Current.HasKeyboardFocus ||
            !IsAtAddress(window, target) || !IsCertificateField(field, target))
            return true;

        // Submit from the same focused field, as the certificate provider's Enter handler expects.
        SendKeys.SendWait("{ENTER}");
        return true;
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
            (target.Host == "next.share.go.kr" || uri.AbsolutePath == "/gpkisecureweb/client/GPKIWeb/Child.html" ||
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
        if (target.Host == "next.share.go.kr")
        {
            if (Uri.TryCreate(displayed, UriKind.Absolute, out var sharingUri))
                return sharingUri.Scheme == Uri.UriSchemeHttps && sharingUri.Authority == target.Authority;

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
