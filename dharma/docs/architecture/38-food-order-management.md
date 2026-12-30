# 38 Food Order Management (Phase 5)

**Status on 2026-12-30:** implemented and accepted, with the archive protection (§4). One migration, `AddFoodOrderProgress`, which is on no Development or Production database. No new package. Food stays off in Production
([31](31-food-catalogue.md) §7a), online payment has no provider ([35](35-food-payments.md)), and nobody sends notices yet (§6).

How an order begins: [34](34-food-orders.md). Payment: [35](35-food-payments.md). Report: `test-results/restaurant-cloud-kitchen-phase-4-5/phase-5/README.md`.

## 1. Endpoints

**`Dharma.Admin.Api`, for members of a food business** (`/api/v1/partner/food`):

| Request | Purpose |
|---|---|
| `GET businesses/{b}/orders` | Orders of all outlets that the member reaches. Filters: `status` (several, separated by commas), `outletId`, `fulfilment`, `paymentMethod`, `reference` (or its beginning), `from`, `to`, `page`, `pageSize` (at most 100). The answer has the number of orders in each state |
| `GET outlets/{o}/kitchen` | The board: orders that are new, accepted, being prepared or ready, the oldest first, at most 100 |
| `GET outlets/{o}/orders/{id}` | One order with its history and the steps that the caller may take now |
| `POST outlets/{o}/orders/{id}/accept`, `reject`, `start-preparing`, `ready-for-pickup`, `ready-for-dispatch`, `dispatch`, `complete`, `cancel` | One step each. **There is no endpoint that sets a state.** `If-Match` is required, the body has `reason` and `note` |

**For administrators** (`/api/v1/admin/food/orders`, policy as for food businesses): a list and one order, nothing that changes one.

**`Dharma.Api`, for customers:** no new endpoint. The order has `history` (state and time) and `endReason`; the list has `endReason`.

Refusals of a step:

| Code | Meaning |
|---|---|
| 404 `food_order_not_found`, `outlet_not_found` | Also for an order of somebody else, and for an online order that is not paid yet |
| 403 `permission_denied` | The role does not allow it |
| 412 `version_mismatch` | Somebody else was faster |
| 409 `food_order_accept_too_late` | The time to accept is over. The order has ended |
| 409 `food_order_step_not_possible`, `food_order_not_paid`, `outlet_not_operating` | Not from this state; not paid; the outlet or business is suspended or inactive |
| 429 `too_many_requests` | More than 300 requests in a minute by one user (`FoodOrders:RequestsPerMinute`) |

## 2. States

```
pending_payment ──paid──> placed ──accept──> accepted ──> preparing ──> ready_for_pickup ───────────────> completed    (takeaway)
      │                     │                    │            │     └──> ready_for_dispatch ──> dispatched ──> completed    (delivery)
      ├─> expired           ├─reject──> rejected └────────────┴─ cancel, from here until completion ──> cancelled
      └─> cancelled         └─too late─> expired
```

- `FoodOrderLifecycle` in the domain is the only place that knows the possible steps. There is no way back, and nothing follows an end.
- `ready_for_pickup` exists for takeaway only, `ready_for_dispatch` and `dispatched` for delivery only.
- **An online order reaches the outlet only after our server has seen its payment.** Until then no partner finds it, not even with its id. The database refuses such an order in any state of the kitchen.
- Each step is written to `food_order_events` in the same transaction: state before and after, who (customer, partner with user id, or system), time, reason, note, correlation id. The table is append-only
  in the application and by the grants of the runtime user. The audit log has an entry as well.
- Prices, dishes, address and contact of an order never change.

**Reasons** are codes. Only `other` needs a note, at most 300 characters. The outlet and administrators see the note, **the customer never does**: the app shows a fixed sentence for each code.

| Step | Reasons |
|---|---|
| Reject | `too_busy`, `item_unavailable`, `closing_soon`, `cannot_deliver` (delivery only), `other` |
| Cancel | `customer_request`, `customer_unreachable`, `not_collected` (takeaway only), `cannot_fulfil`, `other` |
| By the system | `not_accepted_in_time`, `not_paid_in_time` |

## 3. Who may do what

| | Owner | Manager | Kitchen staff | Administrator |
|---|---|---|---|---|
| See orders, dishes, history | All outlets | Assigned outlets | Assigned outlets | All |
| Accept, reject | Yes | Yes | No | No |
| Start preparing, make ready | Yes | Yes | Yes | No |
| Dispatch, complete, cancel | Yes | Yes | No | No |
| Customer, amounts, payment | Yes | Yes | **No** | Yes |
| Change a payment | No | No | No | No |

- Kitchen staff get `null` for customer, amounts, payment and the reason of an end, and cannot filter by payment.
- **Name, phone number and address of the customer are hidden 24 hours after the end of the order,** for everybody. The list shows the name only, and to administrators not even that.
- Membership, role and assignment are read again in the transaction of each step, under a lock. Whoever has just left the team cannot finish a step.
- **A paused or closed outlet goes on with its orders.** One that is suspended, inactive, or belongs to a suspended business accepts nothing more, but may reject and finish.

