# 34 Food Orders (Phase 4C)

**Status on 2026-12-28:** accepted, with all six decisions of its report. One migration, `AddFoodOrders`, which is on no Development or Production database. What outlets do with orders is phase 5: [38](38-food-order-management.md). The
screens of the app and the list of orders came with phase 4E: [37](37-food-ordering-app.md). Payments came with phase 4D: [35](35-food-payments.md).

Outlets: [29](29-restaurant-domain.md). Cart: [32](32-food-cart.md). Quote: [33](33-food-checkout.md). Report: `test-results/restaurant-cloud-kitchen-phase-4-5/phase-4c/README.md`.

An order is made from exactly one quote and is a copy of everything that the customer agreed to. It shares no table, service or address with the orders of Pooja Samagri.

## 1. Endpoints of `Dharma.Api`

All need a signed-in customer (policy `CustomerOnly`), who comes from the token only. Answers are never stored (`no-store`) and never compressed.

| Request | What it does |
|---|---|
| `POST /api/v1/food/orders` | Places an order: `{ quoteId, paymentMethod }`, with the header `Idempotency-Key`. `paymentMethod` is `cod` or `online`. Answers 201 with the order |
| `GET /api/v1/food/orders?page=1&pageSize=20` | This customer's orders, the newest first (phase 4E): `items`, `page`, `pageSize` (1 to 50), `totalCount`. Each has `id`, `reference`, the states, `createdAt`, `outletName`, `fulfilment`, `itemCount` and `totalMinor`, but no name, phone number, address or dish |
| `GET /api/v1/food/orders/{orderId}` | One order of this customer |

**No amount, dish or address can be sent.** The request has no field for them, and unknown fields are ignored.

| Field of the answer | Meaning |
|---|---|
| `id`, `reference` | The reference is for people: `FOOD-` and ten random characters. It gives no access |
| `status`, `paymentMethod`, `paymentStatus` | §3 |
| `createdAt`, `currency` | |
| `outlet` | Id, and name and kind at that time |
| `fulfilment` | `delivery` or `takeaway` |
| `contact` | Name and phone number: those of the address, or for takeaway those of the account. An account may have no name |
| `address` | Delivery only |
| `collection` | Takeaway only: address and instructions of the outlet. **The address of a cloud kitchen is always null, also in an order** |
| `items[]` | Dish, size, add-ons with the group they were chosen from, quantity, prices |
| `itemsMinor`, `addOnsMinor`, `deliveryFeeMinor`, `taxes`, `totalMinor` | Whole paise, as in the quote |

The answer has no time of preparation or delivery and no acceptance by the outlet, because nobody has given any.

| Code | Status | When |
|---|---|---|
| `idempotency_key_invalid`, `quote_required`, `payment_method_invalid` | 422 | |
| `address_incomplete` | 422 | Name, phone, street, city or state is missing |
| `idempotency_conflict` | 409 | The key belongs to another request of this customer |
| `food_quote_not_found` | 404 | Unknown, of somebody else, or replaced by a newer quote |
| `food_quote_used` | 409 | There is already an order with this quote |
| `food_quote_expired`, `food_quote_changed` | 409 | Ask for a new quote |
| `food_quote_not_confirmed` | 409 | The price has changed, and the customer has not agreed yet |
| `cod_not_offered`, `cod_limit_exceeded`, `online_payment_unavailable` | 409 | The payment method is not possible for this order ([35](35-food-payments.md) §1) |
| `account_not_eligible` | 403 | The account is not active |
| `food_orders_disabled` | 403 | §7 |
| `food_order_busy` | 409 | Too many simultaneous requests. Send the same request again |
| `food_order_outcome_unknown` | 503 | The connection broke at the last moment. Send the same request again: it finds the order, or places it |
| `food_order_page_invalid` | 400 | List: page or size out of range |
| `food_order_not_found` | 404 | `GET`: unknown or of somebody else, with the same answer |

A refusal never changes quote or cart.

## 2. Structure and tables

| Part | Place |
|---|---|
| States, reference, key | `Restaurant/Domain/FoodOrder.cs` |
| Contract | `Restaurant/Application/FoodOrderContracts.cs` |
| Placing an order | `Restaurant/Application/FoodOrderService.cs` |
| Checks and prices, shared with the quote | `Restaurant/Application/FoodCartPricing.cs` |
| Database | `Dharma.Infrastructure/Persistence/FoodOrderRecords.cs`, `EfFoodOrderStore.cs`; transactions as in [32](32-food-cart.md) §4 |
| Endpoints | `Dharma.Api/Controllers/FoodOrdersController.cs` |

