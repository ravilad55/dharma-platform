# Dharma — Production OTP Architecture & Azure Production Deployment Audit

Date: 2026-12-23  
Branch: `feature/admin-panel-project`  
HEAD: `58c45609b7ac9c951cea67be7baaa284d7034913`  
Mode: **READ-ONLY ARCHITECTURE & IMPLEMENTATION PLANNING AUDIT**

**Final Assessment: `READY AFTER BUSINESS DECISIONS`**

> [!IMPORTANT]
> No application code, migration, database, provider account, DLT registration, WhatsApp template, credit purchase, or Azure resource was created or modified in this audit. Separate product-owner approval is required before each implementation and provisioning step.

### Evidence Labels Used in This Report

| Label | Meaning |
|---|---|
| **Verified (Code)** | Read directly from source files in this repository on 2026-12-23 |
| **Prior Test** | Recorded from earlier local runs on 2026-12-23 (not re-executed in this read-only audit) |
| **Official** | Confirmed from official Microsoft, Meta, MSG91, Exotel, or TRAI documentation/pages |
| **Estimate** | Calculated from published unit rates and stated assumptions (not a binding quote) |
| **Unverified** | Cannot be confirmed without Azure CLI access, live vendor onboarding, or connecting to Dev DB |
| **Decision Required** | Open business/product-owner choice (not assumed here) |

---

## 1. Executive Summary

1. **Approved target:** Real production OTP delivery over **both WhatsApp and SMS** through a **provider-independent, decoupled architecture**, deployed directly to **Microsoft Azure Production** — with **no fixed-code QA OTP provider** and **no separate Azure QA environment**.
2. **Current blocker summary:**
   - No real SMS or WhatsApp sender exists (`UnavailableOtpProvider` refuses sends in deployed environments; `DevelopmentOtpProvider` is local-only).
   - Five P0 security blockers remain open (OTP timing/enumeration, shared IP rate limiting behind proxies, targeted phone lockout, no spending cap, unrestricted country codes).
   - Uncommitted QA-only files created earlier on 2026-12-23 must be cleaned up / adapted before production implementation (§3).
   - Admin username/password backend exists (`58c4560`), but **the Admin Portal UI is still OTP-only**, and `AdminEndpointPolicyTests` fails on `POST api/v1/auth/admin/login`.
   - `ProductImageStorage` implements only `None` and `Local` — an `AzureBlob` adapter is required.
   - **20 migrations** exist on this branch (14 last documented on Development on 2026-12-16 → **6 pending**, including `AddAdminPasswordCredentials`).
   - Azure CLI is not installed locally, so subscription/quota/SKU verification must run in Azure Cloud Shell before IaC deployment.
3. **Provider recommendation (pending approval):**
   - **SMS:** **MSG91** (lowest published India cost, accepts custom OTP, supports DLT & webhooks).
   - **WhatsApp:** **MSG91 WhatsApp Authentication** (single-vendor operational simplicity for V1, Meta rate pass-through at ₹0.115/delivered + ₹500/mo platform fee after 2 free months) OR **Direct Meta WhatsApp Cloud API** (₹0 platform fee, zero vendor lock-in, more operational setup).
   - **Important trade-off:** Using MSG91 for both channels simplifies V1 billing and operations, but creates a single-vendor outage point — mitigated by our provider-independent router and customer-driven channel switching.
4. **Estimated Azure Production cost (Central India, HA data tier):**
   - Minimum production: **~$444 – $588 / mo (~₹41,150 – ₹54,500 excl. GST; ~₹48,550 – ₹64,300 incl. 18% GST)**.
   - Recommended production: **~$540 – $720 / mo (~₹50,050 – ₹66,750 excl. GST; ~₹59,050 – ₹78,750 incl. 18% GST)**.
   - Reference rate used: **USD 1 ≈ ₹92.7** (December 2026 range ₹91.98–₹93.10).
5. **Compliance lead times:** Indian **DLT registration** (login OTPs are **Service `-S`** messages following TRAI’s 18 September 2026 Third Amendment) and **Meta Business Portfolio / Verification** (unlocks 2,000 daily unique-user business-initiated limit and authentication templates) are external approval gates and can be started in parallel once company registration details and provider choice are approved.

---

## 2. Existing Authentication Architecture (**Verified (Code)**)

| Layer | Current Implementation | Status |
|---|---|---|
| Customer API host | `backend/src/Dharma.Api/` (`AuthClient.Customer`, `Issuer=dharma-api`, `Audience=dharma-customer`) | Active; runs `MigrateAndSeedDevelopmentDatabaseAsync()` only when `IsDevelopment()` |
| Admin API host | `backend/src/Dharma.Admin.Api/` (`AuthClient.Admin`, `Issuer=dharma-admin-api`, `Audience=dharma-admin-api`) | Active; never runs migrations; has `bootstrap-admin` and `admin-credentials` CLIs |
| Shared hosting | `Dharma.Api.Hosting/DharmaHostExtensions.cs` | Separate signing keys/rotation (`kid`, `PreviousSigningKeys`), CORS policy, ProblemDetails, correlation ID, Swagger (Dev only) |
| Core OTP logic | `Identity/Application/AuthService.cs` | 6-digit CSPRNG code (via `IOtpCodeGenerator`), PBKDF2-SHA256 (120k iterations, 16-byte salt), 5-min expiry, 30 s cooldown, 5 attempts, refresh rotation + reuse detection |
| Admin password auth | `AdminPasswordLoginController.cs`, `AdminPasswordAuthService.cs`, `AdminCredentialService.cs`, `EfPasswordCredentialStore.cs` | **Implemented in `58c4560`** (`POST /api/v1/auth/admin/login`, `ADMIN` role only, generic 401 `invalid_credentials`, dummy-hash timing equalization, rate limited) |
| OTP delivery port | `IOtpProvider` (`AuthContracts.cs`) | Currently synchronous `SendAsync(normalizedPhone, otp, ct)` — no channel, template, delivery ID, or status webhook contract |
| Current providers | `UnavailableOtpProvider`, `DevelopmentOtpProvider`, `QaOtpDeliveryProvider` (uncommitted) | **No real SMS or WhatsApp provider** |
| Rate limiter | `Identity/Infrastructure/RedisAuthRateLimiter.cs` | Non-atomic `INCR` then `EXPIRE`; fixed 5/15m per phone and 5/15m per IP; shared across hosts; no forwarded headers |
| Phone validation | `Identity/Domain/IdentityModels.cs` | Accepts any E.164 country code (8–16 chars) and Unicode digits (`char.IsDigit`) |
| Mobile auth | `mobile/app/(public)/login.tsx`, `verify-otp.tsx`, `src/auth/store.ts`, `src/auth/device.ts` | OTP-only UI; hardcoded 30 s resend countdown; constant `deviceId = "customer-mobile-device"` |
| Admin Portal auth | `admin/src/features/auth/LoginPage.tsx` | **OTP-only UI** (does not yet call `POST /api/v1/auth/admin/login`) |
| Forwarded headers | Missing | `HttpContext.Connection.RemoteIpAddress` sees proxy IP behind ingress |
| Health readiness | `/health/ready` | Checks only `ReservationExpiryWorker` in Customer API; **does not check MySQL or Redis** |

**Key prior test baseline (2026-12-23, unchanged working tree):**
- `Dharma.Unit.Tests`: **923/923 passed** (includes uncommitted `QaOtpDeliveryProviderTests`)
- `Dharma.Architecture.Tests`: **46/46 passed**
- `Dharma.Integration.Tests` (DB-free auth): **11/11 passed**
- `Dharma.Admin.Api.Tests` (non-DB auth/policy): **9 passed, 1 failed** (`POST api/v1/auth/admin/login` missing from `AdminEndpointPolicyTests` allowlist — pre-existing from `58c4560`)
- Mobile Jest: **42/42 suites, 492/492 passed** (open-handle exit warning)
- Admin Portal `typecheck`, `lint`, `build`: **all exit 0**

---

## 3. QA-Only Implementation Review & Cleanup Proposal

All uncommitted changes and untracked files from the cancelled QA OTP / Azure QA direction were inspected. **Nothing was deleted or reverted during this read-only audit.**

