# Area, Poojas and free times of Pandits (Phase 4B): implementation and test report

**Date:** 2026-12-31. **Status:** functionally accepted; committed on 2027-01-01 as `b900716` and on the remote branch. Backend only. Base: commit `21fb486`.
**Corrected on 2027-01-01, not yet committed:** the audit now keeps the complete lists, see section 5.
Decisions: [register](PHASE-4-DECISION-REGISTER.md), section 0. Design: [technical design](PHASE-4-TECHNICAL-DESIGN.md), sections 4, 5 and 7.1.

## 1. In short

- Administrators record **where** a Pandit comes to (PIN codes) and **which Poojas** the Pandit performs.
- The server calculates **free times**: a time counts only if as many suitable Pandits are free as the Pooja needs.
- Administrators can **check** one Pandit: the free times of a day, or every reason why there are none.
- Exceptions, and the number of changes a Pandit can make per day, now have limits.
- Backend only. There are no pages yet (4C) and nothing for customers (4D).

**One limit to know:** there are no bookings before Phase 5. The calculation leaves out the time of confirmed ceremonies, but this was tested with simulated ceremonies only. In the running program that list is still empty.

## 2. Rules

| Topic | Rule |
|---|---|
| Who counts | Provider active, verified, linked active account, performs the Pooja, serves the PIN code. The existing rule (`PanditReadiness`) is called, not copied |
| Which Pooja | Only one that customers can see. Duration and number of Pandits come from its released revision |
| Starts | Every 30 minutes, from 24 hours to 90 days ahead |
| Free | The whole ceremony lies in the working time, and the Pandit's own pause lies before and after every other ceremony |
| Several Pandits | All must be free at the same time |
| Period of one request | At most 31 days |
| Day | The day at the place of the ceremony, `Asia/Kolkata` |
| Promise | None. Phase 5 must check a time again before it confirms it |

The complete calculation with its edge cases (midnight, change of clocks, contradicting exceptions, simultaneous changes) is in the technical design, section 5.1.

**Limits, as decided:**

| What | Limit | Answer |
|---|---|---|
| Days off and holidays together | 60 at the same time | 409 `schedule_entry_limit` |
| Unavailable periods; special hours | 200 each | 409 `schedule_entry_limit` |
| Changes by the Pandit | 200 per calendar day | 429 `schedule_change_limit` |
| PIN codes; Poojas | 200 each | 400 |

Exceptions that are over or cancelled do not count. These two refusals are not written to the audit, because the audit can never be cleared and the limits exist to keep such tables small.

## 3. API

New, administrators only, below `/api/v1/admin/pandits/{panditId}/schedule`:

| Method and path | Purpose |
|---|---|
| `PUT /service-area` | All PIN codes: `{ "postalCodes": ["411001"] }` |
| `PUT /poojas` | All Poojas: `{ "poojaIds": ["…"] }` |
| `GET /check?poojaId=&postalCode=&date=` | Free times of this Pandit on this day, or `missing` |

- `GET /schedule`, for administrators and the Pandit, has two more fields: `serviceArea` and `poojas` (id, name, published or not). **All earlier fields are unchanged.**
- Area and Poojas share the version `s1-…` with the hours. Sending the stored values again changes nothing.
- Codes in `missing`: `provider_inactive`, `not_verified`, `no_active_member`, `pooja_not_published`, `pooja_not_performed`, `pin_code_not_served`, `outside_booking_window`, `no_working_time`, `working_time_too_short`, `time_reserved`.
- New refusals: `pin_code_invalid`, `pin_code_repeated`, `service_area_too_large`, `schedule_poojas_invalid` (400), `pooja_not_found` (404), `pooja_archived` (409).
- **Added on 2027-01-01:** `GET /history/{scheduleVersion}` returns the complete lists of PIN codes or Poojas before and after one change. Administrators only.
- The calculation for several Pandits has **no endpoint**. It waits for 4D.

## 4. Database

Migration `20261231135538_AddPanditServicesAndAreas`, the 33rd:

| Change | Content |
|---|---|
| New table `pandit_service_areas` | Pandit, PIN code, who, when |
| New table `pandit_poojas` | Pandit, Pooja, active or not, who, when. Rows are never deleted |
| History `pandit_schedule_events` | Two rules also allow the new kinds of changes, for administrators only. No column and no row changes |

- Tested on the isolated test server only: forwards, back and forwards again on existing 4A data. **Not applied to Development or Production.**
- Going back is refused as soon as an area, a Pooja or one of the new history entries exists.
- `runtime-user-grants.sql` needed no change: the new tables are ordinary ones, and the history stays append-only. Both are tested with a throwaway account.
- **Before the program is started in an environment:** migration, then rights script, then program. Each needs separate approval.

## 5. Security

| Who | Result |
|---|---|
| Not signed in, or a customer | 401 |
| Shop partner or Pandit on the new endpoints | 403 |
| Pandit on the own schedule | Reads area and Poojas, cannot change them. Extra fields in a request have no effect |
| Another Pandit's schedule | 404, as for an unknown one (from 4A, tested again) |
| Customers | No endpoint. The prepared answer contains no Pandit, number or reason |

Every change of area and Poojas is in the audit and the history.

**Correction of 2027-01-01.** The verification showed that long lists were cut: the history named about the first 55 PIN codes, and the audit cut its text after 500 characters. The full lists could not be recovered. Now:

- The audit record of each change holds **every PIN code and Pooja before and after**, saved in the same transaction. The program cannot change or delete it.
- The history entry keeps a short text for display only.
- No migration was needed. Lists are complete for changes made from this correction on.
- New tests: 200 codes replaced by 200 others and then by none, 60 Poojas, refused access for others, and the way of storing long lists. Results: [report on 4C](PHASE-4C-IMPLEMENTATION-REPORT.md), section 8.

