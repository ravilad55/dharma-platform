# Admin Orders phase 1: implementation and test report

Date: 2026-12-21. Branch `feature/admin-panel-project`, on top of `6c88062`. Nothing staged, committed or deployed.

## 1. Result

Administrators can list, search, filter, count and read orders of all shops. Shop owners can do the same for their own shop only. The work is
read-only: no migration, no schema change, no change to order actions, inventory, payment, mobile app or portal.

All tests that need no database pass. **The MySQL tests were not run**, because the isolated Test database has not been authorised (section 5).

## 2. API contracts

Host `Dharma.Admin.Api`. `{scope}` is one of:

- `/api/v1/admin`: policy `AdminOnly`, every shop.
- `/api/v1/partner/shops/{shopId}`: policy `PoojaShopOnly`, and the shop must belong to the signed-in owner. Otherwise `404 shop_not_found`.

| Endpoint | State | Answer |
|---|---|---|
| `GET {scope}/orders` | new | `items`, `page`, `pageSize`, `totalCount`; newest first |
| `GET {scope}/orders/summary` | new | `totalCount`, `statuses: [{ status, count }]`, always all seven statuses |
| `GET {scope}/orders/{orderId}` | extended | the complete order, `ETag`, `Cache-Control: no-store` |

**Filters**

| Parameter | Meaning | List | Summary |
|---|---|---|---|
| `search` | part of the order number; letters, digits, hyphens; at most 32 | yes | yes |
| `status` | 1 to 7, separated by commas or repeated | yes | no |
| `from`, `to` | time the order was placed; `from` inclusive, `to` exclusive; `Z` or offset required | yes | yes |
| `shopId` | administrators only; ignored on the shop-owner routes | yes | yes |
| `page`, `pageSize` | default 1 and 20; at most 100 per page | yes | no |

Statuses: 1 Pending, 2 Confirmed, 3 Processing, 4 ReadyForDelivery, 5 OutForDelivery, 6 Delivered, 7 Cancelled.

**List row:** `id`, `orderNumber`, `shopId`, `shopName`, `status`, `total`, `currency`, `itemCount` (order lines), `createdAtUtc`, `confirmBeforeUtc`.

**Details:** the fields that existed before (`id`, `orderNumber`, `shopId`, `status`, `version`, `subtotal`, `total`, `currency`, `createdAtUtc`,
`updatedAtUtc`, `items`, `history`) and, new, `shopName`, `taxAmount`, `discountAmount`, `deliveryCharge`, `confirmBeforeUtc` and `delivery` with
`contactName`, `contactPhone`, `addressLine1`, `addressLine2`, `city`, `state`, `postalCode`, `country`. The contact is the copy stored with the order.

**Errors:** `400 orders_query_invalid` (names the field, never repeats the value), `401`, `403`, `404 shop_not_found`, `404 order_not_found`.

## 3. Customer data

| Decision | How it is kept | Test |
|---|---|---|
| Owners: only orders of their own shop | Ownership is read from the database on every request; the order query itself is limited to the shop, so contact data of other shops is not even read | `AnOwner_GetsNothingOfAnotherShop_ByAnyRoute`, `ForAnOrderOfAnotherShop_NothingElseIsRead` |
| Administrators: full phone number in details | `delivery.contactPhone` | `TheDetails_ShowDeliveryContactShopAndDeadline_...` |
| No phone number in lists | The row has no customer field; the SQL does not touch addresses or users | `AListRow_HasExactlyTheAgreedFields`, `TheList_FiltersCountsSorts...` |
| Not in logs or errors | Errors never repeat input; the delivery object prints only its type name | `ListsAndSummaries_HoldNoCustomerData_AndNothingOfItIsLogged` |

**One condition on the logs.** ASP.NET Core can log the address of each request, including what a member of staff types into `search`. The shipped
`appsettings.json` sets `Microsoft.AspNetCore` to `Warning`, which leaves these lines out, and the test checks that setting. If someone lowers it to
`Information`, or a proxy in front of the API logs full addresses, a phone number typed into the search box would be logged there, although the
API refuses values that contain characters other than letters, digits and hyphens. Plain digits are accepted as part of an order number.

## 4. Files

Paths below `dharma/`.

