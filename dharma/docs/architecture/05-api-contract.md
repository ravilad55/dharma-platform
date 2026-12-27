# 05 API Contract

## Conventions

Base path: `/api/v1`. JSON uses camelCase. All protected requests use `Authorization: Bearer <access-token>`. Mutating commands that can be retried accept `Idempotency-Key`; the server binds the key to authenticated subject, route, normalized request, and a durable result. Responses use DTOs, never EF entities. Errors use RFC 7807 ProblemDetails with stable `code`, `traceId`, and field errors where relevant.

Pagination uses `pageSize` with a server maximum and an opaque `nextCursor` for collections. Money returns `{ amountMinor, currency }`. Timestamps are ISO-8601 UTC; scheduled records also return timezone.

## Identity and customer

| Method | Route | Auth | Request/response summary |
|---|---|---|---|
| POST | `/auth/otp/request` | Public | phone number -> masked delivery/expiry metadata; 202; rate-limit/validation errors |
| POST | `/auth/otp/verify` | Public | phone, OTP, display name on first use -> customer/session DTO; 200/201; invalid/expired/replayed OTP errors |
| POST | `/auth/register` | Public | phone OTP proof, display name, optional email -> customer/session DTO; 201; validation/duplicate errors |
| POST | `/auth/login` | Public | phone OTP proof -> access/refresh session DTO; 200; invalid/locked/rate-limited errors |
| POST | `/auth/refresh` | Public with refresh token | refresh token -> rotated session; revoked/expired errors |
| POST | `/auth/logout` | Customer | optional current/all session choice -> 204; idempotent |
| GET | `/users/profile` | Customer | -> profile DTO |
| PUT | `/users/profile` | Customer | editable profile fields -> updated profile; validation |
| GET | `/users/addresses` | Customer | paginated addresses -> list |
| POST | `/users/addresses` | Customer | address payload -> address; idempotency recommended |
| PUT | `/users/addresses/{id}` | Customer | editable address -> address; owner check |
| DELETE | `/users/addresses/{id}` | Customer | -> 204; default/used address policy applies |
| POST | `/users/addresses/{id}/default` | Customer | -> address/204; idempotent |
| GET | `/notifications` | Customer | paginated notifications/unread count |
| POST | `/devices` | Customer | FCM token/platform -> registration; idempotent |
| POST | `/notifications/{id}/read` | Customer | -> 204; owner check |

Phone OTP is the primary registration/login method. OTPs expire after the configured short lifetime, are single-use, have bounded resend/verify attempts, and are rate-limited by phone, device, and IP. Email is an optional associated account field; social login is not a V1 API.

## Discovery

| Method | Route | Auth | Request/response summary |
|---|---|---|---|
| GET | `/pandits` | Browse policy | query, location, service, language, rating, price, sort, cursor -> paginated summary DTOs |
| GET | `/pandits/{id}` | Browse policy | -> published detail DTO |
| GET | `/pandits/{id}/availability` | Customer | date/range/service -> available slots and timezone |
| GET | `/pandits/{id}/reviews` | Browse policy | cursor -> moderated review DTOs |
| GET | `/products` | Browse policy | query/category/price/availability/cursor -> product DTOs |
| GET | `/products/{id}` | Browse policy | -> product detail |
| GET | `/product-categories` | Browse policy | -> category tree/list |
| GET | `/food/outlets` | Anonymous | search/kind/service/openNow/pin/deliversToPin/page/pageSize -> restaurants and cloud kitchens ([31](31-food-catalogue.md); replaces `/restaurants`) |
| GET | `/food/outlets/{outletId}` | Anonymous | pin (optional) -> public outlet details |
| GET | `/food/outlets/{outletId}/serviceability` | Anonymous | pin (required) -> takeaway and delivery for this PIN code |
| GET | `/food/outlets/{outletId}/menu` | Anonymous | -> published menu; `ETag` |
| GET | `/food/outlets/{outletId}/menu/items/{itemId}` | Anonymous | -> one dish with sizes and add-ons; `ETag` |
| GET | `/food/outlets/{outletId}/menu/items/{itemId}/image` | Anonymous | size (`small`, `large`) -> picture as WebP, only for dishes of the public menu |
| GET | `/home` | Anonymous/customer | location and optional auth context -> service shortcuts, recommendations, upcoming booking summary, unread count; partial section failures are represented per section |
| GET | `/search` | Anonymous/customer | query, location, type filters, cursor -> grouped pandit/product/restaurant results; never booking/inventory authority |
| GET | `/places/autocomplete` | Customer | query/location bias -> place predictions; provider data is validated server-side |
| GET | `/places/{id}` | Customer | -> normalized place/address candidate |

