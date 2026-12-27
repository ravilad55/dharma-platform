# Dharma — Partnership-Aware Production OTP & Azure Readiness Review

Date: 2026-12-23 *(Revision 2 — Corrected & Finalised)*  
Branch: `feature/admin-panel-project`  
HEAD: `58c45609b7ac9c951cea67be7baaa284d7034913`  
Business Entity Context: **Partnership firm in India** *(registration status — registered vs unregistered — NOT assumed)*  
Mode: **STRICTLY READ-ONLY AUDIT**

Baseline report reviewed in full: [`dharma/test-results/production-otp-azure-architecture/20261223_115000/README.md`](../../production-otp-azure-architecture/20261223_115000/README.md)

## Change Log

| Date / Revision | Summary of Changes |
|---|---|
| **2026-12-23 (Rev 2)** | **1. TRAI legal correction (§2.2):** Distinguished Regulation 35A insertion (Third Amendment, 18 Sep 2026 — A2P *voice* termination charges) from its **deferred commencement** (Fourth Amendment, 4 Nov 2026, No. 09 of 2026 — awaits separate Gazette notification; none found as of 23 Dec 2026), separated independent existing DLT obligations, and marked operator template-category commencement as requiring written confirmation before registration.<br>**2. Lockout risk reassessment (§5):** Evaluated targeted phone-number DoS risk under the proposed phone request limits (`5/15m`, `10/24h`), cooldown/throttling/risk controls without permanent lockout, Admin vs Customer separation, spending cap + circuit breaker as an independent financial layer, and atomic Redis enforcement — **without inventing replacement numbers**.<br>**3. Partnership onboarding tightening (§2.1, §2.4):** Separated registered vs unregistered partnership rules and added explicit written-confirmation checklist before payment.<br>**4. Pricing & budget separation (§4, §6):** Separated confirmed published rates, estimates, eligibility assumptions, and quote-only items.<br>**5. Prioritized remaining decisions (§11 & final section):** Ordered by dependency and launch risk. |
| **2026-12-23 (Rev 1)** | Initial partnership-aware readiness review created. |

### Status Legend

- **VERIFIED** — supported by an authoritative source or actual project inspection.
- **RECOMMENDED** — technical recommendation, not product-owner approval.
- **AWAITING MY APPROVAL** — a business, financial, or deployment decision requiring explicit sign-off.
- **BLOCKED** — cannot proceed without missing information or external onboarding.
- **NOT VERIFIED** — evidence is insufficient; written confirmation required before payment or registration.

---

## 1. Executive Summary

1. **Partnership firm onboarding feasibility:** **VERIFIED** — An Indian partnership firm can onboard for **MSG91 SMS (DLT)**, **MSG91 WhatsApp**, and **Direct Meta WhatsApp Cloud API**, provided entity documents match character-for-character across all portals. However, **unregistered partnerships** face higher rejection risk if relying *only* on a partnership deed without a government-issued business proof (GSTIN, Udyam/MSME, or Shop & Establishment certificate). Written confirmation is required before paying any non-refundable fee.
2. **TRAI regulatory status (corrected in Rev 2):** **VERIFIED** — Existing DLT obligations (TCCCPR 2018, PE registration, headers, templates, PE–TM chain since Dec 2024, `#numeric#` variable tagging Nov 2025, `-S`/`-T`/`-P`/`-G` suffixes Feb 2025) are already active. The **Fourth Amendment (4 Nov 2026, Reg 9 of 2026)** deferred **Regulation 35A** (A2P voice call termination charges, inserted by the Third Amendment of 18 Sep 2026) to a future Gazette appointment date — **no subsequent commencement notification was found as of 23 Dec 2026**. The Third Amendment's separate 30/60/90-day SMS/consent/Service-message provisions are **not** suspended by Reg 35A's deferral, **but** confirm the exact live template category (`Service` vs `Transactional`) in writing with your DLT operator before submission.
3. **Provider architecture:** **RECOMMENDED: Option B (`MSG91 SMS` + `Direct Meta WhatsApp Cloud API`)** for zero recurring platform fee (₹0 vs ₹590/mo incl. GST), native HMAC-SHA256 webhooks (`X-Hub-Signature-256`), and multi-vendor resilience — **AWAITING MY APPROVAL** (Option A: `MSG91` for both remains a valid simpler alternative).
4. **Budget validation (`₹100/day` and `₹2,500/month` incl. GST & platform charges):** **VERIFIED** mathematically from published rates (**~7,726 OTPs/mo** Option A after month 2; **~10,113 OTPs/mo** Option B at a 70% SMS / 30% WA mix). Annual DLT registration (~₹3,540–₹5,900 incl. GST) is separate.
5. **Lockout risk finding:** **VERIFIED** — A raw phone-level cap (`5/15m`, `10/24h`), even checked after IP/IP+Phone limits, can still be exhausted by a distributed multi-IP attacker targeting one victim phone. **Risk-based mitigation (without permanent lockout)** and an independent spending-cap + circuit-breaker layer are detailed in §5.
6. **Azure readiness:** **BLOCKED** pending Azure Cloud Shell read-only subscription/SKU inspection (Azure CLI not installed locally) and budget approval.
7. **Existing project blockers retained:** Admin Portal `LoginPage.tsx` is still OTP-only (password backend exists in `58c4560`), Admin OTP remains available, `POST api/v1/auth/admin/login` is missing from `AdminEndpointPolicyTests.AnonymousAllowed`, and uncommitted QA-only files must be removed/isolated before Production.

