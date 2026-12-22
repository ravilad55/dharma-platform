# 28-B Reservation Lifecycle and Expiry (Phase 6, stage B): final design

**Status (2026-12-19): decisions D1–D5 and the migration are approved. Step B1 (the migration `20261219050736_AddInventoryReservations` and its
proofs) is complete and accepted; results in §17. Step B2 (stock rules, `IOrderInventory`, lock registry) is accepted; results in §18.
Step B3 (confirm, cancel, late confirmation, dispatch) is accepted; results in §19. Step B4 (expiry worker) is accepted; results in §20.
Step B5 (stock history API and portal) is implemented and awaits review; results in §21.** Everything has run on the isolated test server only, never on Development.
Everything that only MySQL can prove is marked **[R]** and listed with its proof in §12.

It amends [28-inventory-management.md](28-inventory-management.md) (Doc 28). "Doc 28 D1–D7" are older decisions with the same numbers; this document always means its own D1–D5.

## 1. Approved decisions

| # | Decision | Where |
|---|---|---|
| D1 | Reservation rows are immutable. Their state comes from the append-only ledger. At most one outcome: released or dispatched | §4, §5 |
| D2 | The expiry worker closes `Pending` orders of inactive shops and rechecks the shop under its lock. A shop reactivated in time keeps its orders | §8.5, §9 |
| D3 | Administrators and authorised owners dispatch whole orders, only `ReadyForDelivery → OutForDelivery`, in one transaction. A duplicate dispatch is refused | §7.2, §8.6 |
| D4 | `Reserved` and `Released` are hidden unless `includeReservations=true`. `Dispatched` is always visible | §10.4 |
| D5 | `order_status_history` is append-only, in the application and in the database | §6.2, §10.1 |

## 2. Review of the first version

The design was compared with the code, model snapshot, migrations, grants script and tests.

### 2.1 Corrections

| # | Found | Correction |
|---|---|---|
| F1 | `order_status_history` has `ON DELETE CASCADE` from `orders`, and the runtime account may delete orders. MySQL does not check privileges on the child table of a cascade, so grants alone would not protect the history (D5) | Foreign key changed to `RESTRICT`. Every order has history, so no order can be deleted any more. No code deletes orders |
| F2 | That a movement has the quantity of its reservation was checked only by the application | New column `OrderQuantity` as part of the foreign key. The database now refuses a wrong quantity |
| F3 | The CHECK on movements must not compare a null: MySQL accepts a CHECK whose result is null | Every order case first requires `IS NOT NULL` |
| F4 | A second dispatch with another key was a successful no-op (Doc 28 §13.4). D3 requires a refusal | `409 order_state_conflict`. Only a repetition with the **same** key returns the first answer |
| F5 | `type=reserved` showed reservations without `includeReservations`. D4 gives that parameter the control | `400 inventory_query_invalid`, which says that the parameter is needed. An empty list would be misleading |
| F6 | "Held" meant only that no outcome exists | It also requires the `Reserved` movement. A reservation without one is corrupt data and stops the action |
| F7 | The enum name `StockRefusal` already exists in `PoojaSamagri.Domain` | Renamed to `OrderStockRefusal` in the contract |
| F8 | How Down refuses was not defined. No existing migration has an explicit guard of this kind | A temporary table with a named CHECK (§11.1). It needs no stored procedure and does not commit |
| F9 | Architecture tests fix the append-only list and the files that may touch orders, action records and inventory | Listed in §13; they must be extended deliberately |
| F10 | The health check did not cover a worker that runs but keeps failing | Degraded after 3 failed runs in a row, or one order failing 5 times in a row |

### 2.2 The 11 original deliverables

| # | Deliverable | Result | Section |
|---|---|---|---|
| 1 | Entities and tables | Changed: `OrderQuantity`; history foreign key | §4, §6 |
| 2 | EF Core mappings | Changed accordingly | §6.3 |
| 3 | Constraints and indexes | Changed: F1–F3, one more index | §6 |
| 4 | Foreign-key consistency | Stronger: quantity now enforced for movements too | §6.2 |
| 5 | Transactions and locks | Confirmed; written out per action | §7, §8 |
| 6 | Idempotency, unconfirmed commits | Confirmed, except duplicate dispatch (F4) | §7.4, §8 |
| 7 | Expiry worker | Confirmed; health check extended | §9 |
| 8 | Database permissions | Changed: third table (D5), F1 | §10.1 |
| 9 | Migration | Now with exact Up and Down statements and guards | §11 |
| 10 | Test plan | Extended with a proof per **[R]** | §12 |
| 11 | Document changes | Decisions recorded now; Doc 28 body after approval of the migration | §16 |

### 2.3 The 20 points to verify

| # | Point | Result |
|---|---|---|
| 1 | Reservation identity | `OrderItemId` is the primary key, so one per order line |
| 2 | Line, order and product agree | Four-column foreign key to `order_items` |
| 3 | Reservation and movement | Foreign key `(OrderId, ProductId, OrderQuantity)` |
| 4 | Released or dispatched, never both | Unique index in the database (§5) |
| 5 | Movement keys | Unique `(ProductId, RequestKey, RequestLine)` exists; order keys in §7.4 |
| 6 | No duplicates | Primary key, unique indexes, order lock, request keys |
| 7 | Delete behaviour | `RESTRICT` for all history and reservations, after F1 |
| 8 | Quantities | CHECKs in §6.2; existing CHECKs on balance and arithmetic stay valid |
| 9 | Movement numbers | `LastMovementNumber + 1` under the row lock, unique per product. History is sorted by number, not time. Hidden movements leave visible gaps in the numbers |
| 10 | Lock order | Shop → order → inventory, also for the worker (§7.1) |
| 11 | Stage A concurrency and idempotency | Same order lock, version, keys and fingerprints. Action codes are only added |
| 12 | Atomicity | One transaction, one `SaveChanges` |
| 13 | Unconfirmed commits | §7.4 and each sequence in §8 |
| 14 | Several API instances | Row lock, recheck, and the unique indexes (§9) |
| 15 | Inactive shops | Shared shop lock until commit (§8.5) |
| 16 | Legacy `Pending` orders | No reservation or deadline; cancel only; invisible to the worker |
| 17 | Append-only permissions | Three more tables; F1 closes the way around them |
| 18 | Portal | Falls back to the code for unknown types. The current Admin **API** does not (§10.4) |
| 19 | Up and Down | §11 |
| 20 | Existing migrations and snapshot | Follows `20261218195916_AddOrderActions`, the latest one. See also the risk in §14, point 1 |

## 3. Overview

- Each order line gets one reservation row that never changes. Two kinds of ledger entries follow: `Reserved`, and later either `Released` or `Dispatched`.
- The balance (`inventory_items`), ledger, order, status history, action record and audit change together in the caller's transaction.
- A worker in `Dharma.Api` closes overdue orders and `Pending` orders of inactive shops.
- Checkout is not connected. `ReserveAsync` is built and tested in stage B, and first called in stage C.

## 4. Reservation entity and its state

```csharp
public sealed class InventoryReservationRecord      // never updated, never deleted
{
    public Guid OrderItemId { get; set; }           // primary key
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}
```

There are no counters and no status. The state is read from the ledger:

```sql
SELECT r.OrderItemId, r.ProductId, r.Quantity, reserved.Id AS ReservedMovementId, outcome.`Type` AS Outcome
FROM inventory_reservations r
LEFT JOIN inventory_movements reserved ON reserved.OrderId = r.OrderId AND reserved.ProductId = r.ProductId AND reserved.OrderStockPhase = 1
LEFT JOIN inventory_movements outcome  ON outcome.OrderId  = r.OrderId AND outcome.ProductId  = r.ProductId AND outcome.OrderStockPhase = 2
WHERE r.OrderId = @order ORDER BY r.ProductId;
```

| State of the order | Condition |
|---|---|
| None | No reservation row: legacy order |
| Held | Every line has a `Reserved` movement and no outcome |
| Released | Every line has the outcome `Released` |
| Dispatched | Every line has the outcome `Dispatched` |
| Corrupt | Anything else, or an order line without a reservation while others have one. The action fails and logs an error; nothing is repaired automatically |

The unique index allows at most one row per join, so the result is unambiguous. The query runs under the order lock.

## 5. Release or dispatch: how both are made impossible

### 5.1 The mechanism

1. `OrderStockPhase` is calculated by MySQL from the movement type: 1 for `Reserved`, **2 for both `Released` and `Dispatched`**. No application can write it.
2. The index `(OrderId, ProductId, OrderStockPhase)` is unique. Release and dispatch of one reservation therefore need **the same index entry**, whatever their request keys.
3. Unique indexes ignore rows with a null. The CHECK closes that gap: the three order types must have an `OrderId`, and `ProductId` is never null.
4. `(OrderId, ProductId)` is unique in `inventory_reservations`, so the pair identifies exactly one reservation.
5. The runtime account cannot update or delete movements, so an outcome cannot be removed to make room for another.

Request keys are **not** part of this guarantee. Release and dispatch do share the key `order:{id}:settle`, but only as an additional safeguard.

### 5.2 In each situation

| Situation | What happens |
|---|---|
| Release and dispatch at the same time | Normally the order lock makes the second wait and see the new status. If a programming error skipped the lock: the second insert waits for the first transaction, then fails with a duplicate key (1062). Its **whole** transaction rolls back, including balance and status |
| First transaction rolls back | Its index entry disappears; the second may continue |
| Repeated request | Same key: the stored answer. Another key: the status refuses it. At worst: 1062 |
| Unconfirmed commit | The first outcome is either durable or absent. The next attempt reads which under the order lock |
| Several workers | One gets the row lock. The index holds even without it |
| Restart | Nothing is kept in memory. The index entry is on disk with the commit |

### 5.3 What the database does not guarantee

