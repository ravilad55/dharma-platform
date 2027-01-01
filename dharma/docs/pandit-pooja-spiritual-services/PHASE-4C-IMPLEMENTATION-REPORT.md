# Schedule and availability of Pandits in the portal (Phase 4C): implementation and test report

**Date:** 2027-01-01. **Status:** **accepted by the product owner** and committed locally as `3aba762`, together with the correction in section 2. Base: commit `b900716` (Phase 4B). The text below describes the state at the handover.
Decisions: [register](PHASE-4-DECISION-REGISTER.md), section 0. Design: [technical design](PHASE-4-TECHNICAL-DESIGN.md), sections 7 to 9.

## 1. In short

- Administrators manage hours, exceptions, PIN codes, Poojas, time zone and travel pause of a Pandit on **one page**, check free times and read the history.
- Pandits manage their **own** hours and exceptions, also on a phone 360 px wide.
- The history of Phase 4B did not keep complete PIN-code lists. **This is corrected:** the full lists before and after each change are now recorded and can be read.
- No migration, no new package, nothing for customers, no booking.

## 2. Correction of Phase 4B: complete lists in the history

| | Before | Now |
|---|---|---|
| History entry | About the first 55 PIN codes and a number | The same short text, marked as shortened on the page |
| Audit record | Cut after 500 characters | **Every PIN code and Pooja before and after**, with the number of items as a check |
| Reading it | Not possible | One new endpoint for administrators, and "Show the full lists" on the page |

- The lists are in the existing audit table `admin_audit_events`, saved in the same transaction as the change. The program cannot change or delete these records.
- A long list is spread over several values of the record. If a part were missing, the answer would say that no full list exists. It never shows part of a list as the whole.
- Tested with 200 codes replaced by 200 others and then by none, and with 60 Poojas.
- **Complete lists exist only for changes made after this correction.** Phase 4B never ran in Development or Production, so nothing was lost there.
- Commit `b900716` does not contain this correction. It is part of the uncommitted changes.

## 3. Screens

| Page | Who | Content |
|---|---|---|
| `/pandits` and the page of a Pandit (existing) | Administrators | Search and choose; new link "Availability" |
| `/pandits/{id}/availability` | Administrators | The eight parts below |
| `/partner/pandit/schedule`, menu "Working times" | Pandits | Own hours, calendar and exceptions; overview, PIN codes and Poojas to read only |

| Part | What it does |
|---|---|
| Overview | Status, verification, time zone, pause, numbers, last change |
| Weekly hours | Up to six periods a day; copy one day to all; overlaps are explained before sending |
| Calendar and exceptions | Month with the words "Work", "Off", "Less" and "Extra"; add and cancel; the effect is shown before saving |
| Time zone and travel pause | Administrators only; warns that the hours keep their clock times |
| Service area | Up to 200 PIN codes, paste many at once; wrong and repeated ones are named |
| Poojas | Search in the catalogue; unpublished ones are marked as giving no times yet |
| Check free times | Times of one day, or every reason why there are none. It books and holds nothing |
| History | Who, when, what; state before and after; full lists on request |

**Long lists** show the first 24 items, the full number, a search and "Show all". Taking away PIN codes or Poojas needs a confirmation.

## 4. Routes, rights and endpoints

| | Administrator | Pandit | Shop or food partner | Not signed in |
|---|---|---|---|---|
| Page for administrators | Yes | Refused | Refused | To sign-in |
| Page for Pandits | Refused | Own schedule only; the address holds no id | Refused | To sign-in |

The server decides in every case; the pages only hide what would be refused.

| Endpoint, below `/api/v1` | Used by |
|---|---|
| `GET /admin/pandits/{id}/schedule` and the changes `settings`, `weekly-hours`, `entries`, `entries/{entryId}/cancel`, `service-area`, `poojas` | Administrators |
| `GET …/schedule/check`, `GET …/schedule/history` | Administrators |
| **`GET …/schedule/history/{scheduleVersion}` (new)** | Administrators. The full lists of one change; 404 `schedule_change_not_found` |
| `GET /partner/pandits/{id}/schedule`, `PUT …/weekly-hours`, `POST …/entries`, `POST …/entries/{entryId}/cancel` | The Pandit |
| Existing lists of Pandits, Poojas and accounts | Names and search |

The contracts of the existing endpoints are unchanged.

## 5. When two people change the same schedule

The server refuses a change that is based on an old state. The page then explains it, sends nothing more and offers "Show the latest". Nothing is overwritten. What was typed in this window is lost and must be entered again.

If a change touches a confirmed ceremony, the page names the times. This can only occur for real from Phase 5 on; until then there are no bookings.

## 6. Browser check

Real Admin API on the isolated test database, built portal, Chrome, invented people. **All 70 checks passed.**

| Journey | Result |
|---|---|
| Administrator: hours, pause, 200 PIN codes stored, shown and replaced, full lists of 200 before and after, Poojas | Passed |
| Administrator: check of free times, compared with the answer of the server | Passed |
| Pandit at 360 px: edits hours, adds a day off, reads area and Poojas | Passed |
| Two administrators at once: conflict explained, the other change kept | Passed |
| Pandit asks for the schedule of another Pandit | 404, as for an unknown one |
| Pandit asks for functions of administrators, through both parts of the API | 403 or not available; nothing changed |
| Shop owner and visitor | Refused; visitor to sign-in, 401 |
| Unexpected messages of the browser | None |

