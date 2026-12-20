# 28-C Checkout Integration (Phase 6, stage C)

**Status (2026-12-20).** Stages C1A (lock proofs) and C1B (lock registry) are implemented and accepted. Stage C2 (checkout service) is implemented and accepted.
Stage C3 (customer API) is implemented and accepted. Stage C4 (cart changes lock the cart row) is implemented and accepted. Stage C5 (mobile, with giving up an open order), stage C6 (final validation) and stage C7 (empty cart, changed price) are implemented and await review. **Not ready for production:** §9.5 lists the blockers. Nothing has been applied to a Development or production database.

**How to read this document.** A heading or row marked **Implemented** describes the code in the working tree on top of commit `794ea47`. **Deferred** means designed, but not built; it names the stage or decision it waits for.
§1 describes the state *before* stage C and is kept as the reason for the changes. **[R]** marks statements that only a test could prove; where the proof has run, it is named in §10.

**Names.** "Stage C1A … C7" are the steps of §14. "Decision C1 … C10" are the questions of §12.2. The numbers are unrelated: stage C4 carries out decision C3.

It continues [28-inventory-management.md](28-inventory-management.md) (Doc 28) and [28-stage-b-reservation-design.md](28-stage-b-reservation-design.md) (28-B).
Already approved and used here: T13 (cart row lock), B9 (an inactive shop accepts no checkout), B10 (existing orders never change), T12 (keys and fingerprints).

## 0. Summary

**Implemented (C1A to C7)**

- `POST /api/v1/orders` keeps its route, request and success answer. Behind it, the order and the reservation of all its stock are now created in **one `READ COMMITTED` transaction, or not at all** (§3).
- **Lock order:** cart → shop → new order → inventory rows by product (§4). The database row of the cart decides between simultaneous requests; Redis only turns double taps away early.
- **New-order lock:** proven by a locking read after the insert, then registered (§5). The registry withdraws the entry if EF reports a savepoint rollback or a deadlock.
- **Idempotency:** the same key and address always give the original answer (§6). At most three attempts; an unconfirmed commit is settled by looking up the key, never guessed.
- **Two refusals for stock:** `inventory_not_configured` and `insufficient_stock`. The first wins if both apply, and the answer names every affected product (§7.2).
- **Cart changes** take the same cart row lock as checkout (§8.3). A change that waited for a checkout reads the emptied cart and answers with an existing code, never `500`.
- **Checkout keys are append-only**, in the application and for the runtime database account (§9.4). No migration was needed.
- **An empty cart belongs to no shop** (C7, §8.2). The next product decides the shop.
- **A changed price** is shown next to the old one, and nothing is ordered until the customer accepts it (C7, §8.4).
- **The app** stores key and address on the device before it sends, and repeats exactly this request until the server's answer is conclusive (§7.3).

**Deferred**

- Decision C9 (**blocked:** the product owner must confirm a limit, §12.3) and the implementation of C10 (§12.2). See §14.1 for the exact boundaries.
- Nothing may be released before the blockers of §9.5 are settled.

## 1. What existed before stage C

State of commit `794ea47`. §1.2 names for each finding where it was settled.

### 1.1 Found in the code

| Part | Where | State |
|---|---|---|
| Endpoint | [OrdersController.cs](../../backend/src/Dharma.Api/Controllers/OrdersController.cs) | `POST /api/v1/orders`, policy `CustomerOnly`, body `{ addressId }`, header `Idempotency-Key`, answer `201` |
| Service | [OrderCheckout.cs](../../backend/src/Order/Application/OrderCheckout.cs) | Redis lock → key lookup → one transaction: revalidate cart, snapshot address and items, save order, clear cart |
| Store | [EfOrderCheckoutStore.cs](../../backend/src/Dharma.Infrastructure/Persistence/EfOrderCheckoutStore.cs) | Saves order, items, address, history and idempotency record; then clears the cart |
| Cart checks | [CartRevalidation.cs](../../backend/src/Order/Application/CartRevalidation.cs) | Empty, currency, quantity, product/category/shop active, approved, available, same shop, unchanged price |
| Cart | [CartContracts.cs](../../backend/src/Order/Application/CartContracts.cs), [EfCartStore.cs](../../backend/src/Dharma.Infrastructure/Persistence/EfCartStore.cs) | One cart per customer (unique), one shop, unique `(CartId, ProductId)` |
| Idempotency | `order_idempotency_records` | Unique `(CustomerId, Key)`, fingerprint, `RESTRICT` to `orders` |
| Reservation | `IOrderInventory.ReserveAsync` (B2) | Complete and tested. Nothing calls it |
| Deadline, confirmation, expiry, history | B1–B5 | Complete. They wait for orders that have a reservation and a deadline |
| Mobile | [order-review.tsx](../../mobile/app/%28protected%29/order-review.tsx) | Places orders. Keeps the key in memory until success |

### 1.2 Missing or wrong

| # | Finding | Consequence | Now |
|---|---|---|---|
| N1 | No reservation, no deadline | New orders cannot be confirmed (`reservation_missing`), and overselling is possible | Settled in C2 |
| N2 | The cart is protected only by a Redis lock of 10 seconds that is not renewed (G10) | A checkout that waits longer lets a second one use the same cart | Settled in C2 for checkout (§4) and in C4 for cart changes (§8.3) |
| N3 | The key is looked up **before** the transaction | After the Redis lock has expired, two requests with one key can both proceed. The second gets `500` from the unique index (G4) | Settled in C2 (§3 step 3) |
| N4 | `REPEATABLE READ`, the 50 second default lock wait, no retry, no handling of an unconfirmed commit | Deadlocks and lost commits answer `500` | Settled in C2 (§6.4) |
| N5 | Item ids are created in the store and not returned (G12) | The reservation needs them | Settled in C2 |
| N6 | `ClearCartAsync` reads the cart lines again and deletes whatever it finds | If another checkout has taken them, it deletes nothing **and still commits a second order** | Settled in C2 (§6.3) |
| N7 | `Idempotency-Key` accepts any text; its column ignores case and accents | `abc` and `ABC` count as one key. The second request would be answered with the first order | Settled in C2 (§6.1) |
| N8 | A replay returns the order's **current** status; `createdAtUtc` has more digits in the first answer than in the database | A replay differs from the original answer | Settled in C2 (§6.4) |
| N9 | The controller turns every `ArgumentException` into `422` with its message | Programming errors in `IOrderInventory` would look like invalid input and show internal text | Settled in C2 (address) and C3 (controller) |
| N10 | `await using` releases the Redis lock after the commit | If Redis fails at that moment, a saved order answers `500` | Settled in C2 (§6.4) |

### 1.3 Related defects that stage C did not cause (settled in C7)

- **An emptied cart stays bound to its shop** (Doc 28 §2.4, T16). After the first checkout a customer could only ever buy from that shop. Settled: §8.2.
- **`cart_price_changed` cannot be resolved by refreshing.** The message said "Refresh your cart", but `GET /cart` returned the stored price, and changing the quantity took the new price over without asking. Settled: §8.4.

## 2. Architecture and responsibilities

| Class | Project | Responsibility in stage C | State |
|---|---|---|---|
| `OrdersController` | `Dharma.Api` | Reads customer and correlation id with `GetAuditActor()`, maps refusals to ProblemDetails. No logic | Implemented (C3) |
| `OrderCheckoutService` | `Order.Application` | Validates the request; Redis lock; attempts, unconfirmed commits; order of the steps in one transaction. Every attempt in a new scope and `DbContext`, as in `OrderActionService` | Implemented (C2) |
| `OrderCartRevalidationService` | `Order.Application` | **Unchanged.** Its rules run inside the transaction, after the cart and shop locks | Used (C2) |
| `IOrderCheckoutStore`, `EfOrderCheckoutStore` | `Order.Application`, `Dharma.Infrastructure` | SQL and locks. The store is `internal`, because it uses the internal registry | Implemented (C2) |
| `OrderExpiry` | `Order.Application` | Also calculates the deadline (`DeadlineFor`, 24 hours), so that it is set and compared in one place | Implemented (C2) |
| `TransactionLockRegistry` | `Dharma.Infrastructure` | Cart and new order (§5.3); listens to EF's events (§5.4) | Implemented (C1B) |
| `IOrderInventory`, `EfOrderInventoryStore` | B2 | **Unchanged** | Used (C2) |
| `EfTransactionBoundary` | `Dharma.Infrastructure` | **Unchanged**; the overload with settings is used | Used (C2) |

The contract as implemented:

