# 28 Inventory Management (E-commerce Admin Phase 2)

Phase 6, stage A (order actions without any stock effect, §20) is complete and was accepted for development on 2026-12-19 (§20.6). Stage B has a final design ([28-stage-b-reservation-design.md](28-stage-b-reservation-design.md), §20.7): its decisions and migration are approved, steps B1 (migration and database proofs), B2 (reservation rules and transaction service) and B3 (confirm, cancel, late confirmation and dispatch with reserved stock) are accepted, as is step B4 (expiry worker); step B5 (stock history) is implemented and awaits review; stage C is not started. The paragraph below describes the state before it.

Delivered (2026-12-21): dispatched orders can be marked as delivered, without any effect on stock or payment. Implemented and validated end to end, not deployed: §20.8.

Status (2026-12-18): **step 1 (§15) is implemented, tested and accepted. The design of step 2 is approved. Its parts 1 and 2
(domain rules, stock-count table), 3A (transaction infrastructure), 3B.1 (opening stock, §19.4), 3B.2 (stock receipts, §19.5) and 3B.3 (stock adjustments, §19.6,
and write-offs, §19.7) and 3B.4 (physical stock counts, §19.8) are accepted. Part 4, the Admin API endpoints of step 2 (§19.9), is implemented and tested
(unit and MySQL), but not accepted yet. All other endpoints and all pages are missing, and nothing else in this document is implemented.** Neither inventory migration is applied to the development database. The grants script
was tested on an isolated MySQL 8.4.11 server and has not been executed against the development database (§18).
The business decisions D1–D7 and B8 (§1), the technical decisions T1–T4, T12, T15 and T17 and step 1 are approved. The other technical
recommendations (§17) still need approval before the step that uses them. The open questions in §16 block later steps, as listed there.

Based on a read-only inspection of commit `48d1a3a`. Counts of development data come from one earlier
read-only query session. Builds on [26](26-catalog-administration.md) and [27](27-shop-management.md).

**Scope.** Stock of Pooja Samagri products, and the order actions that stock depends on.

| Order | Business area | State |
|---|---|---|
| 1 | Pooja Samagri e-commerce | Current work. This document is Phase 2 of it |
| 2 | Restaurant and Cloud Kitchen Management | After e-commerce. Not designed here |
| – | Pandit, Pooja Booking and Spiritual Services | Deferred |

The modular monolith stays as it is. No new service, message queue or module is introduced.

**Labels**

| Label | Meaning |
|---|---|
| **[Approved]** | A business decision that has been made (D1–D7, B8) |
| **[Technical]** | A recommendation in this document. Approved only when this document is (T1–T17 in §17) |
| **[Open]** | Nobody has decided yet (B1–B7, B9–B11 and L1–L7 in §16) |
| **[Future]** | Deliberately not part of this phase |
| **[Fact]** | True in the code or the development database today |

## Summary

- **Today there is no stock quantity.** Checkout looks only at an on/off flag, so any number of customers can
  buy the last unit. No order can leave `Pending` either.
- **Model:** one current balance per product, plus a ledger of movements that can only be added to. Both are
  always written in one MySQL transaction.
- **Lifecycle:** reserve at checkout, release on cancellation or expiry, deduct at dispatch. Confirming an
  order removes its 24-hour deadline.
- **Damage to reserved goods** opens a shortage case for the affected orders. Those orders cannot be
  dispatched until the case is resolved, and the missing units can never be sold again.
- **Every product is counted in whole pieces or packs.** There is no sale by weight and no fraction.
- **Batches and expiry dates are optional per product.** Flowers, for example, need neither.
- **First migration:** two new, empty tables. No existing table changes.
- **Every successful stock count is recorded,** also when it finds no difference, so that a repeated request is recognised (§6.5).
- **Checkout starts reserving stock only in step 9,** after confirmation, cancellation and expiry work.

---

## 1. Approved business decisions

| # | Decision [Approved] | Where it is designed |
|---|---|---|
| **D1** | Every purchasable product has a tracked quantity, per shop and product. A product cannot be bought until its inventory is initialized. Existing products start as `NotConfigured`; their stock is never assumed. Fresh goods are tracked too, with receipts, damaged, wilted and wasted quantities, and no invented expiry dates | §3, §4, §14 |
| **D2** | The shop owner or a Dharma administrator confirms orders. An unconfirmed order holds its stock for at most 24 hours. A confirmed order does not lose its stock because that time has passed. Cash on Delivery (COD) is part of the first version. Online payment is separate | §7, §9 |
| **D3** | Stock is deducted at dispatch. `Available = On hand − Reserved`. Quantities are never negative, and reserved never exceeds on hand. Cancellation or expiry before dispatch only releases the reservation | §3, §7, §13 |
| **D4** | Sold-out products stay visible as "Out of Stock". The server refuses to add or order stock that is not there | §7.6 |
| **D5** | Dharma administrators may change the stock of every shop, always with a reason, recorded and visible to the shop owner. Partners reach only their own shop | §6, §12 |
| **D6** | Order confirmation, cancellation and dispatch are part of this phase | §7, §15 |
| **D7** | Damage never silently takes stock below the reserved quantity. The shortage is detected, the affected orders are marked, and an authorized person decides | §8 |
| **B8** | In V1 every product is sold in whole pieces or packs. Nothing is sold by weight or in fractions | §3.1, §5.1, §10.3 |

## 2. Current-state findings

### 2.1 What exists today [Fact]

| Question | Answer | Evidence |
|---|---|---|
| Is a quantity stored? | **No.** `products.IsAvailable` is a flag set by hand. None of the 26 tables holds stock | `ProductRecord` in [DharmaDbContext.cs](../../backend/src/Dharma.Infrastructure/Persistence/DharmaDbContext.cs) |
| Is a SKU unique? | Per shop: unique `(PoojaShopId, Sku)`. A product belongs to one shop and never moves | Same file; [ProductAdministration.cs](../../backend/src/PoojaSamagri/Application/ProductAdministration.cs) |
| Are there variants? | No. One product has one SKU and one price | `ProductRecord` |
| Can a cart or order span shops? | No. A cart has one shop and at most one line per product | [CartContracts.cs](../../backend/src/Order/Application/CartContracts.cs) |
| Does checkout check stock? | No. It checks that the product, category and shop are active, approved and available, and that the price is unchanged | [CartRevalidation.cs](../../backend/src/Order/Application/CartRevalidation.cs) |
| Can orders be confirmed or cancelled? | No. The domain class has the transitions, but no code loads, changes and saves an order | [Order.cs](../../backend/src/Order/Domain/Order.cs) |
| Is there payment or COD? | No. The Payment module is empty, and orders have no payment method | `backend/src/Payment`, [OrderRecords.cs](../../backend/src/Dharma.Infrastructure/Persistence/OrderRecords.cs) |
| Can checkouts oversell? | **Yes, always.** The only lock is per customer | `OrderCheckoutService` in [OrderCheckout.cs](../../backend/src/Order/Application/OrderCheckout.cs) |
| Do open orders exist? | 4 development orders, all `Pending`, 6 units in total | Development database |

### 2.2 What can be reused

| Existing part | Use |
|---|---|
| `ITransactionBoundary` | One MySQL transaction per operation |
| `SELECT … FOR UPDATE` in `EfRoleAdministrationStore` | Pattern for locking rows |
| `AuditedCatalogOperation` | Change and audit record in one transaction; refused attempts recorded as `Denied` |
| `EntityVersion`, `ETag`, `If-Match` | Changes based on a value that somebody saw |
| `order_idempotency_records` | Checkout retries |
| `ProductAccess`, `RequireOwnedShopAsync` | Ownership: another owner's shop answers `404` |
| Append-only guard in `DharmaDbContext`, `scripts/db/runtime-user-grants.sql` | Protection of the ledger |
| Shared contracts in `Dharma.Shared` | The Order module asks the Pooja Samagri module to reserve stock without referencing it |

### 2.3 Gaps that this phase must deal with

| # | Gap [Fact] | Consequence | Step |
|---|---|---|---|
| G1 | No order transition is ever saved | Nothing can release or deduct stock | 6 |
| G2 | `orders` has no concurrency token | Two opposite transitions could both succeed | 6 |
| G3 | An emptied cart stays tied to its first shop | Separate defect, see §2.4; settled in stage C7 | 5 |
| G4 | `EfTransactionBoundary` translates database errors only for its own last save. Earlier saves inside the operation are not covered | Two simultaneous checkouts with one key can answer `500` | 2 |
| G5 | Deadlocks and lock timeouts are neither translated nor retried | Stock rows are shared by all customers, so these errors will occur | 2 |
| G6 | There is no background worker | Expiry needs one | 8 |
| G7 | Cart quantity has no upper limit | One customer can reserve all stock of a product | 9 (B3) |
| G8 | The catalogue hides unavailable products, so the app's "Out of Stock" label can never appear | Contradicts D4 | 9 |
| G9 | `ReadyForDelivery` cannot be cancelled, and `OutForDelivery` can only become `Delivered` | Refused COD deliveries cannot be recorded | 6 |
| G10 | Checkout is protected against a second checkout of the same cart only by a Redis lock that expires after 10 seconds | Waiting for a stock row can take longer. Two orders could then come from one cart | 9 (§13.3) |
| G11 | `AuditedCatalogOperation` belongs to the Pooja Samagri module, and the Order module may not reference it | Order actions need a shared version | 6 |
| G12 | The unique order item id is created inside `EfOrderCheckoutStore.SaveAsync` and not returned | Reservations are linked to order items, so checkout needs the ids | 9 |

### 2.4 Separate defect: an emptied cart blocks other shops

This is not an inventory defect. It is described here because it was found during discovery. **Settled in stage C7
(2026-12-20, uncommitted, awaits review): an empty cart belongs to no shop; see [28-C §8.2](28-stage-c-checkout-design.md).**
The text below describes the state before that and the recommendation of that time. Stage C7 does set `ShopId` to null:
since stage C4 a cart without a shop no longer counts as missing, and adding a product gives it a shop again.

**Confirmed.** A scratch program outside the repository ran the compiled `CartService`, `EfCartStore` and
`EfOrderCheckoutStore` on EF Core's in-memory provider. No database was used.

| How the cart was emptied | Items left | Adding a product of shop B |
|---|---|---|
| Clear cart | 0 | `409 cart_shop_conflict` |
| Remove the last item | 0 | `409 cart_shop_conflict` |
| Checkout | 0 | `409 cart_shop_conflict` |

**Cause.** `CartService.AddItemAsync` compares the new product's shop with `carts.ShopId`. Removing items,
clearing the cart and checking out all delete the items but leave that column unchanged.

**Impact.** After the first product ever added, a customer can buy only from that one shop. The message "Clear
your cart before adding this product" does not help. The defect is invisible while there is only one shop. All 3
development carts are in this state.

**Recommended correction [Technical]**
- Change only the add operation: if the cart has **no items**, tie it to the new product's shop instead of
  refusing. This runs in the existing transaction, under the customer's cart lock.
- A cart that still has items keeps today's behaviour, even if those items are unavailable.
- No schema change and no data repair: affected carts correct themselves at the next add.

**Do not simply set `ShopId` to null when the cart is emptied.** The add operation treats a cart without a shop
as a missing cart and tries to create a second one. In the experiment this produced two cart rows and an
exception. On MySQL the unique index on `CustomerId` should refuse the second row, so the customer would
probably get a `500`.

**Tests needed:** the three cases above succeed; a cart with items still answers `409`; two simultaneous adds
from different shops leave a cart with one shop.

## 3. Inventory business rules

### 3.1 Quantities

| Term | Meaning |
|---|---|
| **On hand** | Usable units in the shop, including units that are packed but not dispatched |
| **Reserved** | Units on hand that belong to open orders |
| **Available** | On hand − reserved. Calculated, never stored |
| **Shortage** | Reserved units that are reported damaged or missing and wait for a decision (§8). Normally 0 |

**Inventory unit (B8) [Approved].** Each product is counted in exactly one unit:

| Unit | API code | Meaning | Example |
|---|---|---|---|
| **Piece** | `piece` | One single item | One brass lamp |
| **Pack** | `pack` | One closed sales pack, whatever it contains | "Kumkum 100 g", a set of two diyas, a kit, a bag of flowers |

- **One sold unit is one inventory unit.** Quantity 2 in the cart, in the order and in the inventory always mean the same 2
  pieces or packs. Nothing is converted.
- The content of a pack (100 g, 12 sticks) is part of the product's name or description. The system does not calculate
  with it. Two pack sizes are two products with two SKUs.
- A supplier's carton is entered as the number of pieces or packs in it.
- A partly damaged pack is written off as a whole pack.
- The unit is chosen with the opening stock; nothing is preselected. It can be corrected only as long as the opening stock
  is the product's only movement **and the product has never been counted** (T17). After that it is fixed, because older quantities
  would change their meaning. The count matters separately, because a count without a difference writes no movement. A product
  that is later sold in another unit becomes a new product.

**Whole numbers everywhere (B8) [Approved]**

| Place | How it is enforced |
|---|---|
| Opening stock, receipts, adjustments, write-offs, counts, returns, thresholds | Integer fields in the API and the domain. A value such as `2.5` is refused, never rounded |
| Cart and order | `cart_items.Quantity` and `order_items.Quantity` are already integers [Fact] |
| Reservation, release, dispatch, shortage, batches | Calculated only by adding and subtracting these integers |
| Database | Every quantity column is `int`. This alone is not enough: MySQL rounds a decimal number when it writes it to an `int` column. The check must therefore happen before |
| Portal | Number fields accept digits only |

### 3.2 Rules

| # | Rule | Source |
|---|---|---|
| R1 | One product has at most one inventory record. Its shop is the product's shop, which never changes. Inventory is therefore per shop and product | D1 |
| R2 | No inventory record means `NotConfigured`. Such a product cannot be bought. Unknown stock is never shown as 0 | D1 |
| R3 | Opening stock is entered once, by a person. 0 is allowed if entered deliberately | D1 |
| R4 | `0 ≤ reserved ≤ on hand`, always. The database refuses anything else | D3 |
| R5 | Every quantity change writes a movement in the same transaction. There is no other way to change stock | D5 |
| R6 | Movements are never edited or deleted. A mistake is corrected by a new movement | D5 |
| R7 | Damage, loss, wastage, expiry and counts never change a reservation. If they affect reserved units, a shortage case is opened | D7 |
| R8 | While a shortage is open, nothing is available. Any unit that becomes free covers the shortage first | D7 |
| R9 | `IsAvailable` stays the manual "stop selling" switch. Stock never changes it | Technical |
| R10 | A stock change never changes the approval state or the version of the product | Technical |
| R11 | An inactive shop sells nothing, but its inventory stays and can still be managed. The same applies to inactive, unapproved and paused products | Given requirement |
| R12 | Restocking and refunding are separate. Neither triggers the other | Technical |

### 3.3 When a product can be bought

All of these must be true. The first line is today's rule, unchanged.

1. Product active, approved and `IsAvailable`; category and shop active.
2. Inventory configured.
3. Available ≥ requested quantity, in whole units.

### 3.4 Inventory status

Calculated, never stored. The first matching row applies.

| API code | Portal label | Condition |
|---|---|---|
| `not_configured` | Not configured | No inventory record |
| `shortage` | Shortage | Shortage > 0 |
| `out_of_stock` | Out of stock | Available = 0 |
| `low_stock` | Low stock | A threshold is set and available ≤ threshold |
| `in_stock` | In stock | Otherwise |

The threshold is optional and set per product. Without one there is no warning, so nobody works with a guessed
default.

### 3.5 Fresh goods

Flowers are ordinary tracked products without batch or expiry tracking.

| Daily routine | Recorded as |
|---|---|
| Fresh flowers arrive | `Receipt` |
| Flowers are crushed or broken | `Damage`, reason `damaged` |
| Flowers wilt, or are thrown away in the evening | `Wastage`, reason `wilted` or `unsold_discarded` |
| Evening count | `stock-count`; the difference becomes an `Adjustment` |

The portal offers a quick-entry table for several products (§11). Each line is saved as its own request, so one
refused line does not block the others.

## 4. Batch and expiry tracking

### 4.1 Optional, per product [Technical]

| Tracking mode | Required at receipt | Example |
|---|---|---|
| `None` (default) | Quantity only | Brass diya, fresh flowers |
| `Lot` | Batch number | Goods that may have to be recalled |
| `LotWithExpiry` | Batch number and expiry date | Packaged food, some cosmetics |

- The mode is stored with the product's inventory record. Changing it does not trigger a product review.
- A category can set a **minimum** mode. A partner can choose a stricter mode than the category's, but not a
  looser one.
- **Only an administrator can set a category minimum or loosen a product's mode.**
- Turning tracking on for a product that has stock requires all units on hand to be assigned to batches in the
  same request.
- The examples illustrate the modes. They are not legal classifications. Which products need which mode is
  open (L1).

### 4.2 Model

One table, `inventory_lots`, only for products with a tracking mode other than `None`.