**Simultaneous use:**

| Case | Result |
|---|---|
| Three changes with the same version | Exactly one wins |
| Area and hours change while a calculation runs | The answer shows one moment, never a mixture |
| 8 readers during 75 changes | Over 1,600 answers, each one a state that really existed; no error |

## 6. Speed

450 Pandits, 50 of them in the PIN code, each with two periods a day, 40 exceptions and 60 simulated ceremonies. Without HTTP. Median of 7 on the test machine, while other tests were running:

| Request | Measured | Goal |
|---|---|---|
| 1 day | 171 ms | 500 ms |
| 31 days | 308 ms | 1,000 ms |

The simulated ceremonies come from memory. Phase 5 must measure again with real bookings.

## 7. Tests

State of 2026-12-31, before the correction in section 5.

| Suite | Passed | Phase 4A | Failed | Skipped |
|---|---|---|---|---|
| Backend build, complete | 0 warnings | – | 0 errors | – |
| Unit | 1,490 | 1,473 | 0 | 0 |
| Architecture | 108 | 107 | 0 | 0 |
| Migration safety | 76 | 76 | 0 | 0 |
| Integration | 258 | 258 | 0 | 0 |
| Admin API | 1,414 | 1,392 | 0 | 1 |
| **Backend together** | **3,346** | 3,306 | 0 | 1 |
| Portal, with lint and format check | 1,071 | 1,071 | 0 | 0 |
| Mobile app | 751 | 751 | 0 | 0 |

- **Environment:** only the isolated test server `127.0.0.1:3307` with disposable `dharma_it_*` databases and invented people. None of them is left over.
- **Skipped, as before:** `DevDataCopyMigrationMySqlTests.ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections`. It needs a copy of the Development data.
- **During development** some new tests failed, because their expectations were wrong. Example: a revoked verification leaves the provider active. The program was right; the expectations were corrected.
- The portal and the app were not changed; their suites ran as a regression check. The production build of the portal was not repeated. There were no browser tests, because 4B has no pages.

**New tests:** the calculation, compared with a slow, simple one on 250 random situations with four Pandits each; notice and window to the second; change of clocks; Pandits in another time zone; every single reason why a Pandit does not count; all limits; migration, constraints and rights; every endpoint with every kind of account.

**Planted faults:** 20 mistakes were built into a copy outside the repository, among them a missing pause, a wrong number of Pandits, an unverified Pandit counted, a missing lock and a missing snapshot. **All 20 were caught.**

**Existing tests changed:**

| Files | Change |
|---|---|
| `ApiStartupMySqlTests` | One more migration: 33 and 19 instead of 32 and 18 |
| `PanditScheduleSchemaMySqlTests` | "Newest migration" became "follows its predecessor" |
| `PanditScheduleApiMySqlTests` | Two more fields and three more endpoints in lists |
| `PanditScheduleAccessTests`, `PoojaCatalogueAccessTests`, `FoodPartnerAccessTests` | New classes and tables in lists; the schedule store may also delete PIN codes |
| `PanditScheduleConcurrencyMySqlTests`, `PanditProviderConcurrencyMySqlTests`, `PoojaCatalogueConcurrencyMySqlTests` | New services registered; simulated ceremonies for several Pandits at once |

## 8. Changed files

| Part | Files |
|---|---|
| Rules | `PanditServices.cs`, `PanditAvailability.cs` (new); `PanditSchedule.cs` |
| Application | `PanditAvailabilityService.cs` (new); schedule, provider and Pooja contracts, stores and `PanditScheduleService.cs` |
| Database | Migration (new) with snapshot; `PanditScheduleModel.cs`, `DharmaDbContext.cs`, four stores and readers, `EfPanditTransactions.cs`, `DependencyInjection.cs` |
| Admin API | `AdminPanditScheduleController.cs`, `PartnerPanditScheduleController.cs`, `PanditScheduleModels.cs` |
| Tests | Four new files, nine changed ones |
| Documents | This report, the four Phase 4 documents and the general register |

## 9. Not changed

- Development and Production databases, their settings and permissions; cloud resources.
- `booking_slots`, Food, Pooja Samagri, portal, mobile app.
- All earlier migrations, checked by checksum.
- No package was added.

## 10. Not implemented

| Missing | Planned for |
|---|---|
| Pages for administrators and Pandits | 4C, implemented since, see its [report](PHASE-4C-IMPLEMENTATION-REPORT.md) |
| Endpoints for customers, use without sign-in, request limits, switch for Production | 4D |
| Bookings, holding times, assigning Pandits, cancelling, moving, payment | Phase 5 or later |

**Phase 4 as a whole is not complete.** 4D is not authorised.

## 11. For Phase 5

1. The binding requirement of 4A is unchanged ([report on 4A](PHASE-4A-IMPLEMENTATION-REPORT.md), section 9). Simulated ceremonies prove no real booking.
2. `IPanditReservedTimes` now serves schedule changes **and** the calculation. It asks for several Pandits at once and must use the database context of its caller.
3. A confirmation must calculate the time again under the lock of each Pandit.
4. A booking stays when its PIN code or Pooja is taken away. Administrators must be able to see such bookings.
5. If a booking stores its own pause, the calculation must use that one instead of the present pause of the Pandit.

## 12. Open points

1. No real Pandit should be entered before the legal question A4 is answered.
2. Still not corrected, because it is older and does not belong here: two older test classes share phone numbers, so a sign-in can fail by chance (report on 4A, section 6).
