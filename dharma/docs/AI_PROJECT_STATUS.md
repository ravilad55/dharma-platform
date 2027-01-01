# Dharma — AI Project Status

> Handover document for AI-assisted development sessions. It records the **actual repository state**
> as inspected on **2026-12-13**, not the intended design. The approved design lives in
> `docs/architecture/` (authoritative decisions: `17-approved-v1-decisions.md`). Where the two differ,
> this file says so explicitly.

- Git root: `dharma-platform/` (the app lives in `dharma-platform/dharma/`)
- Branch: `developer` — HEAD `3e5a51a` (Merge PR #1, `feature/booking-03-availability`)
- Branch update: P0 fixes from §3.2 were committed as `0805c2a` on `feature/admin-panel-project`.
- Admin portal Phase 1 (frontend only) is in progress on this branch; see §10.
- Admin scope (2026-12-14): E-commerce Admin first, then Pandit Management, then Booking Management;
  Restaurant needs separate approval. See §14. (Since 2026-12-26 food is the top priority: §29.)
- Backend authorization phase (2026-12-14): database roles, admin OTP login, policies,
  first-admin bootstrap, CORS. See §11.
- Admin API host split (2026-12-14): new `Dharma.Admin.Api` (audience `dharma-admin-api`)
  next to the customer `Dharma.Api`, same modules/infrastructure/database. See §12 and
  `docs/architecture/22-admin-api-host.md`.
- E-commerce Admin Phase 1.5, Shop Management (2026-12-16): Steps 1–8 and the corrections R1 and R4 are
  accepted. Steps 1–8 are in commit `7b3c6a3`, with the original R4 constraint. R1, R4 and the associated
  documentation are included in the Shop Management changeset that follows it. The corrected shop
  migration is applied to the local development database and verified there (§20.4). That is not
  production readiness. Everything that is still open is listed in
  `docs/architecture/27-shop-management.md` §9.5.
- E-commerce Admin Phase 2, Inventory (2026-12-18): step 1 and parts 1, 2, 3A, 3B.1 (opening stock), 3B.2 (stock
  receipts), 3B.3 (adjustments and write-offs) and 3B.4 (physical stock counts) of step 2 are accepted. Part 4, the
  Admin API endpoints of step 2 (the five changes, product stock and movement history, for administrators and shop
  owners; doc 28 §19.9), is accepted. Part 5.1, the read-only stock
  details in the Admin Portal (overview and movement history, §22), is accepted, with its browser smoke check (5.1.1).
  Part 5.2, the portal's opening stock and stock receipt forms (§23), is accepted, with its cross-tab and
  conflict-recovery correction. Part 5.3, the portal's stock adjustment and stock write-off forms (§24), is accepted.
  Part 5.4, the portal's physical stock count and reconciliation (§25), is accepted. Part 5.5, the end-to-end test of the
  inventory portal against the real Admin API in the Test environment (§26), is done (2026-12-18) and awaits its review.
  Phase 6 stage A, the order actions without stock effect (§27), is complete and accepted for development (2026-12-19). Stage B: steps B1 (migration and database proofs), B2 (reservation rules and transaction service) and B3 (order actions with reserved stock, dispatch) are accepted, as is step B4 (expiry worker); step B5 (stock history API and portal) is implemented and awaits review.
  Inventory is **not** production-ready: reservations (M4), Checkout integration and the release prerequisites in §26.3 are open.
  Quantities must be JSON numbers: `"5"` and fractions are refused. Two flaky MySQL tests were stabilised without weakening them: a count test's
  data, and per-test root connections in the runtime grants tests. Final validation: every suite is green, and the inventory set passed 229/229
  three times in a row (doc 28 §19.9).
  **Release prerequisite:** the correlation id on the log line of unhandled exceptions (host-wide, a separate task,
  still open; see also R3). Roadmap: doc 28 §15 and §19.1. The inventory migrations are not applied to the development database, so **do not start `Dharma.Api`
  in Development from a version that contains them**: it would apply them. See §21.
- Order delivery (2026-12-21): staff mark a dispatched order as delivered, in the Admin API and in the portal. Validated end to end on the isolated
  test stack, **not deployed anywhere**. Done and pending: §14; details: §27.
- Master roadmap (2026-12-21): mobile UI modernisation, then SMS and sign-in security, payments, production readiness, one after the other. The first is
  implemented and **awaits review by the product owner**; the others must not start before. See §28.

---

## 1. Current project architecture

| Area | Path | State |
|---|---|---|
| Backend API | `backend/` | ASP.NET Core 8, C#, modular monolith, EF Core 8 + Pomelo MySQL, StackExchange.Redis |
| Customer mobile app | `mobile/` | Expo 57, React Native 0.86, React 19.2, Expo Router, TanStack Query 5, Zustand 5, Axios |
| Admin API | `backend/src/Dharma.Admin.Api/` | Second host over the same monolith (port 5100, audience `dharma-admin-api`); see §12 |
| Admin web portal | `admin/` | React 19 + Vite 8 + MUI 9. Working pages (2026-12-15): Shops, Product categories, Products, Roles & permissions, and My shop products for shop owners. The dashboard shows no figures yet; the other entries are placeholders. Talks to the Admin API (Vite proxy → 5100); needs a bootstrapped ADMIN or a POOJA_SHOP account (see §11, §12). |
| Partner app | — | **Does not exist** |
| Local infra | `docker-compose.yml` | MySQL 8.4, Redis 7, OpenSearch 2.17 (OpenSearch is not used by any code) |
| Test infra | `docker-compose.test.yml` | Isolated Compose project `dharma-test`: MySQL 127.0.0.1:3307, Redis 127.0.0.1:6380, own volumes. Only target allowed for database-backed tests. |
| CI | `dharma/.github/workflows/ci.yml` | **Never runs**: GitHub only reads workflows from the git root (`dharma-platform/.github/`, which is empty) |

### 1.1 Backend structure

```
backend/src/
  Dharma.Api/              Customer host: Program.cs, CustomerOnly policy, customer controllers
  Dharma.Admin.Api/        Admin host: Program.cs, per-request admin authorization, admin/partner/catalog
                           controllers, bootstrap-admin CLI (see §12)
  Dharma.Api.Hosting/      Shared host plumbing: JWT bearer, ProblemDetails, CORS, correlation id,
                           Swagger, health, /api/v1 info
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
- **Booking, Delivery, Payment, Notification contain only empty `.csproj` files.** Restaurant has domain rules, persistence and admin-host APIs (§29).
- Booking slots (`BookingSlot`) live in the **Pandit** module (`Pandit/Domain/BookingSlotModels.cs`),
  although `03-module-boundaries.md` assigns fixed slots/reservations to Booking.
- Cart lives in the Order module.
- Build settings (`Directory.Build.targets`): `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`.
- Dependency-injection fallbacks (`Dharma.Infrastructure/DependencyInjection.cs`):
  - no DB connection string → in-memory identity store and no-op transaction boundary
    (works only in the `Test` environment: in `Development`, DI validation fails at startup because
    the catalog/order services require `DharmaDbContext`)
  - no Redis → `NoOpDistributedLock` and `NoOpAuthRateLimiter`
  - **Uncommitted change:** these fallbacks are now refused outside Development/Test (§3.2).
- No host migrates or seeds at start, in any environment (since 2026-12-26). `dharma-migrate` does both: [`development/database-migrations.md`](development/database-migrations.md).

### 1.2 Mobile structure

```
mobile/app/
  index.tsx                 bootstrap splash → redirect (onboarding / login / home)
  (onboarding)/             onboarding-1..3
  (public)/                 login, verify-otp
  (protected)/              home, samagri, cart, order-review, address-create, address-select,
                            orders/index, orders/[orderId],
                            pandits/index, pandits/[panditId], service-selected, select-date,
                            available-times, time-selected,
                            food/index, food/[outletId], food/[outletId]/items/[itemId] (§29)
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
| Identity | Mostly done | Roles come from `user_roles` (JWT role claims, `/me` `roles`); admin OTP login; first-admin bootstrap command (§11). `User.IsActive` is checked only by the admin login, not by customer login or refresh. `MaxSessionsPerUser` and `RefreshTokenIdleLifetime` are unused. `RefreshRequest.DeviceId` is ignored. No production OTP/SMS provider (`DevelopmentOtpProvider` refuses outside Dev/Test). |
| Customer | Partial | Addresses only. No profile, settings, favorites or support. |
| PoojaSamagri (shop/product) | Managed (2026-12-15) | Administrators manage shops (§18–§20), categories and products (§16, §17); shop owners manage the products of their own shops. For customers the catalog is read-only, and its `LIKE` search does not escape `%`/`_`. |
| Inventory | **Started** (2026-12-16) | Step 1 and parts 1–3A of step 2: rules, three tables and the transaction infrastructure (doc 28 §19.1). Opening stock, stock receipts, adjustments, write-offs and physical stock counts (parts 3B.1–3B.4, doc 28 §19.4–§19.8) are accepted. Their Admin API endpoints and the two reads (part 4, §19.9) are accepted. The migrations are **not applied to any development database** (§21). The portal reads stock and history (part 5.1, §22, accepted) and sets opening stock and records receipts (part 5.2, §23, accepted), records adjustments and write-offs (part 5.3, §24, accepted), and records physical stock counts (part 5.4, §25, awaiting review). Checkout does not look at the inventory: there is no stock reservation, so concurrent checkouts can still oversell. |
| Order | Partial | Staff can confirm, process, mark ready and cancel; customers can cancel while `Pending` (Phase 6 stage A, §27, accepted 2026-12-19, uncommitted). Stock is reserved, released and deducted, and dispatch and expiry work (stages B and C). Staff can list, search, filter, count and read orders in the Admin API (Admin Orders phase 1, accepted 2026-12-21). Order pages in the portal: phase 2, accepted 2026-12-21. Administrators and shop owners can mark a dispatched order as delivered, in the Admin API and in the portal (2026-12-21, doc 28 §20.8, validated end to end). Not deployed. No payment, no failed deliveries and no returns yet. Delivery fee and tax are hard-coded to 0. |
| Pandit | Read-only | Slots come from the dev seeder only. No availability rules or exceptions, no reviews. |
| Booking | **Missing** | No reservation, hold, state machine or `bookings` table. `booking_slots` has no unique (pandit, start) constraint and no row version. |
| Payment | Food only (2026-12-29) | No provider is chosen, so nothing can be paid online yet. Cash, payment states, webhooks and worker for food orders: [35](architecture/35-food-payments.md); in the app: [37](architecture/37-food-ordering-app.md). Nothing for bookings and Pooja Samagri. |
| Restaurant | Domain rules, 14 tables, APIs on the admin host, portal pages, menus (2026-12-27) | Phases 1A to 1D and 2 (menus) are accepted. Phases 3A, the public read-only API, and 3B, delivery by PIN code, are accepted; 3C, pictures, awaits review (§29). The tables are on no Development or Production database. No app screens. |
| Delivery / Notification | **Missing** | Empty projects. |
| Outbox / events | Tables only | `JsonEventPublisher` can enqueue, but nothing calls it. No dispatcher or SNS/SQS. |
| Admin app | Partial (2026-12-15) | Frontend in `admin/`, backend in `Dharma.Admin.Api`. Done: sign-in and policies (§11, §12), roles and audit trail (§15), categories, products and images (§16, §17), shops (§18–§20). Inventory: stock details and history (§22), opening stock and receipts (§23, awaiting review). Orders: list, counts, details and every order action up to delivery, for administrators and shop owners (§27). Not started: customers, the other inventory changes and the inventory list, payments, delivery, pandits, bookings, dashboard figures. |
| Partner app | **Missing** | |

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
- [fixed-uncommitted] RBAC was hard-coded to `CUSTOMER`. Shop ownership uses `pooja_shops.OwnerUserId` (approved); no partner organizations/memberships.
- [fixed, §15] POOJA_SHOP (and further ADMINs) could be granted only by direct SQL. An administrator now does it on the portal's Roles & permissions page.
- Users created before `user_roles` existed, and the dev-seeded shop owner, have no roles and now get 403 on customer APIs (local DBs only).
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
- `/health/ready` has no DB or Redis checks. Since Phase 6 step B4 the customer API reports its expiry worker there.
- Committed artifacts that should be removed and ignored:
  - `backend/.vs/`
  - `backend/tests/*/TestResults/*.trx` (dated 2026-09; stale)
  - `api-*.log`, `expo-*.log`
  - `Dharma Local MySQL.session.sql`
  - `Dharma.Api.csproj.user`
  - `Dharma.Infrastructure/Class1.cs`

### Technical debt (for review)
- **TD-1: the MySQL server version is detected for every `DbContext`.** Found 2026-12-15 during
  E-commerce Admin Phase 1.5 Step 4. Open; deliberately not fixed in that step.
  - Where: `backend/src/Dharma.Infrastructure/DependencyInjection.cs:61` calls
    `ServerVersion.AutoDetect(connectionString)` inside the `AddDbContext` options callback. EF Core
    runs that callback for every new scoped `DharmaDbContext`, so every request on both API hosts
    (and every test scope) opens a separate MySQL connection just to read the server version.
  - Measured on the isolated test stack:
    - Resolving a `DharmaDbContext` took about 2,050 ms with `Server=localhost` and 50–80 ms with
      `Server=127.0.0.1`. The test MySQL is published on `127.0.0.1:3307` only, so `localhost` first
      tries IPv6 `::1`, is refused, and then falls back to IPv4.
    - Switching the test connection strings to `127.0.0.1` cut the Admin API tests from 8 min 25 s
      to 1 min 8 s, and the integration tests from 18 min 37 s to 1 min 55 s.
  - Exposure:
    - The development MySQL is published on IPv4 and IPv6 (`0.0.0.0` and `[::]:3306`), so local
      hosts using `Server=localhost` pay the extra connection per request but not the 2 s fallback
      (not measured).
    - Any deployment pays one extra connection and round trip per request.
    - The comment in `docker-compose.test.yml` (line 4) still suggests `Server=localhost;Port=3307`
      for `DHARMA_TEST_MYSQL`.
  - Options (none implemented):
    1. Detect once per process and pass the same `ServerVersion` to every `UseMySql` call. A failed
       detection (for example MySQL not up yet at startup) must not be cached; a plain `Lazy<T>`
       caches the exception.
    2. Configure the version (for example `MySqlServerVersion` 8.4) and detect only as a fallback.
       The setting must then follow server upgrades.
    3. `AddDbContextPool` builds options once, but changes context lifetime and state handling. It
       is a larger change.
  - Recommendation: option 1, then remeasure with the probe and suite timings above. The workaround
    in use is `127.0.0.1` in `DHARMA_TEST_MYSQL` (as `docs/development/local-development.md` already
    shows).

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
| `20261214085603_AddAdminAuditEvents` | `admin_audit_events` (§15) |
| `20261214094716_AddProductApprovalStatus` | `products.ApprovalStatus` (§16) |
| `20261214144613_AddShopOperatingModel` (corrected by R4 after `7b3c6a3`, §20.4) | `pooja_shops`: `OperatedBy` and the shop profile columns, an optional owner, a check constraint and an index (doc 27 §7.1) |

The local development database has **these 14 migrations** (checked on 2026-12-16 with read-only
queries). The last one, `AddShopOperatingModel`, was applied on 2026-12-16 after a backup (§20.4).
Since 2026-12-26 no API applies migrations; `dharma-migrate` does. In Development an API stops if the database lacks a migration.

**Pending there, according to these records: six later migrations** (not checked again in the database since 2026-12-16):
`20261216070847_AddInventoryItemsAndMovements`, `20261216144726_AddInventoryStockCounts` (§21), `20261218195916_AddOrderActions`,
`20261219050736_AddInventoryReservations`, `20261221114921_AddDeliverOrderAction` (§27) and
`20261222053057_AddAdminPasswordCredentials` (administrator password sign-in, commit `58c4560`). Starting `Dharma.Api` in Development from this branch
would apply all of them. **Do not start it** until a migration and deployment plan is approved.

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
- **Check constraints:** `order_items.Quantity > 0`, and since the shop migration
  `CK_pooja_shops_OperatedBy_Owner`: a partner shop has an owner and a Dharma shop has none. It
  compares `OperatedBy` byte for byte, so only `Dharma` and `Partner` are accepted (R4, resolved).
- **Money:** `decimal(18,2)`, currency `varchar(3)` (INR). Pandit `Languages` is stored pipe-delimited.

### 5.3 Differences from `04-database-design.md`

- Money is `decimal(18,2)`, not integer minor units. **Update the doc to match.**
- No `row_version`, `deleted_at` or general `created_by`/`updated_by` columns (only `users` has them).
- The schema has an order-specific `order_idempotency_records`, not a generic `idempotency_records`.
- The schema has `inbox_messages`, not `processed_events`.
- **Migrations written, not applied:** `inventory_items`, `inventory_movements`, `inventory_stock_counts` (§21).
- **Not yet created:** bookings/reservations, payments/webhooks/refunds, restaurants/menus,
  delivery, reviews, favorites, device tokens, partner organizations/memberships, settings, support.

---

## 6. API endpoints implemented

All routes are under `/api/v1`. Errors use ProblemDetails with `code` and `traceId`.
As of §12, the admin rows below are served by **`Dharma.Admin.Api`** and the rest by `Dharma.Api`;
see the route table in `docs/architecture/22-admin-api-host.md`. It lists every admin and partner
route; this table lists the shop routes and the customer API.

| Method & route | Auth |
|---|---|
| `GET /api/v1` | anonymous |
| `POST /auth/request-otp`, `POST /auth/verify-otp`, `POST /auth/refresh` | anonymous |
| Admin API: `POST /auth/request-otp`, `/auth/verify-otp`, `/auth/refresh` (replaces `/auth/admin/*`) | anonymous (admin login mode) |
| `POST /auth/logout`, `GET /auth/me` | any authenticated user |
| `GET /admin/shops?page&pageSize&search&operatedBy&status&ownerUserId&sortBy&sortDirection`, `GET /admin/shops/{id}` | ADMIN (`AdminOnly`) |
| `POST /admin/shops`, `PUT /admin/shops/{id}`, `POST /admin/shops/{id}/activate`, `POST /admin/shops/{id}/deactivate`, `PUT /admin/shops/{id}/ownership` | ADMIN (`AdminOnly`); `If-Match` is required on all but the first |
| `GET /partner/shops`, `GET /partner/shops/{shopId}` | POOJA_SHOP (`PoojaShopOnly`) + ownership via `pooja_shops.OwnerUserId` (404 if not owned) |
| `GET /product-categories`, `GET /products?categoryId&search&page&pageSize`, `GET /products/{id}` | anonymous (customer API); ADMIN (admin API) |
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
| Mobile (Jest) | `npx jest --runInBand` in `mobile/` | **No result recorded.** The run was still going when that session ended and was not repeated. |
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
  inventory is reserved under a database row lock (T4, `28-inventory-management.md`).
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
   - ~~enforce `User.IsActive`~~ done for every authenticated customer request (§13.7)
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
   - Order payment (the staff status transitions up to Delivered are implemented, §27)
   - Inventory reservation
   - Production SMS OTP provider
8. **Admin portal:** follow the phased admin scope in §14: E-commerce Admin (roadmap in
   `architecture/24-ecommerce-admin-gap-analysis.md`), then Pandit Management, then Booking
   Management.
9. **Food:** review of Phase 4E, the checkout in the app, and the choice of a payment provider ([36](architecture/36-payment-provider-comparison.md)). Before the launch: requirements L1 to L4 ([31](architecture/31-food-catalogue.md) §7).
10. **Later:** Delivery → Notifications (FCM) →
   reviews/favorites/profile/settings → OpenSearch search → E2E tests → Partner app.

---

## 10. Admin portal — Phase 1 (2026-12-13)

Details, the API mapping and the proposed endpoints are in
[`development/admin-panel-phase-1.md`](development/admin-panel-phase-1.md).

- **Location:** `admin/`. Separate from `mobile/`; no backend, schema or migration changes.
- **Stack:** React 19.3, TypeScript 6.0 strict, Vite 8, MUI 9, React Router 8, TanStack Query 5,
  Axios, React Hook Form + Zod 4, Vitest 5, ESLint 9 (+ jsx-a11y), Prettier.
- **Zod 4 instead of mobile's Zod 3:** Zod 3 has a high-severity `npm audit` advisory (memory
  exhaustion on oversized collections), fixed only in v4. `mobile/` still uses Zod 3.