All filters are validated and bounded. Search results may be eventually consistent; detail endpoints read MySQL-backed published data when correctness matters.

## Booking

| Method | Route | Auth | Request/response summary |
|---|---|---|---|
| POST | `/bookings/reservations` | Customer | panditId, serviceId, date/time, addressId, notes -> reservation with expiry, totals, payment reference; idempotency required |
| POST | `/bookings/{id}/payment-intent` | Customer | reservation -> payment intent DTO; idempotency required |
| GET | `/bookings/{id}` | Customer/authorized partner/admin | -> booking detail/status/payment summary |
| GET | `/bookings` | Customer | status/cursor -> customer-owned bookings |
| POST | `/bookings/{id}/reschedule` | Customer | new slot/address/notes -> updated reservation/booking; idempotency required |
| POST | `/bookings/{id}/cancel` | Customer | reason -> cancelled booking; idempotency required |

Reservation and payment are distinct so the ten-minute hold is explicit. The final confirmation is produced by the server after Payment verification, not by a client success callback.

## Orders

| Method | Route | Auth | Request/response summary |
|---|---|---|---|
| GET | `/cart` | Customer | the customer's only cart: lines and totals at the accepted prices, and `priceChanged`, `currentUnitPrice`, `unitPriceDifference`, `currentSubtotal` per line, `hasPriceChanges`, `currentSubtotal`, `currentTotal` for the cart; `shopId` is null while it is empty |
| POST | `/cart/items` | Customer | `productId`, `quantity` -> cart; `409 cart_shop_conflict` while the cart has products of another shop |
| PUT | `/cart/items/{itemId}` | Customer | `quantity` -> cart; the accepted price stays |
| PUT | `/cart/items/{itemId}/accepted-price` | Customer | `unitPrice` as shown to the customer -> cart; `409 cart_price_changed` if the catalogue has another price by now; repeatable without a key ([28-C §8.4](28-stage-c-checkout-design.md)) |
| DELETE | `/cart/items/{itemId}` | Customer | -> cart |
| DELETE | `/cart` | Customer | -> empty cart |
| POST | `/orders` | Customer | `addressId` -> 201 with the pending order from the customer's cart, its stock reserved; `Idempotency-Key` required, a repetition gets the same answer; errors in [28-C §7.2](28-stage-c-checkout-design.md) |
| GET | `/orders` | Customer | `page`/`pageSize` -> own orders newest first with summary DTOs; page size maximum 100; CUSTOMER JWT only |
| GET | `/orders/{id}` | Customer | -> own order with immutable item and delivery-address snapshots; 404 for an unknown or unowned order |
| POST | `/orders/{id}/cancel` | Customer | no body -> the cancelled order, its stock released; only while `Pending`; `Idempotency-Key` required |
| POST | `/checkout` | Customer | cart ID, address ID, payment method reference -> server quote/order/payment state; idempotency required; 201/202 |

Order item prices and names are server snapshots. Client totals are advisory.

### Customer order history contract (ORDER-08)

`GET /api/v1/orders` and `GET /api/v1/orders/{orderId}` are implemented in the Order module and require a `CUSTOMER` access token; anonymous calls return 401.

