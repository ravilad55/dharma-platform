# 33 Food Checkout Quote (Phase 4B)

**Status on 2026-12-28:** accepted, with the rules below. One migration, `AddFoodCheckout`, which is on no Development or Production database. The screens
of the app came with phase 4E: [37](37-food-ordering-app.md). The order is phase 4C: [34](34-food-orders.md). Since phase 4D the quote also says how it can be paid: [35](35-food-payments.md) §1.

Outlets: [29](29-restaurant-domain.md). Delivery area: [31](31-food-catalogue.md) §4. Cart: [32](32-food-cart.md). Report: `test-results/restaurant-cloud-kitchen-phase-4-5/phase-4b/README.md`.

A quote is the answer to "what would I pay now, and could I order now?". It reserves nothing and promises nothing. The checkout of Pooja Samagri is something else and was not changed.

## 1. Endpoints of `Dharma.Api`

Both need a signed-in customer (policy `CustomerOnly`), who comes from the token only. Answers are never stored (`no-store`) and never compressed.

| Request | What it does |
|---|---|
| `POST /api/v1/food/checkout/quote` | Checks and prices the customer's food cart: `{ fulfilment, addressId? }`. `fulfilment` is `delivery` or `takeaway`; `addressId` is required for delivery and ignored for takeaway |
| `POST /api/v1/food/checkout/quotes/{quoteId}/confirm` | The customer agrees to the changed prices of exactly this quote. No body. Repeating it changes nothing |

**No amount can be sent.** The request has no field for one, and unknown fields are ignored.

| Status of a quote | Meaning |
|---|---|
| `ready` | Can be ordered as it is |
| `needs_confirmation` | A price or the total has changed. `confirm` is needed first |
| `blocked` | No order is possible now. `blockers` has every reason; there is no `quoteId`, no total, and nothing is stored |

| Field of the answer | Meaning |
|---|---|
| `quoteId`, `expiresAt`, `cartVersion` | §4 |
| `outlet`, `fulfilment` | Id, name, kind; `delivery` or `takeaway` |
| `address` | Delivery only: id and the PIN code that was checked |
| `collection` | Takeaway only: address of the outlet and `instructions`. The address is always null for a cloud kitchen, and it stays hidden after the order too |
| `items[]` | Dish, size, add-ons with prices, quantity, `problem`, `basePriceMinor`, `addOnsMinor`, `unitPriceMinor`, `previousUnitPriceMinor`, `lineTotalMinor` |
| `itemsMinor`, `addOnsMinor` | All dishes, and the share of the add-ons in it |
| `deliveryFeeMinor`, `minimumOrderMinor` | 0 for takeaway |
| `taxes` | §5 |
| `totalMinor`, `previousTotalMinor` | What the customer would pay, and the total of the last quote if it was another one |
| `warnings` | `price_changed`, `total_changed` |

All amounts are whole paise. There are no discounts.

| Blocker | When |
|---|---|
| `outlet_unavailable` | Not listed any more: business, outlet, FSSAI licence or menu. The answer does not say which |
| `outlet_closed` | Outside the opening hours, or a closure |
| `outlet_not_taking_orders` | Paused |
| `fulfilment_not_offered` | The outlet does not offer this way now |
| `address_invalid` | No Indian PIN code |
| `pin_not_served` | The PIN code is not in the delivery area at this moment |
| `items_unavailable` | At least one line has a `problem`: the codes of [32](32-food-cart.md) §1 |
| `minimum_not_reached` | §2 |

| Code | Status | When |
|---|---|---|
| `fulfilment_invalid`, `address_required` | 422 | |
| `address_not_found` | 404 | Unknown or of somebody else, with the same answer |
| `account_not_eligible` | 403 | The account is not active |
| `food_cart_empty`, `food_cart_expired` | 409 | |
| `food_quote_not_found` | 404 | Unknown, of somebody else, or replaced by a newer quote |
| `food_quote_expired`, `food_quote_changed` | 409 | Ask for a new quote |
| `food_quote_used` | 409 | An order was already placed with this quote |
| `food_cart_busy`, `food_cart_outcome_unknown` | 409, 503 | As in [32](32-food-cart.md) §1 |

## 2. Order terms of an outlet

| Term | Rule | Origin |
|---|---|---|
| Minimum order | For each outlet, at first ₹0 | Product owner |
| Delivery fee | For each outlet, the same for every delivery, no distance | Product owner |
| Collection instructions | Up to 300 characters, optional | Product owner |
| Not set: no minimum, free delivery | – | Product owner, 2026-12-28 |
| The minimum counts for delivery only, and the dishes must reach it without the fee | – | Product owner, 2026-12-28 |
| Highest values: ₹10,000 minimum, ₹1,000 fee | Against typing mistakes | Product owner, 2026-12-28 |
| Owners and assigned managers change them; administrators and kitchen staff only see them | Like the delivery area | Product owner, 2026-12-28 |

