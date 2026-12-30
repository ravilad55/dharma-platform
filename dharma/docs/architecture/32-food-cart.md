# 32 Food Cart (Phase 4A)

**Status on 2026-12-28:** accepted, with the rules of §2. One migration, `AddFoodCarts`, which is on no Development or Production database. The checkout quote is phase 4B: [33](33-food-checkout.md). There is no
order and no payment for food.

Outlets: [29](29-restaurant-domain.md). Menus: [30](30-restaurant-menus.md). What customers see: [31](31-food-catalogue.md). Report: `test-results/restaurant-cloud-kitchen-phase-4-5/phase-4a/README.md`.

**The cart of Pooja Samagri is something else.** It has its own tables, code, addresses and tab, and nothing of it was changed. A customer can have both at the same time.

## 1. Endpoints of `Dharma.Api`

All need a signed-in customer (policy `CustomerOnly`). The customer comes from the token only. Answers are never stored (`no-store`) and never compressed.

| Request | What it does |
|---|---|
| `GET /api/v1/food/cart` | The cart, checked against the menu at this moment. An empty cart is an answer, not an error |
| `POST /api/v1/food/cart/items` | Adds a dish: `{ outletId, itemId, sizeId?, addOnIds?, quantity, replaceVersion? }` |
| `PUT /api/v1/food/cart/items/{lineId}` | Sets the quantity: `{ quantity }` |
| `DELETE /api/v1/food/cart/items/{lineId}` | Removes one line |
| `DELETE /api/v1/food/cart` | Empties the cart |

- Every success answers with the whole cart.
- **Prices, names and totals cannot be sent.** The request has no field for them.
- `sizeId` is given only for a dish with sizes. `addOnIds` may be in any order.
- The same dish with the same choices again raises the quantity of its line.

| Field of the answer | Meaning |
|---|---|
| `version` | Grows with every change |
| `status` | `empty`, `active` or `expired` |
| `outlet` | `id`, `name`, `isListed`, and `takeaway` and `delivery` as in [31](31-food-catalogue.md) §3, without a PIN code |
| `items[]` | Dish, size, add-ons, quantity, `problem`, `unitPriceMinor`, `previousUnitPriceMinor`, `lineTotalMinor` |
| `subtotalMinor` | Whole paise. Only lines without a problem; no fee, no tax |
| `isReady` | Active, outlet listed, no line with a problem. Not a promise that an order would be accepted |
| `expiresAt` | UTC |

| Code | Status | When |
|---|---|---|
| `food_cart_outlet_conflict` | 409 | The cart has dishes of another outlet (§3) |
| `food_cart_expired` | 409 | The cart has expired (§2) |
| `food_cart_busy` | 409 | Lost against other changes three times. Nothing was changed |
| `food_cart_item_not_found` | 404 | No such line in the cart of this customer. The same answer for a line of somebody else |
| `food_cart_quantity_invalid`, `food_cart_limit_reached` | 422 | §2 |
| `outlet_not_found` | 404 | Unknown, or not listed publicly |
| `outlet_not_orderable` | 409 | Guests on site only |
| `outlet_closed`, `outlet_not_taking_orders` | 409 | At this moment |
| `dish_unavailable` | 404 | Deleted, inactive, in an inactive category, or not of this outlet |
| `dish_sold_out`, `size_sold_out`, `add_on_sold_out` | 409 | |
| `size_required`, `size_unavailable`, `add_on_unavailable`, `choices_invalid` | 422 | Choices that do not fit the dish |
| `food_cart_outcome_unknown` | 503 | The connection broke while saving. The change may have been saved; the server does not repeat it |

## 2. Limits and expiry

| Rule | Value | Origin |
|---|---|---|
| One active cart for each customer, one outlet for each cart | – | Product owner |
| Expires after the last change | 30 minutes | Product owner |
| Quantity of one line | 1 to 99 | Confirmed 2026-12-28 |
| Different lines | 50 | Confirmed 2026-12-28 |
| Looking at the cart does not extend it | – | Confirmed 2026-12-28 |
| Adding and increasing need an outlet that takes orders now, for takeaway or delivery | – | Confirmed 2026-12-28 |
| An expired cart can be seen, but only emptied or replaced | – | Confirmed 2026-12-28 |

- Expiry is calculated for every request. No job is needed, and none deletes old rows.
- Reducing, removing and emptying work also while the outlet is closed.

## 3. Rules

**Another outlet.** A cart is never thrown away silently:

1. The first request answers 409 with `cart`: `{ version, outletId, outletName, itemCount, isExpired }`. Nothing is changed.
2. The app asks the customer.
3. After a "yes" the same request is sent with `replaceVersion` = that `version`. The old lines go and the new dish comes, in one transaction.

If the cart was changed in between, the version no longer fits, and the customer is asked again. The same applies to an expired cart. For the outlet that is already in the cart, `replaceVersion` has no effect.

