# Stage 1: Android release foundation and business decision alignment

Date: 2026-12-21. Inspection and planning only. No source, database, account or configuration was changed.

Paths are relative to `dharma/`. "Doc 28" means `docs/architecture/28-inventory-management.md`; "28-C" is `28-stage-c-checkout-design.md`.

**How to read this.** Sections 2 to 9 separate **Facts** (seen in code, documents or test results) from **Recommendations**. Sections 4 and 5 are proposals. Nothing in them exists yet unless it says so.

## Summary

| Class | Count |
|---|---|
| P0 production blocker | 11 |
| P1 high priority | 9 |
| P2 improvement | 4 |

1. **The three decisions fit the code.** Nothing in the code prevents them. Several documents contradict them and must be updated (section 11).
2. **Cash on Delivery already has a design** (doc 28 §9), but none of it is built. There is no payment field, status, table or endpoint.
3. **New finding: a shop cannot fulfil an order today.** Staff have no order list, no order page in the portal and no access to the delivery address. No action marks an order as delivered. This matters more for COD than the payment field itself.
4. **No customer quantity limit exists in the code.** Stock protection does not depend on one.
5. **The TypeScript failure is not harmless.** It hides all other type errors, and one of them is a visible Android defect.

## 1. Verified Git and environment state

| Item | Value |
|---|---|
| Branch / HEAD | `feature/admin-panel-project` / `4669a8b81febe15848fead857a0367f1c79020ba`, as expected |
| Working tree before this stage | One untracked file: the previous audit report, `test-results/android-release-readiness/20261221_111234/README.md` |
| Stashes | Two, unchanged |
| Backend and portal code | Unchanged since `0765fd6`, so the test results of stages C6 and C7 still describe them |
| Expo / React Native / TypeScript | 57.0.23 / 0.86.3 / 6.0.3 |
| Android toolchain | JDK 17.0.21.1, SDK 36, build-tools 36.0.0, NDK 27.1, Gradle 9.3.1 in `C:\dharma-android` |

## 2. Application identity

### Facts

| Item | In the repository | In the generated build copy (`C:\dharma-android\app`) |
|---|---|---|
| Application ID | **Not configured** | `com.ravilad.dharmamobile` |
| Namespace | Not configured (generated from the application ID) | `com.ravilad.dharmamobile` |
| Version name / code | Only `0.1.0` in `package.json` / none | 0.1.0 / 1 |
| Display name | None | `dharma-mobile` |
| Launcher icon | None | Expo template icon, unchanged |
| Adaptive icon | None | None |
| Splash screen | None | Expo template image, unchanged |
| Deep links | None | None; only the launcher entry |
| Notifications | No library, icon or permission | None |

- The approved ID is technically valid, and **no conflict was found**. Whether it is still free on Google Play needs the Play Console.
- The ID is therefore approved but **not yet consistently configured**. It survives only in a scratch folder.

| ID | Class | Finding |
|---|---|---|
| A1 | **P0** | The approved application ID is missing from `mobile/app.json` |
| A2 | **P0** | Name, icon and splash screen are still Expo defaults |

**Recommendation.** Put the ID, name, version, version code, icon, adaptive icon and splash screen into `app.json`. Keep generating the native project; do not edit it by hand.

## 3. Payment architecture assessment

### Facts: how ordering works today

1. The app stores a request key and the address on the device, then sends `POST /api/v1/orders` with the address ID and `Idempotency-Key`.
2. In **one database transaction**, the server locks the cart, looks up the key, checks products and prices, saves the order as `Pending`, reserves the stock and empties the cart.
3. The stock is held for 24 hours. If nobody confirms, the system cancels the order and releases the stock.
4. Staff may confirm, start processing, mark ready and dispatch, through the Admin API only.

