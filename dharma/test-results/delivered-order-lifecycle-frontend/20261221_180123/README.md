# Admin Orders frontend phase 3: Mark as Delivered

21 December 2026 · branch `feature/admin-panel-project` · not committed, not deployed, waiting for review

## 1. Summary

Administrators and shop owners can mark a dispatched order as delivered in the portal. The button opens a confirmation that says the step is final. Nothing is shown as delivered before the server
has confirmed it.

| Check | Result |
| --- | --- |
| Full portal suite | **633 of 633 passed**, 52 files (605 before, 28 new) |
| TypeScript, ESLint, formatting, production build | All passed |
| Accessibility (axe, WCAG A/AA) | No violations on 19 screens |

**Not tested yet:** the real API. All checks used mocked answers in the shape of the accepted contract. A run on the isolated Test server needs separate approval.

## 2. Files (in `admin/src/`)

| File | Change |
| --- | --- |
| `features/orders/types.ts`, `format.ts` | The action `deliver` and its label "Mark as Delivered" |
| `features/orders/rules.ts` | Delivery for dispatched orders; the cancellable statuses are now listed on their own |
| `features/orders/OrderActionPanel.tsx` | The confirmation, and focus on the result after a dialog closes |
| `components/ConfirmDialog.tsx` | Two optional settings: start on the safe button, and a signal when the dialog has closed. Other dialogs keep their defaults |
| `features/orders/OrderDelivery.test.tsx` | **New:** tests of the delivery |
| `features/orders/OrderActions.test.tsx`, `rules.test.ts`, `api.test.ts`, `components/ConfirmDialog.test.tsx` | Extended |

The request code (`api.ts`) and the recovery code (`useOrderActions.ts`) already fitted and were not changed. No dependency was added.

## 3. Endpoints used

| Role | Endpoint |
| --- | --- |
| Administrator | `POST /api/v1/admin/orders/{orderId}/deliver` |
| Shop owner | `POST /api/v1/partner/shops/{shopId}/orders/{orderId}/deliver` |

No body. `If-Match` carries the order version and `Idempotency-Key` the identity of the request, as for the other actions.

## 4. Administrators

They see the button on dispatched orders of every shop, and on no other status. Tested: each status, the request, and the full way from the list to the delivery and back.

## 5. Shop owners

- The same behaviour, for their own shops only. An address with another shop's order shows "Order not available" without asking the server.
- If they lose the shop while the page is open, a 403 or 404 removes the order and its customer data from the screen. The message does not tell whether the order exists.

## 6. Confirmation

- Title "Confirm order delivery", the order number and shop, the approved text, and the buttons "Confirm Delivery" and "Go Back".
- The focus starts on "Go Back", so an accidental Enter sends nothing. Escape also closes the dialog.
- Repeated clicks send one request. While it runs, both buttons are disabled.
- If someone else completes the order while the question is open, the dialog closes after the next reading.
- **Fixed on the way:** after a confirmation dialog closed, the keyboard focus was lost instead of moving to the result. This also affected dispatching. Both are fixed and tested.

## 7. Lost or unclear answers

The existing recovery is used. The order is always read again first:

| Order after the reading | What the user sees |
| --- | --- |
| Delivered | The normal success message |
| Still Dispatched | "Not recorded so far", and the action can be chosen again. The retry has the **same request identity** and version, so it cannot count twice |
| Cannot be read | "It is not known whether … worked". The button stays disabled until "Check again" has read the order |

Tested for a lost connection, a timeout and the server's "outcome unknown", and in the browser.

## 8. Cancel button

Cancelling is offered for Pending, Confirmed, Processing and Ready only, as on the server. Dispatched, Delivered and Cancelled orders do not show it.

The portal did not show a wrong Cancel button before: dispatched orders had no actions at all. The old rule would have added one as soon as the delivery action was introduced, and this is now
prevented. Older orders without reserved stock can still be cancelled before dispatch; the rules on the server are unchanged.

## 9. Details, history, list and counts

| Area | After a delivery |
| --- | --- |
| Details | Status Delivered, no actions left, customer details unchanged |
| History | The server's own entry, with its time and role |
| List | Read again: gone from the Dispatched filter, present under Delivered |
| Counts | Read again from the server, never calculated in the portal |
| Back to orders | Keeps filter and page |