| File / Path | Git State | Classification | Exact Future Action |
|---|---|---|---|
| `backend/src/Identity/Application/AuthContracts.cs` | Modified | **1. Retain / 2. Adapt** | Keep `IOtpCodeGenerator` / `SecureRandomOtpCodeGenerator` if needed for testing; remove QA-specific comments referencing fixed codes; evolve into production delivery contracts (§4). |
| `backend/src/Identity/Application/AuthService.cs` | Modified | **2. Adapt for production** | Refactor synchronous `IOtpProvider.SendAsync` call to enqueue into durable OTP outbox (`IOtpDeliveryOutbox`). Keep CSPRNG generation. |
| `backend/src/Identity/Infrastructure/AuthInfrastructure.cs` | Modified | **2. Adapt for production** | Replace `OtpDeliveryFactory.Create` QA wiring with production `OtpDeliveryRouter` + real channel/provider registrations + startup check forbidding `Development`/`Console` outside Dev/Test. |
| `backend/src/Identity/Infrastructure/QaOtpDeliveryProvider.cs` | Untracked | **3. Remove (keep `UnavailableOtpProvider`)** | Extract `UnavailableOtpProvider` to a production-named file (e.g., `OtpDeliveryInfrastructure.cs`); delete `QaOtpDeliveryProvider`, `QaOtpCodeGenerator`, `QaOtpOptions`, and `Qa` startup branch. |
| `backend/tests/Dharma.Unit.Tests/QaOtpDeliveryProviderTests.cs` | Untracked | **3. Remove / replace** | Replace with production startup-guard tests (confirming `Development` and any fixed-code provider are rejected outside Dev/Test) + outbox/router tests. |
| `backend/src/Dharma.Api/appsettings.QA.json` | Untracked | **3. Remove** | Delete; replace with production env-var / Key Vault config schema (no QA section). |
| `backend/src/Dharma.Admin.Api/appsettings.QA.json` | Untracked | **3. Remove** | Delete; replace with production env-var / Key Vault config schema. |
| `backend/Dockerfile.api` | Untracked | **1. Retain (adapt)** | Keep as base multi-stage .NET 8 Dockerfile; verify non-root, pinned digest/version, health probe binary or Container Apps HTTP probe. |
| `backend/Dockerfile.admin-api` | Untracked | **1. Retain (adapt)** | Same as `Dockerfile.api`. |
| `infra/azure/qa/main.bicep` | Untracked | **2. Adapt for production** | Refactor into `infra/azure/prod/` with HA MySQL, HA Managed Redis, OTP worker Container App, Front Door/WAF, private networking, no QA OTP parameters. |
| `infra/azure/qa/qa.bicepparam.example` | Untracked | **3. Remove** | Replace with `infra/azure/prod/prod.bicepparam.example` (no `enableQaOtp` or allowlist). |
| `mobile/app.config.js` | Untracked | **2. Adapt for production** | Remove `APP_ENV=qa` / `com.ravilad.dharmamobile.qa` branch; keep `com.ravilad.dharmamobile`, display name `Dharma`, HTTPS/non-local build validation, and blocked permissions. |
| `mobile/src/api/config.ts` | Modified | **2. Adapt for production** | Keep HTTPS/non-local guard for `production` (and `staging` if ever used); remove `isQaEnvironment()` / QA-specific copy. |
| `mobile/tests/api/config.test.ts` | Modified | **2. Adapt for production** | Update test cases from `qa` to `production` HTTPS/local-host rejection. |
| `mobile/src/features/qa/QaEnvironmentBanner.tsx` | Untracked | **3. Remove** | Delete QA banner component. |
| `mobile/app/_layout.tsx` | Modified | **2. Adapt for production** | Remove `<QaEnvironmentBanner />` import/mount; keep `<SafeAreaProvider>` if helpful/harmless (verify Android edge-to-edge behavior). |
| `mobile/scripts/build-qa-apk.ps1` | Untracked | **3. Remove / replace** | Replace with production AAB/APK build script using external upload keystore (never debug-signed for production). |
| `test-results/qa-otp-provider/`, `azure-qa-architecture/`, `android-qa-build/`, `azure-qa-readiness/` | Untracked | **4. Keep as historical evidence** | Preserve per audit rules (do not delete prior reports). Mark as superseded by this report. |
| `stash@{1}: On feature/slice-1-authentication: hardcoded otp` | Git stash | **4. Leave untouched** | Never apply to production; do not delete without owner instruction. |

---

## 4. Final Provider-Independent OTP Architecture

```text
Mobile App / Admin Portal
        │  POST /api/v1/auth/request-otp { phoneNumber, deviceId, channel }
        ▼
AuthController (thin; extracts trusted client IP & correlation ID)
        │
        ▼
OtpChallengeService (or AuthService + IOtpChallengeService)
  - Country allowlist (+91) & strict ASCII E.164 normalization
  - Layered Redis rate limits (IP → IP+Phone → Phone → Daily/Global budget)
  - CSPRNG 6-digit OTP generation + PBKDF2-SHA256 hash
  - Supersede prior challenge, persist challenge + encrypted outbox row in ONE MySQL transaction
  - Immediate uniform 202 Accepted (never waits on external provider!)
        │
        ▼ (MySQL durable table: otp_delivery_outbox)
OTP Delivery Worker (Azure Container Apps worker host / BackgroundService)
  - Claims due rows with atomic lease (FOR UPDATE SKIP LOCKED / lease token)
  - Checks challenge still Sent & > 60 s remaining validity
  - Decrypts short-lived OTP payload via envelope encryption (Key Vault KEK)
  - Calls IOtpDeliveryRouter
        │
        ▼
OtpDeliveryRouter
  - Resolves channel (WhatsApp | Sms) & configured active provider
  - Enforces global daily/monthly spending guard
        │
        ├──► IWhatsAppOtpProvider (channel adapter)
        │       ├── Msg91WhatsAppOtpProvider
        │       └── MetaCloudWhatsAppOtpProvider
        └──► ISmsOtpProvider (channel adapter)
                ├── Msg91SmsOtpProvider
                ├── ExotelSmsOtpProvider (optional alternative)
                └── AwsEndUserMessagingSmsProvider (optional alternative)
        │
        ▼
Delivery Status Handler (IOtpDeliveryStatusHandler)
  - Receives verified webhook callbacks / polling updates
  - Updates delivery telemetry ONLY (never alters OTP verification state!)
```

### Recommended Minimal Interfaces (Following Dharma Conventions)

Avoid over-abstracting; keep interfaces small and cohesive in `Identity/Application/`:

| Interface | Responsibility |
|---|---|
| `IOtpChallengeService` (or kept inside `IAuthService`) | Request, verify, channel-switch, expiry, single-use, attempt lockout, audit |
| `IOtpDeliveryOutbox` | Enqueue encrypted dispatch job in caller's DB transaction; claim batch; mark `Accepted`/`Failed`/`Expired`/`Cancelled` |
| `IOtpDeliveryRouter` | Routes `OtpDeliveryRequest(DeliveryId, Channel, DestinationPhone, OtpCode, TemplateKey, ExpiresAtUtc)` to configured channel adapter |
| `IOtpDeliveryProvider` | `OtpDeliveryChannel Channel { get; }`, `string ProviderName { get; }`, `Task<OtpDeliveryResult> SendAsync(...)` |
| `ISmsOtpProvider` / `IWhatsAppOtpProvider` | Marker/specialized extensions of `IOtpDeliveryProvider` for strongly typed DI and channel configuration |
| `IOtpDeliveryStatusHandler` | Processes verified provider webhook events idempotently (`ProviderName`, `ProviderMessageId`, `Status`, `OccurredAtUtc`) |

**Core separation rules:**
- `Identity/Application` has **zero** dependency on MSG91, Meta, Exotel, AWS, or Azure SDKs.
- Switching providers requires **only** configuration change + adapter registration — zero changes to `AuthService` or controllers.
- **No fixed OTP code** anywhere in production, staging, or default code paths.

### Customer Channel Selection UX (Mobile)

- Login screen offers an explicit selector: **WhatsApp** or **SMS** (default TBD by product owner — see §17).
- **Never** send the same OTP on both channels simultaneously by default.
- **Channel switch / resend behavior:**
  - Switching channel after the cooldown calls `POST /api/v1/auth/request-otp` with the selected `channel`.
  - Backend **supersedes** the previous challenge and cancels any unsent queued outbox row for the superseded challenge inside the same DB transaction — guaranteeing **at most one active valid OTP** per phone.
  - Client sends an `Idempotency-Key` header on `request-otp` so mobile network retries return the existing accepted response without double-sending or double-charging.
  - UI displays **server-provided** `resendAvailableAtUtc` / `Retry-After` (fixing current hardcoded 30 s timer).
  - UI clearly distinguishes *“Code requested / sending”* from *“Verified”* — provider delivery status never grants access.
- **Recommended default channel (pending approval):** **SMS** as default if maximum reachability (feature phones, non-WhatsApp users, rural India) matters most; **WhatsApp** as default if lower unit cost (₹0.115 vs ₹0.20–₹0.25) and faster smartphone delivery matter most — with a clear one-tap *“Try SMS instead”* / *“Try WhatsApp instead”* button after cooldown.

---

## 5. SMS & WhatsApp Adapter Design

### 5.1 SMS Adapter (`ISmsOtpProvider`)