```csharp
public sealed record LockedCart(Guid Id, Guid CustomerId, Guid? ShopId, IReadOnlyCollection<Guid> ItemIds);
/// Key as it was stored: the index finds keys without regard to case, so the service compares it.
public sealed record RecordedCheckout(string Key, string RequestFingerprint, OrderCreatedDto Result);
public sealed record NewOrderLine(Guid OrderItemId, OrderItemSnapshot Item);
public sealed record NewOrder(OrderAggregate Order, string OrderNumber, IReadOnlyList<NewOrderLine> Lines, OrderAddressSnapshot Address,
    DateTimeOffset ReservationDeadlineUtc, string IdempotencyKey, string RequestFingerprint);

public interface IOrderCheckoutStore          // every method needs the caller's open READ COMMITTED transaction
{
    /// FOR UPDATE on the customer's cart row, then on its lines. Null if the customer has no cart.
    Task<LockedCart?> LockCartAsync(Guid customerId, CancellationToken ct);
    /// The order created earlier with this key. Only conclusive under the cart lock.
    Task<RecordedCheckout?> FindCheckoutAsync(Guid customerId, string key, CancellationToken ct);
    /// FOR SHARE on the shop row.
    Task<LockedOrderShop?> LockShopAsync(Guid shopId, CancellationToken ct);
    /// Inserts the order with lines, address, history and idempotency record; proves and registers the order lock (§5).
    Task InsertOrderAsync(NewOrder order, CancellationToken ct);
    /// Stages the deletion of exactly the lines that were locked.
    void StageCartConsumed(LockedCart cart, DateTimeOffset now);
}

/// What checkout throws. Shortages names every product that could not be reserved, with its own reason; empty for any other refusal.
public sealed class OrderCheckoutException { string Code; int Status; IReadOnlyList<OrderCheckoutShortage> Shortages; }
public sealed record OrderCheckoutShortage(Guid ProductId, OrderStockRefusal Reason, int Requested, int Available);
```

The service creates the order and item ids and passes the same ids to `InsertOrderAsync` and `ReserveAsync` (N5).

## 3. Transaction sequence

**Implemented (C2)** in `OrderCheckoutService.ExecuteAsync`, in exactly this order. `TheLocks_AreTakenInTheAcceptedOrder_WhateverTheOrderOfTheCart` reads it from the statements sent to MySQL.

Before the transaction, without database access: an address id is required (`422 order_validation`); the key has 1–250 characters and is not blank (`422 idempotency_key_invalid`); the Redis lock `cart:customer:{id}` is taken for 10 s, otherwise `409 cart_concurrent`.
Steps 1–15 are one attempt, in a new dependency injection scope with a new `DbContext` (§6.4).

| # | Step | Refusal at this point |
|---|---|---|
| 1 | `BEGIN`, `READ COMMITTED`, lock wait 5 s (`OrderActionService.Settings`) | |
| 2 | **Lock the cart row**, then its lines (`FOR UPDATE`) | |
| 3 | **Look up the key**, also if the customer has no cart. Found, exactly the same key and fingerprint: return the original answer. Found, but not the same: refuse. From here on an earlier unconfirmed commit is settled | `409 idempotency_conflict`, `422 idempotency_key_invalid` (§6.1) |
| 4 | Cart exists, has a shop and at least one line | `409 cart_not_found`, `cart_empty` |
| 5 | **Lock the shop row** (`FOR SHARE`) | |
| 6 | Revalidate with the existing rules, reading after the locks: shop and category active, product active, approved and available, same shop, currency, unchanged price, quantity. New: at most 1,000,000 units per line, the limit of `ReserveAsync` | `409 product_unavailable`, `cart_price_changed`, `invalid_quantity`, … |
| 7 | Read and snapshot the customer's own address | `404 address_not_found`, `422 order_validation` |
| 8 | `now` = `TimeProvider`, UTC, truncated to microseconds. Deadline = `now` + 24 h. Create the order (`Pending`) and all ids | |
| 9 | Registry: `BeforeOrderInsert` | |
| 10 | **First save:** order, items, address, history (`null → Pending`, `customer`), idempotency record | |
| 11 | **`SELECT … FOR UPDATE` on the new order**; registry: `OrderInserted` | |
| 12 | **`ReserveAsync`:** lock the inventory rows one by one, ascending by `ProductId`; decide; stage reservations, `Reserved` movements and balances | `409 inventory_not_configured`, `409 insufficient_stock` (§7.2) |
| 13 | Stage the deletion of the locked cart lines and `carts.UpdatedAtUtc = now` | |
| 14 | **Second save** by the boundary: balances, reservations, movements, cart | |
| 15 | `COMMIT`, then the answer | |

In step 6 the service also checks that the revalidated lines are exactly the locked ones. Something else would be a programming error and ends in `500`.

Every refusal is an exception inside the transaction, so it rolls back. Nothing is committed together with a refusal.

**Why two saves.** Stage B uses one save per transaction. Here the order must exist before its lock can be proven. Both saves are in one transaction, so atomicity is the same.
The order's other rows go into the first save so that a duplicate key appears **before** the contested inventory rows are locked, and these are held only for steps 12–15.

**Why the shop is locked before the products are checked.** A deactivation needs the shop row exclusively. It therefore commits before step 5, and checkout sees the inactive shop, or it waits
until the order is saved, and the expiry worker then closes that order (28-B §8.5).

**What is not locked: product rows.** A product edit that commits after step 6 has the same result as an order placed a moment earlier. The price is the last committed one that also
equals the price in the customer's cart. Locking products would add a level to the accepted lock order for no gain in stock safety.

## 4. Lock sequence

**Implemented (C1B registry, C2 checkout, C4 cart changes).** The registry checks the order before each locking statement is sent.

| Order | Row | Mode | Taken by | Registry |
|---|---|---|---|---|
| 1 | `carts` of the customer | X | Step 2 | `BeforeCartLock`, `CartLocked` |
| 1 | its `cart_items` | X | Step 2 | Part of the cart |
| 2 | `pooja_shops` | S | Step 5 | Existing methods |
| 3 | `orders`, the new row | X | Step 10, proven in step 11 | `BeforeOrderInsert`, `OrderInserted` |
| 4 | `inventory_items`, ascending `ProductId` | X | Step 12 | Existing methods |

**Locks that foreign keys take on their own** (S on the parent row):

| Insert | Parent | Assessment |
|---|---|---|
| `orders`, `order_idempotency_records` | `users`, `pooja_shops` | Shop already locked. I found no transaction that locks a user row and then waits for a cart, shop or stock row, but did not examine the Identity module completely; a deadlock would be repeated |
| `order_items` | `products` | **EF does not insert items in `ProductId` order.** S locks of different checkouts do not conflict, and staff edit one product per transaction, so this alone forms no cycle. If it does together with other locks, the attempt is repeated. Proven by `AProductBeingEdited_OnlyDelaysTheOrder` (T21) |
| `carts`, `cart_items` (cart changes, C4) | `users`, `pooja_shops`; `products` | After the cart row, so never against its order. No transaction in the code locks one of these rows and then waits for a cart. A deadlock would be repeated; `ADeadlockOfACartChange_IsRepeated_InANewScope` forces one |
| `inventory_reservations`, `inventory_movements` | `order_items`, `orders`, `inventory_items`, `pooja_shops` | All held already |

**Against the other writers:**

| Other transaction | Common rows | Result |
|---|---|---|
| Another customer's checkout | Inventory | Both ascending: one waits, no deadlock |
| Second checkout of the same customer | Cart | Waits, then finds the key or an empty cart |
| Confirm, cancel, dispatch, worker | Shop S, inventory | Same order. The new order is invisible to them until the commit |
| Staff stock operation | Shop S, one inventory row | One waits |
| Shop deactivation | Shop X | One waits |
| Cart change | Cart | One waits, then reads the cart that the other has left (§8.3) |

**Waiting.** At most 5 s for each lock and three attempts. The Redis lock can expire meanwhile; that is harmless, because the cart row decides. Redis only refuses double taps early.

## 5. New-order lock

**Implemented.** The MySQL behaviour was proven in C1A (T22–T24), the registry built and tested in C1B (T25–T27), and checkout uses both since C2.

### 5.1 Is the lock of the insert enough?

**For exclusion, yes.** InnoDB locks an inserted row exclusively until the transaction ends. The lock is implicit: the row carries the id of its transaction, and anybody else who wants to lock
the row finds the transaction active and waits (or skips, with `SKIP LOCKED`). Ordinary reads under `READ COMMITTED` do not see the row.

**For proof, no.** Three things are not visible to the application if it only knows that it called `SaveChanges`:

1. **A savepoint rollback releases an insert lock.** EF Core creates a savepoint for every save inside an open transaction and returns to it if the save fails. Row locks taken before stay, but for an inserted row the lock disappears with the row.
2. **A deadlock ends the transaction on the server**, while EF's transaction object still exists. If somebody swallowed that error, later statements would run without a transaction.
3. **The registry promises more:** by its contract only a store writes to it, "after the locking statement has returned the row".

### 5.2 Insert, then lock and read back

```sql
SELECT `Id`, `ShopId`, `Status` FROM `orders` WHERE `Id` = @id FOR UPDATE;
```

- In both cases 1 and 2 the row no longer exists, the statement returns nothing, and checkout fails. Otherwise the row is exclusively locked **by this statement**, however it got there. The registry entry is then true for the same reason as for any other order.
- It does not wait for anybody: no other transaction can get a lock on a row that this one has just inserted. Cost: one read by primary key.
- It is read as a plain row, not as an entity. `EfOrderActionStore.LockOrderAsync` cannot be used, because it rightly refuses an order that the context already tracks.

| Alternative | Why not |
|---|---|
| Trust the insert, register after `SaveChanges` | Correct in the normal case, but cases 1 and 2 would register a lock that does not exist |
| A parameter "new order" that skips the assertion in `ReserveAsync` | Weakens the existing check for every caller |
| Commit the order first, then lock and reserve | Not atomic; visible orders without stock |
| `GET_LOCK` or Redis for the order id | Not part of the transaction |
| Read `performance_schema.data_locks` | Needs extra privileges, and an implicit lock is not listed there |

