# Tasks: StockFloat MVP — 항상 위 플로팅 미국 시세 모니터

**Input**: Design documents from `/specs/001-stockfloat-mvp/`
**Prerequisites**: [plan.md](./plan.md), [spec.md](./spec.md), [research.md](./research.md), [data-model.md](./data-model.md), [contracts/](./contracts/), [quickstart.md](./quickstart.md)

**Direction (user, 2026-11-29)**: "나중에 업체를 바꿀 수 있게 설계하고, MVP를 먼저 만든다."
→ Phase 2에서 Provider 교체 지점(`IMarketDataProvider`, `ISymbolMapper`, `ProviderRegistry`, 재사용 가능한
**Provider 계약 테스트 스위트**)을 먼저 확정하고, US1–US6을 **Mock Provider로 완성(MVP)** 한 뒤 US7에서 Finnhub를
"플러그인"처럼 추가한다. 새 업체 추가 = Provider 폴더 1개 + 레지스트리 1줄 + 계약 테스트 통과.

**Tests**: 헌법 품질 게이트에 따라 필수 Domain 단위 테스트(등락 계산, 매핑, 상태 판정, 시장 세션, Watchlist 중복,
설정 직렬화)와 Provider 계약/통합 테스트를 포함한다. 테스트는 구현보다 먼저 작성하고 실패를 확인한다.
UI는 [quickstart.md](./quickstart.md) 수동 체크리스트로 검증한다.

**Build/Test commands** (WSL에서는 `"/mnt/c/Program Files/dotnet/dotnet.exe"` 사용):
`dotnet build StockFloat.slnx -warnaserror` · `dotnet test StockFloat.slnx`

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (US1–US7)

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: 솔루션·프로젝트·공통 빌드 설정

- [X] T001 Create `global.json` at repo root pinning the .NET 10 stable SDK (`"version": "10.0.100"`, `"rollForward": "latestFeature"`, `"allowPrerelease": false`); if no stable SDK is installed, record the blocker in `README.md` and temporarily allow the installed preview
- [X] T002 [P] Create `Directory.Build.props` at repo root: `Nullable=enable`, `ImplicitUsings=enable`, `LangVersion=latest`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `InvariantGlobalization=false`
- [X] T003 [P] Create `.gitignore` at repo root covering `bin/`, `obj/`, `*.user`, `.vs/`, `TestResults/`, `.claude/settings.local.json`, `*.secrets.*`, `secrets.bin`
- [X] T004 Create solution `StockFloat.slnx` and projects: `src/StockFloat.Domain/StockFloat.Domain.csproj` (net10.0 classlib), `src/StockFloat.Data/StockFloat.Data.csproj` (net10.0 classlib → refs Domain), `src/StockFloat.App/StockFloat.App.csproj` (net10.0-windows WPF exe, `UseWPF`, `UseWindowsForms`, refs Domain+Data), `tests/StockFloat.Domain.Tests/StockFloat.Domain.Tests.csproj` and `tests/StockFloat.Data.Tests/StockFloat.Data.Tests.csproj` (xUnit, net10.0); delete template `Class1.cs`/`UnitTest1.cs`
- [X] T005 [P] Add NuGet packages (latest stable): Domain → `Microsoft.Extensions.Logging.Abstractions`; Data → `Microsoft.Extensions.Logging.Abstractions`, `System.Security.Cryptography.ProtectedData`; App → `CommunityToolkit.Mvvm`, `Microsoft.Extensions.DependencyInjection`, `Serilog`, `Serilog.Extensions.Logging`, `Serilog.Sinks.File`; both test projects → `Microsoft.Extensions.TimeProvider.Testing`
- [X] T006 [P] Add `src/StockFloat.App/app.manifest` declaring PerMonitorV2 DPI awareness and Windows 10/11 supportedOS, referenced via `<ApplicationManifest>` in `src/StockFloat.App/StockFloat.App.csproj`
- [X] T007 Verify `dotnet build StockFloat.slnx -warnaserror` and `dotnet test StockFloat.slnx` succeed on the empty solution

**Checkpoint**: 빈 솔루션 빌드·테스트 성공

---

## Phase 2: Foundational (Blocking Prerequisites) — Provider 교체 가능 코어

**Purpose**: 모든 스토리가 의존하는 Domain 모델, Provider 추상화, Mock Provider, 저장소, DI·로깅·테마

**⚠️ CRITICAL**: 이 Phase 완료 전에는 어떤 User Story도 시작하지 않는다

### Domain model & contracts

