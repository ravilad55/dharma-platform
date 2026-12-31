# Pandits, Pooja Booking and Spiritual Services: implementation roadmap

**Date:** 2026-12-30. **Status:** proposal. No phase is authorised. Reasons: [discovery report](PHASE-0-DISCOVERY-REPORT.md). Decisions: [register](PHASE-0-DECISION-REGISTER.md).

## 1. Changes to the suggested sequence

| Suggested | Proposed | Reason |
|---|---|---|
| 1. Domain foundation and database design | **1**, but only for Pandits; the tables of the catalogue and of bookings come with their phase | Food was built this way. Tables designed long before their use need corrections, and accepted migrations must not be changed |
| 2. Onboarding, profile, verification | **2**, with its portal pages | |
| 3. Pooja **and** spiritual service catalogue | **3**, poojas only | Consultations have other providers and steps (D1) |
| 4. Availability and booking engine | **4** and **5**, separate | The booking engine has the highest risk (double booking, races) and deserves its own review |
| 5. Admin portal | Divided over 2, 3 and 6 | A rule without its page cannot be tried out by you |
| 7. Pandit booking management | **6, before the customer app** | Somebody must be able to answer the first request |
| 6. Customer app | **7** | |
| 9. End-to-end regression | **8** | Finishes the pilot version |
| 8. Payment, notification, operation | **After the pilot version**, as separate extensions | They need providers, contracts and money. The pilot version works without them, except for the go-live conditions in §4 |

## 2. Rules for every phase

- Starts only after your written approval, and ends with a report and a stop.
- One migration per separately reviewed step at most, additive, tested on the isolated test server only. Development and Production need a separate order.
- Food and Pooja Samagri stay as they are. Their complete test suites run in each phase that changes code, with unchanged assertions.
- No new package, framework or service without approval.
- The vertical is off in Production, on the server and in the app, until you turn it on.
- New append-only tables are added to the runtime rights script and to its tests in the same phase.
- Commit and push only on your order.

## 3. Phases to the pilot version

Size is relative to the finished food phases, not a promise of time: **S** smaller, **M** like a usual step, **L** like the largest ones.

### Phase 1: Pandit foundation (M)

| | |
|---|---|
| Needs | D1, D2, D13, D14, D22 |
| Delivers | Rules for provider, Pandit, states, verification, working hours, days off and service area. Migration for `service_providers`, new columns in `pandits`, `pandit_languages`, `pandit_service_areas`, `pandit_weekly_hours`, `pandit_time_off`, `pandit_verifications`. Stores and services. Policy `PanditPartner` without endpoints |
| Tests | Each state with each step; constraints on MySQL; rights of the runtime user; concurrent changes; a Pandit's membership opens nothing in Food (T5); the present Pandit endpoints answer as before (T6) |
| Gate | Migration proven on empty and filled test databases. All suites green |

### Phase 2: Onboarding and verification (M)

| | |
|---|---|
| Needs | Phase 1, D20; answer A4 |
| Delivers | `/admin/pandits/**`; portal page "Pandits": list, create, profile, photograph, verification checklist, activate, suspend, archive. `/partner/pandit/profile` to read, hours and days off to change |
| Tests | Access for each kind of account; audit records; versions; portal tests; browser check on desktop and phone |
| Gate | You bring a test Pandit from the first entry to "Active" yourself |
| Open | Photographs cannot be stored in Production yet |

### Phase 3: Pooja catalogue and offers (M)

| | |
|---|---|
| Needs | Phase 2, D6, D10, D11, D20 with a named person for the texts; D23 is useful |
| Delivers | Migration for categories, poojas, checklist, offers and add-ons. Administration pages. Pandits see their offers and change their prices. Read-only contract for product links |
| Tests | Prices in paise; unique offers; retired entries; a missing or hidden product shows no link; the retail suites are unchanged |
| Gate | First real catalogue entries are reviewed for content |

### Phase 4: Free times and public catalogue (M)

| | |
|---|---|
| Needs | Phase 3, D5, D16, D17 |
| Delivers | Calculation of free times. Public endpoints for poojas, Pandits and times with request limits and the switch for Production. |
| Tests | Midnight, days off, travel time, notice period, today; only active Pandits are visible anywhere; measurements with many Pandits and 90 days (T2) |
| Gate | Measured times and query plans are in the report |