### 5.3 Registry API

Additions to `TransactionLockRegistry`. The existing methods keep their rules and messages. What they all share, `UseCurrentTransaction`, also clears the two new collections and applies §5.4.

```csharp
private readonly HashSet<Guid> carts = [];
/// <summary>Orders announced in this transaction, with their shop. An announcement is no lock.</summary>
private readonly Dictionary<Guid, Guid> announced = [];

public void BeforeCartLock();
public void CartLocked(Guid cartId);
public bool HoldsCart(Guid cartId);

public void BeforeOrderInsert(Guid orderId, Guid shopId);
/// <summary>Only after the order was saved and a locking read in this transaction has returned it.</summary>
public void OrderInserted(Guid orderId, Guid shopId);
```

| Method | Throws `InvalidOperationException` unless |
|---|---|
| `BeforeCartLock` | A transaction is open, and it holds no cart, shop, order or inventory row |
| `BeforeOrderInsert` | Isolation is `READ COMMITTED`; **exactly this shop** is locked; no inventory row is locked; the order is neither registered nor announced; the context tracks no order with this id |
| `OrderInserted` | Isolation is `READ COMMITTED`; the order was announced **in the same transaction, with the same shop**; no inventory row is locked; the context tracks the order as `Unchanged` with this shop, so the save succeeded; it is not registered yet |

`OrderInserted` enters `(shopId, ShopFirst: true)`. From then on `RequireOrderWithShop`, and so `ReserveAsync`, work as for any locked order.

**Transaction identity.** Both methods begin with the existing `UseCurrentTransaction`, which compares `CurrentTransaction.TransactionId` and forgets everything from another transaction, announcements included.
An announcement of transaction A can therefore never be completed in transaction B, nor in another scope, which has its own registry.

`BeforeOrderInsert` is stricter than `BeforeOrderLock`, which accepts any locked shop because it does not know the order's shop yet. Here it is known.

**Enforced by architecture tests:** only `EfOrderCheckoutStore` calls these methods; `OrderInserted` is called once, after the locking read; no code outside EF creates or rolls back savepoints.
The existing rule that forbids calls such as `Remove(` in the registry stays, so a completed announcement simply remains until the transaction ends.

### 5.4 What EF reports about the transaction (C1B)

The transaction id alone is not enough: EF keeps its transaction object although the server may have ended the transaction, and it returns to savepoints on its own when a save fails.
The registry therefore subscribes to EF's diagnostic events for as long as its scope lives, and observes four of them:

| EF event | Observed for |
|---|---|
| `RollingBackToTransactionSavepoint` | Counted before the statement is sent, whatever becomes of it |
| `CommandError`, `QueryIterationFailed`, `SaveChangesFailed` | Searched for a deadlock (1213): a statement can fail when it is sent, while its rows are read, or inside a save |

| What happened | What the registry does |
|---|---|
| **Return to a savepoint**, in a transaction that has announced an order | **Withdraws** every announcement and every order entry: it cannot know whether an order was inserted before or after the savepoint. Carts, shops and inventory rows stay, because MySQL keeps their locks. `ReserveAsync` then refuses the order |
| Return to a savepoint, no order announced | Nothing. Existing orders (stage B) keep their entries |
| **Deadlock** | Marks this transaction as ended. From then on **every** method throws "The server has ended this transaction, and its locks with it." also if somebody swallowed the error |
| Connection no longer open | The same as after a deadlock |
| Lock wait timeout (1205) | Nothing. MySQL has undone only the statement, and the locks stay |
| A new transaction | Starts with nothing |

Events of all contexts arrive at every listener. They are attributed by the context they name. `QueryIterationFailed` names only the type of the context, so it is attributed to the registry that the calling method used last.
**Rule for every store that takes locks:** ask the registry in the same method, directly before the locking statement. If EF offers no diagnostic events, the registry refuses to work instead of missing the end of a transaction.

In checkout itself a deadlock or a failed save always ends the attempt (§6.4). The events are the safeguard against code that would go on after such an error.

## 6. Idempotency and unconfirmed commits

**Implemented (C2).** The status codes below are set by the service; the current controller already passes them on (§7.1).

### 6.1 Identity of a request

| | |
|---|---|
| Key | `Idempotency-Key`, required. **New** keys: 1–250 visible ASCII characters without spaces and commas, otherwise `422 idempotency_key_invalid`. Never trimmed, folded or changed |
| Scope | The customer of the token. Another customer's equal key is another request |
| Stored | `order_idempotency_records (CustomerId, Key, RequestFingerprint, OrderId)`, as today |
| Comparison | Found by the index, which ignores case and accents, then compared **exactly** (N7). A valid key that differs only in case gets `409 idempotency_conflict`. No change of collation is needed |
| Fingerprint | The address id, 32 hexadecimal digits: **unchanged**, so existing records stay valid. A later field is appended only if present |

**Compatibility with keys stored earlier.** Until C2 any text of up to 250 characters that was not blank was accepted. Such a key may be stored with an order, so it is looked up before its characters are judged:

| Key in the old format, for example with spaces | Result |
|---|---|
| Stored exactly like this, same address | The original answer |
| Stored exactly like this, other address | `409 idempotency_conflict` |
| Not stored, or stored in another spelling | `422 idempotency_key_invalid`. It never creates an order |
| Blank or longer than 250 characters | `422 idempotency_key_invalid`, without access to the database |

The order found may be older than reservations. Its answer is rebuilt in the same way, and nothing is reserved for it.

**The cart is not part of the fingerprint.** After a successful checkout it is empty, so a repetition could not calculate the same value. Cart changes are covered differently: a refusal records
nothing, so the key can be used again, and a success always returns the original order.

### 6.2 Cases

| Case | Result |
|---|---|
| Same key, same address, order exists | The original answer, with `201` as at first, also after the order was closed, prices changed or the cart was filled again. Nothing is written, and the new cart stays |
| Same key, other address, order exists | `409 idempotency_conflict`. Nothing is written |
| Same key after a refusal | Runs normally, also with another address: a refusal stores nothing |
| Same key, at the same time | Normally `409 cart_concurrent` from Redis; repeated, it returns the order. Without Redis protection: waits for the cart row, then returns the first order |
| Two keys, same cart, at the same time | The second waits for the cart row and gets `409 cart_empty` |
| Two keys one after the other | `409 cart_empty`, unless the customer has filled the cart again, which is a new order |

### 6.3 What the database guarantees

1. **One order per key:** unique index `(CustomerId, Key)`. The record is saved together with the order. If the cart lock were missing, the second insert would fail with 1062, its whole transaction would roll back, and the next attempt would return the first order.
2. **One order per cart line:** the locked lines are deleted as tracked entities. EF expects exactly one deleted row per line; if a line is already gone, the save fails with `DbUpdateConcurrencyException` and everything rolls back. This replaces the second read (N6). Proven by `WithoutTheCartLock_TheSameLinesStillCannotBeOrderedTwice` (T10)
3. **One reservation per order line:** primary and unique keys of B1.

### 6.4 Attempts and lost commits

As in `OrderActionService`: at most three attempts, each with a new scope and `DbContext`, all with the **same client key**.

| Event | Reaction |
|---|---|
| Deadlock, lock timeout, changed or missing row | Repeat. After the third attempt `409 order_busy` ("Send the same request again with the same Idempotency-Key"); nothing was saved |
| Duplicate key | Repeat: the next attempt finds the order of the other request. Still a duplicate in the third attempt: an error (`500`), because that is no normal situation |
| **Commit not confirmed** | The outcome is *unknown*. Repeat without the caller's cancellation. The next attempt waits for the cart row, which the lost transaction holds until it is saved or rolled back, and looks up the key |
| … key found | The commit was saved: return the original answer |
| … key not found | It was rolled back: run the checkout normally, with the same key |
| … still unknown after the third attempt | `503 order_outcome_unknown` |
| … an error before the lookup, while the outcome is unknown | Counts as an attempt and is repeated. A refusal there is not repeated, but answers `503` and never claims that nothing was saved |
| Refusal (any `4xx` of §7.2) | Final, never repeated |
| Connection lost **before** the commit, or any other error | Rolled back by the server or the boundary, `500`. Not repeated by the service; the client may repeat with the same key |

A new key is never generated, also not after an unknown outcome.

**The original answer** is rebuilt from the `orders` row: number, amounts, currency and creation time never change. `status` is always answered as `Pending`, as it was created (decision C4), and `now` is truncated before the first answer (N8).

**A refusal is conclusive.** Every refusal after step 3 comes after the lookup under the cart lock. It therefore also proves that no order with this key has been saved up to that moment.
The exceptions are `idempotency_conflict`, which means that an order with this key exists, and `cart_concurrent` and `order_busy`, where the client must repeat with the same key.

**Redis lock and scope:** a failure while releasing the lock or closing the scope of an attempt is logged and does not change the answer (N10).

## 7. API and mobile

### 7.1 Contract

