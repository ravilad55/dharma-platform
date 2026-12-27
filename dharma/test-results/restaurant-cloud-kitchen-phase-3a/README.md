# Step 3A: public read-only API for restaurants, cloud kitchens and menus

27 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits your review.** Steps 3B to 3E have not been started.

## 1. Summary

- **Four new addresses in `Dharma.Api`**, all for reading and without sign-in: list, outlet, menu, dish.
- **Only outlets with a valid, verified FSSAI licence are public**, as you decided. Hidden outlets answer exactly like unknown ones.
- **No migration, no new package, no change in the app or the portal.** Food tables, partner functions and Pooja Samagri work as before.
- **Tests:** 2,616 backend tests passed, 0 failed, 1 skipped as before. The largest suite had to be repeated, because the computer went into standby during its first run (section 6).

## 2. Your decisions and how they are met

| Decision | Result |
|---|---|
| Routes `/api/v1/food/outlets` | Yes |
| Anonymous, read-only | Only `GET`; a test lists every food route of the customer API |
| Approved business, active outlet | Yes, on every path |
| Only valid, verified licences | Yes. The licence is checked at every request, so it ends at midnight where the outlet is |
| Published menus only | Yes, and only active categories and dishes |
| Public-safe answers | A test holds the complete list of field names; any new field fails it |
| Search, filters, pages, caching | Yes, section 3 and 5 |
| No phone, no address of a cloud kitchen | Not sent, and not read from the database |
| No internal notes, members, administrative data | Not sent. A closure is shown without the partner's reason |
| No pictures | No picture field, address or endpoint |
| No statement about a PIN code | Delivery is at most `area_unconfirmed`. A `pin` in the request changes nothing |
| App code untouched | Yes |

## 3. Endpoints

| `GET /api/v1/food/outlets…` | Purpose | Errors |
|---|---|---|
| (list) | `search`, `kind`, `service` (repeatable), `openNow`, `page`, `pageSize` (at most 50) | 400, 429 |
| `/{outletId}` | Outlet with hours, services, public address, licence number | 404, 429 |
| `/{outletId}/menu` | Menu with prices in paise and sizes | 404, 429 |
| `/{outletId}/menu/items/{itemId}` | Dish with sizes and add-ons | 404, 429 |

Order of the list: outlets that take orders now, then other open ones, then the rest, each by name. All rules and codes: `docs/architecture/31-food-catalogue.md`.

## 4. Points to know for your review

1. **An accepted rule stays, a stricter one is added.** `IsDiscoverable` from Phase 1 still admits expired licences. The public list uses a new, separate rule, so your decision can be changed later in one place.
2. **A published menu without any active dish hides the outlet.** Your order did not cover this case. I treated it like a menu that is not published, because publishing itself needs an active dish.
3. **`area_unconfirmed` is a new code**, not in the design. It says that the outlet offers delivery now, but nobody knows where. Step 3B replaces it.
4. **Dish details are nested:** `{ outletId, categoryId, currency, dish, addOnGroups }`. The example in the design was flat.
5. **Free text is passed on as written.** If a cloud kitchen writes its street or phone number into its name or description, customers see it. A hint in the portal or a check by administrators could prevent that; neither is built.
6. **A change needs up to 30 seconds on the server**, and up to 30 more on a phone that already has the list or the outlet.

## 5. Speed and protection

| Topic | Result |
|---|---|
| Queries for the list | 3, the same for 12 and for 1,011 outlets |
| Reading 1,011 outlets from the database | About 0.2 seconds, at most once in 30 seconds per process |
| A filtered list over 1,011 kept outlets | About 10 ms (median of 20) |
| Largest allowed menu (500 dishes, two sizes each, invented texts) | 238 KB, compressed 60 to 64 KB. The design aimed at less than 100 KB |
| Requests at once | 100, and 200 waiting; then 429. Only for food |
| Limit per address | **Not built on purpose.** It needs the trusted proxy first |

All values are from the test computer, not from a production server.

