# Phase 2: menus of restaurants and cloud kitchens – design

27 December 2026. **D1 to D9 and the limits were approved on the same day.** The text below is the design as it was approved; section 13 lists where the
implementation differs. The result is in [README.md](README.md), the lasting description in `docs/architecture/30-restaurant-menus.md`.

## 1. Decisions (approved on 27 December 2026)

| # | Question | Recommendation for the MVP |
|---|---|---|
| **D1** | Does a menu have a draft and a published state? | Yes. A new menu is a draft. Owners and managers publish it and can take it back. It needs at least one active dish in an active category. No approval by Dharma. After publication, every change is live at once |
| **D2** | How do sizes (variants) and prices work? | A dish has **either** one price **or** sizes. Each size has its own full price, which replaces the dish price and is not added to it. The customer chooses exactly one size. Sizes can be reordered and sold out one by one |
| **D3** | How do add-ons work? | They are in groups that belong to one dish and are not shared. Each group has a minimum and a maximum number of choices; minimum 0 means optional. An add-on can be chosen once. Its price is fixed and the same for every size. Each can be sold out by itself |
| **D4** | May something cost ₹0? | Dishes and sizes: no, at least 1 paisa. Add-ons: yes, for example "no onion" |
| **D5** | When does "sold out" end? | When somebody marks the dish as available again. The discovery report suggested an automatic end on the next day. That can put a dish on sale that is still missing, so it is left out |
| **D6** | What dietary mark is stored? | One value, `vegetarian`, meaning no meat, fish or egg. Dishes and add-ons carry it, and the partner confirms it when saving. The API and the database refuse everything else. Marks such as Jain or vegan can be added later |
| **D7** | What does "delete" do? | The record disappears for partners but stays stored, because later orders will refer to it. It cannot be brought back. A category can be deleted only when it is empty |
| **D8** | When may a menu be copied? | Only to an outlet without a menu or with an empty one, so nothing is overwritten. The copy is a draft, everything in it is available, and each picture is copied. The person needs menu rights in both outlets; that includes managers who are assigned to both |
| **D9** | What does the entered price mean? | What the customer pays for the dish, taxes included. Nothing is calculated in this phase. Who pays GST stays open (decision 10 of the discovery report) and needs a tax adviser |

**Limits,** also part of the approval: 50 categories, 500 dishes per menu, 10 sizes, 10 groups, 30 add-ons per group, ₹1,00,000 per price.

## 2. What exists

| Area | Finding |
|---|---|
| Menu code | None, neither tables, endpoints nor screens |
| Permissions | Accepted since Phase 1A and usable as they are: `ViewMenu`, `ManageMenu`, `ManageAvailability` |
| Money | `FoodMoney`, whole paise |
| Partner requests | One pattern: policy, membership and outlet read from the database, lock, version, audit |
| Orders | Whether an outlet takes orders does not depend on a menu. That stays so |
| Pictures | Storage interface for products with the providers `None` and `Local`. `Local` works only in Development and Test. **There is no production storage** |
| Portal | Outlet page, dialogs with versions, picture dialog of the product pages |

**No conflict with an accepted decision was found.** Copying a menu was planned for "later" in document 29 and is now ordered.

## 3. Model

```mermaid
erDiagram
    food_outlets ||--o| food_menus : has
    food_menus ||--o{ food_menu_categories : contains
    food_menu_categories ||--o{ food_menu_items : contains
    food_menu_items ||--|{ food_item_variants : "sold as"
    food_menu_items ||--o{ food_addon_groups : offers
    food_addon_groups ||--|{ food_addons : contains
```

| Table | Main columns |
|---|---|
| `food_menus` | **Outlet as primary key**, so a second menu is impossible; status, version |
| `food_menu_categories` | Name, description, order, active, archived, version |
| `food_menu_items` | Outlet, category, name, description, dietary mark, picture key, order, active, sold out since, archived, version, availability version |
| `food_item_variants` | Name (empty if the dish has one price), price in paise, order, sold out since, archived |
| `food_addon_groups` | Name, minimum, maximum, order, archived |
| `food_addons` | Name, dietary mark, price in paise, order, sold out since, archived |

- **A dish with one price is stored as one size without a name.** Every price is therefore in one place, and a later cart always refers to a size. The API and the screens show it as the price of the dish.
- **Inactive and sold out are separate.** Inactive: the owner or manager took the dish off the menu. Sold out: it is missing at the moment.
- **What the database enforces:** a dish and its category belong to the same outlet (combined foreign key); positive prices; the dietary mark; minimum not above maximum; unique names among records that are not deleted (categories per menu, dishes per category). Foreign keys never delete anything else.
- **What the services enforce:** the limits; at least one size; names as soon as there are two sizes; a minimum that the group can fulfil.
- A dish is shown as not orderable if all sizes are sold out, or if a required group has too few add-ons left.
- Restaurants and cloud kitchens use the same model.

## 4. Permissions

| Action | Owner | Manager | Kitchen staff | Administrator |
|---|---|---|---|---|
| See the menu | All outlets of the business | Assigned outlets | Assigned outlets | Read only |
| Categories, dishes, prices, sizes, add-ons, pictures, order | Yes | Yes | No | No |
| Publish, take back, copy | Yes | Yes | No | No |
| Sold out and available: dishes, sizes, add-ons | Yes | Yes | Yes | No |

- Membership and outlet are checked on every request. An outlet that the caller cannot reach answers 404, like an unknown one; a missing right answers 403.
- A dish, category or size of another outlet answers 404.
- As for other outlet settings, members of a rejected business can only read.

