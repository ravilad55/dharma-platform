# Restaurants & Cloud Kitchen: Phase 0 discovery

Date: 2026-12-26. Branch `feature/admin-panel-project` at `58c4560`. Read-only: no code, configuration, database, package or Git change.
The findings come from reading the source and the documents. Nothing was built or run, and no database was queried.
Paths are relative to `dharma/`.

## Summary

**The platform can carry this vertical, and most of its engineering patterns can be reused. The retail tables and the retail checkout cannot.**

Recommended design:

- Build in the existing, empty `Restaurant` module, inside the same modular monolith and database.
- One model for both kinds of business: a **business** has **outlets**, and each outlet is a *restaurant* or a *cloud kitchen*. Dine-in, takeaway and delivery are separate switches on the outlet.
- A **separate cart and order domain** for food. Pooja Samagri tables, checkout and stock stay untouched.
- Partners use the existing portal through new outlet-scoped partner endpoints. They get no administrator permission.
- In the app, the five tabs stay. Food opens from a switch on Home.

Six points need attention before implementation:

| # | Finding | Consequence |
|---|---|---|
| 1 | **Money is not in integer minor units today.** Every amount in the code is `decimal(18,2)`. Only `docs/architecture/04-database-design.md` says minor units | Your brief is followed for the new tables. The two conventions will then coexist (decision 4) |
| 2 | **The approved scope says pure-veg restaurants**, in the requirements, the UX documents and the module boundaries. Your brief does not mention it | Affects onboarding, menu rules and wording (decision 1) |
| 3 | **A separate order domain departs from approved documents**, which describe one Order module with an order type | Needs your approval under `AGENTS.md` §13 (decision 2) |
| 4 | **Partners can sign in only by OTP**; password sign-in accepts `ADMIN` only. There is no production OTP provider | Development is not blocked. **Any real launch is**, for customers and partners alike |
| 5 | **Customer addresses have no usable coordinates.** The app has no location package and never sets latitude or longitude | "Near me" and radius delivery are not possible yet. Use PIN codes first (decision 7) |
| 6 | **The working tree probably does not pass its backend tests.** The untracked `QaOtpDeliveryProviderTests.cs` uses classes whose source file is empty (0 bytes) | The unit test project should fail to compile. Settle this before Phase 1 (§13) |

---

## 1. Existing architecture assessment

### 1.1 Backend

| Area | State | Meaning for food |
|---|---|---|
| Structure | ASP.NET Core 8 modular monolith. Ten modules; `Restaurant`, `Delivery`, `Payment`, `Notification` and `Booking` are empty projects | The `Restaurant` module exists and is already in the solution and the architecture tests |
| Hosts | `Dharma.Api` (customers) and `Dharma.Admin.Api` (administrators and shop owners), with different token audiences and signing keys | Keep both |
| Persistence | One `DharmaDbContext`, in `Dharma.Infrastructure`. A test allows exactly one | Food tables go into the same context |
| Module rule | A module's Application project may reference only its own Domain and `Dharma.Shared` (`DependencyRulesTests.cs`) | Food cannot call the `Order` or `PoojaSamagri` modules. It needs its own services or contracts in `Dharma.Shared` |
| Transactions | Explicit boundary, `READ COMMITTED`, row locks, bounded retries, handling of unconfirmed commits | Reuse the pattern unchanged |
| Redis | Used for locks and rate limits. `ICache` is registered but nothing uses it | MySQL stays the authority. No cache in the MVP |
| Events | An outbox table and publisher exist. Nothing publishes and nothing dispatches | No push notifications yet. Clients must poll |
| Search | OpenSearch runs in Docker; no code uses it. Product search is a MySQL `LIKE` | Same approach for food in the MVP |
| Images | `IProductImageStorage` with providers `None` and `Local`. `Local` is refused outside Development and Test | Food photos have no production storage either |

### 1.2 Database

- 20 migrations exist. The status document records 14 as applied to the development database and lists five as pending. A sixth, `AddAdminPasswordCredentials`, came later. The database itself was not checked.
- **Starting `Dharma.Api` in Development applies every pending migration.** A food migration would join that queue, so the rollout of the existing ones must be settled first (decision 12).
- Conventions worth keeping: UUID keys, `datetime(6)` UTC, check constraints, composite foreign keys that keep rows inside one owner, and append-only tables protected in three places (context guard, grants script, architecture test).

### 1.3 Authentication and authorization

- Roles in code: `CUSTOMER`, `POOJA_SHOP`, `ADMIN`. The requirements also name `RESTAURANT`; it does not exist yet.
- The Admin API reads account, session and roles from the database on every request. It does not trust the role claims in the token.
- Shop ownership is a single column, `pooja_shops.OwnerUserId`. The approved partner organisations and memberships were never built. **There is no concept of staff.**
- A test lists every partner endpoint and requires an ownership test for each. It currently assumes that every partner endpoint needs `POOJA_SHOP`.