| Column | Notes |
|---|---|
| `Id`, `ProductId` | |
| `LotNumber` varchar(100) | As printed on the goods. Unique per product. The same number with a different expiry date is refused |
| `ExpiryDate` date, null | Required for `LotWithExpiry` |
| `ExpiryKind` varchar(20), null | `best_before`, `use_before` or `expiry`, as printed. They may have different legal meanings (L3) |
| `ManufacturedOn` date, null | Optional |
| `OnHandQuantity` | Usable units. The sum over all lots equals the product's on hand |
| `QuarantinedQuantity` | Units in the shop that must not be sold: expired or blocked. Not part of on hand |

**Why this stays simple:** reservations are made per product, not per batch. The batch is chosen at dispatch. All
batch changes happen under the product's row lock, so there are no additional concurrency rules.

### 4.3 Behaviour

| Event | Behaviour |
|---|---|
| **Dispatch** | The system proposes the batch that expires first. Staff confirm or correct what was really packed. One movement per batch links the batch to the order |
| **A batch expires** | Its units move from on hand to quarantined, with an `Expired` movement. If they were reserved, a shortage case opens (§8) |
| **Recall** | Staff block a batch: the same move, with a `LotBlocked` movement. The ledger lists every order that received the batch. Unblocking reverses the move |
| **Damage** | Recorded against the batch |
| **Return** | Booked back to the batch it was dispatched from. If that batch has expired or is blocked, the units go to quarantine |
| **Disposal** | Quarantined units are written off with a `Disposed` movement. On hand does not change |

**Expired goods are never dispatched, even if the daily job is late.** Every operation that locks a product's
stock first treats overdue batches as expired. Dispatch checks the date of each chosen batch again. If such an operation is refused,
its changes are undone, including the expiry entry. The daily job then records it.

**Batches during a shortage.** Missing units stay in the on hand quantity of their batch until the shortage is covered. The batch can
therefore supply only its on hand minus its open cases. When the units are written off, damaged ones disappear, and expired or blocked
ones move to quarantine. If a batch is unblocked, its units first close the cases that the block had caused.

Dates are compared in India time (`Asia/Kolkata`). If a label shows only month and year, the earlier possible day
is used until L3 is answered.

**[Future]** A minimum remaining shelf life at delivery. It would be one more nullable column, if L2 shows that it
is needed.

## 5. Data model

Conventions follow the existing schema: `char(36)` ids, `datetime(6)` in UTC, `RESTRICT` foreign keys. The
migration that adds each part (M1, M1b, M2–M4) is described in §14.

```text
pooja_shops 1─* products 1─0..1 inventory_items 1─* inventory_movements
                                     │ 1                        1 │ 0..1
                                     ├──* inventory_stock_counts ────┘   (§6.5)
                                     ├──* inventory_lots              (only tracked products)
                                     └──* inventory_reservations *──1 orders
                                                 │ 1     1 │
                                                 │         └── order_items
                                                 └──* inventory_shortage_cases
```

### 5.1 `inventory_items`: current balance (M1)

| Column | Type | Notes |
|---|---|---|
| `ProductId` | PK, FK → `products` | No row = `NotConfigured` |
| `OnHandQuantity`, `ReservedQuantity` | int | |
| `Unit` | varchar(10) | `Piece` or `Pack` (B8). No default value |
| `LowStockThreshold` | int, null | ≥ 0 |
| `LastMovementNumber` | int | Number of the latest movement |
| `CreatedAtUtc`, `UpdatedAtUtc` | datetime(6) | `UpdatedAtUtc` is the version (`ETag`) |
| `TrackingMode` | varchar(20), default `None` | Added in M3 |
| `ShortageQuantity` | int, default 0 | Added in M4 |

| Constraint | Added in |
|---|---|
| `OnHandQuantity >= 0`, `ReservedQuantity >= 0`, `ReservedQuantity <= OnHandQuantity` | M1 |
| `LowStockThreshold` null or ≥ 0 | M1 |
| `Unit` is exactly `Piece` or `Pack`, compared byte by byte as for `pooja_shops.OperatedBy` | M1 |
| `ShortageQuantity` between 0 and `ReservedQuantity` | M4 |
| `ShortageQuantity = 0 OR OnHandQuantity = ReservedQuantity` (nothing is available during a shortage) | M4 |

- **The version changes with on hand, shortage, threshold or tracking mode, but not with reservations.** Otherwise every
  customer order would invalidate the form that a member of staff has open.
- **No shop column.** The product already determines the shop, so a second copy could only become wrong.
- **The unit is stored here, not on `products`.** M1 then changes no existing table, and a product without inventory needs
  no guessed unit.
- **Not columns on `products`,** because orders would then make product edits fail with `412`, and product edits
  would compete with checkout for the same row.

### 5.2 `inventory_reservations`: what each order holds (M4)

| Column | Notes |
|---|---|
| `OrderItemId` | PK, FK → `order_items` |
| `OrderId`, `ProductId` | FKs → `orders`, `inventory_items`. Unique together; `ProductId` also has its own index |
| `Quantity` | > 0. Never changed after creation |
| `DispatchedQuantity`, `ReleasedQuantity` | Their sum is at most `Quantity` |
| `ReturnedQuantity` | At most `DispatchedQuantity` |
| `CreatedAtUtc`, `UpdatedAtUtc` | |

Still held = `Quantity − DispatchedQuantity − ReleasedQuantity`. There is no status column: the order's status says
whether the hold is temporary (`Pending`) or firm (`Confirmed` and later).

### 5.3 `inventory_shortage_cases`: decisions (M4)

| Column | Notes |
|---|---|
| `Id`, `OrderItemId`, `ProductId` | FKs. Index on `(ProductId, Status)` |
| `ShortQuantity` | > 0. Units of this order that were missing at the start |
| `RemainingQuantity` | 0 to `ShortQuantity`. Units still missing. 0 when resolved |
| `LotId`, `ReportedMovementId` | Where the shortage came from |
| `Status` | `Open`, `AwaitingRestock` or `Resolved` |
| `Decision`, `DecisionNote`, `DecidedByUserId`, `DecidedAtUtc` | Who decided what (§8.3). Empty if the case ended without a decision, for example because the order expired |
| `OpenedAtUtc`, `ResolvedAtUtc` | |

### 5.4 `orders`: new columns

| Column | Migration | Notes |
|---|---|---|
| `PaymentMethod` varchar(20), null | M2 | `Cod`; later `Online`. Null for orders from before M2 |
| `PaymentStatus` varchar(20), null | M2 | COD: `DueOnDelivery`, then `Collected`. Online values come with the payment phase |
| `ReservationExpiresAtUtc` datetime(6), null | M4 | Deadline of an unconfirmed order. Null = no deadline |

`UpdatedAtUtc` becomes the concurrency token, as for products and shops. That needs no schema change.

New indexes: `(Status, CreatedAtUtc)` for the administrators' order list (M2) and
`(Status, ReservationExpiresAtUtc)` for expiry (M4). The shop's order list can use the existing
`(ShopId, Status, CreatedAtUtc)`.

### 5.5 Rules that must always hold

1. On hand = sum of all `OnHandDelta`.
2. Reserved = sum of all `ReservedDelta` = everything still held in reservations.
3. Shortage = sum of `RemainingQuantity` over all cases.
4. For tracked products: on hand = sum of on hand over the lots.

A read-only check reports differences. It never corrects them by itself.

## 6. Inventory ledger

### 6.1 `inventory_movements` (M1)

| Column | Notes |
|---|---|
| `Id` | PK |
| `ProductId`, `MovementNumber` | FK → `inventory_items`; 1, 2, 3 … per product. Unique together |
| `ShopId` | FK. Copy for the history of a shop |
| `Type`, `ReasonCode` | §6.2 |
| `OnHandBefore`, `OnHandDelta`, `OnHandAfter` | Old quantity, change and new quantity (D5) |
| `ReservedDelta`, `ReservedAfter` | |
| `ReferenceNumber` varchar(100), null | Supplier bill or delivery note |
| `Note` varchar(500), null | Checked for contact details, like the shop deactivation text |
| `ActorType`, `ActorUserId` | `Admin`, `Partner`, `Customer` or `System`; the user id |
| `RequestKey`, `RequestLine`, `RequestFingerprint` | Protection against duplicates (§13.2). Keys from clients get the prefix `client:`, so they can never equal a system key such as `order:{id}:dispatch` |
| `CorrelationId`, `OccurredAtUtc` | As in the audit trail |
| `LotId` null, `QuarantinedDelta` | Added in M3 |
| `OrderId` null, `ShortageDelta`, `ShortageAfter` | Added in M4 |

| Constraint or index | Purpose |
|---|---|
| Unique `(ProductId, MovementNumber)` | Order of the history. A missing number reveals a deleted row |
| Unique `(ProductId, RequestKey, RequestLine)` | One request cannot be applied twice |
| `OnHandBefore + OnHandDelta = OnHandAfter` | Old, change and new always fit together |
| `OnHandBefore ≥ 0`, `OnHandAfter ≥ 0`, `ReservedAfter ≥ 0`, `ReservedAfter ≤ OnHandAfter` | The same limits as for the balance |
| At least one change is not 0, except for movement number 1 | Only opening stock may be 0. M4 extends this rule to `ShortageDelta` |
| `(ShopId, OccurredAtUtc)`; `(OrderId)` from M4 | Shop history; movements of one order |
| Unique `(Id, ProductId, ShopId)`, added in M1b | Target of the foreign key of a stock count (§6.5). `Id` alone is unique already, so the key restricts nothing in the ledger |

A separate `ReferenceNumber` is needed because the contact-details check refuses seven or more digits in a row, and
many bill numbers contain that.

### 6.2 Which operation changes what

Every row updates the balance **and** writes the ledger, in one transaction.

| Type | On hand | Reserved | Written by | Reason codes |
|---|---|---|---|---|
| `OpeningStock` | + or 0 | | Staff, once | |
| `Receipt` | + | | Staff | |
| `Adjustment` | + | | Staff | `found`, `stock_count`, `entry_error`, `other` |
| `Adjustment` | − | | Staff | `lost`, `returned_to_supplier`, `stock_count`, `entry_error`, `other` |
| `Damage` | − | | Staff | `damaged`, `broken`, `contaminated` |
| `Wastage` | − | | Staff | `wilted`, `spoiled`, `unsold_discarded` |
| `Expired`, `LotBlocked`, `LotUnblocked` | − / − / + | | System or staff | Tracked products only |
| `Disposed` | 0 | | Staff | Changes only the quarantined quantity of a batch |
| `Reserved` | | + | Checkout | |
| `Released` | | − | Cancellation or expiry | `order_cancelled`, `reservation_expired` |
| `Dispatched` | − | − | Dispatch | |
| `ShortageSettled` | − | | Follows another movement | §8 |
| `CustomerReturn` | + | | Staff | `customer_return`, `undelivered` |

- The decreasing staff types may also raise the shortage quantity (§8).
- `Disposed` changes neither on hand nor reserved. M3 therefore also adds a `QuarantinedDelta` column and includes
  it in the "at least one change" rule.
- A return that cannot be sold writes two movements: `CustomerReturn` + and `Damage` −. The history then shows both
  facts. Such units never cover a shortage.

These operations do **not** touch the balance or the ledger: changing the threshold (audit record only), confirming an
order, marking it as processing, ready or delivered, and every payment event.

### 6.3 Reason and note (D5)

- A reason is required for every adjustment, damage and wastage entry.
- A note is also required for `other`, `entry_error` and `stock_count` differences, and **for every change an
  administrator makes in a partner's shop**.

### 6.4 Protection of the ledger

The same protection applies to movements, stock counts (§6.5) and both audit tables (`admin_audit_events`, `auth_audit_events`).

1. `DharmaDbContext` refuses to modify or delete these records.
2. The runtime database user gets only `SELECT` and `INSERT` on these tables, no `UPDATE` or `DELETE`. This is needed as well, because bulk
   updates and raw SQL bypass the first guard. `runtime-user-grants.sql` lists all four tables. The file itself must be
   loaded again before its procedure is called: an older procedure would grant both privileges on a new table.
3. `RESTRICT` foreign keys: deleting a product or order cannot remove history.
4. An architecture test fails if source code changes one of these tables with a bulk update or raw SQL, which the first guard cannot see.

**Why a balance and a ledger?** A balance alone cannot explain a wrong number. A ledger alone would have to be summed
up for every catalogue page, and offers no single row to lock.

### 6.5 `inventory_stock_counts`: every successful count (M1b)

A count that finds no difference changes nothing, so it writes no movement (T1). Its request key would then be stored nowhere, and a repeated
request could not be recognised. Therefore **every** successful count writes one row here. A difference is also written to the ledger, as one
`Adjustment` with the reason `stock_count`, and the row refers to it.

| Column | Notes |
|---|---|
| `Id` | PK |
| `ProductId` | FK → `inventory_items` |
| `ShopId` | FK → `pooja_shops`. Copy of the product's shop, as in the ledger |
| `MovementId`, null | The adjustment of this count. Null exactly when there was no difference |
| `ExpectedQuantity`, `CountedQuantity` | On hand according to the system, and the counted number |
| `ReservedQuantity` | Reserved units at that moment. A count does not change them |
| `ResultVersionUtc` | Version of the inventory record after the count. A repeated request gets the same version again |
| `Note` varchar(500), null | §6.3 |
| `ActorType`, `ActorUserId` | Who counted. `ActorUserId` is required, unlike in the ledger: only signed-in people count, never the system |
| `RequestKey`, `RequestFingerprint` | §13.2. Same formats and collation as in the ledger |
| `CorrelationId`, `OccurredAtUtc` | As in the ledger |

| Constraint or index | Purpose |
|---|---|
| Unique `(ProductId, RequestKey)` | One request is recorded once per product |
| `(MovementId IS NULL) = (CountedQuantity = ExpectedQuantity)` | No movement without a difference, and no difference without its movement |
| FK `(MovementId, ProductId, ShopId)` → `inventory_movements (Id, ProductId, ShopId)`, `RESTRICT` | The movement belongs to the same product **and** the same shop as the count |
| Unique `(MovementId)` | A movement belongs to at most one count |
| `ExpectedQuantity`, `CountedQuantity`, `ReservedQuantity` ≥ 0; `ReservedQuantity` at most `ExpectedQuantity` and `CountedQuantity` | The limits of the balance, before and after the count |
| `(ShopId, OccurredAtUtc)` | Counts of a shop |

**What the database does not check.** The operation has to ensure it (§19.3); the stock count of part 3B.4 does (§19.8):
- MySQL skips the composite key while `MovementId` is null. The shop of a count **without** a difference can therefore be wrong for the database.
- That the linked movement is an `Adjustment` with the reason `stock_count`, and that its quantities are those of the count.
- That `ActorType` is `Admin` or `Partner`, and that `ActorUserId` is not the empty id (all zeros).

**To change in M4 (step 8).** In step 2, a count below the reserved quantity is refused. From step 8 it opens a shortage instead, and during a
shortage the shelf holds fewer units than are reserved (§8.2). The two limits on `ReservedQuantity` above are then too strict, so M4 has to
replace that constraint together with the shortage columns.

## 7. Reservation and order lifecycle

### 7.1 Overview

```text
checkout ─► Pending ──confirm──► Confirmed ─► Processing ─► ReadyForDelivery ──dispatch──► OutForDelivery ─► Delivered
 RESERVE      │ 24 h deadline     no deadline                                   DEDUCT          │
              │                      │             │              │                             │ refused or failed
              ▼                      ▼             ▼              ▼                             ▼
           Cancelled ◄───────────────┴─────────────┴──────────────┘                         Cancelled
             RELEASE                    RELEASE                                  no stock change until the goods
                                                                                 are back and inspected
```

The seven existing status codes are enough. **No new status is added,** so the existing mobile app keeps working.
Two transitions are new: `ReadyForDelivery → Cancelled` and `OutForDelivery → Cancelled` (G9).

### 7.2 Six things that are kept apart (D2)

| Concept | How it is represented |
|---|---|
| Unconfirmed order | `Pending`, with `ReservationExpiresAtUtc` set (from step 9, when checkout starts to reserve) |
| Confirmed order | `Confirmed` or later, `ReservationExpiresAtUtc` = null. No timer can release its stock |
| Payment pending | `PaymentStatus`. Never an order status, and never a reason to change stock directly |
| COD | `PaymentMethod = Cod` (§9) |
| Cancellation | `Cancelled`, with a reason code in the status history |
| Dispatch | `OutForDelivery`. The only moment when an order reduces on hand |

### 7.3 Transitions

| Action | From | Stock | Who |
|---|---|---|---|
| Place order | – | Reserve every line, or refuse the whole order | Customer |
| Confirm | `Pending` | None. Clears the deadline | Shop owner, administrator |
| Start processing, mark ready | `Confirmed`, `Processing` | None | Shop owner, administrator |
| Dispatch | `ReadyForDelivery` | Deduct: on hand −, reserved − | Shop owner, administrator |
| Deliver | `OutForDelivery` | None. Built without payment (§20.8). **[Future]** With COD: cash collected | Shop owner, administrator |
| Cancel | `Pending` to `ReadyForDelivery` | Release | Shop owner, administrator; the customer while `Pending` (B4) |
| Expire | `Pending`, deadline passed | Release | System |
| Delivery failed (**[Future]**, not built, §20.8) | `OutForDelivery` | None. A return is recorded after inspection | Shop owner, administrator |

