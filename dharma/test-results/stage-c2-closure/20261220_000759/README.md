# Stage C2 closure: checkout keys append-only, design document reconciled

2026-12-20, branch `feature/admin-panel-project`, HEAD `794ea479913c39b1c20568188160d1fef421401c`. Nothing staged or committed.

## Runtime account on `order_idempotency_records`

| Statement | Before | After |
|---|---|---|
| `SELECT` | allowed | allowed |
| `INSERT` (real checkout as this account) | allowed | allowed |
| `UPDATE` | **allowed** | refused, 1142 |
| `DELETE` | **allowed** | refused, 1142 |
| `TRUNCATE`, `DROP` | not granted | refused, 1142 |
| `REPLACE`, `ON DUPLICATE KEY UPDATE` | allowed by the grants, not tried | refused, 1142 |

Of 32 grants one differs: `grants-before-and-after.txt`. Same-key replay as this account gives the original answer, and no table changes.
The new test was run first against the unchanged script and failed there on the grant: `before-script-change-test.txt`.

## Suites, after a full rebuild with 0 warnings and 0 errors

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 848 | 0 | 0 |
| Architecture | 41 | 0 | 0 |
| Admin API | 707 | 0 | 1 |
| Customer integration | 150 | 0 | 0 |

Skipped as before: `DevDataCopyMigrationMySqlTests`, which needs a copy of the Development data. The document was edited while the suites ran; no code changed after the build.

## Files

| File | Content |
|---|---|
| `permission-tests-output.txt` | All 80 tests of runtime accounts with statements and MySQL errors |
| `grants-before-and-after.txt` | Exact grants |
| `after-script-change-test.txt` | First targeted run after the change |
| `suites.txt`, `build.txt`, `*.trx` | Build and suites |
| `databases-and-users-created-and-dropped.txt` | From the binary log: 109 databases, 98 users, all dropped; no statement names a deferred one |
| `mysql-*.txt`, `containers-*.txt` | Server UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e`, deferred resources and containers unchanged |
| `baseline-*.txt`, `final-*.txt` | Git state and SHA-256 |

Only `127.0.0.1:3307` and Redis `127.0.0.1:6380` were used. The script has not been applied to any permanent account.
