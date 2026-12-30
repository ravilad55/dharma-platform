# Phase 4B: the checkout quote

28 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits your review.** Phase 4C has not been started.

## 1. Executive summary

- **The server can now say what a food cart costs and whether it could be ordered.** It checks everything again at that moment, for delivery or takeaway.
- **A changed price needs the customer's agreement,** for exactly the quote that was shown.
- **Partners set a minimum order, a delivery fee and collection instructions** for each outlet in the portal.
- **There is still no order, no payment and no checkout screen in the app.** Those are phases 4C to 4E.
- **Pooja Samagri is unchanged.** None of its files was changed, and a complete purchase still works.
- **Tests:** 4,203 passed, 1 skipped as before. The first full run had 4 failures; §9 explains them.
- **One migration**, `AddFoodCheckout`: one new table, three new columns. Rehearsed on the isolated test server only.
- **Not ready for customers.** All nine Production blockers are still open (§14).

### Decisions for you

Your order did not settle these points. I built the first option each time.

| # | Question | Built and recommended | Alternative |
|---|---|---|---|
| 1 | How long does a quote count? | 10 minutes, never longer than the cart. Asking for a quote does not extend the cart | Another time |
| 2 | What does the minimum order apply to? | Delivery only. The dishes must reach it, without the fee | Takeaway too |
| 3 | What if a partner sets nothing? | No minimum and free delivery | Delivery only after a fee is set |
| 4 | Who changes these terms? | Owners and assigned managers. Administrators only see them, as with the PIN codes | Administrators too |
| 5 | Highest values against typing mistakes? | ₹10,000 minimum, ₹1,000 fee | Other limits |
| 6 | Does a takeaway customer see the street of a cloud kitchen in the quote? | No. The partner's instructions are shown; the street comes with the order | Show it at once |

## 2. Scope completed

| Requirement | Done |
|---|---|
| Account, cart, expiry, outlet, business, licence, hours, closures, pause | Yes |
| Way of delivery, menu, dish, size, add-ons and their limits, prices | Yes |
| Address of the customer, PIN code from the database, minimum order, fee | Yes |
| Taxes | Prices include them, as you decided (D9). No rate or split is invented; see §13 |
| Takeaway without PIN code and fee, with collection instructions | Yes |
| Itemised answer in whole paise, with expiry and warnings | Yes |
| Agreement to changed prices; old quotes cannot be used again | Yes |
| Discounts | None, not approved |

All twelve acceptance cases are tested through the real customer API on isolated MySQL:

| Case | Result |
|---|---|
| Price changes | Old quote refused; the new one names both totals and needs agreement |
| Sold-out changes | Blocked; the dish, size or add-on is named |
| Licence expiry | Blocked |
| Outlet closure | Blocked, for closures and outside the opening hours |
| Paused outlet | Blocked |
| PIN removal | Blocked, and the old quote is refused |
| Invalid way of delivery | Refused |
| Invalid address | Refused if unknown or of somebody else; blocked without a valid PIN code |
| Invalid add-ons | Blocked |
| Minimum order | Blocked one paisa below, accepted exactly at it |
| Simultaneous cart changes | The quote is always made of the newest cart |
| Quote expiry | Refused from the tenth minute, or when the cart ends |

## 3. Architecture

- The quote lives in the food module and reuses the transactions and the lock of the food cart.
- Everything is read as of one moment, never from the 30-second copies of the catalogue. The quote is saved only if the cart is still the same.
- A **fingerprint** of dishes, prices, address, fee and taxes tells whether a quote is still true.
- Taxes have one replaceable place, so that a confirmed model can be added later. A test proves that its result reaches the total.

Full design and rules: `docs/architecture/33-food-checkout.md`.

## 4. Database

Migration `20261228093727_AddFoodCheckout`:

| Change | Content |
|---|---|
| New table `food_quotes` | One row for each customer; a new quote replaces the old one. The database checks the total |
| `food_outlets` | `MinimumOrderMinor` and `DeliveryFeeMinor` (0 for existing outlets), `CollectionInstructions` (empty) |

Going back is refused as soon as a quote or a term exists. SQL: `evidence/AddFoodCheckout.sql`.

## 5. API endpoints

