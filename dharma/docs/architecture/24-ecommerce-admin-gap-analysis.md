# 24 E-commerce Admin: scope and gap analysis

Status: analysis only (2026-12-14; scope clarified the same day, see §1). No source, configuration,
database or migration changes were made.
Inspected:
- the working tree of branch `feature/admin-panel-project`, including uncommitted P0 work;
- the 11 EF Core migrations up to `20261016133614_AddBookingSlots`;
- `DharmaDbContextModelSnapshot`.

> **Update 2026-12-15:** §2–§8 describe the state on 2026-12-14. Since then the audit trail and role
> management ([25](25-admin-audit-and-role-management.md)), categories, products and product images
> ([26](26-catalog-administration.md)) and shop management ([27](27-shop-management.md)) were
> delivered. The tables of Phases 0 and 1 in §10 show what is done.

Legend:
- ✅ Completed
- 🟡 Partially completed
- ❌ Missing
- ⛔ Blocked by a dependency
- ❓ Requires an architecture or business decision

Complexity: **S** ≈ 1–3 dev-days · **M** ≈ 4–8 · **L** ≈ 2–3 weeks · **XL** > 3 weeks. These are
relative sizes for planning and include backend, frontend and tests; they are not commitments.

---

## 1. Scope confirmation

### 1.1 Phased admin scope (clarified 2026-12-14)

The admin portal covers three business areas, delivered in order. Each phase starts only after the
previous one is complete.

| Order | Area | Status |
|---|---|---|
| 1 | **Pooja Samagri / E-commerce Admin** (this document) | **Current focus.** All new development goes here. |
| 2 | **Pandit Management** | Next, after E-commerce Admin is complete. Not implemented yet. |
| 3 | **Booking Management** | After Pandit Management. Not implemented yet. |
| — | Restaurant Management | Outside the scope of this document. Domain rules (Phase 1A) were approved on 2026-12-26: [29](29-restaurant-domain.md). Admin pages and endpoints need separate approval. |

Rules while E-commerce Admin is in progress:
- **Keep** the Pandits and Bookings navigation entries, their *planned* placeholder pages, and the
  dashboard cards and shortcuts ("Total pandits", "Total bookings"). Do not remove or hide them.
- **Do not implement** Pandit or Booking admin functionality yet.
- **Preserve** the existing Pandit and Booking backend projects, customer APIs, database entities
  and documentation unchanged.
- Restaurant: no admin UI, API or workflow.

### 1.2 E-commerce Admin capabilities (phase 1 of the admin scope)

**In scope now:**
- dashboard and analytics;
- customers;
- shops and onboarding;
- product categories, products and product images;
- inventory;
- orders;
- payments and refunds;
- delivery;
- coupons and offers;
- notifications;
- reports;
- admin users and permissions;
- audit history.

**Deferred to later admin phases (kept as they are, not implemented now):** Pandits, Pandit
services, availability and slots (Pandit Management); Pandit bookings (Booking Management).

**Not in the current implementation scope:** restaurants and menus.

Existing artefacts that stay unchanged:
- the Pandit customer API and tables (`pandits`, `pandit_services`, `booking_slots`);
- the `Booking` and `Restaurant` project shells;
- the `/pandits` and `/bookings` *planned* pages, their navigation entries, and the "Total pandits"
  and "Total bookings" dashboard cards.

The roadmap below covers E-commerce Admin only. Pandit and Booking Management will get their own gap
analysis once E-commerce Admin is complete.

**Preserved architecture:**
- the React/Vite/MUI portal (`admin/`);
- the separate `Dharma.Admin.Api` (port 5100, audience and issuer `dharma-admin-api`, its own
  signing key);
- the modular monolith;
- the shared `Dharma.Infrastructure`/`DharmaDbContext` on MySQL;
- per-request database revalidation of account, session and roles (`Dharma.Api.Hosting/Authorization/CurrentAccess.cs`).

### Source-of-truth naming corrections

These are differences between the brief and the actual schema.

| Brief says | Actual schema | Note |
|---|---|---|
| `products.shop_id` | `products.PoojaShopId` (FK → `pooja_shops.Id`, `Restrict`) | Rule 2 is already enforced: the column is non-null with an FK. |
| `orders` shop link | `orders.ShopId` (FK → `pooja_shops`) | One order belongs to exactly one shop. |
| "Dharma-operated shop record" | No such concept | `pooja_shops` has only `Id, OwnerUserId, Name, IsActive, CreatedAtUtc, UpdatedAtUtc`. |
| inventory, payments, refunds, coupons, delivery, notifications, admin audit tables | **Do not exist** | They appear only in the conceptual `04-database-design.md`. |

---

## 2. Completed functionality (what exists today)

### Backend: Admin API (`backend/src/Dharma.Admin.Api`)

