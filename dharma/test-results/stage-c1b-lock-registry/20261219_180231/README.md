# Stage C1B: lock registry extensions, T25–T27

Run on 2026-12-19 against HEAD `794ea479913c39b1c20568188160d1fef421401c` plus the uncommitted files below.
Design: `docs/architecture/28-stage-c-checkout-design.md` §5. The document itself was not changed.

**Result: T25, T26 and T27 pass. Nothing in the application calls the new methods yet.**

## Files

| File | Change |
|---|---|
| `backend/src/Dharma.Infrastructure/Persistence/TransactionLockRegistry.cs` | `BeforeCartLock`, `CartLocked`, `HoldsCart`, `BeforeOrderInsert`, `OrderInserted`; recognises the end of the server's transaction |
| `backend/tests/Dharma.Admin.Api.Tests/NewOrderLockMySqlTests.cs` | New, 41 test cases on real MySQL |
| `backend/tests/Dharma.Architecture.Tests/TransactionLockRegistryTests.cs` | New, 3 tests |

## Addition to the approved design

§5.3 protects the registration itself. It does not cover what happens **afterwards**: EF's transaction object survives a deadlock and a return to a savepoint, so
`HoldsOrder` would have stayed true. The registry therefore listens to EF's own events for its context.

| Event | Result |
|---|---|
| Commit, rollback | No transaction: every method throws. The next transaction starts empty |
| Deadlock (1213), also if the caller swallows it | Every method throws until the transaction object is gone |
| Connection lost | The same, once a statement has noticed it |
| Return to a savepoint, EF's own or a named one | If a new order was announced: the announcement and all order entries are withdrawn. Cart and shop entries stay, as their locks do |
| Lock timeout (1205) | Nothing changes: MySQL undoes only the statement and keeps the locks |

This also applies to the existing methods. They behave differently only in a transaction that the server has already ended; there they used to report locks that no longer existed.

## Limits

1. The registry cannot see the locking read. `OrderInserted` checks announcement, transaction, shop, lock order and the saved state; that the read returned the row is the duty of the store.
2. If a deadlock appears while rows are read, EF does not name the context. It is then assigned to the registry that the sending method used last. Every store asks the registry before its locking statement, so this holds; a method that never used it and swallowed the error would not be covered.
3. A cut connection is noticed only by the next statement.
4. Savepoints or `ROLLBACK` sent as plain SQL are not seen. An architecture test forbids them in `src`.

## T25 to T27

| Test | Cases |
|---|---|
| T25 | 25, all passed: 8 unproven situations, second registration, failed save, savepoint after the registration, savepoint with an existing order, commit, rollback, 6 swallowed deadlocks, deadlock through the real boundary, lock timeout, lost connection, and 2 for a deadlock of another scope. |
| T26 | 9, all passed; no statement was sent in any of them |
| T27 | The existing test files are unchanged, and all their tests pass |
| Cart | 6, all passed |
| Complete sequence | 1, passed: cart, shop, insert, locking read, registration, `ReserveAsync`, commit |

One case differs from the wording of T25. After a **second** `OrderInserted`, which is refused, `ReserveAsync` still works, because the first registration is true.

## Evidence

- Deadlocks are real. The test output in `Admin.Api.trx` shows error 1213, EF's events, and the probe of an independent connection.
- `mutations.txt`: 16 defects put into a copy of the registry outside the repository, each caught by at least one test.
- `backend-summary.txt`, `build.txt`: full rebuild, all four suites.
- `mysql-before.txt`, `mysql-after.txt`, `databases-and-users-created-and-dropped.txt`: server UUID, and everything created was dropped.
- `baseline-sha256.txt`, `final-sha256.txt`: only the three files above differ.
