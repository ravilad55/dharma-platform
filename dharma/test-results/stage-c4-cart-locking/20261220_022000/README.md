# Stage C4: cart changes lock the cart row, evidence

2026-12-20, branch `feature/admin-panel-project`, HEAD `794ea479913c39b1c20568188160d1fef421401c`. Nothing staged or committed.

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 848 | 0 | 0 |
| Architecture (5 new) | 46 | 0 | 0 |
| Admin API (49 new, all in `CheckoutMySqlTests`) | 756 | 0 | 1 |
| Customer integration (11 new HTTP races) | 198 | 0 | 0 |

Full rebuild of `Dharma.sln`: 0 warnings, 0 errors. Skipped as before: `DevDataCopyMigrationMySqlTests`, which needs a copy of the Development data.

**The defect.** The HTTP races ran first against the unchanged code: 6 passed, 5 failed. Increasing, changing, removing and clearing answered `500` when they waited for a checkout; the fifth failure was a cart that stays
locked, where the change did not answer `409 cart_concurrent`. After the change all 11 pass.

| File | Content |
|---|---|
| `http-races-before-change.txt`, `http-races-after-change.txt` | The two runs described above, with the answers received |
| `cart-race-test-output.txt` | Every cart and race test of the final run, with database and server UUID |
| `service-tests.txt` | `CheckoutMySqlTests` alone, 127 passed |
| `code-faults.txt` | Seven deliberate faults in the new code. Each made tests fail; the original code passes again |
| `suites.txt`, `build.txt`, `*.trx` | Build and suites |
| `databases-and-users-created-and-dropped.txt` | From the binary log, up to the end of the suites. Nothing deferred was named |
| `mysql-*.txt`, `containers-*.txt` | Server UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e`, databases, users and containers |
| `git-*.txt`, `sha256-*.txt` | Git state and SHA-256 of modified and new files |

Races are steered: the first request is held before its commit until MySQL reports (`performance_schema.data_locks`) that the second one waits for the cart. Over HTTP the Redis key is deleted at that moment, as if its ten seconds were over.
"Unchanged" means: row count and checksum of every table are the same.

Two fault runs were ended by a time limit and left their temporary databases, `dharma_it_orderact_374cccdcd2d94af1a142ba58db56f87e` and `dharma_it_orderact_682af18e0588420ebbbaecca137e57f4`. Both were created by this stage, were unused,
and were dropped by hand afterwards. `mysql-after.txt` was taken after that.