- **Built:**
  - OTP login on the existing auth endpoints
  - server-confirmed role gate (`ADMIN`/`POOJA_SHOP` from `/auth/me`; others are signed out and
    their session revoked)
  - in-memory tokens; single-flight refresh
  - responsive layout, role-filtered navigation, route guards
  - dashboard: 7 metrics shown as *Not available* with reasons, and no invented numbers
  - read-only Product categories and Products pages on the public catalog APIs
  - *Planned* pages for the other modules
- **Blocker (needs approval):** the backend issues only `CUSTOMER`, so no one can enter the portal.
  Required decisions:
  - role claims and `/auth/me` roles
  - an admin sign-in that does not self-register customers
  - first-admin bootstrap
  - shop ownership: `pooja_shops.OwnerUserId` vs partner memberships
- **Results on 2026-12-13:**
  - `npm run typecheck` ✅
  - `npm run lint` ✅ (0 warnings)
  - `npm run format:check` ✅
  - `npm test` ✅ 40/40 tests in 10 files
  - `npm run build` ✅ (JS bundle 890 kB, 278 kB gzip; chunk-size warning)
  - `npm audit` ✅ 0 vulnerabilities
  - live contract smoke test of request-otp → verify-otp → /me through the Vite proxy ✅ (API in
    `Test` environment, in-memory identity; no database touched)

---

## 11. Backend authorization phase (2026-12-14)

> **Superseded in part by §12 (same day):** the admin login endpoints, admin/partner routes, policies
> `AdminOnly`/`PoojaShopOnly` and the bootstrap command moved to `Dharma.Admin.Api`; the admin host
> has its own audience; the customer host's Development CORS no longer allows `:5173`.

Approved decisions: `OwnerUserId` ownership, admin OTP mode on the existing OTP services, same token
audience, database roles in tokens and `/me`, ADMIN/POOJA_SHOP/CUSTOMER policies, CLI bootstrap,
environment CORS. **No schema change or migration.**

- **Roles:** `AuthService` reads `user_roles` on every token issue (verify, refresh) and in `/auth/me`.
  `CurrentUser` adds `roles: string[]`; `scope` is kept (most privileged role). Role changes apply at
  the next refresh (≤ 10 min access-token lifetime).
- **Admin login:** `POST /auth/admin/request-otp|verify-otp`. Same OTP challenges, expiry, cooldown,
  rate limits, lockout and audit as customer login. An ineligible phone (unknown, inactive, or no
  ADMIN/POOJA_SHOP) gets an identical 202 backed by a challenge whose code is never sent; verifying it
  fails as a wrong code until lockout. Verify re-checks eligibility and never creates users.
  Audit events: `AdminOtpRequested` (Accepted/Suppressed + reason), `AdminLoginDenied`, `AdminAuthenticated`.
- **Policies** (`Dharma.Api/Authorization/AuthorizationPolicies.cs`): `AdminOnly`, `PoojaShopOnly`,
  `CustomerOnly` (existing customer controllers now use it; same rule as before). Ownership is decided in
  `ShopAccessService` from the token subject and `pooja_shops.OwnerUserId`.
- **Bootstrap:** `dotnet Dharma.Api.dll bootstrap-admin --phone <E.164> [--name <name>]` (or
  `DHARMA_BOOTSTRAP_ADMIN_PHONE`). Works only while no ADMIN exists; always creates a new account (never
  promotes an existing one); repeat with the same phone is a no-op; refuses without a database; audited
  as `AdminBootstrap`. Exit codes 0/1/2. No HTTP endpoint.
- **CORS:** `Cors:AllowedOrigins` per environment, validated at startup (no wildcards, no paths, https
  only outside Development/Test). Credentials are no longer allowed (bearer tokens only). Development
  allows `http://localhost:5173` and `http://localhost:8081`. The previous Development rule allowed any
  origin with credentials.
- **Admin frontend:** uses the admin login endpoints and `roles`.
- **Tests (2026-12-14):** unit 124/124, architecture 5/5, DB-free integration 35/35 (filtered to
  `AuthApiTests`, `ApiFoundationTests`, `AuthorizationApiTests`, `Cors*Tests`, `AdminBootstrapCommandTests`),
  admin `vitest` 41/41, typecheck/lint/format clean. `AdminAuthorizationMySqlTests` and other MySQL
  suites were **not run** (need provisioned MySQL/Redis). Run admin `npm test` from PowerShell/cmd: under
  Git Bash, vitest fails every suite with "failed to find the current suite".
- **Pending approval:** admin audit-log table (design proposed, not created).

---

## 12. Admin API host split (2026-12-14)

Design and route table: `docs/architecture/22-admin-api-host.md`. **No schema change, no migration,
no new tables, no data changed.**

- **Projects:**
  - `Dharma.Admin.Api` (new host, port 5100).
  - `Dharma.Api.Hosting` (new shared host plumbing, moved from `Dharma.Api`).
  - `Dharma.Admin.Api.Tests` (new test project).
  - `Dharma.Api` keeps only the customer endpoints. Its contracts are unchanged; `/me` and verify keep
    the `roles` added in §11.
  - Development migrate/seed moved to `Dharma.Infrastructure/Persistence/DevelopmentDatabase.cs`.
    Behaviour is unchanged, and only the customer host calls it.
- **Token separation:**
  - Audiences: `dharma-customer` for the customer host, `dharma-admin-api` for the admin host.
  - Admin refresh tokens are `adm.`-prefixed, and the hash covers the full token. Cross-host refresh
    is refused in both directions without consuming the token, and audited as `RefreshRejected`/`WrongHost`.
  - Existing customer refresh tokens are unaffected.
- **Revalidation:**
  - The admin API re-reads account status, session status and roles from MySQL on every request:
    inactive or revoked → 401, missing role → 403. JWT role claims are not trusted.
  - Refresh on both hosts revokes the session of an inactive user, or (admin host) of a user who has
    lost every portal role.
  - On the customer host, `/me` returns 401 for an inactive user, and verify returns
    `403 account_inactive` only after a correct OTP.
- **Admin frontend:** `/auth/request-otp|verify-otp`, Vite proxy default `http://localhost:5100`.
- **Test infrastructure:**
  - `docker-compose.test.yml` (project `dharma-test`, MySQL 3307, Redis 6380, own volumes) together with
    `DHARMA_TEST_MYSQL` / `DHARMA_TEST_REDIS`.
  - `IsolatedTestInfrastructure` rejects any other port, and every database is `dharma_it_*`, created
    and dropped per fixture.
  - The development containers (`dharma-mysql-1`, `dharma-redis-1`) were never used.
- **Role backfill:** `scripts/db/role-backfill-review.sql`.
  - Review only and **not executed** on any real database: dry-run SELECTs, CUSTOMER grant for role-less
    users with a customer profile, ending in `ROLLBACK`, plus a manual-review list.
  - Syntax and behaviour were checked once on a throwaway migrated schema in the isolated container,
    which was then dropped.

### 12.1 Tests (2026-12-14, against the isolated stack)

| Suite | Result |
|---|---|
| `Dharma.Architecture.Tests` | 17/17 |
| `Dharma.Unit.Tests` | 136/136 |
| `Dharma.Admin.Api.Tests` (incl. `AdminAuthorizationMySqlTests` on MySQL 3307 / Redis 6380) | 23/23 |
| `Dharma.Integration.Tests` (all MySQL/Redis suites incl. ConcurrentRefresh, Address, Cart, Order*, Pandit*) | 70/70 in 11 of 14 full runs, including the last 6 in a row. 3 runs each had 1 intermittent `ConcurrentRefresh*` failure (see 12.2 item 10) |
| Admin frontend: typecheck, lint, format:check, vitest | clean; 41/41 |
| Admin API smoke (Test env, no DB) | starts alone on its own port; `/api/v1` → "Dharma Admin API"; anonymous admin route → 401; `bootstrap-admin` without DB → exit 1 |

Build: 0 errors; MSB3277 warning (EF Core Relational 8.0.13 vs 8.0.20), which was there before this work.

### 12.2 Open items

1. **Admin OTP dispatch: option (b) implemented (approved 2026-12-14).** Every admin `request-otp`
   takes at least `Authentication:AdminOtpMinimumResponseTime` (default 2 s, validated 0 < x ≤ 30 s).
   Provider failures on the admin API return the generic 202 and are logged and audited
   (`AdminOtpDeliveryFailed`) without codes or secrets. Details: `22-admin-api-host.md`. Durable
   background dispatch (option a) remains unimplemented; it would need a migration.
2. **Timing side channel, residual.** Equalised up to the configured minimum. A provider call slower
   than the minimum still makes that request slower; it is logged as
   `AdminOtpMinimumResponseTimeExceeded`.
3. **Customer API role lag.** A deactivated customer keeps access to customer endpoints until the access
   token expires (≤ 10 min), but cannot refresh or call `/me`.
4. **Shared signing key and issuer** across hosts. Audience is the boundary; per-host keys would be
   defence in depth.
5. **No role-management API.** Roles change only through bootstrap or reviewed SQL.
6. **Role-less legacy users.** Run the review script with an owner; the dev shop owner `+910000000000`
   has no role.
7. **Dev DB password** in `Dharma.Admin.Api/appsettings.Development.json`. It is the same local-only
   value that the customer host already has; use user-secrets or the environment outside local dev.
8. **Deployment.** Two ECS services and CloudFront routing to the admin host are not yet designed in
   `10-deployment.md`.
9. **Admin audit table:** still unapproved; not created.
10. **Intermittent `ConcurrentRefreshTests` failure: cause not confirmed, not fixed.** Evidence so far:
    - In 3 of 14 full-suite runs (all test classes in parallel), neither of two simultaneous refreshes
      returned 200. Two of those runs overlapped with other test processes on the same Redis.
    - Code analysis: only the request that wins the Redis lock can return 200, and the loser can only
      get 409. So in those runs the winner itself failed (401 or 500). That points to an infrastructure
      error under load (for example a Redis or MySQL timeout) rather than a rotation bug. The refresh
      path differs from the committed version only by a read-only user lookup.
    - Investigation on the isolated stack, refresh class only, no full suites:
      - 8/8 class runs passed with no load.
      - 8/8 passed under CPU stress (8 busy processes).
      - Two Redis fault-injection attempts (pausing writes right after the verify step) were
        inconclusive, because the pause did not land in time.
    - Proven deterministically (`RefreshLockFailureTests`): a failing lock store or a held lock never
      consumes or revokes the token, and a retry succeeds.
    - The assertion now prints both status codes and bodies, and server logs are printed for failing
      tests. The next occurrence will identify the failing request.

### 12.3 Admin OTP minimum response time: tests (2026-12-14)

| Suite | Result |
|---|---|
| `Dharma.Unit.Tests` (16 new in `AdminOtpResponseTimeTests`, 2 new in `RefreshLockFailureTests`) | 154/154 |
| `Dharma.Admin.Api.Tests` non-MySQL (3 new in `AdminOtpResponseTests`: identical HTTP responses, config validation) | 25/25 |
| `AdminAuthorizationMySqlTests` (isolated MySQL 3307 / Redis 6380) | 1/1 |
| `Dharma.Architecture.Tests` | 17/17 |
| Customer DB-free integration (`AuthApiTests`, `ApiFoundationTests`, `CustomerApiSeparationTests`, CORS) | 31/31; customer OTP test files unchanged |
| `ConcurrentRefreshTests` class alone on the isolated stack | 8/8 without load and 8/8 under CPU stress (3 tests per run) |