- **The same outcome for all lines of one order.** The guarantee is per reservation. That an order is released or dispatched as a whole follows from the order lock, the order version and one transaction. Reconciliation checks it.
- **That an outcome was preceded by a `Reserved` movement.** The foreign key guarantees the reservation, not the first movement. `ReserveAsync` writes both in one transaction. A self-referencing foreign key could enforce it with one more column and index; I do not propose it, because settlement already reads the `Reserved` movement under the lock and the reservation cannot be created elsewhere.
- **That the order's status fits the ledger.** A CHECK cannot compare tables. Same protection as above.

## 6. Final schema

### 6.1 Columns

| Table | Column | Type | Null | Meaning |
|---|---|---|---|---|
| `inventory_reservations` | `OrderItemId` | `char(36)` ascii | no | Primary key |
| | `OrderId` | `char(36)` ascii | no | |
| | `ProductId` | `char(36)` ascii | no | |
| | `Quantity` | `int` | no | Equals the ordered quantity |
| | `CreatedAtUtc` | `datetime(6)` | no | |
| `orders` | `ReservationExpiresAtUtc` | `datetime(6)` | yes | Creation + 24 hours for new orders (from stage C). Null once no longer `Pending`, and for all existing orders |
| `inventory_movements` | `OrderId` | `char(36)` ascii | yes | Set exactly for the three order types |
| | `OrderQuantity` | `int` | yes | Quantity of the reservation; set together with `OrderId` |
| | `OrderStockPhase` | `tinyint`, stored generated | yes | §5.1 |

`inventory_movements.Type` gets three values. `order_action_requests.Operation` gets `dispatch` and `expire`. `order_items` and `order_status_history` get no column.

| Type | On hand | Reserved | Available | Inventory version |
|---|---|---|---|---|
| `Reserved` | 0 | +q | −q | Unchanged |
| `Released` | 0 | −q | +q | Unchanged |
| `Dispatched` | −q | −q | 0 | New |

The inventory version changes only with the units on hand, as accepted. A reservation therefore does not invalidate a stock form that staff have open.

### 6.2 Constraints, indexes and delete rules

| Table | Name | Definition |
|---|---|---|
| `inventory_reservations` | `PK_inventory_reservations` | Primary key `(OrderItemId)` |
| | `AK_inventory_reservations_OrderId_ProductId_Quantity` | Unique `(OrderId, ProductId, Quantity)`; target for movements |
| | `IX_inventory_reservations_OrderId_ProductId` | Unique `(OrderId, ProductId)` |
| | `IX_inventory_reservations_Line` | Unique `(OrderItemId, OrderId, ProductId, Quantity)`; index of the next foreign key |
| | `IX_inventory_reservations_ProductId` | `(ProductId)` |
| | `FK_inventory_reservations_order_items_Line` | `(OrderItemId, OrderId, ProductId, Quantity)` → `order_items (Id, OrderId, ProductId, Quantity)`, `RESTRICT` |
| | `FK_inventory_reservations_orders_OrderId` | `(OrderId)` → `orders (Id)`, `RESTRICT` |
| | `FK_inventory_reservations_inventory_items_ProductId` | `(ProductId)` → `inventory_items (ProductId)`, `RESTRICT` |
| | `CK_inventory_reservations_quantity` | `Quantity > 0` |
| `order_items` | `AK_order_items_Id_OrderId_ProductId_Quantity` | Unique `(Id, OrderId, ProductId, Quantity)`; always satisfied, because `Id` is unique |
| `orders` | `CK_orders_reservation_deadline` | `ReservationExpiresAtUtc IS NULL OR Status = 1` |
| | `IX_orders_ReservationExpiresAtUtc` | `(ReservationExpiresAtUtc)`. `Status` is not needed: only `Pending` orders have a deadline |
| `inventory_movements` | `IX_inventory_movements_OrderId_ProductId_OrderStockPhase` | Unique; §5 |
| | `IX_inventory_movements_OrderId_ProductId_OrderQuantity` | Index of the next foreign key |
| | `FK_inventory_movements_inventory_reservations_Order` | `(OrderId, ProductId, OrderQuantity)` → `inventory_reservations (OrderId, ProductId, Quantity)`, `RESTRICT` |
| | `CK_inventory_movements_order_stock` | See §11.2 |
| `order_action_requests` | `CK_order_action_requests_operation` | Six operations; `expire` only by the system |
| `order_status_history` | `FK_order_status_history_orders_OrderId` | Same columns, **`CASCADE` → `RESTRICT`** (F1) |

- MySQL skips a foreign key if one of its columns is null. The CHECK therefore requires `OrderId` and `OrderQuantity` for order types and forbids them for all others.
- `order_items` and `order_addresses` keep their cascade from `orders`. It can no longer run, because the history refuses the deletion.
- `order_items` has no unique `(OrderId, ProductId)`, because existing data might violate it. `ReserveAsync` refuses duplicate products, and `cart_items` already prevents them.
- The shop of an order and its products is compared by the application under the lock. Enforcing it in the database would need extra keys on `orders` and `products` and would block moving a product with reservations. The existing column on the movement stays a copy.

### 6.3 EF Core mapping

```csharp
// OrderRecord
public DateTimeOffset? ReservationExpiresAtUtc { get; set; }
// InventoryMovementRecord
public Guid? OrderId { get; set; }
public int? OrderQuantity { get; set; }
public int? OrderStockPhase { get; private set; }

// orders
table.HasCheckConstraint(OrderPersistenceRules.ReservationDeadlineConstraint, "`ReservationExpiresAtUtc` IS NULL OR `Status` = 1");
entity.HasIndex(order => order.ReservationExpiresAtUtc);

// order_items
entity.HasAlternateKey(item => new { item.Id, item.OrderId, item.ProductId, item.Quantity });

// order_status_history (was Cascade)
entity.HasOne<OrderRecord>().WithMany().HasForeignKey(history => history.OrderId).OnDelete(DeleteBehavior.Restrict);

// order_action_requests: the changed operation check, see §11.2

modelBuilder.Entity<InventoryReservationRecord>(entity =>
{
    entity.ToTable("inventory_reservations", table =>
        table.HasCheckConstraint(InventoryRules.ReservationQuantityConstraint, "`Quantity` > 0"));
    entity.HasKey(r => r.OrderItemId);
    entity.Property(r => r.OrderItemId).ValueGeneratedNever();
    entity.HasAlternateKey(r => new { r.OrderId, r.ProductId, r.Quantity });
    entity.HasIndex(r => new { r.OrderId, r.ProductId }).IsUnique();
    entity.HasIndex(r => new { r.OrderItemId, r.OrderId, r.ProductId, r.Quantity }).IsUnique()
        .HasDatabaseName("IX_inventory_reservations_Line");
    entity.HasIndex(r => r.ProductId);
    entity.HasOne<OrderItemRecord>().WithOne()
        .HasForeignKey<InventoryReservationRecord>(r => new { r.OrderItemId, r.OrderId, r.ProductId, r.Quantity })
        .HasPrincipalKey<OrderItemRecord>(i => new { i.Id, i.OrderId, i.ProductId, i.Quantity })
        .HasConstraintName("FK_inventory_reservations_order_items_Line").OnDelete(DeleteBehavior.Restrict);
    entity.HasOne<OrderRecord>().WithMany().HasForeignKey(r => r.OrderId).OnDelete(DeleteBehavior.Restrict);
    entity.HasOne<InventoryItemRecord>().WithMany().HasForeignKey(r => r.ProductId).OnDelete(DeleteBehavior.Restrict);
});

// inventory_movements; the two SQL texts are in §11.2
table.HasCheckConstraint(InventoryRules.MovementOrderStockConstraint, OrderStockSql);
entity.Property(m => m.OrderStockPhase).HasColumnType("tinyint").HasComputedColumnSql(PhaseSql, stored: true);
entity.HasIndex(m => new { m.OrderId, m.ProductId, m.OrderStockPhase }).IsUnique();
entity.HasIndex(m => new { m.OrderId, m.ProductId, m.OrderQuantity });
entity.HasOne<InventoryReservationRecord>().WithMany()
    .HasForeignKey(m => new { m.OrderId, m.ProductId, m.OrderQuantity })
    .HasPrincipalKey(r => new { r.OrderId, r.ProductId, r.Quantity })
    .HasConstraintName("FK_inventory_movements_inventory_reservations_Order").OnDelete(DeleteBehavior.Restrict);
```

- `InventoryMovementType` gets `Reserved = 6`, `Released = 7`, `Dispatched = 8`, stored by name, with the API codes `reserved`, `released`, `dispatched`.
- `OrderQuantity` is an ordinary column, not a generated one. EF does not need to handle a foreign key whose value it only learns after the insert, and the CHECK ties it to the deltas.
- `GuardAppendOnlyRecords` also covers `InventoryReservationRecord`, `OrderActionRequestRecord` and `OrderStatusHistoryRecord`.

## 7. Transaction rules

### 7.1 Locks

Cart (stage C) → shop `FOR SHARE` → order `FOR UPDATE` → inventory rows `FOR UPDATE`, sorted by product id, one at a time.

- Isolation is `READ COMMITTED`, lock wait 5 seconds, as in stage A.
- Nobody may lock an order before its shop. Otherwise: the worker holds an order and waits for the shop; a deactivation is ahead of it in the queue; and a confirmation that holds the shop waits for the order. That is a deadlock.
- Inserts take shared locks on their parent rows. All parents are already locked by the same transaction, or are never updated.

### 7.2 `IOrderInventory` (in `Dharma.Shared`)

