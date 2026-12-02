using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using StockFloat.Data.Persistence;

namespace StockFloat.Data.Providers.Kis;

public sealed record KisAccessToken(string Value, DateTimeOffset ExpiresAt);

/// <summary>
/// KIS access tokens live ~24 h and every issuance sends the account holder a KakaoTalk notice (and issuance is
/// limited to about once per minute), so a token must survive app restarts instead of being requested on each start.
/// </summary>
public interface IKisTokenCache
{
    KisAccessToken? Load(string appKey);

    void Save(string appKey, KisAccessToken token);

    void Clear(string appKey);
}

/// <summary>Process-lifetime cache (tests, non-Windows).</summary>
public sealed class InMemoryKisTokenCache : IKisTokenCache
{
    private readonly Dictionary<string, KisAccessToken> _tokens = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public KisAccessToken? Load(string appKey)
    {
        lock (_gate)
        {
            return _tokens.GetValueOrDefault(appKey);
        }
    }

    public void Save(string appKey, KisAccessToken token)
    {
        lock (_gate)
        {
            _tokens[appKey] = token;
        }
    }

    public void Clear(string appKey)
    {
        lock (_gate)
        {
            _tokens.Remove(appKey);
        }
    }
}

/// <summary>
/// Token encrypted with DPAPI (CurrentUser) in <c>%LOCALAPPDATA%\StockFloat\kis-token.bin</c>. Only a hash of the app
/// key is stored, so a changed key never reuses another key's token.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiKisTokenCache : IKisTokenCache
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("StockFloat.KisToken.v1");
    private readonly string _path;
    private readonly Lock _gate = new();

    public DpapiKisTokenCache(string? directory = null)
    {
        _path = Path.Combine(directory ?? JsonSettingsStore.DefaultDirectory, "kis-token.bin");
    }

    public KisAccessToken? Load(string appKey)
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return null;
                }

                var plain = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
                var entry = JsonSerializer.Deserialize(plain, KisTokenJsonContext.Default.TokenEntry);
                return entry is not null && entry.KeyHash == Hash(appKey) && entry.Token.Length > 0
                    ? new KisAccessToken(entry.Token, entry.ExpiresAt)
                    : null;
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public void Save(string appKey, KisAccessToken token)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var plain = JsonSerializer.SerializeToUtf8Bytes(new TokenEntry(Hash(appKey), token.Value, token.ExpiresAt),
                    KisTokenJsonContext.Default.TokenEntry);
                var protectedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
                CryptographicOperations.ZeroMemory(plain);
                var temp = _path + ".tmp";
                File.WriteAllBytes(temp, protectedBytes);
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
            {
                // Not fatal: the token simply is not reused after a restart.
            }
        }
    }

    public void Clear(string appKey)
    {
        lock (_gate)
        {
            try
            {
                File.Delete(_path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static string Hash(string appKey) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(appKey)));

    internal sealed record TokenEntry(string KeyHash, string Token, DateTimeOffset ExpiresAt);
}

[JsonSerializable(typeof(DpapiKisTokenCache.TokenEntry))]
internal sealed partial class KisTokenJsonContext : JsonSerializerContext;
