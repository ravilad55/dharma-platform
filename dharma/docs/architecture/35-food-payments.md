# 35 Food Payments (Phase 4D)

**Status on 2026-12-29:** accepted, with decisions 1 to 7 of its report; the choice of a provider is open. One migration, `AddFoodPayments`, which is on no Development or Production database. **No payment provider is chosen and none is part of the
product.** Everything about online payment has run against a test double only; a real sandbox has not been tried. The screens of the app came with phase 4E: [37](37-food-ordering-app.md).

Quote: [33](33-food-checkout.md). Order: [34](34-food-orders.md). Choice of a provider: [36](36-payment-provider-comparison.md). Report: `test-results/restaurant-cloud-kitchen-phase-4-5/phase-4d/README.md`.

**The rule behind everything:** an order becomes paid in one place of the code, and only with an answer that our server has fetched from the provider. The app and the notifications of the provider can only cause
the question.

## 1. Endpoints of `Dharma.Api`

| Request | Who | What it does |
|---|---|---|
| `POST /api/v1/food/orders/{orderId}/payment` | The customer of the order | Starts to pay, or gives the open payment again. No body |
| `POST /api/v1/food/orders/{orderId}/payment/check` | The customer of the order | The server asks the provider, and answers with the order as it is then. For the way back from the provider's checkout. No body |
| `POST /api/v1/food/payments/webhooks/{provider}` | The provider, by its signature | Saves the notification, then asks the provider. 204; at most 64 KB |

Answers are never stored and never compressed. The answer to the first request has `attemptId`, `provider`, `gatewayOrderId`, `amountMinor`, `currency`, `expiresAt` and `clientFields`, the public values that the
provider's component in the app needs.

The order has two more fields: `paymentExpiresAt` (online only) and `paymentInReview`. The quote has a new part `payment`: `cashOnDelivery`, `cashProblem`, `cashMaximumMinor` and `online`.

| Code | Status | When |
|---|---|---|
| `cod_not_offered`, `cod_limit_exceeded` | 409 | Placing an order for cash |
| `online_payment_unavailable` | 409, 503 | The server has no provider (the order is not placed and the cart is kept), or the provider refuses |
| `food_order_not_payable` | 409 | For cash, already paid, or cancelled |
| `payment_window_over` | 409 | The ten minutes are over |
| `payment_attempts_exhausted` | 409 | Five attempts have failed |
| `payment_outcome_unknown` | 503 | The provider did not answer in time. Send the same request again |
| `payment_busy` | 409 | Too many simultaneous requests |
| `food_order_not_found` | 404 | Unknown or of somebody else, with the same answer |
| `webhook_signature_invalid`, `payment_provider_not_found`, `webhook_too_large` | 400, 404, 413 | Notifications |

## 2. Tables and cash

Migration `20261228170816_AddFoodPayments`:

| Table | Content |
|---|---|
| `food_payment_attempts` | One row for each try to pay: provider, amount, state, references of the provider, what was really paid and when, reason for a review |
| `food_payment_events` | Every change of an attempt: from, to, who asked, when. Never changed or deleted |
| `food_payment_notifications` | Each notification once, by provider and event id, with a hash of the body. **The body itself is not kept,** because it can contain personal data. Never changed or deleted |
| `food_orders` | New: end of the payment window, time of the next question, mark for a review |
| `food_outlets` | New: cash on or off, highest order value for cash |

It adds tables and columns and replaces three check rules by wider ones. Existing online orders get the window that they would have had. The way back is refused as soon as a payment, a new state or a cash setting
exists.

**Cash** is set for each outlet by its owners and assigned managers: `PUT /api/v1/partner/food/outlets/{outletId}/cash-on-delivery` with `{ enabled, maximumMinor }` and `If-Match`, or in the portal. Administrators
see it. Each change is in the audit trail.

- **Off until somebody turns it on,** also for outlets that exist already.
- It counts for delivery and takeaway. The highest value counts for the whole order with fee and tax. Null means none; at most ₹50,000 can be entered, against typing mistakes.
- The quote says whether cash is possible, and the order checks it again.
- A cash order is `placed` with the payment `pending`. Nothing marks it as paid yet: collection and settlement come later.

## 3. The contract with a provider

`IPaymentGateway` in `Dharma.Shared/Abstractions/PaymentGateway.cs` has three operations: create a payment, fetch its present state, and check and read a notification. An adapter belongs into
`Dharma.Payment.Infrastructure`. What it must do:

- **Creating twice with the same attempt gives the same payment.** The id of the attempt is the merchant reference and the idempotency key.
- **Fetching must work with our reference alone,** for the case that the answer to the creation was lost.
- **Check the signature over the received bytes,** in constant time, before anything is parsed; also its age, if the provider signs a time.
- Say `Succeeded` only if the money is taken, not if it is only reserved.
- Keep its secrets to itself: not in an answer, a log or an error message. `ClientFields` holds only what the provider calls public.

If a provider needs more, such as the phone number of the customer, the contract must grow. That is a decision about personal data.

Only one provider can be registered. A change of provider needs a plan for attempts that are still open at the old one.

