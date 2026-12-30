# Customer Screen Inventory

The requirements explicitly document 13 customer screens. The shared state contract below applies to every screen: loading uses skeletons or a blocking progress state only for an action in flight; empty states explain the next useful action; errors use user-safe ProblemDetails mapping with retry; success confirms the completed action; network failure preserves entered input where safe. All screens require accessible labels, touch targets, contrast, and responsive layouts.

## 1. Splash / Onboarding

- Purpose: Introduce Dharma's four services and route to registration/login.
- Entry: App launch, no completed onboarding.
- Exit/navigation: Get Started -> registration; Login -> login; completion -> Home.
- API/data: Local onboarding-completion flag only; no API required.
- Actions/validation: Advance slides, get started, login; no form validation.
- States: Local loading while bootstrapping; empty not applicable; error offers retry/restart.
- Auth: Public. Authorization: none.

## 2. Home

- Purpose: Personalized discovery hub with location, search, services, upcoming booking, recommendations.
- Entry: Authenticated launch or Home tab.
- Exit/navigation: Service cards -> listings/forms; search -> search results; booking/order cards -> detail; notification -> notifications; bottom tabs.
- API/data: profile summary, selected address/location, recommendations, upcoming booking, unread count.
- Actions/validation: Select location/address; search requires non-empty query when submitted; service shortcuts.
- States: Skeleton sections; empty recommendations/upcoming booking; retry per section or whole page; success is navigation/action feedback.
- Auth: Anonymous browsing is allowed; authenticated requests add personalized recommendations, upcoming booking, and unread notifications. Authorization: customer owns private returned data; published discovery data is public.

## 3. Pandit Listing

- Purpose: Compare pandits by service, rating, experience, language, price, and location.
- Entry: Home Pandits, search, back from details.
- Exit/navigation: Pandit card -> details; filter/sort bottom sheet; back/home.
- API/data: paginated `/pandits`, filters, location, search query, facets.
- Actions/validation: Search/filter/sort; date/location filters validated by API schema.
- States: Skeleton list; no results with clear filter/reset action; retry; pagination loading.
- Auth: Anonymous browsing allowed. Authorization: customer-readable published records.

## 4. Pandit Details

- Purpose: Establish trust and expose services before booking.
- Entry: Pandit listing, deep link.
- Exit/navigation: Book Now -> booking details; Reviews -> reviews; back.
- API/data: pandit profile, verification, services, rating, reviews summary.
- Actions/validation: Select service; only active/eligible services may proceed.
- States: Skeleton; unavailable/unpublished pandit state; retry; success is booking navigation.
- Auth: Anonymous browsing allowed. Authorization: published data only.

## 5. Booking Details

- Purpose: Collect pooja, date, time, address, notes and show total.
- Entry: Pandit details Book Now.
- Exit/navigation: Continue to Pay -> reservation/payment; back/cancel.
- API/data: pandit services, availability, addresses, fee calculation.
- Actions/validation: Required service/date/time/address; optional notes; date/time must be future and available; server recalculates totals.
- States: Form loading; no addresses/slots with add/select action; inline validation; submission error preserves values; success creates reservation.
- Auth: Required. Authorization: customer may create own booking.

## 6. Payment / Slot Reservation

- Purpose: Show ten-minute slot hold and collect payment.
- Entry: Successful reservation from booking details.
- Exit/navigation: Pay -> provider UI/result; expiry/failure -> retry or booking restart; back preserves the server-side reservation state and never implies cancellation or success.
- API/data: reservation expiry, booking draft, payment intent, totals.
- Actions/validation: Pay only before expiry; payment-provider validation; no client final confirmation.
- States: Countdown; payment unavailable/expired; retry safe with idempotency; success waits for server-confirmed status.
- Auth: Required. Authorization: reservation owner.

## 7. Booking Confirmation

- Purpose: Confirm server-authoritative booking and show reference.
- Entry: verified payment plus confirmed booking; booking deep link.
- Exit/navigation: View Booking -> booking detail; Bookings tab/home.
- API/data: confirmed booking, reference, schedule, address, payment summary.
- Actions/validation: View booking; no mutation.
- States: Loading while polling/retrieving confirmation; missing/pending state explains server verification; error retry.
- Auth: Required. Authorization: booking owner or permitted admin/partner.