| Capability | Route / file | Status |
|---|---|---|
| Admin OTP login, refresh, logout, me | `POST /api/v1/auth/request-otp`, `/verify-otp`, `/refresh`, `/logout`; `GET /api/v1/auth/me` (`Controllers/AuthController.cs`) | ✅ Decoy challenge for ineligible phones, 2 s minimum response time, `adm.` refresh tokens. |
| Policies | `Authorization/AdminAuthorization.cs`: `AdminOnly`, `PoojaShopOnly`, `PortalUser` (default and fallback), `ActiveSession` | ✅ Roles are re-read from `user_roles` on every request, never taken from the token. |
| First-admin bootstrap | `Operations/AdminBootstrapCommand.cs`, `Identity/Application/AdminBootstrapService.cs` | ✅ Operator command. |
| List all shops (admin) | `GET /api/v1/admin/shops?page&pageSize` (`AdminShopsController.cs`) | ✅ Read-only and paged. |
| Own shop (shop owner) | `GET /api/v1/partner/shops/{shopId}` (`PartnerShopsController.cs`) | ✅ Ownership comes from `pooja_shops.OwnerUserId`. A foreign shop answers 404 (no probing). |
| Catalog read (admin) | `GET /api/v1/product-categories`, `/products`, `/products/{id}` (`CatalogController.cs`) | 🟡 Reuses the **customer** query, so inactive or unavailable products, inactive categories and inactive shops are invisible to admins. |

### Backend: domain and persistence reusable by Admin

- **Catalog:** `pooja_shops`, `product_categories` (unique name), `products` (unique `PoojaShopId+Sku`,
  `ImageUrl`, `IsActive`, `IsAvailable`, `Price` INR).
  - Code: `PoojaSamagri/Application/*`, `EfShopStore.cs`, `PoojaSamagriCatalogQueryService.cs`.
- **Orders:**
  - Tables: `orders`, `order_items` (name and SKU snapshots), `order_addresses` (snapshot),
    `order_status_history`, `order_idempotency_records`.
  - State machine: `Order/Domain/Order.cs` (Pending → Confirmed → Processing → ReadyForDelivery →
    OutForDelivery → Delivered; cancel from the first three states).
  - Customer checkout (`OrderCheckout.cs`): idempotent, under a Redis cart lock, with price
    revalidation.
  - Customer history: `OrderHistory.cs`.
  - Index `orders(ShopId, Status, CreatedAtUtc)` already supports shop order queues.
- **Customers:**
  - Tables: `users` (`IsActive`), `customer_profiles`, `customer_addresses`, `sessions`, `roles`,
    `user_roles`.
  - Since the P0 pass, deactivation and session revocation take effect on the **next request** on
    both APIs.
- **Audit:** `auth_audit_events` (authentication events only).
- **Messaging:** `outbox_messages`/`inbox_messages` tables and `JsonEventPublisher`.
  - **No dispatcher** (hosted service) exists, so nothing consumes the outbox.

### Frontend (`admin/src`)

| Capability | Files | Status |
|---|---|---|
| OTP login, server-confirmed role gate, in-memory tokens, single-flight refresh | `features/auth/*` | ✅ |
| Layout, role-filtered navigation, route guards | `layout/*`, `app/routes.tsx`, `features/auth/guards.tsx` | ✅ |
| Dashboard | `features/dashboard/DashboardPage.tsx`, `metrics.tsx` | 🟡 7 cards shown as *Not available* (no metrics API). |
| Categories and Products pages | `features/catalog/*` | 🟡 Read-only, admin only, customer-visible items only. |
| Shared components | `components/PageHeader`, `StatCard`, `StateViews` (loading/empty/error), `InfoNotice`, `FormTextField` | ✅ Basis for new pages. |
| Planned pages | `features/planned/*`: customers, shops, orders, roles, my-shop products, my-shop orders (plus pandits and bookings, kept as placeholders for later admin phases) | ❌ Placeholders. |

### Tests that exist

- **Backend:** 299 tests (20 architecture, 85 integration, 154 unit, 40 admin).
  - Admin coverage: authentication, audience/key separation, the shop list, own-shop ownership
    (`AdminApiTests.cs`, `AdminAuthorizationMySqlTests.cs`, `ShopAccessServiceTests.cs`), and
    deactivation.
  - Order coverage: checkout idempotency and concurrency, snapshots, the state machine (unit),
    history.
- **Frontend:** 40 Vitest tests covering auth, guards, roles, the sidebar, categories, the dashboard
  and the API client.

---

## 3. Module-by-module gap analysis

Each module lists its frontend, API, application, persistence, validation and authorization, and
tests.

### 3.1 Dashboard and analytics

