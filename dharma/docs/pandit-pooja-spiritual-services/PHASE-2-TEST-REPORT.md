# Pandit management and verification (Phase 2): test report

**Date:** 2026-12-31. **Result:** every suite passed; one test is skipped as before. Base: `00a749a` plus the uncommitted work of Phases 1 and 2.
What was built: [implementation report](PHASE-2-IMPLEMENTATION-REPORT.md).

## 1. Results

| Suite | Command | Passed | Failed | Skipped |
|---|---|---|---|---|
| Backend build | `dotnet build Dharma.sln` | 0 warnings | 0 errors | – |
| Unit | `dotnet test tests/Dharma.Unit.Tests` | 1,342 | 0 | 0 |
| Architecture | `dotnet test tests/Dharma.Architecture.Tests` | 95 | 0 | 0 |
| Migration safety | `dotnet test tests/Dharma.MigrationSafety.Tests` | 76 | 0 | 0 |
| Integration | `dotnet test tests/Dharma.Integration.Tests` | 252 | 0 | 0 |
| Admin API | `dotnet test tests/Dharma.Admin.Api.Tests` | 1,346 | 0 | 1 |
| Portal | `npx vitest run` | 978 (68 files) | 0 | 0 |
| Portal, static | `npm run build`, `npm run lint`, `npm run format:check` | all passed | – | – |
| Mobile app | `npx jest --runInBand --forceExit` | 751 (54 files) | 0 | 0 |
| Browser with the real Admin API | Script outside the repository | 29 checks | 0 | – |

- Backend commands were run in `backend` with `--no-build --nologo`, and with `DHARMA_TEST_MYSQL` and `DHARMA_TEST_REDIS` pointing to the isolated test containers (ports 3307 and 6380).
- **Skipped:** `DevDataCopyMigrationMySqlTests.ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections`. It needs a copy of the Development data and was skipped in Phase 1 too.
- The mobile suite does not end by itself, so it is run with `--forceExit`.
- The portal build shows the known note about the size of one file.

## 2. What the new tests cover

| Topic | Covered by |
|---|---|
| Profile editing: rights, version, private numbers, audit without content | API, unit, portal |
| Replacing the account: effect, refusals, independence of the verifier | API, portal, browser |
| Two replacements at once; replacing and revoking at once; one account for several Pandits; failure halfway | Tests with simultaneous requests on MySQL |
| Creating with a key: repetition, other content, two at once, restart, key of another administrator, missing or invalid key | API, simultaneous requests |
| Migration: up, down and up again; refusal to go back once data exists; constraints; rights of the runtime user | Schema tests on MySQL |
| Access of administrators, Pandits, other partners, customers and visitors | API, portal |
| Every administrator page and dialog, and the page for Pandits | Portal |
| The path from creating to deactivating, also on a phone-sized screen | Browser |

## 3. Planted faults

To check that the tests notice mistakes, faults were built into copies outside the repository. **All 14 were caught.** The unchanged backend copy passed the same 23 tests.

| # | Fault in the backend | Failing tests aimed at it |
|---|---|---|
| 1 | Content is not compared for a repeated key | 2 |
| 2 | No lock for the key | 2 |
| 3 | The verifying administrator may become the account | 1 |
| 4 | An administrator may take over a verified Pandit | 1 |
| 5 | An account of another Pandit is accepted | 3 |
| 6 | The old membership is not revoked | 5 |
| 7 | Profile content is written to the audit | 1 |
| 8 | An outdated profile version is accepted | 1 |
| 9 | The account is not locked | 2 |

Faults in the portal: verifying with a failed check; a new key for each attempt; replacing without confirmation; deciding about the own profile; the wrong version when activating.

The backend faults were run three at a time. In six of the runs `AReplacement_IsNoWayAroundTheIndependenceOfTheVerification` also failed, but already while signing in. That failure is **not counted** above. Fault 1 was repeated alone, and it did not occur. The likely cause: parallel runs use the same phone numbers and share the sign-in lock in Redis. Run this suite only once at a time.

## 4. Defects found and corrected

| Found by | Defect | Correction |
|---|---|---|
| Portal tests | The page named activation before verification as the next step | Order corrected |
| Screenshots of the browser check | After a refused account, the message stayed when another account was chosen and seemed to be about that one | Message goes with the choice, in "Link account" and "Replace account". It stays after somebody else's change or an unknown outcome. Four tests added |

After the second correction the portal suite, the build and the browser check were repeated in full. The numbers above are from that run.

The other first failures were mistakes in the new tests, not in the product.

## 5. Existing tests that were changed

No test was removed or weakened.

| Test | Change | Reason |
|---|---|---|
| `ApiStartupMySqlTests`, `ReservationMigrationMySqlTests` | Numbers and names of migrations | One more migration |
| `RuntimeGrantsMySqlTests`, `LedgerProtectionTests`, `AppendOnlyGuardTests` | New table added | It is append-only |
| `PanditProviderAccessTests`, `PanditProviderApiMySqlTests` | New endpoints added | Same access rules |
| `PanditProviderSchemaMySqlTests` | Check for a complete model moved to the test of the new migration | Only the newest migration can match the model |
| `Sidebar.test`, `partnerSignIn.test` (portal) | "Pandits" is no longer a planned module; one more question at sign-in | Intended change |

## 6. Known and unchanged

- Two older stress tests for orders can fail with "Too many connections" when they run at the same moment. This was seen in Phase 1; they passed this time.
- The previously observed time limit failure of a catalogue test did not occur.

## 7. Not tested

- No Development or Production database, no real SMS, no real people or data.
- No load test.
- The mobile app was only tested for regression; nothing in it was changed.
