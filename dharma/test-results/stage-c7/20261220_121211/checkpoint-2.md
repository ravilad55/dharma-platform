# Checkpoint 2: C7-A, empty cart

Implemented as designed, no migration. Focused results are in `checkpoint-2/`: checkout and cart on MySQL with life cycle and mixed actions (`a7`), customer API (`i7`), unit (`u7`), architecture (`r7`).

Existing tests changed because the approved rule changed:

| Test | Change |
|---|---|
| `AnEmptiedCart_StillBelongsToItsShop` | Stated the old rule. Replaced by `AnEmptiedCart_TakesTheShopOfTheNextProduct` |
| `EveryChange_LocksTheCartRowFirst...`, remove and clear | One more expected statement: the cart row loses its shop |
| `ACheckout_CreatesThePendingOrder...` | Expects no shop after checkout |
| `AddLineAsync` (helper) | Also sets the shop, so that two tests which refill a cart with SQL after a checkout still start from a cart that can be ordered |
| `CartStoreAccessTests` | `TryBindEmptyCartAsync` added to the list of allowed methods |