- [X] T008 [P] Create enums `QuoteDataStatus`, `ConnectionState`, `MarketSession`, `PriceDirection`, `DisplayMode`, `CloseBehavior`, `InstrumentKind` (one file each) in `src/StockFloat.Domain/Enums/` per data-model.md
- [X] T009 [P] Create `Instrument` record with symbol normalization/validation (`Trim().ToUpperInvariant()`, 1–10 chars, `^[A-Z0-9.\-]+$`, static `TryCreate`) in `src/StockFloat.Domain/Models/Instrument.cs`
- [X] T010 [P] Create immutable `Quote` record (Symbol, Name, Kind, Price/Change/ChangePercent/PreviousClose as `decimal?`, Volume `long?`, Currency, UpdatedAt, MarketTime, DataStatus, ErrorReason, computed `Direction`) in `src/StockFloat.Domain/Models/Quote.cs`
- [X] T011 [P] Create `ProviderCapabilities` record (ProviderId, DisplayName, IsMock, IsRealTime, SupportsStreaming, SupportsVolume, SupportsMarketStatus, SupportedIndexSymbols) in `src/StockFloat.Domain/Models/ProviderCapabilities.cs`
- [X] T012 [P] Create `MarketDataEvent` hierarchy (`QuoteUpdated`, `SymbolUnsupported`, `SymbolError`, `ConnectionChanged`, `MarketSessionReported`) plus `QuoteResult` and `SearchResult`/`SearchHit` result types in `src/StockFloat.Domain/Models/MarketDataEvent.cs` and `src/StockFloat.Domain/Models/ProviderResults.cs`
- [X] T013 [P] Create `UserSettings`, `WindowPlacement`, `WatchlistItem`, `IndexPreference` records with defaults from contracts/settings-file.md in `src/StockFloat.Domain/Models/UserSettings.cs`
- [X] T014 [P] Create `DefaultInstruments` (indices IXIC/NDX/SOX/SPX/DJI with display names and default ShowInMini IXIC+SOX; default watchlist SOXL/SOXS/NVDA/AMD) in `src/StockFloat.Domain/Services/DefaultInstruments.cs`
- [X] T015 Create interfaces `IMarketDataProvider` (exact signature from contracts/market-data-provider.md), `ISymbolMapper`, `ISettingsStore` (LoadAsync/SaveAsync/FlushAsync, returns load outcome incl. `WasReset`), `ISecretStore` (Get/Set/Delete API key by provider id) in `src/StockFloat.Domain/Interfaces/`

### Price math (required unit test)

- [X] T016 [P] Write failing tests for `PriceChangeCalculator` (positive/negative/flat, PreviousClose 0 or null → null percent, rounding to 2 dp, invalid price ≤0 rejected) in `tests/StockFloat.Domain.Tests/PriceChangeCalculatorTests.cs`
- [X] T017 Implement `PriceChangeCalculator` in `src/StockFloat.Domain/Services/PriceChangeCalculator.cs` until T016 passes

### Provider swap point

- [X] T018 Create `ProviderRegistry` (maps provider id → factory `Func<IServiceProvider, IMarketDataProvider>`; `Resolve(providerId, hasApiKey)` returns mock when id unknown or key missing; exposes registered ids for the settings UI) in `src/StockFloat.Data/Providers/ProviderRegistry.cs`
- [X] T019 Write reusable abstract contract test suite `MarketDataProviderContractTests<TProvider>` covering rules C1 (no exceptions on failure), C2 (never emits zero/negative/NaN price), C3 (unsupported index → `SymbolUnsupported`), C8 (events produced off caller thread, bounded channel), C9 (Stop/Dispose completes channel, no running tasks) with an abstract `CreateProvider(...)` hook in `tests/StockFloat.Data.Tests/Contracts/MarketDataProviderContractTests.cs`
- [X] T020 Implement `MockMarketDataProvider` (seeded random walk per symbol, 1s tick, previous close seeded per day, `Capabilities.IsMock=true`, `IsRealTime=false`, supports all default indices, `SearchAsync` over a built-in list of ~50 US tickers, `GetMarketSessionAsync` returns null) and `MockSymbolMapper` in `src/StockFloat.Data/Providers/Mock/`
- [X] T021 Create `MockMarketDataProviderContractTests` inheriting T019 in `tests/StockFloat.Data.Tests/Contracts/MockMarketDataProviderContractTests.cs` and make it pass

### Persistence (required unit test)

- [X] T022 [P] Write failing tests for `JsonSettingsStore`: round-trip of all fields, missing fields → defaults, unknown fields ignored, corrupt JSON → file moved to `settings.corrupt-<ts>.json` + defaults + `WasReset=true`, duplicate symbols de-duplicated, higher `schemaVersion` → not overwritten, atomic write via temp file (use a temp directory) in `tests/StockFloat.Data.Tests/JsonSettingsStoreTests.cs`
- [X] T023 Implement `SettingsJsonContext` (System.Text.Json source generation, camelCase, string enums) and `JsonSettingsStore` (path `%LOCALAPPDATA%\StockFloat\settings.json`, injectable base directory, 500ms debounced save, `File.Replace`) in `src/StockFloat.Data/Persistence/` until T022 passes

### App shell

- [X] T024 [P] Create `CommandLineOptions` parser for `--provider=`, `--mock-scenario=`, `--reset-settings` per contracts/ui-contract.md in `src/StockFloat.App/Services/CommandLineOptions.cs`
- [X] T025 [P] Create `LoggingSetup` configuring Serilog file sink at `%LOCALAPPDATA%\StockFloat\logs\stockfloat-.log` (daily, 7 files) with a `SecretRedactionEnricher`/message filter that masks `token=...` and `X-Finnhub-Token` values in `src/StockFloat.App/Services/LoggingSetup.cs`
- [X] T026 [P] Create `UiDispatcher` (`IUiDispatcher` with `Post(Action)`; WPF Dispatcher implementation) in `src/StockFloat.App/Services/UiDispatcher.cs`
- [X] T027 [P] Create dark theme resources (background/foreground, Up/Down/Flat brushes defined once, status badge styles, tabular-figure numeric text style using Consolas/Cascadia Mono) in `src/StockFloat.App/Resources/DarkTheme.xaml` and merge in `src/StockFloat.App/App.xaml`
- [X] T028 Implement composition root in `src/StockFloat.App/App.xaml.cs`: single-instance mutex + activate existing window, DI container (TimeProvider.System, settings store, secret store placeholder, ProviderRegistry with mock registered, logging), load settings (respect `--reset-settings`), global `DispatcherUnhandledException`/`TaskScheduler.UnobservedTaskException`/`AppDomain.UnhandledException` handlers that log and keep running, graceful shutdown (flush settings, dispose provider)
- [X] T029 Run build + all tests; fix warnings

