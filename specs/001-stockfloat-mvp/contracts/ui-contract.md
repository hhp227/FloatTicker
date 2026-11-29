# Contract: User interface & invocation

## Command line (`StockFloat.exe`)

| 인수 | 효과 |
|---|---|
| (없음) | 저장된 설정으로 시작. API Key가 없으면 Mock Provider + DEMO 배지 |
| `--provider=mock\|finnhub` | 이번 실행의 Provider 강제 |
| `--mock-scenario=<name>` | Mock 장애 재현: `disconnect`(30초마다 끊김), `ratelimit`, `auth`, `unsupported:<SYM>`, `stall`(갱신 중단 → Stale) |
| `--reset-settings` | 설정을 백업 후 기본값으로 시작 |

단일 인스턴스: 두 번째 실행은 기존 창을 표시하고 종료한다.

## Window layout

```text
Mini (기본, 최소 220×160)                Expanded (최소 300×320)
┌──────────────────────────┐            ┌──────────────────────────────────────┐
│ STOCKFLOAT  DEMO  ⇕ ⚙ × │            │ STOCKFLOAT  DEMO           ⇕  ⚙  ×  │
│ US MARKET      REGULAR   │            │ US MARKET  REGULAR   10:42 ET/00:42 KST│
│ NASDAQ  23,xxx +0.82% ▲  │            │ NASDAQ     23,xxx  +190.1  +0.82% ▲  │
│ SOX      7,xxx +1.25% ▲  │            │ NASDAQ 100 25,xxx  …                 │
│ SOXL   $45.80  +2.15% ▲  │            │ SOX         N/A  Not supported       │
│ SOXS   $52.94  -1.30% ▼  │            │ S&P 500 / DOW …                      │
│ NVDA  $180.20  +1.52% ▲  │            │ WATCHLIST                   [Manage] │
│ AMD   $220.50  +0.85% ▲  │            │ NVDA NVIDIA $180.20 +2.70 +1.52% ▲ — 10:42:05 │
│ ● Connected   09:31 ET   │            │ ● Connected · Finnhub · LIVE  Updated 10:42:05 ET │
└──────────────────────────┘            └──────────────────────────────────────┘
```
(예시 값은 실제 시세가 아니다.)

- 숫자: 고정폭 숫자(tabular figures), 우측 정렬, 천 단위 구분. 가격 소수 2자리, 지수 2자리, 등락률 2자리.
- 방향: 상승 `▲ +`(녹색 계열), 하락 `▼ -`(적색 계열), 보합 `■ 0.00%`(회색). 색상 매핑은 리소스 한 곳에서
  정의(추후 한국식 빨강=상승 옵션 대비).
- 상태 배지: 실시간/지연 구분은 데이터 소스 단위 속성이므로 **헤더에 `LIVE`/`DELAYED` 알약 배지로 항상 1회 표시**한다
  (2026-11-29 위젯형 UI 개편). 행에는 예외 상태만 표시한다: `STALE`(행 흐림), 값 자리에 `N/A`/`ERR`.
  툴팁에 상태·사유·수신 시각·거래소 시각을 표시.
- 레이아웃(개편): 둥근 카드(반경 16) 안에 두 줄 행 — 1줄 `▲ 티커 … 가격`, 2줄 `회사/지수명 … 등락폭 등락률`,
  행 사이 헤어라인 구분선. 확장형 2줄 왼쪽은 `이름 · Vol · 수신 시각 ET`. 헤더 버튼은 마우스를 올리면 진해진다.
- **갱신 시각 표시 규칙(헌법 I 충족)**: 두 모드 모두 상태 표시줄의 `Updated HH:mm:ss ET`는 **현재 화면에 보이는
  시세 중 가장 오래된 `UpdatedAt`** 을 표시한다(가장 최근 값이 아님). 따라서 화면의 모든 시세는 최소한 이 시각
  이후에 갱신된 것이 보장된다. 60초 기준을 넘은 행은 이 계산에서 제외하고 행 자체에 `STALE` 배지를 **미니형에서도**
  표시한다. `N/A`/`ERR` 행도 제외한다. 확장형은 추가로 행별 갱신 시각 열을, 툴팁은 수신 시각·거래소 시각을 보여 준다.
- 상태 표시줄 문구: `Loading…`, `● Connected`, `◌ Reconnecting in Ns`, `⚠ Rate limited – retry HH:mm:ss`,
  `✕ API key invalid`, `◑ Market closed`, `⚠ Settings reset`.

## Keyboard & mouse

| 동작 | 마우스 | 키보드 |
|---|---|---|
| 창 이동 | 제목 영역 드래그 | — |
| 크기 조절 | 우하단 그립 / 가장자리 | — |
| 미니형↔확장형 | `⇕` 버튼 1회 클릭 / 제목 영역 더블클릭 | `Ctrl+M` |
| 항상 위 토글 | 설정 / 트레이 메뉴 | `Ctrl+T` |
| 설정 | `⚙` | `Ctrl+,` |
| 종목 관리 | 확장형 `[Manage]` | `Ctrl+L` |
| 닫기(설정에 따라 숨김/종료) | `×` | `Alt+F4` / `Esc`(숨김) |
| 앱 종료 | 트레이 메뉴 Exit | `Ctrl+Q` |

모든 버튼은 Tab 포커스 이동이 가능하고 AutomationProperties.Name을 갖는다.

## Tray menu

`Show / Hide` · `Always on top ✓` · `Mini / Expanded` · `Settings…` · `Exit`. 트레이 아이콘 좌클릭 = 표시/숨김 토글.
