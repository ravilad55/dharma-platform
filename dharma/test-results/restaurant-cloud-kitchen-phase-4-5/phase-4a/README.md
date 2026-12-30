# Phase 4A: the food cart

28 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits your review.** Phase 4B has not been started.

## 1. Executive summary

- **Customers can fill a food cart**: dishes, sizes, add-ons and quantities, kept on the server. Checkout, orders and payment for food do not exist yet.
- **Pooja Samagri is unchanged.** No file of its cart, checkout, orders or stock was changed, and a complete purchase still works.
- **The server decides every price.** The app sends only ids and a quantity.
- **A cart of another restaurant is never lost silently.** The customer is asked first.
- **Tests:** 4,174 automated tests passed, 0 failed, 1 skipped as before. Browser: 131 checks. Android emulator: 26 checks. All passed.
- **One migration**, `AddFoodCarts`: three new tables, no change to an existing one. Rehearsed on the isolated test server only.
- **Not ready for customers.** All nine Production blockers are still open (§14).

### Decisions for you

Your order did not settle these four points. I chose the first option each time. Each can still be changed easily.

| # | Question | Built and recommended | Alternative |
|---|---|---|---|
| 1 | May customers add dishes while the restaurant is closed or paused? | No. Reducing, removing and emptying always work | Allow it, and refuse only at the checkout |
| 2 | How large may a cart be? | 99 of one dish, 50 different lines | Other numbers |
| 3 | Does looking at the cart extend the 30 minutes? | No, only a change does | Yes |
| 4 | What can customers do with an expired cart? | See it, then empty or replace it | A button "Use this cart again" |

Phase 4B needs none of them changed, but it builds on them.

## 2. Scope completed

| Requirement | Done |
|---|---|
| Own cart for each signed-in customer, one active cart, one outlet | Yes, also enforced by the database |
| Add, change quantity, remove, empty, read | Yes |
| Replace a cart only after an explicit confirmation | Yes, for exactly the cart that the customer was shown |
| One price or exactly one size; add-on groups with minimum and maximum | Yes |
| Refuse inactive, unpublished, sold-out and deleted dishes, wrong sizes and add-ons | Yes |
| Refuse outlets that are not listed, closed, paused or for guests on site only | Yes |
| Everything read again from the database, no price or name from the app | Yes |
| Expiry 30 minutes after the last change | Yes |
| App screens with loading, empty, expired, unavailable, error and retry | Yes |

"Stale carts cannot be checked out": there is no checkout yet. The cart already says `expired` and `isReady: false`; phase 4B must refuse on that.

## 3. Findings before the start, and architecture

| Point | Found |
|---|---|
| Branch, HEAD | `feature/admin-panel-project`, `576b32d1d811d4ea23fd11671f72316782a6a451`, nothing staged |
| Working tree | Uncommitted work of phases 3D, 3E and the close-out. Preserved |
| Stashes | Two, unchanged (§17) |
| Food API for customers | Six reading addresses under `/api/v1/food/outlets`, answered from 30-second copies |
| Existing cart and orders | Only Pooja Samagri, in the module `Order`, with stock reservations. Not reused, by your decision |
| Existing payment code | **None.** The module `Payment` has no source file, and no provider is connected |
| Migrations | 23 in the code, the newest `AddFoodOutletServiceAreas`. By the records, nine were pending on Development; not looked up there |
| Test database | `127.0.0.1:3307`, separate from Development. Identity of the server checked before use |

**Design.** The food cart lives in the food module. A change has two steps: outlet and dish are read as of one moment, then the cart is locked and changed. Simultaneous changes wait for each other. Lost races are
repeated up to three times. After a broken connection the server does not repeat, because adding twice would be wrong.

Full design and rules: `docs/architecture/32-food-cart.md`.

## 4. Database

Migration `20261228071250_AddFoodCarts`, only new tables:

