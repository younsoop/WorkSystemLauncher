using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace WorkSystemLauncher;

internal static class EdgeLogin
{
    private const string HostName = "com.worksystemlauncher.edge";
    private const string RegistryPath = @"Software\Microsoft\Edge\NativeMessagingHosts\" + HostName;
    private static readonly string Folder = Path.Combine(Accounts.DirectoryPath, "EdgeExtension");
    private static readonly string Manifest = Path.Combine(Accounts.DirectoryPath, "edge-host.json");
    private static readonly string Requests = Path.Combine(Accounts.DirectoryPath, "EdgeRequests");
    private static readonly string[] ExtensionFiles = ["manifest.json", "worker.js", "login.js", "content.js"];
    private sealed record LaunchRequest(string Service, DateTimeOffset Expires);

    private static Stream Resource(string name) =>
        typeof(EdgeLogin).Assembly.GetManifestResourceStream("WorkSystemLauncher.Edge." + name)
        ?? throw new InvalidDataException("Edge 확장 파일을 찾을 수 없습니다.");

    private static string ExtensionOrigin()
    {
        using var resource = Resource("manifest.json");
        using var manifest = JsonDocument.Parse(resource);
        var key = Convert.FromBase64String(manifest.RootElement.GetProperty("key").GetString()!);
        var digest = SHA256.HashData(key);
        return "chrome-extension://" + new string(Convert.ToHexString(digest[..16])
            .Select(character => (char)('a' + Convert.ToInt32(character.ToString(), 16))).ToArray()) + "/";
    }

    internal static string PrepareExtension()
    {
        Directory.CreateDirectory(Folder);
        foreach (var name in ExtensionFiles)
        {
            using var source = Resource(name);
            using var target = File.Create(Path.Combine(Folder, name));
            source.CopyTo(target);
        }
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            name = HostName, description = "WorkSystemLauncher Edge login",
            path = Application.ExecutablePath, type = "stdio", allowed_origins = new[] { ExtensionOrigin() }
        });
        File.WriteAllBytes(Manifest, manifest);
        using var registry = Registry.CurrentUser.CreateSubKey(RegistryPath);
        registry.SetValue("", Manifest, RegistryValueKind.String);
        return Folder;
    }

    internal static Uri CreateLaunchAddress(Service service, Uri target)
    {
        using var registry = Registry.CurrentUser.OpenSubKey(RegistryPath);
        if (!string.Equals(registry?.GetValue("") as string, Manifest, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Manifest)) return target;
        Directory.CreateDirectory(Requests);
        var now = DateTimeOffset.UtcNow;
        foreach (var file in Directory.EnumerateFiles(Requests))
        {
            if (File.GetLastWriteTimeUtc(file) < now.UtcDateTime.AddMinutes(-5))
            {
                try { File.Delete(file); }
                catch (IOException) { }
            }
        }
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        using (var request = new FileStream(Path.Combine(Requests, nonce), FileMode.CreateNew, FileAccess.Write))
            JsonSerializer.Serialize(request, new LaunchRequest(service.Key, now.AddMinutes(2)));
        return new UriBuilder(target) { Fragment = "wsl=" + nonce }.Uri;
    }

    internal static void RunHost(string origin)
    {
        if (!string.Equals(origin.TrimEnd('/'), ExtensionOrigin().TrimEnd('/'), StringComparison.Ordinal)) return;
        object? reply = null;
        try
        {
            using var input = Console.OpenStandardInput();
            var header = new byte[4];
            input.ReadExactly(header);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length is > 0 and <= 4096)
            {
                var message = new byte[length];
                input.ReadExactly(message);
                using var json = JsonDocument.Parse(message);
                var url = json.RootElement.GetProperty("url").GetString();
                var nonce = json.RootElement.GetProperty("nonce").GetString();
                reply = Redeem(url, nonce);
            }
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException
            or KeyNotFoundException or UnauthorizedAccessException or CryptographicException) { }
        using var output = Console.OpenStandardOutput();
        var data = JsonSerializer.SerializeToUtf8Bytes(reply);
        var count = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(count, data.Length);
        output.Write(count);
        output.Write(data);
        output.Flush();
    }

    private static object? Redeem(string? url, string? nonce)
    {
        if (nonce is null || nonce.Length != 48 ||
            nonce.Any(character => !char.IsAsciiHexDigitLower(character)) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var page) || page.Fragment != "#wsl=" + nonce)
            return null;
        var service = Service.All.SingleOrDefault(item => page.GetLeftPart(UriPartial.Path) ==
            new Uri(item.Address).GetLeftPart(UriPartial.Path) && page.Query.Length == 0 && page.UserInfo.Length == 0);
        if (service is null) return null;
        var pending = Path.Combine(Requests, nonce);
        var claimed = pending + ".claimed";
        try { File.Move(pending, claimed); }
        catch (IOException) { return null; }
        try
        {
            var request = JsonSerializer.Deserialize<LaunchRequest>(File.ReadAllBytes(claimed));
            if (request?.Service != service.Key || request.Expires < DateTimeOffset.UtcNow) return null;
            var account = new Accounts().Get(service.Key);
            var address = new Uri(service.Address);
            return new
            {
                origin = address.GetLeftPart(UriPartial.Authority), path = address.AbsolutePath,
                id = account?.Id ?? "", password = service.CertificateButton is null ? account?.Password ?? "" : "",
                certificatePassword = account?.CertificatePassword ?? (service.Key == "mail" ? account?.Password : null) ?? "",
                certificateButton = service.CertificateButton,
                certificateButtonId = service.Key == "onmail" ? "btnGpki" : null,
                certificateAccountField = service.Key == "onmail" ? "gpkiInputId" : null,
                knownLoginButton = service.Key == "overtime" ? "loginbtn" : null
            };
        }
        finally { File.Delete(claimed); }
    }
}