**New source:** `backend/src/Order/Application/StaffOrderQueries.cs`, `backend/src/Dharma.Admin.Api/Controllers/AdminOrderListController.cs`,
`backend/src/Dharma.Admin.Api/Controllers/PartnerOrderListController.cs`.

**Changed source** (below `backend/src/`)

| File | Change |
|---|---|
| `Order/Application/OrderActions.cs` | only the read `GetAsync`; its access check is now shared with the lists |
| `Order/Application/OrderActionStore.cs` | the read interface: list, count, shop scope |
| `Order/Application/OrderActionContracts.cs` | details extended |
| `Dharma.Infrastructure/Persistence/EfOrderActionStore.cs` | the read store |
| `Dharma.Infrastructure/DependencyInjection.cs` | one registration |
| `Dharma.Admin.Api/Controllers/OrderEndpoint.cs` | list helper, `no-store`, error code of the lists |
| `Dharma.Admin.Api/Controllers/AdminOrdersController.cs`, `PartnerOrdersController.cs` | comment only |

**New tests** (below `backend/tests/`): `Dharma.Unit.Tests/StaffOrderQueryTests.cs`; in `Dharma.Admin.Api.Tests/`: `StaffOrderApiTests.cs`,
`StaffOrderSqlTests.cs`, `StaffOrderListMySqlTests.cs` (not run), `InMemoryOrders.cs` (test data and log capture).

**Changed tests** (`Dharma.Admin.Api.Tests/`): `AdminApiFactory.cs`, `AdminEndpointPolicyTests.cs` (the new shop-owner endpoints are in the general access
sweep), `OrderActionApiMySqlTests.cs` (field list of the details), `Dharma.Admin.Api.Tests.csproj` (test-only package
`Microsoft.EntityFrameworkCore.InMemory` 8.0.20).

**Documents:** `docs/architecture/05-api-contract.md`, `docs/architecture/28-inventory-management.md` §10.4, `docs/AI_PROJECT_STATUS.md`.

## 5. Tests

| Check | Result |
|---|---|
| Build of the whole solution | 0 warnings, 0 errors |
| `Dharma.Unit.Tests` | 887 of 887 passed (848 before; 39 new) |
| `Dharma.Architecture.Tests` | 46 of 46 passed |
| `Dharma.Admin.Api.Tests`, classes without a database | 114 of 114 passed (15 new: 11 over HTTP, 4 on the SQL) |
| MySQL and Redis tests (rest of `Dharma.Admin.Api.Tests`, `Dharma.Integration.Tests`) | compiled, **not run** |
| Portal tests | not repeated; no portal file changed (512 of 512 at `6c88062`, before this work) |

The HTTP tests use the real sign-in, policies, controllers, services and read store, on an in-memory database. The SQL tests check the MySQL statements
without connecting to a server.

**Do the tests notice faults?** Six faults were put into a temporary copy, one at a time. Each made at least one test fail; the copy without a fault passed.

| Fault | Failed tests |
|---|---|
| Reads not limited to the shop | 8 |
| Owner check left out | 1 |
| Details without `no-store` | 1 |
| End of the period inclusive | 2 |
| Phone number in a list row | 2 |
| Details never found | 3 |

**During the work:** the first run included `OrderLifecycleTests` by mistake. It needs MySQL; its guard refused all 11 cases before any connection.
The first versions of the log test failed twice: first because the log lines it relies on were filtered out, then because of the search address described
in section 3. The test now covers both.

**Existing order actions:** their code is unchanged, and their unit and architecture tests pass. Their behaviour against MySQL has not been repeated.

## 6. Limitations

1. The MySQL tests have not been run after this change, including the existing tests of order actions.
2. No index covers "all shops, newest first". The lists of one shop can use `(ShopId, Status, CreatedAtUtc)` to find the shop. Administrators' lists will slow down as
   orders grow. An index needs a migration and so your approval.
3. Search is "contains", which cannot use an index either.
4. Not returned, because it was not in the approved list: exact coordinates, customer id and account phone, cancellation note, name of the staff member in the history.
5. Filters by payment method and "needs a decision" (design 28 §10.4) do not exist, as there is no payment.
6. The portal still shows Orders as "Planned".
7. Views of customer details are not recorded in the audit trail; no such rule was approved.

## 7. Git

Nothing staged. Both stashes are untouched. 15 changed files, 8 new files, and the untracked report folders of the readiness assessment and of this phase.
