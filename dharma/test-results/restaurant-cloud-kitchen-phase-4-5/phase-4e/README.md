# Phase 4E: ordering food in the customer app

30 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits your review.** Phase 5 has not been started.

## 1. Executive summary

- **Customers can order food in the app from start to end:** checkout, delivery or takeaway, address, changed prices, cash, confirmation, and their orders.
- **Online payment is built but not offered.** No provider is chosen, so the app shows "Not available yet". The payment screens were tried with a test double only.
- **The app never decides that something is paid.** Even when the test bank wrongly reported success, the order stayed unpaid until our server had confirmed it.
- **A lost connection does not create a second order.**
- **Pooja Samagri works as before,** including a complete purchase in the browser and on Android.
- **Food stays hidden in Production,** checked in the browser and on Android.
- **Tests:** 2,909 backend tests passed, 0 failed, 1 skipped as before. 734 app tests and 840 portal tests passed.
- **No migration and no new package.**
- **Not ready for customers.** Restaurants cannot see orders yet; that is phase 5.

### Decisions for you

I built the first option each time.

| # | Question | Built and recommended | Alternative |
|---|---|---|---|
| 1 | May the customer API list a customer's own food orders? The screens needed it, and phase 4C did not have it | Yes, a new read-only endpoint | No list, only single orders |
| 2 | Where does the customer find food orders? | In the tab Orders, with a switch between Pooja Samagri and Food | One mixed list |
| 3 | Is a cash order placed at once? | No. A question names the amount and says that the order cannot be cancelled in the app | Place it at once |
| 4 | Is an address chosen for food also used for Pooja Samagri? | No, it counts for food only. First proposal: the address with the PIN code typed for food, otherwise that of Home | One address for both |
| 5 | What does the app show while there is no provider? | "Online payment: Not available yet" | Hide it |
| 6 | What does the customer see after ordering? | "Order received", and that the app cannot show yet whether the restaurant has accepted it | Nothing about the restaurant |
| 7 | What happens if the answer to an order gets lost? | The checkout offers only "Try Again" until it is clear whether the order exists | Allow a new order at once, with the risk of two |

**Still open from phase 4D:** the payment provider.

## 2. Scope completed

| Required | Done |
|---|---|
| Cart and changing it | Yes, from phase 4A, now with "Go to Checkout" |
| Delivery or takeaway, address, place of collection | Yes. The street of a cloud kitchen is never shown |
| Quote and confirmation of a changed price | Yes. Old and new total, and the dishes concerned |
| Payment method, cash confirmation | Yes |
| Handing over to online payment, payment result | Built and tried with a test double. **Not with a real provider** |
| Order confirmation, order details, payment status | Yes |
| No invented status of the restaurant | Yes |
| Existing design, five tabs | Unchanged |

## 3. Architecture

- One piece of code places all food orders. It keeps the key of the order on the device before it sends anything, and repeats exactly the same request if the answer is missing.
- The device keeps no name, address or amount for this.
- The component of a payment provider is added in one place later. What it reports is not even passed on; the app asks our server.
- Ordering food shares no code, storage or state with the checkout of Pooja Samagri.

Full design: `docs/architecture/37-food-ordering-app.md`.

## 4. Database

No migration, no new table or column. The new list uses an existing index.

## 5. API endpoints

| Endpoint | Who | Purpose |
|---|---|---|
| `GET /api/v1/food/orders?page&pageSize` | Customer | **New.** Own orders, the newest first, at most 50 per page, without name, phone number or address |

All other endpoints come from phases 4A to 4D and are unchanged.

## 6. Screens

| Screen | Route |
|---|---|
| Food checkout | `food/checkout` |
| Payment and its result | `food/orders/{id}/payment` |
| Confirmation | `food/orders/{id}/confirmation` |
| My food orders | `food/orders` |
| One food order | `food/orders/{id}` |

**Two screens of Pooja Samagri were touched:** the order list shows the switch only if food is on (3 new lines), and the address form can return to the food checkout (7 new lines). The portal was not changed.

## 7. Security

| Case | Result |
|---|---|
| Orders of another customer, in the list or opened directly | Not shown; same answer as for an unknown order |
| Amounts | The app sends none. It sends only the quote and the payment method |
| The payment component claims success | Ignored |
| Another customer signs in on the same phone | Finds neither the order, the open request nor the chosen address |
| Quick double tap | One order, one payment |
| Data on the device | Key, quote, payment method and customer id, in the secure storage of the phone |
| Error texts | Own texts; nothing from the server or the network is shown |
| Food off | All food addresses lead to Home, and the app asks the server nothing about food |

Rate limits for each customer and trusted proxies are still missing (§11).

## 8. Tests

**Automated, all suites:**

| Suite | Kind | Passed | Failed | Skipped |
|---|---|---|---|---|
| Unit | Unit | 1,268 | 0 | 0 |
| Architecture | Static rules | 83 | 0 | 0 |
| Admin API and food | Real APIs, mostly on isolated MySQL | 1,252 | 0 | 1 |
| Integration (customer API) | Isolated MySQL and Redis | 230 | 0 | 0 |
| Migration safety | Isolated MySQL | 76 | 0 | 0 |
| App | Simulated server answers | 734 | 0 | 0 |
| Portal | Simulated server answers | 840 | 0 | 0 |