---

## 2. Partnership-Specific Legal & Onboarding Checklist

> [!IMPORTANT]
> **Regulatory requirement vs provider policy:** TRAI TCCCPR mandates DLT registration for commercial SMS in India (**regulation**). Specific KYC upload forms, Aadhaar e-KYC, and document preferences are **provider/portal/Meta onboarding policies** — not statute. Obtain written confirmation before paying non-refundable fees.

### 2.1 Document & Registration Status Matrix

| Document / Proof | Required By | Registered Partnership | Unregistered Partnership | Status |
|---|---|---|---|---|
| **Firm PAN Card** | DLT + MSG91 KYC Policy | **Mandatory** | **Mandatory** | **VERIFIED** — Personal partner PAN is **NOT** accepted as entity proof. |
| **Partnership Deed** | DLT (+ Meta manual review only) | Signed & stamped copy | Valid stamp paper, signed by all partners; notarization recommended | **VERIFIED** — **Do NOT assume a deed alone will be accepted.** Meta automated verification routinely rejects standalone deeds. |
| **Certificate of Registration (Registrar of Firms)** | DLT + Meta (strong primary proof) | **Strongly preferred / requested** | Not available | **VERIFIED** — Significantly reduces rejection risk. |
| **GSTIN Certificate** | DLT + Meta + MSG91 | Strongly recommended | **Practically critical** | **VERIFIED** — Most reliably accepted automated proof for Indian entities on Meta & DLT. *(GST applicability depends on turnover/legal thresholds; not assumed here.)* |
| **Udyam / MSME, Shop & Establishment, Trade License, or IEC** | DLT + Meta (alternative govt proof) | Helpful secondary | **Essential if no GSTIN / RoF certificate** | **NOT VERIFIED** per portal — confirm acceptance in writing with chosen DLT operator, MSG91, and Meta before payment. |
| **Business Bank Statement / Utility Bill** | Meta secondary address proof | Firm name + exact address | Firm name + exact address | **VERIFIED** — Utility bill verifies **address only**, never legal name alone. |
| **Letter of Authorization (LoA)** | DLT Portal Policy | Firm letterhead, signed by mandated partners + stamp, using operator's exact template | Same | **VERIFIED** |
| **Authorized Signatory ID** | DLT + MSG91 KYC | PAN / Aadhaar / Passport / Voter ID of partner/employee named in LoA | Same | **VERIFIED** — MSG91 India e-KYC supports Aadhaar OTP linked to active mobile. |
| **Business Website / Domain** | Meta Verification Policy | Legal firm name in footer matching documents exactly | Same | **VERIFIED** — Reduces Meta verification rejection risk. |

### 2.2 Corrected TRAI Legal Analysis (Third & Fourth Amendments — Checked 2026-12-23)

*(Technical reading of official notifications — not legal advice.)*

| Legal Layer | Instrument / Date | Operational Status (as of 2026-12-23) | Relevance to Dharma SMS OTP |
|---|---|---|---|
| **Existing DLT obligations (independent)** | Principal TCCCPR Regulations, 2018 (6 of 2018) | **VERIFIED — ACTIVE** | Mandatory Principal Entity (PE) registration, Header/Sender ID registration, and Content Template approval before sending commercial SMS. |
| **PE–TM Chain linking** | TRAI Press Release No. 80/2024 (mandatory since 1 Dec 2024) | **VERIFIED — ACTIVE** | Must bind Dharma's PE ID to the SMS provider's Telemarketer chain ID on the DLT portal. |
| **Header suffixes (`-P`, `-S`, `-T`, `-G`)** | TCCCPR Second Amendment (12 Feb 2025) | **VERIFIED — ACTIVE** | Operators automatically append `-S` (Service), `-T` (Transactional), `-P` (Promotional), or `-G` (Government) based on template category. |
| **Template variable tagging (`#numeric#`)** | TRAI Direction (18 Nov 2025) | **VERIFIED — ACTIVE** | OTP variable must use `#numeric#` tagging; no unapproved URLs. |
| **Third Amendment — general / phased provisions** | TCCCPR Third Amendment, 2026 (**5 of 2026**, 18 Sep 2026; PR No. 119/2026) | **VERIFIED (phased text) / NOT VERIFIED (per-portal enforcement)** | Published with **30 / 60 / 90-day** staggered rollout (~18 Oct, ~17 Nov, ~17 Dec 2026). General updates (revised consent rules, inquiry windows, spam/AI monitoring, login/2FA OTPs treated as **Service `-S`** messages rather than bank-only `-T` Transactional) are textually separate from Regulation 35A — **NOT** directly deferred by the Fourth Amendment. **However, confirm in writing with your DLT operator which exact template category (`Service Implicit` / `Service` `-S` vs `Transactional` `-T`) is live on their portal before submitting Dharma's sign-up & login OTP template.** |
| **Regulation 35A — insertion** | Inserted by Third Amendment (**5 of 2026**, 18 Sep 2026) | **VERIFIED — INSERTED ONLY** | Covers **Application-to-Person (A2P) voice call termination charges** (up to ₹0.05/min between TAP and OAP) — **not** SMS OTP classification. |
| **Regulation 35A — commencement** | **TCCCPR Fourth Amendment, 2026 (09 of 2026, 4 Nov 2026, No. D-27/1/(7)/2026-QoS)** | **VERIFIED — DEFERRED (NOT IN FORCE)** | Fourth Amendment took effect on 4 Nov 2026 and explicitly states Regulation 35A *"shall come into force from such date as the Authority may, by notification in the Official Gazette, appoint."* **No subsequent Gazette appointment notification was found in official TRAI/web sources as of 23 Dec 2026** (**NOT VERIFIED** whether any non-indexed supplement exists — re-check eGazette/TRAI before voice A2P use). |

