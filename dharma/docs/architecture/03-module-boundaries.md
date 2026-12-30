# 03 Module Boundaries

## Boundary rules

Each module owns its entities, commands, queries, validation, policies, persistence mappings, and public contracts. Shared kernel is limited to primitives such as IDs, money, pagination, time, ProblemDetails, and event envelope. No module exposes EF entities.

## Identity

- Responsibility: registration/login, JWT access and refresh tokens, session revocation, roles, account status.
- Data: User, RefreshSession, Role, UserRole, audit/security events.
- Commands: RegisterCustomer, Login, RefreshToken, Logout, ChangeProfile, RevokeSessions.
- Queries: CurrentUser, UserRoles.
- APIs: `/auth/register`, `/auth/login`, `/auth/refresh`, `/auth/logout`, `/users/profile`.
- Dependencies: phone OTP provider, optional email association, token/key management.
- Events: UserRegistered, UserRoleChanged, UserDeactivated.

## Customer

- Responsibility: customer preferences, addresses, favorites, customer-facing profile data.
- Data: CustomerProfile, Address, Favorite, CustomerSetting, SupportCase, SupportMessage.
- Commands: Create/Update/DeleteAddress, SetDefaultAddress, Add/RemoveFavorite, UpdatePreferences.
- Queries: Addresses, Favorites, CustomerSummary.
- APIs: `/users/addresses`, `/users/favorites`, `/users/settings`, `/support/cases`, `/home`, `/search`.
- Dependencies: Identity; Maps/geocoding and place lookup; Home aggregation reads published contracts from discovery modules without owning their tables.
- Events: AddressChanged, FavoriteChanged.

## Pandit

- Responsibility: verified pandit profiles, services, availability, ratings/reviews read model, future partner operations.
- Data: Pandit, PanditService, FixedBookableSlot, AvailabilityRule, AvailabilityException, Review, ReviewModeration.
- Commands: future partner Create/UpdateProfile, MaintainService, MaintainAvailability; customer CreateReview, EditReview, DeleteReview, ModerateReview.
- Queries: list/search, detail, availability, reviews.
- APIs: `GET /pandits`, `/pandits/{id}`, `/pandits/{id}/availability`, reviews CRUD subject to completed-booking eligibility.
- Dependencies: Identity partner membership, Booking completed-eligibility contract, OpenSearch.
- Events: PanditVerified, AvailabilityChanged, ReviewPublished.

## PoojaSamagri

- Responsibility: shops, product categories, products, inventory/availability projection.
- Data: PoojaShop, ProductCategory, Product, ProductImage, InventoryItem, InventoryReservation.
- Commands: future partner MaintainProduct, MaintainCategory, UpdateAvailability.
- Queries: products, categories, product detail, search.
- APIs: `/products`, `/product-categories`, shop/product detail.
- Dependencies: Identity partner membership, Order checkout contract, OpenSearch, S3.
- Events: ProductChanged, ProductAvailabilityChanged.

### Identity ↔ PoojaSamagri contracts (implemented)

Shop ownership needs facts from both modules. Each side reads the other only through an interface
in the shared kernel (`Dharma.SharedKernel.Abstractions`), implemented by the module that owns the
data; neither module reads the other's tables.

| Contract | Published by | Used by | What it answers |
|---|---|---|---|
| `IShopOwnershipQuery.CountShopsOwnedByAsync(userId)` | PoojaSamagri | Identity role management | How many shops a user owns, so POOJA_SHOP is not removed from a current owner |
| `IShopOwnerEligibilityCheck.LockAndCheckAsync(userId)` | Identity (`ShopOwnerEligibilityService`) | Shop administration | Whether a user may own a partner shop (exists, active, holds POOJA_SHOP), read under the role-assignment lock that is held until the change commits or rolls back. Used when a partner shop is created, when its ownership changes, and when it is activated (the current owner is checked again) |
| `IUserSummaryQuery.GetUserSummariesAsync(userIds)` | Identity (`UserSummaryQuery`) | Admin shop list and detail | Display name, masked phone and active flag of each known user, in one batched read |

