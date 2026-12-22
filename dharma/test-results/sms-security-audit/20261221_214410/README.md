# Phase 2: SMS Delivery and Authentication Security Audit

Date: 21 December 2026. Read-only audit of branch `feature/admin-panel-project`, HEAD `6c88062`. All web sources were read on 21 December 2026.

**Final assessment: `READY AFTER SECURITY DECISIONS`** (reasons at the end of section 1)

Evidence labels used in this report:

| Label | Meaning |
|---|---|
| **Measured** | Observed in a synthetic benchmark, or read from a log of an earlier run |
| **Code** | Read directly in the source |
| **Inferred** | Reasoned from code or measurements, not observed |
| **Official** | Read on the vendor's or regulator's own page or document |
| **Unofficial** | Seen only in a web-search summary or on a third-party site |

## 1. Executive summary

1. **The app cannot send an SMS in production today.** The only sender is a development sender. It prints codes to the console in Development and Test, and refuses every send elsewhere.
2. **The 5.1-second admin sign-in was not caused by SMS delivery.** That run used the console sender, which does no network work. The best-supported explanation is a slow local test stack, but the raw log is gone, so the exact cause is not proven. Raising the minimum to five or six seconds would hide this and fix nothing.
3. **A real timing leak will appear once a real SMS provider is connected.** Codes are sent inside the request, and on the admin host only for eligible accounts. With a 2.5 s mock provider, eligible administrators took 2.64 s and everyone else 2.01 s. With a 5 s provider timeout it was 5.12 s against 2.01 s. This must be fixed in the design, not by a longer wait.
4. **The present rate limits would break production.** Behind the planned load balancer, every customer shares one IP limit. In the simulation, 5 of 30 users got a code and 25 were blocked.
5. **The limits can also be turned against users.** Anyone can stop a chosen phone number, including an administrator's, from getting codes by making five requests per 15 minutes. This works even from an IP that is already blocked.
6. **The core OTP and session design is sound.** Codes are random, hashed, single-use and locked after five wrong attempts. Refresh tokens rotate, and reuse revokes the session. No authentication bypass was found.
7. **Provider recommendation:** AWS End User Messaging SMS (Mumbai) best overall, MSG91 most cost-effective, Exotel as the alternative for scale or redundancy. The two leading options need a small paid delivery trial first, because no vendor page proves OTP delivery speed.
8. **DLT rules changed this autumn.** A TRAI amendment dated 18 September 2026 moved app-login OTPs from "Transactional" to "Service" messages. Older guides are now wrong on this point.

**Why this assessment.** Nothing prevents choosing a provider and starting DLT registration, which has outside waiting times. Production launch stays blocked until the P0 items in section 18 are decided and fixed.

## 2. Existing OTP architecture

Two API hosts share one MySQL database and one Redis: `Dharma.Api` (customers) and `Dharma.Admin.Api` (administrators and shop owners).

| Component | Class or file | Behaviour |
|---|---|---|
| Endpoints | `AuthController` in each host | Pass the direct connection's IP address to the service |
| Main logic | `Identity/Application/AuthService.cs` | Request, verify, refresh and logout |
| Code generation | `AuthService.cs:130` | `RandomNumberGenerator`, 100000–999999 (900,000 values) |
| Hashing | `AuthService.cs:546-564` | PBKDF2-SHA256, 120,000 iterations, 16-byte salt, constant-time comparison |
| Storage | `otp_challenges` (MySQL) | Hash, state, attempts and expiry. The code itself is never stored |
| Sender | `DevelopmentOtpProvider` (`AuthInfrastructure.cs:17-27`, registered at line 112) | The only `IOtpProvider` in every environment |
| Rate limiter | `RedisAuthRateLimiter` | Fixed window in Redis. Does nothing when Redis is not configured, which only Development and Test allow |
| Locks | `RedisDistributedLock` | 5 s for request and verify, 10 s for refresh |
| Tokens | `JwtTokenService` | HS256 access token (10 min); opaque refresh token (30 days), stored hashed |
| Access check | `CurrentAccess.cs` | Account and session re-checked on every request |
| Audit | `auth_audit_events` | One row per event, with masked phone |
| Mobile | `login.tsx`, `verify-otp.tsx`, `src/auth/*` | Tokens in SecureStore; 30 s resend timer on the phone |

Current settings: code lifetime 5 min, resend cooldown 30 s, 5 attempts per code, 5 requests per 15 min (one setting for both phone and IP), 10 verifications per 15 min, admin minimum response 2 s.

**Defined but not used:** `RefreshTokenIdleLifetime` (7 days), `MaxSessionsPerUser` (5), and `Authentication:DevelopmentOtpEnabled`. The device ID is also not used for any check, and the mobile app sends the constant `customer-mobile-device`.

## 3. Existing OTP flow

```mermaid
sequenceDiagram
    participant M as Mobile app or admin portal
    participant A as API (AuthService)
    participant R as Redis
    participant D as MySQL
    participant P as IOtpProvider
    M->>A: POST request-otp (phone, deviceId)
    A->>R: Count phone, then count IP
    A->>R: Take 5 s lock for the phone
    A->>D: Read latest challenge, check cooldown
    Note over A,D: Admin host only: look up user, then roles
    A->>A: Generate and hash the code
    A->>D: Transaction: supersede old, save new, audit
    alt Customer, or eligible administrator
        A->>P: Send code and WAIT for the answer
    else Ineligible on admin host
        Note over A: Decoy challenge saved, nothing sent
    end
    Note over A: Admin host only: wait until 2 s have passed
    A-->>M: 202 challengeId, masked phone, expiry
    M->>A: POST verify-otp (challengeId, phone, code)
    A->>R: Count phone+IP, take 5 s lock
    A->>D: Check challenge, hash, attempts
    A->>D: Mark code used, find or create customer
    A->>D: Create session, refresh token, audit
    A-->>M: Access token and refresh token
```

## 4. Timing investigation

### 4.1 What happened in the 5.1 s run

