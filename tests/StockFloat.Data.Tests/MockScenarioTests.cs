using StockFloat.Data.Providers.Mock;
using StockFloat.Data.Tests.Contracts;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;

namespace StockFloat.Data.Tests;

public class MockScenarioTests
{
    [Theory]
    [InlineData("disconnect", MockScenarioKind.Disconnect, null)]
    [InlineData("STALL", MockScenarioKind.Stall, null)]
    [InlineData("ratelimit", MockScenarioKind.RateLimit, null)]
    [InlineData("auth", MockScenarioKind.Auth, null)]
    [InlineData("unsupported:sox", MockScenarioKind.Unsupported, "SOX")]
    [InlineData("unsupported:", MockScenarioKind.None, null)]
    [InlineData("nonsense", MockScenarioKind.None, null)]
    [InlineData(null, MockScenarioKind.None, null)]
    public void Parse(string? value, MockScenarioKind kind, string? symbol)
    {
        var s = MockScenario.Parse(value);

        Assert.Equal(kind, s.Kind);
        Assert.Equal(symbol, s.Symbol);
    }

    [Fact]
    public async Task AuthScenario_ReportsAuthFailedOnStart()
    {
        await using var p = new MockMarketDataProvider(MockMarketDataProviderContractTests.FastOptions(MockScenario.Parse("auth")));
        await p.StartAsync(CancellationToken.None);

        await foreach (var e in p.Events.ReadAllAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token))
        {
            if (e is ConnectionChanged c)
            {
                Assert.Equal(ConnectionState.AuthFailed, c.State);
                return;
            }
        }
    }

    [Fact]
    public async Task StallScenario_StopsEmittingPrices()
    {
        var options = MockMarketDataProviderContractTests.FastOptions(MockScenario.Parse("stall")) with { StallAfterTicks = 2 };
        await using var p = new MockMarketDataProvider(options);
        await p.StartAsync(CancellationToken.None);
        await p.SetSubscriptionsAsync([new Instrument("NVDA", InstrumentKind.Stock)], CancellationToken.None);

        await Task.Delay(600);
        var count = 0;
        while (p.Events.TryRead(out var e))
        {
            count += e is QuoteUpdated ? 1 : 0;
        }

        await Task.Delay(400);
        var later = 0;
        while (p.Events.TryRead(out var e))
        {
            later += e is QuoteUpdated ? 1 : 0;
        }

        Assert.InRange(count, 1, 4);
        Assert.Equal(0, later);
    }
}

public class MockHistoryTests
{
    [Fact]
    public async Task DemoHistory_EndsAtCurrentPrice_StartsNearPreviousClose()
    {
        await using var p = new MockMarketDataProvider(MockMarketDataProviderContractTests.FastOptions());
        var nvda = new Instrument("NVDA", InstrumentKind.Stock);
        var snapshot = await p.GetSnapshotAsync(nvda, CancellationToken.None);

        var history = await p.GetIntradayAsync(nvda, CancellationToken.None);

        Assert.Equal(181, history.Count);
        Assert.Equal(snapshot.Value!.Price, history[^1].Price);
        Assert.Equal(snapshot.Value.PreviousClose, history[0].Price);
        Assert.All(history, pt => Assert.True(pt.Price > 0m));
        Assert.True(history.Zip(history.Skip(1)).All(x => x.First.Time < x.Second.Time));
    }
}
