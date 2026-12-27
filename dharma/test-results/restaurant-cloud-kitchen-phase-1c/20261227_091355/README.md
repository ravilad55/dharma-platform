# Phase 1C: Partner APIs for Restaurants and Cloud Kitchens

27 December 2026, second edition after your approval of the recommendations. **Implemented and tested, also on the isolated MySQL server. Not accepted: awaits review.** Written before any source change: [ASSESSMENT.md](ASSESSMENT.md).

> **Amended on 27 December 2026:** the statements about who may apply for a business (§3, §6, §13, §16) are corrected in
> [CORRECTION-20261227-business-applications.md](CORRECTION-20261227-business-applications.md). The program follows the accepted rule since the repair of the same day (§5 there). The text below is unchanged.

## 1. Executive summary

- The admin host has 47 new endpoints: 34 for administrators under `/api/v1/admin/food`, 13 for partners under `/api/v1/partner/food`.
- **Members of a food business can now sign in to the admin host** with a code, without any role (approved on 27 December, §13a).
- 57 new tests, 6 of them on MySQL. Results of the complete backend run: §11.
- No migration and no new package. Pooja Samagri application code is unchanged.

## 2. Initial repository and Git state

Branch `feature/admin-panel-project`, HEAD `58c45609b7ac9c951cea67be7baaa284d7034913`, nothing staged, 160 changed or new files of earlier phases, two stashes.
List: `evidence/git-status-before.txt`.

## 3. Authorization matrix

| Operation | Administrator | Owner | Manager | KitchenStaff | Without membership |
|---|---|---|---|---|---|
| Approve, reject, suspend, reinstate, archive, correct a business | Yes | No | No | No | No |
| Members: list, add, role, outlets, transfer, revoke, restore | Yes | No | No | No | No |
| Licence: submit, accept, refuse | Yes | No | No | No | No |
| Outlet: activate, deactivate, archive; name, address, time zone | Yes | No | No | No | No |
| Apply for a business of one's own | For a named owner | Yes | Yes | Yes | Yes |
| Apply again after a rejection | Yes | Yes | 403 | 403 | 404 |
| See the business | Yes | Yes | Without contact and GSTIN | Without contact and GSTIN | 404 |
| See outlets | All | All of the business | Assigned | Assigned | 404 |
| Create an outlet | Yes | Yes | 403 | 403 | 404 |
| Description, contact phone, services, hours, closures | Yes | Yes | Assigned | 403 | 404 |
| Pause, resume | Yes | Yes | Assigned | Assigned | 404 |

- `AdminOnly`: active account, active session, role `ADMIN`. `FoodPartner` (new): active account and session, no role. Both are read from the database on every request.
- `FoodPartner` alone gives no access to a record. The services check the membership on every call.
- An administrator without a membership gets nothing through the partner routes. A membership gives no access to administrator or Pooja shop routes.

## 4. Endpoints

**Administrators, `/api/v1/admin/food`**

| Method | Route |
|---|---|
| GET | `/businesses` (`status`, `archived`, `page`, `pageSize` up to 100), `/businesses/without-owner`, `/businesses/{businessId}` |
| POST | `/businesses` |
| PUT | `/businesses/{businessId}/profile`, `/names` |
| POST | `/businesses/{businessId}/approve`, `/reject`, `/suspend`, `/reinstate`, `/archive` |
| GET, POST | `/businesses/{businessId}/outlets` |
| GET, POST | `/businesses/{businessId}/members` |
| PUT | `/businesses/{businessId}/members/{membershipId}/role`, `/outlets` |
| POST | `/businesses/{businessId}/members/{membershipId}/transfer-ownership`, `/revoke`, `/restore` |
| GET, PUT | `/outlets/{outletId}` |
| PUT | `/outlets/{outletId}/services`, `/hours` |
| POST | `/outlets/{outletId}/closures`, `/closures/{closureId}/cancel`, `/pause`, `/resume`, `/activate`, `/deactivate`, `/archive` |
| POST | `/outlets/{outletId}/licence/submit`, `/licence/accept`, `/licence/refuse` |

**Partners, `/api/v1/partner/food`**

| Method | Route |
|---|---|
| GET, POST | `/businesses` (own ones; apply) |
| GET | `/businesses/{businessId}` |
| GET, POST | `/businesses/{businessId}/outlets` |
| GET | `/outlets/{outletId}` |
| PUT | `/outlets/{outletId}/contact`, `/services`, `/hours` |
| POST | `/outlets/{outletId}/closures`, `/closures/{closureId}/cancel`, `/pause`, `/resume` |

## 5. Requests and answers

