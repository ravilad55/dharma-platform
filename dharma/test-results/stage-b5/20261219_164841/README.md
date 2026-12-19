# Stage B5: inventory stock history API and portal (2026-12-19)

| File | Content |
|---|---|
| `baseline-git.txt`, `baseline-sha256.txt` | Branch, HEAD, status and file hashes before the work |
| `final-git.txt` | The same afterwards, with the files changed by B5 |
| `environment.txt` | Variables of the test runs (Test environment, ports 3307 and 6380) |
| `build.txt` | Full rebuild, warnings as errors: 0 warnings, 0 errors |
| `backend-summary.txt`, `Unit.trx`, `Architecture.trx`, `Admin.Api.trx`, `Integration.trx` | Final run: 834, 36, 585 (1 skipped) and 150 passed |
| `portal-static-checks.txt`, `portal-tests-run1.txt`, `portal-tests-run2.txt`, `portal-build.txt` | Typecheck, lint, format, 512 of 512 twice, build |
| `mutations.txt` | Six deliberate defects, all detected |
| `browser/` | Screenshots, `api-requests-responses.json`, `network-history.json`, `browser-results.txt` (76 of 76), `run.mjs` |
| `mysql-before.txt`, `mysql-after.txt` | Server UUID, databases and accounts: identical |
| `databases-and-users-created-and-dropped.txt` | From the binary log: 378 created, the same 378 dropped |
| `run-1/` | First full run. One architecture test failed: the rule listing the readers of `orders` did not know the new one yet |
| `browser-attempt-1-script-error/` | First browser run, stopped by an error in the script: it expected a row that the portal's 30-second cache did not show |

**Privacy:** `InventoryHistoryMySqlTests.NoAnswer_ContainsAnythingAboutACustomer_AndOnlyAdministratorsSeeTheNamesOfStaff` in `Admin.Api.trx`, and the "nothing about the customer" checks in the browser results.
**Other shops:** `InventoryHistoryMySqlTests.AnotherShopsHistory_CannotBeRead_WhateverTheRouteOrTheParametersSay`. Requests and answers are in the test output in `Admin.Api.trx`.

**Fixtures in the browser run:** users and the shop owner's role, orders with addresses and their reservations (checkout does not reserve yet), one release by a customer (the customer API was
not started), and one movement of an unknown type. Everything else went through the real Admin API.

**Not used:** the Development database, `Dharma.Api` as a running service, and Docker other than `docker exec` into `dharma-test-mysql-1`. The API process had connections to 127.0.0.1:3307 and
127.0.0.1:6380 only (`browser/api-process.txt`). `dotnet ef database update` ran only against the temporary `dharma_e2e_b5_*` databases, which are dropped. Nothing was staged or committed.