| Table | Protects |
|---|---|
| `food_carts` | One row for each customer; version against overwriting |
| `food_cart_items` | One line for the same dish with the same choices; quantity 1 to 99 |
| `food_cart_item_addons` | Each add-on once in a line |

Going back is refused as soon as one cart exists. SQL: `evidence/AddFoodCarts.sql`.

## 5. API endpoints

`GET /api/v1/food/cart`, `POST …/items`, `PUT …/items/{lineId}`, `DELETE …/items/{lineId}`, `DELETE /api/v1/food/cart`. Every success returns the whole cart. All error codes: `docs/architecture/32-food-cart.md` §1.

## 6. App screens

- **Dish:** quantity and "Add to Food Cart". The button names a missing choice first.
- **Bar** at the bottom of the food list, the outlet and the dish, once the cart has something in it.
- **Food Cart:** dishes, choices, quantities, changed prices, what cannot be ordered, and the subtotal of the server.
- **Three questions:** before another cart is replaced, before an expired one is replaced, before the cart is emptied.

There are still five tabs, and "Cart" is that of Pooja Samagri. The portal is unchanged.

## 7. Authorization and security

- Only signed-in customers; tokens of staff are refused. The customer comes from the token and cannot be named in a request.
- A line of another customer answers like one that never existed.
- Answers are never stored by browsers or proxies.
- After signing out, the app holds nothing of the cart. The next customer on the same phone does not see it.
- Outlets without a valid, verified licence cannot be put into a cart.

## 8. and 9. Tests

| Suite | Kind | Passed | Failed | Skipped |
|---|---|---|---|---|
| Unit | Unit | 1,233 | 0 | 0 |
| Architecture | Static rules | 65 | 0 | 0 |
| Admin API and food | Real APIs, mostly on isolated MySQL | 1,126 | 0 | 1 |
| Integration | Isolated MySQL and Redis | 214 | 0 | 0 |
| Migration safety | Isolated MySQL | 76 | 0 | 0 |
| App | **Invented server answers**, no real API | 628 | 0 | 0 |
| Portal | **Invented server answers**, no real API | 832 | 0 | 0 |

- The skipped test needs a copy of Development data and has always been skipped.
- Type check and lint of the app: 0 errors, 2 older lint warnings. Portal: types, lint and format clean. Its production build was not repeated, because no portal file changed.
- **Commands:** `dotnet build Dharma.sln`, `dotnet test tests/<suite> --no-build`, `npx jest --maxWorkers=4 --forceExit`, `npm run typecheck`, `npm run lint`, `npx vitest run`.
- **First full run: 5 failures.** Two tests list the exact food addresses and the number of missing migrations. Both had to grow with this phase. I extended them, and the test of the addresses now also checks that the
  cart needs a customer.

**Planted faults.** 14 faults were built in on purpose, in copies or restored at once. 13 were noticed. Removing only the lock on the cart was not, because the version check covers for it; with both removed, the tests notice.

**One unexplained failure.** During the planted faults, with the computer under heavy load, `TheTables_HaveExactlyTheAgreedKeysAndRules` failed once, although that fault does not touch it. Its message was not kept. It
passed in the full run and three more times alone. I assume a time limit under load.

## 10. Isolated MySQL evidence

- 12 new tests run against the server `127.0.0.1:3307`, each on its own `dharma_it_*` database. They cover prices, refusals, consent, expiry, limits, other customers, simultaneous changes and the three tables.
- **Migration rehearsal** with `dharma-migrate` on an empty database: 23 migrations, then `AddFoodCarts` alone from the reviewed file. The structure before and after was compared: three tables added, no existing line changed.
- A second attempt and a wrong server identity were both refused.
- The databases of this phase are removed.

## 11. Browser and emulator evidence

Real customer API and isolated MySQL, invented data. The times of expiry and the price changes were set directly in the test database.

