# Phase 4D: cash and online payments for food

29 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits your review.** Phase 4E has not been started.

## 1. Executive summary

- **Cash:** each outlet decides whether it takes cash and up to which total. The setting is in the partner portal.
- **Online payment:** the complete flow exists on the server: ten minutes to pay, several attempts, signed notifications, uncertain results, and money that arrives too late.
- **No payment provider is chosen, so nobody can pay online yet.** Everything about online payment was tested with a test double. **A test with a real sandbox is still missing;** there are no credentials for one.
- **An order becomes paid only after our server has asked the provider.** Neither the app nor a notification is enough.
- **Pooja Samagri is unchanged,** and a complete purchase still works.
- **Tests:** 2,908 backend tests passed, 0 failed, 1 skipped as before. 840 portal tests passed.
- **One migration**, `AddFoodPayments`: three new tables, five new columns. Rehearsed on the isolated test server only.
- **Not ready for customers.** Food orders stay off on every server except Development and Test.

### Decisions for you

I built the first option each time.

| # | Question | Built and recommended | Alternative |
|---|---|---|---|
| 1 | Does an outlet take cash before anybody has set it? | No. Cash is off until an owner or manager turns it on | On for all |
| 2 | What does the highest value for cash count? | The whole order with fee and tax. It is optional; at most ₹50,000 can be entered | The dishes only |
| 3 | How does the customer go on after a failed payment? | Tries again on the same order, up to five times within the ten minutes. After that the order ends and the cart must be filled again | Restore the cart |
| 4 | The provider cannot be reached when the ten minutes end. How long does the order wait? | Up to five minutes for the answer. The customer must still have paid within the ten | End at once |
| 5 | The customer pays, but the outlet has closed or paused, or the account is no longer active | The order is cancelled and the money marked for a review | Place the order all the same |
| 6 | Who sees money that needs a review? | For now only the database and an error in the log. A screen comes with refunds | A screen in the portal now |
| 7 | Can a customer cancel an unpaid order? | No. It ends by itself after ten minutes | A cancel button in phase 4E |
| 8 | Which provider? | **Open.** My recommendation is to ask Razorpay first and Cashfree second for an offer; see §9 | – |

**A conflict to settle with decision 8:** older architecture documents and `AGENTS.md` name Stripe. Your order for these phases is newer and leaves the provider open, so I followed it. Stripe accepts new Indian
businesses by invitation only. I noted the conflict and changed none of the old decisions.

## 2. Scope completed

| Requirement | Done |
|---|---|
| Payment state separate from order state, invalid changes refused | Yes, in the code and in the database |
| Cash: switch, highest value, delivery and takeaway, never paid at the start | Yes |
| Online: attempt, start, server-side check, signed notifications | Yes, behind an interface for the provider |
| Duplicate, delayed, mixed-up and replayed notifications | Yes |
| Timeout and uncertain results, later comparison with the provider | Yes |
| Money after the end of an order | Yes, kept and marked, no new order |
| Comparison of providers for India | Yes, `docs/architecture/36-payment-provider-comparison.md` |
| Collection and settlement of cash, refunds | Not part of this phase, not built. The states and data for a refund are prepared |
| **Real sandbox** | **No. Needs your choice of a provider and sandbox credentials** |

## 3. Architecture

- The repository had no payment code, only three empty projects. The interface for a provider is new; a later adapter belongs into one of those projects.
- **The provider is never called while the database holds locks.** It is asked first, then the order is locked and everything is looked at again.
- A worker in the customer API asks about open payments by itself, so a lost notification does no harm. It also ends orders that nobody has paid.
- The content of notifications is not stored, only a hash, because it can contain personal data.

Full design, states and the way to handle exceptions: `docs/architecture/35-food-payments.md`.

## 4. Database

| Table | Change |
|---|---|
| `food_payment_attempts` | New. Each try to pay with its references at the provider and what was really paid |
| `food_payment_events` | New, append-only. Each change of an attempt |
| `food_payment_notifications` | New, append-only. Each notification once |
| `food_orders` | `PaymentDueAtUtc`, `NextPaymentCheckAtUtc`, `PaymentNeedsReview` |
| `food_outlets` | `CashEnabled`, `CashMaximumMinor` |

Migration `20261228170816_AddFoodPayments`, after `20261228142113_AddFoodOrders`. It adds only, with one exception: **three check rules of phase 4C are replaced by wider ones,** because the new states need it. Existing
online orders get their payment window. No accepted migration was changed.

