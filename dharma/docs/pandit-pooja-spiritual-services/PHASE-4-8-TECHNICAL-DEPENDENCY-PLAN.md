# Phases 4 to 8: technical dependencies and requirements

**Date:** 2027-01-01. **Status:** plan. Step 4A (schedules, backend) is implemented and accepted, see the [report](PHASE-4A-IMPLEMENTATION-REPORT.md). Step 4B (area, Poojas and free times, backend) is functionally accepted, see the [report](PHASE-4B-IMPLEMENTATION-REPORT.md). Step 4C (portal) is accepted and committed (`3aba762`, local), see the [report](PHASE-4C-IMPLEMENTATION-REPORT.md). Step 4D (endpoints for customers) is accepted and committed (local), see the [report](PHASE-4D-IMPLEMENTATION-REPORT.md). Phase 5 has a [decision register](PHASE-5-DECISION-REGISTER.md) and a [design](PHASE-5-BOOKING-TECHNICAL-DESIGN.md), which replace section 4 where they differ. The decisions are approved. The backend of Phase 5 is implemented and awaits review, see the [report](PHASE-5-IMPLEMENTATION-REPORT.md). Phases 6 to 8 have not started.
Based on the code after Phase 3. Earlier plan: [roadmap](PHASE-0-IMPLEMENTATION-ROADMAP.md). Decisions: [register](PHASE-0-DECISION-REGISTER.md).

## 1. The most important points

1. **The existing time slots must not be used for bookings.** They allow the same Pandit to be sold twice (section 2).
2. **A Pooja can need several Pandits.** One acceptance is then not enough. This affects the tables of Phase 5 from the start (section 4).
3. **Three rules differ from the approved V1 design** and need your approval: free times are calculated (D5), the Pandit accepts (D3), and customers pay directly (D7).
4. **Phase 3 set one price per Pooja for all Pandits.** Whether a Pandit may have a different price is open (question N1).

| Phase | Needs before it starts | Size |
|---|---|---|
| 4 Availability | D5, D16, D17, N1, N2, N3 | M |
| 5 Booking engine | Phase 4; D3, D4, D7, D8, D9, D12, D19, D21; N4, N5, N6 | L |
| 6 Bookings in the portal | Phase 5; D15 | M |
| 7 Mobile app | Phases 4 and 5; D17, D18 | L |
| 8 End-to-end check | Phases 1 to 7; D23, D24 | M |

## 2. Review of the existing time slots

Reviewed: table `booking_slots`, `BookingSlot`, `EfAvailabilityQueryService`, `GET /api/v1/pandits/{id}/availability`, development seeder.

| Finding | Effect |
|---|---|
| A slot belongs to a Pandit **and** one service. Each service has its own slots at the same hours | Booking 9:00 for service A leaves 9:00 for service B available: **the same Pandit can be sold twice** |
| The index on Pandit, service and start is not unique, and nothing prevents overlaps | Even two equal slots are possible |
| `Status` is a number without a constraint, and there is no version or holder | A hold could not be assigned to a customer or released safely |
| Nothing writes slots except the development seeder | No Pandit ever stated these times. They are test data |
| Slots refer to `pandit_services`, not to the new Poojas | They cannot know duration or number of Pandits of a published Pooja |
| Only one Pandit per slot | Poojas with several Pandits cannot be expressed |

**Recommendation:** leave table and endpoint untouched until the new app screens exist, then propose their removal separately (D22). Build the new availability beside them and never read the old one from it.

## 3. Phase 4: availability

### 3.1 Data

| Table (proposal) | Content |
|---|---|
| `pandit_weekly_hours` | Weekday, start and end in local time; several periods per day, so that a break is a gap |
| `pandit_calendar_exceptions` | Date, kind (day off, holiday, special availability), optional times |
| `pandit_service_areas` | PIN codes, as for food outlets |
| `pandit_services_offered` | Which Poojas a Pandit can perform. **Missing today:** nothing connects a Pandit with a Pooja |
| `pandit_booking_settings` | Travel buffer, minimum notice, booking window; only if they differ from the general values |
| `pandit_reserved_quarters` | Pandit, quarter of an hour (UTC), booking. **Primary key: Pandit and quarter** |

### 3.2 Calculation

Free times = weekly hours, plus special availability, minus days off, holidays and reserved quarters including travel buffer. They are calculated when asked and never stored.

| Topic | Rule (proposal) |
|---|---|
| Time zone | India only, `Asia/Kolkata`; working hours in local time, reservations in UTC |
| Grid | 15 minutes. The duration of a Pooja is a multiple of 15 for this reason |
| Midnight | A Pooja may end on the next day; working hours are cut into periods per day as for food outlets |
| Travel buffer | Reserved with the booking, before and after. Fixed minutes for the pilot; a distance needs a map service |
| Notice and window | Proposal of D4: 24 hours and 90 days, as settings |
| Several Pandits | A time is offered only if enough suitable Pandits are free for the whole duration. How they are chosen depends on N4 |
| Who is offered | Only Pandits whose `missing` list is empty: verified, active, with an account |

