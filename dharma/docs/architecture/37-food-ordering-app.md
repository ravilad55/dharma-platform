# 37 Food Ordering in the App (Phase 4E)

**Status on 2026-12-30:** implemented and tested, awaits review. **There is no payment provider, so the app offers no online payment** and says "Not available yet". The screens for it are built and were
tried with a test double only. Food stays off in Production ([31](31-food-catalogue.md) §7a). What a restaurant does with an order is phase 5: [38](38-food-order-management.md).

Cart: [32](32-food-cart.md). Quote: [33](33-food-checkout.md). Order: [34](34-food-orders.md). Payment: [35](35-food-payments.md). Report: `test-results/restaurant-cloud-kitchen-phase-4-5/phase-4e/README.md`.

**The rule behind every screen:** the app shows what the server says and never adds up, decides or remembers anything about money.

## 1. Screens

| Route | Shows |
|---|---|
| `food/cart` | As before, now with "Go to Checkout". It works only if every dish and the outlet can be ordered |
| `food/checkout` | Delivery or takeaway, address or place of collection, dishes, amounts, payment method, total |
| `food/orders/{id}/confirmation` | The result of an order. It can be opened again at any time and never places one |
| `food/orders/{id}/payment` | Paying an online order, waiting, failed, too late, under review |
| `food/orders` | The customer's food orders, in the tab Orders. A switch at the top changes between Pooja Samagri and Food |
| `food/orders/{id}` | One order with its states, dishes, amounts and address |

There are still five tabs. Without `FOOD_MARKETPLACE_ENABLED` all these routes lead to Home, and the tab Orders has no switch.

## 2. Checkout

- **Asking for a price makes a new quote and ends the one before.** So the app asks only if the way, the address or the cart changes, the quote ends, or the server has refused something.
- **Changed prices:** the page shows the old and the new total and the dishes concerned. The only button is then "Accept New Total". Ordering is possible after that.
- **An address chosen here counts for food only.** The address on Home and the checkout of Pooja Samagri stay as they are. The first proposal is the address with the PIN code typed for food, otherwise that of Home.
- **The street of a cloud kitchen is never shown.** The app says so and shows the partner's instructions, if there are any.
- **Cash** needs a yes to a question that names the amount. If only one payment method is possible, it is chosen already.
- Everything that stands in the way is said at once. An unknown reason is still a reason: no order.

## 3. One order, not two

`src/features/food/order/placeOrder.ts` is the only code that places an order.

1. The key, the quote and the method are kept on the device **before** the request is sent. No name, address or amount is kept.
2. An answer that settles the matter removes them: the order, or a refusal of the food service.
3. **Everything else leaves the order open:** no connection, an error 500 or higher, too many requests, an answer that is not from Dharma. Then the checkout shows only "Try Again", also after a restart. It sends exactly
   the same request, so the server finds the order if it exists.
4. If the device cannot keep the key, nothing is sent.

This is like the checkout of Pooja Samagri but shares no code, storage or state with it.

## 4. Online payment

| Step | Who decides |
|---|---|
| "Pay" asks the server to start a payment | Server |
| The component of the provider opens | Provider |
| Whatever the component says, the app asks the server to check | Server asks the provider |
| The page shows the answer | Server |

- **The result of the component is not even passed on** in the code (`paymentHandoff.ts`).
- While a payment is open, the page asks every five seconds, and at once when the customer comes back from another app.
- The time to pay is shown as a time of day and not as a countdown, because the clock of a phone can be wrong. Only the server ends an order.
- Money without a valid order: the app says that Dharma is checking the payment and asks not to pay again. It promises no refund.

**To add a provider:** put its component into the list in `paymentHandoff.ts`, under the name that the server uses. Until the list has an entry the app offers no online payment, even if a server would take it.
The component is a new package and needs its own approval.

## 5. What the app does not claim

- "Order received" means that Dharma has it. Since phase 5 the app says that the restaurant has not accepted it yet, and shows every later state with its time ([38](38-food-order-management.md) §7).
- No time of preparation or delivery, no position, no cancellation, no refund. The question before a cash order says that it cannot be cancelled in the app.
- A state that this version does not know is shown as "Please check later".

## 6. Known limits

- **No real payment provider** has been tried.
- **iPhone and real devices** have not been tried.
- An address is changed in the profile. The checkout can only choose another one or add one.
- On a server where food orders are off, the customer learns it only when placing the order. The cart is kept.
- An open order stays open until the customer taps "Try Again" with a connection.