| Question | Answer | Evidence |
|---|---|---|
| Payment fields or statuses? | **None** in tables, API answers or the app | `OrderRecords.cs`, `OrderHistory.cs`, `mobile/src/api/orders.ts` |
| Gateway integration? | **None.** The Payment module has project files and no code | `backend/src/Payment/` |
| Payment endpoints? | None. The paths in doc 05 are plans | Controllers of both APIs |
| Does the app mention payment? | Only "Secure Payments" in the introduction and "Total Payable" in the price summary. No method is shown | `onboarding-3.tsx:53`, `PriceSummary.tsx:20` |
| Cancellation and payment? | No connection. Cancelling only releases stock | `OrderActions.cs:266-274` |
| Who may cancel? | The customer while `Pending`; staff until dispatch | `OrderActions.cs:253`, `Order.cs:74-86` |
| Are order creation and payment separate? | There is only order creation | – |
| Are retries safe? | **Yes.** The same key and address return the first order; the key also survives an app restart | `OrderCheckout.cs:184-195`, `checkoutStore.ts` |
| Duplicate payment callbacks? | Nothing handles them, because no callbacks exist. Doc 28 §7.5 asks for a unique index on the provider's event ID | Doc 28 §7.5 |
| Can COD and online payment coexist? | **Yes, by design:** method and payment status belong in separate columns, not in the order status (doc 28 §7.2, T10). They need different rules for deadline, confirmation and cancellation | Sections 4 and 5 |

### Facts: fulfilment gaps

| Gap | Evidence |
|---|---|
| Staff cannot list orders. The API returns one order, if its internal ID is known | `AdminOrdersController.cs:16-27`, `PartnerOrdersController.cs` |
| Staff cannot see the delivery address or contact phone. The answer deliberately has "No customer contact data" | `OrderActionContracts.cs:146-159` |
| The portal's order pages are placeholders | `admin/src/app/routes.tsx:69-72, 101`, `planned/modules.ts` |
| **No action leads to `Delivered`.** The rule exists in the domain, but no service or endpoint uses it | `OrderActionContracts.cs:10-19`, `Order.cs:54` |
| No action for a refused or failed delivery. After dispatch, an order cannot be cancelled | `Order.cs:72-86` |
| Nobody is told about a new order | Notification module is empty |

In practice, every order placed through the app would be cancelled after 24 hours, unless somebody finds its internal ID and calls the API directly.

| ID | Class | Finding |
|---|---|---|
| B1 | **P0** | No payment method or payment status exists, so COD is not supported |
| B2 | **P0** | Staff cannot find orders or see where to deliver them |
| B3 | **P0** | Orders cannot be completed or recorded as failed deliveries, so cash cannot be recorded |
| B4 | **P0** | No online payment exists, and no provider is chosen |

B4 blocks a release that must offer both methods. A first release with COD only would need an explicit decision (section 11, question 1).

*B2 and B3 were not in the previous audit. That audit looked at the customer journey and missed them.*

## 4. Proposal A: Cash on Delivery

Based on doc 28 §9. **Nothing here is implemented.**

### Flow

| Step | Order | Payment status | Stock |
|---|---|---|---|
| 1. Customer chooses COD and places the order | `Pending`, 24 h | `DueOnDelivery` | Reserved |
| 2. Shop confirms | `Confirmed` | `DueOnDelivery` | Reserved, no deadline |
| 3. Shop processes, marks ready, dispatches | `OutForDelivery` | `DueOnDelivery` | Deducted at dispatch |
| 4a. Delivered, **full amount received** | `Delivered` | `Collected` | – |
| 4b. Refused or nobody home | `Cancelled` with reason | Nothing collected | Unchanged until the goods are back |
| 5. Goods return and are inspected | `Cancelled` | – | Return recorded |
| Cancelled or expired before dispatch | `Cancelled` | Nothing collected | Released |

### Changes