## 5. Endpoints

Partner paths start with `/api/v1/partner/food/outlets/{outletId}/menu`. "Version" is what `If-Match` must carry.

| Endpoint | Purpose | Version |
|---|---|---|
| `GET` | Whole menu | |
| `POST` | Create an empty draft | |
| `POST /copy` | Copy from another outlet | |
| `POST /publish`, `/unpublish` | Status | Menu |
| `PUT /category-order` | Order of the categories | Menu |
| `POST /categories` | New category | |
| `PUT`, `DELETE /categories/{id}` | Change, delete | Category |
| `PUT /categories/{id}/item-order` | Order of the dishes | Menu |
| `POST /items` | New dish | |
| `GET`, `PUT`, `DELETE /items/{id}` | A dish with its sizes and add-ons, saved as one | Dish |
| `GET /items/{id}/image` | Picture | |
| `PUT`, `DELETE /items/{id}/image` | Upload, remove | Dish |
| `PUT /items/{id}/availability` | Sold out or available, for the dish, a size or an add-on | Availability |
| `GET /api/v1/admin/food/outlets/{outletId}/menu` and `…/items/{id}/image` | Administrators, read only | |

- **Availability has its own version,** like the pause of an outlet. The kitchen is not blocked while a manager edits a price, and saving a price cannot undo "sold out".
- Changes of one menu run one after the other, under a lock on the menu. It comes after the outlet in the existing lock order.
- Each change writes an audit record with the old and new values, including prices, in the same transaction.
- Outdated versions answer 412, missing ones 428. Nothing is repeated automatically.

## 6. Pictures

- One picture per dish: JPEG, PNG or WebP, detected from the content, at most 5 MB. The check of the product pictures is reused.
- The Restaurant module gets its own small storage interface and setting (`FoodImageStorage`), because it may not depend on Pooja Samagri. The product storage is not changed.
- The server creates the key. Pictures are delivered only through the API, after the same permission check as the menu.
- **Order of steps:** store the new file, save the change, then delete the old file. If saving fails, the new file is deleted.
- An uncertain database answer or a crash can leave a file without a dish, but never a dish that points to a deleted file.
- **Dependency:** without configured storage, uploads answer 503 and the rest of the menu works. Production needs a storage decision before launch.
- Not included: resizing, and removing the location that a phone writes into a photo.

## 7. Copying

1. Check the rights in both outlets, and that both belong to the same business.
2. Copy the pictures to new keys.
3. In one transaction: lock both outlets in a fixed order, check everything again, create the complete copy with new identities.
4. If anything fails or the source changed meanwhile, nothing stays, and the copied pictures are deleted.

Copied: categories, dishes, sizes, add-ons, prices, order, active or inactive, pictures. Not copied: publication, sold-out marks, deleted records, and everything else of the outlet.

## 8. Portal

| Screen | Content |
|---|---|
| Menu of an outlet: `/partner/food/outlets/:outletId/menu` | Outlet selector, status, categories at the side (above the list on phones), dishes with price, picture and state |
| Start without a menu | "Create a menu" or "Copy from another outlet" |
| Category | Dialog; order by buttons, usable with the keyboard |
| Dish | Form with sizes and add-on groups; prices entered in rupees and sent as paise without floating-point arithmetic |
| Picture, copy, publish | Dialogs with confirmation |
| Kitchen staff | The same page with only the sold-out switches |
| Administrator | Read-only menu, linked from the outlet page |

Switching the outlet starts the page anew, so nothing of the previous outlet stays on it. After a 412 a dialog never sends again, as in Phase 1D.

## 9. Migration

- **One migration, `AddFoodMenus`:** six new tables, no change to an existing table. Its way back is refused as soon as a menu exists.
- It is applied only to throwaway databases on the isolated test server, with `dharma-migrate`.
- By the project's records, Development will then have eight pending migrations instead of seven. Applying them needs separate approval.

## 10. Tests

| Layer | Content |
|---|---|
| Domain | Prices, sizes, add-on rules, dietary mark, sold out, publication, copy |
| API | Every endpoint with every kind of caller; foreign outlet, business, category and dish; revoked membership; outdated versions; pictures |
| MySQL | Constraints, simultaneous edits, creation and copying at the same time, failure in the middle of a copy, migration forward, back and forward |
| Portal | The cases of your brief, role by role; a run in a real browser |
| Regression | All existing backend and portal suites, compared with the present results |

## 11. Not included

Everything in section 10 of your brief. Also: allergens, preparation times, opening times per dish, counted portions, and an automatic end of "sold out".

## 12. State of the working tree

- Branch `feature/admin-panel-project`, HEAD `58c45609b7ac9c951cea67be7baaa284d7034913`, nothing staged.
- 285 changed or new paths before this phase; checksums were recorded. This report is the only addition.
- Stashes unchanged: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`.
- No database was contacted.

## 13. Differences between this design and the implementation

| Design | Implementation | Why |
|---|---|---|
| A lock on the menu, after the outlet | The lock on the **outlet** protects its menu as well | An outlet has at most one menu, so a second lock would protect nothing more. The accepted lock order did not have to change |
| Column "archived" | `DeletedAtUtc` | One column says whether and when |
| Dietary mark on the dish | Also who confirmed it and when (`DietaryConfirmedByUserId`, `DietaryConfirmedAtUtc`) | Demanded with the approval |
| Copy without a confirmation | The person who copies confirms it for the new outlet | The copy creates dishes, and every creation needs a confirmation |
| Code for an unknown size or add-on not named | `menu_part_not_found` | |