**Implemented (C2 service, C3 controller).** The service decides every code and status of §7.2; `OrdersController` only translates them. `CheckoutApiTests` tests the answers over HTTP with real MySQL and Redis.

`POST /api/v1/orders` stays. `POST /checkout` in [05-api-contract.md](05-api-contract.md) was planned with a payment reference and does not exist; a second route would only duplicate this one.

| | |
|---|---|
| Authentication | Customer token, `CustomerOnly`. The customer id comes only from the token; cart, address and key are read with it |
| Request | `{ "addressId": "…" }` and `Idempotency-Key`. No prices, items, shop or customer id from the client |
| Success | `201`, `Location: /api/v1/orders/{id}`, `OrderCreatedDto`: `id`, `orderNumber`, `status`, `subtotal`, `deliveryFee`, `serviceCharge`, `total`, `currency`, `createdAtUtc`. **Unchanged.** `id` is for the app, `orderNumber` for people. A repetition returns the same body byte for byte |
| Correlation id | `X-Correlation-ID` of the request, or one that the host generates. Returned in this header and as `traceId` of a problem, and written to the log and the stock ledger |

### 7.2 Errors

ProblemDetails with `code` and `traceId`, as today. New for this endpoint are `inventory_not_configured`, `insufficient_stock` (planned in Doc 28 §10.5), `order_busy` and `order_outcome_unknown` (the last two are also used by customer cancellation).

| Status | Code | When | Client |
|---|---|---|---|
| 401 / 403 | – | No or wrong token | Sign in |
| 404 | `address_not_found` | Unknown or another customer's address | Choose another |
| 409 | `cart_not_found`, `cart_empty` | Nothing to order | Show cart and orders |
| 409 | `product_unavailable`, `product_not_found`, `cart_merchant_mismatch`, `invalid_quantity`, `cart_currency_invalid` | Cart no longer valid. An inactive shop stays `product_unavailable`, which existing tests fix | Review cart |
| 409 | `cart_price_changed` | A price differs from the one the customer accepted | Show both prices, let the customer accept (§8.4) |
| 409 | **`inventory_not_configured`** | At least one product has no inventory: staff have not entered its opening stock | Remove the named product; fewer units do not help |
| 409 | **`insufficient_stock`** | Every product has inventory, but at least one has fewer units available than requested | Reduce the named lines |
| 409 | `idempotency_conflict` | Key belongs to another request | Show orders; do not repeat |
| 409 | `cart_concurrent`, **`order_busy`** | Temporary | Repeat, **same key** |
| 422 | `order_validation`, `idempotency_key_invalid` | Address id missing, stored address incomplete; key missing or invalid | Programming error |
| 400 | – | The body is no valid JSON request, for example an address id that is no GUID. Answered by the framework, as for every endpoint | Programming error |
| 503 | **`order_outcome_unknown`** | Not known whether saved | Repeat, **same key** |
| 500 | – | Any other error. Only `type`, `title`, `status`, `instance` and `correlationId`; the cause is in the log. The order is rolled back | Repeat, **same key** |

**Two codes, one precedence (implemented, C2; decision C2):**

| Lines of the cart | Code |
|---|---|
| All can be reserved | – |
| One or more short, all configured | `insufficient_stock` |
| One or more not configured, the others good | `inventory_not_configured` |
| **Both: one not configured, another short** | **`inventory_not_configured`** |

`inventory_not_configured` wins because the order cannot succeed with any quantity, and only staff can change that. In every case the whole order is rolled back and nothing is reserved.
The exception names **all** refused lines of both kinds, each with its own reason, requested and available units. An unconfigured product has 0 available. Its id is logged as a warning for staff (event 3234).

**The answer (implemented, C3).** `items` is present only for these two codes and has exactly these three fields for each refused line:

```json
{ "status": 409, "code": "insufficient_stock", "title": "Order creation could not be completed",
  "detail": "Some products are not available in the quantity you want.", "traceId": "…",
  "items": [ { "productId": "…", "requestedQuantity": 5, "availableQuantity": 3 } ] }
```

- The app knows name and price of the product from its cart, so the answer does not repeat them. `availableQuantity` is what no order holds. With `0` the product must be removed, otherwise reducing to this number helps. In a cart with
  both reasons the answer does not say which product is not configured: for the customer, 0 means the same in either case, and staff find the product in the log.
- Every refused line is named. The status is `409` because the request is valid and only the current stock prevents it.
- An invalid address snapshot becomes `422 order_validation` in the service (implemented, C2). The controller no longer catches `ArgumentException` in general (N9; implemented, C3), so a programming error answers `500` without its text.

### 7.3 Mobile

**Implemented (C5).** The app decides nothing about stock, prices or orders. It only makes sure that one order is requested with one key, and shows the server's answer.

| Situation | Before C5 | Now |
|---|---|---|
| Key | In memory, until success | Stored on the device with customer, address and state, read back and compared, and only **then** sent. If that fails, nothing is sent |
| No answer, timeout (60 s), `5xx`, `order_busy`, `cart_concurrent`, `401`, `403`, `429`, an answer without a `code` | Same key, but the customer could change the address first. If the first order was saved, every later attempt got `idempotency_conflict` | The attempt stays open: "Try Again" sends the stored key **and** address. Address and cart cannot be changed in the app until it is settled |
| App restarted while uncertain | New key | The stored attempt is read before anything can be ordered. Home, shop, cart and review screen show it. The customer repeats it; the app sends nothing on its own |
| Conclusive refusal (`400`, or `404`, `409`, `422` with any other `code`) | Generic text | Attempt deleted, text by `code`. `insufficient_stock` and `inventory_not_configured` mark the lines named in `items` |
| `idempotency_conflict` | "Your cart has changed" | Attempt deleted, the order list opens |
| Success | Clears key, opens the order | Same. Can be finished although the cart is already empty |
| Second tap before the button is disabled | Two requests | One. The check and the mark are one step in the store |

- **One way to order:** `useCheckoutStore.submit` in `checkoutStore.ts`. No other code calls `createOrder`.
- **Storage:** `expo-secure-store`, as for the session (`localStorage` on the web). One record per customer, so another account on the same device neither sees nor replaces it. It stays after signing out.
- **The device cannot read its storage:** nothing can be ordered and the cart cannot be changed until "Check Again" succeeds, because an open attempt may exist.
- **Damaged record:** treated as none. This cannot create a second order: an order that was saved has emptied the cart (§6.3).
- **Changed price (C7):** the cart and the review screen show the previous and the new price, the difference per unit, the new line total and the total with new prices. "Accept ₹…" sends exactly the price on the screen. "Continue" and
  "Place Order" stay disabled until every line is accepted. An order that is already being sent can still be repeated, because its price is settled on the server. Nothing can be accepted while such an order is open.
- **Limits:** the lock of the cart is only in this app. A change from another device is decided by the server (§8.3). The app locks nothing on the server.
- **Giving up an open order** (decided 2026-12-20): "Cancel This Order" on the review screen, after a confirmation. The app never just forgets the attempt, because the order may exist. It repeats the stored request to learn which order it stands for, then
  cancels that order through `POST /orders/{id}/cancel` with a key made from the attempt's key. Only when the server has settled both is the record deleted. Until then everything stays locked and stored, also after a restart.
  If the first request never reached the server, the repetition creates the order and the cancellation ends it at once; the customer sees a cancelled order. If the shop has confirmed the order meanwhile, it stays and the app shows it.

## 8. Consistency rules

### 8.1 Order and reservation

**Implemented (C2).**

- All or nothing: `ReserveAsync` stages nothing if one line is refused, and the refusal rolls back the order.
- New orders start `Pending`, version 1, with `ReservationExpiresAtUtc` = creation time + 24 h. Order, history, idempotency record, reservations and movements have the same time.
- Actor of the movements: `Customer` with the customer's id. Their correlation id is that of the HTTP request (implemented, C3), as for all other order actions. A repetition changes nothing in the ledger, so the id of the first request stays. The stock history never shows the customer's name (28-B §21.2).
- No admin audit, as for customer cancellation: history, ledger and idempotency record document the order.
- Opening stock is never created, neither by checkout nor by the development seeder. This replaces the sentence in Doc 28 §14.4 (decision C8).
- Cart revalidation rules, order status codes and existing orders do not change.

### 8.2 Finalising the cart

**Implemented (C2, C7; decision C6).** Checkout deletes exactly the locked lines, keeps the cart row and sets `ShopId` to null and `UpdatedAtUtc`.

**A cart belongs to the shop of its lines.** Without lines it belongs to none:

| Event | `ShopId`, in the same transaction and under the same cart lock |
|---|---|
| Last line removed, cart cleared, checkout | Null |
| A line removed, others left | Unchanged, also if the remaining products are unavailable |
| Product added, cart has no lines | The shop of the product. This also corrects carts emptied before C7; no data repair is needed |
| Product of another shop added, cart has lines | Unchanged; `409 cart_shop_conflict` |
| Anything rolled back | Unchanged |

- There is still one cart per customer. `carts.ShopId` was nullable already, so there is no migration.
- `GET /cart` answers `shopId: null` for an empty cart. Checkout of an empty cart answers `409 cart_empty`.
- Two first products of different shops at once: the cart row, or the unique index if there is no cart yet, decides which is first. The other gets `409 cart_shop_conflict`.

