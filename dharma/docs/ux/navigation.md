# Customer Navigation

## Root navigation

Use Expo Router with a public/auth route group and an authenticated route group. The authenticated root uses five bottom tabs (shopping first, approved 2026-12-20):

- Home: `home`
- Categories: `categories`, the product categories; a category opens `samagri`
- Cart: `cart`, with the number of units as a badge
- Orders: `orders`
- Profile: `profile`, with My Orders, Saved Addresses (`addresses/index`, `addresses/[addressId]` to edit, `address-create?from=addresses` to add), the account name and log out (after a confirmation)

A product opens `samagri/[productId]` (since 2026-12-20) from every product card: Home, the product list, a category and "More from …" on another product. Only the id is passed on; the screen asks `GET /products/{id}` each time it opens. Back leads to where the customer came from. Opened directly by its id, the screen restores the session first, and Back leads to Home.

Home stays at the bottom of the stack; the other tabs lie on top of it and replace each other, so Back leads to Home (`useTabNavigation`).
Pandit booking is deferred. Its screens and routes stay in the app, but nothing links to them. Notifications have no backend yet; the bell on Home says so.

Food (built 2026-12-27; the cart 2026-12-28; ordering 2026-12-30) belongs to the Home tab; there is no sixth tab. A switch under the header of Home changes between Pooja Samagri and Food:

- `food/index`: restaurants and cloud kitchens with search, filters and the PIN code. It lies on top of Home, without animation. The Home tab, the switch and Back lead to Home.
- `food/[outletId]`: one outlet with its menu. The categories stay at the top and lead to their part.
- `food/[outletId]/items/[itemId]`: one dish with sizes, add-ons and quantity, and the button "Add to Food Cart".
- `food/cart`: the food cart. A bar at the bottom of the three screens above leads to it as soon as something is in it. Back returns to the screen before; "Add More Dishes" leads to the menu of its outlet. A cart of another place is replaced only after a question.
- `food/checkout`: way, address, amounts, payment method (`architecture/37-food-ordering-app.md`). It is replaced by `food/orders/[orderId]/confirmation` or, for an online order, by `food/orders/[orderId]/payment`, so going back never returns to it.
- `food/orders` and `food/orders/[orderId]`: the food orders. They belong to the tab Orders; a switch under its title changes between Pooja Samagri and Food.
  An order that is under way asks for news every 20 seconds (`architecture/38-food-order-management.md` §7).
- `address-create?from=food` returns to the food checkout.

The switches and the food screens exist only with `FOOD_MARKETPLACE_ENABLED` (`architecture/31-food-catalogue.md` §7a). Without it, also in Production, a food address leads to Home.

Home starts with Pooja Samagri, as before. The tab Cart is always the cart of Pooja Samagri; nothing in Food leads to it or to its checkout; the two lists of orders are linked by the switch. Another tab opened from Food returns to Food with Back. PIN code and filters are sheets on the list, not routes. The routes `restaurants/…` of the proposal below are replaced by these.

Buying: `cart` -> `order-review` (titled Checkout) -> `orders/confirmation/[orderId]` -> `orders/[orderId]` or the shop. The confirmation replaces the checkout, so going back never returns to it. An order that was given up with Cancel This Order opens `orders/[orderId]` instead.

A protected screen that is opened directly first restores the session (`(protected)/_layout.tsx`).

Service discovery and transactional flows are stack routes pushed from Home or a tab. Modal/bottom-sheet routes handle filters, date/time selection, address selection, confirmations, and secondary actions.

## Proposed route map

```text
app/
  (public)/
    onboarding
    login
    register
    recover
  (customer)/
    (tabs)/
      home
      bookings/index
      orders/index
      profile/index
    pandits/index
    pandits/[panditId]
    pandits/[panditId]/reviews
    booking/new
    booking/[bookingId]
    booking/[bookingId]/payment
    booking/[bookingId]/confirmation
    samagri/index
    samagri/[productId]
    cart/[cartId]
    checkout/[orderId]
    restaurants/index
    restaurants/[restaurantId]
    restaurants/[restaurantId]/menu
    delivery/new
    delivery/[deliveryRequestId]
    addresses/index
    addresses/edit
    notifications/index
    favorites/index
    payment-methods/index
    support/index
    settings/index
```

The names above are route recommendations, not new product requirements. Missing flows remain approval-gated.

## Guards and deep links

- Anonymous users may browse Home, pandit listings/details, products, restaurants, and Search. Booking, ordering, payment, favorites, reviews, profile, addresses, and payment methods require authentication.
- Customer routes require a valid access token; expired access tokens use refresh once, then redirect to login while preserving an allowed return path.
- A deep link to a customer-owned resource performs an authorized fetch; it must not infer access from route parameters.
- Payment and booking confirmation deep links require server state checks and show pending/expired/failed states.
- Logout resets navigation state and clears secure credentials and customer-scoped client state.

## Back behavior

Back from a form with unsaved changes prompts according to the form policy. Back from a payment reservation must not silently cancel or imply success. The server remains authoritative for cancellation/expiry. Tab switching preserves list scroll/filter state only for the active session unless product approval says otherwise.

## Navigation data contracts

Pass opaque IDs and small display context only; fetch authoritative detail data on the destination. Do not pass payment secrets, full entities, or mutable totals through navigation params. Query invalidation/refetch is the source of truth after booking/order/payment mutations.

## Accessibility and failure behavior

Every route has a screen title, semantic focus order, accessible tab labels, and an error boundary. Offline or stale screens show last known safe read data with a retry action. Booking, payment, and order mutations are never queued offline; forms preserve safe user input and show a clear retry-when-online action. Mutation buttons are disabled while the command is pending and remain idempotent server-side.
