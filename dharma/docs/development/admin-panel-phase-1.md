# Admin Panel – Phase 1: Assessment, API Mapping and Plan

Date: 2026-12-13 · Branch: `feature/admin-panel-project` · Frontend: `admin/`

> **Update 2026-12-15:** this document records the state and the plan of 2026-12-13. Since then
> Shops, Product categories, Products, My shop products and Roles & permissions have become working
> pages with their own endpoints. Still planned: Customers, Pandits, Orders, Bookings, My shop orders
> and the dashboard's figures. What exists now is described in `docs/architecture/`:
> `22-admin-api-host.md` (all admin routes), `25-admin-audit-and-role-management.md`,
> `26-catalog-administration.md` and `27-shop-management.md`.

## 1. Repository assessment

| Question | Finding (verified in code) |
|---|---|
| Does an admin project exist? | No. `admin/` is new in this phase. |
| Admin or partner API endpoints? | **None.** Every controller is customer-facing (`[Authorize(Roles = "CUSTOMER")]`) or anonymous. |
| Roles in tokens | `JwtTokenService.CreateAccessToken` always adds `role=CUSTOMER`. `AuthService.GetCurrentUserAsync` always returns `scope: "CUSTOMER"`. `user_roles` is written at registration but never read. |
| Role codes | Requirements §13: `CUSTOMER, PANDIT, POOJA_SHOP, RESTAURANT, DELIVERY_PARTNER, ADMIN`. Only `CUSTOMER` exists in code (`Role.Customer`). |
| Sign-in | Phone OTP only: `POST /auth/request-otp`, `POST /auth/verify-otp`. **`verify-otp` registers any unknown phone as a new customer.** |
| Token audience | Single audience `dharma-customer`. |
| `/auth/me`, `/auth/logout` | Restricted to role `CUSTOMER`, so a token without that role cannot call them. |
| Shop ownership data | `pooja_shops.OwnerUserId` (FK → `users`) exists. No API reads it. Docs (`03-module-boundaries.md`, `17-approved-v1-decisions.md`) specify partner organizations/memberships instead, which do not exist. |
| Approval/verification state | None. Pandits and shops have only `IsActive`. |
| Payments / revenue | No payment tables. Orders stay `Pending`. |
| Bookings | Booking module is empty; there is no `bookings` table. |
| Build/test/lint conventions | Backend: `TreatWarningsAsErrors`, xUnit. Mobile: `tsc --noEmit`, ESLint, Jest. Admin follows the same split: typecheck, lint, test scripts. |

Live check (API run in the `Test` environment with in-memory identity, through the Vite proxy):
`request-otp` → `verify-otp` → `/auth/me` returned exactly the shapes in
`admin/src/features/auth/types.ts`, with `scope: "CUSTOMER"`.

### Database entities available for administration

| Entity (table) | API today | Admin use |
|---|---|---|
| `users`, `customer_profiles`, `customer_addresses` | Customer-scoped only | Customers module needs an admin API |
| `roles`, `user_roles` | None | Roles & permissions needs an admin API **and** token/`/me` changes |
| `pooja_shops` | None | Shops module needs an admin API |
| `product_categories` | `GET /product-categories` (anonymous, active only) | **Reused, read-only** |
| `products` | `GET /products` (anonymous, active + available + active shop, paginated) | **Reused, read-only** |
| `orders` + items/addresses/history | Customer-scoped only | Orders module needs an admin API |
| `pandits`, `pandit_services`, `booking_slots` | Customer discovery (`CUSTOMER` role, active only) | Not reusable for admin; needs an admin API |
| `auth_audit_events` | None | Could back an audit view later |

## 2. What was built (frontend only, no backend changes)

- React + TypeScript (strict) + Vite project with a feature-based structure (see `admin/README.md`).
- MUI theme from the Dharma tokens, and a responsive layout: permanent sidebar on desktop, drawer on tablet/phone.
- Header with a user menu and sign out.
- Phone OTP login against the existing endpoints (React Hook Form + Zod).
- Server-confirmed role gate:
  - only `ADMIN`/`POOJA_SHOP` from `/auth/me` may enter
  - any other account is signed out and its session revoked
