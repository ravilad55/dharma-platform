# Pandit availability (Phase 4): technical design

**Date:** 2026-12-31. **Status:** the business decisions were approved on 2026-12-31. **Step 4A is implemented and accepted** ([report](PHASE-4A-IMPLEMENTATION-REPORT.md)): the tables for schedules, hours, entries and history, section 3, and the endpoints for them in sections 7.1 and 7.2. **Step 4B is implemented and functionally accepted** ([report](PHASE-4B-IMPLEMENTATION-REPORT.md)): service area, Poojas, sections 4 and 5, and the check in section 7.1. Section 5.1 describes the calculation as it was built. **Step 4C, section 8, is accepted** ([report](PHASE-4C-IMPLEMENTATION-REPORT.md)). **Step 4D, section 7.3, is accepted** ([report](PHASE-4D-IMPLEMENTATION-REPORT.md)). The rest is a proposal. Changed by the approval: section 6 and the last two tables of section 2 are built in **Phase 5**, service area and Poojas in 4B, and in the pilot the system names the lead Pandit (N3). It assumes the recommendations of the [decision register](PHASE-4-DECISION-REGISTER.md); where another answer changes the design, the text says so.
Related: [preflight report](PHASE-4-PREFLIGHT-REPORT.md), [implementation plan](PHASE-4-IMPLEMENTATION-PLAN.md).

## 1. In short

- Each Pandit gets a **schedule**: weekly hours, exceptions, area and travel pause. Free times are **calculated by the server when asked** and never stored.
- Reserved time is stored in **quarters of an hour** whose primary key is Pandit and time. The database itself refuses a double booking.
- Phase 4 builds and tests the reservation as an internal function. **No endpoint uses it** until Phase 5.
- `booking_slots`, `pandit_services` and their endpoints stay untouched and are never read.

## 2. Entities and tables

```text
service_providers ── pandits (existing) ──1:1── pandit_schedules
                                                  ├── pandit_weekly_hours
                                                  ├── pandit_calendar_entries
                                                  ├── pandit_service_areas
                                                  ├── pandit_poojas ──► poojas (existing)
                                                  ├── pandit_schedule_events      (append-only)
                                                  └── pandit_time_reservations ──► pandit_reserved_quarters
```

No new identity: a schedule belongs to the existing Pandit, and access follows the existing provider and membership.

| Table | Columns | Rules in the database |
|---|---|---|
| `pandit_schedules` | `PanditId` (key), `TimeZoneId`, `TravelBufferMinutes`, `Version`, times | Buffer 0 to 240 in steps of 15; version from 1 |
| `pandit_weekly_hours` | `PanditId`, `Weekday`, `StartMinute`, `EndMinute` | Key: first three. 0 ≤ start < end ≤ 1,440, steps of 15 |
| `pandit_calendar_entries` | `Id`, `PanditId`, `Kind`, `FirstDate`, `LastDate`, `StartMinute`, `EndMinute`, created and cancelled (who, when) | Known kinds; last ≥ first; times both or none; with times only one date |
| `pandit_service_areas` | `PanditId`, `PostalCode`, who, when | Key: both. Six digits, the first not 0, as for food outlets |
| `pandit_poojas` | `PanditId`, `PoojaId`, `IsActive`, who, when | Key: both |
| `pandit_schedule_events` | `PanditId`, `ScheduleVersion`, `Action`, `ActorUserId`, `ActorKind`, `Summary`, `AtUtc` | Unique: Pandit, version. Append-only |
| `pandit_time_reservations` | `Id`, `ReferenceId`, `PanditId`, `StartsAtUtc`, `EndsAtUtc`, `BlockedUntilUtc`, `CreatedAtUtc`, `ReleasedAtUtc` | Start < end ≤ blocked until |
| `pandit_reserved_quarters` | `PanditId`, `StartsAtUtc`, `ReservationId` | **Primary key: `PanditId`, `StartsAtUtc`.** Only full quarters |

Indexes besides the keys:

| Index | For |
|---|---|
| `pandit_calendar_entries (PanditId, LastDate)` | Entries of a period |
| `pandit_service_areas (PostalCode, PanditId)` | Who comes to this PIN code |
| `pandit_poojas (PoojaId, IsActive, PanditId)` | Who can perform this Pooja |
| `pandit_time_reservations (PanditId, BlockedUntilUtc)` | Occupied time; one row per ceremony instead of one per quarter |
| `pandit_time_reservations (ReferenceId)`, `pandit_reserved_quarters (ReservationId)` | Release |