| Capability | Status | Detail |
|---|---|---|
| KPI cards (customers, shops, orders, revenue, pending approvals) | ❌ | No metrics endpoint. Revenue needs payments (§3.9); pending approvals needs onboarding status (§3.3). |
| Shop-owner dashboard (own orders and sales) | ❌ | Needs shop-scoped order queries (§3.8). |
| Time-series analytics | ❓ | Which metrics and time ranges? Live MySQL aggregates or a reporting read model? |

API to add: `GET /api/v1/admin/dashboard/summary` and `GET /api/v1/partner/shops/{shopId}/dashboard`.
**Complexity:** M (counts only) → L (with revenue and trends).

### 3.2 Customer management

| Capability | Status | Detail |
|---|---|---|
| List/search customers (paged) | ❌ | No endpoint. `users` holds a normalized phone (unique index). Search by phone or name needs a decision on PII masking. |
| Customer detail: profile, addresses, sessions, orders | ❌ | Data exists (`customer_profiles`, `customer_addresses`, `sessions`, `orders` indexed by `CustomerId`). |
| Deactivate / reactivate customer | 🟡 | Enforcement is done: the next request gets 401 and refresh is refused. There is **no admin endpoint** and **no admin audit record**. |
| Revoke a customer's sessions | 🟡 | `Session.Revoke(security)` exists in the domain; no admin endpoint. |
| Frontend | ❌ | `/customers` is a placeholder. |

**Decisions:**
- PII visibility for admin roles: show full phone numbers, or masked phones with a "reveal" that is
  audited.
- Whether shop owners may see the names and phones of their own customers. Delivery needs the
  contact details, and order addresses already snapshot them.

**Complexity:** M.

### 3.3 Shop management and onboarding

> **Update 2026-12-15:** delivered since: shop detail, create, edit, activation and deactivation,
> owner changes, the Dharma-operated type and the `/shops` page ([27](27-shop-management.md)); granting
> POOJA_SHOP ([25](25-admin-audit-and-role-management.md)); the owner's shop list and product page
> ([26](26-catalog-administration.md)). Still open: the onboarding workflow, and a page where owners
> see or edit their shop's profile.

| Capability | Status | Detail |
|---|---|---|
| List shops | ✅ | `GET /api/v1/admin/shops`. |
| Shop detail (admin), create shop, edit shop, activate/deactivate | ❌ | No write paths. `IShopStore` is read-only. |
| Onboarding workflow (apply → review → approve/reject → active) | ❌ ❓ | `pooja_shops` has only `IsActive`: no status, contact, address, GST/KYC, bank or approval columns. Needs schema (§5) and a business definition of the required documents. |
| Assign or replace shop owner | ❌ ❓ | One owner per shop (`OwnerUserId`); one user may own many shops. Staff and multi-user shops need a memberships model (open decision (c) in `AI_PROJECT_STATUS.md` §9). |
| Grant POOJA_SHOP role on approval | ⛔ | Blocked on the role-management API, which awaits approval (deployment blocker B5). Today only SQL or bootstrap can grant roles. |
| Dharma-operated shop (rule 3) | ❓ | No flag. Options: (a) a normal shop owned by an admin service account; (b) a column `is_platform_operated`. (b) makes rule 5 auditable and lets reports separate first-party from marketplace sales. |
| Shop-owner "my shops" list | ❌ | Owners must know their shop id today; there is no `GET /api/v1/partner/shops`. |
| Frontend | ❌ | `/shops` is a placeholder. There is no shop-owner shop page. |

**Complexity:** L (with onboarding), M (CRUD and activation only).

### 3.4 Product category management

| Capability | Status | Detail |
|---|---|---|
| List categories (active only) | 🟡 | Admin sees active categories only. |
| Create, edit, reorder (`SortOrder`), activate/deactivate | ❌ | No write API. The unique `Name` index and `IsActive`/`SortOrder` columns already exist. |
| Delete | ❓ | FK `products → categories` is `Restrict`. Recommend deactivate-only. |
| Who manages categories | ❓ | Recommend central admins only; shop owners pick from the list. |
| Frontend | 🟡 | `CategoriesPage.tsx` is read-only. |

**Complexity:** S.

### 3.5 Product management

| Capability | Status | Detail |
|---|---|---|
| Admin product list including inactive or unavailable, filterable by shop | ❌ | The current endpoint reuses the customer filter, with no shop filter and no `Sku`/`IsActive` in the DTO. |
| Create product (admin for any shop; owner for own shop: rules 1, 4, 5) | ❌ | No write path. The schema already enforces non-null shop, unique `(PoojaShopId, Sku)` and FK category. |
| Edit price, description, availability, active | ❌ | No optimistic concurrency (no row version) → lost updates are possible when admin and owner edit together. |
| Shop-owner product APIs (`/api/v1/partner/shops/{shopId}/products…`) | ❌ | The ownership pattern exists (`ShopAccessService.GetOwnedShopAsync`); product services must apply it per call. |
| Price-change effect on carts | ✅ | Checkout revalidates price (`cart_price_changed`). |
| Product approval/moderation when owners create | ❓ | Do owner-created products go live immediately or after admin review? This affects schema (a status column). |
| Frontend | 🟡 | `ProductsPage.tsx` is a read-only admin view. `/my-shop/products` is a placeholder. |