**Backend**
- **Migration:** payment method and status on `orders`, plus collection time and person. Existing orders keep an empty method; their handling is open question B10 of doc 28. The database allows only the present action names (`DharmaDbContext.cs:162-164`), so that rule must be widened for the two new actions.
- **Checkout:** `CreateOrderRequest` gets a payment method. Doc 28 proposes that a missing method means COD, so that the current app keeps working.
- **Idempotency:** the stored comparison value is the address ID and is marked as a permanent contract (`OrderCheckout.cs:100-101`). COD must keep this exact value; only a different method may add to it. Otherwise retries of existing orders would be refused.
- **Actions:** "deliver", which requires the statement that the full amount was collected, and "delivery failed". Both need the existing key, version and audit rules.
- **Reading:** order list for administrators and shop owners, details with delivery address limited to the own shop, and payment fields in customer answers.
- **Returns:** doc 28 plans `CustomerReturn`. It can follow later only if failed deliveries are otherwise tracked by hand.

**Portal:** order list, order details and all order actions, for both roles.

**App:** payment method on checkout, confirmation, order list and details. The stored checkout attempt (`checkoutAttemptStorage.ts`) must include the method, so that a retry sends the same one. Records without a method mean COD.

## 5. Proposal B: online payment

Independent of any provider. **Nothing here is implemented, and no provider is assumed.**

### Principles

- **Only the server decides that an order is paid**, after checking with the provider. A success message from the app is never proof.
- No provider call happens inside a database transaction (doc 28 §7.5).
- Payment events never change stock directly.
- Card data never touches Dharma's servers.

### Flow

1. **Create the order** as today, with method "online" and payment status "awaiting payment". Stock is reserved in the same transaction, with a **shorter payment deadline** (value open).
2. **Start the payment** as a separate, repeatable step. The server saves an attempt first, then calls the provider with a key of its own. The amount comes from the order, never from the app.
3. **The customer pays** in the provider's own screen.
4. **The provider notifies the server.** The server checks the signature and saves the event under a unique provider event ID. A duplicate has no further effect.
5. **The server applies the result** in one transaction: lock the order, then the payment; check amount, currency and order.
6. **The app asks the server** for the state, also after a restart.
7. **A reconciliation job** asks the provider about attempts without a final result, because notifications can be lost.

### State rules

| Situation | Result |
|---|---|
| Paid while the order is `Pending` | Payment "paid"; the 24-hour period for the shop's confirmation starts. The shop still confirms (open question 3) |
| Payment fails | Order stays `Pending` until the payment deadline; the customer can try again |
| Payment deadline passes | Order cancelled, stock released, by the existing expiry worker |
| Paid **after** cancellation or expiry | The order is not revived; the payment is marked for refund |
| Shop tries to confirm an unpaid online order | Refused. This check is new: today `Confirm` knows nothing about payment |
| Paid order cancelled by customer or staff | A refund is requested in the same transaction and carried out afterwards |
| Two attempts are both paid | One counts; the other is refunded |
| Customer gives up an open order | The app repeats the request and then cancels (`checkoutStore.ts:113-126`). The open payment must be closed too, or refunded if it succeeds later |

### Changes

- **Backend:** code in the empty Payment module; tables for payments, attempts, provider events and refunds (planned in doc 04); a provider interface with a test implementation; a public notification endpoint protected by signature; reconciliation and refund jobs; payment checks in confirm, cancel and expiry.
- **Database accounts:** `scripts/db/runtime-user-grants.sql` must be applied again after new tables are added. The provider event table should probably be append-only.
- **App:** method choice, payment step, "payment is being checked" page, retry, refund status. A provider SDK may need native code and a new build.
- **Portal:** payment and refund status; refund permission.

## 6. Inventory and unlimited quantity

### Facts

