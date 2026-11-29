using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using StockFloat.App.Localization;
using StockFloat.Domain.Enums;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.App.ViewModels;

public enum StatusTone
{
    Ok = 0,
    Muted,
    Warning,
    Error,
}

/// <summary>Bottom status line (ui-contract, FR-019, FR-035).</summary>
public sealed partial class StatusBarViewModel : ObservableObject
{
    private static readonly TimeSpan NoticeDuration = TimeSpan.FromSeconds(60);
    private readonly MarketSessionCalculator _clock;
    private DateTimeOffset? _noticeUntil;
    private string? _noticeKey;

    public StatusBarViewModel(MarketSessionCalculator clock)
    {
        _clock = clock;
    }

    [ObservableProperty] public partial string ConnectionText { get; private set; } = "Loading…";
    [ObservableProperty] public partial StatusTone Tone { get; private set; } = StatusTone.Muted;
    [ObservableProperty] public partial string UpdatedText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string SourceText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string? NoticeText { get; private set; }

    public void ShowNotice(string key, DateTimeOffset now)
    {
        _noticeKey = key;
        NoticeText = Localizer.Current.Get(key);
        _noticeUntil = now + NoticeDuration;
    }

    public void Update(
        ConnectionState state,
        DateTimeOffset? retryAt,
        MarketSession session,
        ProviderCapabilities? capabilities,
        IEnumerable<Quote> visibleQuotes,
        DateTimeOffset now)
    {
        var l = Localizer.Current;
        (ConnectionText, Tone) = state switch
        {
            ConnectionState.Loading => (l.Get("Status.Loading"), StatusTone.Muted),
            ConnectionState.Connected when session == MarketSession.Closed => (l.Get("Status.MarketClosed"), StatusTone.Muted),
            ConnectionState.Connected => (l.Get("Status.Connected"), StatusTone.Ok),
            ConnectionState.Reconnecting when retryAt is { } r && r > now =>
                (l.Format("Status.ReconnectingIn", Math.Ceiling((r - now).TotalSeconds)), StatusTone.Warning),
            ConnectionState.Reconnecting => (l.Get("Status.Reconnecting"), StatusTone.Warning),
            ConnectionState.Disconnected => (l.Get("Status.Disconnected"), StatusTone.Warning),
            ConnectionState.RateLimited when retryAt is { } r =>
                (l.Format("Status.RateLimitedUntil", _clock.ToMarketTime(r).ToString("HH:mm:ss", CultureInfo.InvariantCulture)), StatusTone.Warning),
            ConnectionState.RateLimited => (l.Get("Status.RateLimited"), StatusTone.Warning),
            ConnectionState.AuthFailed => (l.Get("Status.AuthFailed"), StatusTone.Error),
            _ => ("?", StatusTone.Muted),
        };

        var updated = DisplayedUpdateTime.Select(visibleQuotes);
        UpdatedText = updated is { } u
            ? l.Format("Status.Updated", _clock.ToMarketTime(u).ToString("HH:mm:ss", CultureInfo.InvariantCulture))
            : string.Empty;

        SourceText = capabilities is null
            ? string.Empty
            : $"{l.ProviderName(capabilities.ProviderId, capabilities.DisplayName)} · {l.Get(capabilities.IsRealTime ? "Badge.Live" : "Badge.Delayed")}";

        if (_noticeUntil is { } until && now >= until)
        {
            NoticeText = null;
            _noticeUntil = null;
            _noticeKey = null;
        }
        else if (_noticeKey is not null)
        {
            NoticeText = l.Get(_noticeKey);
        }
    }
}
