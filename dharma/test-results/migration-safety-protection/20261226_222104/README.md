# Migration safety protection (authorisation 7)

26 December 2026. **Built and tested on the isolated server. Not committed. Development and Production were not contacted.**

**Result:** starting an API no longer changes a database, the EF tools have no default database, and only the new command `dharma-migrate` applies migrations, after checking the target, the server, the history and the reviewed SQL.

**Two things to know first**

1. **Both APIs now refuse to start in Development** until its six pending migrations are applied. They name the missing migration and stop. This is the approved design, but it affects daily work immediately.
2. **The MySQL-backed regression suites were not run** (913 tests). They apply all migrations, including the six pending ones, to throwaway databases, which your restrictions excluded. See §6.

---

## 1. Files changed

| File (`backend/`) | Change |
|---|---|
| `src/Dharma.Api/Program.cs` | Migration and seeding removed; read-only schema check added |
| `src/Dharma.Admin.Api/Program.cs` | Read-only schema check added; comment corrected |
| `src/Dharma.Api/Dharma.Api.csproj` | EF design package removed, so the EF tools cannot start from an API |
| `src/Dharma.Infrastructure/Persistence/DevelopmentDatabase.cs` | **Deleted** (migrated and seeded at start) |
| `…/Persistence/DharmaDbContextFactory.cs` | No default database, see §3 |
| `…/Persistence/DatabaseTarget.cs` | New: the allowed targets |
| `…/Persistence/DatabaseSchemaCheck.cs` | New: read-only check at start and in `/health/ready` |
| `src/Dharma.Infrastructure/DependencyInjection.cs` | Registers that check |
| `…/Migrations/20260910200000_IdentityCustomerAndAudit.cs` | **One line**, see below |
| `src/Dharma.Migrator/` | New: the command, 5 files |
| `tests/Dharma.MigrationSafety.Tests/` | New: 76 tests |
| `tests/Dharma.Architecture.Tests/MigrationSafetyTests.cs` | New: 7 tests |
| `Dharma.sln` | The two new projects |

Documents: new `docs/development/database-migrations.md`; updated `local-development.md`, documents 22 and 23, `AI_PROJECT_STATUS.md`, and a note in the Phase 1B design.

**The changed migration, please review:** migration 3 used the current time as the default of `users.UpdatedAt`. Its SQL was therefore different on every run and could never match a reviewed file. It is now a fixed time. Databases that already have this migration are not affected, because it never runs again.

No package was installed or updated. The new test project uses versions that the other test projects already use.

## 2. Startup

| | Before | Now |
|---|---|---|
| Customer API in Development | Applied every pending migration, wrote sample data | Reads the history. Stops if a migration is missing |
| Admin API in Development | Did not migrate | The same check |
| Both APIs elsewhere | Did not migrate | Start, log an error, `/health/ready` answers 503 until the schema is complete |

- There is no exception for any environment.
- No API refers to the migration program or starts another program. Architecture tests check both.
- Sample data now comes from `dharma-migrate seed`.

## 3. EF design-time factory

| Call | Result |
|---|---|
| No target | Refused: "Name the database explicitly; there is no default" |
| `-- --offline` | Creates migrations and SQL; cannot open a connection |
| `DHARMA_DESIGNTIME_CONNECTION` | Only `127.0.0.1:3307` and `dharma_it_*`; missing or invalid parts are refused |
| `--connection` added by hand | Refused. EF replaces the connection after the factory has checked it, so the check is repeated whenever a connection opens |
| An API as startup project | Refused by the EF tools |

The connection string of the APIs is ignored.

## 4. The command

`status` (read-only), `script` (no database), `apply` and `seed`. How to use it: `docs/development/database-migrations.md`.

| Your requirement | Check in `apply` |
|---|---|
| Target environment | `--target` is required; only `isolated-test` and `development` exist; host, port and database name must match |
| Server identity | `@@server_uuid` equals `--server-uuid` |
| Database identity | `--database` equals the name in the connection and the one the server opened |
| Starting migration | The history is **exactly** the list up to `--from` |
| Target migration | `--to` is a full id; there is no "latest" |
| Reviewed SQL | The file has the recorded SHA-256, **and** is byte for byte the SQL of this build |
| No concurrent run | A MySQL lock on the connection that migrates; it ends with it, also after a crash |
| No unexpected history | Unknown ids, gaps, and tables without a history are refused |