- Rehearsed with `dharma-migrate` on an empty disposable database on `127.0.0.1:3307`, after checking the identity of the server: 26 migrations, then this one from the reviewed file. The database is removed.
- A second attempt and a wrong server identity were both refused.
- Up, down and up again gives the same structure and keeps every row. **Going back is refused** as soon as a payment, a new state or a cash setting exists.
- An API never applies a migration when it starts.

After it, `scripts/db/runtime-user-grants.sql` must run again, because two tables are append-only.

## 5. API endpoints

| Endpoint | Who | Purpose |
|---|---|---|
| `POST /api/v1/food/orders/{orderId}/payment` | Customer | Start to pay, or get the open payment again |
| `POST /api/v1/food/orders/{orderId}/payment/check` | Customer | Let the server ask the provider |
| `POST /api/v1/food/payments/webhooks/{provider}` | Provider, by signature | Notification |
| `PUT /api/v1/partner/food/outlets/{outletId}/cash-on-delivery` | Owner, assigned manager | Cash settings |

The quote now says how it can be paid. The order has the end of the payment window and the mark for a review. The portal has a section "Cash on delivery" on the outlet page; administrators and kitchen staff only see it. The app was not
changed.

## 6. Security

| Case | Result |
|---|---|
| The app says "paid", with any amount or id | Ignored |
| Payment of another customer | Same answer as for an unknown order; the provider is not even asked |
| Notification without, with a wrong or with an old signature, or with a changed body | Refused, nothing is stored |
| The same notification again, also five at once | One result |
| A valid notification, but the provider knows of no payment | Nothing is paid |
| One payment of the provider for two orders | Refused |
| Secrets, signatures, names of payers | In no log, table or answer. Dharma never sees card or bank data |
| Very large notification | Refused above 64 KB |

**Found and corrected during this phase:** a notification could have taken more than ten seconds to answer if the provider was slow. Razorpay expects an answer within five seconds and switches off a server that keeps
failing. The answer now comes after about three seconds at most, and the worker does the rest.

## 7. Required test cases

| Case of your order | Result |
|---|---|
| Cash success, cash disabled, cash limit | Passed |
| Online success, payment failure, gateway timeout | Passed |
| Duplicate, delayed and out-of-order notification | Passed |
| Invalid signature, replay | Passed |
| Duplicate start of a payment, also at the same moment | Passed |
| Payment after the order has expired | Passed: money kept and marked, no order |

All online cases use the test double. **They prove Dharma's side only, not a real provider.**

## 8. Tests

**Full backend run, all suites, nothing else running:**

| Suite | Kind | Passed | Failed | Skipped |
|---|---|---|---|---|
| Unit | Unit | 1,268 | 0 | 0 |
| Architecture | Static rules | 83 | 0 | 0 |
| Admin API and food | Real APIs, mostly on isolated MySQL; the rules of an order also in memory | 1,251 | 0 | 1 |
| Integration (customer API) | Isolated MySQL and Redis | 230 | 0 | 0 |
| Migration safety | Isolated MySQL | 76 | 0 | 0 |
| Portal | Simulated API answers | 840 | 0 | 0 |

The skipped test needs a copy of Development data and has always been skipped. The catalogue test that sometimes runs out of time passed; it is unchanged and can fail again. Type check and lint of the portal are clean.

**Over HTTP and in the browser,** against the real customer API on isolated MySQL:

| Run | Checks |
|---|---|
| Payments over HTTP, with the test double and the worker | 31 of 31 |
| Food orders over HTTP | 24 of 24 |
| Checkout quote over HTTP | 24 of 24 |
| Browser: food cart | 50 of 50 |
| Browser: looking around in food | 54 of 54 |
| Browser: Pooja Samagri purchase | 20 of 20 |

- The first browser run of "looking around" broke off because the computer went to sleep. The number above is the complete repeat on a fresh server.
- **Planted faults:** 22 faults were built into a separate copy on purpose. In the first run two could not be built, and five were missed. For one of the five I had started the wrong test. For the others the tests were too weak; the
  product code was correct. I added or tightened four tests. **All 22 are now noticed.** The full run above was after that.
- Existing tests that changed on purpose: the lists of tables, addresses, rights and columns, and the number of missing migrations. One rule of phase 4C that no order code may name a refund now allows the two prepared
  states in the table definition, and a new rule makes sure that nobody sets them.
- **Not run:** the tests of the app and the Android emulator, because no file of the app was changed. The new portal section was tested with simulated answers, and its endpoint with the real API, but not both together in a
  browser.

