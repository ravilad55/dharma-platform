# 26 Catalog Administration (E-commerce Admin Phase 1)

Status: implemented on `feature/admin-panel-project` (2026-12-14).
Builds on [24](24-ecommerce-admin-gap-analysis.md) (scope) and [25](25-admin-audit-and-role-management.md) (audit, roles, Phase 0).

## 1. Scope

| Area | Delivered |
|---|---|
| Phase 0 decisions 1–6 | Verified and completed (§2) |
| 1A Categories | List (search, status filter, sort, paging), details, create, edit, activate/deactivate. Inactive categories are visible and manageable by admins (API + portal) |
| 1B Products | List (search by name/SKU, shop, category, status, review state, sort, paging), details, create, edit, activate/deactivate, approve/reject, one image per product. Admins: all shops. Pooja Shop Owners: only shops they own |
| Not delivered (out of scope or blocked) | Category hierarchy (no parent column in the schema). Shop CRUD and a "Dharma-operated" shop flag (delivered later, in Phase 1.5: [27](27-shop-management.md)). S3/CloudFront image adapter (§6). Inventory, orders, payments, refunds, delivery, Pandit, Booking, Restaurant. |

Pandits and Bookings navigation, dashboard cards and placeholders are unchanged.

## 2. Phase 0 decisions (approved) — verification

| # | Decision | Implementation | Evidence |
|---|---|---|---|
| 1 | Runtime DB user has no UPDATE/DELETE on audit records | `scripts/db/runtime-user-grants.sql`: procedure `dharma_grant_runtime_privileges(db, user, host)`. Grants SELECT on exactly the named database (`_` and `%` are escaped) and INSERT/UPDATE/DELETE per table. `admin_audit_events`, `auth_audit_events` and `inventory_movements` (since inventory step 1, [28](28-inventory-management.md) §6.4) get only INSERT, `__EFMigrationsHistory` gets nothing more than SELECT. The append-only guard in `DharmaDbContext` protects the same three append-only tables in the application. Narrows broader INSERT/UPDATE/DELETE grants, refuses everything else that could change those tables (global, DDL, wildcard, role, proxy, routine and view grants) and verifies the result. **Re-run after every migration** (new tables need their table-level grants) and after any privilege change; details in [28](28-inventory-management.md) §18 | MySQL test `RuntimeDatabaseUser_CanAppendAuditRecords_ButNeverUpdateOrDeleteThem` (throwaway user; UPDATE/DELETE on the audit table fail with `TableAccessDenied`) and `RuntimeGrantsMySqlTests` |
| 2 | Retention, export, restricted read access defined before production | Proposed policy in §8; needs owner sign-off before go-live | Doc only |
| 3 | Exact full-phone admin search, masked display | Already present from Phase 0 (`AdminUserQuery`, `maskedPhone`) | Existing role-management tests |
| 4 | Block POOJA_SHOP removal while the user owns a shop | `RoleManagementService` → 409 `owns_shops` (audited Denied) via `IShopOwnershipQuery` | `AdminRoleManagementApiTests` (denied, then allowed after transfer) |
| 5 | `bootstrap-admin` writes an admin audit record | `AdminBootstrapService`: `identity.admin.bootstrap` Succeeded / Denied (`admin_already_exists`, `existing_account`), actor `AuditActor.SystemOperatorId`, no phone in the record | Unit tests + `AdminAuthorizationMySqlTests` |
| 6 | Product (and order) row-version concurrency | Products and categories: §4. Orders: not touched (no order workflows in Phase 1) | §10 |

## 3. Schema change

One column, one migration: `20261214094716_AddProductApprovalStatus`.

```sql
ALTER TABLE `products` ADD `ApprovalStatus` varchar(20) CHARACTER SET utf8mb4 NOT NULL DEFAULT 'Approved';
-- Down:
ALTER TABLE `products` DROP COLUMN `ApprovalStatus`;
```

- **Why:** the approval workflow needs a persisted review state; no existing column can carry it
  (`IsActive` = owner/admin on-off switch, `IsAvailable` = orderable). No new table or entity.
