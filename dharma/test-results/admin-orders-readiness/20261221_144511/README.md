# Admin Orders module: readiness assessment

**Date:** 2026-12-21. **Code state:** `feature/admin-panel-project` at `6c88062`, clean working tree.
**Scope:** investigation only. No code, schema, database, account or stash was changed.

## Summary

**Backend work is needed first, but it is small and only reads data.** Changing orders already works: confirm, start processing, mark ready, dispatch and
cancel exist for administrators and shop owners, with permissions, stock handling, audit and duplicate protection. What is missing is **finding and viewing** orders:

1. There is no order list, search, filter or count. An order can be opened only by its internal ID.
2. The order answer leaves out the delivery address, the contact, the shop name, the confirmation deadline and the cancellation note.

Neither needs a migration. After that, most of the work is in the portal.

**Not possible in this module without separate approval:**

- **Marking an order as delivered.** No action or endpoint exists, and the database refuses the action name. Orders end at "Out for delivery".
- **Payment method and payment status.** Neither is stored anywhere.

This is the same work as **stage 3B** in the Android plan (`test-results/android-release-stage-1/20261221_114709/`). Delivery and Cash on Delivery are stage 3A there.
Please approve them as one plan, not two.

### Decisions needed

| # | Question | Recommendation | Needed for |
|---|---|---|---|
| Q1 | May **shop owners** see the customer's name, phone and address? | Yes, in the details of their own shop's orders only; never in the list | Phase 1 |
| Q2 | Do **administrators** see the full phone number, or a masked one with an audited "reveal"? | Full number in the details only. A reveal needs its own endpoint and audit action | Phase 1 |
| Q3 | Should this follow stage 3A (delivery and COD), or come before it? | Before it. Phases 1–3 need no migration, and shops can then work on orders up to dispatch | Order of work |
| Q4 | May an index `(Status, CreatedAtUtc)` be added later? | Not now. Decide when the order volume is known (section 10, R4) | Later |

---

## 1. Current implementation

### Why Orders is marked "Planned"

The label is **fixed text in the portal**. It does not check the backend.

| Place | Content |
|---|---|
| `admin/src/layout/navigation.tsx` | `Orders` (`/orders`, administrators) and `My shop orders` (`/my-shop/orders`, shop owners) have `availability: "planned"` |
| `admin/src/layout/Sidebar.tsx:66-68` | Shows the "Planned" label for that value |
| `admin/src/app/routes.tsx:69-72` and `:101-104` | Both routes open `PlannedModulePage` |
| `admin/src/features/planned/modules.ts:34-42, 51-58` | Lists the missing backend support |

The placeholder text is partly out of date:

| Listed as missing | Actual state |
|---|---|
| List all orders with filters for status, shop and date | **Still missing** |
| View order details, items, address and status history | **Partly there:** items and history yes, address no |
| Change order status through the state machine (audited) | **Exists**, up to dispatch |
| Shop-owner orders API limited to the owner's shop | **Partly there:** single order and actions yes, list no |
| Update fulfilment status (audited) | **Exists**, up to dispatch |

### What exists

| Area | State | Main files |
|---|---|---|
| Order rules | Complete state machine | `Order/Domain/Order.cs:72-86` |
| Order actions | One transaction each, with locks, version check, duplicate protection, audit and stock | `Order/Application/OrderActions.cs` |
| Staff read | One order by ID, no contact data | `EfStaffOrderReadStore` in `EfOrderActionStore.cs:120-141` |
| Customer list and details | Customer's own orders only. **Must not be reused for staff** | `EfOrderHistoryStore.cs`, `OrdersController.cs` |
| Expiry of unconfirmed orders | After 24 hours, by a worker in the customer API | `OrderExpiry.cs`, `ReservationExpiryWorker.cs` |
| Portal | No order code, only the two placeholders | – |

Backend paths are below `backend/src/`.

---

## 2. Existing API endpoints

All on `Dharma.Admin.Api`. `{scope}` is `api/v1/admin` or `api/v1/partner/shops/{shopId}`.

| Method and path | Effect | Required headers |
|---|---|---|
| `GET {scope}/orders/{orderId}` | One order with items, status history and version | – |
| `POST {scope}/orders/{orderId}/confirm` | `Pending` → `Confirmed` | `If-Match`, `Idempotency-Key` |
| `POST {scope}/orders/{orderId}/start-processing` | `Confirmed` → `Processing` | Same |
| `POST {scope}/orders/{orderId}/ready` | `Processing` → `ReadyForDelivery` | Same |
| `POST {scope}/orders/{orderId}/dispatch` | `ReadyForDelivery` → `OutForDelivery`; takes units off the stock | Same |
| `POST {scope}/orders/{orderId}/cancel` | → `Cancelled`; releases the stock. Body: `reason`, `note` | Same |

