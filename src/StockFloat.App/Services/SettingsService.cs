using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;

namespace StockFloat.App.Services;

/// <summary>Holds the current <see cref="UserSettings"/> and persists every change through <see cref="ISettingsStore"/>.</summary>
public sealed class SettingsService(ISettingsStore store, UserSettings initial, bool wasReset)
{
    public UserSettings Current { get; private set; } = initial;

    /// <summary>True when the settings file was corrupt and defaults were used (FR-032).</summary>
    public bool WasReset { get; } = wasReset;

    public event EventHandler<UserSettings>? Changed;

    public void Update(Func<UserSettings, UserSettings> change)
    {
        var next = change(Current);
        if (next == Current)
        {
            return;
        }

        Current = next;
        store.Save(next);
        Changed?.Invoke(this, next);
    }

    public Task FlushAsync() => store.FlushAsync(CancellationToken.None);
}