**Practical takeaway for Dharma:**
- Do **not** assume Regulation 35A is active — it is **deferred** and concerns A2P **voice** call charges anyway.
- Do **not** assume an old "Transactional OTP" guide is safe — **obtain written confirmation from your chosen DLT operator** on the active category (`Service -S` vs `Transactional -T`) and whether first-time sign-up OTPs qualify under that category before submitting templates.

### 2.3 Meta Business Portfolio, Verification & Authentication Template Eligibility

- **Business Portfolio & Verification (**VERIFIED**, Meta for Developers):**
  - New portfolios start at **250 unique WhatsApp user numbers per rolling 24-hour window** (shared across the portfolio).
  - Reaching the **2,000 unique users/24h tier** requires completing **one** of three official paths:
    1. **Meta Business Verification** (recommended — matching government documents), **or**
    2. **Partner-led business verification** through a BSP (e.g., MSG91), **or**
    3. **Quality Messaging Path:** 2,000 high-quality delivered business-initiated messages to unique users within 30 days.
  - **Authentication template eligibility:** **NOT VERIFIED** as guaranteed for an unregistered partnership prior to review — confirm directly in Meta Business Suite after submitting entity documents; BSP/Meta guidance indicates completing Business Verification / reaching the 2,000 tier unlocks Authentication templates, display name rendering, and higher tiers.
- **Exact name/address match:** Legal name and address in Meta Business Portfolio must match GSTIN/Udyam/RoF certificate **character-for-character** (including `"M/S"` if printed there).
- **Dedicated phone number:** Must not be active on standard WhatsApp or WhatsApp Business App when registered on Cloud API / MSG91.
- **Domestic India pricing condition:** `₹0.115`/delivered applies only to India-based businesses sending to `+91`. *Authentication-International* is far higher (~`₹2.49`) — verify domestic classification in WhatsApp Manager before sending.

### 2.4 Written Confirmations Required Before Any Payment

| Vendor / Portal | Written Question to Confirm Before Paying |
|---|---|
| **DLT Operator** (BSNL / Vilpower / Airtel / Jio) | (1) Exact documents accepted for our firm's registration status (registered vs unregistered, with/without GSTIN). (2) Exact PE fee, GST, validity (1 year vs one-time), and renewal fee. (3) Active OTP template category (`Service -S` vs `Transactional -T`) for **both login and first-time sign-up** OTPs. |
| **MSG91** | (1) Whether our exact firm documents qualify for **Live** SMS + WhatsApp accounts. (2) Exact SMS pricing slab, minimum recharge pack, **credit expiry/validity**, and billing rule for operator-failed SMS. (3) Whether **HMAC/cryptographic webhook signing** is supported. (4) Confirmation of Titan plan terms (₹500/mo + GST after 2 free months) and auto-recharge disabled by default. |
| **Meta** *(during onboarding)* | (1) Whether uploaded entity proof passes Business Verification. (2) Confirmation of domestic India Authentication rate eligibility (`₹0.115` vs International). (3) Approval of Dharma's Authentication template category/wording. |

---

## 3. MSG91 SMS vs MSG91 WhatsApp vs Direct Meta Comparison

| Criterion | **MSG91 SMS** | **MSG91 WhatsApp** (Option A) | **Direct Meta WA Cloud API** (Option B) |
|---|---|---|---|
| Partnership firm onboarding | Supported (KYC + DLT + PE–TM chain) | Supported (MSG91 KYC + Meta verification assisted as BSP) | Supported (Meta Business Portfolio + direct Meta verification + System User token) |
| Unregistered firm risk | Depends on GSTIN/Udyam/Shop Act (**NOT VERIFIED** without GST/RoF) | Same Meta document rules underneath | Same Meta document rules underneath |
| Fixed monthly platform fee | ₹0 (OTP widget free with custom DLT) | **₹500/mo + 18% GST = ₹590/mo** *(first 2 months free)* | **₹0/mo** |
| Per-OTP rate (India, excl. / incl. 18% GST) | Published `₹0.25` / **`₹0.295`** (5k slab) → `₹0.20` / **`₹0.236`** (~16.5k+) | Published `₹0.115` / **`₹0.1357`** delivered | Published `₹0.115` / **`₹0.1357`** delivered |
| Webhook security | **NOT VERIFIED** (no HMAC documented publicly) | **NOT VERIFIED** (no HMAC documented publicly) | **VERIFIED** (`X-Hub-Signature-256` HMAC-SHA256) |
| Operational complexity | Low | Low (unified dashboard & wallet with SMS) | Medium (separate Meta app, token, billing card) |
| Single-vendor failure risk | — | **Higher** (same wallet/outage takes down SMS + WA) | **Lower** (independent vendor from MSG91 SMS) |
| Android OTP template UX | Standard SMS | Copy-code template | Direct access to Meta one-tap / zero-tap autofill features |

