# 29 Restaurants and Cloud Kitchens: decisions and domain rules

**Status on 2026-12-27:** Phase 1A is accepted by the product owner, with the decisions of §1 and the permissions of §7. The Phase 1B design and
its six decisions are approved. Phase 1B (domain rules: §4, §4a, §6, §7a; database foundation: §12) is accepted. Phase 1C (partner APIs and the sign-in of partners:
§13) and Phase 1D (portal pages: §14) are accepted. **Phase 2 (menus) is accepted: [30](30-restaurant-menus.md). Phase 3 (customer catalogue, delivery area): [31](31-food-catalogue.md). Phase 4A (food cart): [32](32-food-cart.md). Phase 4B (checkout quote, order terms of an outlet): [33](33-food-checkout.md). Phase 4C (orders): [34](34-food-orders.md). Phase 4D (payments, cash settings of an outlet): [35](35-food-payments.md).** Nothing is committed. No Development or Production
database has the new tables. There is no app screen for food.

Discovery report with the reasons behind the decisions: `test-results/restaurant-cloud-kitchen-discovery/20261226_200000/README.md`.
Code: `backend/src/Restaurant/Domain/`. Tests: `backend/tests/Dharma.Unit.Tests/Food*Tests.cs`.

## 1. Approved decisions (2026-12-26)

1. **Purely vegetarian, without egg.** Businesses that sell egg or non-vegetarian food are not admitted. Menu items will carry a dietary mark, so
   that a later decision can extend it. The mark comes with the menu; Phase 1A has no menu items.
2. **Food has its own cart and order domain.** Pooja Samagri carts, orders, checkout, inventory and reservations stay as they are. This replaces
   the shared Order module that documents 03 and 13 planned for restaurants.
3. **A food business is an organisation with members:** Owner, Manager, KitchenStaff. Members can be restricted to outlets. A Pooja shop keeps its
   single owner.
4. **Food money is a whole number of paise, INR only.** Retail amounts stay `decimal(18,2)`.
5. **Partner endpoints go into the existing `Dharma.Admin.Api`** for the MVP, under a separate partner policy. The `RESTAURANT` role is not an
   administrator permission.
6. **A menu belongs to one outlet.** Copying between outlets: [30](30-restaurant-menus.md) §7. Several brands in one cloud kitchen are separate outlets at the same address.

Decisions 7 to 12 of the discovery report are still open.

## 2. Terms

| Term | Meaning |
|---|---|
| Business | The organisation that Dharma approves. It can have outlets of both kinds. |
| Application | A business from its creation until the decision. After a rejection, a new attempt is a new application with its own identity. |
| Archive | An administrator puts a record away for good. This is separate from its status. |
| Licence | The FSSAI licence of an outlet. Only one that an administrator verified counts. |
| Reachable owner | An active membership as owner, and an account that can sign in. |
| Outlet | One place, or one brand of a cloud kitchen. It has a kind, services, opening hours and later a menu. |
| Services | Dine-in, takeaway, delivery. |
| Fulfilment type | How an order reaches the customer: takeaway or delivery. Dine-in is only information about an outlet; it cannot be ordered. |
| Closure | A one-time period without orders, for example a holiday. |
| Pause | Staff stop new orders for a while, until a set time or until somebody resumes. |
| Membership | A user's role in one business. |

## 3. Kinds and services (`OutletServices.cs`)

- A cloud kitchen never offers dine-in (`cloud_kitchen_dine_in`).
- Every outlet offers at least one service (`outlet_no_service`). A restaurant may offer any other combination, also dine-in alone.
- Takeaway and delivery are independent of each other. An invalid combination cannot be created.

## 4. Status, rejection and archive (`FoodBusiness.cs`, `OutletLifecycle.cs`, `Decisions.cs`)

Only administrators perform these actions. Every combination that is not listed is refused.

| Subject | From | Action | To | Condition |
|---|---|---|---|---|
| Business | PendingApproval | Approve | Approved (this means trading) | A reachable owner (`business_owner_required`) |
| Business | PendingApproval | Reject | Rejected (final) | Reason code |
| Business | Approved | Suspend | Suspended | |
| Business | Suspended | Reinstate | Approved | |
| Business | PendingApproval, Suspended, Rejected | Archive | Status unchanged | Reason code; all outlets archived (`business_has_outlets`); no open food order ([38](38-food-order-management.md) §4) |
| Outlet | Draft, Deactivated | Activate | Active | Business approved; verified licence, not expired; services; opening hours |
| Outlet | Active | Deactivate | Deactivated | None, always possible |
| Outlet | Draft, Deactivated | Archive | Status unchanged | Reason code; no open food order ([38](38-food-order-management.md) §4) |

