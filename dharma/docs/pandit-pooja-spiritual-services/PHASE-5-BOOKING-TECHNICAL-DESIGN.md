# Booking of Poojas (Phase 5): technical design

**Date:** 2027-01-01. **Status: implemented, awaits review** ([report](PHASE-5-IMPLEMENTATION-REPORT.md)). Where the code differs from the first version of this design, the text below describes the code. B numbers refer to the [decision register](PHASE-5-DECISION-REGISTER.md).

## 1. In short

- A new module part `Booking` with tables of its own. It shares nothing with food, shop, carts or `booking_slots`.
- **One table answers "when is this Pandit occupied?"**: the assignments of bookings. The calculation of free times and every change of a schedule read exactly this table.
- Two independent protections against double booking: a row lock per Pandit, and a primary key in MySQL. Redis plays no part.
- Backend only. Pages follow in Phase 6, the app in Phase 7.

## 2. States

```text
requested ──last acceptance──► confirmed ──► completed
   ├──► declined (nobody left)      ├──► not_held
   ├──► expired (12 hours)          └──► cancelled
   └──► cancelled
```

| From → to | Who | Condition | Time of the Pandits |
|---|---|---|---|
| – → `requested` | Customer | Time still free, all needed Pandits secured | Held |
| `requested` → `confirmed` | Last Pandit who accepts | Before the deadline | Stays |
| `requested` → `declined` | System | A Pandit declined and no other is free (B2) | Released |
| `requested` → `expired` | System | Deadline passed | Released |
| `requested`, `confirmed` → `cancelled` | Customer (B5), administrator | Before the start; reason | Released |
| `confirmed` → `completed`, `not_held` | Lead, administrator (B8) | After the planned end | Ends by itself |

- Every other step is refused with 409. Final states never change.
- Every step raises the version, writes one history row and one outbox event, in the same transaction.
- **Moving (B6)** is a separate record with its own deadline. The booking stays `confirmed` throughout.
- **An assignment** is `asked`, `accepted`, `declined`, `replaced` or `released`. Only `asked` and `accepted` occupy time.
- The deadline is checked at every access. A late worker never allows a late acceptance.

| State | Customer reads | Pandit reads |
|---|---|---|
| `requested` | "Waiting for confirmation until …" | "Please answer until …" |
| `confirmed` | "Confirmed" | "Your ceremony", with contact data (B7) |
| `declined`, `expired` | "No Pandit was available" | Not in any list |
| `cancelled` | "Cancelled", by whom | "Cancelled", without the customer's reason |

The sentences are examples for the pages of Phases 6 and 7; the API returns the words of the states. Whoever declined or was replaced reads `closed` and learns nothing about the further course. A request whose deadline has passed reads as `expired` at once, also before the worker has ended it.

## 3. Tables

| Table | Content | Protection |
|---|---|---|
| `pooja_bookings` | Customer, Pooja, revision, name, duration, number of Pandits, price, start and end in UTC, time zone, PIN code, state, deadline, version, key | Unique: customer and key. Checks for states and times |
| `pooja_booking_charges`, `pooja_booking_samagri` | Copies of what was agreed | Never changed |
| `pooja_booking_contacts` | Name, phone, address, instructions, and the hash that recognises a repeated request | Own table: read only where allowed, can be deleted later. The hash is made from personal data, so it goes with them |
| `pooja_booking_assignments` | Booking, Pandit, lead or not, state, start, end, **own travel pause** | One active row per booking and Pandit |
| `pooja_booking_quarters` | Pandit, quarter of an hour, **booking** | **Primary key: Pandit and quarter**. Check: whole quarters only |
| `pooja_booking_moves` | Requested new time, deadline, result | One open per booking |
| `pooja_booking_move_answers` | Move, Pandit, answer, new time, pause | One per move and Pandit |
| `pooja_booking_events` | Who did what, when, from and to | Append-only, joins the existing guard and rights script |

All times UTC, all foreign keys `RESTRICT`, all ids UUID. One additive migration, `AddPoojaBookings`; the way back is refused as soon as a booking exists.

**What survives later changes:** price, duration, name, checklist and pause are copies. Unpublishing a Pooja or taking away a PIN code or Pooja does not touch a booking. Administrators get a filter for bookings whose Pandit no longer matches.

## 4. Reserving without double booking

One `READ COMMITTED` transaction:

1. Find suitable Pandits without a lock and choose (B11).
2. Lock in this order: **account, booking, Pooja (shared), then all Pandits in ascending order of the id**. The row of a Pandit is the one that every change of schedule, verification, provider and member locks as well.
3. Under these locks read again: limits of the customer (B9), readiness, Pooja, PIN code, working time, other assignments.
4. If one is no longer free, roll back and choose again, at most three times. Then 409 `time_not_available`.
5. Write booking, all assignments, all quarters, history and outbox. Commit everything or nothing.

- **Overlaps of any length** are found by comparing periods under the lock. The key on quarters refuses them even if the program had an error.
- **Pause:** between two ceremonies lies at least the larger of the stored pause of the existing one and the present pause of the Pandit. Quarters hold the ceremony only, without the pause. So the key guards against overlaps, and the lock guards the pause.
- A confirmation repeats step 3 for all its Pandits. The held time of the booking itself does not count against it.
- **A replacement** is chosen before the locks and locked together with the others. Nobody is ever locked afterwards, because that would break the order.
- **Moving to a time that overlaps the old one:** quarters belong to the booking. Only those that it does not hold yet are added. If the move fails, exactly these are released; if it succeeds, those of the old time only.

