# Pandit availability (Phase 4): preflight report

**Date:** 2026-12-31. **Result:** Phase 4 can start as soon as the [decisions](PHASE-4-DECISION-REGISTER.md) and the [technical design](PHASE-4-TECHNICAL-DESIGN.md) are approved. No program code was changed.

## 1. State of Git

| | |
|---|---|
| Branch | `feature/admin-panel-project` |
| HEAD | `00a749a07b78cd15a65ccd1d1108db9844b0a032`, as reported |
| Working tree at the start | 148 changed or new files, all from Phases 0 to 3: 43 changed, 105 new. Nothing staged |
| Stash 0 | `ee619f5f`, "On developer: include file". Untouched |
| Stash 1 | `372a026e`, "On feature/slice-1-authentication: hardcoded otp". Untouched |

**Risk:** three accepted phases exist only as uncommitted files on one computer. I recommend a commit before Phase 4 begins; it needs your order.

## 2. Browser check of Phase 3, repeated

**All 19 checks passed** on the final version, including the last change of the customer preview.

- Real Admin API on a disposable database of the isolated test server, real portal build, real browser.
- The portal files were identical to the build made after the last change.
- The copy of the backend had been used for planted faults. Four files still contained them. They were replaced, the copy was compared with the repository (no difference) and rebuilt completely before the check.
- The changed preview was also looked at on desktop and at phone width: heading sizes and the caption "What customers read" are correct.

## 3. What was read

All reports of Phases 0 to 3, the plan for Phases 4 to 8, and the code of: Pandit, provider, membership, verification, Pooja catalogue, roles, bootstrap of administrators, old slots and availability, opening hours and delivery areas of Food, locks and transactions, architecture tests, portal pages of Pandits and food outlets.

## 4. What can be reused

| Existing | Use in Phase 4 |
|---|---|
| Provider, Pandit, membership, `PanditReadiness` | Who a schedule belongs to and who is considered. No new identity |
| `EfPanditTransactions`, `PartnerLockOrder` | Every change; one more lock level |
| Audit in the same transaction | All changes, also by Pandits |
| Released revisions of Poojas | Duration and number of Pandits |
| Policies `AdminOnly`, `PanditPartner` | All endpoints. No new policy |
| Switch and answers of the customer catalogue | Pattern for the new switch |
| Food: hours, areas, their dialogs and rules for clocks | **Pattern only.** Module rules forbid a reference, and Food is not to be changed |
| Portal: sections, dialogs, chips, notices | New section "Availability" |

**Not reused:** `booking_slots`, `pandit_services`, `GET /pandits/{id}/availability`. A slot belongs to a Pandit and one service, the index is not unique, and nothing prevents overlaps. Only the development seeder writes slots.

**Missing today:** any link between a Pandit and a Pooja, working hours, area, reservations, approval of profiles. The module `Booking` consists of empty projects.

## 5. Content approver

You are the designated approver. The right exists as the role `CONTENT_APPROVER`, in addition to `ADMIN`. Nothing was granted.

**How it is given:** portal, "Roles & permissions". An administrator searches the account by name or by the complete phone number with +91, and chooses "Grant Content approver". The change is audited and acts on the next request.

**Conditions of the existing rules:**

1. The account must be active and already have `ADMIN`.
2. **Nobody can grant a role to themselves.** So a *second* administrator has to do it.
3. The command `bootstrap-admin` creates only the very first administrator and refuses afterwards.

**What is needed from you, not in a document or chat:**

| Question | Why |
|---|---|
| In which environment? | Accounts are separate in each. Development and Production are not to be touched without an order. Phase 3 is not installed there yet: its migration comes first |
| Do you already have an administrator account there? | The role needs it |
| Is there a second active administrator? | If not, somebody you trust signs in once, you grant `ADMIN` to that account, and this person grants you the role |
| How is your account recognised? | Name and last four digits of the phone number, compared by the person who grants it. **Please do not send me the full number** |

I can not and will not choose an account myself. For tests, invented accounts are used.

## 6. Dependencies and conflicts found

| # | Finding | Handling |
|---|---|---|
| 1 | **N4** (further Pandits) was planned before Phase 5, but free times depend on it | Decision needed now |
| 2 | **D4** was planned before Phase 5, but earliest and latest booking are part of your order | Two of its three parts needed now |
| 3 | The plan recommended for N4 that an administrator looks for the others *after* the request. Then an offered time could fail | Recommendation changed: hold all Pandits with the request |
| 4 | One option of N4 (the lead brings outsiders) does not fit the approved D10 | Shown as such |
| 5 | The plan reserved the travel pause before and after. That doubles the pause between two ceremonies | Design reserves it only after |
| 6 | D20 forbids unapproved profile texts, and profiles have no approval yet | New question N9 |
| 7 | D17 a) would also open the catalogue endpoints of Phase 3, which ask for a sign-in | Part of D17 |
| 8 | The roadmap put reserved time in Phase 5. Your order asks for the protection now | Built in Phase 4 as an internal function without endpoint |
| 9 | No word in the documents about length of the travel pause, changes by Pandits and general holidays | New questions N8, N7, N10 |

The exact text of D5, D16, D17 and N1 to N6 is quoted in the [decision register](PHASE-4-DECISION-REGISTER.md).

**Outside the code:** A4 (legal advice on identity checks) before any real Pandit; an OTP provider before anybody signs in in Production; named people for calls to Pandits (D24).

## 7. Trial of the protection against double booking

A throwaway program outside the repository, with a database of its own on the isolated test server. Result: **no overlapping reservation in about 2,000 simultaneous attempts.** With ordered locks there was no deadlock, without them many. Numbers: [technical design](PHASE-4-TECHNICAL-DESIGN.md), section 6. This checks the idea, not finished code.

## 8. What was not done

- No program code, no migration, no change of an existing test.
- The complete suites were not run again: no code has changed since their last run (backend 3,227 passed and 1 skipped, portal 1,071, app 751; see the [test report](PHASE-3-TEST-REPORT.md)).
- No contact with Development or Production, no cloud, no provider, no real person's data.
