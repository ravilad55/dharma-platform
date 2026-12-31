# Pandit foundation (Phase 1): implementation report

**Date:** 2026-12-31. **Status:** implemented and tested, uncommitted, awaiting review. Nothing of Phase 2 was started.
Details: [API design](PHASE-1-API-DESIGN.md), [database design](PHASE-1-DATABASE-DESIGN.md), [decision register](PHASE-0-DECISION-REGISTER.md).

## 1. Summary

Administrators can create a Pandit, link an account, record a verification, and activate or deactivate the provider. A Pandit with an active membership can read the own profile and its states. Customers see no change. There are no pages for this yet; the functions exist only as endpoints of the Admin API.

The Phase 0 documents were compared with the code before the work began. No conflict was found, and none of the stop conditions of the order occurred.

## 2. Model

| Part | Meaning |
|---|---|
| Partner organisation (existing) | Legal name and display name |
| Provider (new) | Makes the organisation a provider of services: active or inactive |
| Pandit (existing table, extended) | Profile, and the present state of the verification |
| Verification history (new) | Each step with administrator, time, reason, note and checks |
| Membership (existing) | Links an account to the organisation: active or revoked |

The three states are independent. Nothing changes a second one silently: revoking a verification leaves the provider active, and the field `missing` then reports `not_verified`. Later phases must show or book a Pandit only if `missing` is empty.

## 3. Rules

1. A new Pandit is inactive, pending and without an account.
2. "Verified" needs all four checks passed and an active linked account.
3. "Active" needs a verified Pandit and an active linked account.
4. An administrator whose account is or was linked to the Pandit cannot decide about its verification.
5. One active account for each Pandit, one Pandit for each account.
6. While the Pandit is verified, no other account can be linked. While the provider is active, its account cannot be taken away.
7. The numbers and copies of identity documents have no place in the database, and texts that look like such a number are refused.

"Verified" means only that Dharma performed these checks. It is no certificate and no accreditation.

## 4. Files

| Area | New | Changed |
|---|---|---|
| Domain, `src/Pandit/Domain` | `PanditProvider`, `PanditVerification`, `PanditCodes` | – |
| Application, `src/Pandit/Application` | `PanditProviderContracts`, `PanditProviderStore`, `PanditInput`, `PanditAdministrationService`, `PanditPartnerService` | project file (access for Infrastructure and the tests) |
| Infrastructure | `PanditProviderModel`, `EfPanditStore`, `EfPanditTransactions`, migration `20261230182851_AddPanditProviders` | `DharmaDbContext`, `PanditRecords`, `DependencyInjection`, model snapshot |
| Admin API | `AdminPanditsController`, `PartnerPanditsController`, `PanditEndpoint`, `PanditModels` | `AdminAuthorization` (new policy), project file (reference to the Pandit application) |
| Scripts | – | `scripts/db/runtime-user-grants.sql` (two more append-only tables) |
| Tests | `PanditProviderTests`, `PanditProviderAccessTests`, `PanditProviderSchemaMySqlTests`, `PanditProviderApiMySqlTests`, `PanditProviderConcurrencyMySqlTests` | See below |

Nine existing test files were changed. No existing check was weakened.

- **Lists extended** with the new tables, endpoints or migration: `LedgerProtectionTests`, `FoodPartnerAccessTests`, `AppendOnlyGuardTests`, `RuntimeGrantsMySqlTests`, `ReservationMigrationMySqlTests`, `AdminEndpointPolicyTests`.
- **Number of migrations:** `ApiStartupMySqlTests` expects 29 instead of 28 and 15 missing instead of 14. `FoodOrderProgressSchemaMySqlTests` now finds its migration by name and no longer expects it to be the last one.
- **Preparation:** `ApplyMySqlTests` writes the sample data of Development into an old schema that only pretends to be complete. That schema now gets the six new columns of `pandits`. A new test writes the same sample data into a really migrated database.

No package was added.

## 5. Tests

All MySQL tests ran on the isolated test server (`127.0.0.1:3307`) in databases that they create and drop themselves.

