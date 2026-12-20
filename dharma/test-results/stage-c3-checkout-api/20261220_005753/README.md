# Stage C3: checkout API and error handling, evidence

2026-12-20, branch `feature/admin-panel-project`, HEAD `794ea479913c39b1c20568188160d1fef421401c`. Nothing staged or committed.

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 848 | 0 | 0 |
| Architecture | 41 | 0 | 0 |
| Admin API | 707 | 0 | 1 |
| Customer integration (37 new checkout HTTP tests included) | 187 | 0 | 0 |

Full rebuild of `Dharma.sln`: 0 warnings, 0 errors. Skipped as before: `DevDataCopyMigrationMySqlTests`, which needs a copy of the Development data.

The new tests ran first against the unchanged controller: 25 passed, 12 failed. Those failures were the missing `items`, the generated id in the ledger, an internal message in a `422`,
a replay that was not identical to the byte (`"deliveryFee":0` and `0.00`), and one mistake in the test itself (a `500` has no `X-Correlation-ID` header, only the id in the body). After the change all 37 pass.

| File | Content |
|---|---|
| `checkout-api-test-output.txt` | Every HTTP test with the answers it received, database and server UUID |
| `before-controller-change-test.txt`, `after-controller-change-test.txt` | The two runs described above |
| `suites.txt`, `build.txt`, `*.trx` | Build and suites |
| `databases-and-users-created-and-dropped.txt` | From the binary log: everything created was dropped, nothing deferred was named |
| `mysql-*.txt`, `containers-*.txt` | Server UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e`, deferred resources and containers unchanged |
| `baseline-*.txt`, `final-*.txt` | Git state and SHA-256 of every file |

"Refused" in these tests means: row count and checksum of the ten order, stock and cart tables are the same before and after the request.
"Busy" is a real row lock held for three attempts. "Unknown" is a real commit whose confirmation the test withholds from the client.