- **Only the business says whether Dharma approved it.** `Draft` means "being set up, never open", not "waiting for approval".
- **An outlet of a suspended business takes no orders**, whatever its own status. The suspension does not change the outlet's status, so after a
  reinstatement the outlets continue as before.
- A refused activation names what is missing with the codes of §6, for example `licence_missing`.
- Owners and staff cannot deactivate an outlet; they pause it.
- Refusals: `business_action_forbidden`, `business_status_conflict`, `business_archived`, `outlet_action_forbidden`, `outlet_status_conflict`,
  `outlet_archived`, `outlet_has_open_orders`, `business_has_open_orders`.

**After a rejection.** An application that can be corrected stays PendingApproval. A rejected one never changes again. A new attempt is a new
application (`FoodBusiness.ApplyAgain`) with an identity of its own; its `PreviousApplicationId` names the rejected one. Only a rejected application
can be followed (`previous_application_not_rejected`). The old one is only read, so its reason, note, time and administrator stay.

**Archive.** It is final: nothing can be done with an archived record, and a rejected application cannot be restored. It adds its own reason, note, time
and administrator and leaves the rejection untouched.

| Decision | Reason codes |
|---|---|
| Rejection | `not_vegetarian`, `licence_invalid`, `documents_incomplete`, `duplicate_application`, `not_eligible`, `other` |
| Archive | `withdrawn`, `rejected`, `business_closed`, `other` |

- `other` needs an internal note (`internal_note_required`). With every other reason the note is optional. It has at most 500 characters
  (`internal_note_too_long`), and only administrators may see it. A partner sees the reason code.
- For a business, `withdrawn` is possible only from PendingApproval and `rejected` only from Rejected (`archive_reason_conflict`), so that an archived
  record never contradicts its own status.

## 4a. FSSAI licence (`FssaiLicence.cs`)

An outlet has up to three pieces of information: the **verified** licence (number, expiry date, time and administrator of the verification), a
**submission** that waits for review, and the reason and time of the **last refused review**.

- The number has exactly 14 digits (`licence_number_invalid`).
- **Submitting and reviewing belong to administrators** in Phase 1B (`licence_action_forbidden`). Owners may submit in a later phase. Managers and
  kitchen staff never do.
- The same administrator may submit and review a licence (confirmed on 2026-12-27).
- Only the verified licence counts for orders. A submission changes nothing until it is accepted; a refused one leaves the verified licence in force.
- **A licence is valid through its whole expiry date where the outlet is:** the local date of the given instant is compared with the expiry date. The
  server's time zone is never used.
- After that day the outlet stays Active and can be found, but takes no new orders (confirmed on 2026-12-27). An accepted renewal restores this at once, without another activation. Expiry is
  worked out from date and instant; there is no job and no stored state.
- An order is checked once, when it is accepted. A licence that expires later does not affect it.
- A review can only accept a licence that has not expired (`licence_expired`).
- Refusal codes, approved on 2026-12-27: `licence_not_found`, `licence_details_mismatch`, `licence_not_in_force`, `licence_expired`.

## 5. Opening hours (`OpeningHours.cs`)

- Weekly periods in the outlet's time zone, given by its IANA name (`Asia/Kolkata`). Windows names are refused. The server's zone is never used.
- Several periods a day are possible. The opening time is included, the closing time is not.
- A period that closes at or before its opening time ends on the next day: 18:00–02:00. 00:00–00:00 is a whole day; other equal times are refused.
- Overlaps are refused, also across midnight and from Saturday into Sunday. Periods may touch.
- An instant is converted to local time and compared with the clock there. When clocks change, the outlet keeps the times on its door: the period
  gets shorter or longer, a skipped hour does not occur, and a repeated hour counts both times. India does not change its clocks.
- Closures are two instants, stored in UTC, and are independent of the weekly hours.
- Codes: `opening_period_invalid`, `opening_periods_overlap`, `closure_invalid`, `time_zone_unknown`.

## 6. Can the outlet take an order? (`OrderAcceptance.cs`)

`OrderAcceptance.Decide(state, fulfilment, instant)` returns one reason. It is the first that applies, in this order:

| Code | When |
|---|---|
| `business_not_approved` | The business waits for its approval or was rejected |
| `business_suspended` | The business is suspended |
| `outlet_inactive` | The outlet is a draft, deactivated or archived |
| `licence_missing` | No licence was verified yet, also while one waits for review |
| `licence_expired` | The last day of the verified licence is over |
| `outlet_not_configured` | Services or opening hours are missing |
| `fulfilment_not_offered` | The outlet does not offer takeaway or delivery, as requested |
| `temporarily_closed` | A closure applies |
| `outside_opening_hours` | The weekly hours do not include the instant |
| `outlet_paused` | Staff paused the outlet; it would otherwise take the order |
| `accepted` | None of the above |

**Being found is less than taking orders** (`OrderAcceptance.IsDiscoverable`): customers can find every active outlet of an approved business that is
not archived. This includes a restaurant with dine-in only, which never takes an order through Dharma, and outlets that are closed or paused or
whose licence has expired.

The codes are part of the contract and are spelled out in the code. The caller supplies the instant. PIN code, minimum order and menu are not part of it.

## 7. Members and permissions (`FoodAccess.cs`)

| Capability | Owner | Manager | KitchenStaff |
|---|---|---|---|
| View the outlet, its menu and its orders | Yes | Yes | Yes |
| Mark dishes as sold out or available | Yes | Yes | Yes |
| Pause and resume | Yes | Yes | Yes |
| Start preparing, make ready | Yes | Yes | Yes |
| Accept, reject, dispatch, complete; see customer, amounts and payment | Yes | Yes | No |
| Outlet settings (hours, closures, delivery area, order terms, cash on delivery) | Yes | Yes | No |
| Manage the menu | Yes | Yes | No |
| Cancel after acceptance, record a failed order | Yes | Yes | No |
| Approve, suspend, activate, deactivate | No | No | No (administrators only) |

- An owner reaches every outlet of the business, also future ones, and cannot be limited to some (`owner_outlets_not_allowed`).
- Managers and kitchen staff reach only the outlets they are assigned to; without an assignment, none.
- An inactive membership gives nothing. Roles in one business have no effect in another, even if a membership names a foreign outlet.
- `OutletNotReachable` and `PermissionDenied` are different results: an API must answer the first as if the outlet did not exist.
- Adding and changing members: §12. The matrix was confirmed with the acceptance of Phase 1A. The product owner changed it for orders on 2026-12-30: [38](38-food-order-management.md) §3.

## 7a. The last owner (`FoodOwnership.cs`)

- **Every business has at least one reachable owner.** A transfer, demotion or revocation that takes the last one away is refused (`last_owner`).
  The rule looks at the complete result, so a transfer to a new owner is one change. The database step must run it under the lock of the organisation
  (design §10.3).
- **One exception:** deactivating an account for security reasons is never refused, even if it belongs to the last owner. It changes no membership, so
  the ownership and its history stay.
- `LeftWithoutOwner` names the businesses that such a deactivation leaves without a reachable owner. `NeedingAnOwner` lists all businesses that need one
  now. Rejected and archived businesses need none.
- The exception does not weaken the rule: the unreachable owner cannot be removed before there is a new one. Changes that take no owner away stay
  possible, so an administrator can add the new owner.
- **A business without a reachable owner may continue trading (accepted in Phase 1B).** It keeps its status and is never suspended or deactivated
  automatically for this reason. The order decision does not look at owners.
- **Administrators can find it and may suspend it:** `GET /admin/food/businesses/without-owner`, and a notice above the list of food businesses in the portal.
- Approving a new application is different: it needs an owner who can sign in (`business_owner_required`).

**Required durable alert.** Item 2 exists as `IFoodBusinessService.ListNeedingAnOwnerAsync`; items 1 and 3 come with the account function. Only administrators see it (`OwnerAlert.MaySee`):

1. An audit record with the code `business_without_owner`, written in the same transaction as the deactivation, like every administrative change.
   The rule itself never refuses the deactivation; only a technical failure can undo both together, and then the administrator repeats it.
2. A list in the administration, worked out from memberships and accounts each time it is opened. A business stays on it until it has a reachable owner
   again. A lost message therefore cannot hide one, and no additional table is needed.
3. A notification to administrators, in a later phase, in addition to the first two.

## 8. Money (`FoodMoney.cs`)

