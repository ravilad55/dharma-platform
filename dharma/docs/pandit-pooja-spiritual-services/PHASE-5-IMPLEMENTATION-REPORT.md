# Booking of Poojas (Phase 5): implementation and test report

**Date:** 2027-01-02. **Status: 5A, 5B and 5C are implemented and tested. Awaits review by the product owner.** Backend only, nothing committed. Base: local commit `9daa278` (Phase 4D).
Decisions: [register](PHASE-5-DECISION-REGISTER.md) (B numbers). How it works inside: [technical design](PHASE-5-BOOKING-TECHNICAL-DESIGN.md).

## 1. In short

- Customers request a ceremony, the system chooses the Pandits and holds their time, and the last acceptance confirms.
- **No Pandit can be booked twice.** A lock per Pandit and, independently, a key in MySQL prevent it.
- **No change of a schedule can touch a booking.** It is refused, also if it happens at the same moment as a confirmation.
- Customers never learn who the Pandits are. Pandits get contact data only from the confirmation until 24 hours after the planned end. Administrators need an extra permission for them, and every access is recorded.
- **Off by default.** Nothing is sent, nothing is paid, and there are no pages yet.

| Step | Content | Status |
|---|---|---|
| 5A | States, tables, holding time, moving, expiry, connection to schedules | Implemented |
| 5B | Endpoints for customers and Pandits | Implemented |
| 5C | Endpoints for administrators, permission for contact data | Implemented |

## 2. Phase 4D before the start

The complete Admin API run was green: **1,430 passed, 0 failed, 1 skipped, 20 min 13 s**. 4D was then committed on its own as `9daa278`, not pushed ([report](PHASE-4D-IMPLEMENTATION-REPORT.md)). Its limits and switch are unchanged.

## 3. What was decided, and where it is checked

All 13 recommendations of the register are implemented as approved.

| Decision | In the program |
|---|---|
| B1 12 hours to answer | One deadline per request. It is compared at every access, so a late worker never allows a late answer |
| B2 Declining | Another suitable Pandit is asked, nobody twice. Without one the request ends, and all time is free again |
| B3 Exchange | Only before the start, with reason and the time of the agreement by phone. Stored with the administrator who confirmed it |
| B4 Pandit cannot come | The booking stays confirmed. Administrators find it with `attention=pandit_unavailable` |
| B5 Cancelling | Until the exact moment of the start, with a reason |
| B6 Moving | Twice, same Pandits. The new time is held in addition; the old one stays valid until all accept |
| B7 Contact data | In a table of their own. Customers read only the number of Pandits |
| B8 End | Lead or administrator, after the planned end. Nothing is completed by itself |
| B9 Limits | 3 waiting, 10 future. Holds for simultaneous requests too |
| B10 Day off | Refused over held time, also for requests that are still waiting |
| B11 Choice | Fewest ceremonies in 30 days, then whoever was asked longest ago, then the smaller id |
| B12 Permission | New role `BOOKING_CONTACT`, in addition to `ADMIN`. **Nobody has it.** An administrator grants it to another one on the existing page for access rights |
| B13 Samagri | The booking copies the checklist. No connection to cart or shop |

## 4. Endpoints

All answers are `no-store`. Steps need the version from the last answer (`If-Match`). Repeating a step that has already happened returns the present state and writes nothing.

**Customer,** `/api/v1/pooja-bookings` in `Dharma.Api`:

| Method and path | Purpose | Also needs |
|---|---|---|
| `POST /` | Request | `Idempotency-Key` |
| `GET /`, `GET /{id}` | List, one booking | |
| `POST /{id}/cancel` | Cancel | `If-Match`, `reason` |
| `POST /{id}/moves` | Ask for another time | `If-Match`, `Idempotency-Key` |

```json
{ "poojaId": "…", "revisionId": "…", "chargeIds": ["…"], "startsAt": "2027-03-01T09:00:00+05:30", "postalCode": "411001", "city": "Pune",
  "contact": { "name": "…", "phone": "+91…", "addressLine1": "…", "addressLine2": null, "state": "Maharashtra", "instructions": null } }
```

