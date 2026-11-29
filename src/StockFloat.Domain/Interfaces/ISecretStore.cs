namespace StockFloat.Domain.Interfaces;

/// <summary>Protected storage for provider API keys (constitution V). Keys are never written to settings or logs.</summary>
public interface ISecretStore
{
    string? GetApiKey(string providerId);

    void SetApiKey(string providerId, string apiKey);

    void DeleteApiKey(string providerId);
}