- **Confirm and dispatch are refused while the order has an open shortage case.**
- Processing, ready, deliver and delivery failed go slightly beyond D6. They are needed because the existing state
  machine requires the first two before dispatch, and COD needs the last two (T9).
- **Whole orders only.** Dispatching part of an order is [Future]. The reservation table already has the quantities
  for it.

### 7.4 Expiry

- **The stored deadline decides, not the worker.** The deadline is the order's creation time plus 24 hours
  (configurable).
- A background worker looks every minute for `Pending` orders past their deadline. For each one it opens a transaction,
  locks the order, **checks the status and deadline again**, cancels the order and releases its stock.
- If somebody confirms after the deadline but before the worker has run, the confirmation is refused with
  `409 order_expired`, and the order is cancelled and released at that moment. The result therefore does not depend on
  how fast the worker is. The cancellation is saved **before** the error is returned; an exception inside the transaction would undo it.
- Several instances may run. The second one finds the order already cancelled and does nothing.
- If the worker is down, stock is released late. That can lose a sale, but it can never oversell.
- Where: a hosted service in the customer API that can be turned off by a setting.

A confirmed order never expires. If it is forgotten, it blocks stock. The portal therefore lists confirmed orders that have
not been dispatched for a number of days (B5).

### 7.5 Future online payment [Future]

Only the connection points are fixed here:
- Payment events change `PaymentStatus` and may confirm the order. They never touch stock.
- The provider's event id is stored with a unique index, so a repeated callback has no effect. `inbox_messages` is not
  suitable, because its key is a GUID and provider event ids are text.
- Payment for an order that is already cancelled does not revive it. The payment is marked for refund.
- No provider call is made inside a database transaction.

### 7.6 What customers see (D4)

| Place | Change |
|---|---|
| Product list and details | Products without available stock stay visible, with `isAvailable: false`. The app already shows "Out of Stock" for that value |
| Products the shop has paused (`IsAvailable = false`) | Hidden, as today (B6) |
| `NotConfigured` products | Shown like sold-out ones (B6) |
| Add to cart, change quantity | `422 insufficient_stock` if the **resulting quantity of the line**, including what is already in the cart, is above the available quantity. **The cart reserves nothing** |
| Open cart | A line above the available quantity is marked `available: false`. The customer can lower it |
| Checkout | `409 insufficient_stock` with the affected products. The app already handles a `409` at this point |

Lists never show exact quantities. The error may say "Only 3 left".

## 8. Damage and shortage workflow (D7)

### 8.1 The problem

On hand must never fall below reserved. But if reserved goods are broken, they must not be treated as sellable either. Both
are satisfied by recording the missing units explicitly as a **shortage**, instead of forcing one of the numbers.

### 8.2 Reporting damage

In one transaction, with the product's inventory row locked:

1. Refuse if the quantity is more than on hand − shortage. The same units cannot be damaged twice.
2. Take as many units as possible from **available**: on hand goes down.
3. If units remain, they belong to orders. Raise the shortage by that number. **On hand and reserved stay
   unchanged.**
4. Choose the affected orders: unconfirmed before confirmed, and the newest first. Open one case per order item. The sum of the
   cases equals the shortage.
5. Write the movement and the audit record, and commit.

The person sees which orders would be affected before saving and must confirm it. If the stock changed in the meantime, the
request is refused and the preview is shown again (`acceptShortage`, §10.3).

The same steps apply to loss, wastage, expiry, a blocked batch and a stock count below the reserved quantity. Automatic
expiry has nobody to ask, so it opens the cases directly.

**Example.** On hand 12, reserved 10 (orders A: 4, B: 3, C: 3, with C the newest). Five units are broken.

| Step | On hand | Reserved | Shortage | Available | Really usable |
|---|---|---|---|---|---|
| Before | 12 | 10 | 0 | 2 | 12 |
| 5 units reported damaged; case opened for C (3 units) | 10 | 10 | 3 | 0 | 7 |
| *Either:* C is cancelled | 7 | 7 | 0 | 0 | 7 |
| *Or:* 5 new units are received | 12 | 10 | 0 | 2 | 12 |

A and B can be dispatched at any time, because the 7 usable units are enough for them. C cannot.

**Counting during a shortage.** The shelf holds on hand − shortage units, because the missing ones are still part of on hand. A count
is therefore compared with that number. In the example, counting 7 units means "no difference". A comparison with on hand (10) would
report the same 3 units as missing a second time.

### 8.3 Decisions

| Decision | Effect |
|---|---|
| **Cancel the order** | The normal cancellation with the reason `out_of_stock`. Its reservation is released, and the missing units are written off |
| **Wait for restock** | The case becomes `AwaitingRestock`, with a note. The order stays blocked. The next receipt covers it |
| **Give the goods to this order instead** | The case moves to another undispatched order that holds enough units of the same product. The note is required |
| **Substitute product, or fewer units** | [Future]. It changes the order's price and needs the customer's consent (B7) |

- Who may decide: the shop's owner and administrators. An administrator's decision in a partner's shop needs a note.
- Every decision is stored in the case and in the audit trail.

### 8.4 How a shortage ends

**Free units always cover an open shortage first, in the same transaction that frees them.** This applies to receipts, found
units, returns, and the release of any order:

1. The original movement is written, for example `Receipt` +5.
2. `ShortageSettled` writes off the missing units: on hand −3, shortage −3.
3. When an order is cancelled or expires, **its own cases are closed first**, because it no longer needs the goods. Otherwise the
   oldest cases come first. A case can be covered partly; its order stays blocked until nothing is missing.

The units are therefore never offered to other customers in between. Closing a case this way needs no separate decision,
because no order is short any more. It remains visible in the history.

### 8.5 Races

| Race | Result |
|---|---|
| Damage and checkout | Both lock the inventory row. If checkout comes first, its order may become affected. If damage comes first, checkout sees the lower stock |
| Damage and dispatch of the same order | If dispatch comes first, the goods have left and the damage applies to the remaining stock. If damage comes first, dispatch finds the open case and is refused |
| Damage and confirmation | Confirmation also locks the inventory rows before it looks for open cases |
| Two people decide on one case | The second one gets `409 shortage_resolved` |

Cases are only created, moved or closed while the product's inventory row is locked.

## 9. Cash on Delivery

**[Future]** COD and online payment are not built. This section is the target. Until then delivering records only the handover of the parcel, and a refused parcel
stays `OutForDelivery` (§20.8, approved 2026-12-21).

| Step | Order | Payment status | Stock |
|---|---|---|---|
| The customer orders with COD | `Pending`, 24 h | `DueOnDelivery` | Reserved |
| The shop confirms | `Confirmed` | `DueOnDelivery` | Still reserved, no deadline |
| The shop dispatches | `OutForDelivery` | `DueOnDelivery` | Deducted |
| Delivered, and the cash is received | `Delivered` | `Collected` | – |
| Refused, or nobody at home | `Cancelled`, reason `delivery_refused` or `delivery_failed` | `DueOnDelivery` (nothing collected) | Unchanged until the goods are back |
| The goods come back | `Cancelled` | – | `CustomerReturn`, and `Damage` if unusable |

- COD skips no step. In particular, **an unpaid COD order still needs the shop's confirmation** before it holds stock for longer
  than 24 hours.
- "Delivered" for a COD order requires the confirmation that the full amount was collected. Partial amounts are not
  supported. **Applies only once COD is built (amended on 2026-12-21, §20.8).** Until then delivering says only that the parcel was handed over.
- `POST /orders` gets an optional `paymentMethod`. `cod` is the only accepted value and also the default, so the current app
  keeps working. The method becomes part of the idempotency comparison.
- Orders from before M2 have no payment method. The earlier rule that they can only be cancelled is **superseded (2026-12-21, §20.8):** without a payment method
  an order with reserved stock can be confirmed, dispatched and delivered; nothing is recorded about its payment. Unchanged: orders from before reservations
  can only be cancelled, and only while they are not dispatched (B10).
- The portal lists dispatched orders that were cancelled but whose goods have not been booked back.
- COD was not part of the decisions in [17](17-approved-v1-decisions.md), which name Stripe only.

**[Future]** Settling the collected cash between a partner and Dharma, COD fees, and refunds. COD limits are open (B3).

## 10. API contracts

### 10.1 Conventions

- All staff endpoints are on the Admin API, under `/api/v1`. Below, `{scope}` is `admin` for administrators (`AdminOnly`) and
  `partner/shops/{shopId}` for shop owners (`PoojaShopOnly`).
- Errors are ProblemDetails with `code`, `traceId` and, for invalid fields, `errors`.
- Lists use `page` (from 1) and `pageSize` (1–100, default 20), and return `items`, `page`, `pageSize`, `totalCount`. Every sort ends
  with the id, so pages never overlap.

| Kind of change | Required header | Why |
|---|---|---|
| Adds or removes units | `Idempotency-Key` | Two people may each record a delivery, and both are right. The danger is a double click or a retry |
| Sets a value that depends on what the person saw (count, settings) | `If-Match`; the count also needs `Idempotency-Key` | The number may have changed in between |
| Order action | `If-Match` | The order may have changed in between |

### 10.2 Inventory endpoints

| Method and path | Purpose | Audit action |
|---|---|---|
| `GET {scope}/inventory` | List and search, low-stock report | – |
| `GET {scope}/inventory/summary` | Counts for the dashboard | – |
| `GET {scope}/inventory/{productId}` | Details | – |
| `POST {scope}/inventory/{productId}/opening-stock` | Initialize, once | `inventory.stock.initialize` |
| `POST {scope}/inventory/{productId}/receipts` | Goods received | `inventory.stock.receive` |
| `POST {scope}/inventory/{productId}/adjustments` | Found, lost, returned to supplier, corrections | `inventory.stock.adjust` |
| `POST {scope}/inventory/{productId}/write-offs` | Damage and wastage | `inventory.stock.write_off` |
| `POST {scope}/inventory/{productId}/stock-count` | Set the counted quantity | `inventory.stock.count` |
| `PUT {scope}/inventory/{productId}/settings` | Threshold; tracking mode from step 7 | `inventory.settings.update` |
| `GET {scope}/inventory/{productId}/movements` | History | – |
| `GET {scope}/inventory/{productId}/reservations` | Orders that hold this product | – |
| `GET {scope}/inventory-shortages` | Open shortage cases | – |
| `POST {scope}/inventory-shortages/{caseId}/decision` | Wait, or move to another order | `inventory.shortage.decide` |
| `POST {scope}/inventory/{productId}/returns` | Goods that came back | `inventory.stock.return` |
| `GET {scope}/inventory/{productId}/lots`; `POST …/lots/{lotId}/block`, `/unblock`, `/dispose` | Batches | `inventory.lot.block` and so on |

**List filters:** `search` (name or SKU, at most 100 characters), `shopId` (administrators only), `categoryId`, `stockStatus` (several
allowed), `sort` (`name`, `sku`, `available`, `-updatedAt`). `NotConfigured` products are included. The low-stock report is this list
with `stockStatus=shortage,out_of_stock,low_stock&sort=available`.

**Movement filters:** `type` (several), `from`, `to`, and `includeReservations` (default `false`: without `reserved` and `released`, which cannot be
chosen as `type` then either; `dispatched` is always included). Newest first. Customers are never named ([28-B](28-stage-b-reservation-design.md) §21).

### 10.3 Requests and responses

| Request | Fields and validation |
|---|---|
| `OpeningStockRequest` | `unit` `piece` or `pack`, required; `quantity` 0–1,000,000; `lowStockThreshold?` ≥ 0; `note?` |
| `ReceiptRequest` | `quantity` 1–1,000,000; `referenceNumber?` ≤ 100; `note?` ≤ 500; `lot?` (`lotNumber`, `expiryDate?`, `expiryKind?`, `manufacturedOn?`), required for tracked products and refused for others |
| `AdjustmentRequest` | `quantityChange` ≠ 0, between −1,000,000 and 1,000,000; `reason`, which must fit the direction; `note?` (§6.3); `lotId?`; `acceptShortage?` |
| `WriteOffRequest` | `type` `damage` or `wastage`; `quantity` ≥ 1; `reason`; `note?`; `lotId?`; `acceptShortage?` |
| `StockCountRequest` | `countedQuantity` ≥ 0, without quarantined units; `note?`; `lotId?`; `acceptShortage?` |
| `SettingsRequest` | `lowStockThreshold?`; `unit?`, only before the second movement and the first count (T17); from step 7 `trackingMode?` and `lots?` |
| `ShortageDecisionRequest` | `decision` `await_restock` or `reassign`; `targetOrderId?` (required for `reassign`); `note` |
| `ReturnRequest` | `orderId`; `quantity`, at most what was dispatched and not yet returned; `sellable` true or false; `reason`; `note?`; `lotId?` |

**All quantities are JSON integers (B8).** `2.5` is refused with `400 inventory_invalid` and a message for the field: "Enter a
whole number of pieces or packs." Today the APIs answer a number that does not fit the type with ASP.NET's general `400`, which has
no `code` [Fact]. The new endpoints must translate this error. A result of more than 1,000,000 units on hand is refused as well.

Fields, endpoints and portal parts for reservations, shortages and returns appear only with step 9; those for batches with step 7.

`acceptShortage` is the number of reserved units the person has agreed to mark as missing, as shown in the preview (default 0).
If the real number is higher, the answer is `409 shortage_confirmation_required` with the affected orders, and nothing is saved.

**Answer of a stock change [approved on 2026-12-16 for part 3B; implemented for all five operations, §19.4–§19.8].** The five operations return only facts that were recorded
with the change. A repeated request therefore gets the same answer as the first, also after later changes:

| Returned | From |
|---|---|
| `productId`, `shopId` | Movement or count |
| `onHand`, `reserved`, `available` after the operation | Movement, or count if there was no difference |
| `version`, `updatedAtUtc` after the operation | Time of the movement, or `ResultVersionUtc` of the count |
| `movements`: id, number, type, reason, quantities before and after, change, reference number, note, actor | Movement |
| `count` (stock count only): id, expected and counted quantity, note | Count |
| `lowStockThreshold`, **opening stock only** | The request. Its fingerprint contains the threshold, so a repeated request has the same one |

- **Not returned**, because it can change later: low-stock threshold (except above), stock status, product name, SKU, shop name and unit (§19.2).
  The client reads them from `GET {scope}/inventory/{productId}`.
- Whether an answer is a repetition does not change its body.
- **The answer itself is not stored**, neither as JSON nor in extra columns. The movement or count, with its request key and fingerprint, is
  the stored result (T12 stays as it is). A stored copy would keep names and the format of the API in a ledger that can never be changed.
- `actorName` is not part of this answer. The movement history supplies it, for administrators only.

`GET {scope}/inventory/{productId}` returns the full, current `InventoryItemDto`. Example of a change:

```http
POST /api/v1/partner/shops/{shopId}/inventory/{productId}/receipts
Idempotency-Key: 5f0c…

{ "quantity": 50, "referenceNumber": "INV-20261216-001", "note": "Diwali restock" }
```

```json
{
  "productId": "…", "shopId": "…",
  "onHand": 62, "reserved": 5, "available": 57,
  "updatedAtUtc": "2026-12-16T10:15:00.123456+00:00", "version": "v1-…",
  "movements": [
    { "id": "…", "number": 14, "type": "receipt", "onHandBefore": 12, "onHandDelta": 50, "onHandAfter": 62,
      "reservedDelta": 0, "reservedAfter": 5, "actor": "partner", "referenceNumber": "INV-20261216-001" }
  ]
}
```

`InventoryItemDto`, the answer of the `GET`:

```json
{
  "productId": "…", "productName": "Brass Diya Set", "sku": "DIY-BR-001",
  "shopId": "…", "shopName": "Dharma Samagri Store",
  "onHand": 62, "reserved": 5, "available": 57, "shortage": 0,
  "unit": "pack", "stockStatus": "in_stock", "lowStockThreshold": 10, "trackingMode": "none",
  "updatedAtUtc": "2026-12-16T10:15:00.123456+00:00", "version": "v1-…"
}
```

For a `NotConfigured` product, `unit` and all quantities are `null`, not 0.

| Other DTO | Content |
|---|---|
| `InventorySummaryDto` | Number of products per status, open shortage cases, confirmed orders waiting too long |
| `MovementDto` | As above, plus reason, note, lot, order number, time. `actor` is `admin`, `partner`, `customer` or `system`. `actorName` is filled for administrators only |
| `ReservationDto` | Order id and number, order status, quantity held, deadline, missing units. No customer data |
| `ShortageCaseDto` | Product, order, missing units, status, decision, possible target orders |

### 10.4 Order endpoints