- **Default `'Approved'`:** existing rows stay customer-visible exactly as before (verified on MySQL by
  inserting a row without the column).
- **Additive only;** rollback is the Down migration (drops the column, losing review states only).
- **Concurrency token:** `UpdatedAtUtc` on `product_categories` and `products` is marked
  `IsConcurrencyToken()` in the EF model. This is a model-only change (no DDL); no version column was
  added.
- Not run against any shared/production database. Applied only to the isolated test MySQL
  (`docker-compose.test.yml`, port 3307) by the test fixtures.

## 4. Concurrency

- Version string: `v1-<UpdatedAtUtc ticks>` (`EntityVersion` in `Dharma.Shared`). Returned as
  `version` in every DTO and as a strong `ETag`.
- Every write (`PUT`, activate/deactivate, approve/reject, image set/remove) requires `If-Match`:
  missing → **428** `precondition_required`; different from the current row → **412**
  `version_mismatch` (audited Denied).
- The store sets the EF *original value* of `UpdatedAtUtc` to the caller's version, so a write that
  lands between the read and the save is also refused (`DbUpdateConcurrencyException` → 412). On
  save, `UpdatedAtUtc` advances by at least 1 µs (column is `datetime(6)`), so two writes never share
  a version.
- `EfTransactionBoundary` translates `DbUpdateConcurrencyException` → `ConcurrencyConflictException`
  and MySQL 1062 → `DuplicateKeyException`, so racing duplicates still return 409 (`sku_taken`,
  `category_name_taken`) from the unique indexes.

## 5. Ownership and approval

### 5.1 Ownership (enforced in services and queries)

- Every product belongs to a shop through `products.PoojaShopId`.
- Admin routes (`api/v1/admin/**`, policy `AdminOnly`): all shops; admins choose the shop on create.
- Owner routes (`api/v1/partner/shops/{shopId}/**`, policy `PoojaShopOnly`):
  `ProductAccess.ShopOwner(actor, routeShopId)`. On every call the service loads the shop and
  requires `OwnerUserId == authenticated user id`, otherwise 404 `shop_not_found` (writes audited
  Denied `shop_not_owned`). Products are always looked up within that shop: another shop's product
  → 404 `product_not_found`.
- The client's shop id is never trusted: an owner's list filter is forced to the route shop, and a
  `shopId` in an owner's create body is discarded. Products never change shop on edit.
- The only partner route without `{shopId}` is `GET api/v1/partner/shops`, which returns only the
  caller's shops (covered by `OwnerFilteredPartnerList_ReturnsOnlyTheCallersShops`).
- "Dharma-owned" products: put them in a shop whose owner is a Dharma account (see §9 for the
  pending flag).

### 5.2 Approval states

`ApprovalStatus`: `PendingReview` | `Approved` | `Rejected` (API codes `pending_review`,
`approved`, `rejected`).

| Event | Resulting state |
|---|---|
| Admin creates | Approved |
| Owner creates | PendingReview |
| Owner edits a **Rejected** product (any change) | PendingReview |
| Owner changes name, description, category or image of an **Approved** product | PendingReview |
| Owner changes price, SKU or availability only | unchanged |
| Admin edits anything | unchanged |
| Admin approves / rejects | Approved / Rejected (no-op and not audited if already in that state) |
| Owner approves / rejects | 403 `review_forbidden` (route not exposed to owners either) |

Customer visibility (catalog, product detail, add-to-cart and checkout revalidation):
`IsActive && IsAvailable && ApprovalStatus == Approved && Category.IsActive && Shop.IsActive`.
The DTO exposes this as `isCustomerVisible`. Rejection reasons are not stored (no column; §9).

## 6. Product images

- One image per product in the existing `products.ImageUrl`; no media table.
- Upload through the API: `PUT …/products/{id}/image` (multipart field `file`, `If-Match`).
  Request limit 5 MB + 64 KB.
- Validation reads the bytes, not the file name or declared type: JPEG (`FF D8 FF`), PNG signature,
  WebP (`RIFF….WEBP`). A declared content type must agree with the detected one. Errors: 400
  `image_required`, 413 `image_too_large` (also enforced while streaming), 415
  `image_type_unsupported`, 503 `image_storage_unavailable`.
