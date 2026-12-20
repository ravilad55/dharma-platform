# Checkpoint 4: security and release issues

The temporary test that produced `probe/output.txt` is kept as text in `probe/` and is no longer in the repository.

## Runtime privileges

- The script protects `order_idempotency_records` like the other seven append-only tables. The application refuses changed or deleted records as well.
- Tried on the isolated server with an account that had the old privileges: before, `UPDATE` and `DELETE` were allowed; after loading the current file and calling the procedure, both are refused with 1142 and `carts` can still be changed.
- Steps, preconditions and three checks for the operator: 28-C §9.4.
- **No permanent account was connected to or changed.** Nothing here shows what privileges a permanent account has. Release blocker until an operator has done the steps.

## Redis cannot release the lock of a cart change

| Question | Answer |
|---|---|
| Is the change saved? | Yes. The lock is released after the commit |
| Is the answer misleading? | Yes: `500` for a saved change |
| Is it handled safely? | Orders, stock and prices are never wrong. Repeating an **add** adds again (measured: 1, then 5, then 9 for two requests of 4). Every other change can be repeated without harm |
| Recommendation | Catch and log the failure in `CartService.ChangeAsync`, as checkout does. Small, no new contract. Keys for cart requests would be a redesign and are not needed for this |
| State | Approved by the user on 2026-12-20 and implemented afterwards, see `redis-release/` and `README.md` |

## Correlation id of a framework 400

Fixed: `traceId` is now the id of the `X-Correlation-ID` header. Tested over HTTP for five malformed requests of the customer API and in the admin API.

## App: lint and types

| Check | Result | Caused by C7 |
|---|---|---|
| `npm run lint` | The same 3 errors and 2 warnings as in C6: product image component created during render (`cart.tsx`, `order-review.tsx`, `samagri.tsx`), unused `shadows`, one `require()` in a test | No |
| `npm run typecheck` | Stops at TS5101: `baseUrl` in `tsconfig.json` is deprecated | No |
| `tsc` with `--ignoreDeprecations 6.0` | One error in app code, `OnboardingComponents.tsx(272,19)`; the other messages are missing Jest types in test files | No |

None of these was changed.

## C9, largest order quantity

BLOCKED, confirmation by the product owner required. Nothing was implemented. Analysis: 28-C §12.3.
New finding: the cart has no upper limit, and 2,147,483,647 + 1 becomes negative there. Checkout refuses both, so no order or stock is affected. Reported, not changed.
