# Implementation Plan: StockFloat MVP — 항상 위 플로팅 미국 시세 모니터

**Branch**: `001-stockfloat-mvp` | **Date**: 2026-11-29 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/001-stockfloat-mvp/spec.md`

**Note**: This template is filled in by the `/speckit-plan` command. See `.specify/templates/plan-template.md` for the execution workflow.

## Summary

Windows 데스크톱에 항상 위에 떠 있는 초경량 시세 위젯을 만든다. 주요 미국 지수 4(+DJI)개와 관심 종목의
가격·등락을 데이터 상태(Live/Delayed/Stale/Unavailable/Error)·갱신 시각과 함께 보여 주며, 미니형/확장형
모드, 시스템 트레이(닫기 동작 선택), 관심 종목 관리, 로컬 설정 저장을 제공한다.

기술 접근: .NET 10 WPF + MVVM(CommunityToolkit.Mvvm). UI와 분리된 Domain(모델·상태 판정·시장 세션 계산)과
Data(Provider·저장소) 계층을 두고, `IMarketDataProvider` 추상화 뒤에서 **Mock Provider로 US1–US6을 먼저
완성**한 뒤 **Finnhub**(종목 WebSocket + REST)를 US7로 연동한다. Provider 이벤트는 백그라운드 Channel로
받아 250ms 배치로만 UI에 반영한다(research R1–R3).

## Technical Context

**Language/Version**: C# 14 / .NET 10 (LTS). App `net10.0-windows`, Domain·Data·Tests `net10.0`. `global.json`으로 SDK 고정 (현재 PC는 preview SDK만 설치 — 안정판 설치 필요, research R11)

**Primary Dependencies**: WPF, CommunityToolkit.Mvvm, Microsoft.Extensions.DependencyInjection, Microsoft.Extensions.Logging.Abstractions, Serilog(+Extensions.Logging, Sinks.File), System.Security.Cryptography.ProtectedData; 트레이는 WinForms `NotifyIcon`(BCL)

**Storage**: JSON 파일 `%LOCALAPPDATA%\StockFloat\settings.json`(원자적 교체 쓰기), API Key는 DPAPI `secrets.bin` (research R7, R8)

**Testing**: xUnit + Microsoft.Extensions.TimeProvider.Testing; Provider 통합 테스트는 가짜 `HttpMessageHandler`와 `IWebSocketConnection` 테스트 더블 사용; UI는 quickstart 수동 체크리스트

**Target Platform**: Windows 10 1903+ / Windows 11, x64, Per-Monitor V2 DPI

**Project Type**: desktop-app (단일 사용자 상주형 위젯)

**Performance Goals**: 시작→창 표시 ≤ 3s, 첫 시세 ≤ 10s, 스트림 변경→화면 ≤ 1s, UI 반영 최대 4회/s, 모드 전환 ≤ 1s (SC-001/003/004)

**Constraints**: 유휴 CPU < 1%, 8시간 실행 메모리 증가 ≤ 20%, UI 스레드에서 네트워크 I/O 금지, Finnhub 무료 한도(REST ≈60회/분 → 자체 예산 30회/분), HTTPS/WSS만, 키 로그 금지

**Scale/Scope**: 사용자 1명, 지수 5 + 관심 종목 최대 30, 화면 4개(메인 창 2모드, 설정, 종목 관리) + 트레이

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| 원칙 | 게이트 | 계획에서의 충족 방법 | 결과 |
|---|---|---|---|
| I. 시세 정확성과 투명성 | 상태·갱신 시각 상시 표시, 실시간/지연 구분, 0/임의 값 금지, ET 기준 세션 | `QuoteDataStatus` + `QuoteStatusEvaluator`(R4), nullable 가격(C2), `MarketSessionCalculator`+휴장일 규칙(R5), ▲▼·부호(ui-contract), 지수 ETF 대체 금지(R1) | ✅ |
| II. Provider 독립성 | 추상화 경유, 심볼 매핑 분리, Mock 우선·식별 가능, 계층 분리 | `IMarketDataProvider`·`ISymbolMapper`(contract), Mock `IsMock`→DEMO(FR-023a), Domain/Data/App 분리 | ✅ |
| III. 초경량·저부하 | UI 스레드 I/O 금지, 변경분만 갱신, rate limit, 장 마감 후 감속 | Channel + 250ms 배치(R3), 동일 값 무시, 토큰 버킷 30회/분, Closed 세션 REST 주기 5분, 단일 5s 타이머 | ✅ |
| IV. 장시간 안정성 | 예외로 종료 금지, 백오프 재연결·구독 복원, 누수 방지, 종료 정리 | 계약 C1/C4/C9, R6, `IAsyncDisposable`·`CancellationToken`, 전역 예외 처리기 로깅, 8시간 런 테스트(quickstart §7) | ✅ |
| V. 비밀 정보 보호 | 키 하드코딩·커밋 금지, 로그 금지, HTTPS/WSS | 환경 변수/DPAPI(R8), settings.json에 키 없음, 로그 마스킹, `.gitignore`에 로컬 파일 | ✅ |
| VI. 단순성·MVP 범위 | 제외 기능 미착수, 의존성 최소, 작은 단위 | Rx/NodaTime/SQLite/서드파티 트레이 기각, Composite Provider 보류, US 단위 증분, README 기록 | ✅ (구조 1건 아래 정당화) |
| 품질 게이트 | 빌드 경고 해결, 필수 단위 테스트, 통합 테스트, 수동 체크리스트 | `-warnaserror`, Domain.Tests(등락·매핑·상태·세션·중복·직렬화), Data.Tests(REST 오류·WS 재연결·429·매핑·저장), quickstart §3–7 | ✅ |

**Post-design re-check (Phase 1 이후)**: data-model·contracts가 위 표의 수단을 모두 구체화했으며 새 위반 없음. ✅

## Project Structure

### Documentation (this feature)

```text
specs/001-stockfloat-mvp/
├── plan.md              # This file
├── research.md          # Phase 0 output
├── data-model.md        # Phase 1 output
├── quickstart.md        # Phase 1 output
├── contracts/
│   ├── market-data-provider.md
│   ├── settings-file.md
│   └── ui-contract.md
├── checklists/requirements.md
└── tasks.md             # Phase 2 output (/speckit-tasks)
```

### Source Code (repository root)

```text
StockFloat.slnx
global.json
Directory.Build.props          # Nullable, TreatWarningsAsErrors, LangVersion, 공통 분석기
.gitignore                     # bin/obj, *.user, .claude/settings.local.json, 로컬 비밀 파일
README.md

