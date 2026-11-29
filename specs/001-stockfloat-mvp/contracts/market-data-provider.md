# Contract: IMarketDataProvider

**Location**: `src/StockFloat.Domain/Interfaces/IMarketDataProvider.cs`
**Implementations**: `MockMarketDataProvider`, `FinnhubMarketDataProvider` (`src/StockFloat.Data/Providers/`)
**Consumer**: `MarketDataService` (`src/StockFloat.Data/Services/`) — ViewModel은 Provider를 직접 참조하지 않는다(헌법 II).

```csharp
public interface IMarketDataProvider : IAsyncDisposable
{
    ProviderCapabilities Capabilities { get; }

    /// Provider → Service 단방향 이벤트 스트림. 단일 소비자(MarketDataService).
    ChannelReader<MarketDataEvent> Events { get; }

    /// 연결 수립(스트림 + 초기 상태). 실패해도 throw 하지 않고 ConnectionChanged 이벤트로 알린다.
    Task StartAsync(CancellationToken ct);
    Task StopAsync(CancellationToken ct);

    /// 내부 표준 심볼 집합으로 구독을 "대체"한다(멱등). 재연결 시 Provider가 스스로 복원한다.
    Task SetSubscriptionsAsync(IReadOnlyCollection<Instrument> instruments, CancellationToken ct);

    /// 단건 스냅샷(전일 종가 포함). 미지원이면 Result.Unsupported, 오류는 Result.Error — 예외 금지.
    Task<QuoteResult> GetSnapshotAsync(Instrument instrument, CancellationToken ct);

    /// 티커 검색·검증(FR-029/030). 실패 시 빈 목록 + 오류 사유.
    Task<SearchResult> SearchAsync(string query, CancellationToken ct);

    /// Provider가 시장 상태를 지원하지 않으면 null.
    Task<MarketSession?> GetMarketSessionAsync(CancellationToken ct);
}
```

## Behavioral rules (계약 테스트 대상)

| # | 규칙 | 관련 |
|---|---|---|
| C1 | 어떤 공개 메서드도 네트워크/파싱 오류로 예외를 던지지 않는다. 취소(`OperationCanceledException`)만 전파. | FR-022, 헌법 IV |
| C2 | 가격을 알 수 없으면 `QuoteUpdated`를 내보내지 않는다. 0·음수·NaN 가격은 버린다. | FR-017 |
| C3 | `SupportedIndexSymbols`에 없는 지수는 구독 시 즉시 `SymbolUnsupported`를 내보낸다. | US2-4, US7-4 |
| C4 | 연결 끊김 시 `ConnectionChanged(Reconnecting)` 후 백오프(1→30s, 지터) 재연결, 성공 시 현재 구독 전체 재구독 + `Connected`. | FR-020, SC-006 |
| C5 | HTTP 429 → `ConnectionChanged(RateLimited, RetryAt)`; RetryAt 전에는 REST 호출 금지. | FR-021 |
| C6 | 401/403 → `ConnectionChanged(AuthFailed)`; 자동 재시도 금지. | US7-2 |
| C7 | API Key·토큰 포함 URL은 로그·이벤트 Reason에 포함하지 않는다. | 헌법 V, FR-034 |
| C8 | 이벤트 생산은 UI 스레드가 아닌 스레드에서 수행; Channel은 bounded(1024, DropOldest). | 헌법 III |
| C9 | `StopAsync`/`DisposeAsync` 후 모든 소켓·타이머·백그라운드 작업이 종료되고 Channel이 완료된다. | 헌법 IV |
| C10 | `Capabilities.IsMock == true`인 Provider의 값은 UI에서 항상 DEMO로 표시된다. | FR-023a |

## Symbol mapping

`ISymbolMapper` (Provider별 구현): 내부 심볼 ↔ 외부 심볼. 매핑 없음 = 미지원.

| 내부 | Finnhub (검증 필요) | Mock |
|---|---|---|
| IXIC, NDX, SOX, SPX, DJI | 무료 요금제 미지원 가정 → 매핑 없음 | 동일 심볼 |
| 종목/ETF (예: NVDA) | 동일 티커 | 동일 |
