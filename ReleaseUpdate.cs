using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace WorkSystemLauncher;

internal sealed record ReleaseUpdate(Version Version, Uri DownloadUrl, long Size, byte[] Digest);

internal sealed class UpdateRateLimitedException(Version? latest) : Exception
{
    internal Version? Latest { get; } = latest;
}

internal static class ReleaseUpdates
{
    private const string Repository = "younsoop/WorkSystemLauncher";
    private const string InstallerName = "WorkSystemLauncher_Setup.exe";
    private const long MaxInstallerSize = 250 * 1024 * 1024;
    private static readonly Uri LatestRelease = new($"https://api.github.com/repos/{Repository}/releases/latest");
    internal static readonly Uri LatestReleasePage = new($"https://github.com/{Repository}/releases/latest");
    private static readonly HttpClient Http = CreateClient();
    private static DateTimeOffset retryApiAfter;
    internal static Version CurrentVersion => typeof(ReleaseUpdates).Assembly.GetName().Version!;
    internal static bool IsInstalled => string.Equals(Path.GetFullPath(Application.ExecutablePath),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "WorkSystemLauncher", "WorkSystemLauncher.exe"), StringComparison.OrdinalIgnoreCase);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WorkSystemLauncher/" + CurrentVersion.ToString(3));
        return client;
    }

    internal static async Task<ReleaseUpdate?> CheckAsync(CancellationToken token)
    {
        if (DateTimeOffset.UtcNow < retryApiAfter)
            return await CheckWebFallbackAsync(token);

        using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Http.SendAsync(request, token);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            var now = DateTimeOffset.UtcNow;
            var retry = response.Headers.RetryAfter;
            retryApiAfter = retry?.Date ?? now.Add(retry?.Delta ?? TimeSpan.FromMinutes(1));
            if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) &&
                remaining.Contains("0") &&
                response.Headers.TryGetValues("X-RateLimit-Reset", out var resets) &&
                long.TryParse(resets.FirstOrDefault(), out var seconds) &&
                seconds >= now.ToUnixTimeSeconds() && seconds <= now.AddDays(1).ToUnixTimeSeconds())
                retryApiAfter = new[] { retryApiAfter, DateTimeOffset.FromUnixTimeSeconds(seconds) }.Max();
            return await CheckWebFallbackAsync(token);
        }
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token),
            new JsonDocumentOptions { MaxDepth = 24 });
        return ReadRelease(json.RootElement, CurrentVersion);
    }

    private static async Task<ReleaseUpdate?> CheckWebFallbackAsync(CancellationToken token)
    {
        Version? latest = null;
        try
        {
            using var response = await Http.GetAsync(LatestReleasePage, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                response.Headers.Location is Uri redirect &&
                Uri.TryCreate(LatestReleasePage, redirect, out var destination))
                latest = ReadReleasePageVersion(destination);
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        if (latest is not null && latest <= CurrentVersion) return null;
        throw new UpdateRateLimitedException(latest);
    }

    internal static Version? ReadReleasePageVersion(Uri uri)
    {
        var prefix = $"/{Repository}/releases/tag/v";
        if (uri.Scheme != Uri.UriSchemeHttps || uri.Host != "github.com" || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || !uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var candidate = uri.AbsolutePath[prefix.Length..];
        return Version.TryParse(candidate, out var parsed) && parsed.Build >= 0 && parsed.Revision < 0 &&
            candidate == parsed.ToString(3)
            ? new Version(parsed.Major, parsed.Minor, parsed.Build, 0) : null;
    }

    internal static ReleaseUpdate? ReadRelease(JsonElement release, Version current)
    {
        var tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            tag is null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var parsed) ||
            parsed.Build < 0 || parsed.Revision >= 0 || tag != $"v{parsed.ToString(3)}")
            return null;
        var version = new Version(parsed.Major, parsed.Minor, parsed.Build, 0);
        if (version <= current) return null;

        var candidates = release.GetProperty("assets").EnumerateArray()
            .Where(asset => asset.GetProperty("name").GetString() == InstallerName).ToArray();
        if (candidates.Length != 1) throw new InvalidDataException("릴리스에 설치 파일이 하나 있어야 합니다.");
        var candidate = candidates[0];
        var expected = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{InstallerName}");
        var size = candidate.GetProperty("size").GetInt64();
        var digest = candidate.GetProperty("digest").GetString();
        if (candidate.GetProperty("state").GetString() != "uploaded" ||
            candidate.GetProperty("browser_download_url").GetString() != expected.AbsoluteUri ||
            size <= 0 || size > MaxInstallerSize || digest is null || digest.Length != 71 ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal))
            throw new InvalidDataException("릴리스의 설치 파일 정보를 검증할 수 없습니다.");
        return new(version, expected, size, Convert.FromHexString(digest[7..]));
    }

    internal static async Task<string> DownloadAsync(ReleaseUpdate update, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(8));
        var ct = timeout.Token;
        var folder = Path.Combine(Accounts.DirectoryPath, "Updates");
        Directory.CreateDirectory(folder);
        var destination = Path.Combine(folder, $"setup-{update.Version.ToString(3)}-{Guid.NewGuid():N}.exe");
        var partial = destination + ".part";
        try
        {
            using var response = await GetDownloadAsync(update.DownloadUrl, ct);
            if (response.Content.Headers.ContentLength is long length && length != update.Size)
                throw new InvalidDataException("설치 파일 크기가 GitHub 정보와 다릅니다.");
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            await using (var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long received = 0;
                int count;
                while ((count = await source.ReadAsync(buffer, ct)) != 0)
                {
                    received += count;
                    if (received > update.Size) throw new InvalidDataException("설치 파일 크기가 예상보다 큽니다.");
                    hash.AppendData(buffer, 0, count);
                    await target.WriteAsync(buffer.AsMemory(0, count), ct);
                }
                if (received != update.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), update.Digest))
                    throw new InvalidDataException("설치 파일의 SHA-256 검증에 실패했습니다.");
            }
            File.Move(partial, destination);
            return destination;
        }
        finally
        {
            if (File.Exists(partial)) File.Delete(partial);
        }
    }

    private static async Task<HttpResponseMessage> GetDownloadAsync(Uri address, CancellationToken token)
    {
        for (var redirects = 0; redirects < 4; redirects++)
        {
            var response = await Http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                var location = response.Headers.Location;
                if (response.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect
                    or HttpStatusCode.SeeOther or HttpStatusCode.MovedPermanently or HttpStatusCode.PermanentRedirect) ||
                    location is null || !location.IsAbsoluteUri || location.Scheme != Uri.UriSchemeHttps ||
                    !location.IsDefaultPort || location.UserInfo.Length != 0 ||
                    location.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new HttpRequestException("GitHub에서 설치 파일을 다운로드할 수 없습니다.");
                address = location;
            }
        }
        throw new HttpRequestException("GitHub 다운로드 주소가 너무 많이 변경되었습니다.");
    }

    internal static void CleanCache()
    {
        var folder = Path.Combine(Accounts.DirectoryPath, "Updates");
        if (!Directory.Exists(folder)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "setup-*"))
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1))
                    File.Delete(file);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
