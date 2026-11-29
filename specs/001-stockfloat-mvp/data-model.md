# Data Model: StockFloat MVP

**Feature**: [spec.md](./spec.md) | **Research**: [research.md](./research.md)

모든 Domain 타입은 `StockFloat.Domain`에 두며 UI·Provider 의존성이 없다. 금액은 `decimal`, 시각은
`DateTimeOffset`을 사용한다.

## Enums

### QuoteDataStatus
| 값 | 의미 | 표시 |
|---|---|---|
| `Live` | Provider가 실시간으로 명시한 최신 데이터 | `LIVE` 또는 표시 없음(기본) |
| `Delayed` | Provider가 지연 데이터로 제공 | `DELAYED` 배지 |
| `Stale` | 장중 60초 이상 미갱신 | 흐린 글자 + `STALE` |
| `Unavailable` | 심볼 미지원 / 데이터 없음 | 값 대신 `N/A` |
| `Error` | 조회·수신 오류, 유효 값 없음 | 값 대신 `ERR` |

### ConnectionState
`Loading` → `Connected` ↔ `Reconnecting` / `Disconnected`, `RateLimited`, `AuthFailed`.
(`MarketClosed`는 연결 상태가 아니라 `MarketSession.Closed`로 표현하고 상태 표시줄이 조합해서 보여 준다.)

### MarketSession
`PreMarket`, `Regular`, `AfterHours`, `Closed`, `Unknown`.

### PriceDirection
`Up`, `Down`, `Flat` — `Change`의 부호로 결정. 표시: `▲ +`, `▼ -`, `■ 0`(보합).

### DisplayMode
`Mini`(기본), `Expanded`.

### CloseBehavior
`HideToTray`(기본), `Exit`.

### InstrumentKind
`Stock`, `Etf`, `Index`.

## Entities

### Instrument (식별자)
| 필드 | 타입 | 규칙 |
|---|---|---|
| Symbol | string | 내부 표준 심볼. 대문자 정규화(`Trim().ToUpperInvariant()`), 1–10자, `^[A-Z0-9.\-]+$` |
| Name | string? | 표시 이름 |
| Kind | InstrumentKind | |

### StockQuote
| 필드 | 타입 | 설명 |
|---|---|---|
| Symbol | string | 내부 티커 |
| Name | string? | 종목명 |
| Price | decimal? | 현재가. 유효 값이 없으면 `null`(0 금지 — FR-017) |
| Change | decimal? | `Price − PreviousClose` |
| ChangePercent | decimal? | `Change / PreviousClose × 100`, PreviousClose가 0/null이면 `null` |
| PreviousClose | decimal? | 전일 종가 |
| Volume | long? | Provider 미제공 시 `null` |
| Currency | string | 기본 `USD` |
| UpdatedAt | DateTimeOffset? | 앱이 수신한 시각 |
| MarketTime | DateTimeOffset? | 거래소 기준 체결/데이터 시각 |
| DataStatus | QuoteDataStatus | R4 규칙으로 평가 |
| ErrorReason | string? | 사용자 표시용 짧은 사유 (예: "Not supported by Finnhub") |

### MarketIndexQuote
| 필드 | 타입 | 설명 |
|---|---|---|
| Symbol | string | 내부 표준 심볼: `IXIC`, `NDX`, `SOX`, `SPX`, `DJI` |
| ProviderSymbol | string? | Provider 외부 심볼 (매핑 없으면 `null` → `Unavailable`) |
| Name | string | 표시명: NASDAQ, NASDAQ 100, SOX, S&P 500, DOW |
| Value / Change / ChangePercent / PreviousClose | decimal? | StockQuote와 동일 규칙 |
| UpdatedAt / MarketTime | DateTimeOffset? | |
| DataStatus | QuoteDataStatus | |
| ShowInMini | bool | 기본: IXIC, SOX = true |
| ShowInExpanded | bool | 기본: 5개 모두 true (DJI는 확장형 전용) |

> 코드에서는 공통 필드를 `Quote` 레코드 하나로 두고 `InstrumentKind`로 구분해도 된다(중복 최소화). 위 두
> 표는 PRD 8절과의 대응을 보여 주기 위한 논리 모델이다.