- Storage key `products/{productId}/{random guid}.{jpg|png|webp}` (extension from the detected
  type). The client file name is never used. Keys are checked against a strict pattern
  (`ProductImageKeys`) before any file operation, so `..`, `\`, absolute paths and other extensions
  are rejected.
- **The database stores the relative key, never a path or a URL.** It goes in the existing
  `products.ImageUrl` column: no migration, no binary data in MySQL. Values that are not storage
  keys (seeded bundled references such as `catalog/sandalwood-incense.png`, or external http(s)
  URLs) are passed through unchanged and are never touched by storage operations.
- Order: store the new file → commit the product row (audited `catalog.product.image_set`) →
  delete the old file (best effort, logged EventId 3003). If storing fails: logged EventId 3004,
  503 `image_storage_unavailable`, nothing changed. If the commit fails, the new file is deleted.
  `DELETE …/image` clears the column and deletes the file after commit. Files are written to a
  temporary name and then moved without overwriting, so a key is never written twice.

### 6.1 Serving images (authorized, through the API)

There is no static file serving (the earlier `/media` static path was removed because it skipped
authorization). DTOs carry an API path that depends on who asked; `?v=` (the file id) changes on
replacement, so caches never show an old image:

| Route | Host | Policy | Who sees what |
|---|---|---|---|
| `GET api/v1/products/{id}/image` | Customer API | Anonymous | Only products the customer catalog shows (active, available, approved, active category and shop); otherwise 404 |
| `GET api/v1/admin/products/{id}/image` | Admin API | AdminOnly | Any product in any state |
| `GET api/v1/partner/shops/{shopId}/products/{productId}/image` | Admin API | PoojaShopOnly | Own shops only, any review state; another owner's shop → 404 `shop_not_found` |

- Product list and detail, and cart items, return `imageUrl` = the customer route for stored images.
  Admin and partner product DTOs return the admin or partner route. The physical root is never
  returned.
- No image, an unknown product, or a missing file → 404 ProblemDetails `image_not_found`; the portal
  and the mobile app show a placeholder.
- Responses: `Content-Type` from the stored type, `X-Content-Type-Options: nosniff`,
  `Content-Security-Policy: default-src 'none'; sandbox`, `Cache-Control: public, max-age=300`
  (customer) or `private, max-age=300` (admin and partner).
- The portal loads API image paths with the bearer token (blob → object URL, `ProductImage`
  component). The mobile app resolves `/api/…` paths against the API origin.

### 6.2 Storage providers and configuration

Port `IProductImageStorage` (`SaveAsync`, `OpenAsync` → stream or `null` when missing,
`DeleteAsync`, idempotent), selected at startup by `ProductImageStorageFactory`:

```json
"ProductImageStorage": {
  "Provider": "Local",
  "Local": { "RootPath": "../../storage/product-images" }
}
```

- `None` (default when the section is missing): uploads answer 503, reads answer 404.
- `Local`: files on disk under `RootPath`. A relative path resolves against the host's content root,
  and an absolute path is used as given. The directory is created at startup. Both hosts'
  `appsettings.Development.json` resolve to the same folder, `backend/storage/product-images`
  (git-ignored as `backend/storage/`), so the customer API serves what the admin API stored.
  **Allowed only in Development and Test**: startup throws in any other environment.
- Any other value (including `S3`) makes startup throw.

**Limits of local storage:** development only. Files live on one machine's disk; they are not shared
between API instances or containers and are lost with the container. Backups are manual (see
`docs/development/local-development.md`).

### 6.3 Future S3 migration

Add an `S3ProductImageStorage : IProductImageStorage` (private bucket, `Content-Type` from the
stored type, server-side encryption) and a `"S3"` branch in `ProductImageStorageFactory` with its
options (bucket, prefix, region; credentials from the task role, never in config). Nothing else
changes: entities, services, DTO contracts and stored keys stay the same, because the database holds
only keys. Existing local files can be copied to the bucket under the same keys. Images keep being
served through the authorized endpoints. A later optimisation can redirect the customer route to
short-lived signed CloudFront URLs, still from the same keys. Not implemented: no AWS SDK, bucket,
IAM role or distribution yet.

## 7. API

All under the Admin API host; JSON errors are ProblemDetails with `code`, `traceId` and, for
validation and conflicts, `errors` (`{ field: [message] }`).

| Method and route | Policy | Notes |
|---|---|---|
| `GET api/v1/admin/product-categories?search&status=all\|active\|inactive&sort=sortOrder\|name\|-name\|-updatedAt&page&pageSize` | AdminOnly | Includes product counts |
| `GET api/v1/admin/product-categories/{id}` | AdminOnly | ETag |
| `POST api/v1/admin/product-categories` | AdminOnly | 201 + ETag; 409 `category_name_taken` (case-insensitive) |
| `PUT api/v1/admin/product-categories/{id}` | AdminOnly | If-Match |
| `POST api/v1/admin/product-categories/{id}/activate\|deactivate` | AdminOnly | If-Match |
| `GET api/v1/admin/products?search&shopId&categoryId&status&approval&sort&page&pageSize` | AdminOnly | sort `-updatedAt\|name\|-name\|price\|-price\|sku` |
| `GET/PUT api/v1/admin/products/{id}`, `POST api/v1/admin/products` | AdminOnly | create needs `shopId` |
| `POST api/v1/admin/products/{id}/activate\|deactivate\|approve\|reject` | AdminOnly | If-Match |
| `PUT/DELETE api/v1/admin/products/{id}/image` | AdminOnly | If-Match |
| `GET api/v1/admin/products/{id}/image` | AdminOnly | Image bytes (§6.1) |
| `GET api/v1/partner/shops` | PoojaShopOnly | Caller's shops only |
| `GET api/v1/partner/shops/{shopId}/product-categories` | PoojaShopOnly | Active categories, after the ownership check |
| `GET/POST api/v1/partner/shops/{shopId}/products`, `GET/PUT …/products/{productId}` | PoojaShopOnly | Ownership on every call |
| `POST …/products/{productId}/activate\|deactivate`, `PUT/DELETE …/image` | PoojaShopOnly | If-Match |
| `GET …/products/{productId}/image` | PoojaShopOnly | Image bytes, own shops only (§6.1) |

The customer API host also serves `GET api/v1/products/{id}/image` (anonymous, customer-visible
products only; §6.1).

Paging, on every list above and on the catalog list `GET api/v1/products` (both hosts): `page` ≥ 1,
`pageSize` 1–100, and the offset `(page − 1) × pageSize` must fit in a 32-bit integer. A larger page
is 400 with the list's own code (`categories_query_invalid`, `products_query_invalid`) and detail
"Use a smaller page number." (customer API: a validation ProblemDetails with
`errors.query: ["Use a smaller page number."]`). Before Step 4 of Phase 1.5 such a page overflowed:
500 from MySQL, or a wrapped offset that returned rows from the wrong page.

Validation: category name ≤ 100, description ≤ 500, display order 0–9999 (`category_invalid`).
Product name ≤ 200, description ≤ 2000, SKU ≤ 100 (`^[A-Za-z0-9][A-Za-z0-9._-]*$`, unique per shop →
409 `sku_taken`), price > 0 and ≤ 1,000,000 with ≤ 2 decimals, currency INR, category must exist and
be active unless unchanged (`product_invalid`).

Audit actions (`admin_audit_events`, same transaction as the change): `catalog.category.create|update|activate|deactivate`,
`catalog.product.create|update|activate|deactivate|approve|reject|image_set|image_remove`. Denied
attempts (ownership, stale version, duplicates) are recorded too. No-op updates write nothing.

## 8. Audit retention, export and read access (decision 2 — proposal for sign-off)

Proposed; must be confirmed by the product owner before production:

- **Retention:** keep `admin_audit_events` online for at least 2 years; archive older rows to an
  encrypted, write-once store (S3 with Object Lock) for 7 years total, then delete. Archiving runs
  as a separate privileged job, never as the runtime user (which cannot DELETE; §2 #1).
- **Export:** CSV/JSON export through a dedicated, audited admin endpoint (Phase 5 viewer), limited
  by date range, with phone numbers and other PII masked as in the portal.
- **Read access:** a dedicated permission (not every ADMIN) once fine-grained roles exist; until
  then only ADMIN, and only through the Phase 5 viewer. Direct DB read access limited to the
  operations role.

## 9. Open items

1. **S3 image provider** (§6.3): needs AWS SDK packages, bucket, IAM and (optionally) CloudFront.
   Until then images use local storage, which is development only. Production has no image
   storage (`Provider=None` → uploads answer 503).
2. **Dharma-operated shops** (gap analysis D1): done in Phase 1.5 as `pooja_shops.OperatedBy`
   ([27](27-shop-management.md)).
3. **Shop CRUD:** done in Phase 1.5, including the portal's Shops page ([27](27-shop-management.md)).
   An onboarding workflow for shop owners is still open. Admins pick from
   `GET api/v1/admin/shops` (first 100 by name) when creating a product, and the page's shop filter
   has the same limit: a known limitation ([27](27-shop-management.md) §9.5). The Shops page opens
   the Products page for one shop with `/catalog/products?shopId=<id>`.
4. **Rejection reasons** are not stored (would need a column).
5. **Category hierarchy:** not supported by the schema; not added.
6. The older read-only `CatalogController` (`GET api/v1/product-categories|products` on the Admin
   host) is no longer used by the portal; it can be removed in a follow-up.
7. A review-queue index `(ApprovalStatus, UpdatedAtUtc)` may be needed when the catalog grows.
8. The grants procedure must be added to the deployment runbook (run after each migration).

## 10. Tests

Backend:

- Unit: `CategoryAdministrationTests` (16), `ProductAdministrationTests` (34): validation,
  duplicates, no-op updates, ownership matrix, moderation transitions, review authorization, stale
  and racing versions, inactive visibility, image validation (empty, SVG, HTML labelled JPEG, PNG
  labelled JPEG, GIF, oversize, oversize stream), storage unavailable and cleanup. Images run
  against a real `LocalProductImageStorage` in a per-test temp directory (deleted afterwards):
  keys and admin/partner URLs, replacement, duplicate uploads get distinct keys, reads follow
  ownership in every review state, missing files and non-key values read as no image, a simulated
  disk failure answers 503 and changes nothing.
- Unit `LocalProductImageStorageTests`: root creation, save/open/delete, missing files, no
  overwrite, 11 rejected keys (traversal, backslash, absolute, wrong extension, bundled ref…) with a
  file outside the root left untouched, URL mapping, factory root resolution (relative/absolute)
  and refusals (Local outside Development/Test, missing root, unknown provider).
- API (in-memory stores): `AdminCategoryApiTests` (3), `AdminProductApiTests` (4: owner submits /
  admin reviews; admin create-edit-deactivate; concurrent admin vs owner edit → 412; image upload: spoofed types, oversize, traversal file name never used, read-back headers and
  bytes, replace, missing file → 404, delete; another owner never gets the image, `/media` gone;
  storage failure → 503),
  `AdminEndpointPolicyTests` (partner write sweep: other owner 404, admin 403, product unchanged).
- MySQL (isolated stack): `CatalogAdminMySqlTests` (4): moderation decides customer visibility in
  the real catalog and cart queries; category deactivation hides products from customers but not
  admins; cross-shop edit denied and audited; a real concurrent write between read and save → 412;
  unique-index race → 409 `sku_taken`; migration default keeps legacy rows live; category versions
  round-trip through `datetime(6)`.
- MySQL `CustomerProductImageTests` (7): customer list/detail return the customer route and the
  image is served with safe headers and no physical path; pending, rejected, inactive product,
  inactive category and inactive shop → 404; missing file → 404 ProblemDetails; bundled references
  pass through.

Portal (Vitest): `CategoriesPage` (7), `ProductCatalogView` (9), `MyShopProductsPage` (2),
catalog `api` (7), `errors` (field errors and catalog codes).