- ₹249.00 is `24900`. Never negative; sums and products that do not fit are refused instead of wrapping around.
- There is only one currency, so currencies cannot be mixed. An amount that arrives with another currency code is refused.
- Rupees convert only through `FromRupees` and `ToRupees`. Fractions of a paisa are refused, not rounded. No conversion operator exists.

## 9. Deferred

| Topic | Where it belongs |
|---|---|
| Account deactivation, the owner alert of §7a, notifications | With the persistence and later |
| Licences submitted by owners | Together with the partner portal (§13) |
| Menus, dietary mark, copying, pictures | Built in Phase 2: [30](30-restaurant-menus.md) |
| PIN codes, minimum order, delivery fee | Built: [31](31-food-catalogue.md) §4, [33](33-food-checkout.md) §2 |
| Orders, order states | Decisions 8 to 10. Cart, quote and the placing of an order are built: [32](32-food-cart.md), [33](33-food-checkout.md), [34](34-food-orders.md). What partners do with orders is not |
| Payment gateway, delivery integration | Not planned without a separate decision |

## 10. Validation and next phase

Results of 2026-12-26.

| Suite | Accepted baseline | With Phase 1B step 1 |
|---|---|---|
| Unit | 1056 passed | 1135 passed (247 of them for food) |
| Architecture | 53 passed | 53 passed |
| Migration safety, without a database | 48 passed | 48 passed |
| Admin API, tests without a database | 116 passed | 116 passed |
| Integration, tests without a database | 60 passed | 60 passed |
| Admin API, Integration and Migration safety on MySQL | 759, 154 and 28 passed | Not run: this step may not connect to MySQL |

- Evidence: `test-results/restaurant-cloud-kitchen-phase-1b-step-1/`; Phase 1A: `test-results/restaurant-cloud-kitchen-phase-1a/20261226_210000/README.md`;
  baseline: `test-results/migration-safety-regression-validation/20261226_232539/`.
- Step 2: §12.

## 11. Phase 1B: approved decisions and design

Full design with tables, constraints and tests: `test-results/restaurant-cloud-kitchen-phase-1b-design/20261226_212515/README.md`.

**Approved on 2026-12-26**

1. The business approval is stored only in `food_businesses`, the outlet kind in `food_outlets`.
2. One role per user and business.
3. Several owners are possible; at least one is always active, with the exception of §7a.
4. Rejection and archive are distinguishable. `Rejected` is final; a new attempt is a new application. Reason codes as in §4.
5. Administrators add members in the MVP.
6. Opening hours and closures are part of Phase 1B.
7. The role `RESTAURANT` comes in Phase 1C. (The order for Phase 1C excludes it as a substitute for a membership. It is not registered: §13.)
8. An outlet takes orders only with a valid FSSAI licence; the last day counts. Administrators submit it for now, owners later, managers never.
9. The six pending migrations follow the staged rollout. Access to Development is not authorised.
10. Migrations run only by an explicit command. This protection is built and accepted (`docs/development/database-migrations.md`).

| Step | State |
|---|---|
| 1. Domain rules | Implemented and tested; step 2 was authorised on top of it |
| 2. Database foundation: seven tables, mapping, stores, MySQL tests | Accepted; tested on the isolated server (§12) |

**Additions to the table design that step 1 needs, approved with step 2**

| Table | Addition | Reason |
|---|---|---|
| `food_businesses` | `PreviousOrganizationId char(36) NULL` → `food_businesses.OrganizationId`, `RESTRICT`, with an index | The new application names the rejected one |
| `food_businesses`, `food_outlets` | `ArchiveNote varchar(500) NULL`, only together with an archive entry | The note is required for `other` |
| `food_businesses`, `food_outlets` | Check: reason `other` needs its note, for rejection and archive | Domain and database agree |

**Unchanged design:** every change compares and increases a version; pause and resume use their own `PauseVersion`; `DayOfWeek` is the local day on which
a period begins, 0 = Sunday; changes of members lock the organisation.

## 12. Database foundation (Phase 1B step 2)

Migration `20261226185543_AddFoodPartnerFoundation`: seven new tables, no change to any other. The way back is refused as soon as one organisation exists.

| Module | Tables | Only class that touches them |
|---|---|---|
| Identity | `partner_organizations`, `partner_memberships` | `EfPartnerMembers`, contract `IPartnerMembers` in `Dharma.Shared` |
| Restaurant | `food_businesses`, `food_outlets`, `food_outlet_staff`, `food_outlet_hours`, `food_outlet_closures` | `EfFoodStore`, contract `IFoodStore` (internal) |

