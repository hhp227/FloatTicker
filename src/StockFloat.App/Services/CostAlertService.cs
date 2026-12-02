using System.Globalization;
using Microsoft.Extensions.Logging;
using StockFloat.App.Localization;
using StockFloat.App.ViewModels;
using StockFloat.Data.Services;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.App.Services;

/// <summary>
/// Watches quotes and shows a Windows notification when a watchlist price comes within the configured band of the user's
/// average cost (Settings → Alerts). Works while the window is hidden in the tray.
/// </summary>
public sealed class CostAlertService : IDisposable
{
    private readonly MarketDataService _market;
    private readonly SettingsService _settings;
    private readonly IWindowService _windows;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<CostAlertService> _logger;
    private readonly CostAlertTracker _tracker = new();
    private bool _wasEnabled;

    public CostAlertService(
        MarketDataService market, SettingsService settings, IWindowService windows, IUiDispatcher ui, ILogger<CostAlertService> logger)
    {
        _market = market;
        _settings = settings;
        _windows = windows;
        _ui = ui;
        _logger = logger;
        _wasEnabled = settings.Current.CostAlertEnabled;
        _market.QuotesChanged += OnQuotesChanged;
        _settings.Changed += OnSettingsChanged;
    }

    public void Dispose()
    {
        _market.QuotesChanged -= OnQuotesChanged;
        _settings.Changed -= OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, UserSettings settings)
    {
        lock (_tracker)
        {
            // Turning alerts on again (or changing the band) starts fresh, so a price already near the cost is reported.
            if (settings.CostAlertEnabled != _wasEnabled || !settings.CostAlertEnabled)
            {
                _tracker.Reset();
            }

            _wasEnabled = settings.CostAlertEnabled;
        }
    }

    private void OnQuotesChanged(object? sender, IReadOnlyList<Quote> quotes)
    {
        var settings = _settings.Current;
        if (!settings.CostAlertEnabled)
        {
            return;
        }

        var costs = settings.Watchlist
            .Where(w => w.IsVisible && w.AverageCost is > 0m)
            .GroupBy(w => w.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().AverageCost!.Value, StringComparer.OrdinalIgnoreCase);
        if (costs.Count == 0)
        {
            return;
        }

        var alerts = new List<CostAlert>();
        lock (_tracker)
        {
            foreach (var quote in quotes)
            {
                // Only fresh prices: a stale or failed value must not trigger an alert (constitution I).
                if (quote.Kind == InstrumentKind.Index
                    || quote.DataStatus is not (QuoteDataStatus.Live or QuoteDataStatus.Delayed)
                    || quote.Price is not { } price
                    || !costs.TryGetValue(quote.Symbol, out var cost))
                {
                    continue;
                }

                if (_tracker.Evaluate(quote.Symbol, price, cost, settings.CostAlertThresholdPercent) is { } alert)
                {
                    alerts.Add(alert);
                }
            }
        }

        if (alerts.Count == 0)
        {
            return;
        }

        foreach (var a in alerts)
        {
            _logger.LogInformation("Average-cost alert for {Symbol}: {Diff}% from cost", a.Symbol, a.DiffPercent);
        }

        _ui.Post(() => Show(alerts));
    }

    private void Show(List<CostAlert> alerts)
    {
        var l = Localizer.Current;
        var title = l.Format("Alert.CostTitle", string.Join(", ", alerts.Select(a => a.Symbol)));
        var body = string.Join(Environment.NewLine, alerts.Select(a =>
        {
            var line = l.Format("Alert.CostBody",
                a.Price.ToString("N2", CultureInfo.InvariantCulture),
                a.AverageCost.ToString("N2", CultureInfo.InvariantCulture),
                QuoteFormatter.Percent(a.DiffPercent));
            return alerts.Count > 1 ? a.Symbol + "  " + line : line;
        }));
        _windows.ShowAlert(title, body);
    }
}