### Phase 5: Booking engine (L)

| | |
|---|---|
| Needs | Phase 4, D3, D4, D7, D8, D9, D12, D19, D21 |
| Delivers | Migration for bookings and reserved quarters. **5A:** request, accept, decline, expire, cancel, complete, not held; copies, history, worker, saved messages. **5B:** reschedule, replacement of the Pandit, cases. The rule that a Pandit with open bookings cannot be archived |
| Tests | The complete table of states; races with 20 customers for one time; the database rule without help of the code; repeated and interrupted requests; accept against expiry; contact data by time and role; measurements with many reserved quarters (T1); planted faults |
| Gate | 5A and 5B are reviewed separately. Schedule changes respect real confirmed bookings, also at the same moment, proven on MySQL ([report on 4A](PHASE-4A-IMPLEMENTATION-REPORT.md), section 9) |

### Phase 6: Bookings in the portal (M)

| | |
|---|---|
| Needs | Phase 5, D15 |
| Delivers | Administrators: list, details, work lists, answer on behalf of a Pandit, replacement, cases, simple reports. Pandits: requests, today, calendar, booking, days off; designed for phones |
| Tests | Portal tests; browser checks with real servers, also at phone width (T4); access; two people at the same time |
| Gate | You answer a request as a Pandit on a phone |

### Phase 7: Customer app (L)

| | |
|---|---|
| Needs | Phases 4 and 5, D17, D18 |
| Delivers | The third entry on Home, search, pooja, Pandit, date and time, address, review, request, bookings under Orders, cancel, reschedule. The six old screens are replaced. Hidden by a switch as Food is |
| Tests | Each state and error; no second booking after a lost connection; small phones and large text (T3); with the switch off, Home and Orders look exactly as today; Android emulator |
| Gate | Screenshots of all states. Removal of the old endpoints and tables is proposed separately (D22) |

### Phase 8: Complete check and pilot preparation (M)

| | |
|---|---|
| Needs | Phases 1 to 7, D23, D24 |
| Delivers | End-to-end runs of all ends of a booking in browser, HTTP and Android; full regression; checks for security, privacy and load; instructions for administrators and Pandits; a list of what is still missing for go-live |
| Gate | The eight acceptance criteria of the report (§17). **This is the end of development, not a go-live** |

## 4. Conditions for go-live of the pilot

Outside these phases, each with its own approval:

| Condition | Kind |
|---|---|
| Sign-in by OTP in Production | Provider, contract, cost |
| Hosting, backups, monitoring, storage for photographs | Provider, cost |
| Pending migrations applied after a rehearsal | Work, approval |
| Answers A1 to A5; contract with Pandits; terms; privacy text; account deletion | Adviser, cost |
| Named people for calls to Pandits, verification, complaints | Your organisation |
| Message channel | Provider, cost. Can wait for a small pilot with calls (D24), not for a public launch |
| Android release | Existing separate track |

## 5. Extensions after the pilot version

Separate orders, in the order that I would recommend:

| Extension | Content | Depends on |
|---|---|---|
| **E1. Messages** | Channel for requests, answers and reminders; one adapter for Food and bookings | Provider |
| **E2. Online payment** | Advance, state `awaiting_payment`, refunds, commission, payout, charges for late cancellation | Provider, A7. The refund part is also missing for Food |
| **E3. Consultations** | Astrology, Vastu, muhurat by call or video | A5, A6, way to call without private numbers |
| **E4. Reviews** | Ratings after completed bookings, with moderation | Person for moderation |
| **E5. Self-registration and organisations** | Applications, documents, several Pandits, roles | Storage for documents, A4 |
| **E6. Written reports, online pooja, temples** | Other ways of delivery | E2, E3, contracts |
| **E7. App for Pandits** | Own app on the same endpoints | E1, enough Pandits |

## 6. Dependencies at a glance

```text
Decisions ─> 1 Pandits ─> 2 Onboarding ─> 3 Catalogue ─> 4 Free times ─> 5 Booking engine ─┬─> 6 Portal ─────┬─> 8 Check ─> go-live (§4)
                                                                                           └─> 7 Customer app ┘
```

Phases 6 and 7 both build on 5. I recommend 6 first, because phase 7 can then be tried out with real answers.

## 7. Next step

Your answers to D1, D2, D13, D14 and D22, and the approval of Phase 1. Nothing starts before that.
