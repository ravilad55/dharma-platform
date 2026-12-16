# 27 Shop Management (E-commerce Admin Phase 1.5)

Status (2026-12-16): Steps 1–8 of Phase 1.5 and the corrections R1 and R4 are accepted. The migration
is applied to the local development database and was verified there (§9.6). This is a verification of the
development environment, **not a statement that the feature is ready for production** (§9.6 says what is
missing). Steps 1–8 are in commit `7b3c6a3` on `feature/admin-panel-project`, with the original R4
constraint. R1, R4 and the associated documentation are included in the Shop Management changeset that
follows it.

**Everything that is still open is in one list, §9.5:** known limitations, unresolved risks, what has
not been done yet, and planned work.

This document covers:

- **Step 4, shop queries** (list, search, filters, sorting, paging, detail) with its approved
  follow-ups: the Identity-to-shop user-summary contract (§2), the database-free admin host's shop
  store (§3), the page-number bound on the other admin lists (§4) and a technical debt item (§5);
- **Step 5, the shop commands over HTTP** (§6): create, profile update, activation, deactivation and
  ownership change, with the business rules approved for this step. Step 5 also extends the
  page-number bound to the customer order history and Pandit discovery (§4). The Step 5 review
  approved it with one adjustment, applied here: a deactivation's explanation may contain dates
  written with hyphens, such as 2027-01-15 (§6.3). The review also asked for the partner owner
  check's concurrency guarantees to be verified (§6.6).
- **Step 6, MySQL integration and security verification** (§7): the migration on an empty database,
  on existing data and on a copy of the development data; the lifecycle, transactions and audit
  records through the real API; races; forged tokens and cross-shop access; what customers see.
  One defect was found and fixed (the migration's rollback, §7.1). The remaining risks are listed in
  §7.9.
- **Step 7, the portal Shops page** (§8): the administrators' screens for everything above. The gaps
  found then are listed in §8.6.
- **Step 8, closure** (§9): corrections in the portal, the check of who can be chosen as an owner and
  of refused changes, and the regression run. No backend code was changed. §9.6 records how the
  migration was applied to the development database afterwards.

Builds on [26](26-catalog-administration.md).

## 1. Admin shop queries

Both endpoints are on the **Admin API** host and require the `AdminOnly` policy (ADMIN, revalidated
against the database on every request; token role claims are not trusted). Shop owners get 403
and use `api/v1/partner/shops` instead, which is unchanged. Inactive shops are always included.

### 1.1 `GET api/v1/admin/shops`

| Parameter | Values | Default | Notes |
|---|---|---|---|
| `page` | ≥ 1 | 1 | `(page − 1) × pageSize` must fit in a 32-bit integer |
| `pageSize` | 1–100 | 20 | |
| `search` | ≤ 100 characters | none | Part of the shop name, anywhere in it; case- and accent-insensitive (MySQL collation). `%` and `_` match literally. Blank = no filter |
| `operatedBy` | `dharma`, `partner` | both | |
| `status` | `all`, `active`, `inactive` | `all` | |
| `ownerUserId` | a user id (GUID) | none | A user who owns nothing, or does not exist, gives an empty page (200) |
| `sortBy` | `name`, `createdAt`, `updatedAt` | `name` | Every sort ends with the shop id, so pages never overlap or skip shops |
| `sortDirection` | `asc`, `desc` | `asc` | The id tie-break is always ascending |

Values are case-insensitive. Callers that send only `page` and `pageSize` get the same result as
before Step 4 (all shops, name ascending), with more fields per row.

Response `200`:

```json
{
  "items": [
    {
      "id": "6f1c2a9e-3b47-4d1e-9a51-0c7b2f6e8d10",
      "name": "Ganesh Pooja Mart",
      "operatedBy": "partner",
      "isActive": true,
      "city": "Thane",
      "ownerUserId": "2b8e4c71-5d0a-4f3e-8c62-91a7d3e5b204",
      "ownerDisplayName": "Asha",
      "ownerMaskedPhone": "+91******3210",
      "ownerIsActive": true,
      "productCount": 42,
      "createdAtUtc": "2026-12-01T09:15:00+00:00",
      "updatedAtUtc": "2026-12-10T11:02:31.123456+00:00",
      "version": "v1-639010141511234560"
    },
    {
      "id": "9d0c5b1e-7a2f-4c3d-b8e6-5f4a3b2c1d0e",
      "name": "Dharma Samagri Store",
      "operatedBy": "dharma",
      "isActive": true,
      "city": null,
      "ownerUserId": null,
      "ownerDisplayName": null,
      "ownerMaskedPhone": null,
      "ownerIsActive": null,
      "productCount": 5,
      "createdAtUtc": "2026-09-14T06:03:20+00:00",
      "updatedAtUtc": "2026-12-14T14:46:13+00:00",
      "version": "v1-639013083730000000"
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 2
}
```

- `ownerUserId`, `ownerDisplayName`, `ownerMaskedPhone`, `ownerIsActive` are null for a Dharma-operated
  shop. For a partner shop, `ownerDisplayName` may still be null (the user has not set a name).
- `ownerIsActive: false` marks a partner shop whose owner account has been deactivated.
- `productCount` counts every product of the shop, whatever its state (active, inactive, any review state).
- No contact details are listed: no `contactPhone`, `contactEmail` or `description`, and never a
  stored phone number. The owner's phone appears only masked (country code and last four digits,
  the same masking as the Users page).
- `version` is the shop's optimistic-concurrency version, sent back in `If-Match` by the shop commands.

Errors: `400` ProblemDetails with `code: "shops_query_invalid"` and a `detail` naming the fix:

| Input | `detail` |
|---|---|
| `page` < 1, `pageSize` outside 1–100 | `Use page >= 1 and pageSize between 1 and 100.` |
| `page` too large for `pageSize` | `Use a smaller page number.` |
| `search` over 100 characters | `Use a search term of at most 100 characters.` |
| unknown `operatedBy` | `Use operatedBy dharma or partner.` |
| unknown `status` | `Use status all, active or inactive.` |
| `ownerUserId` not a GUID, or the empty GUID | `Use ownerUserId as a user id.` |
| unsupported `sortBy` | `Use sortBy name, createdAt or updatedAt.` |
| unknown `sortDirection` | `Use sortDirection asc or desc.` |

A non-numeric `page`/`pageSize` is refused by model binding (`400` validation ProblemDetails, without
`code`). `401` without a valid admin session; `403` for a signed-in user without ADMIN.

### 1.2 `GET api/v1/admin/shops/{id}`

Response `200` with header `ETag: "<version>"`:

```json
{
  "id": "6f1c2a9e-3b47-4d1e-9a51-0c7b2f6e8d10",
  "name": "Ganesh Pooja Mart",
  "operatedBy": "partner",
  "ownerUserId": "2b8e4c71-5d0a-4f3e-8c62-91a7d3e5b204",
  "description": "Pooja samagri since 1990",
  "contactPhone": "+91 22 2534 0000",
  "contactEmail": "orders@example.com",
  "city": "Thane",
  "isActive": true,
  "createdAtUtc": "2026-12-01T09:15:00+00:00",
  "updatedAtUtc": "2026-12-10T11:02:31.123456+00:00",
  "version": "v1-639010141511234560",
  "ownerDisplayName": "Asha",
  "ownerMaskedPhone": "+91******3210",
  "ownerIsActive": true,
  "productCount": 42
}
```

- The first twelve fields are exactly the shop command result (`AdminShopDetailDto`, same names and
  types); the last four add the owner summary and product count. A portal type for the detail can
  therefore extend the command-result type (guarded by the unit test
  `ShopView_HasEveryCommandResultField_WithTheSameNameAndType`).
- `contactPhone` and `contactEmail` are the shop's business contact details, shown unmasked only here
  because administrators edit them. The owner's personal phone is always masked.
- Unknown id → `404` ProblemDetails `code: "shop_not_found"`. A non-GUID id does not match the route (`404`).

### 1.3 Implementation

| Layer | Type | Role |
|---|---|---|
| Admin API | `AdminShopsController` | Binds parameters; `ShopListQuery.Create` validates; 400/404 mapping; ETag |
| PoojaSamagri.Application | `ShopListQuery`, `ShopAccessService` | Query validation; composes shops, product counts and owner summaries into `AdminShopDto` / `AdminShopViewDto` |
| PoojaSamagri.Application | `IShopStore.ListShopsAsync`, `GetShopOverviewAsync` | Shops and product counts (`ShopOverview`) |
| Dharma.Infrastructure | `EfShopStore` | Filters, sorts and pages in MySQL |
| Shared kernel | `IUserSummaryQuery`, `UserSummary` | Published by Identity: user summaries by id, phone already masked |
| Identity.Application | `UserSummaryQuery` | Masks with `RoleManagementService.MaskPhone`; one batched read via `IRoleAdministrationStore.GetUserSummariesAsync` |

Owner details cross the module boundary through `IUserSummaryQuery` (§2), like
`IShopOwnerEligibilityCheck` in Step 2: the shop module never reads Identity's tables, and the full
phone number never leaves Identity.

Queries per request, whatever the page size (no N+1, no product rows loaded):

| Request | Queries |
|---|---|
| List | filtered `COUNT(*)`; the page (`ORDER BY … , Id LIMIT … OFFSET …`); one `GROUP BY PoojaShopId` count for the page's shops; one `users` read for the page's distinct owners (skipped when the page has no partner shops). A page past the end stops after the count |
| Detail | the shop by id; its product count; its owner (skipped for a Dharma shop) |

Observed MySQL 8.4 plans (`EXPLAIN FORMAT=TREE`, 2,000 shops and 1,800 products; printed by
`ShopQueryMySqlTests.ALargeCollection_…`):

| Query | Plan |
|---|---|
| `operatedBy` + `status`, name order | Index lookup on `IX_pooja_shops_OperatedBy_IsActive_Name`, already in name order: no sort, stops after `pageSize` rows. Count: covering index lookup |
| `ownerUserId` | Index lookup on `IX_pooja_shops_OwnerUserId`, then a top-N sort of that owner's shops |
| No filter, name order | Table scan with a bounded top-N sort (`limit input to 20 rows`) at this size; the count is `Count rows in p` |
| `search` | `LIKE '%…%'` cannot seek: covering scan of `IX_pooja_shops_Name` for the count; table scan with a bounded top-N sort for the page |
| `sortBy=createdAt|updatedAt` | Bounded top-N filesort (no index on those columns) |
| Product counts | Covering index range scan on `IX_products_PoojaShopId_Sku` |
| Owners | Primary-key lookups on `users` |

No index or migration was added: every filter has an index, and the unindexed shapes (substring
search, date sorts, deep offsets) are linear scans that stay cheap at the expected number of shops
(hundreds to low thousands). Revisit with a FULLTEXT (ngram) index for search, indexes on
`CreatedAtUtc`/`UpdatedAtUtc`, or keyset paging if the shop count grows by orders of magnitude.

### 1.4 Tests

- Unit: `ShopListQueryTests` (every parameter, defaults, every 400), `ShopAccessServiceTests` (mapping,
  Dharma shops without owner, inactive and missing owners, one owner batch per page, detail superset
  of the command result, no unmasked phone fields), `UserSummaryQueryTests` (masking, batching).