**Services** (`backend/src/Restaurant/Application/`): `IFoodBusinessService`, `IFoodMemberService`, `IFoodOutletService`, and since Phase 1C `IFoodPartnerService`. Methods that
take an administrator only check that the account is active; **the endpoint must check the administrator policy first.** The endpoints: §13.

**Every change** runs in one `READ COMMITTED` transaction with a lock wait of 5 seconds, and its audit record is saved in the same transaction.
Refusals and failures are recorded separately after the rollback, as `Denied` or `Failed`.

- **Lock order:** organisation, business, membership, user, outlet. `PartnerLockOrder` refuses a wrong order before the statement is sent.
- **Several rows are locked only through a prescribed index.** Without it, MySQL sometimes read all memberships and waited for other businesses.
- **Members:** each change locks the organisation and looks at all its memberships, so the last-owner rule also holds for changes at the same time.
  A transfer is one transaction. A revocation deletes the outlet assignments and has effect with the next request.
- **Versions:** ETags `g1-` (organisation), `b1-` (business), `m1-` (membership with its outlets), `o1-` (outlet with hours and closures), `p1-` (pause
  only). Missing: `428`; wrong kind: `400`; outdated: `412`. An outdated pause request also gets the current pause.
- **No automatic repetition.** `409 food_busy` means that nothing was saved; `503 food_outcome_unknown` means that the commit was not confirmed, and the
  caller must load the state again.
- **Closures may overlap.** The outlet is closed while at least one applies. A cancelled closure stays stored.
- **Security:** deactivating an account takes no lock in these tables and is never refused by the last-owner rule.

**What the database cannot check, and the services do:** that a previous application was rejected; overlapping weekly hours; the expiry of a licence; the
last owner; the list of reason codes; that an owner has no outlet assignments.

**Not confirmed yet, required before the launch for customers:** the rules for FSSAI licences (§4a) are technical. A food-law adviser must confirm the legal
interpretation: which licence kinds count, the last day, the effect of a pending renewal, and what customers must be shown.

Results of 2026-12-27: unit 1139, architecture 59, Admin API 934 and 1 skipped, integration 214, migration safety 76, portal 633, mobile 490; no failures.
Report and evidence: `test-results/restaurant-cloud-kitchen-phase-1b-step-2/`.

## 13. Partner APIs (Phase 1C)

**State on 2026-12-27:** accepted, uncommitted. All endpoints are in `Dharma.Admin.Api`. The portal uses them (§14), no app does.

| Group | Route | Policy |
|---|---|---|
| Administrators | `/api/v1/admin/food/**` (34 endpoints) | `AdminOnly` |
| Partners | `/api/v1/partner/food/**` (13 endpoints) | `FoodPartner`: active account and session. It checks no role; the services check the membership on every call |

**What a member may do** (administrators use their own routes; they have no access through the partner routes without a membership)

| Action | Owner | Manager | KitchenStaff |
|---|---|---|---|
| Apply for another business; the applicant becomes its owner | Yes | No | No |
| Apply again after a rejection | Yes | No (403) | No (403) |
| See the business and its status, reason of a rejection | Yes | Yes | Yes |
| See the contact data and GSTIN of the business | Yes | No (`null`) | No (`null`) |
| See outlets | All | Assigned ones | Assigned ones |
| Create an outlet (as draft) | Yes | No (403) | No (403) |
| Description and contact phone, services, hours, closures; since Phase 3B the delivery area ([31](31-food-catalogue.md) §4), since Phase 4B the order terms ([33](33-food-checkout.md) §2), since Phase 4D cash on delivery ([35](35-food-payments.md) §2) | Yes | Assigned ones | No (403) |
| Pause and resume | Yes | Assigned ones | Assigned ones |

Only administrators approve, reject, suspend, reinstate and archive a business; correct its names and profile; change name, address and time zone of an outlet;
activate, deactivate and archive an outlet; submit and review licences; and add, change, revoke and restore members or transfer the ownership.

- **Isolation:** an unknown record, one of another business, one that is not assigned and an archived one give the same `404`. `403 permission_denied` appears
  only for a record that the caller may see. Members of a rejected business may only read.
- **Partners never see** internal notes, ids of administrators, archive entries or the times of a licence review.
- **Codes** in requests and answers are lower case with underscores, for example `pending_approval`, `cloud_kitchen`, `kitchen_staff`, `monday`; other
  spellings are refused. Instants need `Z` or an offset. Opening hours are always the whole week, at most 70 periods.