| Host | Endpoint |
|---|---|
| Customers | `POST /api/v1/food/checkout/quote` |
| Customers | `POST /api/v1/food/checkout/quotes/{quoteId}/confirm` |
| Partners | `PUT /api/v1/partner/food/outlets/{outletId}/order-terms` |

All answers with an outlet on the partner and administrator host now have `orderTerms`.

## 6. Screens

- **Portal:** new section "Order terms" on the outlet page, with a dialog for owners and managers.
- **App:** no change. The checkout screens belong to phase 4E.

## 7. Authorization and security

- Only signed-in customers with an active account; the customer comes from the token.
- A request has no field for an amount. Amounts that are sent anyway are ignored.
- Addresses and quotes of other customers answer like unknown ones.
- Answers are never stored by browsers or proxies.
- The checkout reads only the PIN code, country and time of change of an address, no name and no phone number.
- Changes of order terms are in the audit log, with old and new values.

## 8. and 9. Tests

| Suite | Kind | Passed | Failed | Skipped |
|---|---|---|---|---|
| Unit | Unit | 1,236 | 0 | 0 |
| Architecture | Static rules | 69 | 0 | 0 |
| Admin API and food | Real APIs, mostly on isolated MySQL | 1,144 | 0 | 1 |
| Integration | Isolated MySQL and Redis | 214 | 0 | 0 |
| Migration safety | Isolated MySQL | 76 | 0 | 0 |
| App | **Invented server answers**, no real API | 628 | 0 | 0 |
| Portal | **Invented server answers**, no real API | 836 | 0 | 0 |

- The rows "Admin API and food" and "Migration safety" are from a **second** full run. The code was the same. After it, only one test was completed (see "Planted faults"); the 15 checkout tests on MySQL then passed again.
- The skipped test needs a copy of Development data and has always been skipped.
- Type checks, lint and format: 0 errors, 2 older lint warnings in the app.
- **Commands:** `dotnet build`, `dotnet test tests/<suite> --no-build`, `npx vitest run`, `npx vite build`, `npx jest --runInBand --forceExit`, `npm run typecheck`, `npm run lint`, `npx prettier --check`.

**The four failures of the first full run**

| Test | Cause |
|---|---|
| Catalogue: number of queries with 1,000 outlets | **Proven: an older weakness of the test, not load and not this phase.** With nothing else running it failed in 4 of 5 further runs. It copies 1,000 outlets and reads them before MySQL has counted the rows; MySQL then reads whole tables. With fresh statistics the same query needs less than one second. The test is unchanged and **can fail again** |
| Pooja Samagri: accepting a new price while the cart changes (one of nine cases) | A wait for a lock ran out of time. Passed in three runs alone and in the second full run. Other work of mine ran at the same time; that this was the reason is likely, not proven |
| API start with a read-only account (two cases) | One API started instead of refusing, and one test database could not be prepared. An API that cannot read the list of migrations is meant to start, change nothing and report "not ready". Passed alone and in the second full run; the exact reason is likely, not proven |

**Existing tests that grew on purpose:** the lists of tables, addresses and buttons, the rights of the runtime account, and the number of missing migrations. One check that code and migrations fit together moved to
the test of the newest migration. The test phones of the food cart now differ between two runs at the same time.

**Planted faults.** 14 faults were built into a separate copy on purpose. 13 were noticed, one of them only in a second attempt because its test project had not been built at first. **One was missed:** without the checkout's own check for inactive accounts, no test failed, because the
sign-in already refuses such accounts. The check itself was correct. I completed the test, and the fault is now noticed.

## 10. Isolated MySQL evidence

- 15 new tests run against the server `127.0.0.1:3307`, each class on its own `dharma_it_*` database.
- **Migration rehearsal** with `dharma-migrate` on an empty database: 24 migrations, then `AddFoodCheckout` alone from the reviewed file. No existing line of the structure was removed or changed.
- A second attempt and a wrong server identity were both refused.
- The databases of this phase are removed.

## 11. Browser and emulator evidence

| Run | Server | Checks |
|---|---|---|
| Checkout quote over HTTP (no screen yet) | Real customer API, isolated MySQL | 24 of 24 |
| Browser: order terms in the portal | Real admin API, storage in memory | 12 of 12 |
| Browser: food cart | Real customer API, isolated MySQL | 50 of 50 |
| Browser: looking around in food | Real customer API, isolated MySQL | 54 of 54 |
| Browser: Pooja Samagri purchase | Real customer API, isolated MySQL | 20 of 20 |