- MySQL (`ShopQueryMySqlTests`, through the real host): search (case, middle of name, literal
  wildcards, no match, blank), filters and combinations, unknown owner, sorting by every field in both
  directions with id tie-breaks, stable paging with identical names, exact totals, masked phones and
  absence of contact details in the raw JSON, inactive owner, product counts, detail with ETag and
  404, every 400, owner/anonymous/de-roled admin refused, and a 2,000-shop collection read with a
  fixed number of queries.
- In-memory host (`AdminApiTests`): detail route 200/404/ETag; owner 403; forged ADMIN claims 403;
  customer-audience token 401. `AdminEndpointPolicyTests` covers the new route automatically.
- In-memory store against MySQL (`ShopQueryConsistencyMySqlTests`, §3).
- Page-number bound on every paged list (`PagingTests`, `PagingOverflowMySqlTests`,
  `ProductListPagingApiTests`, §4).

## 2. Identity-to-shop user-summary contract

The admin shop list and detail show each partner shop's owner. Owners are Identity users, and the
shop module may not read Identity's tables ([03](03-module-boundaries.md)), so Identity publishes a
read contract in the shared kernel.

| | |
|---|---|
| Interface | `IUserSummaryQuery.GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds)` → `IReadOnlyDictionary<Guid, UserSummary>`, in `Dharma.Shared/Abstractions/UserSummaries.cs` |
| Result | `UserSummary(UserId, DisplayName?, MaskedPhone, IsActive)` for each id that is a user; other ids are left out |
| Implemented by | Identity: `UserSummaryQuery` (`Identity/Application`) over `IRoleAdministrationStore.GetUserSummariesAsync` (`EfRoleAdministrationStore` on MySQL, `InMemoryIdentityStore` without a database) |
| Registered | `AuthInfrastructure` (Identity's DI setup), scoped, next to `IShopOwnerEligibilityCheck`; both API hosts get it |
| Used by | `ShopAccessService.ListShopsAsync` and `GetShopAsync` (PoojaSamagri), which fill `ownerDisplayName`, `ownerMaskedPhone` and `ownerIsActive` |

Guarantees:

- **No full phone number leaves Identity.** `UserSummaryQuery` masks the stored phone with
  `RoleManagementService.MaskPhone`, the masking of the Users page (country code and last four
  digits, `+91******3210`; 7 characters or fewer are masked completely). `UserSummary` has no field
  for the stored phone or its lookup hash, and the shop module does not log summaries.
- **One read per call.** Duplicate ids and `Guid.Empty` are dropped; the remaining ids are read in
  one query (`WHERE Id IN (…)`, primary-key lookups); no ids means no read. The shop list calls it
  once per page with the page's distinct partner owners (at most 100), and not at all when the page
  has only Dharma-operated shops. The detail calls it once for a partner shop, never for a Dharma shop.
- **Missing and deactivated users.** An id that is not a user is left out, and the shop then shows
  null owner fields instead of failing (`pooja_shops.OwnerUserId` has a foreign key to `users`, so
  this should not happen). A deactivated owner is returned with `IsActive: false`, shown as
  `ownerIsActive: false`, and is not hidden.
- **Display only.** The read takes no locks, so a summary can be a moment older than the shop row.
  Commands never decide on it: ownership changes use `IShopOwnerEligibilityCheck`, which reads under
  the role-assignment lock (Step 2).

A new field is a shared-kernel change, reviewed like an API change. A field that would carry an
unmasked phone number or other contact details is not allowed.

Tests: `UserSummaryQueryTests` (masking, unknown ids left out, duplicate and empty ids dropped, no
read without ids); `ShopAccessServiceTests` (one batch per page, none for a page of Dharma shops,
missing and inactive owners, no unmasked phone in list rows); `ShopQueryMySqlTests` (masked phone in
the raw JSON, inactive owner, fixed number of queries per request).

## 3. Database-free admin host: in-memory shop store

`AdminApiFactory` runs the admin API tests without MySQL. Its `InMemoryShopStore`
(`tests/Dharma.Admin.Api.Tests/InMemoryShopStore.cs`) answers shop queries like `EfShopStore` on
MySQL:

| | MySQL (`EfShopStore`) | In memory (`InMemoryShopStore`) |
|---|---|---|
| Name comparison | Column collation `utf8mb4_0900_ai_ci`, primary level: case, accents and width ignored; spaces and punctuation significant | ICU, invariant culture, primary strength (`IgnoreCase`, `IgnoreNonSpace`, `IgnoreWidth`, `IgnoreKanaType`) |
| Search | `Name LIKE '%term%' ESCAPE '\'`, the term escaped. LIKE compares character by character, so "ß" does not find "ss" although the two sort as equal | The same character-by-character match (code points, compared with the collation above); `%`, `_` and `\` literal |
| Filters | `operatedBy`, `status`, `ownerUserId`, applied before counting and paging | Same |
| Sort | Name, creation or update time, either direction, then `Id` ascending (`char(36)`, `ascii_general_ci`) | Same; ids compared as lower-case text, ordinal |
| Paging | Count, then `LIMIT … OFFSET`; a page past the end is empty and keeps the total | Same |
| Product count | `GROUP BY PoojaShopId` over every product | The host's in-memory catalog (`InMemoryCatalogAdminStore.ProductCountOf`), every product |
| Shop commands | Supported | Not supported: the commands are tested on MySQL (`ShopAdministrationMySqlTests`, `ShopCommandApiMySqlTests`, §6.8) |

`ShopQueryConsistencyMySqlTests` checks this on every run. One dataset goes into a fresh MySQL test
database and into the in-memory store. It has 34 shops: names equal ignoring case or accents
(`Café Pooja`, `CAFE POOJA`, `Cafe Pooja`) or sorting as equal (`Straße`, `Strasse`), an exact
duplicate, Devanagari, Bengali and Tamil names, full-width letters, `%`, `_`, `\`, `&`, `'` and `-`,
Dharma and partner shops in both states, two owners with shops and one without, equal timestamps,
and 0–3 products per shop in mixed states. Each query is built by `ShopListQuery.Create`, as the
API builds it, and both stores must return the same total, page, page size and rows (every field,
product count and position):

| Matrix | Queries |
|---|---|
| 42 searches × 7 sorts (default, and each field in both directions) | 294 |
| Operating model × status × owner (none, A, B, owner without shops, not a user) × 7 sorts | 315 |
| Every page (and one far past the end) of page sizes 1, 2, 5, 7, 20, 100 × 7 sorts | 560 |
| 6 searches × operating model × status × owner × 3 sorts × pages 1–2 of 3 | 1,620 |

The tests also compare each shop's overview and each owner's shop list, and check the expected
matches and order explicitly on both stores, so the comparison cannot pass because both stores are
empty or wrong in the same way. Before the store was written, the ICU comparison was checked against
MySQL 8.4 on the test server (12 match and equality probes and a 24-name order; all identical). As a
mutation check, an ICU whole-string search instead of the per-character match made 35 of the 294
search queries differ, and an ordinal name order made all six tests fail.

The store needs ICU, the .NET default on Windows 10 or later and on Linux with `libicu`. In
invariant-globalization mode names would compare ordinally, and these tests would fail.

## 4. Page-number bound on the other admin lists

Every paged list computes its offset as `(page − 1) × pageSize` in a 32-bit integer. Only the shop
list checked that the product fits. The others let it overflow, as `PagingOverflowMySqlTests`
showed against MySQL before the fix:

| Page (`pageSize=100`) | Offset after overflow | Admin products, partner products, admin categories, admin users, catalog products |
|---|---|---|
| 2,147,483,647 | −200 | 500 (MySQL rejects a negative `OFFSET`) |
| 21,474,838 (the first page that overflows) | −2,147,483,596 | 500 |
| 42,949,674 | +4 | 200 with rows from offset 4, labelled page 42,949,674 |

A shared-kernel helper, `Paging.OffsetFits(page, pageSize)` (`Dharma.Shared/Abstractions/Paging.cs`;
the shared kernel may hold pagination primitives, [03](03-module-boundaries.md)), now guards
`ShopListQuery`, `CatalogPaging.Validate` (admin and partner product lists, category list),
`ProductQuery.Validate` (catalog list on both hosts) and `AdminUserQuery`. A larger page is 400 with
the list's existing code and detail `Use a smaller page number.`, checked after the existing range
checks, whose messages are unchanged. The largest page that fits (21,474,837 at `pageSize=100`)
is still an ordinary empty page. Response shapes and sorting are unchanged.

Step 5 applies the same bound to the two customer lists that computed their offsets the same way,
both on the customer API host: order history (`OrderHistoryQuery`, Order module,
`GET api/v1/orders`) and Pandit discovery (`PanditQuery`, Pandit module, `GET api/v1/pandits`).
Before the fix, `CustomerListPagingApiTests` showed on MySQL what the table above shows: on both
lists, 500 for pages 2,147,483,647 and 21,474,838, and 200 with rows from offset 4 for page
42,949,674. A larger page is now 400 with each list's existing code (`orders_pagination_invalid`,
`pandits_query_invalid`) and detail `Use a smaller page number.`, checked after the existing range
checks, whose messages are unchanged. The largest page that fits is an empty 200 page.
`Dharma.Pandit.Application` gained a project reference to `Dharma.Shared` for `Paging`: an
application project may reference its own domain and the shared kernel (`DependencyRulesTests`).
Tests: `CustomerListPagingTests` (unit) and `CustomerListPagingApiTests` (customer host, MySQL).

## 5. Technical debt found in Step 4

