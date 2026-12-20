# Stage C7: commerce rules and release closure

2026-12-20, branch `feature/admin-panel-project`, HEAD `794ea479913c39b1c20568188160d1fef421401c`, nothing staged or committed. MySQL 3307 (UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e` before and after), Redis 6380.

| Subject | State |
|---|---|
| C7-A, an empty cart belongs to no shop | Implemented, awaits review |
| C7-B, a changed price must be accepted | Implemented, awaits review |
| C9, largest order quantity | **BLOCKED:** confirmation by the product owner required. Nothing implemented |
| Privileges of permanent runtime accounts | Steps and checks written (28-C §9.4). **Not applied** |

## Final results (`checkpoint-5/`)

| Suite | Result |
|---|---|
| Build, complete | 0 warnings, 0 errors |
| Unit / Architecture | 848 / 46 passed |
| Admin API with MySQL | 839 passed, 1 skipped (`DevDataCopyMigrationMySqlTests`, needs a copy of Development data; skipped in C6 too) |
| Integration | 214 passed |
| Mobile | 253 passed; Android bundle builds |
| Mobile lint and types | Same findings as before C7 (`checkpoint-4.md`) |
| Deliberate faults | 12 of 12 backend, 8 of 8 mobile caught (`checkpoint-3/`) |

## Comparison before and after

- `sha256-before.txt` against the files now: only the source, test and document files of C7 differ. All evidence of earlier stages is unchanged.
- Databases and accounts on the test server are the same as before, including the deferred ones. No open transaction. Only the binary log has grown.
- No migration was added or changed.

## Release checklist (open)

1. Product owner confirms the rule for C9; then implementation and tests.
2. Operator corrects and checks the runtime accounts (28-C §9.4), after the migrations and before the new version starts.
3. Formal acceptance of C5, C6 and C7.
4. Deployment order of 28-C §9.2. Old and new customer API never side by side.

## Known issues (not changed)

- The quantity in the cart has no upper limit and can overflow; checkout refuses it.
- Stock is not shown in catalogue and cart (C10, deferred).
- The app was never run on a device or against a running API.

## Addition: Redis cannot release the lock of a cart change

Approved by the user on 2026-12-20, after the results above. The failure is logged (event 3243), and the customer gets the true result. Changed: `CartContracts.cs`, `CheckoutMySqlTests.CartChanges.cs` (5 new cases).
The cases fail without the correction and pass with it (`redis-release/without-fix.trx`, `with-fix.trx`). All four backend suites were run again after a complete rebuild: Unit 848, Architecture 46, Admin API 844 and 1 skipped, Integration 214, no failure.
The app was not changed, so its results above still apply.