The delivery sends no inventory or payment request, and the page says nothing about payment.

## 10. Tests

New: 26 cases in `OrderDelivery.test.tsx` and 2 elsewhere. They cover visibility, the dialog, success, refusals (403, 404, 409, 412), lost answers, retries, both roles and the way
back to the list.

Regression: confirm, start processing, mark ready, dispatch and cancel passed in the full suite. No React warnings appeared.

One test failed during development and showed the focus problem of section 6. No test was weakened to pass.

## 11. TypeScript, ESLint, formatting, build

All exited with code 0. The build repeats the known notice that the main script is over 500 kB (1.14 MB, 356 kB compressed). Outputs: `evidence/`.

## 12. Accessibility and browser check

Production build in Chromium, synthetic data, 19 screens at 1440, 1024 and 768 px: no violations and no sideways overflow. The check does not replace a test with a screen reader. The console
showed only the network errors that the test caused on purpose. Details: `evidence/browser-checks.txt`.

## 13. Screenshots (synthetic data)

| Screen | File |
| --- | --- |
| Dispatched orders | [admin-desktop-01](screenshots/admin-desktop-01-list-dispatched.png) |
| Dispatched order | [admin-desktop-02](screenshots/admin-desktop-02-details-dispatched.png) |
| Confirmation | [admin-desktop-03](screenshots/admin-desktop-03-dialog.png) |
| Delivered | [admin-desktop-04](screenshots/admin-desktop-04-details-delivered.png) |
| Delivered orders | [admin-desktop-05](screenshots/admin-desktop-05-list-delivered.png) |
| Answer lost, not recorded | [admin-desktop-06](screenshots/admin-desktop-06-lost-not-saved.png) |
| Answer lost, order not readable | [admin-desktop-07](screenshots/admin-desktop-07-lost-cannot-check.png) |
| After "Check again" | [admin-desktop-08](screenshots/admin-desktop-08-lost-but-saved.png) |
| Shop owner | [01](screenshots/owner-desktop-01-list-dispatched.png) · [02](screenshots/owner-desktop-02-details-dispatched.png) · [03](screenshots/owner-desktop-03-dialog.png) · [04](screenshots/owner-desktop-04-details-delivered.png) · [05](screenshots/owner-desktop-05-list-delivered.png) |
| Tablet 1024 px | [01](screenshots/admin-tablet-landscape-01-details-dispatched.png) · [02](screenshots/admin-tablet-landscape-02-dialog.png) · [03](screenshots/admin-tablet-landscape-03-details-delivered.png) |
| Tablet 768 px | [01](screenshots/admin-tablet-portrait-01-details-dispatched.png) · [02](screenshots/admin-tablet-portrait-02-dialog.png) · [03](screenshots/admin-tablet-portrait-03-details-delivered.png) |

## 14. Limitations

1. No run against the real API and database yet.
2. A delivery confirmed by mistake cannot be undone.
3. Failed deliveries still cannot be recorded; those orders stay Dispatched.
4. The portal must be released after the backend and its migration. Against an older backend the button would only give an error.
5. `docs/AI_PROJECT_STATUS.md` and document 28 §20.8 still say that the portal button is missing. Documents were outside this phase.

## 15. Git

| | Before | After |
| --- | --- | --- |
| Branch | `feature/admin-panel-project` | same |
| HEAD | `6c88062ac3196e5d385da4238f55a9204755defd` | same |
| Staged | 0 | 0 |
| Stashes | `ee619f5f`, `372a026e` | same |

New in the working tree: changes in `ConfirmDialog.tsx` and its test, and this report folder. The orders module was already new and uncommitted. Lists: `evidence/git-before.txt`, `evidence/git-after.txt`.

## 16. Not modified

- **Backend, mobile app, documents and scripts:** checksums of all uncommitted files show that only the 10 files of section 2 changed (`evidence/files-changed-by-this-phase.txt`); no other tracked file became
  modified.
- **MySQL and Redis:** no connection was made, and no migration was run.
- **Stashes, permissions, sign-in, configuration and dependencies:** unchanged.