**Checkpoint**: Mock Provider가 계약 테스트를 통과하고, 빈 다크 테마 창이 뜬다. 이후 업체 추가는 T019 스위트 통과가 조건.

---

## Phase 3: User Story 1 - 작업 중 항상 보이는 플로팅 창 (Priority: P1) 🎯 MVP

**Goal**: 항상 위, 드래그 이동, 크기 조절, 위치·크기 복원(화면 밖 보정), 트레이와 닫기 동작 선택

**Independent Test**: quickstart §3 #1–3, #6 및 §4의 화면 밖 위치 케이스

- [X] T030 [P] [US1] Write failing tests for `WindowPlacementPolicy.Resolve(saved, screens, mode)`: null → primary work-area top-right with 16px margin; saved fully visible → unchanged; overlap < 48×48 DIP with every screen → moved to primary top-right; size below mode minimum → clamped (Mini 220×160, Expanded 300×320); NaN/∞ → default in `tests/StockFloat.Domain.Tests/WindowPlacementPolicyTests.cs`
- [X] T031 [US1] Implement `WindowPlacementPolicy` (pure, takes screen work-area rectangles as input) in `src/StockFloat.Domain/Services/WindowPlacementPolicy.cs` until T030 passes
- [X] T032 [US1] Create `MainWindow.xaml`/`.cs` shell: `WindowStyle=None`, `ResizeMode=CanResizeWithGrip`, `ShowInTaskbar=False`, `Topmost` bound to VM, custom title bar (STOCKFLOAT label, placeholder DEMO badge slot, ⇕, ⚙, × buttons with AutomationProperties.Name) with `DragMove()` on title-bar mouse down in `src/StockFloat.App/Views/MainWindow.xaml`
- [X] T033 [US1] Create `MainViewModel` (ObservableObject) with `AlwaysOnTop`, `ToggleAlwaysOnTopCommand`, `CloseCommand`, `OpenSettingsCommand`, `ExitCommand`; changes write to settings store in `src/StockFloat.App/ViewModels/MainViewModel.cs`
- [X] T034 [US1] Implement `WindowPlacementService` (reads `System.Windows.Forms.Screen.AllScreens` work areas converted to DIP, applies `WindowPlacementPolicy` on startup, saves Left/Top/Width/Height on `LocationChanged`/`SizeChanged` debounced via settings store) in `src/StockFloat.App/Services/WindowPlacementService.cs`
- [X] T035 [US1] Implement `TrayIconService` (`NotifyIcon` with app icon, left-click toggles show/hide, menu: Show/Hide, Always on top ✓, Mini/Expanded placeholder, Settings…, Exit; disposed on shutdown) in `src/StockFloat.App/Services/TrayIconService.cs` and add `src/StockFloat.App/Resources/stockfloat.ico`
- [X] T036 [US1] Handle `MainWindow.Closing` per `CloseBehavior` (HideToTray → cancel + Hide; Exit → shutdown) and keyboard bindings `Ctrl+T`, `Ctrl+Q`, `Esc` (hide), `Ctrl+,` in `src/StockFloat.App/Views/MainWindow.xaml.cs`
- [X] T037 [US1] Create minimal `SettingsWindow.xaml` + `SettingsViewModel` with Always on top toggle and Close behavior radio (Hide to tray / Exit), persisted immediately, in `src/StockFloat.App/Views/SettingsWindow.xaml` and `src/StockFloat.App/ViewModels/SettingsViewModel.cs`
- [X] T038 [US1] Wire MainWindow, VM, services in DI and show window on startup in `src/StockFloat.App/App.xaml.cs`; run quickstart §3 #1–3, #6 manually

**Checkpoint**: 빈 플로팅 창이 항상 위·이동·크기·복원·트레이로 동작

---

## Phase 4: User Story 2 - 주요 지수와 관심 종목 시세 한눈에 보기 (Priority: P1) 🎯 MVP

**Goal**: 지수 4개 + 기본 관심 종목 4개를 한 줄씩 자동 갱신 표시(▲▼·부호)

**Independent Test**: quickstart §3 #4 (Mock 데이터로 값 자동 갱신, 미지원 지수 N/A)

