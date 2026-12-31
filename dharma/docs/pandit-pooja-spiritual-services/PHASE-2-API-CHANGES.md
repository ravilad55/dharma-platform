# Pandit management and verification (Phase 2): API changes

**Date:** 2026-12-31. **Status:** implemented, awaiting review. All changes are in the Admin API (`Dharma.Admin.Api`). The Customer API has no new endpoint and no changed answer.
Base: [Phase 1 API design](PHASE-1-API-DESIGN.md). Related: [implementation report](PHASE-2-IMPLEMENTATION-REPORT.md), [test report](PHASE-2-TEST-REPORT.md).

## 1. Overview

| Method and path | Policy | If-Match | Answer | State |
|---|---|---|---|---|
| GET `/api/v1/admin/pandits` | `AdminOnly` | – | 200 page | New |
| PUT `/api/v1/admin/pandits/{panditId}/profile` | `AdminOnly` | Pandit (`d…`) | 200 Pandit | New |
| POST `/api/v1/admin/pandits/{panditId}/members/{membershipId}/replace` | `AdminOnly` | Membership (`m…`) | 200 both memberships | New |
| POST `/api/v1/admin/pandits` | `AdminOnly` | – | 201 Pandit | Extended: optional `Idempotency-Key` |

The other twelve administrator endpoints and both partner endpoints of Phase 1 are unchanged. As before, refusals are problem details with `code` and `traceId`, and answers are not cached.

## 2. List

`GET /api/v1/admin/pandits?search=&providerStatus=&verificationStatus=&page=1&pageSize=20`

| Parameter | Rule |
|---|---|
| `search` | Up to 100 characters, in display name, city or state. The legal name is not searched. `%`, `_` and `\` are ordinary characters |
| `providerStatus` | `active` or `inactive` |
| `verificationStatus` | `pending`, `verified`, `rejected` or `revoked` |
| `page` | From 1 |
| `pageSize` | 1 to 100, default 20 |

```json
{
  "items": [{
    "id": "…", "displayName": "Pandit Example", "city": "Pune", "state": "Maharashtra",
    "providerStatus": "inactive", "verificationStatus": "pending",
    "missing": ["provider_inactive", "not_verified", "no_active_member"], "createdAtUtc": "…"
  }],
  "page": 1, "pageSize": 20, "totalCount": 1
}
```

The newest Pandit is first. Rows of the old invented catalogue do not appear. A wrong parameter is 400 `pandit_request_invalid` with the name of the field.

## 3. Profile

`PUT …/{panditId}/profile` has the same fields and rules as creating a Pandit. Every field is sent, also those that stay the same.

- The version of the Pandit changes. A second request with the old version is 412 `version_mismatch`, one without a version 428 `precondition_required`.
- Sending the stored values again changes nothing: same version, no audit record.
- Provider, verification, history and account do not change, also for a verified Pandit.
- 400 `private_data_not_allowed` for phone numbers, email addresses and numbers of identity documents in any text.

## 4. Replacing the account

`POST …/members/{membershipId}/replace` with `{ "userId": "…" }`. `membershipId` is the active membership, and If-Match is its version.

```json
{ "previous": { "id": "…", "userId": "…", "status": "revoked", "accountIsActive": true, "version": "m1-3" },
  "current":  { "id": "…", "userId": "…", "status": "active",  "accountIsActive": true, "version": "m1-1" } }
```

| Status and code | When |
|---|---|
| 404 `pandit_not_found`, `member_not_found`, `user_not_found` | Unknown, or a membership of another Pandit |
| 409 `member_revoked` | This membership is not active any more |
| 409 `member_active` | The same account |
| 409 `user_inactive` | The new account is deactivated |
| 409 `account_has_pandit` | The new account is linked to another Pandit |
| 409 `account_is_verifier` | The new account belongs to the administrator whose verification is in force |
| 403 `replacement_own_account` | An administrator would move a verified Pandit to the own account |
| 412 `version_mismatch` | Somebody changed the membership first |
| 409 `pandit_busy` | A lock did not come in time. Nothing was saved |

Linking and restoring keep their rule from Phase 1: 409 `pandit_is_verified` while the Pandit is verified.

## 5. Repeating a creation

`POST /api/v1/admin/pandits` accepts the header `Idempotency-Key`: 1 to 100 visible ASCII characters without spaces and commas, as for orders and stock.

| Request | Answer |
|---|---|
| Same administrator, same key, same content | 201 with the original answer. Nothing is created |
| Same key, other content | 409 `idempotency_conflict` |
| Same key, other administrator | Independent |
| Empty or invalid key | 400 `idempotency_key_invalid` |
| No key | As in Phase 1: each request creates a Pandit |

**Compatibility.** The header is optional, so a client from Phase 1 works without a change and without protection. The portal always sends a key.

**Same content** means equal after the server has trimmed the texts. **Original answer** means the state at the creation, also if the Pandit was changed since; read the Pandit for its present state.

**Retention.** Keys are kept permanently, as for orders. A key therefore never expires, and a late repetition cannot create a second Pandit. The table holds only hashes, the Pandit, the administrator and the time.