- Protected and role-guarded routes.
- Centralized Axios client:
  - attaches the bearer token
  - on a 401, makes one shared token refresh, then retries the request
  - forces sign-out if the refresh fails
- Safe error messages, TanStack Query defaults (no retry on 4xx), and tokens held in memory only.
- **Dashboard:** all 7 requested metrics are shown as *Not available*, each with the reason.
  - No API provides them, and no figures are estimated or invented.
  - Customer endpoints are deliberately **not** used to approximate platform totals.
- **Product categories and Products:** read-only pages over the existing public catalog APIs.
  - Products has search, category filter and server pagination.
  - Both pages state clearly that they show customer-visible items only.
- **Customers, Shops, Pandits, Orders, Bookings, Roles & permissions, My shop products/orders:**
  listed in navigation as *Planned*. Each page lists the backend capability it needs.

**Consequence:** with the current backend, **nobody can sign in to the portal**, because the API
issues only `CUSTOMER`. This fail-closed behaviour is intended until the backend changes in §4 are
approved and implemented.

## 3. API mapping

### Reused

| Endpoint | Used by |
|---|---|
| `POST /api/v1/auth/request-otp` | Login step 1 |
| `POST /api/v1/auth/verify-otp` | Login step 2 |
| `POST /api/v1/auth/refresh` | Silent token renewal |
| `GET /api/v1/auth/me` | Role confirmation after sign-in |
| `POST /api/v1/auth/logout` | Sign out; revoking non-portal sessions |
| `GET /api/v1/product-categories` | Product categories page, product filter |
| `GET /api/v1/products` | Products page |

### Missing (proposed; all require server-side authorization, pagination, validation and audit logging)

> **Update 2026-12-15:** implemented since: Shops, Product categories, Products, Roles & permissions
> and, for shop owners, their shops and products. Some routes differ from the proposal. Status
> changes, for example, are `POST …/activate` and `POST …/deactivate`, not `PATCH …/status`.

| Module | Proposed endpoints | Policy |
|---|---|---|
| Dashboard | `GET /admin/dashboard/summary` (customers, shops, pandits, orders, bookings, revenue, pending approvals) | ADMIN; a shop-scoped variant for POOJA_SHOP |
| Customers | `GET /admin/customers?search&page&pageSize`, `GET /admin/customers/{id}`, `PATCH /admin/customers/{id}/status` | ADMIN |
| Shops | `GET /admin/shops`, `POST /admin/shops`, `PUT /admin/shops/{id}`, `PATCH /admin/shops/{id}/status` | ADMIN |
| Pandits | `GET /admin/pandits` (incl. inactive), `POST`, `PUT /{id}`, `PATCH /{id}/status`, service and slot management | ADMIN |
| Product categories | `GET /admin/product-categories` (incl. inactive), `POST`, `PUT /{id}`, `PATCH /{id}/status` | ADMIN |
| Products | `GET /admin/products?shopId&categoryId&status`, `POST`, `PUT /{id}`, `PATCH /{id}/status` | ADMIN (all shops) |
| Orders | `GET /admin/orders?status&shopId&from&to`, `GET /admin/orders/{id}`, `POST /admin/orders/{id}/status-transitions` | ADMIN |
| Bookings | Blocked on the Booking module itself | ADMIN |
| Roles & permissions | `GET /admin/users?role`, `PUT /admin/users/{id}/roles/{code}`, `DELETE /admin/users/{id}/roles/{code}` | ADMIN |
| Shop owner | `GET /partner/shops/mine`, `GET/POST/PUT /partner/shops/{shopId}/products`, `GET /partner/shops/{shopId}/orders`, status transitions | POOJA_SHOP + server ownership check on every request |