- [X] T039 [P] [US2] Write failing tests for `MarketDataService` using a fake provider + `FakeTimeProvider`: `SetInstruments` forwards to `SetSubscriptionsAsync` and fetches snapshots; many `QuoteUpdated` for one symbol within 250ms → single published batch with the latest value; identical values → no publish; `SymbolUnsupported` → quote `Unavailable` with reason; price math via `PriceChangeCalculator` in `tests/StockFloat.Data.Tests/MarketDataServiceTests.cs`
- [X] T040 [US2] Implement `MarketDataService` (owns current provider from `ProviderRegistry`; background loop reading `provider.Events`; per-symbol latest `Quote` dictionary; 250ms `PeriodicTimer` flush raising `QuotesChanged(IReadOnlyList<Quote>)`; `SetInstrumentsAsync`; `StartAsync/StopAsync`; `SwitchProviderAsync(providerId)` stops old provider, starts new one, re-subscribes) in `src/StockFloat.Data/Services/MarketDataService.cs` until T039 passes
- [X] T041 [P] [US2] Create `QuoteRowViewModel` (Symbol, Name, PriceText, ChangeText, ChangePercentText, DirectionGlyph ▲/▼/■, Direction, StatusBadge, UpdatedText, VolumeText "—" when null; `Apply(Quote)` sets only changed properties) in `src/StockFloat.App/ViewModels/QuoteRowViewModel.cs`
- [X] T042 [P] [US2] Create converters `DirectionToBrushConverter` and number formatting helpers (thousand separators, 2 dp, explicit `+`/`-` sign, `N/A`/`ERR` for null) in `src/StockFloat.App/Resources/Converters.cs`
- [X] T043 [US2] Extend `MainViewModel` with `Indices` and `Watchlist` `ObservableCollection<QuoteRowViewModel>` built from settings/`DefaultInstruments`, subscribing to `MarketDataService.QuotesChanged` and marshalling via `IUiDispatcher` (skip UI apply while window hidden; apply latest snapshot on show) in `src/StockFloat.App/ViewModels/MainViewModel.cs`
- [X] T044 [US2] Add index and watchlist `ItemsControl`s with one-line row template (name left, price right-aligned, change%, glyph, colored by direction) to `src/StockFloat.App/Views/MainWindow.xaml`
- [X] T045 [US2] Start `MarketDataService` with default instruments on startup and stop on shutdown in `src/StockFloat.App/App.xaml.cs`; run quickstart §3 #4

**Checkpoint**: Mock 시세가 자동 갱신되며 표시된다 (US1+US2 = 최소 데모 가능)

---

## Phase 5: User Story 3 - 시세 신뢰도와 연결 상태 확인 (Priority: P1) 🎯 MVP

**Goal**: 시세별 데이터 상태·갱신 시각, 연결 상태 표시줄, 자동 재연결, DEMO/출처 표시

**Independent Test**: quickstart §4 Mock 시나리오 전체

- [X] T046 [P] [US3] Write failing tests for `QuoteStatusEvaluator.Evaluate(...)` covering R4 rules: never received + error → Error; unsupported → Unavailable; open session ≥60s since update → Stale, 59s → not stale; Closed session never Stale; realtime → Live, else Delayed; error with previous valid value → value kept + freshness-based status in `tests/StockFloat.Domain.Tests/QuoteStatusEvaluatorTests.cs`
- [X] T047 [US3] Implement `QuoteStatusEvaluator` in `src/StockFloat.Domain/Services/QuoteStatusEvaluator.cs` until T046 passes
- [X] T048 [P] [US3] Write failing tests for `ReconnectPolicy` (delays 1,2,4,8,16,30,30… s with ±20% jitter via injectable `Random`, `Reset()` after success or network-available signal) in `tests/StockFloat.Data.Tests/ReconnectPolicyTests.cs`
- [X] T049 [US3] Implement `ReconnectPolicy` in `src/StockFloat.Data/Networking/ReconnectPolicy.cs` until T048 passes
- [X] T050 [US3] Add `MockScenario` (parsed from `--mock-scenario`: `disconnect` every 30s with reconnect via `ReconnectPolicy`, `stall` stops ticks, `ratelimit` emits `RateLimited` with RetryAt +20s then recovers, `auth` emits `AuthFailed` and stops, `unsupported:<SYM>`) and integrate into `MockMarketDataProvider` in `src/StockFloat.Data/Providers/Mock/MockScenario.cs`
- [X] T051 [US3] Extend contract suite T019 with C4 (reconnect → re-subscribe all symbols + `Connected`), C5 (`RateLimited` blocks requests until RetryAt), C6 (`AuthFailed` → no automatic retry) using provider-specific fault hooks, and make Mock pass in `tests/StockFloat.Data.Tests/Contracts/MarketDataProviderContractTests.cs`
- [X] T052 [US3] Extend `MarketDataService`: 5s `PeriodicTimer` applying `QuoteStatusEvaluator` to every quote, track `ConnectionState` (+reason, RetryAt) and expose `ConnectionChanged`; on reconnect request snapshots to correct values; add tests to `tests/StockFloat.Data.Tests/MarketDataServiceTests.cs` in `src/StockFloat.Data/Services/MarketDataService.cs`
- [X] T053 [P] [US3] Create `StatusBarViewModel` (connection glyph + text per ui-contract: Loading…, ● Connected, ◌ Reconnecting in Ns countdown, ⚠ Rate limited – retry HH:mm:ss, ✕ API key invalid, ◑ Market closed, ⚠ Settings reset; data source name; `Updated HH:mm:ss ET` = **oldest `UpdatedAt` among currently visible non-Stale/N/A/ERR quotes** per ui-contract "갱신 시각 표시 규칙", recomputed on each batch; add unit test for this selection in `tests/StockFloat.Domain.Tests/DisplayedUpdateTimeTests.cs` (moved next to the logic) by placing the pure selection logic in `src/StockFloat.Domain/Services/DisplayedUpdateTime.cs`) in `src/StockFloat.App/ViewModels/StatusBarViewModel.cs`
- [X] T054 [US3] Add status bar, per-row status badges (DELAYED/STALE dimmed/N/A/ERR — **visible in both Mini and Expanded row templates**), row tooltips (reason, received time, exchange time), and DEMO badge bound to `Capabilities.IsMock` to `src/StockFloat.App/Views/MainWindow.xaml`
- [X] T055 [US3] Implement `ConnectivityMonitor` (NetworkChange.NetworkAvailabilityChanged, SystemEvents.PowerModeChanged resume → `MarketDataService.RequestReconnectNow()`; unsubscribe on dispose) in `src/StockFloat.App/Services/ConnectivityMonitor.cs`
- [X] T056 [US3] Show "Settings reset" notice when settings load returned `WasReset` in `src/StockFloat.App/ViewModels/StatusBarViewModel.cs`; run quickstart §4 all scenarios