| Provider | API Shape | DLT Fields Required | Auth | Message Ref | Timeout / Retry |
|---|---|---|---|---|---|
| **MSG91 SMS** | SendOTP / Flow v5 (`POST /api/v5/otp` or `/api/v5/flow`) with custom `otp` parameter | Sender ID, DLT `template_id` (mapped to PE/TM chain in MSG91 dashboard) | `authkey` header (from Key Vault) | `request_id` | 3 s connect / 5 s total; retry once **only** on pre-connect failure (never on timeout) |
| Exotel SMS (alt) | REST SMS API | Entity ID, Header, Template ID | API key + token (Basic) | `Sid` | Same |
| AWS End User Messaging (alt) | SDK (`PinpointSMSVoiceV2`) | Entity ID, Header, Template ID | IAM role (requires cross-cloud AWS credentials from Azure — **extra complexity**) | `MessageId` | Same |

### 5.2 WhatsApp Adapter (`IWhatsAppOtpProvider`)

| Provider | API Shape | Template Requirements | Auth | Message Ref | Webhook Verification |
|---|---|---|---|---|---|
| **MSG91 WhatsApp** | `POST /api/v5/whatsapp/whatsapp-outbound-message/bulk/` with approved `authentication` template and `{{1}}` OTP param | Pre-approved Meta Authentication template + registered WhatsApp Business number | `authkey` header (from Key Vault) | `request_id` / message ID | Shared secret / IP allowlist + strict `requestId` ledger validation (MSG91 public docs do not document HMAC signing — **verify with MSG91 support!**) |
| **Meta Cloud API (Direct)** | `POST https://graph.facebook.com/vXX.0/{phone_number_id}/messages` (`type: template`, `category: authentication`) | Pre-approved Meta Authentication template (optional copy-code / one-tap button for Android) | Permanent System User token (Key Vault) | `messages[0].id` (`wamid.*`) | **Strong:** `X-Hub-Signature-256` HMAC-SHA256 verified using Meta App Secret |

**Common adapter safety rules:**
- Never log raw HTTP request/response bodies, `authkey`, Bearer tokens, OTP codes, or full phone numbers.
- On exception, return `OtpDeliveryResult.Unknown(SafeErrorCode, ElapsedMs)` — never bubble raw vendor exception messages into logs or API responses.
- Strip/reject Unicode digits before calling any provider.

---

## 6. Durable Outbox, OTP Secrecy & Background Worker Design

### 6.1 Outbox Table Schema (`otp_delivery_outbox`) — Proposed

| Column | Type | Purpose |
|---|---|---|
| `Id` | `char(36)` PK | Unique delivery ID (1 per attempt; idempotency reference) |
| `ChallengeId` | `char(36)` FK (`RESTRICT`) | Links to `otp_challenges.Id` |
| `Channel` | `varchar(16)` | `sms` or `whatsapp` |
| `Provider` | `varchar(32)` | Assigned at dispatch (`msg91-sms`, `msg91-wa`, `meta-wa`, etc.) |
| `EncryptedPayload` | `varbinary(1024)` NULL | Short-lived AEAD-encrypted `{ phone, otp }` — **wiped to `NULL` immediately after terminal state (`Accepted`, `Failed`, `Expired`, `Cancelled`) or expiry!** |
| `WrappedDek` | `varbinary(512)` NULL | Per-row Data Encryption Key wrapped by Key Vault KEK (or rotated app keyring) |
| `KeyId` | `varchar(64)` NULL | Encryption key version for rotation |
| `Status` | `varchar(24)` | `Pending`, `Processing`, `Accepted`, `Delivered`, `Failed`, `Unknown`, `Expired`, `Cancelled` |
| `AttemptCount` | `int` | Bounded retry counter |
| `NextAttemptAt` | `datetime(6)` | Lease/backoff scheduling |
| `LeaseOwner` / `LeaseUntil` | `varchar(64)` / `datetime(6)` | Multi-instance coordination |
| `ProviderMessageId` | `varchar(128)` NULL | External reference for webhook correlation |
| `LastErrorCode` | `varchar(64)` NULL | Safe non-PII code (`ConnectTimeout`, `Http429`, `Rejected`, `UnknownTimeout`) |
| `CreatedAt` / `UpdatedAt` / `ExpiresAt` | `datetime(6)` | Lifecycle and cleanup |

### 6.2 OTP Secrecy (Why Hash-Only Is Not Enough)

Because verification checks PBKDF2-SHA256 (`otp_challenges.CodeHash`), a background worker **cannot** reverse the hash to send the SMS/WhatsApp message.

| Option | Security | Ops Complexity | Recommendation |
|---|---|---|---|
| Plaintext OTP column in DB | **Unacceptable** (DB dump/backup leak exposes live codes) | Low | **Reject** |
| Symmetric key in env var only | Good if rotated; single key blast radius | Low | Acceptable only for V1 if Key Vault-backed |
| **Envelope encryption (AES-256-GCM DEK per row, wrapped by Azure Key Vault RSA/KEK via Managed Identity)** | **Strong** — Key Vault KEK never leaves HSM/Vault; DB dump alone cannot decrypt; payload wiped to `NULL` within seconds of dispatch | Medium (cache wrapped DEK or KEK unwrap per short TTL to avoid per-SMS Vault latency) | **Recommended** |

Additional secrecy controls:
- **Zero plaintext in backups/WAL long-term:** Immediately `UPDATE ... SET EncryptedPayload = NULL, WrappedDek = NULL` upon dispatch completion or expiry.
- **Purge job:** Delete outbox rows after short retention (e.g., 7–30 days for non-PII metadata, keeping aggregate metrics separately; `EncryptedPayload` already wiped within seconds/minutes).
- **Separate KEK rotation:** Track `KeyId` per row; old keys remain decrypt-only for 15 minutes (well past 5-minute OTP TTL).
- **No `DbContext` SQL parameter logging** in Production.

### 6.3 Background Worker Topology

| Option | Pros | Cons | Verdict |
|---|---|---|---|
| Hosted `BackgroundService` inside `Dharma.Api` | Fewer Azure deployments | Couples API scaling with worker; admin OTP still flows through shared DB (OK); cold-start scale-to-zero risk | Acceptable only if `minReplicas >= 1` |
| **Dedicated worker Container App (`ca-dharma-prod-worker`)** from same monolith image | Independent scaling & alerting, isolated outbound provider network/timeouts, zero API request contention, clean modular monolith (no microservices!) | Slight extra compute cost (~$6–$10/mo) | **Recommended for Production** |

**Worker reliability rules:**
- Poll/claim batch (e.g., 20 rows) using atomic MySQL `UPDATE` / `FOR UPDATE SKIP LOCKED` with a 30 s lease token — safe across multiple worker instances.
- **Expiry cutoff:** If `challenge.ExpiresAt - now < 60 s` OR `challenge.State != Sent`, mark `Expired`/`Cancelled`, wipe payload, and **do not send** (avoids paying for unusable OTPs).
- **Retry policy:** Max **1 retry** (backoff 2 s) **only** when the provider definitely did **not** accept the request (DNS failure, refused TCP connection, HTTP 429/503 explicit rejection).
- **Timeout / ambiguous response:** Mark `Unknown` and **do not retry** (prevents duplicate SMS/WhatsApp sends and double billing).
- **Poison messages:** After max attempts, move to `Failed` (dead-letter state), wipe payload, emit alert metric.

### 6.4 Five Distinct States (Never Conflated)

1. **Accepted by Dharma** — Challenge + outbox row persisted; HTTP `202` returned.
2. **Queued** — Waiting for worker lease (`Pending` / `Processing`).
3. **Submitted / Provider Accepted** — Provider API returned HTTP 2xx + `ProviderMessageId` (`Accepted`).
4. **Delivered** — Verified webhook reported handset/WhatsApp delivery (`Delivered`). *(SMS operator delivery reports are not 100% reliable; WhatsApp receipts are reliable.)*
5. **Verified by Customer** — Customer entered the matching OTP in `verify-otp`. **The only proof of successful authentication.**

### 6.5 Webhook Verification & Channel Switching / Fallback

- Webhook endpoint accepts HTTPS POST only on a dedicated route (e.g., `/api/v1/webhooks/otp/{provider}`), returns `200 OK` within 2 s (MSG91 times out at 8 s and retries up to 4 times per official docs).
- **Must verify authenticity:** HMAC-SHA256 signature (Meta `X-Hub-Signature-256`) or shared secret + IP allowlist + active `ProviderMessageId` lookup (MSG91). Reject unverified/forged payloads with `401`/`403` and audit without PII.
- **Idempotent updates:** Ignore duplicate or out-of-order status transitions (e.g., never regress `Delivered` back to `Accepted`). Never modify `otp_challenges.State`.
- **Fallback policy (V1 recommendation):** **Customer-driven manual switching only** (e.g., “Didn’t receive it on WhatsApp? Send via SMS” after cooldown). **Do NOT implement automatic dual-channel fallback in V1** — an ambiguous timeout could cause both WhatsApp and SMS to arrive, doubling cost and confusing users. Automatic fallback requires separate product-owner approval.