The skipped test needs a copy of Development data and has always been skipped. The catalogue test that sometimes runs out of time passed; it is unchanged and can fail again. Type checks are clean. Lint has no errors; two
warnings are in old test files that I did not touch.

**In the browser and over HTTP,** against the real customer API on isolated MySQL:

| Run | Checks |
|---|---|
| Ordering, with the unchanged app | 43 of 43 |
| Paying online, with the test double | 32 of 32 |
| Food cart | 50 of 50 |
| Looking around in food | 54 of 54 |
| Pooja Samagri purchase | 20 of 20 |
| Production build: food is hidden | 18 of 18 |
| Food orders over HTTP | 24 of 24 |
| Payments over HTTP | 31 of 31 |
| Checkout quote over HTTP | 24 of 24 |

**On the Android emulator,** release build, same API:

| Run | Checks |
|---|---|
| Ordering: address, cash, test bank, orders | 18 of 18 |
| New screens with large text on a small phone | 5 of 5 |
| Looking around in food | 13 of 13 |
| Restaurant and dish, large text | 9 of 9 |
| Without a connection, and back from the background | 7 of 7 |
| Large text; Pooja Samagri cart | 3 of 3 |
| Food cart | 23 of 23 |
| Complete Pooja Samagri purchase, food on | 12 of 12 |
| **Production setting:** food hidden, and a complete Pooja Samagri purchase | 16 of 16 |

- **The online payment runs used a build with a test double for the bank.** The code of the app in the repository has no payment component.
- **Several browser and Android runs had to be repeated** because of mistakes in my test scripts: wrong search texts, a broken helper, a time limit that was too short, a screen size that was not reset. No repeat needed a change
  in the app. The numbers are the complete last runs.
- **Planted faults:** 23 faults were built into separate copies on purpose. The first run missed one: a late payment answer that replaces a newer one. The code was right, the test too weak. I tightened it, and **all 23 are now
  noticed.** The full run above was after that.
- **Existing tests changed on purpose:** five food tests expected "Ordering is coming soon", which this phase replaces. The rule that only one food file may write to the server now allows two.
- **Not run:** iPhone, real phones, a real payment provider.

**Commands**

```
dotnet build Dharma.sln
dotnet test tests/<suite> --no-build --nologo
npx jest --maxWorkers=3 --forceExit | npx tsc --noEmit | npm run lint      (app)
npx vitest run | npm run typecheck | npm run lint                          (portal)
node ordering.mjs | paying.mjs | samagri.mjs | food.mjs | cart.mjs | off.mjs | orders.mjs | payments.mjs | checkout.mjs
gradlew assembleRelease, then the flows through adb
```

## 9. Pooja Samagri

- Cart, checkout, order placement and stock were not changed. Two screens got the few lines named in §6.
- A complete purchase works in the browser, on Android with food on, and on Android with food off.
- Food orders do not appear among its orders, and ordering food leaves its cart as it is.

## 10. Known limitations

- **No real payment provider** has been tried.
- **iPhone and real phones** have not been tried.
- On a server where food orders are off, the customer learns it only when placing the order. The cart is kept.
- An address can be chosen or added in the checkout. Changing one happens in the profile.
- An order without an answer stays open until the customer taps "Try Again" with a connection.
- No cancellation, no refund, no tracking.

## 11. Remaining Production blockers

Choice of a payment provider, its adapter and a sandbox test. Phase 5. Somebody responsible for payments that need a review. How long personal and payment data are kept. And the nine known blockers:

1. Trusted proxies and a limit of requests for each customer
2. PIN codes in the logs of proxy and hosting
3. Storage for food pictures
4. Confirmation by food-law and tax advisers
5. Rehearsal and approval of the pending migrations, thirteen by the records
6. A real OTP provider
7. iOS and real devices
8. Security of dependencies, including MySqlConnector
9. Azure deployment, security and load review

**Found outside this phase, not changed:**

- If the phone ends the app exactly while it renews the session, the customer must sign in again. This belongs to the sign-in and also concerns Pooja Samagri.
- The catalogue test should refresh the statistics after its bulk copy. Pictures of Pooja Samagri products keep their GPS data. The app's tests need `--forceExit`.

## 12. Files changed

| Area | New | Changed |
|---|---|---|
| Food module and customer API | – | Order contracts, store, service, `EfFoodOrderStore.cs`, `FoodOrdersController.cs` (5 files) |
| App, food | `foodOrders.ts`, 12 files in `src/features/food/order/`, 5 screens | Cart, dish, switch, routes and texts (7 files) |
| App, shared | – | `_layout.tsx`, `LineIcon.tsx`, `orders/index.tsx`, `address-create.tsx` |
| Tests | 4 app test files | 3 backend, 7 app |
| Documents | 37, this report | 00, 04, 32, 33, 34, 35, project status, navigation, list of screens |

## 13. Git and safety

| Point | State |
|---|---|
| HEAD at the start and at the end | `576b32d1d811d4ea23fd11671f72316782a6a451`, unchanged |
| Git status | All changes unstaged. Before this phase 303 files; 25 more now, without this report and its evidence. Complete list: `evidence/git-status.txt` |
| Files of earlier phases | Only the ones named in §12 were changed; checked against checksums from the start |
| Stashes | `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`, unchanged |
| Staged or committed | Nothing |
| Databases | Only disposable ones on `127.0.0.1:3307`, all removed. Development and Production not accessed |
| Azure, paid services, real payments | None |
| Phase 5 | Not started |
