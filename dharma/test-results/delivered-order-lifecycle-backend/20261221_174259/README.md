# Delivered order lifecycle: backend validation

21 December 2026 · branch `feature/admin-panel-project` · nothing committed, nothing deployed

## 1. Summary

**Assessment: PASS.** Staff can mark a dispatched order as delivered through the Admin API. All approved rules, the migration and the isolation checks passed.

| Suite | Passed | Failed | Skipped | Total | Accepted baseline |
|---|---|---|---|---|---|
| Unit | 888 | 0 | 0 | 888 | 887 |
| Architecture | 46 | 0 | 0 | 46 | 46 |
| Admin API (database) | 873 | 0 | 1 | 874 | 862 |
| Customer integration (database) | 214 | 0 | 0 | 214 | 214 |
| **All** | **2021** | **0** | **1** | **2022** | **2009** |

The 13 additional tests are the new delivery tests: 12 in the Admin API suite, 1 unit test.

| Kind of problem | Found in this run |
|---|---|
| Application defects | None |
| Test-data problems | None in the final run. An earlier partial run had 2 failures caused by a wrong comparison in a new test (it compared two equal lists by reference). The test was corrected before the final run; the application was not changed for it |
| Infrastructure failures | None |
| Tests not executed | 1: `ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections`. It needs a copy of the development data, was also skipped in the baseline, and does not concern deliveries |

"Dispatched" in this report is the status `OutForDelivery` (5) in the code.

## 2. Files created or modified by this step

Production code:

| File (under `backend/src/`) | Change |
|---|---|
| `Order/Application/OrderActionContracts.cs` | New action `Deliver` with its codes `deliver` and `order.deliver` |
| `Order/Application/OrderActions.cs` | `DeliverAsync`, and the text "cannot be marked delivered" |
| `Dharma.Admin.Api/Controllers/AdminOrdersController.cs`, `PartnerOrdersController.cs` | One endpoint each |
| `Dharma.Infrastructure/Persistence/DharmaDbContext.cs` | `deliver` in the check constraint |
| `Dharma.Infrastructure/Persistence/Migrations/20261221114921_AddDeliverOrderAction.cs`, `.Designer.cs`, `DharmaDbContextModelSnapshot.cs` | The migration and the model snapshot |

Tests: new `DeliverActionMigrationMySqlTests.cs`; new cases in `OrderStockActionMySqlTests.cs`, `OrderActionApiMySqlTests.cs`, `MixedActionTests.cs`, `OrderActionContractTests.cs`.
Existing tests changed on purpose:

| Test file | Change | Reason |
|---|---|---|
| `AdminEndpointPolicyTests.cs` | The new shop-owner route is in the expected lists | A new route must be listed |
| `OrderActionMigrationMySqlTests.cs` | The refused example is now `delivered`, not `deliver` | `deliver` is valid now |
| `ReservationMigrationMySqlTests.cs` | One test stops at the reservation migration instead of the newest one | A newer migration exists |
| `OrderLifecycleTests.cs` | The full journey ends with the delivery | It used to end at dispatch |

Documents: `28-inventory-management.md` (new §20.8 and notes), `28-stage-b-reservation-design.md` §14, `05-api-contract.md`, `AI_PROJECT_STATUS.md`.

The status rule itself (`Order.IsAllowed`) already contained Dispatched → Delivered and was not changed. Full list: `evidence/files-changed-by-this-step.txt`.

## 3. API

| Who | Endpoint |
|---|---|
| Administrator | `POST /api/v1/admin/orders/{orderId}/deliver` |
| Shop owner | `POST /api/v1/partner/shops/{shopId}/orders/{orderId}/deliver` |

No body. Headers: `If-Match` with the order version, and `Idempotency-Key`.