### 8.3 Cart changes during checkout

**Implemented (C4, decision C3).** Every change locks the cart row first, with the statement that checkout uses, and only then reads the cart. Change and checkout therefore run one after the other, whatever Redis does.

| Operation | After the lock |
|---|---|
| Add | Reads the product and the shop of the cart (if they differ, also whether the cart has lines, §8.2), then the line; increases it or inserts one |
| Change quantity | Finds the line, reads the product, updates the quantity; the accepted price stays (C7) |
| Accept price (C7) | Finds the line, reads the product, compares and stores the price (§8.4) |
| Remove | Finds the line and deletes it; the last one also takes the shop from the cart |
| Clear | Reads the lines, deletes exactly these and takes the shop from the cart |

| What came first | Result |
|---|---|
| Checkout | The change reads the emptied cart. Change, remove: `404 cart_item_not_found`. Clear: `200`. Add: `200`, with a new line that is not part of the order |
| Cart change | Checkout reads the changed cart and orders that, or answers `409 cart_empty` |
| Another cart change | The second decides on what the first has left |

- **Where.** `CartService` gives every attempt a scope of its own and a `READ COMMITTED` transaction with the settings of checkout (5 s per lock, three attempts). `EfCartChangeStore` (`internal`) is the only store that writes, besides checkout.
  It asks the registry before the lock (`RequireReadCommitted`, `BeforeCartLock`), registers the cart after the row was returned (`CartLocked`), and asks again before it touches a line (`HoldsCart`). `EfCartStore` only reads. `CartStoreAccessTests` keeps it that way.
- **No cart yet.** There is no row to lock, and `READ COMMITTED` locks no gap. The unique index on the customer decides: the new cart is inserted, read back with `FOR UPDATE` and registered, like a new order (§5.2).
  If another request was first, the insert fails with 1062, the transaction rolls back, and the next attempt locks the cart of the other. Changing, removing and clearing never create a cart.
- **Still busy after three attempts:** the existing `409 cart_concurrent`; nothing was changed.
- **Unconfirmed commit:** not repeated, because cart requests have no key and adding twice would be wrong. The answer stays `500`, as before C4. The customer sees the true state by opening the cart.
- **Unchanged:** routes, requests, answers, codes and the Redis lock. If Redis cannot be reached, the request fails before any change, as before. If only the release of the lock fails, the answer stays the true result (C7).
- The product is read again after the wait, so a new line never gets a price or an availability from before it.

### 8.4 A changed price

**Implemented (C7; decision C7).** `cart_items.UnitPrice` is the price that the customer has **accepted**. Only this price is ever charged. It is set when the line is created, and after that only by an explicit acceptance. Adding more units or changing the quantity keeps it.

`PUT /api/v1/cart/items/{itemId}/accepted-price` with `{ "unitPrice": 120.00 }`, customer token. The price is the one the customer saw.

| Answer | When |
|---|---|
| `200`, the cart | The price equals the catalogue price and is stored. Repeating the request changes nothing more, so it needs no key |
| `409 cart_price_changed` | The catalogue has another price by now. Nothing is stored; the customer must look again |
| `422 invalid_price` | Price missing, zero or negative |
| `404 cart_item_not_found` | Unknown line, another customer's line, or a line that a checkout has just taken |
| `422 product_unavailable`, `404 product_not_found`, `409 cart_concurrent` | As for a change of quantity |

Every cart answer has new fields; the existing ones keep their meaning (`unitPrice`, `subtotal` and `total` are at the accepted prices). The server calculates them with `decimal`; the app only displays them.

| | Fields |
|---|---|
| Line | `priceChanged`, `currentUnitPrice`, `unitPriceDifference` (per unit, negative if cheaper), `currentSubtotal` |
| Cart | `hasPriceChanges`, `currentSubtotal`, `currentTotal` |

- **The client decides nothing.** A sent price is only compared, never trusted. Checkout compares again under the cart lock, for a higher and for a lower price.
- **Price change against checkout.** Products are not locked by the comparison, as before. The order has the accepted price, or is refused; never a third price. A price saved after the comparison acts like an order placed a moment earlier.
- **Existing orders** keep their snapshots. A replay returns the original totals.
- **An older app** without the button can remove the product and add it again.

### 8.5 Rollback at every point

**Implemented (C2)**; §10.3 lists the faults that were tried.

| Failure in step | State of the transaction | Afterwards |
|---|---|---|
| 2, 5 (lock timeout) | Nothing written | Repeated, then `409 order_busy` |
| 3, 4, 6, 7 (refusal) | Nothing written | Refusal; cart unchanged |
| 10, error in the first save | EF returns to its savepoint; the order is not registered | Whole transaction rolled back. Duplicate: repeated |
| 11, no row | Order lost (§5.1) | Rolled back, `500`, logged |
| 12, not configured or insufficient | Order rows inserted, nothing staged for stock | Rolled back, `409`; cart unchanged |
| 12, lock timeout or deadlock | Order rows inserted, or already undone by MySQL | Explicit rollback, repeated |
| 14, reservation, movement, balance or cart fails | First save still in the transaction | Whole transaction rolled back |
| 15, commit not confirmed, not saved | – | Rolled back by the server; the next attempt finds no key and runs the checkout |
| 15, commit not confirmed, but saved | Order complete | The next attempt finds the key |
| Process ends | – | Server rolls back, or the order is complete |

The inventory version does not change on a reservation, so open staff forms stay valid.

### 8.6 Compatibility with stage B

| Part | Why it works |
|---|---|
| Confirm | State Held and deadline set: exactly its conditions |
| Cancel, late confirm, worker | Release by the ledger. `order:{id}:reserve` and `order:{id}:settle` are different keys |
| Worker during checkout | Reads only committed orders. Afterwards it sees the deadline |
| Shop deactivated after the order | Worker closes it with `shop_inactive` |
| Reconciliation (28-B §12.2) | Query 6, "reservation but no deadline", becomes meaningful. All seven must return nothing |

## 9. Migration and deployment

### 9.1 No migration

| Need | Already there |
|---|---|
| Request identity, unique per customer | `order_idempotency_records`, `20260914192252_AddOrderIdempotency` |
| Deadline, reservations, order columns of movements, one outcome | `20261219050736_AddInventoryReservations` (B1) |
| One cart per customer, one line per product; a cart without a shop (C7) | `20260914083949_AddShoppingCart` |

Considered and not proposed: an exact collation for `Key` (compared in the application instead); a cart id on `orders` (§6.3, point 2 gives the same guarantee); a table for refused requests (a refusal changes nothing).

### 9.2 Deployment order

**Deferred.** None of this has been done anywhere.

1. Back up. **Pause selling by deactivating the shops** (Doc 28 §14.4). The worker of stage B then closes `Pending` orders with a deadline; before stage C there are none.
2. Stop both APIs. Apply all pending migrations, including B1, with the migration account. **Load the current** `runtime-user-grants.sql` and call its procedure (§9.4).
3. Start the **new Admin API (B5 or later) before** the first checkout. Older versions answer `500` for the history of a product with a `Reserved` movement (28-B §10.4).
4. Enter opening stock for every product to be sold. A product without it is refused at checkout.
5. Staff cancel the remaining `Pending` orders without a reservation. They cannot be confirmed, and nothing is invented for them (B10).
6. Start the new customer API **with no old instance running**. An old one would create orders that cannot be confirmed, and refuses every product for a cart without a shop (C7).
7. Reconciliation (`scripts/db/inventory-reconciliation.sql`, read-only) must return nothing. Activate the shops.

In Development, `Dharma.Api` applies pending migrations at startup, so it must not be started from this branch until those migrations are approved for that database.

### 9.3 Rollback

- **Stage C → stage B code:** possible at any time with selling paused. Existing reservations are still confirmed, cancelled, dispatched and expired. New orders would again have no reservation.
- **Stage B → stage A code:** not safe once an order movement exists (28-B §11.4).
- **Down of `AddInventoryReservations`:** refused from the first reservation on. Corrections need a new migration.
- **Carts without a shop (C7):** older code answers `409 cart_shop_conflict` to every product for them. After **all** new instances have stopped and before the old version starts, an operator deletes these empty carts; the old version creates them again when needed. Carts with lines are not touched:

  ```sql
  DELETE c FROM carts c LEFT JOIN cart_items i ON i.CartId = c.Id WHERE c.ShopId IS NULL AND i.Id IS NULL;
  ```
- Apart from that, stage C writes no value, column or code that stage B does not already know.

### 9.4 Runtime privileges on the checkout keys

**Implemented (C2 closure, 2026-12-20) in the script and the application. Not yet applied to any permanent database.**

A changed or deleted key would let a repeated request order twice, or return the wrong order. `order_idempotency_records` is therefore append-only like the stock ledger:

| Level | Protection |
|---|---|
| Application | `DharmaDbContext` refuses to save a changed or deleted record. Architecture tests allow only `EfOrderCheckoutStore` to use the table, only for reading and adding, and forbid bulk changes and raw SQL |
| Runtime account | `scripts/db/runtime-user-grants.sql` lists the table as append-only |
| Foreign keys | `RESTRICT` to `orders` and `users` since the table exists, so nothing is deleted through a parent |