## 8. Pooja Samagri

- Purpose: Browse categories/products and maintain a sticky cart.
- Entry: Home Samagri, Orders/cart.
- Exit/navigation: product detail if approved; cart -> checkout/order; back.
- API/data: categories, paginated products, availability, cart.
- Actions/validation: Search/filter; quantity min/max and availability; cart mutations idempotent or serialized.
- States: Skeleton; no products; retry; cart update success/error.
- Auth: Browse policy open; cart/order requires auth. Authorization: customer owns cart.

## 9. Pure Veg Restaurants

- Purpose: Discover nearby verified pure-veg restaurants by rating, ETA, price, offers.
- Entry: Home Pure Veg, search.
- Exit/navigation: restaurant detail/menu (required to order but not explicitly wireframed); back.
- API/data: location, restaurant list, filters/facets.
- Actions/validation: Search/filter; location required for nearby results.
- States: Skeleton; no restaurants; retry/pagination.
- Auth: Browse policy open or auth approval. Authorization: published restaurant records.

**As built (2026-12-27; the food cart 2026-12-28; ordering 2026-12-30)** as "Restaurants & Cloud Kitchens". Requests and rules: `architecture/31-food-catalogue.md` §8, `architecture/32-food-cart.md` §7 and `architecture/37-food-ordering-app.md`.

| Screen | Shows |
|---|---|
| List | Name, kind, city, open or closed, delivery to the PIN code, takeaway, dine-in. Search, filters, 20 more at the end |
| PIN code (sheet) | Six digits, or the one of the selected address |
| Filters (sheet) | Kind, services, open now, delivers to the PIN code; the number of results |
| Outlet | Hours, services, FSSAI number, menu with categories. A restaurant's address; of a cloud kitchen only city and state |
| Dish | Large picture, mark, sizes, add-ons with their rules, price of the choices, quantity, Add to Food Cart |
| Food Cart | Outlet, dishes with choices, quantity, price and changes of price, what cannot be ordered, subtotal of the server. Own states for empty, expired and outlet not available |
| Food Checkout | Delivery or takeaway, address or place of collection, dishes, amounts of the server, payment method. Own states for changed prices, everything that stands in the way, and an order without an answer |
| Payment | Pay, waiting, failed, too late, under review |
| Confirmation | Number, time, total, payment, address or place of collection |
| Food Orders, Food Order | State of the order and of the payment, what has happened and when, why it has ended, dishes, amounts, address. No time of delivery and no position |
| Questions | Before a cart of another place is replaced, before an expired one is replaced, before the cart is emptied, before a cash order |

- Every screen has a loading, empty, failed and offline state with Try Again.
- Vegetarian marks are the restaurant's own statement, and the app says so.
- Not built, because the API has none of it: ratings, delivery time, offers, distance, pictures of outlets.
- Signing in is required, like everywhere in the app.

## 10. Delivery Partner Request

- Purpose: Create a simple delivery request with pickup, drop, package.
- Entry: Home Delivery.
- Exit/navigation: Find Partner -> request/tracking; back.
- API/data: addresses/map places, package options, quote/availability if supported.
- Actions/validation: pickup/drop required and distinct; package required; map coordinates validated server-side.
- States: Map/address loading; no service coverage; validation and request failure; success shows request/tracking.
- Auth: Required. Authorization: customer creates own request.

## 11. Live Delivery Tracking

- Purpose: Show map, partner identity, lifecycle, and ETA.
- Entry: delivery request, order detail, notification.
- Exit/navigation: back/orders; support action only if approved.
- API/data: delivery status, assignment, partner summary, location/ETA.
- Actions/validation: refresh/poll/subscription; no editable tracking data.
- States: map/loading; unassigned or no location; stale/error with last update and retry; delivered success.
- Auth: Required. Authorization: request/order owner, assigned partner, admin.

## 12. My Bookings

- Purpose: Upcoming, completed, cancelled booking history.
- Entry: bottom Bookings, profile, confirmation.
- Exit/navigation: booking detail; reschedule flow; tabs; back.
- API/data: paginated customer bookings grouped by status.
- Actions/validation: reschedule/cancel subject to server policy; filters/tabs.
- States: skeleton; per-tab empty; retry/pagination; mutation confirmation.
- Auth: Required. Authorization: customer-owned bookings.