**Complexity:** L (both roles, forms, validation, concurrency, tests).

### 3.6 Product images

| Capability | Status | Detail |
|---|---|---|
| Single image URL per product | 🟡 | `products.ImageUrl` (≤ 500). It is only populated by the development seeder. |
| Upload, storage, CDN | ⛔ | No S3/CloudFront integration, no upload endpoint, no file validation. AWS is in the target stack but not wired. |
| Multiple images, ordering, primary image | ❌ ❓ | Needs a `product_images` table if more than one image is required. |
| Frontend | ❌ | No upload UI. |

**Recommended design:**
- pre-signed S3 PUT URLs issued by the Admin API after the ownership check;
- server-side verification of content type and size;
- public reads through CloudFront.

**Complexity:** M (single image) → L (gallery).

### 3.7 Inventory and stock management

| Capability | Status | Detail |
|---|---|---|
| Stock quantity | ❌ | Only the boolean `IsAvailable` exists. There are no quantity columns or inventory tables. |
| Reservation at checkout (rule 7) | ❌ | Checkout checks `IsAvailable` and price only. Concurrent orders for the last unit both succeed. **Rule 7 is not met today.** |
| Stock adjustments, ledger, low-stock alerts | ❌ | — |
| Release on cancel, payment failure or expiry | ❌ | Depends on payments (§3.9) and an expiry worker. |

**Decisions:**
- **Tracked vs untracked items.** Some samagri, such as flowers, may be "always available".
- **Reserve at order creation or at payment.** If at order creation, the reservation must expire
  for unpaid orders.
- **Who adjusts stock:** owner, admin, or both. Rules 4 and 5 suggest both.

**Recommended design** (superseded by [28](28-inventory-management.md); inventory operations lock the row,
decision T4):
- `inventory_items` (product FK, on-hand, reserved);
- `inventory_reservations` (order FK, status, expiry);
- an append-only ledger (built as `inventory_movements`);
- the reservation locks the inventory row (`SELECT … FOR UPDATE`) and then checks the quantity, inside the
  existing checkout transaction, which still runs under the cart lock.

**Complexity:** L.

### 3.8 Order management

| Capability | Status | Detail |
|---|---|---|
| Admin order list/search/filter (status, shop, date, customer) | ❌ | Existing indexes: `(CustomerId, …)`, `(ShopId, Status, CreatedAtUtc)`. A cross-shop list by date needs a `(Status, CreatedAtUtc)` or `(CreatedAtUtc)` index. |
| Shop-owner order queue | ❌ | The index exists; no API. |
| Order detail with items, address snapshot, status history | ❌ | Data exists; `OrderHistory.cs` is customer-scoped. |
| Status transitions (confirm, process, ready, out for delivery, delivered, cancel with reason) | 🟡 | The domain state machine and unit tests exist (`OrderStateMachineTests.cs`). **There is no persistence path**: nothing loads, transitions and saves an order. No row version, so concurrent transitions are not guarded. |
| Who may transition what | ❓ | E.g. the shop confirms, processes and marks ready; delivery (or the shop, under self-delivery) handles out-for-delivery and delivered; an admin can do everything. Customer cancellation rules are also open. |
| Payment gating (confirm only after verified payment) | ⛔ | Blocked on §3.9. Orders stay `Pending` forever today. |
| Frontend | ❌ | `/orders` and `/my-shop/orders` are placeholders. |

**Update 2026-12-21:** the table shows the state of 2026-12-14. Since then the order lists, details, the staff transitions up to Delivered and both portal pages have been
implemented (not deployed); see [28](28-inventory-management.md) §20 and §20.8. Payment is still missing, and orders are confirmed and delivered without it.

**Complexity:** L.

### 3.9 Payments and refunds

| Capability | Status | Detail |
|---|---|---|
| Payment module | ❌ | `backend/src/Payment/*` contains only empty `.csproj` files. There are no payment tables. |
| Payment intent creation at checkout | ❌ ⛔ | Needs a provider account and keys (Secrets Manager). |
| Webhook endpoint with signature verification and idempotent processing (rule 8) | ❌ | Design exists in `04-database-design.md` (`payment_webhook_receipts`, unique provider event id). It would live on the customer API or a dedicated webhook route, not the Admin API. |
| Admin payment list, detail and reconciliation | ❌ | — |
| Refunds (full/partial; who may issue; stock release) | ❌ ❓ | Policy needed: amount limits, who can approve, shop-initiated or admin-only. |

**Decisions:**
- Provider: `AGENTS.md` names Stripe. Confirm Stripe is acceptable for INR and Indian customers, or
  choose another provider.