## 5. Connection to schedules

- The implementation of `IPanditReservedTimes` reads the active assignments **and the times of open moves** through the database context of its caller. Each time carries its own pause. Today the interface returns times without a pause, and the calculation applies one pause to all, so both must be extended. `NoPanditReservedTimes` is deleted. An existing architecture test fails otherwise.
- A request whose deadline has passed occupies its time until the worker releases it. This can only make a time look taken for a moment longer, never free too early.
- A day off, shorter hours, unavailable time or another time zone is refused if a held or confirmed ceremony would lie outside (B10).
- **Travel pause, PIN code and Pooja can be changed.** The booking keeps its own pause and stays valid.
- Booking must not know the Pandit module. The functions "find", "reserve", "release" are an interface in `Dharma.Shared`, implemented with the Pandit rules, and run in the transaction of the caller.

## 6. API

| Side | Endpoints | Rights |
|---|---|---|
| Customer, `/api/v1/pooja-bookings` | Create, list, read, cancel, ask for a move | `CustomerOnly`, own bookings |
| Pandit, `/api/v1/partner/pandits/{id}/bookings` | List, read, accept, decline, report absence, record the end, answer a move | `PanditPartner`, own assignments |
| Administrator, `/api/v1/admin/pooja-bookings` | Search, read, possible replacements, exchange, cancel, record the end, contact data | `AdminOnly`; contact data need `BOOKING_CONTACT` as well (B12) |

All paths, codes and fields: [report](PHASE-5-IMPLEMENTATION-REPORT.md), section 4.

- The client sends revision, charges, start, address and instructions. **The server calculates price, end and Pandits.**
- An unknown booking and one of somebody else both answer 404. All answers `no-store`.
- Customers see the number of Pandits that the Pooja needs, but no identity.
- No address, phone number or instruction in logs, audit, history or outbox.
- Behind a switch `PoojaBooking:Enabled`, off unless exactly `true`, like the free times. It stops new bookings and new moves only: existing bookings can still be read, answered and cancelled.
- At most 30 new bookings and moves per account and hour, also refused ones. Without it, asking and cancelling in a loop could block Pandits without end.

**Repetition:** `Idempotency-Key` for creating and asking for a move; same key and content return the first result, other content 409. All other steps need the version (`If-Match`); repeating a step that has already happened returns the present state.

**Events in the outbox:** one for each step, named like the step in the history: `pooja_booking.Requested`, `.PanditAccepted`, `.PanditDeclined`, `.PanditReplaced`, `.Confirmed`, `.Declined`, `.Expired`, `.Cancelled`, `.UnavailabilityReported`, `.MoveRequested`, `.MoveAnswered`, `.Moved`, `.MoveDeclined`, `.MoveExpired`, `.Completed`, `.NotHeld`. The key is booking and version, so no step can have two. They hold ids only. Nothing is sent, because no provider is chosen.

## 7. Tests

All simultaneous cases run on real MySQL with real booking rows.

| Required in the order | Test |
|---|---|
| A, B, O | Many customers, one Pandit; different lengths; random order of Pandits; no deadlock and no overlap |
| C, D, P | Two bookings compete for a shared Pandit; a failure at each write leaves nothing behind |
| E, F, N | Day off or loss of verification against creating and confirming, in both orders |
| G, H, I | Pooja, PIN code, pause changed after confirmation: booking unchanged |
| J, K | Same request 20 times at once; same step repeated |
| L, M | Expiry, cancelling and moving release exactly the right time |
| Q | Outbox and history fail: the step fails too |

Also: access of every kind of account, leaks in logs, speed with 90 days of real bookings, planted faults, all suites.

## 8. Steps

| Step | Content |
|---|---|
| 5A | States, tables, reserving, moving, expiry, connection to schedules; simultaneous tests |
| 5B | Endpoints for customers and Pandits |
| 5C | Endpoints for administrators, permission for contact data, complete regression |

Each step is a milestone of its own. 5B does not begin while a simultaneous test of 5A is missing or fails.

## 9. Checked against the code of 4A to 4D

| Assumption | Result |
|---|---|
| Quarters protect every permitted period | **Holds**, see below |
| One lock on the row of the Pandit is enough | **Holds** for schedule, verification, provider and membership: all of them lock this row last. Whoever answers is locked through membership and account as well |
| Customers cannot pass the limits at the same moment | Needs the exclusive lock on the account, added in section 4 |
| New time is held "in addition" | **Did not work** if it overlaps the old one: the same Pandit and quarter would be needed twice. Corrected in section 4 |
| Each booking has its own pause | **Did not fit** the present calculation. Corrected in section 5 |
| A published Pooja stays published while booking | Needs a shared lock on the Pooja, added in section 4 |

**Why quarters are sufficient.** Ceremonies start every 30 minutes counted from midnight in India. Durations are multiples of 15 minutes up to 24 hours. India is 5:30 hours ahead of UTC, so start and end are always whole quarters in UTC as well. Every permitted period is therefore exactly a set of whole quarters. Two such periods overlap **if and only if** they have at least one quarter in common, and the key refuses the second one. A key on start and end would not do this: 10:00–12:00 and 10:30–11:30 differ in both. The database refuses anything that is not a whole quarter, so the assumption cannot be lost unnoticed. A ceremony has at most 96 quarters per Pandit.

This was first a proof on paper. In 5A the table was then tested on real MySQL, without the lock and with every kind of overlap, before anything else was built on it.
