using StockFloat.Data.Providers.Mock;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests.Contracts;

public class MockMarketDataProviderContractTests : MarketDataProviderContractTests
{
    internal static MockProviderOptions FastOptions(MockScenario? scenario = null) => new()
    {
        TickInterval = TimeSpan.FromMilliseconds(50),
        ConnectDelay = TimeSpan.FromMilliseconds(10),
        Scenario = scenario ?? MockScenario.None,
    };

    protected override IMarketDataProvider CreateProvider() => new MockMarketDataProvider(FastOptions());

    protected override (IMarketDataProvider Provider, Instrument Index)? CreateWithUnsupportedIndex() =>
        (new MockMarketDataProvider(FastOptions(MockScenario.Parse("unsupported:SOX"))),
         new Instrument("SOX", InstrumentKind.Index));

    protected override bool TrySimulateDisconnect(IMarketDataProvider provider)
    {
        _ = ((MockMarketDataProvider)provider).SimulateOutageAsync(TimeSpan.FromSeconds(1.5), CancellationToken.None);
        return true;
    }

    protected override bool TrySimulateRateLimit(IMarketDataProvider provider, TimeSpan duration)
    {
        ((MockMarketDataProvider)provider).SimulateRateLimit(duration);
        return true;
    }

    protected override bool TrySimulateAuthFailure(IMarketDataProvider provider)
    {
        ((MockMarketDataProvider)provider).SimulateAuthFailure();
        return true;
    }
}