| Fact | Evidence |
|---|---|
| One request took 5,130 ms. That host sent 24 codes in the run | Measured (validation report of 21 December and that session's record) |
| The sender was the console sender | Code and session record. SMS latency was therefore not the cause |
| MySQL and Redis were addressed as `127.0.0.1` | Session record. The known 2 s `localhost` delay on this computer is therefore **not** the explanation |
| Other runs show overruns of 2,870, 2,931, 2,534 and 6,930 ms | Measured, from surviving logs or session records |
| The 2,870 and 2,931 ms cases were the first sign-in after the API started | Measured. SQL took only 108 ms and 597 ms |
| In the 6,930 ms case, six simple SQL commands took 2,135 ms instead of a few ms each | Measured. The computer or the Docker database was slow at that moment |

**Conclusion (inferred).** The delay came from the local environment: either first-request start-up cost or temporary overload. The flow then amplified it, because it makes many round trips one after another. The raw log of the 5,130 ms request was not kept, so it cannot be assigned to one of these with certainty.

**A contributing design fault.** `Dharma.Infrastructure/DependencyInjection.cs:76-77` calls `ServerVersion.AutoDetect` whenever a database context is created. This opens an extra, unpooled MySQL connection.

- **Measured:** 11 request scopes opened 11 extra connections before any query ran.
- On a healthy local socket this costs about 3–5 ms. It would cost more with TLS, network distance or a busy server (**Inferred**), and it affects every request that uses the database, not only sign-in.

### 4.2 Synthetic benchmark

- The benchmark ran the project's compiled `AuthService` with synthetic numbers, an in-memory store and a mock provider. There was no database, no Redis and no SMS.
- A delay of 5 ms was injected for each identity-store call. Audit writes had no added delay.
- Sample size: 40 per OTP-request row, 30 per verification row.
- Computer: 8 cores, .NET 8.0.30. Absolute times will differ in production. The differences between paths are what matters.

**Admin request, 2 s minimum (ms):**

| Provider behaviour | Account | Median | p95 | Max |
|---|---|---:|---:|---:|
| Answers in 300 ms | Eligible | 2,010 | 2,023 | 2,031 |
| | Unknown | 2,010 | 2,017 | 2,029 |
| | Wrong role | 2,009 | 2,015 | 2,017 |
| | Inactive | 2,008 | 2,042 | 2,051 |
| **Answers in 2,500 ms** | **Eligible** | **2,638** | **2,740** | **2,969** |
| | Unknown | 2,008 | 2,017 | 2,189 |
| | Wrong role | 2,010 | 2,017 | 2,189 |
| | Inactive | 2,010 | 2,033 | 2,221 |
| Rejects after 300 ms | Eligible | 2,007 | 2,014 | 2,014 |
| | Unknown | 2,009 | 2,017 | 2,020 |
| **Times out after 5,000 ms** | **Eligible** | **5,119** | **5,153** | **5,164** |
| | Unknown | 2,010 | 2,017 | 2,018 |

**Customer request, no minimum (ms):**

| Provider behaviour | Known: median / p95 / max | Unknown: median / p95 / max | Response |
|---|---:|---:|---|
| Answers in 300 ms | 399 / 427 / 449 | 389 / 421 / 458 | 202 |
| Answers in 2,500 ms | 2,597 / 2,619 / 2,622 | 2,592 / 2,617 / 2,626 | 202 |
| Rejects after 300 ms | 426 / 484 / 579 | 414 / 498 / 536 | 503 `otp_provider_unavailable` |
| Times out after 5,000 ms | 5,105 / 5,187 / 5,304 | 5,109 / 5,220 / 5,285 | **Exception not handled, so 500** |

**Verification (ms):**

| Case | Median | p95 | Max | Response |
|---|---:|---:|---:|---|
| Correct code, existing customer | 147 | 166 | 288 | 200 |
| Correct code, new customer | 201 | 217 | 219 | 200 |
| Correct code, inactive customer | 95 | 142 | 156 | 403 `account_inactive` |
| Wrong code | 81 | 123 | 143 | 401 `otp_invalid` |
| Unknown challenge ID | 16 | 20 | 24 | 401 `otp_invalid` |
| **Time-expired code** | 16 | 17 | 18 | 401 **`otp_attempts_exceeded`** (misleading) |
| Used code again | 16 | 17 | 21 | 401 `otp_attempts_exceeded` |
| Old code after resend | 16 | 20 | 26 | 409 `otp_superseded` |
| Correct code after five wrong ones | 16 | 19 | 25 | 429 `otp_attempts_exceeded` |
| Admin eligible, wrong code | 79 | 97 | 106 | 401 `otp_invalid` |
| Admin unknown, wrong code | 80 | 112 | 117 | 401 `otp_invalid` |

**Where the time goes:**

| Part | Time | Basis |
|---|---|---|
| Hashing one code | 44–50 ms median | Measured |
| Admin request, warm, no added delays | 40–76 ms | Measured, 10 fresh processes |
| Admin request, first in a new process | 108–220 ms | Measured, without database or Redis start-up |
| Role check | One extra query | Code. An active account needs one more query than an unknown or inactive one |
| Redis | 3 commands per counter, plus the lock | Code. Not measured |
| Real provider latency | Unknown | No provider exists yet |

One earlier benchmark run used a wrong role code, so its "eligible" rows were invalid. It was discarded. It is kept in the evidence folder, marked invalid.

### 4.3 Comparison of all ten paths

| Path | Admin host | Customer host | Distinguishable? |
|---|---|---|---|
| Existing account | Code sent, 202 | Code sent, 202 | Admin: only if work exceeds 2 s |
| Unknown account | Decoy, 202 | Code sent, 202 | Same condition |
| Ineligible role | Decoy, 202 | Not applicable | Same condition |
| Inactive account | Decoy, 202 | Code sent, 202 | Customer: 403 only after a correct code |
| Invalid OTP format or wrong challenge | Generic error | Same | Reveals nothing about an account |
| Expired OTP | 401 with a misleading code | Same | Same for all accounts |
| Incorrect OTP | 401; 429 on the fifth | Same | No measurable admin difference |
| Resend | As a new request; 429 in cooldown | Same | 429 shows only that the number was recently used |
| Provider failure | Hidden, 202 | 503 | Admin: hidden while under 2 s |
| Provider timeout | Same body, but **slow** | **500 after the full wait** | **Admin: yes** |

Response bodies and headers have the same shape for eligible and ineligible administrators. `Retry-After` depends only on counters and the cooldown, not on the account.

### 4.4 Recommended response strategy

| Option | Effect | Verdict |
|---|---|---|
| A. Raise the minimum | Every admin sign-in gets slower. Any provider delay above the new number still leaks | Reject |
| B. Keep sending in the request, with a provider timeout below 2 s | Small change. Slow but successful sends are treated as failures, and the user may request a second SMS | Acceptable only as a stopgap |
| **C. Hand the message to a bounded in-memory background queue** | The response no longer depends on the provider. The code stays only in memory. A restart can lose a message, and the user then resends after 30 s | **Recommended for the first release** |
| D. Database outbox with a separate worker | Survives restarts. Needs a migration. The code must be encrypted or generated by the worker, because the outbox would otherwise hold readable codes | Later, if losses under C are measurable |

With option C, keep the 2 s minimum as a second protection. Do the same work for ineligible numbers, including a queue entry that is discarded. Provider problems would then appear in monitoring instead of as an error to the customer. This changes the behaviour described in `docs/architecture/22-admin-api-host.md` and needs your approval.

## 5. Account enumeration risk

| Host | Risk today | Risk with a real provider and unchanged code |
|---|---|---|
| Customer, code request | None found. The account is never looked up | Unchanged |
| Admin, code request | Low. Bodies match, and the 2 s minimum covers normal work | **High.** A provider slower than about 1.9 s reveals eligible administrators |
| Verification | None found without the correct code | Unchanged |

An attacker needs only repeated requests and a stopwatch. The 30 s cooldown and five-request limit slow this down, but one slow response is already informative.

## 6. Existing rate-limit implementation

| Limit | Key | Value |
|---|---|---|
| Request per phone | `otp:request:phone:{phone}` | 5 per 15 min |
| Request per IP | `otp:request:ip:{ip}` | 5 per 15 min |
| Resend | Latest challenge in MySQL | 30 s |
| Verify | `otp:verify:{phone}:{ip}` | 10 per 15 min |
| Attempts per code | Challenge row | 5 |
| Refresh, logout | None | None |

Answers to the questions in the brief:

- **Proxy and load balancer:** `UseForwardedHeaders` is not used anywhere. Behind CloudFront and the load balancer, the API would see the proxy's address instead of the user's. Because no forwarded header is trusted, clients cannot currently fake their IP.
- **Multiple instances:** counters are shared through Redis, so this works across instances.
- **Expiry:** `INCR` and `EXPIRE` are separate commands. A crash between them leaves a counter that never expires, and that phone or IP stays blocked until someone deletes the key (**Inferred**).
- **Redis down:** sign-in fails with 500 (**Inferred**). This is safe but stops all sign-ins.
- **Simultaneous requests:** `INCR` is atomic, so the counter cannot be bypassed by racing. The per-phone lock serialises challenge creation.

Confirmed by simulation, using an in-memory counter that counts like the Redis one:

| Test | Result |
|---|---|
| An IP that is already blocked sends 5 requests for a victim's number | No SMS sent, but the victim's own first request gets **429** |
| Same attack through the customer host against an administrator's number | The administrator is blocked on the **admin** host |
| One phone number written with different Unicode digits | 5 forms gave 5 separate counters, and 5 messages reached the mock provider |
| 30 users behind one apparent IP | 5 succeeded, 25 blocked |

Abuse scenarios:

| Scenario | Exposure today |
|---|---|
| OTP bombing of one person | Up to 5 per 15 min, or 480 per day. No daily limit |
| IP rotation, distributed attack | No global limit and no spending limit |
| SIM or toll fraud ("SMS pumping") | Any country code is accepted. Only the app adds +91; the server does not check |
| Blocking legitimate users | Easy, as shown above |

## 7. Recommended rate-limit policy

**These are recommendations, not approved rules.** Tune them with real traffic after launch.

| Limit | Proposed threshold | Window | When exceeded | Effect on users |
|---|---|---|---|---|
| Phone: codes actually sent | 5 | 15 min | 429 with wait time | Same as today for the owner |
| Phone: daily | 10 | 24 h | 429, support contact | Limits bombing. Rarely reached normally |
| Phone and IP together | 3 | 15 min | 429 | Stops one source using up a victim's allowance |
| IP, customer host | 30 | 15 min | Extra check first, then 429 | Room for families, offices and mobile carriers |
| IP, admin host | 10 | 15 min | 429 | Few administrators share an address |
| Resend | 30 s, then 60 s, then 120 s | Per phone | Countdown shown | Allows for slower SMS delivery |
| Attempts per code | 5 (unchanged) | Per code | Code locked | Unchanged |
| Verification per phone, any IP | 15 | 15 min | 429 | Closes the IP-rotation gap |
| Verification per IP | 60 | 15 min | 429 | Limits scripted guessing |
| Refresh per IP | 120 | 15 min | 429 | Not noticeable |
| All SMS, per day | Agreed budget | 24 h | Alarm at 50 % and 80 %; you decide what happens at 100 % | Protects against a large bill |
| Destination | Indian (+91) mobile numbers only | Always | 422 | Users with foreign numbers cannot register |

Rules that matter as much as the numbers:

1. **Check the IP first.** Do not touch the phone counter if the request is already refused.
2. **Separate counters and challenges for the admin and customer hosts.**
3. **Accept only ASCII digits**, and store one normal form of each number.
4. **Make count and expiry one atomic Redis operation**, for example a short Lua script.
5. **Replace the phone number in Redis keys with a keyed hash** (HMAC with a secret). A plain hash is not enough, because all phone numbers can be tried quickly.
6. **Group IPv6 addresses by /64 network.**

**Shared connections.** Many mobile users can share one public address, so the IP limit must be a loose outer limit, not the main one. Before blocking an IP, prefer an extra check such as app attestation or a CAPTCHA. The strict limits then apply to the phone and to the phone-and-IP pair.

**Remaining risk.** An attacker with many IP addresses could still use up a victim's per-phone allowance. The extra check reduces this but cannot remove it.

## 8. OTP and authentication security assessment

| Area | Assessment | Severity |
|---|---|---|
| Randomness and entropy | Good. Secure generator, 900,000 values | None |
| Hashing | Good for a five-minute code. There is no server-side secret ("pepper"), so someone with a copy of the database could work out a live code | Low |
| Expiry, single use | Correct. The code is refused after 5 minutes and after use | None |
| Expired code message | Says "Too many verification attempts" (`AuthService.cs:256-266`). Confusing, not unsafe | Low |
| Brute force | At most 25 guesses per 15 min per phone: 5 codes with 5 attempts each. That is about 2,400 per day, or about a 0.27 % chance per day against one number | Medium |
| Resend invalidation | Correct. The old code gives `otp_superseded` | None |
| Simultaneous verification | Protected by a 5 s lock. The challenge row has no version check, so a transaction slower than 5 s could be processed twice (**Inferred**) | Medium |
| Session creation | Only after a correct code, in one transaction, always with new IDs. No session fixation found | None |
| Refresh rotation and reuse | Good. Reuse revokes the token family and the session | None |
| Idle timeout, session limit | Configured but not enforced | Medium |
| Device binding | None. A stolen refresh token works on another device until reuse is detected | Medium |
| Deactivation | Good. Takes effect on the next request | None |
| Role change | Admin host: next request. Customer host: up to 10 minutes, from the token | Low |
| Privilege escalation | None found. Admin and customer tokens are separate, and the admin host re-checks roles | None |
| Web build of the app | Tokens in `localStorage`, readable by injected script | Medium, only if the web build is published |

## 9. Logging and privacy findings

**Where codes are printed:** `Identity/Infrastructure/AuthInfrastructure.cs:24`, through `Console.WriteLine`. It writes the full phone number and the code.

| Place | Result |
|---|---|
| Development and Test sender | Prints phone and code. **Code**; Test also **measured** |
| Production and Staging | Prints nothing and refuses to send. **Measured** |
| Structured logs in the auth code | No code and no full phone |
| Audit records | Masked phone and no code |
| Database command logs | Parameter values shown as `?` |
| Error responses | Generic text only |
| Exception logs | The full exception is logged. A future provider library could put the phone or API key into its error text |
| Containers and telemetry | Console output becomes container logs. No telemetry exporter was found |
| Log files tracked in Git | `api-out.log`, `api-err.log`, `expo-out.log`, `expo-err.log`: no code lines found |

**Can production select the printing sender?** The sender is registered in every environment, and only the environment name stops it. A production server started as `Development` or `Test` would print real phone numbers and codes, and would tell the user that the code was sent. There is no start-up check, although design document 14 requires one.

**Redis and MySQL hold readable phone numbers.** `users.PhoneLookupHash` contains the plain phone number, not a hash (`EfIdentityStore.cs:170`).

**Recommendations**

- Register the console sender only in Development and Test, by explicit setting. Refuse to start elsewhere without a real sender.
- Never pass the provider's raw error text to the log. Log an error code, the challenge ID and the provider reference.
- Use the request's correlation ID in authentication audit rows. They currently get a new random ID each time and cannot be traced to a request. Also record a keyed hash of the IP.
- Keep application logs, security audit and delivery records separate, with limited access.
- Suggested retention, for your decision: application logs 30 days, delivery records 90 days, security audit 1 year, used OTP challenges 7 days. No clean-up was found today.

## 10. Provider comparison for India

"Not found" means it could not be confirmed on an official page. "Not checked" means it was not looked up.

| | AWS End User Messaging | MSG91 | Exotel | Gupshup | 2Factor | Twilio |
|---|---|---|---|---|---|---|
| Send our own code | Yes, as message text | Yes, `otp` parameter | Yes, as message text | Not stated | Unclear | Not checked |
| India local route | Yes, only via Mumbai or Hyderabad | Yes | Yes | Yes | Yes | Yes, provisioning 10 business days |
| DLT IDs in the API | Entity and template ID | Provider's template ID; mapping page not readable | Entity ID required, template ID optional | Entity and template ID | Vendor registers; API fields not stated | Not checked |
| Login to the API | IAM role, no stored key | Key in header | Key and token | User ID and password | Key in header | Not checked |
| Message reference | Yes | `request_id` | `Sid` | Yes | `session_id` | Not checked |
| Delivery status | Events to Firehose, SNS and others | Webhook, retried up to 4 times | Webhook with detailed codes | Not found | Webhook | Not checked |
| "Reached the handset" shown separately | Not reliably: "delivered" and "successful" may be interchangeable by country | Not found | Yes, separate codes for handset and operator | Not found | Not found | Not checked |
| Signed callbacks | Not needed: events stay inside AWS | Not found | Not found | Not found | Not found | Not checked |
| Spending limit | Yes, monthly quota | Not found | Not found; prepaid available | Prepaid wallet | Not found | Not checked |
| Country blocking, fraud control | Yes, protect configurations | Not found | Not found | Not found | Not found | Fraud protection at extra cost |
| Uptime promise | Not checked | Not found | Not found | Enterprise tier, no number shown | 99.9 % on one page, 99.99 % for Enterprise on another | Not checked |
| Fit with the AWS design | Best | Needs outbound internet | Needs outbound internet | Needs outbound internet | Needs outbound internet | Needs outbound internet |
| Price published | Yes | Yes | Quote only | No SMS rate found | Yes, two pages disagree | Yes |

Plivo's official page lists domestic SMS to India as "Not Supported", so it was excluded.

**Delivery speed, success rate and scalability are not proven for any provider.** Only a trial on Jio, Airtel, Vi and BSNL phones can show delivery performance.

## 11. Current official pricing and regulatory references

### 11.1 Prices per SMS to India

| Provider | Official price | Tax | Other charges found |
|---|---|---|---|
| AWS, local route | **USD 0.004** | Not stated | No sender ID fee found. New accounts start in a sandbox limited to USD 1 per month |
| AWS, international route | USD 0.071 | Not stated | Dedicated short code USD 150 once and USD 300 per month; **not needed** |
| MSG91 | ₹0.25 at 5,000; ₹0.20 at 16,500; ₹0.18 at 30,000; ₹0.17 from 60,000 to 4,50,000; ₹0.16 at 9,62,500 | +18 % GST | Delivered and failed messages are both charged. OTP widget is free |
| 2Factor | ₹0.16 on one page, ₹0.15 on another; ₹0.13 or ₹0.12 at volume | Not stated for SMS | "No setup fees, no monthly minimums" |
| Twilio | USD 0.0832 listed | Not stated | Domestic discount by quote. Twilio Verify adds USD 0.05 per success |
| Plivo | USD 0.0800, international only | Not stated | |
| Exotel | Quote only | Not stated | |
| Gupshup | Not published on the page read | +18 % GST | ₹0 monthly platform fee |

- Minimum recharge was not found for MSG91, Exotel or Gupshup. Credit expiry was not found for any Indian provider. Ask for both in writing.
- The AWS local price comes from AWS's downloadable price file. Confirm it with AWS before budgeting.

### 11.2 Example monthly cost

These volumes are **illustrations, not forecasts**. AWS and Twilio are converted at ₹92.35 per USD, the reference rate for 21 December 2026 as shown in a search result (**Unofficial**).

| SMS per month | AWS local, before any tax | MSG91, incl. 18 % GST | Twilio list price, before any tax |
|---:|---:|---:|---:|
| 5,000 | about ₹1,850 | ₹1,475 | about ₹38,400 |
| 30,000 | about ₹11,100 | ₹6,372 | about ₹2,30,500 |
| 1,00,000 | about ₹36,900 | about ₹20,100 at ₹0.17 | about ₹7,68,400 |

One SMS normally holds 160 plain characters, or 70 if it contains Hindi or other Unicode text. Longer messages are charged as several.

### 11.3 Regulations

| Document | Relevance |
|---|---|
| TCCCPR 2018 | Base rule for commercial messages |
| Second Amendment, 12 Feb 2025 | Sender names end in -P, -S, -T or -G |
| Direction, 18 Nov 2025 | Every template variable must carry a tag such as `#numeric#` |
| Third Amendment, 18 Sep 2026 | Login OTPs named as **Service** messages. Misused headers suspended within six hours. Wrong-category templates blacklisted after a complaint |
| Fourth Amendment, 4 Nov 2026 | Only changes when regulation 35A starts |

This is a technical reading, not legal advice.

## 12. DLT onboarding

DLT is the operators' shared register. Unregistered business SMS on local routes is rejected.

| Step | What is needed | Source |
|---|---|---|
| 1. Register the business as "Principal Entity" | Business PAN, authorised person, business documents, letter of authorisation. AWS also lists TAN, GSTIN and **CIN** | BSNL FAQ, AWS |
| 2. Pay the fee | ₹5,000 on BSNL's portal, non-refundable. Tax not stated there | BSNL FAQ |
| 3. Wait for review | 72 hours after payment, per the FAQ. Allow more in the plan | BSNL FAQ |
| 4. Register the sender name (header) | BSNL: 6 letters. AWS: 3 to 6 letters | BSNL FAQ, AWS |
| 5. Register the exact message text | Variable tagged `#numeric#` | TRAI, Nov 2025 |
| 6. Link the business to the provider's "telemarketer" chain | Without the correct chain, messages are rejected since 1 Dec 2024 | TRAI release 80/2024 |
| 7. Give the entity, header and template IDs to the SMS provider | IDs sent with each message | AWS, Exotel |

- **Validity:** BSNL states one year with 30 days' grace, but also calls the fee "one-time". Ask what renewal costs.
- **AWS chain:** AWS lists four telemarketers. The Karix and Sinch chains must be approved before AWS registration can finish, and AWS recommends creating all four.
- **Category:** register the login template as **Service**, based on the September 2026 text. By my reading this applies from about 18 October 2026. The definition speaks of messages to a "Customer", so ask the DLT operator to confirm that it also covers a first-time sign-up. AWS's own setting for this kind of message is still called "Transactional".
- **Company type:** a proprietorship or partnership may have no CIN. If so, clear this with AWS **before** choosing it.
- **Text must match exactly**, including capital letters, spaces and punctuation. Any link must be approved separately, so leave links out.

Example text, not registered:

> Your Dharma sign-in code is #numeric#. It is valid for 5 minutes. Do not share it with anyone.

| Message type | Suffix | Used for |
|---|---|---|
| Promotional | -P | Offers and marketing |
| Service | -S | **Login OTPs**, delivery updates |
| Transactional | -T | Messages within 30 minutes of a customer's transaction, such as a payment confirmation |
| Government | -G | Government bodies |

## 13. Recommended provider and alternatives

| Role | Provider | Why | Main drawback |
|---|---|---|---|
| **Best overall now** | **AWS End User Messaging SMS, Mumbai** | Fits the approved AWS design. No SMS password to store. Private network access, spending limit, country blocking and delivery events. Published price | Heavier DLT set-up, a further AWS service to operate, nearly twice MSG91's price at volume |
| **Most cost-effective** | **MSG91** | Low published prices with the tax stated. Accepts our own code. Has a dedicated OTP API | A key must be stored. Callback signing, uptime, credit expiry and security certificates not found |
| **Scale or redundancy** | **Exotel** | Clearest delivery codes, which matter when comparing two providers. Mumbai endpoint | No public price |

2Factor lists slightly lower prices than MSG91, but its pages disagree with each other and do not clearly say whether our own codes can be sent.

**Which to prefer.** At 5,000 messages a month, the price difference is a few hundred rupees, and AWS's security advantages matter more. Choose MSG91 instead if the business has no CIN and AWS requires one, if the AWS chain set-up fails, or if the trial shows clearly faster delivery.

**Before deciding,** send about 100 test messages through each across the four operators. Proposed pass mark: 95 % received within 10 seconds. The trial needs DLT registration, spending and your separate approval.

No account was created and no provider was contacted.

## 14. Future SMS architecture (proposal only)

```mermaid
flowchart LR
    A[AuthService] -->|save challenge, same work for everyone| D[(MySQL)]
    A -->|bounded queue| Q[Delivery worker]
    A -->|immediate 202| M[App]
    Q --> I{{IOtpDeliveryProvider}}
    I --> X[AWS adapter]
    I --> Y[MSG91 adapter]
    I --> Z[Test sender: Development and Test only]
    X -.delivery events.-> C[Status handler]
    Y -.authenticated callback.-> C
    C --> D
```

Proposed contract:

| Item | Content |
|---|---|
| Request | Delivery ID, phone, code, template key, expiry time |
| Result | `Accepted`, `Rejected` or `Unknown`; provider reference; safe error code; time taken |
| Status update | Provider reference, status, time |

**Four different facts that must not be mixed up:**

| State | Meaning |
|---|---|
| Accepted | The provider's API took the request |
| Submitted | The message went to the telecom operator |
| Delivered | The operator reports that it reached the phone. Not all routes report this reliably |
| Verified | The user entered the right code. **The only real proof of success** |

Behaviour:

- **Timeout:** 3 s to connect, 5 s in total, in the worker and not in the user's request.
- **Retry:** at most once, and only when the provider certainly did not accept the message, such as a refused connection. After a timeout the state is `Unknown`, and a retry could send two messages.
- **Expired codes:** the worker discards a message when less than one minute of validity remains.
- **Duplicates:** one delivery ID per challenge. Callbacks may arrive twice or out of order and must be handled safely.
- **Metrics:** counts and times by provider and result, and the rate of codes sent to codes verified. No phone, no code.
- **Callbacks:** never change sign-in state. They only update delivery records.

**No automatic second provider at launch.** After a timeout, the first message may still arrive. A second one costs more and can confuse the user. If a fallback is wanted later, it should resend the **same** code, switch on proven outages rather than single failures, and have its own approved DLT chain. A manual switch by configuration is enough at first.

## 15. Production configuration and secrets

Nothing below has been created. Names are proposals.

| Setting | Type | Where |
|---|---|---|
| `Sms__Provider` | `Aws`, `Msg91` or `Console` | Task environment |
| `Sms__SenderId`, `Sms__DltEntityId`, `Sms__DltTemplateId` | Identifiers. Not secret, but do not publish them | Task environment |
| `Sms__ConnectTimeout`, `Sms__TotalTimeout`, `Sms__MaxRetries` | Limits | Task environment |
| `Sms__AllowedCountryCodes`, `Sms__DailyLimit` | Limits | Task environment |
| `Sms__Msg91__AuthKey` | **Secret** | Secrets Manager, `dharma/<env>/sms`. Not needed with AWS |
| `Sms__CallbackSecret` | **Secret** | Secrets Manager. Not needed with AWS events |
| `Authentication__PhoneHashKey` | **Secret** | Secrets Manager |
| `Authentication__RateLimits__*` | Limits from section 7 | Task environment |
| `ForwardedHeaders` trust settings | Trusted networks and header | Task environment |
| Existing MySQL, Redis and JWT keys | **Secret** | As in design document 23 |

- **ECS Fargate:** refer to secrets by ARN in the task definition. Use the *execution role* to read secrets, and a separate *task role* that may only send SMS with our sender name.
- **Start-up check:** outside Development and Test, refuse to start if the sender is `Console`, or if the sender ID, entity ID, template ID or required secret is missing.
- **Network:** AWS can be reached by private endpoint. Other providers need outbound HTTPS.
- **Per environment:** separate keys and sender settings, so that staging cannot message real customers.
- **Client IP:** follow design document 23. Trust a viewer-address header only when the request provably came through our CloudFront.

## 16. Security test matrix

All tests use synthetic numbers and a mock provider. No new test was added to the project. "Partly" means that some existing tests touch the case.

| # | Test | Expected result | Today |
|---|---|---|---|
| **Timing and enumeration** | | | |
| 1 | Eligible, unknown, wrong-role and inactive admin; provider at 0.3, 2.5 and 5 s | Medians within 50 ms, p95 within 100 ms | Partly. **Fails at 2.5 s and 5 s** in the benchmark |
| 2 | Same requests: compare status, body and headers | Same except random IDs and times | Partly |
| 3 | Provider error, timeout and cancellation on both hosts | Generic answer, no 500 | Admin covered. **Customer timeout fails** |
| 4 | Wrong code, admin eligible and unknown | Same answer, similar time | Benchmark only |
| **Rate limits** | | | |
| 5 | Blocked IP cannot use up a victim's allowance | Victim still gets a code | **Fails** |
| 6 | Customer host cannot block the admin host | Independent | **Fails** |
| 7 | 30 users on one shared IP | All served, or given an extra check | **Fails** |
| 8 | Fake `X-Forwarded-For` | Ignored unless from a trusted proxy | Missing |
| 9 | Two instances, 50 parallel requests | Limit never exceeded | Missing. Needs Redis |
| 10 | Crash between count and expiry | Counter always expires | Missing. Needs Redis |
| 11 | Unicode digits, spaces, hyphens, foreign numbers | One counter per number, or 422 | **Fails** for Unicode digits |
| 12 | Daily and global limits | Stop and alarm | Not built |
| 13 | Redis unavailable | Refused safely with a clear 503 | 500 expected (Inferred) |
| **OTP** | | | |
| 14 | Expired code | `otp_expired` | **Fails**: wrong error code |
| 15 | Reuse, old code after resend, correct code after lock | Refused | Passes in the benchmark |
| 16 | 20 parallel correct verifications | Exactly one session | Missing. Needs MySQL |
| 17 | Verification slower than the 5 s lock | Still one session | Missing. Needs MySQL |
| **Privacy** | | | |
| 18 | Search all logs for synthetic phone and code | No match outside the console sender | Partly |
| 19 | Provider error containing phone and key | Neither is logged | Partly, admin only |
| 20 | Production start with console sender | Start refused | **Fails**: no check exists |
| 21 | Audit row carries the request's correlation ID | IDs match | **Fails** (Code) |
| **Sessions** | | | |
| 22 | Refresh rotation, reuse, parallel refresh | One wins; reuse revokes the family | Tests exist. The database part was not run now |
| 23 | Logout, logout everywhere, deactivated account, removed role | Access ends on next request | Partly |
| 24 | Customer token on admin host, and the reverse | Refused | Tests exist |
| 25 | Idle session after 7 days, sixth session | Refused or oldest ended | **Not enforced** (Code) |
| **Delivery** | | | |
| 26 | Duplicate, late, unknown and forged callbacks | Ignored safely | Not built |
| 27 | Timeout after the provider accepted | No second SMS | Not built |

**Run in this audit:** the 60 existing database-free authentication unit tests, from the already compiled project: **60 passed, 0 failed**.

**Not performed:** tests needing MySQL or Redis, a real SMS provider, real phones, a load balancer or production.

## 17. Open business decisions

| # | Decision | Recommendation |
|---|---|---|
| 1 | SMS provider | AWS, after confirming the CIN question and a delivery trial. MSG91 as the alternative |
| 2 | Pricing plan | AWS pay-as-you-go. With MSG91, begin with the smallest listed pack: 5,000 for ₹1,250 plus GST |
| 3 | Backup provider at launch? | No. Prepare a manual switch, and add a second provider when volume justifies it |
| 4 | IP and phone limits | Section 7 |
| 5 | Code expiry and resend | Keep 5 minutes. Change resend waits to 30, 60, 120 s |
| 6 | Delivery callbacks in the first release? | With AWS, yes, because the events stay inside AWS. With MSG91, start with its reports and add callbacks later |
| 7 | Expected volume and budget | **Your input is needed:** sign-ins per month, and a daily spending limit |
| 8 | Response strategy | Option C in section 4.4 |
| 9 | Indian phone numbers only at launch? | Yes |
| 10 | Business type for DLT, and whether it has a CIN | **Your input is needed** |
| 11 | Session idle limit (7 days) and five sessions | Enforce both, or remove the settings |

## 18. Findings by priority

**P0** must be fixed before launch, **P1** before or shortly after launch, **P2** is an improvement.

| ID and severity | Finding and evidence | Current behaviour | Risk | Recommendation | Code change |
|---|---|---|---|---|---|
| **P0-1** Critical | No real SMS sender. `AuthInfrastructure.cs:112` | Production refuses every code | Nobody can sign in | Provider adapter from section 14 | Yes |
| **P0-2** Critical | No trusted client IP. No `UseForwardedHeaders`; simulated 5 of 30 | Users share one IP limit | Most sign-ins blocked | Trusted-proxy set-up from design document 23 | Yes |
| **P0-3** High | Sending happens inside the request. `AuthService.cs:160,184`; 2.64 s and 5.12 s against 2.01 s | Eligible administrators get slower answers | Administrator numbers can be found | Option C | Yes |
| **P0-4** High | Phone counter runs before the IP check and is shared by both hosts. `AuthService.cs:109-110`; simulated | Anyone can block any number | Targeted lockout, including administrators | New order, separate keys | Yes |
| **P0-5** High | No daily or global limit, and any country accepted. `IdentityModels.cs:22-36` | Unlimited total sending | Large SMS bill and bombing | Limits from section 7, +91 only | Yes |
| **P1-1** High | Console sender depends only on the environment name. `AuthInfrastructure.cs:21-24` | A wrong setting prints real codes | Account takeover by anyone who can read the logs | Explicit registration and start-up check | Yes |
| **P1-2** Medium | Provider exception not handled on the customer host. Measured | 500 after the full wait; cooldown still applies | Confusing failure | Timeout and contained errors | Yes |
| **P1-3** Medium | Unicode digits accepted. `IdentityModels.cs:27`; simulated | Several counters for one number | Limit bypass, if the provider normalises the digits | ASCII digits only | Yes |
| **P1-4** Medium | Redis count and expiry are separate. `RedisAuthRateLimiter.cs` | A crash can leave a permanent block | One user locked out | One atomic operation | Yes |
| **P1-5** Medium | `ServerVersion.AutoDetect` for each context. Measured 11 of 11 | One extra connection per database request | Slower and less stable | Fixed version from configuration | Yes |
| **P1-6** Medium | Verification limited only by phone and IP together. `AuthService.cs:224` | IP rotation avoids it; five attempts per code still apply | More guesses | Add a per-phone limit | Yes |
| **P1-7** Medium | No version check on challenge rows | Depends on a 5 s lock | Double use under heavy delay | Conditional update | Yes, maybe a migration |
| **P1-8** Medium | Idle limit, session limit and device ID not enforced. `AuthContracts.cs:52,75` | Unlimited sessions with 30-day tokens | A stolen token stays useful longer | Decide, then enforce | Yes |
| **P2-1** Low | Wrong message for expired codes. Measured | "Too many attempts" | Users confused | Return `otp_expired` | Yes |
| **P2-2** Low | Audit rows have random correlation IDs and no IP | Hard to trace | Slow investigation | Use request ID and hashed IP | Yes |
| **P2-3** Medium | Plain phone in Redis keys and in `PhoneLookupHash` | Name suggests a hash | Privacy, false confidence | Keyed hash | Yes, with a migration |
| **P2-4** Low | No clean-up of challenges, sessions and audit rows found | Data grows | Privacy, size | Retention job | Yes |
| **P2-5** Low | Log files tracked in Git; no code lines found | New runs could commit private data | Leak | Ignore and untrack | No, Git only |
| **P2-6** Low | Client may choose its correlation ID, up to 128 characters | Logs can be confused | Misleading traces | Restrict the format or replace it at the edge | Yes |
| **P2-7** Low | Mobile ignores `Retry-After` and uses a fixed 30 s | Timer can be wrong | User annoyance | Use the server's value | Yes, mobile |
| **P2-8** Low | `/health/ready` checks nothing | A broken instance may get traffic | Sign-in errors | Check MySQL and Redis | Yes |

**Suggested order after approval:** P0-4, P0-5, P1-3 and P1-4 together; then P0-2; then P0-1, P0-3, P1-1 and P1-2 with the provider adapter. DLT registration can run at the same time.

## 19. Files and configuration inspected

**Backend** (`backend/src`): `Identity/Application/{AuthService,AuthContracts}.cs`; `Identity/Domain/{IdentityModels,IdentityExtensions}.cs`; `Identity/Infrastructure/{AuthInfrastructure,RedisAuthRateLimiter}.cs`; `Dharma.Infrastructure/DependencyInjection.cs`, `Redis/*`, `Persistence/{DharmaDbContext,EfIdentityStore}.cs` and the transaction boundary; `Dharma.Api.Hosting/*`; `AuthController.cs` in both hosts; `CurrentAccess.cs`; `appsettings*.json` (no secret values are reproduced here).

**Tests:** authentication tests in `Dharma.Unit.Tests`, `Dharma.Admin.Api.Tests` and the integration tests.

**Mobile and portal:** `mobile/src/auth/{store,device,storage}.ts`, `mobile/app/(public)/{login,verify-otp}.tsx`, `OtpInput.tsx`, and the portal's error mapping.

**Documents:** `docs/architecture/` 14, 15, 16, 17, 22, 23; `docs/AI_PROJECT_STATUS.md`; the validation report of 21 December 2026.

**Evidence in this folder:** benchmark source and output, the discarded run, checksums of the official documents, Git state and unit-test result.

### Official sources, accessed 21 December 2026

| Topic | URL |
|---|---|
| TCCCPR 2018 | https://www.trai.gov.in/sites/default/files/2024-09/RegulationUcc19072018.pdf |
| Second Amendment | https://www.trai.gov.in/sites/default/files/2025-02/Regulation_12022025.pdf |
| Third Amendment | https://www.trai.gov.in/sites/default/files/2026-09/Regulation_18092026.pdf |
| Third Amendment, press release | https://www.trai.gov.in/sites/default/files/2026-09/PR_No119of2026.pdf |
| Fourth Amendment | https://www.trai.gov.in/sites/default/files/2026-11/Regulation_TCCCPR_04112026.pdf |
| Variable tagging, direction | https://trai.gov.in/sites/default/files/2025-11/Directions_18112025_0.PDF |
| Variable tagging, press release | https://www.trai.gov.in/sites/default/files/2025-11/PR_No.133_of_2025.PDF |
| Telemarketer chain | https://www.trai.gov.in/sites/default/files/2024-11/PR_No.80of2024.pdf |
| Link approval | https://www.trai.gov.in/sites/default/files/2024-10/PR_No.67of2024.pdf |
| DLT portals | https://www.ucc-bsnl.co.in/faq/ and https://www.vilpower.in/faq/ |
| AWS, India registration | https://docs.aws.amazon.com/sms-voice/latest/userguide/registrations-sms-senderid-india.html, with its `-register`, `-routes`, `-specify-ids`, `-support` and `-template-issues` pages |
| AWS, country blocking | https://docs.aws.amazon.com/sms-voice/latest/userguide/protect.html |
| AWS, delivery events | https://docs.aws.amazon.com/sms-voice/latest/userguide/configuration-sets-event-types.html |
| AWS, private endpoint | https://docs.aws.amazon.com/sms-voice/latest/userguide/vpc-interface-endpoints.html |
| AWS, spending limit | https://docs.aws.amazon.com/sms-voice/latest/userguide/awssupport-spend-threshold.html |
| AWS, sandbox | https://docs.aws.amazon.com/sms-voice/latest/userguide/sandbox.html |
| AWS, pricing page | https://aws.amazon.com/end-user-messaging/pricing/ |
| AWS, price file | https://d1.awsstatic.com/onedam/marketing-channels/website/aws/en_US/business-applications/approved/documents/End-User-Messaging-SMS-Prices.ebc340b4d416d90832dd59629c4792b0deb6f8bc.csv |
| AWS, short code | https://aws.amazon.com/sns/sms-pricing/ |
| MSG91, pricing | https://msg91.com/in/pricing/sms and https://msg91.com/in/pricing/otpwidget |
| MSG91, charging rules | https://msg91.com/help/all-service-deductions- |
| MSG91, API and webhook | https://docs.msg91.com/otp/sendotp.md and https://msg91.com/help/webhook-new |
| Exotel | https://developer.exotel.com/docs/sms-api/api-reference/send-sms, https://developer.exotel.com/docs/sms-api/api-reference/status-codes, https://developer.exotel.com/docs/sms-support/sms-pricing |
| Gupshup | https://docs.gupshup.io/docs/getting-started-with-sms-api and https://www.gupshup.ai/pricing |
| 2Factor | https://2factor.in/llms.txt and https://2factor.in/v4/services/bulk-sms-api.html |
| Twilio | https://www.twilio.com/en-us/sms/pricing/in, https://www.twilio.com/en-us/verify/pricing, https://www.twilio.com/en-us/guidelines/in/sms |
| Plivo | https://www.plivo.com/sms/pricing/in/ |
| Exchange rate (Unofficial reading) | https://www.nseindia.in/report-detail/rbi-reference-rate-statistics |

**Limits of this research.** The Jio, Airtel and Smartping portals did not show readable content. Several vendor pages were read through an automated reader, so confirm prices and contract terms with the vendor before signing.

## 20. Git status and confirmation of no application changes

| Item | Value |
|---|---|
| Branch | `feature/admin-panel-project` |
| HEAD | `6c88062ac3196e5d385da4238f55a9204755defd` |
| Stashes | Two, unchanged: `stash@{0}` "include file", `stash@{1}` "hardcoded otp" |
| Modified and untracked files | Full list in `evidence/git-status-end.txt`; all existed before this audit |
| Start and end comparison | 480 changed or untracked files: file list identical, content checksum identical |

- No application code, test, configuration, secret, migration or existing document was changed. `docs/AI_PROJECT_STATUS.md` was **not** updated, because this phase did not authorise it. It still describes Phase 1 as awaiting review.
- Nothing was staged, committed, pushed or stashed. No package was installed.
- No connection was made to Development, production, a real MySQL or a real Redis. The Customer API was not started. The benchmark's "MySQL" was a small fake server inside the benchmark itself.
- The records list 14 migrations applied to Development on 16 December 2026 and five pending on this branch. This was not checked by connecting, and no migration was applied.
- No SMS was sent, and no account, purchase or DLT registration was made.

**Work stops here. Implementation needs the product owner's explicit approval.**