**Checkpoint**: 모든 장애 시나리오에서 올바른 상태 표시, 임의 값 없음, 앱 유지

---

## Phase 6: User Story 4 - 미국 시장 상태 확인 (Priority: P2)

**Goal**: ET 기준 PRE-MARKET/REGULAR/AFTER-HOURS/CLOSED/UNKNOWN 표시

**Independent Test**: `dotnet test --filter Category=MarketSession` + quickstart §6 수동 확인

- [X] T057 [P] [US4] Write failing tests (`[Trait("Category","MarketSession")]`) for `UsMarketHolidayCalendar` for years 2025–2028: all 10 holidays incl. Good Friday (Easter algorithm), Juneteenth, observed rules (Sat → Fri, Sun → Mon, New Year's on Saturday not observed on Dec 31), early closes 13:00 ET (Jul 3, day after Thanksgiving, Dec 24 when weekdays) in `tests/StockFloat.Domain.Tests/UsMarketHolidayCalendarTests.cs`
- [X] T058 [US4] Implement `UsMarketHolidayCalendar` in `src/StockFloat.Domain/Services/UsMarketHolidayCalendar.cs` until T057 passes
- [X] T059 [P] [US4] Write failing tests (`Category=MarketSession`) for `MarketSessionCalculator.GetSession(DateTimeOffset utcNow)` with boundaries 04:00/09:30/16:00/20:00 ET, weekends, holidays, early close (regular ends 13:00, after-hours to 17:00), DST transition Mondays (March 2nd Sunday, November 1st Sunday), local machine in Asia/Seoul irrelevant; time zone resolution fallback `America/New_York` → `Eastern Standard Time` → `Unknown` in `tests/StockFloat.Domain.Tests/MarketSessionCalculatorTests.cs`
- [X] T060 [US4] Implement `MarketSessionCalculator` (TimeProvider + TimeZoneInfo injected) in `src/StockFloat.Domain/Services/MarketSessionCalculator.cs` until T059 passes
- [X] T061 [US4] Extend `MarketDataService` with session tracking: prefer provider `GetMarketSessionAsync`/`MarketSessionReported`, fall back to calculator, refresh every 60s; feed session into status evaluation; when `Closed` reduce snapshot polling to every 5 minutes; add tests in `tests/StockFloat.Data.Tests/MarketDataServiceTests.cs` and code in `src/StockFloat.Data/Services/MarketDataService.cs`
- [X] T062 [US4] Add "US MARKET <SESSION>" header row to `src/StockFloat.App/Views/MainWindow.xaml` bound to new `MainViewModel.MarketSessionText`, and expanded-mode clock text "HH:mm ET / HH:mm KST" (KST shown only in Expanded) in `src/StockFloat.App/ViewModels/MainViewModel.cs`

**Checkpoint**: 세션 테스트 100% 통과, 헤더에 올바른 상태

---

## Phase 7: User Story 5 - 미니형 / 확장형 모드 전환 (Priority: P2)

**Goal**: 1클릭/Ctrl+M 모드 전환, 모드별 표시 항목·크기, 마지막 모드 복원

**Independent Test**: quickstart §3 #5

- [X] T063 [US5] Add `DisplayMode`, `ToggleModeCommand`, and filtered views (`VisibleIndices`, `VisibleWatchlist` using ShowInMini in Mini, all visible in Expanded; DJI only in Expanded) to `src/StockFloat.App/ViewModels/MainViewModel.cs`, persisting mode to settings
- [X] T064 [US5] Create Mini and Expanded row `DataTemplate`s (Expanded adds name, change amount, volume, updated time; `[Manage]` button) and switch via `DataTrigger` on `DisplayMode` in `src/StockFloat.App/Views/MainWindow.xaml`
- [X] T065 [US5] Make `WindowPlacementService` store/restore placement per mode (`Window.Mini`/`Window.Expanded`) and apply mode-specific `MinWidth`/`MinHeight` when toggling in `src/StockFloat.App/Services/WindowPlacementService.cs`
- [X] T066 [US5] Wire ⇕ button, title-bar double-click, `Ctrl+M`, tray menu Mini/Expanded item; ensure Tab order and `AutomationProperties.Name` on all interactive elements in `src/StockFloat.App/Views/MainWindow.xaml` and `src/StockFloat.App/Services/TrayIconService.cs`; run quickstart §3 #5

**Checkpoint**: 두 모드가 정의대로 표시되고 재실행 시 복원

---

## Phase 8: User Story 6 - 관심 종목 관리 (Priority: P3)

**Goal**: 검색·추가(검증/중복 방지)·삭제·순서 변경·표시 여부·미니 표시·기본 복원, 저장 유지

**Independent Test**: quickstart §3 #7–9

- [X] T067 [P] [US6] Write failing tests for `Watchlist` domain service: add normalizes case; duplicate (case-insensitive) → `DuplicateSymbol`; invalid format → `InvalidSymbol`; validator callback false → `InvalidSymbol`; max 30 → `LimitReached`; remove/move renumber `DisplayOrder` 0..n-1; SetVisible/SetShowInMini; RestoreDefaults → SOXL,SOXS,NVDA,AMD in `tests/StockFloat.Domain.Tests/WatchlistTests.cs`
- [X] T068 [US6] Implement `Watchlist` (operates on `IReadOnlyList<WatchlistItem>`, returns new list + result; async validator `Func<string, CancellationToken, Task<bool>>`) in `src/StockFloat.Domain/Services/Watchlist.cs` until T067 passes
- [X] T069 [US6] Create `WatchlistManagerViewModel` (search box with 300ms debounce calling `MarketDataService.SearchAsync`, results list, Add with validation messages, Remove, Move Up/Down, IsVisible and ShowInMini toggles, Restore defaults with confirmation, changes saved and `MarketDataService.SetInstrumentsAsync` re-invoked) in `src/StockFloat.App/ViewModels/WatchlistManagerViewModel.cs`
- [X] T070 [US6] Create `WatchlistManagerWindow.xaml` (dark theme, keyboard operable, owner = main window, Topmost follows main) in `src/StockFloat.App/Views/WatchlistManagerWindow.xaml`; open from `[Manage]` and `Ctrl+L` via `MainViewModel.OpenWatchlistManagerCommand`
- [X] T071 [US6] Add empty-state ("No symbols — Ctrl+L to add") to the watchlist area in `src/StockFloat.App/Views/MainWindow.xaml`; run quickstart §3 #7–9

**Checkpoint**: 🎯 **MVP 완료 (US1–US6, Mock 데이터)** — 데모·피드백 가능

---

## Phase 9: User Story 7 - 실제 시세 데이터 소스 연동: Finnhub (Priority: P2)

**Goal**: Phase 2의 교체 지점에 Finnhub Provider를 추가하고 API Key 입력·보관·전환을 제공

**Independent Test**: quickstart §5 (실제 키), Finnhub 계약/통합 테스트(가짜 HTTP·WS)

- [ ] T072 [US7] ⚠ PARTIAL (no valid key: 401 handling verified against the real server; live data/index/429 checks pending — see research R2) Verify Finnhub facts with a real key (REST `quote`, `search`, `stock/market-status`, WS trade stream for SOXL/SOXS/NVDA/AMD; index symbol availability for IXIC/NDX/SOX/SPX/DJI; 429 behavior) and record results/updates in `specs/001-stockfloat-mvp/research.md` (R1/R2) before coding
- [X] T073 [P] [US7] Create Finnhub DTOs (`QuoteDto` c/d/dp/pc/t, `SearchDto`, `MarketStatusDto`, WS `TradeMessage`) with a source-generated `FinnhubJsonContext` in `src/StockFloat.Data/Providers/Finnhub/Dtos/`
- [X] T074 [P] [US7] Implement `FinnhubSymbolMapper` (stocks/ETFs identity; indices mapped only if T072 confirmed, otherwise unmapped → unsupported) with tests in `src/StockFloat.Data/Providers/Finnhub/FinnhubSymbolMapper.cs` and `tests/StockFloat.Data.Tests/Finnhub/FinnhubSymbolMapperTests.cs`
- [X] T075 [P] [US7] Create `IWebSocketConnection` abstraction and `ClientWebSocketConnection` implementation (connect, send text, receive loop as `IAsyncEnumerable<string>`, close; never logs URI) in `src/StockFloat.Data/Networking/`
- [X] T076 [P] [US7] Implement `TokenBucketRateLimiter` (30 requests/min default, `PauseUntil(DateTimeOffset)` for 429) with tests in `src/StockFloat.Data/Networking/TokenBucketRateLimiter.cs` and `tests/StockFloat.Data.Tests/TokenBucketRateLimiterTests.cs`
- [X] T077 [US7] Write failing tests for `FinnhubRestClient` with a fake `HttpMessageHandler`: quote mapping (dp/pc → Quote via PriceChangeCalculator, c=0 → no value), 429 with/without Retry-After → RateLimited, 401/403 → AuthFailed, 5xx/timeout/invalid JSON → error result without exception, token sent only in `X-Finnhub-Token` header in `tests/StockFloat.Data.Tests/Finnhub/FinnhubRestClientTests.cs`
- [X] T078 [US7] Implement `FinnhubRestClient` (shared `HttpClient`, base `https://finnhub.io/api/v1/`, 10s timeout, rate limiter) in `src/StockFloat.Data/Providers/Finnhub/FinnhubRestClient.cs` until T077 passes
- [X] T079 [US7] Write failing tests for `FinnhubStreamClient` with a fake `IWebSocketConnection`: subscribe/unsubscribe messages, trade parsing (multiple trades → latest per symbol, ms timestamp → MarketTime), disconnect → reconnect via `ReconnectPolicy` and re-subscribe all, no data for 60s during open session → forced reconnect in `tests/StockFloat.Data.Tests/Finnhub/FinnhubStreamClientTests.cs`
- [X] T080 [US7] Implement `FinnhubStreamClient` (`wss://ws.finnhub.io?token=`, background receive loop, events to provider channel) in `src/StockFloat.Data/Providers/Finnhub/FinnhubStreamClient.cs` until T079 passes
- [X] T081 [US7] Implement `FinnhubMarketDataProvider` composing REST (snapshots, previous close daily, search, market status) + stream (live prices), `Capabilities` (`IsMock=false`, `IsRealTime` from T072 result, `SupportsVolume=false`) in `src/StockFloat.Data/Providers/Finnhub/FinnhubMarketDataProvider.cs`
- [X] T082 [US7] Create `FinnhubMarketDataProviderContractTests` inheriting the T019/T051 suite with fake HTTP + fake WS and make all rules C1–C9 pass in `tests/StockFloat.Data.Tests/Contracts/FinnhubMarketDataProviderContractTests.cs`
- [X] T083 [P] [US7] Implement `DpapiSecretStore` (`ProtectedData` CurrentUser, `%LOCALAPPDATA%\StockFloat\secrets.bin`, env var `STOCKFLOAT_FINNHUB_API_KEY` takes precedence) with round-trip test in `src/StockFloat.Data/Persistence/DpapiSecretStore.cs` and `tests/StockFloat.Data.Tests/DpapiSecretStoreTests.cs` (skip on non-Windows)
- [X] T084 [US7] Register Finnhub in `ProviderRegistry` and DI (one line + factory) in `src/StockFloat.App/App.xaml.cs`; honor `--provider=`
- [X] T085 [US7] Add Data source section to `SettingsWindow` (provider picker from registry ids, masked API key box, Save/Test/Remove, current status) calling `ISecretStore` and `MarketDataService.SwitchProviderAsync` in `src/StockFloat.App/Views/SettingsWindow.xaml` and `src/StockFloat.App/ViewModels/SettingsViewModel.cs`
- [X] T086 [US7] Write a test asserting that log output produced by `LoggingSetup` redaction masks a sample key in URLs and headers in `tests/StockFloat.Data.Tests/SecretRedactionTests.cs` (move redaction helper to `src/StockFloat.Data/Logging/SecretRedactor.cs` if needed for testability); run quickstart §5

**Checkpoint**: 실제 시세 표시, DEMO 배지 사라짐, 미지원 지수 N/A, 키 노출 0건

---

## Phase 9b: User Story 8 - 미니 차트 (Priority: P3, 사용자 승인 2026-11-29)

**Goal**: 행별 스파크라인 + 확장형 차트 카드(최대 2개), 전일 종가 점선 기준선, 실제 수신 데이터만 사용

- [X] T093 [P] [US8] Write tests for `PriceHistory` (per-minute bucketing, 04:00 ET trading-day reset, out-of-order/invalid rejection, bound, seed merge) in `tests/StockFloat.Domain.Tests/PriceHistoryTests.cs`
- [X] T094 [US8] Implement `PricePoint`, `PriceHistory`, optional `IIntradayHistorySource` in `src/StockFloat.Domain/`
- [X] T095 [US8] Record observed prices (exchange time preferred) and seed provider history in `src/StockFloat.Data/Services/MarketDataService.cs` with tests in `tests/StockFloat.Data.Tests/MarketDataServiceTests.cs`
- [X] T096 [US8] Demo intraday history (Brownian bridge prev close → current) in `src/StockFloat.Data/Providers/Mock/MockMarketDataProvider.cs`; Finnhub does not implement it (no fabricated history)
- [X] T097 [US8] Add `WatchlistItem.ShowChart` (defaults SOXL, NVDA) and `Watchlist.SetShowChart` with tests
- [X] T098 [US8] `Sparkline` control (OnRender, time-scaled X, gradient fill, dashed baseline) in `src/StockFloat.App/Controls/Sparkline.cs`
- [X] T099 [US8] Row sparkline + expanded chart cards + "Chart" column in watchlist manager (`MainWindow.xaml`, `MainViewModel`, `QuoteRowViewModel`, `WatchlistManagerWindow.xaml`)

- [X] T100 [P] Add `UserSettings.Language` ("auto" | "en" | "ko", normalized on load) in `src/StockFloat.Domain/Models/UserSettings.cs` and `src/StockFloat.Data/Persistence/JsonSettingsStore.cs`
- [X] T101 English/Korean string tables + runtime `Localizer` (DynamicResource for XAML, `Get/Format` for code, key-parity check) in `src/StockFloat.App/Localization/`
- [X] T102 Localize all views, view models, tray menu and startup error; add Language picker to Settings; Malgun Gothic font fallback (FR-038)

---

## Phase 10: Polish & Cross-Cutting Concerns

- [X] T087 [P] Write `README.md`: overview, prerequisites (.NET 10 SDK), build/test/run commands, command-line flags, **how to add a new data provider** (implement `IMarketDataProvider` + `ISymbolMapper`, register in `ProviderRegistry`, inherit contract test suite), API key setup, design decisions summary linking `specs/001-stockfloat-mvp/research.md`
- [X] T088 [P] Add `docs/PRD.md` by moving `PRD.md` (keep link in README) per PRD §6.2 structure
- [X] T089 Performance pass: verify idle CPU < 1% and UI updates ≤ 4/s in Mock mode with `dotnet-counters`; fix hot spots in `src/StockFloat.Data/Services/MarketDataService.cs` / `src/StockFloat.App/ViewModels/QuoteRowViewModel.cs`
- [ ] T090 ⚠ NOT RUN (needs 8 h) 8-hour long-run test (quickstart §7) with Mock `disconnect` scenario; record memory at 1h/8h and results in `specs/001-stockfloat-mvp/quickstart.md` results section
- [ ] T091 ⚠ PARTIAL (results in checklists/manual-validation.md) Run full quickstart §2–§6 checklist and record pass/fail in `specs/001-stockfloat-mvp/checklists/manual-validation.md`
- [X] T092 Final `dotnet build StockFloat.slnx -warnaserror` + `dotnet test StockFloat.slnx`; resolve any remaining warnings

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)** → **Foundational (Phase 2)** → user stories
- **US1 (Phase 3)**: Phase 2 완료 후. 다른 스토리와 독립(빈 창으로도 검증 가능)
- **US2 (Phase 4)**: Phase 2 + US1의 MainWindow/MainViewModel(T032, T033) 필요
- **US3 (Phase 5)**: US2의 `MarketDataService`(T040)와 행 템플릿(T044) 필요
- **US4 (Phase 6)**: Domain 테스트/구현(T057–T060)은 Phase 2 이후 즉시 병렬 가능; T061은 T052 이후, T062는 T044 이후
- **US5 (Phase 7)**: US2(행 표시) 이후. US4와 병렬 가능
- **US6 (Phase 8)**: Domain(T067–T068)은 Phase 2 이후 병렬 가능; UI(T069–T071)는 US5의 `[Manage]`(T064) 이후
- **US7 (Phase 9)**: MVP(Phase 3–8) 완료 후 권장(사용자 지시). 기술적으로는 Phase 2 + T040/T051/T052만 필요
- **Polish (Phase 10)**: 원하는 스토리 완료 후