## 4. States

The states of order and payment are separate. A payment never means that the outlet has accepted the order.

| Order | Payment | Meaning |
|---|---|---|
| `placed` | `pending` | Cash, not paid yet |
| `pending_payment` | `pending`, `initiated`, `failed` | Online: not started, started, last try failed. The outlet must not begin |
| `placed` | `succeeded` | Paid in time |
| `expired` | `cancelled` | Not paid in time |
| `expired`, `cancelled` | `succeeded` | Money has arrived, but there is no valid order. Always marked for a review (§6) |

`refund_pending` and `refunded` exist for later. No code sets them. Every other change is refused by the code, and impossible pairs also by the database.

An attempt goes from `pending` to `initiated`, `succeeded`, `failed` or `cancelled`. A failed or cancelled attempt can still turn out as paid; it is never opened again, a new try is a new attempt.

| Rule | Value |
|---|---|
| Time to pay | 10 minutes from the order |
| Attempts for one order | 5, one after the other |
| If the provider cannot be reached at the end | The order waits up to 5 minutes more for its answer. Nobody can start a payment in this time |
| Questions after the end | After 15 minutes, 1, 6 and 24 hours, for money that becomes known late |

**A failed payment** can be tried again on the same order until the time is over. After that the customer fills the cart again; it is not restored.

## 5. Transactions and the worker

The provider is never called while a transaction is open. The order of steps is: ask the provider, lock the order, look at everything again, save. The lock on the order comes first, then business, account and outlet, as
when an order is placed.

- **Paid in time** means: the provider says that the money was taken before the end of the window, the amount and currency are exact, the account is active, and the outlet is public and accepts orders at this moment.
- **Repeated, late, replayed or mixed-up notifications** cause the same question and find the same answer. A repeated event id is not even asked about.
- **A notification is answered within a few seconds,** also if the provider is slow, because providers stop sending to slow servers. It is saved first; the worker does the rest.
- One question takes at most 10 seconds. The customer's `check` asks at most every 3 seconds.

The worker `FoodPaymentWorker` runs in `Dharma.Api`. It asks about open payments every minute, also if no notification ever comes, and ends orders that were not paid. Several servers can run it at the same time.

| Setting | Default |
|---|---|
| `FoodPayments:WorkerEnabled` | Off in Development and Test, on everywhere else |
| `FoodPayments:IntervalSeconds` | 30 |
| `FoodPayments:MaxOrdersPerRun` | 100 |

The health check `food-payments` reports `Degraded` if the worker has not finished a run for ten intervals, or is off in a Production that takes food orders.

## 6. Money that pays no valid order

| Reason in `ReviewReason` | What has happened | Order |
|---|---|---|
| `paid_late` | Paid after the window, or known too late | `expired` |
| `paid_twice` | Two attempts of one order were paid | Stays `placed` |
| `wrong_amount` | Another amount or currency | `cancelled` |
| `outlet_unavailable` | The outlet has closed, paused or is no longer public | `cancelled` |
| `account_inactive` | The account was deactivated | `cancelled` |

In every case:

1. **No new order is made** and no expired one comes back.
2. The payment is recorded as `succeeded` with both references of the provider, amount, currency and time. That is what a refund needs.
3. The attempt has a reason and a time, the order has `paymentInReview`, and the server logs an error with event id 3321.
4. **A person must decide and refund at the provider.** Dharma does not refund by itself, and there is no screen for it yet.

To find them: `SELECT * FROM food_payment_attempts WHERE ReviewSinceUtc IS NOT NULL ORDER BY ReviewSinceUtc`. Before the launch, event 3321 needs an alarm and somebody who is responsible.

| Event id | Level | Meaning |
|---|---|---|
| 3321 | Error | Money needs a review |
| 3322 | Warning | The provider gave no usable answer |
| 3323 | Error | The provider contradicts itself; the answer was not used |
| 3324 | Warning | A notification without a valid signature |
| 3325 | Warning | A notification that belongs to no attempt |
| 3326 | Error | An order could not be settled; it is tried again |
| 3331 | Error | A run of the worker failed |

No secret, signature, name of a payer or content of a notification is logged or stored.

## 7. Conflict with older documents

Documents 02 to 06, 09 to 18 and `AGENTS.md` name Stripe as the payment provider. The product owner's order for the food phases says that **no provider is chosen**, and it is newer. So the code names none. Those
documents stay as they are until the decision; then they must be corrected together.

## 8. Known limits

- **Not proven with a real provider.** Account, credentials, adapter and a sandbox test are all missing.
- **No screen for reviews and no refunds.** Reviews are in the database and the log only.
- A customer cannot cancel an unpaid order. It ends by itself after ten minutes.
- When the payment arrives, the outlet is checked again, but not the delivery PIN code or the menu: the order was agreed on ten minutes before.
- Money that becomes known more than 24 hours after the window is only found if the provider sends a notification.
- The webhook has no limit of requests. A wrong signature is refused before the database is used, but the limit belongs to the proxy (blocker 1).
- How long payment data are kept is not decided.
