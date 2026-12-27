# Correction to the Phase 1C report: who may apply for a food business

27 December 2026. Amends [README.md](README.md) (§3, §6, §13, §16) and [ASSESSMENT.md](ASSESSMENT.md) (§4). Their text stays as reviewed; the README only got a pointer to this note.

## 1. The accepted rule

| Who | First application | Another business, own account | New application after a rejection |
|---|---|---|---|
| Administrator | Yes, for an existing Dharma account, which becomes the first owner | For a named owner | For a named owner |
| Owner | – | Yes | Yes, for the own rejected business |
| Manager | No | No | No |
| KitchenStaff | No | No | No |
| Account without an active membership | No. Self-registration is deferred | No | No |

Partners sign in through an active membership. There is no role `RESTAURANT`, and no administrator role is needed.

## 2. What was wrong in the documents

- The matrix said "Yes" for managers, kitchen staff and accounts without a membership.
- The report said that an administrator enters the first application, and at the same time that every signed-in account may apply.

## 3. The program does not follow the rule yet

`POST /api/v1/partner/food/businesses` checks only that the account and session are active. `FoodPartnerService.ApplyAsync` reads a membership only if the request names a rejected application.
Result of a call without `previousBusinessId`, in a separate copy of the code, with tables in memory:

| Caller | Answer now | Accepted rule |
|---|---|---|
| Owner | 201, becomes owner | 201 |
| Manager | 201, becomes owner | Refuse |
| KitchenStaff | 201, becomes owner | Refuse |
| Owner whose membership was revoked, session still open | 201, becomes owner | Refuse |
| Customer without a membership | 201, becomes owner | Refuse |
| Pooja shop owner without a membership | 201, becomes owner | Refuse |
| Administrator without a membership | 201, becomes owner | Refuse here; the administrators' route is the right one |

- **What limits it today:** a customer without a membership cannot sign in to the admin host, so that call needs a session which the host does not issue. All the others can have one.
- **What it does not allow:** a new application waits for approval. It gives no access to another business, and an outlet can take no order before an administrator approves the business.
- **Revoked owners are the worst case:** a new application gives them an active membership again, and with it the sign-in.
- The other checked rules hold: sign-in through an active membership only, no role `RESTAURANT`, a revoked member is refused with the next request, administrator routes need `ADMIN`,
  and only an owner can follow up a rejected application.

**No program code was changed for this note.** Phase 1D was not started, because its start depends on this rule.

## 4. Proposed repair, needs approval

1. `ApplyAsync` requires an active membership as **owner** of at least one business that is not archived, checked inside the transaction. Otherwise 403 `permission_denied`, with an audit record.
   Owners of a waiting, suspended or rejected business may apply; the rule in the brief makes no exception for them.
2. The administrators' route stays as it is.
3. Tests: one for each caller above, and one for a revocation at the same time on the isolated test server. **Existing Phase 1C tests must change:** the shared helper `FoodApiKit.ApplyAsync` and
   several tests apply with a new account, which the rule forbids. They would let an administrator enter the first application.
4. No migration, no new package.

## 5. Addendum: the repair was approved and made on 27 December 2026

Sections 3 and 4 describe the state before the repair.

- `FoodPartnerService.ApplyAsync` follows section 4, point 1. The administrators' route is unchanged. No migration, no new package.
- **All callers of section 3 except the owner now get 403 `permission_denied`.** Owners of a waiting, suspended or rejected business may apply.
- **Changed Phase 1C tests:** the helper `FoodApiKit.ApplyAsync` lets an administrator enter the first application. The tests that relied on the old rule were changed
  (`FoodBusinessApiTests`, `FoodPartnerApiMySqlTests`).
- **New tests:** every caller who may not apply, the owner in three states of the first business, and on MySQL an application at the same time as the revocation of the owner.

| Suite, full run after the repair, isolated test server | Passed | Failed | Skipped |
|---|---|---|---|
| Admin API | 996 | 0 | 1 |
| Integration | 214 | 0 | 0 |
| Migration safety | 76 | 0 | 0 |
| Architecture | 59 | 0 | 0 |
| Unit | 1139 | 0 | 0 |

The skipped test needs a copy of the Development data and was skipped before as well.