src/
├── StockFloat.Domain/                 # net10.0, 외부 의존성 없음(Logging.Abstractions 제외)
│   ├── Models/                        # Instrument, Quote(StockQuote/MarketIndexQuote), WatchlistItem, UserSettings, WindowPlacement, ProviderCapabilities, MarketDataEvent
│   ├── Enums/                         # QuoteDataStatus, ConnectionState, MarketSession, DisplayMode, CloseBehavior, InstrumentKind, PriceDirection
│   ├── Interfaces/                    # IMarketDataProvider, ISymbolMapper, ISettingsStore, ISecretStore
│   └── Services/                      # QuoteStatusEvaluator, PriceChangeCalculator, MarketSessionCalculator, UsMarketHolidayCalendar, Watchlist, WindowPlacementPolicy
├── StockFloat.Data/                   # net10.0
│   ├── Providers/
│   │   ├── Mock/                      # MockMarketDataProvider, MockScenario
│   │   └── Finnhub/                   # FinnhubMarketDataProvider, FinnhubRestClient, FinnhubStreamClient, FinnhubSymbolMapper, Dtos/
│   ├── Networking/                    # IWebSocketConnection(+ClientWebSocket 구현), ReconnectPolicy, RateLimiter
│   ├── Persistence/                   # JsonSettingsStore, DpapiSecretStore, SettingsJsonContext
│   └── Services/                      # MarketDataService (구독 관리, 코얼레싱, 상태 평가, 세션 폴링)
└── StockFloat.App/                    # net10.0-windows, WPF + UseWindowsForms(NotifyIcon)
    ├── App.xaml(.cs)                  # DI 구성, Serilog, 단일 인스턴스, 전역 예외 처리, 명령줄 파싱
    ├── Views/                         # MainWindow(Mini/Expanded 템플릿), SettingsWindow, WatchlistManagerWindow
    ├── ViewModels/                    # MainViewModel, QuoteRowViewModel, StatusBarViewModel, SettingsViewModel, WatchlistManagerViewModel
    ├── Services/                      # TrayIconService, WindowPlacementService, UiDispatcher
    └── Resources/                     # DarkTheme.xaml, Converters, app.manifest(PerMonitorV2), 아이콘

