# Pandit foundation (Phase 1): API design

**Date:** 2026-12-31. **Status:** implemented, awaiting review. All endpoints are in the Admin API (`Dharma.Admin.Api`). The Customer API has no new endpoint and no changed answer.
Related: [implementation report](PHASE-1-IMPLEMENTATION-REPORT.md), [database design](PHASE-1-DATABASE-DESIGN.md).

## 1. Access

| Policy | Who | How it is decided |
|---|---|---|
| `AdminOnly` (existing) | Administrators | Role and account from the database on every request |
| `PanditPartner` (new) | Any active account with a valid session | It gives no data by itself: the service reads the active membership on every request |

There is no role `PANDIT`. A Pandit's membership opens no food or shop endpoint, and a food membership opens no Pandit endpoint. A linked account can request a code at the existing sign-in of the Admin API.

## 2. Endpoints for administrators

Base: `/api/v1/admin/pandits`

| Method and path | If-Match | Answer | Purpose |
|---|---|---|---|
| POST `/` | – | 201 Pandit | Create: inactive, verification pending, no account |
| GET `/{panditId}` | – | 200 Pandit | One Pandit with all three states and what is missing |
| POST `/{panditId}/verification/verify` | Pandit | 200 Pandit | All four checks passed, account linked |
| POST `/{panditId}/verification/reject` | Pandit | 200 Pandit | With a reason |
| POST `/{panditId}/verification/revoke` | Pandit | 200 Pandit | With a reason |
| POST `/{panditId}/verification/reopen` | Pandit | 200 Pandit | Back to pending after a rejection or revocation |
| GET `/{panditId}/verifications` | – | 200 list | The whole history |
| POST `/{panditId}/activate` | Provider | 200 Pandit | Needs a verified Pandit and an active account |
| POST `/{panditId}/deactivate` | Provider | 200 Pandit | With a reason |
| GET `/{panditId}/members` | – | 200 list | Also revoked memberships |
| POST `/{panditId}/members` | – | 201 membership | Link an existing account |
| POST `/{panditId}/members/{membershipId}/revoke` | Membership | 200 membership | Not while the provider is active |
| POST `/{panditId}/members/{membershipId}/restore` | Membership | 200 membership | Same conditions as a link |

## 3. Endpoints for Pandits

| Method and path | Answer |
|---|---|
| GET `/api/v1/partner/pandits` | The own Pandit profiles; empty without a membership |
| GET `/api/v1/partner/pandits/{panditId}` | One of them, otherwise 404 |

The answer has `id`, `profile`, `providerStatus`, `verificationStatus`, `membershipStatus` and `missing`. It has no legal name, reasons, notes, checks or administrators. Pandits can change nothing in Phase 1.

## 4. Requests

Create:

```json
{
  "legalName": "Example Name", "displayName": "Pandit Example", "description": "Optional, up to 2,000 characters",
  "experienceYears": 12, "city": "Pune", "state": "Maharashtra", "languages": ["Marathi", "Sanskrit"]
}
```

Verify:

```json
{
  "checks": [
    { "check": "identity_seen", "passed": true }, { "check": "phone_confirmed", "passed": true },
    { "check": "conversation_held", "passed": true }, { "check": "reference_contacted", "passed": true }
  ],
  "note": "Optional and internal, up to 500 characters"
}
```

Reasons. `other` needs a note.

| Action | Codes |
|---|---|
| Reject | `identity_not_confirmed`, `phone_not_confirmed`, `conversation_not_satisfactory`, `reference_not_confirmed`, `other` |
| Revoke a verification | `information_incorrect`, `quality_concern`, `requested_by_pandit`, `other` |
| Deactivate | `requested_by_pandit`, `quality_concern`, `other` |

Link an account: `{ "userId": "…" }`.

## 5. Versions

The Pandit, its provider and each membership have versions of their own. The value for `If-Match` is the field `version` of that part, in quotation marks: `d1-…` for the Pandit, `v1-…` for `provider.version`, `m1-…` for a membership. Missing: 428 `precondition_required`. Malformed or of another part: 400 `if_match_invalid`. Outdated: 412 `version_mismatch`.

## 6. Errors

Problem details with `code` and `correlationId`, as everywhere in Dharma.

| Status | Codes |
|---|---|
| 400 | `pandit_request_invalid` (names the field), `private_data_not_allowed`, `internal_note_required`, `internal_note_too_long`, `verification_checks_incomplete`, `verification_checks_invalid`, `if_match_invalid` |
| 403 | `verification_own_profile`, `actor_inactive` |
| 404 | `pandit_not_found` (also for a row of the old catalogue and for somebody else's Pandit), `member_not_found`, `user_not_found` |
| 409 | `verification_status_conflict`, `provider_status_conflict`, `verification_required`, `account_required`, `member_exists`, `member_limit_reached`, `member_active`, `member_revoked`, `account_has_pandit`, `pandit_is_verified`, `provider_is_active`, `user_inactive`, `pandit_busy` |
| 412, 428 | `version_mismatch`, `precondition_required` |
| 503 | `pandit_outcome_unknown`: read the present state before trying again |

## 7. Audit

| Action | Target |
|---|---|
| `pandit.create` (also the submission of the verification) | `pandit` |
| `pandit.verification.verify`, `.reject`, `.revoke`, `.reopen` | `pandit` |
| `pandit.provider.activate`, `.deactivate` | `pandit` |
| `pandit.member.link`, `.revoke`, `.restore` | `partner_membership` |

Each entry has the administrator, time, correlation id, result, and the codes before and after. It has no names, descriptions or notes. A success is saved in the transaction of the change. Refusals and failures are recorded after the rollback. Requests refused for their form, for example with an invalid field, are not audited.

## 8. Not included

List and search, editing a profile, the pooja catalogue, prices, availability, bookings, payment, and pages in the portal or app.
