using System.Net.NetworkInformation;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using StockFloat.Data.Services;

namespace StockFloat.App.Services;

/// <summary>Network-available and power-resume signals skip the reconnect backoff (research R6, spec edge case).</summary>
public sealed class ConnectivityMonitor : IDisposable
{
    private readonly MarketDataService _market;
    private readonly ILogger<ConnectivityMonitor> _logger;

    public ConnectivityMonitor(MarketDataService market, ILogger<ConnectivityMonitor> logger)
    {
        _market = market;
        _logger = logger;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public void Dispose()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        _logger.LogInformation("Network availability changed: {Available}", e.IsAvailable);
        if (e.IsAvailable)
        {
            _market.RequestReconnectNow();
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _logger.LogInformation("System resumed; reconnecting");
            _market.RequestReconnectNow();
        }
    }
}
