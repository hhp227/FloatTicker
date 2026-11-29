<!--
Sync Impact Report
- Version change: (template) → 1.0.0
- Modified principles: N/A (initial ratification)
- Added principles:
  I. 시세 정확성과 투명성 (NON-NEGOTIABLE)
  II. Provider 독립성
  III. 초경량·저부하 동작
  IV. 장시간 실행 안정성
  V. 비밀 정보 보호
  VI. 단순성과 MVP 범위 준수
- Added sections: 기술 제약, 개발 워크플로 및 품질 게이트, Governance
- Removed sections: none
- Templates:
  ✅ .specify/templates/plan-template.md — "Constitution Check" gates are derived from this file; no edit needed
  ✅ .specify/templates/spec-template.md — no mandatory-section conflict
  ✅ .specify/templates/tasks-template.md — template marks tests OPTIONAL; this constitution
     makes domain-logic unit tests mandatory (see 품질 게이트). Generated tasks MUST include them.
  ⚠ README.md — not yet created; MUST record design decisions and run instructions (Principle VI)
- Deferred TODOs: none
- Note: product name follows PRD.md ("StockFloat"); repository directory is "FloatTicker".
-->

# StockFloat Constitution

## Core Principles

### I. 시세 정확성과 투명성 (NON-NEGOTIABLE)

- 표시되는 모든 시세(지수·종목)는 데이터 상태(`Live` / `Delayed` / `Stale` / `Unavailable` /
  `Error`)와 마지막 갱신 시각을 함께 MUST 표시한다.
- 실시간 데이터와 지연 데이터는 UI에서 MUST 구분되어야 하며, 지연 데이터를 실시간처럼 표시해서는
  안 된다.
- API 오류, 미지원 심볼, 데이터 누락 시 0 또는 임의의 가격으로 대체하는 것을 MUST NOT 한다.
  마지막 정상 데이터는 유지하되 `Stale` 상태로 표시한다.
- 데이터 수신 시각(`UpdatedAt`)과 거래소 기준 시각(`MarketTime`)은 MUST 별도 필드로 다룬다.
- 시장 상태는 `America/New_York` 기준으로 계산하며, 서머타임·주말·미국 거래소 휴장일을 MUST
  반영한다.
- 상승/하락은 색상만으로 구분하지 않고 부호와 ▲/▼를 MUST 함께 표시한다.

근거: 제품의 최우선 가치는 "작고, 빠르고, 정확한 시세 표시"이며, 잘못되거나 출처가 불분명한 시세는
사용자의 투자 판단을 그르친다.

### II. Provider 독립성

- 모든 시세 수신은 `IMarketDataProvider` 추상화를 통해서만 MUST 이루어진다. ViewModel·View는
  특정 Provider의 DTO나 SDK에 직접 의존해서는 안 된다.
- 내부 표준 심볼과 Provider별 외부 심볼은 MUST 분리하여 매핑한다.
- 실제 Provider가 확정되기 전에는 Mock Provider로 UI 및 흐름을 개발한다. Mock 데이터는 MUST
  Mock임을 식별할 수 있어야 하며 운영 빌드에서 실제 시세로 오인되게 표시해서는 안 된다.
- Domain 모델과 Provider 구현은 UI 코드와 MUST 분리된 계층(또는 프로젝트)에 둔다.

근거: Provider의 요금제·라이선스·지수 지원 여부가 불확실하므로, 교체 비용을 최소화해야 한다.

### III. 초경량·저부하 동작

- 유휴 상태에서 CPU 사용량을 최소화하고, 불필요한 타이머·폴링을 두지 않는다.
- 시세 변경 시 해당 행 또는 필드만 갱신하며, 동일 값에 대한 UI 업데이트를 SHOULD 생략한다.
- WebSocket 메시지 처리 및 네트워크 I/O는 UI 스레드에서 MUST NOT 수행한다. UI 반영만
  Dispatcher를 통해 마샬링한다.
- 스트리밍을 우선 사용하고, 미지원 데이터만 REST 폴링으로 보완한다. Rate limit을 MUST 준수하며,
  장 마감 후에는 갱신 빈도를 낮춘다.
- 숫자 변경 시 과도한 애니메이션을 사용하지 않는다.

근거: 사용자가 다른 작업을 하는 동안 항상 떠 있는 위젯이므로 시스템 자원을 방해해서는 안 된다.

### IV. 장시간 실행 안정성

- API·네트워크 오류로 앱이 MUST NOT 종료된다. 모든 백그라운드 작업은 예외를 포착하고 로깅한다.
- 연결 끊김을 감지하면 백오프를 적용해 자동 재연결하고, 재연결 시 기존 구독을 MUST 복원한다.
- 마지막 정상 데이터와 현재 연결 상태(로딩, 연결됨, 재연결 중, Rate limit, 인증 실패 등)를
  구분하여 사용자에게 표시한다.
