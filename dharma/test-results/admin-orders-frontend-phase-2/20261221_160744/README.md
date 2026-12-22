# Admin Orders Frontend Phase 2: completion report

Date: 2026-12-21. Status: implemented and tested, waiting for review. Not committed, not deployed.

**Two points need your attention first**

1. **The list does not show the customer's name.** The accepted Phase 1 list API leaves it out on purpose, so showing it needs a backend change. See section 9.
2. **The module has not been run against the live API.** It was tested with mocked answers in the shape of the real contract. The screenshots use synthetic data.

## 1. Summary

The portal has a working Orders module for administrators and shop owners: list, filters, counts, details and the five existing actions (confirm, start processing, mark ready, dispatch, cancel).

- **List:** newest first, with paging, search, and filters done by the server. The filters are kept in the page address, so "Back to orders" returns to the same list.
- **Counts:** eight cards with the server's own counts. A click filters the list by that status. The counts follow the search, dates and shop, but not the chosen status.
- **Details:** order, customer and delivery, shop, items, price and status history. Missing values are shown as missing.
- **Actions:** only those the order's status allows. Cancelling asks for a reason; dispatching asks for confirmation.
- **Lost answers:** if an action times out or its result is unclear, the order is read again before anything else can be sent. A retry repeats the same request with the same key, so the server cannot carry it out twice.

Steps followed: inspection of the portal and API, list and filters, counts, details, actions, tests, browser review, final checks.

## 2. Files

**Created** in `admin/src/features/orders/`

| Files | Purpose |
| --- | --- |
| `types.ts`, `api.ts`, `hooks.ts` | Contracts, requests, caching |
| `rules.ts`, `format.ts`, `filters.ts`, `useNow.ts` | Allowed actions, labels, filter rules, current time |
| `OrdersPage.tsx`, `MyShopOrdersPage.tsx`, `OrderListView.tsx`, `OrderFilters.tsx`, `OrderSummaryCards.tsx`, `OrderStatusChip.tsx` | List |
| `OrderDetailPage.tsx`, `MyShopOrderDetailPage.tsx`, `OrderDetailView.tsx`, `OrderSections.tsx` | Details |
| `useOrderActions.ts`, `OrderActionPanel.tsx`, `CancelOrderDialog.tsx` | Actions |
| `testData.ts`, `rules.test.ts`, `api.test.ts`, `OrderList.test.tsx`, `OrderDetail.test.tsx`, `OrderActions.test.tsx` | Tests |

**Modified** in `admin/`

| File | Change |
| --- | --- |
| `src/app/routes.tsx`, `routes.test.tsx` | Four order routes and their tests |
| `src/layout/navigation.tsx`, `Sidebar.test.tsx` | "Planned" removed from Orders and My shop orders |
| `src/features/planned/modules.ts` | The two placeholder entries removed |
| `src/api/errors.ts` | Messages for the order error codes |
| `src/components/FormDialog.tsx` | Optional `cancelLabel`, so the dialog can say "Keep order". Default unchanged |
| `src/features/dashboard/metrics.tsx` | Text for the orders figure corrected; still no number |
| `README.md` | One line in the structure list |

No dependency was added to the project.

## 3. Screens and routes

| Route | Role | Screen |
| --- | --- | --- |
| `/orders` | ADMIN | Orders of every shop |
| `/orders/:orderId` | ADMIN | One order |
| `/my-shop/orders` | POOJA_SHOP | Orders of an owned shop |
| `/my-shop/orders/:shopId/:orderId` | POOJA_SHOP | One order of an owned shop |

## 4. API endpoints reused

`{scope}` is `/api/v1/admin` or `/api/v1/partner/shops/{shopId}`.

- `GET {scope}/orders`
- `GET {scope}/orders/summary`
- `GET {scope}/orders/{orderId}`
- `POST {scope}/orders/{orderId}/confirm`, `/start-processing`, `/ready`, `/dispatch`, `/cancel`
- For the choice of shop: `GET /api/v1/admin/shops` and `GET /api/v1/partner/shops`

## 5. Administrators and shop owners

| | Administrator | Shop owner |
| --- | --- | --- |
| Orders | Every shop, with a shop filter | Owned shops only; a choice appears if there are several |
| Customer name, phone, address | On the order's page | On the order's page, own shop only |
| Another shop's order | Allowed | Not requested; "Order not available" |
| Who changed the status | "Administrator" | "Dharma administrator" |

Privacy:

- 403 and 404 look the same, so the page never tells whether another shop's order exists. If access ends while an order is open, its data disappears from the screen.
- An order's details are removed from the portal's memory when the page is closed, in line with the server's `no-store`.
- The search refuses texts that look like phone numbers, because the search text becomes part of the page address.
- The module writes nothing to the console.

## 6. Tests

| Run | Result |
| --- | --- |
| Full portal suite, final code | **605 of 605 passed**, 51 files, 162 s, no React warnings |
| Of these, new for orders | 84 in the module, 7 for routes, 2 for navigation |
| Portal suite before this work | 512 of 512 |