| Situation | Answer |
|---|---|
| Delivered now | `200`, `changed: true`, new version in `ETag` |
| Same key again | `200`, the identical first answer |
| Already delivered, other key | `200`, `changed: false` |
| Any other status | `409 order_state_conflict`, "An order in status … cannot be marked delivered." |
| Version outdated / missing | `412 version_mismatch` / `428 precondition_required` |
| Key missing or invalid | `400 idempotency_key_invalid` |
| Shop or order not in the user's scope | `404 shop_not_found` / `order_not_found` |
| Wrong role / not signed in | `403` / `401` |

## 4. Roles and shop ownership

All verified through the API with the database:

- Administrators and the shop's owner can deliver (`Deliver_CompletesADispatchedOrder_AndChangesNothingElse`, both roles).
- A shop owner gets `404` for another shop, and for another shop's order under their own shop. Each attempt is audited as denied, and no other table changes. `deliver` is
  one of the actions this existing test goes through.
- Each route accepts only its own role; a token with forged roles gets `403`.
- **Former owner:** after the shop changed hands, the former owner gets `404` and nothing changes; the new owner can deliver (`AFormerOwner_CannotDeliver_AndTheNewOwnerCan`).

## 5. Status transition and final state

- Pending, Confirmed, Processing, Ready and Cancelled orders are refused with the delivery text. The order, its stock and its history stay as they were.
- After delivery, cancelling by staff and by the customer, dispatching and marking ready are refused with `409`. Unit tests cover Delivered as a final status.
- Failed or refused deliveries stay Dispatched. No new status was added.
- An inactive shop can still complete a dispatched order, as it can dispatch.

## 6. Repetition and concurrency

| Case | Result |
|---|---|
| 8 simultaneous requests, same key | One delivery, 8 identical answers |
| 8 simultaneous requests, different keys, owner and administrator | Exactly one `changed: true`; one history row; one success audit |
| The database connection fails during the commit, saved and not saved | Recorded once |
| Deliveries mixed at random with all other order and stock actions (`MixedActionTests`) | Passed; stock reconciles |

## 7. History and audit

A delivery writes one history row (Dispatched → Delivered, with the role) and one audit event `order.deliver` with the user and the status and version before and after. Refused
attempts are audited as denied, with the reason. A repeated request adds no history row and no audit event.

## 8. Migration `20261221114921_AddDeliverOrderAction`

It replaces one check constraint, `CK_order_action_requests_operation` on `order_action_requests`:

| | Permitted operations |
|---|---|
| Before | confirm, start_processing, ready, dispatch, cancel, expire |
| After | confirm, start_processing, ready, dispatch, **deliver**, cancel, expire |

The rule that only the system may record `expire` is unchanged.

| Check | Result |
|---|---|
| Database | `dharma_it_deliver_030bad820d7541a58f9625f0fe7a8039`, server `d6dc0ba2-f774-11f1-8877-26da3485ed0e`, MySQL 8.4.11, port 3307 |
| Apply, on existing orders, stock and action records | Passed. Only this table's definition and the migration list changed; the table's rows, and all other tables, are identical |
| Before applying | `deliver` refused (MySQL error 3819) |
| After applying | `deliver` accepted; `Deliver`, `DELIVER`, `delivered`, `deliver ` and `delivery_failed` refused; all earlier operations accepted |
| Roll back | Passed. The state equals the one before applying, and `deliver` is refused again |
| Apply again | Passed, same state as the first time |
| Roll back with a recorded delivery | Refused (`Refused_recorded_deliveries_exist`), nothing changes. This is intended: the older rule would not accept that record |
| Clean-up | Each of the 3 tests dropped its own database; none is left |

The comparisons are made inside the tests, which compare the full table definitions and row digests. A separate text dump of the table before and after was not saved. Output:
`evidence/migration-tests-output.txt`.

## 9. Inventory

- The statements of a delivery were recorded: **none of them touches an inventory table**, not even to read.
- Through the API, a full comparison of the database before and after a delivery shows changes in four tables only: orders, status history, action records and audit.
- On-hand and reserved quantities, reservations and movements are therefore unchanged. The stock reconciliation passed after the deliveries. It already expected Delivered orders to have been
  dispatched, so it needed no change.

