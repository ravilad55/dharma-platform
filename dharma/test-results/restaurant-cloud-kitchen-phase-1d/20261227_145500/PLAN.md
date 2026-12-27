# Phase 1D: implementation plan and screen-to-endpoint mapping

Written on 2026-12-27, before any portal code was changed.

## Approach

- One portal (`dharma/admin`), one sign-in page, one layout. Food screens live in `src/features/food`.
- Administrators keep `GET /auth/me` as the source of their roles. That endpoint answers 403 to partners, and stays that way.
  After the code is verified the portal also asks `GET /partner/food/businesses`. A partner is somebody for whom that list is not empty.
- No backend policy changes. The portal only hides what a role cannot do; the API decides on every request.
- Every change sends the version that the person saw. After a 412 nothing is sent again: the dialog says so and leads to the latest data.

## Portal routes

| Route | Who | Screen |
| --- | --- | --- |
| `/food/businesses` | Administrator | List, new application |
| `/food/businesses/:businessId` | Administrator | Details, decisions, members, outlets |
| `/food/businesses/:businessId/outlets/:outletId` | Administrator | Outlet, licence review |
| `/partner/food/business` | Food partner | My business |
| `/partner/food/outlets` | Food partner | My outlets |
| `/partner/food/outlets/:outletId` | Food partner | Outlet details |

## Screens and actions

All paths start with `/api/v1`. "Version" is the value sent as `If-Match`.

| Screen or action | Endpoint | Version |
| --- | --- | --- |
| Sign-in | `POST /auth/request-otp`, `/auth/verify-otp`, `GET /auth/me`, `GET /partner/food/businesses` | |
| Business list, status, archived, pages | `GET /admin/food/businesses` | |
| Businesses without an owner | `GET /admin/food/businesses/without-owner` | |
| Search for an account | `GET /admin/users` | |
| First or repeated application | `POST /admin/food/businesses` | |
| Business details | `GET /admin/food/businesses/{id}` | |
| Correct the names | `PUT /admin/food/businesses/{id}/names` | names |
| Correct contact and GSTIN | `PUT /admin/food/businesses/{id}/profile` | business |
| Approve, reject, suspend, reinstate, archive | `POST /admin/food/businesses/{id}/…` | business |
| Members | `GET`, `POST /admin/food/businesses/{id}/members` | |
| Role, outlets | `PUT …/members/{id}/role`, `/outlets` | member |
| Transfer ownership, revoke, restore | `POST …/members/{id}/…` | member |
| Outlets of a business | `GET`, `POST /admin/food/businesses/{id}/outlets` | |
| Outlet details | `GET /admin/food/outlets/{id}` | |
| Correct profile, services, hours | `PUT /admin/food/outlets/{id}`, `/services`, `/hours` | outlet |
| Closures | `POST …/closures`, `/closures/{id}/cancel` | outlet |
| Pause, resume | `POST …/pause`, `/resume` | pause |
| Activate, deactivate, archive | `POST …/activate`, `/deactivate`, `/archive` | outlet |
| Licence: submit, accept, refuse | `POST …/licence/submit`, `/accept`, `/refuse` | outlet |
| Partner: businesses, application of an owner | `GET`, `POST /partner/food/businesses` | |
| Partner: outlets, new outlet (owner) | `GET`, `POST /partner/food/businesses/{id}/outlets` | |
| Partner: outlet, contact, services, hours, closures, pause | the same paths under `/partner/food/outlets/{id}` | outlet, pause |

## What the API does not offer

These are shown as they are and not invented.

| Missing | What the portal does |
| --- | --- |
| Search by name in the business list | Filters by name only when the whole result is on the page |
| Outlet count, owner and licence state in the business list | Shown in the details |
| Name or phone of a member | Looks the account up among the first 100 accounts of `GET /admin/users`; otherwise shows the account id |
| Members of all businesses in one list | No global page; members are managed inside a business |
| History of licence reviews | Shows the verified licence, the submitted one and the last refusal |
| Application date in the details | Shown in the list only |

## Steps

1. Baseline of the unchanged portal: type check, lint, tests, build.
2. Sign-in and separation, with tests.
3. Administrator screens, with tests.
4. Partner screens, with tests.
5. All portal checks again, compared with the baseline.
6. Documents and final report. No commit, no migration, no Development database.
