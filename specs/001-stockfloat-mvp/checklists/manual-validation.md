# Manual Validation: StockFloat MVP

**Date**: 2026-11-29 · **Build**: Debug/Release, Windows 11, 100 % DPI, single monitor · **Guide**: [quickstart.md](../quickstart.md)

Verified by Claude via the running app + window screenshots + logs, or still to be done by a person (needs mouse/keyboard,
tray, multiple monitors, a real API key or long runs).

## Verified

- [x] §3 #1 First launch: window at primary top-right, `DEMO` badge, US MARKET session, DELAYED badges, status bar "Updated … ET" (oldest time)
- [x] §3 #4 Index + watchlist rows with sign and ▲/▼, auto-updating demo values
- [x] §3 #5 Expanded mode layout: 5 indices, change amount, volume, per-row time, Manage, ET/KST clock, data source
- [x] Expanded mode restored on restart (startup bug in this path found and fixed)
- [x] §5 #3 Invalid key against real Finnhub: WS 401 + REST 401 → "✕ API key invalid", indices N/A, stocks ERR, no retries, no DEMO badge
- [x] §5 #5 Key string not present in the log file (0 occurrences)
- [x] §6 Market session automated tests (DST, holidays, early close) — 100 % pass
- [x] Memory stable over 80 s sampling; idle CPU 0.11 % of total (research R13)

## Not yet verified (needs a person / real key / time)

- [ ] §3 #2 Always on top vs other windows; Ctrl+T toggle
- [ ] §3 #3 Drag/resize then tray Exit → same placement on restart
- [ ] §3 #6 × hides to tray; tray menu; "Exit" close behavior
- [ ] §3 #7–9 Watchlist manager: duplicate/invalid ticker messages, reorder, hide, restore defaults
- [ ] §4 `--mock-scenario` runs (disconnect/stall/ratelimit/auth/unsupported) — covered by automated tests, not yet eyeballed
- [ ] §4 Corrupt settings.json → "Settings reset"; off-screen position → window moved on-screen (automated tests pass)
- [ ] §5 #1–2, #4 Real Finnhub key: live trades, N/A indices, Wi-Fi off/on reconnect within 30 s
- [ ] Multi-monitor and mixed DPI
- [ ] §7 8-hour run (SC-007)