| Check | Result | Evidence |
|---|---|---|
| 20-unit customer limit in the code | **None**, in backend, app or portal | Search for limits; `CartContracts.cs:109-135`, `QuantityStepper.tsx:6` |
| 20-unit limit still pending in documents | **Yes**, see below | Documents |
| Limited by available stock | Yes, at checkout, per product and under a row lock | `OrderInventoryService.cs`, `EfOrderInventoryStore.cs:55` |
| Reservation atomic with the order | Yes: whole order or nothing, one transaction | `OrderCheckout.cs:209-223` |
| Safe retries | Yes | Section 3 |
| Overselling under concurrency | Prevented by row locks in a fixed order. The database also refuses reserved units above units on hand | `OrderInventoryService.cs:110`, `DharmaDbContext.cs:411-412` |
| Test evidence against real MySQL | 4 customers competing for 3 free units: one order, stock correct. C6 also ran 200 mixed actions for each of 5 seeds | `phase6-real-validation/.../real-api-journey.txt`; 28-C §10, T17 |
| Whole units only | Yes: integer fields, quantity above 0 | `InventoryRules.cs`, `CK_order_items_quantity_positive` |

**Remaining technical limit:** 1,000,000 units per order line (`OrderCheckout.cs:96, 206`). It equals the largest stock a product can have (`InventoryRules.MaxQuantity`), so it can never refuse an order that stock would allow. **It is not a customer limit and should stay.**

**The decision is recorded as open in these places:**
- 28-C: line 31, §9.5 (lines 657, 663), risk 3 (line 805), decision C9 (line 824), §12.3, stage table (line 879).
- Doc 28: question B3 (line 1209), which also proposes **2 unconfirmed orders per customer and a limit for the COD amount**. Your decision does not mention these two.
- `docs/ux/screen-inventory.md:221`.
- The previous audit, P0-10. That item is now settled, apart from the formal acceptance of stages C5, C6 and C7.

| ID | Class | Finding |
|---|---|---|
| C1 | **P1** | The cart has no upper bound. Adding to a line near 2,147,483,647 turns the quantity negative (`EfCartChangeStore.cs`, `Quantity += quantity`; 28-C §9.5). Checkout refuses it, so no stock or order is affected. **Recommendation:** refuse cart quantities above the technical 1,000,000 |
| C2 | **P1** | The documents above still ask for a customer limit and could lead somebody to build one |
| C3 | **P1** | Consequence of the decision: one customer can hold all stock of a product for up to 24 hours without paying. This cannot oversell, but it can stop sales. **Recommendation:** record it as an accepted risk, with order monitoring. Staff can already cancel with the reason `suspected_abuse` |

## 7. SMS and authentication

### Facts

| Question | Answer | Evidence |
|---|---|---|
| Production SMS provider? | **None** | `AuthInfrastructure.cs:112` |
| Today's delivery | The development sender prints the code to the console in Development and Test. Elsewhere it refuses, and the customer gets 503 | `AuthInfrastructure.cs:17-26`, `AuthService.cs` |
| Is the provider replaceable? | Yes, through the small interface `IOtpProvider` | `AuthContracts.cs:107-112` |
| Codes | Random, 6 digits, stored as a hash, valid 5 minutes, 5 attempts | `AuthService.cs:130-137` |
| Resend | Same endpoint; 30-second pause; the older code becomes invalid; counts towards the limit | `AuthService.cs`, `store.ts:103-112` |
| Limits for requests | 5 per phone **and** 5 per network address, each in 15 minutes | `AuthService.cs:109-112` |
| Limits for verification | 10 per phone and address in 15 minutes | `AuthService.cs` |
| Forwarded addresses | **Not handled.** The API sees only the proxy's address | `AuthController.cs:25, 40`; no `ForwardedHeaders` in the backend |
| Several customers behind one proxy | **Yes, they would block each other.** After 5 code requests, nobody behind that proxy gets a code for up to 15 minutes. Shared mobile networks have the same effect on a smaller scale | Follows from the two rows above; also doc 23, B2 |
| Codes or tokens in logs? | Outside Development and Test: none found. The app logs only in development and never a token value. Logging of database parameters is not switched on | Search of log calls; `client.ts:109-111` |