- Cash on delivery: yes or no.
- Payment before order confirmation (recommended).

**Complexity:** XL. This is the critical path for order confirmation, revenue and refunds.

### 3.10 Delivery management

| Capability | Status | Detail |
|---|---|---|
| Delivery module | ❌ | `backend/src/Delivery/*` contains only empty projects. There are no tables and no DELIVERY_PARTNER portal role. |
| Delivery model | ❓ | Shop self-delivery, a Dharma rider network, or a third-party courier/hyperlocal API. Each gives a very different scope. |
| Delivery fee | 🟡 | `orders.DeliveryFee` exists and is always 0. Fee rules are undefined. |
| Assignment, tracking, proof of delivery | ❌ | Depends on the model. Maps are in the target stack; not wired. |

**Recommendation:** start with **shop self-delivery**. The shop marks the order out for delivery and
delivered; the admin can override. This reuses the existing order states, needs no new tables, and
defers rider management. **Update 2026-12-21:** implemented for dispatching and delivering ([28](28-inventory-management.md) §20.8). Failed deliveries, returns and
proof of delivery are not.

**Complexity:** S (self-delivery via order transitions) → XL (own rider network).

### 3.11 Coupons and offers

| Capability | Status | Detail |
|---|---|---|
| Coupon definitions, eligibility, limits, redemption | ❌ | No tables. `orders.DiscountAmount` and `order_items.DiscountAmount` exist and are always 0. |
| Checkout application | ❌ | The checkout service has no discount step. |
| Admin and shop coupon management UI | ❌ | — |

**Decisions:**
- Who funds the discount (Dharma or the shop) and who may create coupons.
- Scope: platform-wide, per shop, per category or per product.
- Stacking, per-customer limits, first-order offers.

**Complexity:** L.

### 3.12 Notifications

| Capability | Status | Detail |
|---|---|---|
| Notification module | ❌ | Empty projects. |
| Event source | 🟡 | The outbox table and publisher exist, but **no dispatcher** runs, and order code does not publish events yet. |
| Channels | ⛔ ❓ | SMS has no production provider (deployment blocker B1). FCM (push) needs device-token storage and the mobile app. Email is not specified. |
| Admin broadcast / templates | ❓ | Is this required? |

**Complexity:** M (outbox dispatcher plus transactional order notifications on one channel) → L.

### 3.13 Sales and operational reports

| Capability | Status | Detail |
|---|---|---|
| Sales by day, shop, category and product; order status funnel; cancellations | ❌ | Can be derived from `orders`/`order_items` once orders progress beyond `Pending` and payments exist. |
| CSV export | ❌ | — |
| Shop-owner own-sales report | ❌ | Must be shop-scoped server-side. |

**Decision:** report list, reporting period, and whether to query live or use a reporting replica.

**Complexity:** M → L.

### 3.14 Admin users and permissions

| Capability | Status | Detail |
|---|---|---|
| Roles ADMIN and POOJA_SHOP, enforced per request from the database | ✅ | — |
| First admin | ✅ | Bootstrap command. |
| List, grant and revoke roles | ✅ | Phase 0 role API (doc 25). Disabling accounts is not part of it. |
| Fine-grained permissions (e.g. support agent, finance, catalog manager) | ❓ | Today, admin is all-or-nothing. Rule 5 ("explicitly authorized cross-shop access") is met by ADMIN, but any finer split needs a permission model. |
| Frontend | ✅ | `/access-control` role-management page. |

**Complexity:** M (role grants on the existing tables) → L (permission sets).

### 3.15 Audit history

| Capability | Status | Detail |
|---|---|---|
| Authentication events | ✅ | `auth_audit_events`. |
| Order status history | ✅ | `order_status_history` (written at creation only today). |
| Administrative action audit (who changed what, before and after, correlation id) | ✅ | `admin_audit_events` + `IAdminAuditTrail` (Phase 0, doc 25). Later admin writes must use it. |
| Audit viewer UI | ❌ | — |

**Complexity:** M.

---

## 4. Consolidated missing functionality

### 4.1 Frontend (`admin/src`)

All new pages follow the existing pattern: feature folder → `api.ts` (repository) → `hooks.ts`
(TanStack Query) → page, with React Hook Form and Zod for forms.

1. **Shops:**
   - admin list, detail and edit, activation, onboarding review;
   - owner "my shops" and shop profile.
2. **Categories:** create, edit, reorder, activate.
3. **Products:**
   - admin list with shop, status and SKU filters, including inactive items;
   - create and edit form (both roles);
   - image upload;
   - owner `/my-shop/products`.
4. **Inventory:** stock view and adjustments per product, low-stock list.
5. **Orders:**
   - admin list, filters and detail;
   - owner queue;
   - status actions with confirmation dialogs;
   - cancel with a reason.
