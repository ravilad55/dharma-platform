# Phase 4C: food orders

28 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits your review.** Phase 4D has not been started.

## 1. Executive summary

- **A customer can now turn a confirmed quote into exactly one order,** over the customer API. There is no screen for it yet (phase 4E).
- **An order is a full copy.** Later changes of menu, prices, outlet, account or address do not reach it.
- **Repeated and simultaneous requests never give a second order.**
- **No payment is made and none is pretended.** Cash orders are placed; online orders wait for a payment that phase 4D will add.
- **Pooja Samagri is unchanged,** and a complete purchase still works.
- **Tests:** 2,825 backend tests passed, 0 failed, 1 skipped as before. The known catalogue test passed this time; it is unchanged and can fail again.
- **One migration**, `AddFoodOrders`: five new tables, one new column. Rehearsed on the isolated test server only.
- **Not ready for customers.** Food orders are off on every server except Development and Test, and all nine Production blockers are open.

### Decisions for you

Your order left these points open or in tension. I built the first option each time.

| # | Question | Built and recommended | Alternative |
|---|---|---|---|
| 1 | How does an online order begin? The phase 4C order names "Placed" as an example; the master order wants a state that waits for payment | `pending_payment`, so no outlet starts an unpaid order. Cash orders begin as `placed` | `placed` for both |
| 2 | Is the food cart emptied for an online order too, before it is paid? | Yes, at once, as for cash. If the payment fails, phase 4D must decide how the customer goes on | Only after the payment |
| 3 | Which contact does a takeaway order have? | Name and verified phone number of the account. The name can be missing | Ask for a name at checkout |
| 4 | Must the customer confirm a quote whose price has not changed? | No extra step: ordering this exact quote is the agreement. A changed price still needs `confirm` first | Always `confirm` first |
| 5 | How long does the idempotency key count? | As long as the order exists | A limited time |
| 6 | Where can food be ordered? | Only in Development and Test. Any other server needs a setting that nobody may set before phase 5 is accepted | – |

## 2. Scope completed

| Requirement | Done |
|---|---|
| One quote, at most one order; stale, expired, used, foreign and unconfirmed quotes refused | Yes |
| All checks of phase 4B again, at the moment of the order | Yes, with the same code |
| Amounts from the server only | Yes. The request has no field for an amount |
| Full copy: header, dishes, sizes, add-ons, contact, address, collection | Yes |
| States of order and payment, first event with time, actor and correlation id | Yes |
| Idempotency key, concurrency, rollback | Yes |
| Quote used, cart emptied, Pooja Samagri cart untouched | Yes |
| Payment provider, callbacks, refunds, partner screens, notifications | Not part of this phase, not built |

## 3. Architecture and design decisions

- Food orders live in the food module. They share no table, service or address with the orders of Pooja Samagri.
- **Quote and order are priced by the same code.** I moved it out of the quote service into a class of its own, without changing it.
- Personal data of an order are in a table of their own, so that later lists need not read them.
- The order keeps the ids of dish, size and add-on only as references. Deleting them from the menu cannot damage an order.
- **The street of a cloud kitchen is never stored in an order and never shown.** The code leaves it out, and the database refuses it.

Full design and rules: `docs/architecture/34-food-orders.md`.

## 4. Database tables and columns

| Table | Main columns |
|---|---|
| `food_orders` | `Id`, `Reference`, `CustomerId`, `BusinessId`, `OutletId`, `OutletName`, `OutletKind`, `QuoteId`, `CartVersion`, `Fulfilment`, `Status`, `PaymentMethod`, `PaymentStatus`, `Currency`, `ItemsMinor`, `AddOnsMinor`, `DeliveryFeeMinor`, `TaxMode`, `AddedTaxMinor`, `TaxComponents`, `TotalMinor`, four `Collection…` columns, `IdempotencyKey`, `Version`, `CreatedAtUtc`, `UpdatedAtUtc` |
| `food_order_items` | `Id`, `OrderId`, `Position`, `ItemId`, `ItemName`, `VariantId`, `SizeName`, `Quantity`, `BasePriceMinor`, `AddOnsMinor`, `UnitPriceMinor`, `LineTotalMinor` |
| `food_order_item_addons` | `OrderItemId`, `AddOnId`, `AddOnName`, `GroupId`, `GroupName`, `Quantity`, `PriceMinor`, `TotalMinor` |
| `food_order_contacts` | `OrderId`, `ContactName`, `ContactPhone`, `AddressLine1`, `AddressLine2`, `City`, `State`, `PostalCode`, `Country` |
| `food_order_events` | `OrderId`, `Sequence`, `FromStatus`, `ToStatus`, `ActorType`, `ActorUserId`, `Reason`, `CorrelationId`, `CreatedAtUtc` |
| `food_quotes` | New: `ConsumedAtUtc` |

The database itself checks totals and lines, the allowed states, one order for each quote, and one for each customer and key. `scripts/db/runtime-user-grants.sql` now also protects the four tables with copies
and events: the runtime account cannot change or delete their rows.