### 1.4 Mobile app and portal

- **App:** Expo Router, TanStack Query and Zustand, with five tabs (Home, Categories, Cart, Orders, Profile). Everything is behind sign-in. There is no push, location or map package.
- `ExploreServices` in the design system already draws a "Pure Veg Restaurants" card, but no screen uses it.
- **Portal:** React, MUI and role-based navigation. The "My shop" pages are the model for partner pages. Restaurant has no entry.

### 1.5 State of the working tree

| Item | Observation |
|---|---|
| Untracked QA files | Outside `test-results` there are eleven. Ten are 0 bytes: both Dockerfiles, both `appsettings.QA.json`, `QaOtpDeliveryProvider.cs`, `main.bicep`, `qa.bicepparam.example`, `app.config.js`, `build-qa-apk.ps1`, `QaEnvironmentBanner.tsx` |
| Unit tests | The eleventh, `QaOtpDeliveryProviderTests.cs`, has 15 KB and uses `QaOtpDeliveryProvider` and `QaOtpCodeGenerator`. Neither exists in `backend/src`. A compile failure is inferred, not run |
| `mobile/app.config.js` | Empty, next to a working `app.json`. Expo gives a dynamic config priority, so it may hide `app.json`. Check before the next app build |
| CI | The workflow is in `dharma/.github/`. GitHub reads only the repository root, so it never runs |

None of these files was changed.

---

## 2. Reusable components

### 2.1 Reuse as it is

| Component | Use for food |
|---|---|
| Accounts, OTP, sessions, token refresh | Customers and partners |
| `CurrentAccess` per-request check | Every new endpoint |
| `ITransactionBoundary`, `EntityVersion`, conflict exceptions | Checkout, menu edits, order actions |
| `IAdminAuditTrail` | Staff and administrator actions |
| `IUserSummaryQuery` | Names and masked phones of partners |
| Customer addresses | Delivery address |
| `IDistributedLock` | Turning double taps away early, never as the authority |
| Portal: `DataTable`, dialogs, `PermissionGate`, conflict alert, status chips | Partner and administrator pages |
| App: design system, state views, search bar, quantity controls, address screens | Food screens |

### 2.2 Reuse the pattern, write separate code

| Existing | Why not directly |
|---|---|
| `OrderCheckoutService` | Tied to the retail cart and to stock reservation |
| `OrderActionService` | Pooja shop ownership, retail statuses, stock release |
| `ReservationExpiryService` | Closes orders after 24 hours. Food needs minutes |
| Mobile `checkoutStore` and its stored attempt | One open attempt per customer. A pending retail order must not block food, or the reverse |
| `AuditedCatalogOperation`, `PagedResult`, order address snapshot | They live in other modules, which `Restaurant` may not reference |
| Product image keys | Storage keys must start with `products/`. Validation rules can be copied or moved to a shared contract |

### 2.3 Must be independent

Businesses, outlets, hours, menus, food cart, food orders and their history.

`TransactionLockRegistry`, inventory, `carts`, `cart_items`, `orders` and `order_items` stay as they are.

---

## 3. Restaurant and cloud kitchen domain design

### 3.1 Shared and different

| Concept | Restaurant | Cloud kitchen |
|---|---|---|
| Business, owner, staff, licence | Same | Same |
| Location, hours, closures | Same | Same; the address may be hidden from customers unless takeaway is on |
| Menu, variants, add-ons, availability | Same | Same |
| Order queue, preparation, readiness | Same | Same, and usually the main screen |
| Delivery | Optional | Optional; the usual mode |
| Takeaway | Optional | Optional; never assumed |
| Dine-in | Optional | **Never** (check constraint) |
| Several brands in one kitchen | Rare | Common |

The differences are settings and one rule, not two systems. So the *kind* is a property of the outlet, and a business can own both kinds.

### 3.2 Main concepts

| Concept | Meaning |
|---|---|
| **Business** | The legal partner and the tenant. Holds approval, tax and contact data |
| **Outlet** | What the customer sees and orders from. One location, one menu, one order queue |
| **Member** | A user in a business: `Owner`, `Manager` or `KitchenStaff`. Managers and kitchen staff are limited to named outlets |
| **Menu** | Categories → items → variants, and add-on groups → add-ons |
| **Food order** | One outlet, one fulfilment type, with immutable snapshots |

**Several brands in one kitchen:** in the MVP, each brand is its own outlet at the same address. The brands do not share a capacity limit. A shared kitchen record can be added later without changing orders.

**Dine-in:** in the MVP it is information on the profile ("dine-in available"). Table booking and ordering at the table are separate products and are not included.

