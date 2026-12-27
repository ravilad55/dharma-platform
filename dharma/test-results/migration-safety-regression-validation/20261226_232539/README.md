# Full MySQL regression after the migration safety protection

26 December 2026, run `20261226_231020`. **All tests passed. Development and Production were not contacted, and no source file changed.**

| | Result |
|---|---|
| Tests | **2,274 passed, 0 failed, 1 skipped** |
| Migrations 1 to 20 | Applied with `dharma-migrate`, in one run and step by step, with the same schema |
| Migration 3 | Works as intended |
| Runtime grants | Correct on all 32 tables |
| Cleanup | All 149 databases of this run are gone; everything older is unchanged |
| **Recommendation** | **Accept the migration safety protection** |

**One gap, older than this work:** the password sign-in of administrators has never been tested on MySQL (§12).

---

## 1. Preflight and server identity

| Check | Result |
|---|---|
| Earlier report | 83 safety tests, 1,056 unit tests and 46 older architecture tests passed, confirmed from its logs |
| Container | `dharma-test-mysql-1`, project `dharma-test`, published only on `127.0.0.1:3307`, own volume |
| Server UUID, from the container's own data file | `d6dc0ba2-f774-11f1-8877-26da3485ed0e` |
| Server UUID, through the connection | The same, and the one recorded in the project's tests |
| `dharma-migrate` with target `development` or `production` | Refused, exit code 2. Only the isolated connection was offered |
| `dotnet ef` without a target, or from an API | Refused |
| Migration calls in the APIs | None in the source |
| Older contents of the server | One database, `dharma_it_devcopy_20261216_153521`, and three `dharma_rt_…` accounts. **Not touched** |

## 2. Disposable databases

**149 databases,** listed from MySQL's binary log in `evidence/databases-created.txt`:

- **6 by me,** named `dharma_it_migration_validation_20261226_231020_a` to `_d`, `_m` and `_n`. Before each one I checked the server UUID and that the name was free. Times: `evidence/created.txt`.
- **143 by the test suites.** They choose their own names, `dharma_it_<suite>_<random id>`. Your prefix was not possible there without editing tests.

## 3. Migrations 1 to 20

The reviewed SQL is `evidence/migrations-1-to-20.sql`, SHA-256 `b3360f908e0f358e89608481bc9e350e65cb37fc1302d2595059ed3155614762`. It contains one data change, the approved one for the Dharma shop, and drops no table or column.

Database `_a` received all 20 in one run (8.7 s, exit code 0). Database `_b` received them one at a time:

| # | Migration | Exit code | Migrations recorded | Time, with program start | Script hash |
|---|---|---|---|---|---|
| 1 | 20260910110046_InitialFoundation | 0 | 1 | 1996 ms | 5de5d3e30eef |
| 2 | 20260910150149_IdentityFoundation | 0 | 2 | 2271 ms | 1c06ff42a13d |
| 3 | 20260910200000_IdentityCustomerAndAudit | 0 | 3 | 2032 ms | ccde639f2412 |
| 4 | 20260914060320_AddPoojaSamagriCatalog | 0 | 4 | 1955 ms | b328463240db |
| 5 | 20260914083949_AddShoppingCart | 0 | 5 | 2084 ms | ef2e9c8d7852 |
| 6 | 20260914182002_AddOrderPersistence | 0 | 6 | 1915 ms | 64839e7dcd32 |
| 7 | 20260914184510_AddCustomerAddresses | 0 | 7 | 1651 ms | 94e0ca57d9d7 |
| 8 | 20260914192252_AddOrderIdempotency | 0 | 8 | 1646 ms | 3654c84cb941 |
| 9 | 20260915085227_AddCustomerOrderHistoryIndex | 0 | 9 | 1725 ms | 2fc9aa3cf1ba |
| 10 | 20260924165458_AddPanditDiscovery | 0 | 10 | 1691 ms | dc745c9ff5cf |
| 11 | 20261016133614_AddBookingSlots | 0 | 11 | 1531 ms | 242f63d6f4e3 |
| 12 | 20261214085603_AddAdminAuditEvents | 0 | 12 | 1551 ms | 533e60fa9824 |
| 13 | 20261214094716_AddProductApprovalStatus | 0 | 13 | 1521 ms | f888f072f68a |
| 14 | 20261214144613_AddShopOperatingModel | 0 | 14 | 2051 ms | 0c2b88133f93 |
| 15 | 20261216070847_AddInventoryItemsAndMovements | 0 | 15 | 1743 ms | 8a138066966e |
| 16 | 20261216144726_AddInventoryStockCounts | 0 | 16 | 1866 ms | 9d66d047b394 |
| 17 | 20261218195916_AddOrderActions | 0 | 17 | 1737 ms | 950b9f0e16eb |
| 18 | 20261219050736_AddInventoryReservations | 0 | 18 | 2618 ms | 07409cdeaa47 |
| 19 | 20261221114921_AddDeliverOrderAction | 0 | 19 | 1562 ms | 5313bffee12c |
| 20 | 20261222053057_AddAdminPasswordCredentials | 0 | 20 | 1607 ms | acbe5ad7d733 |

