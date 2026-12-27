# Phase 1C correction and Phase 1D: portal for food businesses

27 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits final review.** Corrected after your first review, see section 19.

## 1. Summary

- **Backend rule repaired, as approved.** Only an owner can apply for another business. Everyone else gets 403.
- **Portal built.** Administrators manage food businesses, members, outlets and licences. Food partners see and manage only their own business and outlets, in the same portal and with the same sign-in page.
- **All tests pass:** 2,484 backend tests on the isolated test server (1 skipped) and 753 portal tests. All 633 earlier portal tests are among them, unchanged.
- **Checked in a real browser** against the real API code with in-memory storage: 33 of 33 checks passed.
- No migration, no new package, no Development or Production access, no commit.

## 2. Part A: correction of Phase 1C

The documents said that anyone signed in may apply for a business, and the program allowed it. Both now follow the accepted rule:

| Who | May apply |
|---|---|
| Administrator | Yes, for an existing account, which becomes the first owner |
| Owner | Yes, for another business or again after a rejection |
| Manager, kitchen staff, account without active membership | No, 403 `permission_denied` |

- The rule is in `FoodPartnerService.ApplyAsync`. The administrators' route is unchanged.
- Phase 1C tests that relied on the old rule were changed; new ones cover every refused caller, and on MySQL an application at the same time as a revocation.
- Details: [correction note](../../restaurant-cloud-kitchen-phase-1c/20261227_091355/CORRECTION-20261227-business-applications.md).

## 3. Part B: what was built

**Administrators**
- List of food businesses with filters, businesses without an owner, and a new application for an existing account.
- Business page: names, contact and GSTIN; approve, reject, suspend, reinstate, archive; members; outlets.
- Members: add, change role or outlets, transfer ownership, revoke, restore. The last owner is protected.
- Outlet page: profile, services, hours, closures, pause, activation, licence review.

**Food partners**
- My business, my outlets and the outlet page, limited to what the role may do.
- A choice of business for people with more than one.

**Both**
- Every change to an existing record sends the version that the person saw. If somebody else changed it meanwhile, nothing is saved or sent again; the dialog says so and leads to the latest data.
- If the answer to a new business or outlet never arrives, the portal does not offer to send it again, because it may exist already.

Screenshots are in [screenshots/](screenshots/).

## 4. Files

| Area | Added | Changed |
|---|---|---|
| Portal, food screens | `admin/src/features/food/` (screens, rules, tests) | |
| Portal, shared | `app/HomePage.tsx`, `components/PageBreadcrumbs.tsx`, `test/fakeApi.ts`, `features/auth/partnerSignIn.test.tsx` | `api/errors.ts`, `app/routes.tsx`, `features/auth/` (5 files), `features/shops/OwnerPicker.tsx`, `layout/` (3 files) |
| Backend | | `FoodPartnerService.cs`, `PartnerFoodBusinessesController.cs` (comment only) |
| Backend tests | | `FoodApiKit.cs`, `FoodBusinessApiTests.cs`, `FoodPartnerApiMySqlTests.cs` |
| Documents | This folder, the correction note | `admin/README.md`, `docs/AI_PROJECT_STATUS.md`, architecture documents 05, 22 and 29, Phase 1C report (pointer) |

Full lists: [new paths](evidence/new-paths.txt) (made before this report and the last evidence files were written) and [files that already had uncommitted changes and changed again](evidence/previously-changed-files-changed-again.txt).

## 5. Screens and endpoints

The complete table is in [PLAN.md](PLAN.md). In short:

| Screen | Endpoints under `/api/v1` |
|---|---|
| `/food/businesses` | `GET`, `POST /admin/food/businesses`; `GET …/without-owner`; `GET /admin/users` |
| `/food/businesses/:businessId` | `/admin/food/businesses/{id}` with names, profile, decisions, members, outlets |
| `/food/businesses/:businessId/outlets/:outletId` | `/admin/food/outlets/{id}` with services, hours, closures, pause, activation, licence |
| `/partner/food/business` | `GET`, `POST /partner/food/businesses` |
| `/partner/food/outlets` | `GET`, `POST /partner/food/businesses/{id}/outlets` |
| `/partner/food/outlets/:outletId` | `/partner/food/outlets/{id}` with contact, services, hours, closures, pause |

