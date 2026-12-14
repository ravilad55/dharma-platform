# 22 Admin API Host (separate deployable, same modular monolith)

Status: **implemented on `feature/admin-panel-project` (2026-12-14, uncommitted)**. Supersedes the
"Future clients" statement in [02 System Architecture](02-system-architecture.md) that the Admin
Portal uses the same API host.

## Decision

The backend has **two ASP.NET Core hosts** over **one** modular monolith:

| Host | Project | Clients | JWT audience | Dev port |
|---|---|---|---|---|
| Customer API | `backend/src/Dharma.Api` | Customer mobile app | `dharma-customer` (unchanged) | 5000 |
| Admin API | `backend/src/Dharma.Admin.Api` | Admin web portal: `ADMIN` and `POOJA_SHOP` users | `dharma-admin-api` | 5100 |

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

Admin API:

| Route | Policy |
|---|---|
| `POST /api/v1/auth/request-otp`, `/verify-otp`, `/refresh` | anonymous (admin login mode only) |
| `POST /api/v1/auth/logout` | `ActiveSession` |
| `GET /api/v1/auth/me` | `PortalUser` (ADMIN or POOJA_SHOP) |
| `GET /api/v1/admin/shops` | `AdminOnly` |
| `GET /api/v1/partner/shops/{shopId}` | `PoojaShopOnly` + ownership through `pooja_shops.OwnerUserId` (404 if not owned) |
| `GET /api/v1/product-categories`, `/products`, `/products/{id}` | `AdminOnly` (shop-owner product access is deferred until ownership enforcement exists) |

Every admin endpoint without an explicit policy falls back to `PortalUser` (default **and** fallback
policy). The admin login routes moved from `/auth/admin/*` on the customer host to `/auth/*` on the
admin host.

## Security model

### Token separation

- Each host sets `AuthPolicyOptions.Client` in code (`PostConfigure`), not from configuration.
  `AuthService` refuses the wrong login flow on each host (`InvalidOperationException`), so the
  customer host can never issue admin tokens and the admin host never creates customers.
- **Access tokens:** each host validates only its own audience. The admin host refuses to start if
  its configured audience equals `dharma-customer`. Both hosts share issuer and signing key, so the
  audience is the separating control (see risks).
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
- **Refresh (both hosts):** an inactive user, or an admin-host session whose user no longer holds a
  portal role, gets the session revoked, audit `SessionRevoked`/`Denied`, and `401 session_revoked`.
- **Customer API:** `/auth/me` returns 401 for an inactive user. Other customer endpoints still trust
  the access token until it expires (at most 10 minutes); see risks.

### Login

- **Customer verify:** an inactive account receives `403 account_inactive` **only after a correct OTP**.
  The challenge stays consumed and the attempt is audited as `LoginDenied`/`InactiveUser`. A wrong code
  is indistinguishable from any other wrong code.
- **Admin login:** an ineligible phone (unknown, inactive, or no portal role) receives the same 202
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
- **Migrations:** only the customer host applies migrations (Development only, through
  `DevelopmentDatabase`). The admin host never migrates.

## OTP delivery (open item)

The approval asked for reliable background dispatch of admin OTPs without fire-and-forget. The
current infrastructure cannot do this safely:

- The outbox has no dispatcher, hosted service, lease or attempt columns.
- Putting the OTP in the outbox payload would store the code in plain text.

Admin OTP sending therefore stays **synchronous, as before**, pending approval of one of the options in
`docs/AI_PROJECT_STATUS.md` §12.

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
- Database-backed tests run only against `docker-compose.test.yml` (Compose project `dharma-test`,
  MySQL 3307, Redis 6380). See `docs/development/local-development.md`.

## Consequences and risks

- **Shared signing key and issuer:** the audience check is the only boundary between the two token
  types. Separate signing keys per host would be defence in depth (configuration only, no code change).
- **Customer API role lag:** a deactivated customer keeps API access until the access token expires
  (≤ 10 min), but cannot refresh.
- **No role-management API yet:** roles change only through bootstrap or SQL.
- **Role-less legacy users:** these must be reviewed with `scripts/db/role-backfill-review.sql`, a
  review-only script that is not run automatically.
- **Two deployables:** they need two ECS services and target groups. The CloudFront path routing in
  `10-deployment.md` must send admin portal traffic to the admin host.
