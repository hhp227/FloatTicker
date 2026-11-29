using StockFloat.Domain.Models;

namespace StockFloat.Domain.Interfaces;

/// <param name="WasReset">True when a corrupt file was backed up and defaults were used (FR-032).</param>
public sealed record SettingsLoadResult(UserSettings Settings, bool WasReset);

public interface ISettingsStore
{
    Task<SettingsLoadResult> LoadAsync(CancellationToken ct);

    /// <summary>Schedules a debounced save of <paramref name="settings"/>.</summary>
    void Save(UserSettings settings);

    /// <summary>Writes any pending settings immediately.</summary>
    Task FlushAsync(CancellationToken ct);

    /// <summary>Backs up the current file and starts from defaults (used by --reset-settings).</summary>
    Task<UserSettings> ResetAsync(CancellationToken ct);
}