## 6. Sign-in

1. The person signs in with a code, as before. An account without portal role or active membership gets no code.
2. The portal then asks `GET /auth/me` and `GET /partner/food/businesses`.
3. `/auth/me` answers partners with 403, as accepted in Phase 1C. If the second answer lists a business, only the partner pages open.
4. The API checks the membership on every request. A member whose access is revoked loses the data with the next request.

There is no `RESTAURANT` role. Tokens stay in memory only, so reloading the page signs out, as before.

## 7. What each role can do

| Action | Administrator | Owner | Manager | Kitchen staff |
|---|---|---|---|---|
| Enter an application | For an account | Another business | No | No |
| Approve, reject, suspend, archive | Yes | No | No | No |
| Manage members | Yes | No | No | No |
| See contact data of the business | Yes | Yes | No | No |
| See outlets | All | All of the business | Assigned | Assigned |
| Create an outlet | Yes | Yes | No | No |
| Change the full outlet profile | Yes | No | No | No |
| Change outlet description and phone | Yes | Yes | Yes | No |
| Change services, hours, closures | Yes | Yes | Yes | No |
| Pause and resume | Yes | Yes | Yes | Yes |
| Activate, review a licence | Yes | No | No | No |

The portal hides what a role cannot do. The API decides.

## 8. Not supported by the API, or deferred

| Missing | What the portal does |
|---|---|
| Search by name in the business list | Filters by name only when all results are on the page |
| Outlet count, owner and licence state in that list | Shows them in the details |
| Names of members | Looks among the first 100 accounts, otherwise shows the account ID |
| One list of members of all businesses | Members are managed inside each business |
| Licence history | Shows the verified and submitted licence and the last refusal |
| Application date in the details | Shows it in the list only |

Deferred: self-registration, licence submission by owners, menus, orders, payment and delivery.

## 9. Tests run

| Check | Passed | Failed | Skipped |
|---|---|---|---|
| Backend: Admin API | 996 | 0 | 1 |
| Backend: Integration | 214 | 0 | 0 |
| Backend: Migration safety | 76 | 0 | 0 |
| Backend: Architecture | 59 | 0 | 0 |
| Backend: Unit | 1,139 | 0 | 0 |
| Portal before Phase 1D | 633 | 0 | 0 |
| Portal after Phase 1D | 753 | 0 | 0 |
| Browser checks | 33 | 0 | 0 |

- Portal type check, lint, format check and production build: no errors. The build repeats its note about bundle size.
- The backend ran in full after the repair. No backend code changed afterwards.
- The browser run found a defect that is now fixed and tested: the member dialogs used an outdated outlet list, and saving could have dropped an outlet assignment without notice. The browser run was repeated after the fix.

Evidence: [backend](evidence/backend-tests.txt), [portal](evidence/portal-tests.txt), [comparison with the baseline](evidence/portal-baseline-comparison.txt), [browser](evidence/browser-checks.txt).

## 10. Not run, and why

| Not run | Reason |
|---|---|
| One Admin API test | Needs a copy of Development data; skipped before as well |
| Portal against MySQL in one run | The browser run used in-memory storage. The backend tests cover the database behaviour separately |
| Mobile app tests | No mobile code was changed |
| Browsers other than Chrome, screen readers | Not part of this run |

## 11. Security

- Administrator routes and policies are unchanged. In the browser run the server refused a manager at five administrator, shop and account endpoints.
- Opening an administrator page as a partner sends no request at all.
- Internal notes of administrators are not shown to partners. Managers and kitchen staff get no contact data of the business.
- Texts of server errors are not shown. No tokens are stored in the browser.
- Tests used invented accounts and numbers only.

## 12. Pooja Samagri

- No Pooja Samagri or order code was changed in this phase.
- `OwnerPicker.tsx`, which the shop pages use, got an optional setting. Without it, it works as before.
- Sign-in, routes and menu are shared and were changed. All 633 earlier portal tests pass without edits, as do the backend suites.