## 6. Tests

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 1,203 | 0 | 0 |
| Architecture | 60 | 0 | 0 |
| Admin API, including the new catalogue tests | 1,063 | 0 | 1 |
| Integration (customer API, Pooja Samagri) | 214 | 0 | 0 |
| Migration safety | 76 | 0 | 0 |
| **Total** | **2,616** | **0** | **1** |

The build has no warnings and no errors. The skipped test needs a copy of the development database and was skipped before too. App and portal tests were not run, because their code did not change.

**The Admin API suite ran twice.** In the first run 6 of 1,064 tests failed with timeouts. Windows logged standby from 19:34:45 to 19:38:52, in the middle of that run. I repeated the whole suite with standby prevented: no failure. Both logs are
in `evidence/` (`admin-api-interrupted-by-standby.txt`, `admin-api.txt`).

New tests: 20 for the rules, 1 for the architecture, 33 for the API, the database and the copies in memory.

**Do the tests notice mistakes?** In a separate copy I built in eight mistakes, one after the other. Each made at least one test fail:

| Mistake | Failed tests |
|---|---|
| Expired licence ignored | 2 of 23 |
| Draft menu shown | 2 of 23 |
| Inactive dish shown | 1 of 23 |
| Address of a cloud kitchen passed on | 1 of 23 |
| Delivery shown as available | 2 of 23 |
| Request limit removed | 1 of 23 |
| Suspended business read | 1 of 6 |
| Minimum of an add-on group ignored | 1 of 6 |

**Found while testing:** the database itself refuses an active outlet without a verified licence. The test now checks this.

**One existing test file was changed on purpose:** `FoodPartnerAccessTests.cs` lists which files may use the food tables. The new reader was added, together with a new test that forbids it to write or to name
private columns.

**Not tested:** a running server over a real network, behaviour behind a proxy, and the app. `Dharma.Api` was not started in Development, as you ordered; the tests run the real application inside the test program.

## 7. Files

**New code** (`backend/src`)
- `Restaurant/Domain/PublicListing.cs`, `OutletSchedule.cs`
- `Restaurant/Application/FoodCatalogue.cs`, `FoodCatalogueContracts.cs`, `FoodCatalogueSource.cs`
- `Dharma.Infrastructure/Persistence/EfFoodCatalogueReader.cs`, `CachedFoodCatalogueSource.cs`, `ShortLivedCopies.cs`
- `Dharma.Api/Controllers/FoodOutletsController.cs`, `Dharma.Api/Food/FoodCatalogueHttp.cs`

**Changed code:** `Dharma.Api/Program.cs` (two lines and one import), `Dharma.Infrastructure/DependencyInjection.cs` (three registrations), `Restaurant/Domain/OpeningHours.cs` (one new method; nothing existing changed).

**Tests:** `FoodPublicListingTests.cs`, `FoodCatalogueApiTests.cs`, `FoodCatalogueMySqlTests.cs`, `FoodCatalogueKit.cs`, `ShortLivedCopiesTests.cs` new; `FoodPartnerAccessTests.cs` changed.

**Documents:** `docs/architecture/31-food-catalogue.md` new; `00-index.md`, `05-api-contract.md`, `23-api-hosts-deployment.md`, `30-restaurant-menus.md`, `AI_PROJECT_STATUS.md` and the status line of the Phase 3 design updated.

## 8. Confirmation

| Rule | State |
|---|---|
| Development and Production databases | Not accessed. Database tests used only the isolated server on port 3307, with databases of their own |
| Migrations | None created. None applied outside the disposable test databases |
| Azure or other costs | None |
| Git | HEAD `58c4560` as before, nothing staged, both stashes unchanged |
| App (`mobile`) and portal (`admin`) | Not changed by this step |

## 9. Still open before a launch

- The food-law adviser: licence rule, name of the seller, allergens, calories, the word "vegetarian".
- The trusted proxy, then a limit per address.
- Food tables on Development and Production: separate approval.
- Delivery areas (3B), pictures (3C), app screens (3D), final regression (3E).
