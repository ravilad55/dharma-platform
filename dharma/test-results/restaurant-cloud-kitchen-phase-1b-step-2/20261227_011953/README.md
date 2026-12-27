# Restaurants and Cloud Kitchens: Phase 1B step 2, database foundation

27 December 2026. **The seven tables, their stores and services are built and tested on the isolated MySQL server.** Nothing is committed, and
Development and Production were not contacted. No API, portal or app uses the new code.

**Recommendation:** accept Phase 1B (§15). Four points from step 1 are still yours to decide (§14).

| Suite | Before | Now | Failed |
|---|---|---|---|
| Unit | 1135 | 1139 | 0 |
| Architecture | 53 | 59 | 0 |
| Admin API | 875 + 1 skipped | 934 + 1 skipped | 0 |
| Integration (customer API) | 214 | 214 | 0 |
| Migration safety | 76 | 76 | 0 |
| Portal | 633 | 633 | 0 |
| Mobile | 490 | 490 | 0 |

**Two things you should know**

1. **I found and fixed a defect in my own code.** While a table was small, MySQL sometimes read all memberships and waited for rows of another business.
   One business could then get `food_busy` because of another. No data was wrong. The statements now prescribe their index, and a test covers it.
2. **I changed an accepted test file.** `ApiStartupMySqlTests.cs` contained the number of migrations. Now there is one more: 20 → 21 and 6 → 7.
   The protection itself is unchanged.

## 1. Files

| Area | Files in `backend/` |
|---|---|
| Shared contract (new) | `src/Dharma.Shared/Abstractions/PartnerMembers.cs` |
| Application (new) | `src/Restaurant/Application/`: `FoodContracts`, `FoodInput`, `FoodStore`, `FoodBusinessService`, `FoodMemberService`, `FoodOutletService` |
| Domain (changed) | `src/Restaurant/Domain/`: `Decisions`, `FoodBusiness`, `FssaiLicence`. Only loading of stored values was added |
| Persistence (new) | `src/Dharma.Infrastructure/Persistence/`: `FoodPartnerRecords`, `FoodPartnerModel`, `PartnerLockOrder`, `EfPartnerMembers`, `EfFoodStore`, `EfFoodTransactions` |
| Persistence (changed) | `DharmaDbContext.cs`, `DependencyInjection.cs` |
| Migration (new) | `20261226185543_AddFoodPartnerFoundation.cs` and `.Designer.cs`; the model snapshot only gained lines |
| Projects (changed) | `Dharma.Restaurant.Application.csproj` (reference to `Dharma.Shared`), `Dharma.Infrastructure.csproj` (reference to the Restaurant application). No package |
| Tests (new) | Admin API: `FoodTestKit`, `FoodPartnerSchemaMySqlTests`, `FoodPartnerServiceMySqlTests`, `FoodOwnershipMySqlTests`, `FoodOutletConcurrencyMySqlTests`, `FoodPartnerGrantsMySqlTests`, `FoodInputTests`. Unit: `FoodStoredValuesTests`. Architecture: `FoodPartnerAccessTests` |
| Tests (changed) | `Dharma.MigrationSafety.Tests/ApiStartupMySqlTests.cs`, see above |
| Documents | 00, 03, 04, 13, 29, `AI_PROJECT_STATUS.md`, `database-migrations.md`, `local-development.md`, a dated note in the design report |

## 2. The seven tables

```mermaid
erDiagram
    partner_organizations ||--o| food_businesses : "is"
    partner_organizations ||--o{ partner_memberships : "has members"
    users ||--o{ partner_memberships : "one per organisation"
    food_businesses |o--o{ food_businesses : "follows a rejected application"
    food_businesses ||--o{ food_outlets : "operates"
    partner_memberships ||--o{ food_outlet_staff : "MembershipId + OrganizationId"
    food_outlets ||--o{ food_outlet_staff : "OutletId + OrganizationId"
    food_outlets ||--o{ food_outlet_hours : "weekly periods"
    food_outlets ||--o{ food_outlet_closures : "closures"
    partner_organizations {
        char36 Id PK
        varchar LegalName
        varchar DisplayName
        bigint Version
    }
    food_businesses {
        char36 OrganizationId PK "also FK"
        char36 PreviousOrganizationId FK "nullable"
        varchar Status "the only approval status"
        varchar RejectionReasonCode
        varchar ArchiveReasonCode
        bigint Version
    }
    partner_memberships {
        char36 Id PK
        char36 OrganizationId FK
        char36 UserId FK
        varchar Role "Owner, Manager, KitchenStaff"
        varchar Status "Active, Revoked"
        bigint Version
    }
    food_outlets {
        char36 Id PK
        char36 OrganizationId FK
        varchar Kind "Restaurant, CloudKitchen"
        varchar Status "Draft, Active, Deactivated"
        varchar FssaiNumber
        varchar SubmittedFssaiNumber
        bigint PauseVersion
        bigint Version
    }
    food_outlet_staff {
        char36 MembershipId PK
        char36 OutletId PK
        char36 OrganizationId "shared by both keys"
    }
    food_outlet_hours {
        char36 Id PK
        char36 OutletId FK
        tinyint DayOfWeek "0 = Sunday, local day of the start"
        time OpensAt
        time ClosesAt
    }
    food_outlet_closures {
        char36 Id PK
        char36 OutletId FK
        datetime StartsAtUtc
        datetime EndsAtUtc
        datetime CancelledAtUtc "kept as history"
    }
```

