# 22 Admin API Host (separate deployable, same modular monolith)

Status: **implemented on `feature/admin-panel-project` (2026-12-14, uncommitted)**. Supersedes the
"Future clients" statement in [02 System Architecture](02-system-architecture.md) that the Admin
Portal uses the same API host.

## Decision

The backend has **two ASP.NET Core hosts** over **one** modular monolith:

| Host | Project | Clients | JWT audience | Dev port |
|---|---|---|---|---|
| Customer API | `backend/src/Dharma.Api` | Customer mobile app | `dharma-customer` (unchanged) | 5000 |
| Admin API | `backend/src/Dharma.Admin.Api` | Admin web portal: `ADMIN` and `POOJA_SHOP` users; since 2026-12-27 also members of food businesses, for `/partner/food` only | `dharma-admin-api` | 5100 |

Both hosts reference the same module Application projects, the same `Dharma.Infrastructure`, and the
single `DharmaDbContext` and MySQL database. Users, sessions, OTP challenges, roles and audit events
are shared. They are **not** microservices: neither host calls the other, and no business logic or
persistence is duplicated.

Out of scope here: new tables or migrations, partner/organization tables, payment or approval
tables, and the admin audit table (still awaiting approval).

## Project structure

```
backend/src/
  Dharma.Api.Hosting/      Shared host plumbing only: AddDharmaHost/UseDharmaHost (JWT bearer, ProblemDetails,
                           exception handler, CORS validation, correlation id, Swagger, health, /api/v1 info),
                           HttpProblems (ProblemDetails helpers), ClaimsPrincipal helpers.
  Dharma.Api/              Customer host: Program.cs, CustomerOnly policy, customer controllers.
  Dharma.Admin.Api/        Admin host: Program.cs, admin authorization (per-request revalidation),
                           auth/admin/partner/catalog controllers, bootstrap-admin CLI command.
  Dharma.Infrastructure/   Unchanged role: all persistence, the single DharmaDbContext, Redis.
                           Now also DevelopmentDatabase (dev-only migrate + seed, used by the customer host).
  <Module>/...             Unchanged.
backend/tests/
  Dharma.Admin.Api.Tests/  Admin host tests (in-memory host + one isolated MySQL/Redis end-to-end test).
  Shared/IsolatedTestInfrastructure.cs   Guard for database-backed tests (linked into both integration projects).
```

## Routes

Customer API (contracts unchanged, except that the admin-only routes are removed):
`/api/v1/auth/{request-otp,verify-otp,refresh,logout,me}`, catalog (anonymous), cart, orders,
addresses and pandits (`CustomerOnly`).

Admin API (updated 2026-12-15 with the shop commands and role management):

| Route | Policy |
|---|---|
| `POST /api/v1/auth/request-otp`, `/verify-otp`, `/refresh` | anonymous (admin login mode only) |
| `POST /api/v1/auth/logout` | `ActiveSession` |
| `GET /api/v1/auth/me` | `PortalUser` (ADMIN or POOJA_SHOP) |
| `GET /api/v1/admin/shops`, `GET /api/v1/admin/shops/{id}` | `AdminOnly` (shop management, see [27](27-shop-management.md)) |
| `POST /api/v1/admin/shops`, `PUT /api/v1/admin/shops/{id}`, `POST /api/v1/admin/shops/{id}/activate`, `POST /api/v1/admin/shops/{id}/deactivate`, `PUT /api/v1/admin/shops/{id}/ownership` | `AdminOnly`; all but the first need `If-Match` ([27](27-shop-management.md) §6) |
| `GET /api/v1/admin/roles`, `GET /api/v1/admin/users`, `GET /api/v1/admin/users/{id}`, `PUT` and `DELETE /api/v1/admin/users/{id}/roles/{code}` | `AdminOnly`; role changes need `If-Match` ([25](25-admin-audit-and-role-management.md) §4) |
| `GET /api/v1/partner/shops/{shopId}` | `PoojaShopOnly` + ownership through `pooja_shops.OwnerUserId` (404 if not owned) |
| `GET /api/v1/product-categories`, `/products`, `/products/{id}` | `AdminOnly` (the customer query; the portal no longer uses it, see [26](26-catalog-administration.md) §9) |
| `GET /api/v1/partner/shops` | `PoojaShopOnly`; only the caller's shops |
| `/api/v1/admin/product-categories/**`, `/api/v1/admin/products/**` | `AdminOnly` (catalog administration, see [26](26-catalog-administration.md)) |
| `/api/v1/partner/shops/{shopId}/product-categories`, `/api/v1/partner/shops/{shopId}/products/**` | `PoojaShopOnly` + ownership checked in the service on every call (404 if not owned) |
| `/api/v1/admin/food/**` | `AdminOnly`; every change of an existing record needs `If-Match` ([29](29-restaurant-domain.md) §13) |
| `/api/v1/admin/food/outlets/{outletId}/menu`, `…/items/{id}/image` | `AdminOnly`, read only: administrators never change a menu ([30](30-restaurant-menus.md) §3) |
| `/api/v1/partner/food/**` | `FoodPartner` (active account and session, no role); the membership is checked in the service on every call that names a business or outlet (404 without one). Applying for another business is for owners only (403 `permission_denied` otherwise, [29](29-restaurant-domain.md) §13) |