- **Versions:** a field `version` and the header `ETag` hold the value for `If-Match`; kinds and errors as in §12. The names of a business and the pause of an
  outlet have versions of their own. The `412` for a pause contains `currentPause`.
- **Errors** are ProblemDetails with `code` and `traceId`. An invalid request is `400 food_request_invalid` with the fields in `errors`.
- **Licence:** the four refusal codes of §4a. The same administrator may submit and review; the audit records name the person of each step. An outlet with an
  expired licence can be found but takes no orders (`orders` in the answer: `licence_expired`).

**Sign-in of partners (approved on 2026-12-27)**

- An active account with at least one active membership gets a code from the admin host and may sign in. No role is granted or needed.
- The membership is checked when the code is requested, when it is verified and at each renewal. After the last revocation the next renewal ends the session; access to
  the business ends with the next request.
- An account without role and membership gets the same answer as before and no code. The sign-in with username and password stays for administrators only.
- Routes for administrators and Pooja shops, and `/auth/me`, still refuse such an account. The portal shows it the partner pages of §14.
- **A first application is entered by an administrator** in the MVP, for an account that exists already. That account becomes the first owner.

**Who may apply (accepted on 2026-12-27)**

- An owner may apply for another business with the same account. Managers, kitchen staff and accounts without an active membership may not.
- People without a membership cannot register themselves as food partners. This is deferred to a later phase.
- **How it is enforced** (since 2026-12-27): inside the transaction the caller needs an active membership as owner of at least one business that is not archived, whatever its status.
  Everybody else gets 403 `permission_denied`, with an audit record. History of the rule: `test-results/restaurant-cloud-kitchen-phase-1c/20261227_091355/CORRECTION-20261227-business-applications.md`.

**Also approved on 2026-12-27:** partners change only description and contact phone of an outlet; only owners create outlets; managers may change services; only owners see
contact data and GSTIN. Licences submitted by owners come later, with the partner portal.

**No role `RESTAURANT` is registered or needed.** Later improvements and release requirements: end of §14.

Tests on MySQL include the new reads and partner commands that meet a revocation or an archiving. Report: `test-results/restaurant-cloud-kitchen-phase-1c/`.

## 14. Portal pages (Phase 1D)

Built in the existing portal (`admin/src/features/food`), accepted on 2026-12-27. One portal and one sign-in page serve administrators, Pooja shop owners and food partners.

**Who sees what**

| Signed-in user | How the portal knows | Pages |
|---|---|---|
| Administrator | Role from `GET /auth/me` | `/food/businesses`, one business, one outlet |
| Food partner | `GET /partner/food/businesses` is not empty | `/partner/food/business`, `/partner/food/outlets`, one outlet |

- `GET /auth/me` still answers 403 to an account without a portal role. The portal then decides by the list of businesses. A role is never read from the answer to the code.
- Somebody with a portal role and a membership has both sets of pages. A membership added after the sign-in appears for them at the next sign-in.
- The portal hides what a role cannot do; only the API decides. A business that the list does not contain is never requested.

**Actions of members on the screen:** owners create outlets and apply for another business; owners and managers change contact, description, services, delivery PIN codes, order terms, cash settings, hours and closures; kitchen staff
only pause and resume.

**Changes**

- Each dialog sends the version that was shown when it opened. After a 412 it cannot send again; it leads to the latest data and overwrites nothing.
- After a new application or outlet without an answer, the dialog does not offer to send again, because the server may have saved it.
- Times are entered and shown on the clock of the outlet, not of the browser.

**What the API does not offer:** a search of businesses by name (the page filters only a complete result); outlet count, owner and licence state in the business list; names of members
(looked up among the first 100 accounts, otherwise the account id is shown); one list of all memberships; a history of licence reviews.

**Known limitations, accepted on 2026-12-27**

| Limitation | What it needs |
|---|---|
| No limit on the applications of one owner | A product decision, later |
| No search of businesses by name | An addition to the API |
| Accounts are looked up only among the first 100 results | Better paging or a search |
| An administrator or shop owner who becomes a food partner sees the partner pages only after signing in again | A later improvement |
| The FSSAI rules are not confirmed by a food-law adviser (§12) | **Required before the launch for customers** |

Report: `test-results/restaurant-cloud-kitchen-phase-1d/`.
