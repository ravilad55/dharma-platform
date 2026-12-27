# 23 Production Deployment: Customer API and Admin API

Status: **design, prepared 2026-12-14. Nothing is deployed and no infrastructure code exists yet.**
It extends [10 Deployment](10-deployment.md) for the two hosts described in
[22 Admin API Host](22-admin-api-host.md). Values in `<angle brackets>` are decisions for the
environment owner.

## 1. Blockers before any production deployment

| # | Blocker | Why it blocks | Proposed resolution (needs approval) |
|---|---|---|---|
| B1 | **No production SMS/OTP provider.** `DevelopmentOtpProvider` refuses to send outside Development/Test. | Customer login returns 503 `otp_provider_unavailable`. Admin login returns the generic 202, but no code ever arrives (audited as `AdminOtpDeliveryFailed`). | Choose and integrate a provider (secret in Secrets Manager; timeout below the admin minimum response time). |
| B2 | **No forwarded-header handling.** Behind CloudFront and the ALB, `HttpContext.Connection.RemoteIpAddress` is the proxy's address. | The per-IP OTP limit (`otp:request:ip:*`, 5 per 15 min) becomes one bucket shared by every user: a login denial of service. Audit IPs are also wrong. | `UseForwardedHeaders`, trusting only the ALB subnets, and taking the client IP from `CloudFront-Viewer-Address` only when the request carries the secret origin header (§5). |
| B3 | **No production migration mechanism.** Only the customer host migrates, and only in Development. | The schema cannot be created or upgraded in staging or production. | An EF Core migration bundle run as a one-off ECS task by a DDL-capable database user, before services roll (§7). Since 2026-12-26 migrations run only through the explicit command `dharma-migrate`, no API applies them, also not in Development, and the command verifies the named target first ([database-migrations.md](../development/database-migrations.md)). **Still open:** the target `production` is refused until its server is known, and there is no ECS task yet. Design: `test-results/restaurant-cloud-kitchen-phase-1b-design/20261226_212515/README.md` §3. |
| B4 | **`/health/ready` checks no dependencies.** | Tasks report ready without MySQL or Redis. | Add MySQL and Redis readiness checks. Use `/health/live` for ALB and ECS liveness (§8). |
| B5 | **Admin audit table and role-management API unapproved.** | Admin actions are not audited beyond authentication events, and roles change only through bootstrap or SQL. | Separate approval decisions (unchanged). |

## 2. Topology

```text
                     Route 53
     api.<domain>                     admin.<domain>
          |                                |
 CloudFront (customer API)        CloudFront (admin portal)
  all /api/*, /health/* → ALB      default (*)  → S3 admin SPA (OAC, private bucket)
  no caching                       /api/*       → ALB, no caching
  WAF: rate rules on /api/v1/auth/*  WAF: rate rules, optional office/VPN IP allow-list
          |                                |
          +-------------- ALB (HTTPS 443) -+    origin-verify header required on every rule
                 host api.<domain>         → TG customer-api (HTTP 8080)
                 host admin.<domain>       → TG admin-api    (HTTP 8080)
                 anything else             → 404
                       |                          |
           ECS service dharma-customer-api   ECS service dharma-admin-api
           (Fargate, private subnets)        (Fargate, private subnets)
                       \                          /
                        RDS MySQL (one database, one schema)
                        ElastiCache Redis (TLS, AUTH)
```

- **Two ECS services, one codebase and one database.** They are not microservices. Both images are
  built from the same commit and released together, because they share the schema and the Identity
  rules.
- **One ALB with host-based rules**, or two ALBs if the environment owner wants separate blast radius.
  Its security group admits only the CloudFront origin-facing managed prefix list. Every listener rule
  also requires the secret header `X-Origin-Verify: <secret>`, which CloudFront adds and which is
  rotated through Secrets Manager. Direct-to-ALB traffic gets 403.
- **Admin portal is same-origin:** the SPA and `/api/*` share `admin.<domain>`, so production needs no
  CORS for the admin API.

## 3. ECS services

