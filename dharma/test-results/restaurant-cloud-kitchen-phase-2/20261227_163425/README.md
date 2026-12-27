# Phase 2: menus of restaurants and cloud kitchens – final report

27 December 2026. Branch `feature/admin-panel-project`, nothing committed. Status: **finished, awaits your review.** Phase 3 has not been started.

## 1. Executive summary

- **Partners can manage the menu of each outlet:** categories, dishes, sizes, add-ons, pictures, "sold out", publishing, and copying from another outlet.
- **All tests pass:** 2,562 backend tests on the isolated test server (1 skipped, as before) and 822 portal tests. Section 10 describes one test file whose expected numbers had to change.
- **Checked in real Chrome** against the real API code with in-memory storage: 32 of 32 menu checks, and all 33 checks of Phase 1D again.
- **One migration with six new tables.** No existing table was changed. It ran only on disposable databases of the test server.
- **Customers see nothing yet.** Two things from this phase are open before a launch: storage for pictures in Production, and confirmation of the tax duties by a tax adviser.

## 2. Approved decisions

| # | Decision | Implemented |
|---|---|---|
| D1 | Draft and published, no approval by Dharma, changes live after saving | Yes |
| D2 | One price, or 1 to 10 sizes with full prices | Yes |
| D3 | Add-on groups per dish with minimum and maximum | Yes |
| D4 | Dishes and sizes above ₹0, add-ons may be free, whole paise | Yes |
| D5 | "Sold out" set and ended by hand | Yes |
| D6 | Only `vegetarian`, confirmed by the partner, with person and time | Yes, at each creation, change and copy. The portal says that Dharma does not certify it |
| D7 | Deleted records stay stored; only empty categories can be deleted | Yes |
| D8 | Copy only within one business, into an outlet without content | Yes |
| D9 | Prices include applicable taxes | Yes, as a statement. No GST calculation |

Limits as approved: 50 categories, 500 dishes, 10 sizes, 10 groups, 30 add-ons per group, ₹1,00,000. No conflict with an accepted decision came up.

## 3. Domain model

```mermaid
erDiagram
    food_outlets ||--o| food_menus : has
    food_menus ||--o{ food_menu_categories : contains
    food_menu_categories ||--o{ food_menu_items : contains
    food_menu_items ||--|{ food_item_variants : "sold as"
    food_menu_items ||--o{ food_addon_groups : offers
    food_addon_groups ||--|{ food_addons : contains
    users ||--o{ food_menu_items : "confirmed as vegetarian by"
```

- A dish with one price is stored as one size without a name, so every price is in one place.
- "Inactive" (taken off the menu) and "sold out" (missing at the moment) are separate.
- A dish cannot be ordered if all its sizes are sold out, or if a group has fewer add-ons left than its minimum.
- **For orders in Phase 4:** an order line must keep its own unchangeable copy of names, prices and choices. This is recorded in document 30.

## 4. Tables and migration

Migration `20261227112037_AddFoodMenus`: `food_menus`, `food_menu_categories`, `food_menu_items`, `food_item_variants`, `food_addon_groups`, `food_addons`.

- **The database itself enforces:** one menu per outlet; a dish and its category in the same outlet; price ranges; the dietary mark; minimum and maximum; unique names of categories and dishes; at most one
  unnamed price per dish; no physical deletion of anything that has content.
- **The service enforces under a lock:** the limits, the complete rules for sizes and add-ons, and the remaining unique names.
- The way back is refused as soon as a menu exists.

## 5. Endpoints

Partners, below `/api/v1/partner/food/outlets/{outletId}/menu`:

| Method and path | Purpose |
|---|---|
| `GET`, `POST` | Read the menu, start a draft |
| `POST /copy` | Copy from another outlet |
| `POST /publish`, `POST /unpublish` | Status |
| `PUT /category-order`, `PUT /categories/{id}/item-order` | Order |
| `POST /categories`, `PUT` and `DELETE /categories/{id}` | Categories |
| `POST /items`, `GET`, `PUT` and `DELETE /items/{id}` | Dishes, always saved as a whole |
| `PUT /items/{id}/availability` | Sold out or available: dish, size or add-on |
| `GET`, `PUT` and `DELETE /items/{id}/image` | Picture |

Administrators, read only: `GET /api/v1/admin/food/outlets/{outletId}/menu` and `GET …/menu/items/{id}/image`.

Versions and all error codes: `docs/architecture/30-restaurant-menus.md` §4.

## 6. Partner portal