Not drawn: rejection, archive and licence entries also refer to the `users` who decided.

## 3. Mapping and constraints

- **31 check constraints, 14 foreign keys (all `RESTRICT`), 28 indexes including the primary keys.** The tests list keys and indexes by name.
- **Ownership:** an assignment refers to membership and outlet with the *same* `OrganizationId`. The database itself therefore refuses a foreign outlet.
- **All or nothing:** rejection, archive, verified licence and submitted licence are either complete or empty. `other` needs a note.
- **Three small checks beyond the approved design:** a business cannot follow itself, times of day stay between 00:00 and 24:00, and a note cannot be blank.
- **Ownership of code:** `EfPartnerMembers` alone touches the two Identity tables, `EfFoodStore` alone the five Restaurant tables. All records are internal.
- **Not enforced by the database, only by the services:** that the previous application was rejected; overlapping weekly hours; licence expiry; the last
  owner; the lists of reason codes.

## 4. Migration SQL

[`evidence/AddFoodPartnerFoundation.sql`](evidence/AddFoodPartnerFoundation.sql), generated twice with the same result. SHA-256:

```
762152598e0d44b5eccf3d54d62c34cce0f530eb4e512399b42c909752d1fa94
```

Reviewed before use: seven `CREATE TABLE`, their indexes and the history row. No `ALTER`, no `DROP`, no statement on an existing table.
Generated again after the last code change: same hash.

## 5. Migration execution

[`evidence/migration-command.txt`](evidence/migration-command.txt). Host `127.0.0.1`, port 3307, server `d6dc0ba2-f774-11f1-8877-26da3485ed0e`,
database `dharma_it_food_20261227_002831`, run with `dharma-migrate`, not with EF.

| Step | Result |
|---|---|
| Baseline applied, status | 20 migrations, 32 tables, one pending |
| New script with a wrong hash | Refused, nothing changed |
| New script with the reviewed hash | Applied: 21 migrations, 39 tables |
| The same script again | Refused because of the history |
| Existing tables before and after | Columns, indexes, checks, keys and triggers identical |

The command only goes forward. The tests therefore ran the way back through EF, on their own databases, with retail data: **up, down, up** leaves every other
table and row identical. **Down is refused** (`Refused_food_partner_data_exists`) with one organisation and with all seven tables filled; nothing is deleted.

## 6. Constraint tests

`FoodPartnerSchemaMySqlTests`, 5 tests with plain SQL. Every one of the 31 checks has a refused row, and the test compares its list with the
database, so a new check without a test fails. Refused, for example: roles `Admin`, `RESTAURANT` and `owner`; revoked without a date; `other` without a
note; each missing licence field; a licence number in Devanagari digits; dine-in in a cloud kitchen; unknown, foreign and repeated rows.

## 7. Tenant isolation

| Case | Result |
|---|---|
| Assignment within the business | Accepted |
| Assignment to an outlet of another business | Refused by the service (404) and by the database |
| Owner of another business reads or changes an outlet | 404, as if it did not exist |
| Manager of another business, manager without assignment, user without membership | 404 |
| Kitchen staff change the hours | 403; pausing is allowed |
| Revoked manager, revoked owner, deactivated account | Refused with the next request |
| Pause that is already waiting while the membership is revoked | Refused |

## 8. Concurrency

In the races of O1–O5, another session holds the lock until both calls really wait. The race tests ran five more times without a failure.

