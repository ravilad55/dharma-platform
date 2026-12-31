# Pandit management and verification (Phase 2): implementation report

**Date:** 2026-12-31. **Status:** implemented and tested, uncommitted, awaiting review. Nothing of Phase 3 was started.
Details: [API changes](PHASE-2-API-CHANGES.md), [test report](PHASE-2-TEST-REPORT.md), [decision register](PHASE-0-DECISION-REGISTER.md).

## 1. Summary

Administrators can now do the whole onboarding in the portal: find or create a Pandit, edit the profile, link or replace the account, record the four checks, verify, reject, revoke, reopen, activate and deactivate. A linked Pandit signs in to the same portal and sees the own profile, both states and what is still missing. Customers see no change.

Phase 1 was compared with its documents before the work began and matched them. No stop condition of the order occurred.

## 2. Pages for administrators

| Page | Content |
|---|---|
| `/pandits` | List, search, filters for status and verification, pages, "New Pandit". Filters are kept in the address |
| `/pandits/{id}` | What is missing; profile; verification; status; account; verification history |

- **Verification:** each check gets "Passed" or "Not passed"; nothing is chosen beforehand. "Verify" stays disabled until all four are passed, and the open ones are named. A rejection can record the checks too. "Other" needs a note.
- **Account:** link, replace, revoke, restore. Only what the server would allow is offered, with a text that explains why something is missing.
- **Replacing** shows the current account and the picker for the new one, warns that the old membership is revoked, says that the verification stays, and needs a confirmation that both accounts belong to the same person.
- Every decision and every change of access needs a confirmation. A change on outdated data is not sent again; the dialog offers to show the latest.
- Wherever a verification is shown, the page says that it is Dharma's own check and no government accreditation or legal certification.

## 3. Page for Pandits

`/partner/pandit`, in the existing portal with the existing sign-in. It shows the own profile, status, verification, open steps and one sentence about where the profile stands. It has nothing to change. Reasons, notes, checks, administrators and the legal name are neither shown nor sent by the server.

The portal asks the server at sign-in whether the account is linked, as it does for food partners. An account without a role, food business or Pandit is refused as before.

## 4. Rules

**Profile.** Legal name, display name, description, years of experience, city, state and languages; administrators only; no picture. Editing a verified Pandit keeps the verification, and the dialog warns about it.

**Verification.** Unchanged from Phase 1: four checks, reason codes as approved, and nobody decides whose account is or was linked to the Pandit.

**Replacing the account.** One transaction in the established lock order: organisation, provider, memberships, accounts, Pandit. The old membership is revoked and the new one becomes active, or nothing happens.

1. Provider, verification and history do not change, and an active Pandit stays active.
2. The old account loses access with its next request.
3. An account that was linked to this Pandit before gets its old membership back; the database allows one membership for each account and organisation.
4. The independence rule holds: the administrator whose verification is in force cannot become the account, and no administrator can move a verified Pandit to the own account.

**Creating.** Protected against repetition by an optional key, stored in the same transaction as the Pandit. Requests of one administrator with a key wait for each other in the database, so it also holds with several servers and after a restart.

## 5. Database

Migration `20261231064707_AddPanditCreationRequests` (the 30th) adds one table and changes no other.

| Table `pandit_creation_requests` | |
|---|---|
| `RequestKey` | Primary key; hash of administrator, operation and key |
| `RequestFingerprint` | Hash of the content |
| `PanditId` | Unique, reference to the Pandit |
| `CreatedByUserId`, `CreatedAtUtc` | Who and when |

- The migration of Phase 1 was not changed. No table or column was removed or renamed.
- Taking the migration back is refused as soon as a key is stored.
- The table is append-only: guard in the program, and only INSERT and SELECT for the runtime user.
- **Order for each environment:** migration, then `scripts/db/runtime-user-grants.sql`, then the program. The migration was applied only to databases of the isolated test server.

## 6. Security and audit

| Area | Result |
|---|---|
| Access | New endpoints are `AdminOnly`. Tests call every administrator endpoint as Pandit, shop owner, customer and without sign-in |
| Pandits | Read only the own profile. Another Pandit answers like an unknown one |
| Audit actions | `pandit.profile.update` (names of the changed fields, never their content), `pandit.member.replace` (both accounts, both memberships, verification), `pandit.create` also for a refused repetition |
| Personal data | No phone numbers, email addresses or numbers of identity documents in texts. No document storage |
| Keys | Stored as hashes |

## 7. Decisions for confirmation

The order left these details open. Each can be changed without a migration.

1. The administrator whose verification is in force cannot become the Pandit's account, and an administrator cannot move a verified Pandit to the own account. This follows from "do not bypass the independence rules".
2. A verified Pandit without an active account needs a revoked verification before another account is linked. Only replacing an active account keeps the verification.
3. Changing the legal name of a verified Pandit is allowed, with a warning and an audit record. The alternative is to demand a new verification.
4. The Pandit sees "rejected" or "revoked", but not the reason.
5. The key for creating is optional in the API.

## 8. Limitations

1. **Audit records are not shown.** The Admin API has no endpoint for reading them. The page shows the verification history, which has administrator, time, reason, note and checks. Changes of profile and account are only in the database.
2. Checks are saved with the decision. A half-finished checklist is lost when the dialog closes.
3. Names of administrators and accounts come from the first 100 accounts, as for food members. Others appear with their id.
4. The check for private numbers recognises patterns only.
5. No SMS provider exists for Production, so no Pandit can sign in there yet.
6. The six Pandit screens of the mobile app still show invented data. They were not touched, as ordered.
7. No archive for Pandits: the order did not ask for one. "Inactive" is the only end state.

## 9. Before Phase 3

| Needed | Why |
|---|---|
| Acceptance of Phase 2 and section 7 | Base of the catalogue |
| **D20:** who writes and approves pooja entries and profile texts | Catalogue |
| **D6, D10, D11:** price, several Pandits, samagri | Fields of the catalogue |
| **A4:** answer of a lawyer about recording an identity check | Before real Pandits are entered |

Later phases may show or book a Pandit only if `missing` is empty. Phase 3 has not been started.

## 10. Files

| Area | New | Changed |
|---|---|---|
| Application | `PanditCreationRequest`, `PanditSearch` | `PanditAdministrationService`, `PanditProviderContracts`, `PanditProviderStore`, project file (access for the unit tests) |
| Infrastructure | Migration `AddPanditCreationRequests` | `EfPanditStore`, `PanditProviderModel`, `DharmaDbContext`, snapshot |
| Admin API | – | `AdminPanditsController`, `PanditModels` |
| Scripts | – | `runtime-user-grants.sql` |
| Portal | `src/features/pandits` | Routes, navigation, header, sign-in, guards, error texts, two texts of the dashboard, list of planned modules |
| Tests | See the [test report](PHASE-2-TEST-REPORT.md) | |

The pages reuse dialogs, sections and the account picker of the food and shop pages. No package was added.