---

## 7. The Five P0 Security Blockers & Implementation Designs

| ID | Finding (Verified) | Required Solution | Measurable Acceptance Tests |
|---|---|---|---|
| **P0-1** | **OTP timing & account enumeration** — synchronous send caused 2.64 s (eligible admin) vs 2.01 s (other) in prior benchmark with 2.5 s mock provider | Move **all** OTP delivery (customer + admin) to the durable outbox. Perform equalized DB lookups/decoy work on Admin API. Return identical HTTP `202` body/headers/status without waiting on provider. Remove reliance on large artificial delay (keep small optional floor like 250–500 ms only if benchmarking shows residual jitter). Keep role eligibility check in `verify-otp`. | Run 50 requests each for eligible admin, customer, unknown, and inactive admin with mock provider delayed at 0.3 s, 2.5 s, and 5 s timeout: median delta < 50 ms, p95 delta < 100 ms, identical body/header keys, zero HTTP 500s. |
| **P0-2** | **Shared IP rate-limit false positives** — no `UseForwardedHeaders`; simulation blocked 25/30 users behind shared proxy | Configure `UseForwardedHeaders` trusting **only** Azure Front Door / Container Apps ingress proxy headers + verify secret origin header (`X-Origin-Verify`). Replace single 5/15m IP cap with layered Redis atomic Lua limits (§8). | 30 distinct simulated users behind one NAT/proxy IP all receive OTPs; spoofed `X-Forwarded-For` from untrusted IP is ignored. |
| **P0-3** | **Targeted phone-number lockout** — attacker blocks any victim (incl. admin) by sending 5 requests / 15 min even from a blocked IP | Check **IP** and **IP+Phone** limits **before** incrementing per-phone counter. Separate Redis key namespaces for Customer vs Admin hosts. Add progressive resend cooldown (30 s → 60 s → 120 s) instead of instant 15-min lockout from unauthenticated IP. Never permanently lock an account based on `request-otp`. | Blocked attacker IP sends 20 requests for victim phone: victim from a different IP still receives OTP immediately. Customer host spam cannot block Admin host. |
| **P0-4** | **No OTP spending cap** — unlimited global sending | Redis-backed atomic **daily & monthly global caps**, separate counters for **SMS** and **WhatsApp**, alert at 50% and 80%, hard stop or admin-override alert at 100%, balance monitoring (where vendor API exposes it), manual approval required to raise limits. | At 100% cap in automated test, new sends are refused (`503 otp_service_unavailable` on customer / audited alert on admin) and zero provider calls occur. |
| **P0-5** | **Unrestricted country support** — `PhoneNumber.TryCreate` allows any country code and Unicode digits | Central `OtpCountryPolicy` config (`AllowedCountryCodes: ["+91"]`). Strict **ASCII** digit normalization + E.164 validation (`+91[6-9]\d{9}` for Indian mobile numbers). Applied server-side across **both** SMS and WhatsApp. Extensible list for future countries. | Foreign numbers (`+1...`, `+44...`) and Unicode-digit lookalikes (`+९१...`) return `422 validation_error` on both hosts and both channels; zero outbox rows created. |

*Additional P1 fixes to bundle in the same security milestone:*
- Atomic Redis Lua script (`INCR` + conditional `EXPIRE` in one round trip) in `RedisAuthRateLimiter.cs`.
- Replace plain phone numbers in Redis keys with HMAC-SHA256 keyed hash (`Authentication:PhoneHashKey`).
- Startup check refusing `DevelopmentOtpProvider` outside `Development`/`Test`.
- Fix `AuthService.cs:261-266` so time-expired challenges in `Sent` state return `otp_expired` instead of `otp_attempts_exceeded`.
- Replace constant mobile `deviceId` with per-install UUID in SecureStore.
- Add `otp:verify` per-phone limit (in addition to phone+IP) and conditional update/row-version check on `otp_challenges`.
- Fix `TD-1`: cache MySQL `ServerVersion` safely (or configure explicit `8.4.x`) instead of `ServerVersion.AutoDetect` per `DbContext`.

---

## 8. Proposed Rate-Limit & Spending-Control Policy (Pending Approval)

> Values below are **recommendations, not approved settings**. Tune with live telemetry after launch.

### 8.1 Layered Rate Limits (Redis Atomic Lua)

| Layer (Checked in Order) | Proposed Limit | Window | Scope | Notes |
|---|---:|---|---|---|
| 1. Global channel budget | See §8.2 | 24 h / 30 d | Per channel | Hard cap against runaway bill / SMS pumping |
| 2. IP outer limit (Customer) | 30 requests | 15 min | Per host, IPv6 `/64` | Accommodates families, offices, carrier-grade NAT |
| 3. IP outer limit (Admin) | 10 requests | 15 min | Admin host only | Small staff footprint |
| 4. Phone + IP pair | 3 requests | 15 min | Per host | Stops one IP draining a victim's quota |
| 5. Phone burst (sent codes) | 5 codes | 15 min | Per host | Incremented **only** after layers 2–4 pass |
| 6. Phone daily | 10 codes | 24 h | Per host | Anti-OTP-bombing ceiling |
| 7. Resend cooldown | 30 s → 60 s → 120 s | Progressive | Per phone + challenge chain | Prevents spam retries while waiting for delivery |
| 8. Attempts per OTP code | 5 wrong attempts | Per challenge | Unchanged | Locks that challenge only |
| 9. Verify per IP | 60 attempts | 15 min | Per host | Limits distributed guessing |
| 10. Verify per phone (any IP) | 15 attempts | 15 min | Per host | Closes IP-rotation brute force |
| 11. Refresh per IP | 120 requests | 15 min | Per host | Imperceptible to legitimate users |

### 8.2 Initial Spending Guardrails (Illustrative — Owner Input Required)

| Control | Conservative Launch Option | Growth Option | Action at Threshold |
|---|---|---|---|
| Daily SMS cap | 100 SMS/day (~₹25–₹30/day) | 500 SMS/day (~₹125–₹150/day) | Alert 50% / 80%; stop & page at 100% |
| Monthly SMS cap | 2,000 SMS/mo (~₹500–₹590 incl. GST) | 10,000 SMS/mo (~₹2,500–₹2,950 incl. GST) | Alert 50% / 80%; manual approval to raise |
| Daily WhatsApp cap | 200 WA/day (~₹23/day) | 1,000 WA/day (~₹115/day) | Alert 50% / 80%; stop & page at 100% |
| Monthly WhatsApp cap | 5,000 WA/mo (~₹1,269 incl. GST via MSG91) | 25,000 WA/mo (~₹3,983 incl. GST via MSG91) | Alert 50% / 80%; manual approval to raise |
| Provider balance alert | Low-balance alert at 25% remaining prepaid credits | Same | Manual top-up approval (no auto-recharge initially) |

---

## 9. Provider Comparison & Current Pricing (**Official**, Dec 2026)

### 9.1 Feature Comparison

| Criterion | MSG91 SMS | MSG91 WhatsApp | Direct Meta WA Cloud API | Exotel SMS | AWS End User Messaging SMS |
|---|---|---|---|---|---|
| Send our own OTP | **Yes** | **Yes** (`{{1}}` template) | **Yes** | **Yes** | **Yes** |
| India local route / DLT | Yes (PE/TM chain) | N/A (Meta template) | N/A (Meta template) | Yes (PE/TM chain) | Yes (Mumbai/Hyderabad; heavier setup) |
| Platform / subscription fee | ₹0 (OTP widget free with custom DLT) | **₹500/mo per WA number** (first 2 months free) | **₹0** | Base plans apply (quote / bundled) | ₹0 sender ID fee |
| Published India unit rate (excl. 18% GST) | ₹0.25 (5k) → ₹0.20 (~16.5k+) → ₹0.18–₹0.13 at volume | **₹0.115 / delivered** (Meta pass-through, 0% markup) | **₹0.115 / delivered** | ~₹0.18–₹0.25+ quote + ~₹0.025 DLT pass-through | **USD 0.004 (~₹0.371)** local route |
| Billed on | Submitted / delivered+failed *(verify exact slab terms)* | **Delivered only** | **Delivered only** | Submitted (incl. DLT fee) | Submitted |
| Auth method | `authkey` header | `authkey` header | Permanent System User token | API key + token | IAM role (awkward from Azure) |
| Webhook signature | Verify with MSG91 (docs mention secret/IP + `requestId`, no HMAC confirmed) | Same | **HMAC-SHA256 (`X-Hub-Signature-256`)** | Verify | SNS/Firehose inside AWS |
| Webhook retries | Up to 4× (8 s timeout) | Same | Meta exponential retry | Yes | Inside AWS |
| Pricing type | Published tiers | Published (Meta + ₹500/mo) | Published (Meta) | Mostly quote-based | Published |

