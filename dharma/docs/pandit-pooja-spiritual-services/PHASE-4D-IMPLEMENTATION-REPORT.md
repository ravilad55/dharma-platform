# Public Pooja catalogue and free times (Phase 4D): implementation and test report

**Date:** 2027-01-01. **Status:** **accepted by the product owner** on condition of a green complete Admin API run. That run was green (section 7). Backend only, committed locally as `feat: expose public Pooja availability`. Base: local commit `3aba762` (Phase 4C).
Decisions: [register](PHASE-4-DECISION-REGISTER.md), section 0 (D17, N3, N9). Design: [technical design](PHASE-4-TECHNICAL-DESIGN.md), section 7.3.

## 1. In short

- Everybody can read the published Poojas and their free dates and times **without signing in**.
- An answer never says who is free, how many are, or why there is no time.
- Requests are limited per caller, **counted in Redis for all instances together**.
- A new switch keeps the free times **off in Production**, and wherever it is not exactly `true`.
- Nothing is booked or held. No migration, no new package, no change to portal or app.

## 2. Endpoints

All below `/api/v1/poojas` in `Dharma.Api`, `GET` only, no sign-in.

| Path | Answer | New |
|---|---|---|
| `/categories`, `/`, `/{id}` | Published catalogue, content as in Phase 3 | Only that no sign-in is needed |
| `/{id}/availability/dates?postalCode=&from=&to=` | `revisionId`, `timeZone`, `dates` | Yes |
| `/{id}/availability/times?postalCode=&date=` | `revisionId`, `timeZone`, `times` with `startsAt` and `endsAt` | Yes |

```json
{ "revisionId": "…", "timeZone": "Asia/Kolkata",
  "times": [{ "startsAt": "2027-03-01T09:00:00+05:30", "endsAt": "2027-03-01T11:00:00+05:30" }] }
```

- The calculation is the one of Phase 4B, unchanged: 30-minute starts, 24 hours to 90 days ahead, at most 31 days per request, as many free Pandits at once as the Pooja needs.
- No time is an empty list. **An area that nobody serves looks exactly like a full calendar.** The design had a field `areaServed`. It was left out, because the order allows no reasons in public answers. Accepted.
- Free times are never cached (`no-store`).

| Code | Status | When |
|---|---|---|
| `pin_code_invalid`, `date_invalid`, `date_range_invalid` | 400 | Wrong input |
| `pooja_not_found` | 404 | Not published, whatever the reason |
| `availability_not_offered` | 404 | The switch is off |
| `too_many_requests` | 429 | Limit reached. `Retry-After` says how long to wait |
| `temporarily_unavailable` | 503 | Requests cannot be counted. `Retry-After`: 10 seconds |

## 3. Limits

| Setting below `PublicPoojas` | Default | Protects against |
|---|---|---|
| `CatalogueRequestsPerMinute` | 120 | Copying the catalogue |
| `AvailabilityRequestsPerMinute` | 60 | Too many questions |
| `AvailabilityDaysPerHour` | 3,000 | Many long periods: 31 days cost 31 |
| `PostalCodesPerHour` | 30 different ones | Trying out PIN codes |
| `ConcurrentAvailabilityRequests`, `WaitingAvailabilityRequests` | 20, 40 per instance | Overload of the database |

**The numbers were proposals and are accepted;** there is no data about real use yet. They can be changed without a new version.

- **Who is counted:** the account if a valid customer token is sent, otherwise the address of the connection. For IPv6 the whole /64 counts as one. A device id or any other statement of the client plays no part.
- **Counting:** one script in Redis checks and takes all budgets of a request together. A refused request costs nothing. Callers and PIN codes are stored only as hashes and for at most one hour.
- **Without Redis** all five endpoints answer 503. They never run without a limit. After a failure Redis is asked again only every 5 seconds, so requests do not pile up.
- **Wrong numbers** in the settings stop the program at its start.

**Needed before Production:** behind a load balancer all visitors have the address of the load balancer and would share one budget. `PublicPoojas:TrustedProxies` must name its networks; only then is `X-Forwarded-For` believed. This affects the public Poojas only. The open blocker B2 of the sign-in ([23](../architecture/23-api-hosts-deployment.md)) is unchanged.

## 4. Switch

| `PanditAvailability:Enabled` | Free times |
|---|---|
| `true` | On, if the catalogue is on as well |
| `false`, missing, empty, mistyped | **Off**, in every environment |

- On only in `appsettings.Development.json`. Tests turn it on themselves. Nothing was set for Production.
- It is checked on the server before anything else is read.
- The catalogue keeps its own switch of Phase 3, `PoojaCatalogue:Enabled`, which is also off in Production.

## 5. Security

| Tested with | Result |
|---|---|
| Visitor, customer, Pandit, shop owner, administrator, invalid token | All get the same public answer |
| Names, ids and accounts of Pandits, reasons, notes, approval data | In no answer |
| Drafts, unpublished Poojas | 404, without a reason |
| `POST`, `PUT`, `DELETE` | 405; the number of rows in every table stays the same |
| Old Pandit endpoints, addresses, carts, orders, account | Still 401 without a sign-in |
| Endpoints of administrators and partners | Still 401 without a sign-in |
| PIN codes in the log of the program | None, also for refusals and failures |