| Privilege on `order_idempotency_records` | Before | After |
|---|---|---|
| `SELECT` (granted on the database) | yes | yes |
| `INSERT` | yes | yes |
| `UPDATE` | **yes** | no |
| `DELETE` | **yes** | no |
| `DROP`, which `TRUNCATE` needs | no | no |

It needs no migration. **An existing runtime account keeps `UPDATE` and `DELETE` until an operator loads the changed file and calls the procedure for it again;** a procedure installed from the older file does not know the table. The procedure revokes both.
Retention: no code deletes old keys. If that is ever wanted, it needs an account of its own and a separate decision.

**Steps for the operator.** Only against an approved database. Nobody has done this for a permanent account yet. The steps were tried on the isolated test server with an account that had the old privileges (C7); this says nothing about the privileges of a permanent account.

*Before:*

- A backup, and the approval for this database.
- The admin or migration account, never the runtime account. The header of the script lists the privileges it needs, among them `WITH GRANT OPTION` and reading the `mysql` schema.
- The exact names: database, runtime user, and **every** host of this user: `SELECT user, host FROM mysql.user WHERE user = '<runtime user>';`
- All pending migrations are applied. Otherwise check 2 shows fewer than eight rows, and the call must be repeated after the migrations.
- MySQL 8.4.11 on Linux is tested. For another version or a managed service, run `RuntimeGrantsMySqlTests` against the same version first.

*Steps:*

1. Keep the present state: `SHOW GRANTS FOR '<runtime user>'@'<host>';`
2. Load the **current** file, which replaces the older procedure: `mysql --host=… --user=<admin> -p <database> < scripts/db/runtime-user-grants.sql`
3. For every host: `CALL dharma_grant_runtime_privileges('<database>', '<runtime user>', '<host>');` The answer lists every `REVOKE` that was executed. Grants come before revokes, so a running application keeps its access.
4. **If the call fails,** the protection counts as missing. "Refused" and "Nothing changed" mean that nothing was done. The message names the cause, for example a role, or old rights of the same user at another host. Remove it and call again; repeating is safe. Do not start the new version before a call has succeeded.
5. Run the three checks below. Then start the new version.
6. Repeat steps 3 and 5 after **every** migration, before the new version starts, and after every change to the account or its roles.

*Check 1, as admin: rights on the whole database.* `Select_priv` is `Y`, the others are `N`.

```sql
SELECT Db, Select_priv, Insert_priv, Update_priv, Delete_priv, Drop_priv FROM mysql.db WHERE User = '<runtime user>' AND Host = '<host>';
```

*Check 2, as admin: rights on the protected tables.* Exactly eight rows, each with `Insert` only and an empty `Column_priv`. No row for `__efmigrationshistory`.

```sql
SELECT Table_name, Table_priv, Column_priv FROM mysql.tables_priv
WHERE User = '<runtime user>' AND Host = '<host>' AND Db = '<database>'
  AND LOWER(Table_name) IN ('admin_audit_events','auth_audit_events','inventory_movements','inventory_stock_counts','inventory_reservations',
                            'order_action_requests','order_status_history','order_idempotency_records','__efmigrationshistory')
ORDER BY Table_name;
```

*Check 3, as the runtime user.* The condition is never true, so no row can change. The first two must fail with error 1142, the third must succeed.

```sql
DELETE FROM order_idempotency_records WHERE 1 = 0;
UPDATE order_idempotency_records SET `Key` = `Key` WHERE 1 = 0;
UPDATE carts SET ShopId = ShopId WHERE 1 = 0;
```

### 9.5 Release decisions and open risks (C7, 2026-12-20)

| Subject | State | Class |
|---|---|---|
| **Decision C6**, emptied cart stays bound to its shop | An empty cart belongs to no shop (§8.2) | Resolved (C7), awaits review |
| **Decision C7**, changed price | Both prices are shown, and only an explicit acceptance takes the new one (§8.4) | Resolved (C7), awaits review |
| **Decision C9**, largest order quantity | **BLOCKED: confirmation by the product owner required.** Nothing is implemented. One customer can hold all stock for 24 hours without payment. Analysis: §12.3 | **Production release blocker** |
| **Decision C10**, stock in catalogue and cart | The behaviour is approved (D4, Doc 28 §7.6: sold-out products stay visible as unavailable, no exact quantities in lists), but not implemented: `isAvailable` does not look at stock. Checkout is safe without it | Deferred |
| Existing runtime accounts | Keep `UPDATE` and `DELETE` on the checkout keys until the current grants file is loaded and its procedure called (§9.4, with steps and checks). To be done by an operator; nothing was applied | **Production release blocker** (checklist of §9.2, step 2) |
| Cart change with an unconfirmed commit | Answers `500`, is not repeated; the cart shows the truth after reloading (§8.3) | Accepted risk (C4) |
| Redis cannot release a lock, checkout | A saved order still answers correctly; the lock ends by itself (§6.4) | Resolved (C2) |
| Redis cannot release a lock, cart change | Found in C6: a saved change was answered with `500`, and repeating an add added again. Now the failure is logged (event 3243) and the customer gets the true result, as in checkout. The lock ends by itself after at most 10 s; until then another change gets `409 cart_concurrent` (§8.3) | Resolved (C7, approved 2026-12-20) |
| Quantity in the cart has no upper limit | Found in C7: 2,147,483,647 + 1 becomes a negative number in the cart. Checkout refuses both with `invalid_quantity`, so no order or stock is affected. To be settled together with decision C9 | **For decision**, not changed |
| Health check of the expiry worker | *Degraded* answers HTTP 200. Monitoring must read the body (28-B §20) | Accepted risk; monitoring to be set up |
| Correlation id of a `500` | Now also in `X-Correlation-ID` | Resolved (C6) |
| Framework `400` named .NET types | Now generic texts with the JSON path | Resolved (C6) |
| `traceId` of a framework `400` | Is now the correlation id, as in the header and in all other problems | Resolved (C7) |

## 10. Test plan

**State.** T1–T14, T18, T19, T21 and T29–T42 have tests (`CheckoutMySqlTests`, `OrderCheckoutTests`, and over HTTP `CheckoutApiTests`), as have T25 and T26 (`NewOrderLockMySqlTests`, `TransactionLockRegistryTests`).
T27: the registry tests of stage B pass unchanged. **T22–T24 ran once** as a proof for MySQL 8.4.11; their source and results are in the C1A evidence folder, not in the test suites. Repeat them before using another MySQL version.
Limits:

| Test | Still missing | Stage |
|---|---|---|
| T15, T16 | Nothing: `OrderLifecycleTests`, with both real hosts on one database (`TwoHosts`) | Done in C6 |
| T17 | Nothing: `MixedActionTests`, 200 actions for each of five seeds, eight at a time | Done in C6 |
| T20 | Nothing: `StaffStockRaceTests`, each staff operation against checkout in both orders of arrival | Done in C6 |

**C7:** `CartShop` and `CartPrices` in `CheckoutMySqlTests` (all races steered by held locks, and one free run of buyers against price changes) and in `CheckoutApiTests` (over HTTP: access, errors, invalid input), and `price-change.test.tsx` in the app.

Evidence: `test-results/stage-c1-lock-proofs/`, `stage-c1b-lock-registry/`, `stage-c2-checkout-integration/`, `stage-c2-closure/`, `stage-c3-checkout-api/`, `stage-c4-cart-locking/`, `stage-c5-mobile-checkout/`, `stage-c6-final-validation/`, `stage-c7/`.

Isolated server only (MySQL 3307, Redis 6380), in databases that the tests create and drop. Service tests go to `Dharma.Admin.Api.Tests` (`CheckoutMySqlTests`), because only that project sees the
internal classes; HTTP tests go to `Dharma.Integration.Tests`. Races are steered by held locks, never by waiting times.

**"Nothing changed"** means: row count and checksum of **every** table are equal before and after. **"Reconciled"** means: the seven queries of 28-B §12.2 return no row.

### 10.1 Behaviour

| # | Case | Expected |
|---|---|---|
| T1 | Success, one and several lines | Order `Pending`, version 1; items, address, history, key; one reservation and one `Reserved` movement per line; reserved +q, on hand and inventory version unchanged; cart empty, cart row kept; reconciled |
| T2 | Unconfigured product: alone, among good lines, together with a short line | `409 inventory_not_configured`, available 0, warning logged; nothing changed. With a short line both are named |
| T3 | One line short, first, middle and last by product id | `409` naming only the short lines; nothing changed. Two short lines: both named |
| T4 | 12 customers, last units | Exactly as many orders as units allow; the others `409`; reconciled |
| T5 | Last unit, second checkout waits; first commits or rolls back | Second is refused, or succeeds on the true balance |
| T6 | Same key, same address: at once, later, after cancellation, with the cart filled again | Same body byte for byte, `Pending`; one order, stock reserved once; the new cart stays |
| T7 | Same key, other address; key that differs only in case | `409 idempotency_conflict`; nothing changed |
| T8 | Same key, 8 at once, Redis lock switched off | One order; all get it or a repeatable answer; never `500` |
| T9 | Two keys, one cart, Redis lock switched off | One order; second `409 cart_empty` |
| T10 | **[R]** As T9, also without the cart row lock | Deleting the lines fails for the second; one order. Proves the last safeguard |
| T11 | Key free after a refusal | Stock added, same key: `201` |
| T12 | Product, shop, price, category, quantity limit | Existing codes; nothing changed. Existing cart and checkout tests keep their assertions |
| T13 | Access | `401`; `403` for other roles; another customer's address `404`; another customer's key creates an own order; a customer never touches another cart |
| T14 | Deadline | Exactly creation + 24 h with a fixed clock, in UTC. Worker: one microsecond before untouched, at the deadline closed, released once |
| T15 | Real life cycle over HTTP | Checkout → confirm → … → dispatch; checkout → customer cancel; checkout → expiry; checkout → shop inactive. No seeded reservation. Reconciled |
| T16 | Legacy `Pending` orders | Unchanged by checkout and worker |
| T17 | 200 random actions of checkout, order actions, staff and worker | Reconciled |
| T18 | Runtime database account | Checkout and its repetition work with its privileges only. On the checkout keys it can `SELECT` and `INSERT`; `UPDATE`, `DELETE`, `TRUNCATE`, `DROP`, `REPLACE` and `ON DUPLICATE KEY UPDATE` are refused with 1142 (§9.4) |

