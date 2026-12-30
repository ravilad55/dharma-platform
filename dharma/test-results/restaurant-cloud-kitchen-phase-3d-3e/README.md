# Steps 3D and 3E: the customer app for food, and the full regression

28 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits your review.** Phase 4 has not been started.

## 1. Executive summary

- **Customers can look at restaurants, cloud kitchens, menus and dishes in the app.** A switch on Home changes between Pooja Samagri and Food. Nothing can be ordered.
- **Only the app changed.** No change in backend, portal or database, no migration, no new package.
- **Tests:** 4,105 automated tests passed, 0 failed, 1 skipped as before on the final code. Browser: 54 food checks and a complete Pooja Samagri purchase (20 checks) against the real customer API. Android emulator: 32 checks.
- **The Android run found a crash that no other test showed.** The first opening of a menu ended the app, every time. It is repaired: 0 of 8 times (section 13).
- **Not ready for customers.** The launch blockers in section 17 are open, first of all limits per client address and trusted proxies.
- **Not tested:** iOS and real phones. This computer has neither.

**Your decision before any release:** the food switch is always visible. The approved design (decision 18) wants food hidden until ordering works. There is no setting for this yet, so an app built from this code shows food.

## 2. Mobile implementation

| Part | Place in `mobile/` |
|---|---|
| Requests and types | `src/api/food.ts` |
| Data, freshness, search, errors | `src/features/food/useFood.ts` |
| PIN code | `pinStore.ts`, `pinStorage.ts`, `PinSheet.tsx` |
| Texts, prices, choices | `foodText.ts`, `dishChoices.ts` |
| Parts of the screens | `OutletCard`, `OutletHead`, `DishRow`, `FoodImage`, `FilterSheet`, `BottomSheet`, `FoodParts`, `MarketplaceSwitch` |
| Screens | `app/(protected)/food/` |

It uses the design system, sign-in, request client and TanStack Query of the app. It has no second cart, session or design.

## 3. Screens

| Screen | Shows |
|---|---|
| List | Name, kind, city, open or closed, delivery, takeaway, dine-in; search and filters; 20 more at the end |
| PIN code (sheet) | A typed PIN code, or that of the selected address |
| Filters (sheet) | Kind, services, open now, delivers to the PIN code, number of results |
| Outlet | Hours, services, FSSAI number, menu with fixed categories |
| Dish | Picture, vegetarian mark, sizes, add-ons and their rules, price of the choices |

"Ordering is coming soon" stands on the outlet and on the dish. There is no order button anywhere in food.

## 4. Navigation and switching

- Five tabs as before. Food belongs to Home. The app starts with Pooja Samagri.
- Back leads from the dish to the menu, to the list, to Home. The Home tab leads to Home too.
- Another tab opened from Food returns to Food with Back.
- Food needs the app's sign-in, like every other screen. The API itself stays anonymous.

## 5. Requests

| Screen | `GET /api/v1/food/…` |
|---|---|
| List | `outlets` with `search`, `kind`, `service`, `openNow`, `pin`, `deliversToPin`, `page`, `pageSize` |
| Outlet | `outlets/{id}`, `outlets/{id}/menu`, and `outlets/{id}/serviceability?pin=` if there is a PIN code |
| Dish | `outlets/{id}/menu/items/{itemId}` |
| Picture | the given `imageUrl` with `size=small` or `size=large` |

Real answers: [`evidence/api-examples.md`](evidence/api-examples.md). **Missing in the API:** the list has no picture and no licence number of an outlet. The app draws a neutral picture and shows the licence on the outlet's page. Nothing was invented.

## 6. PIN code and privacy

- Six digits, the first not 0. The typed one counts before that of the selected address. Saved addresses never change.
- Only a typed PIN code is stored, alone, in the secure storage of the phone. The PIN code of an address is not stored a second time.
- It is removed at sign-out and when the server ends the session. Checked on Android: the next customer sees "Add PIN code".
- It is not in the app's console or log (402 log lines of the app read on Android) and not in the address of a screen.
- It is part of the request address, as the accepted API demands. That is why logs of proxies matter (L3, section 17).

## 7. Finding and sorting