## 5. Migration and rehearsal

`20261228142113_AddFoodOrders` only adds. No accepted migration was changed.

- Rehearsed with `dharma-migrate` on an empty disposable database on `127.0.0.1:3307`, after checking the identity of the server: 25 migrations, then `AddFoodOrders` alone from the reviewed file.
- **No existing line of the structure was removed or changed.** The rehearsal database is removed.
- A second attempt and a wrong server identity were both refused.
- Up, down and up again gives the same structure. Going back is refused as soon as an order exists.
- An API never applies a migration when it starts; the tests for this passed.

SQL: `evidence/AddFoodOrders.sql`. Output: `evidence/migration-rehearsal.txt`.

## 6. API endpoints

| Endpoint | Request | Answer |
|---|---|---|
| `POST /api/v1/food/orders` | Header `Idempotency-Key`; body `{ quoteId, paymentMethod }` with `cod` or `online` | 201 with the order |
| `GET /api/v1/food/orders/{orderId}` | – | 200 with the order; 404 if unknown or of somebody else |

The answer has id, reference, states, payment method, way, contact, address or collection, dishes, amounts and time. It has no preparation or delivery time and no acceptance, because nobody has given any.
All refusals and their codes: document 34 §1.

## 7. Use of the quote

Exact id, this customer, not expired, not used, made of this version of the cart, and confirmed if its price had changed. Then everything is priced again and must be the same as in the quote. The quote is
marked as used in the same transaction, and `confirm` then answers `food_quote_used`.

## 8. Idempotency

- The key belongs to one customer and one request. Same key and same request: the same order. Same key and another request: refused.
- It is stored in the order and kept as long as the order.
- If the connection breaks at the last moment, the answer is `food_order_outcome_unknown`. The same request again then finds the order or places it. Both cases are tested.

## 9. Transaction and concurrency

One transaction locks the cart of the customer, then business, account and outlet. Partners need the same lock on the outlet for every change, so nothing can change between the last check and the saved order.
Orders of different customers do not wait for each other.

| Case, with requests that really meet | Result |
|---|---|
| The same request four times at once | One order, four equal answers |
| Four requests for one quote at once | One order, three refusals |
| Order and change of the cart at once | Whoever is second finds the work of the first |
| Price, pause, suspension or account changes while the order waits | Refused |
| A failure in the middle of saving (three places) | Nothing is left behind; quote and cart are as before |

## 10. Order and payment states

| Method | Order | Payment |
|---|---|---|
| Cash | `placed` | `pending` |
| Online | `pending_payment` | `pending` |

There is no state "paid" in the code, and the database refuses one.

## 11. Snapshot

After an order I changed prices and all names, deleted the dish, changed the terms, renamed and closed the outlet, renamed the account, and changed and deleted the address. The answer of the API and every stored
column stayed the same, letter by letter.

## 12. Security tests

| Case | Result |
|---|---|
| Order of another customer | Same answer as for an unknown one |
| Quote of another customer | Refused as unknown |
| Without sign-in, with a wrong token, with a staff token | Refused |
| Deactivated account, also when it is deactivated while the order waits | Refused |
| Amounts, states and ids sent by the client | Ignored |
| Answers | Never stored by browsers or proxies, never compressed |
| Internal fields (business, key, quote, versions) | Not in the answer |

**One real gap was found and closed.** The first run showed that order answers were compressed, although private answers must not be. The old rule named the private addresses one by one. Now only the public
restaurant pages are compressed, so a new private address cannot be forgotten.

## 13. Tests

**Full backend run, all suites, nothing else running:**

| Suite | Kind | Passed | Failed | Skipped |
|---|---|---|---|---|
| Unit | Unit | 1,255 | 0 | 0 |
| Architecture | Static rules | 75 | 0 | 0 |
| Admin API and food | Real APIs, mostly on isolated MySQL; the rules of an order also in memory | 1,205 | 0 | 1 |
| Integration (customer API) | Isolated MySQL and Redis | 214 | 0 | 0 |
| Migration safety | Isolated MySQL | 76 | 0 | 0 |

- This run also contains the inactive-account test that was corrected at the end of phase 4B.
- **The catalogue test that sometimes runs out of time passed.** It is unchanged. Its cause (old table statistics after its bulk copy) is still there, so it can fail again.
- The skipped test needs a copy of Development data and has always been skipped.

**Over HTTP and in the browser,** against the real customer API on isolated MySQL:

| Run | Checks |
|---|---|
| Food orders over HTTP (no screen yet) | 24 of 24 |
| Checkout quote over HTTP | 24 of 24 |
| Browser: food cart | 50 of 50 |
| Browser: looking around in food | 54 of 54 |
| Browser: Pooja Samagri purchase | 20 of 20 |

**Planted faults.** 19 faults were built into a separate copy on purpose. In the first run 16 of 18 were noticed. One could not be built, and **one was missed:** without the check of the account under its lock no
test failed, because a second check right after it refuses the same case. The code was correct. I completed the test and repeated both, together with a harder one (the account is not locked at all). All 19 are
now noticed. This was after the full run; the 64 order tests on their own then passed again.