## 4. Backend changes required — need approval before implementation

> **Update 2026-12-14:** items 1, 2 (option a), 3, 4 (`OwnerUserId`), 5 (policies; audit logging pending)
> and 10 are implemented — see `AI_PROJECT_STATUS.md` §11. Item 6 (admin audit table) is proposed and
> awaiting approval. Items 7–9 and 11 are open.
>
> **Update 2026-12-14 (later):** option (b) above is now implemented as a separate host, not just a
> separate audience. The admin portal uses `Dharma.Admin.Api` (port 5100, audience `dharma-admin-api`),
> which shares the modules, infrastructure and database with the customer `Dharma.Api`. Admin login is
> `/api/v1/auth/request-otp|verify-otp` on that host. See `docs/architecture/22-admin-api-host.md` and
> `AI_PROJECT_STATUS.md` §12.

These are authorization-design and possibly schema decisions, so per AGENTS.md §13 they have **not**
been implemented.

1. **Issue real roles.**
   - Read `user_roles` when creating access tokens and in `/auth/me`; return a `roles` array.
   - Allow `/auth/me` and `/auth/logout` for any authenticated user, not only `CUSTOMER`.
2. **Admin sign-in must not self-register.** Today, entering any phone on the admin login creates a
   customer account. Options:
   - (a) an admin login mode that refuses unknown or non-portal phones before sending an OTP
   - (b) a separate token audience (`dharma-admin`) and admin policies
3. **Bootstrapping the first ADMIN** without hard-coded credentials, e.g. a one-time operational
   command or a migration-free seed from Secrets Manager configuration.
4. **Shop ownership model** — pick one:
   - use the existing `pooja_shops.OwnerUserId` (no schema change; one owner per shop)
   - implement the documented partner organizations/memberships (new tables)
5. **Admin authorization policies:**
   - `AdminOnly`
   - `ShopOwner` with a database ownership check
   - audit logging of every admin mutation (`06-security.md`)
6. **Admin audit log storage.** `auth_audit_events` covers auth only; a general admin audit table is a
   **new entity**.
7. **Approval workflow** ("pending approvals") needs status columns or tables that do not exist
   (**schema change**).
8. **Revenue** requires the Payment module (**new tables**).
9. The admin query and command endpoints in §3.
10. CORS: set `Cors:AllowedOrigins` for the deployed admin origin, or serve the admin from the API's
    origin through CloudFront path routing.
11. Optional: an HttpOnly, SameSite refresh-token cookie for the web client, so sessions survive a page
    reload without exposing the refresh token to scripts.

## 5. Backend findings from this phase (not changed)

- The API does **not start in `Development` without a database**. Development turns on service
  validation, and `PoojaSamagriCatalogQueryService` requires `DharmaDbContext`. The "in-memory
  fallback" only works in the `Test` environment.
- Verifying a wrong code against an **already used** challenge returns `otp_attempts_exceeded`
  (status 401), because `AuthService` maps every non-current state other than Superseded/Expired
  to that code.

## 6. Next steps

1. Decide items 1–4 in §4 (roles in tokens, admin sign-in mode, first-admin bootstrap, ownership model).
2. Implement backend slice ADMIN-01:
   - role claims and `/auth/me` roles
   - admin sign-in rule
   - `AdminOnly` / `ShopOwner` policies
   - admin audit log
   - integration tests proving that CUSTOMER tokens get 403 on `/admin/*` and that shop owners cannot
     read another shop's data
3. ADMIN-02: `GET /admin/dashboard/summary` for the metrics that have data today (customers, shops,
   pandits, orders); bookings, revenue and approvals stay unavailable until their modules exist.
4. ADMIN-03+: Shops, Product categories and Products CRUD, then Customers, Orders, Pandits, Roles.
   Each module replaces its *Planned* page.
5. Frontend follow-ups:
   - route-level code splitting (current bundle is 278 kB gzip)
   - add the admin app to CI once the workflow is moved to the git root
