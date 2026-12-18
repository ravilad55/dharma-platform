# Part 5.2 cross-tab browser check (2026-12-18)

Real Chromium 1255 (Playwright 1.65.1), Vite dev server on 127.0.0.1:5173, two pages of **one** browser context
(they share localStorage and Web Locks, as two tabs of one browser do).

**No API, database, Redis or Docker was used.** Every `/api/v1` request was answered inside the browser by a scripted
mock (`page.route`), which follows the server's idempotency rule: the same key with the same body gets the first
result, the same key with another body gets `409 idempotency_conflict`. Vite's proxy pointed at `127.0.0.1:9`, so
an unmocked request could not reach any server; none occurred (`network.json`, `unmocked: []`).

Result: **46/46 checks passed** (`results.json`), in three consecutive runs.

| # | Scenario | Screenshot |
|---|---|---|
| 1 | Both tabs share localStorage; Web Locks present | |
| 2 | Two simultaneous confirmations of the same receipt: one request, one receipt; the other tab is told another tab is changing the stock; no If-Match | 01, 02 |
| 3 | Pending state: "Sending" in the sending tab, "Being handled in another tab" (forms locked) in the other; both update after the answer | 01, 02 |
| 4 | Unknown outcome (503 after the change was applied) in tab A: tab B shows the same unresolved request, cannot start another, leaves A's record untouched | 04 |
| 5 | Send again from tab B: original key and exact body; recorded once | |
| 6 | Tab A closed while waiting: its lock is released, tab B offers Send again and resends A's key and body; recorded once | 05 |
| 7 | Key conflict: Review and resolve shows the original request (key, support reference), current stock and receipts; archive needs the acknowledgement; cancelling keeps the request; archive holds the exact request, no token; no new request; the other tab unlocks and lists the archive | 06, 07 |
| 8 | Stale form: tab B reviewed at 74 packs, tab A recorded a receipt; B's confirmation re-checks, shows 77 packs and asks again; nothing sent or stored until then | 03 |

The script is not part of the repository (it lived in the session scratchpad).