**The database decides.** Outlet, menu, prices and choices are read from the database for every request, never from the 30-second copies of [31](31-food-catalogue.md) §6. Only listed outlets count
([31](31-food-catalogue.md) §2), so the licence rule applies here too.

**When the menu changes,** no line disappears. It gets a `problem` and leaves the subtotal, or it shows the new price with the old one in `previousUnitPriceMinor`. The stored price only serves this
comparison; it is never charged.

**Stock** is not touched. Food has none, only "sold out".

## 4. Structure

| Part | Place |
|---|---|
| Limits, expiry, check of the choices | `Restaurant/Domain/FoodCart.cs` |
| Contract | `Restaurant/Application/FoodCartContracts.cs` |
| Steps of a change | `Restaurant/Application/FoodCartService.cs` |
| Database and transactions | `Dharma.Infrastructure/Persistence/FoodCartRecords.cs`, `EfFoodCartStore.cs`, `EfFoodCartTransactions.cs` |
| Endpoints | `Dharma.Api/Controllers/FoodCartController.cs` |
| App | `mobile/src/api/foodCart.ts`, `mobile/src/features/food/`, `mobile/app/(protected)/food/cart.tsx` |

A change has two steps:

1. Outlet and dish are read as of one moment (`REPEATABLE READ`).
2. The row of the cart is locked (`FOR UPDATE`) and changed (`READ COMMITTED`). Two requests at once wait for each other; a lost race is repeated up to three times.

Architecture tests keep retail code, partner services and the cached copies out of this path.

## 5. Tables

Migration `20261228071250_AddFoodCarts`: three new tables, no change to an existing one.

| Table | Content | Keys and rules |
|---|---|---|
| `food_carts` | `Id`, `CustomerId`, `OutletId` (null when empty), `Version`, `LastActivityAtUtc`, `CreatedAtUtc` | **Unique `CustomerId`**; `Version` ≥ 1 and concurrency token |
| `food_cart_items` | `Id`, `CartId`, `ItemId`, `VariantId`, `ChoiceKey`, `Quantity`, `AddedUnitPriceMinor`, `CreatedAtUtc`, `UpdatedAtUtc` | **Unique `(CartId, ChoiceKey)`**; quantity 1 to 99; price ≥ 1 |
| `food_cart_item_addons` | `CartItemId`, `AddOnId` | Primary key together |

- `ChoiceKey` is a SHA-256 of the size and the sorted add-ons. It stops two lines for the same choices.
- Foreign keys to `users`, `food_outlets`, `food_menu_items`, `food_item_variants` and `food_addons` are `RESTRICT`. Partners are not hindered: parts of a menu are only marked as deleted.
- Deleting a cart deletes its lines and their add-ons.
- **The way back is refused as soon as one cart exists.** Correct such a database with a new migration.

## 6. What the checkout and the order must do

A cart decides nothing. The quote of phase 4B follows these rules ([33](33-food-checkout.md)), and so does the order of phase 4C ([34](34-food-orders.md) §4):

- refuse an expired cart and any cart with `isReady` false;
- check everything again from the database: outlet, licence, hours, pause, dishes, choices, prices, and the delivery PIN code;
- let the customer confirm a changed price. The cart only shows it;
- lock the cart, the outlet and the dishes they rely on, because the menu can change between the two steps of §4;
- name the `version` of the cart, so that an order cannot take a cart that was changed meanwhile.

## 7. The app

- **Way in:** a bar at the bottom of the food list, the outlet and the dish, as soon as the cart has something in it. The tab "Cart" stays that of Pooja Samagri; there are still five tabs.
- **Adding:** size, add-ons and quantity on the page of the dish. The sum in the bar and in the cart is that of the server.
- **Every change waits for the server.** After an error 500 or higher, or without a connection, the app says that the change is not confirmed and asks the customer to look at the cart. It sends nothing again by itself. Two quick taps count as one.
- **Opening the cart always asks the server,** even if the bar has loaded it a moment ago. An open cart is asked again every minute.
- **After signing out** nothing of the cart stays in the app. It is on the server and is there again at the next sign-in, unless it has expired.
- With `FOOD_MARKETPLACE_ENABLED` off ([31](31-food-catalogue.md) §7a), `/food/cart` leads to Home like every food address.
- **Ordering** starts with "Go to Checkout" in the cart (phase 4E): [37](37-food-ordering-app.md).

## 8. Known limits

- **Adding is not idempotent.** The same request sent twice adds twice. The app does not do that by itself, and it ignores a second tap while a change is on its way.
- **The API answers also where the app hides food.** The setting of the app protects nothing on the server.
- **No limit of requests for each customer.** This belongs to the launch blockers ([31](31-food-catalogue.md) §7, L1 and L2).
- Expired carts stay in the database until the customer comes back.
