# Checkpoint 3: C7-B, changed price

Implemented as designed (`checkpoint-1-design.md`), no migration. Description: 28-C §8.4 and §7.3.

**Deliberate faults** (made in a copy outside the repository, MySQL 3307 and Redis 6380): all 12 backend faults caught (`checkpoint-3/faults-backend.txt`), all 8 app faults caught (`faults-mobile.txt`).
Fault C1 did not compile at first and was repeated in a form that does. The copy passed unchanged before and after.

**Simultaneous requests.** Every race between acceptance, quantity change, checkout and a price change by staff runs in both orders of arrival, steered by held locks. In a free run, buyers accepted and ordered while the price changed
between 100, 110, 120 and 999: all 16 orders had a price that the customer had accepted (100, 110 or 120).

Existing tests changed because the approved rule changed:

| Test | Change |
|---|---|
| `AProductChangedDuringTheWait_IsReadAgain` | A change of quantity keeps the accepted price (100.00) |
| `EveryChange_LocksTheCartRowFirst...` | One more case: acceptance |
| `CartStoreAccessTests` | `AcceptPriceAsync` added to the allowed methods |
| `InventoryBindingApiTests` | Stricter: a framework `400` must have the correlation id as `traceId` |