The version is in the answer body as well as in `ETag`. The portal should use the body, because CORS does not expose `ETag` (`CorsConfiguration.cs:26`).

**Supporting endpoints the portal can use:** `GET admin/shops` (with search, for the shop filter) and `GET partner/shops` (the owner's shops).

**Customer API, not for the portal:** `POST/GET api/v1/orders`, `GET api/v1/orders/{id}`, `POST api/v1/orders/{id}/cancel`.

---

## 3. Missing APIs

Names of new fields and of the summary endpoint are proposals. The list endpoint follows the design in doc 28 §10.4.

| # | Missing | Proposal | Migration? |
|---|---|---|---|
| M1 | **Order list**, both roles | `GET {scope}/orders` with `status`, `search` (order number), `from`, `to`, `page`, `pageSize`; `shopId` for administrators only | No |
| M2 | **Counts per status** | `GET {scope}/orders/summary` | No |
| M3 | **Complete details** | Extend the existing `GET` with the fields below | No |
| M4 | Deliver, delivery failed | Stage 3A | **Yes** |
| M5 | Payment method and status | Stage 3A | **Yes** |
| M6 | Audit viewer | Separate module; not needed here (section 5) | No |

**M1, list row:** ID, order number, shop ID and name, status, total, currency, number of items, created, confirmation deadline. No customer data. Newest first, then by ID, so that pages never overlap.
The existing movement history already shows the pattern for time filters: ISO times with an offset, `from` inclusive, `to` exclusive (`InventoryQueries.cs`).

**M3, additional fields** (all already stored):

| Field | Source | Who |
|---|---|---|
| Shop name | `pooja_shops` | Both |
| Contact name, phone, delivery address | `order_addresses` | Depends on Q1 and Q2 |
| Tax, discount, delivery fee | `orders` | Both |
| Confirmation deadline | `orders.ReservationExpiresAtUtc` | Both |
| Cancellation note | `order_action_requests.Note` | Both. Today it is stored but **cannot be read anywhere** |
| Name of the staff member in the history | `order_action_requests.ActorUserId` | Administrators only. Owners see "Dharma administrator", as in the stock history |

`StaffOrderDto` states "No customer contact data" on purpose (`OrderActionContracts.cs:146`). Adding contact data reverses that choice, which is why Q1 and Q2 come first.

---

## 4. Permission and security assessment

**The existing boundaries are sound and tested.** Roles, account and session are read from the database on every request; roles in the token are ignored.

| | Administrator | Shop owner, own shop | Shop owner, other shop | Customer |
|---|---|---|---|---|
| Open one order | All shops | Yes | 404 | 401 (token is for the other API) |
| Order actions | All shops | Yes | 404, recorded as `Denied` | 401 |
| List orders | **Not available** | **Not available** | – | – |
| Use the other role's routes | 403 | 403 | 403 | 401 |

So the answer to the ownership question is **yes for a single order and its actions**. For lists, the rule must be built and tested.

- **Ownership of actions** is checked inside the transaction while the shop is locked (`OrderActions.cs:207-213`), so an owner who has just lost a shop cannot change its orders.
- **Shops operated by Dharma** have no owner. Only administrators reach their orders.
- **After a change of owner**, the orders stay with the shop. With Q1 approved, the new owner also sees contact data of older orders.

**Requirements for the new endpoints**

1. The shop owner's list filters by the shop in the route after an ownership check. It accepts no `shopId` parameter.
2. Contact data appears only in the details, never in lists, logs, audit records or error messages.
3. `%` and `_` in the search text are escaped, as in `CatalogPaging.ContainsPattern`.
4. Partner endpoints are added to the lists in `AdminEndpointPolicyTests`. That test fails until this is done. The administrator endpoints are covered automatically.

---

## 5. Order lifecycle assessment

### Statuses and actions

| Code | Status | Staff actions | Stock |
|---|---|---|---|
| 1 | Pending | Confirm, Cancel | Reserved for at most 24 hours |
| 2 | Confirmed | Start processing, Cancel | Reserved, no deadline |
| 3 | Processing | Mark ready, Cancel | Reserved |
| 4 | Ready for delivery | **Dispatch**, Cancel | Reserved |
| 5 | Out for delivery | **None available** | Already deducted |
| 6 | Delivered | None (cannot be reached today) | – |
| 7 | Cancelled | None | Released |

The API sends the status as a number. Customers can cancel only while the order is `Pending`.

### Cancellation, reservation release and dispatch

- **Cancel** releases all reserved units in the same transaction. It works in every status up to "Ready for delivery".
- **Dispatch** always covers the whole order. It takes the units off both the stock on hand and the reserved quantity.
- **After dispatch, nothing can be cancelled.** A refused delivery cannot be recorded today.
- **If cancel and dispatch arrive together,** exactly one succeeds. The other gets a clear refusal.
- **A second dispatch with a new key is refused** (409), so that a parcel is not sent twice. The other actions answer "already done" (200, `changed: false`).
- **Confirming too late** cancels the order, releases the stock and answers `409 order_expired`. The page must then reload the order.
- **Inactive shop:** confirming is refused; processing, dispatching and cancelling still work.
- **Orders from before reservations** cannot be confirmed (`reservation_missing`), only cancelled. A `Pending` order without a deadline is such an order.

**Cancellation reasons:** `customer_request`, `out_of_stock`, `address_not_served`, `suspected_abuse`, `other`. A note is required for `other`, has at most 500 characters, and must not contain phone numbers or email addresses.

### Why "Delivered" needs separate work

The rule `OutForDelivery → Delivered` exists in the domain, but nothing uses it. `OrderAction` has no such action, and the database accepts only
`confirm`, `start_processing`, `ready`, `dispatch`, `cancel` and `expire` (`DharmaDbContext.cs`, constraint `CK_order_action_requests_operation`). A new action therefore needs a migration.

### Payment

**Nothing exists.** The Payment projects contain no code, `orders` has no payment column, and checkout asks for no method. Doc 28 §9 describes Cash on Delivery, but it is not built.
The page must not show a payment method, "Unpaid", "COD" or a revenue figure. The amounts it may show are order totals, not money received.

### History and audit

| Record | Content | Readable through the API? |
|---|---|---|
| `order_status_history` | Every status change: from, to, type of actor, reason, time | **Yes**, in the order details |
| `order_action_requests` | Every accepted action: user, note, version, correlation ID | **No** |
| `admin_audit_events` | Staff successes, refusals and failures, with user and session | **No.** No endpoint reads any audit record |

The status history is enough for the order page. M3 adds the note and the staff name. Refused attempts stay in the audit table.

---

## 6. Proposed admin screen structure

One shared view for both roles, as `ProductCatalogView` already does.

| Screen | Path | Content |
|---|---|---|
| Orders | `/orders` | Administrators, all shops |
| My shop orders | `/my-shop/orders` | Shop owners; shop selector if they own several, as on My shop products |
| Order details | `/orders/:orderId` and `/my-shop/orders/:shopId/:orderId` | Own page, so that it can be linked and reloaded |

**List**
- Summary cards per status; a click filters the table.
- Filters: order number, status, date range, and shop (administrators only, with server search).
- Columns: order number, shop, status, items, total, placed, and "confirm before" for pending orders.
- Filters and page are kept in the URL, so that going back from an order returns to the same list.

**Details**
- Header with number, status, shop and the actions allowed in this status.
- Products and quantities, amounts, delivery contact and address, status history.
- No payment section until stage 3A.

**Actions**
- Every action asks for confirmation. Dispatch says that stock is deducted and that the order cannot be cancelled afterwards.
- Cancel has a form with reason and note.
- The server always decides. The page hides impossible actions only for convenience.

**Behaviour after an answer**

| Answer | Page |
|---|---|
| 200 | Reload the order, the list and the counts |
| 412, 409 `order_state_conflict`, `order_expired` | Explain, reload, and let the user decide again |
| 409 `order_busy`, 503 `order_outcome_unknown`, 5xx, no answer | Offer to repeat with the **same key**. Never claim that nothing was saved |
| 400 `order_invalid` | Messages at the fields |

The key can stay in the memory of the open dialog. The stock forms also store theirs in the browser, but orders do not need that: after a page reload, the order's status shows what happened, and the server prevents a second dispatch.

### Feasibility of the requested features

| Feature | Feasible? | Needs |
|---|---|---|
| Summary | Yes | M2 |
| Table, search, filters, pagination | Yes | M1 |
| Details, products, quantities | **Today**, if the ID is known | – |
| Customer and delivery address | Yes | M3, Q1, Q2 |
| Payment method and status | **No** | Stage 3A |
| Status actions up to dispatch | **Today** | – |
| Mark as delivered | **No** | Stage 3A |
| Cancellation with confirmation | **Today** | – |
| Status history | **Today** | Note and staff name need M3 |
| Loading, empty and error states | Yes | Existing components |

**Reusable:** `DataTable`, `SearchFilterBar`, `ConfirmDialog`, `FormDialog`, `StatCard`, `StateViews`, `PageHeader`, `ifMatch()`, `apiClient`.

---

## 7. Files expected to change

New files are marked **new**; their names are proposals.

### Backend (Phase 1)

| File | Change |
|---|---|
| `Order/Application/StaffOrderQueries.cs` **new** | List query with validation, list row and summary |
| `Order/Application/OrderActionContracts.cs` | More fields in `StaffOrderDto` and `StaffOrderHistoryDto` |
| `Order/Application/OrderActionStore.cs` | `IStaffOrderReadStore`: list and summary |
| `Order/Application/OrderActions.cs` | List and summary next to `GetAsync`, with the same ownership check. The actions stay unchanged |
| `Dharma.Infrastructure/Persistence/EfOrderActionStore.cs` | Queries in `EfStaffOrderReadStore` |
| `Dharma.Admin.Api/Controllers/AdminOrdersController.cs`, `PartnerOrdersController.cs` | List and summary. The class route contains `{orderId}`, so it must move to the actions or the lists need their own controllers |
| `Dharma.Admin.Api/Controllers/OrderEndpoint.cs` | Error handling for invalid list filters |

**Two architecture tests to respect** (`OrderActionStoreAccessTests`):
- Only listed files may read `orders` and `order_action_requests`. Queries in `EfOrderActionStore.cs` need no exception.
- `ReservationExpiresAtUtc` may appear in only two files of `Order/Application`. Give the new field another name, for example `ConfirmBeforeUtc`, or extend the test deliberately.

### Portal (Phases 2 and 3)

| File | Change |
|---|---|
| `admin/src/features/orders/` **new** | `types.ts`, `api.ts`, `hooks.ts`, `format.ts`, `orderRules.ts`, `OrdersPage.tsx`, `MyShopOrdersPage.tsx`, `OrdersView.tsx`, `OrderFilters.tsx`, `OrderSummaryCards.tsx`, `OrderDetailPage.tsx`, `OrderStatusChip.tsx`, `OrderActions.tsx`, `CancelOrderDialog.tsx`, `useOrderAction.ts`, `testData.ts`, and tests |
| `admin/src/app/routes.tsx` | Two routes replaced, two added |
| `admin/src/layout/navigation.tsx` | Both entries become `available` |
| `admin/src/features/planned/modules.ts` | Both entries removed |
| `admin/src/api/errors.ts` | Messages for the order codes. None exist today, so users would get general texts |
| `admin/src/features/dashboard/metrics.tsx`, `DashboardPage.tsx` | Order count from M2; remove the outdated reason. Can be left for later |

### Tests and documents

| File | Change |
|---|---|
| `backend/tests/Dharma.Admin.Api.Tests/StaffOrderListMySqlTests.cs` **new** | Section 8 |
| `AdminEndpointPolicyTests.cs`, `OrderActionApiMySqlTests.cs` | New partner endpoints |
| `backend/tests/Dharma.Unit.Tests/StaffOrderQueryTests.cs` **new** | Filter validation |
| `Sidebar.test.tsx`, `routes.test.tsx`, possibly `DashboardPage.test.tsx` | `Sidebar.test.tsx` expects "My shop ordersPlanned" today |
| `docs/architecture/05-api-contract.md`, `28-inventory-management.md`, `docs/AI_PROJECT_STATUS.md`, `admin/README.md` | New endpoints and state. The Order row in the status document is out of date (it says "no dispatch, expiry") |

**Not expected to change:** `Order.cs`, `OrderExpiry.cs`, checkout, inventory services, migrations, the customer API, the mobile app, runtime grants.

---

## 8. Required tests

### Existing coverage

| Area | State |
|---|---|
| Transitions, versions, duplicate requests, races, lost answers | Strong (`OrderActionMySqlTests`, `OrderStockActionMySqlTests`) |
| Stock on cancel, dispatch and expiry | Strong (`OrderInventoryMySqlTests`, `ReservationExpiryMySqlTests`, `OrderLifecycleTests`) |
| Roles and ownership over HTTP | Good (`OrderActionApiMySqlTests`, `AdminEndpointPolicyTests`) |
| Staff list, search, filters, counts | **None**, because the feature is missing |
| Portal order pages | **None** |
| Delivered, delivery failed, payment | **None** beyond the domain rule |

**Run for this report** (tests without a database): portal 512 of 512, unit 848 of 848, architecture 46 of 46 passed.
**Not run:** the MySQL and Redis suites, because they write to the Test environment. Their last recorded results are in `test-results/stage-c7/`.

### New backend tests

- List: each filter alone and combined, invalid filters, limits of a date range, paging without overlap, equal creation times, page number too large.
- Search: full number, part of a number, `%` and `_` as text.
- Ownership: another owner's shop, a Dharma shop, a former owner after a transfer, a person with both roles.
- Privacy: no contact data in the list; in the details exactly what Q1 and Q2 allow; none in logs.
- Counts agree with the list for the same shop.
- The read endpoints change nothing.

### New portal tests

- Both pages for the right role, refused for the other.
- Only allowed actions for each of the seven statuses; an unknown status does not break the page.
- Correct `If-Match` and `Idempotency-Key`; the same key on a repeat, a new one after an edit.
- Every row of the answer table in section 6.
- Cancel form: missing reason, missing note for `other`, server messages at the fields.
- Double click sends one request.
- Loading, empty and error states; filters kept after going back.

**Browser check** in the Test environment: an order from `Pending` to dispatch, and one cancellation, for each role.

---

## 9. Implementation phases

| Phase | Content | Migration | Waits for |
|---|---|---|---|
| **0** | Answers to Q1–Q3 | – | You |
| **1. Backend reads** | M1, M2, M3 with tests | No | Phase 0 |
| **2. Portal, read only** | List, filters, summary, details for both roles; remove "Planned" | No | Phase 1 |
| **3. Portal actions** | Confirm, process, ready, dispatch, cancel | No | Phase 2 |
| **4. End-to-end check** | Browser test in the Test environment, documents | No | Phase 3 |
| **Later: stage 3A** | Delivered, delivery failed, COD fields, then the matching parts of the order page | **Yes** | Own approval |

Phase 2 is useful alone: staff can then find orders and see where they go. Each phase ends with a report and waits for approval.

---

## 10. Risks and dependencies

| # | Risk | Effect | Handling |
|---|---|---|---|
| R1 | **Orders cannot be completed.** After dispatch they stay "Out for delivery" for good | The list fills up with orders that look open, and refused deliveries cannot be recorded | Tell users clearly; plan stage 3A soon after |
| R2 | **Customer data** becomes visible in the portal for the first time | Privacy | Q1, Q2; details only; tests |
| R3 | **The portal stops waiting after 15 seconds** (`client.ts:10`), but the server may try three times and wait up to 5 seconds per lock | An action can succeed although the page reports no answer | Repeat with the same key (section 6) |
| R4 | **No index for a list across all shops** by date. Shop lists can use `(ShopId, Status, CreatedAtUtc)` | Slow with many orders | Fine at the start. Measure in Phase 1; an index needs a migration and approval (Q4) |
| R5 | **Order numbers are long** (`DRM-` and 28 random characters) | Hard to read out on the phone; users will search for parts, which cannot use the index | Search for parts; changing the format is a separate decision |
| R6 | **The Development database may lack the order migrations.** The documents say they were not applied; this was not checked now | Order endpoints would fail there with 500 | Develop against the Test environment. Do not start the customer API in Development, because it applies migrations |
| R7 | **Release blocker from stage C:** the runtime account's privileges must be updated by an operator | Not caused by this module, but needed before production | Existing checklist, doc 28-C §9.2 |
| R8 | **Nobody is told about a new order,** and unconfirmed orders are cancelled after 24 hours | Orders are lost if nobody looks | Show the deadline; refresh the list regularly; notifications are separate |
| R9 | **The existing shop filter loads only 100 shops** (`catalog/api.ts:190-196`) | Shops missing from the filter | Use the server search of `GET admin/shops` instead |

---

## Conclusion

**The Orders module requires backend development first, but only a small part.** The difficult half already exists and is well tested: status changes, stock, permissions, audit and
protection against duplicates. The missing half is reading: a list, counts and complete details. It needs no migration and no change to order or inventory rules.

After Phase 1, the module can be built mainly in the portal. "Delivered" and payment are not part of it and need stage 3A.

**Nothing has been implemented. Work stops here until you approve.**