This replaces the row "Process orders" of [29](29-restaurant-domain.md) §7.

## 4. Time to accept, and transactions

- An outlet has **10 minutes** to accept, for the whole system (`FoodOrdering:AcceptanceMinutes`). It counts from the moment the order reaches the outlet: when it is placed, or paid. Customers are promised no time.
- `FoodOrderWorker` in `Dharma.Api` looks every 15 seconds (`FoodOrders:IntervalSeconds`) and ends orders that nobody has accepted. Several servers need no coordination: each order is locked and looked at again.
- **The time counts even without the worker.** A late acceptance is refused and ends the order itself.
- Like the worker of the payments it is off in Development and Test unless `FoodOrders:WorkerEnabled` says otherwise. `/health` reports it as degraded if it does not run.

Each step is one transaction (READ COMMITTED). Locks are taken in the order business, membership, outlet, order, so steps, settings and payments cannot block each other for ever.

| Situation | Result |
|---|---|
| Two people accept | One does, the other gets 412 |
| The same person sends the same step again, because the answer was lost | 200 with the order as it is; no second event, no second notice |
| Acceptance and expiry at the same time | One of them; the other finds the order changed |
| An error before the end | Nothing of the step is kept: no state, event, audit entry or notice |

**Archiving** (decided by the product owner on 2026-12-30). An outlet or business is not archived while one of its orders has not ended: 409 `outlet_has_open_orders` or `business_has_open_orders`.

- An online order that waits for its payment counts as well. The customer may pay at any moment, and then there must be an outlet.
- The orders are counted under the exclusive lock on the outlet or business. Placing an order takes a shared lock on both, so no order can slip in between. An order that has ended never opens again.
- To archive: deactivate the outlet, so that nothing new arrives. Its members finish, reject or cancel what is there. Then archive it.
- The business is checked for the orders of all its outlets, also of archived ones.

## 5. Money

- **Nobody records cash.** The payment of a cash order stays `pending`, also after completion. Portal and app say "Cash on delivery" or "Cash at pickup" and never "not paid".
- A paid online order that is rejected, cancelled or not accepted in time gets `PaymentNeedsReview`, and the error log says so. **Nothing is refunded and no refund is promised** ([35](35-food-payments.md) §6).
- No endpoint for partners changes a payment.

## 6. Notices

A state that somebody should hear about writes a row to `outbox_messages` in the transaction of the step. A new order is a notice for the outlet, everything else for the customer. It holds ids, the reference
and codes, no name, phone number, address or note.

`IFoodNoticeDispatcher` hands the rows to an `IFoodNoticeChannel`. **There is no channel, because no provider is chosen. So nothing is sent, and nothing claims that it was.** The rows stay as they are.

With a channel:

- A row is claimed for two minutes, then sent without a transaction. So a slow channel holds no lock, and two servers do not send the same row at the same time.
- After a failure it is tried again after 1, 5, 15 and 30 minutes, then given up. The code of the error is kept, never its text.
- A notice can be sent twice, for example if a server stops in between. It has the same id each time, so a channel can recognise it.
- After two hours a notice is outdated and is not sent. So connecting a channel for the first time wakes nobody with old orders.
- `PublishedAt` means "handed over to the channel", not "delivered".

A failure of the channel changes nothing about an order. This uses MySQL only. The queues of AWS in [08](08-events.md) are not used; whether they come is not decided.

## 7. Screens

There is no live connection. The pages ask again while somebody looks at them: portal every 15 seconds, one open order in the app every 20 seconds, the list in the app every minute; all of them also when the
page or app comes back to the front.

**Portal:** "Orders" (cards with states, filters, time left), one order, "Kitchen" (three columns for one outlet), and "Food orders" for administrators. The time left is counted from the time of the server, not
from the clock of the computer. A step shows its result only after the server has answered. If the answer is lost, the page says that the result is not known and loads the order again.

**App:** the state, what has happened with its times, and why an order has ended. It shows nothing that may come next: no time of delivery, no position, no courier.

## 8. Database

`20261230103638_AddFoodOrderProgress` adds to `food_orders` the times `ReceivedAtUtc`, `AcceptBeforeUtc`, `EndedAtUtc` and `EndReason`, to `food_order_events` the `Note`, and to `outbox_messages` what the
attempts need. Two indexes for lists and expiry, a unique key for the outbox, and wider check rules for states, end, times, payment and way. No table is new, so `runtime-user-grants.sql` need not run again for it.

**Orders from before** get the ten minutes that they would have had. So orders that are still `placed` end at the first run of the worker. Going back is refused as soon as an outlet has worked on an order or
a notice exists.

## 9. Known limits

- **Nobody is told about a new order.** Somebody must have the portal open. It makes no sound.
- An outlet that was archived before the rule in §4 may still have an open order. Nobody can end it through the API, and its business cannot be archived. No such data are known.
- A customer cannot cancel in the app. The outlet can, with the reason `customer_request`.
- Nobody is responsible yet for payments that need a review, and there is no page for them.
- Rows of the outbox are never deleted.
- The limit of requests counts on each server alone.
- How long personal data in orders are kept is not decided. After 24 hours they are hidden, not deleted.