| ID | Class | Finding |
|---|---|---|
| D1 | **P0** | No production SMS provider |
| D2 | **P0** | One shared login limit behind a proxy |
| D3 | **P1** | An error thrown by a provider is caught for administrators but not for customers, who would get a general 500 and must wait 30 seconds. The new provider must report failures as "not accepted", with a time limit |
| D4 | **P1** | The limiter counts and sets the expiry in two separate Redis steps (`RedisAuthRateLimiter.cs:12-14`). If the second is lost, the counter never expires and that phone or address stays blocked |
| D5 | **P2** | Anyone can use up the 5 requests of somebody else's phone number |
| D6 | **P2** | The server sends the waiting time, but the app does not show it |
| D7 | **P2** | Doc 17 requires a limit per device. None exists, and all installations send the same device ID |

## 8. Production configuration

### Facts

| Topic | State |
|---|---|
| Choosing the API address | `EXPO_PUBLIC_API_URL`, fixed when the app is built (`mobile/src/api/config.ts:13`) |
| Address missing | **The app silently uses `http://localhost:5000/api/v1`** (line 32). No check stops the build |
| HTTPS | Not enforced by the app. Android 9 and later block http by default in a clean release build; Android 7 and 8 do not |
| Existing APK | Allows http and contains a test address. It must not be distributed |
| Build profiles | None: no `eas.json`, no `app.config.*`, no separation of development, preview and production |
| Release signing | None. The template signs release builds with the debug key |
| Unneeded permissions | Draw over other apps, read and write storage (Expo template) |
| Production server | None; doc 23 says nothing is deployed |

| ID | Class | Finding |
|---|---|---|
| E1 | **P0** | No separated build profiles; silent localhost fallback; https not enforced |
| E2 | **P0** | No production signing |
| E3 | **P0** | No production server or approved address |
| E4 | **P1** | Unneeded permissions in the release build |

**Recommendation.** An `app.config` file that knows three environments and **stops** a production build unless the address is https and not local. The app keeps the localhost fallback in development only.

**Needed for a release build:** the profile and address, the approved identity, an upload key supplied from outside the repository, a clean native project without the test setting for http, and `bundleRelease` for the AAB. An AAB has never been built.

## 9. TypeScript and quality checks

### The TypeScript failure

```text
tsconfig.json(5,5): error TS5101: Option 'baseUrl' is deprecated and will stop functioning in TypeScript 7.0.
```

| Question | Answer |
|---|---|
| Root cause | `baseUrl` has been in `tsconfig.json` since the first commit. TypeScript 6.0.3, now installed, reports it as an error |
| Is it needed? | No. It supports the short form `@/…`, which no file uses |
| Second cause, hidden by the first | TypeScript 6 no longer loads the Jest types on its own. Without them, about 2,100 errors appear, almost all in test files |
| Code or configuration? | Both causes are configuration. **They hide one real error in the app code** |
| Does it stop the Android build? | No. The bundler does not check types |
| Does it affect confidence in a release? | **Yes.** `npm run typecheck` ends before it checks any code, so any type error passes unnoticed |

**Proof.** With a temporary configuration outside the repository, without `baseUrl` and with the Jest and Node types listed, exactly **one** error remains:

```text
src/design-system/OnboardingComponents.tsx(272,19): error TS2551: Property 'absoluteFillObject' does not exist
```

**This is a visible defect on Android.** React Native 0.86 no longer has this property, so the welcome screen's background loses its position. In the emulator screenshot (`phase6-real-validation/.../screenshots/01-first-start.png`), the rings are centred at the top edge instead of behind the whole screen. The web version still has the property, so the browser checks could not find it.

| ID | Class | Finding |
|---|---|---|
| F1 | **P1** | The type check does not check any code |
| F2 | **P2** | Misplaced background on the first screen |
| F3 | **P1** | CI never runs, because `ci.yml` is not in the root of the repository |

### Quality evidence, by type

