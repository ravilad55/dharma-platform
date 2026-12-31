# Pooja catalogue and samagri (Phase 3): test report

**Date:** 2026-12-31. **Result:** every suite passed; one test is skipped as before. Base: `00a749a` plus the uncommitted work of Phases 1 to 3.
What was built: [implementation report](PHASE-3-IMPLEMENTATION-REPORT.md).

## 1. Results

| Suite | Command | Passed | Phase 2 | Failed | Skipped |
|---|---|---|---|---|---|
| Backend build | `dotnet build Dharma.sln` | 0 warnings | – | 0 errors | – |
| Unit | `dotnet test tests/Dharma.Unit.Tests` | 1,418 | 1,342 | 0 | 0 |
| Architecture | `dotnet test tests/Dharma.Architecture.Tests` | 102 | 95 | 0 | 0 |
| Migration safety | `dotnet test tests/Dharma.MigrationSafety.Tests` | 76 | 76 | 0 | 0 |
| Integration | `dotnet test tests/Dharma.Integration.Tests` | 258 | 252 | 0 | 0 |
| Admin API | `dotnet test tests/Dharma.Admin.Api.Tests` | 1,373 | 1,346 | 0 | 1 |
| Portal | `npx vitest run` | 1,071 (72 files) | 978 | 0 | 0 |
| Portal, static | `npm run build`, `npm run lint`, `npm run format:check` | all passed | – | – | – |
| Mobile app | `npx jest --runInBand --forceExit` | 751 (54 files) | 751 | 0 | 0 |
| Browser with the real Admin API | Script outside the repository | 19 checks | – | 0 | – |

- Backend commands were run in `backend` with `--no-build --nologo`, and with `DHARMA_TEST_MYSQL` and `DHARMA_TEST_REDIS` pointing to the isolated test containers (ports 3307 and 6380). Databases were disposable `dharma_it_*` ones.
- **Skipped:** `DevDataCopyMigrationMySqlTests.ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections`. It needs a copy of the Development data and was skipped in earlier phases too.
- The mobile suite does not end by itself, so it is run with `--forceExit`. No file of the mobile app was changed.

## 2. What the new tests cover

| Topic | Covered by |
|---|---|
| Every state with every step; contradictory states; limits of each field; contact data | Unit |
| From a draft to customers; a second version replaces the first only when it is published | API on MySQL, browser |
| An administrator without the additional role can decide nothing; the role acts on the next request | API, architecture, portal, browser |
| Names, order and activation of categories; no deletion | API, portal |
| Link to a product: only a reference; hidden as soon as the shop hides the product; stock unchanged | API |
| Customers get no drafts, notes, administrators or versions | API, architecture |
| Switch: off outside Development and Test | Integration, API |
| Simultaneous approval and edit, two edits, two new versions, publishing while the category is deactivated, two equal categories, a lock held too long | Simultaneous requests on MySQL |
| Migration up, down, up; refusal to go back with data; constraints; rights of the runtime user | Schema tests on MySQL |
| A released version cannot be changed | Guard tests |
| All pages, dialogs, outdated versions, lost answers, field messages | Portal |
| Catalogue has no connection to carts, orders, stock or Food; amounts are never floating point | Architecture |

## 3. Planted faults

To check that the tests notice mistakes, faults were built into copies outside the repository.

**Portal, 8 of 8 caught:** decisions offered to everybody; hidden product in the preview; rejection without a reason; second creation after a lost answer; outdated draft sent again; price calculated with floating point; wrong version published; product link lost.

**Backend, 9 of 9 caught; the unchanged copy passed all 20 tests:** publishing in an inactive category; inactive category still visible to customers; decisions open to every administrator; id of a hidden product sent to customers; version not compared; unpublished Poojas visible to customers; released version can be changed; unknown product accepted; unknown category accepted.

## 4. Defects found and corrected

| Found by | Defect | Correction |
|---|---|---|
| Browser check | The portal keeps loaded data for 30 seconds. "Edit" opened from the page of a Pooja would have loaded without end, and a new category of a colleague was not offered. The portal tests used other settings and did not notice | Pages of the catalogue always ask again. Two tests with the real settings; both fail without the correction |
| API tests | A quantity was `1.500` after reading and `1.5` after creating | Same form everywhere |
| Screenshots | Headings in the preview were far too large, and it had no visible title | Corrected |

After the last correction, the portal suite and the static checks were repeated in full. The browser check was repeated on the final version afterwards: all 19 checks passed again.

## 5. Existing tests that were changed

No test was removed and no rule was weakened. New tables, roles and endpoints made these changes necessary:

| Test | Change |
|---|---|
| `RuntimeGrantsMySqlTests`, `ReservationMigrationMySqlTests`, `LedgerProtectionTests`, `AppendOnlyGuardTests` | `pooja_events` added to the append-only tables |
| `ApiStartupMySqlTests` | One more migration |
| `AdminEndpointPolicyTests` | New policy known; new test for the endpoints of the approver |
| `AdminRoleManagementApiTests` | List of manageable roles has one more |
| `PanditProviderConcurrencyMySqlTests` | Two more services registered |
| `PanditProviderSchemaMySqlTests` | The check "model and migrations agree" moved to the newest schema test |
| `PanditProviderAccessTests` | One more allowed file |
| `AdminApiFactory`, `ShopApiDriver`, `TwoHosts`, `openPortal`, `roles.test.ts`, `AccessControlPage.test.tsx` | Helpers and tests for the new role |

## 6. Not tested

- Real phones and iOS: the app was not changed.
- Screen readers. Only roles and names are checked automatically.
- Large catalogues. The search is not supported by an index, see the [database design](PHASE-3-DATABASE-DESIGN.md), section 5.