*Note: Azure Communication Services (ACS) native SMS does **not** support India directly (partner-only via Messaging Connect / Infobip), and Plivo lists domestic India SMS as unsupported.*

### 9.2 Illustrative Monthly Cost (INR, Incl. 18% GST)

*Assumptions: MSG91 SMS at published ₹0.25/SMS below ~16.5k volume and ₹0.20/SMS at 25k; MSG91 WA includes ₹500/mo platform fee (after 2-month free intro); AWS converted at ₹92.7/USD (tax treatment unstated in AWS file).*

| Scenario | 1,000 OTPs | 5,000 OTPs | 10,000 OTPs | 25,000 OTPs |
|---|---:|---:|---:|---:|
| **SMS only — MSG91** | ₹295 usage *(min pack ~₹1,475 for 5k)* | ₹1,475 | ₹2,950 | ₹5,900 |
| **SMS only — AWS (excl. tax)** | ~₹371 | ~₹1,854 | ~₹3,708 | ~₹9,270 |
| **WA only — MSG91** *(incl. ₹500 fee)* | ₹726 *(₹136 in first 2 mo)* | ₹1,269 | ₹1,947 | ₹3,983 |
| **WA only — Direct Meta** *(₹0 fee)* | ₹136 | ₹679 | ₹1,357 | ₹3,393 |
| **Mixed 70% WA / 30% SMS — MSG91 both** | ₹773 | ₹1,507 | ₹2,425 | ₹5,177 |
| **Mixed 70% WA (Direct Meta) / 30% SMS (MSG91)** | ₹183 | ₹917 | ₹1,835 | ₹4,587 |

### 9.3 Provider Recommendation (Pending Approval)

1. **Recommended SMS provider:** **MSG91 SMS** (best published India pricing, custom OTP support, DLT PE-TM support, no AWS cross-cloud friction from Azure).
2. **Recommended WhatsApp provider:** **MSG91 WhatsApp** for fastest single-vendor launch (₹500/mo fee buys unified dashboard/billing), **or Direct Meta Cloud API** if zero platform fee, HMAC-signed webhooks, and multi-vendor resilience justify slightly more initial integration work.
3. **Single vs dual provider risk:** Using MSG91 for both channels is simplest operationally, **but** creates one correlated vendor outage/billing suspension risk. Because the architecture uses `IOtpDeliveryRouter` + independent `ISmsOtpProvider` / `IWhatsAppOtpProvider` adapters, Dharma can add Direct Meta or Exotel later without touching authentication logic.
4. **Alternatives:** **Exotel** as future SMS failover/redundancy provider (strong delivery-code granularity); **AWS End User Messaging** is generally not justified now that Dharma is deployed on Azure.
5. **Delivery trial before committing:** Send ~100 test OTPs across Jio, Airtel, Vi, and BSNL after onboarding (pass mark: ≥95% delivered within 10 s).

---

## 10. WhatsApp / Meta Onboarding & 2,000-Limit Verification (**Official**)

Because the product owner does **not** yet have a Meta Business Portfolio, these steps are on the critical path:

1. **Create Meta Business Portfolio** (Business Manager) using legal entity details (same legal name/address as PAN/GST/incorporation documents).
2. **Complete Meta Business Verification** in Security Center (or partner-led via BSP).
3. **Verify the 2,000 daily conversation scaling rule (**Official**, Meta for Developers):**
   - A new portfolio starts at **250 unique WhatsApp user numbers per rolling 24-hour period** (portfolio-level shared limit, not per-number).
   - Reaching the **2,000 unique contacts/24h tier** requires completing **one** of three official scaling paths:
     1. **Meta Business Verification**, **or**
     2. **Partner-led business verification** through a registered BSP (such as MSG91), **or**
     3. **Quality Messaging Path:** deliver **2,000 business-initiated messages** to unique users in a rolling 30-day window with a **High** quality rating.
   - **Important:** Reaching the 2,000 tier also unlocks **Authentication template eligibility** (verified prerequisite in Meta/BSP documentation), display-name rendering, up to 20 phone numbers, and automatic scaling (10k → 100k → Unlimited) when sending >50% of current limit over 7 days at High quality.
   - *Correction/nuance from prior audit:* The 2,000 threshold is a **tier unlocked by verification OR 2,000 delivered messages** — not an upfront barrier blocking a verified business.
4. **WhatsApp Business Account (WABA) & dedicated phone number** (must not already be active on standard WhatsApp/WhatsApp Business app).
5. **Display name approval** (must match Dharma’s legal/brand identity).
6. **Authentication template creation & approval** (exact Meta Authentication category; consider Android one-tap / copy-code button; note Indian domestic ₹0.115 rate applies only to India-based businesses sending to `+91` — *Authentication-International* is far higher at ~₹2.49).
7. **Credentials & webhook:** Permanent System User token + App Secret (Direct Meta) or MSG91 `authkey` + integrated number + template namespace/name.

*What can start before provider selection:* Legal document gathering, Meta Business Portfolio creation, and Meta Business Verification.

---

## 11. Indian DLT Compliance Requirements (**Official**, Dec 2026)

Per TRAI’s **TCCCPR** framework (incl. Second Amendment Feb 2025, variable-tagging direction Nov 2025, and **Third Amendment dated 18 September 2026**):

1. **Principal Entity (PE) registration** on an operator DLT portal (e.g., Jio, Airtel, BSNL, Vilpower/Videocon) — requires business PAN, GSTIN/incorporation proof, authorised signatory, and letter of authorisation. Confirm fee/renewal terms (e.g., BSNL lists ₹5,000 non-refundable; allow >72 h review time).
2. **Sender Header registration** (6 alphabetic characters; suffix added automatically by DLT/operators).
3. **CRITICAL — Service (`-S`) vs Transactional (`-T`) classification (September 2026 Third Amendment):**
   - `-T` (Transactional) is restricted to **banking/core financial transactions**.
   - **Non-bank app login and 2FA OTPs are classified as `Service` (`-S`) messages.**
   - Register Dharma’s login OTP template under **Service**, **not** Transactional — wrong-category templates face blacklisting and header suspension within hours.
   - *Ask the DLT operator in writing to confirm first-time sign-up OTPs are accepted under the Service template wording.*
4. **Variable tagging (Nov 2025 direction):** Use `#numeric#` for the 6-digit OTP (no unapproved links). Example text (not registered):
   > `Your Dharma sign-in code is #numeric#. It is valid for 5 minutes. Do not share it with anyone.`
5. **PE–TM Chain linking (mandatory since Dec 2024):** Bind Dharma’s PE ID to the chosen SMS provider’s Telemarketer ID chain on the DLT portal before any live traffic.

*Technical summary only — not legal advice.*

---

## 12. Azure Production Architecture

### 12.1 Production Component Topology

```text
   Android App (com.ravilad.dharmamobile)         Admin Portal (Static Web Apps)
                    │                                          │
                    └─────────────── HTTPS / TLS 1.2+ ─────────┘
                                         │
                        Azure Front Door Standard (+ Custom WAF)
                     (api.<domain> & admin.<domain>, X-Origin-Verify)
                                         │
                 ┌───────────────────────┴───────────────────────┐
                 │           VNet (Private Networking)           │
                 │                                               │
                 │  Container App: ca-dharma-prod-api            │
                 │  Container App: ca-dharma-prod-admin-api      │
                 │  Container App: ca-dharma-prod-worker (OTP)   │
                 │           │            │           │          │
                 │   MySQL Flexible   Managed Redis   Blob       │
                 │   Server 8.4 (HA)   (Balanced HA)  (Private)  │
                 │   [No Public IP]   [Private/TLS]   [MI RBAC]  │
                 └───────────────────────────────────────────────┘
                   ▲                ▲                 ▲
        ACR (Standard/Basic)  Key Vault (RBAC)  Log Analytics + App Insights
```

### 12.2 Component Decisions vs Cancelled QA Design

