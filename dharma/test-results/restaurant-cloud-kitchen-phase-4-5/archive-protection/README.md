# Archive protection: no archiving while orders are open

30 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **accepted on 30 December 2026.**

## 1. The rule

**An outlet or business cannot be archived while one of its food orders has not ended.** This answers decision 1 of the phase 5 report.

| Case | Answer |
|---|---|
| The outlet has an open order | 409 `outlet_has_open_orders` |
| The business has an open order, in any of its outlets | 409 `business_has_open_orders` |
| All orders are completed, rejected, cancelled or expired | Archiving works as before |

- **An online order that waits for its payment counts as open.** The customer may pay at any moment, and then there must be an outlet. This wait ends after about ten minutes.
- To archive an outlet: deactivate it, let its team finish or cancel the open orders, then archive.
- The refusal changes nothing and is recorded in the audit log.
- The portal says why, and the dialog names the rule beforehand.

## 2. At the same time

- The orders are counted **after** the outlet or business is locked. Placing an order needs a lock on both. So no order can slip in between the count and the archiving.
- An order that has ended never opens again.
- If an order is completed while somebody archives, either the archiving goes through afterwards or it is refused. The order is never lost.

## 3. Tests

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 1,299 | 0 | 0 |
| Architecture | 89 | 0 | 0 |
| Admin API and food, mostly on isolated MySQL | 1,306 | 0 | 1 |
| Integration (customer API) | 252 | 0 | 0 |
| Migration safety | 76 | 0 | 0 |
| **Backend together** | **3,022** | **0** | **1** |
| Portal, simulated server answers | 902 | 0 | 0 |

The skipped test is the one that needs a copy of Development data. Type checks and lint of the portal are clean.

- **New tests:** 11 in the backend, 1 in the portal. They cover all eleven states of an order, both ways to pay, other outlets and other businesses, and an order that is saved exactly while the archiving waits.
- **Changed tests:** 14 calls in five older test files got the new number of open orders. What they check is the same.
- **Planted faults:** 7, in a disposable copy. One was missed at first: counting orders of other outlets of the same business. The MySQL test now covers it, and all 7 are noticed. The complete run above was after that.
- **Not run again:** the app, the browser and the Android checks. The app and the customer API code were not changed. The refusal in the portal was tested with simulated answers, not in a browser against the real API.

## 4. Known limitation

An outlet that was archived **before** this rule may still have an open order. Nobody can end it through the API, and its business then cannot be archived. No such data are known.

## 5. Files changed

| Area | Files |
|---|---|
| Rules | `OutletLifecycle.cs`, `FoodBusiness.cs`, `FoodOrder.cs` |
| Services and store | `FoodOutletService.cs`, `FoodBusinessService.cs`, `FoodPartnerOrderStore.cs`, `EfFoodPartnerOrderStore.cs` |
| Portal | `errors.ts`, `FoodOutletPage.tsx`, `FoodBusinessDetailPage.tsx` |
| Tests | 8 backend files, 1 portal file |
| Documents | 29, 38, project status, phase 5 report, this report |

## 6. Git and safety

| Point | State |
|---|---|
| Migration, new package | None |
| HEAD | `576b32d1d811d4ea23fd11671f72316782a6a451`, unchanged |
| Stashes | `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`, unchanged |
| Staged or committed | Nothing |
| Databases | Only disposable ones on `127.0.0.1:3307`, all of mine removed. Development and Production not accessed |
| Payment, messages, Azure, other production work | Not started |
| Food in Production | Off |