6. **Customers:** list, search, detail, deactivate and reactivate, revoke sessions.
7. **Payments and refunds:** list, detail, refund dialog.
8. **Coupons:** list, create, edit.
9. **Notifications:** templates and logs, if approved.
10. **Reports and dashboard:** real KPIs, charts, CSV export.
11. **Access control:** admin users, role grants.
12. **Audit log viewer.**
13. **Reusable components:**
    - data table with server paging, sorting and filters (MUI X DataGrid or a custom table: a
      decision to make);
    - confirmation dialog;
    - status chip;
    - money and date formatters (`features/catalog/format.ts` exists);
    - file upload.
14. **Keep unchanged:** the Pandit and Booking navigation items, placeholder pages and dashboard
    cards (later admin phases).

### 4.2 Backend (`backend/src`)

1. **Admin catalog query service** (not the customer one), including inactive items, shop filter,
   SKU and status. Shop-scoped variants for owners.
2. **Catalog commands** in `PoojaSamagri/Application`:
   - category CRUD;
   - product create and update with an actor-aware ownership check;
   - activation;
   - optimistic concurrency.
3. **Shop commands:** create, update, activate; the onboarding state machine (after the schema
   decision); `GET /partner/shops` for owners.
4. **Image upload:** pre-signed URL service and validation.
5. **Inventory:** stock store and service; reservation inside checkout; release on cancel, refund or
   expiry; expiry worker.
6. **Order administration:**
   - load-transition-save path with a row version;
   - role- and shop-aware transition policy;
   - admin and shop queries;
   - writes to `order_status_history`.
7. **Payment module:** intents, webhook endpoint (signature, unique event id, idempotent state
   transition), refunds, reconciliation job.
8. **Coupons:** definitions, validation, redemption at checkout.
9. **Notifications:** outbox dispatcher (hosted service) with an inbox for idempotent consumers;
   channel adapters.
10. **Reports and dashboard queries.**
11. **Role-management and admin-user API** (after approval).
12. **Admin audit writer** (after approval), called by every admin and owner write.

---

## 5. Database and schema gaps

These are proposals only. Each needs approval before a migration is written. Existing tables are
reused wherever possible.

| # | Change | Business justification | Needed for |
|---|---|---|---|
| S1 | `pooja_shops`: `Status` (Pending/Approved/Rejected/Suspended), contact phone and email, address, GST/registration no., `IsPlatformOperated`, `ApprovedBy`/`ApprovedAtUtc`, row version | Onboarding (§3.3); rule 3 (Dharma-operated shop); auditability | Shops, dashboard "pending approvals" |
| S2 | `shop_members` (shop, user, role) **or** keep `OwnerUserId` | Multiple staff per shop. Only if decision D2 chooses memberships. | Shops, auth |
| S3 | `products`: row version; optional `Status` (Draft/PendingReview/Live) and `CreatedByUserId` | Lost-update protection; owner-created product moderation (D10); audit | Products |
| S4 | `product_images` (product, storage key, sort order, is_primary) | Multiple images. Skip if one image (`ImageUrl`) is enough. | Images |
| S5 | `inventory_items`, `inventory_reservations`, `inventory_adjustments` | Rule 7 (no overselling); stock history | Inventory, checkout |
| S6 | `orders`: row version; payment status or a link; coupon reference; index `(Status, CreatedAtUtc)` | Safe concurrent transitions; admin cross-shop list | Orders |
| S7 | `payments`, `payment_attempts`, `payment_webhook_receipts` (unique provider event id), `refunds` | Rule 8; server-side payment verification (`AGENTS.md` §5, §7) | Payments |
| S8 | `coupons`, `coupon_redemptions` (unique per order; per-customer limits) | Offers | Coupons |
| S9 | `notification_deliveries`, `device_tokens` (if push) | Delivery tracking and retries | Notifications |
| S10 | `admin_audit_events` (actor, action, resource type/id, before/after summary, correlation id) | `AGENTS.md` §6 audit requirement (pending B5 approval) | Every admin write |
| S11 | Delivery tables (`delivery_assignments`, …) | Only if D6 chooses a rider network | Delivery |

Not needed:
- **Category changes:** the existing columns suffice.
- **Customer-management schema changes:** existing `users.IsActive`, `sessions` and addresses
  suffice.

---

## 6. Security and authorization gaps

1. **No admin audit trail yet (S10).** Admin writes must not ship without it.
2. **Product and inventory ownership (rules 4–6)** has no enforcement code yet, because no writes
   exist. Required pattern for every owner endpoint:
   - resolve the shop from the database;
   - compare its owner with the authenticated user id;
   - answer 404 for a foreign shop (as `ShopAccessService` already does);
   - never trust a `shopId` from the body.

   Admin cross-shop access must use separate `AdminOnly` endpoints or an explicit actor-scope object,
   so owner code paths cannot widen. Add tests for every endpoint: owner A against shop B, admin, and
   deactivated owner.
