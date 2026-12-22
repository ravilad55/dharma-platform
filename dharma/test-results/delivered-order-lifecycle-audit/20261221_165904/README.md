# Delivered order lifecycle: Phase 1 audit and design

21 December 2026. Read-only audit of the source on `feature/admin-panel-project`, HEAD `6c88062`, including the uncommitted Admin Orders work. No database was contacted; statements about the schema come from the migrations and the EF model.

## Result: READY AFTER BUSINESS DECISIONS

There is no architectural blocker. The status, its number, the transition rule, the list, the counts and the labels already exist. What is missing is the **action** that sets the status, and **one small migration** to let the database record it.

Four decisions are needed first ([section 11](#11-risks-and-decisions)). The most important: the accepted inventory design ties Delivered to Cash on Delivery (COD), and this phase excludes payment.

In this report, sections marked **Verified** describe code that was read. Sections marked **Proposed** are design. "Dispatched" is the portal's label for the server status `OutForDelivery`; "Ready" is `ReadyForDelivery`.

## 1. Existing lifecycle (Verified)

| Action | From | To | Who | Stock |
|---|---|---|---|---|
| Place order | – | Pending | Customer | Reserved |
| Confirm | Pending | Confirmed | Administrator, shop owner | Stays reserved; must be reserved, and the shop active |
| Start processing | Confirmed | Processing | Same | None |
| Mark ready | Processing | Ready | Same | None |
| Dispatch | Ready | Dispatched | Same | On hand and reserved go down |
| Cancel | Pending, Confirmed, Processing, Ready | Cancelled | Same, with a reason | Released |
| Cancel | Pending | Cancelled | The customer | Released |
| Expire | Pending, after 24 hours or in an inactive shop | Cancelled | System | Released |
| **Deliver** | **Dispatched** | **Delivered** | **Nobody: no action exists** | – |

Every transition not listed is refused with `409 order_state_conflict`. Nothing leaves Delivered or Cancelled, and nothing can be cancelled after dispatch.

**Endpoints.** `POST {scope}/orders/{orderId}/confirm`, `/start-processing`, `/ready`, `/dispatch` and `/cancel`. `{scope}` is `/api/v1/admin` or `/api/v1/partner/shops/{shopId}`. Customers cancel with `POST /api/v1/orders/{orderId}/cancel`.

**What one action writes**, in a single transaction ([OrderActions.cs](../../../backend/src/Order/Application/OrderActions.cs)):

| Record | Content |
|---|---|
| `orders` | `Status`, `Version` + 1, `UpdatedAtUtc`; the confirmation deadline is cleared |
| `order_status_history` | From, to, actor role, reason, time |
| `order_action_requests` | Operation, request key and fingerprint, user, result, link to the history row |
| `admin_audit_events` | Staff only: before and after. Most refusals are recorded as `Denied` |
| Inventory tables | Only for dispatch, cancel and expiry |

**Order of checks:** lock the shop, check the owner, lock the order, look up the request key, check whether the order already has the target status, compare the version, check the transition.

## 2. Gap analysis (Verified)

| Part | Delivered today | Evidence |
|---|---|---|
| Status value | Exists, `6` | [Order.cs](../../../backend/src/Order/Domain/Order.cs) |
| Transition rule | Exists: Dispatched → Delivered only | [Order.cs:84](../../../backend/src/Order/Domain/Order.cs#L84) |
| `orders.Status` in the database | Accepts 6: an `int` without a list of allowed values | Migration `20260914182002_AddOrderPersistence` |
| Status history | Accepts it | Same |
| List, filter, details, counts | Include it; the count shows 0 | `StaffOrderQueries.cs`, `EfStaffOrderReadStore` |
| Portal label, chip, card, filter | Exist | [format.ts](../../../admin/src/features/orders/format.ts), [OrderStatusChip.tsx](../../../admin/src/features/orders/OrderStatusChip.tsx) |
| Customer app label and text | Exist ("Your order was delivered.") | [orderStatus.ts](../../../mobile/src/features/orders/orderStatus.ts) |
| Stock reconciliation | Already expects "Dispatched" stock for a delivered order | [inventory-reconciliation.sql](../../../scripts/db/inventory-reconciliation.sql), check 08 |
| **Action, codes, audit code** | **Missing** | [OrderActionContracts.cs:10](../../../backend/src/Order/Application/OrderActionContracts.cs#L10) |
| **Endpoints** | **Missing** | `AdminOrdersController`, `PartnerOrdersController` |
| **Recording the action** | **Refused by the database** | Constraint `CK_order_action_requests_operation`, [DharmaDbContext.cs:163](../../../backend/src/Dharma.Infrastructure/Persistence/DharmaDbContext.cs#L163) |
| **Portal button** | **Missing** | [rules.ts](../../../admin/src/features/orders/rules.ts) |

An existing test even checks that the operation `deliver` is refused: [OrderActionMigrationMySqlTests.cs:159](../../../backend/tests/Dharma.Admin.Api.Tests/OrderActionMigrationMySqlTests.cs#L159).

## 3. Recommended transition (Proposed)

`Dispatched → Delivered`, from no other status, through the existing action service.

| Question | Recommendation |
|---|---|
| Other starting statuses | None. The existing rule already refuses all others. An order already Delivered is handled as a repetition |
| Confirmation | A simple dialog. No note, reference or proof of delivery |
| Why no note or reference | It would invite personal data into a permanent record, and no screen shows it. Proof of delivery needs file storage and a delivery workflow that do not exist |
| Inactive shop | Allowed, as for dispatch: an inactive shop finishes its confirmed orders |
| Recorded time | The moment staff press the button, not the real handover. The dialog should not suggest otherwise |
| Undo | None. Delivered is final |

**Repeated requests**

| Case | Answer |
|---|---|
| Same key again | `200` with the first result; nothing is written |
| Order already Delivered, new key | `200` with `changed: false`. No second history entry, version unchanged. The new key is recorded, as for confirm |
| Several at the same time | The order lock lets one through; the others get one of the two answers above |

Dispatch answers `409` in the second case because a second answer could send a parcel twice. Delivering has no such effect, so the normal pattern fits.

**Cancellation.** Verified: a delivered order cannot be cancelled by staff or customer. A test already covers staff; the customer case should be added.

## 4. Roles (Proposed)

| Option | Assessment |
|---|---|
| Administrator only | Safest against false reports, but administrators do not see the handover. Every shop would depend on Dharma |
| **Administrator and the shop's owner** | **Recommended.** Same access as dispatch, and already foreseen in the inventory design ([doc 28 §7.3 and §12](../../../docs/architecture/28-inventory-management.md)) |
| Delivery agent | Not now. No role, assignment or screens exist |

Shop owners would report their own deliveries without proof. Each action is recorded with user, role and time, so a dispute can be traced. The existing ownership check under the shop lock also stops former owners and other shops.

## 5. Database and migration

**Verified:** storing the status needs no change. Recording the action does. Without a migration, every deliver request would fail with a server error, and nothing would be saved.

**Proposed migration `AddDeliverOrderAction`** (not created):

```sql
-- Up
ALTER TABLE `order_action_requests` DROP CHECK `CK_order_action_requests_operation`;
ALTER TABLE `order_action_requests` ADD CONSTRAINT `CK_order_action_requests_operation` CHECK (
  CAST(`Operation` AS BINARY) IN ('confirm', 'start_processing', 'ready', 'dispatch', 'deliver', 'cancel', 'expire')
  AND (CAST(`Operation` AS BINARY) <> 'expire' OR CAST(`ActorType` AS BINARY) = 'System'));
```

- **No new table, column or index, and no change to existing rows.** The new rule accepts everything the old one did.
- **Down** restores the old list. It must first refuse, with the existing `MigrationGuard`, if any `deliver` row exists; otherwise it would fail halfway or lose history.
- **Between the two statements** the check is absent, because MySQL commits each one. Both APIs must be stopped, as for earlier migrations.
- **Duration:** MySQL probably rebuilds the table to add the check. Measure this on a copy before production.
- **Order of release:** migration, then the grants procedure (required after every migration, script unchanged), then the backend, then the portal.
- **Code rollback:** the older code still reads delivered orders. The migration can stay.

**Development warning.** `Dharma.Api` applies all pending migrations when it starts in Development ([DevelopmentDatabase.cs:17](../../../backend/src/Dharma.Infrastructure/Persistence/DevelopmentDatabase.cs#L17)). According to the project documents, `AddOrderActions` and `AddInventoryReservations` are not applied there yet. Starting it from a branch with the new migration would apply all three.

## 6. Inventory impact: none

**Verified**
- Dispatch is the only order action that lowers on-hand stock, and it settles the reservation at the same time.
- The service calls inventory changes only for cancel and dispatch ([OrderActions.cs:269](../../../backend/src/Order/Application/OrderActions.cs#L269)).
- The database allows one settlement per reservation, so a second deduction would be refused.
- An order reaches Dispatched only if its stock was reserved.

**Proposed:** deliver makes no inventory call at all, not even a read. It then creates no movement, releases nothing and changes no quantity. Existing check 08 would report any mismatch, and check 11 any missing history. Neither needs a change.

## 7. Payment impact: none in this phase

**Verified:** the Payment projects are empty. Orders have no payment method or status, and checkout asks for none.

Deliver must therefore not record, imply or show that money was received. The dialog should say so.

**Conflict with the accepted design.** [Doc 28 §9](../../../docs/architecture/28-inventory-management.md) says:
- Delivered for a COD order requires the confirmation that the full amount was collected.
- Orders without a payment method can only be cancelled.

Today no order has a payment method. Following that text, no order could be delivered. The document must be amended if deliver is released before COD.

**Adding COD later is possible without breaking this action.** An optional `cashCollected` can be added to the request; the stored fingerprint leaves out absent fields. Orders delivered before then would have no record of whether cash was collected.

**Outside this phase:** COD collection, online payment, refunds, settlement between shop and Dharma, revenue figures.

## 8. API (Proposed)

| Route | Role |
|---|---|
| `POST /api/v1/admin/orders/{orderId}/deliver` | Administrator, all shops |
| `POST /api/v1/partner/shops/{shopId}/orders/{orderId}/deliver` | Owner of that shop |

- **Request:** no body. Headers `If-Match` (version) and `Idempotency-Key`, as for the other actions.
- **Answer:** the existing `OrderActionDto` and `ETag`, with `action: "deliver"`, `fromStatus: 5`, `status: 6`.
- **Audit code:** `order.deliver`.
- **Unchanged:** all existing routes and contracts, including those of the customer app.

| Answer | When |
|---|---|
| `400 idempotency_key_invalid` | Key missing or invalid |
| `401`, `403` | Not signed in; wrong role |
| `404 shop_not_found`, `order_not_found` | Not the caller's shop, or an unknown order |
| `409 order_state_conflict` | Order is not Dispatched |
| `409 idempotency_conflict`, `order_busy` | Key used for another request; order locked by another change |
| `412 version_mismatch`, `428 precondition_required` | Order changed; version missing |
| `503 order_outcome_unknown` | The database did not confirm the save |

**Trap for the implementation:** the refusal text uses "cancelled" for any action it does not list ([OrderActions.cs:322](../../../backend/src/Order/Application/OrderActions.cs#L322)). Deliver needs its own line, or staff would read "cannot be cancelled".

## 9. Admin portal (Proposed)

- Add "Mark delivered" for Dispatched orders, for both roles.
- Ask first: "Mark order … as delivered? This cannot be undone, and it does not record a payment." Buttons: "Mark delivered" and "Not yet".
- Reuse without change: one request per click, same key on retry, rereading after an uncertain answer, refreshing details, list and counts, and the history display.
- No new page, library or delivery-agent feature.

**Trap for the implementation:** [rules.ts:24](../../../admin/src/features/orders/rules.ts#L24) adds "Cancel" to every status that has a next action. Simply adding deliver would offer "Cancel order" on dispatched orders, which the server always refuses.

The customer app needs no change; it already shows the status.

## 10. Test plan (Proposed)

**Backend**

| Area | Tests |
|---|---|
| Transition | Dispatched → Delivered for both roles; refused from each of the other five statuses |
| Records | Version + 1, one history entry with the right role, one action record, one audit entry with before and after |
| Repetition | Same key; new key; same key for another action or order |
| Concurrency | Eight requests at once with the same and with different keys; lock timeout; commit not confirmed, saved and not saved |
| Access | Other shop, foreign order under the own shop, Dharma-operated shop, former owner, transfer at the same moment, wrong role, customer token |
| Inventory | Balances, reservations and movements identical before and after; reconciliation script clean |
| Payment | Order amounts unchanged; no payment field in any answer |
| Afterwards | Cancel by staff and customer refused; every other action refused; inactive shop allowed |
| Runtime account | Deliver works with the restricted database account |
| Migration | From empty and with data; Down without and with `deliver` rows; wrong spellings refused; no pending model change |

**API:** both routes with `ETag` and replay, all answers in section 8, delivered orders in list, filter, details and counts, and no customer data in answers or logs.

**Portal**

| Area | Tests |
|---|---|
| Visibility | Button only for Dispatched; **no "Cancel" there**; none for Delivered |
| Dialog | Nothing sent before confirming; "Not yet" sends nothing |
| Outcomes | Success, refusal, outdated page, already delivered |
| Recovery | Lost answer, lost request with the same key, order not readable, timeout |
| Refresh | Double click sends one request; card, filter and history update |

**Existing tests that must change, by intention:**
- `OrderActionMigrationMySqlTests`: `deliver` moves from refused to accepted.
- `AdminEndpointPolicyTests`: two new routes.
- `OrderActionContractTests`: the new codes.
- `rules.test.ts` and `OrderActions.test.tsx`: status 5 now offers one action.
- `ReservationMigrationMySqlTests` (R14) migrates to the latest schema and compares it after a refused rollback. It probably has to name its migration instead.

Then run all suites, add deliver to the full lifecycle and mixed-action tests, and repeat the end-to-end run on the Test stack.

## 11. Risks and decisions

### Decisions needed

| # | Question | Recommendation |
|---|---|---|
| **1** | May Delivered be released **before** COD, although doc 28 §9 couples them? | Yes, as a statement about the parcel only. Amend doc 28, and require the cash confirmation once COD exists |
| **2** | Who may mark an order delivered? | Administrator and the shop's owner |
| **3** | What happens to a refused or failed delivery until it has its own action? | It stays Dispatched. Never mark it Delivered to close it. Plan "delivery failed" as the next step |
| **4** | Is it accepted that Delivered is final, with a simple dialog and no proof? | Yes for this release |

The migration in section 5 also needs your approval.

### Risks

| Risk | Handling |
|---|---|
| **Failed deliveries have no exit.** Delivered becomes the only button, so staff may use it to clear the list | Decision 3 and clear dialog text |
| Delivered marked by mistake cannot be corrected | Confirmation dialog; a correction would be a separate, audited feature |
| Shops report their own deliveries | Audit trail; later proof or customer confirmation |
| Backend released before the migration | Every deliver request fails and nothing is saved. Keep the release order in section 5 |
| Development database migrated unintentionally | Do not start `Dharma.Api` in Development from the new branch without approval |
| Customers get no message | No notification exists; the app shows the new status when it is opened or refreshed |

### Security review

- **Permissions** are enforced in the backend by role policy and by the ownership check under the shop lock. The new action inherits both.
- **Privacy:** the request has no text field, so nothing personal can enter it. The logs of the action service hold ids and codes. The action answer has no customer data.
- **Integrity:** history and action records are append-only for the application account.
- **No new dependency** or package is needed.

## 12. Implementation sequence (Proposed)

1. Decide the four questions, approve the migration, amend doc 28.
2. Backend: action, codes, routes, migration, tests. Validate on the isolated Test server. Stop for review.
3. Portal: button, dialog, tests. Stop for review.
4. End-to-end run on the Test stack, including the inventory comparison. Stop for review.

"Delivery failed", COD and returns follow as separate work.

## 13. Files likely to change

| Area | Files |
|---|---|
| Order module | `OrderActionContracts.cs`, `OrderActions.cs` in `backend/src/Order/Application/` |
| Admin API | `AdminOrdersController.cs`, `PartnerOrdersController.cs` |
| Persistence | `DharmaDbContext.cs`, new migration with designer file, model snapshot |
| Backend tests | The files named in section 10, `OrderActionMySqlTests`, `OrderStockActionMySqlTests`, `OrderActionApiMySqlTests`, `OrderLifecycleTests`, `MixedActionTests`, `StaffOrderListMySqlTests`, `CustomerOrderCancellationTests` |
| Portal | `types.ts`, `rules.ts`, `format.ts`, `OrderActionPanel.tsx` in `admin/src/features/orders/`, and their tests including `api.test.ts` |
| Documents | `05-api-contract.md`, `28-inventory-management.md`, `28-stage-b-reservation-design.md`, `AI_PROJECT_STATUS.md` |

**No change expected:** `Order.cs`, `EfOrderActionStore.cs`, all inventory code, the grants and reconciliation scripts, and the customer API and app.

## 14. Git status

Only this report folder was added. No source, test, migration or configuration file was changed, and no database, Redis or package was touched.

| Item | Before and after |
|---|---|
| Branch, HEAD | `feature/admin-panel-project`, `6c88062ac3196e5d385da4238f55a9204755defd` |
| Staged files | 0 |
| Stashes | 2, unchanged |
| Checksums of tracked changes and of earlier untracked files | Identical |

Details: [git-before.txt](git-before.txt), [git-after.txt](git-after.txt).

## Final assessment

**READY AFTER BUSINESS DECISIONS.** Once the four decisions and the migration are approved, the change is small and follows existing patterns.