The server works out price, end and Pandits. `startsAt` must have an offset.

**Pandit,** `/api/v1/partner/pandits/{panditId}/bookings` in `Dharma.Admin.Api`:

| Method and path | Purpose |
|---|---|
| `GET /?filter=open`, `waiting`, `past` | Lists |
| `GET /{id}` | One booking |
| `POST /{id}/accept`, `/decline` | Answer a request; a reason for declining is optional |
| `POST /{id}/report-unavailable` | Cannot come; `reason` |
| `POST /{id}/move/accept`, `/move/decline` | Answer a new time |
| `POST /{id}/outcome` | Lead only: `outcome` is `completed` or `not_held`, the latter with `absent`: `customer`, `pandit`, `both`, `none` |

**Administrator,** `/api/v1/admin/pooja-bookings` in `Dharma.Admin.Api`:

| Method and path | Purpose |
|---|---|
| `GET /` | Search by `status`, `attention`, `from`, `until`, `panditId`, `customerUserId`, `poojaId`, `postalCode` |
| `GET /{id}` | Everything except contact data, with all Pandits and the history |
| `GET /{id}/replacements` | Who could take over now |
| `POST /{id}/exchange` | `panditId`, `replacementId`, `reason`, `agreedByPhone: true`, `agreedAt` |
| `POST /{id}/cancel`, `/outcome` | As above |
| `GET /{id}/contact` | Contact data; needs `BOOKING_CONTACT` |

`attention`: `pandit_unavailable`, `pandit_no_longer_matches` (PIN code or Pooja was taken away; the booking stays valid), `end_not_recorded`.

| Code | Status | When |
|---|---|---|
| `booking_request_invalid`, `reason_invalid`, `idempotency_key_invalid` | 400 | Wrong input; `errors` names the field |
| `booking_contact_forbidden` | 403 | Administrator without the permission |
| `booking_not_found` | 404 | Unknown **or somebody else's** |
| `booking_not_offered`, `pooja_not_found` | 404 | Switch off; Pooja not published |
| `time_not_available`, `pooja_changed`, `booking_limit`, `idempotency_key_reused` | 409 | Request or move not possible |
| `booking_step_not_possible`, `booking_deadline_passed`, `booking_has_started`, `booking_not_over`, `booking_only_lead` | 409 | The state does not allow the step |
| `booking_move_limit`, `booking_move_open`, `replacement_not_available`, `booking_busy` | 409 | |
| `version_mismatch`, `if_match_required` | 412, 428 | Outdated or missing version |
| `too_many_requests` | 429 | More than 30 new bookings and moves of an account in an hour |
| `temporarily_unavailable`, `booking_outcome_unknown` | 503 | Redis is missing; MySQL did not confirm a commit |

## 5. Switches and limits

| Setting | Default | Effect |
|---|---|---|
| `PoojaBooking:Enabled` | off, in every environment | Only the exact word `true` turns it on. It is set in no file. The catalogue must be on as well |
| `PoojaBooking:WorkerEnabled` | on, except in Development and Test | Ends requests and moves that nobody answered |
| `PoojaBooking:IntervalSeconds`, `MaxPerRun` | 30, 200 | Of the worker. Its health is part of `/health/ready` |
| `PublicPoojas:BookingRequestsPerHour` | 30 | New bookings and moves per account, also refused ones |

**Turning the switch off stops new bookings and moves only.** Existing ones can still be read, answered and cancelled. Otherwise nobody could leave a confirmed booking.

## 6. Database

- One additive migration, `20270101154843_AddPoojaBookings`: nine new tables, no change to an existing one. The way back is refused as soon as a booking exists.
- Old migrations are unchanged. **Development and Production were not touched.**
- The script for the rights of the program was extended: three of the new tables can only be added to, like the other histories. It was run on test databases only.
- The new role needs no migration. Its row is written when it is first granted, like the other roles.

## 7. Contact data

| Who | Reads name, phone number, address, instructions |
|---|---|
| Customer | Their own |
| Pandit who takes part | From the confirmation until 24 hours after the planned end. Never after declining, an exchange or a cancellation |
| Administrator | Only with `BOOKING_CONTACT` |

