using System.Security.Cryptography;
using System.Text.Json;

namespace WorkSystemLauncher;

internal record Account(string Id, string Password, string? CertificatePassword = null);

internal interface IAccountSource
{
    Account? Get(string service);
}

internal sealed class Accounts(string? settingsDirectory = null) : IAccountSource
{
    internal static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkSystemLauncher");
    private readonly string filePath = GetFilePath(settingsDirectory);
    private sealed record State(byte[]? Salt, byte[]? Hash, Dictionary<string, Account> Values);
    private State state = Read(GetFilePath(settingsDirectory));
    internal bool HasPassword => state.Hash is not null;
    public Account? Get(string service) => state.Values.GetValueOrDefault(service);

    internal bool Verify(string password) =>
        state.Hash is not null && state.Salt is not null
        && CryptographicOperations.FixedTimeEquals(state.Hash, Hash(password, state.Salt));

    internal void SetPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(24);
        Write(state with { Salt = salt, Hash = Hash(password, salt) });
    }

    internal void Save(string service, Account account)
    {
        var values = new Dictionary<string, Account>(state.Values) { [service] = account };
        Write(state with { Values = values });
    }

    private static byte[] Hash(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32);

    private static string GetFilePath(string? directory) => Path.Combine(directory ?? DirectoryPath, "accounts.dat");

    private static State Read(string path)
    {
        if (!File.Exists(path)) return new(null, null, new());
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<State>(plain) ?? throw new InvalidDataException("계정 설정 파일을 읽을 수 없습니다."); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private void Write(State next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var temporary = filePath + ".tmp";
        var plain = JsonSerializer.SerializeToUtf8Bytes(next);
        try
        {
            File.WriteAllBytes(temporary, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
            File.Move(temporary, filePath, overwrite: true);
            state = next;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