- **Ownership.** The customer identity is taken only from the JWT `sub` claim. `customerId` is never accepted from the query string, body, or path, and both queries are customer-scoped in the persistence layer, so another customer's order is never loaded. An unknown order and another customer's order are indistinguishable: both return a generic 404 ProblemDetails that contains no order data.
- **Pagination.** `GET /api/v1/orders` accepts `page` (default 1) and `pageSize` (default 20, maximum 100) and returns `{ items, page, pageSize, totalCount }`, the same envelope used by the catalog list endpoints. Invalid paging returns 400 ProblemDetails with code `orders_pagination_invalid`. Orders are ordered newest first by `createdAtUtc`.
- **List DTO.** `items[]` exposes only `id`, `orderNumber`, `status`, `subtotal`, `deliveryCharge`, `serviceCharge`, `total`, `currency`, and `createdAtUtc`. No customer, shop, idempotency, or audit fields are exposed. `serviceCharge` is the residual component of the charged total (`total - subtotal - deliveryCharge`) and is `0` while orders charge only the product subtotal.
- **Detail DTO.** `GET /api/v1/orders/{orderId}` returns the order header (`id`, `orderNumber`, `status`, `createdAtUtc`, `updatedAtUtc`, `subtotal`, `deliveryCharge`, `serviceCharge`, `total`, `currency`), `items[]` (`productId`, `productName`, `sku`, `quantity`, `unitPrice`, `taxAmount`, `discountAmount`, `lineTotal`, `currency`), and `address` (contact name/phone, address lines, city, state, postal code, country, latitude, longitude).
- **Immutable snapshots.** Item names, SKUs, prices, tax, discounts, and line totals come from the order item snapshot written at order creation, and the delivery address comes from the immutable `order_addresses` snapshot. Later catalog or customer-address changes never alter an existing order response, and the live customer address is never returned.
- **Status.** The stored order status is exposed as-is (newly created orders are `Pending`). These endpoints never mutate status and customers cannot change it.

### Staff order reads (Admin API, 2026-12-21, awaiting review)

