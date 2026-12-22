# Delivered order lifecycle: end-to-end validation and documentation update

21 December 2026, 18:22 to 18:35 IST · branch `feature/admin-panel-project` · nothing committed, nothing deployed

## Result: PASS

The real portal, both real APIs, MySQL and Redis work together for marking orders as delivered, for administrators and shop owners. **No application, security or privacy defect was found.** The documents were updated only after every
check had passed and the clean-up was verified.

| Check | Passed | Failed |
|---|---|---|
| Browser, API and database checks | 140 | 0 |
| Portal tests | 633 | 0 |
| TypeScript, ESLint, formatting | all | 0 |

**Correction of my earlier reports:** they said that three migrations are pending in Development. According to the project's records it is **five** (section 8).

**Scope note:** the message that ordered this work calls itself an addition to a "Phase 4" brief. That brief was not received. The run therefore followed the rules of the accepted Phase 2 validation: isolated Test stack only, a database of its own, full
clean-up.

## 1. Environment

| Item | Value |
|---|---|
| MySQL | 8.4.11, `127.0.0.1:3307`, server UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e`, the known Test server |
| Redis | 7.4.11, `127.0.0.1:6380`, empty before the run |
| Database | `dharma_it_e2e_20261221_eb69d09036c4`, created for this run |
| APIs | Published from an unmodified copy of `backend/src`, environment `Test`; only connections, image folder, log level and sign-in limits were configured |
| Portal | Production build of the current code |
| Data | 30 orders in 3 shops, invented people; made through the APIs, and the first administrator with the project's own command. No row was edited by hand |

## 2. Administrator and shop owner

60 checks per role, with the same results:

| Area | Result |
|---|---|
| Button | Only on dispatched orders. No "Cancel order" there |
| Confirmation | Names the order, says it is final, starts on "Go Back". Go Back, Enter and Escape send nothing |
| Delivery | One request, with the version shown on the page. Success appears only after the server's answer |
| Details and history | Delivered, one new entry with the right role, no action left |
| List and counts | Read from the server again: Dispatched −1, Delivered +1. Going back keeps the filter |
| Other statuses | Pending, Confirmed, Processing, Ready and Cancelled: `409`, nothing changes |
| Delivered is final | Cancel, dispatch, ready and confirm: `409`. The customer cannot cancel either, and sees the order as delivered |
| Missing or old version, missing key | `428`, `412`, `400` |
| Other actions | Confirm, start processing, mark ready, dispatch and cancel work through the portal |

## 3. Lost answers and repeated requests

| Situation | Result |
|---|---|
| Three clicks at once | One request, one delivery |
| Saved, answer lost | The page reads the order and shows Delivered |
| Same request again | First answer, nothing recorded twice |
| New request for a delivered order | `200`, unchanged, no second history or audit entry |
| Request never arrived | "Still in status Dispatched". The retry has the same key and version and counts once |
| Order not readable afterwards | Outcome called unknown, button blocked until "Check again" |
| No answer within 15 s | Nothing claimed while waiting, then the real status |
| Delivered by someone else meanwhile | "Already in status Delivered" |
| Ten simultaneous requests of administrator and owner | One delivery |

Over the whole run 17 orders were delivered, each with exactly one history row and one success audit.

## 4. Access

| Attempt | Result |
|---|---|
| Another shop's order, through either shop | `404`, audited, nothing changes |
| Owner on the administrators' route, and the other way round | `403` |
| Customer's token, forged token, not signed in | `401` |
| Changed ids in the portal's address | "Order not available", no button |
| **Former owner**, who had the question open while the shop changed hands | `404`, customer data leaves the page, the attempt is audited as denied |
| New owner | Can deliver the order |
| Owner role removed, token still valid | `403` |

## 5. Stock and payment

- **Whole database compared around one delivery per role:** only orders, status history, recorded actions and audit changed.
- **Stock:** all four inventory tables stayed the same. No movement was recorded at or after any of the 17 deliveries. The project's reconciliation script lists no difference.
- **Payment:** the database has no payment table or column, and none of the amounts changed. The orders have no payment method and could be delivered.

## 6. Migration `AddDeliverOrderAction`

| Step, on the disposable database | Result |
|---|---|
| Apply | One check constraint differs; every column, index, trigger and other constraint is the same |
| Roll back | Same schema as before |
| Apply again | Same schema as after the first time |
| Roll back with 17 recorded deliveries | Refused (`Refused_recorded_deliveries_exist`); every table and the migration list unchanged |

The full table definitions are in `evidence/migration.txt`; the backend report did not have them.

## 7. Privacy and logs

No customer data in lists, counts, action answers, refusals or browser consoles. About 36,000 log lines of both APIs hold no names, addresses, phone numbers, tokens or passwords, apart from the test-only code sender, whose purpose is to print sign-in
codes. The raw logs were deleted. One warning, already known: a sign-in took 2.5 s instead of at most 2 s.

## 8. Isolation and clean-up

- **Removed:** the database (31 tables, 30 orders), 13 Redis keys, the servers and the temporary files.
- **Identical before and after:** databases, checksums, schema, accounts, grants, settings, Redis.
- **Development:** all connections were set to ports 3307 and 6380. A watcher checked for connections to 3306 and 6379 during the run, about every two seconds: 218 checks, none found. Docker's network counters of the Development containers did not change.
  The Customer API ran in the `Test` environment, so its automatic migration was never active.

**Pending migrations in Development:** the last recorded check (16 December) found 14 migrations; this branch has 19. Pending are `AddInventoryItemsAndMovements`, `AddInventoryStockCounts`, `AddOrderActions`, `AddInventoryReservations` and
`AddDeliverOrderAction`. The database itself was not asked. Starting the Customer API there from this branch would apply all five.

## 9. Mistakes in the test setup, corrected during the run

None was an application defect.

- The `Test` environment has no sample categories; one was created through the API.
- The script tried to remove the owner role from someone who still owned a shop. The application rightly refused. The check was done with the former owner instead.
- A summary query used a wrong column name.
- The former-owner session's own browser log was not saved, because the script stopped at that step. Its checks had passed before; the console check was repeated in a new session.

## 10. Limits

- The run used the Test server's `root` login. The restricted runtime account is covered by the backend suite, which includes a delivery.
- The backend suites were not repeated: no backend file changed since they passed (Unit 888, Architecture 46, Admin API 873 and 1 skipped, Integration 214).
- Desktop width only; tablet widths were checked in the frontend report.
- Tax, discount and delivery charge are always zero at checkout.

## Documentation update

**Reviewed:** project status and roadmap, inventory design (28) with its stage B and stage C documents, API contract (05), gap analysis with the e-commerce roadmap (24), approved decisions (17), the other architecture and development documents by search, and the
portal README. There is no separate order lifecycle or deployment document; both subjects are in document 28.

| Document | Sections | Change |
|---|---|---|
| `docs/AI_PROJECT_STATUS.md` | Header, §3.1, §5.1, §9, §14, §27 | Portal button and validation recorded; pending migrations; roadmap table |
| `docs/architecture/28-inventory-management.md` | Status, §7.3, §9, §10.4, §11, §17 (T9), §20.8 | Rules, stock, payment, release order; COD and failed delivery marked as future |
| `docs/architecture/28-stage-b-reservation-design.md` | §14 point 5 | Failed deliveries stay dispatched |
| `docs/architecture/05-api-contract.md` | Deliver an order | State; no payment method needed |
| `docs/architecture/24-ecommerce-admin-gap-analysis.md` | §3.8, §3.10 | Dated notes; the original assessment stays |
| `admin/README.md` | Structure list | "up to delivery" |

**Superseded rule:** "orders without a payment method can only be cancelled" (28 §9) is now marked as superseded. Orders from before stock reservations can still only be cancelled, and only before dispatch.

**Roadmap (§14):** five items done (backend, migration, portal, permissions, end-to-end validation). Pending: both production deployments, failed deliveries, returns, cash on delivery, online payment. Nothing is marked as ready for production.

**Checks:** `git diff --check` clean; links, evidence paths and table columns correct; no stale statement about a missing button or a payment restriction left; no document claims a deployment.

**Gaps left alone, because they are not about delivery:**
- The status document's Inventory row still says that checkout does not look at stock, and its header still says that stock reservations are open.
- Its migration table lists only the first 14 migrations; the five later ones are now named below it.
- Document 28 still says in its introduction that stage C has not started.

## Git

| | Before | After |
|---|---|---|
| Branch / HEAD | `feature/admin-panel-project` / `6c88062ac3196e5d385da4238f55a9204755defd` | same |
| Stashes | `ee619f5f`, `372a026e` | same |
| Staged | 0 | 0 |

Checksums show that only the six documents above and this report folder changed. Source code, tests, migrations and the mobile app are untouched. Full status: `evidence/git-after.txt`.

## Evidence

[All checks](evidence/checks.txt) · [migration](evidence/migration.txt) · [database](evidence/database-checks.txt) · [logs](evidence/application-log-check.txt) · [clean-up](evidence/cleanup.txt) · [comparison](evidence/comparison.txt) ·
[Development watcher](evidence/dev-port-watch.txt) · [portal tests](evidence/portal-vitest.txt) · [scripts](evidence/scripts/) (a record; their sign-in helper was not kept) · [screenshots](screenshots/), with invented customers
