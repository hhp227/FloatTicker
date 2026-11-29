using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace StockFloat.Data.Logging;

/// <summary>Masks API keys/tokens in any text before it is written to logs (constitution V, FR-034).</summary>
public static partial class SecretRedactor
{
    public const string Mask = "***";

    private static readonly ConcurrentDictionary<string, byte> KnownSecrets = new(StringComparer.Ordinal);

    [GeneratedRegex(@"(?i)((?:api[_-]?key|token|apikey)\s*[=:]\s*)[^&\s""',;]+")]
    private static partial Regex KeyValuePattern();

    [GeneratedRegex(@"(?i)(X-[A-Za-z]+-Token\s*[:=]\s*)\S+")]
    private static partial Regex HeaderPattern();

    /// <summary>Registers a concrete secret so that it is masked wherever it appears.</summary>
    public static void RegisterSecret(string? secret)
    {
        if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 4)
        {
            KnownSecrets.TryAdd(secret, 0);
        }
    }

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        foreach (var secret in KnownSecrets.Keys)
        {
            text = text.Replace(secret, Mask, StringComparison.Ordinal);
        }

        text = KeyValuePattern().Replace(text, "$1" + Mask);
        return HeaderPattern().Replace(text, "$1" + Mask);
    }
}