| Component | QA Plan (Cancelled) | **Production Target** |
|---|---|---|
| Customer API | `minReplicas: 0`, 0.25 vCPU | Container Apps Consumption, `minReplicas: 1` (recommended 2 across zones), 0.5 vCPU / 1 GiB |
| Admin API | `minReplicas: 0`, 0.25 vCPU | Container Apps Consumption, `minReplicas: 1`, 0.25–0.5 vCPU / 0.5–1 GiB |
| OTP Worker | None (inside API) | Dedicated Container App `ca-dharma-prod-worker` (same image, worker mode, `minReplicas: 1`, outbound HTTPS to MSG91/Meta) |
| MySQL | `Standard_B1ms`, no HA | **MySQL Flexible Server 8.4, General Purpose `Standard_D2ds_v4` / `D2ads_v5`, Zone-Redundant HA**, 64 GiB+, automated backup (14–35 days), private VNet + Private DNS, TLS 1.2+ |
| Redis | `Balanced_B0`, single node | **Azure Managed Redis `Balanced_B1` HA (2 nodes)** minimum or **`Balanced_B3` HA (2 nodes)** recommended (do **NOT** use single-node `B0` in production!) |
| Storage | `Standard_LRS`, private | `Standard_ZRS` (or `GRS`), Hot, TLS 1.2+, `allowBlobPublicAccess: false`, `allowSharedKeyAccess: false`, Managed Identity RBAC |
| Secrets | Key Vault Standard | Key Vault Standard (RBAC + purge protection ON + 90-day soft delete + private endpoint optional) |
| Container Registry | `Basic` | `Standard` recommended (100 GB, higher throughput) or `Basic` (10 GB) at launch |
| Admin Portal | Static Web Apps `Free` | **Static Web Apps `Standard`** ($9/mo, SLA, custom auth/edge) serving `admin/` SPA over HTTPS (same-origin `/api/*` via Front Door eliminates CORS) |
| Edge / HTTPS / WAF | Direct Container Apps ingress | **Azure Front Door Standard** ($35/mo + custom WAF rate-limit rules on `/api/v1/auth/*` + `X-Origin-Verify` header) — *Premium ($330/mo) only if managed WAF rule sets are required* |
| Monitoring | 30-day logs, 1 GB/day cap | Log Analytics (90-day customer / 365-day admin retention) + Application Insights + Action Groups/alerts |

### 12.3 Network Security
- MySQL & Redis **never** exposed to public internet (delegated subnet + Private DNS / Private Endpoint).
- Container Apps ingress restricted to accept requests with valid `X-Origin-Verify` from Front Door.
- Webhook route (`/api/v1/webhooks/otp/*`) exposed over HTTPS with signature verification + strict WAF rule.
- Outbound egress via HTTPS (443) only to approved messaging endpoints (MSG91 / Meta).
- No wildcard firewall rules (`0.0.0.0/0` DB rules strictly forbidden).

### 12.4 Region Comparison (India)

| Region | Container Apps | MySQL Flex 8.4 Zone-Redundant HA | Managed Redis HA | Blob / KV / ACR | Recommendation |
|---|---|---|---|---|---|
| **Central India (Pune)** | Yes | Yes *(verify GP D2 capacity at deploy time)* | Yes | Yes | **Primary recommended** (broadest SKU support, Availability Zones, lowest West/Central India latency) |
| South India (Chennai) | Yes | Limited / verify Zone-Redundant HA SKUs | Supported; verify exact SKU | Yes | Fallback if Central India hits capacity |
| India South Central (Hyderabad) | Verify all SKUs | Yes | Verify | Verify | Expansion region; verify subscription access first |

*Static Web Apps edge hosting uses Microsoft’s global/regional edge locations (e.g., `eastasia`), independent of backend compute region.*

### 12.5 Azure Subscription Audit Requirements (Run in Azure Cloud Shell)

Local Windows machine does **not** have Azure CLI installed. Run these **read-only** commands in **Azure Cloud Shell** (never print tokens/secrets):

```bash
az account show --query "{name:name,id:id,state:state,tenantId:tenantId}" -o table
az group list --query "[].{name:name,location:location}" -o table
az resource list --query "[].{name:name,type:type,location:location,rg:resourceGroup}" -o table
az provider list --query "[?registrationState=='Registered'].namespace" -o tsv | sort
az mysql flexible-server list-skus --location centralindia --query "[?contains(name,'Standard_D2')].name" -o table
az vm list-usage --location centralindia -o table
```

Verify providers needed before deployment: `Microsoft.App`, `Microsoft.DBforMySQL`, `Microsoft.Cache`, `Microsoft.ContainerRegistry`, `Microsoft.KeyVault`, `Microsoft.Storage`, `Microsoft.Network`, `Microsoft.Cdn` (Front Door), `Microsoft.OperationalInsights`, `Microsoft.Insights`, `Microsoft.Web`.

### 12.6 Proposed Production IaC Structure (Review Plan Only)

```text
dharma/infra/azure/prod/
  main.bicep
  prod.bicepparam.example
  modules/
    network.bicep
    monitoring.bicep
    keyvault.bicep
    data-mysql-ha.bicep
    data-redis-ha.bicep
    storage.bicep
    acr.bicep
    container-apps.bicep       # Customer API, Admin API, OTP Worker
    frontdoor.bicep            # TLS, custom WAF rate rules, X-Origin-Verify
    static-web-app.bicep       # Admin Portal
```

---

## 13. Azure Production Monthly Cost Estimate (**Estimate**, Dec 2026)

Exchange rate: **USD 1 ≈ ₹92.7** (GST = **18%** on Indian billing). Exact figures must be confirmed in the Azure Pricing Calculator for your specific subscription/agreement before approval.

| Service | Minimum Production | Recommended Production | Idle Billing? |
|---|---:|---:|---|
| Container Apps: Customer API (Consumption; 1–2 warm 0.5 vCPU / 1 GiB) | ~$15 – $30 | ~$30 – $55 | Yes (warm min replicas at idle rate) |
| Container Apps: Admin API (1 warm 0.25–0.5 vCPU) | ~$6 – $12 | ~$12 – $22 | Yes |
| Container Apps: OTP Worker (1 warm 0.25 vCPU) | ~$6 – $10 | ~$10 – $18 | Yes |
| MySQL Flex 8.4 Zone-Redundant HA (`D2ds_v4`/`D2ads_v5`, 2× nodes + storage/backup) | ~$310 – $385 | ~$330 – $410 | **Yes (largest driver)** |
| Azure Managed Redis HA (2 nodes: `B1` min / `B3` rec) | ~$51 | ~$105 | **Yes** |
| Azure Container Registry (`Basic` min / `Standard` rec) | ~$5 | ~$20 | Yes |
| Azure Blob Storage (`Standard_ZRS`, Hot, 10–50 GB) | ~$0.50 – $2 | ~$2 – $5 | Storage only |
| Azure Key Vault (Standard) | ~$0.10 – $1 | ~$1 – $3 | Negligible |
| Azure Static Web Apps (`Free` min / `Standard` rec) | $0 | $9 | Std: yes |
| Azure Front Door `Standard` + custom WAF *(Premium adds +~$295)* | ~$36 – $45 | ~$40 – $60 | **Yes ($35 base)** |
| Log Analytics + App Insights (beyond 5 GB free grant) | ~$12 – $35 | ~$25 – $55 | Usage-based |
| Private DNS, VNet/egress, backup overflow | ~$5 – $15 | ~$10 – $25 | Partial |
| **Subtotal (excl. GST)** | **~$447 – $587** | **~$594 – $787** | |
| **Approx. INR / month (excl. GST)** | **~₹41,400 – ₹54,400** | **~₹55,100 – ₹73,000** | |
| **Approx. INR / month (incl. 18% GST)** | **~₹48,900 – ₹64,200** | **~₹65,000 – ₹86,100** | |

*Cost notes:*
- **OTP delivery charges (§9.2)** are separate and variable.
- **No Reservations or Savings Plans** assumed for initial launch; after 3–6 months of stable traffic, 1-year Reservations on MySQL + Redis typically save ~35%.
- **Lower-cost alternative for very early beta:** Burstable `Standard_B2s` HA on MySQL would reduce the MySQL bill substantially vs GP `D2ds_v4/v5`, at the trade-off of burst CPU credit throttling under sustained load (owner decision required).
- **Front Door Premium** (+~$295/mo / +₹27,350 excl. GST) is needed only if Microsoft-managed WAF rule sets are mandated.

---

## 14. Production Database Migration & Runtime Grants Plan

### 14.1 Complete Migration Inventory (20 Migrations on Branch)

Per project records, **14 migrations** were last verified on Development on **2026-12-16** (not re-queried in this read-only audit). **6 migrations** are pending relative to that record.