After this run two sentences about shortened summaries were reworded. The portal tests cover them; the browser check was not repeated.

## 7. Accessibility and small screens

- Checked at 1,360, 820 and 360 px: no sideways scrolling, dialogs fit the phone.
- Every field has a label. States are written in words, never by colour alone. Errors are announced. Escape closes a dialog and the focus returns to its button.
- **Not done:** a check with a screen reader, an automatic accessibility scanner, a real phone, or browsers other than Chrome.

## 8. Test results

First complete run, 2027-01-01, 13:20 to 13:47. The final run of the Admin API suite is in section 12.

| Suite | Passed | Phase 4B | Failed | Skipped |
|---|---|---|---|---|
| Backend build, complete | 0 warnings | – | 0 errors | – |
| Unit | 1,498 | 1,490 | 0 | 0 |
| Architecture | 108 | 108 | 0 | 0 |
| Migration safety | 76 | 76 | 0 | 0 |
| Integration | 258 | 258 | 0 | 0 |
| Admin API, complete run | 1,414 | 1,414 | **1, corrected, see below** | 1 |
| Portal, with type, lint and format check | 1,136 | 1,071 | 0 | 0 |
| Mobile app | 751 | 751 | 0 | 0 |

**The one failure:** `AdminEndpointPolicyTests.EveryAdminOnlyEndpoint_RefusesShopOwners_EvenWithForgedAdminClaims`. This test calls every endpoint for administrators with an invented id in each place of the address. The new endpoint expects a number there, so the address did not match and the answer was 404 instead of 403. The protection itself was not broken. The test now fills in a number; its assertion is unchanged, and the new endpoint answers 403. Afterwards this test class and all tests for schedules and availability passed (45 of 45). The complete Admin API suite was repeated later, see section 12.


- **Environment:** only the isolated test server `127.0.0.1:3307` with disposable databases.
- **Skipped, as before:** `DevDataCopyMigrationMySqlTests.ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections`. It needs a copy of the Development data.
- **Planted faults** were not run for 4C.

**Existing tests changed:** the exact menu of a Pandit now contains "Working times" (`partnerSignIn.test.tsx`), the list of endpoints has one more (`PanditScheduleApiMySqlTests.cs`), and the helper in `AdminEndpointPolicyTests.cs` fills in a number, see above. No other assertion was changed.

## 9. Known limitations

1. The history answer holds all changes of a Pandit at once; only the page shows them in portions. With many changes the server should deliver pages.
2. Names in the history come from the first 100 accounts. Others appear as an id.
3. Poojas in old changes appear with their present name.
4. The limits in the pages are copies of the rules of the server. If a rule changes, both must change. The server decides.
5. The production build of the portal warns about a file larger than 500 kB. Whether this is older was not examined.

## 10. Database and Git

- **No migration is needed.** The 33 existing migrations are unchanged, checked by checksum.
- Development and Production were not touched. Before the program starts in an environment, the order of the [report on 4B](PHASE-4B-IMPLEMENTATION-REPORT.md), section 4, still applies.
- All changes are uncommitted and not staged. Both stashes are unchanged.

## 11. Not implemented

| Missing | Planned for |
|---|---|
| Endpoints and pages for customers, use without sign-in | 4D |
| Bookings, holding times, assigning Pandits, cancelling, moving, payment, messages | Phase 5 or later |
| 24 hours to 90 days as a rule for bookings | Phase 5. The check of free times already applies it, as decided for 4B |

**4D and Phase 5 were not started. Phase 4 as a whole is not complete.**

## 12. Final verification of the Admin API suite

Ordered by the product owner, because the suite had not been repeated after the correction of the test helper. Run on 2027-01-01 on the unchanged state for review, based on `b900716`.

Commands, in `dharma/backend`, with `DHARMA_TEST_MYSQL` and `DHARMA_TEST_REDIS` set to the isolated test servers (`127.0.0.1:3307` and `127.0.0.1:6380`):

```text
dotnet build Dharma.sln --no-incremental --nologo
dotnet test tests/Dharma.Admin.Api.Tests --no-build --nologo --logger "trx;LogFileName=<result file>"
```

There was no filter, so every test of the project was included.

| | Result |
|---|---|
| Build | 0 warnings, 0 errors |
| Tests | 14:30 to 14:58, 27 min 38 s, completed |
| **Passed** | **1,415** |
| **Failed** | **0** |
| **Skipped** | **1** |
| Total | 1,416 |

- **The complete suite passed after the correction.**
- **The corrected helper was included:** the solution was rebuilt completely after the change, and the result file lists `EveryAdminOnlyEndpoint_RefusesShopOwners_EvenWithForgedAdminClaims` as passed, as well as all other tests of `AdminEndpointPolicyTests`.
- **Skipped** is the same test as before, `ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections`. The only warning in the result file is the notice about this skipped test.
- No code was changed during this verification. Checksums of all changed files were the same before and after the run.
- The other suites and the browser check were not repeated. Their results in sections 6 and 8 are from the earlier runs.
- No disposable database of this run is left over. Development and Production were not touched.
