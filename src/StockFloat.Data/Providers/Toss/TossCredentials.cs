namespace StockFloat.Data.Providers.Toss;

/// <summary>
/// Toss Securities issues a client id (<c>tsck_…</c>) and a client secret (<c>tssk_…</c>). The app stores one secret
/// string per provider, so both are kept together as <c>CLIENTID:CLIENTSECRET</c> (neither contains a colon).
/// </summary>
public sealed record TossCredentials(string ClientId, string ClientSecret)
{
    public const char Separator = ':';

    public static bool TryParse(string? stored, out TossCredentials credentials)
    {
        credentials = new TossCredentials(string.Empty, string.Empty);
        var text = (stored ?? string.Empty).Trim();
        var split = text.IndexOf(Separator, StringComparison.Ordinal);
        if (split <= 0 || split == text.Length - 1)
        {
            return false;
        }

        var id = text[..split].Trim();
        var secret = text[(split + 1)..].Trim();
        if (id.Length == 0 || secret.Length == 0)
        {
            return false;
        }

        credentials = new TossCredentials(id, secret);
        return true;
    }

    /// <summary>Never print the secret, even in debugger displays or exception messages.</summary>
    public override string ToString() => "TossCredentials { ClientId = ***, ClientSecret = *** }";
}
