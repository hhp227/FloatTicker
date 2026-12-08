using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockFloat.Domain.Interfaces;
using StockFloat.Domain.Models;
using StockFloat.Domain.Services;

namespace StockFloat.Data.Persistence;

/// <summary>
/// JSON settings at <c>%LOCALAPPDATA%\StockFloat\settings.json</c> (contracts/settings-file.md): debounced,
/// atomic (temp file + replace) writes; corrupt files are backed up and defaults used.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore, IAsyncDisposable
{
    public static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(500);

    private readonly string _directory;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Lock _gate = new();
    private UserSettings? _pending;
    private ITimer? _timer;
    private bool _readOnly;

    public JsonSettingsStore(string? directory = null, TimeProvider? timeProvider = null, ILogger<JsonSettingsStore>? logger = null)
    {
        _directory = directory ?? DefaultDirectory;
        _time = timeProvider ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StockFloat");

    public string FilePath => Path.Combine(_directory, "settings.json");

    public async Task<SettingsLoadResult> LoadAsync(CancellationToken ct)
    {
        if (!File.Exists(FilePath))
        {
            return new SettingsLoadResult(UserSettings.CreateDefault(), WasReset: false);
        }

        try
        {
            await using var stream = File.OpenRead(FilePath);
            var settings = await JsonSerializer.DeserializeAsync(stream, SettingsJsonContext.Default.UserSettings, ct).ConfigureAwait(false)
                ?? throw new JsonException("Settings file is empty.");
            _readOnly = settings.SchemaVersion > UserSettings.CurrentSchemaVersion;
            if (_readOnly)
            {
                _logger.LogWarning("Settings schema {Version} is newer than supported; file will not be overwritten", settings.SchemaVersion);
            }

            return new SettingsLoadResult(Normalize(settings), WasReset: false);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            _logger.LogWarning(ex, "Settings file is corrupt; starting from defaults");
            MoveAside("corrupt");
            return new SettingsLoadResult(UserSettings.CreateDefault(), WasReset: true);
        }
    }

    public void Save(UserSettings settings)
    {
        lock (_gate)
        {
            _pending = settings;
            _timer ??= _time.CreateTimer(_ => _ = FlushAsync(CancellationToken.None), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _timer.Change(SaveDebounce, Timeout.InfiniteTimeSpan);
        }
    }

    public async Task FlushAsync(CancellationToken ct)
    {
        UserSettings? pending;
        lock (_gate)
        {
            pending = _pending;
            _pending = null;
        }

        if (pending is null || _readOnly)
        {
            return;
        }

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_directory);
            var temp = FilePath + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, pending with { SchemaVersion = UserSettings.CurrentSchemaVersion }, SettingsJsonContext.Default.UserSettings, ct).ConfigureAwait(false);
            }

            if (File.Exists(FilePath))
            {
                File.Replace(temp, FilePath, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temp, FilePath);
            }
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Failed to save settings");
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogError(ex, "Failed to save settings");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task<UserSettings> ResetAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            _pending = null;
        }

        MoveAside("backup");
        _readOnly = false;
        return Task.FromResult(UserSettings.CreateDefault());
    }

    public async ValueTask DisposeAsync()
    {
        await FlushAsync(CancellationToken.None).ConfigureAwait(false);
        if (_timer is not null)
        {
            await _timer.DisposeAsync().ConfigureAwait(false);
        }

        _writeLock.Dispose();
    }

    /// <summary>Repairs values that are syntactically valid JSON but semantically invalid.</summary>
    internal static UserSettings Normalize(UserSettings s)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var watchlist = (s.Watchlist ?? DefaultInstruments.CreateDefaultWatchlist())
            .Where(w => w is not null)
            .OrderBy(w => w.DisplayOrder)
            .Select(w => Instrument.TryNormalizeSymbol(w.Symbol, out var sym) ? w with { Symbol = sym } : null)
            .Where(w => w is not null && seen.Add(w.Symbol))
            .Select((w, i) => w! with { DisplayOrder = i, Id = w.Id == Guid.Empty ? Guid.NewGuid() : w.Id })
            .ToList();

        var indices = (s.Indices ?? DefaultInstruments.DefaultIndexPreferences)
            .Where(i => i is not null && DefaultInstruments.IsIndex(i.Symbol))
            .DistinctBy(i => i.Symbol.ToUpperInvariant())
            .ToList();

        return s with
        {
            Watchlist = watchlist,
            Indices = indices.Count > 0 ? indices : DefaultInstruments.DefaultIndexPreferences,
            Window = s.Window ?? new WindowSettings(),
            Chart = s.Chart is { } chart
                ? chart with { MovingAveragePeriods = MovingAverage.Sanitize(chart.MovingAveragePeriods) }
                : new ChartSettings(),
            MarketTimeZoneId = string.IsNullOrWhiteSpace(s.MarketTimeZoneId) ? "America/New_York" : s.MarketTimeZoneId,
            ProviderId = string.IsNullOrWhiteSpace(s.ProviderId) ? "mock" : s.ProviderId,
            Theme = string.IsNullOrWhiteSpace(s.Theme) ? "Dark" : s.Theme,
            Language = s.Language?.ToLowerInvariant() is "en" or "ko" ? s.Language.ToLowerInvariant() : "auto",
        };
    }

    private void MoveAside(string label)
    {
        if (!File.Exists(FilePath))
        {
            return;
        }

        var stamp = _time.GetLocalNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var target = Path.Combine(_directory, $"settings.{label}-{stamp}.json");
        try
        {
            File.Move(FilePath, target, overwrite: true);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "Could not move settings file aside");
        }
    }
}
