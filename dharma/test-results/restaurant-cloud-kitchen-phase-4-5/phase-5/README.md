# Phase 5: restaurants and cloud kitchens work on food orders

30 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **accepted on 30 December 2026.**

## 1. Executive summary

- **Outlets can now handle a food order from start to end:** accept or reject it, prepare it, make it ready, hand it over or send it out, complete it, or cancel it with a reason.
- **Customers see the real state in the app,** with times, and why an order has ended.
- **An order that nobody accepts ends after 10 minutes.** This holds even if the background worker is not running.
- **An online order reaches the outlet only after our server has seen its payment.** The database refuses anything else.
- **Kitchen staff see dishes only:** no customer, no amount, no payment. The server enforces this, not only the page.
- **Pooja Samagri works as before,** including a complete purchase in the browser and on Android.
- **Food stays hidden in Production,** and online payment is still not available.
- **Tests:** 3,011 backend tests passed, 0 failed, 1 skipped as always. 751 app tests and 901 portal tests passed.
- **One new migration, no new package.** The migration has run on disposable test databases only.
- **Not ready for customers.** Nobody is told about a new order: somebody must have the portal open, and it makes no sound.

### Decisions already made

All eight recommendations were accepted on 30 December 2026 and are built: kitchen staff do not accept, reject, dispatch or complete; 10 minutes to accept; fixed reasons for rejecting; cancelling until completion;
cash is not recorded; the customer is hidden 24 hours after the end; paused outlets finish their orders; administrators only look.

### Decision for you

**Decided on 30 December 2026: refuse. Built and tested afterwards, see `../archive-protection/README.md`.** The rest of this report describes the state before it.

| # | Question | Now | Recommended | Alternative |
|---|---|---|---|---|
| 1 | An administrator archives an outlet or business that still has open orders. What should happen? | Nothing prevents it. Partners can no longer reach those orders, and accepted ones stay open for ever | Refuse to archive until all orders have ended | Cancel the open orders automatically |

**Details I chose myself; please say if you want them different:**

- The reasons for cancelling: customer asked, customer not reachable, not collected, cannot fulfil, other.
- The portal looks for new orders every 15 seconds. The app looks every 20 seconds at an open order and every minute at the list.
- One user can make at most 300 requests a minute to the order pages of the portal.
- After two hours a message about an order is too old to be sent.

**Still open from phase 4D:** the payment provider. **New:** who sends messages to outlets and customers, and how (push, SMS or other).

## 2. Scope completed

| Part | Done |
|---|---|
| 5A States, and who sees which order | Yes |
| 5B Cash orders, time limit for accepting | Yes |
| 5C Orders in the portal | Yes |
| 5D Kitchen board | Yes |
| 5E Dispatch and completion | Yes |
| 5F Customer app | Yes |
| 5G History, audit, messages | History and audit: yes. Messages are **recorded but not sent**, because there is no provider |
| 5H Security | Yes, §7 |

Not built, as ordered: dine-in, online payment, couriers, live position, refunds, delivery times.

## 3. Architecture

Full design: `docs/architecture/38-food-order-management.md`.

**States**

```
pending_payment ──paid──> placed ──accept──> accepted ──> preparing ──> ready_for_pickup ───────────────> completed    (takeaway)
      │                     │                    │            │     └──> ready_for_dispatch ──> dispatched ──> completed    (delivery)
      ├─> expired           ├─reject──> rejected └────────────┴─ cancel, from here until completion ──> cancelled
      └─> cancelled         └─too late─> expired
```

- One place in the domain knows the possible steps. No step goes back, and nothing follows an end.
- State of the order and state of the payment are separate.
- One step is one transaction. State, history, audit entry and message are saved together or not at all.
- Prices, dishes, address and contact of an order never change.

**Who may do what**

| | Owner | Manager | Kitchen staff | Administrator |
|---|---|---|---|---|
| See orders, dishes, history | All outlets | Assigned outlets | Assigned outlets | All |
| Accept, reject | Yes | Yes | No | No |
| Start preparing, make ready | Yes | Yes | Yes | No |
| Dispatch, complete, cancel | Yes | Yes | No | No |
| Customer, amounts, payment | Yes | Yes | **No** | Yes |
| Change a payment | No | No | No | No |