| # | Case | Result |
|---|---|---|
| O1 | Two owners revoked at the same time | One succeeds, the other gets `last_owner` |
| O2 | One revoked, one demoted | The same |
| O3 | Transfer while the other owner is revoked | Both succeed, the new owner stays |
| O4 | Transfer to a member who is being revoked, both orders | Always one owner |
| O5 | Two transfers from the same owner | One succeeds, the other gets 412 |
| O6 | Demote or revoke the only owner | `last_owner`, nothing changed, `Denied` recorded |
| O7 | Audit record or one of the two membership changes fails | Everything rolled back, `Failed` recorded, repeating succeeds |
| O8 | The other owner cannot sign in | `last_owner`. Deactivating the last owner's account is never blocked, and the business is then listed |
| O9 | Two businesses | Neither waits for the other; this covers the fixed defect |
| O10 | Lock held for more than 5 seconds | `food_busy`, nothing changed |
| O11 | 100 random races | Never without an owner, no deadlock |

**Outlets (8 tests):** two pauses: one wins, the other gets 412 with the current pause. An outdated ETag neither resumes nor shortens a newer pause. Hours
and pause at the same time both succeed. Closures may overlap, but the second person first has to load the first closure. Two status changes: one wins.
An activation during a suspension and a new outlet during the archiving are refused.

**Do the tests notice mistakes?** I broke 31 rules on purpose, one at a time in a separate copy. 30 were caught. The remaining one is harmless: two other
checks refuse the same request. Removing two of the three was at first not noticed either; I added the missing test (revoked owner), and it is caught now.
[`evidence/mutations.txt`](evidence/mutations.txt), [`evidence/mutations-extra.txt`](evidence/mutations-extra.txt).

## 9. Runtime grants

With `scripts/db/runtime-user-grants.sql`, unchanged, and a temporary account: all seven tables can be read, written and locked. `ALTER`, `DROP`, `TRUNCATE`
and `CREATE INDEX` are refused. The append-only tables and the migration history stay protected. The script must run again after the migration on
every real database.

## 10. Regression

The table at the top shows the counts reported by the test runs. The backend suites ran on the final code. Portal and mobile ran before the last backend fix; it does
not touch them. Portal types and lint also passed. The solution builds without warnings.

- The first backend run had 6 failures, all from the number of migrations explained at the top. After the correction all 76 passed.
- The skipped test needs a copy of the Development data, as before.
- Known and unchanged: Jest needs `--forceExit`; the mobile type check (TS5101) was not run again.

## 11. Cleanup

- My database `dharma_it_food_20261227_002831` and all databases and accounts of the test runs are deleted.
- The server then had exactly the databases and accounts from before: [`before`](evidence/server-before.txt), [`after`](evidence/server-after.txt).
- The database `dharma_it_devcopy_20261216_153521` and three older `dharma_rt_` accounts existed before and were left alone.

## 12. Development and Production

**Not contacted.** Every connection used `127.0.0.1:3307` and Redis `127.0.0.1:6380`; the tests refuse other ports, and the command checks target and server UUID.
No API was started in Development, no backup made and no migration run there.

## 13. Git

- Branch `feature/admin-panel-project`, HEAD `58c45609b7ac9c951cea67be7baaa284d7034913`, unchanged. Nothing staged or committed.
- Both stashes are intact: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`.
- By checksum, only the files of §1 differ from the state before. No Pooja Samagri file changed. [`evidence/git-status.txt`](evidence/git-status.txt)

## 14. Remaining risks and deferred items

**Open decisions from step 1. The code follows the last column until you decide otherwise.**

| Question | As built |
|---|---|
| Codes for a refused licence | `licence_not_found`, `licence_details_mismatch`, `licence_not_in_force`, `licence_expired` |
| Can customers find an outlet whose licence has expired? | Yes, but it takes no orders |
| Does a business without a reachable owner keep trading? | Yes; administrators see it and can suspend it |
| May one administrator submit and verify the same licence? | Yes |

> **Decided since (27 December 2026):** a business without a reachable owner may continue trading; administrators can find and suspend it. This is no longer an open question.

**Before the launch for customers:** a food-law adviser must confirm the legal interpretation of the FSSAI rules. The code stores and checks them only technically.

**Risks**

- **Seven migrations are now pending on Development.** Both APIs refuse to start there until they are applied, which needs your separate approval.
- **The services do not check the administrator role**, only that the account is active. The endpoints of Phase 1C must check the policy first.
- After `food_busy` or `food_outcome_unknown` nothing is repeated automatically. The later screens must load the state again.

**Deferred:** account deactivation with its audit record for the owner alert, notifications, endpoints, the `RESTAURANT` role, portal, app, menus, cart, orders.

## 15. Recommendation

**Accept Phase 1B.** All required tables, rules, concurrency cases and the way back are proven on MySQL, and the existing products behave as before.
Phase 1C has not started and needs its own approval, as does any migration on Development.