| Setting | dharma-customer-api | dharma-admin-api |
|---|---|---|
| Image | `<ecr>/dharma-customer-api:<git-sha>` (publishes `Dharma.Api`) | `<ecr>/dharma-admin-api:<git-sha>` (publishes `Dharma.Admin.Api`) |
| Container port | 8080 (`ASPNETCORE_HTTP_PORTS=8080`) | 8080 |
| Desired / min / max | `<2 / 2 / 10>` across 2 AZs | `<2 / 2 / 4>` |
| CPU / memory | `<0.5 vCPU / 1 GB>` | `<0.25 vCPU / 512 MB>` |
| Autoscaling | CPU 60 %, ALB request count per target, p95 latency alarm | CPU 60 % |
| Deployment | Rolling, min healthy 100 %, max 200 %, circuit breaker with rollback | Same |
| Stop timeout | 30 s (graceful shutdown; requests use cancellation tokens) | 30 s |
| Task role | No AWS API permissions needed today | Same |
| Execution role | Pull from ECR; read **only** `dharma/<env>/customer-api/*` and the shared DB/Redis secrets | Read **only** `dharma/<env>/admin-api/*` and the shared DB/Redis secrets |
| Security group | Ingress 8080 from the ALB SG only; egress to RDS 3306, Redis 6379, SMS provider 443 | Same |
| Log group | `/dharma/<env>/customer-api`, retention `<90 days>` | `/dharma/<env>/admin-api`, retention `<365 days>` (admin activity) |

One-off task definitions that use the same images, never run as services:

- `dharma-migrate`: runs the EF Core migration bundle (B3). It uses the migration database user.
- `dharma-admin-bootstrap`: admin image with command `bootstrap-admin` and environment variable
  `DHARMA_BOOTSTRAP_ADMIN_PHONE`. It is run once per environment by an operator; the run is recorded in
  `auth_audit_events` and in CloudTrail (`ecs:RunTask`). It is refused if an ADMIN already exists.

## 4. Configuration and secrets

Everything is injected through the environment (`Section__Key`). Nothing secret is baked into images
or committed settings; an architecture test checks the settings files for JWT keys.

| Setting | Customer API | Admin API | Source |
|---|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Production` | task definition |
| `ConnectionStrings__Default` | app user `dharma_customer_api` | app user `dharma_admin_api` | Secrets Manager `dharma/<env>/mysql/<host>` |
| `Redis__ConnectionString` | `<primary>:6379,ssl=true,password=…,abortConnect=false` | same | `dharma/<env>/redis` |
| `Authentication__SigningKey` | customer key, ≥ 32 random bytes | **different** admin key | `dharma/<env>/customer-api/jwt` vs `dharma/<env>/admin-api/jwt` |
| `Authentication__SigningKeyId` | e.g. `customer-2026-12` | e.g. `admin-2026-12` | same secret as the key |
| `Authentication__PreviousSigningKeys__0__KeyId` / `__Key` | only during a rotation overlap | same | same secret |
| `Authentication__Issuer` / `__Audience` | `dharma-api` / `dharma-customer` (committed) | `dharma-admin-api` / `dharma-admin-api` (committed) | appsettings |
| `Authentication__AdminOtpMinimumResponseTime` | n/a | `00:00:02`, or above the provider's p99 latency | appsettings / task definition |
| `FoodCatalogue__ConcurrentRequests` / `__WaitingRequests` | optional; 100 / 200 per process ([31](31-food-catalogue.md) §6) | n/a | task definition |
| `Cors__AllowedOrigins__N` | empty (native app); add `https://…` only for a web client | empty (same-origin through CloudFront) | task definition |
| SMS provider credentials (B1) | required | required | `dharma/<env>/sms` |
| Origin-verify header value | CloudFront plus ALB rule | same | `dharma/<env>/edge/origin-verify` |

Startup refuses unsafe settings:
- a missing signing key or key id in Production;
- keys shorter than 32 bytes;
- the other host's issuer or audience;
- duplicate or reused previous keys;
- CORS wildcards, non-https origins and missing connection strings outside Development/Test.

**Database users (least privilege, same schema):**
- `dharma_customer_api` and `dharma_admin_api` get DML only (`SELECT, INSERT, UPDATE, DELETE`) on
  `dharma.*`. Separate users make each host's sessions and slow queries attributable in RDS logs.
- **Outdated since the inventory work:** the runtime users do not get data rights on all of `dharma.*`. The procedure in
  `scripts/db/runtime-user-grants.sql` grants them table by table and must run again after every migration.
- `dharma_migrator` has DDL and is used only by `dharma-migrate`.
- The admin user could later be narrowed table by table once the admin modules exist.

## 5. Client IP behind CloudFront and the ALB (B2)

Proposed and not yet implemented:
- CloudFront origin request policies add `CloudFront-Viewer-Address`.
- The hosts enable `ForwardedHeaders` with `KnownNetworks` set to the ALB subnets.
- They take the client IP from `CloudFront-Viewer-Address` only when `X-Origin-Verify` matches.
  Otherwise they keep the connection address, so a forged header has no effect.
- Per-IP OTP limits and audit records then see real client addresses.

## 6. CloudFront