| Screen | Content |
|---|---|
| Menu of an outlet | Outlet selector, status, overview, categories, dishes with price, picture and state |
| Dish form | Sizes and add-ons in one form; asks before typed text is lost |
| Dialogs | Category, order, picture, availability, copy, publish, delete |
| Administrator | The same menu without any action |

- Order is changed with buttons that also work with the keyboard. The page works on a phone without sideways scrolling.
- If somebody else changed the same thing first, nothing is saved or sent again; the dialog leads to the latest data.
- Found in the browser check and repaired: in a long form, the warning at the top could be off the screen. The shared food dialog now brings it into view.

Screenshots: [published menu](screenshots/04-published.png), [dish form](screenshots/03-dish-form-lower.png), [kitchen on a phone](screenshots/05-kitchen-phone.png),
[availability](screenshots/06-kitchen-availability.png), [copy](screenshots/08-copy.png), [administrator](screenshots/10-admin-read-only.png).

## 7. Role permission matrix

| Action | Owner | Manager | Kitchen staff | Administrator |
|---|---|---|---|---|
| See menu and pictures | All outlets of the business | Assigned outlets | Assigned outlets | All, read only |
| Categories, dishes, prices, sizes, add-ons, pictures, order | Yes | Yes | No | No |
| Start, publish, take back | Yes | Yes | No | No |
| Copy | Yes | If assigned to both outlets | No | No |
| Sold out and available | Yes | Yes | Yes | No |

Members of a rejected business can only read.

## 8. Pictures

- One per dish; JPEG, PNG or WebP, recognised from the content, at most 5 MB. The server makes the file name; the API delivers a picture only after the same check as the menu.
- **Production:** without configured storage an upload answers 503 with a clear message, and the rest of the menu works. Local files are refused at the start of the API outside Development and Test.
- A failed change removes the new file. If the database gives no clear answer, a leftover file is possible, but never a dish that points to a deleted file.

## 9. Copying

- Copied: categories, dishes, sizes, add-ons, prices, order, active or inactive, pictures as files of their own. Everything gets new ids, is available, and is a draft.
- Not copied: status, sold-out marks, deleted records, and everything else of the outlet.
- All or nothing. Nothing is ever overwritten. If the source changes during the copy, nothing is copied.
- If the file of a source picture is missing, the dish is copied without a picture.

## 10. Test results

| Suite | Before Phase 2 | Now | Failed | Skipped |
|---|---|---|---|---|
| Admin API, with MySQL | 996 | 1,030 | 0 | 1 |
| Integration, with MySQL | 214 | 214 | 0 | 0 |
| Migration safety, with MySQL | 76 | 76 | 0 | 0 |
| Architecture | 59 | 59 | 0 | 0 |
| Unit | 1,139 | 1,183 | 0 | 0 |
| **Backend** | **2,484** | **2,562** | **0** | **1** |
| Portal | 753 | 822 | 0 | 0 |

**Six migration-safety tests failed in the first full run.** They expect the exact number of missing migrations in a message: 7 and 21. With the approved migration it is 8 and 22. I changed those four
numbers in `ApiStartupMySqlTests.cs` and nothing else, then ran that whole suite again: 76 of 76.

Other existing tests that were extended because of the new tables and endpoints: the list of food endpoints and their callers, the schema and database-rights tests of Phase 1B, the
architecture test for food, the separation test of the portal, and shared test helpers. No assertion about Pooja Samagri was changed.

The skipped test needs a copy of Development data and was skipped before as well.

| Command | Result |
|---|---|
| `dotnet build Dharma.sln --no-incremental` | 0 warnings, 0 errors |
| `dotnet test tests/<suite> --no-build --filter FullyQualifiedName~Dharma`, five suites | Table above |
| `npm run typecheck`, `npm run lint`, `npm run format:check` | Clean |
| `npx vitest run` | 822 passed |
| `npx vite build` (into a temporary folder) | Succeeded, with the usual note on file size |

The mobile app was not changed, so its tests were not run. Raw figures: [test-counts.txt](evidence/test-counts.txt), [browser-menus.txt](evidence/browser-menus.txt),
[browser-phase-1d-repeated.txt](evidence/browser-phase-1d-repeated.txt).

**Do the tests notice mistakes?** Ten faults were built in on purpose, for example unordered locks, prices with floating point, or kitchen staff with management buttons. Nine were noticed at once. The
test for the lock order missed its fault and was rewritten; it notices it now. All faults were removed again.

## 11. Evidence on the isolated MySQL server