| Type | Result | When | Real backend |
|---|---|---|---|
| Jest, app | 469 of 469 | Earlier today, same commit | No |
| ESLint, app | 0 errors, 1 warning | Earlier today, same commit | No |
| TypeScript | Fails, see above | This stage | – |
| Browser | 42, 27, 59 and 59 checks, no failure | Phase 6 | No, simulated answers |
| Android 16 emulator | 55 of 55 | Phase 6 | Yes, API and MySQL |
| Android 16 emulator, offline | 39 of 39 | Offline fix | Login only; shop data simulated |
| Scripted API journey | 70 of 70 | Phase 6 | Yes, API, MySQL and Redis |
| Backend tests | 848 unit, 46 architecture, 839 Admin API (1 skipped), 214 integration | Stage C7, same backend code | Partly MySQL |
| Physical phone, https, signed build | **Never tested** | – | – |

## 10. Affected files by implementation stage

New files are marked "new"; their names are suggestions.

| Stage | Files and components |
|---|---|
| **2. Android foundation** | `mobile/app.json` or new `mobile/app.config.ts`; `mobile/src/api/config.ts`; `mobile/tests/api/config.test.ts`; `mobile/tsconfig.json`; `mobile/src/design-system/OnboardingComponents.tsx`; new icon and splash files in `mobile/assets/`; new build profile file or script; `.github/workflows/ci.yml` to be moved to the repository root |
| **2. Document alignment** | Docs 03, 05, 17, 28, 28-C, `docs/ux/screen-inventory.md`, `docs/AI_PROJECT_STATUS.md` |
| **3A. COD backend** | `Order/Domain/Order.cs`; `Order/Application/`: `OrderCheckout.cs`, `OrderActionContracts.cs`, `OrderActions.cs`, `OrderActionStore.cs`, `OrderHistory.cs`, `OrderHistoryMapping.cs`; `Dharma.Infrastructure/Persistence/`: `OrderRecords.cs`, `DharmaDbContext.cs`, `EfOrderCheckoutStore.cs`, `EfOrderActionStore.cs`, order history store, new migration; `OrdersController.cs`; `EfCartChangeStore.cs` and `CartContracts.cs` for C1; `scripts/db/inventory-reconciliation.sql` |
| **3B. Staff orders** | `AdminOrdersController.cs`, `PartnerOrdersController.cs`, `OrderEndpoint.cs`, staff read store; new `admin/src/features/orders/`; `admin/src/app/routes.tsx`; `planned/modules.ts` |
| **3C. COD in the app** | `mobile/src/api/orders.ts`; `mobile/src/features/orders/`: `checkoutStore.ts`, `checkoutAttemptStorage.ts`, `orderReview.ts`, `OrderCard.tsx`; `mobile/app/(protected)/order-review.tsx`, `orders/[orderId].tsx`, `orders/confirmation/[orderId].tsx`; `onboarding-2.tsx` and `onboarding-3.tsx` |
| **4. Login for production** | New SMS provider in `Identity/Infrastructure/`; `AuthInfrastructure.cs`; `AuthService.cs`; `RedisAuthRateLimiter.cs`; `Dharma.Api.Hosting/DharmaHostExtensions.cs`; both `appsettings.json`; `login.tsx`, `verify-otp.tsx` |
| **5. Online payment** | New code in `Payment/Domain`, `Application` and `Infrastructure`; new tables and migration; new payment controller; `OrderActions.cs`, `OrderExpiry.cs`, `OrderCheckout.cs`; `runtime-user-grants.sql`; app checkout and order pages; portal order pages |
| **6. Production and signing** | Deployment, signing configuration, first AAB, phone tests, Play Console |

Each stage also changes the matching tests in `backend/tests`, `mobile/tests` or the portal.

## 11. Dependencies and unresolved decisions

### Conflicts between decisions and documents

| ID | Class | Conflict | Proposed resolution |
|---|---|---|---|
| G1 | **P1** | Doc 17, the authoritative list of V1 decisions, says **"Use Stripe"** and does not mention COD. Docs 02 to 05 also name Stripe. You have not selected a provider | Amend doc 17: COD and online, provider open. Replace "Stripe" with "payment provider" elsewhere |
| (G1) | | Doc 03 says only payment verification may confirm an order. Doc 28 D2 and the code let the shop confirm | The shop confirms; payment is a condition for online orders |
| (C2) | | Several documents wait for a quantity limit | Close C9 and the quantity part of B3: no customer limit |