```csharp
public sealed record OrderStockContext(Guid OrderId, Guid ShopId, OrderStockActor Actor, string CorrelationId, DateTimeOffset OccurredAtUtc);
public sealed record OrderStockLine(Guid OrderItemId, Guid ProductId, int Quantity);
public enum OrderStockState { None, Held, Released, Dispatched }
public enum OrderStockReleaseReason { OrderCancelled, ReservationExpired }
public enum OrderStockRefusal { Insufficient, NotConfigured }
public sealed record OrderStockRefusalLine(Guid ProductId, OrderStockRefusal Reason, int Available);
public sealed record ReserveResult(IReadOnlyList<OrderStockRefusalLine> Refused);   // empty = all lines reserved
public sealed record SettleResult(int Lines, int Units);

public interface IOrderInventory
{
    Task<ReserveResult> ReserveAsync(OrderStockContext context, IReadOnlyCollection<OrderStockLine> lines, CancellationToken cancellationToken);
    Task<OrderStockState> GetStateAsync(Guid orderId, CancellationToken cancellationToken);
    Task<SettleResult> ReleaseAsync(OrderStockContext context, OrderStockReleaseReason reason, CancellationToken cancellationToken);
    Task<SettleResult> DispatchAsync(OrderStockContext context, CancellationToken cancellationToken);
}
```

`OrderStockActor` holds the actor type and user id; the id is null for the system. Step B2 added two types (§18.2).

- It only stages changes. It never begins, saves, commits, rolls back or retries. **There is no second transaction.**
- It throws if no `READ COMMITTED` transaction is open, or if shop and order are not locked in this transaction. A scoped lock registry, keyed by the transaction id, proves that: the order store writes to it, the inventory store reads it.
- `ReserveAsync` is all or nothing and names every refused product.
- `ReleaseAsync` does nothing for None and for Released, and throws for Dispatched. `DispatchAsync` throws unless the state is Held; the order service checks this first and answers with a refusal.
- The logic is in `PoojaSamagri.Application`, the pure rules in `InventoryStock`, the SQL in an internal `EfOrderInventoryStore`. The staff inventory runner and its store do not change.

### 7.3 Order of checks in an order action

1. Access, shop lock, ownership, order lock.
2. Recorded request key: stored answer, or `409 idempotency_conflict`.
3. Already in the target status: recorded no-op, 200. **Exception: dispatch** answers `409 order_state_conflict` (D3), records nothing and is audited as `Denied`.
4. Confirm only: deadline reached and still `Pending` → §8.1.
5. `If-Match`, else `412 version_mismatch`.
6. Status change allowed, else `409 order_state_conflict`.
7. Confirm: shop active, else `409 shop_inactive`.
8. Confirm and dispatch: state Held, else `409 reservation_missing`.

### 7.4 Request keys

| Operation | `order_action_requests.RequestKey`, unique per order | `inventory_movements.RequestKey`, unique per product (line 1) |
|---|---|---|
| Reserve | None; checkout has its own key (stage C) | `order:{orderId:N}:reserve` |
| Confirm | `client:` + hash, as in stage A | None |
| Staff and customer cancel, dispatch | `client:` + hash | `order:{orderId:N}:settle` |
| Expiry by deadline, by the worker or a late confirm | `system:expire` | `order:{orderId:N}:settle` |
| Expiry because the shop is inactive | `system:shop-inactive` | `order:{orderId:N}:settle` |

If the deadline has passed and the shop is also inactive, the deadline counts. A ledger fingerprint is a hash of operation, order, product and quantity.

**Unconfirmed commit, API actions.** The next attempt runs in a new scope, takes the same locks and looks up the key. Found: saved, return the stored answer. Not found: it was rolled back, so execute again.
The stock is in the same transaction, so this settles it too. After three attempts without certainty: `503 order_outcome_unknown`, and the client repeats with the same key.

**Duplicate key on the ledger** while the order lock is held means corrupt data or a programming error. It is an error, never a success.

## 8. Transaction sequences

Every sequence is **one** transaction: `BEGIN` → locks → checks → staged changes → one `SaveChanges` → `COMMIT`.
"Shop S" is a shared lock, "order X" and "inventory X" are exclusive. "History" is `order_status_history`; "action" is `order_action_requests`. "Lost commit" means a commit without confirmation.

### 8.1 Confirmation (staff)

| Step | Normal | Deadline passed |
|---|---|---|
| Locks | Shop S → order X | Shop S → order X → inventory X |
| Lookup | Client key | Client key |
| Status and version | `Pending`, `If-Match`, shop active, state Held | `Pending`, now ≥ deadline. Not `If-Match`: a stale page should get the useful answer |
| Order | `Confirmed`, version +1, deadline null | `Cancelled`, version +1, deadline null |
| Balance | None. Only the holder of the order lock can settle, so no inventory lock is needed | Reserved −q per product |
| Ledger | None | One `Released` per product, reason `reservation_expired`, actor system |
| History | `Pending → Confirmed`, staff | `Pending → Cancelled`, `system`, `reservation_expired` |
| Action | `confirm`, client key | `expire`, key `system:expire` |
| Audit | `Succeeded`, in the transaction | `Denied` (`order_expired`), after the commit |
| Commit | Then 200 | **Commit first, then** `409 order_expired`. Raised inside the transaction, the error would undo the expiry |
| Lost commit | §7.4 | The next attempt finds the order closed by `system:expire` and answers `409 order_expired`, or finds it still `Pending` and repeats |

Any later confirmation of an order closed by `system:expire` also gets `order_expired`.

### 8.2 Customer cancellation

| Step | |
|---|---|
| Locks | Shop S → order X → inventory X (not for legacy orders) |
| Lookup | Client key |
| Status and version | Own order, `Pending`. No `If-Match`, as in stage A |
| Order | `Cancelled`, version +1, deadline null |
| Balance and ledger | Held: reserved −q and one `Released` per product, reason `order_cancelled`, actor customer. Legacy: none |
| History, action | `Pending → Cancelled`, `customer`; `cancel` with client key |
| Audit | None, as approved |
| Lost commit | §7.4 |

Allowed after the deadline too, as long as the worker has not closed the order: the result is the same.

### 8.3 Staff cancellation

| Step | |
|---|---|
| Locks | Shop S → order X → inventory X (not for legacy orders) |
| Lookup | Client key |
| Status and version | `If-Match`; `Pending`, `Confirmed`, `Processing` or `ReadyForDelivery` |
| Order | `Cancelled`, version +1, deadline null |
| Balance and ledger | As in §8.2, actor administrator or owner |
| History, action | Previous status → `Cancelled`, with reason; `cancel` with client key, reason and note |
| Audit | `Succeeded`, with lines and units released |
| Lost commit | §7.4 |

### 8.4 Scheduled expiry (worker)

| Step | |
|---|---|
| Locks | Shop S → order X with `SKIP LOCKED` → inventory X. No row: skip |
| Lookup | None needed: the recheck decides. `system:expire` is unique per order |
| Status and version | Still `Pending`, deadline set, now ≥ deadline. Otherwise roll back and skip |
| Order | `Cancelled`, version +1, deadline null |
| Balance and ledger | Reserved −q and one `Released` per product, reason `reservation_expired`, actor system |
| History, action | `Pending → Cancelled`, `system`, `reservation_expired`; `expire`, key `system:expire` |
| Audit | None: history, action and ledger record it |
| Lost commit | Settled in this run by a fresh transaction that waits for the order lock (changed in step B4, §20.2) |

### 8.5 Inactive shop (worker)

Like §8.4, with these differences:

| Step | |
|---|---|
| Condition | Order `Pending` with a deadline, and the shop row **read under the shared lock** says inactive |
| Why this is safe | The lock lasts until the commit. A reactivation waits for it, so shop status and cancellation cannot overlap. If the shop was reactivated before, the order is skipped and stays `Pending` |
| Reason and key | Order reason `shop_inactive`, action key `system:shop-inactive`. Ledger reason `order_cancelled` |

The deactivation itself stays as it is and only updates the shop. From its commit on, confirmation is refused, because it reads the shop under a shared lock.

### 8.6 Dispatch (staff)

`POST /api/v1/admin/orders/{id}/dispatch` and `POST /api/v1/partner/shops/{shopId}/orders/{id}/dispatch`, with `Idempotency-Key` and `If-Match`, under the existing policies. No body: whole orders only.

| Step | |
|---|---|
| Locks | Shop S → order X → inventory X |
| Lookup | Client key. Same key and request: the stored answer |
| Status and version | Already `OutForDelivery`: `409`. Then `If-Match`, `ReadyForDelivery`, state Held. An inactive shop does not stop a confirmed order |
| Order | `OutForDelivery`, version +1 |
| Balance | On hand −q and reserved −q per product; new inventory version |
| Ledger | One `Dispatched` per product. It deducts and ends the reservation in one entry |
| History, action | `ReadyForDelivery → OutForDelivery`; `dispatch` with client key |
| Audit | `Succeeded` (`order.dispatch`), with lines and units |
| Lost commit | §7.4. The client's repetition gets 200, not 409, because the key is found first |

### 8.7 Concurrent actions on one order

| First | Second | Result of the second |
|---|---|---|
| Confirm | Expiry | Skipped |
| Expiry | Confirm | `409 order_expired` |
| Confirm | Customer cancel | `409 order_state_conflict` |
| Cancel | Expiry | Skipped |
| Expiry | Cancel | No-op, 200 |
| Dispatch | Staff cancel | `412`; with the current version `409` |
| Staff cancel | Dispatch | `412`; with the current version `409` |
| Dispatch | Dispatch, other key | `409 order_state_conflict` |
| Dispatch | Dispatch, same key | 200, stored answer |

## 9. Expiry worker

`ReservationExpiryWorker`, a `BackgroundService` in `Dharma.Api` only, handles the timing. `IReservationExpiryService` in `Order.Application` does the work, so tests can call it directly.