| Method and path | Request | Audit action |
|---|---|---|
| `GET {scope}/orders` | Filters: `status`, `paymentMethod`, `needsDecision`, `search` (order number), `from`, `to`; `shopId` for administrators | – |
| `GET {scope}/orders/{orderId}` | – | – |
| `POST {scope}/orders/{orderId}/confirm` | – | `order.confirm` |
| `POST {scope}/orders/{orderId}/start-processing`, `/ready` | – | `order.process`, `order.ready` |
| `POST {scope}/orders/{orderId}/dispatch` | `lots?`: list of `productId`, `lotId`, `quantity`. Default: first expiry first | `order.dispatch` |
| `POST {scope}/orders/{orderId}/deliver` | – (§20.8). **[Future]** `cashCollected`, must be `true` for COD | `order.deliver` |
| `POST {scope}/orders/{orderId}/delivery-failed` (**[Future]**, not built) | `reason`: `delivery_refused` or `delivery_failed`; `note?` | `order.delivery_failed` |
| `POST {scope}/orders/{orderId}/cancel` | `reason`: `customer_request`, `out_of_stock`, `address_not_served`, `suspected_abuse` or `other`; `note?`, required for `other` | `order.cancel` |
| `POST /api/v1/orders/{orderId}/cancel` (customer API) | – | None; the status history records it |

Responses return the order with items, status, payment method and status, deadline, `needsDecision` and `version`.

**State on 2026-12-21 (Admin Orders phase 1, awaiting review):** the two `GET` endpoints exist, and `GET {scope}/orders/summary` with counts per status. The
filters `paymentMethod` and `needsDecision` do not exist yet: there is no payment. Details show the customer's name, full phone number and delivery address to
administrators and to the owner of the shop; lists never do (approved 2026-12-21). Contract: [05-api-contract](05-api-contract.md), "Staff order reads".

**A repeated action is harmless.** If the order is already in the requested state, the answer is `200` with the current order. This is
checked **before** `If-Match`. Otherwise a retry after a timeout would fail with `412`, although the first attempt had succeeded.

### 10.5 Error codes

| Status and code | When |
|---|---|
| `400 inventory_invalid`, `400 inventory_query_invalid`, `400 order_invalid` | Invalid fields or filters |
| `400 idempotency_key_invalid` | Missing, or not 1–100 visible ASCII characters without spaces and commas (§13.2) |
| `404 shop_not_found`, `product_not_found`, `order_not_found`, `shortage_not_found` | Unknown, or belongs to another owner |
| `409 inventory_not_configured`, `inventory_already_configured` | Wrong starting state |
| `409 unit_fixed` | The unit can no longer be changed (§3.1) |
| `409 quantity_exceeds_stock` | More units than on hand − shortage |
| `409 shortage_confirmation_required` | Reserved units are affected and this was not confirmed |
| `409 shortage_unresolved`, `shortage_resolved` | The order has an open case; the case is already closed |
| `409 shortage_target_invalid` | The chosen order is dispatched, cancelled or holds too few units |
| `409 shop_inactive` | Confirmation in an inactive shop (B9) |
| `409 lot_mismatch`, `lot_not_usable` | Batch data contradict each other; the batch is expired, blocked or too small |
| `409 order_state_conflict` | This action is not possible in the current status |
| `409 order_expired` | Confirmed after the deadline. The order is now cancelled |
| `409 reservation_missing` | Dispatch of an order that never reserved stock (§14.4) |
| `409 idempotency_conflict` | Same key, different content |
| `409 inventory_busy` | Still locked after three attempts. Temporary. The client repeats the request **with the same key**; a new key could apply the change twice (§19.2) |
| `503 inventory_outcome_unknown` | The database did not confirm whether the change was saved (§19.2). The client repeats the request with the same key |
| `412 version_mismatch`, `428 precondition_required` | As for products and shops |
| `422 insufficient_stock`, `product_unavailable` (cart) | Not enough stock; not configured or not for sale |
| `409 insufficient_stock` (checkout) | Not enough stock, with a list of products and available quantities |

## 11. Admin Portal workflows

| Screen | Who | Content |
|---|---|---|
| **Inventory** (`/inventory`) | Administrators | Cards per status that filter the list. Table: product and SKU, shop, unit, on hand, reserved, available, status, last change, actions |
| **My shop inventory** (`/my-shop/inventory`) | Partners | The same view for the own shop, with the existing shop selector |
| **Details drawer** | Both | Quantities, settings, reservations, history, batches if tracked |
| **Shortages** (tab on the inventory page) | Both | Open cases with the possible decisions |
| **Orders**, **My shop orders** | Both | Replace the two existing placeholder pages. Queue by status, with markers for "expires soon" and "decision needed" |
| **Dashboard** | Both | Cards "Low stock" and "Orders to confirm", linking to the filtered lists |

| Workflow | Steps |
|---|---|
| Set up inventory | Filter "Not configured" → **Set opening stock** → unit (piece or pack), quantity, optional threshold → confirm |
| Receive goods | **Receive stock** → quantity, bill number, batch if tracked → the dialog shows "12 → 62" → save |
| Daily update of fresh goods | **Quick entry** → filter by category → received, damaged and wasted per product → save. Each line shows its own result |
| Damage or wastage | **Write off** → reason and quantity → if orders are affected, they are listed and must be confirmed → save |
| Stock count | **Count stock** → counted number → the difference is shown → save. If stock changed in between, the existing conflict message offers a reload |
| Change in a partner's shop | Like above, with a notice that the owner will see the change, and a required note |
| Resolve a shortage | Open the case → cancel the order, wait, or choose another order |
| Handle an order | Confirm → start processing → mark ready → **Dispatch** (summary and batches) → **Mark as Delivered** with a confirmation (§20.8; **[Future]** COD: "Cash collected") |

Consistency:
- Reuse `DataTable`, `SearchFilterBar`, `ActionMenu`, `FormDialog`, `ConfirmDialog`, `StatCard` and `StateViews`, and one shared view for
  both roles, as `ProductCatalogView` does.
- The portal must keep the same `Idempotency-Key` when a failed request is repeated, and create a new one after success or after an
  edit. The mobile app already does this for orders. This includes `409 inventory_busy`, `503 inventory_outcome_unknown`, `500` and no
  answer at all: in each of these cases an earlier request with the key may have been saved.
- The shop filter must search on the server. Today's filter lists only the first 100 shops (G4b in [27](27-shop-management.md) §9.5).

**Part 5.1 as implemented (2026-12-18, read-only, awaiting review).** The details drawer exists for both roles. It opens from the **Stock**
action of a product row in `ProductCatalogView` (Products and My shop products), with the tabs *Overview* and *Movement history*. It uses
only `GET {scope}/inventory/{productId}` and `…/movements`. The inventory list (`/inventory`), the forms for the five changes, the settings,
reservations, shortages and batches are not built. Code: `admin/src/features/inventory/`.

**Step B5 (2026-12-19, awaiting review).** The *Movement history* tab also shows the movements of orders: dispatches always, reserved and released units with the
switch **Show reservations**, off at first ([28-B](28-stage-b-reservation-design.md) §21.4).

## 12. Authorization

| Action | Administrator | Partner, own shop | Partner, other shop | Customer |
|---|---|---|---|---|
| View stock, history, reservations | All shops | Yes | `404` | No |
| Opening stock, receipt, adjustment, write-off, count, threshold | All shops, reason and note as in §6.3 | Yes | `404`, recorded as `Denied` | No |
| Loosen batch tracking, set the category minimum | Yes | No | No | No |
| Decide on a shortage | All shops | Yes | `404`, `Denied` | No |
| Confirm, process, dispatch, deliver, cancel | All shops | Yes | `404`, `Denied` | Cancel their own order only (B4) |
| Reserve, release, deduct | Only through orders, never directly | Same | – | Only by ordering or cancelling |

- The existing policies apply: account, session and role are read again on every request.
- **The shop comes from the route and is compared with the signed-in owner.** The product or order must belong to that shop. Ids in a
  request body are never trusted.
- **Ownership is checked inside the transaction, with a shared lock on the shop row.** Today's product check runs before the
  transaction. With the lock, a former owner cannot change stock after a transfer has been saved.
- Dharma-operated shops have no owner, so only administrators manage them.
- In an inactive shop, the owner can manage stock and can finish or cancel confirmed orders. New confirmations are refused (B9).
- **Visible to the owner (D5):** every movement, with "Dharma administrator" as the actor, the reason and the note. The administrator's
  identity is recorded in the ledger and the audit trail and shown only to administrators.
- After an ownership transfer, inventory and history stay with the shop.

**[Future]** An inventory-manager role. A role for all shops would be too broad, and a role per shop needs shop memberships, which do not
exist.

## 13. Idempotency and concurrency

### 13.1 Principles

1. **MySQL decides.** Redis may reduce collisions, but no rule depends on it. No timer or memory of a process is needed for correctness.
2. **One transaction** contains the balance, ledger, reservation, order and audit changes. Either all are saved or none.
3. **Lock first, then read and decide, with the isolation level `READ COMMITTED`** for all transactions in this section. With MySQL's
   default, `REPEATABLE READ`, ordinary reads after the lock could still return old reservations, cases or batches, and range locks would
   also block neighbouring products. `ITransactionBoundary` has an overload with `TransactionSettings` for this (part 3A). Existing callers
   are unchanged. The inventory row must not be loaded earlier in the same `DbContext`, because EF Core keeps values it has already loaded.
4. **Always lock in the same order:** cart, shop (shared), order, then inventory rows by `ProductId`. Lock inventory rows one at a time
   by primary key. This prevents most deadlocks. **It applies to every operation, including expiry and customer cancellation.**
   - Reason: inserting a row also locks the rows that its foreign keys refer to. A movement locks its shop and, if it has one, its order.
     These must already be locked.
   - `ShortageSettled` therefore has no `OrderId`. A receipt may close cases of orders that it has not locked; the case provides the link.
   - Reservations, cases and batches are changed only while the product's inventory row is locked. They need no locks of their own.
5. **Write the balance once per operation,** with its final values. Otherwise intermediate values could violate a constraint.
6. **Retry** deadlocks and lock timeouts up to three times, with a fresh context, then answer `409 inventory_busy`. After a lock
   timeout MySQL undoes only the last statement, so the transaction must be rolled back explicitly. The answer asks for the same key.
7. **Wait briefly.** A lock timeout of about 5 seconds for these operations, instead of MySQL's default of 50.

**Why a row lock?** The alternatives would also be safe:

| Option | Assessment |
|---|---|
| Conditional update: `UPDATE … SET Reserved = Reserved + n WHERE OnHand − Reserved >= n` | Correct and fast for the balance alone. The ledger also needs the numbers before and after, and the shortage rules need several values. The row would have to be read again anyway |
| Version check | Two customers who buy different units of a popular product would collide, and one would be refused for no reason |
| **Row lock, then check** | **Recommended.** Same guarantee, one simple pattern for every operation. The `CHECK` constraints stop a faulty program as a second line of defence |

**Approved on 2026-12-16 (T4).** [17](17-approved-v1-decisions.md) and the documents that repeated its earlier, version-based
wording were corrected. `ETag` and `If-Match` (§10.1) stay: they protect a person's form, not the stock, and are compared
while the row is locked.

### 13.2 Duplicate requests

| Case | Protection |
|---|---|
| Duplicate receipt, adjustment or other staff change | `Idempotency-Key` is stored as `RequestKey` and checked after the row is locked. Same key and content: the first result is returned. Different content: `409`. The unique index is the final guard |
| API timeout, then retry | The same mechanism. The client repeats the request with the same key. **The key is checked before `If-Match`,** otherwise a repeated stock count would fail with `412` |
| Repeated stock count, with or without a difference | The key is looked up in `inventory_stock_counts`, never in the ledger. The first result is returned, also after later movements. Nothing is written again |
| Second opening stock | Primary key: one inventory record per product. A retry with the same key returns the first result; any other attempt gets `409 inventory_already_configured` |
| Duplicate checkout | Existing record per customer and key, **checked again after the cart row is locked** |
| Duplicate confirm, cancel or dispatch | Order status under the order's lock. Already done: `200`, no change. Stock movements also use fixed keys such as `order:{id}:dispatch` |
| Repeated payment callback [Future] | Unique provider event id, then the order status under lock |

**Request key (T12).** Stored is `client:` followed by the SHA-256 of the user id, the operation and the client's `Idempotency-Key`, as 64
lower-case hexadecimal digits.
- The client's key has 1–100 visible ASCII characters, without spaces and commas, and is compared exactly.
- **The user's role is not part of it.** A retry through the other route (administrator or shop owner) is still the same request.
- The product is not part of it either; the unique index adds it. The same key used for two products is two independent requests.
- Another user, or another operation, with the same key is an independent request. Nobody can receive another person's result this way.
- Access is checked before the key is looked up. A former owner gets `404`, not an old result.

**Request fingerprint (T12).** SHA-256 of the operation, the shop, the product and the fields the person submitted. It tells whether a repeated
key came with the same request; if not, the answer is `409 idempotency_conflict` and nothing changes.
- Text is trimmed, and blank text counts as absent. Absent fields are left out, so a field added later does not change older fingerprints.
- `If-Match` is not part of it: a retry may carry a newer version.

**Both calculations are permanent contracts.** The stored values live as long as the ledger. A change in the calculation, or a renamed field or
operation code, would make old requests look new.

### 13.3 Transactions

**Checkout**
```text
BEGIN
  lock the customer's cart row                     -- replaces reliance on the Redis lock (G10)
  look up the idempotency key again                -- a waiting duplicate returns the first order
  lock the shop row (shared)
  existing checks: cart, shop, prices, address
  insert order (Pending, COD, deadline), items, address, history, idempotency record
  for each product, sorted by ProductId: lock its inventory row
  any line not configured or too little available → ROLLBACK, report all short lines
  update balances; insert reservations and Reserved movements
  empty the cart
COMMIT
```

Two customers want the last unit: the second waits for the lock, then reads the new balance and is refused.

From step 9, adding, changing and removing cart items also lock the cart row first. A cart can then not change during its checkout.

**Confirm, cancel, dispatch, expire**
```text
BEGIN
  lock the shop row (shared), then the order row
  already in the target state → return the order, no change
  wrong state, or wrong version → refuse
  lock the inventory rows, sorted by ProductId
  confirm:  deadline passed → cancel and release instead, COMMIT, then answer 409 order_expired
            open shortage case → refuse; otherwise clear the deadline
  cancel, expire:  release what is still held; settle open shortages (§8.4)
  dispatch: open case, missing reservation or unusable batch → refuse; otherwise on hand − n, reserved − n
  save status, history, movements, audit record
COMMIT
```

### 13.4 Races

| Race | Result |
|---|---|
| Many customers, one unit | Exactly one order |
| Expiry and confirmation | Both lock the order first. The deadline decides (§7.4) |
| Cancellation and dispatch | The first one wins. The other finds a status that does not allow it: `409` or `412` |
| Two dispatches | One deducts. The other answers `200` without a change |
| Damage and reservation, dispatch or confirmation | §8.5 |
| Receipt and checkout | One waits for the other. Both are applied |
| Ownership transfer and stock change | The shop row decides. After the transfer, the former owner gets `404` |

### 13.5 Where the code belongs

| Part | Location |
|---|---|
| Quantity and shortage rules, without database access | `PoojaSamagri/Domain` |
| Staff commands and queries | `PoojaSamagri/Application` |
| `IOrderInventory` with `ReserveAsync`, `ReleaseAsync`, `DispatchAsync` and a check before confirmation | Contract in `Dharma.Shared`, implemented by Pooja Samagri, used by Order. It refuses to run without an open transaction |
| Order actions | `Order/Application` |
| Tables and locking | `Dharma.Infrastructure/Persistence` |

### 13.6 Required tests on MySQL

Only on the isolated test database, never on the development database:
- every race in §8.5 and §13.4, and every duplicate in §13.2, including simultaneous duplicates;
- two carts with the same products in opposite order: no deadlock reaches the customer;
- a failure after the reservation: nothing is saved;
- after a random mix of operations, the rules in §5.5 still hold;
- each `CHECK` constraint refuses a wrong row written with plain SQL;
- fractional quantities are refused at every endpoint, and nothing is saved;
- another partner's shop: `404`, nothing changed, `Denied` recorded;
- the runtime database user cannot change or delete a movement or a stock count;
- a count cannot be linked to a movement of another product or shop; and the operation refuses a wrong shop when there is **no** difference,
  which the database accepts (§6.5).

## 14. Migration strategy

### 14.1 Overview

| Migration | Step | Content | Effect on existing rows |
|---|---|---|---|
| **M1** | 1 | `inventory_items`, `inventory_movements` | None |
| **M1b** | 2 | `inventory_stock_counts`; unique key `(Id, ProductId, ShopId)` on `inventory_movements` | None |
| **M2** | 6 | `orders.PaymentMethod`, `PaymentStatus`; index `(Status, CreatedAtUtc)` | Both columns are null for existing orders |
| **M3** | 7 | `inventory_lots`; `TrackingMode`, `LotId`, `QuarantinedDelta`; `product_categories.MinimumTrackingMode` | Default `None` |
| **M4** | 8 | `inventory_reservations`, `inventory_shortage_cases`; shortage columns and rules; `OrderId` in the ledger; `orders.ReservationExpiresAtUtc` and its index; replaces the reserved-quantity limits of `inventory_stock_counts` (§6.5) | Null or 0. Existing orders have no deadline, so the worker ignores them |

