# Pandit foundation (Phase 1): database design

**Date:** 2026-12-31. **Status:** implemented, tested on the isolated test server, awaiting review. The migration has not been applied to Development or Production.
Related: [implementation report](PHASE-1-IMPLEMENTATION-REPORT.md), [API design](PHASE-1-API-DESIGN.md), [decision register](PHASE-0-DECISION-REGISTER.md).

## 1. Relations

```
partner_organizations (existing) 1 --- 0..1 service_providers (new) 1 --- 0..1 pandits (existing, extended)
        |                                                                        |
        | 1..n                                                                   | 1..n
partner_memberships (existing) n --- 1 users (existing)            pandit_verifications (new, append-only)
                                                                                 | 1..n
                                                                   pandit_verification_checks (new, append-only)
```

- A Pandit belongs to a **provider**. A provider is a partner organisation that offers services, as a food business is a partner organisation that sells food. The account of the Pandit is linked with a **membership** of that organisation (decision D14).
- V1 has one Pandit for each provider and at most one active account for each Pandit. The first rule is a unique index, the second is enforced by the service under a lock. Organisations with several Pandits need a new `Kind` and the removal of that index, not a new model.

## 2. Three separate states

| State | Where | Values |
|---|---|---|
| Provider | `service_providers.Status` | `Inactive`, `Active` |
| Verification | `pandits.VerificationStatus`, history in `pandit_verifications` | `Pending`, `Verified`, `Rejected`, `Revoked` |
| Membership | `partner_memberships.Status` | `Active`, `Revoked` |

Allowed steps of a verification: (new) → Pending; Pending → Verified or Rejected; Verified → Revoked; Rejected or Revoked → Pending. The database refuses every other step in the history.

## 3. Migration `20261230182851_AddPanditProviders`

It only adds. No existing table, column, index or row is removed or changed in meaning. It is the 29th migration; the 28 earlier ones are unchanged.

### New table `service_providers`

| Column | Type | Rule |
|---|---|---|
| `OrganizationId` | char(36) | Primary key, and foreign key to `partner_organizations` |
| `Kind` | varchar(20) | Only `Individual` in V1 |
| `Status` | varchar(20) | `Inactive` or `Active` |
| `DeactivatedAtUtc`, `DeactivatedByUserId`, `DeactivationReasonCode`, `DeactivationNote` | | Time, account and code together or not at all; never on an active provider; the reason `other` needs a note |
| `CreatedByUserId` | char(36) | The administrator |
| `Version` | bigint | Starts with 1, for `If-Match` |
| `CreatedAtUtc`, `UpdatedAtUtc` | datetime(6) | UTC |

### New table `pandit_verifications` (history)

| Column | Type | Rule |
|---|---|---|
| `Id` | char(36) | Primary key |
| `PanditId`, `Number` | char(36), int | Unique together; the numbers of a Pandit have no gap |
| `FromStatus`, `ToStatus` | varchar(20) | Only allowed steps; the first one has no `FromStatus` |
| `ReasonCode` | varchar(50) | Exactly for a rejection or revocation |
| `Note` | varchar(500) | Internal; required for `other` |
| `DecidedByUserId`, `CreatedAtUtc` | | Who and when (UTC) |

### New table `pandit_verification_checks` (history)

Primary key (`VerificationId`, `CheckCode`), and `Passed`. Codes: `identity_seen`, `phone_confirmed`, `conversation_held`, `reference_contacted`.

### New columns of `pandits`

| Column | Default for existing rows | Rule |
|---|---|---|
| `OrganizationId` | NULL | Unique; foreign key to `service_providers` |
| `VerificationStatus` | NULL | Set exactly if `OrganizationId` is set |
| `VerificationNumber` | 0 | Number of the latest step of the history |
| `VerifiedAtUtc`, `VerifiedByUserId` | NULL | Set exactly while verified |
| `Version` | 1 | For `If-Match` |

The constraint `CK_pandits_not_public` keeps `IsActive = 0` for every Pandit with a provider. The old customer endpoints show only `IsActive = 1`, so they cannot show a real Pandit by mistake. The phase that shows Pandits to customers has to remove this constraint on purpose.

### Indexes for reading

`pandits (VerificationStatus, CreatedAtUtc)` and `service_providers (Status, CreatedAtUtc)`, for the work lists of the next phase. MySQL needs the indexes on the foreign keys.

### Deleting

All foreign keys are `RESTRICT`. Nothing cascades, so neither a user nor a Pandit with history can be deleted.

## 4. Protection of the history

1. The database context refuses to change or delete rows of both history tables.
2. `scripts/db/runtime-user-grants.sql` gives the runtime user only SELECT and INSERT on them.
3. The foreign keys stop the deletion of what they refer to.

## 5. Simultaneous changes

Each command runs in one `READ COMMITTED` transaction and locks in the order organisation, provider, memberships, accounts, Pandit. This is the order of the food partners, and a guard refuses any other. A lock that is not available within 5 seconds ends with 409 `pandit_busy`, and nothing is saved. The account to be linked is locked exclusively, so that two Pandits never get the same account.

## 6. No identity documents

There is no column for the number, a copy or a file of an identity document. Texts and notes that look like an Aadhaar number, PAN, phone number or e-mail address are refused. This check recognises patterns and is no guarantee.

## 7. Applying the migration later

Applying it needs a separate approval. Steps:

1. Back up the database, then apply with `dharma-migrate`. The two history tables start empty, and `pandits` gets six columns and two foreign keys.
2. Install the new version of `scripts/db/runtime-user-grants.sql` and call its procedure again. Otherwise the runtime user has no rights on the new tables.
3. Deploy both APIs only after steps 1 and 2: the program reads the new columns of `pandits`, also in the customer API.

`Down` works while no provider exists. After that it refuses (`Refused_pandit_provider_data_exists`), because the history could not be entered again.

## 8. Existing data

Rows already in `pandits` are invented test data (Phase 0). They keep NULL for provider and verification, are not converted, and are not counted as real Pandits.