1. Read candidates without locks, page by page: (a) orders past their deadline, by `(ReservationExpiresAtUtc, Id)`; (b) orders with a deadline in inactive shops. Legacy orders have no deadline and never match.
2. Process each order in its own scope and transaction (§8.4, §8.5).
3. A failing order is logged and left for the next run. Paging moves on past it, so it cannot block the others.

| Setting (`ReservationExpiry:`) | Default |
|---|---|
| `Enabled` | `true`; `false` in Development and Test |
| `IntervalSeconds` | 60, plus random jitter |
| `PageSize` | 100 |
| `MaxOrdersPerRun` | 500 for each of the two queries |

**Several instances** may read the same candidate. `SKIP LOCKED` is only an optimisation that avoids waiting. Correctness comes from the order lock, the recheck under it, the order version, the unique action key and §5. No Redis lock and no leader election.

- **Logs:** one correlation id per run, also stored in action and ledger. Per run the number of closed, skipped and failed orders; per failure the order id and exception. No customer data.
- **Health:** `reservation-expiry` on `/health/ready`. *Degraded* if it is disabled in Production, had no completed run for 5 intervals, had 3 failed runs in a row, failed 5 times in a row for one order, or an order is more than 15 minutes overdue. Not on `/health/live`, because a restart would not help. Disabled in Production also logs a warning at startup.
- **Robustness:** the loop catches everything except shutdown, because an uncaught exception would stop the whole API. On shutdown no new order starts.
- **A late worker** holds stock longer but breaks no rule: confirmation checks the deadline itself.
- **Time** comes from `TimeProvider`. Server clocks must be synchronised; a difference only shifts the moment of expiry.

## 10. Permissions, audit, notes and history

### 10.1 Append-only protection

| Table | Runtime account | Guard in `DharmaDbContext` |
|---|---|---|
| `inventory_movements`, `inventory_stock_counts`, both audit tables | `SELECT`, `INSERT` (existing) | Existing |
| `inventory_reservations` | `SELECT`, `INSERT` | New |
| `order_action_requests` | `SELECT`, `INSERT`; `UPDATE`, `DELETE` removed | New |
| `order_status_history` | `SELECT`, `INSERT`; `UPDATE`, `DELETE` removed | New |

- In `runtime-user-grants.sql` only `v_append_only` and the comments change:

```sql
DECLARE v_append_only VARCHAR(255) ... DEFAULT 'admin_audit_events,auth_audit_events,inventory_movements,inventory_stock_counts,inventory_reservations,order_action_requests,order_status_history';
```

- The procedure must be installed again and called after the migration. Before that, the runtime account cannot insert into the new table, and the two order tables are still changeable.
- Privileges do not stop a cascade; F1 does.
- `orders` and `inventory_items` keep `UPDATE`, which `FOR UPDATE` needs. `FOR SHARE` needs only `SELECT`.
- The migration account and root can still change everything. That is outside this protection.

### 10.2 Audit

| Event | Admin audit | Other record |
|---|---|---|
| Staff change | `Succeeded`, in the same transaction, with status, version, lines and units | Action, history, ledger |
| Customer cancel, system expiry | None, as approved | Action, history, ledger |
| Staff refusal, including duplicate dispatch, `order_expired`, `reservation_missing` | `Denied`, separate transaction | None |
| Busy or unexpected error | `Failed`, separate transaction | Log |
| Unconfirmed commit | None: the outcome is not known | Error log with the request key |
| Repetition with the same key | None | Log |
| No-op | None | Action without a history row |

### 10.3 Staff notes

The cancellation note is checked only for its length today. The contact-detail check moves unchanged from `PoojaSamagri` to `Dharma.Shared`, so shops, inventory and orders use one rule.
An order note with an email address, a phone-like number or control characters other than line breaks and tabs is refused with `400 order_invalid`. Existing notes are not checked again.

### 10.4 Stock history and Admin Portal

| Area | Change |
|---|---|
| API default | `Reserved` and `Released` are left out, also from `totalCount`. `Dispatched` is included |
| `includeReservations=true` | All types, or the chosen ones |
| `type=reserved` or `released` without it | `400 inventory_query_invalid` (F5) |
| Entry | New `orderId` and `orderNumber`, null for staff movements |
| Actor name | Read only for administrators and owners. Today it is looked up for every user id, which would show **customer names** in the stock history |
| Portal | Labels, colours and reason texts; three filter entries; "Show reservations", which the filter switches on itself when `reserved` or `released` is chosen; three headings in `ConflictReview.tsx`, whose map must be complete or the build fails |

The **existing** portal shows an unknown type by its code in a default colour, so it keeps working with the new API.
The **existing** Admin API cannot read an unknown stored type and answers 500 for that product's history. It must be updated before the first order movement exists (§11.4).

## 11. Migration `AddInventoryReservations`

Directly after `20261218195916_AddOrderActions`. EF generates it from the mappings in §6.3. The order below is then set by hand and the guards are added. Type, collation and character set match the existing columns.

### 11.1 How the guards work

```sql
DROP TEMPORARY TABLE IF EXISTS `stage_b_guard`;
CREATE TEMPORARY TABLE `stage_b_guard` (`Found` bigint NOT NULL, CONSTRAINT `Refused_order_stock_history_exists` CHECK (`Found` = 0));
INSERT INTO `stage_b_guard` SELECT ...;      -- error 3819 with the constraint name if anything is found
DROP TEMPORARY TABLE `stage_b_guard`;
```

Creating a temporary table commits nothing and needs no stored procedure. The migration account needs `CREATE TEMPORARY TABLES`. The Up guard uses the name `Refused_unexplained_reserved_stock`.

### 11.2 Up

```sql
-- 1. Guard: nothing may be reserved yet
INSERT INTO `stage_b_guard` SELECT
    (SELECT COUNT(*) FROM `inventory_movements` WHERE `ReservedDelta` <> 0 OR `ReservedAfter` <> 0)
  + (SELECT COUNT(*) FROM `inventory_items` WHERE `ReservedQuantity` <> 0);

-- 2. order_status_history: no cascade (D5, F1)
ALTER TABLE `order_status_history` DROP FOREIGN KEY `FK_order_status_history_orders_OrderId`;
ALTER TABLE `order_status_history` ADD CONSTRAINT `FK_order_status_history_orders_OrderId`
  FOREIGN KEY (`OrderId`) REFERENCES `orders` (`Id`) ON DELETE RESTRICT;

-- 3. order_items
ALTER TABLE `order_items` ADD CONSTRAINT `AK_order_items_Id_OrderId_ProductId_Quantity`
  UNIQUE (`Id`, `OrderId`, `ProductId`, `Quantity`);

-- 4. orders
ALTER TABLE `orders` ADD `ReservationExpiresAtUtc` datetime(6) NULL;
ALTER TABLE `orders` ADD CONSTRAINT `CK_orders_reservation_deadline`
  CHECK (`ReservationExpiresAtUtc` IS NULL OR `Status` = 1);
CREATE INDEX `IX_orders_ReservationExpiresAtUtc` ON `orders` (`ReservationExpiresAtUtc`);

-- 5. inventory_reservations
CREATE TABLE `inventory_reservations` (
  `OrderItemId`  char(36) CHARACTER SET ascii COLLATE ascii_general_ci NOT NULL,
  `OrderId`      char(36) CHARACTER SET ascii COLLATE ascii_general_ci NOT NULL,
  `ProductId`    char(36) CHARACTER SET ascii COLLATE ascii_general_ci NOT NULL,
  `Quantity`     int NOT NULL,
  `CreatedAtUtc` datetime(6) NOT NULL,
  CONSTRAINT `PK_inventory_reservations` PRIMARY KEY (`OrderItemId`),
  CONSTRAINT `AK_inventory_reservations_OrderId_ProductId_Quantity` UNIQUE (`OrderId`, `ProductId`, `Quantity`),
  CONSTRAINT `CK_inventory_reservations_quantity` CHECK (`Quantity` > 0),
  CONSTRAINT `FK_inventory_reservations_order_items_Line` FOREIGN KEY (`OrderItemId`, `OrderId`, `ProductId`, `Quantity`)
    REFERENCES `order_items` (`Id`, `OrderId`, `ProductId`, `Quantity`) ON DELETE RESTRICT,
  CONSTRAINT `FK_inventory_reservations_orders_OrderId` FOREIGN KEY (`OrderId`)
    REFERENCES `orders` (`Id`) ON DELETE RESTRICT,
  CONSTRAINT `FK_inventory_reservations_inventory_items_ProductId` FOREIGN KEY (`ProductId`)
    REFERENCES `inventory_items` (`ProductId`) ON DELETE RESTRICT
) CHARACTER SET = utf8mb4;
CREATE UNIQUE INDEX `IX_inventory_reservations_OrderId_ProductId` ON `inventory_reservations` (`OrderId`, `ProductId`);
CREATE UNIQUE INDEX `IX_inventory_reservations_Line` ON `inventory_reservations` (`OrderItemId`, `OrderId`, `ProductId`, `Quantity`);
CREATE INDEX `IX_inventory_reservations_ProductId` ON `inventory_reservations` (`ProductId`);

-- 6. inventory_movements
ALTER TABLE `inventory_movements` ADD `OrderId` char(36) CHARACTER SET ascii COLLATE ascii_general_ci NULL;
ALTER TABLE `inventory_movements` ADD `OrderQuantity` int NULL;
ALTER TABLE `inventory_movements` ADD `OrderStockPhase` tinyint GENERATED ALWAYS AS (
  CASE WHEN CAST(`Type` AS BINARY) = 'Reserved' THEN 1
       WHEN CAST(`Type` AS BINARY) IN ('Released', 'Dispatched') THEN 2 END) STORED;
CREATE UNIQUE INDEX `IX_inventory_movements_OrderId_ProductId_OrderStockPhase`
  ON `inventory_movements` (`OrderId`, `ProductId`, `OrderStockPhase`);
CREATE INDEX `IX_inventory_movements_OrderId_ProductId_OrderQuantity`
  ON `inventory_movements` (`OrderId`, `ProductId`, `OrderQuantity`);
ALTER TABLE `inventory_movements` ADD CONSTRAINT `FK_inventory_movements_inventory_reservations_Order`
  FOREIGN KEY (`OrderId`, `ProductId`, `OrderQuantity`)
  REFERENCES `inventory_reservations` (`OrderId`, `ProductId`, `Quantity`) ON DELETE RESTRICT;
ALTER TABLE `inventory_movements` ADD CONSTRAINT `CK_inventory_movements_order_stock` CHECK (
  (CASE
    WHEN CAST(`Type` AS BINARY) = 'Reserved' THEN
      `OrderId` IS NOT NULL AND `OrderQuantity` IS NOT NULL AND `OrderQuantity` > 0
      AND `OnHandDelta` = 0 AND `ReservedDelta` = `OrderQuantity`
    WHEN CAST(`Type` AS BINARY) = 'Released' THEN
      `OrderId` IS NOT NULL AND `OrderQuantity` IS NOT NULL AND `OrderQuantity` > 0
      AND `OnHandDelta` = 0 AND `ReservedDelta` = -`OrderQuantity`
    WHEN CAST(`Type` AS BINARY) = 'Dispatched' THEN
      `OrderId` IS NOT NULL AND `OrderQuantity` IS NOT NULL AND `OrderQuantity` > 0
      AND `OnHandDelta` = -`OrderQuantity` AND `ReservedDelta` = -`OrderQuantity`
    ELSE `OrderId` IS NULL AND `OrderQuantity` IS NULL AND `ReservedDelta` = 0
  END) IS TRUE);   -- IS TRUE: added in step B1. MySQL refuses a bare CASE in a CHECK with error 3812 (§17.1)

-- 7. order_action_requests
ALTER TABLE `order_action_requests` DROP CHECK `CK_order_action_requests_operation`;
ALTER TABLE `order_action_requests` ADD CONSTRAINT `CK_order_action_requests_operation` CHECK (
  CAST(`Operation` AS BINARY) IN ('confirm', 'start_processing', 'ready', 'dispatch', 'cancel', 'expire')
  AND (CAST(`Operation` AS BINARY) <> 'expire' OR CAST(`ActorType` AS BINARY) = 'System'));
```

