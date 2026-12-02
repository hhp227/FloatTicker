namespace StockFloat.Data.Providers.Kis;

/// <summary>
/// KIS needs an app key and an app secret. The app stores one secret string per provider, so both are kept together
/// as <c>APPKEY:APPSECRET</c> (neither value contains a colon).
/// </summary>
public sealed record KisCredentials(string AppKey, string AppSecret)
{
    public const char Separator = ':';

    public static bool TryParse(string? stored, out KisCredentials credentials)
    {
        credentials = new KisCredentials(string.Empty, string.Empty);
        var text = (stored ?? string.Empty).Trim();
        var split = text.IndexOf(Separator, StringComparison.Ordinal);
        if (split <= 0 || split == text.Length - 1)
        {
            return false;
        }

        var key = text[..split].Trim();
        var secret = text[(split + 1)..].Trim();
        if (key.Length == 0 || secret.Length == 0)
        {
            return false;
        }

        credentials = new KisCredentials(key, secret);
        return true;
    }

    /// <summary>Never print the secret, even in debugger displays or exception messages.</summary>
    public override string ToString() => "KisCredentials { AppKey = ***, AppSecret = *** }";
}