`IUserSummaryQuery` never exposes a full phone number: Identity masks it (`+91******3210`) before it
leaves the module. Details, including the batching and test coverage, are in
[27 Shop Management §2](27-shop-management.md#2-identity-to-shop-user-summary-contract).

## Restaurant

- Responsibility: restaurant profiles, pure-veg eligibility, menus, menu availability, restaurant discovery.
- Data: Restaurant, MenuItem, MenuCategory, RestaurantHours.
- Commands: future partner MaintainRestaurant, MaintainMenu, UpdateAvailability.
- Queries: restaurants, restaurant detail/menu, search.
- APIs: `/restaurants`, `/restaurants/{id}`, menu endpoints.
- Dependencies: Identity partner membership, Order checkout contract, OpenSearch, S3.
- Events: RestaurantChanged, MenuItemChanged.
- Amended 2026-12-26: a food business has outlets, and a menu belongs to an outlet. Food gets its own cart and order domain instead of the Order checkout contract. APIs so far: `/admin/food/**` and `/partner/food/**` on the admin host (Phase 1C accepted; menus in Phase 2 accepted): [29](29-restaurant-domain.md) §13, [30](30-restaurant-menus.md) §4. Tables (Phase 1B, accepted, on no Development or Production database): this module owns `food_businesses` (the only source of the business approval), `food_outlets`, `food_outlet_staff`, `food_outlet_hours` and `food_outlet_closures`; since Phase 2 also `food_menus`, `food_menu_categories`, `food_menu_items`, `food_item_variants`, `food_addon_groups` and `food_addons`, since Phase 3B `food_outlet_service_areas`, and since Phase 4A `food_carts`, `food_cart_items` and `food_cart_item_addons`, with `/food/cart` on the customer host ([32](32-food-cart.md)); since Phase 4B `food_quotes`, with `/food/checkout` there ([33](33-food-checkout.md)); since Phase 4C `food_orders`, `food_order_items`, `food_order_item_addons`, `food_order_contacts` and `food_order_events`, with `/food/orders` there ([34](34-food-orders.md)); since Phase 4D `food_payment_attempts`, `food_payment_events` and `food_payment_notifications`, with `/food/payments` there ([35](35-food-payments.md)). An order also reads the name and phone number of the account, and one address of the customer. For the checkout it reads, through its own small contract, whether an account is active and the PIN code of one address of the customer. Pictures of dishes have their own storage interface, separate from Pooja Samagri.

## Delivery

- Responsibility: delivery request lifecycle, assignment, location snapshots, ETA/status.
- Data: DeliveryRequest, DeliveryAssignment, DeliveryLocation, status history.
- Commands: CreateDeliveryRequest, QuoteDelivery, CancelDeliveryRequest; future partner Accept, Pickup, MarkInTransit, Complete.
- Queries: delivery detail, tracking.
- APIs: `/delivery-requests`, `/delivery-requests/{id}`, `/tracking`.
- Dependencies: Customer address/place contracts, Maps, Identity partner membership, Notification events, Order optional reference.
- Events: DeliveryRequested, PartnerAssigned, DeliveryStatusChanged, DeliveryCompleted.

## Booking

- Responsibility: service selection, slot availability, ten-minute reservation, booking status, reschedule/cancel policy.
- Data: Booking, FixedBookableSlot, BookingSlotReservation, booking status history, BookingReconciliation.
- Commands: CreateReservation, ConfirmAfterPayment, Reschedule, Cancel, ExpireReservation, MarkFinalizationFailed, ReconcileBooking.
- Queries: booking detail, customer bookings, availability.
- APIs: `/bookings`, `/bookings/{id}`, `/bookings/{id}/reschedule`, cancel.
- Dependencies: Pandit fixed slots, Customer address snapshot contract, Payment verification port, Redis, transactional outbox. Notification is event-driven only.
- Events: BookingReserved, BookingConfirmed, BookingExpired, BookingCancelled, BookingRescheduled, BookingFinalizationFailed, BookingAwaitingReconciliation, BookingRefundPending, BookingRefunded.

## Order

- Responsibility: one-merchant cart/checkout, item snapshots, inventory reservation coordination, order status, order history. Separate order type identifies samagri vs restaurant. (Amended 2026-12-26, decision 2 in [29](29-restaurant-domain.md): this module stays with Pooja Samagri; food orders are separate.)
- Data: Order, OrderItem, Cart, CartItem, InventoryReservation reference, order status history.
- Commands: Add/UpdateCartItem, ClearCart, Checkout, CreateOrder, CancelOrder where policy allows, UpdateFulfilmentStatus future partner.
- Queries: cart, order detail, customer order list.
- APIs: `/carts`, `/orders`, `/orders/{id}`.
- Dependencies: PoojaSamagri/Restaurant catalog contracts, Customer address, Payment, Delivery, Notification.
- Events: OrderPlaced, OrderPaid, OrderAccepted, OrderReady, OrderOutForDelivery, OrderDelivered, OrderCancelled.

### Order creation boundary

Before ORDER-07 creates an order, it must acquire the existing customer cart lock and consume `IOrderCartRevalidationService`. The revalidation read comes from MySQL and reloads current catalog price, name, SKU, availability, and merchant ownership; Redis is coordination only. It does not reserve inventory or process payment.

ORDER-07 must create immutable `OrderItem` data through `OrderProductSnapshotFactory` from the revalidated `OrderProductSnapshotData`, never from mobile values or cart totals. It must load the selected customer address through a customer-scoped source and construct its immutable `OrderAddress` through `OrderAddressSnapshotFactory`. Product and address snapshots remain historical data after the transaction commits.

### Transactional order creation

`POST /api/v1/orders` accepts only a customer-selected address ID and requires a customer-scoped `Idempotency-Key`. ORDER-07 acquires the customer cart lock, revalidates the MySQL cart, performs the customer-scoped address lookup, creates immutable product and address snapshots, writes a `Pending` order with its initial status history, clears the cart, and persists the idempotency result in one MySQL transaction. Redis coordinates the lock but is not authoritative.

The idempotency record is unique by customer and key; replaying an identical request returns its original order, while a different request with the same key is rejected. Payment is not performed here. Only future server-side payment verification may transition `Pending` to `Confirmed`. Inventory reservation and decrement remain deferred to the Inventory slice.

### Customer order history

`GET /api/v1/orders` and `GET /api/v1/orders/{orderId}` are implemented by `OrderHistoryService` over `IOrderHistoryStore`; `EfOrderHistoryStore` performs the MySQL reads. API controllers only translate HTTP to the query and map failures to ProblemDetails, so no business or persistence logic sits in the controller.

Every read is customer-scoped. The authenticated customer ID comes from the JWT `sub` claim and is never read from the request, so the store filters orders by `customerId` and optionally `orderId`. An unowned or unknown order is therefore never loaded and returns the same generic 404.

The list endpoint projects only summary columns and uses the `(CustomerId, CreatedAtUtc)` index to page customer history ordered newest first without a filesort. Order details load the order, its item snapshots, and its immutable address snapshot with three customer-scoped queries, avoiding N+1 reads and never touching live catalog or customer-address rows. Both responses are built from the ORDER-03 and ORDER-05 snapshots only, so catalog or address changes never rewrite history. Status is read-only in this slice: `Pending` is exposed as stored, and no transition or payment behaviour is added.

## Payment

- Added 2026-12-29: not built. Payments of food orders are in the Restaurant module, behind `IPaymentGateway` in `Dharma.Shared`; an adapter for a provider belongs here. **No provider is chosen**, although Stripe is named below ([35](35-food-payments.md) §7).
- Responsibility: Stripe INR PaymentIntents, provider references, webhook verification, payment status, void/refund workflow, reconciliation.
- Data: Payment, PaymentAttempt, PaymentWebhookReceipt, Refund, PaymentReconciliation.
- Commands: CreatePaymentIntent, HandleProviderWebhook, VerifyPayment, VoidOrRefund, ReconcilePayment.
- Queries: payment status for authorized owner/admin.
- APIs: `/payments`, `/payments/{id}`, `/payments/{id}/reconciliation`, `/payments/{id}/refund`, `/payments/webhooks/stripe`, `/payment-methods`.
- Dependencies: Stripe, Booking/Order contracts, Identity, outbox.
- Events: PaymentCreated, PaymentSucceeded, PaymentFailed, PaymentExpired, RefundCompleted.

## Notification

- Responsibility: notification templates, preferences, in-app records, push token registration, delivery attempts, optional important-event SMS/email.
- Data: NotificationTemplate, Notification, DeviceToken, NotificationPreference, DeliveryAttempt.
- Commands: RegisterDevice, MarkRead, HandleBusinessEvent.
- Queries: notification list/unread count.
- APIs: `/notifications`, `/notifications/{id}/read`, `/devices`.
- Dependencies: FCM, optional transactional SMS/email provider, SNS/SQS/outbox, Identity.
- Events: NotificationQueued, NotificationSent, NotificationFailed.

## Partner ownership model

Identity owns `PartnerOrganizations`, `PartnerMemberships`, membership role, approval/status, and resource ownership references. Pandit, PoojaSamagri, Restaurant, and Delivery own their resource records but reference an approved organization and enforce membership/assignment policies. A user may hold multiple partner roles through separate memberships. Admin policies are explicit and audited; no Partner App is built in V1. (Amended 2026-12-26 for food businesses, built and tested in Phase 1B step 2, awaits review, on no Development or Production database: Identity stores the organization and its memberships, with one role per user and organization. The approval is stored only in `food_businesses`, module Restaurant.)

## Review ownership

Pandit owns review records and aggregate projections for pandit reviews. Restaurant owns restaurant review records if restaurant reviews are enabled by the customer scope. A customer may create one review per completed eligible booking/order, subject to moderation. Review writes are server-authorized and event updates recalculate aggregates.

## Dependency direction

Identity is foundational. Catalog modules expose published read contracts to Customer/Home/Search and checkout validation. Booking calls a Payment verification port; Payment publishes provider outcomes and never references Booking implementation. Order calls Payment through the same port. Notification, search indexing, cache invalidation, and analytics consume SNS/SQS events only. Delivery may reference an Order ID through an explicit optional FK/contract, not an Order table read.