No existing value is changed. MySQL rebuilds `inventory_movements` and blocks writes to it meanwhile.

### 11.3 Down

Both APIs must be stopped, because the guard sees only the moment it runs.

```sql
-- 1. Guard, before any schema change
INSERT INTO `stage_b_guard` SELECT
    (SELECT COUNT(*) FROM `inventory_reservations`)
  + (SELECT COUNT(*) FROM `inventory_movements` WHERE `OrderId` IS NOT NULL OR `OrderStockPhase` IS NOT NULL)
  + (SELECT COUNT(*) FROM `orders` WHERE `ReservationExpiresAtUtc` IS NOT NULL)
  + (SELECT COUNT(*) FROM `order_action_requests` WHERE `Operation` IN ('dispatch', 'expire'));

-- 2. order_action_requests; also fails by itself if such an action exists
ALTER TABLE `order_action_requests` DROP CHECK `CK_order_action_requests_operation`;
ALTER TABLE `order_action_requests` ADD CONSTRAINT `CK_order_action_requests_operation`
  CHECK (CAST(`Operation` AS BINARY) IN ('confirm', 'start_processing', 'ready', 'cancel'));

-- 3. inventory_movements
ALTER TABLE `inventory_movements` DROP CHECK `CK_inventory_movements_order_stock`;
ALTER TABLE `inventory_movements` DROP FOREIGN KEY `FK_inventory_movements_inventory_reservations_Order`;
DROP INDEX `IX_inventory_movements_OrderId_ProductId_OrderQuantity` ON `inventory_movements`;
DROP INDEX `IX_inventory_movements_OrderId_ProductId_OrderStockPhase` ON `inventory_movements`;
ALTER TABLE `inventory_movements` DROP COLUMN `OrderStockPhase`;
ALTER TABLE `inventory_movements` DROP COLUMN `OrderQuantity`;
ALTER TABLE `inventory_movements` DROP COLUMN `OrderId`;

-- 4. inventory_reservations, empty according to the guard
DROP TABLE `inventory_reservations`;

-- 5. orders
DROP INDEX `IX_orders_ReservationExpiresAtUtc` ON `orders`;
ALTER TABLE `orders` DROP CHECK `CK_orders_reservation_deadline`;
ALTER TABLE `orders` DROP COLUMN `ReservationExpiresAtUtc`;

-- 6. order_items
ALTER TABLE `order_items` DROP KEY `AK_order_items_Id_OrderId_ProductId_Quantity`;

-- 7. order_status_history
ALTER TABLE `order_status_history` DROP FOREIGN KEY `FK_order_status_history_orders_OrderId`;
ALTER TABLE `order_status_history` ADD CONSTRAINT `FK_order_status_history_orders_OrderId`
  FOREIGN KEY (`OrderId`) REFERENCES `orders` (`Id`) ON DELETE CASCADE;
```

**Down is refused if at least one of these exists:** a reservation; a movement of an order; an order with a deadline; a `dispatch` or `expire` action. There is no switch to override it. Corrections are then made with a new migration.

After Down, the grants script of the older version must be installed and called. The newer one is safe too: its list may name a table that does not exist.

### 11.4 Order and recovery

- **Deploy:** backup → stop both APIs → migration → install and call the grants script → Admin API and `Dharma.Api` → portal.
- **A failure halfway** leaves a partial schema, because MySQL commits each schema statement at once, and running Up again then fails on the parts that already exist. Recovery is restoring the backup. The guards only prevent the predictable failures.
- **Application rollback** to stage A is safe only while no order movement exists. Besides the history error (§10.4), stage A code could cancel a confirmed order without releasing its stock. For `Pending` orders with a deadline the CHECK stops it.
- **Development:** `Dharma.Api` applies pending migrations when it starts in Development, and `dotnet ef` falls back to the Development database if no connection string is set. Once the migration file exists, neither may be run without the isolated connection string.

## 12. `[R]` requirements and their proof

All on the isolated server (3307), only after approval, in databases created and dropped by the tests. Expected MySQL errors: 1062 duplicate, 1142 no privilege, 1451 parent in use, 1452 no parent, 3105 generated column, 3819 CHECK.

Common data: order `O1` with line `L1` (product `P1`, quantity 3) and its reservation; order `O2` with line `L2` (product `P2`, quantity 1).

| # | Requirement | Proof |
|---|---|---|
| **[R1]** | Migration, model and snapshot agree | `dotnet ef migrations has-pending-model-changes` reports none. `information_schema` (`COLUMNS`, `STATISTICS`, `KEY_COLUMN_USAGE`, `REFERENTIAL_CONSTRAINTS`, `CHECK_CONSTRAINTS`) matches §6.2 by name and column order |
| **[R2]** | A reservation must match its order line | `INSERT INTO inventory_reservations VALUES ('L2', …)` once each with order `O1`, product `P1` and quantity 2: 1452 each time. The correct row succeeds |
| **[R3]** | A movement must match its reservation, quantity included | Insert a `Reserved` movement for (`O1`, `P2`, 3), (`O2`, `P1`, 3) and (`O1`, `P1`, 2), with matching deltas: 1452 each time |
| **[R4]** | Never both outcomes, never twice | Insert `Released`, then `Dispatched`, for (`O1`, `P1`) with **different** request keys and movement numbers: 1062 naming `…_OrderStockPhase`. The same for the reverse order, two releases, two dispatches and two `Reserved` |
| **[R5]** | [R4] holds for simultaneous transactions **without** the order lock | Connection A inserts `Released` without commit; B inserts `Dispatched` and waits. A commits: B gets 1062, and its balance change is gone after rollback. Again with A rolling back: B succeeds |
| **[R6]** | The generated column is right and cannot be written | `SELECT Type, OrderStockPhase` for all eight types gives null, 1 or 2. `INSERT … (OrderStockPhase) VALUES (1)`: 3105 |
| **[R7]** | The CHECK on movements refuses every wrong combination, nulls included | One insert per wrong case: each order type without `OrderId`, without `OrderQuantity`, with a wrong sign or delta; a `Receipt` with `OrderId`, with `OrderQuantity` or with `ReservedDelta = 1`: 3819 each time |
| **[R8]** | Deadlines only on `Pending` orders | `UPDATE orders SET Status = 2` with a deadline: 3819. With `ReservationExpiresAtUtc = NULL` in the same statement: succeeds |
| **[R9]** | `expire` only by the system | Insert `expire` with actor `Admin`, and the operation `Expire`: 3819. `expire` by `System` and `dispatch` by `Admin` succeed |
| **[R10]** | No history can be deleted by cascade, also not by the runtime account | On the **old** schema, as runtime account: `DELETE FROM orders` for an order with only history deletes the history; this confirms F1. After Up: 1451, rows unchanged. `DELETE_RULE` is `RESTRICT` for every foreign key in §6.2 |
| **[R11]** | The runtime account can only add to the three tables | After the grants call: `UPDATE` and `DELETE` on each: 1142. `INSERT`, and `FOR SHARE`, `FOR UPDATE`, `SKIP LOCKED` on shop, order and inventory succeed. `SHOW GRANTS` matches. Start also from an account with the old grants |
| **[R12]** | Up keeps existing data | Before and after, for `orders`, `order_items`, `order_status_history`, `order_action_requests`, `inventory_items` and `inventory_movements`: every existing column of every row, ordered by primary key, is identical. Each value is written as its length and bytes, null as its own marker, and the SHA-256 of the result is compared too. New columns are all null. Data includes legacy orders in every status and all five staff movement types |
| **[R13]** | Up refuses unexplained reserved stock | `UPDATE inventory_items SET ReservedQuantity = 1`, then Up: 3819 naming `Refused_unexplained_reserved_stock`. `SHOW CREATE TABLE` unchanged, migration not recorded |
| **[R14]** | Down refuses real history and changes nothing | Four databases, each with exactly one of the conditions of §11.3: 3819 naming `Refused_order_stock_history_exists`. `SHOW CREATE TABLE` of all tables and all row counts unchanged; migration still recorded |
| **[R15]** | Up, Down, Up works | `SHOW CREATE TABLE` after Down equals the state before Up, and after the second Up equals the first, apart from `AUTO_INCREMENT` and index order. On an empty database and with the data of [R12] |
| **[R16]** | EF writes in a valid order | One `SaveChanges` with a new order, items, reservations, balance and `Reserved` movements succeeds. Another with `Released`, status, history and action succeeds |
| **[R17]** | `SKIP LOCKED` does not wait | Connection A holds `O1`; `SELECT … WHERE Id = 'O1' FOR UPDATE SKIP LOCKED` on B returns no row while A still holds the lock |
| **[R18]** | The guard does not commit or remain | In a transaction: insert a row, run the guard, roll back: the row is gone. After a refusal, a second Up or Down on the same connection works as before |

