# Phase 1C: assessment before implementation

Written on 27 December 2026 before any source file was changed. Based on the code, not on the earlier reports.

## 1. State found

- Branch `feature/admin-panel-project`, HEAD `58c45609b7ac9c951cea67be7baaa284d7034913`, nothing staged, 160 changed or new files from earlier phases.
- Both stashes present: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`.
- Migration `20261226185543_AddFoodPartnerFoundation` creates the seven tables that `FoodPartnerModel` maps. No schema change is needed for Phase 1C.
- Tests without a database, before any change: Unit 1139, Architecture 59, Admin API 133, Integration 60, Migration safety 48. The other selected tests
  need MySQL, which this phase does not authorise.

## 2. What can be reused

| Need | Existing |
|---|---|
| Business decisions, members, licences, activation | `IFoodBusinessService`, `IFoodMemberService`, `IFoodOutletService`: complete for administrators |
| Hours, closures, pause, one outlet | The same service, already for members: `FoodCaller`, `FoodAccess.Check` |
| Account, session and role on every request | `CurrentAccessRequirement`, policy `AdminOnly` |
| Errors, ETags, correlation id, audit | `HttpProblems.Problem`, `FoodETag`, `GetAuditActor`, `IAdminAuditTrail` |
| Test host without a database | `AdminApiFactory` |

## 3. Differences between the brief and the code

| # | Found | Handling |
|---|---|---|
| 1 | **Partners cannot sign in to the Admin API.** `AuthService` admits only `ADMIN` and `POOJA_SHOP`. The approved design planned the role `RESTAURANT` for this; the brief excludes it as a substitute for membership, and also excludes changes to authentication | That part stops. The endpoints are built and tested with issued tokens; the sign-in needs a decision |
| 2 | Applications could be created only by an administrator | New partner operation. The applicant is always the signed-in user and becomes the first owner |
| 3 | Outlets could be created, and services set, only by administrators | Extended to members through the existing access rules |
| 4 | Not defined: which outlet data a partner may change. Name and address are compared with the FSSAI register | Partners change only description and contact phone. The rest needs a decision |
| 5 | Owners cannot submit a licence (`OutletLicence.MayPerform`) | Not built, reported |
| 6 | No list of businesses, of outlets, or of a user's memberships | New read methods, no new table or index |
| 7 | Two accepted tests assume that every `/partner` route belongs to a Pooja shop and that no host uses the food services | They must be extended openly |

Nothing here is destructive, so the implementation can start.

## 4. Authorization matrix

| Operation | Administrator | Owner | Manager | KitchenStaff | Other account |
|---|---|---|---|---|---|
| Approve, reject, suspend, reinstate, archive, correct a business | Yes | No | No | No | No |
| Members: add, role, outlets, transfer, revoke, restore, list | Yes | No | No | No | No |
| Licence: submit, accept, refuse | Yes | No | No | No | No |
| Outlet: activate, deactivate, archive, name, address, time zone | Yes | No | No | No | No |
| Submit an application | On behalf of an owner | Yes | Yes | Yes | Yes, once sign-in is possible |
| See the own business | – | Yes | Without contact and tax data | Without contact and tax data | 404 |
| List and see outlets | All | All of the business | Assigned | Assigned | 404 |
| Create an outlet | Yes | Yes | No | No | 404 |
| Description, contact phone, services, hours, closures | Yes | Yes | Assigned | No (403) | 404 |
| Pause and resume | Yes | Yes | Assigned | Assigned | 404 |

- `/api/v1/admin/food/**` requires the policy `AdminOnly`: active account, active session and the role `ADMIN`, read from the database on every request.
- `/api/v1/partner/food/**` requires a new policy `FoodPartner`: active account and session. It gives no access to any record; the membership is read
  on every request by the services. An administrator has no special rights there.

## 5. Planned endpoints

- **Administrators, `/api/v1/admin/food`:** `businesses` (list, create, detail, profile, names, approve, reject, suspend, reinstate, archive, without owner), `businesses/{id}/members`
  (list, add, role, outlets, transfer, revoke, restore), `businesses/{id}/outlets` (list, create), `outlets/{id}` (detail, update, services, hours, closures, pause, resume,
  activate, deactivate, archive, licence submit, accept, refuse).
- **Partners, `/api/v1/partner/food`:** `businesses` (own, apply, detail), `businesses/{id}/outlets` (list, create), `outlets/{id}` (detail, update, services, hours, closures, pause, resume).