| # | Migration | Status vs Dev Record | Key Operations / Notes | Risk |
|---|---|---|---|---|
| 1 | `20260910110046_InitialFoundation` | Applied | `outbox_messages`, `inbox_messages` | Low |
| 2 | `20260910150149_IdentityFoundation` | Applied | `users`, `otp_challenges`, `sessions`, `refresh_token_nodes` | Low |
| 3 | `20260910200000_IdentityCustomerAndAudit` | Applied | `roles`, `user_roles`, `customer_profiles`, `auth_audit_events` (hand-written, no `.Designer.cs`) | Low |
| 4 | `20260914060320_AddPoojaSamagriCatalog` | Applied | `pooja_shops`, `product_categories`, `products` | Low |
| 5 | `20260914083949_AddShoppingCart` | Applied | `carts`, `cart_items` | Low |
| 6 | `20260914182002_AddOrderPersistence` | Applied | `orders`, `order_items`, `order_addresses`, `order_status_history` | Low |
| 7 | `20260914184510_AddCustomerAddresses` | Applied | `customer_addresses` | Low |
| 8 | `20260914192252_AddOrderIdempotency` | Applied | `order_idempotency_records` | Low |
| 9 | `20260915085227_AddCustomerOrderHistoryIndex` | Applied | Index on order history | Low |
| 10 | `20260924165458_AddPanditDiscovery` | Applied | `pandits`, `pandit_services` | Low |
| 11 | `20261016133614_AddBookingSlots` | Applied | `booking_slots` | Low |
| 12 | `20261214085603_AddAdminAuditEvents` | Applied | `admin_audit_events` | Low |
| 13 | `20261214094716_AddProductApprovalStatus` | Applied | `products.ApprovalStatus` | Low |
| 14 | `20261214144613_AddShopOperatingModel` | Applied | `pooja_shops` operating model + CHECK constraint (corrected R4) | Medium |
| 15 | `20261216070847_AddInventoryItemsAndMovements` | **Pending** | Creates `inventory_items`, `inventory_movements` + indexes | Low (new tables) |
| 16 | `20261216144726_AddInventoryStockCounts` | **Pending** | Creates `inventory_stock_counts` + indexes | Low (new table) |
| 17 | `20261218195916_AddOrderActions` | **Pending** | Adds `orders.Version`, creates `order_action_requests` + CHECK; `Down()` guarded by `MigrationGuard` | Medium (`orders` alter) |
| 18 | `20261219050736_AddInventoryReservations` | **Pending** | `MigrationGuard` pre-check; adds `orders` cols/CHECK, creates `inventory_reservations`, alters `inventory_movements` + CHECKs | High (schema + checks) |
| 19 | `20261221114921_AddDeliverOrderAction` | **Pending** | Widens CHECK constraint for `deliver` action; `Down()` guarded by `MigrationGuard` | Medium (CHECK alter) |
| 20 | `20261222053057_AddAdminPasswordCredentials` | **Pending** | Creates `admin_password_credentials` (FK `ON DELETE RESTRICT` → `users`) + unique `NormalizedUsername` | Low (new table) |
| *(Future)* | `AddOtpDeliveryOutbox` (to be designed) | Not created | Creates `otp_delivery_outbox` + optional `otp_challenges` row version / encrypted payload columns | Medium (Step 1) |

### 14.2 Safe Production Migration Procedure
1. **Never auto-migrate on startup** (`Dharma.Api` migrates only in `Development`; keep it disabled in `Production`).
2. Take an **on-demand MySQL backup / snapshot** before any migration run.
3. Generate and peer-review idempotent SQL (`dotnet ef migrations script --idempotent`).
4. Rehearse full 20-migration + `runtime-user-grants.sql` sequence on a **disposable Azure MySQL 8.4 rehearsal database** (note: `scripts/db/runtime-user-grants.sql` was tested on Linux `mysql:8.4` and explicitly states managed services are untested — run `RuntimeGrantsMySqlTests` against Azure MySQL 8.4 before go-live!).
5. Execute EF Core migration bundle as a one-off job using dedicated DDL account `dharma_prod_migrator`.
6. Apply `CALL dharma_grant_runtime_privileges(...)` for **both** least-privilege runtime accounts (`dharma_prod_api`, `dharma_prod_admin`) — append-only tables keep `SELECT`/`INSERT` only, `__EFMigrationsHistory` stays `SELECT` only, zero DDL.
   - Note: `otp_delivery_outbox` needs `SELECT`/`INSERT`/`UPDATE` (to wipe `EncryptedPayload` and transition status), **not** `DELETE` if purged by a separate retention job.
7. Run `bootstrap-admin` once, then provision password credentials via `admin-credentials`.
8. Roll forward on failure (do **not** run destructive `Down()` migrations on populated data; `MigrationGuard` enforces this for Stages A/B/deliver).

---

## 15. Other Production Components

### 15.1 Product Image Storage (`IProductImageStorage`)
- **Verified code (`ProductImages.cs`):** Already cleanly abstracted by storage key (`products/{productId}/{guid}.{jpg|png|webp}`). `products.ImageUrl` holds the **key**, never a physical path or cloud URL. Bytes are validated by magic bytes (JPEG/PNG/WebP, max 5 MB).
- **Gap:** Only `UnavailableProductImageStorage` and `LocalProductImageStorage` exist.
- **Production design:** Add `AzureBlobProductImageStorage : IProductImageStorage` using `Azure.Storage.Blobs` + `DefaultAzureCredential` (Managed Identity, `allowSharedKeyAccess: false`, `allowBlobPublicAccess: false`). Keep API-proxied delivery with `Cache-Control` / ETag / version query (`?v=<key-guid>`). Consider Microsoft Defender for Storage malware scanning before enabling shop-owner uploads broadly.

### 15.2 Admin Username/Password & OTP Status
- Backend password login is **implemented** (`58c4560`, `POST /api/v1/auth/admin/login`, `ADMIN` role only, audited, rate-limited).
- **Gap 1:** `admin/src/features/auth/LoginPage.tsx` still renders **OTP-only UI** — must be updated to default to username/password with *“Sign in with OTP instead”* link.
- **Gap 2:** `AdminEndpointPolicyTests` fails because `POST api/v1/auth/admin/login` is missing from its anonymous allowlist.
- Customer and shop-owner OTP login remain unchanged.

### 15.3 Payments (Separate Workstream — Out of Scope)
- Not implemented; Payment module contains empty `.csproj` files.
- Business decisions require COD and online payment (gateway TBD).
- Ensure Front Door/WAF routing and idempotency/outbox patterns accommodate future signed payment webhooks and reconciliation.
- `Delivered` order status remains strictly separate from payment collection status.

### 15.4 Monitoring & Operations
- **Readiness (`/health/ready`):** Add actual MySQL + Redis checks (currently missing). Keep `/health/live` dependency-free so transient DB outages do not restart healthy containers.
- **Key OTP metrics (zero PII / zero codes):** queued count, oldest pending age, dispatch latency p50/p95/p99, accepted vs rejected vs unknown count by provider/channel, webhook delivery rate, OTP verification conversion rate, daily/monthly spend % of budget, rate-limit hit counts by layer.
- **Security alerts:** spikes in `RefreshReuseDetected`, `AdminLoginDenied`, `AdminPasswordLoginFailed`, `OtpDeliveryFailed`, webhook signature failures, budget ≥ 50% / 80% / 100%, MySQL CPU/connections, Redis evictions/memory, inventory reconciliation drift.
- **On-call & retention:** Application logs 30–90 d, Admin audit 365 d, Auth security audit 365 d, Delivery metadata 90 d (encrypted OTP payload wiped immediately on completion/expiry).

---

## 16. Android / iOS Production Release Plan

### Android (`com.ravilad.dharmamobile`)
- **Identity:** `com.ravilad.dharmamobile`, display name `Dharma` (remove QA identity/banner from `app.config.js`).
- **Signing:** Dedicated production **upload key** stored outside Git (with Play App Signing enabled and encrypted recovery backup accessible to a second custodian). Never use debug signing for production.
- **Build:** `bundleRelease` (AAB) for Google Play Internal Testing → Closed Testing → Production. Enforce HTTPS-only API URL, zero `localhost`/LAN fallbacks, `usesCleartextTraffic="false"`, and blocked unneeded permissions (`SYSTEM_ALERT_WINDOW`, storage read/write).
- **Pre-existing fixes required before release:** Fix mobile `TS5101` (`baseUrl`) in `tsconfig.json` and `OnboardingComponents.tsx:272` (`absoluteFillObject` defect on Android). Replace constant `deviceId`.
- **Google Play compliance (open blockers):** Hosted Privacy Policy, Terms & Conditions, **in-app + web Account Deletion** flow, accurate Data Safety declarations (phone number, addresses, order history, OTP provider disclosure).

### iOS Readiness (Separate)
- Requires macOS + Xcode (or EAS Build cloud macOS), Apple Developer Program membership ($99/year), Bundle ID, App Store Connect record, APNs/push entitlements later, privacy nutrition labels, and in-app account deletion.

### Physical-Device Production Validation Sequence
1. Install production-signed package (via Play Internal Testing) on an authorised test phone.
2. Register with a real phone number via real **SMS** OTP and test **WhatsApp** OTP.
3. Verify real backend session issuance, restart persistence, refresh rotation, and logout.
4. Browse real catalog & Azure Blob-served images.
5. Add to cart, test quantity/price updates, place permitted disposable test order.
6. Confirm → process → ready → dispatch → deliver via Admin Portal (testing password login + OTP fallback).
7. Test offline/reconnect, Wi-Fi ↔ mobile data switch, and uncertain checkout recovery.
8. Verify Application Insights metrics, logs (confirm zero OTPs/tokens/full phones), and spending counters.
9. Formal Go/No-Go sign-off before public release.