### Story Completion Order

```text
Setup → Foundational ─┬─ US1 ─ US2 ─ US3 ─┬─ US4(UI) ─┐
                      │                   ├─ US5 ──────┼─ US6(UI) ─ [MVP] ─ US7 ─ Polish
                      └─ US4/US6 Domain ──┘            │
```

### Within Each Story

- 테스트 작성 → 실패 확인 → 구현 → 통과
- Domain → Data(Service) → ViewModel → View → 수동 검증

## Parallel Opportunities

### Phase 2
```text
T008, T009, T010, T011, T012, T013, T014  (Domain 모델 파일 각각)
T016 (price tests)  |  T022 (settings tests)  |  T024, T025, T026, T027 (App 셸 파일)
```

### US1
```text
T030 (placement tests) 와 T032/T033 (창·VM) 병렬
```

### US2
```text
T039 (service tests) | T041 (row VM) | T042 (converters)
```

### US3
```text
T046 (status tests) | T048 (reconnect tests) | T053 (status bar VM)
```

### US4 / US6 Domain (Foundational 직후 언제든)
```text
T057, T059 (session tests) | T067 (watchlist tests)
```

### US7
```text
T073 (DTOs) | T074 (mapper) | T075 (WS abstraction) | T076 (rate limiter) | T083 (secret store)
```