### 10.2 Locks

| # | Case | Proves |
|---|---|---|
| T19 | Statement log of one checkout | Exactly cart, lines, shop, insert, order `FOR UPDATE`, inventory ascending, for every order of the cart lines |
| T20 | Two checkouts, same products in opposite order; checkout against staff operations, worker, deactivation | No deadlock; correct result in both orders of arrival |
| T21 | **[R]** Checkout against staff editing one of its products | The foreign-key lock on `products` is harmless or repeated |
| T22 | **[R]** After the insert, **without** the locking read: another connection uses `FOR UPDATE NOWAIT` and `SKIP LOCKED` | 3572 and no row: the insert holds the row (§5.1) |
| T23 | **[R]** After the locking read: `data_locks` | Exclusive record lock on the primary key, owned by this transaction, no gap lock |
| T24 | **[R]** Insert inside a savepoint, roll back to it | The locking read returns nothing, and the order is not registered |
| T25 | Registry: `OrderInserted` without announcement, before the save, after a failed save, with another shop, in the next transaction, in another scope, with an inventory row locked, twice | Throws each time, and `ReserveAsync` throws afterwards |
| T26 | `BeforeOrderInsert` without the shop, with another shop locked, with `REPEATABLE READ` | Throws before any statement is sent |
| T27 | Existing registry tests | Pass **unchanged** |
| T28 | Cart change (add, change, remove, clear) during checkout | Waits; correct afterwards; never `500`; a line added later stays. Also the other way round, and two changes against each other. **Implemented (C4):** `CheckoutMySqlTests.CartChanges`, `CheckoutApiTests.CartRaces` |

### 10.3 Deliberate faults

Triggers with `SIGNAL` in the throwaway database fail one statement; interceptors cut the connection or the commit answer. After each: nothing changed, the registry of a new scope is empty, and **the same key then succeeds**.

| # | Fault | Proves |
|---|---|---|
| T29 | After the order insert (trigger), and after the first save (exception) | No order without items; a flushed order is rolled back too |
| T30 | After the second order item | No partial order |
| T31 | After the idempotency record | No key without an order, so no replay of nothing |
| T32 | After the first of two reservations | No partial reservation |
| T33 | After the first of two `Reserved` movements | Ledger, reservation and balance roll back together |
| T34 | Balance update refused | Same |
| T35 | Deletion of the second cart line | The cart is never half empty, and no order exists |
| T36 | Connection cut as the commit is sent | Outcome unknown; repeated in a new scope; one order. Cut earlier, before the commit: an error, nothing saved, not repeated |
| T37 | Commit saved, answer lost | The second attempt returns the first order; stock reserved once |
| T38 | Commit answer lost three times | `503 order_outcome_unknown`; the client's repetition returns the one order |
| T39 | Commit lost, then an error before the lookup | `503`, never a refusal that claims nothing was saved |
| T40 | Real 1205 and 1213 while waiting for stock; permanently locked row | Repeated; then `409 order_busy`; nothing changed |
| T41 | Request cancelled before the commit, and during it | Nothing changed, or complete |
| T42 | Redis: expired lock during a wait; failure while releasing | One order; `201` despite the failure |

**Mutations** (each must be caught): omit the cart lock; look up the key before the lock; omit the locking read; register before the save; sort products descending; ignore a refusal; delete cart lines by a new query; omit the deadline; use another key for the retry; return the current status in a replay.

### 10.4 Existing tests that changed (C2, C4, C5, C7)

| Test | Change |
|---|---|
| `OrderCreationTests`, `OrderHistoryApiTests`, `ShopVisibilityIntegrationTests`, `CustomerOrderCancellationTests` | Their products need opening stock, entered by the test. Assertions stay |
| `CustomerOrderCancellationTests`, reserved-stock case | The reservation comes from checkout instead of being seeded |
| `CustomerOrderCancellationTests`, confirmed order | The confirmation written by the test also clears the deadline, as the real one does. Orders now have a deadline, and the check constraint of B1 demands it |
| `OrderCheckoutTests` (unit) | New dependencies and store contract |
| `InventoryStoreAccessTests`, `OrderActionStoreAccessTests` | Allow `OrderCheckout.cs` and `EfOrderCheckoutStore.cs` deliberately; rules of §5.3 added |
| `CheckoutMySqlTests`, `ACartChangeDuringCheckout_…` | **C4:** it expected the error that C4 removes. It now uses the cart service, expects the existing codes and also covers clearing |
| `InventoryStoreAccessTests`, `TransactionLockRegistryTests` | **C4:** allow `EfCartChangeStore.cs` deliberately. New orders stay with checkout alone |
| `LedgerProtectionTests`, `AppendOnlyGuardTests`, `RuntimeGrantsMySqlTests`, `ReservationMigrationMySqlTests` | C2 closure: the checkout keys are one more append-only table (§9.4). No check was removed |
| `mobile/tests`: `order-review.test.tsx`, `orders.test.ts` | **C5:** the first gets a signed-in customer and a device storage; its assertions stay. The second also expects the time limit |
| `CheckoutMySqlTests`: `AnEmptiedCart_StillBelongsToItsShop` | **C7:** stated the old rule; replaced by `AnEmptiedCart_TakesTheShopOfTheNextProduct` |
| `CheckoutMySqlTests`: shop of the cart after a checkout, statements of remove and clear | **C7:** the cart has no shop afterwards; one more statement. The helper that refills a cart by SQL now also sets its shop |
| `CheckoutMySqlTests`: `AProductChangedDuringTheWait_IsReadAgain` | **C7:** a change of quantity keeps the accepted price |
| `CartStoreAccessTests`; `InventoryBindingApiTests` | **C7:** two more methods of the writing store; a framework `400` must also have the right `traceId` |

## 11. Files

| File | Change | State |
|---|---|---|
| `Dharma.Infrastructure/Persistence/TransactionLockRegistry.cs` | §5.3 and §5.4 | C1B |
| `Order/Application/OrderCheckout.cs` | Service with attempts; new contract; refusal with lines | C2 |
| `Order/Application/OrderExpiry.cs` | `DeadlineFor` | C2 |
| `Dharma.Infrastructure/Persistence/EfOrderCheckoutStore.cs` | Locks, insert with proof, deletion of locked lines; `internal` | C2 |
| `Dharma.Infrastructure/Persistence/DharmaDbContext.cs` | Append-only guard for the checkout keys. No change of the model | C2 closure |
| `scripts/db/runtime-user-grants.sql` | Checkout keys in the append-only list | C2 closure |
| Tests | New: `NewOrderLockMySqlTests`, `TransactionLockRegistryTests`, `CheckoutMySqlTests`, `CheckoutTestHost`, `OpeningStock`. Changed: §10.4 | C1A to C2 closure |
| `Dharma.Api/Controllers/OrdersController.cs`; parameter `correlationId` in `OrderCheckout.cs`; `CheckoutApiTests` | Correlation id, `items`, narrower catch, documented `503` | C3 |
| `Order/Application/CartContracts.cs`; `Dharma.Infrastructure/Persistence/EfCartChangeStore.cs` (new), `EfCartStore.cs`, `DependencyInjection.cs` | Cart row lock (decision C3). Writing moved out of `EfCartStore` | C4 |
| Tests | New: `CheckoutMySqlTests.CartChanges`, `CheckoutApiTests.CartRaces`, `CartStoreAccessTests`. Changed: §10.4 | C4 |
| `Order/Application/`: `CartContracts.cs`, `OrderCheckout.cs`, `CartRevalidation.cs`; `Dharma.Infrastructure/Persistence/`: `EfCartChangeStore.cs`, `EfCartStore.cs`, `EfOrderCheckoutStore.cs`; `Dharma.Api/Controllers/CartController.cs` | §8.2 and §8.4 | C7 |
| `Dharma.Api.Hosting/DharmaHostExtensions.cs` | `traceId` of a framework `400` | C7 |
| `mobile/`: `src/features/cart/PriceChangeNotice.tsx` (new), `src/features/cart/cartErrors.ts`, `src/api/cart.ts`, `app/(protected)/cart.tsx`, `app/(protected)/order-review.tsx` | §7.3, changed price | C7 |
| Tests | New: `CheckoutMySqlTests.CartShop`, `.CartPrices`, `CheckoutApiTests.CartShop`, `.CartPrices`, `price-change.test.tsx`, `cart.test.ts`. Changed: §10.4 | C7 |
| `mobile/src/features/orders/`: `checkoutAttemptStorage.ts`, `checkoutStore.ts`, `PendingOrderNotice.tsx` (new), `orderReview.ts`; `mobile/src/features/cart/cartErrors.ts` (new); `mobile/src/api/`: `errors.ts`, `orders.ts` | Stored attempt, single way to order, texts by code, time limit (§7.3) | C5 |
| `mobile/app/(protected)/`: `order-review.tsx`, `cart.tsx`, `samagri.tsx`, `home.tsx` | Use them | C5 |
| Tests | New: `checkout-store.test.ts`, `checkout-screens.test.tsx`. Added to: `order-review-helpers.test.ts`. Changed: §10.4 | C5 |
| `Dharma.Api.Hosting`: `ProblemDetailsExceptionHandler.cs`, `DharmaHostExtensions.cs` | Correlation header of a `500`; no .NET type names in a `400` | C6 |
| `scripts/db/inventory-reconciliation.sql` (new) | 13 read-only checks, each proven to find its damage | C6 |
| Tests | New: `TwoHosts`, `OrderLifecycleTests`, `StaffStockRaceTests`, `MixedActionTests`, `InventoryReconciliationScript` and its tests | C6 |
| Doc 28, `05-api-contract.md`, `AI_PROJECT_STATUS.md` | Final state | C6 |

