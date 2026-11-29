using StockFloat.Domain.Interfaces;

namespace StockFloat.Data.Providers;

/// <param name="Factory">Creates the provider; receives the stored API key (null when not required/absent).</param>
public sealed record ProviderRegistration(
    string Id,
    string DisplayName,
    bool RequiresApiKey,
    Func<string?, IMarketDataProvider> Factory);

/// <summary>
/// Single swap point for market data vendors (tasks T018). Adding a vendor = one <see cref="Register"/> call.
/// Falls back to the mock provider when the requested id is unknown or its API key is missing.
/// </summary>
public sealed class ProviderRegistry
{
    public const string MockId = "mock";

    private readonly ISecretStore _secrets;
    private readonly Dictionary<string, ProviderRegistration> _registrations = new(StringComparer.OrdinalIgnoreCase);

    public ProviderRegistry(ISecretStore secrets)
    {
        _secrets = secrets;
    }

    public IReadOnlyList<ProviderRegistration> Registrations => [.. _registrations.Values];

    public ProviderRegistry Register(ProviderRegistration registration)
    {
        _registrations[registration.Id] = registration;
        return this;
    }

    public bool HasApiKey(string providerId) => !string.IsNullOrWhiteSpace(_secrets.GetApiKey(providerId));

    /// <summary>Returns the id that <see cref="Create"/> would actually use for <paramref name="requestedId"/>.</summary>
    public string ResolveId(string? requestedId)
    {
        if (requestedId is not null
            && _registrations.TryGetValue(requestedId, out var reg)
            && (!reg.RequiresApiKey || HasApiKey(reg.Id)))
        {
            return reg.Id;
        }

        return MockId;
    }

    public (IMarketDataProvider Provider, string ResolvedId) Create(string? requestedId)
    {
        var id = ResolveId(requestedId);
        if (!_registrations.TryGetValue(id, out var reg))
        {
            throw new InvalidOperationException($"Provider '{id}' is not registered. Register the mock provider first.");
        }

        var key = reg.RequiresApiKey ? _secrets.GetApiKey(reg.Id) : null;
        return (reg.Factory(key), reg.Id);
    }
}