M1 to M3 only add. M4 also replaces one check constraint. None of them inserts stock or changes an existing value.

M1b is called that because M2 to M4 were already planned under their numbers. It is a separate migration, since M1 had been committed and rehearsed
before step 2 was designed.

| Migration | Name in the code | State (2026-12-16) |
|---|---|---|
| M1 | `20261216070847_AddInventoryItemsAndMovements` | Committed. Not applied to the development database |
| M1b | `20261216144726_AddInventoryStockCounts` | Written, tested, and rehearsed together with M1 on a restored development backup; not committed. Not applied to the development database |
| M2–M4 | – | Not written |

The numbers assume the order in §15. If step 7 is postponed, M3 runs after M4. The `LotId` column of the shortage cases then belongs to M3,
because `inventory_lots` does not exist before.

### 14.2 The first migration (M1)

| Aspect | M1 |
|---|---|
| **New tables** | `inventory_items` (§5.1) and `inventory_movements` (§6.1), without the parts marked M3 and M4 |
| **Relationships** | `inventory_items.ProductId` → `products`; `inventory_movements.ProductId` → `inventory_items`; `inventory_movements.ShopId` → `pooja_shops`. All `RESTRICT` |
| **Quantities** | Every quantity column is `int`. No decimal columns. `Unit` is required and has no default, so it must be chosen for each product (B8) |
| **Constraints** | `0 ≤ reserved ≤ on hand` in both tables; `Unit` only `Piece` or `Pack`; before + change = after; threshold ≥ 0; no empty movements |
| **Indexes** | Unique `(ProductId, MovementNumber)`; unique `(ProductId, RequestKey, RequestLine)`; `(ShopId, OccurredAtUtc)` |
| **Existing tables** | **Not changed** |
| **Locks** | Creating the foreign keys needs a brief lock on `products` and `pooja_shops`, and waits for transactions that are using them. Run it at a quiet time |
| **Existing products** | No rows are created, so every product is `NotConfigured`. Nothing has to be guessed or filled in |
| **Why it is safe** | No existing code reads or writes these tables. Customers, checkout and portal behave exactly as before |
| **Why not smaller** | A balance without its ledger would allow changes that nobody can explain |

`ReservedQuantity` is already included, so that the approved formula and its constraint hold from the first row. It stays 0 until step 9.

**The second migration (M1b)** creates one empty table and adds one unique key to the ledger. No row, column or existing key changes, and no
existing row can violate the new key, because it starts with the primary key. Down drops the table and the key. Both inventory migrations are
pending on the development database and would be applied together.

### 14.3 Backup, rollback and procedure

1. Take a backup and **test restoring it**. MySQL commits each schema change immediately, so a migration that fails halfway is not undone.
2. Run the migration on a copy of the data first: forwards, backwards and forwards again.
3. Apply it only after separate approval, as for the shop migration. Then run the updated `runtime-user-grants.sql`.

**Limits of a rollback**

| Migration | Can be rolled back without loss | Afterwards |
|---|---|---|
| M1 | Until the first opening stock is entered | Dropping the tables deletes the stock history. Correct forwards instead |
| M1b | Until the first stock count is saved | The counts and their request keys would be lost, and a repeated request would be applied again |
| M2 | Until the first COD order | The payment method would be lost |
| M3 | Until the first batch is recorded | Traceability would be lost |
| M4 | Until checkout reserves stock (step 9) | Open orders would lose their reservations |

**Warning:** `Dharma.Api` applies pending migrations when it starts in Development. Do not start it from a branch with a new migration
before that migration is approved.

### 14.4 Going live with stock checks (step 9)

Until step 9, products can be ordered exactly as today, without a stock check. D1 and D4 are therefore fulfilled only from step 9. **The
shop should not be opened to real customers before that.**

1. Every product that is to be sold has opening stock. The remaining "Not configured" list has been reviewed.
2. No open order without a reservation is left. They are cancelled or completed (B10). No reservation is invented for them. If one is
   overlooked, its dispatch is refused with `reservation_missing`.
3. Shops make a final count **while selling is paused** (see below), because orders completed before this point did not reduce the stock.
4. Products that need batch or expiry tracking according to the legal review have it (L1).

**Deployment.** An old API version that is still running would sell without reserving. Selling is therefore paused by deactivating the shops,
both APIs are updated, and the shops are activated again. After step 9, going back to an older version needs the same pause. The check in
§5.5 must show no differences before selling starts.

Opening stock is never created automatically, not by the development seeder either (28-C, decision C8). A new development catalogue cannot be
ordered until staff have entered its stock; tests enter their own.

## 15. Implementation phases

Each step is approved, tested and reviewed separately.

**Status (2026-12-16):** step 1 is accepted. Step 2 is in progress: parts 1, 2, 3A, 3B.1 and 3B.2 are accepted, part 3B.3 (adjustments and write-offs) awaits its review, the stock count and
the endpoints are not started (§19.1). Steps 3–10 are not started. Neither M1 nor M1b is applied to the development database.

| Step | Content | Migration | Visible effect |
|---|---|---|---|
| **1** | Quantity rules, M1, ledger protection, database grants | M1 | None |
| **2** | Opening stock, receipt, adjustment, write-off, count; audit; ownership; duplicate protection. Error translation and retry (G4, G5). The five `POST` endpoints, product details and movement history (§19.1) | M1b | API |
| **3** | The other inventory endpoints: list, low stock, summary, settings (threshold, unit correction), count history | – | API |
| **4** | Portal: inventory pages, quick entry, history, low stock. **Shops can start entering stock** | – | Portal |
| **5** | Cart defect (§2.4). Independent, may be done at any time | – | Customers can change shops |
| **6** | Order actions with COD, saved and audited, **still without stock effect**. Order pages in the portal (G1, G2, G9, G11) | M2 | Orders can be processed |
| **7** | Batch and expiry tracking | M3 | Portal |
| **8** | Reservation, release, deduction, expiry worker, daily batch job, shortage workflow, returns, and the check of balance against ledger. Complete and tested, **but not yet connected** to checkout or to the order actions | M4 | None |
| **9** | **Go-live:** checkout, order actions, cart and catalogue are connected to the stock **in one release**; limits (G7, G8, G10, G12) | – | Overselling ends |
| **10** | Full regression, security check, documentation | – | – |

**Why this order**
- Steps 1–4 are useful alone and carry no risk for customers. They also give the shops time to count.
- Step 8 comes before step 9, so that no reservation can exist that nothing is able to release.
- Steps 8 and 9 are separated by connection, not only by checkout. If dispatch already required a reservation in step 8, no order could
  be dispatched until step 9.
- Returns are part of step 8, because refused COD parcels can come back from the first day.
- Step 7 may move behind step 9 **only if** the legal review shows that no product sold at launch needs it. Products that do need it stay
  `NotConfigured` until then, so they cannot be bought.

**[Future], outside this phase:** online payment and refunds, partial dispatch, substitutions, purchase prices and stock value, suppliers and
purchase orders, several storage locations per shop, barcodes, kits that consume the stock of their components, file import, notifications.

## 16. Risks and open questions

### 16.1 Risks

| Risk | Handling |
|---|---|
| Stock is blocked forever | Expiry before reservation (step order); list of old confirmed orders |
| Unpaid COD orders are used to block stock | 24-hour limit, confirmation by the shop, limits per customer (B3) |
| Customers do not learn that their order has expired or is short | There are no notifications yet. Until then, the order history shows it, and staff must call. Important for COD |
| Products disappear from sale at go-live because nobody configured them | Review of the "Not configured" list (§14.4) |
| Shops do not keep their stock current | Quick entry and counts. Accuracy remains the shop's responsibility |
| The shortage workflow is the most complex part | Rules without database access, constraints, and random-order tests (§13.6) |
| A very popular product slows down checkout, because orders for it wait for each other | The lock is held only during the last part of checkout. Measure before changing anything |
| Every request opens an additional connection to detect the MySQL version (TD-1) | Already known. Fix before load tests |
| The ledger grows by about three rows per order line | Acceptable. Plan archiving together with the audit trail |

### 16.2 Open business questions

B8 (whole pieces or packs) was approved on 2026-12-16 and is now in §1. The other numbers are unchanged. **None of these questions
blocks steps 1–5.**

| # | Question | Recommendation | Needed before step |
|---|---|---|---|
| **B1** | Who may cancel an order after confirmation: only staff, or also the customer? | Only staff | 6 |
| **B2** | How should customers learn about confirmation, expiry and shortages? | Phone call at first, then a notification phase | 9 |
| **B3** | Limits per product in a cart, for unconfirmed orders per customer, and for the COD amount? | Start with 20 units and 2 unconfirmed orders. The amount needs a business decision | 9 |
| **B4** | May a customer cancel an unconfirmed order in the app? | Yes | 6 |
| **B5** | After how many days is an undispatched confirmed order reported? | 3 days | 6 |
| **B6** | Are paused products (`IsAvailable = false`) and products without configured inventory shown as "Out of Stock" or hidden? D4 covers only sold-out products | Hide paused products as today. Show unconfigured ones as "Out of Stock" | 9 |
| **B7** | May a shop replace a missing product or deliver fewer units with the customer's consent? | Not in the first version | 8 |
| **B9** | What happens to unconfirmed orders when a shop is deactivated? | Confirmation is refused. They are cancelled or expire | 6 |
| **B10** | What happens to the 4 old `Pending` development orders? | Cancel them with the new order action | 9 |
| **B11** | May returned food, flowers or personal-care products be sold again? | No, until L5 is answered | 9 |

### 16.3 Legal questions to be verified

**This section is not legal advice and makes no statement that the design complies with any law.** The sources were found by a web search on
2026-12-16. Only search summaries were read, not the full legal texts. A qualified person must check the current texts against the actual
catalogue before production.