Host `Dharma.Admin.Api`. `{scope}` is `/api/v1/admin` (role `ADMIN`, every shop) or `/api/v1/partner/shops/{shopId}` (role `POOJA_SHOP`, only the
signed-in owner's shop; otherwise `404 shop_not_found`). Read-only.

| Route | Answer |
|---|---|
| `GET {scope}/orders` | `{ items, page, pageSize, totalCount }`, newest first. Row: `id, orderNumber, shopId, shopName, status, total, currency, itemCount` (order lines)`, createdAtUtc, confirmBeforeUtc` |
| `GET {scope}/orders/summary` | `{ totalCount, statuses: [{ status, count }] }`, all seven statuses, also with 0 |
| `GET {scope}/orders/{orderId}` | The whole order with `shopName`, `confirmBeforeUtc`, amounts, `items`, `history` and `delivery` (`contactName, contactPhone, addressLine1, addressLine2, city, state, postalCode, country`); `ETag`; `Cache-Control: no-store` |

- **Filters** (list and summary): `search` (part of the order number; letters, digits and hyphens, at most 32), `from` (inclusive) and `to` (exclusive),
  both with `Z` or an offset; `shopId` for administrators only. The list also has `status` (numbers 1 to 7, repeated or separated by commas), `page`
  (default 1) and `pageSize` (default 20, at most 100). Invalid values: `400 orders_query_invalid`, naming the field and never repeating the value.
- **Customer data** appears in the details only: never in lists, summaries, errors or application logs.

### Deliver an order (Admin API, 2026-12-21, implemented and validated, not deployed)

`POST {scope}/orders/{orderId}/deliver`, same scopes as above. `OutForDelivery` (5) → `Delivered` (6), final. No body; `If-Match` with the order's version and
`Idempotency-Key`, as for the other staff actions. Answer: the common answer of the order actions with `action: "deliver"`, and `ETag`. It changes no stock and
says nothing about payment; no payment method is required. An order already delivered answers `200` with `changed: false`; any other status `409 order_state_conflict`. Rules:
[28](28-inventory-management.md) §20.8.

### Food partners (Admin API, Phases 1C and 2, 2026-12-27)

`/api/v1/admin/food/**` for administrators and `/api/v1/partner/food/**` for members of a food business. Unlike the conventions above, the list of businesses has
pages (`page`, `pageSize`, `totalCount`). Routes, rights, versions and open decisions: [29](29-restaurant-domain.md) §13. The first application is entered by an administrator; only owners may apply for another business (403 `permission_denied` for everybody else). Customer routes and the delivery area of an outlet: [31](31-food-catalogue.md).

Menus (Phase 2, accepted): `/api/v1/partner/food/outlets/{outletId}/menu/**` for members, and read only `/api/v1/admin/food/outlets/{outletId}/menu` for administrators. Prices are whole paise in `priceMinor`. Routes, versions and codes: [30](30-restaurant-menus.md) §4.

## Delivery

| Method | Route | Auth | Request/response summary |
|---|---|---|---|
| POST | `/delivery-requests` | Customer | pickup/drop address or coordinates, package type, optional orderId -> request/quote/status; idempotency required |
| GET | `/delivery-requests/{id}` | Customer/assigned partner/admin | -> request, assignment, ETA, latest location |
| POST | `/delivery-requests/{id}/cancel` | Customer | reason -> updated request; policy/idempotency |
| GET | `/delivery-requests/{id}/tracking` | Customer/assigned partner/admin | -> status timeline/location/ETA; polling or future realtime channel |
| POST | `/delivery-requests/quote` | Customer | pickup/drop/package -> coverage and INR quote; no mutation |

## Payments and webhook

| Method | Route | Auth | Request/response summary |
|---|---|---|---|
| POST | `/payments` | Customer | explicit booking/order owner and server-calculated amount context -> Stripe INR PaymentIntent; idempotency required; 201/202 |
| GET | `/payments/{id}` | Owner/admin | -> payment status and safe provider reference |
| GET | `/payments/{id}/reconciliation` | Owner/admin | -> payment/booking/order reconciliation status and next-safe-action; no secrets |
| POST | `/payments/{id}/refund` | Admin/system policy | reason/amount -> refund status; idempotency required |
| GET | `/payment-methods` | Customer | -> provider-safe saved methods |
| DELETE | `/payment-methods/{id}` | Customer | -> 204; owner/provider policy |
| POST | `/payments/webhooks/stripe` | Stripe signature | raw verified event -> 2xx after durable deduplication; no user JWT |

Webhook processing is idempotent by provider event ID. Provider signature verification precedes parsing/business handling. A payment success response from mobile is never enough to confirm a booking/order.

## V1 customer APIs omitted from the original contract

| Method | Route | Auth | Request/response, validation, status, idempotency/concurrency |
|---|---|---|---|
| GET | `/users/favorites` | Customer | type/cursor -> owned favorites; 200; target must be published |
| POST | `/users/favorites` | Customer | target type/id -> favorite; 201; idempotency recommended; unique conflict is 409 |
| DELETE | `/users/favorites/{id}` | Customer | -> 204; owner check; idempotent |
| GET | `/users/settings` | Customer | -> locale/preferences/privacy settings; 200 |
| PUT | `/users/settings` | Customer | validated settings with row version -> updated settings; 200/412 on stale version |
| POST | `/reviews` | Customer | completed eligible booking/order, rating, text -> moderation-pending review; 201; one-source uniqueness 409 |
| PUT | `/reviews/{id}` | Customer | editable review before/under approved moderation policy; 200/409 |
| DELETE | `/reviews/{id}` | Customer | -> 204; owner/moderation policy |
| GET | `/support/cases` | Customer | cursor/status -> owned cases; 200 |
| POST | `/support/cases` | Customer | category/subject/message -> case; 201; idempotency required |
| POST | `/support/cases/{id}/messages` | Customer | message -> message; 201; owner/status validation |

## V1 state and concurrency contract

All command endpoints return the current resource state or `202` with a durable operation/status reference when processing is asynchronous. `POST` creation returns `201` and `Location` where a resource is created. `204` is used for successful idempotent deletes/reads. Booking, checkout, payment, delivery quote/request, review, support, and favorite writes require `Idempotency-Key` where retries can duplicate effects. `If-Match`/row version is required for profile/settings/cart mutations where concurrent edits can overwrite data; stale writes return `412`. Cursors use stable `(updatedAt, id)` ordering. Offline mobile clients never queue booking, payment, or order mutations; they preserve input and retry online.

## V1 delivery contract

Delivery states are `REQUESTED`, `QUOTED`, `PAYMENT_PENDING`, `ASSIGNED`, `PICKUP`, `ON_THE_WAY`, `DELIVERED`, `CANCELLED`, and `FAILED`. The customer creates a quote, accepts/pays, then creates/activates a request. Active tracking uses polling with `lastUpdatedAt`; the response is shaped so a later WebSocket/SignalR transport can replace polling without changing state semantics. Coverage/quote/payment/cancellation errors use stable ProblemDetails codes.

## Status and errors

Common codes: `validation_error`, `unauthenticated`, `forbidden`, `not_found`, `conflict`, `slot_unavailable`, `reservation_expired`, `payment_pending`, `payment_failed`, `rate_limited`, `dependency_unavailable`, `idempotency_conflict`, and `internal_error`. Return 400/401/403/404/409/422/429/503 as appropriate; include `Retry-After` for rate limits and temporary dependencies.

## API documentation and compatibility

Publish OpenAPI from the API, require contract review for breaking changes, and generate typed client models only after the contract is approved. Include examples for reservation expiry, duplicate webhook, payment pending, validation, and pagination.
