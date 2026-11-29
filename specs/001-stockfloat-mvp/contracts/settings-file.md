# Contract: Local settings file

**Path**: `%LOCALAPPDATA%\StockFloat\settings.json` (UTF-8, camelCase)
**Owner**: `JsonSettingsStore` (`src/StockFloat.Data/Persistence/`)
**Secrets**: API Key는 이 파일에 저장하지 않는다 → `%LOCALAPPDATA%\StockFloat\secrets.bin` (DPAPI, CurrentUser).
**Logs**: `%LOCALAPPDATA%\StockFloat\logs\stockfloat-<date>.log` (7일 보관).

```json
{
  "schemaVersion": 1,
  "alwaysOnTop": true,
  "displayMode": "Mini",
  "theme": "Dark",
  "closeBehavior": "HideToTray",
  "marketTimeZoneId": "America/New_York",
  "providerId": "mock",
  "window": {
    "mini":     { "left": 1650, "top": 16, "width": 240, "height": 200 },
    "expanded": null
  },
  "indices": [
    { "symbol": "IXIC", "showInMini": true },
    { "symbol": "NDX",  "showInMini": false },
    { "symbol": "SOX",  "showInMini": true },
    { "symbol": "SPX",  "showInMini": false },
    { "symbol": "DJI",  "showInMini": false }
  ],
  "watchlist": [
    { "id": "7d0c…", "symbol": "SOXL", "displayOrder": 0, "isVisible": true, "showInMini": true },
    { "id": "…",     "symbol": "SOXS", "displayOrder": 1, "isVisible": true, "showInMini": true },
    { "id": "…",     "symbol": "NVDA", "displayOrder": 2, "isVisible": true, "showInMini": true },
    { "id": "…",     "symbol": "AMD",  "displayOrder": 3, "isVisible": true, "showInMini": true }
  ]
}
```

## Rules

- 누락된 필드는 기본값으로 채운다. 알 수 없는 필드는 무시한다(전방 호환).
- 파싱 실패/스키마 위반 → 원본을 `settings.corrupt-<yyyyMMddHHmmss>.json`으로 이동, 기본값으로 시작,
  상태 표시줄에 "Settings reset" 알림(FR-032).
- 저장: 변경 후 500ms 디바운스, `settings.json.tmp` 작성 → `File.Replace`(원자적). 종료 시 즉시 flush.
- `schemaVersion`이 현재보다 크면 읽기 전용으로 사용하고 덮어쓰지 않는다.
- 중복 심볼(대소문자 무관)이 있으면 첫 항목만 유지하고 `displayOrder`를 재번호한다.