Every topic of section 8 of the brief is covered: list, paging, search and filters, counts, both scopes, details, missing data, actions by status, success, failure, double clicks, uncertain answers, loading, empty and error states, and denied access.

The tests and the browser review found these problems, all fixed:

- An invalid "from" date hid an invalid "until" date.
- On tablets, status, total and actions were cut off at the right.

A review of the code also found that a failed refresh gave no message. It now does, and actions are blocked until the order has been read again.

## 7. ESLint, TypeScript and build

| Check | Result |
| --- | --- |
| `npm run typecheck` | Passed |
| `npm run lint` (no warnings allowed) | Passed |
| `npm run format:check` | Passed |
| `npm run build` | Passed, with Vite's notice that the main script is over 500 kB (1.14 MB, 356 kB compressed) |

Full output is in `evidence/`.

## 8. Screenshots

These show the production build in Chromium with **synthetic data**; no database or API was used. All 15 pages had no violations in the automated WCAG A/AA check (axe) and no sideways page overflow. This check does not replace a test with a screen reader.

| Screen | File |
| --- | --- |
| Orders list | [admin-desktop-01-list.png](screenshots/admin-desktop-01-list.png) |
| List filtered by a card | [admin-desktop-02-list-pending.png](screenshots/admin-desktop-02-list-pending.png) |
| Order details | [admin-desktop-03-details-pending.png](screenshots/admin-desktop-03-details-pending.png) |
| Cancel dialog | [admin-desktop-04-cancel-dialog.png](screenshots/admin-desktop-04-cancel-dialog.png) |
| After a lost answer | [admin-desktop-05-uncertain-answer.png](screenshots/admin-desktop-05-uncertain-answer.png) |
| After confirming | [admin-desktop-06-details-confirmed.png](screenshots/admin-desktop-06-details-confirmed.png) |
| Confirmation time passed | [admin-desktop-07-details-late.png](screenshots/admin-desktop-07-details-late.png) |
| No matches | [admin-desktop-08-list-empty.png](screenshots/admin-desktop-08-list-empty.png) |
| Shop owner: list | [owner-desktop-01-list.png](screenshots/owner-desktop-01-list.png) |
| Shop owner: dispatch dialog | [owner-desktop-02-dispatch-dialog.png](screenshots/owner-desktop-02-dispatch-dialog.png) |
| Shop owner: after dispatch | [owner-desktop-03-details-dispatched.png](screenshots/owner-desktop-03-details-dispatched.png) |
| Tablet 1024 px: list | [admin-tablet-landscape-01-list.png](screenshots/admin-tablet-landscape-01-list.png) |
| Tablet 1024 px: details | [admin-tablet-landscape-02-details.png](screenshots/admin-tablet-landscape-02-details.png) |
| Tablet 768 px: list | [admin-tablet-portrait-01-list.png](screenshots/admin-tablet-portrait-01-list.png) |
| Tablet 768 px: details | [admin-tablet-portrait-02-details.png](screenshots/admin-tablet-portrait-02-details.png) |

## 9. Limitations and open points

**Needs a decision**

- **Customer name in the list.** The brief asks for it, but the list API does not send it. Following the rule to stop where a backend change is needed, the list says that customer details are on each order's own page. Adding the name means changing the list contract and its Phase 1 privacy test. Loading each order only to get the name was rejected: it would read phone numbers and addresses for every row.

**Not available from the API**

- Product images in an order.
- Shop details other than the name.
- An action for Delivered. The status is shown and counted, but cannot be set.
- Payment information.

**Other limits**

- No end-to-end run against the real API and database was made. One on the isolated Test stack is advisable before release.
- The administrators' shop filter lists the first 100 shops, as on the products page.
- The list does not update by itself; it has a Refresh button.
- Reloading the browser page requires signing in again, as everywhere in the portal, and the list's filters are then lost.
- `docs/AI_PROJECT_STATUS.md` still says that there is no portal page for orders. Documents outside the portal were left alone.

## 10. Git

| | Before | After |
| --- | --- | --- |
| Branch | `feature/admin-panel-project` | same |
| HEAD | `6c88062ac3196e5d385da4238f55a9204755defd` | same |
| Staged files | 0 | 0 |
| Stashes | 2 | the same 2 |

The working tree holds the earlier Phase 1 changes, the 9 modified and 26 new portal files of section 2, and the report folders. Lists: `evidence/git-before.txt` and `evidence/git-after.txt`.

## 11. Confirmation

- **Backend, mobile app, docs and scripts:** not modified. A fingerprint (SHA-256) of all their uncommitted changes and new files is identical before and after: `aef21ffb…b40f69`.
- **Database:** not used. No connection, migration or data change.
- **Stashes:** neither was touched.
- **Permissions, sign-in, configuration and secrets:** not changed.