### 3.3 When can a customer order?

All of these must hold, checked again by the server at checkout:

1. The business is approved, the outlet is approved and active, and the licence has not expired.
2. The outlet accepts orders and is not paused.
3. It is open now: weekly hours in the outlet's time zone, minus closures. Hours past midnight are supported.
4. The requested fulfilment type is on. For delivery, the PIN code is served and the minimum order is reached.
5. Item, variant and every add-on are active and not sold out.
6. Add-on choices respect the minimum and maximum of each group.

**Sold out** is a time (`SoldOutUntilUtc`), so an item returns by itself the next day. Portions are not counted in the MVP.

**Capacity** in the MVP means pausing the outlet and adding extra preparation minutes. A hard limit on open orders needs a locked counter per outlet and can follow in Phase 6.

### 3.4 Regulation that shapes the data

Based on a brief web search, mostly of secondary sources. **Have a food-law and a tax adviser confirm this before launch.**

- FSSAI guidance says platforms may not list a food seller without showing a valid licence or registration number, and should show the numbers on receipts and invoices. So the licence number, its expiry date and the veg mark are required fields. ([Mondaq summary](https://www.mondaq.com/india/food-and-drugs-law/1555240/fssai-strengthens-food-safety-compliance-for-ecommerce-key-recommendations-and-impacts), [Outlook Business](https://www.outlookbusiness.com/corporate/fssai-warns-ecommerce-platforms-over-food-safety-violations-follow-norms-or-face-action))
- GST on restaurant services sold through an e-commerce operator is paid **by the operator**, not the restaurant. ([CBIC Circular 167/23/2021-GST](https://www.gstcouncil.gov.in/sites/default/files/2024-06/circular-167-2021-gst.pdf)) Dharma may be that operator.
- The current retail orders charge no tax or fee at all. Food orders therefore need tax fields from the first version, even while the rule is undecided.

---

## 4. Proposed database ER diagram

This is a proposal, not a migration. Names use the prefix `food_`. Partner organisations and memberships belong to Identity, as already approved in `03-module-boundaries.md`.

```mermaid
erDiagram
    users ||--o{ partner_memberships : "is member"
    partner_organizations ||--o{ partner_memberships : has
    partner_organizations ||--o| food_business_profiles : describes
    partner_organizations ||--o{ food_outlets : owns
    partner_memberships ||--o{ food_outlet_staff : "limited to"
    food_outlets ||--o{ food_outlet_staff : has
    food_outlets ||--o{ food_outlet_hours : opens
    food_outlets ||--o{ food_outlet_closures : closes
    food_outlets ||--o{ food_outlet_service_areas : serves
    food_outlets ||--o{ food_outlet_cuisines : offers
    food_cuisines ||--o{ food_outlet_cuisines : groups

    food_outlets ||--o{ food_menu_categories : has
    food_menu_categories ||--o{ food_menu_items : contains
    food_menu_items ||--|{ food_item_variants : "sold as"
    food_menu_items ||--o{ food_addon_groups : offers
    food_addon_groups ||--|{ food_addons : contains

    users ||--o| food_carts : has
    food_outlets ||--o{ food_carts : "cart for"
    food_carts ||--o{ food_cart_items : contains
    food_item_variants ||--o{ food_cart_items : chosen
    food_cart_items ||--o{ food_cart_item_addons : with
    food_addons ||--o{ food_cart_item_addons : chosen

    users ||--o{ food_orders : places
    food_outlets ||--o{ food_orders : receives
    food_orders ||--|{ food_order_items : contains
    food_order_items ||--o{ food_order_item_addons : with
    food_orders ||--o| food_order_addresses : "delivered to"
    food_orders ||--|{ food_order_status_history : records
    food_orders ||--o{ food_order_actions : records
    food_orders ||--|| food_order_idempotency_records : "created by"

    partner_organizations {
        uuid Id PK
        string Type
        string LegalName
        string DisplayName
        string Status
        datetime UpdatedAtUtc
    }
    partner_memberships {
        uuid Id PK
        uuid OrganizationId FK
        uuid UserId FK
        string Role
        string Status
    }
    food_business_profiles {
        uuid OrganizationId PK
        string Gstin
        string ContactPhone
        string ContactEmail
    }
    food_outlets {
        uuid Id PK
        uuid OrganizationId FK
        string Kind
        string Name
        string ApprovalStatus
        bool IsActive
        bool OffersDineIn
        bool OffersTakeaway
        bool OffersDelivery
        string FssaiNumber
        date FssaiExpiresOn
        string TimeZoneId
        string PostalCode
        decimal Latitude
        decimal Longitude
        int PreparationMinutes
        int ExtraMinutes
        datetime PausedUntilUtc
        datetime UpdatedAtUtc
    }
    food_outlet_hours {
        uuid Id PK
        uuid OutletId FK
        int Weekday
        time OpensAt
        time ClosesAt
    }
    food_outlet_service_areas {
        uuid Id PK
        uuid OutletId FK
        string PostalCode
        bigint DeliveryFeeMinor
        bigint MinimumOrderMinor
        int TravelMinutes
    }
    food_menu_items {
        uuid Id PK
        uuid OutletId FK
        uuid CategoryId FK
        string Name
        string DietaryMark
        string Allergens
        string ImageKey
        int PreparationMinutes
        bool IsActive
        datetime SoldOutUntilUtc
        datetime ArchivedAtUtc
    }
    food_item_variants {
        uuid Id PK
        uuid ItemId FK
        string Name
        bigint PriceMinor
        bool IsDefault
        datetime SoldOutUntilUtc
    }
    food_addon_groups {
        uuid Id PK
        uuid ItemId FK
        string Name
        int MinChoices
        int MaxChoices
    }
    food_addons {
        uuid Id PK
        uuid GroupId FK
        string Name
        string DietaryMark
        bigint PriceMinor
        datetime SoldOutUntilUtc
    }
    food_carts {
        uuid Id PK
        uuid CustomerId UK
        uuid OutletId FK
    }
    food_cart_items {
        uuid Id PK
        uuid CartId FK
        uuid VariantId FK
        string ConfigurationKey
        int Quantity
    }
    food_orders {
        uuid Id PK
        string OrderNumber UK
        uuid CustomerId FK
        uuid OutletId FK
        string FulfilmentType
        string Status
        bigint Version
        bigint SubtotalMinor
        bigint TaxMinor
        bigint DeliveryFeeMinor
        bigint PackagingFeeMinor
        bigint TotalMinor
        string Currency
        string PaymentMethod
        string OutletNameSnapshot
        string FssaiNumberSnapshot
        datetime AcceptByUtc
        datetime PromisedAtUtc
    }
    food_order_items {
        uuid Id PK
        uuid OrderId FK
        uuid MenuItemId FK
        uuid VariantId FK
        string ItemNameSnapshot
        string VariantNameSnapshot
        string DietaryMarkSnapshot
        bigint UnitPriceMinor
        int Quantity
        bigint LineTotalMinor
    }
    food_order_actions {
        uuid Id PK
        uuid OrderId FK
        string Operation
        string RequestKey
        string RequestFingerprint
        string ActorType
        uuid ActorUserId
        string ReasonCode
        bigint ResultVersion
    }
    food_order_idempotency_records {
        uuid Id PK
        uuid CustomerId FK
        string Key
        string RequestFingerprint
        uuid OrderId FK
    }
```

### 4.1 Rules the database should enforce

| Rule | How |
|---|---|
| A cloud kitchen has no dine-in | Check on `food_outlets` |
| An item belongs to a category of the **same outlet** | Composite foreign key `(CategoryId, OutletId)` |
| One food cart per customer, one outlet per cart | Unique `CustomerId`; `OutletId` on the cart row |
| The same dish with other add-ons is another line | Unique `(CartId, ConfigurationKey)`: a hash of variant and sorted add-ons |
| A checkout key creates at most one order | Unique `(CustomerId, Key)`, compared exactly |
| An action is applied once | Unique `(OrderId, RequestKey)` |
| Amounts are never negative and the total adds up | Checks on `food_orders` and `food_order_items` |
| Dine-in is not an order type in the MVP | Check: `FulfilmentType` is `Delivery` or `Takeaway` |

- **Ownership path:** order → outlet → organisation → membership. Partner queries always start from the outlet in the route.
- **Never deleted:** outlets, items, variants and add-ons are archived, because orders refer to them.
- **Append-only:** status history, actions and idempotency records. Each must be added to the context guard, `scripts/db/runtime-user-grants.sql` and `LedgerProtectionTests`. Their foreign keys must be `RESTRICT`.
- **Audit:** administrator and partner changes go to the existing `admin_audit_events`: approval, suspension, membership, prices, availability, order actions and refusals.

**Menu ownership:** the menu belongs to the outlet, with a "copy menu from another outlet" function. A shared menu with overrides per outlet suits chains better, but makes every price and availability query harder (decision 6).

---

## 5. Proposed API endpoints

All under `/api/v1`, with DTOs, ProblemDetails, bounded paging and `CancellationToken`. `K` = `Idempotency-Key` required, `V` = `If-Match` required. Money is an integer, for example `priceMinor: 24900` with `currency: "INR"`.

### 5.1 Customer API (`Dharma.Api`)

The first three routes keep their approved names from `05-api-contract.md`. `{id}` is an outlet, and the answer carries `kind`.

| Method and route | Access | Purpose |
|---|---|---|
| `GET /restaurants` | Anonymous | `postalCode`, `search`, `cuisineId`, `kind`, `fulfilment`, `openNow`, paging |
| `GET /restaurants/{id}` | Anonymous | Profile, hours, open now, services, licence number |
| `GET /restaurants/{id}/menu` | Anonymous | Categories, items, variants, add-ons, availability |
| `GET /restaurants/{id}/serviceability?postalCode=` | Anonymous | Served or not, fee, minimum, minutes |
| `GET /food-cuisines` | Anonymous | Filter values |
| `GET /restaurants/{id}/image`, `GET /food-items/{id}/image` | Anonymous | Pictures of visible records |
| `GET`, `DELETE /food-cart` | Customer | Read or clear |
| `POST /food-cart/items` | Customer | Variant, add-ons, quantity. `409 cart_outlet_conflict` for another outlet |
| `PUT`, `DELETE /food-cart/items/{id}` | Customer | Quantity or removal |
| `POST /food-orders/quote` | Customer | Fulfilment type and address → amounts, time, problems. Saves nothing |
| `POST /food-orders` | Customer, K | Fulfilment type, address if delivery, `expectedTotalMinor`, `expectedOutletId` |
| `GET /food-orders`, `GET /food-orders/{id}` | Customer | History, details, tracking |
| `POST /food-orders/{id}/cancel` | Customer, K | Only while waiting for acceptance |

`expectedTotalMinor` protects the customer: if a price changed since the quote, the server answers `409 food_price_changed` and creates nothing.

### 5.2 Partner endpoints

Scope: `/partner/food/outlets/{outletId}`. An outlet outside the caller's membership answers `404`, exactly like a missing one.

| Method and route | Least role | Purpose |
|---|---|---|
| `GET /partner/food/outlets` | Kitchen staff | Own outlets and the caller's permissions |
| `GET {scope}` | Kitchen staff | Outlet details |
| `PUT {scope}` | Manager, V | Profile fields that need no new approval |
| `PUT {scope}/hours`, `/closures`, `/service-areas` | Manager, V | Operating rules |
| `POST {scope}/pause`, `/resume` | Kitchen staff | Stop or resume new orders |
| `GET {scope}/menu` | Kitchen staff | The whole menu with inactive entries |
| `POST`, `PUT {scope}/menu/categories…`, `/items…` | Manager, V on `PUT` | Menu, variants and add-ons, saved as one item |
| `PUT`, `DELETE {scope}/menu/items/{id}/image` | Manager, V | Picture |
| `POST {scope}/menu/items/{id}/sold-out`, `/available` | Kitchen staff | Availability, also for variants and add-ons |
| `POST {scope}/menu/copy-from/{otherOutletId}` | Manager of both | Copy a menu |
| `GET {scope}/orders`, `/orders/summary`, `/orders/{id}` | Kitchen staff | Queue, counts, details |
| `POST {scope}/orders/{id}/accept`, `/reject` | Kitchen staff, K, V | Accept with minutes, or reject with a reason |
| `POST {scope}/orders/{id}/start-preparing`, `/ready`, `/dispatch`, `/complete` | Kitchen staff, K, V | Progress |
| `POST {scope}/orders/{id}/cancel`, `/fail` | Manager, K, V | With a reason |

### 5.3 Administrator endpoints

| Method and route | Purpose |
|---|---|
| `GET`, `POST /admin/food/businesses`, `GET`, `PUT …/{id}` | Onboarding and business data |
| `POST …/{id}/approve`, `/suspend`, `/reinstate` | Business status, with a reason |
| `GET`, `POST …/{id}/members`, `DELETE …/members/{membershipId}` | Owners and staff |
| `GET`, `POST /admin/food/outlets`, `GET`, `PUT …/{id}` | Outlets |
| `POST …/outlets/{id}/approve`, `/deactivate`, `/activate` | Outlet status |
| `GET`, `POST`, `PUT /admin/food/cuisines…` | Platform list of cuisines |
| `GET /admin/food/orders`, `/summary`, `/{id}` | All orders; customer contact only in the details |
| `POST /admin/food/orders/{id}/cancel` | Intervention, audited |

---

## 6. Mobile application requirements

### 6.1 Navigation

**Recommendation: keep the five tabs and add a two-way switch at the top of Home: "Pooja Samagri" and "Food".**

| Place | Change |
|---|---|
| Home | The switch, below the location. Samagri stays the default and unchanged. "Food" opens `restaurants/index` |
| Categories | None: product categories only |
| Cart | Shows the samagri cart as today. If a food cart exists, a segment lets the customer change between the two |
| Orders | Segments "Samagri" and "Food". Two lists, two APIs, so paging stays correct |
| Profile | None |

| Alternative | Why not |
|---|---|
| A sixth tab | Too crowded on small phones, and every further vertical would ask for one |
| Mixing food into Home and Categories | Blurs two different ways of shopping and weakens the existing journey |
| A second app | Double release and support work for the same customers |

### 6.2 Screens

| Screen | Content |
|---|---|
| `restaurants/index` | PIN code from the selected address, search, cuisine chips, open or closed, minutes, fee, minimum |
| `restaurants/[outletId]` | Profile and licence, hours, menu with category jumps, veg mark, sold-out state |
| Item sheet | Variants, add-ons with minimum and maximum, quantity, price from server data |
| `food-cart` | Lines with choices, unavailable lines explained |
| `food-checkout` | Delivery or takeaway, address, server quote, payment wording |
| `food-orders/[orderId]` | Progress, promised time, outlet contact, cancel while allowed |

### 6.3 Technical points

- **Separate checkout state** with its own storage key. An open attempt in one vertical must not lock the other.
- **Prices** arrive in minor units, but `formatMoney` expects rupees. Add one explicit conversion for food, and never mix the two types.
- **Tracking** by polling, for example every 15 seconds while the screen is visible, and stopped once the order is finished.
- **Location:** use the PIN code of the selected address, or typed in. No new package.
- **Accessibility:** the veg mark needs a text label, not only a colour.
- Existing Home, cart, checkout and order tests must pass unchanged, except those that assert the new switch and segments.

---

## 7. Partner portal requirements

Use the existing portal (`admin/`) with role-based navigation, as for "My shop". Load the food pages separately, so other users do not download them.

| Capability | Administrator | Owner | Manager | Kitchen staff |
|---|---|---|---|---|
| Create and approve a business or outlet | Yes | No | No | No |
| Suspend, deactivate | Yes | No | No | No |
| Name, address, licence, services offered | Yes | Request a change | Request a change | No |
| Members | Yes | Phase 6 | No | No |
| Hours, closures, service areas | Read | Yes | Yes | No |
| Menu and prices | Read | Yes | Yes | Read |
| Sold out, pause | No | Yes | Yes | Yes |
| Accept, reject, prepare, ready, dispatch, complete | No | Yes | Yes | Yes |
| Cancel after acceptance, mark as failed | Cancel | Yes | Yes | No |
| Order history | All outlets | Own | Own outlets | Own outlets |
| Reports | Platform | Own (Phase 6) | Own outlets (Phase 6) | No |

**Kitchen screen:** made for a tablet. Columns *New*, *Preparing* and *Ready*, large buttons, elapsed time, and a sound for new orders. It polls about every 10 seconds, shows clearly when the connection is lost, and should tell staff that browsers stop sound and timers in background tabs.

**Onboarding in the MVP:** an administrator enters the partner. The person must already have a Dharma account, because the portal's sign-in never registers anyone. Self-service registration and document upload come later.

---

## 8. Order lifecycle proposal

### 8.1 Separate order domain

**Recommendation: yes.** The retail tables cannot hold food orders without weakening rules that protect them today:

| Retail today | Conflict |
|---|---|
| `orders.ShopId` and `carts.ShopId` point to `pooja_shops` | A food outlet is not a pooja shop |
| `order_items.ProductId` is required and is part of the stock reservation key | A dish with variants and add-ons is not a product |
| Confirming requires reserved stock | Food has none |
| One cart per customer | A food cart would empty or block the samagri cart |
| An unconfirmed order expires after 24 hours | Food needs an answer in minutes |
| Seven fixed statuses, no rejection, no takeaway | Different process |
| Tests fix exactly which files may touch `orders` | A deliberate barrier around the retail order |

**Cost:** two order lists, two carts and some similar code. Later, payments must accept two kinds of order. That is acceptable: a shared interface at that point is cheaper than merging the tables now.

### 8.2 States

```mermaid
stateDiagram-v2
    [*] --> AwaitingAcceptance: customer places order
    AwaitingAcceptance --> Accepted: outlet accepts
    AwaitingAcceptance --> Rejected: outlet rejects
    AwaitingAcceptance --> Expired: no answer in time
    AwaitingAcceptance --> Cancelled: customer or staff
    Accepted --> Preparing: kitchen starts
    Accepted --> Cancelled: staff
    Preparing --> Ready: food is ready
    Preparing --> Cancelled: staff
    Ready --> OutForDelivery: delivery only
    Ready --> Completed: takeaway collected
    Ready --> Cancelled: staff
    Ready --> Failed: takeaway not collected
    OutForDelivery --> Completed: handed over
    OutForDelivery --> Failed: could not be delivered
    Rejected --> [*]
    Expired --> [*]
    Cancelled --> [*]
    Completed --> [*]
    Failed --> [*]
```

- **Acceptance:** the outlet has 5 minutes (proposal, decision 8). A late *accept* closes the order as expired, even if the background worker has not run.
- **Promised time:** set at acceptance from preparation, extra and travel minutes. The partner may change it when accepting.
- **Rejection reasons:** too busy, item unavailable, closing, outside area, other.
- **Partial acceptance** is not offered. The outlet rejects, and marks the item as sold out.
- **Refunds:** with payment on delivery or at pickup, nothing was paid, so nothing is refunded. Once online payment exists, every end state except `Completed` needs a refund rule.

### 8.3 Concurrency and idempotency

Checkout, in one transaction:

1. Lock the food cart row.
2. Look up the idempotency key. The same request gets the first answer; a different one gets `409`.
3. Lock the outlet row (shared), so that pausing and deactivating wait or are seen.
4. Read menu, hours and area again. Compute all amounts on the server.
5. Compare with `expectedTotalMinor`.
6. Save order, snapshots, history and key. Empty the cart. Commit.

Staff actions lock outlet, then order, and compare the version. When *accept* meets *cancel* or *expiry*, the first commit wins and the other gets `409`.

The lock order is food cart → outlet → order. No food transaction touches retail rows, so the two verticals cannot block each other there.

An unconfirmed commit is resolved by looking the key up again, as in the retail checkout.

---

## 9. Security and authorization design

### 9.1 Two steps for every partner request

1. **Role `RESTAURANT`** (the code named in the requirements): may this account use food partner endpoints at all? Read from the database on each request.
2. **Membership:** does this user have an active membership in the organisation of this outlet, does the member's outlet list include it, and does the member role allow the action? Checked in the application service, not in the controller.

Removing a membership therefore takes effect on the next request.

### 9.2 Which host?

| Option | For | Against |
|---|---|---|
| **A. Partner routes in `Dharma.Admin.Api`, own policy (recommended for the MVP)** | Existing, tested pattern; no change to sign-in code; one deployment fewer | A partner token has the admin audience. Separation depends on the policies |
| B. New `Dharma.Partner.Api` with its own audience | Strongest separation; a partner token can never reach an admin route | Sign-in and signing-key checks assume exactly two clients. Third deployment and secret |

A is acceptable because each request is checked against the database, and a test fails for any endpoint without an explicit policy. **A partner never receives an administrator permission.** The routes are the same in both options, so moving to B later mainly means that partners sign in again.

Choose B now if many kitchen staff on shared tablets are expected at launch (decision 5).

### 9.3 Further rules

| Topic | Rule |
|---|---|
| Existing code to extend | `RoleCodes`, the portal role list, role management, the user filter, `admin/src/features/auth/roles.ts`, `AdminEndpointPolicyTests` |
| Weakest point to watch | Adding `RESTAURANT` to the portal roles also admits it to the default policy. Every endpoint must name its own policy; the test already demands that |
| Customer data | Contact and address only in order details, with `no-store`. Not in lists or logs. Hidden from kitchen staff for takeaway orders except the name |
| Data after completion | Decide how long partners may see customer contacts (decision 11) |
| Role removal | Refused while the user still has an active food membership, as for shop owners |
| Free text | Notes to the kitchen: limited length, no control characters, always shown as text |
| Images | Same checks as products: 5 MB, detected type, server-made keys |
| Abuse | Rate limit for placing orders. Payment on delivery invites fake orders; the API has no general rate limiter today |

---

## 10. MVP scope

| In | Out, for now |
|---|---|
| Restaurants and cloud kitchens, several outlets | Self-service registration, document upload |
| Delivery by the outlet itself, and takeaway | Delivery providers, rider app, live map |
| Dine-in as information | Table booking, ordering at the table |
| Menu, variants, add-ons, sold out, pictures | Shared chain menus, combos, portion counts |
| Hours, closures, pause, extra minutes | Automatic capacity limits, scheduled orders |
| Search by name and cuisine, by PIN code | Distance, maps, ratings, recommendations |
| Food cart and order with server prices | Coupons, tips, loyalty |
| Payment on delivery or at pickup, if approved | Online payment, refunds, payouts, commission |
| Kitchen screen and order tracking by polling | Push, SMS, WhatsApp |
| Administrator approval and order overview | Detailed reports |

---

## 11. Phased implementation roadmap

Each phase ends with tests, documentation and your review. No durations are given: they depend on the decisions and on review time.

| Phase | Content | Depends on | Done when |
|---|---|---|---|
| **0** Discovery | This report | – | Decisions 1–6 are made |
| **1** Foundations | 1A domain rules. 1B organisations, memberships, role `RESTAURANT`, outlets, migration. 1C administrator API. 1D administrator pages and partner outlet page | Decisions 1–6 and 12; clean test baseline | An approved outlet exists, and a partner sees only their own |
| **2** Menu | Categories, items, variants, add-ons, pictures, sold out, copy; partner pages | 1 | A partner can maintain a complete menu |
| **3** Discovery | Customer read API; switch on Home, list, details, menu | 2; decision 7 | Customers see only orderable outlets; samagri tests are unchanged |
| **4** Cart and checkout | Food cart, quote, order creation, app screens | 3; decisions 8, 9, 10 | Race and repetition tests pass on MySQL |
| **5** Order management | Lifecycle, expiry worker, kitchen screen, tracking, history | 4; decision 11 | A complete order runs end to end, for delivery and takeaway |
| **6** Administration and reports | Order overview, staff managed by owners, sales and rejection figures, capacity limit | 5 | Figures match the orders |
| **7** Release readiness | Security review, load test, accessibility, migration rehearsal, grants, image storage, OTP, monitoring | All; the blockers below | Release checklist signed |

**Phases 4 and 5 must be released together.** Otherwise customers could place orders that nobody can accept.

**Blockers for a real launch, not for development:**

- Production OTP: without it neither customers nor partners can sign in
- Deployment
- Production image storage
- Tax and food-law confirmation
- Pending migrations and database grants
- A working CI

**Critical architectural decisions:** separate order domain, organisation and membership model, host for partners, menu ownership, money format.

**Main risks**

| Risk | Counter-measure |
|---|---|
| New orders are missed because there is no push | Sound, visible connection state, expiry after minutes, rejection figures in Phase 6 |
| Two money formats are confused | Suffix `Minor` everywhere, a dedicated type, one conversion point in the app |
| Food changes break retail | No shared tables; all retail tests run in every phase |
| Partner sees another partner's data | Composite keys, checks in the service, one ownership test per endpoint |
| Time errors around midnight | One tested component for opening hours |

---

## 12. Business decisions requiring your approval

| # | Decision | Recommendation | Needed for |
|---|---|---|---|
| 1 | Only **pure-veg** businesses, as in the approved requirements, or non-veg too? Does egg count as veg? | Pure-veg only, no egg. Store a mark on every item anyway | Phase 1 |
| 2 | **Separate food order domain**, which changes the approved single Order module | Approve | Phase 1 |
| 3 | **Organisations with members** (approved earlier, never built) for food partners. Pooja shops keep their single owner | Approve | Phase 1 |
| 4 | **Integer minor units** for food while retail stays `decimal(18,2)` | Approve; do not convert retail now | Phase 1 |
| 5 | Partner endpoints in the **Admin API** (A) or a **new Partner API** (B) | A for the MVP | Phase 1 |
| 6 | **Menu per outlet**, or shared by a business? Is one outlet per brand acceptable for cloud kitchens? | Per outlet with copy; yes | Phase 1 |
| 7 | Serviceability by **PIN code** first; distance and maps later | Approve | Phase 3 |
| 8 | Time to accept, customer cancellation | 5 minutes; customers may cancel only before acceptance | Phase 4 |
| 9 | **Payment in the MVP:** on delivery or at pickup, without a gateway? Who holds the cash? | Yes; the outlet keeps it | Phase 4 |
| 10 | **Fees and tax:** delivery and packaging fees, tax-inclusive prices, who pays GST, commission | Outlet sets the delivery fee; no commission in the MVP; tax only after professional advice | Phase 4 |
| 11 | How long may partners see customer contacts after an order ends? | 7 days, then only name and order | Phase 5 |
| 12 | How are the already pending migrations rolled out on development before a food migration? | Backup and rehearsal on a copy, then apply | Phase 1B |

Also needed from you, without a recommendation from the code: launch cities and PIN codes, the first partners, and who delivers for outlets without riders.

---

## 13. Recommended first implementation task

**Before it: a clean baseline.** You decide what happens to the unfinished QA files (§1.5). Then the existing backend, portal and app tests are run once and recorded. Without that, a later failure cannot be assigned to the food work.

**Task 1A: domain rules of the `Restaurant` module, without database, API or user interface.**

Scope:

- Outlet kind and services, including "a cloud kitchen has no dine-in"
- Business and outlet status, and who may change it
- Opening hours: several periods per day, past midnight, closures, time zone
- The answer to "can this outlet take an order now?" with a machine-readable reason
- Member roles and their permissions
- An amount type in minor units, INR only
- Unit tests for all of it

Why this first: it fixes the vocabulary and the riskiest rules (time and permissions), needs no migration, and cannot affect Pooja Samagri. It needs only decisions 1, 3, 4, 5 and 6.

**Not included:** tables, migrations, endpoints, roles in Identity, portal and app changes. Those follow in 1B to 1D, each with its own approval.

---

*End of Phase 0. Implementation has not begun.*
