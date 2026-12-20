# Release decisions and open risks, 2026-12-20

Source: design 28-C §9.5. Nothing here has been decided or applied by this stage.

| Subject | Class | Needed |
|---|---|---|
| C6, emptied cart stays bound to its shop | **Production release blocker** once a second shop sells | Approval of the correction in Doc 28 §2.4 |
| C7, changed price | **Production release blocker** | How the customer sees and accepts the new price. Never charged silently; today the cart shows the old price until the quantity is changed |
| C9, largest order quantity | **Production release blocker** | A number, per line or customer |
| Grants of existing runtime accounts | **Production release blocker** | An operator loads `runtime-user-grants.sql` and calls its procedure for every permanent account. Not done here |
| C10, stock in catalogue and cart | Deferred | Behaviour approved (D4); implementation needs approval |
| Cart change, failed Redis release (found in C6) | Deferred | Decision on a small correction |
| `traceId` of framework 400 answers differs from `X-Correlation-ID` (found in C6) | Deferred | – |
| Cart change, unconfirmed commit | Accepted risk (C4) | – |
| Expiry worker health: Degraded is HTTP 200 | Accepted risk | Monitoring must read the body |
| Checkout, failed Redis release | Resolved (C2) | – |
| Correlation id of a 500 in the header | Resolved (C6) | – |
| .NET type names in a 400 | Resolved (C6) | – |
| Giving up an open order in the app | Resolved (decided 2026-12-20) | Review of the implementation |

Deployment order: design 28-C §9.2. Permanent accounts on the test server with old grants, left untouched on purpose: see `mysql-before.txt` (`dharma_rt_*`).