| Suite | Command | Passed | Failed | Skipped |
|---|---|---|---|---|
| Unit | `dotnet test tests/Dharma.Unit.Tests --no-build` | 1,328 | 0 | 0 |
| Architecture | `dotnet test tests/Dharma.Architecture.Tests --no-build` | 95 | 0 | 0 |
| Admin API | `dotnet test tests/Dharma.Admin.Api.Tests --no-build` | 1,329 | 0 | 1 |
| Integration (Customer API) | `dotnet test tests/Dharma.Integration.Tests --no-build` | 252 | 0 | 0 |
| Migration safety | `dotnet test tests/Dharma.MigrationSafety.Tests --no-build` | 76 | 0 | 0 |
| **Backend** | | **3,080** | **0** | **1** |
| Portal | `npm test` in `admin` | 902 | 0 | 0 |
| Mobile app | `npm test` in `mobile` | 751 | 0 | 0 |

`dotnet build Dharma.sln` ends without warnings or errors. The skipped test needs a copy of the development data and was skipped before as well. Before Phase 1 the backend had 3,022 passed tests.

These are the final runs. Earlier runs had failures:

1. **Eight existing tests assumed 28 migrations or the old schema.** Their expectations or preparation were adapted, see section 4.
2. **Two existing stress tests for orders failed once with "Too many connections"** (`WorkersAndEveryActionAtOnce_LeaveOrdersAndStockInAgreement` and `AllActionsAtOnce_LeaveOrdersAndStockInAgreement`). Each can open up to 100 connections and the test server allows 151, so they can fail when they happen to run at the same moment. They also failed when only these two ran together, without any Pandit test. Each passes alone (three of three), and the next full run was green. The tests were not changed. This can happen again until they are kept apart; that is a proposal, not done here.

After the app tests had passed, Jest did not end by itself and was stopped by hand.

The new tests cover, among others: all steps of the states; each endpoint with four kinds of callers who are not allowed; wrong, missing and outdated versions; somebody else's Pandit; revoked membership and inactive account; a person with both a food business and a Pandit profile; simultaneous decisions and links; a lock that is held too long; the migration up, down and up again on existing data; the rights of the runtime user.

**Counter-check:** five faults were planted in a separate copy of the source: missing lock on the account, decision about the own profile after the membership was revoked, missing membership check for reading, taking the account from an active provider, and a note in the audit. Each was found by the intended test.

**Found by the new tests and corrected:** linking an account took its locks in the wrong order and was refused with an error by the guard. The order is now correct.

## 6. Compatibility

| Existing part | Result |
|---|---|
| `GET /api/v1/pandits`, `/pandits/{id}`, `/pandits/{id}/services` and the availability endpoints | Unchanged code. A test confirms that they still serve the old catalogue and never a new Pandit |
| Table `pandits` | Extended with six columns. Existing rows are unchanged |
| `pandit_services`, `booking_slots` | Unchanged, not used by the new parts |
| Old Pandit rows | Invented test data. Not converted; 404 for administrators here |
| Food, samagri, cart, checkout, orders, sign-in | Code unchanged. The shared policy list and the shared table for memberships are used, not altered |
| Admin portal and mobile app | No file changed |

Nothing was removed. Removing the old tables or endpoints needs a separate approval.

## 7. Limitations

1. No list, search or editing of Pandits. Who creates one must keep its id until Phase 2 adds the list.
2. No pages in the portal. The portal recognises partners by their food business, so a Pandit who signs in sees no page yet.
3. Creating is not protected against a repeated request: sending it twice makes two profiles, as with food businesses.
4. Working hours, days off, service areas and a table for languages were planned for Phase 1 in the roadmap. The order excludes availability and D5 is open, so they were left out. Languages stay in the existing column.
5. A Pandit sees "rejected" or "revoked", but not why. What to show is a decision for Phase 2.
6. Notes are free text. The check for numbers recognises patterns only; administrators must still not enter such data.
7. No SMS provider exists for Production, so no Pandit can sign in there yet.

## 8. Risks

| Risk | Handling |
|---|---|
| Program deployed before the migration: the customer API would fail when it reads `pandits` | Order of steps in the database design, section 7 |
| Rights script not called again after the migration: the runtime user cannot use the new tables | Same place |
| Rules for recording an identity check are not confirmed by a lawyer (question A4) | Clarify before real Pandits are entered |
| An active provider whose verification was revoked | Reported by `missing`; later phases must check it, and a test for it is needed there |

## 9. Proposed scope of Phase 2

List with filters for the states, editing of the profile, archive, portal pages for administrators (list, create, checklist, link an account, activate), and a page where the Pandit sees the own state. Needed before: **D20** (who writes and approves profile texts), answer **A4**, and the decisions about points 1 to 5 in section 9 of the decision register.

Phase 2 has not been started.