Unchanged: `IOrderInventory` and its service and store, `OrderActions.cs`, `ReservationExpiry.cs`, the worker, the B5 history, `EfTransactionBoundary`, all migrations, the seeder, the portal.

## 12. Risks and decisions

### 12.1 Risks

| # | Risk | Handling |
|---|---|---|
| 1 | The MySQL statements in §5.1 come from its documented behaviour | **Settled for MySQL 8.4.11:** proven by T22–T24 (C1A). Another version needs the proof again |
| 2 | A popular product makes its checkouts wait for each other | Inventory rows are held only for the last steps. Measure before optimising |
| 3 | **One customer can reserve the whole stock for 24 hours**, without payment | Needs a business limit (B3, open). Decision C9, blocked (§12.3) |
| 4 | Customers learn about missing stock only at checkout | Doc 28 §7.6 plans it for catalogue and cart. Decision C10 |
| 5 | Redis unavailable: cart and checkout fail, as today | No correctness problem. Not changed here |
| 6 | Several messages in `cart.tsx` and `order-review.tsx` treated every `409` alike | Settled in C5 (§7.3) |
| 7 | The runtime account may change or delete idempotency records | **Settled in the script** (§9.4). Every existing runtime account keeps these privileges until the new script has been applied to it |
| 8 | The registry depends on the names and data of EF's events (§5.4) | Tests T25 fail if an EF update changes them. Run them before every EF update |

### 12.2 Decisions

| # | Question | Decision or recommendation | State |
|---|---|---|---|
| **C1** | How is the lock of a new order proven? | Insert plus locking read (§5.2) | **Approved, implemented** (C1A, C1B, C2) |
| **C2** | Answer for a product without configured inventory | A code of its own, `409 inventory_not_configured`, which wins over `insufficient_stock` (§7.2). This replaces the first proposal, one common code | **Approved, implemented** (C2) |
| **C3** | Cart changes also lock the cart row | Yes, as Doc 28 §13.3 plans. Without it orders stay correct, but a simultaneous cart change can answer `500` | **Approved, implemented** (C4) |
| **C4** | Status in a repeated answer | `Pending`, as created. The app loads the order afterwards anyway | **Approved, implemented** (C2) |
| **C5** | Invalid key | `422` and 250 characters stay; only the characters of new keys are restricted. Stored keys keep working (§6.1) | **Approved, implemented** (C2) |
| **C6** | Fix the cart that stays bound to its shop (T16 of Doc 28) | An empty cart belongs to no shop; a cart with lines keeps its shop (§8.2) | **Approved, implemented** (C7) |
| **C7** | `cart_price_changed` cannot be resolved by refreshing | Show old and new price; the customer accepts explicitly; nothing is charged without it (§8.4) | **Approved, implemented** (C7) |
| **C8** | Opening stock | Never created automatically, neither by checkout nor by the development seeder. A new development catalogue cannot be ordered until stock is entered | **Approved**; nothing creates it. Doc 28 §14.4 is corrected (C6) |
| **C9** | Largest quantity per line or customer | 20 units per product and customer were discussed, but **not confirmed**. Until then only the technical limit of 1,000,000 per line. Analysis: §12.3 | **BLOCKED:** confirmation by the product owner required; not implemented |
| **C10** | Stock in catalogue and cart (Doc 28 §7.6, G8) | Not in this stage; separate approval. Checkout is safe without it | **Open**, not implemented |

`paymentMethod` (Doc 28 §9) stays out, because this stage has no payment.

### 12.3 Decision C9: where a limit would go (analysis only, nothing implemented)

**Today**

| Place | Check |
|---|---|
| Cart (`CartService`) | Quantity above 0. No upper limit (§9.5) |
| Checkout (`OrderCheckoutService`) | At most 1,000,000 per line, a technical limit |
| Reservation (`IOrderInventory.ReserveAsync`) | Enough unreserved stock. Nothing per customer |

**Where it would be enforced.** In the checkout transaction, after the cart lock and the lookup of the key, before the order is inserted. A repetition of an existing order is then answered as before and is not counted twice.
For each product: units in the customer's orders that still hold a reservation (`Pending`, `Confirmed`, `Processing`, `ReadyForDelivery`) plus the units in the cart must not exceed the limit.

**Simultaneous checkouts.** A customer has one cart, and every checkout locks its row first. Two checkouts of one customer therefore run one after the other, and the second sees the order of the first. No new lock is needed.
A cancellation, an expiry or a dispatch at the same moment can only lower the sum, so the worst result is a refusal that would no longer be necessary a moment later. The indexes for the query exist (`orders` by customer and status, `order_items` by order).
A check in the cart or the app would only be an early hint.

**To be confirmed by the product owner**

1. The number, and whether it is the same for every product or set per product or shop.
2. What counts: one order, all orders with an active reservation (as above), or a period of time.
3. Whether delivered orders count. If not, a customer can order again after dispatch.
4. The text for the customer, and whether staff can make exceptions.
5. Whether it is accepted that one person with several accounts is not covered.

## 13. Deliverables

| Requested | Section | | Requested | Section |
|---|---|---|---|---|
| 1 Functionality before stage C | 1 | | 8 Reservation and cart rules | 8 |
| 2 Architecture | 2 | | 9 Migration | 9.1 |
| 3 Transaction sequence | 3 | | 10 Test plan | 10 |
| 4 Lock sequence | 4 | | 11 Deployment, rollback | 9.2, 9.3 |
| 5 New-order lock registry | 5 | | 12 Risks, decisions | 12 |
| 6 Idempotency | 6 | | 13 Files | 11 |
| 7 API contracts and errors | 7 | | 14 Sub-stages | 14 |

## 14. Implementation stages

Each is approved, tested on the isolated server and reviewed on its own.

| Stage | Content | State |
|---|---|---|
| **C1A** | Proofs T22–T24 | Implemented, accepted |
| **C1B** | Lock registry with T25–T27 | Implemented, accepted |
| **C2** | Checkout service and store: locks, reservation, deadline, attempts, replay; protection of the checkout keys (§9.4) | Implemented, accepted |
| **C3** | Controller, error answers with lines, HTTP tests | Implemented, accepted |
| **C4** | Cart changes lock the cart row (decision C3), T28. Decision C6 is not part of it | Implemented, accepted |
| **C5** | Mobile: stored key, messages per code | Implemented, **awaits review** |
| **C6** | Complete regression with T15 (both APIs), T16, T17 and the rest of T20, reconciliation, documents; release list of §9.2 and §9.5 | Implemented, **awaits review** |
| **C7** | Decisions C6 and C7; steps for the runtime privileges; analysis of decision C9 | Implemented, **awaits review**; decision C9 blocked |

### 14.1 Boundaries between C2, C3 and C4

| Subject | C2, implemented | C3, implemented | C4, implemented |
|---|---|---|---|
| Stock refusals | Codes, status, precedence, list of lines in the exception | The lines in the HTTP answer (`items`) | – |
| Errors | All codes of §7.2 are thrown | `ArgumentException` no longer caught in general (N9); `503` documented | – |
| Correlation id | Passed on to ledger and log | Taken from the request | – |
| Idempotency | Complete, also for keys stored earlier | HTTP tests | – |
| Cart during checkout | Cart row and lines locked; exactly these lines deleted | – | – |
| Cart changes | Wait for checkout and cannot change its order | – | Lock the cart row first; the late request gets `404` instead of `500` |
| Cart bound to its shop | Unchanged | – | Unchanged; settled in C7 |

C2 and C3 cannot be released separately. **No release contains stage B without stage C**, and none should happen before C5, C6 and C7 are accepted and the blockers of §9.5 are settled.
