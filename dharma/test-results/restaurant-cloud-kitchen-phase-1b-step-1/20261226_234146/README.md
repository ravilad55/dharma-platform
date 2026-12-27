# Phase 1B, step 1: updated domain rules

26 December 2026. **The domain rules now follow the approved Phase 1B design.** All 1135 unit tests and 53 architecture tests pass. No database was contacted, and no table, mapping, migration or endpoint was created or changed. Nothing in the running system calls these rules yet.

The rules in full: `docs/architecture/29-restaurant-domain.md`. Section 11 lists five points for your decision.

## 1. Domain files changed

All in `backend/src/Restaurant/Domain/`.

| File | Change |
|---|---|
| `FoodBusiness.cs` | New. Application, decisions, rejection, archive, new application after a rejection |
| `OutletLifecycle.cs` | New. Activate, deactivate, archive |
| `Decisions.cs` | New. Reason codes, internal note, who decided and when |
| `FssaiLicence.cs` | New. Licence, submission, review, renewal |
| `FoodOwnership.cs` | New. Last-owner rule, security exception, alerts |
| `OpeningHours.cs` | The outlet's time zone is now a type of its own, because the licence needs it too. The rules are unchanged |
| `OrderAcceptance.cs` | Licence and time zone added, new reasons, and which outlets customers can find |
| `Lifecycles.cs` | Removed. The first two files replace it |

`FoodAccess.cs`, `FoodMoney.cs` and `OutletServices.cs` are unchanged.

## 2. Old and new transitions

| Business | Phase 1A | Now |
|---|---|---|
| PendingApproval → Approved | Yes | Yes, needs an owner who can sign in |
| PendingApproval → Rejected | Missing | Yes, final, with reason |
| Approved ⇄ Suspended | Yes | Yes |
| Archive | Missing | From PendingApproval, Suspended or Rejected, once all outlets are archived. The status stays |

| Outlet | Phase 1A | Now |
|---|---|---|
| First status | PendingApproval | Draft |
| Approve | PendingApproval → Approved | Removed; only the business is approved |
| Activate | From Approved or Deactivated | From Draft or Deactivated. Needs an approved business, a valid verified licence, services and opening hours |
| Deactivate | Active → Deactivated | Unchanged, always possible |
| Archive | Missing | From Draft or Deactivated. The status stays |

- Only administrators perform any of these. Every other combination is refused.
- **After a rejection,** a new attempt is a new application with its own identity. It names the rejected one in `PreviousApplicationId`. The rejected one is only read and cannot change.

## 3. Licence validation

- An outlet holds the verified licence (number, expiry date, time and administrator), a submission waiting for review, and the last refusal.
- **Valid means:** the local date of the given instant, in the outlet's time zone, is not after the expiry date. The server's time zone is never used.
- Example: a licence until 31 December 2026 in India is valid until 18:29:59 UTC. From 18:30:00 UTC, new orders are refused with `licence_expired`.
- An expired outlet stays Active. An accepted renewal makes orders possible again without another activation. There is no job and no stored expiry.
- A renewal has no effect until it is accepted. If it is refused, the old licence stays in force.
- Only administrators submit and review. Owners, managers and kitchen staff are refused.
- Orders are checked once, at acceptance. A later expiry does not affect them.

## 4. Reason codes

| Decision | Codes |
|---|---|
| Rejection | `not_vegetarian`, `licence_invalid`, `documents_incomplete`, `duplicate_application`, `not_eligible`, `other` |
| Archive | `withdrawn`, `rejected`, `business_closed`, `other` |

- `other` needs an internal note; otherwise it is optional. At most 500 characters, for administrators only.
- Archiving is final and leaves the rejection's reason, note, time and administrator untouched.
- `withdrawn` fits only an application that is pending, `rejected` only a rejected one.

## 5. Security exception for the last owner

- Transfer, demotion and revocation are refused with `last_owner` if they take away the last owner who can sign in.
- Deactivating an account for security reasons is never refused. It changes no membership, so ownership and history stay.
- The rules name the businesses that lose their last reachable owner, and can list all businesses that need one. Only administrators may see this.
- The exception does not weaken the rule: the unreachable owner cannot be removed until a new one exists.
- **Required durable alert, documented and not built:** an audit record in the same transaction as the deactivation, and an administrators' list worked out from the memberships. A business stays on the list until it has an owner again, so a lost message cannot hide it. A notification comes later.

## 6. Priority of the order reasons

The first one that applies is returned:

1. `business_not_approved` (also for a rejected business)
2. `business_suspended`
3. `outlet_inactive` (draft, deactivated or archived)
4. `licence_missing`
5. `licence_expired`
6. `outlet_not_configured`
7. `fulfilment_not_offered`
8. `temporarily_closed`
9. `outside_opening_hours`
10. `outlet_paused`

`outlet_not_approved` no longer exists. An outlet with dine-in only can be found and looked at, but takes no orders through Dharma.

## 7. Unit tests

| File | Tests | State |
|---|---|---|
| `FoodBusinessTests.cs` | 29 | New: every transition, final rejection, new application, archive, all codes and notes |
| `FoodLicenceTests.cs` | 30 | New: last local day and first instant after it, time zones, leap years, ends of months, clock changes, renewal, roles, accepted orders |
| `FoodOwnershipTests.cs` | 11 | New: last owner, security exception, alerts, administrators only |
| `FoodOutletRulesTests.cs` | 30 | Updated: new outlet statuses, activation conditions, archive |
| `FoodOrderAcceptanceTests.cs` | 33 | Updated: licence, priority, dine-in only, archived outlets |
| `FoodAccessTests.cs`, `FoodMoneyTests.cs`, `FoodOpeningHoursTests.cs` | 22, 35, 57 | Unchanged |

- All tests use fixed instants. None reads a clock.
- **Do the tests notice a broken rule?** In a separate copy, I broke 40 rules, one at a time. The tests failed for all 40 (`evidence/rule-changes.txt`).
- **Limit:** there is no food order yet. "Accepted orders continue" is therefore tested for the acceptance decision and for the permission to process orders, not for a real order.

## 8. Test results

| Suite | Accepted baseline | Now |
|---|---|---|
| Unit, complete | 1056 passed | **1135 passed**, 0 failed, 0 skipped |
| Of these, food | 168 | 247 |
| Architecture | 53 passed | **53 passed** |
| Migration safety, offline tests | 48 passed | **48 passed** |
| Admin API, tests without a database | 116 passed | **116 passed** |
| Integration, tests without a database | 60 passed | **60 passed** |

The solution builds with 0 warnings and 0 errors.

**Not run:** the MySQL tests (Admin API 759, Integration 154, Migration safety 28), because this step may not connect to MySQL. Without the address of a test server, the 759 and 154 stop before connecting and appear as failed in the raw output. Only the unit tests use the changed code, so I expect no effect on them.

## 9. No change to database, migrations or API

- Compared by checksum with the state before this step: outside the food domain and its unit tests, only documentation changed.
- No entity, mapping, migration, `DharmaDbContext`, endpoint, role, portal, app, Pooja Samagri or migration-protection file changed. No package was installed.
- Documentation changed: 29, 13, `AI_PROJECT_STATUS.md`, and a dated note at the top of the Phase 1B design report.

## 10. Git and stashes

- Branch `feature/admin-panel-project`, HEAD `58c45609b7ac9c951cea67be7baaa284d7034913`, unchanged. Nothing staged or committed.
- Both stashes are intact: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a` and `372a026e41298cbb8ab434efbcf2f675ccf40f70`.
- Status after this step: `evidence/git-status.txt`.

## 11. Remaining work before the database

**For your decision**

| # | Question | As built |
|---|---|---|
| 1 | Codes for a refused licence review. You approved the field, but no list | Proposal: `licence_not_found`, `licence_details_mismatch`, `licence_not_in_force`, `licence_expired` |
| 2 | Can customers still find an outlet whose licence has expired? | Yes, but it takes no orders |
| 3 | Does a business without a reachable owner keep taking orders? | Yes. Administrators see it and can suspend it |
| 4 | May the same administrator submit and verify a licence? | Yes |
| 5 | Three additions to the approved tables | A reference to the rejected application on `food_businesses`; an archive note on businesses and outlets; checks that `other` has its note |

> **Decided since (27 December 2026):** a business without a reachable owner may continue trading; administrators can find and suspend it. This is no longer an open question.

**Part of the database step, not authorised**

- The migration with the seven tables, mapping, stores and MySQL tests.
- Loading saved records back into these domain types. They can currently be created only through decisions.
- The lock of the organisation for changes of owners, so that two simultaneous changes cannot remove both.
- Audit records, including the owner alert.

**Later:** account deactivation itself, endpoints, notifications, menus, orders. The last day of validity should still be confirmed by a food-law adviser, as the design notes.
