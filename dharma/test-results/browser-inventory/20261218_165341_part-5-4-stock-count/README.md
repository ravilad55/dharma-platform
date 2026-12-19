# Part 5.4 browser check: physical stock count (2026-12-18)

Real Chromium 1255 (Playwright 1.65.1, installed in the session scratchpad only and removed afterwards), Vite dev server on
127.0.0.1:5173, two pages of **one** browser context (they share localStorage and Web Locks, as two tabs of one browser do).
Separate contexts for the shop owner, for a browser without Web Locks and for a browser whose site storage refuses writes.

**No API, database, Redis or Docker was used.** Every `/api/v1` request was answered inside the browser by a scripted mock
(`page.route`) that follows the server's count rules (doc 28 §13.2, §19.8; `InventoryAdministrationService.CountStockAsync`):
a missing If-Match is `428 precondition_required`; the Idempotency-Key is looked up **before** If-Match is compared, so a
repetition with the same body gets the first answer whatever its If-Match (If-Match is not part of the fingerprint); a stale
If-Match is `412 version_mismatch`; a count below the reserved units is `409 quantity_exceeds_stock`; a count with a difference
writes one `adjustment` with reason `stock_count` and a new version; a count without a difference writes no movement and keeps
the version. Vite's proxy pointed at `127.0.0.1:9`, so an unmocked request could not reach any server; none occurred.

Result: **72/72 checks passed** in three consecutive runs (`results.json`, `results-run2.json`, `results-run3.json`,
`run1.log`–`run3.log`); screenshots are from the first run. `network.json` lists all 20 POSTs (route, operation, key, exact
body, If-Match): every one of the 16 counts carried If-Match, none of the 4 other operations did. The 16 count POSTs produced
11 count records (4 of them without a difference, so without a movement); the other 5 are two same-key resends answered with
the first result, the 412, the key conflict and the reserved-stock refusal.

| # | Scenario | Screenshot |
|---|---|---|
| 1 | Web Locks present; both tabs share localStorage; the count is offered for configured stock | |
| 2 | Form shows product, unit, expected on hand, reserved, available, status and version read-only, with the expected-quantity explanation; only counted quantity and note can be entered. Empty is refused (not 0), fractions refused; live preview says increase / decrease / no adjustment in words; a difference needs a note (server's wording). Confirmation lists product, unit, expected, count, difference, reserved, estimate, version and note. Count (A) and receipt (B) confirmed together: one request; body `{"countedQuantity":96,"note":"…"}`, UUID key, `If-Match: "v1"`; success names the count record and the new version; B's stale receipt is re-confirmed | 01–04 |
| 3 | Count (B) and adjustment (A) at the same time: the adjustment is refused while the count holds the lock | |
| 4 | Write-off (A) and count (B): the count is refused while the write-off is sent. Then the count, reviewed with no difference, differs from the new stock and has no note: it returns to the form with the reason and the server's note message; nothing sent. Recounted against the current stock it shows no difference | 05 |
| 5 | Two counts without a difference, one per tab, at the same version: one at a time; both recorded with different keys and the same If-Match, no movement, version kept; the count stays available | 06 |
| 6 | Opening stock (A) on a product without stock locks B; B then offers the count and records one with the new version | |
| 7 | Stored count: key, exact body, operation, product, scope, user, If-Match, time, no token; a success never removes a record with another key | |
| 8 | Count recorded but answer lost (503): both tabs show it unresolved with support reference and If-Match, all five actions locked; Send again from B sends the original key, body and the original — now stale — If-Match, and the server answers from the key: recorded once | 07 |
| 9 | Tab A closed while its count was sent: B resends A's key, body and If-Match; recorded once | 08 |
| 10 | 412: another change lands between the check and the count. Nothing recorded and nothing kept; the form explains, empties the counted quantity, shows the re-read figures (102) and sends nothing by itself; the recount is a new request with a new key and the new If-Match | 09 |
| 11 | Key conflict on a zero-difference count: review shows key, counted quantity, If-Match, time and support reference; explains that a count without a difference writes no movement, so a missing movement proves nothing; adjustments read with `type=adjustment`, stock-count adjustments marked apart from ordinary ones; acknowledgement required; archive keeps key, body and If-Match, no token; both tabs unlock; no new request | 10 |
| 12 | Reserved: below the reserved units is refused in the form; exactly the reserved units is recorded; when reservations grew unseen, the server's `409 quantity_exceeds_stock` is shown on the counted quantity and nothing is kept | 11 |
| 13 | Shop owner, own shop route `partner/shops/shop-1`, tablet portrait 768 px, with If-Match | 12, 13 |
| 14 | Without Web Locks, and without writable site storage: stock changes are turned off and all five actions are disabled | 14 |

The script is not part of the repository (it lives in the session scratchpad).