`PUT /api/v1/partner/food/outlets/{outletId}/order-terms` on the admin host takes `{ minimumOrderMinor, deliveryFeeMinor, collectionInstructions }`, always all three. `If-Match` is the version of the outlet
(`o1-`). Codes: `minimum_order_invalid` and `delivery_fee_invalid` (400), and those of every change of an outlet. Every change is recorded as `food.outlet.order_terms` with the old and the new values. All
answers with an outlet have `orderTerms`. In the portal they are a section of the outlet page.

## 3. Structure and table

| Part | Place |
|---|---|
| Terms, life of a quote, blockers | `Restaurant/Domain/FoodOrderTerms.cs`, `FoodQuote.cs` |
| Contract | `Restaurant/Application/FoodCheckoutContracts.cs` |
| Quote and consent | `Restaurant/Application/FoodCheckoutService.cs` |
| Checks and prices, shared with the order | `Restaurant/Application/FoodCartPricing.cs` |
| Taxes | `Restaurant/Application/FoodTaxes.cs` |
| Database | `Dharma.Infrastructure/Persistence/FoodQuoteRecords.cs`, `EfFoodQuoteStore.cs`; transactions as in [32](32-food-cart.md) §4 |
| Endpoints | `Dharma.Api/Controllers/FoodCheckoutController.cs` |

A quote has two steps:

1. Account, cart, address, outlet, delivery area, terms and dishes are read as of one moment, and never from the 30-second copies of [31](31-food-catalogue.md) §6.
2. The cart is locked. Only if it still has the same version is the quote saved. Otherwise everything starts again, up to three times.

Migration `20261228093727_AddFoodCheckout`:

- `food_outlets` gets `MinimumOrderMinor` and `DeliveryFeeMinor` (0 for every existing outlet) and `CollectionInstructions` (null).
- New table `food_quotes`: **primary key `CustomerId`**, so a customer has one quote and a new one replaces it; unique `QuoteId`; the amounts, whose total the database checks; `Fingerprint`; times.
- Foreign keys to `users` and `food_outlets` are `RESTRICT`. The address has none, because customers may delete it at any time.
- **The way back is refused as soon as a quote or a term exists.** Correct such a database with a new migration.

## 4. How long a quote counts

| Rule | Origin |
|---|---|
| 10 minutes, but never longer than the cart | Product owner, 2026-12-28 |
| A quote does not extend the cart, and `confirm` does not extend the quote | Product owner, 2026-12-28 |

A quote also ends as soon as something in it is no longer true. For that it has a **fingerprint** (SHA-256) of outlet, way, address with PIN code, every dish, size and add-on with name, price and quantity,
fee and taxes. `confirm` prices everything again and compares:

- **Cart changed,** even if it is changed back: `food_quote_changed`.
- **Price, name, fee, address or tax changed, or something stands in the way:** `food_quote_changed`.
- **A newer quote exists:** `food_quote_not_found` for the old one.

**When consent is needed:** a dish has another price than when it was added to the cart, or the total differs from the last quote for the same cart, way and address. The app then shows both amounts. A new quote
that says the same as the last one keeps the consent, and also the need for it.

## 5. Taxes

Decision D9 ([30](30-restaurant-menus.md)): **prices include the applicable taxes.** The quote says `mode: "included_in_prices"`, `addedMinor: 0` and no components. No rate and no split is claimed anywhere.

`IFoodTaxCalculator` is the only place where a tax can come into an amount. It gets the outlet, the way, the dishes and the fee, and returns an addition and named components. The total, the table and the
fingerprint already contain its result; a test proves this with invented amounts.

**Needed from a tax adviser before the launch:**

1. Whether "included in prices" is right for restaurants, cloud kitchens and the delivery fee, and who is liable (outlet or platform).
2. Which rates and splits apply, by outlet, dish or way, and from which day.
3. What a bill must show, and how amounts are rounded.
4. Whether the GSTIN of the business must be verified.

A model with rates then needs its own configuration, a new implementation of the interface and a review.

## 6. What an order does

A quote creates nothing. The order of phase 4C locks cart and outlet, takes the quote by its id, checks and prices everything again, compares the fingerprint, and marks the quote as used, all in one
transaction: [34](34-food-orders.md) §4.

## 7. Known limits

- **No limit of requests for each customer** ([31](31-food-catalogue.md) §7, L1 and L2). A signed-in customer can ask for the delivery area by changing the PIN code of an address, as with the public question.
- **Fee and minimum are not in the public catalogue.** Customers see them first in the quote.
- The last quote of a customer stays in the table until the next one.
