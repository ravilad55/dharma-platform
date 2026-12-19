# Part 5.5: inventory portal end-to-end against the real Admin API

Date: 2026-12-18. Branch `feature/admin-panel-project` at `e79047c`, with the uncommitted Part 5.4 changes. No frontend
or backend code was changed in Part 5.5.

These are the first portal runs against the real Admin API. The earlier browser evidence (Parts 5.2 to 5.4) used a
scripted mock server. In these runs every request went from real Chromium to the Vite dev server and on to the Admin
API, which ran in the Test environment on a dedicated MySQL database. After each operation the runs read that database
directly to confirm what the server recorded.

## Environment

| Part | Value |
|---|---|
| Browser | Chromium 159.0.8154.6 (Playwright 1.65.1, installed only in a temporary scratchpad, not in the project) |
| Portal | Vite 8.4.2 dev server, `http://localhost:5173`, `/api` proxied to `http://127.0.0.1:5100` (`VITE_API_PROXY_TARGET`) |
| API | `Dharma.Admin.Api` (Debug build of `e79047c`), started without a launch profile. Log line: "Hosting environment: Test". Listened on `127.0.0.1:5100` only |
| Database | `dharma_e2e_inventory_20261218_170520`, created for this task on the isolated MySQL 8.4.11 test server `127.0.0.1:3307` (server UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e`). The 16 existing migrations were applied with `dotnet ef database update --connection …`; the last is `20261216144726_AddInventoryStockCounts` |
| Redis | Isolated test Redis `127.0.0.1:6380` |
| Identity checks | The first admin login's session row was found in the E2E database's `sessions` table, which rules out the in-memory fallback. The API process had outbound connections only to `127.0.0.1:3307` and `127.0.0.1:6380`. Nothing listened on port 5000, and the browser sent no request there |

The Development database, `Dharma.Api`, the deferred database `dharma_it_devcopy_20261216_153521`, the deferred runtime
users and Docker were not touched.

## Synthetic data and fixtures

All names start with "E2E". The phone numbers are `+9190000000xx`, which no real person uses.

- **Through the real Admin API:**
  - 1 category.
  - 3 shops: a Dharma-operated shop, a partner shop for owner 1, and a partner shop for owner 2. The shops were never activated, so the portal labels them "(inactive)". That affects only customer visibility.
  - 16 products.
  - Opening stocks, receipts, adjustments and write-offs.
  - `POOJA_SHOP` for both owners, assigned with the user's `If-Match`.
- **The admin:** created with the `bootstrap-admin` command.
- **Direct database fixtures, used only where no API exists:**
  1. **Users:** owner 1 and owner 2 were inserted as user rows, because users are created only through `Dharma.Api` sign-up, which this task must not start. The customer was inserted the same way, with its `CUSTOMER` role row and user-role row.
  2. **Reserved quantities** (`inventory_items.ReservedQuantity`) on 4 products: Clay Diya 20, Sandal Incense 6, Kumkum Box 10, Ghee Lamp 20. The versions were left unchanged. Reservations are **not implemented** (M4); this fixture only gives the reserved-stock rules something to protect.
  3. **Session revocation** (`sessions.State = 1`, Revoked) for the owner's own session, in the auth run. The Admin API has no endpoint to revoke another user's session.
- **Simulated "other administrator":** between the portal's check and its request, the script sent the setup administrator's own change through the real API. This was used to produce real 409 refusals (D, E), a real 412 (F) and a real `idempotency_conflict` (X8). In X8 the script reused the portal's key with a different note.

## Results

| Run | File | Result |
|---|---|---|
| API contract checks (no browser) | `results-api.json` | 32/32 |
| Admin, final run (sections A–G, cross-tab X1–X9) | `results-admin.json`, `network-admin.json` | **92/92** |
| Shop owner and authentication | `results-owner.json`, `network-owner.json` | 30/34. See "Owner run: the 4 failed checks" |
| Session expiry and revocation re-test | `results-auth.json`, `network-auth.json` | **9/9** |
| Admin, first attempt | `attempt-1-admin/` | 68/92. The 24 failures were script errors; the database confirms every operation (see below) |
| Session re-test, first attempt | `attempt-1-auth/` | Invalid: the computer went to sleep during the wait |

`results.json` combines every run, and `network.json` combines every run's requests.

### Admin (final run, 92/92)

- **A. Overview:** for 5 products the drawer matches the API: on hand, reserved, available and status. The statuses covered are in stock, not configured, low stock and out of stock (6 on hand, all 6 reserved).
- **B. Opening stock:**
  - 25 packs with threshold 5: success shown, and one `OpeningStock` movement with an admin actor. The POST had a UUID key, no `If-Match`, and exactly the confirmed body.
  - Zero is accepted: the product is configured with 0 on hand.
- **C. Receipts:**
  - A receipt with a bill number and note was recorded.
  - Lost answer: the request reached the server and committed (200), and the browser saw a network failure. The portal showed "Not confirmed yet", and the database showed one movement under the key. Send again repeated the same key and body and got the first result back, with nothing recorded twice.
- **D. Adjustments:**
  - +5 Found and −3 Lost recorded.
  - `stock_count` is not offered as a reason.
  - Refused in the form: "Other" without a note, more than 1,000,000, and an adjustment below the reserved units.
  - Server refusal: 409 `quantity_exceeds_stock`, audited as `Denied`, with no movement.
- **E. Write-offs:**
  - Damage (Broken) and wastage (Spoiled, with a note) recorded.
  - Refused in the form: more than the available units.
  - Server refusal: 409, audited as `Denied`.
  - A full unreserved write-off brought on hand to 0.
- **F. Stock counts:**
  - +3 and −5: each count record is linked to an `Adjustment`/`stock_count` movement.
  - Zero difference: a count record with `MovementId` NULL, no movement, and `UpdatedAtUtc` (the version) unchanged.
  - 428 with `If-Match` stripped on the way: explained, nothing recorded.
  - Real 412 (another receipt arrived first): explained, quantity cleared, fresh figures shown, audited as `Denied`. The recount used a new key and a new `If-Match`.
  - Refused in the form: a count below the reserved units.
- **G. Movement history:**
  - Newest first, and the numbers match the ledger.
  - Types, signs, before → after, reasons, bill references and notes shown.
  - The admin sees the actor's name and role ("E2E Admin", Administrator).
  - 10 per page: 10 + 5 rows, no duplicates or gaps.
  - The type filter sends `type=receipt`. A filter with no match, and an empty history, are explained.
  - The date filter sends from/to with the offset (`+05:30`), and the rows match the ledger for [from, to).
  - At exact microsecond timestamps (API), from is inclusive and to is exclusive.
- **Cross-tab (two tabs of one signed-in browser, real API):**
  - **Pairs X1–X6:** opening/opening then receipt, receipt/adjustment, adjustment/write-off, write-off/count, count/receipt, count/count.
    - While tab A's request was held in flight, tab B was refused ("being changed in another tab"). B sent nothing, and showed the request as handled elsewhere without Send again.
    - After A finished, B confirmed again against fresh figures, and each pair produced exactly 2 keys.
    - X1: B's second opening stock was not recorded; the database has one opening movement.
  - **X7, lost count answer:** the database proved the commit: one count record and one linked movement, and the version moved. Tab B sent it again with the same key, body and the original `If-Match`, which was stale by then. The server replayed the first answer, and there is still one record and one movement.
  - **X8, key conflict on a zero-difference count:**
    - 409 `idempotency_conflict`, needing review, with no Send again or Dismiss. Both tabs were locked.
    - The review shows the key, payload and `If-Match`, and explains that a zero-difference count writes no movement, so the absence of one proves nothing.
    - Archiving needed the acknowledgement. The archive keeps the key, body and `If-Match`; no replacement key and no new request.
  - **X9:** a tab that finished its request did not delete a record holding another key. The stored record holds no token.
- **Network (admin):**
  - 160 requests, all to `localhost:5173/api/v1/...`; none to another origin or to port 5000.
  - Every stock-change POST has a UUID `Idempotency-Key`. `If-Match` is sent on counts only.
  - The only repeated keys are the two intended Send again requests.
  - `ETag` equals the body's `version` on every successful inventory read and change.
  - Problem responses are `application/problem+json`. Statuses seen: 200, 202, 409 (`quantity_exceeds_stock`, `idempotency_conflict`), 412, 428, plus 2 deliberately aborted requests.
  - No console errors and no React warnings. The 7 "Failed to load resource" console lines are the expected 4xx answers and the aborted requests.
- **Token claims** (no token kept): `aud` and `iss` are `dharma-admin-api`, the role is `ADMIN`, and the lifetime is 600 s.

### Admin first attempt (kept in `attempt-1-admin/`)

The first run's 24 failures came from the script, not the portal or the API:

- It looked up idempotency keys in the database as plain text. The server stores `client:` + SHA-256 of the user, the operation and the key (`InventoryRequestKey.Of`).
- It parsed "#15" as a row number without allowing for the "#".
- Its tile regex did not match "100packs".

`attempt-1-admin/db-verification.txt` re-checks every POST of that run with the correct key hashing:

- Every 200 has exactly one row.
- The refusals (409/412/428) have none.
- The zero-difference count has a count record and no movement.
- The two lost answers have one row each, although their requests were sent twice.

The final run used fresh not-configured products: Brass Bell Two, Cotton Wicks Two and Rose Petals Two.

### Shop owner (1024×768, tablet 768×1024)

- **My shop products** lists only the owner's 2 products. The navigation has no admin entries.
- **Operations:** opening stock, receipt, adjustment (Entry error with a note), write-off and count were recorded through `/partner/shops/{own shop}/inventory/...`. The database shows `ActorType` Partner, and the count POST carried `If-Match`.
- **History:** admin changes appear as "Dharma administrator" and the owner's own as "Shop owner". No names, and the partner movement API returns no `actorName`.
- **Refused by the backend; nothing written:**
  - Another owner's shop and product: 404 `shop_not_found`.
  - Another owner's product through the owner's own shop: 404 `product_not_found`.
  - A Dharma product through the owner's own shop: 404.
  - The Dharma shop: 404.
  - The admin route: 403.
  - Another owner's history: 404.
  - Three writes (receipts and opening stock) on foreign products.
  - An unauthenticated request: 401.
- **Customer:** gets the generic OTP challenge, but no code is sent (none printed). The audit records `Suppressed` / `NoPortalRole`. Verification is refused with 401, and the customer stays on the login page.
- **Token claims:** the role is `POOJA_SHOP`, with the same audience.

#### Owner run: the 4 failed checks

1. **"Owner's shop shown":** wrong expectation. An owner with one shop gets no shop selector (screenshot 40). The route's shop ID was checked separately and passed.
2. and 3. **Expired token, and renewal:**
   - 5 s after `exp`, the token was still accepted (200), and so the portal had no reason to renew it.
   - The Admin API does not set `TokenValidationParameters.ClockSkew`, so ASP.NET's default of 5 minutes applies. An access token is accepted for up to 15 minutes, not 10.
   - This is reported as a backend configuration finding. It was not changed.
   - The re-test measures this properly.
4. **Revoked session** (screenshot 46, the cached drawer): the server refused the revoked token at once (401). But the portal's next step was answered from its query cache, so it made no request and was not signed out. This was a flaw in the test, not a defect. The re-test uses uncached requests.

### Session re-test (`results-auth.json`, 9/9)

One owner sign-in, 1024×768. Every step used an uncached request (the history tab on its first visit, then a new filter), so the
server's answer could not be replaced by cached data. A detector would have aborted the run if the computer had gone to
sleep; it did not.

| Step | Result |
|---|---|
| Access-token lifetime | 600 s (`exp` − `iat`) |
| 10 s after `exp` | still accepted (200). The JwtBearer default clock skew is 5 minutes |
| 15 s after `exp` + 5 min | refused (401) |
| Portal with the expired token | `movements` 401 → one `POST /auth/refresh` 200 → `movements` 200 again; the history was shown (screenshot 48) |
| Session revoked (fixture `sessions.State = 1`) | the current access token was refused at once (401) |
| Portal after revocation | `movements` 401 → `POST /auth/refresh` 401 → signed out to the login page (screenshot 49) |
| Console and network | no errors or React warnings; same origin only |

## What was not exercised in the browser against the real API

- **400, 503 and 404 in the portal:**
  - **400:** the forms refuse invalid input before sending, so the portal does not produce a 400. The API returns 400 for invalid bodies (`results-api.json`).
  - **503:** cannot be caused without fault injection into the server. The "outcome unknown" path was exercised with a real committed request whose answer was dropped (C, X7). The 503 answer itself was covered by the mock-server runs of Parts 5.2 to 5.4.
  - **404:** seen for wrong shops and products through the owner's API calls (O3), and for an unknown product in `results-api.json`.
- **Cross-origin `ETag`:** through the same-origin proxy, `ETag` is readable and always matched the body. A deployment where the portal calls the API from another origin needs CORS `Access-Control-Expose-Headers: ETag`. Otherwise the portal falls back to the body version. This is an environment consideration, not tested here.
- **Release prerequisite:** the correlation-ID logging fix remains a separate release prerequisite.

## Privacy

- **Not kept anywhere:** passwords, tokens, refresh tokens and OTPs.
  - The setup refresh token sat in a private scratchpad file, deleted at cleanup.
  - The API log containing OTPs stayed in the scratchpad and was not copied.
  - The network files contain no `Authorization` value and no auth bodies; they say only whether a bearer token was present.
- **Lost-answer bodies** are withheld, and the screenshots show no codes.
- **No real people:** all data is synthetic.