### Recommendation (**RECOMMENDED**, **AWAITING MY APPROVAL**)
- **Option B (`MSG91 SMS` + `Direct Meta Cloud API` for WhatsApp):** Saves **₹7,080/year** (incl. GST), eliminates correlated single-vendor outage risk, and provides HMAC-SHA256 signed webhooks natively.
- **Option A (`MSG91` for both):** Reasonable fallback only if you prioritize single-dashboard simplicity during the 2-month free intro period.
- Both options use the exact same provider-independent interfaces: `ISmsOtpProvider`, `IWhatsAppOtpProvider`, `IOtpDeliveryRouter`, and `IOtpDeliveryOutbox`.

---

## 4. Verified Provider Pricing & Source Links (Checked 2026-12-23)

Clearly separated by pricing certainty:

### A. Confirmed Published Prices (**VERIFIED — Official**)
- **MSG91 WhatsApp Auth (India):** `₹0.115` per delivered message (Meta pass-through, 0% markup) + **`₹500/month`** Titan platform fee per number (first 2 months free — onboarding month + next calendar month); **+ 18% GST**.
- **Direct Meta WA Cloud API (India domestic):** `₹0.115` per delivered Authentication template + **`₹0/month`** platform fee; **+ 18% GST**.
- **MSG91 SMS (India):** Tiered published slabs — starts at **`₹0.25/SMS`** at ~5,000 SMS, scales down (~`₹0.20` at 16,500+; lower slabs at higher volumes); **+ 18% GST**.

### B. Estimates / Portal-Dependent Fees (**NOT VERIFIED** until checkout)
- **DLT Principal Entity registration fee:** BSNL/operator guides cite ~`₹3,000–₹5,000` + 18% GST (**~₹3,540–₹5,900**), non-refundable. **Renewal vs one-time wording conflicts** across operator FAQs.
- **MSG91 SMS carrier-failed billing & credit expiry:** Official pages conflict on whether operator-failed SMS are charged vs refunded, and prepaid credit expiry is not stated on the pricing page.

### C. Eligibility Assumptions & Quote-Only Items
- **Meta domestic vs international rate:** `₹0.115` assumes India-based entity sending to `+91`. *Authentication-International* (~`₹2.49`) is much higher.
- **MSG91 enterprise slabs (`₹0.13–₹0.16`):** Quote-only / high-volume commitment; **not** applicable at launch scale.
- **Exotel SMS (alternative):** Quote-based base plans + per-SMS quote + ~`₹0.025`/SMS DLT pass-through (+ 18% GST).

### Sources Checked (2026-12-23)
- TRAI Third Amendment (18 Sep 2026, 5 of 2026, PR No. 119/2026): https://www.trai.gov.in/
- TRAI Fourth Amendment (4 Nov 2026, 09 of 2026, No. D-27/1/(7)/2026-QoS): https://www.trai.gov.in/
- BSNL DLT Portal & FAQ: https://www.ucc-bsnl.co.in/faq/
- MSG91 SMS Pricing & Help: https://msg91.com/pricing/sms and https://docs.msg91.com/
- MSG91 WhatsApp Pricing & Titan Plan: https://msg91.com/pricing/whatsapp
- Meta WhatsApp Pricing: https://developers.facebook.com/docs/whatsapp/pricing
- Meta Messaging Limits: https://developers.facebook.com/docs/whatsapp/messaging-limits
- Meta Business Verification Documents: https://www.facebook.com/business/help/159334372093366

---

## 5. Exact Section 7/8 Security Thresholds & Phone-Lockout Risk Reassessment

> [!NOTE]
> **Section reference note:** In `production-otp-azure-architecture/20261223_115000/README.md`, **Section 7** describes the five P0 security blockers and **Section 8** (`§8.1` / `§8.2`) contains the numerical thresholds below. No replacement numerical thresholds are invented here.

### 5.1 Proposed Thresholds Extracted Verbatim