---

## 13. P0 security and reliability pass (2026-12-14)

No schema or migration changes. Customer authentication contracts are unchanged.

### 13.1 Separate JWT signing keys (done)

- Each host signs and validates with **its own** key (`Authentication:SigningKey` from its own
  secret).
- The admin host now also has its own issuer, `dharma-admin-api`, alongside its own audience. The
  customer issuer and audience are unchanged.
- Rotation:
  - `Authentication:SigningKeyId` is written as the JWT `kid`, and is required in Production.
  - `Authentication:PreviousSigningKeys[]` are accepted for validation only.
  - Tokens without a `kid` are still validated (backward compatible).
- Startup refuses:
  - the other host's issuer or audience;
  - keys shorter than 32 bytes;
  - duplicate previous key ids, or a previous key equal to the active one.
- Each host logs its key id and a 12-character fingerprint (EventId 2001 `JwtSigningKeys`).
- An architecture test forbids keys in committed settings files.
- Code:
  - `Dharma.Api.Hosting/Configuration/JwtSigningKeys.cs`, `DharmaHostExtensions.cs`;
  - `AuthContracts.cs`, `AuthInfrastructure.cs` (`kid`);
  - admin `appsettings.json` (issuer).
- Rotation runbook: `docs/architecture/23-api-hosts-deployment.md` §10.

### 13.2 Intermittent concurrent-refresh failure (cause identified and reproduced; test made deterministic)

- **Evidence.** In both failing full-suite runs whose output was kept, the refresh step executed the
  reuse-detection writes (`UPDATE refresh_token_nodes SET RevokedAt`, `UPDATE sessions SET State`).
  Passing runs only execute those in the later, deliberate reuse step.
- **Which assertion failed.** The failing line was `Assert.Equal(1, failed)`, the 409 count, not the
  success count. The §12 note misread this.
- **Cause.** Under full-suite load, the second "concurrent" request sometimes reached the Redis lock
  only after the first had completed and released it. It then found the token consumed, which is
  reuse by design: 401 `refresh_reuse_detected`, and the family is revoked. The result was one 200
  and one 401 instead of one 200 and one 409. This is a **test timing assumption**, not a rotation
  bug.
- **Reproduced deterministically** on the isolated stack by
  `DuplicateRefresh_ArrivingAfterTheFirstCompleted_IsTreatedAsReuse`: the same token is refreshed again
  after the first refresh completed. It gives the same SQL and responses.
- **Fix (tests only).** `ContentionGateLock` wraps the real Redis lock, so the request that wins the
  lock holds it until the competing request has tried and failed. The concurrency tests now really
  overlap. Failure messages now include both responses, what the lock gate saw, and the session's
  audit trail.
- **Product finding (decision needed, not changed).** A real client that retries a refresh after its
  first response was lost is treated as token theft: the session is revoked and the user is signed
  out. This is the approved strict-rotation design. A short grace period for the immediate retry
  would be a security trade-off that needs approval.

### 13.3 Customer API access after deactivation: approved and implemented (see §13.7)

The previous worst case was a 10 min token lifetime plus the 5 min default clock skew: **15 min**.
That applied after deactivation, logout and revocation by reuse detection. Every protected customer
endpoint now checks the account and session per request.

### 13.4 Role backfill dry run (done, read-only)

`docs/development/role-backfill-dry-run-2026-12-14.md`. On the development database:
- **0** CUSTOMER backfills needed.
- **1** account for a manual decision: the development seed shop owner, who has no role. Candidate
  for `POOJA_SHOP`; this needs approval.
- No COMMIT was run.

### 13.5 Production deployment design (done, not deployed)

`docs/architecture/23-api-hosts-deployment.md`. Deployment blockers found:
- B1: no production SMS provider.
- B2: no forwarded-header handling. The per-IP OTP limit becomes global behind CloudFront and the ALB.
- B3: no production migration job.
- B4: readiness checks no dependencies.
- B5: admin audit table and role API still unapproved.

### 13.6 Tests (2026-12-14, isolated MySQL 3307 / Redis 6380; each DB suite run once, the refresh class run repeatedly on its own)

| Suite | Result |
|---|---|
| `Dharma.Unit.Tests` | 154/154 |
| `Dharma.Architecture.Tests` (+2: no keys in settings, per-host issuers) | 19/19 |
| `Dharma.Admin.Api.Tests` (+12 `SigningKeyTests`; includes the MySQL end-to-end test) | 37/37 |
| `Dharma.Integration.Tests` (+1 key-separation test, +1 reuse reproduction) | 72/72 |
| `ConcurrentRefreshTests` alone (gated) | 5/5 runs plain and 5/5 under CPU stress, 4 tests each |

**P0 checklist:** [x] separate signing keys · [x] refresh flake (test deterministic) · [x] immediate customer access revocation (§13.7, all tests passing) · [x] backfill dry run · [x] deployment design · [ ] admin audit table and role API (separate approval)

### 13.7 Immediate customer API access revocation (approved P0, implemented and tested 2026-12-14)

**Before.** A customer access token stayed usable for up to **15 minutes** (10 min lifetime plus
5 min default clock skew) after any of these:
- deactivation;
- logout;
- session revocation or expiry;
- revocation by refresh-token reuse detection.

**Now.** Every protected customer endpoint re-reads the account and the token's session from MySQL on
each request. This covers both the `CustomerOnly` policy and plain `[Authorize]` through the default
policy.
- Allowed only when the user exists and is active, and the session exists, belongs to that user, is
  `Active`, and has not expired. Otherwise **401** with a bearer challenge.
- Mechanism: the admin API's `CurrentAccessRequirement`/handler, moved unchanged into
  `Dharma.Api.Hosting/Authorization/CurrentAccess.cs` and shared by both hosts.
  - The customer host skips the role query (`loadRoles: false`).
  - `GetAccountAccessAsync` gained an optional `includeRoles` parameter.
- **Fail closed.** A database error during the check reaches the global handler. The response is a
  generic 500 `request-failed` ProblemDetails with a correlation id; the request is never served.
- Unchanged:
  - anonymous endpoints, including the catalog;
  - JWT lifetime and clock skew;
  - refresh rotation and reuse detection;
  - customer OTP;
  - admin authentication;
  - response contracts, apart from the earlier 401.
- No schema change, no migration, no cache, no Redis revocation list.
- Docs: `14-authentication-architecture.md` §4, `16-authentication-security.md`,
  `22-admin-api-host.md`.

**Tests** (isolated MySQL 3307 / Redis 6380; projects run one at a time):
- **New: `CustomerAccessRevocationTests`** (MySQL). Each test signs in for real, changes the account
  or session after the token is issued, and reuses the same token:
  - active session allowed;
  - deactivation gives 401, and reactivation restores access;
  - session Revoked / SecurityRevoked / Expired gives 401;
  - logout gives 401;
  - refresh-token reuse makes both the old and the rotated access token 401;
  - a session past its expiry gives 401;
  - another user's session, an unknown session or an unknown user gives 401;
  - the anonymous catalog is unchanged, even with a revoked token;
  - the customer sign-in and refresh flow is unchanged.
- **New: `CustomerAccessFailClosedTests`:**
  - a failing identity store gives 500 with a generic body that leaks no detail;
  - endpoint coverage: every non-anonymous controller action carries the check.
- **New architecture test** `CustomerPoliciesRevalidateAccountAndSessionPerRequest`; the admin
  architecture test now points at the shared handler.
- **Mutation check.** With the original customer policies restored temporarily, 9 of the 13 new
  tests fail. The 4 that pass are the "unchanged behaviour" and fail-closed cases.
- **Existing test fixed (tests only):** `OrderCreationTests.ConcurrentSameKeyCreatesExactlyOneOrder`.
  - It failed 5/5 with the change and passed 5/5 without it.
  - Diagnosis: the duplicate request reached the non-waiting cart lock after the first had finished,
    because it was still opening a second MySQL connection for the new check. It then received the
    idempotent replay: 201 with the same order. The database held exactly 1 order, so behaviour was
    correct; the test's overlap assumption was not.
  - Fix: `ContentionGateLock` (renamed property `LockGate`, with a new `GatedKeyPrefix`) now forces the
    overlap for this test as well. The test keeps its assertions: one 201, one 409, one order.

| Suite (final run, `dotnet test Dharma.sln -m:1`) | Result |
|---|---|
| `Dharma.Architecture.Tests` | 20/20 |
| `Dharma.Integration.Tests` (+13 new) | 85/85 |
| `Dharma.Unit.Tests` | 154/154 |
| `Dharma.Admin.Api.Tests` | 40/40 |

**Performance** (isolated stack on a Windows dev machine; temporary probe, now removed):
- Queries: 2 extra SELECTs per protected request (1 before, 3 after on `GET /addresses`). Both are
  primary-key lookups: EXPLAIN shows `const`, `PRIMARY`, 1 row each.
- The check alone, in a new scope per call with a warm pool: p50 49–56 ms, p95 71–149 ms.
- End-to-end latency, old vs new: p50 44/72 ms vs 59/72 ms. The difference is within run-to-run
  noise in this environment, so no reliable latency delta could be measured.
- With `localhost` in the connection string, every connection open costs about 2 s here (IPv6
  fallback). Use `127.0.0.1`; `local-development.md` has been updated.

**Limitations / risks:**
- Every authenticated customer request now depends on MySQL: an outage fails these requests closed.
- Two extra queries per request, with no caching (as instructed).
- `/auth/me` still repeats the user and session read in `GetCurrentUserAsync`, as on the admin API.
- A deactivated customer's logout now answers 401 instead of 204. The session is unusable either
  way.
- The customer role still comes from the token: removing CUSTOMER takes effect at the next refresh.

---

## 14. Admin portal scope and phased roadmap (2026-12-14)

Detailed gap analysis and the E-commerce roadmap are in
[`architecture/24-ecommerce-admin-gap-analysis.md`](architecture/24-ecommerce-admin-gap-analysis.md).

| Order | Admin area | Status |
|---|---|---|
| 1 | **Pooja Samagri / E-commerce Admin** | **Current focus.** All new admin development goes here. |
| 2 | Pandit Management | After E-commerce Admin is complete. Not started. |
| 3 | Booking Management | After Pandit Management. Not started. |
| — | Restaurant Management | Businesses, outlets and members: endpoints and pages accepted (Phases 1A to 1D, §29). Menus (Phase 2) accepted. |

**While E-commerce Admin is in progress:**
- Keep the Pandits and Bookings navigation entries, their placeholder pages, and the dashboard
  cards and shortcuts. Do not remove or hide them.
- Do not implement Pandit or Booking admin functionality yet.
- Keep the existing Pandit and Booking backend projects, APIs, database entities and documentation
  unchanged.

**E-commerce Admin delivery phases:**
- **0:** audit table, role API, admin endpoint-policy test, shared components, row versions.
- **1:** categories, shops, products and images, onboarding.
- **2:** inventory and reservation, order queues and transitions, shop self-delivery, customer
  management.
- **3:** payments, webhooks and refunds.
- **4:** outbox dispatcher, notifications and coupons.
- **5:** dashboard KPIs, reports, audit viewer, end-to-end tests.

**Marking orders as delivered (part of phase 2), state on 2026-12-21:**

| Work item | State |
|---|---|
| Delivered: backend transition and endpoints | Done, accepted |
| Migration `AddDeliverOrderAction`, validated on the isolated test server | Done, accepted |
| "Mark as Delivered" in the Admin Portal | Done |
| Permissions of administrators and shop owners | Done, validated |
| End-to-end validation with the real APIs | Done: PASS |
| Production deployment of the migration and the backend | Pending |
| Production deployment of the Admin Portal, after the backend | Pending |
| Failed deliveries | Pending: needs its own design and approval |
| Returned orders | Pending: needs its own design and approval |
| Cash on delivery: collection and reconciliation | Pending |
| Online payment gateway | Pending |

**Decisions:** D1–D15 in the gap analysis §9. D15 (admin audit table and role-management API) blocks
Phase 0.

## 15. E-commerce Admin Phase 0: admin foundation (2026-12-14)

Details: [`architecture/25-admin-audit-and-role-management.md`](architecture/25-admin-audit-and-role-management.md).

- **Audit:** new append-only table `admin_audit_events` (migration `20261214085603_AddAdminAuditEvents`,
  additive only, applied to the isolated test DB only). `IAdminAuditTrail` stages success records in
  the operation's transaction; denied/failed attempts are written independently. Sensitive values
  are redacted.
- **Role API (ADMIN only):** list users with roles (masked phones); assign/remove ADMIN and
  POOJA_SHOP with `If-Match`. No self-grant, the last active admin is protected under a row lock,
  and changes apply on the next request. Every change is audited.
- **Endpoint-policy tests:** runtime enumeration of all Admin API endpoints (explicit policy,
  anonymous allowlist, admin/partner policies, forged-claim and ownership sweeps).
- **Portal:** shared `DataTable`, `SearchFilterBar`, `ConfirmDialog`, `FormErrorAlert`,
  `PermissionGate`/`PermissionAction`; `/access-control` is now the role-management page. Pandits
  and Bookings placeholders unchanged.
- **Not done:** product/order row versions (deferred to Phases 1/2), audit viewer (Phase 5).

### 15.1 Tests (2026-12-14, isolated MySQL 3307 / Redis 6380, run sequentially)

| Suite | Result |
|---|---|
| Backend `Dharma.Architecture.Tests` | 20/20 passed |
| Backend `Dharma.Integration.Tests` | 85/85 passed |
| Backend `Dharma.Unit.Tests` | 186/186 passed (after updating `RequiredConfigurationTests` for the shared in-memory store registration) |
| Backend `Dharma.Admin.Api.Tests` (includes 6 MySQL audit tests) | 59/59 passed |
| Admin portal Vitest | 64/64 passed (16 files) |
| Admin portal typecheck, lint, format check, build | clean (build shows the existing chunk-size warning) |

### 15.2 Decisions needing approval

See doc 25 §8: DB-level `REVOKE UPDATE, DELETE` on the audit table, audit retention, phone search,
removing POOJA_SHOP from current shop owners, bootstrap audit, product/order row versions.

## 16. E-commerce Admin Phase 1: catalog administration (2026-12-14)

Details: [`architecture/26-catalog-administration.md`](architecture/26-catalog-administration.md).

- **Phase 0 decisions 1–6 (approved):** runtime DB grants procedure `scripts/db/runtime-user-grants.sql`
  (no UPDATE/DELETE on `admin_audit_events`; re-run after each migration); retention/export/read
  policy proposed in doc 26 §8 (sign-off needed); exact phone search confirmed; POOJA_SHOP removal
  blocked while the user owns a shop (409 `owns_shops`); `bootstrap-admin` audited; product and
  category concurrency via the existing `UpdatedAtUtc` (EF concurrency token, `If-Match`, 412/428).
- **Categories (ADMIN):** list/search/filter/sort/paging incl. inactive, details, create, edit,
  activate/deactivate, audited. No hierarchy (not in the schema).
- **Products:** admin (all shops) and Pooja Shop Owner (`/partner/shops/{shopId}/…`, ownership
  checked on every call, client shop ids never trusted). Create, edit, activate/deactivate,
  approve/reject (admin only), one image (byte-validated JPEG/PNG/WebP ≤ 5 MB through a storage
  port; local adapter in Development/Test; S3 adapter pending).
- **Schema:** one additive column `products.ApprovalStatus varchar(20) NOT NULL DEFAULT 'Approved'`
  (migration `20261214094716_AddProductApprovalStatus`; applied to the isolated test DB only). The
  customer catalog, cart and checkout now also require `Approved`.
- **Portal:** `/catalog/categories` and `/catalog/products` are management pages;
  `/my-shop/products` replaces its placeholder. New shared `FormDialog` and
  `applyServerFieldErrors`. Pandits, Bookings, Orders, Shops and Customers placeholders unchanged.

### 16.1 Tests (2026-12-14, isolated MySQL 3307 / Redis 6380, run sequentially)

