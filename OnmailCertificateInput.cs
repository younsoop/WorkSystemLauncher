using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace WorkSystemLauncher;

internal static class OnmailCertificateInput
{
    private static int active;

    internal static void Start(Uri target, string? password)
    {
        if (string.IsNullOrEmpty(password) || Interlocked.Exchange(ref active, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed < TimeSpan.FromSeconds(30))
                {
                    if (TrySubmit(target, password)) return;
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

    private static bool TrySubmit(Uri target, string password)
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero) return false;
        GetWindowThreadProcessId(handle, out var pid);
        if (pid == 0) return false;
        using var process = Process.GetProcessById((int)pid);
        if (!process.ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase)) return false;

        var window = AutomationElement.FromHandle(handle);
        if (!IsOnmail(window, target)) return false;
        var field = FindUnique(window, "input_cert_pw", ControlType.Edit);
        var confirm = FindUnique(window, "btn_confirm_iframe", ControlType.Button);
        if (field is null || confirm is null || !field.Current.IsPassword ||
            !field.TryGetCurrentPattern(ValuePattern.Pattern, out var value) ||
            value is not ValuePattern input || input.Current.IsReadOnly ||
            !confirm.TryGetCurrentPattern(InvokePattern.Pattern, out var action) ||
            action is not InvokePattern submit || !SameCertificateDocument(field, confirm, target))
            return false;

        field.SetFocus();
        if (GetForegroundWindow() != handle || !field.Current.HasKeyboardFocus || !IsOnmail(window, target))
            return false;
        input.SetValue(password);
        // Never retry a submission or issue an untargeted keystroke.
        if (GetForegroundWindow() == handle && IsOnmail(window, target) &&
            SameCertificateDocument(field, confirm, target) && confirm.Current.IsEnabled)
            submit.Invoke();
        return true;
    }

    private static bool SameCertificateDocument(AutomationElement field, AutomationElement button, Uri target)
    {
        var document = GetDocument(field);
        return document is not null && document.Equals(GetDocument(button)) &&
            TryReadUri(document, out var uri) && uri is not null &&
            uri.GetLeftPart(UriPartial.Authority) == target.GetLeftPart(UriPartial.Authority) &&
            uri.AbsolutePath == "/gpkisecureweb/client/GPKIWeb/Child.html";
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

    private static bool IsOnmail(AutomationElement window, Uri target)
    {
        var address = FindUnique(window, "view_1017", ControlType.Edit)
            ?? FindUnique(window, "addressEditBox", ControlType.Edit)
            ?? FindUnique(window, "omnibox", ControlType.Edit);
        return address is not null && TryReadUri(address, out var uri) && uri is not null &&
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

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