### WatchlistItem
| 필드 | 타입 | 규칙 |
|---|---|---|
| Id | Guid | 생성 시 부여 |
| Symbol | string | Instrument.Symbol 규칙. 목록 내 **대소문자 무관 유일**(FR-030) |
| DisplayOrder | int | 0부터 연속. 재정렬 시 재번호 |
| IsVisible | bool | 기본 true. false면 두 모드 모두에서 숨김 |
| ShowInMini | bool | 기본 true(기본 4종목) / 사용자 추가 종목은 false |

**Watchlist 규칙** (`Watchlist` 도메인 서비스, 단위 테스트 대상):
- `Add(symbol)`: 정규화 → 형식 검증 → 중복이면 `DuplicateSymbol` 실패 → Provider 검색으로 존재 확인
  (`InvalidSymbol` 실패) → 맨 뒤에 추가.
- `Remove(id)`, `Move(id, newIndex)`, `SetVisible(id, bool)`, `SetShowInMini(id, bool)`.
- `RestoreDefaults()`: SOXL, SOXS, NVDA, AMD(모두 IsVisible, ShowInMini = true)로 교체.
- 최대 30종목(구독·요청 한도 보호 — Assumption).

### UserSettings (persisted)
| 필드 | 타입 | 기본값 |
|---|---|---|
| SchemaVersion | int | 1 |
| AlwaysOnTop | bool | true |
| DisplayMode | DisplayMode | Mini |
| Theme | string | `Dark` (MVP는 Dark만) |
| CloseBehavior | CloseBehavior | HideToTray |
| MarketTimeZoneId | string | `America/New_York` |
| Window.Mini / Window.Expanded | WindowPlacement | null → 주 모니터 우측 상단 |
| Watchlist | WatchlistItem[] | 기본 4종목 |
| Indices | IndexPreference[] (Symbol, ShowInMini) | 기본 |
| ProviderId | string | `mock` (키 없을 때) / `finnhub` |

API Key는 UserSettings에 **포함하지 않는다**(research R8).

### WindowPlacement
`Left`, `Top`, `Width`, `Height`(DIP, double). 검증: Width/Height ≥ 모드별 최소 크기, 유한 수.

### ProviderCapabilities
| 필드 | 타입 | 설명 |
|---|---|---|
| ProviderId / DisplayName | string | `mock`/"Demo data", `finnhub`/"Finnhub" |
| IsMock | bool | true면 UI에 DEMO 배지 상시(FR-023a) |
| IsRealTime | bool | true면 최신 값은 `Live`, 아니면 `Delayed` |
| SupportsStreaming | bool | |
| SupportsVolume | bool | |
| SupportsMarketStatus | bool | |
| SupportedIndexSymbols | IReadOnlySet<string> | 미포함 지수는 `Unavailable` |

### MarketDataEvent (Provider → Service)
- `QuoteUpdated(Symbol, Price, PreviousClose?, Volume?, MarketTime?, ReceivedAt)`
- `SymbolUnsupported(Symbol, Reason)`
- `SymbolError(Symbol, Reason)`
- `ConnectionChanged(ConnectionState, Reason?, RetryAt?)`
- `MarketSessionReported(MarketSession, AsOf)`

## State Transitions

### ConnectionState
```text
Loading ──첫 연결 성공──▶ Connected
Loading/Connected ──끊김──▶ Reconnecting ──성공──▶ Connected (구독 복원 + 스냅샷 보정)
Reconnecting ──백오프 재시도(최대 30s 간격, 무한)──▶ Reconnecting
any ──HTTP 429──▶ RateLimited ──Retry-After 경과──▶ Connected/Reconnecting
any ──401/403──▶ AuthFailed ──(사용자가 키 변경)──▶ Loading
```

### QuoteDataStatus (per symbol, R4)
```text
(none) ──값 수신──▶ Live | Delayed
Live/Delayed ──장중 60s 무갱신──▶ Stale ──값 수신──▶ Live | Delayed
(none) ──오류──▶ Error ;  유효 값 보유 중 오류 ──▶ 값 유지 + Stale(신선도 기준)
any ──미지원 응답 / 매핑 없음──▶ Unavailable
```