3. **Fallback policy is `PortalUser`.** A new endpoint without an explicit policy is reachable by
   shop owners. Add an architecture or endpoint-enumeration test (like the customer one added in
   P0) requiring every admin controller action to declare `AdminOnly`, `PoojaShopOnly` or an
   approved exception.
4. **Coarse roles.** Everything is ADMIN or POOJA_SHOP; there is no least-privilege split for support
   or finance staff (D9).
5. **Customer PII:** phone numbers are stored normalized. The admin UI needs a masking and
   reveal-audit policy, and data-export controls.
6. **Image upload:**
   - content-type and magic-byte validation, size limits;
   - pre-signed URLs scoped to a key prefix per shop;
   - no public write access;
   - optional malware scanning.
7. **Payments:**
   - webhook signature verification;
   - unique event ids;
   - never confirm on a client signal;
   - refund authorization limits and audit.
8. **Concurrency:** no row versions on products or orders, so admin/owner races cause lost updates
   (S3, S6).
9. **Rate limiting** for admin write endpoints and exports.
10. **Proxy handling:** no forwarded-header handling (B2) affects per-IP limits behind
    CloudFront/ALB.
11. **Fail-closed dependency:** every admin request depends on MySQL for revalidation, which is
    acceptable and already the design.

---

## 7. Integration dependencies

| Dependency | Needed by | State |
|---|---|---|
| Payment provider (Stripe per `AGENTS.md`; confirm for INR) + webhooks | Payments, refunds, order confirmation, revenue | ❌ Not integrated; needs an account, keys in Secrets Manager, a public webhook URL. |
| AWS S3 + CloudFront | Product images | ❌ Not wired. |
| SMS provider (production) | Notifications; also OTP (B1) | ❌ |
| Firebase Cloud Messaging | Push notifications | ❌ Needs device tokens from the mobile app. |
| Redis | Checkout and cart locks (exists); inventory locks | ✅ |
| Outbox dispatcher | Notifications, reports, integrations | ❌ |
| Google Maps / courier API | Delivery (only if not self-delivery) | ❌ |
| Role-management approval (B5), admin-audit approval | Onboarding, access control, all writes | ⛔ Pending your approval. |
| Migration job (B3) | Any schema change in deployed environments | ❌ |

---

## 8. Testing gaps

**Backend, for each new admin capability:**
- unit tests: domain rules, transition policy, coupon maths, inventory arithmetic;
- MySQL integration tests on the isolated stack:
  - ownership matrix (admin, owner of the shop, owner of another shop, customer token, deactivated
    user);
  - validation 400/422, concurrency 409, audit row written.

**Specific gaps:**
- no overselling test (two checkouts for the last unit);
- no webhook replay or idempotency test;
- no refund test;
- no order transition persistence test;
- no endpoint-policy enumeration test for the Admin API.

**Frontend:**
- page tests per feature (loading, empty, error, success, validation, forbidden);
- form schema tests;
- MSW-style API mocks.

**End-to-end:** none exist. Add Playwright (or similar) for login → create product → customer
checkout → shop confirms → delivered, and for refund.

**Performance:** none. Admin list endpoints need paging tests and query-plan checks on realistic
volumes.

---

## 9. Decisions required before the affected phases

| ID | Decision | Blocks |
|---|---|---|
| D1 | Dharma-operated shop: `IsPlatformOperated` flag (recommended) or an admin-owned normal shop | S1, reports |
| D2 | Shop ownership: keep single `OwnerUserId` (recommended for v1) or add memberships | Shops, auth |
| D3 | Inventory: tracked vs untracked products; reserve at order or at payment; reservation expiry | S5, checkout |
| D4 | Payment provider, COD yes/no, pay-before-confirm | S7, orders |
| D5 | Refund policy: who may refund, limits, partial refunds | Refunds |
| D6 | Delivery model: shop self-delivery (recommended for v1), Dharma riders, or third party | Delivery |
| D7 | Coupons: funding, scope, stacking, limits | S8 |
| D8 | Notification channels and the event list | Notifications |
| D9 | Permission granularity beyond ADMIN/POOJA_SHOP | Access control |
| D10 | Moderation of owner-created products | S3 |
| D11 | Category management: admin-only (recommended) | Categories |
| D12 | GST/tax handling (`TaxAmount` columns exist, always 0) | Orders, reports |
| D13 | Onboarding data: KYC/GST/bank details, document storage and retention | S1 |
| D14 | Customer PII visibility in the admin UI | Customers |
| D15 | Approve the admin audit table and the role-management API (B5) | All writes, onboarding |

---

## 10. Recommended phased roadmap

Phases 0–5 below are the E-commerce Admin delivery and are ordered by dependency. Each phase ends
with tests passing and docs updated. After Phase 5, the admin programme continues with **Pandit
Management** and then **Booking Management** (§1.1), each starting with its own gap analysis.
Restaurant Management needs separate approval.