- **EF Core:** a new `PanditScheduleModel` with records that are `internal`, as `PanditProviderModel`. Codes as text with byte-wise checks, foreign keys `RESTRICT`, versions as concurrency tokens.
- **Rights:** `pandit_schedule_events` joins the append-only tables in the context guard and in `runtime-user-grants.sql`.
- **Overlapping weekly hours** cannot be excluded by a MySQL constraint. The program checks the whole week, which is always saved as a whole under the lock of the schedule.
- `CK_pandits_not_public` **stays**. It keeps real Pandits out of the old endpoints. The new ones use the rule in section 4 and never `IsActive`.

## 3. Hours, exceptions and time zone

### 3.1 Meaning

| Need | Stored as |
|---|---|
| Working day with several periods | Several rows for this weekday |
| Break | The gap between two periods |
| Weekly day off | No row for this weekday |
| Work past midnight | Until 24:00, and from 00:00 on the next day. The calculation joins them |
| Day off, holiday | Entry `day_off` or `holiday` with first and last date |
| Unavailable period | Entry `unavailable` with one date and times |
| Special availability | Entry `special_hours` with one date and times |

**Order:** weekly hours, plus special hours, minus everything unavailable. Unavailable always wins.

Entries are cancelled, not changed, so that the history stays readable. There is no text field, because reasons can be private.

### 3.2 Time zone

- Each schedule has an IANA name, at first always `Asia/Kolkata`. Only administrators can change it. Windows names are refused, as for food outlets.
- **Hours and entries are local clock times.** They keep their meaning whatever the rules of the zone do later.
- **Reservations are UTC**, so they never move. All zones in use today differ from UTC by a multiple of 15 minutes, so local quarters and UTC quarters coincide. A test checks this for each accepted zone; another one is refused.
- A date asked by a customer is a date at the **place of the ceremony**, which for Indian PIN codes is `Asia/Kolkata`. The clocks of server and phone play no part.

### 3.3 Change of clocks

India has none. The rule is fixed and tested with `Europe/Berlin`, so that it is not an accident later:

| Case | Rule |
|---|---|
| A local time is skipped | The moment of the change counts instead |
| A local time occurs twice | A period begins with the first and ends with the second occurrence |
| Length of a Pooja | Always real elapsed time, calculated in UTC |

These are the rules of the food outlets. The code is not shared, because the module rules forbid Pandit to know Restaurant.

## 4. Who is considered

A Pandit counts only if all of these hold at that moment:

1. `PanditReadiness.Missing` is empty: provider active, verified, active membership with an active account. This is the existing rule, called and not copied.
2. A schedule exists.
3. The Pandit performs this Pooja (`pandit_poojas`, active).
4. The Pandit serves the PIN code.

The Pooja must be visible for customers. The existing rule of `EfPoojaCatalogue` decides this in one place. Duration and number of Pandits come from the released revision.

## 5. Calculation

For Pooja *p*, PIN code, and a range of dates:

1. Read the released revision: duration *d*, required Pandits *n*.
2. Find the Pandits of section 4. Fewer than *n*: no times.
3. For each, build a row of quarters in UTC: working time from hours and entries, minus occupied time from the reservations.
4. For each possible start (every 30 minutes, not before now + 24 hours, not after 90 days), a Pandit is **free** if:
   - every quarter from start to start + *d* is working time, and
   - no quarter from start to start + *d* + **own travel pause** is occupied.
5. A start is offered if at least *n* Pandits are free. If a lead Pandit was named, this one must be among them.

All input is read in one consistent read. The result is a statement about this moment and **no promise**: the reservation checks everything again.

**Travel pause only after a ceremony.** The earlier plan reserved it before *and* after. Then two pauses would lie between two ceremonies. Reserved only after each one, exactly one pause lies between any two, in both directions. The way home may lie outside the working hours.

**Midnight:** the row of quarters is longer than the asked day, so a Pooja may end on the next day.

### 5.1 As built in 4B

| Topic | Rule |
|---|---|
| Data | Read in one `REPEATABLE READ` snapshot without locks. A change at the same moment is either completely in the answer or not at all |
| Dates | Of the place of the ceremony, `Asia/Kolkata`. The time zone of a Pandit only gives the own hours their meaning |
| Starts | Every 30 minutes of real time from midnight on. From exactly 24 hours to exactly 90 × 24 hours ahead, both included |
| Working time | Weekly hours, plus special hours, minus everything unavailable. Parts that touch are one stretch, also over midnight |
| Free | The whole ceremony lies in one stretch, and at least the own pause lies between it and every other ceremony, before and after |
| Offered | As many Pandits are free as the released revision requires |
| Entries read | From 3 days before to 3 days after the request, so that night work and other time zones are complete |
| Ceremonies read | All that end later than 4 hours (the longest pause) before the first start |
| Clocks change | The length of a ceremony is real time. A skipped hour has no starts, a repeated one has them twice |
| Two exceptions for the same time | Unavailable wins, in whatever order they were entered |
| Outdated version | Only changes compare versions. A calculation has none and is no promise |

