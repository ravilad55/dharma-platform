# Admin Orders phase 1: validation on MySQL and Redis

2026-12-21, branch `feature/admin-panel-project`, HEAD `6c88062`. Validation only: no source, test, schema, migration, account or grant was changed.

## A. Executive summary

**Result: PARTIAL.** 2,007 of 2,009 tests passed, 1 failed, 1 was skipped.

- **No fault was found in the application.** Order actions, inventory, checkout, access rules and Redis locking all passed.
- **The one failure is a mistake in a new test**, `StaffOrderListMySqlTests.ListSummaryAndDetails_AgreeForBothRoles_AndChangeNothing`. Its setup breaks a database rule, so it
  stops before it calls the API. With the setup corrected in a throwaway copy, it passes (section D).
- **Blocker for a clean result:** that test must be corrected in the repository, which this task did not allow.
- The skipped test needs a copy of Development data. It was skipped in earlier stages too.

## B. Environment verification

| Check | Expected | Found |
|---|---|---|
| MySQL endpoint | isolated Test, port 3307 | `127.0.0.1:3307`, container `dharma-test-mysql-1`, project `dharma-test`, own volume |
| MySQL server UUID | `d6dc0ba2-f774-11f1-8877-26da3485ed0e` (earlier reports) | identical, version 8.4.11, before and after |
| Redis endpoint | isolated Test, port 6380 | `127.0.0.1:6380`, container `dharma-test-redis-1`, project `dharma-test`, version 7.4.11, empty before the run |
| Database user | documented test login | `root` of the Test server, as `docker-compose.test.yml` prescribes |
| Database names | created by the tests | `dharma_it_*` with a random part, one per test class or test |

`127.0.0.1` is the same endpoint as `localhost`; it avoids a two-second delay per connection on this computer. The test code itself refuses any port except 3307 and 6380 and any
database not named `dharma_it_*`.

**One deviation:** the brief asks for temporary credentials only. The suite is built for the Test server's own `root` login, because it creates databases and accounts. That login was
used; no temporary login was created in its place.

## C. Test results

Commands: `dotnet test` on each of the four test projects without any filter, database projects one after the other, `Dharma.Integration.Tests` with
`xUnit.ParallelizeTestCollections=false` (`evidence/run-suites.sh`).

| Project | Passed | Failed | Skipped | Total |
|---|---|---|---|---|
| `Dharma.Admin.Api.Tests` | 860 | 1 | 1 | 862 |
| `Dharma.Integration.Tests` | 214 | 0 | 0 | 214 |
| `Dharma.Unit.Tests` (no database) | 887 | 0 | 0 | 887 |
| `Dharma.Architecture.Tests` (no database) | 46 | 0 | 0 | 46 |
| **Total** | **2,007** | **1** | **1** | **2,009** |

The first two projects by area. Each class is counted once; both also contain classes that need no database.

| Area | Passed | Failed | Skipped / blocked | Main classes |
|---|---|---|---|---|
| Admin Orders | 16 | 1 | 0 | `StaffOrderApiTests` 11 and `StaffOrderSqlTests` 4 (no database), `StaffOrderListMySqlTests` 1 of 2 |
| Security and privacy | 197 | 0 | 0 | `RuntimeGrants` 73, `AdminAudit`, `ShopSecurity`, `AdminAuthorization`, `CustomerAccessRevocation` |
| Existing order actions | 110 | 0 | 0 | `OrderStockAction` 46, `OrderAction` 19, `StaffStockRace` 13, `OrderLifecycle` 11, `OrderActionApi` 8 |
| Inventory | 352 | 0 | 0 | `ReservationExpiry`, `NewOrderLock` 41, `OrderInventory` 36, `InventoryTransaction` 25, reconciliation |
| Checkout and cart, including overselling and races | 255 | 0 | 0 | `CheckoutMySqlTests` 185, `CheckoutApiTests` 64 |
| MySQL persistence, mapping, other modules | 144 | 0 | 1 | `ShopMigration`, `OrderPersistence`, `OrderHistory`, `ShopVisibility` |

**Redis.** 152 of the integration tests above run against both the real Test MySQL and the real Test Redis; all passed. They cover the distributed lock (simultaneous token refresh,
simultaneous orders, cart changes against checkout, a lock that has expired) and signing in. Many inventory tests switch the Redis lock off on purpose, to prove that MySQL alone prevents
overselling. The order lists do not use Redis.

### Supplementary checks

