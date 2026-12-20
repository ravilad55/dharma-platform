# Stage C2: checkout service integration, evidence

2026-12-19, branch `feature/admin-panel-project`, HEAD `794ea479913c39b1c20568188160d1fef421401c`. Nothing staged or committed.

## Results

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 844 | 0 | 0 |
| Architecture | 41 | 0 | 0 |
| Admin API (77 new checkout tests included) | 703 | 0 | 1 |
| Customer integration | 150 | 0 | 0 |

Full rebuild of `Dharma.sln`: 0 warnings, 0 errors. Skipped, as before C2: `DevDataCopyMigrationMySqlTests`, which needs a copy of the Development data.
26 deliberate faults in the production code (mutations): all 26 made at least one checkout test fail.

## Files

| File | Content |
|---|---|
| `build.txt`, `backend-summary.txt`, `*.trx` | Build and the four suites |
| `checkout-test-output.txt` | Each checkout test with its output: database, server UUID, lock sequence, MySQL errors |
| `mutations.txt` | Each mutation and the tests that caught it. In the first pass the scratch copy had no grants script, so the runtime-account test failed in the control and in the first mutations as well; the clean control at the end passes 77 of 77. Number 18 did not compile at first and was repeated |
| `mysql-before.txt`, `mysql-after.txt` | UUID, databases, users, open transactions |
| `databases-and-users-created-and-dropped.txt` | From the binary log: 168 databases and 114 users created, all dropped |
| `containers-before.txt`, `containers-after.txt` | No container was restarted |
| `baseline-*.txt`, `final-*.txt` | Git state and SHA-256 of every file |

## Environment

Only `127.0.0.1:3307`, server UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e`. Every checkout test reads the UUID over its own connection before and after. Redis: `127.0.0.1:6380`.

## How to read "lost commit"

"Connection cut" is a real `KILL` of the connection before the commit. "Confirmation lost" is a real commit on the server, after which the test throws the error in the client.
"Server gone" blocks new connections in the client; the server itself is never stopped.