| Check | Result |
|---|---|
| History of `_a`, `_b`, `_c`, `_d` | Exactly the 20 expected ids, none missing, unknown or out of order |
| `_a` against `_b` | Identical: 32 tables, 292 columns, 99 indexes, 37 foreign keys, 18 check constraints |
| `_a` against a schema created directly from the EF model | Columns, indexes, foreign keys and checks identical. Three defaults exist only in the migrations, which is intended: they filled existing rows |
| Pending model changes | None |

The databases of the test suites were not all migrated to 20: migration and safety tests stop at earlier points on purpose.

## 4. Migration 3

| Question | Result |
|---|---|
| Is the SQL deterministic? | Yes. Two separate processes produced the same file |
| Are existing rows rewritten? | No. Two rows from before the migration kept all their values. The new column got the fixed time |
| Do new rows get the default? | Yes, `2026-09-10 20:00:00` without a value. A given value is kept |
| Do later migrations change it? | No. Migrations 4 to 20 left the rows unchanged |
| Are databases with the old version affected? | No. Database `_d` had the older default, as in the existing copy. Migrations 15 to 20 left the default, the definition and the row unchanged. Applying migration 3 again was refused, exit code 2 |
| Does the hash check work? | Yes. A script with one added line was refused |

The application always writes this column itself, so the default matters only for rows inserted by hand with SQL.

## 5. to 9. Test suites

All commands ran in `backend/` as `dotnet test tests/<project> --no-build --logger trx`, after a build without warnings. Suites with a database ran one after another, because they share MySQL and Redis.

| § | Suite, project | Total | Passed | Failed | Skipped | Duration | Exit code | Databases |
|---|---|---|---|---|---|---|---|---|
| 5 | Admin API, `Dharma.Admin.Api.Tests` | 876 | 875 | 0 | 1 | 6 min 26 s | 0 | `dharma_it_…` on 3307 |
| 6 | Integration, `Dharma.Integration.Tests` | 214 | 214 | 0 | 0 | 2 min 13 s | 0 | `dharma_it_…` on 3307 |
| 7 | Migration safety, `Dharma.MigrationSafety.Tests` | 76 | 76 | 0 | 0 | 1 min | 0 | `dharma_it_safety_…` on 3307 |
| 8 | Unit, `Dharma.Unit.Tests` | 1,056 | 1,056 | 0 | 0 | 7 s | 0 | None |
| 9 | Architecture, `Dharma.Architecture.Tests` | 53 | 53 | 0 | 0 | 3 s | 0 | None |

**Compared with your numbers**