**History and audit.** Each change is a row in `food_order_events`: state before and after, who, when, reason, note. The application and the rights of the database user only allow adding rows. The audit log has an entry as well.

**Messages.** Each change also writes a row to `outbox_messages`, without a name, phone number, address or note. A sender with repeated attempts is built and was tried with a test double. **No provider is connected, so nothing is sent
and nothing claims that it was.** A failed message changes nothing about the order.

## 4. Database

| Migration | Content |
|---|---|
| `20261230103638_AddFoodOrderProgress` | Times and reason of the end on `food_orders`, note on `food_order_events`, attempts on `outbox_messages`, two indexes for lists and expiry, one index and one unique key for the outbox, stricter check rules |

- No new table. No earlier migration was changed.
- **Existing orders** get the ten minutes they would have had. Orders that are still "placed" will therefore end soon after the migration.
- Going back is refused once an outlet has worked on an order.
- Tested on isolated MySQL 8.4: up, down, refusals, existing orders, and the rights of the restricted database user.

## 5. API endpoints

**Portal API, members of a food business** (`/api/v1/partner/food`)

| Endpoint | Purpose |
|---|---|
| `GET businesses/{b}/orders` | List with filters and the number of orders in each state |
| `GET outlets/{o}/kitchen` | Kitchen board |
| `GET outlets/{o}/orders/{id}` | One order, its history, and the steps the caller may take |
| `POST outlets/{o}/orders/{id}/…` | `accept`, `reject`, `start-preparing`, `ready-for-pickup`, `ready-for-dispatch`, `dispatch`, `complete`, `cancel` |

**Portal API, administrators** (`/api/v1/admin/food/orders`): list and one order, read only.

**Customer API:** no new endpoint. An order now has its history, and orders have the reason of their end.

No endpoint sets a state directly, and none changes a payment.

## 6. Screens

| Screen | Who | What it does |
|---|---|---|
| Orders | Owner, manager, kitchen staff | Cards with state, time left and filters; next step on the card |
| One order | The same | Dishes, history, steps. Customer and payment for owner and manager only |
| Kitchen | The same | New and accepted, being prepared, ready; one outlet at a time |
| Food orders | Administrators | All orders and one order, without any step |
| App: list and one food order | Customer | State, what has happened and when, why it ended |

- **A step is shown as done only after the server has said so.** If the answer is lost, the page says that the result is unknown and loads the order again.
- The app does not promise a time and shows no steps that may never come.
- Cash orders say "Cash on delivery" or "Cash at pickup", never "not paid".

## 7. Security

| # | Control | How it is met |
|---|---|---|
| 1 | Customer isolation | An order of somebody else gives the same answer as an unknown one |
| 2 | Business isolation | Checked on the server for lists, single orders and steps |
| 3 | Outlet isolation | An order is found only through its own outlet |
| 4 | Owner | All outlets of the own business, no other |
| 5 | Manager | Assigned outlets only |
| 6 | Kitchen staff | May only start preparing and make ready; customer, amounts and payment are never sent, and cannot be found out by filtering |
| 7 | Administrators | Existing policy; cannot take a step |
| 8 | Active membership | Read again under a lock in each step. Whoever leaves the team loses access at once |
| 9 | State changes | Decided on the server only |
| 10 | Payment | Unpaid online orders are unknown to the outlet; the database refuses them as well |
| 11 | Contents of an order | Compared before and after the whole way: unchanged |
| 12 | Repeated requests | The same step again changes nothing |
| 13 | Two people at once | One step happens, the other person is told that the order has changed |
| 14 | History | Rows can only be added |
| 15 | Input | Fixed codes, checked lengths, unknown values refused |
| 16 | Errors | Own texts and codes, no internal details |
| 17 | Limit of requests | 300 a minute for each user, with the limiter of ASP.NET Core. **It counts on each server alone** |
| 18 | Personal data | Hidden 24 hours after the end; no names in the list of administrators; none in messages |
| 19 | Logs | Ids and codes only |

