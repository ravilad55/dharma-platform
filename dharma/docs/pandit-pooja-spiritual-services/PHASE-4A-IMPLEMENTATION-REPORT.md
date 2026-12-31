# Pandit schedules (Phase 4A): implementation and test report

**Date:** 2026-12-31. **Status:** **accepted by the product owner on 2026-12-31** (section 8). Backend only. Base: commit `6382a6b`.
Decisions: [register](PHASE-4-DECISION-REGISTER.md), section 0. Design: [technical design](PHASE-4-TECHNICAL-DESIGN.md), sections 2, 3 and 7.

## 1. In short

- Every Pandit has a schedule: weekly hours with several periods per day, days off, holidays, unavailable periods and special hours.
- Pandits edit their own schedule. Administrators can edit every schedule, and alone set the time zone and the travel pause.
- **A change is refused if a confirmed ceremony would then lie outside the working time.** The answer names the times.
- Backend only. There is no page in the portal yet (4C), no calculation of free times (4B) and nothing for customers (4D).

**One limit to know:** bookings do not exist before Phase 5. The rule for confirmed ceremonies is built into every change and was tested with simulated ceremonies. In the running program the list of confirmed ceremonies is always empty today. Phase 5 must connect the real ones; an architecture test fails if a booking table is added and this step is forgotten (section 9).

## 2. Rules

| Topic | Rule |
|---|---|
| Hours | Steps of 15 minutes, at most 6 periods per day. Periods may touch, not overlap |
| Work past midnight | Until `24:00`, and from `00:00` on the next day. Both parts count as one stretch |
| Order | Weekly hours, plus special hours, minus everything unavailable. Unavailable always wins |
| Exceptions | From today up to 400 days ahead. They are cancelled, never changed. There is no field for a reason |
| Time zone | IANA name, at first `Asia/Kolkata`. The clocks of server and client play no part. Rules for a change of clocks are fixed and tested with Berlin |
| Travel pause | 60 minutes at first, 0 to 240 in steps of 15. It is stored now and used in 4B |
| Before the first entry | No hours, `Asia/Kolkata`, 60 minutes, version 1. Nothing is stored |

## 3. API

Below `/api/v1/admin/pandits/{panditId}/schedule` (administrators) and `/api/v1/partner/pandits/{panditId}/schedule` (the Pandit).

| Method and path | Administrator | Pandit |
|---|---|---|
| `GET` | Yes | Yes |
| `PUT /weekly-hours` | Yes | Yes |
| `POST /entries` | Yes | Yes |
| `POST /entries/{entryId}/cancel` | Yes | Yes |
| `PUT /settings` (time zone, travel pause) | Yes | No |
| `GET /history` | Yes | No |

- Every change needs `If-Match` with the version `s1-…`: missing 428, wrong form 400, outdated 412.
- Sending the stored values again changes nothing.

| Code | Status |
|---|---|
| `schedule_hours_invalid`, `schedule_hours_overlap`, `schedule_entry_invalid`, `time_zone_unknown` | 400 |
| `schedule_entry_not_found` | 404 |
| `schedule_time_reserved` | 409 |

The existing endpoints and their answers are unchanged.

## 4. Database

Migration `20261231111744_AddPanditSchedules`, the 32nd. It only adds four tables:

| Table | Content |
|---|---|
| `pandit_schedules` | Time zone, travel pause, version |
| `pandit_weekly_hours` | Periods of a normal week |
| `pandit_calendar_entries` | Exceptions, with who entered and cancelled them |
| `pandit_schedule_events` | History, append-only |

- Going back is refused as soon as a schedule exists.
- `runtime-user-grants.sql` lists the new history table as append-only. The script was run only for throwaway accounts on the test server.
- **Before the program is started in an environment:** migration, then rights script, then program. Each needs separate approval.

## 5. Security

| Topic | Behaviour |
|---|---|
| Not signed in, or a customer's sign-in | 401 |
| Shop partner or Pandit on the administrators' endpoints | 403 |
| Somebody else's Pandit | 404, the same answer as for an unknown one, also for an administrator on the Pandit's endpoints |
| Account taken away | Effective at the next request, and also for a change that is already waiting |
| Simultaneous changes | The Pandit's row is locked, then the version is compared. Exactly one change wins |
| Audit | Every change and every refusal inside a change, with the account and the side (administrator or Pandit) |
| What a Pandit sees of a change by Dharma | "administrator", no account |

A very long week is shortened to 500 characters in the audit. The history keeps it whole.

## 6. Tests

| Suite | Passed | Phase 3 | Failed | Skipped |
|---|---|---|---|---|
| Backend build | 0 warnings | – | 0 errors | – |
| Unit | 1,473 | 1,418 | 0 | 0 |
| Architecture | 107 | 102 | 0 | 0 |
| Migration safety | 76 | 76 | 0 | 0 |
| Integration, second run | 258 | 258 | 0 | 0 |
| Admin API | 1,392 | 1,373 | 0 | 1 |
| **Backend together** | **3,306** | 3,227 | 0 | 1 |
| Portal, with lint and format check | 1,071 | 1,071 | 0 | 0 |
| Mobile app | 751 | 751 | 0 | 0 |