- 이벤트 구독·타이머·`IDisposable` 리소스는 수명주기에 맞게 해제하여 메모리 누수를 MUST 방지한다.
- 앱 종료 시 네트워크 연결과 백그라운드 작업을 `CancellationToken`으로 정리한다.

근거: 하루 종일 실행되는 상주형 앱이므로 안정성이 곧 사용성이다.

### V. 비밀 정보 보호

- API Key 및 인증 정보는 소스 코드에 하드코딩하거나 Git에 커밋하는 것을 MUST NOT 한다.
  개발 환경에서는 User Secrets 또는 환경 변수를 사용한다.
- 로그에 API Key, 토큰, 인증 헤더를 MUST NOT 기록한다.
- 외부 통신은 HTTPS/WSS만 MUST 사용한다.
- Provider 약관과 데이터 재배포 제한을 준수한다.

근거: 개인용 데스크톱 앱도 저장소·로그·배포 패키지를 통해 키가 유출될 수 있다.

### VI. 단순성과 MVP 범위 준수

- PRD의 MVP 범위(플로팅 창, 지수·관심 종목 표시, 자동 갱신, 상태 표시, 설정 저장, 다크 테마)를
  우선 구현한다. MVP 제외 기능(차트, 기술 지표, AI 분석, 뉴스, 자동 매매 등)은 명시적 승인 없이
  착수하지 않는다.
- 불필요한 라이브러리와 과도한 추상화를 피한다(YAGNI). 새 의존성이나 계층 추가는 plan의
  Complexity Tracking에 정당화해야 한다.
- 기능은 작은 단위로 나누어 순차 구현하며, 각 단위는 빌드·테스트 가능한 상태로 끝낸다.
- 주요 설계 결정과 실행 방법은 README에 기록한다.

근거: StockFloat은 HTS를 대체하지 않는 초경량 모니터이며, 범위 확장은 핵심 가치를 해친다.

## 기술 제약

- 플랫폼: Windows 10 / Windows 11 전용.
- 언어·런타임: C#, .NET 10(프로젝트 생성 시점의 안정 버전 확인).
- UI: WPF + MVVM(CommunityToolkit.Mvvm). code-behind에는 창 크롬·드래그 등 View 고유 로직만 둔다.
- DI: Microsoft.Extensions.DependencyInjection. 로깅: Serilog. 테스트: xUnit.
- 네트워크: `HttpClient`(IHttpClientFactory 또는 공유 인스턴스), `ClientWebSocket`.
- 로컬 저장: JSON 또는 SQLite. 설정·관심 종목·창 위치/크기는 재실행 시 MUST 복원된다.
- 시세 금액 계산에는 `decimal`, 시각에는 `DateTimeOffset`을 사용한다.
- 다중 모니터·DPI 배율 환경에서 창이 화면 밖으로 완전히 벗어나지 않도록 위치를 보정한다.

## 개발 워크플로 및 품질 게이트

- 구현 전 현재 저장소 구조와 기존 코드를 확인한다.
- 각 작업 단위 완료 시 빌드가 MUST 성공해야 하며, 컴파일러 경고를 확인하고 해결한다.
- 다음 Domain 로직에는 xUnit 단위 테스트가 MUST 존재해야 한다: 등락폭·등락률 변환, Quote 매핑,
  데이터 상태 판정(Stale 포함), 시장 상태 계산(DST·휴장일), Watchlist 중복 방지, 설정
  직렬화/역직렬화.
- Provider 연동 시 REST 오류 응답, WebSocket 끊김·재연결, Rate limit, 심볼 매핑에 대한 통합
  테스트를 작성한다.
- Always On Top, 창 이동/크기, 모드 전환, 다중 모니터/DPI, 네트워크 오프라인 전환, 장 상태별
  표시는 수동 테스트 체크리스트로 검증한다.
- 작업 완료 보고에는 구현 기능, 변경 주요 파일, 사용 라이브러리, 빌드·테스트 결과, 남은 이슈,
  다음 작업 제안을 포함한다.

## Governance

- 이 헌법은 StockFloat의 다른 개발 관행·문서보다 우선한다. PRD와 충돌 시 헌법을 개정하거나
  PRD를 갱신하여 불일치를 해소한다.
- 모든 plan은 "Constitution Check" 게이트에서 원칙 I–VI 준수 여부를 확인하고, 위반은 Complexity
  Tracking에 근거와 함께 기록해야 한다.
- 개정 절차: 변경 내용·사유를 문서화하고, Sync Impact Report를 갱신하며, 영향받는 템플릿과
  산출물을 함께 수정한다.
- 버전 정책(Semantic Versioning): MAJOR — 원칙 삭제 또는 호환되지 않는 재정의, MINOR — 원칙·섹션
  추가 또는 지침의 실질적 확장, PATCH — 문구 명확화·오탈자 수정.
- 코드 리뷰와 `/speckit-analyze` 실행 시 헌법 준수 여부를 점검한다.

**Version**: 1.0.0 | **Ratified**: 2026-11-29 | **Last Amended**: 2026-11-29