| Limit | Exact Proposed Value (`§8.1`) | Security Purpose | Legitimate-User Block Risk | Host Scope | Status |
|---|---|---|---|---|---|
| IP outer limit (Customer) | **30 requests / 15 min** (IPv6 `/64`) | Outer anti-abuse shield without blocking NAT/offices/carrier CGNAT | Low (vs current 5/15m) | Customer host | **AWAITING MY APPROVAL** |
| IP outer limit (Admin) | **10 requests / 15 min** | Restricts staff-login abuse/enumeration | Very low | Admin host | **AWAITING MY APPROVAL** |
| IP + Phone pair | **3 requests / 15 min** | Stops a single IP draining a victim's phone quota | Very low | Per host | **AWAITING MY APPROVAL** |
| Phone burst (sent codes) | **5 codes / 15 min** *(only after IP & IP+Phone pass)* | Caps OTP bombing of one phone | **Medium under distributed multi-IP attack (see §5.2)** | Per host | **AWAITING MY APPROVAL** |
| Phone daily | **10 codes / 24 h** | Caps sustained OTP bombing of one phone | **Medium under distributed multi-IP attack (see §5.2)** | Per host | **AWAITING MY APPROVAL** |
| Resend cooldown | **30 s → 60 s → 120 s** (progressive) | Slows rapid resend clicks | Very low | Per host + challenge chain | **AWAITING MY APPROVAL** |
| Verification attempts / code | **5 wrong attempts** per challenge | Blocks 6-digit brute force | Very low | Existing code (**VERIFIED**) | **VERIFIED** / **RECOMMENDED** |
| Verify per phone (any IP) | **15 attempts / 15 min** | Closes IP-rotation guessing across challenges | Low | Per host | **AWAITING MY APPROVAL** |
| Verify per IP | **60 attempts / 15 min** | Limits distributed guessing from one IP | Very low | Per host | **AWAITING MY APPROVAL** |
| Refresh per IP | **120 requests / 15 min** | Protects token refresh endpoint | Negligible | Per host | **AWAITING MY APPROVAL** |
| Global spending cap | `§8.2` replaced by Task 4 proposal (**₹100/day, ₹2,500/mo** incl. GST & platform fees) | Independent financial ceiling against pumping/runaway bill | Stops new OTPs at 100% until reset or manual raise | Combined / per channel | **AWAITING MY APPROVAL** |

### 5.2 Phone-Number Lockout Risk Evaluation (Explicit Answers)

1. **Can the proposed phone request limits (`5/15m`, `10/24h`) permit targeted OTP denial of service?**
   - **Yes — VERIFIED residual risk.** Checking IP (`30/15m`) and IP+Phone (`3/15m`) **first** completely stops a *single* attacker IP (or already-blocked IP) from draining a victim's quota. However, a **distributed attacker using many IP addresses** (e.g., 4+ IPs × 3 requests) can still hit the victim's `5/15m` or `10/24h` phone cap and temporarily block the legitimate user from receiving OTPs.
   - It is a **temporary** window block (15 min / 24 h), **never** a permanent account lockout, and **never** invalidates an already signed-in session.
2. **How cooldowns, temporary throttling, and risk-based controls reduce abuse without permanent lockout:**
   - **Progressive cooldown (`30s → 60s → 120s`)** slows down repeated sends cleanly without permanently disabling login.
   - **Risk-based step-up (recommended future control, NOT invented as numeric threshold):** When a phone approaches its burst/daily cap *from unfamiliar IPs*, require an app-integrity/CAPTCHA challenge (e.g., Play Integrity on Android / Turnstile on web) or allow login via a **different channel / already-trusted device session** rather than hard-locking the account.
   - **No permanent lockouts** from unauthenticated `request-otp` calls.
   - **Admin recovery invariant:** Even if an attacker hits the Admin phone OTP cap, **Admin username/password login remains completely unaffected** (separate rate-limit keys and credential path).
3. **Should limits differ between Admin and Customer hosts?**
   - **Yes — VERIFIED & RECOMMENDED.** Separate Redis key namespaces (`cust:` vs `admin:`) ensure customer-facing abuse can never touch Admin OTP counters. Admin IP limit (`10/15m`) is intentionally tighter than Customer IP limit (`30/15m`).
4. **Independent financial safety layer (spending cap + provider circuit breaker):**
   - **Yes — RECOMMENDED.** Daily/monthly spending caps (`₹100/day`, `₹2,500/mo`) **plus** an automatic **provider circuit breaker** (trip on sustained 5xx/429/timeout spikes so failed attempts do not burn retry storms or outbox backlogs) operate independently of per-phone and per-IP limits.
5. **Atomic Redis enforcement:**
   - **Mandatory — currently a gap (**VERIFIED**).** `RedisAuthRateLimiter.cs:12-14` runs `StringIncrementAsync` and `KeyExpireAsync` as **two separate commands** (a crash between them can leave a key with no TTL = permanent lockout!). Production must use a **single atomic Redis Lua script** combining `INCR` + conditional `EXPIRE`, plus HMAC-SHA256 hashed phone keys and trusted `UseForwardedHeaders` + `X-Origin-Verify`.

---

## 6. OTP Business Decisions & Budget Revalidation

*(All items remain **RECOMMENDED** / **AWAITING MY APPROVAL** — none treated as already approved.)*

