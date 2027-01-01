# Pandit availability (Phase 4): implementation plan

**Date:** 2026-12-31. **Status:** step 4A is implemented, see the [report](PHASE-4A-IMPLEMENTATION-REPORT.md), and was accepted on 2026-12-31. Step 4B is functionally accepted and committed (`b900716`), see its [report](PHASE-4B-IMPLEMENTATION-REPORT.md). Step 4C is accepted and committed (`3aba762`, local), see its [report](PHASE-4C-IMPLEMENTATION-REPORT.md). Step 4D is accepted and committed (local), see its [report](PHASE-4D-IMPLEMENTATION-REPORT.md). **Phase 4 is complete.**
**Changed by the approval:** everything about *reservations* below, including `AddPanditTimeReservations` and criteria 4 to 6, belongs to Phase 5. Step 4B is the calculation, plus service area and Poojas of a Pandit, which were moved there from 4A.

Based on the [technical design](PHASE-4-TECHNICAL-DESIGN.md) and the recommendations of the [decision register](PHASE-4-DECISION-REGISTER.md).

## 1. Before the first step

1. Answers to D5, D16, D17, N1 to N4, the two parts of D4, and N7 to N10.
2. Approval of the technical design.
3. Recommended: commit of Phases 0 to 3, on your order.

## 2. Steps

Each step ends with green tests. S, M and L compare with the finished phases and promise no time.

| Step | Content | Migration | Size |
|---|---|---|---|
| **4A** Schedules | Rules for hours, entries, pause and time zone; store; endpoints for administrators and Pandits; audit and history | `AddPanditSchedules`: four tables | M |
| **4B** Free times | Service area and Poojas of a Pandit; calculation; endpoint "check" for administrators; limits for exceptions and for changes by a Pandit | `AddPanditServicesAndAreas`: two tables, two wider rules of the history | M |
| **4C** Portal | Page "Availability" for administrators; editing of hours and exceptions for Pandits, for phones | – | M |
| **4D** Customers' endpoints and final check | Dates and times, switch, request limit; measurements; complete regression; planted faults; reports | – | S |

- The order matters: 4B needs the data of 4A, 4C shows both, 4D publishes only what is proven.
- The migrations only add tables. They are tried only on the isolated test server.
- **If you prefer one review at the end,** the four steps can be done in one go. I recommend a stop after 4B, because it holds the highest risk.

## 3. Acceptance criteria

| # | Criterion | Proven by |
|---|---|---|
| 1 | Hours, breaks, days off, holidays, special and unavailable times work as described, also around midnight | Unit tests, API tests |
| 2 | Only Pandits without anything missing, with area and Pooja, are considered. Loss of verification acts at once | API tests |
| 3 | A time is offered only if the required number of Pandits is free for the whole duration and pause | Comparison with a slow, simple calculation |
| 4 | Simultaneous reservations never overlap, also if the program's own check is removed | MySQL tests, planted fault |
| 5 | Several Pandits are reserved together or not at all, without deadlocks | MySQL tests |
| 6 | A day off and a reservation never both succeed | MySQL tests |
| 7 | A Pandit changes only the own hours and entries; nobody else's, and nothing that belongs to Dharma | API tests with every kind of account |
| 8 | Customers receive no Pandit, number, reason, rating or note | API and architecture tests |
| 9 | Every change is in audit and history, refusals in the audit | API tests |
| 10 | Results do not depend on the time zone of server or client; change of clocks as defined | Unit tests |
| 11 | Times for one day with 50 Pandits answer in under half a second on the test machine, 31 days in under one second. **Proposed limits** | Measurement |
| 12 | `booking_slots` and the old endpoints are unchanged; Food and Pooja Samagri suites are green with unchanged assertions | Regression |
| 13 | No endpoint creates a reservation | Architecture test |
| 14 | An administrator sets up an invented Pandit, and the Pandit adds a day off on a phone-sized screen | Browser check |

## 4. Tests

| When | What |
|---|---|
| During each step | Its new tests and the suites of the changed parts |
| End of 4B | Planted faults for calculation and locks |
| End of 4D | All suites: unit, architecture, migration safety, integration, Admin API, portal, app; browser check; measurements; planted faults for API and portal |

Only the isolated test server (`127.0.0.1:3307`) with disposable `dharma_it_*` databases and invented people. The skipped test that needs a copy of the Development data stays skipped and is reported.

## 5. Existing tests that will need a change

As in Phases 1 to 3, additions only, each listed in the report: number of migrations, list of append-only tables, list of endpoints and policies, list of files that may use the Pandit tables.

## 6. Risks

| Risk | Handling |
|---|---|
| Error in the calculation around midnight, pauses or clocks | Comparison with a slow, simple calculation on random schedules |
| Somebody deduces when the only Pandit of an area is busy | No numbers and no reasons in answers; request limit; decision D17 |
| Slow with many Pandits | At most 31 days per request; measured before the end; short-lived copies are possible later |
| Few Pandits: Poojas for several never have a time | Page "check" explains it; start with Poojas for one |
| A Pandit forgets to enter days off | The Pandit accepts each request in Phase 5 (D3) |
| Program before migration or rights script | Fixed order for each environment: migration, rights, program |
| Pressure to use the reservation before Phase 5 | No endpoint, architecture test |
| Uncommitted work of three phases | Commit on your order |

## 7. Not part of Phase 4

Phase 5 (booking, acceptance, expiry), Phase 6 (bookings in the portal), Phase 7 (app), payment, push and SMS, Azure, real Pandits, profiles for customers with their approval (N9), removal of old tables or endpoints (D22).

## 8. Stop

Phase 4 begins only after your written answers. It ends with a report and a stop before Phase 5.