### Questions for the product owner

| # | Question | Needed for |
|---|---|---|
| 1 | May the first public release offer **COD only**, with online payment in a later update? | Release order |
| 2 | Which payment provider? | Stage 5 |
| 3 | Does the shop still confirm an order that is already paid? How long may a customer take to pay? | Stage 5 |
| 4 | Who bears refunds and fees, and how fast must a refund be? | Stage 5 |
| 5 | Is there a largest COD amount, or a largest number of unconfirmed orders per customer? Doc 28 B3 proposed 2 orders. Without an answer, neither will be built | Stage 3A |
| 6 | May shop owners see the customer's name, phone and address once an order is placed? Delivery needs it | Stage 3B |
| 7 | How does a shop learn about a new order: portal only, SMS or e-mail? | Stage 3B |
| 8 | Product name, icon and splash artwork | Stage 2 |
| 9 | SMS provider | Stage 4 |
| 10 | Production domain and hosting | Stages 2 and 6 |

### Other dependencies

- The previous audit's P0 items on **account deletion, privacy policy and Google Play declarations** remain open. They are outside this stage. The payment and SMS providers influence the privacy texts.
- Migrations are not applied to the Development database without your approval. The customer API must not be started in Development meanwhile, because it applies them.
- Stages C5, C6 and C7 still need formal acceptance according to 28-C.

## 12. Recommended implementation order

| Order | Stage | Why here | Waits for |
|---|---|---|---|
| 1 | **2. Android foundation and document alignment** | Small, no database, and makes every later check reliable | Artwork only for the last part |
| 2 | **3A. COD backend** | Everything else about orders builds on it | Question 5 |
| 3 | **3B. Staff orders** | Without it no order can be delivered | Questions 6, 7 |
| 4 | **3C. COD in the app** | Needs 3A | – |
| 5 | **4. Login for production** | The proxy and limiter part can start earlier, independent of the provider | Question 9 |
| 6 | **5. Online payment** | Largest and riskiest part | Questions 1 to 4 |
| 7 | **6. Production and signing** | Needs the server and all approved features | Question 10 |

If COD alone may be released first, stages 5 and 6 change places.

## 13. Acceptance criteria

| Stage | Accepted when |
|---|---|
| **2** | A clean generated project has the ID `com.ravilad.dharmamobile`, the approved name and no Expo artwork. A production build without a valid https address stops with a clear message. The release manifest does not allow http and lists only needed permissions. `npm run typecheck` checks all code and passes. The welcome background is correct on Android. CI runs on a push. No document asks for a customer quantity limit or names a provider |
| **3A** | COD orders have a method and status. Old requests still return their first answer; the same key with another method is refused. "Delivered" requires the full collected amount. A failed delivery changes no stock. All existing concurrency tests pass. Cart quantities cannot turn negative. The migration is tested on the isolated server only |
| **3B** | A shop owner sees and changes only orders of the own shop; an administrator sees all. An order can go from `Pending` to `Delivered` using only the portal. Every staff action is audited, and customer data does not appear in logs |
| **3C** | The payment method is visible before ordering, on the confirmation and in the details. Restart, lost answer and double tap still create exactly one order. Checkout attempts stored by the old version still work. Checked on the emulator against the real API and MySQL |
| **4** | A real phone receives a code. Provider failure or timeout gives a clear, repeatable error. Customers with different addresses behind the proxy do not share a limit, and forged headers are ignored. Every counter expires. No code, token or full phone number appears in production logs |
| **5** | An order counts as paid only after verification by the server. Duplicate, late and out-of-order events change nothing twice. Payment after cancellation leads to exactly one refund. A wrong amount is refused. Unpaid online orders cannot be confirmed. Checked with the provider's test environment |
| **6** | A production-signed AAB is installed through internal testing. The main journeys pass on the agreed phones over https. The key can be recovered by a second person |