## 13. Profile

- Purpose: Account management and links to addresses, payment methods, bookings, orders, notifications, favorites, help, settings.
- Entry: bottom Profile.
- Exit/navigation: child management screens; logout -> public onboarding/login.
- API/data: current profile, unread notification count, summary.
- Actions/validation: logout confirmation; child-specific validation.
- States: profile skeleton; missing optional data; retry; logout success clears session.
- Auth: Required. Authorization: own profile only.

## Supporting screens named by the information architecture

The requirements name these additional customer screens without full wireframes. They still receive an implementation contract here; product-specific policies remain approval-gated.

### Login and Registration

- Purpose: Create/authenticate a customer session.
- Entry: Onboarding Login/Get Started, expired session, protected-route redirect.
- Exit/navigation: Successful auth -> Home; recovery -> recovery flow; back -> onboarding.
- API/data: Identity endpoints, session state, safe profile summary.
- Actions/validation: Required approved credentials/verification; client schema plus server validation; rate-limit errors are safe.
- States: Form loading/submission; invalid credentials; locked/rate-limited; success persists secure session; network retry preserves safe input.
- Waiting for the session (implemented 2026-12-21, `mobile/src/features/session/SessionPending.tsx`): shown instead of Login when a stored session exists but the server cannot be reached. Try Again, automatic retries for about ten minutes, again when the app returns to the foreground, and Log Out. Login opens only when the server refuses the session.
- Auth: Public. Authorization: registration creates customer only; login returns authorized subject.

### Addresses

- Purpose: List, select, create, edit, delete, and set a default customer address.
- Entry: Profile, booking form, cart/checkout, delivery form.
- Exit/navigation: Return selected address to caller; back to Profile or originating flow.
- API/data: Customer address list/detail, optional Maps/geocoding.
- Actions/validation: Required recipient/address fields; coordinates/postal code policy; default and delete rules server-side.
- States: Skeleton; no addresses with add action; inline validation; retry; saved/deleted confirmation.
- Auth: Required. Authorization: owner-only.

### Payment Methods

- Purpose: View/manage provider-supported payment methods if the product enables management.
- Entry: Profile and payment flow.
- Exit/navigation: Select method -> payment; add/remove -> return.
- API/data: Provider-safe method references only.
- Actions/validation: Provider-controlled add/remove/selection; no card data stored by Dharma.
- States: Loading; empty add-method state; provider/network error; success refreshes list.
- Auth: Required. Authorization: owner-only.

### Booking Detail

- Purpose: Show authoritative schedule, pandit, service, address, totals, payment and current status.
- Entry: Confirmation, My Bookings, notification/deep link.
- Exit/navigation: reschedule/cancel where allowed; back to source.
- API/data: Booking detail/status history/payment summary.
- Actions/validation: Server policy validates reschedule/cancel; mutation idempotency required.
- States: Skeleton; not found/unauthorized; retry; success reflects refreshed server state.
- Auth: Required. Authorization: customer owner, or approved partner/admin policy.

### Orders List and Order Detail

- Purpose: List samagri/restaurant orders and show item, payment, fulfilment, and delivery state.
- Entry: Orders tab, Profile, order confirmation, notification.
- Exit/navigation: order detail -> tracking/support if approved; back.
- API/data: paginated orders, order items, payment/delivery summaries.
- Actions/validation: cancel/reorder/support only under approved policies.
- States: Skeleton; per-filter empty; retry/pagination; mutation confirmation.
- Auth: Required. Authorization: customer-owned orders.

### Cart and Checkout

- Purpose: Review quantities, address, totals, and create a product/restaurant order.
- Entry: Samagri sticky cart or restaurant menu.
- Exit/navigation: back to catalog; submit -> payment/order detail.
- API/data: server cart, catalog snapshots, address, fee/tax/discount quote, payment intent.
- Actions/validation: quantity/availability/address/payment validation; server recalculates totals.
- States: Cart loading; empty cart; changed/unavailable item error; success creates pending/paid order according to payment state.
- Auth: Required. Authorization: customer-owned cart/order.

