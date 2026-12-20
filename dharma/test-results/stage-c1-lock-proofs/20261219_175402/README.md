# Stage C, step 1A: new-order lock proofs T22–T24

Run on 2026-12-19, 17:54 IST (12:24 UTC in the logs), against HEAD `794ea479913c39b1c20568188160d1fef421401c`.
Design: `docs/architecture/28-stage-c-checkout-design.md` §5.1, §5.2 and §10.2.

**Result: T22, T23 and T24 are proven. 5 of 5 test cases passed, in the only run made.**

## T22: the insert alone holds the order

Run twice, with the two probes in either order, because the first probe changes how the lock is listed.

| Moment | `FOR UPDATE NOWAIT` | `FOR UPDATE SKIP LOCKED` |
|---|---|---|
| Control: a committed order that nobody holds | row | row |
| Order inserted, not committed, no locking read by the writer | error 3572 | no row |
| After the writer's rollback | no row | no row |
| Same id inserted again, not committed | error 3572 | not repeated |
| After the writer's commit | row | row |

The server's statement history of the writer's connection shows the insert and no `FOR UPDATE` or `FOR SHARE`.

## T23: the lock after the locking read

Transaction 4038445 on connection 103948, order `9aca06fc-341f-45cc-b5f8-1ef808b0cc28`. All its record locks after the locking read:

| Table | Index | Mode | Status | Data |
|---|---|---|---|---|
| **`orders`** | **PRIMARY** | **X,REC_NOT_GAP** | **GRANTED** | **`9aca06fc-…cc28`** |
| `pooja_shops` | PRIMARY | S,REC_NOT_GAP | GRANTED | the order's shop (foreign key) |
| `users` | PRIMARY | S,REC_NOT_GAP | GRANTED | the order's customer (foreign key) |

- The `orders` record was not listed before the locking read, only after it.
- `INNODB_TRX` names the same transaction for the same connection, with `READ COMMITTED`.
- No gap lock is listed. Another connection also inserted the ids directly below and above (`…cc27`, `…cc29`) at once.
- After the commit, the transaction has 0 rows in `data_locks`, and `NOWAIT` returns the order.
- Control: `REPEATABLE READ` with a missing id gives a lock that covers a gap (`X` on the supremum record), and the gap check rejects it.

## T24: returning to a savepoint

Both cases first write another order in the same transaction, before the savepoint.

| | Named savepoint | EF Core's own savepoint |
|---|---|---|
| Cause | `ROLLBACK TO before_order` | `SaveChanges` inserts the order, then fails on the next insert with 1062; EF sends ``ROLLBACK TO `__EFSavePoint` `` |
| Transaction before and after | 4043324, still open | 4044945, still open |
| `SELECT … FOR UPDATE` for the order | no row | no row |
| `NOWAIT` from another connection, transaction still open | no row (3572 before the rollback) | no row |
| Orders in the real `TransactionLockRegistry` | 0; `RequireOrderWithShop` refuses | 0; `RequireOrderWithShop` refuses |
| After the commit | order absent, earlier order present | order absent, earlier order present |

The registry was reached through the existing `EfOrderActionStore.LockOrderAsync`, which returned null. Control: it finds and registers the earlier order in the same transaction.

## Observations and limits

1. **`data_locks.THREAD_ID` can name the wrong connection.** In T22 the first probe makes the writer's lock visible. The row then has the writer's `ENGINE_TRANSACTION_ID` but the *observer's* thread. Ownership must be read from the transaction id. In T23 both agree.
2. **T24 does not test the planned registration.** `OrderInserted` does not exist yet. Proven is that the locking read it will depend on finds nothing, and that the existing store then registers nothing. The planned method itself is covered by T25–T27.
3. The registry offers no call counter. "Nothing registered" comes from its private list of orders, read by reflection, and from its public methods.
4. Locks on other rows stay after the return to the savepoint, as §5.1 says: here the foreign-key locks on shop and customer, and a shared lock on the duplicate history row.
5. Valid for MySQL 8.4.11 and `READ COMMITTED`. The case "a deadlock ends the transaction" (§5.1, number 2) was not part of this step.

## How it was run

- Each participant has its own unpooled connection; the connection ids are asserted to differ. Every step is awaited before the next. There are no delays.
- Limits: 2 s lock wait, 10 s per command, 180 s per test, 480 s for the run.
- The proofs were built from a `git archive` copy of HEAD outside the repository, plus one new file. Nothing in the repository's source was added, changed or built.
- To repeat: copy `NewOrderLockProofMySqlTests.cs.txt` as `.cs` into `backend/tests/Dharma.Admin.Api.Tests` of such a copy, set the two test variables from `docs/development/local-development.md`, and run `dotnet test --filter "FullyQualifiedName~NewOrderLockProofMySqlTests"`.

## Files

| File | Content |
|---|---|
| `test-output.txt`, `proofs.trx` | Every statement, connection, transaction id, error and lock row |
| `NewOrderLockProofMySqlTests.cs.txt` | The proof code |
| `mysql-before.txt`, `mysql-after.txt` | Server UUID, databases, users |
| `databases-created-and-dropped.txt` | From the server's binary log: 5 created, the same 5 dropped |
| `baseline-sha256.txt`, `final-sha256.txt` | 981 files, identical |
| `baseline-git.txt`, `final-git.txt` | Branch, HEAD, status |
| `build.txt` | Build of the copy |
