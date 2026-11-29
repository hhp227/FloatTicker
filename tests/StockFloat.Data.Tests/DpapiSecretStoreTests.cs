using StockFloat.Data.Persistence;

namespace StockFloat.Data.Tests;

public sealed class DpapiSecretStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "stockfloat-secrets-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void RoundTrip_EncryptedOnDisk_AndDelete()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // DPAPI is Windows-only
        }

        var store = new DpapiSecretStore(_dir);
        store.SetApiKey("testprovider", "sk_live_abcdef123456");

        Assert.Equal("sk_live_abcdef123456", new DpapiSecretStore(_dir).GetApiKey("TESTPROVIDER"));
        var raw = File.ReadAllBytes(Path.Combine(_dir, "secrets.bin"));
        Assert.DoesNotContain("sk_live_abcdef123456", System.Text.Encoding.UTF8.GetString(raw), StringComparison.Ordinal);

        store.DeleteApiKey("testprovider");
        Assert.Null(store.GetApiKey("testprovider"));
    }

    [Fact]
    public void EnvironmentVariable_TakesPrecedence()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var variable = EnvironmentSecretStore.VariableName("envtest");
        Environment.SetEnvironmentVariable(variable, "from-env-key");
        try
        {
            var store = new DpapiSecretStore(_dir);
            store.SetApiKey("envtest", "from-file-key");

            Assert.Equal("from-env-key", store.GetApiKey("envtest"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void CorruptFile_IsTreatedAsNoKey()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "secrets.bin"), "garbage");

        Assert.Null(new DpapiSecretStore(_dir).GetApiKey("finnhub"));
    }
}