### 12.1 Concurrency tests of the application

Races are steered by held locks, not waiting times. No mocks.

| # | Case | Expected |
|---|---|---|
| 1 | Two, then many orders for limited stock | Never more reserved than on hand |
| 2 | Same products in opposite order | No deadlock |
| 3 | Every pair of §8.7, in both orders of arrival | As listed; stock settled once |
| 4 | Same action twice in parallel, with one key and with two | One change |
| 5 | Two, then four workers on the same orders | Each order closed once |
| 6 | Worker meets a locked order | Skipped; closed in the next run |
| 7 | Deactivation against confirmation and worker | No deadlock; confirmed orders stay |
| 8 | Reactivation before the worker; reactivation while the worker holds the shop | Order stays; reactivation waits and the order is closed |
| 9 | Reserve, release and dispatch against receipt, adjustment, write-off and count | Balance and ledger agree; staff never go below reserved |
| 10 | Lock timeout, forced deadlock | Retry, then `order_busy`; nothing half saved |
| 11 | Connection lost before and after the commit, for each sequence in §8 | Correct outcome; stock changed once |
| 12 | Host restart between two worker runs | No double release |
| 13 | Random mix of all actions | Reconciliation finds nothing |

Further tests: failure after each step (nothing saved); calls without a transaction or lock; deadline one microsecond before, at and after; legacy orders; worker disabled, failing and shutting down, with each health state; every row of §10.2; notes; history filters and no customer names; portal labels, filter and unknown types.

### 12.2 Reconciliation queries

Each must return no row:

1. `ReservedQuantity` differs from the sum of the product's held reservations.
2. `OnHandQuantity` or `ReservedQuantity` differs from the sum of the ledger deltas.
3. A reservation has no `Reserved` movement.
4. Status and state disagree: `Cancelled` but held; `OutForDelivery` or `Delivered` but not dispatched; `Pending` to `ReadyForDelivery` but settled. Legacy orders are excluded.
5. Only some lines of an order are reserved, or its lines have different outcomes.
6. A `Pending` order has a reservation but no deadline.
7. The product of a reservation, or the shop of its movement, belongs to another shop than the order.

## 13. Compatibility and regression

| Area | Effect |
|---|---|
| Stage A rules | Same, plus the checks in §7.3. Processing, ready and cancel stay available for legacy orders |
| Stage A code | `OrderActionService`, its contracts and store are extended: two actions, deadline, lock registry, a system actor. Existing stored codes, keys and fingerprints do not change |
| Stage A tests | `OrderActionMySqlTests` and `OrderActionApiMySqlTests` confirm orders without reservations; **their seed data must get reservations**. Their assertions stay |
| Migration tests | `OrderActionMigrationMySqlTests` expects to delete nothing from `orders` with actions; still true. Tests that assume `AddOrderActions` is the latest migration must name it instead |
| Architecture tests | Extend deliberately: append-only list (`LedgerProtectionTests`); users of the order store, action records and `orders` (`OrderActionStoreAccessTests`); files with inventory tables (`InventoryStoreAccessTests`) |
| Grants tests | Fixed table lists in `RuntimeGrantsMySqlTests` |
| Staff inventory operations | Unchanged. Their movements get null in the new columns |
| Customer API and app | No contract change. Placing orders works as before; history reads are unaffected |
| Portal | §10.4. Five staff operations unchanged |

## 14. Risks and open points

No known technical concern prevents a safe implementation. What remains:

1. **Resolved in step B1:** Down of the stage A migration had no guard and would have deleted recorded order actions. It is now refused with `Refused_recorded_order_actions_exist` while `order_action_requests` has a row (§17.3).
2. **Between stages B and C new orders cannot be confirmed**, because checkout does not reserve yet. Stage B must not be released alone.
3. **The guarantee in §5 is per reservation.** Uniform outcomes for a whole order rest on the order lock, version and transaction (§5.3).
4. **Duplicate dispatch differs from the other actions.** Confirm, process, ready and cancel still answer 200 when the order is already in the target status. This follows D3 and changes Doc 28 §13.4.
5. **Orders ended at `OutForDelivery`.** Since 2026-12-21 the action `deliver` sets `Delivered` (doc 28 §20.8); without any stock effect; a failed delivery stays `OutForDelivery`, and it or a return has no way back into stock yet.
6. **Orders can no longer be deleted**, not even by an administrator with database access, without first removing history. A later data-erasure requirement would need anonymisation instead.
7. **Partial dispatch or shortages** (M4b) need a schema change, because the index allows one outcome per reservation.
8. **`inventory_movements` is rebuilt.** The duration grows with the table; measure it on a copy before a production migration.

The migration in §11 and point 1 were approved on 2026-12-19.

## 15. Implementation sequence after approval

**Step B1, migration only:**

1. Set `CONNECTIONSTRINGS__DEFAULT` to a new `dharma_it_*` database on 127.0.0.1:3307 and verify the server's UUID.
2. Add records, constants, the three enum values with their codes, mappings and the append-only guard.
3. Generate `AddInventoryReservations`; confirm that it contains only the operations of §11.
4. Set the order of §11, add both guards, and review the generated SQL script for Up and Down.
5. Extend the grants script.
6. Write and run the proofs [R1]–[R18], then the architecture, grants and existing migration tests.
7. Run all backend suites. Report and **stop for review**.

**Then, each after approval of the one before:**

| Step | Content |
|---|---|
| B2 | Stock rules, `IOrderInventory`, lock registry, with concurrency tests |
| B3 | Confirm, cancel, late confirm, dispatch; audit; shared note check |
| B4 | Expiry service, worker, health check |
| B5 | Stock history API and portal |

Stage C does not start with any of these.

## 16. Documents

| Document | Now | After approval of the migration |
|---|---|---|
| Doc 28 | Status, §17 and new §20.7 with the approved decisions and the points they change | Sections 5, 6, 7.3, 7.4, 10.2–10.5, 11, 13, 14 and 15 |
| `AI_PROJECT_STATUS.md` | D1–D5 approved, migration awaiting approval | Implementation and test results, once they exist |

## 17. Step B1: implementation and evidence (2026-12-19, accepted)