Exit codes: 0 done, 2 refused and unchanged, 1 failed during the change. In the last case it says that the schema may be half migrated and that the backup must be restored.

**Differences from the approved design**

- **`production` is always refused.** No production server exists, so there is nothing to compare with. It needs its own entry later.
- **The command never goes back,** not even on the isolated server.
- The reviewed file itself is required, not only its hash.
- EF runs the statements, not the file. A test compares both for all 20 migrations, without a database.

## 5. Security

- Neither command nor factory prints connection strings, account names or passwords. MySQL messages that could contain an account or stored values are reduced to their number. Tests look for the account and password in the output.
- The built-in local password is gone from the source code. An architecture test keeps it out.
- The connection comes only from an environment variable, never from an argument.

## 6. Tests

| Suite | Passed | Failed |
|---|---|---|
| Migration safety, without a database | 48 | 0 |
| Migration safety, command on MySQL | 8 | 0 |
| Migration safety, start of both APIs on MySQL | 20 | 0 |
| Architecture (46 older, 7 new) | 53 | 0 |
| Unit | 1056 | 0 |
| Admin API, only tests without a database | 116 | 0 |
| Integration, only tests without a database | 60 | 0 |

**Not run:** 759 Admin API and 154 integration tests need MySQL. Without the test variables they refuse to start, as intended. One older Admin API test is skipped as before. The solution builds without warnings.

| You asked for | Proof |
|---|---|
| APIs never migrate | Both real APIs started as Development, Test and Production, against an empty database, one that is six migrations behind, and one with a complete history. Definitions, rows and history were identical afterwards. An account with read rights only gave the same result |
| Tooling refuses a missing target | 18 unusable connections, and the real `dotnet ef` |
| Unexpected targets | Wrong server, port, host, database name, target name |
| Unexpected history | Unknown migration, gap, wrong start, second run, tables without a history |
| Altered SQL | Changed file, wrong hash, changed file with a matching hash, script for another range |
| Concurrency | A held lock, and six commands at once: one ran, five were refused |

**Do the tests notice defects?** In a separate copy, 11 protections were removed one at a time: server identity, database name, lock, history, hash, SQL comparison, check on opening, default database, target rules, fixed time, and an API that migrates. **Tests failed for all 11;** the control run passed.

**How the pending migrations stayed out:** test databases go up to migration 14 at most, the last one applied on Development by the records. For "complete history" the tests only added the missing ids to the history table of a throwaway database.

Logs: `evidence/`.

## 7. Databases contacted

- **Only the isolated MySQL server on `127.0.0.1:3307`** and its Redis on 6380, with new `dharma_it_safety_*` databases. All of them and the temporary accounts were removed; I checked.
- **Development and Production: no connection.** The API tests never read the file with the Development address, and compare the target before the start. For the `dotnet ef` checks the API setting pointed to a port without a server.
- `dotnet ef database update` was not run. No Restaurant migration was created.

## 8. Git

- Branch `feature/admin-panel-project`, HEAD `58c45609b7ac9c951cea67be7baaa284d7034913`, nothing staged, no commit.
- Stashes unchanged: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`.
- The Phase 1A code and tests and the two repaired Admin API tests have unchanged checksums.

## 9. Remaining risks

| Risk | What to do |
|---|---|
| **Older branches, commits and builds still migrate at start** | Do not start an older `Dharma.Api` in Development |
| Direct SQL, or an API account with schema rights | The code cannot prevent this. Development's own account probably has these rights; separate accounts would |
| The server UUID of Development is not recorded | Record it in rollout step A and compare against that record, not against `status` output just before `apply` |
| A failed migration cannot be rolled back in MySQL | Backup and rehearsal, as in the rollout plan |
| The six pending migrations have not been applied with this command | Rehearsal, rollout step C |
| MySQL-backed regression suites not run since this change | Run them once you allow it; they use throwaway databases only |
| CI runs the new architecture tests, but not the new safety project | Add it to CI if you wish |