| Run | Checks |
|---|---|
| Browser: food cart | 50 of 50 |
| Browser: looking around in food | 54 of 54 |
| Browser: Pooja Samagri purchase | 20 of 20 |
| Browser: app built with Production settings, food off | 7 of 7 |
| Android release build on the emulator: food cart | 23 of 23 |
| Android: Pooja Samagri cart, large text | 3 of 3 |

Screens: `evidence/screens/sheet-android.png`, `evidence/screens/sheet-cart.png`.

**These runs led to two corrections in the app:**

1. The cart could show a price up to 30 seconds old when it was opened. It now always asks the server.
2. Two very quick taps could add a dish twice. The second tap is now ignored.

## 12. Pooja Samagri regression

- File comparison with the state before this phase: no file of its cart, checkout, orders, stock or screens differs.
- Purchase from the product to the order history: 20 of 20 in the browser.
- With both carts in use, the answer of the retail cart stayed identical to the letter.
- Shared files that were touched: registration of services, database model and the app's list of routes. Only food was added.

## 13. Known limitations

- **Adding is not protected against a repeated request.** The app never repeats by itself; another client could add twice.
- A changed price is shown. Confirming it belongs to the quote of phase 4B.
- The setting that hides food in the app does not block the API.
- Expired carts stay in the database until the customer returns.
- With very large text on a narrow phone, the amount in the bar is cut off. The cart itself shows it in full.
- Not tested: iOS and real phones.

**Found outside this phase, not changed:** pictures of Pooja Samagri products keep their GPS data; the app's tests need `--forceExit`; four harmless `act` warnings remain in the app's food tests.

## 14. Remaining Production blockers

None is resolved by this phase.

1. Trusted proxies and a limit of requests for each customer
2. PIN codes in the logs of proxy and hosting
3. Storage for food pictures
4. Confirmation by food-law and tax advisers
5. Rehearsal and approval of the pending migrations, now ten by the records
6. A real OTP provider
7. iOS and real devices
8. Security of dependencies, including MySqlConnector
9. Azure deployment, security and load review

Customers must also not order food in Production before phase 5 is accepted.

## 15. Files changed

| Area | New | Changed |
|---|---|---|
| Food module | `FoodCart.cs`, `FoodCartContracts.cs`, `FoodCartStore.cs`, `FoodCartService.cs` | `FoodMenuStore.cs` |
| Infrastructure | `FoodCartRecords.cs`, `EfFoodCartStore.cs`, `EfFoodCartTransactions.cs`, migration (2 files) | `EfFoodMenuStore.cs`, `EfFoodCatalogueReader.cs`, `DharmaDbContext.cs`, `DependencyInjection.cs`, model snapshot |
| Customer API | `FoodCartController.cs` | `FoodCatalogueHttp.cs` |
| Backend tests | `FoodCartTests`, `FoodCartMySqlTests`, `FoodCartSchemaMySqlTests`, `FoodCartAccessTests` | `FoodCatalogueApiTests`, `FoodPartnerAccessTests`, `FoodPartnerGrantsMySqlTests`, `InMemoryFoodMenus`, `ApiStartupMySqlTests` |
| App | `foodCart.ts`, `cartText.ts`, `useFoodCart.ts`, `FoodCartBar`, `AddToFoodCart`, `FoodCartLineCard`, `food/cart.tsx` | Three food screens, `_layout.tsx`, `FoodParts.tsx`, `foodRoutes.ts`, `useFood.ts` |
| App tests | `food-cart.test.tsx` | `foodKit`, `food-dish`, `food-enabled`, `food-navigation` |
| Documents | `32-food-cart.md` | 00, 03, 04, 29, 31, database migrations, navigation, screen inventory, project status |

No new package.

## 16. to 20. Git and safety

| # | Point | State |
|---|---|---|
| 16 | HEAD | `576b32d1d811d4ea23fd11671f72316782a6a451`, unchanged |
| 17 | Stashes | `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`, unchanged |
| 18 | Development and Production databases | Not accessed |
| 19 | Azure and paid services | None used |
| 20 | Staged or committed | Nothing |
