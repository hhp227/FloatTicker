# Phase 0 Research: StockFloat MVP

**Feature**: [spec.md](./spec.md) | **Plan**: [plan.md](./plan.md) | **Date**: 2026-11-29

> 외부 데이터 제공 업체의 요금제·엔드포인트·제공 범위는 자주 바뀐다. 아래 R1·R2의 업체 관련 사실은
> 조사 시점의 지식에 기반하므로, User Story 7 착수 시 **심볼·권한 검증 태스크**(PRD 7절, quickstart
> §5)로 반드시 재확인한다. 검증 결과가 다르면 이 문서를 갱신한다.

## R1. 실제 시세 데이터 소스 선정 (US7, FR-023)

**Decision**: 첫 실제 Provider로 **Finnhub**를 연동한다. 종목은 WebSocket(trade 스트림) +
REST(`/quote`)로, 지수는 Finnhub 무료 요금제에서 제공되지 않으면 `Unavailable`("미지원")로 표시한다.
지수까지 단일 업체로 완전히 지원해야 할 때의 후보는 **Polygon.io(Massive) Indices 요금제**로 기록하고,
Provider 추상화(R3)로 추후 추가한다.

**Rationale**:

| 기준 (PRD 7절) | Finnhub | Polygon.io (Massive) | Twelve Data | Alpaca |
|---|---|---|---|---|
| 개별 종목 실시간 | 무료 WebSocket trade 스트림 | 유료(하위 요금제는 15분 지연) | 유료 요금제 | 무료 IEX 실시간(일부 거래소 체결만), SIP는 유료 |
| WebSocket | O | O (유료) | 유료 요금제 | O |
| IXIC/NDX/SOX/SPX/DJI | 무료 미제공(유료) | Indices 요금제에서 대부분 제공 | 일부 요금제 | 미제공 |
| 무료 요청 제한 | 약 60회/분 | 약 5회/분 | 약 8회/분 | 넉넉함 |
| 시장 상태 API | `stock/market-status`, `market-holiday` | O | 일부 | `clock`, `calendar` |
| 티커 검색 | `search` | O | O | 자산 목록 |

- 개인 사용자가 **비용 없이 바로** 시작할 수 있으며 종목 실시간 스트림 + 검색 + 시장 상태를 한 곳에서
  얻을 수 있는 업체가 Finnhub다.
- 지수는 어느 무료 업체도 실시간으로 안정 제공하지 않는다. 지수를 ETF(QQQ, SOXX 등)로 대체 표시하는
  것은 헌법 원칙 I(임의 데이터 금지)에 어긋나므로 하지 않고, 미지원으로 정직하게 표시한다(spec
  US2-시나리오 4, US7-시나리오 4).

**Alternatives considered**:
- Polygon.io(Massive): 지수 커버리지가 가장 좋지만 유료이며 하위 요금제는 지연 데이터. 후속 Provider 후보.
- Alpaca: 무료 실시간이지만 IEX 단일 거래소 체결이라 가격 대표성이 낮고 지수 미제공.
- Twelve Data: 무료 요청 한도가 작아 7개 이상 종목 폴링에 불리.
- 지수·종목을 업체별로 라우팅하는 Composite Provider: 유용하지만 MVP에서는 YAGNI(헌법 VI). 인터페이스만
  이를 막지 않도록 설계한다.

## R2. Finnhub 연동 세부 (US7)

**Decision**:
- REST: `https://finnhub.io/api/v1/` — `quote`(c, d, dp, pc, t), `search`(티커 검색·검증),
  `stock/market-status?exchange=US`, `stock/market-holiday?exchange=US`. 인증은 `X-Finnhub-Token`
  헤더로 보내 URL에 키가 남지 않게 한다.
- WebSocket: `wss://ws.finnhub.io?token=…` — `{"type":"subscribe","symbol":"NVDA"}` 메시지, `trade`
  메시지의 가격(p)·시각(t, ms)을 받는다. 연결 URL에 토큰이 들어가므로 **URL은 절대 로그에 남기지
  않는다**(헌법 V).