- The order is that of the server. The app sorts nothing. No filter is active at the start.
- Browsing works without a PIN code. The app then says "Add your PIN code to check delivery" and promises nothing.
- Search from 2 to 100 characters, 0.4 seconds after typing. A newer search cancels the older one.

## 8. Privacy of the place

- A cloud kitchen shows city and state only. A restaurant shows its address.
- Phone, e-mail and coordinates are never shown, not even if the server sent them by mistake (tested with such an answer).

## 9. Menu

- Categories stay at the top and lead to their part. Prices come from paise and are not rounded.
- Sold-out dishes, sizes and add-ons are marked and cannot be chosen.
- Choices only show a price: "Only a preview. Your choices are not saved."
- The app says that vegetarian marks are the restaurant's own statement and that Dharma does not certify them.

## 10. Pictures

- Only the processed pictures of step 3C, small in lists and large for a dish. Any other address is refused by the app.
- Measured in the browser: the small picture is WebP, 320 pixels wide, without hidden data, reusable for 5 minutes.
- 404, 503 or no connection: a neutral drawing. Newer data try again.
- **Not measured:** how long Android keeps a picture on the phone. A picture that was taken away leaves the menu, so the app no longer asks for it.

## 11. Loading, offline and errors

| Case | The customer sees |
|---|---|
| Loading | Grey shapes; never the previous outlet |
| Nothing found | A reason, and a button that helps |
| No connection | "Please check your connection." and Try Again |
| Failure of the server | "Please try again in a moment." |
| Too many requests | "Please try again shortly." |
| Outlet or dish disappeared | A clear message and the way back |
| Old data cannot be renewed | The old data, with a note |

Data are renewed every minute and when the app comes back. A change by a partner shows after about 90 seconds at most.

## 12. Tests and exact results

Everything ran on the final code, on 28 December from 00:14 to 00:31, unless noted. No suite was interrupted.

| Suite | Passed | Failed | Skipped | Time | Log |
|---|---|---|---|---|---|
| Build, 0 warnings | – | – | – | 81 s | `build.txt` |
| Unit | 1,227 | 0 | 0 | 20 s | `unit.txt` |
| Architecture | 60 | 0 | 0 | 16 s | `architecture.txt` |
| Admin API | 1,114 | 0 | 1 | 10 min 48 s | `admin-api.txt` |
| Customer API and integration | 214 | 0 | 0 | 4 min 20 s | `integration.txt` |
| Migration safety | 76 | 0 | 0 | 3 min 12 s | `migration-safety.txt` |
| Portal | 832 | 0 | 0 | 2 min | `portal-tests.txt`, `portal-static.txt` |
| App: 490 old and 92 new | 582 | 0 | 0 | 25 s | `mobile-tests.txt` |
| **Together** | **4,105** | **0** | **1** | | |

Lint of the app: 0 errors, 2 warnings, both older than this work. Commands: `dotnet build Dharma.sln --no-incremental`; `dotnet test tests/<suite> --no-build`; in `admin/` `npm run format:check`, `lint`, `build` and `npx vitest run`; in `mobile/` `npx jest --forceExit` and `npm run lint`.

| Other checks | Result | Log |
|---|---|---|
| `npm run typecheck` (mobile) | **Fails as before this work**, TS5101; see section 17 | `mobile-typecheck-as-configured.txt` |
| `npx tsc --noEmit --ignoreDeprecations 6.0 --types jest,node` | 0 errors | `mobile-typecheck.txt` |
| `npx expo export --platform web` (production) | Built in 53 s | `mobile-web-export.txt` |
| `npx expo config` | Valid | `mobile-expo-config.txt` |
| `npx expo install --check` | **Reports older patch versions** of Expo packages; not changed | `mobile-expo-check.txt` |
| Android release build | Built in 1 min 38 s | – |
| Browser, food (27 December, 23:52) | 54 passed | `browser-food.txt` |
| Browser, Pooja Samagri purchase (27 December, 23:53) | 20 passed | `browser-samagri.txt` |
| 12 planted faults | All 12 noticed, after two corrections | `fault-tests.txt` |

**Failures on the way, and what they were:**