| Suite | Result |
|---|---|
| Backend `Dharma.Architecture.Tests` | 20/20 passed |
| Backend `Dharma.Integration.Tests` | 85/85 passed |
| Backend `Dharma.Unit.Tests` | 237/237 passed |
| Backend `Dharma.Admin.Api.Tests` (incl. 4 new catalog MySQL tests and the grants test) | 72/72 passed |
| Admin portal Vitest | 89/89 passed (19 files) |
| Admin portal typecheck, lint, format check, build | clean (existing chunk-size warning) |
| Leftover `dharma_it_*` databases / `dharma_rt_*` users | none |

Notes: one earlier full-solution run hit MySQL command timeouts in all Admin MySQL fixtures
(`MigrateAsync`) after an earlier run had been cut off mid-way; the projects then passed alone and
the full solution passed on rerun. Not reproduced, but watch for it. Vitest `testTimeout` raised to
20 s (dialog workflow tests exceeded 5 s under parallel load; no assertion failures).

### 16.2 Open items

S3 image provider (local storage in place, §17); rejection reasons; audit retention policy sign-off;
grants procedure in the deployment runbook; removal of the unused read-only `CatalogController`. See
doc 26 §9. The Dharma-operated shop flag and the shop commands were on this list too; Phase 1.5 added
them (§18–§20).

## 17. Local product image storage (2026-12-14)

Details: doc 26 §6 ([`architecture/26-catalog-administration.md`](architecture/26-catalog-administration.md));
setup and backup: [`development/local-development.md`](development/local-development.md).

- **Storage port** `IProductImageStorage` (save, open, delete) with a `LocalProductImageStorage`
  file-system provider. Configured with `ProductImageStorage:Provider` (`None` default, `Local` in
  Development/Test only; startup throws elsewhere, and for unknown providers such as `S3`) and
  `ProductImageStorage:Local:RootPath` (relative to the content root, or absolute; created at
  startup). Both Development hosts use `backend/storage/product-images`, git-ignored.
- **No schema change, no migration:** the relative key `products/{productId}/{guid}.{ext}` is
  stored in the existing `products.ImageUrl`. Seeded bundled references and external URLs pass
  through unchanged.
- **Security:** JPEG/PNG/WebP detected from the bytes, ≤ 5 MB; server-generated keys checked by a
  strict pattern and kept inside the root (no traversal, client file names never used, no
  overwrite); physical paths never returned. A storage failure answers 503 and changes nothing.
- **Authorized serving** (no static files; the Admin API `/media` path was removed):
  customer `GET api/v1/products/{id}/image` (customer-visible products only), admin
  `GET api/v1/admin/products/{id}/image`, owner
  `GET api/v1/partner/shops/{shopId}/products/{productId}/image` (own shops only). Missing → 404
  `image_not_found`; `nosniff`, sandbox CSP, short cache.
- **Contract note:** `imageUrl` in customer catalog, product detail and cart DTOs is now an
  API-relative path (`/api/v1/products/{id}/image?v=…`) for uploaded images. The mobile app resolves
  it against the API origin; bundled references keep working.
- **Portal:** new `ProductImage` component loads images with the bearer token and shows a
  placeholder when there is no image or it cannot be loaded. **Mobile:** samagri list and order
  review show uploaded images.
- Not done (by instruction): S3 provider, AWS SDK, any production setup.

### 17.1 Tests (2026-12-14, isolated MySQL 3307 / Redis 6380, run sequentially)

| Suite | Result |
|---|---|
| Backend `Dharma.Architecture.Tests` | 20/20 passed |
| Backend `Dharma.Integration.Tests` (incl. 7 new `CustomerProductImageTests`) | 92/92 passed |
| Backend `Dharma.Unit.Tests` (incl. new `LocalProductImageStorageTests`) | 261/261 passed |
| Backend `Dharma.Admin.Api.Tests` | 74/74 passed |
| Admin portal Vitest | 95/95 passed (21 files) |
| Admin portal typecheck, lint, format check, build | clean |
| Mobile Jest | 169/170 passed; 1 failure, pre-existing (see below) |
| Leftover `dharma_it_*` databases / `dharma_rt_*` users / image temp directories | none |

Pre-existing mobile problems, checked against the committed versions and not caused by this change:
`order-review.test.tsx` "submits only once when Place Order is pressed again while in progress"
fails (2 calls instead of 1, also with the change reverted); `npm run typecheck` fails with TS5101
(`baseUrl` deprecated in `tsconfig.json`); `npm run lint` reports 3 `react-hooks/static-components`
errors (cart, order-review, samagri) and 2 warnings.

## 18. E-commerce Admin Phase 1.5 Step 6: Shop Management MySQL and security verification (2026-12-15)

Details: [`architecture/27-shop-management.md`](architecture/27-shop-management.md) §7. Steps 4
(shop queries) and 5 (shop commands) are described in §1–§6 of that document; Step 5 was approved.

Step 6 verified the shop work; it did not add features. The isolated stack was used: MySQL
`127.0.0.1:3307` and Redis `127.0.0.1:6380`. The development database was only read.

- **One product change, a defect fix.** The rollback (`Down`) of migration
  `20261214144613_AddShopOperatingModel` could change the seed shop even when MySQL then refused
  the rollback, because MySQL commits DDL implicitly. That step now runs only when the rollback can
  complete. Doc 27 §7.1 has the details.
- **Migration.**
  - It applies to an empty database, and the result matches the model.
  - Up, Down, Up, Down on existing data changes only `pooja_shops`, and each Down restores every
    table exactly.
  - On a copy of the development data (26 tables, 944 rows) it is exact in both directions. The
    copy was dropped afterwards.
  - The check constraint and every shop foreign key are enforced, and no orphans were found.
- **Lifecycle, audit and transactions, through the real API.**
  - Create, owner eligibility, transfer and both conversions, activate, deactivate and reactivate,
    invalid combinations, and requests that change nothing.
  - A failed commit leaves no partial change and writes one `Failed` record.
  - Audit records contain no phone numbers, email addresses or descriptions.
- **Concurrency** (real concurrent requests, 12 rounds each, both orders observed):
  - a transfer against a role removal: exactly one succeeds, and no shop is ever owned without
    POOJA_SHOP;
  - an activation against a role removal: always `200` and `409 owns_shops`;
  - two commands with the same `ETag`: exactly one `200` and one `412`.
  - Two deliberately broken versions of the owner check (no locking read; no role lock) made the
    transfer race fail, and the originals were restored byte for byte.
- **Security.**
  - Missing `If-Match` gives `428`; a stale one, or `*`, gives `412`.
  - Forged role claims get `403`; a borrowed, revoked, nonexistent or foreign-key session gets
    `401`.
  - Cross-shop and Dharma-shop access by a partner gets `404`, and the write attempts are recorded
    as `Denied`.
  - A deactivated owner is refused at once.
  - 7 kinds of unauthorized caller on 12 admin endpoints change nothing.
- **Customer side.**
  - An inactive shop's products are hidden; adding them or changing their quantity gives `422`, and
    checkout gives `409`, with the cart kept and no order created.
  - Reactivation restores everything.
  - Ownership changes leave every product, cart and order row, and all other tables, unchanged.
  - There are no payment tables yet.
- **Data integrity.**
  - The development database's fingerprint is identical before and after: schemas, migration
    history, and per-table rows, checksums and DDL. It had 13 migrations at that time, without the
    shop migration (applied since: §20.4).
  - No test databases are left on the test server.
  - All 57 other files that were uncommitted before Step 6 are byte-identical; HEAD is unchanged.

### 18.1 Tests (2026-12-15, isolated MySQL 3307 / Redis 6380)

| Suite | Result |
|---|---|
| `dotnet build Dharma.sln --no-incremental -warnaserror` | 39 projects, 0 warnings, 0 errors |
| Backend `Dharma.Unit.Tests` | 437/437 passed |
| Backend `Dharma.Architecture.Tests` | 20/20 passed |
| Backend `Dharma.Admin.Api.Tests` (serialized, incl. the opt-in test on a copy of the development data) | 155/155 passed (17 new) |
| Backend `Dharma.Integration.Tests` (serialized) | 107/107 passed (3 new) |
| Leftover `dharma_it_*` databases on the test server | none |

### 18.2 Open risks from Step 6

Details and proposed handling: doc 27 §7.9. Step 8 looked at them again: all eight were still open.
R1 and R4 have been resolved since (§20.2).

- **R1.** Resolved on 2026-12-16: `GET api/v1/cart` computed `available` from `products.IsAvailable`
  only, so an inactive shop's item showed as available until checkout refused it (§20.3).
- **R2.** MySQL DDL is not transactional. Back up before applying or rolling back the migration in
  any shared environment.
- **R3.** `500` answers have no `X-Correlation-ID` header; the id is in the body (`correlationId`).
- **R4.** Resolved on 2026-12-16: the ownership check constraint ignored case and accents, so manual
  SQL could store `dharma` or `PARTNER`. It now compares byte for byte (doc 27 §9.5).
- **R5.** Deactivating an owner's account leaves their live shops online until an administrator
  deactivates them.
- **R6.** Disguised phone numbers in deactivation explanations are not detected.
- **R7.** The test on a copy of the development data is opt-in (`DHARMA_TEST_DEV_COPY`). Re-run it
  before the migration reaches any shared database.
- **R8.** 102 `dharma_refresh_it_*` schemas existed on the development MySQL server before Step 6.
  They were not touched; find their origin before removing anything.

## 19. E-commerce Admin Phase 1.5 Step 7: the portal Shops page (2026-12-15)

Details: [`architecture/27-shop-management.md`](architecture/27-shop-management.md) §8.

`/shops` in the admin portal replaces the placeholder page (`admin/src/features/shops`, ADMIN only).
Step 7 changed only the portal and these documents: no backend code, contract, migration or database.

- **Screens.**
  - A list with search, filters, sorting and paging on the server; a details drawer.
  - Create (always inactive), edit the profile, change the ownership (all three kinds), activate,
    and deactivate with a reason and an optional explanation.
  - A link to the shop's products on the Products page, which now accepts `?shopId=`.
- **Rules stay on the server.** The forms repeat the field checks for quick feedback. Owner
  eligibility, ownership changes and the content of an explanation are decided by the API.
- **Concurrent changes.** Every change except create sends `If-Match`. A `412` is explained and can
  be reloaded in the dialog.
- **Personal data.** Owners' phones appear only masked, as the API sends them.
- **Needs the shop migration.** On a database without `20261214144613_AddShopOperatingModel` the
  shop endpoints answer `500`. Step 7 did not touch the development database, which did not have the
  migration then. It has it since 2026-12-16 (§20.4).

### 19.1 Tests (2026-12-15)

| Check | Result |
|---|---|
| Admin portal Vitest | 154/154 passed (33 files; 59 new tests), also with the processor under load |
| Admin portal typecheck, lint, format check, build | clean (known chunk-size warning, now 1,005 kB) |
| Real browser (Chromium), the real admin API and a temporary MySQL database on the test server | 134 of 137 checks passed; the other three are accessibility findings in shared parts that existed before |
| Backend tests | not run again: no backend file changed |
| Leftover `dharma_it_*` databases on the test server | none |

The shared test limits were raised (5 s to wait for an element, 60 s per test), because the suite ran
into the old ones (1 s, 20 s) when the machine was busy. Step 8 measured them and lowered the second one
to 40 s (§20.1).

### 19.2 Gaps from Step 7

Doc 27 §8.6 lists the eight gaps with their state. Three were resolved in Step 8 (§20): the green and
orange status text with too little contrast, the two accessibility faults in the portal's shell, and the
wrong text about shops on the dashboard. The other five are open (doc 27 §9.5). The most important:

- The new-product form and the shop filter on the Products page list only the first 100 shops by
  name, as before Step 7. With more shops, a product cannot be created for the later ones.

## 20. E-commerce Admin Phase 1.5 Step 8: closure (2026-12-16, accepted)

Details: [`architecture/27-shop-management.md`](architecture/27-shop-management.md) §9.

Step 8 changed only the portal and the documents: no backend code, API contract, migration or database.

- **Corrections in the portal.**
  - The account button's name contains the initials it shows, and the sidebar consists of valid lists.
  - Green and orange status text is darker on every admin page: 7.03:1 and 5.82:1 instead of 3.99:1
    and 3.12:1 (small text needs 4.5:1). The design tokens are unchanged.
  - The owner picker no longer lets a scripted click choose a deactivated owner. The API always
    refused such an owner.
  - The dashboard no longer says that no API exposes shops. It still shows no shop figures.
- **Owner search.** `GET admin/users?role=POOJA_SHOP` returns exactly the users who hold the role,
  deactivated accounts included and marked, with masked phones. Every ineligible owner sent straight to
  the API got `409 owner_not_eligible`. No backend defect was found here.
- **Refused changes.** The portal's handling of `409`, `412` and `428` was checked with real answers of
  the API, in every dialog that can receive them.
- **Documents.** Architecture 00, 22, 24, 26 and 27, the design system, the Phase 1 plan, the portal's
  README and this file. The shop section of doc 27 was compared with the real API.

### 20.1 Tests (2026-12-16)

| Check | Result |
|---|---|
| Admin portal Vitest | 177/177 passed (35 files; 23 new tests), also with the processor under load |
| Admin portal typecheck, lint, format check, build | clean; known chunk-size warning (1,005 kB) |
| Real browser (Chromium), the real admin API and a temporary MySQL database on the test server | 315/315 checks passed in 12 scripts, 50 of them accessibility scans without a finding |
| Doc 27 (examples, error texts, check order, explanation rules) against the same API | 42/42 checks passed |
| Backend `Dharma.Unit.Tests`, `Dharma.Architecture.Tests` (no database) | 437/437 and 20/20 passed |
| Backend tests with MySQL | not run again: they apply migrations, which this step was not to do, and no backend file has changed since Step 6 (§18.1) |
| Development database, read only | identical before and after Step 8; 13 migrations at that time, without the shop migration (applied since: §20.4) |
| Leftover `dharma_it_*` databases on the test server | none |

The two shared time limits of the tests were measured on a loaded processor. With the limits from before
Step 7 (1 s to wait for an element, 20 s per test), correct tests failed; the slowest correct test needed
28.7 s. The wait stays at the 5 s of Step 7, and the limit per test is now 40 s instead of 60 s. The
measurements are in doc 27 §9.4.

### 20.2 Open after Step 8

The one full list is doc 27 §9.5. The items that matter most:

- **R1 is resolved** (2026-12-16). The cart marks items of an inactive shop as unavailable (§20.3).
- **R4 is resolved** (2026-12-16). The check constraint of the shop migration accepts only the exact
  spellings `Dharma` and `Partner`. The migration itself was corrected, because it had not been applied
  to the development database.
- **Known limitations.**
  - The shop picker of the new-product form offers only the first 100 shops by name.
  - The shop filter of the Products page has the same limit.
  - The browser tests are not in the repository.
  - The portal's JavaScript is one file of 1,005 kB, and the build warns about it.
  - The portal has no favicon, so browsers get a `404` for `/favicon.ico` (cosmetic; doc 27 §9.5, G14).
- **Not done yet.** The shop migration is applied only to the local development database (§20.4); doc 27
  §9.5 says what comes first for any other one.

### 20.3 R1: the cart respects inactive shops (2026-12-16, accepted)

Details: doc 27 §7.6.

- **Rule.** A cart item is `available` only while its product is active, marked available and approved,
  its category is active, and its shop is active. Add, update and checkout already used this rule; the
  cart read (`EfCartStore.ReadAsync`) now does too.
- **Behaviour.** Unavailable items stay in the cart and can be viewed and removed. Checkout refuses the
  cart as before (`409 product_unavailable`), creates no order and keeps the cart. Reactivating the shop
  restores only items whose product is still active.
- **Not changed.** The API contract, checkout, the mobile app and the schema. There is no stock
  reservation in the code yet.
- **Queries.** Reading a cart takes two statements, with 1 item or with 25. The item query has one more
  join, to the category.