- **Admin API:** 759 tests need MySQL, 116 do not. **Integration:** 154 and 60. Both suites ran completely, so all 913 are included.
- **83 safety tests:** 76 in their own project and 7 among the architecture tests. That is why architecture shows 53 and not 46.

Each single result: `evidence/test-results.csv`.

## 10. Runtime grants and append-only protection

I ran the existing procedure on database `_a` for a throwaway account and tried every operation on every table (`evidence/grants-matrix.txt`):

| Tables | Read | Update, delete | Alter, drop, truncate |
|---|---|---|---|
| 8 append-only tables | Allowed | **Refused** (1142) | Refused |
| Migration history | Allowed | **Refused**, insert too | Refused |
| 23 other tables | Allowed | Allowed | **Refused** |

- With real rows: insert, change and delete worked in `roles`. In `auth_audit_events` the insert worked, and update and delete were refused.
- Creating tables and databases was refused.
- The 73 existing grants tests passed as well.

## 11. Existing features

| Area | Tests passed |
|---|---|
| Checkout on the admin side and in the customer API | 185 and 64 |
| Cart, order creation, history and cancellation | 20 |
| Inventory: stock, receipts, counts, write-offs, history | 173 |
| Reservations and their expiry | 102 |
| Order actions, life cycle and delivery | 101 |
| Shops, catalogue and products | 114 |
| Restaurant Phase 1A rules | 168 |
| Administrator password sign-in | 1 sign-in test without MySQL; hashing and redaction in the unit tests |

Groups are formed by test class and do not cover every test.

## 12. Skipped tests and open risks

| Subject | Assessment |
|---|---|
| **1 skipped:** `ShopMigration_OnACopyOfTheDevelopmentData…` | Needs a copy of the Development data. The older copy exists, but it is a persistent database and was not authorised. Skipped in earlier runs too |
| **Administrator password sign-in not tested on MySQL** | The only sign-in test uses storage in memory. Storing the password, the lock after failed attempts and the `admin-credentials` command have no MySQL test. **Older gap, not caused by this work.** I recommend tests before production |
| Real Development data | This run used test data only. The rehearsal with a Development backup remains necessary (rollout step C) |
| A failed migration cannot be rolled back in MySQL | Backup before every real migration |
| Older builds still migrate at start | Do not start an older `Dharma.Api` in Development |

There were no failures, so nothing had to be analysed or repeated.

## 13. Cleanup

- I dropped my 6 databases by exact name, no wildcards (`evidence/dropped.txt`). The suites had already dropped their 143.
- The throwaway account is removed. The suites created 92 more accounts and roles and removed them all.
- **Compared with before the run:** database list, account list and global server settings are identical. All 28 tables of the older copy have the same checksums.
- Redis is empty, as before. No test host is running. The containers were already running and stay so.

## 14. Git

- Branch `feature/admin-panel-project`, HEAD `58c45609b7ac9c951cea67be7baaa284d7034913`, nothing staged or committed.
- Stashes unchanged: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`.
- `git status --short` was the same before and after the run; only this report was added afterwards. All 46 uncommitted files and all 41 migration files have the same checksums.

## 15. Development and Production

**Neither was contacted.** Every connection of this run named `127.0.0.1:3307`. The tests refuse any other MySQL port, and no API was started with Development settings. The safety tests do use the environment *name* "Development", but only with the isolated database. Of the Development container I read only Docker's port and volume information. No Production server exists.

## 16. Recommendation: migration safety protection

**Accept it.** All existing tests pass, all 20 migrations work with the new command, and migration 3 behaves as intended.

## 17. Recommendation: next task

1. **Commit the accepted work** once you ask for it. Everything since Phase 1A is uncommitted.
2. **First step of Phase 1B:** adapt the accepted Phase 1A rules to the approved statuses, archive and licence decisions. Domain code and unit tests only, no database. This needs your approval of §13, items 1 to 6, of the Phase 1B design.
3. **After that, separately:** the migration with the seven tables, on the isolated server.

I have stopped here. Phase 1B is not started.
