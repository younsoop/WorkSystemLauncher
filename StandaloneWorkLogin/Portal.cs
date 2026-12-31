using System.Diagnostics;
using WorkSystemLauncher;

namespace WorkLogin;

public enum LaunchStatus { Started, RequiresSaeol, PageOnly, HappyCompleted, HappyIncomplete }
public record LaunchResult(LaunchStatus Status, int? Code = null);

public static class Portal
{
    public static IReadOnlyDictionary<string,string> Systems { get; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string,string>(
            Service.All.ToDictionary(s => s.Key, s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Append(new("saeol","새올")).Append(new("document","전자문서"))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase));

    public static string Resolve(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Systems.FirstOrDefault(p => p.Key.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)
            || p.Value.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)).Key
            ?? throw new ArgumentException("지원하지 않는 업무 시스템입니다.", nameof(name));
    }

    public static Task<LaunchResult> OpenAsync(string name, CancellationToken cancellation = default)
        => OpenCoreAsync(Resolve(name), null, cancellation);

    internal static async Task<LaunchResult> OpenCoreAsync(string key, Accounts? accounts, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        switch (key)
        {
            case "saeol":
                await Task.Run(() => WorkDocumentAutomation.LoginToSaeolAsync(
                    (accounts ?? new Accounts()).CertificatePasswordForSettings,
                    () => OpenEdge(WorkDocumentAutomation.SaeolLogin)), cancellation);
                break;
            case "document":
                if (!await Task.Run(OnmailCertificateInput.TryOpenElectronicDocumentsFromSaeol, cancellation))
                    return new(LaunchStatus.RequiresSaeol);
                break;
            default:
                var service = Service.All.Single(s => s.Key == key);
                var target = new Uri(service.Address);
                if (key == "mail")
                {
                    OpenEdge(OnmailCertificateInput.PublicMailbox);
                    OnmailCertificateInput.Start(target, null, () => OpenEdge(target));
                }
                else if (service.SaeolLink is { } link)
                {
                    bool found = await Task.Run(() => OnmailCertificateInput.TryOpenFromSaeol(link), cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    if (!found) OpenEdge(target);
                    if (service.CertificateButton != null)
                        OnmailCertificateInput.Start(target, service.SupportsSavedLogin ? (accounts ?? new Accounts()).Get(key) : null);
                }
                else
                {
                    var address = EdgeLogin.CreateLaunchAddress(service, target);
                    OpenEdge(address);
                    if (address == target) return new(LaunchStatus.PageOnly);
                }
                break;
        }
        return new(LaunchStatus.Started);
    }

    public static async Task WaitForCertificateWindowAsync(CancellationToken cancellation = default)
    {
        while (OnmailCertificateInput.IsActive)
            await Task.Delay(150, cancellation).ConfigureAwait(false);
    }

    internal static void OpenEdge(Uri address)
    {
        using var process = Process.Start(new ProcessStartInfo("microsoft-edge:" + address.AbsoluteUri)
            { UseShellExecute = true });
    }
}