## 8. Tests

**Automated, all suites:**

| Suite | Kind | Passed | Failed | Skipped |
|---|---|---|---|---|
| Unit | Unit | 1,296 | 0 | 0 |
| Architecture | Static rules | 89 | 0 | 0 |
| Admin API and food | Real APIs, mostly on isolated MySQL | 1,298 | 0 | 1 |
| Integration (customer API) | Isolated MySQL and Redis | 252 | 0 | 0 |
| Migration safety | Isolated MySQL | 76 | 0 | 0 |
| App | **Simulated** server answers | 751 | 0 | 0 |
| Portal | **Simulated** server answers | 901 | 0 | 0 |

The skipped test needs a copy of Development data and has always been skipped. The catalogue test that sometimes runs out of time passed; it is unchanged and can fail again. Type checks are clean. Lint has no errors; two
warnings are in old test files of the app that I did not touch.

**In the browser and over HTTP,** against the real APIs on isolated MySQL:

| Run | Checks |
|---|---|
| **Managing orders: app and portal together, both real APIs** | 75 of 75 |
| Ordering | 43 of 43 |
| Paying online, with the test double | 32 of 32 |
| Food cart | 50 of 50 |
| Looking around in food | 54 of 54 |
| Pooja Samagri purchase | 20 of 20 |
| Production build: food is hidden | 18 of 18 |
| Food orders over HTTP | 24 of 24 |
| Payments over HTTP | 31 of 31 |
| Checkout quote over HTTP | 24 of 24 |

The managing run covers delivery and takeaway, rejection, expiry by the worker, cancellation, two people at once, a lost answer, a paid order that is rejected, phone and tablet width, and access by other businesses, administrators and
customers.

**On the Android emulator,** release build, real customer API on isolated MySQL:

| Run | Checks |
|---|---|
| **Order progress:** accepted, ready, collected, rejected. The outlet acts through the real portal API | 13 of 13 |
| Ordering: address, cash, test bank, orders | 18 of 18 |
| Order screens with large text on a small phone | 5 of 5 |
| Looking around in food; large text; without a connection; Samagri cart with large text | 13, 9, 7 and 3 of the same |
| Food cart | 23 of 23 |
| Complete Pooja Samagri purchase, food on | 12 of 12 |
| **Production setting:** food hidden, and a complete Pooja Samagri purchase | 16 of 16 |

**Planted faults,** in disposable copies only: 24 in the backend, 8 in the portal, 8 in the app. They cover every kind you listed. **The first run missed 3 of the 40.** In all three the code was right and the test too weak:

| Missed at first | What was added |
|---|---|
| Listing with an outlet of another business | The test now asks for one. No order would have been shown, because the business is also part of the search |
| Wrong "state before" in the history | The test now compares every row of the history |
| Order not locked during a step | The test now looks for the lock. The version check would have prevented damage |

All 40 are now noticed. The complete backend run above was after that.

**What went wrong on the way:**

- **Two earlier backend runs do not count.** One ran beside other heavy tests and overloaded the test database, the other was interrupted when the computer went to sleep. Both ended in time-outs. The run above ran alone.
- The complete run before the last one had 2 failures. Two old payment tests prepared rows that the stricter rules now refuse. I corrected their preparation, not what they check.
- **Existing tests changed on purpose:** tests that list the fields of an order, the rights of roles, the menu of partners, or the possible states now include the new ones.
- A last correction of wording followed the browser runs: three texts said that the customer "is told" of a rejection. They now say that the customer sees it in the app. The automated tests above include it. After them only the line breaks of three
  portal files were formatted; their tests ran again and passed.

**Not run:** iPhone, real phones, a real payment provider, a real message provider, a load test.

**Commands**

```
dotnet build Dharma.sln
dotnet test tests/<suite> --no-build --nologo
npx jest --maxWorkers=3 --forceExit | npx tsc --noEmit | npm run lint      (app)
npx vitest run | npm run typecheck | npm run lint                          (portal)
node managing.mjs | ordering.mjs | paying.mjs | samagri.mjs | food.mjs | cart.mjs | off.mjs | orders.mjs | payments.mjs | checkout.mjs
gradlew assembleRelease, then the flows through adb
```