Migration `20261228142113_AddFoodOrders` only adds:

| Table | Content |
|---|---|
| `food_orders` | One row for each order: customer, business, outlet with name and kind, quote, version of the cart, way, states, all amounts, taxes, collection address, key |
| `food_order_items` | Each dish with size, quantity and prices |
| `food_order_item_addons` | Each add-on with its group, units and prices |
| `food_order_contacts` | Name, phone and delivery address. A table of its own, so that lists need not read personal data |
| `food_order_events` | What happened, by whom and when. The first event is the order itself |
| `food_quotes` | One new column, `ConsumedAtUtc` |

- **Unique:** the quote, the reference, and customer with key.
- **Foreign keys** to customer, outlet (together with its business) and the order itself are `RESTRICT`. Dish, size, add-on and address are references without a foreign key, because an order must not depend on them.
- **The database checks** the total, every line, the allowed states, that an online order waits for its payment, and that no street of a cloud kitchen is stored.
- **The way back is refused as soon as an order exists.** Correct such a database with a new migration.

## 3. States

The state of the order and the state of its payment are separate.

| Payment method | Order | Payment |
|---|---|---|
| `cod` | `placed` | `pending` |
| `online` | `pending_payment` | `pending` |

That is how an order begins. `pending_payment` means: the outlet must not start. The payment turns it into `placed`, `expired` or `cancelled`: [35](35-food-payments.md) §4. What follows `placed`: [38](38-food-order-management.md) §2.

## 4. One transaction

Everything happens in one transaction, or nothing:

1. Lock the customer's cart. All requests of one customer run one after the other from here on.
2. Look for an order with this key. If there is one, it is the answer.
3. Take the quote by its id: current, not used, not expired, confirmed if its price had changed, and made of this version of the cart.
4. Lock business, account and outlet (shared), in the order of all partner commands. Every change of menu, hours, delivery area, licence or terms needs the lock on the outlet, so nothing can change after this.
5. Check and price everything again with the code of the quote, and compare the fingerprint. This includes the delivery PIN code (L4 in [31](31-food-catalogue.md) §7).
6. Look at the clock again, because the request may have waited.
7. Save the order, mark the quote as used, empty the cart.

Orders of different customers at the same outlet do not wait for each other. A lost race is repeated up to three times.

**Agreement of the customer.** Naming a `ready` quote is the agreement to exactly this quote. After a change of price, `confirm` is needed before ([33](33-food-checkout.md) §4). The agreement never counts for another quote.

**The cart** is emptied and its version grows. Customer and version in the order name the cart it came from.

## 5. Idempotency

| Rule | |
|---|---|
| Form | 1 to 250 visible ASCII characters without space and comma, as for Pooja Samagri |
| Belongs to | One customer and this one request. Two customers can use the same key |
| Same key, same quote and payment method | The same order again, with 201 |
| Same key, anything else | 409 `idempotency_conflict` |
| Kept | In the order itself, **as long as the order**. It never expires, so a late repetition cannot order twice |
| A refused request | Does not use up its key |

Without the key, the unique quote still allows only one order.

## 6. An order never changes

- `GET` reads only the tables of the order. Menu, outlet, account and address are never asked again.
- The application refuses to change or delete items, add-ons, contacts and events, and any column of an order except the two states, version, time of change, and the two marks of the payment ([35](35-food-payments.md) §2).
- The runtime account of the database has no right to change or delete the four tables ([database-migrations](../development/database-migrations.md)).

Coordinates of the address are not copied, because nothing uses them yet.

## 7. Production stays closed

`FoodOrdering:Enabled` decides whether a server takes new orders. **Without the setting it is on in Development and Test only, and off everywhere else.** Nobody may set it in Production before phase 5 is
accepted. A repeated request still finds its order when the switch is off. The switch of the app, `EXPO_PUBLIC_FOOD_MARKETPLACE_ENABLED`, is separate and unchanged.

## 8. Known limits

- **An online order that is not paid in ten minutes ends,** and the customer must fill the cart again ([35](35-food-payments.md) §4).
- **Nobody is told about an order;** partners see it in the portal ([38](38-food-order-management.md)). Customers cannot cancel in the app.
- **No limit of requests for each customer** ([31](31-food-catalogue.md) §7).
- How long personal data in orders are kept is not decided.