### Phase 0: foundations (prerequisite for all writes)

Status 2026-12-14: implemented (uncommitted) except the row versions. See
[25](25-admin-audit-and-role-management.md).

| Item | Complexity | Depends on | Status |
|---|---|---|---|
| Admin audit table and writer (S10) | M | D15 | ✅ `admin_audit_events` |
| Role-management API and access-control page | M | D15 | ✅ |
| Admin endpoint-policy enumeration test | S | — | ✅ |
| Reusable portal components (data table, confirm dialog, status chip, upload) | M | — | ✅ table, filter bar, confirm dialog, form error, permission controls. Upload deferred to Phase 1 (images). |
| Row versions on `products` and `orders` (part of S3 and S6) | S | migration approval | ✅ products and categories (Phase 1): existing `UpdatedAtUtc` as EF concurrency token, `If-Match`, no new column. Orders: Phase 2. |

### Phase 1: catalog administration

Status 2026-12-14: see [26](26-catalog-administration.md).

| Item | Complexity | Depends on | Status |
|---|---|---|---|
| Admin catalog query service (inactive items, shop filter) | S | — | ✅ |
| Category CRUD (API and UI) | S | D11, Phase 0 audit | ✅ (no hierarchy: not in schema) |
| Shop CRUD, activation, `IsPlatformOperated`, owner "my shops" | M | D1, D2, S1 | ✅ owner "my shops" list (`GET partner/shops`, Phase 1); the rest in Phase 1.5, with `OperatedBy` as the flag ([27](27-shop-management.md)) |
| Product create and edit for admin and owner, with an ownership test matrix | L | D10, S3, Phase 0 | ✅ incl. approval workflow (`products.ApprovalStatus`) |
| Product image (single, S3 pre-signed) | M | S3/CloudFront | ◐ upload through the API with byte validation and a storage port; local adapter for dev/test; S3 adapter pending |
| Shop onboarding workflow | L | D13, S1, role API | ⏸ |

### Phase 2: inventory and order operations

| Item | Complexity | Depends on |
|---|---|---|
| Inventory tables, stock UI, adjustments ledger | M | D3, S5 |
| Atomic reservation in checkout, plus the overselling test | M | S5 |
| Order admin and shop queues, detail | M | S6 index |
| Order transitions (persisted, role-aware, audited) | M | S6, Phase 0 audit |
| Shop self-delivery via transitions | S | D6 |
| Customer management (list, detail, deactivate, revoke sessions) | M | D14, audit |

### Phase 3: payments and refunds (critical path for go-live)

| Item | Complexity | Depends on |
|---|---|---|
| Payment module, intents at checkout | L | D4, provider account |
| Webhook endpoint, idempotent processing, reconciliation | L | S7 |
| Confirm order on verified payment; release stock on failure or expiry | M | Phase 2 inventory |
| Refunds (API and UI) with stock release and audit | M | D5 |

### Phase 4: engagement

| Item | Complexity | Depends on |
|---|---|---|
| Outbox dispatcher | M | — |
| Transactional order notifications (one channel) | M | D8, provider |
| Coupons (definitions, checkout application, UI) | L | D7, S8 |

### Phase 5: insight

| Item | Complexity | Depends on |
|---|---|---|
| Dashboard KPIs (admin and shop) | M | Phases 2–3 data |
| Sales and operational reports, CSV export | L | Phases 2–3 |
| Audit log viewer | S | Phase 0 |
| End-to-end test suite | M | Phases 1–3 |

---

## 11. Implementation order and dependency chain

```
D15 approvals ─► Phase 0 (audit, roles, policy test, components, row versions)
                    │
                    ├─► Categories ─► Products (admin+owner) ─► Images
                    ├─► Shops CRUD ─► Onboarding (needs role API)
                    │
                    └─► Inventory ─► Reservation in checkout ─┐
                        Order queues ─► Order transitions ────┤
                                                              ▼
                                Payments + webhooks ─► Order confirmation on payment ─► Refunds
                                                              │
                                     Outbox dispatcher ─► Notifications
                                     Coupons (checkout) ◄─────┘
                                                              ▼
                                           Dashboard KPIs ─► Reports ─► E2E suite
```

**Shortest path to a sellable v1:**
1. Phase 0.
2. Categories and products for both roles.
3. Inventory with reservation.
4. Order transitions with shop self-delivery.
5. Payments and webhooks.
6. Refunds.

Coupons, notifications beyond order status, advanced reports and onboarding automation can follow.

**After E-commerce Admin:**
1. Pandit Management (gap analysis, then implementation).
2. Booking Management.

Phase 0 work is shared and does not need redoing for later areas:
- admin audit;
- role management;
- the endpoint-policy test;
- reusable portal components.