Mobile, as built in UI phase 3:

- Every amount comes from the cart or order API; the app adds nothing up. There is no payment and no delivery date yet, and no screen claims one.
- One cart change at a time. After an unclear answer the cart is loaded again. The checkout is closed while a product is unavailable or a new price is not accepted.
- A changed price shows the previous price, the new price, the difference per unit and the new totals. Only the button with the new price accepts it, and only that price.
- While the outcome of an order is unknown, cart and address are locked, also after a restart. Try Again repeats the same request with the same key; Cancel This Order ends it.
- The confirmation loads the order by its id and shows its present status. A cancelled order is shown as cancelled, not as a success.

### Product Detail and Restaurant Detail/Menu

- Purpose: Provide the catalog detail required before adding a product or restaurant item.
- Entry: Product/restaurant listing, search, deep link.
- Exit/navigation: add to cart -> cart; back to listing; restaurant menu item selection.
- API/data: published detail, images, availability, price, menu categories/items.
- Actions/validation: quantity and availability; server validates merchant and current price.
- States: Skeleton; unavailable/not found; retry; add-to-cart confirmation/error.
- Auth: Browse policy for detail; authentication required for cart mutation. Authorization: published records/customer cart.

Product Detail is implemented (2026-12-20) with what the API has: name, description, price, one image, category, shop and availability. It has no ratings, original price, discount, stock level, specifications or delivery date, because the API has none.

- The API answers 404 for a product that does not exist, is hidden or is marked as not available. The app cannot tell these apart and says "This product is not available".
- The chosen quantity is added to the cart line. There is no upper limit in the app (decision C9 is open). The stock is checked when the order is placed, not when a product is added.
- If the price changed, the cart asks for the acceptance as before; the product screen only points to it.

### Reviews

- Purpose: Display moderated pandit reviews and aggregate rating.
- Entry: Pandit details Reviews link.
- Exit/navigation: back to pandit detail.
- API/data: paginated moderated reviews and summary.
- Actions/validation: Submission/editing is not defined and must not be implemented without approval.
- States: Skeleton; no reviews; retry/pagination.
- Auth: Browse policy. Authorization: published reviews only.

### Notifications, Favorites, Help & Support, Settings

- Purpose: Notifications manage/read status; Favorites list approved saved entities; Help & Support provides approved contact/case entry; Settings manages approved preferences/session options.
- Entry: Profile and notification deep links.
- Exit/navigation: back to Profile; notification selects an authorized resource.
- API/data: notification list/read/device preferences, favorites, support/settings contracts once approved.
- Actions/validation: read, remove, preference updates; support submission and account actions require explicit policy.
- States: Skeleton; per-section empty; retry; success confirmation without exposing technical errors.
- Auth: Required. Authorization: own data; admin/support access is separate and server-policy controlled.

## Orders, Profile and Saved Addresses as built (phases 4 and 5)

- My Orders shows number, date, status and total. The order list of the API has no products and no status filter, so the cards name no products, and a chosen status makes the app load the remaining pages and filter them itself.
- Order Details shows the status, when the order last changed, items, amounts and address. "Step 3 of 6" follows from the present status, because an order passes through its statuses in a fixed order. There are no times: the API does not return the status history. The article number (SKU) is not shown. Photos come from the product catalogue; a product that no longer exists gets the placeholder.
- Cancelling is offered only while an order is Pending, after a confirmation. The server decides; a refusal loads the real status. A status the app does not know is shown as "Status unavailable".
- Profile shows only the name, and a welcome without it, because the API returns no phone number and no e-mail address. There are no settings, notifications or help.
- Saved Addresses: list, add, edit, delete after a confirmation. All changes are blocked while the outcome of an order is open. Adding an address here does not change the address chosen for the checkout.
- The default address has no switch to remove the default, because the customer would then have none.
- Clearing the cart, cancelling an order, deleting an address and logging out ask first, in a dialog. The way out of an order with an unknown outcome stays on the page, in its notice.
- The cart is a main tab and has no back button.
- In the address form the keyboard goes from field to field, and Save goes to the first field with a problem.
- Log out asks first, ends the session on the server and clears everything cached about the customer.
