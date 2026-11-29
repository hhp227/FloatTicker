using StockFloat.Domain.Interfaces;

namespace StockFloat.Data.Persistence;

/// <summary>
/// Read-only secret store backed by environment variables (<c>STOCKFLOAT_&lt;PROVIDER&gt;_API_KEY</c>).
/// Used for development and as the fallback layer of <see cref="DpapiSecretStore"/>.
/// </summary>
public sealed class EnvironmentSecretStore : ISecretStore
{
    public static string VariableName(string providerId) => $"STOCKFLOAT_{providerId.ToUpperInvariant()}_API_KEY";

    public string? GetApiKey(string providerId)
    {
        var value = Environment.GetEnvironmentVariable(VariableName(providerId));
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public void SetApiKey(string providerId, string apiKey) =>
        throw new NotSupportedException("Environment variables are read-only for the app.");

    public void DeleteApiKey(string providerId)
    {
    }
}