**Commands**

```
dotnet build Dharma.sln
dotnet test tests/<suite> --no-build --nologo
npm run typecheck | npm run lint | npx vitest run          (portal)
dharma-migrate script | apply --target isolated-test …
node payments.mjs | orders.mjs | checkout.mjs | samagri.mjs | food.mjs | cart.mjs
```

## 9. Choice of a provider

Compared: Razorpay, Cashfree, PhonePe, PayU and Stripe, from their public pages. **Razorpay** documents best what this design needs: starting a payment twice safely, repeated notifications for 24 hours with a unique id,
an official package for our app, and paying sellers directly. Published fee: 2 % and GST. **Cashfree** is close, with a published fee of 1.95 %.

**More important than the fee is who receives the money.** If Dharma collects it for the outlets, the rules of the Reserve Bank of India for payment aggregators matter. An adviser should confirm the model first.

I created no account, used no credentials and made no payment.

## 10. Pooja Samagri

- No file of its cart, checkout, orders or stock was changed.
- Purchase from the product to the order history: 20 of 20 in the browser. All its automated tests passed.
- Food payments leave its cart and orders as they were. This is checked over HTTP.

## 11. Known limitations

- **No refunds and no screen for reviews.** Money that needs a review is found with one query (document 35 §6). Before the launch somebody must be responsible, and the error must raise an alarm.
- Nothing records that cash was collected.
- When a payment arrives, the outlet is checked again, but not the PIN code or the menu.
- Money that becomes known more than 24 hours after the window is only found if the provider sends a notification.
- If the chosen provider demands the phone number of the customer, the interface must grow.

## 12. Remaining Production blockers

New: **choice of a payment provider, its adapter and a sandbox test.** Also open: how long payment data are kept.

Still open: how long personal data in orders are kept, and the nine known blockers:

1. Trusted proxies and a limit of requests for each customer, now also for the notifications
2. PIN codes in the logs of proxy and hosting
3. Storage for food pictures
4. Confirmation by food-law and tax advisers
5. Rehearsal and approval of the pending migrations, now thirteen by the records
6. A real OTP provider
7. iOS and real devices
8. Security of dependencies, including MySqlConnector
9. Azure deployment, security and load review

**Found outside this phase, not changed:** the catalogue test should refresh the statistics after its bulk copy (one line); pictures of Pooja Samagri products keep their GPS data; the app's tests need
`--forceExit`; four harmless `act` warnings remain in the app's food tests.

## 13. Files changed

| Area | New | Changed |
|---|---|---|
| Shared | `PaymentGateway.cs` | – |
| Food module | `FoodPayment.cs`, `FoodPaymentContracts.cs`, `FoodPaymentStore.cs`, `FoodPaymentLog.cs`, `FoodPaymentService.cs` | Orders, checkout, outlet settings and their contracts (11 files) |
| Infrastructure | `FoodPaymentRecords.cs`, `EfFoodPaymentStore.cs`, `FoodPaymentLog.cs`, migration (2 files) | Food records and stores, database context, registration, model snapshot (10 files) |
| Customer API | `FoodPaymentsController.cs`, `FoodPaymentWorker.cs` | `Program.cs` |
| Admin API | – | `FoodRequests.cs`, `FoodResponses.cs`, `PartnerFoodOutletsController.cs` |
| Portal | `CashTermsDialog.tsx` | Outlet settings, API, rules, types, error texts, tests, README (9 files) |
| Database rights | – | `scripts/db/runtime-user-grants.sql` |
| Tests | `FoodPaymentMySqlTests`, `FoodPaymentSchemaMySqlTests`, `TestPaymentGateway`, `FoodPaymentAccessTests`, `FoodPaymentHostTests`, `FoodPaymentTests` | 18 files, see §8 |
| Documents | 35, 36, this report | 00, 03, 04, 17, 29, 33, 34, database migrations, project status |

No new package.

## 14. Git and safety

| Point | State |
|---|---|
| HEAD at the start and at the end | `576b32d1d811d4ea23fd11671f72316782a6a451`, unchanged |
| Git status | 303 files changed or new since the last commit, all unstaged: 265 from before this phase, 38 new to the list in it. Complete list: `evidence/git-status.txt` |
| Stashes | `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`, unchanged |
| Staged or committed | Nothing |
| Development and Production databases | Not accessed |
| Azure, paid services, real payments | None |
| Phases 4E and 5 | Not started |