| Failure | Class | Result |
|---|---|---|
| App closes at the first menu, Android only | **Real error in the new code** | Repaired, with a test |
| 5 food tests failed once while other programs ran, 1 of them three times in all | Weak tests: they expected the loading view although the answer could be faster; too short time limits | Repaired. Two parallel runs under load passed 92 of 92 each |
| 2 of 12 planted faults not noticed at first | Weak test and unsuitable fault | The test now imitates Android; both noticed |
| A parallel test run did not start | Three runs wrote the same temporary file; my way of starting them | No error of the app |

**Skipped:** one Admin API test, as in all earlier reports. No existing test was changed.

The browser and Android runs came before the last corrections. After them only test files changed, not the app.

## 13. Android and iOS

| | Result |
|---|---|
| Android 16 emulator, 1080 × 2400, release build | 32 checks passed, against the real customer API |
| Small phone (720 × 1280) with text at 150 % | Usable. The hint in the search field is cut off |
| iOS | **Not tested.** It needs a Mac. The code was only checked by the tests |
| Real phones | **Not tested** |

Checked on Android: sign-in, switch, PIN code with open keyboard, filters, back button, jump to a category, dish and choices, airplane mode, one minute in the background, restart, sign-out, a second customer, and a product put into the Pooja Samagri cart.

**The crash.** React Native can take rows that are out of sight out of a list, and switches this off for a list with a fixed heading. In the menu, the fixed categories appeared together with the dishes. Android then lost rows and ended the app. The menu now keeps the setting off from the start.

| First opening of a menu after a new start | Ended |
|---|---|
| Before | 15 of 15 (8 with the first code, 7 after a first repair that did not help) |
| After | 0 of 8 |

Logs: `android-1.txt` to `android-4.txt`, `android-crash.txt`. `android-2.txt` ends with a stopped script: it looked for a text further down the page. `android-4.txt` repeats that check, passed.

| ![Food](evidence/screens/android-04-with-pin.png) | ![PIN code](evidence/screens/android-03-pin-keyboard.png) | ![Outlet](evidence/screens/android-06-outlet.png) | ![Dish](evidence/screens/android-09-dish.png) |
|---|---|---|---|
| List with a PIN code | Entering the PIN code | Outlet | Dish |

## 14. Backend regression

No backend file changed. All five suites ran against the isolated test server: 2,691 passed, 0 failed, 1 skipped, the same numbers as after step 3C.

## 15. Portal regression

No portal file changed. All 832 tests passed; format, lint and production build are clean.

## 16. Pooja Samagri regression

- All 490 app tests that existed before pass unchanged.
- **A purchase in the browser against the real API:** product, cart, address, checkout, order, confirmation, order list, sign-out. 20 of 20.
- On Android: product opened and put into the cart.
- **Changes in shared files,** all small: Home has the switch; the tab bar can react to the active tab; four icons; one function for paise; the PIN code is loaded at the start. Checkout, cart, inventory and orders are untouched.

## 17. Security and launch blockers

**Launch blockers, none is done:**

| # | Blocker | State |
|---|---|---|
| L1 | Trusted proxies | **Not configured.** Depends on the hosting |
| L2 | Limit for each client address | **Missing.** There is only one limit for the whole process: 100 requests at once, 200 waiting. One client can use it up, or find out the PIN codes of an outlet by asking for many |
| L3 | No PIN codes or query strings in logs | The API's own log is right with the present settings. **Proxy and hosting logs are open** |
| L4 | Phase 4 checks the PIN code itself | Belongs to Phase 4 |
| 5 | Food in a released app | Decision 18, see section 1 |
| 6 | Storage for pictures in Production | None. Uploads answer 503 |
| 7 | FSSAI rules, display of the licence, allergens; taxes behind the prices | Food-law and tax advisers |
| 8 | Nine pending migrations on Development | Not applied, protection untouched |
| 9 | iOS and real phones | Not tested |

**Good:** food in the app only reads. Customer pictures are processed ones only. Sign-in, permissions and limits of the server were not changed.

**Found, not caused by this work, not repaired:**

- **`npm run typecheck` checks nothing.** TypeScript 6 stops at an outdated setting (TS5101). One line in `tsconfig.json` would repair it.
- Pictures of Pooja Samagri products are still stored as uploaded, with the place where they were taken.
- MySqlConnector 2.3.5 has a known weakness (GHSA-473q-m89c-ghf8).
- The app's test run does not end by itself and needs `--forceExit`.