- 등락폭/등락률: 시작 시와 하루 1회 REST `quote`로 전일 종가(pc)를 얻고, trade 가격으로
  `Change = p − pc`, `ChangePercent = Change / pc × 100`을 계산한다.
- 거래량: trade 메시지는 체결 단위 거래량뿐이고 `quote`에 일 거래량이 없으므로 **Volume = null**
  ("—" 표시). 누적 합산은 정확성을 보장할 수 없어 하지 않는다.
- 실시간 여부: Provider 메타데이터(`IsRealTime`)는 설정값으로 두고 기본 `true`(trade 스트림)로 하되,
  검증 태스크에서 확인한다. REST 폴링으로만 얻은 값은 `Delayed`가 아니라 수신 시각 기준 신선도로 판정한다.
- Rate limit: HTTP 429 수신 시 `RateLimited` 상태로 전환하고 `Retry-After`(없으면 60초) 동안 REST 요청을
  멈춘다. 평시 REST 예산은 분당 30회 이하로 제한한다(토큰 버킷).
- 인증 실패: HTTP 401/403 또는 WS 인증 오류 시 `AuthFailed`로 전환하고 **자동 재시도하지 않는다**
  (사용자가 키를 바꾸면 재연결).

**Verification status (2026-11-29, tasks T072)**: 유효한 키가 없어 부분 검증만 수행했다. 실제 서버에 더미 키로
접속한 결과 WebSocket 핸드셰이크가 HTTP 401로 거부되고 REST `/quote`도 401을 반환해, 둘 다 `AuthFailed`로 처리되고
재시도하지 않음을 확인했다. 로그에 키 문자열은 남지 않았다. **미검증**: 유효 키에서의 trade 스트림 실시간 여부,
`stock/market-status` 응답 형식, 지수 심볼 제공 여부, 429 응답 형식 → 사용자가 키를 발급한 뒤 quickstart §5로 확인한다.

**Alternatives considered**: REST 폴링만 사용 — 요청 제한과 지연 때문에 기각. 스트림만 사용 — 전일
종가를 얻을 수 없어 등락률 계산 불가.

## R3. Provider 추상화와 데이터 흐름 (헌법 II, III)

**Decision**: `IMarketDataProvider`(Domain)가 `Capabilities`, `StartAsync/StopAsync`,
`SubscribeAsync/UnsubscribeAsync`, 스냅샷 조회, 검색, 시장 상태 조회를 노출하고, 업데이트는
`IAsyncEnumerable` 대신 **`Channel<MarketDataEvent>`** 로 내보낸다. `MarketDataService`가 이를 백그라운드
에서 소비하여 심볼별 최신 값으로 합치고(coalescing), **250ms 간격으로 묶어** UI 스레드에 한 번만
반영한다. 값이 같으면 PropertyChanged를 발생시키지 않는다.

**Rationale**: WebSocket 메시지가 초당 수십 건이어도 UI 갱신은 최대 4회/초로 제한되어 CPU를 낮게
유지한다(SC-008). Channel은 BCL에 포함되어 추가 의존성이 없다.

**Alternatives considered**: Rx(System.Reactive) — 강력하지만 새 의존성·학습 비용(헌법 VI). 이벤트
(`event EventHandler`) 직접 사용 — 스레드 전환·구독 해제 누락으로 누수 위험(헌법 IV).

## R4. 데이터 상태·신선도 판정 (FR-014~018)

**Decision**: 순수 함수 `QuoteStatusEvaluator.Evaluate(lastUpdate, providerIsRealTime, session, now,
lastError)`를 Domain에 둔다. 규칙:
1. 오류가 있고 유효 값이 한 번도 없으면 `Error`; 심볼 미지원이면 `Unavailable`.
2. 세션이 `Regular/PreMarket/AfterHours`이고 `now − lastUpdate ≥ 60s`면 `Stale`.
3. 세션이 `Closed`면 `Stale`로 바꾸지 않고 원래 상태를 유지하며, 연결 상태 표시줄에 "Market closed"를 표시.
4. 그 외 Provider가 실시간이면 `Live`, 아니면 `Delayed`.

평가는 단일 `PeriodicTimer`(5초)로 수행한다. 시각은 .NET `TimeProvider`를 주입해 테스트한다.

