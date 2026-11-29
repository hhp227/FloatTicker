# StockFloat

An always-on-top, lightweight floating window for Windows that shows major US indices (NASDAQ, NASDAQ 100,
SOX, S&P 500, Dow) and your watchlist. Every quote shows how fresh it is and whether it is live or delayed.

- Product requirements: [docs/PRD.md](docs/PRD.md)
- Spec / plan / tasks: [specs/001-stockfloat-mvp/](specs/001-stockfloat-mvp/)
- Project principles: [.specify/memory/constitution.md](.specify/memory/constitution.md)

> StockFloat is not a trading terminal. It never invents prices: missing data is shown as `N/A` / `ERR`,
> old data as `STALE`, and demo data always carries a `DEMO` badge.

## Requirements

- Windows 10 (1903+) or Windows 11
- .NET 10 SDK. `global.json` pins 10.0.x. It currently allows preview SDKs because the dev machine only had
  `10.0.200-preview` installed. Set `allowPrerelease` to `false` once a stable SDK is installed.

## Build, test, run

```powershell
dotnet build StockFloat.slnx          # warnings are errors (Directory.Build.props)
dotnet test  StockFloat.slnx
dotnet run --project src/StockFloat.App
```

From WSL, use the Windows SDK: `"/mnt/c/Program Files/dotnet/dotnet.exe" build StockFloat.slnx`.
WPF only runs on Windows. The Domain/Data test projects target plain `net10.0`.

### Command-line flags

| Flag | Effect |
|---|---|
| `--provider=mock\|finnhub` | Choose the data source for this run. Without an API key the app falls back to demo data |
| `--mock-scenario=disconnect\|stall\|ratelimit\|auth\|unsupported:SOX` | Reproduce failure states with demo data ([quickstart §4](specs/001-stockfloat-mvp/quickstart.md)) |
| `--reset-settings` | Back up the settings file and start from defaults |

### Language

Settings → Language: **Use Windows setting** (default), **English**, or **한국어**. The UI switches immediately, with no
restart. Strings live in `src/StockFloat.App/Localization/StringTable.cs`, and the app refuses to start if the two
tables do not have the same keys.

### Keyboard

`Ctrl+M` mini/expanded · `Ctrl+T` always on top · `Ctrl+,` settings · `Ctrl+L` watchlist · `Esc` hide · `Ctrl+Q` exit.
You can also double-click the title bar to toggle the mode, drag it to move the window, and drag any edge to resize.

## Real market data (Finnhub)

1. Get a free API key at finnhub.io.
2. Open **Settings → Data source → Finnhub**, paste the key, then click **Save & connect**. You can instead set the
   environment variable `STOCKFLOAT_FINNHUB_API_KEY`, which takes precedence.
3. The `DEMO` badge disappears and the status bar shows `Finnhub · LIVE`.

On Finnhub's free plan, indices are expected to be unavailable. They are shown as `N/A` and are never replaced by ETF
prices. Daily volume is also not available (`—`). See [research R1/R2](specs/001-stockfloat-mvp/research.md),
including what has and has not been verified yet.

### Where things are stored

| What | Where |
|---|---|
| Settings, window position, watchlist | `%LOCALAPPDATA%\StockFloat\settings.json` |
| API keys | `%LOCALAPPDATA%\StockFloat\secrets.bin` (DPAPI, current Windows user only) |
| Logs (7 days, secrets masked) | `%LOCALAPPDATA%\StockFloat\logs\` |

## Architecture

```text
src/StockFloat.App     WPF + MVVM (CommunityToolkit.Mvvm), DI, Serilog, tray (WinForms NotifyIcon)
        │  talks only to MarketDataService / SettingsService
src/StockFloat.Data    MarketDataService, providers (Mock, Finnhub), JSON settings, DPAPI secrets, networking
        │  implements
src/StockFloat.Domain  Models, IMarketDataProvider, status/session/watchlist/placement rules (no dependencies)
```

- **Provider events never touch the UI thread.** Events go through a `Channel` to `MarketDataService`, which merges
  them per symbol. Only changed quotes are published, in batches at most every 250 ms.
- **Quote status** (`Live / Delayed / Stale / Unavailable / Error`) is computed in one pure function. A quote becomes
  `STALE` after 60 s without an update during market hours. The status bar shows the **oldest** update time among the
  quotes on screen.
- **Market session** is computed from America/New_York time, including DST, holidays and early closes. When the
  provider reports a session, that takes precedence.
- **Reconnects** use backoff of 1→2→4→8→16→30 s (±20 % jitter, capped at 30 s) and restore all subscriptions.
  Network-available and resume-from-sleep events skip the wait.
- **Software rendering** is enabled on purpose: about 140 MB instead of about 360 MB working set (research R13).

Design decisions and rejected alternatives are in [research.md](specs/001-stockfloat-mvp/research.md).

## Adding a data provider

The app is built so you can change vendors without touching the UI:

1. Create `src/StockFloat.Data/Providers/<Vendor>/`. Implement `IMarketDataProvider` and an `ISymbolMapper`
   ([contract](specs/001-stockfloat-mvp/contracts/market-data-provider.md)). Optionally implement `IReconnectable`.
2. Add `tests/StockFloat.Data.Tests/Contracts/<Vendor>MarketDataProviderContractTests.cs` that inherits
   `MarketDataProviderContractTests`. Override the factory and fault hooks, and make all rules C1–C9 pass.
3. Register the provider in `App.xaml.cs` (`registry.Register(new ProviderRegistration("<id>", "<Name>", requiresKey, key => …))`).
   It then appears in Settings → Data source automatically.

The Mock and Finnhub providers are worked examples of all three steps.
