using StockFloat.Data.Logging;

namespace StockFloat.Data.Tests;

public class SecretRedactionTests
{
    [Theory]
    [InlineData("connecting to wss://ws.finnhub.io?token=abc123XYZ now", "wss://ws.finnhub.io?token=***")]
    [InlineData("GET /quote?symbol=NVDA&token=abc123&x=1", "token=***&x=1")]
    [InlineData("X-Finnhub-Token: abc123XYZ", "X-Finnhub-Token: ***")]
    [InlineData("apiKey=abc123", "apiKey=***")]
    public void MasksTokenPatterns(string input, string expectedFragment)
    {
        var output = SecretRedactor.Redact(input);

        Assert.Contains(expectedFragment, output, StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", output, StringComparison.Ordinal);
    }

    [Fact]
    public void MasksRegisteredSecretAnywhere()
    {
        SecretRedactor.RegisterSecret("d1ef9a8c7b6");

        Assert.Equal("value *** in a free-form message", SecretRedactor.Redact("value d1ef9a8c7b6 in a free-form message"));
    }

    [Fact]
    public void LeavesOrdinaryTextAlone()
    {
        const string text = "NVDA 180.20 +1.52% updated 10:42:05 ET";

        Assert.Equal(text, SecretRedactor.Redact(text));
    }
}