## R5. 미국 시장 상태 계산 (FR-024, FR-025)

**Decision**: Domain의 `MarketSessionCalculator`가 `TimeProvider`와 `TimeZoneInfo`
("America/New_York", 실패 시 "Eastern Standard Time" 폴백)로 현지 시각을 구하고, 규칙 기반
`UsMarketHolidayCalendar`로 휴장일(New Year's, MLK, Presidents', Good Friday, Memorial, Juneteenth,
Independence, Labor, Thanksgiving, Christmas — 주말 대체 규칙 포함)과 조기 마감(13:00 ET: 독립기념일
전날, 추수감사절 다음 날, 크리스마스 이브)을 계산한다. Provider가 시장 상태를 주면 이를 우선 사용하고,
Provider 실패 시 계산값으로 대체한다. Provider 값과 계산값이 모두 없으면 `Unknown`.

**Rationale**: 오프라인·Mock 모드에서도 정확해야 하며(SC-010), 규칙 기반이라 단위 테스트가 쉽다.
Good Friday는 부활절 계산(Anonymous Gregorian algorithm)으로 구한다.

**Alternatives considered**: 휴장일 하드코딩 JSON — 매년 갱신 필요. NodaTime — 기능 충분하나 BCL로
충분하므로 기각(헌법 VI).

## R6. 재연결 전략 (FR-020, SC-006)

**Decision**: 지수 백오프 1s → 2s → 4s → 8s → 16s → 최대 30s, ±20% 지터. 재연결 성공 시 현재
구독 집합 전체를 재구독하고 REST 스냅샷으로 값을 즉시 보정한다. `NetworkChange.NetworkAvailabilityChanged`
와 시스템 재개(`SystemEvents.PowerModeChanged`) 시 백오프를 리셋하고 즉시 재시도한다. 수신이 없는 상태로
장중 60초가 지나면(WS ping 실패 포함) 연결을 끊고 재연결한다.

## R7. 로컬 저장 (FR-004, FR-032)

**Decision**: JSON(`System.Text.Json`, 소스 생성기) 단일 파일
`%LOCALAPPDATA%\StockFloat\settings.json`. 쓰기는 임시 파일 작성 후 교체(`File.Replace`)로 원자성을
확보하고, 변경 후 500ms 디바운스로 저장한다. 역직렬화 실패 시 손상 파일을 `settings.corrupt-<timestamp>.json`
으로 보관하고 기본값으로 시작한 뒤 사용자에게 알린다. 스키마에는 `schemaVersion`을 둔다.

**Alternatives considered**: SQLite — 설정·관심 종목 수십 건 수준에는 과함(헌법 VI).

## R8. API Key 보관 (헌법 V, FR-023b, FR-034)

**Decision**: 우선순위 1) 환경 변수 `STOCKFLOAT_FINNHUB_API_KEY`(개발용), 2) 사용자가 설정 화면에서
입력한 키를 Windows DPAPI(`ProtectedData`, CurrentUser 범위)로 암호화해 `%LOCALAPPDATA%\StockFloat\secrets.bin`
에 저장. settings.json에는 키를 저장하지 않는다. Serilog에는 토큰·`token=` 쿼리를 마스킹하는
Enricher/destructuring 정책을 둔다.

**Alternatives considered**: .NET User Secrets — 개발 전용이며 WPF 실행 시 구성 부담이 있어 환경 변수로
대체. Windows Credential Manager — P/Invoke 필요, DPAPI로 충분.

## R9. 시스템 트레이 (FR-006~006b)

**Decision**: WPF에 트레이 API가 없으므로 `System.Windows.Forms.NotifyIcon`을 사용한다(`UseWindowsForms`
활성화, 외부 패키지 없음). 메뉴: Show/Hide, Always on top 토글, Exit. 닫기 버튼은 설정
`CloseBehavior`(`HideToTray` 기본 / `Exit`)에 따른다. 숨김 중에도 시세 수신은 유지하되 UI 반영은
건너뛰고, 다시 표시될 때 최신 스냅샷을 한 번에 반영한다.

**Alternatives considered**: H.NotifyIcon.Wpf — WPF 친화적이지만 서드파티 의존성 추가(헌법 VI).

