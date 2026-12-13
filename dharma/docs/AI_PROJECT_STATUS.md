# Dharma — AI Project Status

> Handover document for AI-assisted development sessions. It records the **actual repository state**
> as inspected on **2026-12-13**, not the intended design. The approved design lives in
> `docs/architecture/` (authoritative decisions: `17-approved-v1-decisions.md`). Where the two differ,
> this file says so explicitly.

- Git root: `dharma-platform/` (the app lives in `dharma-platform/dharma/`)
- Branch: `developer` — HEAD `3e5a51a` (Merge PR #1, `feature/booking-03-availability`)
- Working tree: **uncommitted P0 fixes in progress** (see §3.2)

---

## 1. Current project architecture

| Area | Path | State |
|---|---|---|
| Backend API | `backend/` | ASP.NET Core 8, C#, modular monolith, EF Core 8 + Pomelo MySQL, StackExchange.Redis |
| Customer mobile app | `mobile/` | Expo 57, React Native 0.86, React 19.2, Expo Router, TanStack Query 5, Zustand 5, Axios |
| Admin web portal | — | **Does not exist** (no project in repo) |
| Partner app | — | **Does not exist** |
| Local infra | `docker-compose.yml` | MySQL 8.4, Redis 7, OpenSearch 2.17 (OpenSearch is not used by any code) |
| CI | `dharma/.github/workflows/ci.yml` | **Never runs**: GitHub only reads workflows from the git root (`dharma-platform/.github/`, which is empty) |

### 1.1 Backend structure

```
backend/src/
  Dharma.Api/              Controllers, middleware (CorrelationId, ProblemDetails handler), Program.cs
  Dharma.Infrastructure/   ALL persistence: one DharmaDbContext, EF records, stores, query services,
                           migrations, dev seeders, Redis cache/lock, EF outbox store
  Dharma.Shared/           Abstractions (namespace Dharma.SharedKernel.Abstractions): ICache,
                           IDistributedLock, IEventPublisher, IOutboxStore, IUnitOfWork, ITransactionBoundary
  <Module>/Domain|Application|Infrastructure   for the 10 modules below
```

- Each of the 10 modules (Identity, Customer, Pandit, PoojaSamagri, Restaurant, Delivery, Booking, Order,
  Payment, Notification) has Domain/Application/Infrastructure projects.
- **Only `Identity/Infrastructure` contains code.** Every other module's Infrastructure project is an
  empty `.csproj`; their persistence lives in the shared `Dharma.Infrastructure`, which references all modules.
- **Booking, Delivery, Payment, Notification, Restaurant contain only empty `.csproj` files.**
- Booking slots (`BookingSlot`) live in the **Pandit** module (`Pandit/Domain/BookingSlotModels.cs`),
  although `03-module-boundaries.md` assigns fixed slots/reservations to Booking.
- Cart lives in the Order module.
- Build settings (`Directory.Build.targets`): `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`.
- Dependency-injection fallbacks (`Dharma.Infrastructure/DependencyInjection.cs`):
  - no DB connection string → in-memory identity store and no-op transaction boundary
  - no Redis → `NoOpDistributedLock` and `NoOpAuthRateLimiter`
  - **Uncommitted change:** these fallbacks are now refused outside Development/Test (§3.2).
- Dev startup (Development only, when a connection string is set) runs `MigrateAsync()` plus the catalog and pandit seeders.

### 1.2 Mobile structure

```
mobile/app/
  index.tsx                 bootstrap splash → redirect (onboarding / login / home)
  (onboarding)/             onboarding-1..3
  (public)/                 login, verify-otp
  (protected)/              home, samagri, cart, order-review, address-create, address-select,
                            orders/index, orders/[orderId],
                            pandits/index, pandits/[panditId], service-selected, select-date,
                            available-times, time-selected
mobile/src/
  api/          axios client (single-flight 401 refresh), addresses, cart, catalog, orders, pandits, errors
  auth/         Zustand auth store, SecureStore storage (localStorage fallback on web), device id
  design-system/ tokens, DharmaButton, inputs (Phone/OTP/Password), Skeleton, StateViews, StatusBadge, icons…
  features/     orders/*, pandits/*, samagri/* — formatting helpers + 2 small Zustand selection stores
```

- Screens call `src/api/*` and `useQuery`/`useMutation` directly. There is **no hook/repository layer**,
  which AGENTS.md §8 requires.
- React Hook Form and Zod are installed but **not used anywhere**.
- `src/auth/device.ts` exports a constant `deviceId = "customer-mobile-device"`, shared by all installs.

---

## 2. Completed features and modules

| Slice / feature | Backend | Mobile |
|---|---|---|
| Slice 0 foundation | API host, ProblemDetails, correlation id, health checks, Swagger (dev), outbox tables | Expo/Router scaffold, design tokens |
| Slice 1 phone-OTP authentication | request/verify OTP, refresh rotation + reuse detection, logout, `/me`, auth audit events, Redis rate limits | onboarding, login, OTP verify, secure refresh storage, bootstrap |
| Home | — | Home screen (several tiles are placeholders) |
| Pooja Samagri catalog | categories, product list (paged, search), product detail — anonymous | samagri screen with add-to-cart |
| Cart | CRUD, one shop per cart, Redis lock per customer | cart screen |
| Addresses | CRUD, single default enforced by unique `DefaultForCustomerId` | create/select screens |
| Order checkout (ORDER-06/07) | server-side cart revalidation (price/currency/shop/availability), item and address snapshots, `Idempotency-Key` | order review, place order (idempotency key reused on retry) |
| Order history (ORDER-08/09) | paged list + detail, customer-scoped | orders list and detail screens |
| BOOKING-01 Pandit discovery | list (search/city/service, paged), detail | pandit list and detail screens |
| BOOKING-02 Service selection | `GET /pandits/{id}/services` | service-selected screen (Zustand selection store) |
| BOOKING-03 Availability viewing | `GET /pandits/{id}/availability?date&serviceId` (Asia/Kolkata display) | select-date, available-times, time-selected |

---

## 3. Current implementation progress

### 3.1 Module status

| Module | Status | Notes |
|---|---|---|
| Identity | Mostly done | RBAC is hard-coded: JWT role and `/me` scope are always `CUSTOMER`; `user_roles` is never read. `User.IsActive` is not checked. `MaxSessionsPerUser` and `RefreshTokenIdleLifetime` are unused. `RefreshRequest.DeviceId` is ignored. No production OTP/SMS provider (`DevelopmentOtpProvider` refuses outside Dev/Test). |
| Customer | Partial | Addresses only. No profile, settings, favorites or support. |
| PoojaSamagri (shop/product) | Read-only | `pooja_shops` has no API. No admin CRUD. `LIKE` search does not escape `%`/`_`. |
| Inventory | **Missing** | Only `products.IsAvailable`. No stock reservation, so concurrent checkouts can oversell. |
| Order | Partial | Orders stay `Pending` forever: no payment and no transitions. Delivery fee and tax are hard-coded to 0. |
| Pandit | Read-only | Slots come from the dev seeder only. No availability rules or exceptions, no reviews. |
| Booking | **Missing** | No reservation, hold, state machine or `bookings` table. `booking_slots` has no unique (pandit, start) constraint and no row version. |
| Payment | **Missing** | No Stripe, payments tables or webhooks. |
| Restaurant / Delivery / Notification | **Missing** | Empty projects. |
| Outbox / events | Tables only | `JsonEventPublisher` can enqueue, but nothing calls it. No dispatcher or SNS/SQS. |
| Admin / Partner apps | **Missing** | |

### 3.2 Uncommitted work in progress (working tree, not on any branch)

1. **OTP failure persistence fix**: `backend/src/Identity/Application/AuthService.cs`.
   `VerifyOtpAsync` now records the rejection and throws it *after* the transaction commits. Before this
   change, `EfTransactionBoundary` rolled back the attempt count, the lockout and the failure audit record.
   Covered by the new `backend/tests/Dharma.Unit.Tests/OtpVerificationPersistenceTests.cs` (5 tests).
2. **Required configuration guard**: `backend/src/Dharma.Infrastructure/DependencyInjection.cs`.
   Outside Development/Test, startup throws if `ConnectionStrings:Default` or `Redis:ConnectionString`
   is missing. Covered by the new `backend/tests/Dharma.Unit.Tests/RequiredConfigurationTests.cs`.
3. **Integration test isolation**:
   - new `IsolatedWebApplicationFactory` (Test environment, DB and Redis blanked), now used by
     `ApiFoundationTests` and `AuthApiTests`
   - `RedisMySqlWebApplicationFactory` refuses to delete a database it did not name
4. **Mobile**: `src/api/errors.ts` hides server details for HTTP ≥ 500. All mobile tests were updated
   for RNTL v14's async `render`/`fireEvent`. New order-review tests cover idempotent retry,
   double-submit, unavailable items and the generic 500 message.
5. `Dharma.Unit.Tests.csproj` now references `Dharma.Infrastructure`. This introduced an **MSB3277
   warning**: a `Microsoft.EntityFrameworkCore.Relational` 8.0.13 vs 8.0.20 conflict (it is not
   treated as an error).

---

## 4. Pending tasks and known issues

Ordered by severity. `[fixed-uncommitted]` marks items addressed in the working tree.

### Security / correctness
- [fixed-uncommitted] OTP attempt counter and lockout were rolled back on failure.
- [fixed-uncommitted] Silent no-op lock and rate limiter, and in-memory store, in deployed environments.
- No production OTP provider, so login cannot work outside Dev/Test.
- If `Authentication:SigningKey` is missing in a non-Production environment, `Program.cs` generates a
  random key per process. Tokens then break across instances and restarts (e.g. Staging).
- RBAC is hard-coded to `CUSTOMER`. No partner organizations/memberships or admin roles.
- `User.IsActive` is not enforced at login or refresh.
- Constant mobile `deviceId` defeats per-device limits and session binding.
- Mobile logout does not clear the TanStack Query cache, so the previous user's data can show briefly.
- Login screen has a non-functional password login, forgot-password and sign-up actions
  (`app/(public)/login.tsx:108-144`). This contradicts the approved OTP-only decision.
- `CustomerId()` in controllers throws `UnauthorizedAccessException`, which becomes a **500** instead of a 401.
- Checkout idempotency lookup runs before the transaction. A concurrent request with the same key hits
  the unique index and gets a **500** instead of a replay.
- `users.PhoneLookupHash` stores the plaintext phone number.
- No `UseHttpsRedirection`/HSTS and no general API rate limiter.
- Dev DB password is hard-coded in `appsettings.Development.json` and `DharmaDbContextFactory.cs` (local only).
- Refresh token is stored in `localStorage` on web. `applySession` does not await secure-storage writes.

### Architecture
- Module Infrastructure projects are empty and all persistence is in shared `Dharma.Infrastructure`.
  The architecture tests check only the empty projects, so they pass without enforcing anything.
- Slots are in the Pandit module rather than Booking.
- Mobile has no hook/repository layer, and React Hook Form/Zod are unused.
- Error handling (exception type, try/catch, `Problem()` helper) is duplicated in every controller.
- Anonymous browsing: approved decisions allow anonymous Pandit browsing; `19-pandit-discovery.md`
  requires a CUSTOMER token, and the implementation follows the slice doc. **The docs conflict.**

### Testing / CI / hygiene
- CI workflow is not at the git root, and its integration job has no MySQL/Redis service containers.
- No E2E tests (no Detox or Maestro).
- `/health/ready` has no DB or Redis checks.
- Committed artifacts that should be removed and ignored:
  - `backend/.vs/`
  - `backend/tests/*/TestResults/*.trx` (dated 2026-09; stale)
  - `api-*.log`, `expo-*.log`
  - `Dharma Local MySQL.session.sql`
  - `Dharma.Api.csproj.user`
  - `Dharma.Infrastructure/Class1.cs`

---

## 5. Database schema

MySQL 8.4 via Pomelo. One `DharmaDbContext` (`backend/src/Dharma.Infrastructure/Persistence/DharmaDbContext.cs`).
**Treat the implemented schema as the source of truth**; `04-database-design.md` differs in places (see below).

### 5.1 Migrations (in order)

| Migration | Adds |
|---|---|
| `20260910110046_InitialFoundation` | `outbox_messages`, `inbox_messages` |
| `20260910150149_IdentityFoundation` | `users`, `otp_challenges`, `sessions`, `refresh_token_nodes` |
| `20260910200000_IdentityCustomerAndAudit` | `roles`, `user_roles`, `customer_profiles`, `auth_audit_events`, `users.CreatedBy/UpdatedBy` (hand-written, no `.Designer.cs`) |
| `20260914060320_AddPoojaSamagriCatalog` | `pooja_shops`, `product_categories`, `products` |
| `20260914083949_AddShoppingCart` | `carts`, `cart_items` |
| `20260914182002_AddOrderPersistence` | `orders`, `order_items`, `order_addresses`, `order_status_history` |
| `20260914184510_AddCustomerAddresses` | `customer_addresses` |
| `20260914192252_AddOrderIdempotency` | `order_idempotency_records` |
| `20260915085227_AddCustomerOrderHistoryIndex` | order history index |
| `20260924165458_AddPanditDiscovery` | `pandits`, `pandit_services` |
| `20261016133614_AddBookingSlots` | `booking_slots` |

No schema changes are pending in the working tree.

### 5.2 Key constraints

- **Unique indexes:**
  - `users.PhoneNormalized`
  - `refresh_token_nodes.TokenHash`
  - `carts.CustomerId` (one cart per customer)
  - `cart_items (CartId, ProductId)`
  - `orders.OrderNumber`
  - `order_addresses.OrderId`
  - `products (PoojaShopId, Sku)`
  - `customer_addresses.DefaultForCustomerId` (one default address)
  - `order_idempotency_records (CustomerId, Key)`
  - `product_categories.Name`
  - `roles.Code`
- **Check constraint:** `order_items.Quantity > 0`.
- **Money:** `decimal(18,2)`, currency `varchar(3)` (INR). Pandit `Languages` is stored pipe-delimited.

### 5.3 Differences from `04-database-design.md`

- Money is `decimal(18,2)`, not integer minor units. **Update the doc to match.**
- No `row_version`, `deleted_at` or general `created_by`/`updated_by` columns (only `users` has them).
- The schema has an order-specific `order_idempotency_records`, not a generic `idempotency_records`.
- The schema has `inbox_messages`, not `processed_events`.
- **Not yet created:** inventory, bookings/reservations, payments/webhooks/refunds, restaurants/menus,
  delivery, reviews, favorites, device tokens, partner organizations/memberships, settings, support.

---

## 6. API endpoints implemented

All routes are under `/api/v1`. Errors use ProblemDetails with `code` and `traceId`.

| Method & route | Auth |
|---|---|
| `GET /api/v1` | anonymous |
| `POST /auth/request-otp`, `POST /auth/verify-otp`, `POST /auth/refresh` | anonymous |
| `POST /auth/logout`, `GET /auth/me` | CUSTOMER |
| `GET /product-categories`, `GET /products?categoryId&search&page&pageSize`, `GET /products/{id}` | anonymous |
| `GET /cart`, `POST /cart/items`, `PUT /cart/items/{itemId}`, `DELETE /cart/items/{itemId}`, `DELETE /cart` | CUSTOMER |
| `POST /orders` (header `Idempotency-Key`), `GET /orders?page&pageSize`, `GET /orders/{orderId}` | CUSTOMER |
| `GET /addresses`, `POST /addresses`, `PUT /addresses/{id}`, `DELETE /addresses/{id}` | CUSTOMER |
| `GET /pandits?search&city&service&page&pageSize`, `GET /pandits/{id}`, `GET /pandits/{id}/services`, `GET /pandits/{id}/availability?date&serviceId` | CUSTOMER |
| `GET /health/live`, `GET /health/ready` (outside `/api/v1`) | anonymous |

**External integrations: none.** No Stripe, FCM, Google Maps, SMS, OpenSearch, S3 or SNS/SQS.

---

## 7. Tests executed and their results

Run on **2026-12-13** against the working tree, including the uncommitted changes in §3.2.

| Suite | Command | Result |
|---|---|---|
| Backend unit | `dotnet test backend/tests/Dharma.Unit.Tests` | **89 passed, 0 failed** (includes theory cases; build has an MSB3277 warning) |
| Backend architecture | `dotnet test backend/tests/Dharma.Architecture.Tests` | **5 passed, 0 failed** |
| Mobile (Jest) | `npx jest --runInBand` in `mobile/` | JEST_RESULT_PLACEHOLDER |
| Backend integration | — | **Not run.** It needs MySQL and Redis on localhost, and its fixture creates and drops a per-run database and runs migrations. |
| Mobile typecheck / lint | — | Not run |
| E2E | — | None exist |

The committed `TestResults/*.trx` files date from 2026-09 and are **not** current results.

---

## 8. Important technical decisions

From `17-approved-v1-decisions.md` unless noted:

- Modular monolith, no microservices in V1. MySQL is the system of record. Redis is used for locks,
  rate limits and cache only.
- **Auth:** phone OTP only (social login deferred); short-lived JWTs (10 min); rotating refresh tokens,
  hashed at rest; reuse of a refresh token revokes the whole family.
- **Booking:** fixed canonical slots; Redis `SET NX PX` lock with owner token; 10-minute hold; a
  conditional MySQL transaction is authoritative; explicit state machine
  (RESERVED → PAYMENT_PENDING → CONFIRMED …, with reconciliation and refund paths).
- **Payments:** Stripe PaymentIntent in INR; signed webhooks are authoritative; never trust client
  payment confirmation.
- One merchant per cart/order. Immutable price/address snapshots on orders and bookings. Finite
  inventory uses an optimistic reservation.
- **Events:** transactional outbox → SNS/SQS; idempotent consumers.
- Partner and Admin are future clients, but V1 must implement their ownership/RBAC model.
- **Implemented choices (slice docs 19–21):**
  - Pandit discovery requires a CUSTOMER token.
  - Availability is displayed in Asia/Kolkata and stored in UTC.
  - Booking slots are read-only in BOOKING-03.
- **Mobile:** TanStack Query for server state; Zustand only for auth and transient selections
  (`orderReviewStore`, `serviceSelectionStore`).

---

## 9. Exact next steps

1. **Finish and commit the in-progress P0 work** (§3.2):
   - resolve the MSB3277 EF Relational version conflict in `Dharma.Unit.Tests.csproj` (align on 8.0.20)
   - run the integration suite against a local docker-compose MySQL and Redis
   - commit on a feature branch and open a PR to `developer`
2. **Remaining P0 fixes:**
   - fail startup when `Authentication:SigningKey` is missing in any non-Development/Test environment
   - enforce `User.IsActive`
   - return 401 (not 500) from `CustomerId()`
   - replay on an idempotency unique-key race instead of returning 500
   - generate a per-install UUID `deviceId` (persisted in SecureStore)
   - clear the TanStack Query cache on logout
3. **CI:**
   - move the workflow to `dharma-platform/.github/workflows/`, with working-directory paths adjusted
   - add MySQL 8.4 and Redis 7 service containers to the integration job
4. **Repo hygiene:** remove the committed artifacts listed in §4 and extend `.gitignore`.
5. **Architecture decisions needed from the owner before coding (STOP points per AGENTS.md §13):**
   - (a) move persistence into module Infrastructure projects, or formally accept the shared
     `Dharma.Infrastructure`, and fix the architecture tests either way
   - (b) move slots from Pandit to Booking
   - (c) RBAC and partner-membership model
   - (d) anonymous browsing (resolve the doc 17 vs doc 19 conflict)
   - (e) remove the password-login UI
6. **Mobile layering:** introduce feature hooks/repositories and migrate forms to React Hook Form + Zod.
7. **Next feature slices:**
   - BOOKING-04 slot reservation: unique slot constraint and row version, 10-minute hold, Redis lock,
     idempotency, state machine
   - Payment (Stripe PaymentIntent, webhooks, reconciliation)
   - Order payment and status transitions
   - Inventory reservation
   - Production SMS OTP provider
8. **Later:** Restaurant/menu → Delivery → Notifications (FCM) → reviews/favorites/profile/settings
   → OpenSearch search → E2E tests → Admin web portal and Partner app.
