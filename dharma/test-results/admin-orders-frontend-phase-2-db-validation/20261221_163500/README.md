# Admin Orders Phase 2: end-to-end validation on the isolated Test stack

Run on 21 December 2026, 16:35 to 16:52 IST. Branch `feature/admin-panel-project`, HEAD `6c88062`, with the uncommitted Phase 1 and Phase 2 work.

## Result: PASS

The real portal, the real APIs, MySQL and Redis work together for administrators and shop owners. **No application defect was found.** No application code, test, schema or permanent account was changed.

| Check | Passed | Failed |
|---|---|---|
| Browser and API checks | 254 | 0 |
| Portal tests | 605 | 0 |
| TypeScript, ESLint, formatting, production build | all | 0 |

Some things could not be tested; see [Limits](#limits). The main ones are Delivered orders, non-zero tax, discount and delivery charge, and the permanent runtime account's own database permissions.

## A. Environment

| Item | Value |
|---|---|
| MySQL | 8.4.11, `127.0.0.1:3307`, container `dharma-test-mysql-1`, server UUID `d6dc0ba2-f774-11f1-8877-26da3485ed0e` (same as in the earlier reports) |
| Redis | 7.4.11, `127.0.0.1:6380`, container `dharma-test-redis-1`, empty before the run |
| Database | `dharma_it_e2e_20261221_4a3d15987ba7`, created for this run; the 18 migrations ran only there |
| Database account | `root` of the Test server, the login the test suites use |
| Portal | production build, served locally in front of the admin API |
| APIs | published from an unmodified copy of `backend/src`; only connection and sign-in limit settings differed |

**Development was not used.**
- Both APIs were configured for ports 3307 and 6380 only.
- A watcher looked for connections to 3306 and 6379 about once a second: 348 checks, none found. It could miss a very short connection.
- Docker's network counters of the Development containers were identical before and after. They were read without connecting.

**Data.** The run used 30 orders in three shops: 24, 4 and 2. Accounts, shops, stock, checkouts and status changes were all made through the APIs or the project's own admin command. No row was edited by hand. All people and phone numbers are invented.

## B. Administrator

All passed:
- **List:** correct total, newest first, paging, page sizes.
- **Search and filters:** order number, each status, dates, shop, all combined, and clear. Returning from an order keeps the filters.
- **Cards:** all eight match the server's counts, and clicking one filters the list.
- **Details:** customer, address, items, prices, status and history match the server for seven orders, including addresses without a second line.
- **Actions:**

| Action | Result |
|---|---|
| Confirm, Start processing, Mark ready | One request each, with the version shown on the page. The new status appears only after the server's answer. |
| Dispatch | Asks first. "Not yet" sends nothing. |
| Cancel | Needs a reason, and "Other" also needs a note. A phone number in the note is refused. |
| After an action | Details, history and counts are up to date. Dispatched and cancelled orders offer no action. |
| Order changed elsewhere meanwhile | Refused (412), explained, and the real status is shown. |
| Five steps the status does not allow, sent straight to the API | All refused (409); nothing changed. |

## C. Shop owner

The list, filter, card, details and action checks passed for the owner's own orders too. History records the owner's steps as "partner".

| Attempt | Result |
|---|---|
| Another shop's list, counts or order | 404 |
| Another shop's order under the owner's own shop id | 404 for reading and for all five actions |
| Administrator routes | 403; the portal shows "Access denied" |
| Changed ids in the portal's address | "Order not available", with no order or customer data |
| Customer token, forged token or no token | 401 |
| Administrator on the shop-owner route | 403 |

The targeted order was unchanged after all attempts.

**Former owner.** A shop was transferred while its old owner had an order open.
- The old owner's next action was refused (404), and the customer data left the page.
- List, counts and details were refused as well.
- The new owner could open the orders.
- After the owner role was removed, a token that was still valid was refused (403).

## D. Privacy and security

- **Lists and counts:** no customer name, phone number or address in any answer. A list row has only id, order number, shop, status, total, currency, item count and two times.
- **Details:** customer data appears only here, for the administrator and the shop's current owner.
- **Caching:** the details answers checked are marked `no-store`, and reopening an order reads it from the server. Browser storage held no customer data or tokens.
- **Errors:** none of the 21 refusals contained customer data or server internals.
- **Logs:** about 34,000 lines of both APIs held no customer data, tokens or passwords, apart from the lines described next.
- **Sign-in codes:** the test-only code sender prints the sign-in phone number and code (35 lines). This is its purpose, and it refuses to run outside Development and Test. The raw logs were deleted.

## E. Recovery from uncertain answers

Faults were created in the browser, between the portal and the real API. Results were the same for both roles.

| Situation | Result |
|---|---|
| Three clicks at the same moment | One request, one change |
| Server saved the change, answer lost | The portal reads the order again and shows the real status |
| Same request sent again to the API | First result returned; no second change |
| Request never arrived | The portal says it is not recorded. The retry has the **same key and version** and runs once. |
| Answer lost and the order cannot be read | Outcome called unknown and all actions blocked until "Check again" finds the real status |
| No answer within 15 seconds | Nothing is claimed while waiting; then the real status is shown |

## F. Regression

| Check | Result |
|---|---|
| Portal tests | 605 of 605 in 51 files, equal to the baseline |
| Orders tests (part of the 605) | 84 of 84 in 5 files |
| TypeScript, ESLint (no warnings allowed), Prettier | passed |
| Production build | passed, with the bundler's notice that a file exceeds 500 kB |
| Automated accessibility check | 11 screens of this run, no violations |

The baseline's 15 accessible screens were not repeated one by one. This run used desktop width only; tablet widths were checked in the Phase 2 report.

## G. Cleanup

- Removed: the one database (31 tables, 30 orders), 13 Redis keys (all from this run's sign-ins), the local servers and the temporary files.
- No database account was created and no grant was changed.
- **Identical before and after:** database list, table checksums, schema, accounts, grants, server settings, Redis (empty) and the Development counters.
- The database `dharma_it_devcopy_20261216_153521` and three `dharma_rt_*` accounts existed before this run and were left alone.

## H. Git

HEAD, branch and both stashes are unchanged, and nothing is staged. The checksum of all tracked changes and that of all earlier untracked files are the same as before. Only this report folder is new.

## I. Assessment: PASS

**Application defects:** none.

**Test data and tool mistakes, corrected during the run:**
- The first checkout was refused because the test address used "India" instead of the two-letter "IN".
- A counting script first read a wrong field name. The checks themselves were not affected.

**Observations, no action needed for this phase:**
- The API logged one warning: an admin sign-in request took 5.1 seconds, over the configured minimum of 2 seconds. The log advises raising that setting, because slow answers may reveal whether an account exists. It happened once and is outside the Orders module.
- After a transfer, a former owner whose portal is still open sees "The shop was not found or you do not manage it" with "Try again". No data is shown.

### Limits

- **Delivered orders:** no action leads to this status. Only its empty filter and zero count were tested.
- **Tax, discount and delivery charge:** checkout always gives zero, so other values were not seen.
- **Passed confirmation deadline:** it takes 24 hours, so it was not reached.
- **Dates:** all orders were made on one day. Day limits were tested with other periods, another time zone and exact times.
- **Runtime account permissions:** not tested, because the run used the Test server's `root` login.
- **Sign-in limits:** raised for this run only, so the normal limits were not tested.

## Evidence

- [All 254 checks](evidence/checks.txt) and the [scripts](evidence/scripts/). The scripts are a record; their helper with the test setup was not kept.
- [Before and after comparison](evidence/comparison.txt), [cleanup](evidence/cleanup.txt), [Git after](evidence/git-after.txt)
- [Log check](evidence/application-log-check.txt), [Development port watcher](evidence/dev-port-watch.txt)
- [Portal test output](evidence/portal-vitest.txt)
- [Screenshots](screenshots/), with invented customers