| Item | Proposed Setting | Status |
|---|---|---|
| Default channel | **SMS** | **RECOMMENDED** / **AWAITING MY APPROVAL** |
| Alternative channel | **WhatsApp** (manually selected by user) | **RECOMMENDED** / **AWAITING MY APPROVAL** |
| Automatic fallback | **None** in V1 | **RECOMMENDED** / **AWAITING MY APPROVAL** |
| Country scope | **India (`+91`) ASCII mobile numbers only** | **RECOMMENDED** / **AWAITING MY APPROVAL** |
| Auto-recharge | **Disabled** (manual prepaid top-up only) | **RECOMMENDED** / **AWAITING MY APPROVAL** |
| Combined budget | **₹100/day** and **₹2,500/month** *(incl. 18% GST & platform fees)* | **AWAITING MY APPROVAL** |
| Spending alerts | **50% / 80% / 100%** of daily & monthly budgets | **RECOMMENDED** / **AWAITING MY APPROVAL** |

### Recalculated Budget Math (Published Rates + 18% GST)

| Line Item | Unit Rate (incl. 18% GST) | Fixed Monthly Fee (incl. GST) | Remaining Variable Budget (from ₹2,500/mo) | Max Monthly Volume (70% SMS / 30% WA, blended `₹0.2472`/OTP) | Max Monthly Volume (100% SMS) | Max Monthly Volume (100% WA) |
|---|---:|---:|---:|---:|---:|---:|
| **Option B** (`MSG91 SMS` + `Direct Meta WA`) | SMS `₹0.295` · WA `₹0.1357` | **₹0** | **₹2,500** | **~10,113 OTPs** | **8,474 SMS** | **18,423 WA** |
| **Option A** (`MSG91` both, months 1–2 free intro) | SMS `₹0.295` · WA `₹0.1357` | **₹0** *(2-mo promo)* | **₹2,500** | **~10,113 OTPs** | **8,474 SMS** | **18,423 WA** |
| **Option A** (`MSG91` both, month 3+) | SMS `₹0.295` · WA `₹0.1357` | **₹590** (`₹500 + GST`) | **₹1,910** | **~7,726 OTPs** | **6,474 SMS** | **14,075 WA** |

- **Daily cap (`₹100/day` incl. GST):** ~**338 SMS-only**, **736 WA-only**, or **~404 mixed OTPs/day** (`283 SMS + 121 WA = ₹99.90`).
- **Prepaid pack reality (Option A):** 1× 5,000 SMS slab (`₹1,250 + GST = ₹1,475`) + Titan fee (`₹590`) = **`₹2,065`**, leaving **`₹435`** (~3,205 WA OTPs) inside ₹2,500/mo.
- **Realistic launch example (1,500 sign-ins/mo × 1.3 OTPs = 1,950 OTPs; 70% SMS / 30% WA):**
  - Variable: `1,365 SMS (₹402.68) + 585 WA (₹79.38) = ₹482.06` incl. GST.
  - Option B total: **`₹482.06/mo`** (~19% of budget).
  - Option A total (month 3+): **`₹1,072.06/mo`** (~43% of budget).
- **Separate compliance cost (NOT inside ₹2,500/mo):** Annual/one-time DLT PE registration (~`₹3,540–₹5,900` incl. GST). If amortized monthly (`₹492/mo` at `₹5,900/12`), Option A variable headroom drops to **`₹1,418/mo`** (~5,736 mixed OTPs).
- **At 100% cap:** No further provider calls; Customer API returns `503 otp_service_unavailable`; Admin API returns generic `202` + audit + critical alert (**Admin password login keeps working!**); active sessions unaffected.

---

## 7. Azure Cloud Shell Read-Only Commands