## 18. Known limits

- No ordering, cart, payment, ratings, offers, distance or delivery time.
- No pictures of outlets in the list (section 5).
- In the browser the logo loses its petals on the food page. On Android it is right.
- The search hint is cut off on a very small phone with very large text.
- In the browser a list may be 30 seconds old before it is asked again.

## 19. Files

**Changed (10)**

- `docs/AI_PROJECT_STATUS.md`
- `docs/architecture/31-food-catalogue.md`
- `docs/ux/navigation.md`
- `docs/ux/screen-inventory.md`
- `mobile/app/(protected)/_layout.tsx`
- `mobile/app/(protected)/home.tsx`
- `mobile/app/_layout.tsx`
- `mobile/src/design-system/LineIcon.tsx`
- `mobile/src/features/marketplace/MarketplaceTabBar.tsx`
- `mobile/src/utils/money.ts`

**New (27, besides this report)**

- `mobile/app/(protected)/food/[outletId]/index.tsx`
- `mobile/app/(protected)/food/[outletId]/items/[itemId].tsx`
- `mobile/app/(protected)/food/index.tsx`
- `mobile/src/api/food.ts`
- `mobile/src/features/food/BottomSheet.tsx`
- `mobile/src/features/food/DishRow.tsx`
- `mobile/src/features/food/FilterSheet.tsx`
- `mobile/src/features/food/FoodImage.tsx`
- `mobile/src/features/food/FoodParts.tsx`
- `mobile/src/features/food/MarketplaceSwitch.tsx`
- `mobile/src/features/food/OutletCard.tsx`
- `mobile/src/features/food/OutletHead.tsx`
- `mobile/src/features/food/PinSheet.tsx`
- `mobile/src/features/food/dishChoices.ts`
- `mobile/src/features/food/foodRoutes.ts`
- `mobile/src/features/food/foodText.ts`
- `mobile/src/features/food/pinStorage.ts`
- `mobile/src/features/food/pinStore.ts`
- `mobile/src/features/food/useFood.ts`
- `mobile/tests/food/food-dish.test.tsx`
- `mobile/tests/food/food-home.test.tsx`
- `mobile/tests/food/food-navigation.test.tsx`
- `mobile/tests/food/food-outlet.test.tsx`
- `mobile/tests/food/food-pin.test.tsx`
- `mobile/tests/food/food-text.test.ts`
- `mobile/tests/food/foodKit.tsx`
- `mobile/tests/food/mocks.tsx`

Nothing was deleted.

## 20. Git

| | Before | After |
|---|---|---|
| Branch | `feature/admin-panel-project` | same |
| HEAD | `576b32d1d811d4ea23fd11671f72316782a6a451` | same |
| Staged | 0 | 0 |

Your order names `58c4560` as HEAD. The commit `576b32d`, made on 27 December at 22:47, came after it and contains all accepted work. It also contains very large test logs, about 816,000 lines.

## 21. Stashes

Both unchanged: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a` and `372a026e41298cbb8ab434efbcf2f675ccf40f70`.

## 22. Database

No migration, no change of a table. Tests used temporary databases on the isolated server (127.0.0.1:3307) and removed them. A database and three users from 16 December and earlier are still on that server. They are not from this work and were left alone.

## 23. Development and Production

Neither was accessed. `Dharma.Api` was not started in Development. The API for the browser and Android checks ran in the Test environment on temporary databases, with invented customers and the test's own code sender. No code for this is in the project.

## 24. Cloud

No cloud resource was created and nothing cost money.

## 25. Recommended scope of Phase 4

Recommendation only, nothing has been started.

1. **Design first**, with your decisions: one outlet per cart; delivery fee and minimum order; how long an outlet has to accept; cancellation; payment at delivery or online; who delivers.
2. **A food cart of its own**, separate from Pooja Samagri, as decided in Phase 0.
3. **Checkout** that reads prices, "sold out", hours, licence and **the delivery PIN code (L4)** from the database at that moment, and asks again after a changed price.
4. **Orders** that can be repeated safely without a double order, with prices kept as they were.
5. **Accepting orders** in the portal for owners, managers and kitchen staff.
6. **Before customers:** L1 to L3, and a setting that hides food until it is ready.