Existing ceremonies come through `IPanditReservedTimes`. In the running program that answer is empty until Phase 5.

The free time of a Pandit is worked out from the pause that applies **now**. If Phase 5 stores a pause with each booking, as section 2 proposes, the calculation must use the stored one.

## 6. No double booking

### 6.1 Rule

Reserving is one `READ COMMITTED` transaction:

1. Lock providers, memberships, accounts and Pandits as shared, then the **schedules exclusively**; within each level in ascending order of the id. This extends the existing order by a last level "schedule". The existing guard `PartnerLockOrder` refuses any other order.
2. Repeat the checks of sections 4 and 5 for the chosen Pandits.
3. Insert one reservation per Pandit and all quarters, including the pause.
4. Commit. All Pandits are reserved, or none.

Every change of hours, exceptions, area or Poojas locks the same schedule. So a day off and a reservation can never both succeed for the same time.

Two protections work independently: the **lock** gives a clear answer, and the **primary key** refuses a double booking even if the program has an error.

### 6.2 Tried out

A throwaway program ran the rule with real simultaneous connections on the isolated test server, in a database of its own that was dropped afterwards:

| Trial | Result |
|---|---|
| 20 overlapping requests for one Pandit, 20 rounds, lock and key | Exactly 1 success per round, 380 clean refusals, no deadlock |
| The same with the key alone | Exactly 1 success per round, but 155 deadlocks |
| 20 requests for 3 of 6 Pandits, 20 rounds, ordered locks | 34 successes, 366 clean refusals, no deadlock |
| The same with locks in random order | 168 deadlocks |
| Day off against reservation, 40 times | Exactly one succeeded each time, never both |
| Overlapping reservations after all trials | **0** |

So the key alone is safe, but the ordered locks are needed for reliable answers.

### 6.3 Volume

90,317 reservations of 500 Pandits over 90 days. Reading and calculating, median of 15:

| Pandits in the area | 1 day | 31 days |
|---|---|---|
| 50 | 50 ms | 90 ms |
| 500 | 83 ms | 444 ms |

This is a first indication on a busy developer machine, without the search for suitable Pandits, without weekly hours and without HTTP. Consequence: at most **31 days per request**. The final measurement is part of the phase.

### 6.4 Interface for Phase 5

```csharp
public interface IPanditTimeReservations
{
    Task<TimeReservationResult> ReserveAsync(TimeReservationRequest request, CancellationToken ct); // reference, revision, PIN code, start, lead?
    Task ReleaseAsync(Guid referenceId, CancellationToken ct);
}
```

Both run **inside the transaction of the caller**, so that booking and reserved time are saved together. The interface lies in `Dharma.Shared`, because Booking must not know Pandit. In Phase 4 only tests call it; an architecture test ensures that no controller does.

**What Phase 5 adds, not built now:** bookings, states, answers, expiry, prices, customers. A reservation holds only a `ReferenceId`, so no foreign key points to a table that does not exist yet.

**Known point for Phase 5:** moving a ceremony by one hour overlaps its own reservation. Rescheduling must reserve only the additional quarters, or release and reserve in one transaction.

## 7. API

All names are proposals. Errors, `If-Match`, correlation id and `no-store` as in Phases 1 to 3.

### 7.1 Administrators, `/api/v1/admin/pandits/{panditId}`, policy `AdminOnly`

| Method and path | Purpose |
|---|---|
| `GET /schedule` | All settings, entries from today on, `version` |
| `PUT /schedule/settings` | Time zone, travel pause |
| `PUT /schedule/weekly-hours` | The whole week |
| `POST /schedule/entries`, `POST /schedule/entries/{id}/cancel` | Exceptions |
| `PUT /schedule/service-area` | All PIN codes, at most 200, as for food outlets |
| `PUT /schedule/poojas` | All Poojas that this Pandit performs |
| `GET /schedule/history` | Who changed what and when |
| `GET /schedule/history/{scheduleVersion}` | Added in 4C: complete PIN codes or Poojas before and after one change |
| `GET /schedule/check?poojaId=&postalCode=&date=` | Times of this Pandit, and **why** there are none |

### 7.2 Pandits, `/api/v1/partner/pandits/{panditId}`, policy `PanditPartner`

| Method and path | Purpose |
|---|---|
| `GET /schedule` | Own schedule. Area, Poojas and pause are read only |
| `PUT /schedule/weekly-hours` | As above |
| `POST /schedule/entries`, `POST /schedule/entries/{id}/cancel` | As above |

The service reads the membership on each request. Another Pandit answers like an unknown one (404).

### 7.3 Customers, `/api/v1/poojas/{poojaId}/availability`