| Suite (isolated MySQL 3307, Redis 6380, serialized) | Result |
|---|---|
| `dotnet build Dharma.sln --no-incremental -warnaserror` | 0 warnings, 0 errors |
| `Dharma.Unit.Tests` | 437/437 passed |
| `Dharma.Architecture.Tests` | 20/20 passed |
| `Dharma.Admin.Api.Tests` | 155 passed, 1 skipped (the opt-in test on a copy of the development data) |
| `Dharma.Integration.Tests` | 119/119 passed (12 new) |

### 20.4 The shop migration on the development database (2026-12-16)

Details, with the evidence for each check: doc 27 §9.6.

- **Applied.** `20261214144613_AddShopOperatingModel` is applied to the local development database, which
  now has all 14 migrations.
- **Data.** The seed shop is Dharma-operated with a null owner. The 5 products, 3 carts and 4 orders are
  unchanged and still linked to the same shop. No foreign key has orphaned rows, and no table other than
  `pooja_shops` changed its definition.
- **R4 and R1.** The exact binary check constraint is enforced in this database. The cart rule for
  inactive shops is implemented. The tests of both ran on the test server.
- **Applications.** The customer API and the admin API were verified after the migration, and the portal's
  Shops page is operational.
- **Sign-in check.** It left two OTP challenges, one signed-out session, one refresh token and four
  authentication audit events. They are kept on purpose.
- **Backup, from before the migration:**
  `C:\Data\TestProjects\dharma-backups\dharma_dev_pre_shop_operating_model_20261216_103312.sql`, taken
  2026-12-16 10:33:12 IST, SHA-256 `4892dadbe6fb4750d9d6685da175210c18e1a38853f3da4e30fc376e648a5640`.
  **It is not the current state of the database:** restoring it would undo the migration and lose
  everything written since.
- **Do not migrate another database from `7b3c6a3`.** That pushed commit has the migration with the
  original constraint, which ignores case and accents. Use only a revision that contains the R4
  correction. Its migration, designer, snapshot, `DharmaDbContext` configuration and tests belong in one
  commit.
- **Development only.** This verifies one small local database with a single, Dharma-operated shop. It
  does not make the feature ready for production; doc 27 §9.6 lists what is missing.

---

## 21. E-commerce Admin Phase 2, Inventory: step 1 (2026-12-16, accepted)

Design and details: `docs/architecture/28-inventory-management.md` (§18 for what was built; §19 for step 2).

- **Built.** Piece/pack and whole-number rules in `PoojaSamagri/Domain`; migration
  `20261216070847_AddInventoryItemsAndMovements` with two new tables; the append-only guard for
  `inventory_movements`; the extended `scripts/db/runtime-user-grants.sql`.
- **T4 approved.** Inventory operations use database row locks. The documents that still described
  version-based reservation were corrected. The operations themselves are step 2.
- **Not applied.** The development database still has 14 migrations and no inventory table.
  `Dharma.Api` applies pending migrations when it starts in Development: do not start it from a
  version that contains this migration before applying it is approved.
- **Grants script.** Corrected after a review on 2026-12-16 (migration history read-only; DDL, wildcard, role,
  proxy, routine and view grants refused; unreadable privilege tables are an error). Tested on the
  isolated MySQL 8.4.11 test server only; not executed against the development database. New tables now need the procedure for INSERT too.
  Final correction: `_` and `%` in the database name are escaped, and `auth_audit_events` is append-only as well.
  Tested version, rerun rules and partial application: doc 28 §18.
- **Append-only at both levels.** `admin_audit_events`, `auth_audit_events` and `inventory_movements` are protected by the
  guard in `DharmaDbContext` (`AppendOnlyGuardTests`) and by the database privileges (`RuntimeGrantsMySqlTests`).

Step 1 was accepted after this final regression run, which followed the last code change:

| Suite (isolated MySQL 3307, Redis 6380) | Result |
|---|---|
| `dotnet build Dharma.sln --no-incremental -warnaserror` | 0 warnings, 0 errors |
| `Dharma.Unit.Tests` | 487/487 passed |
| `Dharma.Architecture.Tests` | 22/22 passed |
| `Dharma.Admin.Api.Tests` | 221 passed, 1 skipped (the opt-in test on a copy of the development data) |
| `Dharma.Integration.Tests` (serialized) | 119/119 passed |
| `dotnet ef migrations has-pending-model-changes` | No changes |

## 22. E-commerce Admin Phase 2, Inventory: part 5.1, portal stock details (2026-12-18, implemented and tested, awaiting review)

Read-only. Design reference: doc 28 §10.3, §11 and §19.9. No backend file, API contract, migration or database was changed.

- **Where.** A **Stock** action on every product row of the shared `ProductCatalogView` opens a details drawer (as doc 28 §11 plans), on
  *Products* (`/catalog/products`, administrators) and *My shop products* (`/my-shop/products`, shop owners). There is no product
  detail page, so no new route was added. Code: `admin/src/features/inventory/` (types, repository, hooks, drawer, overview, movement
  history and filters).
- **Routes.** Administrators: `GET /api/v1/admin/inventory/{productId}` and `…/movements`. Shop owners:
  `GET /api/v1/partner/shops/{shopId}/inventory/{productId}` and `…/movements`, with the shop the owner chose from `GET /partner/shops`
  (their own shops only). Ids are URL-encoded. The existing `apiClient` is used: in-memory tokens, one refresh on `401`, then sign-out.
- **Overview.** Status from the server (`not_configured`, `shortage`, `out_of_stock`, `low_stock`, `in_stock`; an unknown code is shown as
  it is). Not configured: "Not configured" with the opening-stock explanation, no quantity and no 0. Configured: on hand, reserved,
  available (as the server reports them), shortage only when above 0, unit, low-stock threshold or "No warning set", last change and
  version. Out of stock and low stock get a short explanation; nothing is recalculated.
- **ETag.** Kept with the detail in the query cache (`InventoryDetail.etag`) for the later stock count. Read from the `ETag` header, or
  `"<version>"` from the body when a cross-origin deployment hides the header (CORS exposes only `X-Correlation-ID` and `Retry-After`; doc 28
  §19.9). Null for a product without opening stock.
- **Movement history.** Server paging (`page`, `pageSize` 10/20/50, `totalCount`), newest first as the server sends it. Filters: type,
  `from` (inclusive) and `to` (exclusive), entered in local time and sent with the browser's offset; an end that is not after the start is
  refused before any request. Columns: number, time, type, signed change (arrow, colour and screen-reader text), on hand before → after,
  reason, note and reference, actor. Actor names appear for administrators only; an owner's view shows "Dharma administrator" and never a
  name, even if one arrived.
- **Not built (later parts, each needs approval):** opening stock, receipt, adjustment, write-off and count forms; settings; the inventory list
  and dashboard cards; reservations, shortages, batches; checkout.

### 22.1 Tests (2026-12-18, on mains power, no standby during the runs)

| Check | Result |
|---|---|
| New tests | `inventory/api.test.ts` (10: both roles' routes, id encoding, ETag from header, fallback to the version, none when not configured, shared error messages, expired session), `inventory/format.test.ts` (5: offset times, labels, signs), `inventory/InventoryDrawer.test.tsx` (19: configured, not configured, nothing available, low stock, no ETag, loading, error and retry, 403, owner scope; movement types, signed changes, actor names for administrators only, server paging, type and time filters, invalid range, empty history, failure and retry, filters kept across tabs). Added to existing files: `ProductCatalogView.test.tsx` (2), `MyShopProductsPage.test.tsx` (1, the chosen owned shop is the only one used), `routes.test.tsx` (3, each role refused the other's product page before any request) |
| `npm test` (full suite, twice, with console output) | 38 files, 217/217 passed both times (63 s and 60 s); no `stderr` output |
| Typecheck, lint (`--max-warnings 0`), `format:check` | clean |
| `npm run build` | succeeds; the known chunk-size warning (bundle 1,037 kB, was 1,005 kB) |
| Real browser against the Admin API | Done separately as part 5.1.1 (2026-12-18): 69/69 checks against an Admin API in `Test` on a temporary database of the isolated MySQL server, dropped afterwards. Evidence: `test-results/browser-inventory/20261218_123633/` |

A baseline run before the change showed 4 failures; the machine went into Modern Standby twice during that run (events 506/507 at 11:24–12:09), so it
was discarded. Both runs after the change were made without standby and passed in full.

## 23. E-commerce Admin Phase 2, Inventory: part 5.2, opening stock and receipts in the portal (2026-12-18, accepted)

Frontend only. Design reference: doc 28 §10.1, §11, §13.2, §19.2, §19.4 and §19.5. No backend file, API contract, migration or database was
changed, and no API was run for this part: every test, including the real-browser check of §23.1, uses mocked API answers.

- **Where.** In the stock drawer of §22, for both roles. A product without opening stock offers **Set opening stock**; a configured product
  offers **Receive stock** instead. Each opens a form, then a confirmation with the product, unit and quantity; only the confirmation sends.
  Code: `admin/src/features/inventory/` (`stockRules.ts`, `pendingOperations.ts`, `useStockOperation.ts`, `StockChangeDialog.tsx`,
  `OpeningStockDialog.tsx`, `ReceiptDialog.tsx`, `StockFormFields.tsx`, `PendingOperationNotice.tsx`, `productLock.ts`,
  `ConflictReview.tsx`).
- **Routes.** Administrators: `POST /api/v1/admin/inventory/{productId}/opening-stock` and `…/receipts`. Shop owners: the same under
  `/api/v1/partner/shops/{shopId}/inventory/{productId}`, with the shop of their product list (their own shops only). `Idempotency-Key` on
  both, never `If-Match`.