- Each access of an administrator writes an audit record in the same transaction. **If the record cannot be written, there is no answer with data.** Refused attempts of administrators are recorded as well.
- Contact data, reasons and instructions are in no log, audit record, history or event. This was tested with the finest log level on both hosts.
- **They are kept without a time limit,** because the legal question A5 is open. They have a table of their own, so that they can be deleted without the booking.

## 8. Tests

All runs of 2027-01-01 and 2027-01-02, on the isolated Test servers only, after a full rebuild with 0 warnings.

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 1,545 | 0 | 0 |
| Architecture | 117 | 0 | 0 |
| Integration | 301 | 0 | 0 |
| Migration safety | 76 | 0 | 0 |
| Admin API, complete, alone, 22 min 21 s | 1,483 | 0 | 1 |
| Portal | 1,138 | 0 | 0 |
| Mobile app | 751 | 0 | 0 |

The skipped test needs a copy of the Development data and is not part of this phase.

**All 25 mandatory tests exist and pass on real MySQL.** 1 to 24 (simultaneous requests, races with schedules, failures in the middle of a step) are in `PoojaBookingConcurrency`, `Steps`, `Failure` and `RulesMySqlTests`; 25 (contact data) is in `PoojaBookingApiMySqlTests`.

**Planted faults:** the program was broken on purpose in 24 places, in a copy. At first two were not noticed: the missing lock on a booking, and answers that may be stored. Each got a test of its own. Now all 24 are caught.

**Speed** with 40,500 bookings: free times of one day 47 ms, 31 days 54 ms, 90 days 139 ms; a request for two Pandits 92 ms.

**The first complete run was not green.** Migration safety had 6 failures and the Admin API suite 2. No product code was changed for them, and both suites were then repeated completely (the numbers above):

| Failure | Cause |
|---|---|
| 6 in `ApiStartupMySqlTests` | They contain the number of migrations, which is now one higher. Updated, as in earlier phases |
| `PoojaBookingFailure…LeavesNothingBehind` | A failed step of an administrator leaves one audit record of the failure, on purpose. The older test did not expect it. It now requires exactly this one record and unchanged booking tables |
| `InventoryTransaction…TheSettings_DoNotLeak…` (stock, not part of this phase) | It expected the same database connection again and got another one. **Cause unknown.** It passed alone 8 times and in the repeated run. Not changed |

Not tested: no browser or app run, because there are no pages. The endpoints were tested over HTTP in the test hosts, not on a deployed server.

## 9. Known limitations

1. **Customers do not know who stands at the door** (B7). This must be decided again before real customers book.
2. **Nobody is told anything.** Pandits must look for requests themselves, or somebody calls them (D24). Events are written, but not handed over.
3. Administrators read the reasons that customers and Pandits typed. Somebody could write a phone number there. The reasons are in no list.
4. The price is not shown to Pandits. No decision says so, and it matters because the customer pays them directly.
5. The name of a Pandit is read from the profile of today and not copied into the booking.
6. The list `pandit_no_longer_matches` reads all confirmed future bookings each time. With the largest test amount this is no problem; much larger ones need another way.
7. If Redis fails, no new booking is possible. Everything else works.
8. An account can belong to a customer and to a Pandit at once, and could then be asked for its own booking. There is no decision about it.
9. **The known concern about shared phone numbers is still open:** two older test classes (`CheckoutApiTests`, `PanditDiscoveryApiTests`) use the same phone numbers, so a sign-in in the tests can fail by chance. It is older than this phase and was not changed.

## 10. Gates before the pilot

None is resolved: identity check (A4), how long contact data are kept (A5), who contacts Pandits (D24), identity and safety towards customers (B7). **No real Pandits or customers before that.** Production also needs its own approval for switch, migration and rights.

## 11. Not implemented

Pages in the portal (Phase 6), app screens (Phase 7), payment, messages, ratings, public profiles, choice of a Pandit by the customer, samagri in the cart.

## 12. Git

Nothing of Phase 5 is committed or staged. Both stashes are unchanged. Nothing was pushed.