| Request | Fields |
|---|---|
| Application | `legalName`, `displayName`, `contactPhone`, `contactEmail`, `gstin`, `previousBusinessId`; administrators also `ownerUserId` |
| Profile / names | `contactPhone`, `contactEmail`, `gstin` / `legalName`, `displayName` |
| Reject, archive | `reason`, `note` (required for `other`) |
| Outlet | `kind`, `name`, `description`, `contactPhone`, `addressLine1`, `addressLine2`, `city`, `state`, `postalCode`, `country`, `latitude`, `longitude`, `timeZoneId`; without `kind` when changed |
| Contact (partner) | `contactPhone`, `description` |
| Services | `dineIn`, `takeaway`, `delivery`, all three required |
| Hours | `periods[]` with `day`, `opensAt`, `closesAt`: the whole week, at most 70 |
| Closure / pause | `startsAt`, `endsAt`, `reason` / `until` (empty: until resumed). Instants need `Z` or an offset |
| Licence / refusal | `number`, `expiresOn` / `reason` |
| Member / role / outlets | `userId`, `role`, `outletIds` / `role` / `outletIds` |
| Transfer | `toMembershipId`, `previousOwner`: `manager`, `kitchen_staff` or `revoke` |

- **Answers** have types of their own for administrators and partners. No database record or domain object is returned.
- Partners get no internal note, no administrator id, no archive entry and no review times.
- An outlet answer contains `orders`: whether customers can find it, and `accepted` or the first obstacle for takeaway and delivery.
- **Versions:** `version` and the header `ETag` hold the value for `If-Match`. Missing: 428. Wrong kind: 400. Outdated: 412. The names and the pause have their own version.
- **Errors:** ProblemDetails with `code` and `traceId`; invalid input is 400 `food_request_invalid` with the fields in `errors`.

## 6. Business and outlet rules

- The signed-in applicant always becomes the owner; an owner, status or role in the request has no effect.
- A rejection needs a known reason and is final. A new application names the rejected one. Members of a rejected business may only read.
- Approval of the business and state of the outlet are separate. An activation needs an approved business, a verified licence, services and opening hours.
- A cloud kitchen cannot offer dine-in. An outlet with dine-in only can be found but takes no orders.
- An outdated pause or resume never replaces a newer one. The 412 shows the current pause.

## 7. Tenant isolation

An unknown record, one of another business, one that is not assigned and an archived one get the same 404 with the same text and no ETag. The tests call every partner endpoint that names
a record as a foreign owner, manager and kitchen staff, revoked owner, administrator and customer, and compare each answer with the one for an unknown id.

## 8. Members and the last owner

- Only administrators change members. Roles apply per business; one person can be an owner here and kitchen staff there.
- Changes of role, outlets and membership have effect with the next request.
- The last owner who can sign in cannot be removed or demoted (`last_owner`), also when two owners are revoked at the same time.
- Deactivating an account stays possible. The business then appears under `/businesses/without-owner` and cannot be approved.
- Outlets of another business cannot be assigned.

## 9. Licences

- Administrators submit, accept and refuse. The same person may do all of it; the audit names the person of each step.
- Refusal codes: `licence_not_found`, `licence_details_mismatch`, `licence_not_in_force`, `licence_expired`.
- A refused renewal leaves the verified licence in force. With an expired licence, the outlet can be found but takes no orders until a renewal is accepted.
- **Gap:** owners cannot submit a licence, because the domain does not allow it. Nothing was invented for it.

## 10. Files

**New, `backend/src`:** `Restaurant/Application/FoodPartnerService.cs`, `FoodQueries.cs`; `Dharma.Admin.Api/Controllers/`: `AdminFoodBusinessesController.cs`,
`AdminFoodMembersController.cs`, `AdminFoodOutletsController.cs`, `PartnerFoodBusinessesController.cs`, `PartnerFoodOutletsController.cs`, `FoodEndpoint.cs`, `FoodRequests.cs`, `FoodResponses.cs`.

**Changed, `backend/src`:** `Restaurant/Application/`: `FoodBusinessService.cs`, `FoodContracts.cs`, `FoodInput.cs`, `FoodOutletService.cs`, `FoodStore.cs`; `Restaurant/Domain/`: `FoodAccess.cs`,
`FssaiLicence.cs` (one member public); `Dharma.Shared/Abstractions/PartnerMembers.cs`; `Dharma.Infrastructure/`: `DependencyInjection.cs`, `Persistence/EfFoodStore.cs`, `Persistence/EfPartnerMembers.cs`;
`Dharma.Admin.Api/`: `Authorization/AdminAuthorization.cs` (new policy), `Dharma.Admin.Api.csproj` (project reference).

**New tests:** `FoodApiKit.cs`, `InMemoryFood.cs` (helpers), `FoodEndpointPolicyTests.cs`, `FoodBusinessApiTests.cs`, `FoodOutletApiTests.cs`, `FoodMemberApiTests.cs`, `FoodQuerySqlTests.cs`.

**Added with the sign-in:** `Identity/Application/AuthService.cs` (the check), `Dharma.Infrastructure/DependencyInjection.cs` (memberships are registered only together with the database), comments in
`IdentityExtensions.cs`, `PartnerMembers.cs`, `AuthController.cs`; new tests `FoodSignInTests.cs`, `FoodPartnerApiMySqlTests.cs`; `FoodTestKit.cs` knows the partner service.

**Changed accepted tests, please check:**