Run in **Azure Cloud Shell** (https://shell.azure.com). **All commands are strictly read-only.** Do **not** share tokens or secrets.

```bash
# 1. Active subscription & tenant
az account show --query "{name:name,id:id,state:state,tenantId:tenantId,userType:user.type}" -o table

# 2. RBAC permissions on the active subscription
az role assignment list --assignee "$(az ad signed-in-user show --query id -o tsv)" --query "[].{role:roleDefinitionName,scope:scope}" -o table

# 3. Existing resource groups and resources
az group list --query "[].{name:name,location:location}" -o table
az resource list --query "[].{name:name,type:type,location:location,rg:resourceGroup}" -o table

# 4. Resource provider registration status (READ-ONLY — do NOT run 'az provider register')
az provider list --query "[?contains(['Microsoft.App','Microsoft.DBforMySQL','Microsoft.Cache','Microsoft.ContainerRegistry','Microsoft.KeyVault','Microsoft.Storage','Microsoft.Network','Microsoft.Cdn','Microsoft.OperationalInsights','Microsoft.Insights','Microsoft.Web'], namespace)].{namespace:namespace,state:registrationState}" -o table

# 5. India region availability & zones
az account list-locations --query "[?contains(['centralindia','southindia','indiasouthcentral'], name)].{name:name,display:displayName,zones:availabilityZoneMappings}" -o table

# 6. MySQL Flexible Server 8.4 SKUs in Central India
az mysql flexible-server list-skus --location centralindia --query "[0].supportedFlexibleServerEditions[?name=='GeneralPurpose' || name=='Burstable'].{edition:name,skus:supportedServerVersions[?name=='8.4'].supportedSkus[].name}" -o json

# 7. Redis offerings check
az redis list-skus --location centralindia -o table 2>/dev/null || echo "Check Azure Portal 'Products available by region' for Azure Managed Redis Balanced B1/B3 HA in Central India"

# 8. Regional compute quota & service locations
az vm list-usage --location centralindia --query "[?contains(name.value,'TotalRegional') || contains(name.value,'standardDD') || contains(name.value,'standardB')].{name:name.localizedValue,current:currentValue,limit:limit}" -o table
az provider show -n Microsoft.App --query "resourceTypes[?resourceType=='managedEnvironments'].locations" -o table
az provider show -n Microsoft.Cdn --query "resourceTypes[?resourceType=='profiles'].locations" -o table
az provider show -n Microsoft.Web --query "resourceTypes[?resourceType=='staticSites'].locations" -o table
```

*Excluded (state-changing):* `az group create`, `az provider register`, `az deployment group create`, `az account set`, `az mysql flexible-server create`, `az redis create`.

---

## 8. Azure Region, SKU & Cost Assessment

- **Subscription & SKU availability:** **NOT VERIFIED** (must run §7 Cloud Shell checks).
- **Recommended region:** **`centralindia` (Pune)** (**RECOMMENDED**; fallback: `southindia`).
- **Estimated monthly costs (USD 1 ≈ ₹92.7, Dec 2026 — ESTIMATES ONLY, not subscription quotes):**
  - **Minimum Production** (Container Apps warm, MySQL Flex 8.4 GP `D2ds_v4/v5` Zone-Redundant HA, Azure Managed Redis `Balanced_B1` 2-node HA, ACR Basic, Blob `Standard_ZRS`, Key Vault, SWA Free, Front Door Std `$35` + custom WAF, Log Analytics/App Insights): **~$447 – $587/mo (~₹41,400 – ₹54,400 excl. GST; ~₹48,900 – ₹64,200 incl. 18% GST)** — **AWAITING MY APPROVAL**.
  - **Recommended Production** (Redis `Balanced_B3` HA, ACR Std, SWA Std `$9`, larger warm API/worker compute): **~$594 – $787/mo (~₹55,100 – ₹73,000 excl. GST; ~₹65,000 – ₹86,100 incl. 18% GST)** — **AWAITING MY APPROVAL**.
  - *(OTP budget of ₹2,500/mo incl. GST is separate from Azure infrastructure.)*

---

## 9. Existing Project Readiness Findings (**VERIFIED** from Source Inspection)

| # | Finding | Status | Exact File Path(s) |
|---|---|---|---|
| 1 | Admin Portal login UI is still **OTP-only** (password backend exists in `58c4560`, approved as primary method) | **VERIFIED — GAP** | `admin/src/features/auth/LoginPage.tsx` (OTP only) vs `backend/src/Dharma.Admin.Api/Controllers/AdminPasswordLoginController.cs` & `Identity/Application/AdminPasswordAuthService.cs` |
| 2 | Admin OTP alternative remains available | **VERIFIED — YES** | `backend/src/Dharma.Admin.Api/Controllers/AuthController.cs` |
| 3 | `POST api/v1/auth/admin/login` missing from endpoint-policy allowlist | **VERIFIED — FAILING TEST** | `backend/tests/Dharma.Admin.Api.Tests/AdminEndpointPolicyTests.cs:25-33` (`AnonymousAllowed`) |
| 4 | QA-only OTP files/configs exist uncommitted (fail closed in Prod, **must be removed/isolated before Production**) | **VERIFIED — CLEANUP PENDING** | `Identity/Infrastructure/QaOtpDeliveryProvider.cs`, `Dharma.Api/appsettings.QA.json`, `Dharma.Admin.Api/appsettings.QA.json`, `Dharma.Unit.Tests/QaOtpDeliveryProviderTests.cs`, `infra/azure/qa/`, `mobile/app.config.js`, `mobile/src/features/qa/QaEnvironmentBanner.tsx`, `mobile/scripts/build-qa-apk.ps1` |
| 5 | `SecureRandomOtpCodeGenerator` & provider-independent ports reusable | **VERIFIED — YES** | `Identity/Application/AuthContracts.cs` |
| 6 | Async OTP outbox & Key Vault envelope encryption design | **VERIFIED (conceptual)** / **NOT VERIFIED (low-level spec)** | Prior report `§6`; still needs exact KEK caching TTL, `runtime-user-grants.sql` table entry (`SELECT/INSERT/UPDATE`, no `DELETE`), webhook mapping, and `otp_challenges` row-version column before Step 1 coding |

---

## 10. Production Security Blockers

| ID | Blocker | Status |
|---|---|---|
| **P0-1** | Synchronous OTP send → timing/account-enumeration leak (must move to durable outbox) | **BLOCKED** (design ready) |
| **P0-2** | No `UseForwardedHeaders` / `X-Origin-Verify` + shared IP limit (25/30 NAT users blocked) | **BLOCKED** (design ready) |
| **P0-3** | Phone counter incremented before IP limit & shared across hosts; distributed multi-IP lockout risk (§5.2) | **BLOCKED** (design ready) |
| **P0-4** | No daily/monthly spending cap or provider circuit breaker | **BLOCKED** (awaiting budget sign-off) |
| **P0-5** | Unrestricted country codes & Unicode digits accepted (`PhoneNumber.TryCreate`) | **BLOCKED** (design ready) |
| **P1-A** | Admin Portal password-login UI missing + `AdminEndpointPolicyTests` allowlist missing `POST api/v1/auth/admin/login` | **BLOCKED** |
| **P1-B** | `RedisAuthRateLimiter` non-atomic `INCR`+`EXPIRE` (potential permanent TTL-less key on crash) | **BLOCKED** |
| **P1-C** | Plain phone in Redis keys, `otp_expired` error-code bug, constant mobile `deviceId`, `TD-1` `ServerVersion.AutoDetect` | **BLOCKED** |
| **P1-D** | `ProductImageStorage` lacks `AzureBlob` adapter; `runtime-user-grants.sql` untested on Azure MySQL 8.4 | **BLOCKED** |
| **P1-E** | DLT PE/Header/template & PE–TM chain; Meta Business Verification & Auth template eligibility | **BLOCKED** (external onboarding) |
| **P1-F** | Google Play prerequisites (privacy policy, account deletion, upload key, `TS5101`, `absoluteFillObject`) | **BLOCKED** |

---

## 11. Remaining Business Decisions — In Priority Order (**AWAITING MY APPROVAL**)

1. **[Priority 1 — Blocks external onboarding]** **Partnership document inventory** *(confirm types held, do NOT share numbers/files)*: Registered (RoF) vs unregistered? Firm PAN? GSTIN (or Udyam/MSME/Shop Act)? Website/domain with legal firm name?
2. **[Priority 2 — Blocks provider onboarding & Step 3/4]** **Provider Option:** **Option B** (`MSG91 SMS` + `Direct Meta Cloud API` — recommended) vs **Option A** (`MSG91` for both).
3. **[Priority 3 — Blocks Step 1/2 code]** **OTP Channel & Policy:** Confirm SMS default / WhatsApp manual / no automatic fallback / `+91` India-only / no auto-recharge.
4. **[Priority 4 — Blocks P0-4 implementation]** **OTP Budget Approval:** Confirm **`₹100/day` and `₹2,500/month`** (incl. 18% GST & platform fees), alerts at **50% / 80% / 100%**, and confirm DLT annual fee (~₹3,540–₹5,900) is budgeted separately.
5. **[Priority 5 — Blocks P0-2/P0-3 implementation]** **Security Thresholds (§5.1):** Approve exact numeric limits (IP `30/15m` customer, `10/15m` admin, IP+Phone `3/15m`, Phone `5/15m` & `10/24h`, cooldown `30/60/120s`, verify `5/code`, `15/15m` phone, `60/15m` IP, refresh `120/15m`) — and confirm whether you want a risk-based CAPTCHA/Play Integrity step-up when distributed traffic hits phone caps.
6. **[Priority 6 — Blocks Step 1 cleanup]** **QA Cleanup Approval:** Confirm removing uncommitted QA-only files when Step 1 begins.
7. **[Priority 7 — Blocks Azure IaC & Step 5]** **Azure Cloud Shell output (§7) + Region & Monthly Budget:** Share non-secret Cloud Shell SKU/quota output and approve `centralindia` + Minimum (`~₹49k–₹64k/mo`) vs Recommended (`~₹65k–₹86k/mo`) incl. GST (or ask to evaluate MySQL `B2s` HA beta sizing).
8. **[Priority 8 — Blocks DNS / Front Door / Meta verification]** **Domain ownership:** Confirm exact domains for `api.<domain>`, `admin.<domain>`, and legal firm footer site.

---

## 12. Recommended Next Implementation Phase (With Prerequisites)

**Step 1 (Local Code Only — After Approvals 2–6 Above):**
1. Clean up uncommitted QA-only files (`QaOtpDeliveryProvider.cs`, `appsettings.QA.json`, `QaEnvironmentBanner.tsx`, `build-qa-apk.ps1`, `infra/azure/qa/qa.bicepparam.example`).
2. Add `ISmsOtpProvider`, `IWhatsAppOtpProvider`, `IOtpDeliveryRouter`, `IOtpDeliveryOutbox`, encrypted payload schema, atomic Redis Lua rate limiter, forwarded-header trust, `+91` ASCII policy, spending-cap + circuit breaker, and `otp_expired` fix.
3. Fix `AdminEndpointPolicyTests` allowlist for `POST api/v1/auth/admin/login` and wire up Admin Portal password-login UI (keeping Admin OTP alternative).

**In parallel (External, After Approvals 1–2):**
- Obtain written confirmations from DLT operator, MSG91, and Meta (§2.4), then start DLT PE + Meta Business Portfolio / Verification.
- Run the read-only Azure Cloud Shell checks (§7).

---

## Read-Only Verification & Git State

- **Branch:** `feature/admin-panel-project` | **HEAD:** `58c45609b7ac9c951cea67be7baaa284d7034913`
- **Stashes preserved untouched:** `stash@{0}` and `stash@{1}`
- **Zero** source, config, migration, test, database, provider, Meta, DLT, or Azure changes made.
- **Only file updated:** `dharma/test-results/production-otp-azure-partnership-readiness/20261223_120000/README.md`