## R10. 창 동작 (FR-001~005)

**Decision**: `WindowStyle=None`, `AllowsTransparency=False`(성능), `ResizeMode=CanResizeWithGrip`,
`Topmost` 바인딩, 제목 영역 `MouseLeftButtonDown → DragMove()`. 위치 복원 시 저장된 사각형이
`System.Windows.Forms.Screen.AllScreens`의 작업 영역과 최소 48×48 DIP 이상 겹치지 않으면 주 모니터 우측
상단으로 이동한다(순수 함수 `WindowPlacementPolicy`로 분리해 단위 테스트). Per-Monitor V2 DPI 인식을
app.manifest에 선언한다. 최소 크기는 미니형 220×160, 확장형 300×320 DIP.

## R11. 기술 스택 버전

**Decision**: .NET 10(LTS) `net10.0-windows`(App) / `net10.0`(Domain, Data, Tests). 개발 PC에는 현재
`10.0.200-preview` SDK만 설치되어 있으므로 **안정판 .NET 10 SDK 설치를 권장**하고 `global.json`으로
고정한다. 패키지: CommunityToolkit.Mvvm, Microsoft.Extensions.DependencyInjection,
Microsoft.Extensions.Logging.Abstractions(Domain/Data), Serilog + Serilog.Extensions.Logging +
Serilog.Sinks.File(App), System.Security.Cryptography.ProtectedData(Data), xUnit +
Microsoft.Extensions.TimeProvider.Testing(Tests). 버전은 프로젝트 생성 시점의 최신 안정판으로 고정한다.

## R12. Mock Provider (헌법 II, FR-023a)

**Decision**: `MockMarketDataProvider`는 고정 시드의 랜덤 워크로 지수·종목 값을 생성하고, Capabilities에
`IsMock = true`를 노출해 UI가 "DEMO" 배지를 항상 표시한다. 개발·검증용으로 시나리오 플래그
(`--mock-scenario=disconnect|ratelimit|auth|unsupported:SOX|stall`)를 지원하여 US3·Edge Case를 실제
네트워크 없이 재현한다. 운영 빌드에서도 Mock은 API Key 미입력 시 기본 Provider로 사용된다.

## R13. 렌더링 모드 (구현 중 측정, 헌법 III)

**Decision**: `RenderOptions.ProcessRenderMode = SoftwareOnly`.

**Rationale**: 2026-11-29 개발 PC(16 코어) Release 빌드, Mock 모드 측정:

| 모드 | Working Set | Private | CPU (30초 평균, 단일 코어 기준 / 전체) |
|---|---|---|---|
| 하드웨어(기본) | 363 MB | 280 MB | 2.29 % / 0.14 % |
| 소프트웨어 | 140 MB | 68 MB | 1.77 % / 0.11 % |

텍스트 위주의 작은 창이라 GPU 가속 이점이 없고, GPU 드라이버가 약 210 MB를 점유했다. 시간에 따른 메모리 증가는
두 모드 모두 없었다(20초 간격 4회 샘플, ±10 MB). GC gen0 예산 축소는 효과가 없어 원인이 아님을 확인했다.

**Alternatives considered**: 하드웨어 렌더링 유지 — 메모리 2.6배.

## R14. 미니 차트 데이터 정책 (US8)

**Decision**: 분 단위 1점(해당 분의 마지막 가격), 거래일 경계는 04:00 ET. 이력은 메모리에만 두고, 공급자가
`IIntradayHistorySource`를 구현할 때만 당일 이력을 미리 채운다. Finnhub 무료 요금제는 당일 캔들을 제공하지 않는 것으로
가정해 구현하지 않는다(재시작 후에는 "since HH:mm ET"부터 다시 수집). Mock은 데모 이력을 제공한다(DEMO 배지 동반).

**Measurement** (Release, Mock, 확장형 + 카드 2 + 행 9개): CPU 단일 코어 3.54 % / 전체 0.22 %, Working Set 149 MB
(차트 전 1.77 % / 0.11 %, 140 MB). Mock은 매초 모든 종목을 갱신하므로 실제 데이터에서는 더 낮다.
