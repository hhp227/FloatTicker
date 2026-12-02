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
| `--provider=mock\|finnhub\|kis\|toss` | Choose the data source for this run. Without an API key the app falls back to demo data |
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

## Real market data (한국투자증권 KIS)

1. Get an app key and app secret from [KIS Developers](https://apiportal.koreainvestment.com/) (a KIS account is required).
2. Open **Settings → Data source → 한국투자증권 KIS** and enter both values as one string: `APPKEY:APPSECRET`. You can instead
   set the environment variable `STOCKFLOAT_KIS_API_KEY` to the same `APPKEY:APPSECRET` value.

| Data | How KIS provides it |
|---|---|
| US stocks/ETFs | WebSocket `HDFSCNT0` (해외주식 실시간지연체결가). For US listings this has a 0-minute delay |
| IXIC / NDX / SOX / SPX | REST `FHKST03030200` (해외지수분봉조회) as `COMP` / `NDX` / `SOX` / `SPX`, polled every 5 s during the regular session. KIS has no realtime WebSocket feed for overseas indices |
| DJI | Not in the KIS overseas index list. Shown as `N/A` |

- **Access token.** KIS sends a KakaoTalk notice every time a token is issued, so the token (valid about 24 h) is cached
  in `%LOCALAPPDATA%\StockFloat\kis-token.bin` (DPAPI) and reused across restarts.
- **Ticker lookup.** KIS has no free-text US search, so adding a ticker checks the exact symbol on NASDAQ, NYSE and AMEX.
- **Not yet verified with a real key:** the timezone of index minute-bar timestamps (the code accepts either US Eastern
  or Korea time) and the exact KIS error codes for rate limits and expired tokens.

## Real market data (토스증권)

1. In Toss Securities WTS, go to **Settings → Open API** to get a client ID (`tsck_…`) and a client secret (`tssk_…`).
   Under **Allowed IPs**, add the public IP address of this PC.
2. Open **Settings → Data source → 토스증권** and enter both values as one string: `CLIENTID:CLIENTSECRET`. You can
   instead set the environment variable `STOCKFLOAT_TOSS_API_KEY` to the same value.

| Data | How Toss provides it |
|---|---|
| US and Korean stocks/ETFs (e.g. `NVDA`, `005930`) | `GET /api/v1/prices`, polled every second with all watched symbols in one request. Prices cover Toss's US day, pre-, regular and after-market sessions |
| Previous close (change %) | `GET /api/v1/candles?interval=1d`, refreshed every 30 min. For US stocks a business day starts at 20:00 New York, when Toss's day market opens |
| Intraday chart | `GET /api/v1/candles?interval=1m`, current trading day |
| IXIC / NDX / SOX / SPX / DJI | Toss has no US index quotes (only KOSPI/KOSDAQ). Shown as `N/A`, not replaced by ETF prices |

- **Access token.** Each client has only one valid token at a time, and issuing a new one immediately invalidates the
  old one. The app reuses its token until close to expiry (about 24 h). If another program uses the same client ID,
  the two will keep invalidating each other's tokens.
- **Ticker lookup.** Toss has no free-text search, so adding a ticker checks the exact symbol (`GET /api/v1/stocks`)
  and shows the stock's Korean name and market.
- **Volume** is not shown (`—`). A WebSocket feed (`trade:us`/`trade:kr`) also exists; this provider does not use it yet.

### Where things are stored

| What | Where |
|---|---|
| Settings, window position, watchlist | `%LOCALAPPDATA%\StockFloat\settings.json` |
| API keys | `%LOCALAPPDATA%\StockFloat\secrets.bin` (DPAPI, current Windows user only) |
| KIS access token | `%LOCALAPPDATA%\StockFloat\kis-token.bin` (DPAPI, current Windows user only) |
| Logs (7 days, secrets masked) | `%LOCALAPPDATA%\StockFloat\logs\` |

## Architecture

```text
src/StockFloat.App     WPF + MVVM (CommunityToolkit.Mvvm), DI, Serilog, tray (WinForms NotifyIcon)
        │  talks only to MarketDataService / SettingsService
src/StockFloat.Data    MarketDataService, providers (Mock, Finnhub, KIS, Toss), JSON settings, DPAPI secrets, networking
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