### 3.3 No double booking

The primary key of `pandit_reserved_quarters` prevents it in the database, whatever the program does. A booking inserts all its quarters in the transaction in which it is created. If one is taken, all are refused. This was the reason to move from Redis locks to MySQL (D5): one system, one transaction, no expired lock.

Two effects to plan for:

- Rows are locked in the order Pandit, then time, so that two bookings cannot block each other.
- A Pooja of 24 hours with 3 Pandits writes about 300 rows. Measure with 90 days and many Pandits.

### 3.4 Also in Phase 4

Which profile content customers see, and its approval (D20). The profile of Phase 2 has no draft or approval, because customers do not see it yet. **It must get the same approval before a Pandit is shown.** The revisions of Phase 3 can serve as the model, with the same right `CONTENT_APPROVER`.

**Not for the pilot:** recurring exceptions, route planning, calendars of other providers.

## 4. Phase 5: booking engine

**This section is the plan of 2026-12-31.** It was built differently in some points: the tables are called `pooja_booking…`, the system names all Pandits (N4), the name of a Pandit is not copied, and a booking that is being moved stays `confirmed`. What counts is the [design](PHASE-5-BOOKING-TECHNICAL-DESIGN.md).

**What Phases 6 and 7 find:** endpoints for customers, Pandits and administrators ([report](PHASE-5-IMPLEMENTATION-REPORT.md), section 4). Still missing for them: messages to Pandits and customers (D24), and a decision whether Pandits see the price.

### 4.1 States (proposal)

```text
requested ──accepted by all──► confirmed ──► completed
    │                             ├──► not_held (customer or Pandit absent)
    ├──► declined                 ├──► cancelled (customer, Pandit, administrator)
    ├──► expired (12 hours)       └──► reschedule requested ──► confirmed (new time) or unchanged
    └──► cancelled
```

- From the request on, the time is held by the reserved quarters. Declining, expiring and cancelling delete them in the same transaction.
- **12 hours to answer.** To be decided: what happens if the start is less than 12 hours after the request. With a minimum notice of 24 hours it cannot occur.
- Expiry: a background worker, and in addition a check at each access, so that a late worker never allows a late acceptance. The app must not depend on the worker's punctuality. The worker of Food can serve as the model.

### 4.2 Several Pandits

`requiredPandits` comes from the revision. The tables need a separate row per Pandit, also for one:

| Table (proposal) | Content |
|---|---|
| `pandit_bookings` | Customer, revision, start, end, state, version, answer until |
| `pandit_booking_assignments` | Booking, Pandit, role (lead or accompanying), state (asked, accepted, declined, replaced) |
| `pandit_booking_snapshots` or columns | Copies, see 4.3 |
| `pandit_booking_events` | History, append-only |

A booking is confirmed only when the number of accepted assignments equals the required number. **A single Pandit can never confirm for the others.** This is a check in the database transaction, not only on the screen.

Open is who finds the other Pandits (N4). If the lead Pandit brings people who are not in Dharma, there is no verification and no reservation for them. That must then be a conscious decision.

### 4.3 What is copied into a booking

| Copy | Source | Reason |
|---|---|---|
| Id of the revision, name, duration, number of Pandits | Released revision | The revision never changes, but the booking must be readable alone |
| Base price, chosen charges with name and amount, total in paise, currency | Released revision | The price is agreed |
| Checklist with supplier and quantities | Released revision | Who brings what is agreed |
| Address, contact data | Customer | Later changes must not reach an old booking |
| Name of each Pandit | Profile | History |

The client sends only the id of the revision and the ids of the chosen charges. The server calculates the total. If the revision is no longer the published one, the request is refused and the customer sees the new content first.

**Samagri supplied by Dharma:** Phase 3 stores only the link to a product. A booking does not order it and does not reserve stock. The customer orders in the shop as today; availability is checked there at that moment. A combined order needs a delivery date, which the shop does not have (N5).

### 4.4 Safety

| Topic | Requirement |
|---|---|
| Repetition | `Idempotency-Key` for each request; same key and content return the same booking. Model: food orders |
| Simultaneous changes | Version for each step; row lock on the booking first, then assignments in order of the Pandit id, then quarters |
| Races to test | 20 customers for one time; accept against expiry; accept against cancel; last two of three Pandits at once |
| Money | Paise only. V1: **the customer pays the Pandit directly after the ceremony.** No provider, no status "paid", no refund. The app says so before the request |
| Personal data | Phone numbers and address only for the people involved and only in the period of D19. Not in logs, audit or history |
| Coupling | No food or retail order is used. Shared: accounts, addresses, audit, transaction runner |