**The Android emulator was not used,** because no file of the app has changed since phase 4A. Screens: `evidence/screens/`.

## 12. Pooja Samagri regression

- No file of its cart, checkout, orders, stock or screens was changed.
- Purchase from the product to the order history: 20 of 20 in the browser.
- A food quote leaves its cart, orders and stock as they were.
- Shared files that were touched: registration of services, database model, and the error texts of the portal. Only food was added.

## 13. Known limitations

- **Tax advice is outstanding.** Needed: whether "included in prices" is right for dishes and delivery fee, who is liable, the rates and splits, and what a bill must show. List: `docs/architecture/33-food-checkout.md` §5.
- A quote promises nothing. Phase 4C must check everything again when it creates the order.
- Customers see fee and minimum first in the quote, not in the list of outlets.
- There is no limit of requests for each customer yet (blocker 1).
- **After a large import of outlets or menus, the table statistics must be refreshed.** Otherwise the customer list can stall for more than 30 seconds. Noted in `docs/architecture/31-food-catalogue.md` §7.

**Found outside this phase, not changed:** the catalogue test of §9 should refresh the statistics after its bulk copy (one line); pictures of Pooja Samagri products keep their GPS data; the app's tests need
`--forceExit`; four harmless `act` warnings remain in the app's food tests.

## 14. Remaining Production blockers

None is resolved by this phase.

1. Trusted proxies and a limit of requests for each customer
2. PIN codes in the logs of proxy and hosting
3. Storage for food pictures
4. Confirmation by food-law and tax advisers
5. Rehearsal and approval of the pending migrations, now eleven by the records
6. A real OTP provider
7. iOS and real devices
8. Security of dependencies, including MySqlConnector
9. Azure deployment, security and load review

Customers must also not order food in Production before phase 5 is accepted.

## 15. Files changed

| Area | New | Changed |
|---|---|---|
| Food module | `FoodOrderTerms.cs`, `FoodQuote.cs`, `FoodCheckoutContracts.cs`, `FoodCheckoutService.cs`, `FoodQuoteStore.cs`, `FoodTaxes.cs` | `FoodCartService.cs`, `FoodCartStore.cs`, `FoodContracts.cs`, `FoodOutletService.cs` |
| Infrastructure | `FoodQuoteRecords.cs`, `EfFoodQuoteStore.cs`, migration (2 files) | `EfFoodCartTransactions.cs`, `EfFoodCatalogueReader.cs`, `EfFoodStore.cs`, `FoodPartnerModel.cs`, `FoodPartnerRecords.cs`, `DharmaDbContext.cs`, `DependencyInjection.cs`, model snapshot |
| APIs | `FoodCheckoutController.cs` | `FoodCatalogueHttp.cs`, `FoodRequests.cs`, `FoodResponses.cs`, `PartnerFoodOutletsController.cs` |
| Backend tests | `FoodCheckoutTests`, `FoodCheckoutMySqlTests`, `FoodCheckoutSchemaMySqlTests`, `FoodOrderTermsApiTests`, `FoodCheckoutAccessTests` | `FoodCartMySqlTests`, `FoodCartSchemaMySqlTests`, `FoodCatalogueApiTests`, `FoodEndpointPolicyTests`, `FoodPartnerGrantsMySqlTests`, `FoodCartAccessTests`, `FoodPartnerAccessTests`, `ApiStartupMySqlTests` |
| Portal | `OrderTermsDialog.tsx` | `OutletSettings.tsx`, `MyFoodOutletPage.tsx`, `api.ts`, `types.ts`, `rules.ts`, `errors.ts`, `testData.ts`, two test files, `README.md` |
| Documents | `33-food-checkout.md` | 00, 03, 04, 29, 31, 32, database migrations, project status |

No new package.

## 16. to 20. Git and safety

| # | Point | State |
|---|---|---|
| 16 | HEAD | `576b32d1d811d4ea23fd11671f72316782a6a451`, unchanged. All work is uncommitted |
| 17 | Stashes | `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`, unchanged |
| 18 | Development and Production databases | Not accessed |
| 19 | Azure and paid services | None used |
| 20 | Staged or committed | Nothing |
