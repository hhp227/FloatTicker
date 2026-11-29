# Quickstart & Validation Guide: StockFloat MVP

**Feature**: [spec.md](./spec.md) · **Contracts**: [contracts/](./contracts/) · **Model**: [data-model.md](./data-model.md)

## 1. Prerequisites

- Windows 10 (1903+) 또는 Windows 11
- .NET 10 SDK 안정판 (`dotnet --list-sdks`로 확인; 현재 PC에는 `10.0.200-preview`만 있음 → 안정판 설치 권장,
  저장소 `global.json`이 버전을 고정)
- (US7 전용) Finnhub 무료 계정 API Key

WSL에서 작업하는 경우 Windows SDK를 사용한다: `"/mnt/c/Program Files/dotnet/dotnet.exe"` (WPF는 Windows에서만 실행 가능).

## 2. Build & test

```powershell
dotnet restore StockFloat.slnx
dotnet build StockFloat.slnx -warnaserror
dotnet test  StockFloat.slnx
```

Expected: 빌드 경고 0, 모든 테스트 통과(헌법 품질 게이트).

## 3. Run with demo data (US1–US6)

```powershell
dotnet run --project src/StockFloat.App
```

| # | 확인 | 기대 결과 | Spec |
|---|---|---|---|
| 1 | 첫 실행 | 3초 내 주 모니터 우측 상단에 미니형 창, `DEMO` 배지, 항상 위 켜짐 | US1-1, FR-023a, SC-001 |
| 2 | 다른 앱 클릭 | 창이 계속 위에 있음; `Ctrl+T` 후에는 뒤로 감 | US1-2/3 |
| 3 | 이동·크기 변경 후 트레이 Exit → 재실행 | 같은 위치·크기·모드 | US1-4, SC-009 |
| 4 | 지수·종목 행 | NASDAQ/SOX + SOXL/SOXS/NVDA/AMD, 부호·▲▼ 표시, 값이 자동 갱신 | US2-1~3 |
| 5 | `⇕` 또는 `Ctrl+M` | 확장형: 5개 지수, 갱신 시각, Manage | US5-1/2, SC-003 |
| 6 | `×` 클릭 | 트레이로 숨김; 설정에서 Exit로 변경 후 `×` → 종료 | US1-6/7 |
| 7 | Manage에서 `amd` 추가 | 중복 거부 | US6-3 |
| 8 | `ZZZZZZ` 추가 | 유효하지 않은 티커 안내 | US6-2 |
| 9 | 순서 변경·숨김·기본 복원 → 재실행 | 변경 유지 / 복원 시 4종목 | US6-4/5 |

## 4. Failure scenarios (US3, Edge Cases)

```powershell
dotnet run --project src/StockFloat.App -- --mock-scenario=disconnect
dotnet run --project src/StockFloat.App -- --mock-scenario=stall
dotnet run --project src/StockFloat.App -- --mock-scenario=ratelimit
dotnet run --project src/StockFloat.App -- --mock-scenario=auth
dotnet run --project src/StockFloat.App -- --mock-scenario=unsupported:SOX
```

| 시나리오 | 기대 결과 |
|---|---|
| disconnect | `Reconnecting in Ns` → 30초 내 `Connected`, 모든 행 갱신 재개 (SC-006) |
| stall | 장중 시각 기준 60초 후 행이 `STALE`, 값은 유지 (US3-3) |
| ratelimit | `Rate limited – retry …` 표시, 이후 자동 재개 |
| auth | `API key invalid`, 앱 유지, 재시도 폭주 없음(로그로 확인) |
| unsupported:SOX | SOX 행만 `N/A`, 나머지 정상 (US2-4) |
| settings.json에 임의 문자열 기록 후 실행 | 기본값으로 시작 + `Settings reset`, 손상 파일 백업 존재 |
| 저장된 위치를 화면 밖 값(예: left=-5000)으로 수정 후 실행 | 창이 보이는 화면 안에 표시 (US1-5) |

## 5. Real data (US7)

```powershell
$env:STOCKFLOAT_FINNHUB_API_KEY = "<your key>"   # 또는 설정 화면에서 입력 (DPAPI 저장)
dotnet run --project src/StockFloat.App -- --provider=finnhub
```

1. **심볼·권한 검증(필수, research R1/R2)**: 정규장 시간에 SOXL/SOXS/NVDA/AMD가 실시간 갱신되는지,
   IXIC/NDX/SOX/SPX/DJI가 `N/A`인지(또는 지원되는지) 확인하고 결과를 research.md에 기록한다.
2. `DEMO` 배지가 사라지고 상태 표시줄에 `Finnhub`가 표시된다 (US7-1).
3. 잘못된 키 입력 → `API key invalid` (US7-2).
4. Wi-Fi 끄기 → 켜기: 30초 내 재연결 (US7-5).
5. `%LOCALAPPDATA%\StockFloat\logs\`와 `settings.json`에서 키 문자열을 검색 → 0건 (US7-6, SC-005 보조).

## 6. Market session check (US4)

`dotnet test --filter Category=MarketSession` — 서머타임 전환일(3월 둘째 일요일 직후 월요일, 11월 첫째
일요일 직후 월요일), Good Friday, Juneteenth, 추수감사절 다음 날 조기 마감, 주말 케이스가 포함되어야 한다
(SC-010). 수동: Windows 시간대를 서울로 둔 상태에서 ET 09:30 전후 상태 전환 확인.

## 7. Long-run check (SC-007, SC-008)

Mock 모드로 8시간 실행하며 작업 관리자/`dotnet-counters`로 Working Set과 CPU를 1시간·8시간 시점에 기록한다.
기대: 8시간 시점 메모리 증가 ≤ 20%, 유휴 CPU 평균 < 1%, 비정상 종료 0회.