**Binding acceptance requirement from Phase 4A:** a schedule change must not invalidate, move or silently cancel an actual confirmed booking, also when it happens at the same moment as a confirmation. Tests for simultaneous requests on MySQL must prove it with real bookings. So far it was only validated with simulated ceremonies. Details: [report on 4A](PHASE-4A-IMPLEMENTATION-REPORT.md), section 9.

**Added by Phase 4B:** the same connection (`IPanditReservedTimes`) also feeds the calculation of free times. It must read with the database context of its caller, otherwise it does not see the same moment. A booking whose PIN code or Pooja was taken away from the Pandit stays, and administrators must be able to see it (decided on 2026-12-31). A free time that was shown is no promise: the confirmation must check it again under the lock of each Pandit.

**Rescheduling** reserves the new time before the old one is released, in one transaction. **Completion** is recorded after the end by the Pandit or an administrator (D21).

## 5. Phase 6: bookings in the portal

| Function | Pandit (`/partner/pandit`) | Administrator |
|---|---|---|
| Requests with remaining time, accept, decline with reason | own | on behalf of a Pandit, marked as such in the history |
| Calendar, hours, days off | own | all |
| Details, checklist, customer data | own, in the period of D19 | all, access recorded |
| Complete, not held, cancel | own | all |
| Reassign, intervene, complaints | – | yes; a replacement needs the customer's consent (D9) |

- **Manual contact:** no message channel exists. A work list shows requests that nobody has seen, with a field "called at". The 12 hours run regardless, so somebody has to be available, also on weekends (D24).
- The rights exist: `AdminOnly` and `PanditPartner`. To be decided: whether every administrator may see customer data of bookings (N6).
- The page "Bookings" in the portal is a placeholder today and becomes this page.

## 6. Phase 7: mobile app

| Screen today | Use |
|---|---|
| `pandits/index` | List with invented ratings. Becomes the list of Pandits for a chosen Pooja, without ratings (D16) |
| `pandits/[panditId]` | Profile |
| `pandits/select-date`, `pandits/available-times` | Date and time, on the new availability |
| `pandits/service-selected`, `pandits/time-selected` | Review and request |

- **New:** catalogue and details of a Pooja (the endpoints of Phase 3 exist), address (existing screens), status of a request, bookings and history.
- **The order changes:** today a Pandit is chosen first and then the service. With the catalogue, the Pooja comes first, because it decides duration, number of Pandits and price.
- **Five tabs stay.** Entry as decided in D18.
- Hidden by a switch as Food is, also in the build. With the switch off, Home and Orders look exactly as today.
- Sign-in: the catalogue needs a customer sign-in today. If people may look without it (D17), the endpoints need request limits.
- The shop link opens the existing product screen by its id.

## 7. Phase 8: end-to-end check

| Area | Content |
|---|---|
| Complete way | Onboarding, catalogue, approval, availability, request, acceptance, completion, with the real servers |
| All other endings | Declined, expired, cancelled by each side, rescheduled, absent, replaced |
| Several Pandits | All accept; one declines; one expires; replacement |
| Load | Simultaneous requests for one Pandit; 90 days with many Pandits; query plans |
| Regression | Complete suites of Samagri and Food, five tabs, orders |
| Security | Access of each account to each endpoint; contact data by time; no internal notes for customers |
| Devices | Android on a real device and emulator. **iOS needs a Mac and an Apple developer account, which costs money** |

## 8. Dependencies on things outside the code

| Needed | For |
|---|---|
| OTP provider for Production | Any real customer or Pandit |
| Answers A1 to A5 (tax, contract, identity check, data protection) | Go-live |
| Named people: content approver, calls to Pandits, complaints | Pilot |
| Storage for pictures | Photographs of Poojas and Pandits |
| Migrations and rights in each environment | Any use outside the tests |

## 9. New questions from Phase 3

| # | Question | Recommendation | Before |
|---|---|---|---|
| **N1** | Does the price of the catalogue hold for every Pandit? | **Yes** for the pilot: it is what Phase 3 shows. Prices per Pandit would need a separate table and a "from" price in the list | 4 |
| **N2** | Who enters which Poojas a Pandit can perform? | An administrator, after the conversation of the verification | 4 |
| **N3** | Does the customer choose the Pandit, or only the time? | Choose the lead Pandit; it creates trust. For the others see N4 | 4 |
| **N4** | Who finds the other Pandits of a larger Pooja? | An administrator assigns verified Pandits of Dharma, and each one accepts. In the pilot start with Poojas for one Pandit. Earlier proposal of D10: the lead brings them | 5 |
| **N5** | "Dharma supplies": does the customer order separately in the shop? | Yes for the pilot, with links from the checklist and a note about the delivery time | 5 |
| **N6** | Which administrators see customer data of bookings? | A separate right, as for content approval | 6 |