- **Environment:** only the isolated test server `127.0.0.1:3307` with disposable `dharma_it_*` databases and invented people. None of them is left over.
- **Skipped, as before:** `DevDataCopyMigrationMySqlTests.ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections`. It needs a copy of the Development data.
- **Integration, first run: 257 passed, 1 failed.** `CheckoutApiTests.AStaleOrMalformedAcceptance_IsRefusedSafely` got no sign-in code for its customer. The probable cause is older than 4A: these tests and `PanditDiscoveryApiTests` use the same phone numbers (from `+919811100001`), and the sign-in lock in the shared test Redis is per phone number. If both sign in at the same moment, one is refused. The complete suite passed when repeated. **Not corrected here,** because it does not belong to 4A.
- **An earlier run of the new tests was worthless:** the computer went into standby, and all database connections timed out. It was repeated without standby.
- The portal and the app were not changed; their suites ran as a regression check. The production build of the portal was not repeated.

**New tests:** rules, including a comparison of 300 random schedules with a slow, simple calculation; migration forwards, back and forwards again; database constraints and rights; every endpoint with every kind of account; simultaneous changes; the rule for confirmed ceremonies.

| Change with a confirmed ceremony | Pandit | Administrator |
|---|---|---|
| Day off, holiday over several days | Refused | Refused |
| Unavailable time that touches part of it | Refused | Refused |
| Weekday removed, or a break inside it | Refused | Refused |
| Special hours cancelled | Refused | Refused |
| Time zone changed | Not possible | Refused |
| Ceremony confirmed while a day off is waiting for the lock | Refused | Same code |

In each refused case, the stored schedule was compared before and after and had not changed.

**Planted faults:** 14 mistakes were built into a copy outside the repository. 13 were caught at once. The one missed concerned a period that ends in an hour that occurs twice. The program was right, but no test proved it; a test was added, and it catches the fault.

**Existing tests changed,** additions only:

| Files | Change |
|---|---|
| `LedgerProtectionTests`, `AppendOnlyGuardTests`, `RuntimeGrantsMySqlTests`, `ReservationMigrationMySqlTests` | New append-only table |
| `ApiStartupMySqlTests` | One more migration: 32 and 18 instead of 31 and 17 |
| `FoodPartnerAccessTests`, `PanditProviderAccessTests`, `PanditProviderApiMySqlTests` | New service and endpoints in lists |
| `PanditProviderConcurrencyMySqlTests`, `PoojaCatalogueConcurrencyMySqlTests` | New services registered |
| `PoojaCatalogueSchemaMySqlTests` | "Newest migration" became "follows its predecessor" |
| `PanditProviderSchemaMySqlTests` | A helper can be used by other tests |

## 7. Not changed

- Development and Production databases, permissions, `booking_slots`, Food, Pooja Samagri, portal, mobile app.
- All earlier migrations are identical to before, checked by checksum.

## 8. Acceptance

**The product owner accepted Phase 4A on 2026-12-31**, on the basis of this report:

- The schedule management in the backend is complete. It stays backend only.
- Backend 3,306 passed, 0 failed, 1 skipped. Portal 1,071 passed. Mobile app 751 passed.
- In the final state, the tests catch all 14 planted faults.
- No Development or Production database was changed. The migration `20261231111744_AddPanditSchedules` was applied to neither.

**Phase 4 as a whole is not complete.** 4B to 4D are open and not authorised.

## 9. Binding requirement for Phase 5

The protection of confirmed ceremonies was validated with **simulated** ceremonies only. Phase 5 must connect the real bookings. It can be accepted only if:

1. A schedule change cannot invalidate, move or silently cancel an actual confirmed booking.
2. A schedule change and a booking confirmation at the same moment are handled correctly, in both orders.
3. Concurrency tests on MySQL prove both points with real booking records.
4. Adding a booking table without connecting it to this check makes a test fail.

**Point 4 exists already:** `ReservedTimeIsEmptyOnlyAsLongAsThereAreNoBookingsOfPandits` in `PanditScheduleAccessTests`. It was tried in a copy with the tables `pandit_bookings`, `bookings`, `booking_holds`, `pandit_time_reservations` and `pandit_reserved_quarters`, and failed each time as intended.

**Its limits:** it recognises a table by its name, and it checks that the empty placeholder `NoPanditReservedTimes` is gone, not that the replacement is right. Another kind of name must be added to the test, and only the tests of point 3 prove the behaviour.

**For the implementation:** a confirmation must lock the row of each Pandit in `pandits`, as a schedule change does, and check the working time under that lock. Otherwise the two do not wait for each other.

## 10. Not implemented

| Missing | Planned for |
|---|---|
| Pages for schedules in the Admin Portal | 4C |
| Pages for Pandits to edit their schedule. The portal has only the read-only page of Phase 2 | 4C |
| Calculation of free times, service area and Poojas of a Pandit | 4B |
| Endpoints for customers about availability | 4D |
| Booking engine | Phase 5 |
| Holding times, and assigning further Pandits | Phase 5 |
| A limit on the number of exceptions of one Pandit | Not decided. None was approved, so none was invented |

## 11. Open points

1. No real Pandit should be entered before the legal question A4 is answered.
2. The shared phone numbers of two older test classes (section 6) can make a sign-in fail by chance.
