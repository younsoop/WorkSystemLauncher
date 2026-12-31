using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace WorkSystemLauncher;

internal static class WorkDocumentAutomation
{
    internal static readonly Uri SaeolLogin = new("http://109.1.0.25:3100/ntis/athena/pegasus/login/login_main.jsp");

    internal static async Task LoginToSaeolAsync(string password, Action open)
    {
        if (Foreground()?.Current.Name == "PassNi 인증서 선택")
            throw new InvalidOperationException("기존 인증서 선택 창을 닫은 뒤 다시 실행하세요.");

        open();
        if (string.IsNullOrEmpty(password)) return;
        var requested = false;
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(60))
        {
            var window = Foreground();
            if (window?.Current.Name == "PassNi 인증서 선택" && IsProcess(window, "PassNi", "msedge"))
            {
                var field = Unique(window, ControlType.Edit, item => item.Current.IsPassword);
                var confirm = FindAction(window, "확인");
                if (field is not null && confirm is not null &&
                    field.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
                    pattern is ValuePattern value && !value.Current.IsReadOnly)
                {
                    field.SetFocus();
                    if (!Equals(Foreground(), window) || !field.Current.HasKeyboardFocus) return;
                    value.SetValue(password);
                    if (Equals(Foreground(), window)) Invoke(confirm);
                    return;
                }
            }
            else if (!requested && window is not null && IsProcess(window, "msedge") &&
                AtSite(window, SaeolLogin.Authority, allowSubpaths: true))
            {
                var button = One(new[] { "공동인증서 선택하기", "인증서 선택", "인증서 로그인", "공동인증서 로그인" }
                    .Select(name => FindAction(window, name)).OfType<AutomationElement>());
                if (button is not null) requested = Invoke(button);
            }
            await Task.Delay(500);
        }
    }

    internal static async Task<int> ProcessRedraftsAsync(string reasonText)
    {
        var window = One(AutomationElement.RootElement.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1"))
            .Cast<AutomationElement>().Where(item => !item.Current.IsOffscreen && IsProcess(item, "msedge") &&
                AtSite(item, "109.1.0.150", allowSubpaths: true)));
        if (window is null)
            throw new InvalidOperationException("Edge에서 온나라 전자문서를 연 다음, 재기안할 문서를 표시해 주세요.");

        var handle = new IntPtr(window.Current.NativeWindowHandle);
        if (GetForegroundWindow() != handle) SetForegroundWindow(handle);
        var activated = await WaitAsync(() => GetForegroundWindow() == handle ? window : null, 12);
        if (activated is null)
            throw new InvalidOperationException("온나라 Edge 창을 앞으로 가져온 뒤 다시 실행하세요.");

        if (FindAction(window, "재기안") is not null || FindAction(window, "문서처리") is not null ||
            FindById(window, ControlType.Edit, "passreason") is not null)
            throw new InvalidOperationException("기존 기안 편집창을 닫고 임시저장함 목록에서 시작하세요.");

        var folder = FindAction(window, "임시저장함");
        if (folder is null)
        {
            Invoke(FindAction(window, "처리할 문서"));
            folder = await WaitAsync(() => FindAction(window, "임시저장함"), 8);
        }
        if (folder is null || GetForegroundWindow() != handle)
            throw new InvalidOperationException("온나라 임시저장함을 찾지 못했습니다.");
        var alreadyInFolder = window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
            new PropertyCondition(AutomationElement.NameProperty, "임시저장함"))) is not null;
        if (!alreadyInFolder && !Invoke(folder))
            throw new InvalidOperationException("임시저장함을 열지 못했습니다.");

        var existingWindows = EdgeWindows().Select(item => item.Current.NativeWindowHandle).ToHashSet();
        var draft = await WaitAsync(() => FirstDraftLink(window), 15);
        if (draft is null)
            throw new InvalidOperationException("임시저장함 첫 행에서 저장일자 바로 다음 제목 셀을 찾지 못했습니다.");
        if (GetForegroundWindow() != handle || !OpenDraftTitle(window, draft))
            throw new InvalidOperationException("임시저장함 첫 제목을 눌렀는지 확인하지 못했습니다.");

        var listing = window;
        window = await WaitAsync(() => One(EdgeWindows().Where(item =>
            !existingWindows.Contains(item.Current.NativeWindowHandle) &&
            item.Current.Name.Contains("문서관리카드", StringComparison.Ordinal) &&
            AtSite(item, "109.1.0.150", allowSubpaths: true))), 20)
            ?? throw new InvalidOperationException("첫 문서 제목을 클릭했으나 새 문서관리카드 창을 찾지 못했습니다.");
        var completed = 0;
        try
        {
            while (true)
            {
                var editorAction = await WaitAsync(() => FindCardProcess(window) ??
                    FindAction(window, "재기안"), 20);
                RequireForeground(window);
                if (editorAction?.Current.Name.Trim() == "재기안" && Invoke(editorAction))
                    editorAction = await WaitAsync(() => FindCardProcess(window), 20);
                RequireForeground(window);
                if (editorAction is null || !Invoke(editorAction))
                    throw new InvalidOperationException("문서처리 버튼을 확인하지 못했습니다.");

                var reason = await WaitAsync(() => FindById(window, ControlType.Edit, "passreason"), 12);
                if (reason is null || !reason.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
                    pattern is not ValuePattern input || input.Current.IsReadOnly)
                    throw new InvalidOperationException("개인정보 사유 입력란을 확인하지 못했습니다.");
                if (!string.IsNullOrEmpty(input.Current.Value) && input.Current.Value != reasonText)
                    throw new InvalidOperationException("이미 작성된 개인정보 사유가 있습니다.");

                RequireForeground(window);
                input.SetValue(reasonText);
                var checkbox = FindById(window, ControlType.CheckBox, "chkPrivacyInfoOneMore");
                if (checkbox is not null)
                {
                    if (!checkbox.TryGetCurrentPattern(TogglePattern.Pattern, out var togglePattern) ||
                        togglePattern is not TogglePattern toggle)
                        throw new InvalidOperationException("개인정보 확인 체크박스를 확인하지 못했습니다.");
                    if (toggle.Current.ToggleState == ToggleState.Off) toggle.Toggle();
                    if (toggle.Current.ToggleState != ToggleState.On)
                        throw new InvalidOperationException("개인정보 확인 체크 상태를 검증하지 못했습니다.");
                }

                var confirm = await WaitAsync(() => FindById(window, ControlType.Button, "confirmBT"), 8);
                RequireForeground(window);
                if (!Equals(reason, FindById(window, ControlType.Edit, "passreason")) ||
                    input.Current.Value != reasonText || confirm is null || !Invoke(confirm))
                    throw new InvalidOperationException("입력 내용을 검증하거나 확인 버튼을 누르지 못했습니다.");
                completed++;

                var next = await WaitAsync(() => FindNextPrompt(window) ?? FindNextPrompt(listing), 15);
                if (next is null)
                {
                    if (FindById(window, ControlType.Edit, "passreason") is not null)
                        throw new InvalidOperationException("확인을 눌렀으나 사유 입력창이 닫히지 않았습니다.");
                    return completed;
                }
                if (GetForegroundWindow() != new IntPtr(window.Current.NativeWindowHandle) &&
                    GetForegroundWindow() != new IntPtr(listing.Current.NativeWindowHandle))
                    throw new InvalidOperationException("다음 문서 확인창이 활성화되어 있지 않습니다.");
                if (!Invoke(next)) throw new InvalidOperationException("다음 문서 확인을 누르지 못했습니다.");
                await Task.Delay(600);
                if (Equals(next, FindNextPrompt(window)))
                    throw new InvalidOperationException("다음 문서로 전환되지 않았습니다.");
            }
        }
        catch (Exception error) when (error is InvalidOperationException or ElementNotAvailableException or COMException)
        {
            throw new InvalidOperationException($"확인 클릭 {completed}건 후 중단했습니다. {error.Message}", error);
        }
    }

    private static AutomationElement? FirstDraftLink(AutomationElement window)
    {
        var grid = Unique(window, ControlType.Table, item => item.Current.AutomationId == "dctList");
        if (grid is null) return null;
        var visible = grid.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)).Cast<AutomationElement>().ToArray();
        var date = visible.Where(item => item.Current.ControlType == ControlType.DataItem &&
                System.Text.RegularExpressions.Regex.IsMatch(item.Current.Name.Trim(),
                    @"^\d{4}\s*[./-]\s*\d{1,2}\s*[./-]\s*\d{1,2}\.?$") &&
                !item.Current.BoundingRectangle.IsEmpty)
            .OrderBy(item => item.Current.BoundingRectangle.Top).FirstOrDefault();
        if (date is null) return null;

        var walker = TreeWalker.ControlViewWalker;
        var title = walker.GetNextSibling(date);
        if (title?.Current.ControlType != ControlType.DataItem || !title.Current.IsEnabled ||
            title.Current.IsOffscreen || string.IsNullOrWhiteSpace(title.Current.Name)) return null;
        return title;
    }

    private static bool OpenDraftTitle(AutomationElement window, AutomationElement title)
    {
        RequireForeground(window);
        if (title.Current.ControlType == ControlType.Hyperlink && Invoke(title)) return true;
        var box = title.Current.BoundingRectangle;
        var point = new System.Windows.Point(box.Left + Math.Min(box.Width / 2, 35), box.Top + box.Height / 2);
        var walker = TreeWalker.RawViewWalker;
        for (var hit = AutomationElement.FromPoint(point); hit is not null && !Equals(hit, window);
            hit = walker.GetParent(hit))
        {
            if (!Equals(hit, title)) continue;
            if (!SetCursorPos((int)point.X, (int)point.Y)) return false;
            RequireForeground(window);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            return true;
        }
        return false;
    }

    private static AutomationElement? FindNextPrompt(AutomationElement window)
    {
        var matches = window.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>();
        var message = One(matches.Where(item => !item.Current.IsOffscreen &&
            string.Concat(item.Current.Name.Where(c => !char.IsWhiteSpace(c))) == "다음문서를처리하시겠습니까?"));
        if (message is null) return null;
        var walker = TreeWalker.ControlViewWalker;
        for (var scope = walker.GetParent(message); scope is not null && !Equals(scope, window) &&
            scope.Current.ControlType != ControlType.Document; scope = walker.GetParent(scope))
        {
            var confirm = FindAction(scope, "확인");
            if (confirm is not null && FindAction(scope, "취소") is not null) return confirm;
        }
        return null;
    }

    private static AutomationElement? FindById(AutomationElement window, ControlType type, string id) =>
        Unique(window, type, item => item.Current.AutomationId == id);

    private static void RequireForeground(AutomationElement window)
    {
        if (GetForegroundWindow() != new IntPtr(window.Current.NativeWindowHandle) ||
            !AtSite(window, "109.1.0.150", allowSubpaths: true))
            throw new InvalidOperationException("온나라 창의 포커스 또는 주소가 바뀌었습니다.");
    }

    private static async Task<AutomationElement?> WaitAsync(Func<AutomationElement?> probe, int seconds)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            try
            {
                if (probe() is { } item) return item;
            }
            catch (ElementNotAvailableException)
            {
                // Edge recreates the accessibility elements when it refreshes the list or opens a card.
            }
            await Task.Delay(300);
        }
        return null;
    }

    private static bool AtSite(AutomationElement window, string authority, bool allowSubpaths)
    {
        var address = Unique(window, ControlType.Edit, item => item.Current.AutomationId is
            "view_1017" or "addressEditBox" or "omnibox");
        if (address is null || !address.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
            pattern is not ValuePattern value) return false;
        var text = value.Current.Value.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.UserInfo.Length == 0 && uri.Authority == authority && (allowSubpaths || uri.AbsolutePath == "/");
    }

    private static IEnumerable<AutomationElement> EdgeWindows() =>
        AutomationElement.RootElement.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1"))
            .Cast<AutomationElement>().Where(item => !item.Current.IsOffscreen && IsProcess(item, "msedge"));

    private static AutomationElement? FindCardProcess(AutomationElement window) =>
        window.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, "문서처리"),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
            new PropertyCondition(AutomationElement.IsEnabledProperty, true)))
            .Cast<AutomationElement>().FirstOrDefault(item => !item.Current.IsOffscreen);

    private static AutomationElement? FindAction(AutomationElement window, string name)
    {
        var key = string.Concat(name.Where(c => !char.IsWhiteSpace(c)));
        var buttons = window.FindAll(TreeScope.Descendants, new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink)));
        return One(buttons.Cast<AutomationElement>().Where(item => item.Current.IsEnabled &&
            !item.Current.IsOffscreen && string.Concat(item.Current.Name.Where(c => !char.IsWhiteSpace(c))) == key));
    }

    private static AutomationElement? Unique(AutomationElement window, ControlType type,
        Func<AutomationElement, bool> matches) =>
        One(window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type))
            .Cast<AutomationElement>().Where(item => item.Current.IsEnabled && !item.Current.IsOffscreen && matches(item)));

    private static AutomationElement? One(IEnumerable<AutomationElement> elements)
    {
        var candidates = elements.Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static bool Invoke(AutomationElement? item)
    {
        if (item is null || !item.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) ||
            pattern is not InvokePattern invoke) return false;
        invoke.Invoke();
        return true;
    }

    private static bool IsProcess(AutomationElement window, params string[] names)
    {
        using var process = Process.GetProcessById(window.Current.ProcessId);
        return names.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase);
    }

    private static AutomationElement? Foreground()
    {
        var handle = GetForegroundWindow();
        return handle == IntPtr.Zero ? null : AutomationElement.FromHandle(handle);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extraInfo);
}
