# Stage C6, final inventory validation, 2026-12-20

Branch `feature/admin-panel-project`, HEAD `794ea479913c39b1c20568188160d1fef421401c`, nothing staged or committed.
All database tests ran on the isolated test server (127.0.0.1:3307, UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e`, same before and after).

**This folder does not declare Inventory Management complete.** Stage C5 and stage C6 await formal acceptance, and four production release blockers are open.

| Suite | Passed | Failed | Skipped |
|---|---|---|---|
| Unit | 848 | 0 | 0 |
| Architecture | 46 | 0 | 0 |
| Admin API | 786 | 0 | 1 |
| Customer integration | 198 | 0 | 0 |
| Mobile Jest | 241 | 0 | 0 |

Skipped: `DevDataCopyMigrationMySqlTests`, which needs a copy of the development data. It was skipped before this stage too.

| File | Content |
|---|---|
| `build.txt`, `*.trx` | Full rebuild (0 warnings, 0 errors) and all backend results |
| `lifecycle.txt` | T15: cart to dispatch through both HTTP APIs |
| `staff-races.txt` | Checkout against each staff stock operation, both orders of arrival, and five mixed rounds |
| `mixed-actions/` | T17: the 200 operations of each seed. Seeds 20261220, 1, 271828, 314159, 602214 |
| `repeats/` | Repeated runs, see below |
| `inventory-reconciliation.sql`, `reconciliation-output.txt`, `reconciliation-self-test.txt` | The 13 read-only checks, 37 runs with 0 differences, and proof that each check finds its own damage |
| `security.md` | Security checks and the two corrections |
| `mobile-*.txt` | Jest, types, lint, Android bundle |
| `decision-probe/` | Present behaviour behind decisions C6, C7, C9, C10, over HTTP |
| `release-decision-checklist.md`, `known-issues.md` | Open decisions, blockers, known issues |
| `mysql-before.txt`, `mysql-after.txt` | Server UUID, databases, users |
| `git-before.txt`, `git-after.txt`, `sha256-before.txt` | Repository state |

## Repeated runs

- `rep1` to `rep5`: mixed operations and staff races, 18 tests each. 89 of 90 passed. `rep2`, seed 314159, failed the test's own minimum of three successful dispatches; stock was consistent.
- The warm-up then got more orders that are ready for dispatch. The minimum was not lowered.
- `rep6` to `rep8`: mixed operations after that change, 15 of 15 passed. The full run passed as well.

The same seed gives the same list of choices, not the same interleaving: eight operations run at once.

The logs contain only invented phone numbers and development sign-in codes of the test environment.
