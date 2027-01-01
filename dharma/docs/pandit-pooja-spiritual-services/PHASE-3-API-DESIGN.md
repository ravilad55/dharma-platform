# Pooja catalogue and samagri (Phase 3): API design

**Date:** 2026-12-31. **Status:** implemented and tested, uncommitted, awaiting review.
Related: [implementation report](PHASE-3-IMPLEMENTATION-REPORT.md), [database design](PHASE-3-DATABASE-DESIGN.md), [test report](PHASE-3-TEST-REPORT.md).

No existing endpoint was changed or removed. The old Pandit endpoints of the customer API answer as before.

## 1. Who may do what

| Account | Read all, write drafts, submit, withdraw | Approve, reject, publish, unpublish, archive, change categories | Customer endpoints |
|---|---|---|---|
| `ADMIN` | yes | no (403) | no |
| `ADMIN` and `CONTENT_APPROVER` | yes | yes | no |
| `CONTENT_APPROVER` without `ADMIN` | no | no | no |
| `CUSTOMER` | no | no | yes, read only |
| Pandit, shop owner, food partner, not signed in | no | no | only with a customer sign-in |

`CONTENT_APPROVER` is a new role code for decision D20. It is granted and removed with the existing endpoints and page for roles, so the existing rules hold: only another administrator can grant it, each change is audited, and it acts on the next request. The policy `ContentApprover` asks for both roles.

## 2. Administrator endpoints: Poojas

Base `/api/v1/admin/poojas`.

| Method and path | Purpose | Right |
|---|---|---|
| `GET /` | List. `search`, `categoryId`, `status`, `page`, `pageSize` (1–100) | ADMIN |
| `POST /` | New Pooja with draft 1 | ADMIN |
| `GET /{id}` | Released revision, working revision, version | ADMIN |
| `GET /{id}/revisions` | All revisions with content | ADMIN |
| `GET /{id}/history` | All steps with administrator, time and internal note | ADMIN |
| `POST /{id}/revisions` | Next revision as a copy of the released one | ADMIN |
| `PUT /{id}/draft` | Replaces the content of a draft or a rejected revision | ADMIN |
| `POST /{id}/submit` | Draft to pending approval | ADMIN |
| `POST /{id}/withdraw` | Pending approval or approved back to draft | ADMIN |
| `POST /{id}/approve` | Pending approval to approved | Approver |
| `POST /{id}/reject` | Body `{ "note": "…" }`, required | Approver |
| `POST /{id}/publish` | Body `{ "revisionNumber": 2 }`: exactly the revision that was looked at | Approver |
| `POST /{id}/unpublish` | Body `{ "note": "…" }`, optional | Approver |
| `POST /{id}/archive` | Body `{ "note": "…" }`, optional. Final | Approver |

`status` is one of `draft`, `pending_approval`, `rejected`, `approved` (state of the latest revision), `published`, `unpublished`, `archived`.

### Content of a revision

| Field | Rule |
|---|---|
| `categoryId` | Required, existing category |
| `name` | 1–200 characters. The same name may be used twice |
| `shortDescription` | 1–300 |
| `description` | 1–4,000 |
| `instructions`, `locationNotes` | Optional, up to 4,000 and 1,000 |
| `durationMinutes` | 15–1,440 in steps of 15 |
| `requiredPandits` | 1–100 |
| `languages` | 0–10, each up to 40 characters, no repetition |
| `basePriceMinor` | Whole paise, 1–100,000,000 (₹10,00,000) |
| `charges[]` | Up to 20: `name`, `description`, `amountMinor`. All required |
| `samagriArrangement` | `customer`, `dharma` or `pandit` |
| `samagri[]` | Up to 100: `name`, `description?`, `quantity?` (up to three decimals), `unit?` (only with a quantity), `isMandatory`, `suppliedBy`, `productId?` |
| `displayOrder` | 0–10,000 |

- The order of `charges` and `samagri` is the order of display.
- The upper limits only catch typing mistakes. They are no business rules.
- Texts with phone numbers, email addresses or numbers of identity documents are refused, as for Pandits.
- The currency is always `INR` and cannot be sent.

## 3. Administrator endpoints: categories

Base `/api/v1/admin/pooja-categories`.

| Method and path | Purpose | Right |
|---|---|---|
| `GET /` | All, by display order and name | ADMIN |
| `POST /` | New, starts inactive | Approver |
| `PUT /{id}` | Name, description, display order | Approver |
| `POST /{id}/activate`, `POST /{id}/deactivate` | Visible to customers or not | Approver |

There is no `DELETE`. Categories have no approval step of their own; customers see a change at once, so only an approver can make it.

## 4. Customer endpoints

Base `/api/v1/poojas`, reading only. **Since Phase 4D no sign-in is needed (D17), and requests are limited** ([report](PHASE-4D-IMPLEMENTATION-REPORT.md)).

| Method and path | Answer |
|---|---|
| `GET /categories` | Active categories with the number of published Poojas |
| `GET /` | Published Poojas. `search`, `categoryId`, `page`, `pageSize` |
| `GET /{id}` | One published Pooja with charges and checklist |

- A Pooja is visible only if it is published **and** its category is active. One method in the code decides this for all three endpoints.
- Everything else is 404 `pooja_not_found` without a reason.
- `revisionId` in the details names exactly this content. A later booking can refer to it.
- `productId` of a checklist item is present only while customers can see that product in the shop. Price and stock are not part of the answer; the app has to ask the shop.
- **Never in an answer:** drafts, status of revisions, internal notes, administrators, versions, audit data, hidden products, stock.

**Switch.** `PoojaCatalogue:Enabled` is on by default only in Development and Test. In every other environment, also Production, all three endpoints answer 404 until it is turned on.

## 5. Versions and repetition

Every change except creating needs `If-Match` with the version from the last answer.

| Case | Answer |
|---|---|
| Header missing | 428 `precondition_required` |
| Version of another Pooja or of a category | 400 `if_match_invalid` |
| Outdated | 412 `version_mismatch`, nothing changed |

A repeated step is therefore refused and never applied twice. Creating a Pooja has no key against repetition: a second request creates a second draft, which customers cannot see. The portal does not send again after a lost answer, but asks to check the list. A category cannot be created twice, because its name is unique.

## 6. Error codes

| Code | Status | Meaning |
|---|---|---|
| `pooja_request_invalid` | 400 | `errors` names the field, for example `samagri[1].productId` |
| `private_data_not_allowed` | 400 | Contact data or a number of an identity document |
| `internal_note_required`, `internal_note_too_long` | 400 | Reason for a rejection; at most 500 characters |
| `actor_inactive` | 403 | The administrator's account is deactivated |
| `pooja_not_found`, `pooja_category_not_found` | 404 | |
| `pooja_step_not_possible` | 409 | The state does not allow this step |
| `pooja_draft_exists` | 409 | A new revision is being worked on already |
| `pooja_archived` | 409 | Final |
| `pooja_category_name_taken`, `pooja_category_inactive` | 409 | |
| `pooja_busy` | 409 | Somebody else holds the lock. Nothing was changed |
| `pooja_outcome_unknown` | 503 | It is not known whether the change was saved. Read again |