Isolated server 127.0.0.1:3307, MySQL 8.4.11, UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e`. Evidence: `test-results/stage-b1/20261219_104515/` (`proofs.txt`: every
statement with its expected and actual error; `up.sql`, `down.sql`; `ef-up-down-up.txt`; a TRX file per suite).

### 17.1 Difference from the approved SQL

**`CK_inventory_movements_order_stock` is `(CASE … END) IS TRUE` instead of `CASE … END`.** MySQL refused the approved text with error 3812, "An
expression of non-boolean type specified to a check constraint", because it requires a boolean operator at the top. The rules inside are unchanged. Compared
on MySQL over 2,500 combinations of type, order, quantity and deltas, nulls included: the approved expression is true for 41, false for 2,459 and never
null, and the constraint accepts exactly those 41.

### 17.2 Results of [R1]–[R18]

| # | Result | Observed |
|---|---|---|
| R1 | Passed | No pending model change; columns, indexes, foreign keys and checks as in §6.2 |
| R2 | Passed | 1452 for a wrong order, product and quantity, and for a product without inventory; 3819 for quantity 0; 1062 for a second reservation; 1451 for changing or deleting a reserved line |
| R3 | Passed | 1452 for a wrong order, product or quantity, for all three types; 1451 for deleting a reservation with movements |
| R4 | Passed | 1062 on `…_OrderStockPhase` for all five pairs, with different request keys |
| R5 | Passed | Four runs (both orders; first commits or rolls back). The second transaction waited on that index; then 1062 and nothing of it left, or success |
| R6 | Passed | Null for the five staff types, 1 for `Reserved`, 2 for `Released` and `Dispatched`; 3105 for insert and update |
| R7 | Passed | 3819 for 34 wrong combinations |
| R8 | Passed | 3819 for every status but `Pending`; clearing the deadline in the same statement succeeds |
| R9 | Passed | 3819 for `expire` by staff or customers and for other spellings |
| R10 | Passed | F1 confirmed: on the old schema, the runtime account deleted history through the cascade. Now 1451, for root too |
| R11 | Passed | 1142 for `UPDATE`, `DELETE` and `TRUNCATE` on the three tables; inserts and locks work; old grants are removed |
| R12 | Passed | All values of the six tables identical after Up, Down and Up; the comparison detects an empty text changed to null |
| R13 | Passed | 3819 for reserved units in the balance and in the ledger; nothing changed, not recorded |
| R14 | Passed | 3819 for each of five cases (`dispatch` and `expire` separately); nothing changed, still recorded |
| R15 | Passed | Empty and with data, in the tests; empty also with `dotnet ef database update` |
| R16 | Passed | Both `SaveChanges`; a late dispatch fails as a whole with 1062 |
| R17 | Passed | No row while the lock was held; `NOWAIT` confirmed the lock with 3572 |
| R18 | Passed | Guard rolled back with its transaction; refused and repeated on one connection |

### 17.3 Other results

- **Stage A guard:** with one recorded action Down is refused (3819, `Refused_recorded_order_actions_exist`) and nothing changes; with an empty table it
  works. A rollback past both migrations undoes `AddInventoryReservations` and then stops at `AddOrderActions`, keeping the actions.
- **Suites:** Unit 804 passed. Architecture 30 passed. Admin API 445 passed, 1 skipped (it needs a copy of the Development database). Integration 121
  passed. None failed. Full rebuild with warnings as errors: 0 warnings, 0 errors.
- **The history filter still accepts only the five staff types.** The new enum values would have made `type=reserved` valid before step B5 defines its
  meaning (F5); an existing test caught this.
- **Existing tests changed for the new schema:** two inventory migration tests now name the schema they test or write the old columns; the stage A migration
  test finds its migration by name; the lists of append-only tables and of movement codes are longer. No existing behavioural assertion was removed.

## 18. Step B2: implementation and evidence (2026-12-19, accepted)

The stock rules, `IOrderInventory` and the lock registry exist and are tested. **In step B2 nothing called them:** no endpoint, order action, worker or checkout
changed stock of an order. Evidence: `test-results/stage-b2/20261219_121311/` (build output, a TRX file per suite, `mutations.txt`).

### 18.1 What was built

| Part | Where |
|---|---|
| Contract | `Dharma.Shared/Abstractions/OrderInventory.cs` |
| Calculations, reason codes, request keys and fingerprints | `PoojaSamagri/Domain`: `InventoryStock`, `InventoryReasons`, `InventoryOrderRequest` |
| State from the ledger | `PoojaSamagri/Application/OrderStockLedger.cs` |
| Service and store contract, both internal | `PoojaSamagri/Application`: `OrderInventoryService`, `IOrderInventoryStore` |
| MySQL store and lock registry, both internal | `Dharma.Infrastructure/Persistence`: `EfOrderInventoryStore`, `TransactionLockRegistry` |

`EfOrderActionStore` now records its shop and order locks in the registry instead of a list of its own; the order actions behave as before.

### 18.2 Decisions made while building

- **Additions to the contract of §7.2:** the enum `OrderStockActorType` (Admin, Partner, Customer, System), which `OrderStockActor` needs, and
  `OrderStockCorruptException`, so that callers can tell contradictory records from a programming error. The four methods are unchanged.
- **Fingerprint:** SHA-256, in lower-case hex, of `reserve|release|dispatch`, order id, product id and quantity, joined with `|`.
- **Contradictory records** are logged as an error (event 3111) and refused by all four methods. Nothing is repaired.
- Staged rows that are not saved yet count for the state, so repeating a call before the save finds the first one.
- `ReserveAsync` requires exactly the lines of the order and throws if the order was ever reserved, also after a release.
- The order of locks is checked before the statement is sent: shop, order, then inventory rows in ascending order of `ProductId`.

### 18.3 Results

All on the isolated server 127.0.0.1:3307 (MySQL 8.4.11, UUID as in §17). `OrderInventoryMySqlTests` has 36 test cases; its races wait until MySQL reports the
blocked lock, not for a fixed time.

| Subject | Observed |
|---|---|
| Reserve | One and several lines; on hand and version unchanged; all or nothing, every refused product named, also if the caller commits after a refusal |
| Release, dispatch | Exact quantities, once; the version changes only on dispatch; released stock cannot be dispatched, nor the reverse |
| Corrupt records | Five kinds of contradictory rows, and a balance below the reservation: refused, nothing changed |
| Locks | Refused without a transaction, with `REPEATABLE READ`, without shop or order lock, with another shop, and in the wrong order; never reused in a later transaction or another scope |
| Last units, 12 orders at once | Never more reserved than on hand; the second decides on the new balance |
| Same products in opposite order | Second waits, no deadlock |
| Release against dispatch | One outcome, in both orders, with commit and rollback of the first. With the order lock skipped on purpose, MySQL refuses the second with 1062 |
| Failure, unconfirmed commit | Nothing half saved; a new transaction finds the true state; stock changed once |
| Orders and staff at once | Reconciliation (§12.2, 1 to 3 and 5) finds nothing; staff never go below the reserved units |
| Runtime account | Full cycle works; `UPDATE`, `DELETE` and `TRUNCATE` on reservations and movements refused with 1142 |

Ten deliberate defects, one at a time, were each detected by these tests (`mutations.txt`).

**Suites:** Unit 816 passed. Architecture 32 passed. Admin API 481 passed, 1 skipped (it needs a copy of the Development database). Integration 121 passed. None
failed. Full rebuild with warnings as errors: 0 warnings, 0 errors.

### 18.4 Open for later steps

- The service does not check the status or the deadline of the order. The order actions do that in B3.
- From §12.1, only cases 1, 2 and 9 are covered, and 3 and 11 only for the service itself. The others need the order actions and the worker.
- Checkout creates its order in the same transaction, so there is no order row to lock. Stage C has to define how the registry learns of it.

## 19. Step B3: implementation and evidence (2026-12-19, accepted)

Confirming, cancelling and the new dispatch now work with the reserved stock, as in §7.3, §8.1–§8.3, §8.6 and §10.2–§10.3. No migration and no schema change.
Evidence: `test-results/stage-b3/20261219_131140/` (build output, a TRX file per suite, `mutations.txt`).

### 19.1 What was built

| Action | Effect on the stock | Endpoint |
|---|---|---|
| Confirm | None; the reservation must be held (`409 reservation_missing`) | Unchanged |
| Confirm at or after the deadline | The system cancels the order and releases the stock; after the commit `409 order_expired` | Unchanged |
| Cancel, staff and customer | Releases what is held; nothing for an order from before reservations | Unchanged |
| Dispatch | Takes the reserved units off the stock | New: `POST …/orders/{id}/dispatch` for administrators and for shop owners |

- `OrderActionService` calls `IOrderInventory` in its own transaction, after the shop and order locks. The inventory service still saves and repeats nothing.
- **Late confirmation.** The transaction returns the refusal as its result, is committed, and only then does the service raise `order_expired`.
- `EfOrderActionStore` removes the deadline with every status change.
- The success audit of a cancellation or dispatch also holds `stockLines` and `stockUnits`.
- The contact-detail check is now `ContactDetails` in `Dharma.Shared`, moved unchanged. Shops, inventory notes and order notes use it.

### 19.2 Behaviour to know

- A refusal stores nothing, so a repeated refused request is checked again and audited as `Denied` again. This includes `order_expired`. It is the rule of stage A.
- Confirming an order that someone else cancelled answers `412`, or `409 order_state_conflict` with the current version. Only an order closed by `system:expire` answers `order_expired`.
- Contradictory stock records stop the action: 500, audited as `Failed`, nothing changed.
- Dispatch works in an inactive shop, because the order was confirmed before.

### 19.3 Results

All on the isolated server 127.0.0.1:3307. `OrderStockActionMySqlTests` has 46 test cases.

| Subject | Observed |
|---|---|
| Deadline | One microsecond before: confirmed. Exactly at it and one after: expired, released, `409` |
| Late confirmation | Another connection sees `Pending` before the commit and `Cancelled` after it, before the answer. Repeated, 8 at once, or with a lost commit: one release |
| Customer cancellation | Own `Pending` order only; stock released once; no audit; also after the deadline |
| Staff cancellation | From each of the four statuses, by administrator and owner; on hand unchanged; notes with contact details or control characters refused |
| Dispatch | Both routes over HTTP; same key gives the same answer; 8 with different keys: one success, seven `409` |
| Races | Confirm against customer cancellation, dispatch against staff cancellation, in both orders |
| Unconfirmed commit | Saved and not saved, for dispatch and both cancellations: stock settled once. After `503` the original key returns the answer |
| Failure | A refused ledger entry undoes order, history, action, stock and success audit |
| 192 requests at once on 24 orders | Every order changed once; reconciliation (§12.2, 1 to 6) finds nothing |
| Runtime account | Every action works with its privileges |

Twelve deliberate defects, one at a time, were each detected by these tests (`mutations.txt`).

**Existing tests:** orders in `OrderActionMySqlTests` and `OrderActionApiMySqlTests` now have reserved stock, as §13 requires. No assertion was removed or weakened.

**Suites:** Unit 825 passed. Architecture 32 passed. Admin API 530 passed, 1 skipped (it needs a copy of the Development database). Integration 122 passed.
None failed. Full rebuild with warnings as errors: 0 warnings, 0 errors.

### 19.4 Open for later steps

- **B4:** orders expire only when somebody tries to confirm them. Orders of inactive shops stay open. *(Done in step B4, §20.)*
- **B5:** `Reserved` and `Released` still appear in the stock history. A customer's cancellation is a movement by that customer, and the history shows
  **administrators** the name of whoever made a movement, so they would see customer names there. Shop owners see no names. §10.4 changes both. *(Done in step B5, §21.)*
- **Stage C:** checkout does not reserve yet, so new orders cannot be confirmed. Stage B must not be released alone (§14, point 2).

## 20. Step B4: implementation and evidence (2026-12-19, accepted)

The customer API now closes pending orders that were not confirmed in time, and pending orders of inactive shops, as in §8.4, §8.5 and §9. No migration and no
schema change. Evidence: `test-results/stage-b4/20261219_160109/` (build output, a TRX file per suite, `mutations.txt`).

### 20.1 What was built

| Part | Where | Task |
|---|---|---|
| `OrderExpiry` | `Order.Application`, internal | Decides whether and why the system closes an order, and records it. **The late confirmation of step B3 uses it too**, so the two cannot differ |
| `ReservationExpiryService` | `Order.Application` | One run: reads the candidates and closes each in its own scope and transaction |
| `EfReservationExpiryStore` | `Dharma.Infrastructure`, internal | The two candidate queries and the earliest overdue deadline. Read only |
| `TryLockOrderAsync` | `IOrderActionStore` | The order lock with `SKIP LOCKED`, entered in the lock registry like the waiting one |
| `ReservationExpiryWorker` | `Dharma.Api` only | Timing |
| `ReservationExpiryHealthState`, `ReservationExpiryHealthCheck` | `Dharma.Api` | What the worker of this process achieved, and what `/health/ready` says about it |

| Setting (`ReservationExpiry:`) | Default | Allowed |
|---|---|---|
| `Enabled` | On; off in Development and Test | On needs `ConnectionStrings:Default` |
| `IntervalSeconds` | 60 | 1–3,600. A random part of up to 10 % is added |
| `PageSize` | 100 | 1–1,000 |
| `MaxOrdersPerRun` | 500 for each query | 1–10,000 |

Invalid settings stop the host from starting. The first run follows the start within 10 % of the interval.

### 20.2 Decisions made while building

- **An unconfirmed commit is settled in the same run.** §8.4 left it to the next run; the approved brief for this step asks for a fresh transaction. The next
  attempt waits for the order lock instead of skipping, because the holder may be the lost transaction itself, and then looks for the action of this run.
  At most three attempts, the limit of the order actions.
- **Deadlocks and lock timeouts** are repeated within the same limit. Every other error leaves the order for the next run.
- **The two queries never return the same order:** the second one takes only deadlines still ahead. Under the locks both causes are checked, whichever query found the order.
- **A deadline without reserved stock** is skipped with a warning and left as it is. No service creates such an order. A late confirmation still cancels it, as in step B3.
- **An order held by someone else** is skipped. That neither raises nor resets its failures in the health check.

### 20.3 Health

`reservation-expiry` is part of `/health/ready` and is at worst *Degraded*. Then `/health/ready` answers `Degraded` with HTTP **200**, the ASP.NET Core default, so load
balancers do not take the instance out. **An alarm must read the body, not the status code.** `/health/live` is unaffected.

| Degraded when | Healthy again |
|---|---|
| Disabled in Production (also a warning at startup) | After enabling it |
| No completed run for 5 intervals | After a completed run |
| 3 runs in a row not completed | After a completed run |
| One order failed 5 times in a row | When it no longer fails |
| An order was more than 15 minutes overdue at the end of the last completed run, or has become so since | After a run that leaves no such order |

### 20.4 Results

All on the isolated server 127.0.0.1:3307. `ReservationExpiryMySqlTests` has 48 test cases on MySQL. `ReservationExpiryWorkerTests` and `ReservationExpiryHostTests` cover
timing, health and settings; `ReservationExpiryProductionHostTests` starts the real customer host in the Production environment on the isolated MySQL and Redis.

| Subject | Observed |
|---|---|
| Deadline | One microsecond before: untouched. Exactly at it and one after: closed, stock released once. Orders without a deadline are never selected |
| Inactive shop | `Pending` closed with `shop_inactive`. `Confirmed`, `Processing` and `ReadyForDelivery` untouched |
| Reactivation | Committed before the lock, or in progress: the order stays. During the cancellation: the reactivation waits |
| Locks | Shop shared, order exclusive, products exclusive in ascending order; no gap locks on them, nothing on other orders |
| Several workers | Two on one order, with and without overlap: closed once. Four at once on 40 orders with the same products: 40 closed in total, none twice |
| Against confirm, staff and customer cancellation | In both orders of arrival: one release |
| Deadlock, lock timeout | Real MySQL errors 1213 and 1205: repeated, closed once |
| Unconfirmed commit | Saved and not saved, for both causes: closed once, with one correlation id |
| Database unreachable | The run ends without an exception, also in the middle of a batch; the next one does the rest |
| An order that always fails | Order, history, action and stock unchanged in 5 runs; all others closed in the first |
| Shutdown and restart | No order half done; the next process goes on; nothing released twice |
| Runtime account | Has every privilege the worker needs |

26 deliberate defects, one at a time, were each detected by these tests. `mutations.txt` has 23 of them. Its lines for M9, M17 (did not compile) and M18 (its test run hung and was
stopped, so "SURVIVED" is no result) are replaced by `mutations-rerun.txt`; the tests that hung now have a time limit.

**Suites:** Unit 825 passed. Architecture 35 passed. Admin API 578 passed, 1 skipped (it needs a copy of the Development database). Integration 150 passed. None failed. Full rebuild with warnings as errors: 0 warnings, 0 errors.

### 20.5 Open

- **More than 500 orders that always fail** would fill every run and hold up later ones. The health check reports it long before.
- **A shop or product row that is locked for a long time** costs up to 15 seconds per order and run (three lock waits of 5 seconds).
- **The health state belongs to one process.** An instance whose own worker fails is degraded even if another instance closes the orders.
- **Server clocks must be synchronised** (§9).
- **Stage C** as in §19.4. Until checkout reserves stock, no new order has a deadline, so the worker has nothing to do.

## 21. Step B5: implementation and evidence (2026-12-19, awaiting review)

The stock history of §10.4, in the two existing endpoints `GET {scope}/inventory/{productId}/movements` (administrators and shop owners) and in the
existing *Movement history* tab of the portal. No migration, no schema change, no new endpoint, and no change to stock rules, order actions or the worker.
Evidence: `test-results/stage-b5/20261219_164841/`.

### 21.1 What is shown

| Request | Answer |
|---|---|
| Without `includeReservations`, or `false` | Everything except `reserved` and `released`. They are missing from `totalCount` too, so pages are never short |
| `includeReservations=true` | Everything, or the chosen types |
| `type=dispatched` | Always allowed. `Dispatched` is never hidden |
| `type` contains `reserved` or `released`, without the parameter | `400 inventory_query_invalid`, field `type`: "The types reserved and released need includeReservations=true." |

Movement numbers count every movement, so hidden ones leave gaps in the list.

### 21.2 Privacy

- **The stock history never names a customer**, to anybody. `actorName` is filled only for administrators, and only if the movement's actor type is `Admin` or `Partner`.
  What counts is the role in which the person acted: a shop owner who cancels an order as its customer is not named.
- The rule is applied twice on the server: the query joins `users` only for staff movements, and the service checks the actor type again. The portal checks a third time.
- Of an order, only its id and number are read. Customer id, contact name, phone number and address are neither read nor returned. An architecture test fixes this.
- The note is free text of staff. New notes with an email address or phone-like number are refused (§10.3), but a name typed by staff cannot be recognised.

### 21.3 Contract

Added to each entry: `orderId` and `orderNumber`, null except for `reserved`, `released` and `dispatched`. Nothing was removed or renamed.

A stored type or actor type that the running version does not know is answered as `unknown` (before, `500` for the whole history). It is shown by default, never counted as
another type, and `type=unknown` is not a valid filter. Reasons are passed on as stored.

| Code | Label in the portal | | Reason | Label |
|---|---|---|---|---|
| `reserved` | Reserved | | `order_cancelled` | Order cancelled |
| `released` | Released | | `reservation_expired` | Reservation expired |
| `dispatched` | Dispatched | | any unknown reason | Unknown reason (code) |
| `unknown`, or any other code | Unknown type, with the code if there is one | | | |

### 21.4 Portal

- The switch **Show reservations** is off at first and acts at once, with one request, from page 1. Type, time range and page size stay.
- Applying the type *Reserved* or *Released* turns it on. Turning it off gives up such a type, so the portal never sends the refused combination. *Clear* turns it off.
- An entry of an order shows "Order" and the order number. Labels and colours of the new types, reason texts, and the complete map in `ConflictReview.tsx`.

### 21.5 Results

All on the isolated server 127.0.0.1:3307. `InventoryHistoryMySqlTests` (7, over HTTP on MySQL, both routes) builds a product with ten movements: the customer cancels, the owner
dispatches, an order expires and an administrator cancels, through the real order actions.

| Subject | Observed |
|---|---|
| Default, filters, paging | As in §21.1 for both routes; no overlap and no short page; the total excludes hidden movements |
| Privacy | Customer name, contact name, phone numbers, address and customer id were present in the database and in no answer, also for a customer who has the shop owner role. The store returns no customer name even when names are asked for |
| Other shops | `404` for another owner, also with their own shop in the route or a `shopId` parameter; `403` for the wrong role, `401` without a token |
| Unknown stored type, reason and actor | `200`, `unknown`, not matched by any type filter |
| Reading | Whole database identical before and after |
| Browser | Chromium against the real Admin API in Test, administrator and shop owner: 76 of 76 checks, no console message |

Six deliberate defects, one at a time, were each detected (`mutations.txt`). The architecture rule on readers of `orders` now names the stock history's store, and a new rule limits it to reading the order number.

**Suites:** Unit 834 passed. Architecture 36 passed. Admin API 585 passed, 1 skipped (it needs a copy of the Development database). Integration 150 passed. Portal 512 passed, twice. None failed.
Full rebuild with warnings as errors: 0 warnings, 0 errors.

### 21.6 Open

- **Stage C** as in §19.4: checkout does not reserve yet. In the tests the reservation itself is therefore seeded; releases and dispatches come from the real order actions,
  except a customer's cancellation in the browser test, which would need the customer API.
- **Order number for shop owners.** They see it for orders of their own shop only, which they can also open as an order.
- **Deployment order.** The new Admin API must run before the first order movement exists (§11.4); it also accepts types that later versions add.