Results of all runs, and screenshots: `evidence/`.

## 9. Pooja Samagri

- No file of its cart, checkout, orders, address form or stock was changed in this phase.
- A complete purchase works in the browser, on Android with food on, and on Android with the Production setting.
- Its order list and the address form passed their tests. Its cart and orders stayed the same while food orders were handled.

## 10. Known limitations

- **Nobody is told about a new order,** and the portal makes no sound. With 10 minutes to accept, orders will expire if nobody is looking.
- Archiving an outlet with open orders leaves them stuck (decision 1). **Since solved.**
- Customers cannot cancel in the app. The outlet can do it for them.
- A paid order that is rejected, cancelled or not accepted is marked for review. There is no page for these reviews and nobody is responsible yet. **Nothing is refunded automatically.**
- Changes appear after up to 15 seconds in the portal and 20 seconds in the app.
- After 24 hours customer data are hidden, not deleted.
- Rows for messages are never deleted.
- The portal shows times in the time zone of the browser.

## 11. Remaining Production blockers

**New with this phase:** a provider for messages, and how long message rows are kept.

**From before:** choice of a payment provider, its adapter and a sandbox test. Somebody responsible for payments that need a review. How long personal and payment data are kept. And:

1. Trusted proxies and a limit of requests for each customer
2. PIN codes in the logs of proxy and hosting
3. Storage for food pictures
4. Confirmation by food-law and tax advisers
5. Rehearsal and approval of the pending migrations, fourteen by the records
6. A real OTP provider
7. iOS and real devices
8. Security of dependencies, including MySqlConnector
9. Azure deployment, security and load review

**Found outside this phase, not changed:**

- If the phone ends the app exactly while it renews the session, the customer must sign in again.
- The catalogue test should refresh the statistics after its bulk copy. Pictures of Pooja Samagri products keep their GPS data. The app's tests need `--forceExit`.
- `AGENTS.md` and older documents name Stripe, and document 08 names services of AWS. Neither is decided or used here.

## 12. Files changed

| Area | New | Changed |
|---|---|---|
| Food module | `FoodPartnerOrderContracts.cs`, `FoodPartnerOrderService.cs`, `FoodPartnerOrderStore.cs`, `FoodNotices.cs` | States, access, contracts, order and payment services and stores |
| Database and messages | `EfFoodPartnerOrderStore.cs`, `FoodNoticeDispatcher.cs`, the migration | Order records and store, transactions, context, snapshot, registration |
| APIs | `PartnerFoodOrdersController.cs`, `AdminFoodOrdersController.cs`, `FoodOrderLimits.cs`, `FoodOrderWorker.cs` | Both `Program.cs` |
| Portal | 11 files in `features/food/orders/`, 5 pages | Routes, menu, error texts, business page, README |
| App | – | 9 files of the food orders; nothing of Pooja Samagri |
| Tests | 7 backend files (one of them a helper), 3 portal files | Food tests, architecture rules, start of the APIs, menu |
| Documents | 38, this report | 00, 04, 08, 29, 34, 37, migrations, navigation, list of screens, project status |

## 13. Git and safety

| Point | State |
|---|---|
| HEAD at the start and at the end | `576b32d1d811d4ea23fd11671f72316782a6a451`, unchanged |
| Git status | All changes unstaged. Before this phase 359 files; 56 more now, without this report and its evidence. Complete list: `evidence/git-status.txt` |
| Files of earlier phases | Only files of the areas in §12 were changed; checked against checksums from the start |
| Stashes | `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`, unchanged |
| Staged or committed | Nothing |
| Databases | Only disposable ones on `127.0.0.1:3307`, all of mine removed. One database and three users from earlier work are still there, as before. Development and Production not accessed |
| Azure, paid services, real payments | None |
| Online payment | Not available |
| Food in Production | Off, setting unchanged |