Every admin endpoint without an explicit policy falls back to `PortalUser` (default **and** fallback
policy). The admin login routes moved from `/auth/admin/*` on the customer host to `/auth/*` on the
admin host.

## Security model

### Token separation

- Each host sets `AuthPolicyOptions.Client` in code (`PostConfigure`), not from configuration.
  `AuthService` refuses the wrong login flow on each host (`InvalidOperationException`), so the
  customer host can never issue admin tokens and the admin host never creates customers.
- **Access tokens:** separated three ways.
  - **Signing key:** each host has its own key from its own secret.
  - **Issuer:** `dharma-api` for the customer host, `dharma-admin-api` for the admin host.
  - **Audience:** `dharma-customer` for the customer host, `dharma-admin-api` for the admin host.

  Each host validates only its own keys, issuer and audience, and tests show a token fails when any
  one of the three differs. Startup refuses the other host's issuer or audience, keys shorter than
  32 bytes, and (in Production) a missing key id. Rotation uses a `kid` and validation-only
  `PreviousSigningKeys`; see [23 Deployment](23-api-hosts-deployment.md) §10. Customer token contracts
  are unchanged: same issuer, audience and claims, and tokens without a `kid` still validate.
- **Refresh tokens:** admin refresh tokens carry the prefix `adm.`. The stored hash covers the
  **whole** token, prefix included, so stripping or adding the prefix gives an unknown token. Base64url
  output never contains `.`, so no existing customer token can start with `adm.`, and all existing
  customer refresh tokens stay valid. The prefix is checked **before** any lookup. A token presented to
  the wrong host gets `401 refresh_invalid` with audit `RefreshRejected`/`WrongHost`, and is **not consumed**.

### Account and role revalidation

- **Admin API, every request:** `CurrentAccessHandler` loads `IAuthService.GetAccountAccessAsync(userId,
  sessionId)` once per request from MySQL: user active, session active, current roles.
  Inactive user or revoked session → **401**. Missing role → **403**. JWT role claims are **never** used
  for admin authorization (enforced by an architecture test), so removing a role or deactivating a
  user takes effect on the next request.
- **Refresh (both hosts):** an inactive user, or an admin-host session whose user holds neither a
  portal role nor an active food membership ([29](29-restaurant-domain.md) §13), gets the session revoked, audit `SessionRevoked`/`Denied`, and `401 session_revoked`.
- **Customer API, every request (2026-12-14):** the same handler, from
  `Dharma.Api.Hosting/Authorization/CurrentAccess.cs`, checks on every protected endpoint that the
  user is active and the session is active and belongs to the user. Failures answer 401. The customer
  host does not load roles: two primary-key queries. Previously a token stayed usable for up to
  15 minutes (10-minute lifetime plus 5-minute clock skew). Details are in
  `14-authentication-architecture.md` §4.

### Login

- **Customer verify:** an inactive account receives `403 account_inactive` **only after a correct OTP**.
  The challenge stays consumed and the attempt is audited as `LoginDenied`/`InactiveUser`. A wrong code
  is indistinguishable from any other wrong code.
- **Admin login:** an ineligible phone (unknown, inactive, or neither a portal role nor an active food membership) receives the same 202
  response as an eligible one. It is backed by a decoy challenge whose code is never sent, and verifying
  it gives the generic `otp_invalid`. OTP lockout, cooldown and rate limits are the same persisted
  mechanisms as customer login.

### Bootstrap and other controls

- **Bootstrap:** `dotnet Dharma.Admin.Api.dll bootstrap-admin --phone <E.164> [--name <name>]`. It works
  only while no ADMIN exists, always creates a **new** account (an existing phone is refused, never
  promoted), runs under a distributed lock and a transaction, is audited, and refuses to run without a
  database. There is no HTTP endpoint.
- **CORS:** per host and per environment. The customer host allows `http://localhost:8081` in
  Development. The admin host allows `http://localhost:5173` in Development and nothing by default.
- **Migrations:** no host applies migrations, in any environment. Only the command `dharma-migrate` does
  ([database-migrations.md](../development/database-migrations.md), built on 2026-12-26).

## Admin OTP request: minimum response time (approved option b, 2026-12-14)

Durable background dispatch would need a schema change: the outbox has no dispatcher, lease or
attempt columns, and an OTP in its payload would be plain text. Sending therefore stays synchronous.
Timing is equalised instead:

- **Config:** `Authentication:AdminOtpMinimumResponseTime` (TimeSpan; admin host default `00:00:02`).
  It is validated at startup: it must be greater than 0 and at most 30 s. The customer API ignores it.
- **Where it applies:** `AuthService.RequestAdminOtpAsync` reads a high-resolution timestamp first,
  before validation, rate limiting, any database work or SMS. Every non-cancelled outcome waits
  until the minimum has passed: code sent, decoy challenge, provider failure, validation error, and
  rate limit or cooldown.
- **How it waits:** `Task.Delay(remaining, TimeProvider, cancellationToken)`. The wait re-checks the
  elapsed time, so a coarse timer cannot finish early. Cancellation stops the wait and propagates;
  no response is produced.
- **Provider failure (admin only):** a rejected or throwing SMS provider returns the same 202 and body
  as every other phone. The challenge is left like a decoy (current, with a code nobody knows), so
  verification also fails identically (`otp_invalid` until lockout). The failure is:
  - logged as warning `AdminOtpDeliveryFailed` (challenge id and failure type only);
  - audited as `AdminOtpDeliveryFailed`/`Failed` with Reason `ProviderRejected` or
    `ProviderException:<type>`.

  The OTP, the phone number and provider messages are never recorded. Only the masked phone goes into
  the audit metadata, as for the other OTP events.
- **Overrun:** if handling takes longer than the minimum (for example a slow provider), a warning
  `AdminOtpMinimumResponseTimeExceeded` is logged without account details. That request's timing may
  reveal eligibility, so set the minimum above the provider's worst-case latency.
- **Unchanged:**
  - Customer OTP behaviour, including 503 `otp_provider_unavailable` and no padding.
  - OTP expiry, resend cooldown, rate limits, lockout and persistence of failed attempts.
  - No OTP is ever sent to unknown, inactive or ineligible phones, and admin login never creates
    accounts.

## Testing

- **Architecture tests** (`ApiHostSeparationTests`, `DependencyRulesTests`) check that:
  - the hosts do not reference each other;
  - both use the same Infrastructure and hosting library;
  - exactly one DbContext exists;
  - hosts define no persistence or business services;
  - no admin or shop-owner routes exist on the customer host, and no customer routes on the admin host;
  - each host declares its own client, with a different admin audience;
  - admin policies do not use token role claims.
- **Unit tests** (`HostSeparationTests`, `AdminLoginTests`) cover cross-host refresh in both directions,
  the token formats, inactive-account handling, and role removal.
- **Integration tests:**
  - `CustomerApiSeparationTests`: customer host with no database.
  - `AdminApiTests` and `CurrentAccessHandlerTests`: admin host.
  - `AdminAuthorizationMySqlTests`: end to end against the isolated MySQL/Redis stack. It covers
    bootstrap, login, shop ownership, immediate role removal and deactivation, a planted customer
    refresh token, and lockout persistence.
- **Admin foundation (Phase 0, see [25](25-admin-audit-and-role-management.md)):**
  - `AdminEndpointPolicyTests`: every endpoint is anonymous by allowlist or names an explicit
    policy; admin routes require `AdminOnly`, partner routes `PoojaShopOnly` with ownership.
  - `FoodEndpointPolicyTests`: the complete list of food endpoints, each called by every kind of caller, menus included; `FoodPartner` is allowed nowhere else.
  - `AdminRoleManagementApiTests`: role API rules, immediate effect, audit content.
  - `AdminAuditMySqlTests`: audit committed with the change, rollback consistency, append-only
    guard, concurrent demotions never remove the last active admin.
- Database-backed tests run only against `docker-compose.test.yml` (Compose project `dharma-test`,
  MySQL 3307, Redis 6380). See `docs/development/local-development.md`.

## Consequences and risks

- **Separate signing keys** depend on operations: the two secrets must hold different keys. Each host
  logs its key fingerprint at startup so a deployment check can compare them.
- **Customer API access is checked per request (resolved 2026-12-14):** a deactivated customer, or
  a revoked or expired session, is refused on the next request. The cost is two primary-key queries
  per protected request, and a MySQL outage now also fails authenticated customer requests (fail
  closed). Customer *roles* are still read from the token (`CustomerOnly` uses `RequireRole`); a
  removed CUSTOMER role takes effect at the next refresh.
- **Role management (Phase 0, 2026-12-14):** ADMIN users grant and remove ADMIN/POOJA_SHOP via
  `api/v1/admin/users/{id}/roles/{code}`, audited in `admin_audit_events`. See
  [25](25-admin-audit-and-role-management.md).
- **Role-less legacy users:** these must be reviewed with `scripts/db/role-backfill-review.sql`, a
  review-only script that is not run automatically.
- **Two deployables:** they need two ECS services and target groups. The CloudFront path routing in
  `10-deployment.md` must send admin portal traffic to the admin host.