- Migration forward, back and forward again with shop and partner data: six tables more, nothing else changed. The way back is refused with a menu.
- Every constraint accepts what is meant and refuses the rest.
- Two managers on one dish: one wins, the dish is never mixed. Kitchen and manager at the same time: both succeed.
- A reader never sees half a change.
- A copy that fails at any step leaves neither data nor files. Two copies into one outlet: one wins. Copies in both directions do not block each other.

After the runs only the known leftover database `dharma_it_devcopy_20261216_153521` remained. The two leftover test accounts known from inventory phase 2 are still on the test server.

## 12. Security and separation of partners

- Membership and outlet are read from the database on every request, and again under the lock for each change.
- An outlet, category, dish, size or add-on that the caller cannot reach answers 404, like an unknown one. A missing right answers 403.
- Every menu endpoint was called by every kind of caller, without a session as well.
- In the browser, a manager without assignment and kitchen staff were also refused by the server itself, not only by the screen.
- Changing the outlet shows nothing of the previous one, not even while loading.
- Every change writes an audit record with old and new values, prices included.

## 13. Pooja Samagri regression

- No product, cart, checkout, order, inventory or shop code was changed, and no table of theirs. The file lists in section 16 confirm it.
- All 214 integration tests and all other Admin API tests pass. Every portal test that existed before this phase still exists and passes.
- The portal's shared parts changed only by new routes and new error texts.

## 14. Known limitations

| Limitation | Effect |
|---|---|
| **No picture storage for Production** | Uploads answer 503 there |
| Pictures are not resized, and location data from a phone stays in the file | Larger downloads; a privacy point to solve before customers see pictures |
| No cleanup of leftover picture files | Rare unused files |
| Creating has no repeat protection by a request key | After a missing answer the portal does not send again. Unique names prevent a second dish or category with the same name |
| Deleted records cannot be restored | A partner enters them again |
| Limits known from Phase 1D | Unchanged |

**Release readiness, outside development:** a tax adviser must confirm the GST duties, and a food-law adviser the FSSAI rules.

## 15. Deferred

Customer discovery, app screens, cart, checkout, orders, payment, delivery, ratings, promotions, public registration, invitations of staff by partners, allergens, preparation times, dishes by time of day, and
counted portions.

## 16. Files

40 files added and 38 modified, not counting this folder: [added](evidence/files-added.txt), [modified](evidence/files-modified.txt). Everything else that was uncommitted before this phase has the same checksum as before.

| Area | Main files |
|---|---|
| Rules and service | `backend/src/Restaurant/Domain/FoodMenu.cs`, `Application/FoodMenuService.cs` |
| Database and pictures | `Dharma.Infrastructure/Persistence/FoodMenu*.cs`, `EfFoodMenu*.cs`, `Media/FoodImageStorage.cs`, the migration |
| API | `PartnerFoodMenuController.cs`, `AdminFoodMenuController.cs`, `FoodMenuMessages.cs` |
| Portal | `admin/src/features/food/menu/`, `partner/MyFoodMenuPage.tsx`, `admin/FoodMenuPage.tsx` |
| Documents | New: `docs/architecture/30-restaurant-menus.md`. Updated: status, documents 00, 03, 04, 05, 13, 22, 29, migrations, portal README. Phases 1C and 1D are now marked as accepted |

## 17. Impact on databases and infrastructure

- By the project's records, Development now has **eight** pending migrations instead of seven. Until they are applied, both APIs refuse to start there, as before.
- New setting `FoodImageStorage`: `Local` in the Development settings, otherwise off.
- No new package, service or Azure resource, and no costs.

## 18. Branch and HEAD

| | Before | After |
|---|---|---|
| Branch | `feature/admin-panel-project` | `feature/admin-panel-project` |
| HEAD | `58c45609b7ac9c951cea67be7baaa284d7034913` | `58c45609b7ac9c951cea67be7baaa284d7034913` |
| Staged files | 0 | 0 |

## 19. Stashes

Both unchanged: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a` and `372a026e41298cbb8ab434efbcf2f675ccf40f70`.

## 20. Development and Production

Neither was accessed. All database tests used the isolated server on port 3307. No API was started in Development, and no migration was run outside the disposable test databases. All test data is invented.

## 21. Recommended next phase

**Phase 3: customers discover outlets and read published menus, without a cart.** It would show whether menus work for customers before money is involved. It needs decisions on delivery areas and PIN codes,
on what customers see of closed outlets, and on the storage for pictures. It has not been started and needs your separate approval.

Differences between the approved design and the implementation: [DESIGN.md](DESIGN.md), section 13.