## 13. Database

No migration was added or changed, and no table is needed for Phase 1D. By the project's records seven migrations are pending on Development; that needs separate approval.

## 14. Git

| | Before | After |
|---|---|---|
| Branch | `feature/admin-panel-project` | the same |
| HEAD | `58c45609b7ac9c951cea67be7baaa284d7034913` | the same |
| Staged files | 0 | 0 |

## 15. Working tree

- Everything is uncommitted, together with the uncommitted work of earlier phases (199 paths before this brief).
- Checksums show that, of the files already changed before, only the ten in the list in section 4 changed again. All ten are intended.

## 16. Stashes

Both are untouched: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a` and `372a026e41298cbb8ab434efbcf2f675ccf40f70`.

## 17. Development and Production

Neither was accessed. Database tests used only the isolated test server at `127.0.0.1:3307` and left no test databases behind. No Azure resources, no costs.

## 18. Known issues and next step

- Somebody who already has a portal role and becomes a member of a food business sees the partner pages only after signing in again.
- There is no limit on how many applications an owner can send. This is a future product decision.
- Business name search needs an addition to the API.
- Looking up accounts beyond the first 100 needs better paging or a search.
- The browser log had one 404 at the administrator's start, probably the missing page icon. Not confirmed, no visible effect.
- **Release requirement:** a food-law adviser must confirm the FSSAI rules before launch.

Next: final review of this phase. Nothing after it has been started or is authorised.

## 19. Correction after the first review, 27 December 2026

**Only documentation changed.** No code, test, migration or package was touched, so no tests were run again. The results in section 9 still apply.

**Corrected decision: business without a reachable owner**

The first edition called this open. It was decided in Phase 1B. The implementation was compared with the accepted rule by reading the code:

| Accepted rule | What the code does | Result |
|---|---|---|
| It may continue trading | None of the reasons to refuse an order concerns owners (`OrderAcceptance.cs`) | Agrees |
| No automatic suspension or deactivation | No code changes a status for this reason | Agrees |
| Administrators can identify it | `GET /admin/food/businesses/without-owner`, and a notice with links above the business list | Agrees |
| Administrators may suspend it | Suspension does not look at owners | Agrees |
| Account deactivation is not blocked | The ownership rule never blocks it, tested on MySQL | Agrees, but see below |
| Membership security is not blocked | Revoking, demoting or replacing the last owner who can sign in is refused (`last_owner`) | **Needs your confirmation** |

**The point to confirm**

- The Phase 1B and 1C briefs say that a normal membership change must not remove the last owner. The code does that. The new wording, "membership security must not be blocked", could also mean a revocation for security reasons.
- There is no function yet to deactivate an account. If the account of an only owner is stolen, an administrator must first add another owner and can then revoke the stolen one.
- **Proposal:** keep the present rule, and build the account deactivation with its audit record in a later approved phase, as planned in Phase 1B. If you want a security revocation of the last owner before that, the smallest change is a separate administrator action with a required reason and an audit record. The normal revocation would stay protected.

**Application rule of Phase 1C, confirmed**

The current documents state all six points: the administrator enters the first application for an existing user; only an owner applies for another business; managers and kitchen staff cannot; accounts without an active membership cannot register themselves; sign-in is based on membership; no `RESTAURANT` role is needed. Two older statements about that role were corrected. The Phase 0 discovery report still names it as a proposal of that time.

**Changed files**

| File | Change |
|---|---|
| `docs/architecture/29-restaurant-domain.md` | Decision in §7a, role in §13, limitations in §14 |
| `docs/AI_PROJECT_STATUS.md` | Decision, application rule, role, later improvements, next task |
| Phase 1B design, step 1 and step 2 reports | One dated note each; the original text stays |
| This report | Status, section 18, this section |

**Safety restrictions, all still met**

- Development and Production were not accessed; no database was contacted for this correction.
- Nothing staged or committed. HEAD and both stashes are the same as in sections 14 and 16.
- The Pooja Samagri marketplace is unchanged. Phase 2 was not started.
