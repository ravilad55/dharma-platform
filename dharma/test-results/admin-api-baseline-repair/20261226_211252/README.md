# Admin API baseline: repair of two outdated tests

26 December 2026. **The Admin API suite is green.** Only two test files changed; no production code did. Nothing is staged or committed.

| Admin API suite | Passed | Failed | Skipped | Total |
|---|---|---|---|---|
| Before | 871 | 2 | 1 | 874 |
| After | 875 | 0 | 1 | 876 |

The four additional passes are the two repaired tests and two new ones.

## 1. Causes

Both tests predate the administrator password sign-in (commit `58c4560`) and were not updated with it.

**`AdminEndpointPolicyTests.EveryEndpoint_IsAnonymousByIntent_OrNamesAnExplicitPolicy`**
- Message: "POST api/v1/auth/admin/login: anonymous but not in the allowlist".
- The endpoint is anonymous on purpose: `AdminPasswordLoginController` marks it `[AllowAnonymous]`, and whoever signs in has no token yet. The test's list lacked it.

**`DeliverActionMigrationMySqlTests.UpDownUp_OnExistingData_ChangesOneCheck_AndNoRow`**
- The test migrates only as far as `AddDeliverOrderAction` and then expected no pending migration. That held only while it was the newest one.
- The sign-in feature added `20261222053057_AddAdminPasswordCredentials`, which is correctly pending at that point.

## 2. Changed files

Both are in `backend/tests/Dharma.Admin.Api.Tests/`.

**`AdminEndpointPolicyTests.cs`**
- The sign-in endpoint is in the allowlist, with the reason.
- New test `TheAnonymousEndpoints_AreExactlyTheAllowlist`: the list must also have no entry whose endpoint is gone or protected by now.
- New test `ThePasswordSignIn_NeedsNoToken_ButAdmitsOnlyAdministratorsWithTheRightPassword`: an administrator gets a token. A wrong password, a shop owner with the right password and an unknown username all get 401 `invalid_credentials` and no token.

**`DeliverActionMigrationMySqlTests.cs`**
- "Nothing is pending" became a check of the exact order: the migration directly follows the reservations, exactly the migrations up to it are applied, and exactly the later ones are pending.
- A later migration, for example in Phase 1B, no longer breaks this test. Other tests still check that nothing is pending after a full migration.

## 3. Security

- No authorization rule, policy or endpoint changed. No test was removed or skipped, and no security assertion was weakened.
- All other admin endpoints still need a named policy. The tests for anonymous callers, customer tokens and forged administrator claims pass.
- According to the code, the sign-in limits attempts per username and per address, compares unknown usernames with a dummy hash, and gives the same answer for every refusal.
- **Remaining gap, not part of this task:** before this repair, no test covered the password sign-in. The attempt limits, inactive accounts and the operator command `admin-credentials` are still untested, and the architecture documents do not describe the feature.

## 4. Tests

The database tests used only the isolated containers (MySQL 3307, Redis 6380). Commands ran in `backend/`.

| Run | Command | Result |
|---|---|---|
| Targeted: both classes | `dotnet test tests/Dharma.Admin.Api.Tests/Dharma.Admin.Api.Tests.csproj --no-build --nologo --filter 'FullyQualifiedName~AdminEndpointPolicyTests\|FullyQualifiedName~DeliverActionMigrationMySqlTests'` | 12 passed |
| Full Admin API suite | the same without a filter | exit 0: 875 passed, 0 failed, 1 skipped |
| Architecture | the same for `Dharma.Architecture.Tests` | exit 0: 46 passed |
| Unit | the same for `Dharma.Unit.Tests` | exit 0: 1056 passed |

**Still skipped, for its original reason:** `DevDataCopyMigrationMySqlTests.ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections` needs a copy of the development data (`DHARMA_TEST_DEV_COPY`).

Architecture and unit tests were not required, because no policy or hosting code changed; they ran as an extra check. Integration, portal and mobile tests were not repeated.

## 5. Database

No entity, migration or `DharmaDbContext` change. No connection to a development or production database. The tests create and drop their own databases on the isolated server.

## 6. Git

- Branch `feature/admin-panel-project`, HEAD `58c45609b7ac9c951cea67be7baaa284d7034913`: unchanged. Nothing is staged.
- Compared with the start of this task, only the two test files and this report are new in `git status`.
- Stashes intact: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`.

## 7. Restaurant Phase 1A

Unchanged. The checksums of the 6 domain files, the 5 test files, the unit test project file and `29-restaurant-domain.md` are the same as before the task.
Because of that, `29-restaurant-domain.md` and `docs/AI_PROJECT_STATUS.md` still say that Phase 1A awaits acceptance, and the status document still lists the two failures.

## 8. Recommendation for Phase 1B

The backend baseline is ready. I suggest these steps, each after your approval:

1. **Update the documents:** Phase 1A accepted, the two failures fixed.
2. **Commit Phase 1A and this repair,** so that database work starts from a clean state.
3. **Decide on decision 12:** how the pending migrations reach the development database. Recommended: backup, rehearsal on a copy, then apply.
4. **Phase 1B as a design document first:** tables for businesses, outlets, services, hours, closures and members, with keys, constraints, concurrency control and a way back. Migration and code only after its review.

Phase 1B has not been started.
