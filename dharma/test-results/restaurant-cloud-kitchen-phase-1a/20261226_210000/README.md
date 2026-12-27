# Restaurants and Cloud Kitchens: QA cleanup, baseline and Phase 1A

26 December 2026. **Phase 1A is implemented and tested. It is not accepted: that is your decision.** Nothing is staged or committed.

- The 11 abandoned QA files are deleted, and nothing else.
- Phase 1A adds 168 unit tests, and all pass. No existing suite got worse.
- Two Admin API tests fail. Both failed before Phase 1A and have nothing to do with food (§4).

## 1. Cleanup

Each file was checked right before its individual deletion: regular file, untracked, expected size. Paths are relative to `dharma/`.

| Deleted file | Bytes |
|---|---|
| `backend/Dockerfile.api` | 0 |
| `backend/Dockerfile.admin-api` | 0 |
| `backend/src/Dharma.Api/appsettings.QA.json` | 0 |
| `backend/src/Dharma.Admin.Api/appsettings.QA.json` | 0 |
| `backend/src/Identity/Infrastructure/QaOtpDeliveryProvider.cs` | 0 |
| `backend/tests/Dharma.Unit.Tests/QaOtpDeliveryProviderTests.cs` | 15801 |
| `infra/azure/qa/main.bicep` | 0 |
| `infra/azure/qa/qa.bicepparam.example` | 0 |
| `mobile/app.config.js` | 0 |
| `mobile/scripts/build-qa-apk.ps1` | 0 |
| `mobile/src/features/qa/QaEnvironmentBanner.tsx` | 0 |

- **Different name:** your list said `Dockerfile.qa` for both hosts. The files were called `Dockerfile.api` and `Dockerfile.admin-api`. They were the only Dockerfiles, untracked and empty, and are the ones the discovery report meant.
- The test file was the only one with content. It tested only the cancelled fixed-code OTP, and no tracked file uses its classes.
- The folders `infra/azure/qa`, `mobile/scripts` and `mobile/src/features/qa` are now empty and still on disk. Git does not track them.

## 2. Branch and working tree

| | Before | After |
|---|---|---|
| Branch | `feature/admin-panel-project` | the same |
| HEAD | `58c45609b7ac9c951cea67be7baaa284d7034913` | the same |
| Staged | nothing | nothing |
| Changed tracked files | none | 8: the unit test project file (one line) and 7 documents |
| New files | – | 6 domain files, 5 test files, `docs/architecture/29-restaurant-domain.md`, this report |

The 7 older untracked report files under `test-results/` have unchanged checksums.

## 3. Stashes

Both are intact: `stash@{0}` `ee619f5f9d011aad6e6dbaef58c044efc3f2255a` and `stash@{1}` `372a026e41298cbb8ab434efbcf2f675ccf40f70`.

## 4. Baseline, before any Phase 1A code

Backend commands ran in `backend/`, the others in `admin/` or `mobile/`. The database suites used only the isolated test containers (MySQL 3307, Redis 6380).

| Check | Command | Exit | Passed / failed / skipped |
|---|---|---|---|
| Backend build | `dotnet build Dharma.sln -nologo -v q` | 0 | 0 warnings, 0 errors |
| Unit | `dotnet test tests/Dharma.Unit.Tests/Dharma.Unit.Tests.csproj --no-build --nologo` | 0 | 888 / 0 / 0 |
| Architecture | the same for `Dharma.Architecture.Tests` | 0 | 46 / 0 / 0 |
| Admin API | the same for `Dharma.Admin.Api.Tests` | **1** | 871 / **2** / 1 |
| Integration | the same for `Dharma.Integration.Tests` | 0 | 214 / 0 / 0 |
| Portal types, lint, build | `npm run typecheck`, `npm run lint`, `npm run build` | 0, 0, 0 | – |
| Portal tests | `npm test` | 0 | 633 / 0 / 0 |
| Mobile types | `npm run typecheck` | **2** | TS5101 |
| Mobile lint | `npm run lint` | 0 | – |
| Mobile tests | `npm test` | none, see below | 490 / 0 / 0 |
| Expo configuration | `npx --no-install expo config --type public --json` | 0 | – |
| Android bundle | `npx --no-install expo export --platform android --output-dir <temporary folder>` | 0 | – |

All problems existed before Phase 1A, and none was changed:

- **`AdminEndpointPolicyTests.EveryEndpoint_IsAnonymousByIntent_OrNamesAnExplicitPolicy`:** "POST api/v1/auth/admin/login: anonymous but not in the allowlist". The committed administrator password feature added the endpoint, but the test's list was not extended.
- **`DeliverActionMigrationMySqlTests.UpDownUp_OnExistingData_ChangesOneCheck_AndNoRow`:** expects no later migration, but the same feature added `20261222053057_AddAdminPasswordCredentials`.
- **Skipped:** `DevDataCopyMigrationMySqlTests` needs a copy of the development data (`DHARMA_TEST_DEV_COPY`).
- **TS5101:** the `baseUrl` setting is deprecated and stops the type check early. With that message silenced, further errors appear, most of them because the test files lack the Jest types.
- **Jest does not exit** after its last test. I stopped the process, so there is no exit code for the baseline. The regression run used `--forceExit` and ended with 0.

The Restaurant module compiled and accepted tests, so nothing blocked Phase 1A.

## 5. Domain components

In `backend/src/Restaurant/Domain/`, without a reference to any other project:

| File | Content |
|---|---|
| `OutletServices.cs` | Outlet kind, fulfilment type, valid service combinations, the exception with a code |
| `Lifecycles.cs` | Status of businesses and outlets, actions, who may perform them |
| `OpeningHours.cs` | Weekly periods, closures, time zone, "open at this instant?" |
| `OrderAcceptance.cs` | Pause, decision with reason and code |
| `FoodAccess.cs` | Member roles, capabilities, access to outlets |
| `FoodMoney.cs` | Amounts in paise |

Tests: `Food*Tests.cs` in `backend/tests/Dharma.Unit.Tests/`.

## 6. Rules and transitions

The full rules, codes and the permission matrix are in `docs/architecture/29-restaurant-domain.md`.

- **Business:** PendingApproval → Approved → Suspended → Approved.
- **Outlet:** PendingApproval → Approved → Active → Deactivated → Active.
- Only administrators change a status. Every other transition is refused.
- An outlet of a suspended business takes no orders but keeps its own status. An approved business may have inactive outlets.

**Please check these choices. Your brief left them open:**

1. For a business, "approved" and "active" are one status.
2. Owners cannot deactivate an outlet, only pause it.
3. Owners and managers have the same capabilities in an outlet. Owners reach all outlets, managers only assigned ones.
4. Kitchen staff may pause the outlet, mark dishes as sold out and accept or reject orders. They may not cancel accepted orders.
5. If several reasons apply, the most lasting one is reported, for example "suspended" before "paused".
6. A restaurant may offer dine-in only. It then appears without ordering.

## 7. Unit tests

- **Unit suite: 1056 passed, 0 failed, 0 skipped.** That is 888 existing and 168 new tests.
- All instants are fixed. No test reads the machine's clock or relies on its time zone.
- Clock changes are tested with New York, because India has none.
- **Do the tests notice broken rules?** I broke 17 rules one at a time in a temporary copy outside the repository. Each time at least one test failed. One of the 17 had to be repeated, because the first edit had left the rule in place.

## 8. Architecture tests

46 passed, 0 failed. The module boundaries hold.

## 9. Retail regression, after Phase 1A

| Check | Baseline | After |
|---|---|---|
| Backend build | 0 warnings, 0 errors | the same |
| Admin API | 871 / 2 / 1 | 871 / 2 / 1, the same two tests |
| Integration | 214 / 0 / 0 | 214 / 0 / 0 |
| Portal tests | 633 / 0 / 0 | 633 / 0 / 0 |
| Portal types, lint, build | exit 0 | exit 0 |
| Mobile tests | 490 / 0 / 0 | 490 / 0 / 0 |
| Mobile types, lint | TS5101, exit 0 | the same |

The Expo configuration and the Android bundle were not repeated: no file in `mobile/` changed.

## 10. Open points and limitations

- The two Admin API failures, TS5101 and the Jest exit remain.
- Nothing uses the new rules yet. How they behave with a database, simultaneous changes and real sign-ins is untested.
- Not modelled: rejecting an application, closing a business for good, managing members.
- The dietary mark (decision 1) is documented but not in the code, because Phase 1A has no menu items.
- Time zones need IANA names. That worked on this Windows machine; Linux was not tested.
- Decisions 7 to 12 of the discovery report are open.

## 11. Database

No entity, migration or change to `DharmaDbContext`. No connection to a development or production database.

## 12. Interfaces

No endpoint, Identity role, portal, app, OTP, Azure, payment or delivery change. No package was installed. Pooja Samagri code is unchanged.

## 13. Recommended next task

1. **Review and accept Phase 1A**, especially the six choices in §6.
2. **A small separate task:** update the two outdated Admin API tests, so that the baseline is green before database work begins.
3. **Then Phase 1B, only with your approval:** the design of the tables for businesses, outlets, hours and members, first as a document. It needs decision 12, how the pending migrations reach the development database.

Phase 1B has not been started.