**For the hosting:** the PIN code is in the address of the request. `Microsoft.AspNetCore` must stay at `Warning`, and load balancers must not log query strings (L3 in [31](../architecture/31-food-catalogue.md)).

## 6. Speed

Over HTTP with Redis and MySQL, 40 Pandits in the PIN code, 3 needed. Median of 15 on the test machine:

| Request | Measured | Goal |
|---|---|---|
| 1 day | 29 ms | 500 ms |
| 31 days | 31 ms | 1,000 ms |
| Catalogue | 17 ms | – |

There are no real bookings yet. Phase 5 must measure again with them.

## 7. Tests

Run on 2027-01-01 against the isolated Test servers only.

**Final gate, green.** Alone on the computer, on mains power, from `dharma/backend`:

```text
dotnet build Dharma.sln --no-incremental --nologo
dotnet test tests/Dharma.Admin.Api.Tests --no-build --nologo --logger "trx;LogFileName=phase4d-admin-final.trx"
```

Rebuild: 0 warnings, 0 errors. **Admin API: 1,430 passed, 0 failed, 1 skipped, 20 min 13 s.** No code and no time limit was changed between the earlier run and this one.

**Earlier run of all suites,** rebuild also without warnings or errors:

| Suite | Passed | Failed | Skipped | 4C |
|---|---|---|---|---|
| Unit | 1,498 | 0 | 0 | 1,498 |
| Architecture | 109 | 0 | 0 | 108 |
| Integration | 279 | 0 | 0 | 258 |
| Migration safety | 76 | 0 | 0 | 76 |
| Admin API, complete | 1,429 | **1** | 1 | 1,415, 0 failed, 1 skipped |
| Portal | 1,136 | 0 | 0 | 1,136 |
| App | 751 | 0 | 0 | 751 |

- **The earlier Admin API run was not green.** `FoodCatalogueMySqlTests.TheNumberOfQueries_DoesNotGrowWithTheOutlets_AndNothingIsWrittenOrLocked` reached the 30-second limit of the database while it was still preparing its data (about 200,000 rows). 4D does not change the code of the restaurants. Alone, the test passed three times out of three. The cause is not proven. The computer was running on battery, and the whole suite took 38 minutes; the final run on mains power took 20. The test stays sensitive to a slow computer.
- **Skipped:** `DevDataCopyMigrationMySqlTests.ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections`. It was skipped in 4C as well.
- **One timing test of 4D is sensitive to load.** `WithoutRedis_EverythingIsRefusedQuickly_AndNothingIsUnlimited` allows 5 seconds for 50 refusals. It failed once on unchanged code while the portal tests ran at the same time. The message of that run was not kept, so load is the likely cause, not a proven one. It passed in the complete run and then three times out of three alone.
- **Planted faults: all 14 were caught,** each in a copy of the code. Two needed a second attempt: "switch ignored" did not compile at first, and "no Redis means no limit" was first reported only by the timing test above. Repeated without other load, that test fails because the requests are answered instead of refused.

**A fault found by the new tests:** 40 simultaneous first requests to freshly started instances were all refused with 503, because each waited for its own connection to Redis. Now they share one attempt.

**Existing tests changed,** because D17 removes the sign-in:

| Test | Change |
|---|---|
| `PoojaCatalogueApiMySqlTests` | Two places expected 401 without a customer token; now the catalogue answers |
| `PoojaCatalogueAccessTests`, `PanditScheduleAccessTests`, `PanditProviderAccessTests` | The public endpoint in lists; new rules for switch, limits and content |
| `TwoHosts` | Hosts with settings of their own |

There was no browser check: 4D has no pages. All requests in the tests go over HTTP through the real program.

## 8. Known limitations

1. Many phones of one mobile network can share an address. They then share a budget until they sign in. The limits are generous for this reason; watch the 429 answers in the pilot.
2. Somebody with many addresses gets many budgets. The limit per instance protects the database, but it does not stop slow copying.
3. Somebody who asks often enough can conclude when an area has no free Pandit. Names and numbers stay hidden. This was known with D17.
4. If Redis fails, the catalogue is not available either.
5. The budget is for fixed periods: around the change of a period, twice the number is possible for a short time.

## 9. Database and Git

- **No migration.** Development and Production were not touched.
- Phase 4C was committed locally as `3aba762`, 45 files, and not pushed. Phase 4D is a commit of its own, also not pushed. The documents of Phase 5 are not part of it. Both stashes are unchanged.

## 10. Not implemented

Booking, holding times, app screens, payment, messages. Phase 5 is separate: its [decisions](PHASE-5-DECISION-REGISTER.md) and [design](PHASE-5-BOOKING-TECHNICAL-DESIGN.md).