| # | Question | Starting point for the check |
|---|---|---|
| **L1** | Which products in the actual catalogue count as food, cosmetics or another regulated category, and which of them need batch or expiry records? Examples to check: ghee, honey, prasad, kumkum, sandalwood paste, camphor, incense. Kits may combine several categories | Needs the real product list. The 5 development products are not a basis |
| **L2** | Does a minimum remaining shelf life at delivery apply to food? Summaries mention 30 % or 45 days, and describe it partly as a recommendation | [FSSAI advisory, December 2024](https://fssai.gov.in/upload/advisories/2024/12/674efa161d756Adobe%20Scan%203%20Dec%202024.pdf) |
| **L3** | How are "best before", "use before" and "expiry" to be interpreted, especially if only month and year are printed? A change for cosmetics in 2025 is reported but was not verified | [Cosmetics Rules, 2020 (CDSCO)](https://cdsco.gov.in/opencms/resources/UploadCDSCOWeb/2022/cos_rules/Cosmetics%20Rules%202020.pdf) |
| **L4** | Which details must the app show for packaged goods, and do they include dates that depend on the batch? | [Packaged Commodities Rules, 2011, consolidated 2026](https://www.khaitanco.com/sites/default/files/2026-03/Legal%20Metrology%20%28Packaged%20Commodities%29%20Rules%202011.pdf), [report on date display](https://www.business-standard.com/industry/news/fssai-says-expiry-date-display-on-e-commerce-platforms-under-dca-rules-126062300948_1.html) |
| **L5** | Which duties apply to cancellation, returns and refunds, and do they differ between Dharma's own shops and partner shops? | [Consumer Protection (E-Commerce) Rules, 2020](https://taxguru.in/wp-content/uploads/2020/07/Consumer-Protection-E-Commerce-Rules-2020.pdf) |
| **L6** | Do Dharma or the partner shops need licences or registrations for certain products, and must these be displayed? | Same FSSAI advisory |
| **L7** | How long must stock, batch and recall records be kept? This affects later archiving | Depends on L1 |

**L1 is needed before step 7, L2 and L3 before batch tracking is used, and all of them before production.**

### 16.4 Other documents that need correction

Still to be changed:

| Document | Correction |
|---|---|
| [17](17-approved-v1-decisions.md) | Add COD. (The concurrency wording was corrected on 2026-12-16, T4) |
| [04](04-database-design.md) | `inventory_items` covers products only, not menu items. The expiry time is on the order, not on each reservation |
| [24](24-ecommerce-admin-gap-analysis.md) | §1.1, §10 and §11 still name Pandit and Booking as the next areas. D3, and the COD part of D4, are now answered |
| [05](05-api-contract.md) | Add the endpoints once they are approved |
| [AI_PROJECT_STATUS.md](../AI_PROJECT_STATUS.md) | The admin scope entry names the old order of the areas |

## 17. Final decision table

| # | Subject | Decision | Status |
|---|---|---|---|
| D1 | Inventory quantity | Tracked for every purchasable product; existing products `NotConfigured` | **Approved** |
| D2 | Confirmation and duration | Shop owner or administrator; 24 hours unconfirmed; COD included | **Approved** |
| D3 | Deduction | At dispatch; available = on hand − reserved | **Approved** |
| D4 | Sold-out products | Visible as "Out of Stock"; the server refuses to sell them | **Approved** |
| D5 | Administrator adjustments | All shops; reason, record, audit, visible to the owner | **Approved** |
| D6 | Order operations | Confirmation, cancellation and dispatch in this phase | **Approved** |
| D7 | Damage to reserved stock | Shortage case and an authorized decision | **Approved** |
| B8 | Inventory unit | Whole pieces or packs, no fractions | **Approved** |
| T1 | Storage | Balance plus ledger that can only be added to, in one transaction. Counts are a separate append-only record; the ledger holds only real changes | **Approved** with step 2 (2026-12-16) |
| T2 | `NotConfigured` | No inventory row, instead of a row with a status | **Approved** with step 2 (2026-12-16) |
| T3 | Shop of the inventory | Taken from the product, no second column on the balance. Movements and counts keep a copy for their history | **Approved** with step 2 (2026-12-16) |
| T4 | Concurrency | Row locks with `READ COMMITTED`, one lock order, and `CHECK` constraints | **Approved** (2026-12-16) |
| T5 | Shortage | Own quantity and cases; free units cover it first, automatically | Technical, to approve |
| T6 | Affected orders | Unconfirmed first, then the newest; staff can choose differently | Technical, to approve |
| T7 | Batches | Optional mode per product, minimum per category, batch chosen at dispatch | Technical, to approve |
| T8 | Confirmation after the deadline | Refused, even if the worker has not run yet | Technical, to approve |
| T9 | Additional order actions | Processing, ready, deliver, delivery failed | Processing and ready: implemented (§20.1). Deliver: **Approved** and implemented (2026-12-21, §20.8). Delivery failed: open |
| T10 | Order status | No new status codes; payment method and status in separate columns | Technical, to approve |
| T11 | Whole orders only | Partial dispatch later | Technical, to approve |
| T12 | Duplicate protection | `Idempotency-Key` for stock changes, stored as a hash of user, operation and key, with a fingerprint of the request (§13.2) | **Approved** with step 2 (2026-12-16) |
| | | Order status for order actions | Technical, to approve with step 6 |
| T13 | Checkout lock | Cart row in MySQL, in addition to Redis | Technical, to approve |
| T14 | Expiry worker | Hosted service in the customer API | Technical, to approve |
| SB-D1 to SB-D5 | Phase 6, stage B | Immutable reservations, inactive shops, dispatch, stock history, append-only order history (§20.7) | **Approved** (2026-12-19) |
| M4a | Migration `AddInventoryReservations` | §20.7 | **Approved** (2026-12-19); step B1 implemented and accepted |
| T15 | First migration | M1: two new tables, nothing else | **Approved** with step 1 (2026-12-16) |
| T16 | Cart defect | Separate step: an empty cart takes the new product's shop | Approved; implemented in stage C7 (28-C §8.2) |
| T17 | Storage of the unit | On the inventory record, fixed from the second movement **or the first count** on | **Approved** with step 2 (2026-12-16) |
| B1–B7, B9–B11 | Business questions | §16.2. Needed before step 6, 8 or 9 | **Open** |
| L1–L7 | Legal questions | §16.3. L1 is needed before step 7, all before production | **Open** |

The tables of step 1 also follow T1 (balance plus ledger), T2 (no row = `NotConfigured`), T3 (no shop column on the balance) and
T17 (unit on the inventory record).

**Stop point: step 1 and parts 1, 2, 3A, 3B.1, 3B.2 and 3B.3 of step 2 are accepted. Part 3B.4 (physical stock counts, §19.8) awaits its review. Part 3B
is not complete until it is accepted, and the endpoints do not start before they have been explicitly approved.**

## 18. Step 1 as implemented (2026-12-16)

| Part | Where |
|---|---|
| Units, whole-number check, quantity ranges, field limits | `InventoryUnit`, `InventoryRules`, `InventoryMovement.cs` in `PoojaSamagri/Domain` |
| Tables | `InventoryRecords.cs`, `DharmaDbContext`, migration `20261216070847_AddInventoryItemsAndMovements` |
| Ledger protection | Append-only guard in `DharmaDbContext`; `RESTRICT` foreign keys; `scripts/db/runtime-user-grants.sql` |
| Tests | `InventoryRulesTests`, `LedgerProtectionTests`, `InventoryMigrationMySqlTests` |

Details that the design had left open:

- `RequestKey` is `varchar(120)` with the collation `utf8mb4_0900_bin`. With the default collation, two keys that differ only in case
  would count as the same request.
- `OnHandBefore >= 0` is checked too, because quantities are never negative (D3).
- `inventory_items` has no EF concurrency token (T4).
- `InventoryMovementType` has only the five staff types of step 2. Types are stored as text, so later ones need no migration.

**Limits of the ledger protection**

- The guard in `DharmaDbContext` does not see bulk updates (`ExecuteUpdate`, `ExecuteDelete`) or raw SQL. Only the database
  privileges stop those, and only for a runtime user to whom the grants procedure was applied.
- Accounts with more privileges (root, the migration account) can still change or drop the ledger. The local development user `dharma`
  has global privileges, so the ledger is not protected by the database there, and the procedure refuses that user.
- The procedure checks one account at the moment it is called. It does not see later grants, or views and routines in other
  databases that write to this one. The header of the script lists what it removes, refuses and retains.
- The database does not compare the balance with the ledger, the shop of a movement or count with the shop of its product, or the numbers
  of consecutive movements. That is the task of the operations in step 2 and the check in §5.5.

**Grants script (2026-12-16):** executed only on the isolated test server, by `RuntimeGrantsMySqlTests` and the two
`RuntimeDatabaseUser_…` tests; all pass. It was never run on the development database or in production.

- **Tested version:** MySQL 8.4.11 on Linux (image `mysql:8.4`), `lower_case_table_names = 0`, `partial_revokes` OFF and ON.
  Other versions, MariaDB and managed services are untested. Run `RuntimeGrantsMySqlTests` on the same version first.
- **One account per call:** the procedure handles only the `'user'@'host'` it is given. Call it for every host.
- **Run it again** after every migration (until then the application can read a new table but not write to it), after
  any change to the privileges or roles of the runtime user, and after changing `partial_revokes`. Reload the file first if it changed.
- **Partial application:** MySQL commits every `GRANT` and `REVOKE` at once. "Refused" and "Nothing changed" errors come before
  the first change; after any other error some changes may be missing. Treat the tables as unprotected until a call succeeds.
  Repeating it is safe.

## 19. Step 2: approved design and state (2026-12-16)

### 19.1 Scope and state

| Part | Content | State |
|---|---|---|
| 1 | Domain rules: calculation of the five operations, reasons, request key, fingerprint, unit rule (T17) | **Implemented**, accepted |
| 2 | `inventory_stock_counts` with its constraints, migration M1b, append-only guard, grants script | **Implemented**, accepted |
| 3A | Transaction, locks, retry, duplicate protection, unknown outcome and audit, shared by all five operations (§19.2) | **Implemented**, accepted |
| 3B.1 | Opening stock: application service and persistence, without an endpoint (§19.4) | **Implemented**, accepted |
| 3B.2 | Stock receipts: application service and persistence, without an endpoint (§19.5) | **Implemented**, accepted |
| 3B.3 | Stock adjustments (§19.6) and write-offs (§19.7): application service and persistence, without an endpoint | **Implemented**, accepted |
| 3B.4 | Physical stock count, with what §19.3 leaves to it: application service and persistence, without an endpoint (§19.8) | **Implemented**, accepted |
| 4 | The endpoints below, for administrators and partners (§19.9) | **Implemented and tested** (2026-12-18). Not accepted yet |

Approved endpoints of step 2, for administrators and partners: the five `POST` operations (opening stock, receipt, adjustment, write-off, stock
count), `GET …/inventory/{productId}`, which supplies the version that a count sends in `If-Match`, and `GET …/inventory/{productId}/movements`.

| Implemented | Where |
|---|---|
| Calculation and refusals | `InventoryStock`, `InventoryReasons`, `InventoryRules` in `PoojaSamagri/Domain` |
| Request key and fingerprint | `InventoryRequestKey`, `InventoryRequestFingerprint` in `InventoryRequest.cs` |
| Table | `InventoryStockCountRecord`, `DharmaDbContext`, migration `20261216144726_AddInventoryStockCounts` |
| Protection | Guard in `DharmaDbContext`, `scripts/db/runtime-user-grants.sql` |
| Transaction (3A) | `InventoryTransactionRunner`, `InventoryCommand`, `InventoryTransaction` in `PoojaSamagri/Application/InventoryTransactions.cs`; `IInventoryStore` and `EfInventoryStore`; `TransactionSettings` overload of `ITransactionBoundary` |
| Tests | `InventoryStockTests`, `InventoryRequestTests`, `InventoryStockCountMySqlTests`, `RuntimeGrantsMySqlTests`, `AppendOnlyGuardTests`, `LedgerProtectionTests`; for 3A `InventoryTransactionRunnerTests`, `InventoryTransactionMySqlTests`, `InventoryStoreAccessTests` |

### 19.2 Transaction, retry and unknown outcome [approved, implemented in part 3A]

- Balance, movement, count record and success audit are saved together or not at all. If the success audit fails, everything is rolled back
  and the key stays free. Refusals are audited as `Denied` after the rollback.
- **A failed commit is not a rollback.** The outcome is unknown. The operation runs again with the same key, in a new transaction and a new
  `DbContext`, and takes the row lock. If the key is found, the first result is returned; if not, the operation is applied once. If the outcome
  cannot be established, the answer is `503 inventory_outcome_unknown`.
- Only deadlocks, lock timeouts, duplicate keys and unknown commits are repeated, with three attempts in total. Each attempt has its own
  dependency-injection scope.
- The commit is not cancelled when the client disconnects.
- The response of an operation does not contain the unit. The ledger does not store it and it may still be corrected, so a repeated request could
  otherwise get a different answer than the first. The product details contain it.

**Details that the design had left open, as implemented in part 3A:**

| Situation | Behaviour |
|---|---|
| Any error of the commit itself | Unknown, whatever the error says. Only looking up the key under the row lock settles it |
| Another error before that lookup, for example no connection or the shop has changed hands | Still unknown. A connection error uses up one of the three attempts; a refusal ends in `503` at once, because `404` would claim that nothing was saved |
| Key looked up and not found | The first commit saved nothing. From here on the normal answers apply again |
| Outcome stays unknown | No audit record, because both `Denied` and `Failed` say that nothing was changed. An error is logged with the stored request key |
| Still locked after three attempts | `409 inventory_busy`, audited as `Failed`. This call saved nothing, but **an earlier call with the same key may have**, and its answer may have been lost. The message therefore says nothing about what was saved: "This stock is being changed by someone else right now. Send the same request again with the same Idempotency-Key." |
| Duplicate key in all three attempts | A defect, not a race: the error is passed on and audited as `Failed` |
| Connection lost before the commit | Not repeated, because it is not on the approved list. Nothing was saved |
| Repeated request, same content | First result, no audit record. Other content: `409 idempotency_conflict`, audited as `Denied` |
| Time of a movement | Equal to the version it gives the inventory record, so a repeated request can return the same version |

### 19.3 What every operation must ensure [points 1–4 and 6 implemented in part 3A; `If-Match` and the rest in part 3B]

Part 3A also takes shop, product, person, time and key from the request and not from the operation, and links a count to its own movement.

**What an operation can record.** The runner calculates the change again with `InventoryStock`, from the locked balance, and refuses any
difference before anything is written. A refusal here is a programming error (`500`), not an answer for a client.

| Operation | Type | Direction | Reason |
|---|---|---|---|
| Opening stock | `OpeningStock` | + or 0 | None |
| Receipt | `Receipt` | + | None |
| Adjustment | `Adjustment` | + | `found`, `entry_error`, `other` |
| Adjustment | `Adjustment` | − | `lost`, `returned_to_supplier`, `entry_error`, `other` |
| Write-off | `Damage` | − | `damaged`, `broken`, `contaminated` |
| Write-off | `Wastage` | − | `wilted`, `spoiled`, `unsold_discarded` |
| Stock count | `Adjustment`, or no movement without a difference | + or − | `stock_count` |

**Stock changes only through the runner.** `IInventoryStore` is internal: only its implementation and two test projects can see it, and an
architecture test allows no other use, also inside its own project. The store itself saves a balance only with the movement that leads to it
(and a movement only with its balance), only for a shop and product locked in the same transaction, and only if the success audit is saved with
it. A count must fit its movement in product, shop and quantity, also without a difference.

**Left to part 3B** (done for all five operations, §19.4–§19.8):
- `If-Match`; calling `InventoryStock` and turning its refusals into answers.
- The quantity, reason and texts must be those of the fingerprint. The runner sees only the hash and cannot compare them.
- Required notes (§6.3), contact details in notes, and the length of notes and reference numbers. Too long a text is refused only by the database.
- An administrator's route names no shop (§10.1). The operation reads the product's shop first and puts it into the request. The runner checks
  it again in the transaction. No code moves a product to another shop; somebody who did so with SQL during an operation would not be noticed.

The database cannot check these points (§6.5). In one `READ COMMITTED` transaction, in this order:

1. Lock the shop row (shared), then check access.
2. Read the product and refuse it if it does not belong to that shop. **The shop of the movement and of the count is this shop**, also when the count
   finds no difference.
3. Lock the inventory row. It must not have been loaded before in the same `DbContext`.
4. Look up the request key and compare the fingerprint, then compare `If-Match`.
5. **Calculate once** (`InventoryStock.Count`), and create the movement and the count record from that one result: the same product, shop,
   quantities, person and time. The movement is an `Adjustment` with the reason `stock_count`. An id of a movement is never accepted from outside.
6. Save everything with one save and one commit.

Before anything is written:
- `ActorType` is `Admin` or `Partner`. `Customer` and `System` are refused for a staff operation.
- `ActorUserId` is not empty. The calculation of the request key already refuses an empty id; the record needs the same check.
- Notes are checked for contact details (§6.1). This belongs to the application layer, not to the domain rules of part 1.

### 19.4 Opening stock (part 3B.1) [implemented, tested and accepted on 2026-12-16]

`InventoryAdministrationService.OpenStockAsync` in `PoojaSamagri/Application/InventoryAdministration.cs`. It validates, decides and describes the
result; everything else is the runner of part 3A, which was not changed. Its endpoints are described in §19.9. There is no new table, column or migration.

| Subject | Behaviour |
|---|---|
| Fields | As in §10.3. All invalid fields are named in one `400 inventory_invalid`, before the database is used. A missing quantity is not 0. A fraction is refused, never rounded |
| Threshold | Whole number ≥ 0. Its only upper limit is the column's (2,147,483,647) |
| Note | Trimmed, at most 500 characters, no phone numbers or email addresses (the check of the shop deactivation text). Required when an administrator opens stock in a **partner's** shop (§6.3), which is decided under the shop lock. Otherwise optional |
| Reason, reference number | None (§6.2) |
| Headers | `Idempotency-Key` is required. **No `If-Match`:** there is no version before the first stock (§10.1). The answer contains the first one |
| Shop | Partner: the shop of the route. Administrator: read from the product before the transaction, and checked again in it |
| Already configured | `409 inventory_already_configured`, audited as `Denied`, also if the stock was opened with 0. Nothing is overwritten |
| Unit | Set once, with the inventory record. Correcting it (T17) belongs to the settings and is not implemented |
| Answer | §10.3. `lowStockThreshold` is the one of the request. The unit is not returned |

**No inventory record, so no row to lock.** Under `READ COMMITTED`, `FOR UPDATE` on a missing row locks nothing. Two requests can meet in two ways:

| Moment | What keeps them apart |
|---|---|
| The other request has inserted its record, but not committed | `FOR UPDATE` finds the uncommitted record and waits for its transaction. Only then is the key looked up. This also settles an unconfirmed commit of the first stock (§19.2) |
| Both have looked and found no record | The primary key of `inventory_items`. The later insert fails as a duplicate key, its whole transaction is rolled back, and the next attempt sees the saved record |

Either way the second request gets the first result (same key and content), `409 idempotency_conflict` (same key, other content) or
`409 inventory_already_configured` (other key). Unique `(ProductId, MovementNumber)` also allows only one movement with the number 1.

**Tests:** `OpeningStockTests` (rules and answer, without a database) and `OpeningStockMySqlTests` (both moments above forced for all three cases, a
receipt during an uncommitted opening, rollback, deadlock, lost and unconfirmed commits, audit failure). Both operations are the real ones.

**Not yet effective for customers:** checkout ignores the inventory until step 9. A product without inventory can still be bought if it is active,
approved and available.

### 19.5 Stock receipts (part 3B.2) [implemented, tested and accepted]

`InventoryAdministrationService.ReceiveStockAsync`, next to opening stock and with the same division of work: the runner of part 3A was not changed.
Its endpoints are described in §19.9. There is no new table, column or migration.

| Subject | Behaviour |
|---|---|
| Quantity | Required whole number from 1 to 1,000,000. A fraction is refused, never rounded |
| Reference number | Optional, trimmed, at most 100 characters. Not checked for contact details, because bill numbers can look like phone numbers (§6.1) |
| Note | As for opening stock (§19.4): optional, but required when an administrator receives stock in a **partner's** shop |
| Reason | None (§6.2) |
| Batch data (`lot`) | Not part of the request until step 7 |
| Headers | `Idempotency-Key` is required. No `If-Match`: two people may each record a delivery, and both are right (§10.1). Another key is therefore another delivery, also with the same bill number |
| No opening stock yet | `409 inventory_not_configured`, audited as `Denied`. Nothing is created, and the key stays free |
| More than 1,000,000 units on hand afterwards | `400 inventory_invalid` for the field `quantity`, the same code as for a quantity that is too large by itself (§10.3). Decided under the row lock and audited as `Denied`, because the current stock refuses a valid quantity. A submitted quantity above 1,000,000 is invalid input: refused before the transaction and not audited |
| What changes | On hand, number of the last movement and version. Reserved units, unit and threshold stay as they are |
| Answer | §10.3, without a threshold |

Receipts of one product wait for each other at its inventory record, so simultaneous deliveries are all added and none is lost. Open shortages are
covered by a receipt (§8.4) only from M4 on; until then there are none.

**Tests:** `StockReceiptTests` (rules and answer, without a database) and `StockReceiptMySqlTests` (a receipt during an uncommitted one, many at the same
time, the maximum under concurrency, deadlock, lost and unconfirmed commits, failure of the success and of the `Denied` audit). Both operations share `InventoryOperationMySqlTests` and
`FakeInventoryDatabase`.

### 19.6 Stock adjustments (part 3B.3) [implemented, tested and accepted]

`InventoryAdministrationService.AdjustStockAsync`. Receipts, adjustments and write-offs share one private method for the command, the runner call,
the refusals and the answer; each operation only validates its own fields and names its rule in `InventoryStock`. The runner of part 3A was not
changed. Its endpoints are described in §19.9. There is no new table, column or migration.

An adjustment **corrects the recorded quantity**. It is not a delivery (§19.5) and not damage or wastage (§19.7).

| Subject | Behaviour |
|---|---|
| Quantity change | Required whole number from −1,000,000 to 1,000,000, not 0. A fraction is refused, never rounded |
| Reason | Required, read ignoring case and surrounding spaces, stored in its canonical spelling. Increase: `found`, `entry_error`, `other`. Decrease: `lost`, `returned_to_supplier`, `entry_error`, `other` (§6.2). `stock_count` is refused: only a stock count records it. A reason that does not fit the direction is invalid input. Without a valid quantity change any adjustment reason is accepted, so that the quantity is the only error named |
| Note | Trimmed, at most 500 characters, no phone numbers or email addresses. Required for `other` and `entry_error`, and for every adjustment an administrator makes in a partner's shop (§6.3). Missing: `400 inventory_invalid`, not audited |
| Reference number, batch, `acceptShortage` | Not part of the request. Batches come with step 7, shortages with step 9 (§10.3) |
| Headers | `Idempotency-Key` is required. No `If-Match`: it adds or removes units (§10.1) |
| No opening stock yet | `409 inventory_not_configured`, audited as `Denied`. Nothing is created |
| Decrease to below the reserved units, or below 0 | `409 quantity_exceeds_stock`, audited as `Denied`. In step 2 reserved units are never removed (D7, R4); the shortage workflow that could take them comes with M4 (§6.5, §8). Until step 9 nothing reserves stock, so reserved is 0 and this refuses only "more than on hand", as §10.5 defines the code |
| Increase to above 1,000,000 on hand | `400 inventory_invalid` for the field `quantityChange`, audited as `Denied`, as for receipts |
| What changes | On hand, number of the last movement and version. Reserved units, unit and threshold stay as they are |
| Ledger | One `Adjustment` movement with the reason; the success audit has the reason too |
| Answer | §10.3, without a threshold |

**Tests:** `StockAdjustmentTests` (rules and answer, without a database) and `StockAdjustmentMySqlTests` (both directions; simultaneous adjustments in both
directions; simultaneous decreases that stop at the reserved units and at 0; races with a real receipt in both orders and with an uncommitted opening stock;
repetition and conflict; deadlock; saved and lost commits; failure of the success audit and of the `Denied` audit).

### 19.7 Stock write-offs (part 3B.3) [implemented, tested and accepted]

`InventoryAdministrationService.WriteOffStockAsync`, with the same division of work as §19.6.

A write-off **removes units that are no longer usable**. It is recorded as a `Damage` or `Wastage` movement, never as an `Adjustment`, so damage and
wastage stay visible as such in the ledger, the audit trail and the answer. There is no movement type `WriteOff`.

| Subject | Behaviour |
|---|---|
| Type | Required: `damage` or `wastage`, read ignoring case and surrounding spaces. It is the movement type. `adjustment`, `expired` and anything else are invalid: loss is an adjustment reason, expiry belongs to batches (step 7) |
| Quantity | Required whole number from 1 to 1,000,000, the number of units removed |
| Reason | Required and must fit the type (§6.2). `damage`: `damaged`, `broken`, `contaminated`. `wastage`: `wilted`, `spoiled`, `unsold_discarded`. Without a valid type any write-off reason is accepted |
| Note | Trimmed, at most 500 characters, no phone numbers or email addresses. Required only for an administrator in a partner's shop (§6.3) |
| Reference number, batch, `acceptShortage` | Not part of the request, as in §19.6 |
| Headers | `Idempotency-Key` is required. No `If-Match` (§10.1) |
| No opening stock yet | `409 inventory_not_configured`, audited as `Denied` |
| More than on hand minus reserved | `409 quantity_exceeds_stock`, audited as `Denied`, for the reasons given in §19.6. The whole unreserved stock can be written off |
| What changes | On hand, number of the last movement and version. Reserved units, unit and threshold stay as they are |
| Answer | §10.3, without a threshold. `movements[0].type` is `damage` or `wastage` |

**Tests:** `StockWriteOffTests` and `StockWriteOffMySqlTests` (damage and wastage; simultaneous write-offs that stop at 0; receipts, adjustments and write-offs
of one product at the same time; a write-off waiting for an uncommitted receipt, which it may use, and for an adjustment, which leaves too little; an
uncommitted opening stock; repetition and conflict; deadlock; saved and lost commits; failure of the success and the `Denied` audit).

### 19.8 Physical stock counts (part 3B.4) [implemented, tested and accepted]

`InventoryAdministrationService.CountStockAsync`, next to the other four operations and with the same division of work: the runner of part 3A
was not changed. Its endpoints are described in §19.9. There is no new table, column or migration: every count is written to `inventory_stock_counts` (§6.5,
migration M1b), whose constraints are unchanged.

A count **records how many units are really on the shelf** and sets the stock to that number. The system's quantity is never sent by the client;
it is read from the locked inventory record.

| Subject | Behaviour |
|---|---|
| Counted quantity | Required whole number from 0 to 1,000,000, in the product's own unit. 0 is an empty shelf. Missing is not 0. A fraction is refused, never rounded. The count has no unit field, so it can never change piece to pack or back (B8, T17) |
| Note | Trimmed, at most 500 characters, no phone numbers or email addresses. Required for every difference (§6.3), and for every count an administrator makes in a **partner's** shop, also one without a difference, because it is recorded in the owner's shop. Missing: `400 inventory_invalid`, not audited. A count without a difference in the owner's own shop, or by an administrator in a Dharma shop, needs no note |
| Reason, reference number, batch, `acceptShortage` | Not part of the request. The reason is always `stock_count`; nobody chooses it. Batches come with step 7, shortages with M4 (§10.3) |
| Headers | `Idempotency-Key` and `If-Match` are required (§10.1). Without `If-Match`: `428 precondition_required`, before the transaction, not audited |
| Order in the transaction | Shop lock and access, product of the shop, inventory lock, request key and fingerprint, then `If-Match`, then one calculation with `InventoryStock.Count` on the locked balance (§19.3) |
| No opening stock yet | `409 inventory_not_configured`, audited as `Denied`. Nothing is created |
| Stale `If-Match` | `412 version_mismatch`, audited as `Denied`. Nothing is created. Also when the count would agree with the current stock |
| Below the reserved units | `409 quantity_exceeds_stock`, audited as `Denied`. Nothing is created. In step 2 a count never takes reserved units; from M4 it opens a shortage instead, and M4 must replace the count table's quantity constraint (§6.5). Until step 9 nothing reserves stock, so this cannot happen yet. Exactly the reserved units is allowed |
| Positive or negative difference | One count record and one `Adjustment` movement with the reason `stock_count`, made from the same calculation: same product, shop, quantities, person, key, fingerprint, note and time. The record's `MovementId` is the movement. On hand, number of the last movement and version change; reserved units, unit and threshold stay as they are |
| No difference | One count record with `MovementId` null, `ExpectedQuantity` = `CountedQuantity`, and `ResultVersionUtc` = the version counted against. No movement, no balance change and **no new version**: §5.1 changes the version only with on hand, shortage, threshold or tracking mode. The record still fixes the unit (T17) |
| Success audit | `inventory.stock.count`, saved with the count in one transaction. Reason `stock_count` for a difference, none without one; before and after hold on hand, reserved and the last movement number |
| Answer | §10.3, without a threshold: `movements` has the one adjustment, or is empty without a difference; `count` has id, expected and counted quantity, `difference` (counted − expected: above 0, below 0 or 0) and note. Everything comes from the count record and its movement |

**Repetition (T12).** The key is looked up in `inventory_stock_counts`, never in the ledger, and **before** `If-Match` is compared (§13.2). The same key
and content therefore return the first answer, with the version it had then, also after later receipts, adjustments, write-offs or counts have changed
the version, and also with a stale or newer `If-Match`. Other content: `409 idempotency_conflict`, audited as `Denied`. `If-Match` is not part of the
fingerprint. Unique `(ProductId, RequestKey)` is the final guard, which matters for counts without a difference, because they have no movement.

**Races.** Every change of one product waits for the others at its inventory record.

| Situation | Result |
|---|---|
| A count waits for a receipt, adjustment, write-off or another count | The version it was made against no longer exists: `412 version_mismatch`. The other change stays. The person counts again |
| A receipt, adjustment or write-off waits for a count | It is applied to the counted stock |
| Two counts with a difference, different keys, same `If-Match` | The first one is saved and changes the version; every other gets `412`. One never overwrites another |
| Two counts without a difference, different keys, same `If-Match` | Both are recorded. Neither changes the stock or the version, and both agree with it |
| The same request several times at once | One record, at most one movement; the others return its answer |
| Deadlock, lost or unconfirmed commit | As in §19.2. A count saved by an unconfirmed commit is found by its key, so the repetition returns it instead of `412` |

**Who.** An administrator in every shop, the owner in their own. Another owner's shop: `404 shop_not_found`, audited as `Denied`. A product of another
shop: `404 product_not_found`, also without a difference, where the database would accept a wrong shop (§6.5, §13.6). The shop of the count is the
product's shop under the lock; the administrators' route reads it from the product first. `ActorType` is `Admin` or `Partner` (an `InventoryCommand`
for `Customer` or `System` cannot be made), and an empty `ActorUserId` is refused before any transaction.

**Tests:** `StockCountTests` (30, without a database: both directions, no difference, quantity limits, reserved units, not configured, note rules, stale
and missing version, answer, repetition and conflict, key per operation, access, empty user, `Customer` and `System`, and wrongly built movements that
the runner refuses) and `StockCountMySqlTests` (29: both directions and no difference with all columns; refusals and their audit; the database refusing
wrong links, duplicate keys and changes of counts that the operation wrote; failure of the success and of the `Denied` audit; repetition after a real
receipt, adjustment and write-off; simultaneous duplicates with and without a difference; different keys with the same version; a count racing in both
orders with a real receipt, increase, decrease, write-off and another count; deadlock; saved and lost commits with and without a difference). Every
MySQL test also checks that each count's movement is its own `stock_count` adjustment with the same quantities, product, shop and time.
`RuntimeGrantsMySqlTests` shows that the runtime user cannot change or delete a count (§6.4).

### 19.9 Admin API endpoints of step 2 (part 4) [implemented and tested on 2026-12-18, not accepted yet]

The seven approved endpoints of §19.1, on the Admin API only (`Dharma.Admin.Api`, port 5100), never on the customer API. There is no new table,
column, index or migration, and the five operations of §19.4–§19.8 and the runner of part 3A were not changed.

| Method and path | `{scope}` = `api/v1/admin` (`AdminOnly`) or `api/v1/partner/shops/{shopId}` (`PoojaShopOnly`) | Headers |
|---|---|---|
| `POST {scope}/inventory/{productId}/opening-stock` | `OpenStockAsync` | `Idempotency-Key` |
| `POST {scope}/inventory/{productId}/receipts` | `ReceiveStockAsync` | `Idempotency-Key` |
| `POST {scope}/inventory/{productId}/adjustments` | `AdjustStockAsync` | `Idempotency-Key` |
| `POST {scope}/inventory/{productId}/write-offs` | `WriteOffStockAsync` | `Idempotency-Key` |
| `POST {scope}/inventory/{productId}/stock-count` | `CountStockAsync` | `Idempotency-Key`, `If-Match` |
| `GET {scope}/inventory/{productId}` | `IInventoryQueryService.GetAsync` | – |
| `GET {scope}/inventory/{productId}/movements` | `IInventoryQueryService.ListMovementsAsync` | – |

**Where the code is.** `AdminInventoryController` and `PartnerInventoryController` translate HTTP only: request DTO to the operation's input,
headers through, the answer with its version as `ETag`, and `CatalogProblem` for every refusal. They hold no rule and check no ownership.
`InventoryEndpoint.cs` holds the request DTOs (`OpeningStockRequest`, `ReceiptRequest`, `AdjustmentRequest`, `WriteOffRequest`,
`StockCountRequest`, §10.3, without the fields of steps 7 and 9) and the shared answers. The reads are `InventoryQueryService` in
`PoojaSamagri/Application/InventoryQueries.cs` over `IInventoryReadStore`, implemented by `EfInventoryReadStore`: no tracking, no locks, no
writes. An architecture test (`TheReadStoreOnlyReads`) keeps it that way, and it is the only other class allowed to touch the inventory tables.

**Access.**
- Role and session: the existing policies, before the controller runs. A customer token or the customer audience is refused (`401`/`403`).
- Changes: ownership and product/shop are decided by the operation inside its transaction, under the shop's row lock (§12, §19.3). Another owner's
  shop and a Dharma-operated shop are `404 shop_not_found`, a product of another shop is `404 product_not_found`, and both are audited as `Denied`
  with the reason `shop_not_owned`. No check in the API layer answers before the operation, so none can skip that audit.
- Reads: decided by the query service, with the same `404` answers, not audited and without locks. An owner must own the route's shop; the product
  must belong to it. An administrator reaches every product.
- Administrators' routes name no shop: the operation reads it from the product and checks it again under the lock (§19.3). A `shopId` in a body is
  not part of any request and is ignored.

**Decisions taken for part 4** (doc 28 did not settle them; proposed with the plan and not objected to):

| Subject | Behaviour |
|---|---|
| Status of the five changes | `200`, also for opening stock, so that a repetition gets the same status and body (§10.3). `ETag` = the version after the change |
| `GET …/inventory/{productId}` | `InventoryItemDto` (§10.3) with `ETag` = `version`. `shortage` is 0 until M4, `trackingMode` is `none` until step 7. A product without opening stock: `stockStatus` `not_configured`, `unit`, every quantity, the threshold, `updatedAtUtc` and `version` null, and no `ETag` |
| Movement history | Paged as every list (§10.1): `page`, `pageSize` 1–100, answer `items`, `page`, `pageSize`, `totalCount`. Newest first by movement number, which is unique per product, so pages never overlap |
| `type` | One or more movement type codes (`opening_stock`, `receipt`, `adjustment`, `damage`, `wastage`, and since step B5 `dispatched`, and with `includeReservations=true` also `reserved` and `released`), separated by commas or repeated, case ignored |
| `from`, `to` | ISO 8601 with `Z` or an offset; a local time without one is refused. `from` inclusive, `to` exclusive, `from` < `to` |
| `includeReservations` | Default `false`: `reserved` and `released` are left out, also from `totalCount`, and refused as `type` (`400 inventory_query_invalid`). Since step B5; before, it had no effect |
| `MovementDto` | The movement of §10.3 plus `actorName` and `occurredAtUtc`. `actorName` is the user's display name for administrators and always null for owners (D5); since step B5 also null for customers, the system and unknown actors. `orderId` and `orderNumber` since step B5. The lot appears with step 7. `type` and `actor` are `unknown` for a stored value this version does not know |
| History of a product without opening stock | `200` with an empty page |
| Response DTOs | The operations' own DTOs (`OpeningStockDto`, `StockChangeDto`, `StockCountDto`), which are exactly the answer of §10.3. None of them exposes a record, entity or transaction |
| Reading the body | `InventoryJsonInputFormatter` reads the five request types and nothing else; every other request keeps the framework's JSON formatter. It decides from the structure of the document, never from an error text: not JSON, or not a JSON object, is an error of `body`; a value of the wrong JSON kind, or a number that does not fit a decimal, is an error of its field; a missing field or `null` is absent, so the operation names a required one. **Quantities must be JSON numbers (B8): `"5"` is refused**, which the framework's web defaults would have accepted. Fractions reach the operation and are refused there. Bodies above 64 KiB are not read. Other media types stay `415` |
| Binding errors | `400 inventory_invalid` (body) or `400 inventory_query_invalid` (query, for example `page=abc`), with the fields named and only the API's own messages, instead of ASP.NET's general `400` without a code (§10.3). Nothing is audited |
| ProblemDetails title | `Inventory request could not be completed`. Code, status, type, detail, `traceId` and field `errors` are as for the catalog, whose title is unchanged |

**Tests.** `InventoryApiMySqlTests` (8, on the isolated MySQL server through the real host and sign-in): every change and both reads for an owner,
with the exact fields of every answer and the success audit; an administrator in a partner's and in a Dharma shop, the required note, and actor
names visible to administrators only; a product without opening stock; another owner's shop, a product of another shop and a Dharma shop for all
seven endpoints (`404`, nothing changed, each refused change audited as `Denied` with `shop_not_owned`, reads not audited) and wrong roles
(`401`/`403`); `Idempotency-Key`, `If-Match` (`428`, `412`), repetition and conflict, and a repeated count after a later receipt; fractions, wrong
types, overflow and malformed JSON; paging, filters and invalid queries of the history. `EveryChange_Answers200WithItsVersionAsETag_AndAReplayGetsTheSameStatusBodyAndETag` covers status, `ETag` and replay of all five.
`InventoryBindingApiTests` (through the real host, with recording stubs instead of the two services, no database) covers the formatter: wrong kinds,
overflow, syntax errors, non-objects, missing fields and nulls, the size limit, `415`, query conversion errors, the defaults of the history query,
and that the products endpoints keep the framework's answers and the catalog title. `InventoryQueryTests` (unit) covers access, stock status,
nulls, actor names and query validation. `AdminEndpointPolicyTests` lists the new partner endpoints; it sweeps their `401`/`403` answers, and leaves
their ownership check to `InventoryApiMySqlTests` because it needs the shop lock.

**Quantity contract (approved 2026-12-18, permanent).** A quantity is a JSON number: `5` is accepted, within the operation's limits. A numeric
string such as `"5"` is refused with `400 inventory_invalid` on its field. A fraction such as `2.5` is refused by the operation, and so is a
missing or `null` required quantity. Every refusal names its field.

**Test stability corrections made during the final validation.** Neither changes a product rule, an assertion or the coverage.
- `StockCountMySqlTests.SimultaneousCountsAgainstTheSameVersion_NeverOverwriteEachOther`: the counted quantities were `90 + n` against a stock of
  100. One of them could equal the stock and then rightly succeed beside the winner, which failed the test about once in six runs. They are now
  `80 + n`, so none can equal the stock.
- `RuntimeGrantsMySqlTests`: every test used one long-lived pooled `root` connection. Its socket was occasionally aborted on the client side
  (`IOException` 995, "Failed to read the result set"), and every later test then failed with "Connection must be Open". The failing tests also
  left behind the runtime users they could not drop. The class was already serialised and did not overlap any other test. Each test now opens its
  own unpooled `root` connection, and each test user is dropped over a connection of its own. The cause of the abort itself was not found.

**Final validation (2026-12-18, isolated MySQL test server on port 3307, UUID verified).** Full rebuild `--no-incremental -warnaserror`: 0 warnings
and 0 errors. Unit 765/765, Architecture 27/27, Admin API 384 passed with 1 skipped (the existing skip), Integration 119/119 serialised,
`InventoryBindingApiTests` 33/33. The inventory MySQL regression set (opening stock, receipts, adjustments, write-offs, counts, transactions,
migration, the seven endpoints, binding and runtime grants) passed 229/229 in three consecutive runs.

**Reading the `ETag` in a browser (found in part 5.1, not changed).** The shared CORS policy (`CorsConfiguration`) exposes only
`X-Correlation-ID` and `Retry-After`. A portal served from the API's origin (the Vite proxy, or the same host) can read `ETag`; a portal on
another origin cannot. The portal therefore keeps the `ETag` when it can read it and otherwise uses `"<version>"` from the body, which is
the same value by this contract. Exposing `ETag` in CORS would be a separate backend change.

**Release prerequisite, separate task:** the correlation id on the log line of unhandled exceptions (host-wide; see R3 in the status document) is
still open. It is not part of this change.

## 20. Phase 6, stage A: order actions and concurrency (step 6) [design written before implementation, 2026-12-19]

Approved on 2026-12-19: Phase 6 runs in three stages, each stopped for review. **A** (this section) is the order actions without any stock effect.
**B** is reservations, release, dispatch and the expiry worker (M4a). **C** connects cart and checkout to the stock. No release may contain A or B
without C, and no release may reserve stock (C) without A and B.

Decisions taken on 2026-12-19: **T8** approved (confirmation at or after the deadline is refused with `409 order_expired`; stage B). **T9** approved
only for `ReadyForDelivery → Cancelled` by staff, before dispatch; nothing can be cancelled from `OutForDelivery`. **T13** approved (cart row lock;
stage C). **T14** approved (expiry worker in `Dharma.Api`; stage B). **B1** not approved: customers never cancel after confirmation. **B4** approved
with that limit: customers cancel only while `Pending`. **B9** approved: an inactive shop accepts no checkout and no confirmation; its `Pending`
orders are cancelled and released in batches (stage B, together with the worker); its confirmed orders continue normally. **B10** approved: existing
orders are never changed by a migration and get no invented deadline or reservation (stage B makes them legacy orders). Multi-shop carts stay out
of scope. Order actions get durable idempotency (T12 for orders).

### 20.1 What stage A builds

| Action | From → to | Who | Route |
|---|---|---|---|
| Confirm | `Pending` → `Confirmed` | Administrator; owner of the shop | `POST {scope}/orders/{orderId}/confirm` |
| Start processing | `Confirmed` → `Processing` | Same | `POST {scope}/orders/{orderId}/start-processing` |
| Mark ready | `Processing` → `ReadyForDelivery` | Same | `POST {scope}/orders/{orderId}/ready` |
| Cancel (staff) | `Pending`, `Confirmed`, `Processing`, `ReadyForDelivery` → `Cancelled` | Same | `POST {scope}/orders/{orderId}/cancel` |
| Cancel (customer) | `Pending` → `Cancelled` | The customer who placed it | `POST /api/v1/orders/{orderId}/cancel` (customer API) |
| Read one order | – | Administrator; owner of the shop | `GET {scope}/orders/{orderId}`, with the version as `ETag` |

`{scope}` is `api/v1/admin` (`AdminOnly`) or `api/v1/partner/shops/{shopId}` (`PoojaShopOnly`) on the Admin API, as in §10.1. Not in stage A:
dispatch and its deduction (stage B), deliver and delivery-failed, payment method and status (M2's payment columns), the order lists, the portal pages,
and the mobile app. No action changes stock in stage A.

### 20.2 Schema of stage A (migration `AddOrderActions`, applied before M4a)

| Change | Definition |
|---|---|
| `orders.Version` | `bigint NOT NULL DEFAULT 1`, `CHECK (Version >= 1)`, EF concurrency token. +1 on every saved status change and on nothing else. Existing rows get 1 from the default; no other value of an existing row changes |
| New `order_action_requests` | One row per accepted order action (§20.4). Columns below. Append-only by convention; nothing updates or deletes it |

`order_action_requests`:

| Column | Type | Notes |
|---|---|---|
| `Id` | char(36) PK | |
| `OrderId` | char(36), FK → `orders`, `RESTRICT` | |
| `Operation` | varchar(20) | `confirm`, `start_processing`, `ready`, `cancel`; `CHECK` byte-exact. Stage B adds `expire` and `dispatch` |
| `RequestKey` | varchar(120), `utf8mb4_0900_bin` | `client:` + SHA-256 (§20.4), or a system key in stage B |
| `RequestFingerprint` | varchar(64) | SHA-256 of the request (§20.4) |
| `ActorType` | varchar(10) | `Admin`, `Partner`, `Customer`, `System`; `CHECK` byte-exact |
| `ActorUserId` | char(36), null | Null only for `System` (`CHECK`) |
| `FromStatus`, `ToStatus` | int | The status before and after. Equal when the order was already in the target status |
| `ResultVersion` | bigint | `orders.Version` after the action |
| `StatusHistoryId` | char(36), null, FK → `order_status_history`, `RESTRICT` | The history row this action wrote. Null exactly when nothing changed (`CHECK (StatusHistoryId IS NULL) = (FromStatus = ToStatus)`) |
| `ReasonCode` | varchar(30), null | Cancellation only |
| `Note` | varchar(500), null | Cancellation only |
| `CorrelationId` | varchar(128) | |
| `OccurredAtUtc` | datetime(6) | Also the order's `UpdatedAtUtc` after a change |

| Index | Purpose |
|---|---|
| Unique `(OrderId, RequestKey)` | One key is applied to one order once. The same key for two orders is two requests, as for products (§13.2) |
| `(OrderId, OccurredAtUtc)` | The actions of an order |

Dependency order: `AddOrderActions` (stage A), then M4a (stage B: `inventory_reservations`, `orders.ReservationExpiresAtUtc`, `inventory_movements.OrderId`,
with the composite keys required on 2026-12-19). M4a depends on `orders.Version` for its own actions. Down of `AddOrderActions` drops the table and the column;
it loses only the action history and the versions, never an order. Rehearsed Up/Down/Up only on the isolated server (port 3307).

### 20.3 One transaction per action

The runner (`OrderActionRunner`, Order module) follows part 3A (§19.2) but is its own class; the inventory runner is unchanged.

```text
BEGIN (READ COMMITTED, lock wait 5 s)
  lock the shop row (shared)                       -- shop of the route; for administrators and customers read from the order first
  access: owner of the shop / customer of the order
  lock the order row (FOR UPDATE); it must belong to that shop
  look up (OrderId, RequestKey): same fingerprint → return the recorded outcome; other → 409 idempotency_conflict
  already in the target status → record a no-change outcome, return it (checked before If-Match, §10.4)
  If-Match (staff only) → 412 version_mismatch
  transition allowed? confirm also needs an active shop → 409 order_state_conflict / shop_inactive
  status, Version + 1, UpdatedAtUtc, status history, action request, success audit (staff) — one save
COMMIT
```

- Lock order shop (shared) → order, as §13.1. Stage B adds the inventory rows after the order, sorted by product.
- Deadlocks and lock timeouts are repeated up to three attempts, each in a new DI scope and `DbContext`; then `409 order_busy`. A commit without
  confirmation is repeated with the same key; finding the key settles it, otherwise `503 order_outcome_unknown`. Only an attempt that certainly saved
  nothing writes a `Denied` or `Failed` audit record, after the rollback.
- A shop deactivation updates the shop row and so waits for, or is waited for by, the shared lock: a confirmation either commits before the deactivation
  or sees the inactive shop. Neither holds the shop exclusively while locking orders.

### 20.4 Duplicate protection of order actions

- **Key.** Every action requires `Idempotency-Key` (1–100 visible ASCII characters, no spaces or commas; otherwise `400 idempotency_key_invalid`).
  Stored as `client:` + SHA-256 of `{userId:N}|order_{operation}|{key}`, 64 lower-case hex digits: same rules as T12 (§13.2), with an operation code that
  inventory never uses. Role is not part of it.
- **Fingerprint.** SHA-256 of `order_{operation}|{orderId:N}` plus the submitted fields (`reason`, `note`), trimmed, blank as absent, each as
  `|name=length:value`. `If-Match` is not part of it.
- **Replay.** Same key and fingerprint → the recorded outcome, `200`, same body, also after later changes of the order. Other fingerprint →
  `409 idempotency_conflict` (staff: audited `Denied`). Checked under the order lock, before `If-Match`.
- **Already in the target status, new key** → `200` with a no-change outcome, recorded with the key, so a repetition answers the same.
- **Concurrent duplicates** wait for the order lock; the second finds the first's row. Unique `(OrderId, RequestKey)` is the final guard.
- Refusals store nothing; the key stays free.

**Answer** (`OrderActionDto`, all actions, both APIs): `orderId`, `orderNumber`, `shopId`, `action`, `fromStatus`, `status`, `version`, `changed`,
`occurredAtUtc`, built only from the recorded row. `ETag` = the version. The order itself is read with `GET` (§10.4 had planned to return the whole
order; that answer could not be replayed unchanged).

**Version.** `ETag` and `If-Match` carry `"o{Version}"`, for example `"o3"`. Staff actions require `If-Match` (`428 precondition_required` without it).
The customer's cancellation needs none: from `Pending` it can only end in `Cancelled`.

### 20.5 Rules and answers

| Case | Answer |
|---|---|
| Owner of another shop, Dharma-operated shop | `404 shop_not_found`, audited `Denied` `shop_not_owned` |
| Order of another shop in the owner's route; unknown order | `404 order_not_found` (audited `Denied` if the order exists) |
| Another customer's order | `404 order_not_found`, not audited |
| Transition not allowed (also a customer cancelling a confirmed order) | `409 order_state_conflict`, staff audited `Denied` |
| Confirmation in an inactive shop (B9) | `409 shop_inactive`, audited `Denied`. Other actions are allowed in an inactive shop (§12) |
| Cancellation reason (staff) | Required: `customer_request`, `out_of_stock`, `address_not_served`, `suspected_abuse`, `other`; `note` ≤ 500, required for `other`. `400 order_invalid` |
| Customer cancellation | No body. Reason `customer_request` |
| Status history | `Actor` `admin`, `partner` or `customer`; `Reason` the reason code of a cancellation |
| Audit (staff only) | `order.confirm`, `order.process`, `order.ready`, `order.cancel`; target `order`; before and after hold status and version. Customers are not audited (§10.4) |

### 20.6 Stage A as implemented (2026-12-19, accepted for development)

Differences from the design above, and points it left open:

- There is no separate runner class. `OrderActionService` (Order module) holds the transaction and its repetition (§20.3) together with the rules.
- A repeated request and a no-change outcome write no audit record. Only a change (`Succeeded`), a refusal (`Denied`) and a failure (`Failed`) do.
- An order that a customer cancels while staff confirm it answers the staff request with `412 version_mismatch`, because `If-Match` is checked before the status.
- The note of a staff cancellation is stored in `order_action_requests.Note` only. It is not checked for contact data (it is since step B3), and is not in the audit record.
- `OrderStatus` is sent as a number, as in the existing customer API.
- The runtime grants script is unchanged: the application user may insert, update and delete in `order_action_requests`. That nothing does is only a convention.
- Until stage B (changed by its step B3), an order of any age can be confirmed (no `409 order_expired`, no legacy guard), and deactivating a shop leaves its `Pending` orders as they are.
- The migration `20261218195916_AddOrderActions` has been applied only to throwaway databases on port 3307, never to the development database.

| Verified | Result |
|---|---|
| Full rebuild, warnings as errors | 0 warnings |
| Unit, architecture, endpoint-policy tests | 783, 30 and 7 passed |
| `OrderActionMySqlTests` (locks, races, repetition, unconfirmed commits) | 19 of 19 passed |
| `CustomerOrderCancellationTests` | 2 of 2 passed |
| `OrderActionMigrationMySqlTests` (Up/Down/Up on existing data, constraints, model) | 3 of 3 passed |
| `OrderActionApiMySqlTests` (both route families over HTTP; a deactivation racing a confirmation) | 5 of 5 passed |
| Full Admin API suite (includes the order tests above, except the customer's) | 411 passed, 1 skipped (needs a copy of the development data) |
| Full integration suite, serialized | 121 passed |

An earlier run of the full Admin API suite had 2 failures (a lock wait measured at 135 s, and a `500` during sign-in). The Windows event log shows the
computer in standby from 09:30:18 to 09:33:15, when both happened. The run in the table was the next one, with the computer kept awake and no standby.

### 20.7 Stage B: approved decisions and migration (2026-12-19)

The complete design is in [28-stage-b-reservation-design.md](28-stage-b-reservation-design.md). Step B1, the migration with its
database proofs, is accepted (results there in §17). Step B2, the rules and the service that reserve, release and dispatch the stock of an order, is
accepted (§18 there). Step B3 connects the order actions to it and adds dispatch; it is accepted (§19 there). Step B4 adds the expiry worker in `Dharma.Api`; it is accepted (§20 there). Step B5 adds these movements to the stock history and its portal tab; it is implemented and awaits review (§21 there). Checkout does not use it yet. "SB" distinguishes these decisions from D1–D7 in §1.

| # | Approved decision | Replaces in this document |
|---|---|---|
| SB-D1 | Reservation rows never change. Their state comes from the ledger, and the database allows one outcome per reservation: released or dispatched | The counters and `UpdatedAtUtc` in §5.2 |
| SB-D2 | The expiry worker closes `Pending` orders of inactive shops, rechecking the shop under its lock. A shop reactivated before that keeps its orders | Adds to §7.4 (B9) |
| SB-D3 | Administrators and authorised owners dispatch whole orders, only from `ReadyForDelivery`. A duplicate dispatch is refused; only a repetition with the same key returns the first answer | "The other answers `200` without a change" for two dispatches in §13.4 |
| SB-D4 | `Reserved` and `Released` are hidden unless `includeReservations=true`; `Dispatched` is always visible | Makes §10.2 precise |
| SB-D5 | `order_status_history` is append-only | Adds to §6.4 |

Points that the review of the code added, part of the approved migration:

- The foreign key from `order_status_history` to `orders` changes from `CASCADE` to `RESTRICT`. Otherwise deleting an order would delete its history
  despite the missing privilege, because MySQL checks no privileges on a cascade.
- Movements of orders also store the reserved quantity, so that the database compares it with the reservation.
- The index for expiry is on `ReservationExpiresAtUtc` alone instead of `(Status, ReservationExpiresAtUtc)` (§5.4), because only `Pending` orders have a deadline.
- Down is refused as soon as a reservation, order movement, deadline, dispatch or expiry exists.

- Down of the stage A migration is refused while an order action is recorded.

The sections above keep their earlier text. Where they differ, §20.7 and the stage B design apply.

### 20.8 Delivered (implemented and validated end to end on 2026-12-21, not deployed)

Audit and design: `test-results/delivered-order-lifecycle-audit/20261221_165904/`. Decisions approved on 2026-12-21:

| # | Decision |
|---|---|
| DL-1 | Delivered is released before COD. It says that the parcel was handed over, and nothing about payment. When COD is built, delivering a COD order requires the cash confirmation of §9. **Supersedes** the rule in §9 that orders without a payment method can only be cancelled, as far as recording the delivery is concerned |
| DL-2 | Administrators (every shop) and the current owner of the shop mark an order delivered |
| DL-3 | A refused or failed delivery stays `OutForDelivery` and is never marked delivered. Its units stay deducted, because dispatch has settled the stock. There is no status for failed deliveries, delivery attempts or returns; each needs its own design and approval |
| DL-4 | Delivered is final: it cannot be cancelled or moved back. The portal asks for confirmation. No proof of delivery, note or reference is recorded |

- **Rule:** only `OutForDelivery` → `Delivered`; anything else is `409 order_state_conflict`. Allowed in an inactive shop, as dispatch is.
- **Access:** another shop's order, and a former owner after the shop changed hands, get `404`; the attempt is audited as denied.
- **Repetition:** the same key returns the first answer. An order already delivered answers `200` with `changed: false` and gets no second history row and no second
  success audit (unlike dispatch, SB-D3).
- **Stock:** consumed at dispatch, and only there. Delivering reads and writes no inventory table: no movement, no release, no change of on hand or reserved.
  Reconciliation check 08 already expects dispatched reservations for status 6, so it did not change.
- **Payment:** delivering marks neither COD as collected nor an online payment as successful, and records no transaction. Collection and reconciliation are
  **[Future]**; COD and online payment are not built.
- **Migration `20261221114921_AddDeliverOrderAction`:** adds `deliver` to `CK_order_action_requests_operation` and changes nothing else. Down is refused
  with `Refused_recorded_deliveries_exist` once a delivery is recorded. Up, Down and Up again, and the refusal, were validated on throwaway databases on port 3307;
  it was applied nowhere else.
- **Release:** stop both APIs, migrate, call `dharma_grant_runtime_privileges` (script unchanged), start the backend, then the portal. The portal must not go first.
  A protected database is migrated only with a separately approved deployment procedure.
- **Careful:** `Dharma.Api` applies all pending migrations when it starts in Development. According to the project's records five are pending there
  ([AI_PROJECT_STATUS](../AI_PROJECT_STATUS.md) §5.1). Do not start it from this branch before a migration and deployment plan is approved.
- **Portal:** "Mark as Delivered" on dispatched orders for both roles, with a confirmation that it is final. "Cancel order" is offered only up to `ReadyForDelivery`.
  After a lost answer the order is read again before anything is reported, and a retry repeats the same request.
- **Validated end to end** with the real APIs, both roles, on the isolated test stack: PASS, `test-results/delivered-order-lifecycle-e2e/20261221_182242/`.