tests/
├── StockFloat.Domain.Tests/           # 상태 판정, 등락 계산, 세션·휴장일·DST, Watchlist 규칙, WindowPlacementPolicy
└── StockFloat.Data.Tests/             # 설정 직렬화·손상 복구, Mock 시나리오, Finnhub REST 매핑/오류/429/401, WS 재연결·구독 복원, MarketDataService 코얼레싱
```

**Structure Decision**: PRD 6.2의 4개 src 프로젝트 중 `Infrastructure`를 `Data`에 합쳐 **3개 src + 2개 test**
프로젝트로 구성한다. Domain을 별도 프로젝트로 두어 UI·Provider 의존을 컴파일러가 막게 하고(헌법 II),
Domain·Data 테스트를 Windows 없이도(WSL) 실행할 수 있게 한다. Persistence·Logging 설정은 규모가 작아
별도 프로젝트로 나눌 실익이 없다.

## Implementation Increments (→ /speckit-tasks 입력)

| 순서 | 단위 | 스토리 | 완료 조건 |
|---|---|---|---|
| 0 | 솔루션·공통 설정·DI·Serilog·다크 테마·Domain 모델·Mock Provider | 기반 | 빌드 경고 0, 빈 창 실행 |
| 1 | 플로팅 창(항상 위, 드래그, 크기, 위치 복원·화면 밖 보정) + 트레이·닫기 동작 | US1 | quickstart §3-1~3, 6 |
| 2 | 지수·종목 행, 자동 갱신(코얼레싱), 방향 표시 | US2 | quickstart §3-4 |
| 3 | 상태 판정·연결 상태·재연결(Mock 시나리오) | US3 | quickstart §4 |
| 4 | 시장 세션 계산·표시 | US4 | §6 테스트 통과 |
| 5 | 미니/확장 모드 + 키보드 | US5 | §3-5 |
| 6 | 관심 종목 관리 | US6 | §3-7~9 |
| 7 | Finnhub Provider + API Key 입력/DPAPI + 심볼 검증 | US7 | §5 |
| 8 | 8시간 런, README(설계 결정·실행 방법) | 마감 | §7, SC-007/008 |

## Complexity Tracking

| Violation | Why Needed | Simpler Alternative Rejected Because |
|-----------|------------|-------------------------------------|
| 3개 src 프로젝트(단일 WPF 프로젝트 대신) | 헌법 II가 Domain·Provider와 UI 분리를 요구, Domain/Data 테스트를 UI 없이 실행 | 단일 프로젝트 + 폴더 분리는 의존 방향을 강제하지 못하고 테스트가 WPF 대상 프레임워크에 묶임 |
| WinForms 참조(`UseWindowsForms`) | WPF에 트레이 API가 없음(FR-006) | 서드파티 트레이 패키지는 의존성 추가; 직접 Shell_NotifyIcon P/Invoke는 코드량·위험 증가 |