**Not run, and why:** the tests of the app and the portal, and the Android emulator. None of their files, and nothing they share, was changed in this phase.

**Existing tests that grew on purpose:** the lists of tables, addresses, append-only tables and rights, and the number of missing migrations. One check that code and migrations fit together moved to the test of
the newest migration. Some helpers of the cart and checkout tests can now be used by the order tests. No existing check was weakened.

**First runs of the new tests** had failures. Besides the compression gap, they were mistakes in the new tests, and one name in the new code that an existing rule reserves for Pooja Samagri. All were corrected
before the full run.

**Commands**

```
dotnet build Dharma.sln
dotnet test tests/<suite> --no-build --nologo
dharma-migrate script | apply --target isolated-test …
node orders.mjs | checkout.mjs | samagri.mjs | food.mjs | cart.mjs
```

## 14. Pooja Samagri regression

- No file of its cart, checkout, orders or stock was changed.
- Purchase from the product to the order history: 20 of 20 in the browser. All its automated tests passed.
- A food order leaves its cart, orders, stock and keys as they were. This is tested on MySQL and over HTTP.
- Shared files that were touched: registration of services, database model and the script for database rights. Only food was added.

## 15. Known limitations

- **An online order waits forever,** and its cart is already empty. The payment window comes with phase 4D.
- **Cash is accepted at every outlet.** The switch and the highest amount for each outlet come with phase 4D.
- **Nobody is told about an order,** no partner sees it, and nobody can cancel it. That is phase 5.
- There is no list of a customer's food orders yet. It comes with the screens (phase 4E).
- Coordinates of the address are not copied, because nothing uses them yet.

## 16. Remaining risks and Production blockers

New: **how long names, phone numbers and addresses in orders are kept is not decided.** It needs legal advice.

None of the nine blockers is resolved by this phase:

1. Trusted proxies and a limit of requests for each customer
2. PIN codes in the logs of proxy and hosting
3. Storage for food pictures
4. Confirmation by food-law and tax advisers
5. Rehearsal and approval of the pending migrations, now twelve by the records
6. A real OTP provider
7. iOS and real devices
8. Security of dependencies, including MySqlConnector
9. Azure deployment, security and load review

**Found outside this phase, not changed:** the catalogue test should refresh the statistics after its bulk copy (one line); pictures of Pooja Samagri products keep their GPS data; the app's tests need
`--forceExit`; four harmless `act` warnings remain in the app's food tests.

## 17. Files changed

| Area | New | Changed |
|---|---|---|
| Food module | `FoodOrder.cs`, `FoodCartPricing.cs`, `FoodOrderContracts.cs`, `FoodOrderStore.cs`, `FoodOrderService.cs` | `FoodCheckoutService.cs`, `FoodCheckoutContracts.cs`, `FoodQuoteStore.cs`, `FoodCartStore.cs`, `FoodQueries.cs` |
| Infrastructure | `FoodOrderRecords.cs`, `EfFoodOrderStore.cs`, migration (2 files) | `EfFoodCartTransactions.cs`, `EfFoodQuoteStore.cs`, `FoodQuoteRecords.cs`, `DharmaDbContext.cs`, `DependencyInjection.cs`, model snapshot |
| Customer API | `FoodOrdersController.cs` | `FoodCatalogueHttp.cs` |
| Database rights | – | `scripts/db/runtime-user-grants.sql` |
| Tests | `FoodOrderTests`, `FoodOrderServiceTests`, `FoodOrderMySqlTests`, `FoodOrderSchemaMySqlTests`, `FoodOrderAccessTests` | `AppendOnlyGuardTests`, `LedgerProtectionTests`, `FoodCartAccessTests`, `FoodCheckoutAccessTests`, `FoodPartnerAccessTests`, `FoodCartMySqlTests`, `FoodCheckoutMySqlTests`, `FoodCheckoutSchemaMySqlTests`, `FoodCatalogueApiTests`, `FoodPartnerGrantsMySqlTests`, `RuntimeGrantsMySqlTests`, `ReservationMigrationMySqlTests`, `ApiStartupMySqlTests` |
| Documents | `34-food-orders.md`, this report | 00, 03, 04, 29, 31, 32, 33, database migrations, project status |

No new package.

## 18. to 24. Git and safety

| # | Point | State |
|---|---|---|
| 18 | HEAD at the start and at the end | `576b32d1d811d4ea23fd11671f72316782a6a451`, unchanged |
| 19 | Git status | 265 files changed or new since the last commit, all unstaged: 232 from before this phase, 33 new to the list in it. Complete list: `evidence/git-status.txt` |
| 20 | Stashes | `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`, unchanged |
| 21 | Staged or committed | Nothing |
| 22 | Development and Production databases | Not accessed |
| 23 | Azure and paid services | None used |
| 24 | Phases 4D, 4E and 5 | Not started |
