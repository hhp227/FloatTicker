using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StockFloat.Domain.Interfaces;

namespace StockFloat.Data.Persistence;

/// <summary>
/// API keys encrypted with Windows DPAPI (CurrentUser scope) in <c>%LOCALAPPDATA%\StockFloat\secrets.bin</c>
/// (research R8). Environment variables (<see cref="EnvironmentSecretStore"/>) take precedence for development.
/// Keys never go into settings.json or logs.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiSecretStore : ISecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("StockFloat.Secrets.v1");
    private readonly string _path;
    private readonly EnvironmentSecretStore _environment = new();
    private readonly Lock _gate = new();

    public DpapiSecretStore(string? directory = null)
    {
        _path = Path.Combine(directory ?? JsonSettingsStore.DefaultDirectory, "secrets.bin");
    }

    public string? GetApiKey(string providerId)
    {
        var env = _environment.GetApiKey(providerId);
        if (env is not null)
        {
            return env;
        }

        lock (_gate)
        {
            return Load().TryGetValue(providerId, out var key) ? key : null;
        }
    }

    public void SetApiKey(string providerId, string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        lock (_gate)
        {
            var all = Load();
            all[providerId] = apiKey.Trim();
            Store(all);
        }
    }

    public void DeleteApiKey(string providerId)
    {
        lock (_gate)
        {
            var all = Load();
            if (all.Remove(providerId))
            {
                Store(all);
            }
        }
    }

    private Dictionary<string, string> Load()
    {
        if (!File.Exists(_path))
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
            var map = JsonSerializer.Deserialize(plain, SecretsJsonContext.Default.DictionaryStringString);
            return map is null ? new(StringComparer.OrdinalIgnoreCase) : new(map, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
        {
            return new(StringComparer.OrdinalIgnoreCase); // unreadable (other user/machine): treat as no key
        }
    }

    private void Store(Dictionary<string, string> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var plain = JsonSerializer.SerializeToUtf8Bytes(all, SecretsJsonContext.Default.DictionaryStringString);
        var protectedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
        CryptographicOperations.ZeroMemory(plain);
        var temp = _path + ".tmp";
        File.WriteAllBytes(temp, protectedBytes);
        File.Move(temp, _path, overwrite: true);
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class SecretsJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
