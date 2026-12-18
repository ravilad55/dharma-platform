# Part 5.3 browser check: adjustments and write-offs (2026-12-18)

Real Chromium 1255 (Playwright 1.65.1, installed in the session scratchpad only and removed afterwards), Vite dev server on
127.0.0.1:5173, two pages of **one** browser context (they share localStorage and Web Locks, as two tabs of one browser do).
Separate contexts for the shop owner and for a browser without Web Locks.

**No API, database, Redis or Docker was used.** Every `/api/v1` request was answered inside the browser by a scripted mock
(`page.route`) that follows the server's rules: the same key with the same body gets the first answer and records nothing;
another body under a used key gets `409 idempotency_conflict`; units reserved for orders are never removed
(`409 quantity_exceeds_stock`); a product without opening stock answers `409 inventory_not_configured`. Vite's proxy pointed at
`127.0.0.1:9`, so an unmocked request could not reach any server; none occurred (`network.json`, `unmocked: []`).

Result: **64/64 checks passed** (`results.json`), in three consecutive runs (screenshots are from the first). `network.json`
lists all 17 POSTs (route, operation, key, exact body, If-Match = null) and the 13 ledger entries they produced: the 4 POSTs
without a ledger entry are the two same-key resends (answered with the first result), the key conflict and the reserved-stock refusal.

| # | Scenario | Screenshot |
|---|---|---|
| 1 | Both tabs share localStorage; Web Locks present | |
| 2 | Adjustment (tab A) and receipt (tab B) confirmed at the same time: one request; B told another tab is changing the stock; B shows "Being handled in another tab"; exact body `{"quantityChange":-3,"reason":"lost","note":null}`, UUID key, no If-Match. B's confirmation is then stale: it re-checks, shows the new figures (97 packs) and asks again; nothing sent until then | 01, 02, 03, 04 |
| 3 | Write-off (B) and adjustment (A) at the same time: one write-off request; recorded as `damage`; confirmation shows on hand, reserved and available separately | 05, 06 |
| 4 | Each operation type in tab A (receipt, adjustment, write-off; opening stock on a second product) locks every stock action in tab B until it is settled | |
| 5 | Key-checked storage: A's success does not remove a record with another key | |
| 6 | 503 `inventory_outcome_unknown` in A: both tabs show the unresolved write-off with its support reference and lock all forms; Send again from B sends A's original key and exact body; recorded once | 07 |
| 7 | Tab A closed while waiting: its lock is released, B offers Send again and resends A's key and body; recorded once | 08 |
| 8 | Key conflict on a write-off: Review and resolve shows the original request (key, support reference), current stock with reserved and available, and the latest **damage** movements (`type=damage`); archive needs the acknowledgement; no Send again or Dismiss; archive holds the exact request and no token; B unlocks and lists the archive | 09, 10 |
| 9 | Reserved stock: more than available is refused in the form before sending; when reservations grew unseen, the server's `409 quantity_exceeds_stock` is shown in the form (not "changed by someone else"), the stock is read again (available 2) and nothing is kept | 11 |
| 10 | The entire unreserved quantity can be written off (on hand = reserved afterwards); receipts still work | |
| 11 | Movement history (regression): type filter sends `type=adjustment` and lists only adjustments; 10 rows per page, next page asks for page 2 | 12 |
| 12 | Shop owner (own shop route `partner/shops/shop-1`): `entry_error` needs a note; adjustment sent with the note; tablet portrait 768 px | 13 |
| 13 | Without Web Locks: stock changes are turned off, Adjust and Write off disabled (tablet landscape 1024 px) | 14 |

The script is not part of the repository (it lives in the session scratchpad).