The MySQL server version is detected for every `DbContext` (that is, every request). This is
recorded for review, not fixed, in [AI_PROJECT_STATUS.md §4](../AI_PROJECT_STATUS.md#4-pending-tasks-and-known-issues)
(Technical debt: TD-1).

## 6. Admin shop commands (Step 5)

Five write endpoints on the **Admin API** host, all `AdminOnly` like the queries in §1. The
controller (`AdminShopsController`) only binds the request and maps the result; the rules live in
`ShopAdministrationService` (PoojaSamagri.Application, Step 3).

### 6.1 Business rules approved for Step 5

| Rule | Behaviour |
|---|---|
| New shops start inactive | Every created shop, Dharma-operated or partner, has `isActive: false`. Activation is a separate step |
| Fixed activation reason | Activation takes no body and is recorded with the reason `admin_activated` (the business code ADMIN_ACTIVATED; the audit trail stores reason codes in lower case) |
| Partner activation checks the owner again | The shop's current owner must exist, be active and hold POOJA_SHOP; otherwise `409 owner_not_eligible` and the shop stays inactive. A Dharma shop has no owner to check |
| Check and activation in one transaction | The owner check takes the role-assignment lock inside the activation's transaction and keeps it until that transaction commits or rolls back (§6.5) |
| Deactivation reason | Required: a code from a fixed list (§6.3), with an optional explanation. Deactivation never depends on the owner, so a shop can always be taken offline |

The Step 5 review kept these behaviours:
- the `admin_activated` reason;
- refusing an explanation that contains contact details (§6.3; dates written with hyphens are now
  allowed) or that the audit trail would store as `[REDACTED]`;
- validating an omitted body as `{}`, with field errors;
- treating activation of an active shop as a no-op: no owner check, no write and no audit record.

### 6.2 Endpoints

| Endpoint | Body | Success | Errors (in check order, §6.4) |
|---|---|---|---|
| `POST api/v1/admin/shops` | `CreateShopInput` | `201`, `Location` of the new shop, `ETag` | 400, 409 |
| `PUT api/v1/admin/shops/{id}` | `ShopProfileInput` | `200`, `ETag` | 428, 400, 404, 412 |
| `POST api/v1/admin/shops/{id}/activate` | none | `200`, `ETag` | 428, 404, 412, 409 |
| `POST api/v1/admin/shops/{id}/deactivate` | `ShopDeactivationInput` | `200`, `ETag` | 428, 400, 404, 412 |
| `PUT api/v1/admin/shops/{id}/ownership` | `ShopOwnershipInput` | `200`, `ETag` | 428, 400, 404, 412, 409 |

Every endpoint also answers `401` without a valid admin-audience token, a live session and an active
account, and `403` when the signed-in user does not hold ADMIN (roles are re-read from the database
on every request, as for the queries). Every success returns the shop as `AdminShopDetailDto`, the first twelve fields of the
detail in §1.2, with the new version in `version` and as a strong `ETag`. Every write except create
needs `If-Match` with the current version, in the format of the catalog endpoints
([26](26-catalog-administration.md)).

Create:

```http
POST /api/v1/admin/shops
Content-Type: application/json

{
  "name": "Ganesh Pooja Mart",
  "operatedBy": "partner",
  "ownerUserId": "2b8e4c71-5d0a-4f3e-8c62-91a7d3e5b204",
  "description": "Pooja samagri since 1990",
  "contactPhone": "+91 22 2534 0000",
  "contactEmail": "orders@example.com",
  "city": "Thane"
}
```

```http
HTTP/1.1 201 Created
Location: https://<admin host>/api/v1/admin/shops/6f1c2a9e-3b47-4d1e-9a51-0c7b2f6e8d10
ETag: "v1-639014395511234560"

{
  "id": "6f1c2a9e-3b47-4d1e-9a51-0c7b2f6e8d10",
  "name": "Ganesh Pooja Mart",
  "operatedBy": "partner",
  "ownerUserId": "2b8e4c71-5d0a-4f3e-8c62-91a7d3e5b204",
  "description": "Pooja samagri since 1990",
  "contactPhone": "+91 22 2534 0000",
  "contactEmail": "orders@example.com",
  "city": "Thane",
  "isActive": false,
  "createdAtUtc": "2026-12-15T09:12:31.123456+00:00",
  "updatedAtUtc": "2026-12-15T09:12:31.123456+00:00",
  "version": "v1-639014395511234560"
}
```

The other bodies: profile update `{ "name", "description", "contactPhone", "contactEmail", "city" }`;
ownership `{ "operatedBy": "dharma" }` or `{ "operatedBy": "partner", "ownerUserId": "…" }`;
deactivation `{ "reason": "temporarily_closed", "explanation": "Closed for renovation until 2027-01-15." }`.

- `PUT …/{id}` replaces the whole profile: an optional field that is omitted, null or blank is
  cleared. It cannot change the operating model, owner or status, which have their own endpoints.
- `PUT …/{id}/ownership` covers partner-to-partner transfers and conversions both ways. It does not
  change `isActive`. Products, carts and orders keep the same shop id.
- Unknown JSON fields are ignored, for example `isActive` on create or a `reason` on activation.
- A write body may be left out entirely: it is then validated as `{}` (create: `name` and
  `operatedBy` required; deactivation: `reason` required). The category and product endpoints leave
  an empty body to the framework instead.
- A body that is not JSON, or a field of the wrong JSON type, is refused by the framework before the
  shop rules run: `400` validation ProblemDetails without `code`, as on every endpoint.

### 6.3 Field rules

All text is trimmed first. Violations are reported together: `400 shop_invalid`, `detail: "Some
fields are invalid."`, and `errors` with one entry per field.

| Field | Endpoints | Rule |
|---|---|---|
| `name` | create, update | Required, at most 200 characters |
| `operatedBy` | create, ownership | `dharma` or `partner`, case-insensitive |
| `ownerUserId` | create, ownership | Required for `partner`; must be absent or null for `dharma`. The empty GUID counts as absent |
| `description` | create, update | Optional, at most 500 characters |
| `contactPhone` | create, update | Optional, at most 32 characters; 7–15 digits, and only `+` (first), spaces, hyphens and brackets besides digits |
| `contactEmail` | create, update | Optional, at most 254 characters; a plain address (no display name) whose domain contains a dot |
| `city` | create, update | Optional, at most 100 characters |
| `reason` | deactivate | Required: `verification_pending`, `policy_violation`, `quality_issue`, `owner_request`, `temporarily_closed` or `other`; case-insensitive, stored in lower case. `admin_activated` is not a deactivation reason |
| `explanation` | deactivate | Optional, at most 500 characters (an audit value's limit, so it is never cut short). Line breaks and tabs are allowed, other control characters are not. Refused when it contains an email address, or 7 or more digits in a row (any script; spaces, hyphens, brackets and `+` between them do not break the run, but dots, slashes and commas do, so dates such as 15.01.2027 and amounts such as 1,50,000 pass). A calendar date written with hyphens, such as 2027-01-15, adds no digits to the run (see "Dates in an explanation" below). Also refused when the audit trail's credential redaction would replace it with `[REDACTED]`: 32 or more letters, digits or `+ / = _` in a row (a long link path, for example), a JWT, or the word "bearer" followed by another word |

The explanation is stored only in the audit record (`after.explanation`). It is not a shop field
and is not returned by the API. The phone, email and redaction checks exist so that no contact
details reach the audit trail, and so that an accepted explanation is stored exactly as sent
(trimmed).

**Dates in an explanation.** A calendar date written with hyphens is not counted as part of a phone
number (adjustment from the Step 5 review):

- Formats: year-month-day (`2027-01-15`), day-month-year (`15-01-2027`) and month-day-year
  (`01-15-2027`), with or without leading zeros (`2027-1-5`), in digits of any script
  (`२०२७-०१-१५`). The year has four digits, from 1900 to 2099; the month is 1–12, the day 1–31.
- The date must stand on its own. A digit directly before or after it makes it part of a longer
  number, which is counted as usual (`2000-12-3000` is refused).
- A date adds no digits to the run, but it does not end the run either. Digits on both sides of a
  date count together, so a phone number split around a date is still refused.
- Two-digit years (`15-01-27`) and dates written with spaces (`2027 01 15`) are not recognised as
  dates, so their digits count. Dates with dots or slashes were already accepted.

| Explanation | Result |
|---|---|
| `Closed until 2027-01-15` | Accepted |
| `Closed 2027-01-15 - 2027-02-01 for renovation` | Accepted |
| `Inspection on 2027-01-15 10:30 found expired stock` | Accepted |
| `Closed from 15-01-2027 to 1-2-2027` | Accepted |
| `बंद २०२७-०१-१५ तक` | Accepted |
| `Call 98765 43210 after 2027-01-15` | Refused: a phone number besides the date |
| `Owner: 98765 2027-01-15 43210` | Refused: the 10 digits around the date count together |
| `National helpline 1800-11-4000` | Refused: grouped like a date, but 1800 is outside the year range |
| `Ref 2027-13-45` | Refused: there is no month 13, so these are 8 digits |
| `Closed 15-01-27 10:30` | Refused: a two-digit year is not recognised, so these are 8 digits |
| `Order 1234567 closed 2027-01-15` | Refused: a 7-digit number next to the date |

The check catches contact details written the usual ways: `+91 98765 43210`, `9876543210`,
`+91-98765-43210`, `(022) 2345-6789`, Devanagari digits and the other formats in the tests. It
cannot catch a number disguised on purpose without refusing ordinary text. Examples are a number
split by dots or slashes (`98201.23456`, which was accepted before this change too) or grouped so
that part of it reads as a date (`98 2012-11-25`). Explanations are written by administrators; the
check keeps contact details from reaching the audit trail by mistake.

### 6.4 Check order and error responses

Each command stops at the first failing check:

1. `If-Match` present (not for create): `428 precondition_required`, even when the body is also invalid.
2. Request fields: `400 shop_invalid` with `errors`.
3. The shop exists: `404 shop_not_found`.
4. `If-Match` equals the current version: `412 version_mismatch`. A change committed by someone else
   after this check is also `412`, because the update matches the row only at the version read.
5. The owner is eligible (create or ownership change to a partner owner; activation of a partner
   shop): `409 owner_not_eligible` with `errors.ownerUserId`.

Then, if the request changes nothing (the same profile, activating an active shop, deactivating an
inactive one, the same operating model and owner), the answer is `200` with the shop and its
unchanged version, and nothing is written or audited. Activating an active shop does not check the
owner.

Errors are ProblemDetails (`application/problem+json`) with `code`, `traceId` (the request's
correlation id, also sent as `X-Correlation-ID` and stored in the audit record) and, for field
errors, `errors`:

```json
{
  "type": "https://api.dharma.local/problems/owner_not_eligible",
  "title": "Catalog request could not be completed",
  "status": 409,
  "detail": "The shop's owner cannot run it, so the shop stays inactive. Fix the owner's account or transfer the shop first.",
  "instance": "/api/v1/admin/shops/6f1c2a9e-3b47-4d1e-9a51-0c7b2f6e8d10/activate",
  "code": "owner_not_eligible",
  "traceId": "4c2e0d1b9a7f4e3c8b6a5d4c3b2a1f0e",
  "errors": { "ownerUserId": ["The owner's account is deactivated."] }
}
```

| Owner | Message for a new owner (create, ownership) | Message for the current owner (activation) | Audit reason |
|---|---|---|---|
| Not a user | This user does not exist. | The owner no longer exists. | `owner_not_found` |
| Deactivated | This user's account is deactivated. | The owner's account is deactivated. | `owner_inactive` |
| Without POOJA_SHOP | This user does not have the POOJA_SHOP role. Grant it first. | The owner does not have the POOJA_SHOP role. Grant it first. | `owner_missing_role` |

`detail` is "The chosen owner cannot own a shop." for a new owner, and the text above for activation.

### 6.5 Audit records, transactions and the role lock

Each command runs in one database transaction (`AuditedCatalogOperation`): the shop change and its
`Succeeded` audit record commit together, or neither does.

| Action | Reason | Values (`changes`) |
|---|---|---|
| `catalog.shop.create` | none | `after`: name, city, operatedBy, ownerUserId, isActive |
| `catalog.shop.update` | none | `before` and `after`, plus `after.changedFields` (for example `name,description,city`) |
| `catalog.shop.activate` | `admin_activated` | `before` and `after` |
| `catalog.shop.deactivate` | the chosen code | `before` and `after`, plus `after.explanation` when one was given |
| `catalog.shop.ownership_change` | none | `before` and `after`, plus `after.change`: `partner_transfer`, `partner_to_dharma` or `dharma_to_partner` |

- Target `pooja_shop` and the shop id; actor user and session ids; the request's correlation id.
- Contact phone, contact email and description are never copied into audit records; an update
  records only the names of the fields that changed.
- Refusals that reached the shop are recorded as `Denied`, written outside the rolled-back
  transaction: `412` (reason `version_mismatch`) and `409` (`owner_not_found`, `owner_inactive` or
  `owner_missing_role`). `400`, `404`, `428` and requests that change nothing are not recorded.
- An unexpected error, including a failed commit, rolls the transaction back and is recorded as
  `Failed` (`unexpected_error`).

The owner check (`IShopOwnerEligibilityCheck.LockAndCheckAsync`, published by Identity,
[03](03-module-boundaries.md)) takes the role-assignment lock inside the command's transaction, and
`AuditScope.HoldUntilCompleted` keeps it until that transaction commits or rolls back. Role changes
take the same lock, so none can run between the check and the commit. A POOJA_SHOP removal from the
owner waits, then is refused because the user owns a shop (`owns_shops`). This applies to create
and ownership changes with a partner owner, and to activating a partner shop. §6.6 shows how this
holds under concurrency.

### 6.6 Concurrency of the partner owner check

Verified in the Step 5 review on the MySQL test server: MySQL 8.4, InnoDB, REPEATABLE READ (the
isolation level the shop and role transactions run at). Three mechanisms work together.

1. **The role-assignment lock.** `SELECT … FROM roles WHERE Code = 'ADMIN' FOR UPDATE` locks one
   row. A role change (`RoleManagementService`) takes it before reading anything, and a partner
   owner check takes it before reading the owner. Each holds it until its transaction commits or
   rolls back, so they run one at a time. A shop command takes no lock before this one (its read of
   the shop is a plain read), so an activation and a role change cannot deadlock each other.
2. **Locking reads of the owner.** The owner check reads `users.IsActive` and the owner's
   `user_roles` rows `FOR SHARE`. A locking read returns the latest committed rows, not the
   transaction's snapshot, and keeps them from changing until the transaction ends. Both matter:
   - Every shop command reads the shop before the check, and in REPEATABLE READ that first read fixes
     the transaction's snapshot. A plain read after the lock could return the owner as they were
     before a change that committed while the command waited for the lock.
   - An account deactivation (there is no endpoint for it yet) or a direct database edit does not
     take the role lock. The shared locks make it wait for an activation in progress, and make an
     activation wait for it.

   The cost: between its check and its commit (milliseconds), an activation also makes any other
   write to the owner's user row or role rows wait.
3. **The shop's version.** The shop row is updated only at the version that was read
   (`UpdatedAtUtc` is a concurrency token). A command that waited while someone else changed the
   shop (its owner, for example) gets `412 version_mismatch` and does not act on the old state.

On the role side, a POOJA_SHOP removal takes the lock before reading anything, so its snapshot
includes everything committed before it got the lock. It is refused (`409 owns_shops`) while the
user owns any shop, active or not. Through the services, POOJA_SHOP therefore cannot be removed from
a shop owner at all, and a removal racing an activation always loses. The re-check at activation
guards against what the services do not control: an owner whose account was deactivated, or who
lost the role through a direct database edit.

| Order of events | Outcome | Test (`ShopAdministrationMySqlTests`) |
|---|---|---|
| The activation has checked the owner but not committed; a POOJA_SHOP removal for the owner starts | The removal waits for the commit, then gets `409 owns_shops`. The shop is active | `ActivatingAPartnerShop_HoldsTheRoleLockUntilCommit_SoARoleRemovalWaitsThenIsRefused` |
| Activation and removal start together, 10 rounds (either may take the lock first) | Every round: the activation succeeds, the removal gets `owns_shops` and the owner keeps POOJA_SHOP | `SimultaneousActivationAndRoleRemoval_TheShopGoesLive_AndTheOwnerKeepsTheRole_EveryRound` |
| A transaction holding the role lock deletes the owner's role rows, and commits while the activation waits for the lock | `409 owner_not_eligible` (`owner_missing_role`); the shop stays inactive. A plain read in the activation's transaction, after the lock, still showed the role; the locking read did not | `ARoleChangeCommittedWhileAnActivationWaitsForTheLock_IsSeen_ThoughTheActivationsSnapshotIsOlder` |
| An account deactivation or role-row deletion without the role lock, not yet committed when the activation checks | The activation waits for it, then gets `409` (`owner_inactive` or `owner_missing_role`); the shop stays inactive | `AnOwnerChangeInProgressWithoutTheRoleLock_MakesTheActivationWait_ThenRefuse` |
| The activation has checked the owner but not committed; the account is deactivated or the role rows deleted, without the role lock | The change waits until the activation commits, then goes through | `AnActivationInProgress_KeepsTheOwnersAccountAndRolesUnchanged_UntilItCommits` |
| Two activations of one shop from the same version | One succeeds; the other gets `412 version_mismatch`, recorded as `Denied` | `TwoSimultaneousActivationsOfOneShop_OneSucceeds_TheOtherIsRefusedWith412` |
| An ownership change to a user, and a removal of that user's POOJA_SHOP, 10 rounds | Exactly one wins: the change, then `owns_shops`; or the removal, then `409 owner_not_eligible` | `ConcurrentOwnershipChangeAndRoleRemoval_NeverLeaveAShopOwnedByAUserWithoutPoojaShop` |
| An activation's commit fails | Rolled back, a `Failed` record, the lock released | `WhenAnActivationCommitFails_ItRollsBack_AFailedRecordIsWritten_AndTheRoleLockIsReleased` |

The guarantee covers the moment the shop goes live: its owner was eligible then. Deactivating the
owner's account afterwards does not take the shop offline: Step 5 has no such rule, and an
administrator takes a shop offline with the deactivate endpoint.

The tests were checked by mutation. With `FOR SHARE` removed from the two locking reads, 6 of the 23
tests in `ShopAdministrationMySqlTests` failed:
- the waiting activation succeeded with the stale role;
- the two "change in progress" cases and the two "activation in progress" cases no longer waited;
- in the ownership race, a shop ended up owned by a user without POOJA_SHOP.

With the locking reads restored, all 23 pass.

### 6.7 Compatibility and API documentation

- The queries (§1) did not change in Step 5. The portal's only shop call before Step 7,
  `shopApi.listAll()` (`GET admin/shops?page=1&pageSize=100`, reading `items[].id`, `name`,
  `ownerUserId` and `isActive`), is guarded by
  `AdminShopContractTests.TheShopList_StillCarriesTheFieldsThePortalReads`.
- The commands are new, so they have no earlier callers. The partner routes (`api/v1/partner/shops…`)
  are unchanged.
- The admin host's OpenAPI document (served at `/swagger` in Development only) lists the seven
  operations with their request bodies, the `If-Match` header, every response code and its schema
  (`AdminShopDetailDto`, `AdminShopViewDto`, `PagedResult<AdminShopDto>`, `ProblemDetails`), checked
  by `AdminShopContractTests`. It has no descriptions: XML comments are not included in the Swagger
  document for any endpoint. This section is the reference until they are.

### 6.8 Tests

- Unit (`ShopAdministrationTests`): every command and field rule; the check order; owner checks for
  a new owner and for the current owner at activation; no owner check on deactivation or when
  activating an active shop; reason codes; explanation rules (phone numbers in several formats and
  scripts, email addresses, control characters, credential-like text, the 500-character limit;
  dates, amounts, Hindi text and short links accepted); requests that change nothing; the role lock
  held until the activation completes, so a role removal waits. For dates (§6.3): hyphenated dates
  in all three orders, with single-digit parts, beside a time and in Devanagari digits are
  accepted. Refused: a phone number next to a date or split around one; groupings that look like dates
  but are not (`1800-11-4000`, month 13, a two-digit year); a 7-digit number next to a date.
- MySQL, service level (`ShopAdministrationMySqlTests`): reason codes and the explanation in the
  stored audit records; activation refused when the owner was deactivated or lost POOJA_SHOP (409, a
  `Denied` record, the shop stays inactive, the lock is released); the lock held until commit, so a
  role removal waits and is then refused; a failed commit rolls back, writes a `Failed` record and
  releases the lock. The partner owner check under concurrency, one test per order of events (§6.6):
  a role change committed while the activation waits for the lock; an owner change without the
  lock, in progress before or during the activation; activation and role removal started together
  (10 rounds); two activations of one shop.
- MySQL, HTTP (`ShopCommandApiMySqlTests`, real host and sign-in): 201 with `Location` and `ETag`
  and an inactive shop; every 400, 404, 409, 412 and 428 as ProblemDetails with `code`, `traceId`
  and `instance`; the framework's 400 for malformed JSON; PUT clearing omitted fields; requests that
  change nothing keep the version and write no audit record; each request's audit record found by
  its correlation id, without contact details; a deactivation explanation with ISO dates stored as
  sent (trimmed), and one that the audit trail would redact refused with `400`; a shop owner and a de-roled administrator get 403
  and an anonymous caller 401 on every command, and nothing changes.
- In-memory host: `AdminShopContractTests` (OpenAPI document; the portal's list fields);
  `AdminEndpointPolicyTests` (exactly these seven shop endpoints, each requiring only `AdminOnly`;
  every protected endpoint answers 401 to an anonymous caller and to a customer-audience token;
  forged ADMIN claims get 403 on every AdminOnly endpoint, now including the commands).

## 7. MySQL integration and security verification (Step 6)

Run on 2026-12-15 on the isolated stack: MySQL 8.4.11 on `127.0.0.1:3307` and Redis on
`127.0.0.1:6380`. The development database (port 3306) was only read, in `READ ONLY` sessions.

Step 6 changed one product file, the migration's rollback (§7.1), and added tests. No endpoint,
schema or other behaviour changed.

### 7.1 The migration `20261214144613_AddShopOperatingModel`

| Check | Result | Test (`ShopMigrationMySqlTests` unless noted) |
|---|---|---|
| Every migration on an empty database | All 14 applied in order and none pending; `HasPendingModelChanges()` is false. The schema matches the model: the `pooja_shops` columns, the enforced check constraint, the indexes, and the four foreign keys of the shop table. Those are `carts.ShopId`, `orders.ShopId` and `products.PoojaShopId` to `pooja_shops`, and `pooja_shops.OwnerUserId` to `users`, all `RESTRICT`. No orphaned rows: every foreign key in `information_schema` was checked | `EveryMigration_AppliesToAnEmptyDatabase_AndTheResultMatchesTheModel` |
| Up, Down, Up, Down on existing shops, owners, products, carts and orders, with and without the seed shop | Up changes only `pooja_shops` and the migration history. The seed shop becomes Dharma-operated without an owner; every other shop becomes a partner shop with its owner unchanged; the new profile columns are empty. Each Down restores every table exactly: its definition, its row count and a SHA-256 of all its rows. The second Up equals the first | `UpDownUpDown_OnExistingData_…` (2 cases) |
| A copy of the development data | The development database was dumped (read only) and loaded into a schema on the test server. The copy's fingerprint matched the development database's: 26 tables, 944 rows, 1 shop. The fingerprint is, per table, the row count, `CHECKSUM TABLE … EXTENDED` and a hash of `SHOW CREATE TABLE`. After Up only `pooja_shops` and the history had changed: 1 Dharma shop, 0 partner shops, the rule holds and there are no orphans. Down, Up and Down were exact. After the final regression run the copy still matched the development database table by table; it was then dropped | `DevDataCopyMigrationMySqlTests` (runs only when `DHARMA_TEST_DEV_COPY` names the copy, skipped otherwise) |
| The database rules | Inside a rolled-back transaction, MySQL refuses: a Dharma shop with an owner and a partner shop without one (3819, check constraint); a missing operating model (1048); an unknown owner or shop (1452); deleting a user who owns a shop, or a shop that has products, carts or orders (1451). Valid rows are accepted. The database is unchanged afterwards | `TheDatabase_EnforcesTheOwnershipRule_AndEveryShopForeignKey` |
| A rollback that MySQL refuses | Changes nothing (see the defect below), then succeeds once every shop has an owner | `ARefusedRollback_ChangesNothing_AndSucceedsOnceEveryShopHasAnOwner` (2 cases) |

**Defect found and fixed: a refused rollback still changed data.**

- **Cause.** Down step 1 gave the seed shop back to its former owner. Step 2 makes `OwnerUserId`
  NOT NULL, and MySQL refuses that (error 1138) while any other shop has no owner, for example a
  Dharma shop created after the upgrade. MySQL commits DDL implicitly, so step 1's UPDATE stayed
  committed although the rollback failed: the seed shop had silently become a partner shop again.
- **Fix.** Step 1 now runs only when step 2 will succeed: the former owner still exists and no
  other shop is without an owner. The check reads the shop table through a derived table, which
  avoids MySQL error 1093.
- **Verified.** When the rollback is refused, the database stays identical in both cases tested:
  another Dharma shop, and a deleted former owner. Once every shop has an owner, the rollback
  succeeds.

This is the only change to product code in Step 6.

MySQL DDL is not transactional, so a migration interrupted between statements is not undone (R2 in
§7.9). In Step 6 the migration was not applied to the development database. That was done on
2026-12-16 (§9.6).

### 7.2 The lifecycle through the API

`ShopLifecycleMySqlTests.TheWholeLifecycle…` drives the real admin host, with administrators who
signed in by OTP. After every step it checks three things:

- the stored row: operating model, owner, status, profile, `CreatedAtUtc` and `UpdatedAtUtc`;
- that the `ETag` equals the stored version;
- the step's audit record, found by its correlation id: action, outcome, reason, target and actor.

The steps:

1. Create a Dharma-operated shop. It is inactive and has no owner.
2. Create a partner shop for a user without POOJA_SHOP: `409 owner_not_eligible` and a
   `Denied owner_missing_role` record. No shop is created.
3. Grant POOJA_SHOP through the role endpoint, then create the partner shop.
4. Try invalid ownership combinations on the partner shop:
   - four that answer `400 shop_invalid` and are not recorded: Dharma with an owner, partner without
     an owner, partner with an empty owner id, and an unknown operating model;
   - three that answer `409` and are recorded as `Denied`: a customer (`owner_missing_role`), a
     deactivated user (`owner_inactive`) and an unknown user (`owner_not_found`).
5. Remove POOJA_SHOP from the owner: `409 owns_shops`.
6. Transfer the shop to another eligible owner. Removing the former owner's role now succeeds.
7. Convert a Dharma shop to a partner shop, and a partner shop to a Dharma shop.
8. Send requests that change nothing: the same ownership, the same profile, activating an active
   shop and deactivating an inactive one. Each answers `200` with the same version and writes no
   audit record.
9. Activate; deactivate with a reason and an explanation; reactivate; suspend the other shop.

At the end the test checks:

- each shop's audit trail, in order, under its one unchanged id;
- that the products, carts and orders of both shops still point at them;
- that every other table is identical row for row: only `pooja_shops`, `user_roles` and
  `admin_audit_events` differ, and in `user_roles` only the candidate's row;
- that no shop is owned by a user without POOJA_SHOP.

### 7.3 Transactions and audit records

- **The change and its audit record commit together.** `…WhenTheCommitFails…` runs the same host
  with a store that stages an invalid row after each real change. The commit therefore fails after
  the change and its `Succeeded` record were staged. For an ownership change, an activation and a
  profile update:
  - the API answers `500` ProblemDetails, with no constraint name or SQL in the body;
  - the shop, its version and every other table are unchanged;
  - exactly one `Failed` record (`unexpected_error`) is written per request;
  - the same request then succeeds on the normal host.
- **Refusals.** `409` and `412` are recorded as `Denied` with the reason. `400`, `404` and `428`,
  and requests that change nothing, are not recorded (§7.2, §7.4, §7.5).
- **No personal data.** The test scanned every audit record that the lifecycle wrote. None contains
  a phone number (the users' phones, the shop's contact phone in several formats, or `+91`), an
  email address, an `@` or a shop description. User ids are the only personal identifiers.
- **Shop identity is preserved.** Through every ownership change, shops keep their id and
  `CreatedAtUtc`, and products, carts and orders keep their `ShopId`. This is also checked from the
  customer side (§7.6).
- **A missing correlation header.** A `500` answer carries the correlation id in its body
  (`correlationId`) but has no `X-Correlation-ID` header (R3 in §7.9).

### 7.4 Concurrency

`ShopSecurityMySqlTests` sends real concurrent HTTP requests to the admin host, 12 rounds per race.
In each round both requests are released together, and one of them is held back by a few
milliseconds: the two requests take turns being the delayed one, and the delay grows each round.
Either request can therefore reach the database first. The test also measures whether both were in
flight at the same time.

These are the results of the final regression run, which ran the tests serialized:

| Race | Outcome, every round | Orders observed |
|---|---|---|
| Transfer of a shop to a user, against removal of that user's POOJA_SHOP | Exactly one succeeds, with one `Succeeded` and one `Denied` record. If the transfer wins, the removal gets `409 owns_shops`. If the removal wins, the transfer gets `409 owner_not_eligible` (`owner_missing_role`). They never both succeed, and no shop is left owned by a user without POOJA_SHOP | removal first 7, transfer first 5; in flight together in 11 of 12 |
| Activation of a partner shop, against removal of its owner's POOJA_SHOP | `200` and `409 owns_shops`. The shop is live and the owner keeps the role | activation first 7, removal first 5; in flight together in 10 of 12 |
| Two commands with the same `ETag`: update and update, update and ownership change, activation and ownership change, activation and activation | Exactly one `200`. The other gets `412 version_mismatch`, recorded as `Denied`. The stored version equals the winner's `ETag` | every pair was won both ways; in flight together in 8 to 12 of 12 |

**The race test catches a broken owner check.** The transfer race was re-run against two
deliberately broken versions of `ShopOwnerEligibilityService`:

- a snapshot read instead of the `FOR SHARE` locking read;
- no role lock at all.

Both times the test failed: the transfer and the removal both succeeded, and the shop was left
owned by a user without roles. Each version was restored byte for byte afterwards (SHA-256 checked)
and the solution fully rebuilt.

The activation race passes even without the lock, as §6.6 explains: the removal is refused anyway
because the owner already owns the shop.

### 7.5 Security

| Check | Result |
|---|---|
| `If-Match` missing (absent, empty or blank) on update, activation, deactivation, ownership change, role grant and role removal | `428 precondition_required`, not recorded |
| `If-Match` stale or not a version: `"v1-1"`, `W/"v1-1"`, `*`, a role version sent to a shop endpoint, `""` | `412 version_mismatch`, recorded as `Denied`. The wildcard is not honoured. Only the audit records were added |
| Forged tokens signed with the host's own key: a customer claiming POOJA_SHOP or every role; a shop owner claiming ADMIN | `403`, because roles are read from the database on every request |
| Another user's session; an account that does not exist; a revoked session; an administrator's identity signed with a foreign key | `401` |
| A partner reaching another owner's shop or a Dharma-operated shop: the shop, its categories, products, a product, an image, create, update and deactivate, plus those products through the partner's own shop | `404` (`shop_not_found` or `product_not_found`), the same as for a missing shop. The 10 write attempts are recorded as `Denied` (`shop_not_owned`); nothing else changed |
| Converting a partner shop to Dharma, then to a partner shop of another owner | The former owner loses the shop on their next request. The new owner sees it with its products |
| An owner whose account is deactivated | Partner routes answer `401` at once. The user cannot be given a shop (create or ownership change), and their shop cannot be activated: `409 owner_not_eligible`, recorded as `Denied owner_inactive`. Their live shop stays live until an administrator deactivates it (R5 in §7.9). Deactivation and transfer to an eligible owner work, and the shop can then be activated again |
| Every admin shop, role and user endpoint (12), for 7 kinds of caller | Refused, and the database is identical, including the audit table. `401` for an anonymous caller, a string that is not a token, a foreign signing key and a deactivated administrator. `403` for a customer, a shop owner, and an administrator whose ADMIN role was removed |

### 7.6 Customer side: catalog, cart and checkout

`ShopVisibilityIntegrationTests` runs the customer API host on its own test database. The shop
commands run through `IShopAdministrationService` on the same database, which is the code the admin
API calls. The test covers both a partner shop and a Dharma-operated shop.

- **Deactivated.**
  - The shop's products leave the catalog list, and their detail answers `404`. Another shop's
    product stays.
  - Adding a product answers `422 product_unavailable`, and so does changing the quantity of one
    already in the cart.
  - Checkout answers `409 product_unavailable`. No order is created, and the cart and its items are
    unchanged.
- **Reactivated.** The products are listed again, the same cart can be changed and checked out, and
  the order belongs to the same shop.
- **Three ownership changes** on a shop with a filled cart and a placed order: a partner transfer,
  partner to Dharma, and Dharma to partner.
  - After each change, all 24 other tables have the same row count and `CHECKSUM TABLE … EXTENDED`.
    These include orders, order items, order addresses, status history, idempotency records, carts,
    cart items, products, users, roles and sessions.
  - The shop stays live and its product stays listed.
  - The cart filled before the changes checks out into an order of the same shop.
  - The schema has no payment tables, because there is no payment module yet.
- **Images.** Images of an inactive shop's products are not served. `CustomerProductImageTests`
  already covers this with a stored image.
- **Finding (R1 in §7.9), resolved on 2026-12-16.** Step 6 found that `GET api/v1/cart` showed the
  inactive shop's item with `available: true`, because the cart read looked at `products.IsAvailable`
  only. The rule is now:
  - **A cart item is `available` only while its product is active, marked available and approved, its
    category is active, and its shop is active.** This is the rule that the catalog, add, update and
    checkout already used. Every answer that returns the cart follows it.
  - An unavailable item stays in the cart with its quantity, price and share of the totals. The
    customer can view it and remove it. The API never removes it by itself.
  - Reactivating the shop makes an item available again only if nothing else makes it unavailable.
  - Checkout is unchanged. It checks the cart again in its own transaction and refuses the whole cart
    with `409 product_unavailable` if one item is unavailable. No order is created and the cart is kept.
  - The flag describes the moment of reading and reserves nothing. Checkout alone decides.
  - The mobile app needed no change: `cart.tsx` and `order-review.tsx` already use the flag.
  - The rule is written three times in `EfCartStore` (`ReadAsync`, `GetProductAsync`, `GetAsync`).
    `ShopVisibilityIntegrationTests` checks each condition against both the cart and checkout.

### 7.7 Data integrity

- **Development database.** A read-only fingerprint was taken before and after Step 6: the schemas
  on the server, the migration history, and per table the row count, `CHECKSUM TABLE … EXTENDED`
  and the `SHOW CREATE TABLE` hash. The two are identical. The database had 13 migrations then,
  without the shop migration (applied since: §9.6).
- **Whole-database comparisons.** The tests compare entire databases before and after: every
  table's definition, row count and a SHA-256 of all its rows. "Nothing else changed" therefore
  covers users, roles, addresses, products, carts and orders, and also tables the tests never
  mention.
- **Test server after the run.** No test databases are left. Every fixture drops its own database.
  The copy of the development data was dropped after its last use, once its name and creation time
  had been checked.

### 7.8 Tests and results

New in Step 6:

- in the Admin API tests: `ShopMigrationMySqlTests` (6), `DevDataCopyMigrationMySqlTests` (1,
  enabled by an environment variable), `ShopLifecycleMySqlTests` (2) and `ShopSecurityMySqlTests`
  (8), with the helpers `ShopApiDriver`, `DatabaseState` and `MigrationDatabase`;
- in the integration tests: `ShopVisibilityIntegrationTests` (3).

| Suite (isolated MySQL 3307, Redis 6380) | Result |
|---|---|
| `dotnet build Dharma.sln --no-incremental -warnaserror` | 39 projects, 0 warnings, 0 errors |
| `Dharma.Unit.Tests` | 437/437 |
| `Dharma.Architecture.Tests` | 20/20 |
| `Dharma.Admin.Api.Tests`, serialized, with `DHARMA_TEST_DEV_COPY` set | 155/155 (138 before Step 6, plus 17) |
| `Dharma.Integration.Tests`, serialized (`xUnit.ParallelizeTestCollections=false`) | 107/107 (104 plus 3) |

Without `DHARMA_TEST_DEV_COPY`, the copy test is reported as skipped. To run it:

1. Dump the development database with `mysqldump`, which only reads.
2. Load the dump into a `dharma_it_…` schema on the test server.
3. Set `DHARMA_TEST_DEV_COPY` to that schema's name and run the test.
4. Drop the schema afterwards.

### 7.9 Remaining risks

As found in Step 6. R1 and R4 have been resolved since: §9.5 lists them with their current state.

| # | Risk | Impact | Proposed handling |
|---|---|---|---|
| R1 | **Resolved on 2026-12-16** (§7.6). `GET api/v1/cart` computed `available` from `products.IsAvailable` only | After a shop, product, category or approval was taken offline, the cart and the order review still showed the item as available. Checkout refused it with `409 product_unavailable`, so no wrong order could be placed | Nothing: the cart read now uses the same rule as add, update and checkout |
| R2 | MySQL DDL is not transactional | A migration interrupted in either direction can leave a partly applied schema. A rollback that MySQL refuses is now safe (§7.1) | Back up before applying or rolling back, and do it in a maintenance window. Never roll back while any shop has no owner |
| R3 | `500` answers have no `X-Correlation-ID` header | Support must read `correlationId` from the body to find the `Failed` audit record | Restore the header in the exception handler. This is host-wide, not specific to Shop Management |
| R4 | **Resolved on 2026-12-16** (§9.5). The check constraint compared `OperatedBy` with the column collation `utf8mb4_0900_ai_ci`, which ignores case and accents | A manual SQL write of `dharma` or `PARTNER` was accepted. The application writes only `Dharma` and `Partner` | Nothing: the constraint now compares byte for byte |
| R5 | Deactivating an owner's account does not take their shops offline | The shop stays live under an owner who cannot sign in, until an administrator deactivates it | Decided in Step 5. There is no account deactivation endpoint yet; settle this when one is built |
| R6 | Deactivation explanations are free text | Phone numbers and email addresses in common formats are refused (§6.3), but a disguised number, such as one spelled out or split by words, is not detected | Accepted for now: only administrators write explanations |
| R7 | The test on a copy of the development data is opt-in | It does not run in normal runs | Re-run it if the migration or the development data change, and before applying the migration to any shared database |
| R8 | 102 `dharma_refresh_it_*` schemas exist on the development MySQL server | They existed before Step 6, which did not create or touch them. Some earlier test runs evidently used the development server | Find where they come from before removing anything |

## 8. The portal Shops page (Step 7)

`/shops` in the admin portal replaces the placeholder page. The code is in
`admin/src/features/shops`. It uses the endpoints of §1 and §6 as they are: Step 7 changed no
backend code, contract or schema.

The page, its navigation entry and its actions are for ADMIN only. That only shapes the interface.
The API refuses everyone else (§7.5).

The page needs the migration `20261214144613_AddShopOperatingModel`. Until a database has it, the
shop endpoints answer `500` there. The local development database has it since 2026-12-16 (§9.6).
Starting `Dharma.Api` in Development applies it to a database that does not.

### 8.1 Screens

| Screen | What it does | API call |
|---|---|---|
| List | Name, type, city, owner, masked owner phone, owner account, shop status, products, last update and actions. Search by name, filters for type and status, sorting by name or last update, pages of 10, 20 or 50. All of this runs on the server | `GET admin/shops` |
| Details (a drawer) | The profile with the shop's business contact details, the owner with a masked phone, the product count, the dates, and every action as a button | `GET admin/shops/{id}` |
| New shop | Operating type, owner (partner shops only) and profile. It says that the shop starts inactive, and cannot activate it | `POST admin/shops` |
| Edit profile | Reads the shop first, because the list has no contact details. Owner and status cannot be changed here | `GET` and `PUT admin/shops/{id}` |
| Change ownership | Transfer to another owner, partner to Dharma, or Dharma to partner. It says who stops and who starts managing the shop, and that its products, carts and orders stay with it | `PUT admin/shops/{id}/ownership` |
| Activate | A confirmation that names the owner check and the fixed reason `admin_activated` | `POST admin/shops/{id}/activate` |
| Deactivate | Shows the consequences, requires a reason and takes an optional explanation | `POST admin/shops/{id}/deactivate` |
| Owner picker, in two of the dialogs | Searches the users with POOJA_SHOP by name or full phone number, 20 at a time. Deactivated accounts and the current owner are shown but cannot be chosen | `GET admin/users?role=POOJA_SHOP` |
| View products | Opens `/catalog/products?shopId=<id>`: the Products page, filtered to the shop | `GET admin/products?shopId=<id>` |

After every change, saved or refused, the portal reads its shop and catalog data again.

### 8.2 Concurrency and errors

Every change except create sends the version that the administrator saw as `If-Match`.

| Answer | What the administrator sees |
|---|---|
| `400 shop_invalid` | The server's message on each field. The forms check the rules of §6.3 first, except what an explanation may contain: only the server checks that |
| `401` | The API client renews the session once. If that fails, the sign-in page says that the session has ended |
| `403` | "You do not have permission to perform this action." |
| `404 shop_not_found` | A message. The details and the edit form offer a retry |
| `409 owner_not_eligible` | The server's reason on the owner field. The activation dialog shows it with a "Change ownership" button |
| `412 version_mismatch` | "Another administrator changed this shop…" with a Reload button. Reload reads the latest shop, and the next attempt sends its version (see below) |
| `428 precondition_required` | "This item could not be updated safely. Refresh and try again." This is not shown as a conflict: the version did not reach the server, for example because a proxy removed `If-Match`, so reloading the shop would not help |
| Network failure, `5xx` | A general message. The list and the details offer a retry |

What a Reload after a `412` does to the open dialog:

- **Edit profile:** what was typed stays until Reload, which then shows the other administrator's values.
- **Change ownership:** the form starts again, because the shop may have another owner or type now.
- **Deactivate:** the chosen reason and the explanation stay.
- **Activate and Deactivate:** if the shop already is in the state that was asked for, the dialog
  closes and says so.

### 8.3 Design decisions

- **Row actions are in a "⋮" menu** (`components/ActionMenu`, new and reusable). The other admin
  pages show a button per action. Here, with ten columns, four buttons per row made the rows 181 px
  high and pushed them off a 1440 px screen. The shop's name opens the details, where every action
  is a button.
- **The edit form's data is cached apart from the other shop data** (`useShopForEditing`), so a
  background refresh cannot replace what the administrator is typing.
- **The drawer and the dialogs have no React `key`.** They are siblings. When both had the shop's id
  as their key, every closed dialog left a hidden copy of the drawer, which blocked the page opened
  next. A test covers this.
- **An emptied last page.** When an action takes the only shop off the last page, for example an
  activation while the list shows inactive shops, the list goes back to the last page with shops.

Changes to shared portal code:

- `FormDialog`: a red submit button for actions that take something away (`tone`), a way to block
  submitting while data loads (`submitDisabled`), and very long words now wrap.
- The Products page accepts `?shopId=`. Its filter offers that shop even when it is not among the
  first 100.
- `api/errors`: messages for `shop_invalid`, `owner_not_eligible` and `shop_conflict`.
- Test setup: waiting for an element may take up to 5 s (before: 1 s) and one test up to 60 s
  (before: 20 s). On a busy machine the suite took five times longer than usual and ran into both
  limits. Step 8 measured both and lowered the second one to 40 s (§9.4).

### 8.4 Accessibility and layout

- The drawer and the dialogs have names, keep the keyboard focus inside, close with Escape and give
  the focus back to the control that opened them. The row menu works with the arrow keys.
- Results and refusals are announced (`role="status"`, `role="alert"`), the sort direction is
  exposed (`aria-sort`), and a refused form moves the focus to its first invalid field.
- Checked in Chromium at 1440, 768, 375 and 320 px. The page never scrolls sideways; the table
  scrolls inside its card. Dialogs fit phone widths with their buttons in reach, and a 200-character
  name without a usable space wraps.
- In Step 7, axe-core (WCAG 2.0–2.2, levels A and AA) found nothing in the dialogs and the row menu.
  What it found on the page and in the drawer came from shared parts that existed before (G1 and G2
  in §8.6). Step 8 corrected these parts (§9.1), and axe now finds nothing on any page (§9.4).

### 8.5 Tests

These are the results of Step 7. The current ones are in §9.4.

| Check (2026-12-15) | Result |
|---|---|
| `npm run typecheck`, `lint`, `format:check` | clean |
| `npm test` | 154/154 in 33 files; 59 tests are new |
| `npm test` with six busy loops loading the processor | 154/154 |
| `npm run build` | passes; JavaScript 1,005 kB (314 kB gzip), with the chunk-size warning known since Phase 1 |
| In Chromium, against the real admin API and a temporary MySQL database on the test server | 134 of 137 checks pass. The other three are the axe findings G1 and G2 |

- **Vitest:** the requests of every API call; the list's columns, search, filters, sorting, paging,
  empty, loading and error states; creation, editing, all three ownership changes, activation and
  deactivation; the answers 400, 403, 404, 409, 412 and 428; the details; the product link; the route
  and the navigation entry per role; masked phones.
- **Chromium:** the same workflows with real `409` and `412` answers, caused by changes made
  elsewhere while a dialog was open; the audit records they left; that the API answers and pages
  checked held no unmasked owner phone; a session ended on the server; a shop owner, who gets no
  navigation entry, "Access denied" and `403` from the API. After these checks only the text for
  `428` and test code changed. The scripts were one-off and are not in the repository. The database
  was dropped.

### 8.6 Gaps found in Step 7

| # | Gap | State after Step 8 |
|---|---|---|
| G1 | The green of the design tokens (`#3F8F4F`) has a contrast of 3.99:1 on white. Text needs 4.5:1. It affects the status chips on the other admin pages too | **Resolved** (§9.1). Status text uses a darker shade; the token is unchanged |
| G2 | Two more axe findings in the portal's shell: the account button's name does not contain its visible initials, and the sidebar's lists hold links that are not in list items | **Resolved** (§9.1) |
| G3 | The list's search, filters and page, and the open details, are not in the URL, so Back returns to the unfiltered first page. The other admin lists behave the same | Open |
| G4 | The shop lists of the Products page, its filter and its new-product form, hold only the first 100 shops by name, as before Step 7. With more shops, a product cannot be created for the later ones. The filter also offers the shop from a link, and its "Clear" button leaves `?shopId=` in the address | Open (G4a to G4c in §9.5) |
| G5 | The dashboard says "Shops are stored, but no API exposes them." | **Resolved** (§9.1): the text is corrected. The summary itself is planned work |
| G6 | The category, product and user lists stay on an empty page when an action empties their last page | Open |
| G7 | The JavaScript bundle is one file of 1,005 kB (890 kB in Phase 1) | Open |
| G8 | There are no browser tests in the repository | Open |

§9.5 says what each open gap means in practice and what would close it.

## 9. Closure (Step 8)

Step 8 resolved the gaps G1, G2 and G5 of §8.6, checked the owner search and the refused changes
against the real API, repeated the regression run and brought the documents up to date. It changed
the portal and the documents only: no backend code, API contract, migration or database.

### 9.1 Corrections in the portal

| Where | Before | Now |
|---|---|---|
| Account button (`layout/Header`) | It shows the user's initials but was called "Account menu". People who control the browser by voice say what they see, so the name must contain it (WCAG 2.5.3) | The name contains the initials: "MN, account menu" |
| Sidebar (`layout/Sidebar`) | Its lists contained links and headings directly, which is not valid in a `<ul>` | Every section is a list of list items, named after its heading. It looks the same: screenshots of the old and the new sidebar and header do not differ in a single pixel |
| Status text on every page (`theme/theme`) | Green 3.99:1 and orange 3.12:1 on white. Small text needs 4.5:1 (WCAG 1.4.3) | Green 7.03:1 (`#2C6437`), orange 5.82:1 (`#A54B01`). See below |
| Red entry of a row menu (`components/ActionMenu`) | 3.67:1 while the entry has the keyboard focus | 6.29:1 (the palette's dark red) |
| Owner picker (`shops/OwnerPicker`) | A deactivated owner was blocked for the mouse and the keyboard, but a click sent by a script or by assistive technology could choose them. The API refused that owner | Such a click chooses nobody |
| Dashboard (`dashboard/metrics`) | "Shops are stored, but no API exposes them." | "Shops are listed on the Shops page, but the API has no summary for the dashboard yet." Only the text changed; the card still shows no number |

**The status colours.** No design token and no palette colour was changed. One rule in the theme darkens
the text of outlined chips and buttons in the `success` and `warning` colours by 30%, which is MUI's own
step from a colour to its dark shade. Outlines and fills keep the colour itself. The rule changes these
texts:

- "Active" for shops, categories, products, users and the accounts of shop owners;
- "Approved" and "Pending review" for products;
- "Deactivated" for the account of a shop owner;
- the "Approve" button.

Red needed no change: `#DC2626` has 4.83:1 on white. The rule is also recorded next to the tokens, in
the [design system](../ux/design-system.md).

### 9.2 Who can be chosen as an owner

The owner picker asks `GET api/v1/admin/users?role=POOJA_SHOP`. This was checked against the real API
with 29 users, 26 of whom have the role.

- **The filter is exact.** The API returns every user who holds POOJA_SHOP and nobody else, so
  customers and administrators without the role are not offered. The roles are read from the database,
  so someone whose role is removed is missing from the next answer.
- **Deactivated accounts are included**, with `isActive: false`. The picker shows them with the note
  "account deactivated", and they cannot be chosen with the mouse, with the keyboard or by a scripted
  click. In a transfer, the same applies to the current owner.
- **Fields:** `id`, `displayName`, `maskedPhone`, `isActive`, `roles`, `createdAtUtc`, `version`. There is
  no unmasked phone. The search works within the role, and an unknown role is refused with
  `400 users_query_invalid`.

**The server decides.** The picker only helps with the choice, and its list can be outdated a moment
later. These five were therefore sent straight to the API, each as the owner of a new shop and as the
new owner in a transfer: a deactivated shop owner, a customer, an administrator without the role, a user
whose role had been removed, and an id that belongs to nobody. All ten requests got
`409 owner_not_eligible`; no shop was created or changed. No backend defect was found here.

### 9.3 Refused changes: 409, 412 and 428

§8.2 describes what the administrator sees. These are the checks with real answers of the API:

- **`428 precondition_required`: the version did not arrive.** All four commands that need a version
  answer this when `If-Match` is missing, and do not record it. The portal always sends the version, so
  this can happen only when something between the browser and the API removes the header. The check did
  that to the browser's request. In all four dialogs:
  - the text is "This item could not be updated safely. Refresh and try again.";
  - no other administrator is blamed, and no Reload is offered;
  - nothing is saved, what was entered stays, and the same change is saved once the header arrives.

  A unit test now fixes this exact text, also for a `428` without a problem body, as a proxy could send
  it. "Refresh" means loading the page again, and after that the administrator must sign in again,
  because the portal keeps its session in memory only.
- **`412 version_mismatch`: someone else changed the shop.** All four commands refuse an old version.
  Nothing is overwritten, and after Reload the next attempt is saved on the new version.
- **`409 owner_not_eligible`: the owner cannot run the shop.** The owner's account was deactivated while
  the dialog was open, for a new shop, a transfer and an activation. The portal shows the server's
  reason on the owner field; the activation shows it in its dialog and offers "Change ownership".

### 9.4 Regression run

| Check (2026-12-16) | Result |
|---|---|
| `npm run typecheck`, `lint`, `format:check` | clean |
| `npm test` | 177 of 177 pass in 35 files, without a console message; 23 tests are new since Step 7. They also pass with ten busy loops loading the processor |
| `npm run build` | passes; JavaScript 1,005 kB (315 kB compressed), with the known chunk-size warning (G7) |
| In Chromium, against the real admin API and a temporary MySQL database on the test server | 315 of 315 checks pass, in 12 scripts (run on 15 and 16 December) |
| The examples, error texts, check order and explanation rules of §1 and §6, against the same API | 42 of 42 checks pass |
| Backend tests without a database | `Dharma.Unit.Tests` 437 of 437, `Dharma.Architecture.Tests` 20 of 20 |
| Backend tests with MySQL | not run again: they apply migrations to their test databases, which this step was not to do, and no backend file has changed since they passed in Step 6 (§7.8) |
| Development database, read only | unchanged: the same 13 migrations and the same fingerprint of all 26 tables before and after Step 8, and as in Step 6. The shop migration was not applied at that time (applied since: §9.6) |

**What was checked in the browser.** All 137 checks of Step 7 were repeated, and the three that failed
then (G1 and G2) pass now. New are the checks of §9.2 and §9.3, the shop limits of the Products page, the
permissions, a complete conversion from Dharma to a partner, and the accessibility of the other pages.

| Area | Checks |
|---|---|
| List | Search, filters, "Clear", sorting and paging, all on the server; no unmasked owner phone in any answer or on the page |
| Creation | A partner shop, with the owner found by name or by full phone number; a Dharma shop, without an owner. Both are created inactive, and nothing in the form activates them. Required owner, phone rule, focus on the first invalid field |
| Editing | The form shows what the API returned; owner and status cannot be edited; the change is saved with the version that was loaded |
| Ownership transfer | The current owner cannot be chosen; the warning names both owners and what stays; the list shows the new owner |
| Partner to Dharma | No owner is asked for or sent; the former owner no longer has the shop |
| Dharma to partner | An owner is required; an active shop stays active; the new owner has the shop at once, in their own session; one audit record per change, without phone numbers |
| Activation, deactivation | No body on activation; a reason is required for a deactivation; the API refuses a phone number in the explanation and accepts a date; the row changes without a page reload; the audit records hold the reason and the explanation |
| `409`, `412`, `428` | §9.3 |
| Products of one shop | "View products" and the number of products open the Products page with the shop's filter, also for a shop beyond the first 100; "Clear" and Back; an address without a valid shop id lists every product |
| Permissions | A shop owner has no Shops entry, gets "Access denied" on the four administrator pages and `403` from all seven shop operations and the user search. Without a valid token the answer is `401`. A customer cannot sign in. Nothing was changed or recorded. A session that ends on the server leads to the sign-in page |
| Keyboard | Details, row menu, account menu and dialogs work without a mouse; the focus stays inside a dialog and returns to the control that opened it |
| Layout | The list at 1440, 768, 375 and 320 px, the details and the dialogs at 1440, 375 and 320 px: the page never scrolls sideways, the buttons stay in reach, and 200-character names wrap |
| Accessibility | axe-core (WCAG 2.0–2.2, levels A and AA), 50 scans without a finding: every page for administrators and for shop owners, both sign-in steps, the dialogs with and without error messages, the menus, the details and phone widths |

**What was not checked, or only simulated:**

- A proxy that really removes `If-Match` (simulated, see §9.3).
- Network failures and `5xx` answers: only in Vitest.
- The development database. It had no shop migration at that time, so a temporary database was used. Its schema came
  from the EF model instead of the migrations; §7.1 shows that the two match.
- Screen readers, browsers other than Chromium, real phones and touch, enlarged text and high contrast.

The browser scripts are not in the repository (G8). They used Playwright with headless Chromium, the
production build of the portal, and the admin API in the `Test` environment with a temporary database of
29 users, up to 112 shops and 284 products, which was dropped afterwards.

**The time limits of the portal tests.** Step 7 had raised two shared limits, because the suite failed on
a busy machine: the time a test waits for an element, from 1 s to 5 s (`src/test/setup.ts`), and the time
one test may take, from 20 s to 60 s (`vite.config.ts`). Step 8 measured both, with other programs
("busy loops") keeping the processor occupied. The wait stays at 5 s; the limit per test is now 40 s.

| Processor load, power | Limits: wait, test | Result for the 177 tests |
|---|---|---|
| Normal, on battery | 1 s, 20 s (before Step 7) | All pass. The slowest test takes 8.7 s |
| Six busy loops, on battery | 1 s, 20 s | 2 fail, because an element appeared later than after 1 s |
| Six busy loops, on battery | 1 s, 60 s | 3 fail for the same reason. The slowest test passes after 22.0 s |
| Six busy loops, on battery | 5 s, 20 s | 2 fail: one test was cut off after 20 s, and it went on typing into the next one |
| Sixteen busy loops, on mains power | 5 s, 60 s | All 111 tests that ran pass; Vitest itself could not start 15 of the 35 files. The slowest test takes 28.7 s, the longest wait 7.6 s |
| Normal, on mains power | **5 s, 40 s (now)** | All pass. The slowest test takes 5.2 s |
| Ten busy loops, on mains power | **5 s, 40 s (now)** | All pass. The slowest test takes 15.4 s, the longest wait 2.7 s |

The old limits therefore cut off correct tests, and 40 s leaves room above the slowest one measured. The
higher limits do not hide a fault. A missing element still fails its test, only later, and the new tests
of Step 8 were seen to fail on the uncorrected code with them. If the suite becomes slower still, the
longest form tests should be split instead of raising the limits again.

### 9.5 What is still open

This is the one list of open items. It separates what the software does not do well today, what can go
wrong, what has yet to be done for Phase 1.5, and what belongs to later phases.

**Known limitations**

| # | Limitation | What it means | What would close it |
|---|---|---|---|
| G4a | **The shop picker of the new-product form offers only the first 100 shops by name** | With more shops, an administrator cannot create a product for the later ones in the portal. The API accepts every shop. Shop owners are not affected, because their page lists all of their own shops. Checked with 112 shops | A picker that searches on the server, like the owner picker |
| G4b | **The shop filter of the Products page has the same limit** | The later shops are missing from the filter. "View products" on the Shops page opens the products of any shop | The same picker |
| G4c | "Clear" on the Products page leaves `?shopId=` in the address | Opening that address again filters by the shop again | Together with G3 |
| G3 | Search, filters, page and the open details are not in the address, on all admin lists | Back returns to the first page without filters | One solution for all lists |
| G6 | The category, product and user lists stay on an empty page when an action empties their last page | The administrator has to go back a page. The shop list already does this by itself (§8.3) | The approach of the shop list |
| G7 | **The JavaScript is one file of 1,005 kB** (315 kB compressed), and the build warns about its size | The first visit takes longer on a slow connection | Load pages on demand |
| G8 | **The browser tests are not in the repository** | Nobody else can repeat the browser checks of §9.4, and no build runs them | End-to-end tests for the critical workflows (roadmap, Phase 5) |
| G9 | Red text on a table row has 4.42:1 instead of 4.5:1 while the mouse is on the row (otherwise 4.83:1). Found in Step 8 | "Rejected", and buttons such as "Deactivate" and "Reject", are slightly harder to read at that moment | A design decision: a darker red for text, or a lighter row highlight |
| G10 | Owners who cannot be chosen are very faint in the owner picker: 2.3:1 for the name and 1.7:1 for the reason. This is MUI's look for disabled options, which WCAG exempts. Found in Step 8 | "account deactivated" is hard to read | Show disabled options in a readable grey |
| G11 | At 1440 px the table of the Products page is wider than its card. Found in Step 8; not new | Part of the row buttons appears only after scrolling the table sideways | The row menu of the Shops page |
| G12 | The dashboard's Customers card says "No admin endpoint reports customer counts", but `GET admin/users?role=CUSTOMER` returns a total. Found in Step 8 | Only the text is wrong, like G5 before | Correct it together with the dashboard summary |
| G13 | The customer app writes small status text in the design system's green on light green (`DharmaStatusBadge`, `HomeComponents`): 3.58:1. Found in Step 8 | The problem of G1, in the mobile app | The darker green of §9.1 would give 6.31:1 there |
| G14 | The portal has no favicon. Browsers ask for `/favicon.ico` by themselves and get `404`. Checked on 2026-12-16 with the development server and the production build | Cosmetic: a generic tab icon and one `404` in the browser console. The repository has no icon file to refer to: the portal has no `public` folder, and the Dharma logo exists only as a React Native component (`DharmaLogo.tsx`) | A small separate change: an approved icon in `admin/public/` and a `<link rel="icon">` in `admin/index.html`. No dependency is needed |

**Unresolved risks** (details in §7.9)

| # | Risk | State after Step 8 | What is needed |
|---|---|---|---|
| R1 | **Resolved: the cart ignored that a shop is inactive** and reported `available: true` as long as the product itself was marked available | Corrected on 2026-12-16 in `EfCartStore.ReadAsync`, with the rule of add, update and checkout (§7.6). No change to the API contract, checkout or the schema. 12 new MySQL tests in `ShopVisibilityIntegrationTests` | Nothing |
| R4 | **Resolved: the check constraint accepted other spellings of the operating model**, because its comparison ignored case and accents | Corrected on 2026-12-16 in the migration itself, which had not been applied to the development database: `CAST(OperatedBy AS BINARY)` compares byte for byte. `COLLATE utf8mb4_bin` was not used because it ignores trailing spaces. `ShopMigrationMySqlTests` checks 30 other spellings with inserts and updates | Migrate other databases only from a revision that contains the correction: commit `7b3c6a3` has the earlier version of the migration (§9.6). A database that already has that version must be recreated, or its constraint replaced by hand |
| R2 | MySQL cannot undo a migration that is interrupted | Unchanged | Back up first, and use a maintenance window |
| R3 | `500` answers have no `X-Correlation-ID` header; the id is only in the body | Unchanged | A fix in the shared exception handler |
| R5 | Deactivating an owner's account leaves their shops online | Unchanged. There is still no endpoint that deactivates accounts | Decide when that endpoint is built |
| R6 | Disguised phone numbers in a deactivation's explanation are not detected | Accepted in Step 6 | Nothing for now |
| R7 | The migration test on a copy of the development data runs only on request | Unchanged | Run it on a copy of the data of any other database before the migration is applied there |
| R8 | 102 `dharma_refresh_it_*` schemas are on the development MySQL server | Still there, not touched | Find out where they come from before removing anything |

TD-1, the detection of the MySQL version on every request (§5), is also still open and unchanged.

**Not done yet**

- **The migration `20261214144613_AddShopOperatingModel` is applied only to the local development
  database** (§9.6). For any other database the order is: run the test on a copy of its data (R7), back
  up (R2), apply, verify. Starting the customer API (`Dharma.Api`) in Development applies every pending
  migration by itself, so it must not be started against such a database before then. The admin API
  never migrates.
- No other database may be migrated from commit `7b3c6a3`: its migration differs from the one that the
  development database has (§9.6).

**Planned work, not part of Phase 1.5** (roadmap: [24](24-ecommerce-admin-gap-analysis.md) §10). None of
it has been started:

- for shops: the onboarding workflow, which waits for a decision (D13); a page where owners see or edit
  their shop's profile (listed in §4.1 there, without a phase); shop figures on the dashboard (Phase 5);
- S3 storage for product images;
- inventory, order queues, delivery by the shop, and customer management (Phase 2); payments and
  refunds (Phase 3);
- an end-to-end test suite (Phase 5);
- after E-commerce Admin: Pandit Management, then Booking Management.

### 9.6 The migration on the development database (2026-12-16)

The migration `20261214144613_AddShopOperatingModel` was applied to the local development database
(`dharma`, MySQL 8.4.11, port 3306) with explicit approval, after a backup. `pooja_shops` was last
rebuilt at 05:20:25 UTC (10:50:25 IST).

**State of the database.** Checked afterwards in read-only sessions, and by comparing every table
definition and every row with the backup:

| Check | Result |
|---|---|
| Migrations | 14, the same as in the code. The last one is `20261214144613_AddShopOperatingModel` |
| Schema changes | Only `pooja_shops` differs from the backup: the five new columns, the optional `OwnerUserId`, the check constraint and the index `IX_pooja_shops_OperatedBy_IsActive_Name`. The other 25 tables have the same definition as before |
| R4, the check constraint | `CK_pooja_shops_OperatedBy_Owner` is enforced and contains the exact binary comparison. That it refuses other spellings was tested on the test server (`ShopMigrationMySqlTests`) |
| Seed shop | `Dharma Samagri Store` (`0f2eff0a-…`) is Dharma-operated with a null owner. It kept its id, name, status and both dates; the new profile columns are empty. Its former owner's account still exists, unchanged |
| Products, carts, orders | 5 products, 3 carts and 4 orders, all still linked to this shop. Their rows are identical to the backup, and so are the order items, addresses and status history |
| Foreign keys | All 24 checked: no orphaned rows |
| All rows | 944 before, 953 now. The nine new rows are one in the migration history and the eight below. No row was removed, and the seed shop is the only one that changed |

**Applications.** After the migration, the customer API and the admin API were verified against this
database, and the Shops page of the admin portal is operational. R1 (§7.6) is implemented; its rules
were verified by the integration tests on the test server.

**Rows from the sign-in check.** Signing in as an administrator to verify the portal added eight rows.
They are ordinary sign-in records and were kept on purpose:

| Table | Rows |
|---|---|
| `otp_challenges` | 2: the first was superseded by the second, which was used |
| `sessions` | 1, signed out (revoked) |
| `refresh_token_nodes` | 1, of that session |
| `auth_audit_events` | 4: two `AdminOtpRequested`, one `AdminAuthenticated`, one `SessionRevoked` |

**Backup.**

| | |
|---|---|
| File | `C:\Data\TestProjects\dharma-backups\dharma_dev_pre_shop_operating_model_20261216_103312.sql` (253,809 bytes), outside the repository |
| Taken | 2026-12-16 10:33:12 IST (05:03:12 UTC) |
| SHA-256 | `4892dadbe6fb4750d9d6685da175210c18e1a38853f3da4e30fc376e648a5640`, also in the `.sha256` file next to it; checked again after the migration |
| Content | 26 tables, 944 rows, 13 migrations |

**The backup is the state before the migration, not the current one.** It has no shop operating model,
and the seed shop still has its former owner. Restoring it would undo the migration and lose everything
written since. It contains personal data, so it must not be committed or shared.

**The migration in commit `7b3c6a3` is older than the applied one.** That commit, which is pushed,
contains the migration from before R4. The corrected version is included in the Shop Management
changeset that follows it. A database migrated from `7b3c6a3` gets the constraint that ignores case and
accents, and EF will not correct it later, because the migration has the same name. Do not migrate
another database from that revision; use only one that contains the R4 correction. The corrected
migration, its designer, the model snapshot, the `DharmaDbContext` configuration and the tests belong in
one commit.

**What this does not show.** The development database is small and has one shop, which is
Dharma-operated; it has no partner shop. Before Shop Management can go to production, at least this is
still needed:

- the migration test, a backup and a maintenance window for the target database (R2, R7);
- a decision on the open risks and limitations of §9.5;
- a production OTP provider, without which nobody can sign in outside Development and Test, and a CI
  that runs ([AI_PROJECT_STATUS.md §4](../AI_PROJECT_STATUS.md#4-pending-tasks-and-known-issues));
- a check of the deployed system: no production or staging environment was part of this work.