- **Opening stock.** Unit (piece or pack, nothing preselected), quantity 0–1,000,000 (0 only when typed; empty is refused, never read as
  0), optional low-stock threshold (0–2,147,483,647, the server's only limit), note. The form says that opening stock is set once.
  After success the stock is read again, so the action changes to **Receive stock**; a second opening stock is refused by the server
  (`409 inventory_already_configured`), which the drawer explains after reading the stock again.
- **Receipt.** Quantity received 1–1,000,000, shown apart from the current on-hand stock; optional supplier bill number (≤ 100 characters,
  sent exactly as typed, not checked for contact details, as on the server); note.
- **Validation.** Client copies of the server's rules with the server's messages: whole numbers as plain digits only, sent as JSON numbers;
  note ≤ 500 characters without phone numbers (7+ digits of any script, separators ignored, hyphenated dates excepted) or email
  addresses. The note is required for an administrator in a partner-operated shop. The inventory answers do not say who runs a shop, so
  an administrator's form reads `GET /admin/shops/{id}`; until it answers the note is optional in the form, and the server's
  `400` lands on the note field. The server remains authoritative for everything.
- **Request keys (doc 28 §11).** One `crypto.randomUUID()` per confirmed request, created in `useStockOperation` only, stored in
  `localStorage` together with the exact body before the request is sent (key `dharma-admin:inventory-pending:v1:{user}:{scope}:{product}:{operation}`;
  no token or secret, only the request and the status, code and trace id of the last failure). No answer, `408`, `429`, `409 inventory_busy`,
  `500` and `503 inventory_outcome_unknown` keep the record: the drawer shows "Not confirmed yet" with the frozen request and **Send again**,
  which repeats the same key and body. The product's forms stay locked meanwhile, so a changed request can never go out under the old key.
  The record survives closing the drawer and reloading the page; an answer that arrives after the drawer closed still settles it.
  `409 idempotency_conflict` stops: the request is never sent again (see "Conflict review" below). A definitive refusal (`400`, `401`, `403`, `404`,
  `409 inventory_already_configured` / `inventory_not_configured`) removes the record; the corrected request gets a new key. Success removes
  it and reads the stock and the history again.
- **Several tabs (safety review, 2026-12-18).** Every start, resend and archive runs under a Web Lock
  `dharma-admin:inventory-lock:v1:{user}:{shop}:{product}` shared by both operations, taken with `ifAvailable` before the stored
  request is checked or created and held until the send, the retry handling and the storage update are finished; the browser releases
  it when the tab closes. A second tab is refused at once ("being changed in another tab or window right now") and shows the request as
  "Being handled in another tab" without buttons until the lock is free. Stored records are written and removed only if the stored
  `Idempotency-Key` is the expected one, so no tab overwrites or deletes another operation's record; an unreadable record is archived,
  never discarded. Without Web Locks or usable site storage stock changes are turned off (fail closed). When another tab settles a
  request, this tab reads the stock again.
- **Old forms.** Under the lock, before a key is created, the stock is read again (`staleTime 0`) and its version compared with the
  version the confirmation was built from. If it changed, nothing is sent and no key is created: a receipt's confirmation is rebuilt
  with the latest stock and must be confirmed again; an opening stock form whose product was configured meanwhile closes with an
  explanation. No `If-Match` is sent and the backend is unchanged.
- **Conflict review.** A `409 idempotency_conflict` record is kept and shown as "Needs review", without saying that it failed. **Review
  and resolve** opens a dialog that reads the stock again and shows the frozen request (key, body, time, support reference), the
  current stock and the last ten opening-stock and receipt movements. Only after the user ticks "I have checked the movement
  history…" can **Archive request and unlock** move the record unchanged (key, body, failure reference; no token) to its own entry
  `dharma-admin:inventory-archive:v1:{user}:…`, under the lock and only for the expected key; then the product unlocks. Archived
  requests stay listed under "Archived requests" in the drawer; the portal never deletes them and never creates a replacement key.
- **ETag.** No `If-Match` is sent. The answer's ETag (or `"<version>"` from its body) is captured with the result; the drawer then reads the
  product again, and its detail keeps the new ETag and version as in §22. No version is invented and nothing is shown before the server
  confirms.
- **Not built (later parts, each needs approval):** physical count form (adjustments and write-offs followed in part 5.3, §24); settings;
  the inventory list and dashboard cards; reservations, shortages, batches; checkout.

### 23.1 Tests (2026-12-18, updated after the cross-tab safety correction)

| Check | Result |
|---|---|
| Unit and component tests | `inventory/stockRules.test.ts` (21: whole numbers, ranges, threshold, contact details incl. Devanagari digits and dates, note rules, bodies); `inventory/useStockOperation.test.ts` (39: failure classification; key-checked writes and removals; unreadable records archived; archive without secrets; one tab: success, retries with the same key and body, refusal then a new key, no Web Locks, no storage; two tabs as two module instances: simultaneous confirmation, second tab blocked for start/resend/archive, coordinated resend, closed tab releases its lock, reload, stale version and reconfirmation, foreign record never overwritten; conflict kept, never resent, no new key, archive only with the expected key); `inventory/StockOperations.test.tsx` (39: both forms and both roles, validation, partner-shop note, confirmation, success and refresh, duplicate clicks, retries, reload, closed before the answer, conflict review and archive, conflict across a reload, other tab holds the lock, request handled elsewhere, stale confirmation, obsolete opening form, no Web Locks, refresh after another tab settles); `inventory/api.test.ts` (13) |
| Mutation checks | a lock that never refuses fails 4 two-tab tests; writes and removals without the key check fail 2 tests; both files restored and verified by checksum |
| `npm test` (full suite, run twice, with console output) | 41 files, 319/319 passed both times; no `stderr` output |
| Typecheck, lint (`--max-warnings 0`), `format:check` | clean |
| `npm run build` | succeeds; the known chunk-size warning (bundle 1,088.77 kB, gzip 339.81 kB; was 1,062.68 kB / 332.23 kB before the correction) |
| Real browser (Chromium via Playwright, Vite dev server, two tabs in one context, all `/api/v1/` requests mocked) | 46/46 checks passed in three consecutive runs, no unmocked request: shared storage, simultaneous confirmation sends one request, pending state in both tabs, other tab cannot delete or resend, resend uses the original key and body, closed tab releases the lock, conflict review keeps and archives the original, stale form needs fresh confirmation. Evidence: `test-results/browser-inventory/20261218_153918_part-5-2-crosstab/` |
| Real browser against the Admin API | not done; not authorised for this part |

## 24. E-commerce Admin Phase 2, Inventory: part 5.3, stock adjustments and write-offs in the portal (2026-12-18, accepted)

Frontend only. Design reference: doc 28 §6.2, §6.3, §10.1, §10.3, §10.5, §11, §19.6 and §19.7. No backend file, API contract, migration or
database was changed, no API, database, Redis or Docker was started, and doc 28 was not edited: the backend contract and the document
agree. (§6.2's table lists `stock_count` among the adjustment reasons; §19.6 states that a person cannot choose it and only a count records it,
which is what the backend does and what the portal follows.)

- **Where.** In the stock drawer, for both roles, next to **Receive stock**: **Adjust stock** and **Write off stock**, offered only for a
  configured product. Code: `admin/src/features/inventory/AdjustmentDialog.tsx`, `WriteOffDialog.tsx`; shared pieces extended in
  `stockRules.ts`, `types.ts`, `pendingOperations.ts`, `useStockOperation.ts`, `StockChangeDialog.tsx`, `StockFormFields.tsx`,
  `PendingOperationNotice.tsx`, `ConflictReview.tsx`, `InventoryDrawer.tsx`, `format.ts`; `api/errors.ts` got a message for
  `quantity_exceeds_stock` (before, the reserved-stock refusal would have shown the generic 409 "changed by someone else").
- **Routes.** Administrators: `POST /api/v1/admin/inventory/{productId}/adjustments` and `…/write-offs`. Shop owners: the same under
  `/api/v1/partner/shops/{shopId}/inventory/{productId}`, with the shop of their product list. `Idempotency-Key` on both, never `If-Match`.
- **Adjustment.** One signed field: `5` or `+5` adds, `-3` removes. Whole number from −1,000,000 to 1,000,000, not 0; `-0`, fractions,
  exponents, quoted numbers, spaces inside, the Unicode minus and other scripts' digits are refused, never rounded; missing is never 0.
  Body `{ quantityChange, reason, note }`, quantity a JSON integer. A live line under the field gives the direction in words ("Decrease.
  Removes 3 packs. Estimated on hand afterwards: 97 packs (an estimate…)"). Reasons appear only once the direction is known: increase
  `found`, `entry_error`, `other`; decrease `lost`, `returned_to_supplier`, `entry_error`, `other`; `stock_count` is never offered. A
  reason that does not fit a new direction is cleared (`entry_error` and `other` fit both and are kept). Note required for `other` and
  `entry_error` and for an administrator in a partner-operated shop; ≤ 500 characters; no phone numbers or email addresses.
- **Write-off.** Type **Damage** (`damaged`, `broken`, `contaminated`) or **Wastage** (`wilted`, `spoiled`, `unsold_discarded`), nothing
  preselected; the reasons follow the type and a reason of the other type is cleared; no expiry reason. Quantity to remove 1–1,000,000.
  Body `{ type, quantity, reason, note }`; the type is the movement type, so damage and wastage stay separate in the ledger, the success
  message ("Damage recorded: …") and the history. Note required only for an administrator in a partner-operated shop.
- **Form and confirmation.** Both forms show the stock as last read: on hand, reserved for orders, available. The confirmation lists the
  change, the reason, and on hand, reserved ("not changed") and available before → after, marked as estimates; nothing is updated before
  the server confirms. Success shows the recorded movement and the stock the server returned, then reads the stock and the history again.
- **Reserved stock.** A client copy of the server's refusals runs at Review and again when a stale confirmation is rebuilt: more than
  the available quantity cannot be removed ("At most 80 packs can be removed: 100 are on hand, and 20 of them are reserved for orders."),
  never below 0, and at most 1,000,000 on hand. The entire unreserved quantity can be removed. If the server still answers
  `409 quantity_exceeds_stock` (reservations the form could not see), the form explains it, marks the quantity, keeps nothing and shows the
  stock read again. `409 inventory_not_configured` closes the form and the drawer offers **Set opening stock**.
- **Request keys, tabs and recovery.** Unchanged from §23 and shared: the two new operations are two more record types of the same store
  (`…pending:v1:{user}:{scope}:{product}:adjustments|write-offs`; earlier records stay readable) and run through the same `useStockOperation`.
  The single Web Lock per user, shop and product covers all four operations, and under it all four slots are checked, so any unresolved
  change of a product (any operation, any tab) locks every stock action of that product. Same rules as before for keys (created only after
  the confirmation and the version check), key-checked writes and removals, Send again with the original key and body after no answer,
  `408`, `429`, `409 inventory_busy`, `500` and `503 inventory_outcome_unknown`, and review-and-archive after `409 idempotency_conflict`. The
  conflict review now reads the movements of the request's own type (`adjustment`, or `damage`/`wastage` for a write-off) and shows the
  current reserved and available quantity as well. A stored adjustment or write-off is only read back if its reason fits its direction or
  type, so a damaged record is never sent.
- **Accessibility.** The reason and type groups are radio groups named by their legend (also fixed: the group itself was unnamed); the
  direction and estimate are a polite live region; signs are always accompanied by words ("removes 3 packs").

### 24.1 Tests (2026-12-18)

| Check | Result |
|---|---|
| New unit tests | `inventory/adjustmentWriteOffRules.test.ts` (53): signed quantity incl. zero, `-0`, fractions, numeric strings, invalid characters, range, JSON integers; reasons per direction and type, no `stock_count`, no expiry; note rules; reserved and maximum limits; stored records refused for a reason of the wrong direction or type, `stock_count`, zero, strings, fractions |
| New component tests | `inventory/AdjustmentWriteOff.test.tsx` (42): not offered without opening stock; positive (admin) and negative (owner route) adjustment with confirmation, success, stock and history read again; 10 invalid quantities; reasons change with the direction and a misfit is cleared; note for `other` and `entry_error`; administrator note in a partner shop and contact details refused; reserved refusal before sending and from the server; not configured; Back; write-off reasons per type and reset; damage (admin) and wastage (owner); entire unreserved quantity; more than available refused; 7 invalid quantities; partner note; unresolved adjustment locks all actions and resends unchanged; write-off kept across a reload; write-off conflict reviewed with damage movements and archived; stale confirmation rebuilt; stale write-off returned to the form; lock held by another tab; no Web Locks |
| New two-tab tests | `inventory/crossOperationTabs.test.ts` (13, two module instances on a scripted server that applies the idempotency and reserved rules): adjustment vs receipt, write-off vs adjustment, receipt vs write-off; one lock for all four operations (start, resend, archive); an unresolved write-off blocks every operation in another tab; resend of another tab's write-off records once; coordinated retry; closed tab; stale confirmation; refused write-off then a new key; conflict archived by one tab only; foreign record never removed; no Web Locks |
| Mutation check | limiting the shared slot check to the two Part 5.2 operations fails 8 of the new tests; file restored and verified byte for byte |
| Regression | all 319 earlier tests unchanged and passing (opening stock, receipts, two-tab protections, conflict archive, overview, movement filters and pagination, routing, authentication) |
| `npm test` (full suite, run twice, with console output) | 44 files, 427/427 passed both times; no `stderr` output |
| Typecheck, lint (`--max-warnings 0`), `format:check` | clean |
| `npm run build` | succeeds; the known chunk-size warning (bundle 1,103.37 kB, gzip 344.22 kB; was 1,088.77 kB / 339.81 kB) |
| Real browser (Chromium 1255 via Playwright 1.65.1 in the scratchpad, Vite dev server, two tabs in one context, all `/api/v1/` requests mocked, proxy to a dead port) | 64/64 checks passed in three consecutive runs, no unmocked request: concurrent adjustment/receipt and write-off/adjustment, every operation type locking the other tab, key-checked storage, 503 then resend from the other tab, closed tab, conflict review and archive, reserved refusal in the form and from the server, entire unreserved write-off, history filter and pagination, owner route at 768 px, no Web Locks. Evidence: `test-results/browser-inventory/20261218_162237_part-5-3-adjust-writeoff/` |
| Real browser against the Admin API | not done; not authorised for this part |

## 25. E-commerce Admin Phase 2, Inventory: part 5.4, physical stock count in the portal (2026-12-18, accepted)

Frontend only. Design reference: doc 28 §6.3, §6.5, §10.1, §10.3, §11, §13.2 and §19.8; backend `InventoryAdministrationService.CountStockAsync`,
`StockCountDto`, `StockCountRecordDto` and `EntityVersion`. No backend file, API contract, migration or database was changed; no API,
database, Redis or Docker was started; doc 28 was not edited, because the frontend and backend contracts agree (checked before coding).

- **Where.** In the stock drawer, for both roles: **Physical stock count**, next to the other actions, only for a configured product
  (never for `not_configured`). Code: `admin/src/features/inventory/StockCountDialog.tsx`; shared pieces extended in `types.ts`, `api.ts`,
  `pendingOperations.ts`, `useStockOperation.ts`, `stockRules.ts`, `StockChangeDialog.tsx` (per-code refusal notices, fields emptied for a
  recount), `PendingOperationNotice.tsx`, `ConflictReview.tsx`, `InventoryDrawer.tsx`, `format.ts`.
- **Routes and headers.** Administrators: `POST /api/v1/admin/inventory/{productId}/stock-count`; shop owners:
  `POST /api/v1/partner/shops/{shopId}/inventory/{productId}/stock-count` with the shop of their product list. Both `Idempotency-Key` and
  `If-Match`. Body exactly `{ countedQuantity, note }` (JSON integer, note or null): no unit, expected quantity, type, reason, batch,
  `acceptShortage` or supplier field; the unit is the record's.
- **If-Match.** The ETag of the stock detail read under the product lock right before the key is created (the server's `"v1-<ticks>"`),
  or `"<version>"` from the body where the header cannot be read or is not an entity tag. It is stored with the request and sent unchanged on
  every retry.
- **Form.** Read-only "Recorded in Dharma (as last read)": product, unit, expected on hand, reserved, available, stock status, stock version,
  with "The expected quantity is the current quantity recorded in Dharma. Enter the quantity physically counted in the shop." Counted
  quantity: whole number 0–1,000,000; 0 only when typed (missing gives the server's "Counted quantity is required. Enter 0 if the shelf is
  empty."); fractions, negatives, signs, exponents, separators and other scripts' digits refused, never rounded. Note: required for any
  difference (server's wording "Explain the difference in a note: 100 units were expected and 96 were counted.") and for an administrator
  in a partner-operated shop even without one; ≤ 500 characters, no phone numbers or email addresses (shared rules).
- **Preview and confirmation.** A polite live region gives expected, counted and the signed difference, and in words "Stock will
  increase by N packs" / "Stock will decrease by N packs" / "No stock adjustment is required. The physical count will still be recorded."
  The confirmation lists product, unit, expected on hand, physical count, difference (with the words), reserved ("not changed"), on hand and
  available afterwards (estimate), the version counted against, and the note. Nothing is updated before the server answers.
- **Version.** At confirmation the stock is read again under the lock. If its version changed, nothing is created or sent: the confirmation
  is rebuilt with the new expected quantity and difference and must be confirmed again; if the new stock makes the count fall below the
  reserved units, or turns an unexplained count into one with a difference, the form returns with the reason. A `412 version_mismatch` is
  definitive: nothing is kept, the stock is read again, the form explains that nothing was recorded, empties the counted quantity and asks
  for a new count, which is a new request (new key, new If-Match) only when confirmed. Nothing is resent by itself. `428
  precondition_required` is explained the same way. A count without a difference keeps the version, so several such counts in a row (or
  from two tabs) at the same version are all recorded, each with its own key.
- **Reserved stock.** A count below the reserved units is refused at Review and in the preview ("The count cannot be lower than the 20
  packs reserved for orders…"); exactly the reserved units are allowed. The server's `409 quantity_exceeds_stock` is shown on the counted
  quantity and nothing is kept. No optimistic update, no shortage workflow.
- **Success.** The drawer shows the server's count record: "Stock count recorded: 100 expected, 96 counted, difference −4 packs. On hand is
  now 96 packs, 76 available. Count record count-…. Stock version …." Without a difference: "Stock count recorded with no stock change: …
  No movement was written and the stock version is unchanged. Count record …". The stock and the history are read again.
- **Request keys, tabs and recovery.** No new mechanism: the count is a fifth record type of the same store
  (`…pending:v1:{user}:{scope}:{product}:stock-count`, earlier records stay readable) with the same single Web Lock per user, shop and
  product and the same five-slot check, so an unresolved change of any kind locks all five actions, in every tab. A count record holds the
  key, the exact body, operation, product, scope, user, the original If-Match, creation time and the last failure's status, code and support
  reference; no token. A record that would not read back (for example a bad If-Match) is never created. After no answer, `408`, `429`,
  `409 inventory_busy`, `500` or `503 inventory_outcome_unknown`, Send again repeats the stored key, body and If-Match with **no client
  version check**: the server looks the key up before it compares the version (doc 28 §13.2), so a count it already saved is answered
  with its first result even though the stored If-Match is no longer current. Fails closed without Web Locks or writable site storage.
- **Key conflict.** `409 idempotency_conflict` goes to the shared review (no Dismiss): key, counted quantity, If-Match, confirmation time
  and support reference; the current stock; the latest adjustments (`type=adjustment`) with stock-count adjustments marked "Stock count
  adjustment" apart from ordinary ones; and the statement that a count without a difference writes no movement, so a missing movement does
  not show the count failed. Acknowledgement required, then archived with key, body and If-Match; no replacement key, no new endpoint.

### 25.1 Tests (2026-12-18)

| Check | Result |
|---|---|
| New unit tests | `inventory/stockCountRules.test.ts` (31): counted quantity (0 only typed, missing, fractions, signs, exponents, separators, other scripts' digits, range, no rounding); note rules (difference, partner-shop administrator with and without difference, contact details, length); exact body; reserved limit incl. exactly reserved; preview wording; stored count record (fifth operation, key/body/If-Match kept, no secret, refused without a valid If-Match or with an invalid body); API: exact URL, body, `Idempotency-Key` and `If-Match` on both routes, `StockCountDto` with `count` and empty `movements`, ETag fallback |
| New component tests | `inventory/StockCount.test.tsx` (28): not offered without opening stock; offered to both roles; read-only figures and only two inputs; empty and 5 invalid counts; preview for increase, decrease and none; note for a difference and for a partner-shop administrator; reserved refusal and exactly reserved; confirmation rows, key and If-Match, stock and history read again; owner route with 0; weak ETag kept and invalid ETag replaced by the body's version; zero-difference success; two zero-difference counts with different keys and the same If-Match; stale version rebuilds the confirmation; stale stock requiring a note returns to the form; 412 (nothing kept, field emptied, re-read, no resend, recount with new key and If-Match); 428; server reserved refusal; 503 then Send again with identical key, body and If-Match although the stock now reads another version; network failure kept across a reload; key conflict review (zero-difference statement, stock-count vs ordinary adjustments, archive); lock held elsewhere; no Web Locks |
| Two-tab tests | `inventory/crossOperationTabs.test.ts`: the scripted server now also applies the count rules (key before If-Match, 412, 428, zero difference keeps the version); 15 new tests: count vs receipt, adjustment, write-off and another count; count vs opening stock; If-Match of the read under the lock; three zero-difference counts at one version; lost answer recovered from another tab with the stale original If-Match, recorded once; 412 on retry with nothing resent; stale count without a key; closed tab; conflict archived once with If-Match; foreign record kept; reserved refusal and exactly reserved; no storage. Existing tests now cover five operations (28 in all) |
| Mutation checks | sending a current version instead of the stored If-Match on retry fails 20 tests; ignoring the detail's ETag fails 1; file restored and verified byte for byte |
| Regression | all 427 earlier tests passing |
| `npm test` (full suite, run twice, with console output) | 46 files, 501/501 passed both times; no `stderr` output |
| Typecheck, lint (`--max-warnings 0`), `format:check` | clean |
| `npm run build` | succeeds; the known chunk-size warning (bundle 1,111.58 kB, gzip 346.29 kB; was 1,103.37 kB / 344.22 kB: +8.21 kB, +2.07 kB gzip) |
| Real browser (Chromium 1255 via Playwright 1.65.1 in the scratchpad, Vite dev server, two tabs in one context, all `/api/v1/` requests mocked by a server following the count rules, proxy to a dead port) | 72/72 checks passed in three consecutive runs, no unmocked request: form, preview and confirmation; count vs receipt, adjustment, write-off, another count and opening stock; stale count needing a note; two zero-difference counts at one version; key-checked storage; 503 then resend from the other tab with the original If-Match, recorded once; closed tab; real 412 with recount; zero-difference key conflict review and archive; reserved in the form and from the server; owner route at 768 px; no Web Locks; no storage. Evidence: `test-results/browser-inventory/20261218_165341_part-5-4-stock-count/` |
| Real browser against the Admin API | not done; not authorised for this part |

## 26. E-commerce Admin Phase 2, Inventory: part 5.5, end-to-end test against the real Admin API (2026-12-18, awaiting review)

This is the first run of the inventory portal against the real backend. Requests went from real Chromium to the Vite dev server
(`localhost:5173`, same-origin `/api` proxy) and on to `Dharma.Admin.Api` in the **Test** environment (`127.0.0.1:5100`, no launch
profile). The API used a dedicated database, `dharma_e2e_inventory_20261218_170520`, on the isolated MySQL test server (3307, UUID verified),
and the isolated Redis (6380). Every operation was confirmed in that database.

**Nothing was changed:** no frontend or backend code, API contract, migration, Development database, Docker container or `Dharma.Api`. Doc 28 was not
edited, because no contract discrepancy was found. Evidence (README, screenshots, `results.json`, `network.json`):
`test-results/browser-inventory/20261218_192408_part-5-5-e2e/`.

- **Setup.**
  - The 16 existing migrations were applied to the E2E database only: `dotnet ef … --connection`, with the connection variable set and checked.
  - The Test API was identified by its log line, by the admin session row in the E2E database (ruling out the in-memory fallback), and by its outbound connections (only 3307 and 6380).
  - Synthetic data went through the real API: shops, products, stock operations, and `POOJA_SHOP` assigned with `If-Match`.
  - Documented direct fixtures, used only where no API exists:
    - the owners' and the customer's user rows (sign-up exists only in `Dharma.Api`);
    - reserved quantities on 4 products (reservations, M4, are **not** implemented);
    - one session revocation (`sessions.State`).
- **Results.**
  - API contract checks: 32/32.
  - Admin browser run: **92/92**. Overview; opening stock including 0; receipts with a lost answer re-sent under the same key, the database proving one commit; adjustments and write-offs with form and server refusals (409 audited `Denied`); counts +/−/0 (a zero difference gives `MovementId` NULL and an unchanged version); 428; real 412; below reserved; movement history (types, signs, actor names, pagination, type and date filters, from inclusive and to exclusive at exact timestamps); six cross-tab pairs; a lost count answer re-sent from the other tab with the stale original `If-Match` and replayed once; a real `idempotency_conflict` on a zero-difference count, reviewed and archived; a foreign record kept.
  - Shop owner: 30/34. Own products only; all five operations on the partner route; no actor names; cross-shop, other-owner, Dharma-shop and admin-route requests refused (404/403) with nothing written; the customer refused (code suppressed, verification 401). The 4 failed checks were test-design errors, explained in the README and re-tested.
  - Session re-test: **9/9**. Token renewal after a real expiry (401 → one refresh → retry), and sign-out after revocation.
  - Network: same origin only, nothing to port 5000, UUID `Idempotency-Key` on every change, `If-Match` on counts only, `ETag` equal to the body version, problem+json errors. No console errors or React warnings.
  - A first admin attempt failed on script errors only (the database stores `client:` + SHA-256 of user, operation and key, not the raw key). All of its writes were re-verified in the database. It is kept in the evidence.
- **Frontend defects found:** none functional. Cosmetic and pre-existing: quantities of 1 read "1 packs" in some messages and lists. Not changed in this part.

### 26.1 Tests (2026-12-18)

| Check | Result |
|---|---|
| Real Chromium, admin (two tabs) | 92/92 (final run, fresh not-configured products) |
| Real Chromium, shop owner and customer | 30/34 (4 test-design failures, explained; re-tested below) |
| Real Chromium, session expiry and revocation | 9/9 |
| API contract checks (no browser) | 32/32 |
| `npm test` (full suite) | 46 files, 501/501 |
| Typecheck, lint (`--max-warnings 0`), `format:check` | clean |
| `npm run build` | succeeds; bundle 1,111.58 kB, gzip 346.29 kB, the same as Part 5.4 (no frontend change); the known chunk-size warning |
| Backend (isolated MySQL 3307 / Redis 6380, after the Test API was stopped) | full rebuild `--no-incremental -warnaserror`: 0 warnings, 0 errors. Unit 765/765; Architecture 27/27; Admin API 384 passed, 1 skipped (the existing skip); Integration 119/119 (`-m:1`); inventory MySQL regression set 229/229 |

### 26.2 Findings for review (not changed)

- **Access-token clock skew.** The Admin API does not set `TokenValidationParameters.ClockSkew`, so ASP.NET's default of 5 minutes applies. An access token with a 10-minute lifetime is accepted for up to about 15 minutes (measured: accepted 10 s after `exp`, refused 15 s after `exp` + 5 min). Revocation is not affected, because the session is checked on every request (refused at once). A backend decision; not changed.
- **Cross-origin `ETag`.** The CORS policy exposes only `X-Correlation-ID` and `Retry-After`. Through the same-origin proxy, `ETag` was always readable and matched the body. A deployment with the portal on another origin needs `ETag` exposed, or relies on the body's `version` (doc 28, part 5.1 note). An environment consideration.
- **Synthetic shops created inactive.** The portal says so ("This shop is inactive"); inventory is unaffected. Data only.

### 26.3 Open before release

- The correlation id on the log line of unhandled exceptions (host-wide; a separate release prerequisite, still open).
- Reservations (M4) and Checkout integration: without them, the Checkout oversell risk recorded in doc 28 remains.
- A decision on the clock skew (§26.2) and on exposing `ETag` for a cross-origin deployment.
- The inventory migrations are still not applied to the development database (§21).

## 27. E-commerce Admin Phase 2, Inventory: Phase 6 stage A, order actions (2026-12-19, complete, accepted for development)

Confirm, start processing, ready and cancel for staff (`api/v1/admin/orders/{id}` and `api/v1/partner/shops/{shopId}/orders/{id}`), and the customer's
cancellation while `Pending` (`POST /api/v1/orders/{id}/cancel`). With an order version (`ETag`/`If-Match`), durable `Idempotency-Key` records and
staff audit. No action changes stock. Design, deviations and test results: [28 §20](architecture/28-inventory-management.md).

- Migration `20261218195916_AddOrderActions` (`orders.Version`, `order_action_requests`): isolated test server only, **not** applied to development.
- Existing tests changed: the state machine allows `ReadyForDelivery → Cancelled` (T9); the pre-migration seed writes orders with SQL, because the
  model now has a column the old schema lacks; the stock-count model test no longer expects its migration to be the last.
- Tests (isolated MySQL 3307 / Redis 6380): Unit 783, Architecture 30, Admin API 411 passed and 1 skipped, Integration 121 passed.
- **Accepted for development on 2026-12-19.** Uncommitted. This is not a release approval: stage A must not be released without stages B and C.
- Stage B (reservations, release, dispatch, expiry): [28-stage-b-reservation-design.md](architecture/28-stage-b-reservation-design.md).
  Design and migration approved on 2026-12-19.
  - **Approved:** D1 immutable reservations with their state from the ledger; D2 the worker closes `Pending` orders of inactive shops;
    D3 whole-order dispatch by administrators and owners, duplicates refused; D4 reservations and releases hidden in the stock history by default;
    D5 `order_status_history` append-only.
  - **Step B1 implemented and accepted:** migration `20261219050736_AddInventoryReservations`, append-only protection of reservations, order actions
    and order history, and a guard in `AddOrderActions.Down`. Isolated test server only, **not** applied to development; uncommitted.
  - All proofs R1–R18 passed on MySQL. One CHECK needed `IS TRUE` around the approved expression (MySQL error 3812).
  - Tests: Unit 804, Architecture 30, Admin API 445 passed and 1 skipped, Integration 121 passed. Evidence: `test-results/stage-b1/20261219_104515/`.
  - **Careful:** `Dharma.Api` applies pending migrations when it starts in Development, so starting it from this branch applies this one too.
  - **Step B2 implemented and accepted:** `IOrderInventory` (reserve, state, release, dispatch), its store and the transaction lock registry. It only
    stages changes in the caller's transaction. Called by the order actions since step B3. Uncommitted.
  - Tests for B2: 36 new MySQL cases including races, 12 unit, 2 architecture. Suites: Unit 816, Architecture 32, Admin API 481 passed and 1 skipped,
    Integration 121 passed. Evidence: `test-results/stage-b2/20261219_121311/`. Details: design §18.
  - **Step B3 accepted:** confirming needs reserved stock and, after the deadline, expires the order (`409 order_expired`); cancelling releases the
    stock; new dispatch endpoints for administrators and shop owners deduct it. Notes of cancellations are checked for contact details. No schema change. Uncommitted.
  - Tests for B3: 46 new MySQL cases, 3 over HTTP, 1 through the customer API, 9 unit. Suites: Unit 825, Architecture 32, Admin API 530 passed and 1 skipped,
    Integration 122 passed. Evidence: `test-results/stage-b3/20261219_131140/`. Details: design §19.
  - Administrators would have seen customer names in the stock history of cancelled orders (design §19.4); fixed in step B5.
  - **Step B4 accepted:** `ReservationExpiryWorker` in `Dharma.Api` closes pending orders past their deadline and pending orders of inactive shops, and
    releases their stock, once, also with several instances. It shares its rule with the late confirmation. On by default, off in Development and Test. Health check
    `reservation-expiry` on `/health/ready` (*Degraded*, HTTP 200). No migration. Uncommitted.
  - Tests for B4: 48 new MySQL cases, 28 for worker, health and host, 3 architecture rules. Suites: Unit 825, Architecture 35, Admin API 578 passed and 1 skipped,
    Integration 150 passed. Evidence: `test-results/stage-b4/20261219_160109/`. Details: design §20.
  - **Step B5 implemented, awaiting review:** the existing movement history (Admin and Partner API, portal tab) includes the movements of orders. `reserved` and
    `released` are hidden unless `includeReservations=true`, and as `type` without it are `400 inventory_query_invalid`; `dispatched` is always visible. No customer is
    ever named; entries carry the order id and number only. Unknown stored types are answered as `unknown` instead of `500`. Portal switch "Show reservations".
    No migration, uncommitted.
  - Tests for B5: 7 new MySQL cases over HTTP, 9 unit, 1 architecture, 11 portal, 76 browser checks. Suites: Unit 834, Architecture 36, Admin API 585 passed and 1 skipped,
    Integration 150, portal 512 passed. Evidence: `test-results/stage-b5/20261219_164841/`. Details: design §21.
- **Delivered, 2026-12-21:** administrators and the current owner of the shop mark a dispatched order as delivered, for good. No stock and no payment
  effect. Rules, decisions and release order: doc 28 §20.8. Uncommitted, not deployed.
  - **Backend, accepted:** action `deliver` on both order routes, migration `20261221114921_AddDeliverOrderAction` (one check constraint; isolated test server
    only, **not** applied to development). Unit 888, Architecture 46, Admin API 873 passed and 1 skipped, Integration 214 passed. Evidence:
    `test-results/delivered-order-lifecycle-backend/20261221_174259/`.
  - **Portal, implemented:** "Mark as Delivered" with a confirmation that it is final. After a lost answer the order is read again, and a retry repeats the same request.
    Details, history, list and counts come from the server. Portal 633 passed. Evidence: `test-results/delivered-order-lifecycle-frontend/20261221_180123/`.
  - **End-to-end validation with the real APIs, MySQL and Redis: PASS** (140 checks, both roles; isolated test stack). Evidence:
    `test-results/delivered-order-lifecycle-e2e/20261221_182242/`.
  - **Not included:** failed deliveries, returns, cash on delivery, online payment, proof of delivery.
- Stage C (cart and checkout), design `28-stage-c-checkout-design.md`: C1A to C4 accepted. C5 (mobile checkout, with giving up an open order), C6 (final validation)
  and C7 (an empty cart belongs to no shop; a changed price must be accepted) are implemented and await review. Uncommitted, not applied to any Development or
  production database. **Not ready for production:** the blockers are in 28-C §9.5 (largest order quantity: BLOCKED until the product owner confirms it;
  privileges of existing runtime accounts, to be corrected by an operator with the steps of 28-C §9.4).

---

## 28. Master roadmap: mobile UI, security, payments, production (2026-12-21)

One workstream at a time. Each ends with a review by the product owner. Pandit Management and Spiritual Services stay deferred.

| Workstream | Feature status | Approval |
|---|---|---|
| 1. Mobile UI modernisation | Implemented, validated on an Android emulator, uncommitted | **Awaiting review (Gate 1)** |
| 2. SMS provider and sign-in security | Not started | Starts only after Gate 1 |
| 3. Payments: cash on delivery and online | Not started | – |
| 4. Production readiness | Not started | – |

**Release readiness: not ready.** A finished feature here is not a released one: nothing is deployed, six migrations are pending on development (§5.1),
and workstreams 2 to 4 are open.

### 28.1 Workstream 1

- **Scope:** Home, Categories, product list and details, cart, checkout, confirmation, orders, profile, addresses, login, OTP and onboarding. The first part is in
  commit `6c88062`; the cart, checkout, account and small-screen part is uncommitted. No change to prices, cart, checkout, order or session logic, and no new package.
- **Tests:** Jest 490 of 490 (42 suites), ESLint clean, Android release build successful. `npx tsc --noEmit` still reports the older TS5101 (`baseUrl`); the app code has no other type error.
- **Integration:** the whole journey on a Pixel 7 emulator (Android 16) against a stand-in server with synthetic data, also at 360 × 640 with 130 % text.
  **Not tested:** the real API with this version, a physical phone, iOS, TalkBack.
- **Evidence:** `test-results/mobile-ui-modernisation/20261221_203228/README.md`.
- **Open business decisions:** wording of a zero delivery fee, what the checkout says about payment, price shown once or twice in Product Details, own product photos of the shops.
- **Next task:** review by the product owner. Then workstream 2, beginning with its audit.

## 29. Restaurants and Cloud Kitchens (2026-12-26)

Top priority since 2026-12-26. Production OTP onboarding and the Azure deployment are postponed. Decisions and rules:
[`architecture/29-restaurant-domain.md`](architecture/29-restaurant-domain.md).

| Phase | Implemented | Tested | Accepted |
|---|---|---|---|
| 0. Discovery (report only) | – | – | Yes. Decisions 1–6 approved; 7–12 open |
| 1A. Domain rules | Yes | Yes, unit tests | **Yes, 2026-12-26** |
| Admin API baseline repair (two outdated tests) | Yes | Yes | **Yes, 2026-12-26** |
| Migration protection (authorisation 7) | Yes | Yes, full MySQL regression | **Yes, 2026-12-26** |
| 1B design with its six decisions | Report only | – | **Yes, 2026-12-26** |
| 1B. Domain rules and database foundation, seven tables | Yes; on no Development or Production database | Yes, isolated MySQL server | **Yes, 2026-12-27** |
| 1C. Partner APIs on the admin host, with the repaired application rule | Yes | Yes, also on the isolated MySQL server | **Yes, 2026-12-27** |
| 1D. Portal pages for administrators and partners | Yes | Yes, portal tests and browser | **Yes, 2026-12-27** |
| 2. Menus: rules, six tables, APIs, portal | Yes; on no Development or Production database | Yes, also on the isolated MySQL server and in a browser | Decisions D1 to D9 approved 2026-12-27, **result accepted 2026-12-27** |
| 3A. Public read-only customer API | Yes | Yes, also on the isolated MySQL server | **Yes, 2026-12-27** |
| 3B. Delivery by PIN code: one table, partner and administrator screens, customer API | Yes; on no Development or Production database | Yes, also on the isolated MySQL server | **Yes, 2026-12-27** |
| 3C. Pictures: processed at upload, two sizes, customer API | Yes; no migration; no storage in Production | Yes, also on the isolated MySQL server and on Linux | **Yes, 2026-12-27** |
| 3D. Customer app: food screens, reading only | Yes, uncommitted | Yes, app tests, browser and Android emulator; not on iOS or a real phone | **Yes, 2026-12-28** |
| 3E. Regression of all parts | – | Yes, 4,105 automated tests passed, 0 failed, 1 skipped as before | **Yes, 2026-12-28** |
| 4A. Food cart: three tables, customer API, app | Yes, uncommitted; on no Development or Production database | Yes, also on the isolated MySQL server, in a browser and on the Android emulator | **Yes, 2026-12-28** |
| 4B. Checkout quote: one table, three columns, customer API, order terms in the portal | Yes, uncommitted; on no Development or Production database | Yes, also on the isolated MySQL server | **Yes, 2026-12-28** |
| 4C. Orders: five tables, one column, customer API | Yes, uncommitted; on no Development or Production database | Yes, also on the isolated MySQL server | **Yes, 2026-12-28** |
| 4D. Payments: three tables, five columns, customer API, cash settings in the portal; no provider | Yes, uncommitted; on no Development or Production database | Yes, also on the isolated MySQL server; online payment with a test double only | **Yes, 2026-12-29**, provider open |
| 4E. Customer app: checkout, payment, orders; list of orders in the customer API; no migration | Yes, uncommitted | Yes, app tests, browser and Android emulator against the real API; online payment with a test double only; not on iOS or a real phone | Awaits review |
| 5: partner orders, kitchen, dispatch, tracking | No | No | After the review of 4E |

Phases 1A to 3C are in commit `576b32d` (2026-12-27). "Uncommitted" further below describes the day of the entry.

- **Phase 1A:** outlet kinds and services, status of businesses and outlets, opening hours, the decision whether an outlet takes an order, members
  and permissions, money in paise. All in `backend/src/Restaurant/Domain/`.
- **Approved decisions:** (1) purely vegetarian, without egg; (2) a separate cart and order domain for food; (3) businesses are organisations with the
  members Owner, Manager and KitchenStaff, who can be restricted to outlets; (4) food amounts in whole paise, INR only; (5) partner endpoints in
  `Dharma.Admin.Api` under their own policy, and `RESTAURANT` is not an administrator permission; (6) a menu belongs to one outlet.
- **Phase 1B step 1:** rejection is final and a new attempt is a new application that names the old one; archive is separate; outlets are Draft, Active
  or Deactivated; FSSAI licence with review, valid through its last local day; reason codes with a note for `other`; last-owner rule with the security
  exception and the required administrator alert; new order reasons `licence_missing` and `licence_expired`.
- **Businesses without a reachable owner (accepted in Phase 1B):** they may continue trading and are never suspended or deactivated automatically for this.
  Administrators can find them and may suspend them. Deactivating an account is never blocked to keep an owner (document 29, §7a).
- **Tests of step 1:** unit 1135 passed, architecture 53, and the tests without a database as before (Admin API 116, integration 60, migration safety 48).
  The MySQL tests were not run, because this step may not connect to MySQL. Evidence: `test-results/restaurant-cloud-kitchen-phase-1b-step-1/`.
- **Tests of Phase 1A (2026-12-26):** unit 1056 passed (168 of them new), architecture 46, Admin API 875 with 0 failures and 1 older skipped test, integration 214,
  portal 633, mobile 490.
- **Admin API baseline repair:** two tests did not know the committed administrator password feature. Only the tests changed, no authorization rule.
- **Known problems, older than this work:** the mobile `typecheck` reported TS5101 (repaired 2026-12-28); Jest does not exit by itself.
- **Evidence:** `test-results/restaurant-cloud-kitchen-phase-1a/`, `test-results/admin-api-baseline-repair/`, `test-results/restaurant-cloud-kitchen-phase-1b-design/`.
- **Phase 1B decisions (2026-12-26):** approval only on the business; one role per user and business; always at least one active owner; rejection and
  archive are separate; administrators add members; opening hours included; the `RESTAURANT` role was planned for 1C and then dropped, no such role is needed; orders only with a valid FSSAI licence; staged
  rollout of the pending migrations; migrations only by an explicit command.
- **Migration protection (authorisation 7, 2026-12-26):** built, tested and accepted, uncommitted. No API migrates or seeds at start; the EF tools have no
  default database; `dharma-migrate` checks target, server, history and the reviewed SQL. Evidence: `test-results/migration-safety-protection/`.
  Both APIs refuse to start in Development until its pending migrations are applied: nine since Phase 3B.
- **Phase 1B step 2 (2026-12-27):** migration `AddFoodPartnerFoundation` with seven new tables, stores, services for businesses, members and outlets,
  lock order, versions and audit (document 29, §12). Evidence: `test-results/restaurant-cloud-kitchen-phase-1b-step-2/`.
- **Phase 1C (2026-12-27):** 34 endpoints for administrators and 13 for partners (document 29, §13); no migration or package.
  Members of a food business can sign in to the admin host with a code, without any role (approved on 2026-12-27).
  **Accepted rule for applications:** an administrator enters the first one for an existing account; only owners may apply for another business, not managers, kitchen staff or accounts without an active membership; self-registration is deferred.
  **Repaired on 2026-12-27 after approval:** the partner route had accepted managers, kitchen staff and accounts without a membership too; they now get 403. Note: `test-results/restaurant-cloud-kitchen-phase-1c/20261227_091355/CORRECTION-20261227-business-applications.md`. Evidence: `test-results/restaurant-cloud-kitchen-phase-1c/`.
- **Before the launch for customers:** a food-law adviser must confirm the FSSAI rules (document 29, §12).
- **Later improvements:** a limit on applications per owner (product decision), a search of businesses by name, account lookup beyond the first 100, partner pages
  without a new sign-in for somebody who already has a portal role (document 29, §14).
- **Phase 1D (2026-12-27):** portal pages for administrators and food partners, no migration, no package, no change of an authorization policy (document 29, §14).
  Evidence: `test-results/restaurant-cloud-kitchen-phase-1d/`.
- **Phase 2 (2026-12-27):** menus per outlet with categories, dishes, sizes, add-ons, pictures, "sold out", publishing and copying
  ([`architecture/30-restaurant-menus.md`](architecture/30-restaurant-menus.md)). Migration `AddFoodMenus`, no new package, no change of an accepted rule or of Pooja Samagri.
  Evidence: `test-results/restaurant-cloud-kitchen-phase-2/`.
- **Open before the launch, from Phase 2:** storage for pictures in Production (uploads answer 503 until then) and the tax duties behind the prices (tax adviser).
- **Phase 2 accepted (2026-12-27).**
- **Phase 3 (2026-12-27):** the design is approved: `test-results/restaurant-cloud-kitchen-phase-3/DESIGN.md`. **Step 3A** is built: the anonymous, read-only API `/api/v1/food/outlets` in `Dharma.Api`
  ([`architecture/31-food-catalogue.md`](architecture/31-food-catalogue.md)). Only outlets with a valid verified licence and a published menu are public, until a food-law adviser has confirmed the rule. No migration, no new
  package, no pictures, no PIN codes, no app screens. Evidence: `test-results/restaurant-cloud-kitchen-phase-3a/`.
- **Phase 3A accepted (2026-12-27)**, including that an outlet without any active dish on its published menu is hidden.
- **Phase 3B (2026-12-27):** each outlet has a list of at most 200 delivery PIN codes. Owners and assigned managers change it, administrators see it. The customer API answers for one PIN code and never lists
  them ([`architecture/31-food-catalogue.md`](architecture/31-food-catalogue.md) §4). Migration `AddFoodOutletServiceAreas`, no new package, no app screens. The accepted order rules are unchanged, so Phase 4 must
  check the PIN code itself. Evidence: `test-results/restaurant-cloud-kitchen-phase-3b/`.
- **Phase 3B accepted (2026-12-27)** with four requirements for the launch: trusted proxies, a limit per client address, logs without PIN codes and query strings, and a check of the PIN code by Phase 4 itself
  ([31](architecture/31-food-catalogue.md) §7, L1 to L4).
- **Phase 3C (2026-12-27):** uploads are decoded and encoded again with SkiaSharp into two WebP files without any metadata; the original is not kept. Customers fetch pictures only through the API and only of
  dishes on a public menu. Production has no storage, so uploads answer 503 there. Rules: [30](architecture/30-restaurant-menus.md) §6. Evidence: `test-results/restaurant-cloud-kitchen-phase-3c/`.
- **Phase 3C accepted (2026-12-27).**
- **Phases 3D and 3E (2026-12-27 and 28):** the customer app shows restaurants and cloud kitchens, menus and dishes. A switch on Home changes between Pooja Samagri and Food; the five tabs are unchanged.
  Nothing can be ordered. No backend, portal or database change, no new package. Rules: [`architecture/31-food-catalogue.md`](architecture/31-food-catalogue.md) §8 and [`ux/navigation.md`](ux/navigation.md).
  Evidence: `test-results/restaurant-cloud-kitchen-phase-3d-3e/`.
- **Release blockers for food:** L1 to L4 ([31](architecture/31-food-catalogue.md) §7), picture storage in Production, the food-law and tax confirmations, a payment provider with a sandbox test, and fourteen pending migrations.
  Until then food is switched off in Production.
- **Phases 3D and 3E accepted (2026-12-28).** Close-out tasks of the same day, uncommitted, await review: `test-results/restaurant-cloud-kitchen-phase-3-closeout/`.
  - **`FOOD_MARKETPLACE_ENABLED`** (`EXPO_PUBLIC_FOOD_MARKETPLACE_ENABLED`, `mobile/src/features/food/foodEnabled.ts`): on in Development and Test, off in Production and for every missing or
    invalid value. **Food must stay off in Production until phases 4 and 5 are accepted, all launch blockers are cleared and the product owner has approved it.** Details: [31](architecture/31-food-catalogue.md) §7a.
  - **`npm run typecheck` of the app works again** and checks all sources and tests: 0 errors.
  - Commit `576b32d` contains phases 1A to 3C and nothing of 3D or 3E. It is on both remotes and holds 76 MB of test logs.
- **Master order for phases 4A to 5 (2026-12-28):** one phase after the other, each with its own review. Payment provider and tax rules are open. Customers must not order food in Production before phase 5 is
  accepted.
- **Phase 4A accepted (2026-12-28):** food cart in the customer API and in the app, separate from the cart of Pooja Samagri. One cart for each customer, one outlet for each cart, 30 minutes, prices only
  from the server, replacing another cart only after a question. Migration `AddFoodCarts` (three new tables), no new package. Rules, all confirmed:
  [`architecture/32-food-cart.md`](architecture/32-food-cart.md) §2. Evidence: `test-results/restaurant-cloud-kitchen-phase-4-5/phase-4a/`.
- **Phase 4B (2026-12-28), accepted:** the server checks and prices the food cart for delivery or takeaway and answers with a quote that counts for 10 minutes. Changed prices need the consent of the
  customer. Outlets have a minimum order, a delivery fee and collection instructions, which partners set in the portal. Migration `AddFoodCheckout`, no new package. **No order, no payment, no app screen.**
  Rules, open defaults and what the tax adviser must confirm: [`architecture/33-food-checkout.md`](architecture/33-food-checkout.md). Evidence: `test-results/restaurant-cloud-kitchen-phase-4-5/phase-4b/`.
- **Phase 4C (2026-12-28), accepted with its six decisions:** a confirmed quote becomes exactly one order, in one transaction and with everything copied. Cash orders are placed; online orders wait for a
  payment. Orders are off outside Development and Test (`FoodOrdering:Enabled`). Migration `AddFoodOrders`, no new package. **No partner screen, no app screen.** Rules:
  [`architecture/34-food-orders.md`](architecture/34-food-orders.md). Evidence: `test-results/restaurant-cloud-kitchen-phase-4-5/phase-4c/`.
- **Phase 4D (2026-12-29), accepted with decisions 1 to 7; the provider is open:** each outlet decides whether it takes cash and up to which total; cash is off until then. Online payment has ten minutes, up to five attempts, and counts only after
  our server has asked the provider. Money that arrives too late is kept for a review and never makes an order. **No provider is chosen; only a test double was used.** Migration `AddFoodPayments`, no new package.
  Rules: [`architecture/35-food-payments.md`](architecture/35-food-payments.md). Providers: [`architecture/36-payment-provider-comparison.md`](architecture/36-payment-provider-comparison.md). Evidence:
  `test-results/restaurant-cloud-kitchen-phase-4-5/phase-4d/`.
- **Phase 4E (2026-12-30), accepted:** customers can order in the app: checkout, change of price, cash, orders and their states. The way to an online payment is built, but without a provider the app does
  not offer it. The customer API got a list of orders. No migration, no new package. Food stays off in Production. Rules: [`architecture/37-food-ordering-app.md`](architecture/37-food-ordering-app.md). Evidence:
  `test-results/restaurant-cloud-kitchen-phase-4-5/phase-4e/`.
- **Phase 5 (2026-12-30), accepted:** outlets accept, prepare, hand over, reject and cancel food orders in the portal, with an order list, a kitchen board and a view for administrators. Orders that
  nobody accepts in ten minutes end by themselves. The app shows the real state and its history. Notices are written to the outbox, but **nothing is sent, because no provider is chosen**. Migration
  `AddFoodOrderProgress`, no new package. Food stays off in Production. Rules: [`architecture/38-food-order-management.md`](architecture/38-food-order-management.md). Evidence:
  `test-results/restaurant-cloud-kitchen-phase-4-5/phase-5/`.
- **Archive protection (2026-12-30), accepted:** an outlet or business with food orders that have not ended cannot be archived. No migration. Rules: doc 38 §4. Evidence:
  `test-results/restaurant-cloud-kitchen-phase-4-5/archive-protection/`.
- **Core development of the food marketplace is complete** (product owner, 2026-12-30): phases 1A to 5 and the archive protection are accepted. **This is no approval for Production.** Food stays off there, the
  migrations are not applied to Development or Production, no provider for payments or messages is chosen, and the blockers in section 11 of the phase 5 report are open.
- **Production Readiness** is a separate programme. It has not started and needs an order of its own.

### Pandit and Pooja services (state of 2027-01-01)

This supersedes the older statements above that Pandit management has not started.

- **Phases 0 to 3, 4A to 4C:** accepted and committed (4B as `b900716`, 4C as `3aba762`, the latter local only). Pandit profiles with verification, Pooja catalogue with approval, schedules, service areas and the calculation of free times.
- **Phase 4D:** accepted, committed locally. Phase 4 is complete. Everybody can read published Poojas and free times without signing in, within limits counted in Redis. Free times are off in Production.
- **Phase 5 (bookings), backend implemented, awaits review, not committed:** customers request a ceremony, the system chooses the Pandits and holds their time, and the last acceptance confirms. Moving, cancelling, exchange and the end of a ceremony are included, with endpoints for customers, Pandits and administrators. Contact data need the new role `BOOKING_CONTACT`, which nobody has, and every access is recorded. One new migration (`20270101154843_AddPoojaBookings`).
- **Bookings are off everywhere** (`PoojaBooking:Enabled`). No pages, no app screens, no messages, no payment. Nothing is applied to Development or Production. Open before a pilot: A4, A5, D24, B7.
- Documents: [`pandit-pooja-spiritual-services/`](pandit-pooja-spiritual-services/PHASE-5-IMPLEMENTATION-REPORT.md).