| Distribution | Behaviour | Origin | Cache policy | Origin request policy |
|---|---|---|---|---|
| `api.<domain>` | `/api/*`, `/health/live` | ALB (HTTPS only) | `CachingDisabled` | `AllViewerExceptHostHeader` + `CloudFront-Viewer-Address`; adds `X-Origin-Verify` |
| `admin.<domain>` | `/api/*` | ALB | `CachingDisabled` | same |
| `admin.<domain>` | default `*` | S3 (OAC) | `CachingOptimized`; `index.html` with short TTL | none; SPA fallback to `/index.html` for 403/404 |

All methods are allowed on `/api/*`. HTTPS is enforced: viewer protocol redirect-to-https, TLS 1.2+,
and an HSTS response-headers policy. The admin distribution also sends a strict CSP and
`X-Frame-Options: DENY`. WAF has rate-based rules on `POST /api/v1/auth/*` per IP, plus AWS managed
common and bad-input rules. Swagger is never exposed: it is enabled only in Development.

## 7. Release sequence

1. Build both images from one commit, scan and sign them.
2. Run `dharma-migrate` (expand-only migrations, B3) and wait for exit code 0.
3. Roll `dharma-customer-api`, then `dharma-admin-api`. ECS waits for ALB health before draining old
   tasks.
4. Smoke checks:
   - `GET /api/v1` on each host returns its own name.
   - `GET /health/ready` responds.
   - Customer OTP request returns 202.
   - Admin OTP request returns 202 and takes ≥ the minimum.
   - A customer token is rejected by the admin API (401).
   - The two hosts log **different** JWT key fingerprints (startup log event `JwtSigningKeys`).
5. Roll back by redeploying the previous task definitions. Schema changes are expand/contract, so the
   previous image still works.

## 8. Health checks

| Check | Path | Used by | Behaviour |
|---|---|---|---|
| Liveness | `/health/live` | ECS container health check (`curl -f http://localhost:8080/health/live`, or a small probe binary in chiselled images) and the ALB target group | Process only; no dependencies, so a database outage does not cycle every task |
| Readiness | `/health/ready` | Deploy smoke test, alarms | Should check MySQL and Redis (B4; currently checks nothing) |

ALB target group: interval 15 s, healthy threshold 2, unhealthy threshold 3, matcher 200,
deregistration delay 30 s.

## 9. Logging, metrics and alarms

- **Format:** JSON console logs (`Logging__Console__FormatterName=json`) to CloudWatch through the
  `awslogs` driver. One log group per host. Correlation id comes from `CorrelationIdMiddleware`.
- **Never logged:**
  - OTP codes, tokens or keys (key fingerprints only);
  - full phone numbers (masked in audit);
  - provider error messages for admin OTP delivery (type name only).

  Keep `Microsoft.AspNetCore` at Warning and EF Core command logging at Warning in Production.
- **Security events in `auth_audit_events`:** `AdminOtpDeliveryFailed`, `RefreshReuseDetected`,
  `RefreshRejected`/`WrongHost`, `SessionRevoked`, `AdminLoginDenied`, `AdminBootstrap`.
- **Alarms:**
  - 5xx rate per target group;
  - p95 latency;
  - unhealthy hosts;
  - log metric filters on `AdminOtpDeliveryFailed` and `AdminOtpMinimumResponseTimeExceeded` (EventId
    1001 and 1003), and on spikes of `RefreshReuseDetected`;
  - RDS connections and CPU;
  - Redis CPU and evictions.

## 10. JWT signing keys and rotation

Each host has its own key in its own secret; an execution role can read only its own host's secret.
The hosts are separated three ways (key, issuer and audience). Tests prove that a token fails on the
other host even when only one of the three differs. Access tokens last 10 minutes and validation
allows the default 5-minute clock skew, so a token is accepted for at most **15 minutes** after
issue. Refresh tokens are opaque database records and are not affected by JWT key rotation.

**Planned rotation** (per host, e.g. every `<90 days>`):
1. Generate a new key (`openssl rand -base64 48`) and a new key id.
2. Update the host's secret: the new key becomes `SigningKey`/`SigningKeyId`, and the old pair moves
   to `PreviousSigningKeys[0]`.
3. Deploy the host. New tokens carry the new `kid`; old tokens still validate.
4. After at least **15 minutes** (token lifetime plus clock skew) remove `PreviousSigningKeys` and
   deploy again.
5. Confirm the new fingerprint in the `JwtSigningKeys` startup log.

**Emergency rotation** (suspected key compromise):
- Replace the key **without** keeping the old one as a previous key, and deploy.
- Every outstanding access token for that host fails at once. Clients use their refresh token and
  get a token signed with the new key, so users stay signed in.
- Then investigate with `auth_audit_events` and revoke affected sessions.

**Never:**
- put the same key in both hosts' secrets (compare fingerprints at each deployment);
- keep a previous key for longer than the overlap;
- commit a key to a settings file.