## Implementation Strategy

### MVP First (user direction)

1. Phase 1 → Phase 2: **Provider 교체 지점과 계약 테스트를 먼저 고정**
2. US1 → US2 → US3 (P1): Mock 데이터로 "띄워 두고 믿을 수 있는" 위젯 완성 → **1차 데모 가능**
3. US4, US5 (P2) → US6 (P3): **MVP 완료** (Mock 데이터, DEMO 배지 표시)
4. US7: Finnhub를 레지스트리에 추가 — Domain·ViewModel·View 변경 없이 Provider 폴더 + 등록 + 설정 UI만 추가
5. Polish: README(업체 추가 방법 포함), 성능·장시간 테스트

### Provider swap guarantee

- ViewModel/View는 `MarketDataService`만 알고 `IMarketDataProvider` 구현 타입을 참조하지 않는다(코드 리뷰 체크).
- 새 업체(예: Polygon/Massive 지수용) 추가 절차: `src/StockFloat.Data/Providers/<Vendor>/` 구현 →
  `<Vendor>MarketDataProviderContractTests` 상속 통과 → `ProviderRegistry` 등록 1줄.

### Notes

- [P] = 다른 파일, 미완료 작업 의존 없음
- 각 Checkpoint에서 빌드(경고 0)·테스트 통과 후 커밋
- 실제 시세가 없는 동안 Mock 값은 항상 DEMO로 표시(FR-023a) — 실시간으로 오인되게 하지 않는다