## 10. Payment

- A delivery writes nothing about payment. There is no payment data in the order model, and none was added: no COD collection, no online payment success, no transaction, no gateway.
- The amounts of the order are unchanged. A missing payment method does not block a delivery.
- Document 28 §9 now says so. The cash confirmation applies once COD is built.
- Orders from before stock reservations can still only be cancelled if they are not dispatched yet, because confirming and dispatching need reserved stock. That rule is about stock and is unchanged.

## 11. Existing actions

Confirm, start processing, mark ready, dispatch and cancel passed in all their existing tests, including expiry, races and the runtime database account with restricted rights.
Checkout (185 Admin API and 64 customer API tests) and all inventory tests passed. All tests with their results: `evidence/test-list.txt`.

The portal and mobile app tests were not run in this step, because neither was changed.

## 12. Test server clean-up

Compared before and after all database tests. **All identical:**

| MySQL (port 3307) | Redis (port 6380) |
|---|---|
| Server UUID, version and container | Server identity |
| Database list: only the protected `dharma_it_devcopy_20261216_153521` and system databases | No keys before, none after |
| Checksums of every table, and schema, of the protected database | |
| Accounts, credential digests and grants | |
| Checked server settings | |

Three older `dharma_rt_*` test accounts existed before this step. They were left alone.

## 13. Development isolation

No access to Development was detected:

- All test connections were set to `127.0.0.1:3307` and `127.0.0.1:6380`.
- A watcher looked for connections to the Development ports 3306 and 6379 every second during the whole final run: 635 checks, none found.
- Docker's network counters of both Development containers are the same as before the first database test, and the same as at the end of the previous validation. They cover the partial run
  and the creation of the migration too, when the watcher was not running.
- The migration was generated with a connection string that cannot reach any server. The Customer API was not started in Development.

Limits: the counters are rounded (about 10 kB for MySQL), and the watcher checks once a second. The three pieces of evidence agree, but none was taken inside Development, because
connecting to it was not allowed.

## 14. Documents

They state the transition, both roles, the final status, that failed deliveries stay Dispatched, and that stock and payment are unchanged and no proof is needed. The cancel rule
(only up to Ready) already excludes delivered orders. No contradiction with the approved rules was found.

## 15. Git

| | |
|---|---|
| Branch / HEAD | `feature/admin-panel-project` / `6c88062ac3196e5d385da4238f55a9204755defd`, unchanged |
| Stashes | 2, unchanged (`ee619f5f`, `372a026e`) |
| Staged | 0 |
| Earlier uncommitted work | Checksums confirm that only the files of section 2 changed |

Full status: `evidence/git-after.txt`. After the final test run started, only documents were edited; no source or test code.

## 16. Limitations and risks

1. **Starting the Customer API in Development applies migrations.** Three are now pending there: `AddOrderActions`, `AddInventoryReservations` and `AddDeliverOrderAction`. Do not start it from this branch until that is
   planned.
2. **A mistaken delivery cannot be corrected.** This follows from the approved rule that Delivered is final. The confirmation dialog in the portal will be the only safeguard.
3. **Failed deliveries cannot be recorded yet.** They stay Dispatched and their stock stays deducted until "delivery failed" is built.
4. **Portal:** its current rules would offer "Cancel" as soon as Dispatched gets a next action. The portal step must prevent this; the backend refuses it in any case.
5. **Rollback** of the migration is impossible once a delivery is recorded.
6. **Release order:** stop both APIs, apply the migrations, run the grants procedure, start the backend, then release the portal.

## 17. Recommendation

Accept the backend, then approve the portal step: the "Mark as delivered" button with its confirmation dialog, for administrators and shop owners. After that, one end-to-end check on the isolated
Test server. Neither has been started.