---

## 17. Sequenced Engineering Plan (Separate Approval Gates)

| Step | Scope | Gate / Prerequisite |
|---|---|---|
| **1. OTP Decoupling & Outbox Design/Code** | Remove QA-only provider/configs from production paths; finalize `IOtpDeliveryOutbox`, `IOtpDeliveryRouter`, channel interfaces, envelope encryption, worker host, webhook handler | Owner approves this architecture |
| **2. Security Corrections (P0-1..P0-5 + P1s)** | Async outbox integration, trusted forwarded headers, atomic Redis layered rate limits, daily/monthly spending cap, `+91` country policy, `otp_expired`, `TD-1` MySQL `ServerVersion` fix, `AdminEndpointPolicyTests` allowlist fix | Step 1 merged & unit tests green |
| **3. SMS Provider Integration** | Implement `Msg91SmsOtpProvider` (or approved provider), DLT config, delivery webhook, 100-SMS live carrier trial | Provider selected + DLT PE/header/Service template & PE–TM chain approved |
| **4. WhatsApp Provider Integration** | Implement `Msg91WhatsAppOtpProvider` or `MetaCloudWhatsAppOtpProvider`, webhook verification, mobile channel selector UI | Meta Business Portfolio, verification/2,000-tier eligibility & Auth template approved |
| **5. Azure Production Infrastructure** | Bicep modules under `infra/azure/prod/`, `AzureBlobProductImageStorage`, Key Vault, Front Door/WAF, HA MySQL & Redis, monitoring | Cloud Shell audit complete + budget & region approved |
| **6. Database Migration & Grants Rehearsal** | Test 20+ migrations + `runtime-user-grants.sql` on disposable Azure MySQL 8.4; execute on prod DB with `dharma_prod_migrator`; bootstrap first admin | Rehearsal report signed off |
| **7. Production Deployment** | Build/push images, deploy Customer API, Admin API, OTP Worker, Admin Portal (incl. password login UI), smoke checks & alert drills | Steps 3–6 complete |
| **8. Android / iOS Release** | Fix `TS5101` & `absoluteFillObject`, Play declarations, upload key, AAB internal test, physical device E2E, Go/No-Go | Legal/Play docs complete |

---

## 18. Explicit Business Decisions Required From Product Owner

| # | Decision | Recommendation (with Evidence) |
|---|---|---|
| 1 | SMS provider selection | **MSG91 SMS** (lowest published India rate ₹0.16–₹0.25 + GST, custom OTP, DLT chain) |
| 2 | WhatsApp provider selection | **MSG91 WA** for V1 simplicity (+₹500/mo) **or Direct Meta Cloud API** for ₹0 fee + HMAC webhook signing |
| 3 | One provider for both channels? | MSG91 for both simplifies V1 ops; router keeps future swap/second-vendor low-cost |
| 4 | Default OTP channel | **SMS** for broadest reachability (feature phones/non-WA), or **WhatsApp** for lower cost (₹0.115 vs ₹0.20–₹0.25) |
| 5 | Manual channel switching sufficient for V1? | **Yes** — safer and avoids duplicate-send cost |
| 6 | Automatic fallback needed in V1? | **No** — defer until live delivery metrics justify it |
| 7 | OTP daily & monthly total budget | Owner input needed (suggest starting at **₹2,000–₹5,000/month** combined cap) |
| 8 | SMS daily & monthly hard limits | Start conservative: e.g., **100/day, 2,000/mo** |
| 9 | WhatsApp daily & monthly hard limits | Start conservative: e.g., **200/day, 5,000/mo** |
| 10 | Exact rate-limit thresholds | Approve §8.1 starting defaults; tune post-launch |
| 11 | Countries beyond India (`+91`)? | **India (`+91`) only** for V1 launch |
| 12 | Company legal registration details | Required before DLT & Meta Business Verification |
| 13 | Azure subscription & production region | **`centralindia`** (verify active subscription via Cloud Shell first) |
| 14 | Production MySQL & Redis sizing | MySQL **GP `D2ds_v4/v5` HA** + Redis **`Balanced_B1` HA** (min) / **`B3` HA** (rec) — or approve Burstable B2s HA beta trade-off |
| 15 | Production monthly infra budget | Approve **~₹49k–₹64k/mo** (min) or **~₹65k–₹86k/mo** (rec) incl. 18% GST |
| 16 | Domain & DNS ownership | Confirm `api.<domain>` and `admin.<domain>` DNS control |
| 17 | Deployment & release timing | Confirm whether public launch waits for COD/online payments workstream |

---

## 19. Risks & Launch Blockers

| Severity | Risk / Blocker | Mitigation |
|---|---|---|
| **Critical** | DLT or Meta Business Verification delays | Start legal doc gathering + onboarding immediately after provider decision |
| **Critical** | Five P0 OTP security blockers | Complete Step 2 before enabling live traffic |
| **Critical** | Single-vendor outage (if MSG91 serves both SMS & WA) | Decoupled router enables adding Direct Meta / Exotel fallback quickly |
| **High** | Azure MySQL `runtime-user-grants.sql` untested on managed MySQL 8.4 | Rehearse on disposable Azure MySQL 8.4 instance before prod rollout |
| **High** | MSG91 webhook signing unconfirmed (no HMAC documented publicly) | Confirm with MSG91 support; enforce secret header + IP allowlist + strict `requestId` check; or choose Direct Meta for WA |
| **High** | Google Play blockers (privacy policy, account deletion, upload key) | Resolve in parallel with backend work |
| **Medium** | `ServerVersion.AutoDetect` per `DbContext` (`TD-1`) | Cache/configure MySQL 8.4 before prod load |
| **Medium** | Admin Portal login UI still OTP-only despite backend password login | Wire up `LoginPage.tsx` before launch |
| **Medium** | `ProductImageStorage` has no `AzureBlob` adapter | Implement before prod catalog upload |
| **Medium** | MySQL `D2ds_v4/v5` capacity fluctuation in Central India | Verify via Cloud Shell; keep `southindia` as fallback |

---

## 20. Git State & Read-Only Confirmation

**Recorded on 2026-12-23:**
- **Branch:** `feature/admin-panel-project`
- **HEAD:** `58c45609b7ac9c951cea67be7baaa284d7034913`
- **Working tree:** Contains uncommitted modifications/additions from the prior QA preparation pass (listed in §3). No files were modified or deleted during this audit.
- **Stashes (untouched):**
  - `stash@{0}: On developer: include file`
  - `stash@{1}: On feature/slice-1-authentication: hardcoded otp`

**Confirmation:**
- No backend, mobile, frontend, Bicep, Dockerfile, or config code was modified in this audit.
- No database migrations were created or applied.
- No Development, Test, or Production database was connected to.
- No Azure resource, provider registration, or CLI installation occurred.
- No MSG91, Meta, Exotel, AWS, or DLT accounts were created, no credits purchased, no templates created, and no OTP messages sent.
- No Git stage, commit, push, merge, reset, rebase, or stash operations were performed.
- **Only file created in this audit:** this report (`dharma/test-results/production-otp-azure-architecture/20261223_115000/README.md`).

### Sources Consulted (2026-12-23)
- Meta WhatsApp Business Platform Pricing: https://developers.facebook.com/docs/whatsapp/pricing
- Meta WhatsApp Messaging Limits (250 / 2,000 tiers & scaling paths): https://developers.facebook.com/docs/whatsapp/messaging-limits
- MSG91 WhatsApp Pricing & API Docs: https://msg91.com/pricing/whatsapp and https://docs.msg91.com/
- MSG91 SMS Pricing & Webhooks: https://msg91.com/pricing/sms
- Exotel SMS & DLT Pricing: https://exotel.com/pricing/
- TRAI TCCCPR Third Amendment (Sep 2026) & Service/Transactional rules: https://www.trai.gov.in/
- Azure Container Apps Pricing: https://azure.microsoft.com/en-us/pricing/details/container-apps/
- Azure Database for MySQL Flexible Server Pricing & HA: https://azure.microsoft.com/en-us/pricing/details/mysql/flexible-server/
- Azure Managed Redis Pricing & Balanced HA tiers: https://azure.microsoft.com/en-us/pricing/details/managed-redis/
- Azure Front Door Standard/WAF Pricing: https://azure.microsoft.com/en-us/pricing/details/frontdoor/
- Azure Monitor Log Analytics Free Grant (5 GB): https://learn.microsoft.com/en-us/azure/azure-monitor/logs/cost-logs