The repository proves several points of the brief only on an in-memory database. Five more tests were therefore run on real MySQL, from a temporary copy of the backend whose production
source was identical (`evidence/StaffOrderSupplementMySqlTests.cs.txt`). They are **not** in the totals above or in the repository. **All 5 passed**, as did both cases of
`StaffOrderListMySqlTests` with the corrected setup.

| Checked on MySQL, as administrator and as shop owner | Result |
|---|---|
| 105 orders: 100 on page 1, 5 on page 2; page size 101 refused; newest first | passed |
| Administrators see every shop; `shopId` filter | passed |
| Search, also in lower case; each of the seven statuses; combined statuses | passed |
| Period: start included, end excluded, time zone offsets | passed |
| Summary: total and all seven counts, with and without a period | passed |
| Invalid filters: 400, field named, value not repeated | passed |
| Details: amounts, shop name, deadline, name, phone, address, `no-store`, `ETag` | passed |
| Other shops 404; wrong role, customer or forged role 403; no sign-in 401 | passed |
| No customer data in lists or summaries | passed |
| No customer data or search text in the log with the shipped log levels; SQL values are masked | passed |

**On the last point:** at a lower log level than shipped (`Microsoft.AspNetCore` at `Information`), ASP.NET Core records the request address, including what was typed into the search box.
The test confirms that this is the only place. It is a setting to keep, not a fault in phase 1.

**In the first supplementary run** the log check failed because of its own setup: the second host rejects tokens signed by the first. It was corrected and all were repeated. The results are of the second run.

## D. Failure analysis

**`StaffOrderListMySqlTests.ListSummaryAndDetails_AgreeForBothRoles_AndChangeNothing`**

- **Message:** `Duplicate entry '…' for key 'carts.IX_carts_CustomerId'`, while the test prepares its data.
- **Cause (established):** the helper `SeedTradeAsync` creates a cart with every order. The test calls it repeatedly for one customer, but a customer can have only one cart. The test was
  written in phase 1 and had never been run, as that report states.
- **Severity:** low; test code only. The database rule works as designed.
- **Phase 1 acceptance:** no sign of a fault in the API. But the suite is not green until the test is corrected.
- **Correction, not applied:** use a new customer for each order, one line. Tried in the copy: passed (`evidence/StaffOrderListMySqlTests.scratch-setup.diff.txt`).

**Skipped / blocked: `DevDataCopyMigrationMySqlTests`.** It migrates a copy of Development data up and down. The only such copy is the protected `dharma_it_devcopy_20261216_153521`, which must not be
changed. It concerns the shop migration and has no bearing on phase 1.

## E. Database clean-up and safety

The tests created `dharma_it_*` databases and temporary accounts, and removed them. The temporary copy of the backend was deleted. Comparison before and after all runs (`evidence/comparison.txt`):

| Item | Result |
|---|---|
| List of databases (`dharma_it_devcopy_20261216_153521` and system databases) | identical, nothing left behind |
| Protected database: columns, indexes, triggers, routines, and a checksum of every table including its migration history | identical |
| Accounts, their credentials and all grants | identical |
| Global server settings | identical |
| Test Redis | empty before and after; nothing was flushed |

`RuntimeGrantsMySqlTests` switches two global settings of the Test server (`partial_revokes`, `mandatory_roles`) for moments and resets them. Both have their original values.

Three accounts from earlier work (`dharma_rt_*`) were there before and were left alone.

**Development was not touched**, by three kinds of evidence:

- No connection was opened to it. The test code accepts only the Test ports.
- A watcher looked for connections to ports 3306 and 6379 about once per second during the main run (593 times) and found none. It can miss a very short one.
- Docker's network counters of the Development MySQL and Redis containers are identical before and after all runs, including the supplementary ones.

No migration was applied to a protected database.

## F. Git status

- Branch `feature/admin-panel-project`, HEAD `6c88062`, nothing staged or committed.
- 15 modified and 8 new source, test and document files, all from phase 1. A checksum of backend, documents, portal and mobile files is identical before and after.
- Untracked reports: `admin-orders-readiness`, `admin-orders-phase-1` and this folder.
- Stashes unchanged: `stash@{0}` (On developer: include file), `stash@{1}` (On feature/slice-1-authentication: hardcoded otp).
- Full list: `evidence/git-after.txt`.

## G. Final assessment

**PARTIAL — Some tests passed but blockers remain.**

The remaining blocker is the setup of one test. After its correction is approved, `StaffOrderListMySqlTests` needs to be run again from the repository.

## Evidence

`evidence/` holds result files (`*.trx`, two of them compressed), logs, the scripts, and the state before and after. Passwords were removed from all files.