| File | Change | Reason |
|---|---|---|
| `AdminEndpointPolicyTests.cs` | `/partner/food/` requires `FoodPartner`, which is refused everywhere else; the sweeps of the Pooja shop routes leave it out | The test assumed that every partner route belongs to a Pooja shop |
| `FoodPartnerAccessTests.cs` | "No host uses the services yet" is now the exact list of allowed files; `FoodPartnerService.cs` added to two lists, `AuthService.cs` to the list of files that read memberships | The test asked for this when an API is added |
| `AdminApiFactory.cs` | Food tables in memory | Test host without a database |

**Documents:** 00, 03, 04, 05, 13, 22, 29 (new §13) and `AI_PROJECT_STATUS.md`.

## 11. Tests

Complete backend run on the final code, isolated test server `127.0.0.1:3307` and Redis `127.0.0.1:6380`.

| Suite | After Phase 1B: passed | Now: passed | Failed | Skipped |
|---|---|---|---|---|
| Unit | 1139 | 1139 | 0 | 0 |
| Architecture | 59 | 59 | 0 | 0 |
| Admin API | 934 | 991 | 0 | 1 |
| Integration | 214 | 214 | 0 | 0 |
| Migration safety | 76 | 76 | 0 | 0 |
| **Total** | **2422** | **2479** | **0** | **1** |

The skipped test is the same as before: `ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections`, which needs a copy of Development data.

- **New: 57.** Outlets and licences 16, endpoints and rights 10, businesses 9, members 6, generated SQL 5, sign-in 5, MySQL 6.
- **On MySQL for the first time:** application and new application, own lists, outlet list, paging, partner changes, the sign-in from code to revocation, and two races: a new outlet against a
  revocation, and a new application against the archiving of the rejected one.
- **Rule breaks** (before the sign-in was added): in a separate copy, 15 rules were switched off one at a time: nine about access, one about visible contact data, two version checks, two about
  hiding archived records, and read-only after a rejection. At least one test failed for each (`evidence/rule-breaks.txt`).
- **A first complete run was stopped and does not count:** the computer went into standby 25 seconds after its start, and tests failed on interrupted connections.
- **The Admin API result is from a run of that suite alone.** In the repeat, two suites shared the server; 987 passed and 4 older order tests failed with `Too many connections` (limit 151, used 152).
  Alone, the suite used at most 119 connections and had no failure.

## 12. Regression

No test that passed after Phase 1B fails now. Portal and mobile code did not change; their tests were not run. Retail cart, orders and inventory: no application file changed. The
sign-in code is shared with the customer host; the customer sign-in does not reach the new check.

## 13. Security review and remaining risks

This was my own check, not an independent review.

| Checked | Result |
|---|---|
| Every endpoint names exactly one policy; none is anonymous | Proven for the complete list |
| A token that claims `ADMIN` without the role | 403 |
| Inactive account, ended session, token of the customer app | 401 |
| Extra fields in a request (owner, status, role, address) | No effect |
| Account without role and membership, or inactive | Same answer as before, no code is sent |
| Membership revoked between code and sign-in | Same answer as a wrong code |
| Personal data in errors and audit | Phone numbers are masked in the audit; rejection notes are not copied into it |

Remaining risks:

1. Nothing limits how many applications one account can submit. Only people who can sign in are able to: members, administrators and Pooja shop owners.
2. An account whose last membership was revoked keeps its session until the next renewal, but reaches no business with it.

## 13a. Sign-in of partners

- An active account with an active membership is admitted. Checked when the code is requested, when it is verified and at each renewal.
- It gets no role. Routes for administrators and Pooja shops, and `/auth/me`, answer 403. Username and password stay for administrators only.
- The present portal cannot be used by a partner: after a correct code it shows its general message about a missing permission. A partner portal is a later phase.
- **A first application is entered by an administrator,** for an account that exists already.

## 14. Database and migrations

- **Development and Production were not contacted.** The tests used only the isolated test server. No migration was added or changed, and the model is the same. No command of `dotnet ef` or `dharma-migrate` was run.
- The new reads use existing tables and indexes. By the records, seven migrations are still pending on Development (not checked, no contact); the endpoints and the sign-in of members need the last one.

## 15. Git status and stashes

- HEAD unchanged, nothing staged, no commit. 26 changed or new paths more than before, plus this report's own files. Nothing of the earlier work disappeared.
- Of the 159 files that were already changed or new, 21 were changed in this phase (§10); the others are identical by checksum.
- Both stashes unchanged: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`.

## 16. Deferred, and decisions that need approval

**Approved on 27 December:** sign-in through an active membership; use of the isolated test server; partners change only description and contact phone; only owners create outlets, managers may
change services, contact data and GSTIN only for owners; licences submitted by owners later, with the partner portal.

**Open:** the limit of applications per account, before people without a membership may apply themselves; a search of businesses by name.

**Deferred:** licence history as an endpoint (it is in the audit records), notifications, portal, menus, orders, everything of Phase 1D. **Unchanged from before:** a food-law adviser must confirm the FSSAI rules
before the launch for customers.