| Method and path | Answer |
|---|---|
| `GET /dates?postalCode=&from=&to=` | Dates with at least one time; at most 31 days |
| `GET /times?postalCode=&date=` | Start times with offset, end, `timeZone`, `revisionId` |

```json
{ "revisionId": "…", "timeZone": "Asia/Kolkata",
  "times": [{ "startsAt": "2027-03-01T09:00:00+05:30", "endsAt": "2027-03-01T11:00:00+05:30" }] }
```

- **Never in an answer:** Pandits, their number, reasons, reservations, ratings, internal states.
- Behind a switch `PanditAvailability:Enabled`. **As built:** off unless it is exactly `true`, in every environment; set only for Development. Off or an invisible Pooja: 404.
- **As built:** no field `areaServed`. An area that nobody serves looks like a full calendar.
- With D17 a): no sign-in. **As built:** budgets per account or address, counted in Redis for all instances; without Redis 503. Behind a load balancer its networks must be configured. Numbers: [report](PHASE-4D-IMPLEMENTATION-REPORT.md), section 3.
- The number of Pandits, times or reasons sent by a client is never used.

### 7.4 Versions and repetition

Each schedule has **one** version, `s1-…`, for hours, entries, area and Poojas together. Missing: 428. Outdated: 412, nothing is changed. A repeated `POST` therefore cannot add an entry twice, and no separate key is needed. Sending the stored values again changes nothing and creates no event.

Added in 4B: `pin_code_repeated`, `service_area_too_large`, `schedule_poojas_invalid`, `pooja_archived` (409), `schedule_entry_limit` (409) and `schedule_change_limit` (429).

New codes: `schedule_hours_invalid`, `schedule_hours_overlap`, `schedule_entry_invalid`, `schedule_time_reserved` (names the times, no customer), `pin_code_invalid`, `time_zone_unknown`, `time_not_available`.

## 8. Portal

**Administrators:** as built, a page of its own, `/pandits/{id}/availability`, linked from the page of the Pandit. Eight parts would have made that page too long.

| Part | Content |
|---|---|
| Weekly hours | Seven days, periods can be added and removed; "Copy to other days" |
| Exceptions | List from today on; add day off, holiday, unavailable time, special hours; cancel with confirmation |
| Service area | List of PIN codes; paste many at once |
| Poojas | Choose from the catalogue; warning if a Pooja is not published |
| Travel pause, time zone | Two fields |
| Check | Choose Pooja, PIN code and date; see times or the reason why there are none |
| History | Changes with name and time |

**Pandits:** as built, on `/partner/pandit/schedule` ("Working times"), hours and exceptions can be edited; area, Poojas and pause are shown. It must be usable on a phone 360 px wide.

Conflicts and lost answers are handled as on the pages of Phase 2 and 3. **All queries of these pages ask the server again on opening:** in Phase 3, data kept for 30 seconds led to a real defect.

## 9. Security, privacy, audit

| Topic | Rule |
|---|---|
| Who decides | The server. Identity comes only from the token |
| Self-service boundary | Separate request types: a Pandit cannot even send area, Poojas, pause or time zone |
| Audit | `pandit.schedule.*` in `admin_audit_events`, in the transaction of the change, also for refusals. Actor is the administrator or the Pandit |
| History | `pandit_schedule_events` with action, kind of actor and a short summary such as the new hours. The summary is for display and can be shortened. The **complete** PIN codes and Poojas before and after are in the audit record |
| Hidden from Pandits | Notes, reasons and checks of the verification, as today. Changes by Dharma appear as "Dharma", without a name |
| Movement of a person | Hours and area say when somebody is away from home. Only administrators and this Pandit read them |

## 10. Tests

| Kind | Content |
|---|---|
| Unit | Hours, gaps, midnight, each kind of entry, order of rules, change of clocks, notice, window, pause, *n* of *m* Pandits. The fast calculation is compared with a simple slow one on random schedules |
| MySQL | Constraints; migration up, down, up; rights; the key without help of the program |
| Simultaneous | 20 for one time; sets of Pandits in any order; day off, change of area and loss of verification against a reservation |
| API | Every endpoint with every kind of account; another Pandit; versions; switch; no private field in any answer |
| Architecture | Module boundaries; `booking_slots` is never read; no controller reserves; one place decides who is considered |
| Portal | All parts for administrators and Pandits; a test with the real cache settings |
| Browser | Complete way with the real Admin API on desktop and phone |
| Planted faults | At least: missing lock, missing pause, wrong *n*, unverified Pandit counted, entry ignored, other Pandit's schedule changeable |
| Regression | All suites, including Food and Pooja Samagri, with unchanged assertions |

## 11. Not included

Booking, acceptance, expiry, payment, messages, mobile app, profiles for customers (N9), ratings, distances, repeating exceptions, calendars of other providers, organisations with several Pandits.
