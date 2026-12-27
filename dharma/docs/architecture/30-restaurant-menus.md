# 30 Menus of Restaurants and Cloud Kitchens (Phase 2)

**Status on 2026-12-27:** accepted, uncommitted. The migration `AddFoodMenus` is on no Development or Production
database. Customers read published menus through the public catalogue ([31](31-food-catalogue.md)). There is no app screen, cart or order for food yet.

Rules for businesses, outlets and members: [29](29-restaurant-domain.md). Report: `test-results/restaurant-cloud-kitchen-phase-2/20261227_163425/README.md`.

## 1. Approved decisions (2026-12-27)

| # | Decision |
|---|---|
| D1 | A new menu is a draft. Owners and managers publish it and can take it back, without approval by Dharma. Publishing needs an active dish in an active category. Changes of a published menu are live as soon as they are saved |
| D2 | A dish has **either** one price **or** 1 to 10 sizes. Each size has its own full price. Customers will choose exactly one |
| D3 | Add-on groups belong to one dish. Minimum 0 means optional; the maximum is not above the number of add-ons. Each add-on can be chosen once, at a fixed price for every size |
| D4 | Dishes and sizes cost more than ₹0, add-ons may be free. At most ₹1,00,000 each, stored as whole paise, never as floating point |
| D5 | "Sold out" is set and ended by hand. Nothing becomes available by itself |
| D6 | One dietary mark: `vegetarian`, meaning no meat, fish or egg. The partner confirms it each time a dish is created or changed, and when a menu is copied. The person and the time are stored. **Dharma does not certify it** |
| D7 | Deleting hides a record and keeps it in the database. A category can be deleted only without dishes |
| D8 | A menu can be copied only between outlets of one business, into an outlet without a menu or with an empty one |
| D9 | Prices include applicable taxes. GST rates, splits, liability and settlement are not modelled |

**Limits:** 50 categories and 500 dishes per menu, 10 sizes and 10 groups per dish, 30 add-ons per group. Deleted records do not count; inactive and sold-out ones do.

## 2. Model and tables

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

- Domain: `backend/src/Restaurant/Domain/FoodMenu.cs`. Service: `Application/FoodMenuService.cs`. Mapping: `Dharma.Infrastructure/Persistence/FoodMenuModel.cs`.
- **A dish with one price is stored as one size without a name.** So every price is in `food_item_variants`, and a later cart always refers to a size.
- **Inactive and sold out are different.** Inactive: taken off the menu. Sold out: missing at the moment.
- **A dish cannot be ordered** if it is inactive or sold out, if all its sizes are sold out, or if a group has fewer add-ons left than its minimum.

| Rule | Enforced by the database | Enforced by the service |
|---|---|---|
| One menu per outlet | Primary key is the outlet | |
| A dish belongs to a category of the same outlet | Combined foreign key | |
| Prices, dietary mark, minimum and maximum, names not empty | Check constraints | Also, with messages per field |
| Never one price and sizes together | At most one unnamed size per dish | The mix |
| Unique names of categories and dishes | Unique index over records that are not deleted | |
| Unique names of sizes, groups and add-ons within a dish | | Yes |
| Limits; maximum of choices against the number of add-ons | | Yes, under the lock |
| No physical deletion | Foreign keys refuse it (`RESTRICT`) | Only `DeletedAtUtc` is set |

**For Phase 4 (orders), binding:** an order line must store its own unchangeable copy of the dish name, size, add-ons, dietary mark and prices. It may keep the ids as a reference,
but it must never read name or price from the menu afterwards.

## 3. Rights

| Action | Owner | Manager | Kitchen staff | Administrator |
|---|---|---|---|---|
| See the menu and its pictures | All outlets of the business | Assigned outlets | Assigned outlets | All, read only |
| Categories, dishes, sizes, add-ons, prices, pictures, order | Yes | Yes | No | No |
| Publish, take back, start, copy | Yes | Yes (copy: assigned to both outlets) | No | No |
| Sold out and available | Yes | Yes | Yes | No |

- Membership and assignment are read from the database on every request, and again under the lock for a change.
- 404 `outlet_not_found` without access to the outlet, also for an administrator on a partner path. 403 `permission_denied` when the role is not enough.
- Members of a rejected business can only read.

## 4. Endpoints

Partner paths start with `/api/v1/partner/food/outlets/{outletId}/menu`, policy `FoodPartner`.

| Method and path | Purpose | `If-Match` |
|---|---|---|
| `GET` | Whole menu | |
| `POST` | Start an empty draft (201) | |
| `POST /copy` | `sourceOutletId`, `vegetarianConfirmed` | |
| `POST /publish`, `POST /unpublish` | Status | Menu, `n1-…` |
| `PUT /category-order` | `ids` of all categories | Menu |
| `POST /categories` | New category (201) | |
| `PUT`, `DELETE /categories/{id}` | Change, delete | Category, `c1-…` |
| `PUT /categories/{id}/item-order` | `ids` of all its dishes | Menu |
| `POST /items` | New dish with sizes and add-ons (201) | |
| `GET`, `PUT`, `DELETE /items/{id}` | One dish, saved as a whole | Dish, `i1-…` |
| `PUT /items/{id}/availability` | `target` (`item`, `variant`, `add_on`), `id`, `soldOut` | Availability, `s1-…` (`availabilityVersion`) |
| `GET`, `PUT`, `DELETE /items/{id}/image` | Picture; upload as form field `file` | Dish |

Administrators (`AdminOnly`): `GET /api/v1/admin/food/outlets/{outletId}/menu` and `GET …/menu/items/{id}/image`.

| Status | Codes |
|---|---|
| 400 | `menu_price_invalid`, `menu_variants_invalid`, `menu_add_ons_invalid`, `vegetarian_confirmation_required`, `if_match_invalid`, `food_request_invalid` with `errors` per field, for example `addOnGroups[0].addOns[1].priceMinor` |
| 404 | `menu_not_found`, `menu_category_not_found`, `menu_item_not_found`, `menu_part_not_found`, `image_not_found` |
| 409 | `menu_exists`, `menu_not_empty`, `menu_source_empty`, `menu_changed`, `menu_name_taken`, `menu_limit_reached`, `menu_status_conflict`, `menu_nothing_to_publish`, `menu_category_not_empty` |
| 412, 428 | `version_mismatch`, `precondition_required` |
| 400, 413, 415, 503 | Pictures: §6 |

## 5. Changes at the same time

- Every change of a menu holds the lock on its **outlet**, in the existing lock order. A copy locks both outlets in ascending order of their ids. There is no separate menu lock.
- A dish with sizes and add-ons is written in one transaction. Reads use one snapshot, so nobody sees half a dish.
- **Availability has its own version.** Kitchen staff do not collide with an open edit form, and saving a dish never undoes "sold out".
- An outdated version answers 412 and changes nothing. The server never repeats a change.
- Every change writes an audit record with old and new values, prices included, in the same transaction.

## 6. Pictures

**Since step 3C (2026-12-27) only processed pictures are stored.** Nothing of an upload is kept except what can be seen.

```mermaid
flowchart LR
    U[Upload, in memory only] --> C[Type from the content, at most 5 MB]
    C --> D[Width and height, not moving]
    D --> P[Decode, turn upright, onto white]
    P --> S[Small WebP]
    P --> L[Large WebP]
    S --> K[Exact form checked]
    L --> K
    K --> F[(Private storage)]
    F --> R[Exact form checked again, then sent]
```

| Topic | Rule |
|---|---|
| Accepted | JPEG, PNG, WebP; one per dish; at most 5 MB; at least 200 × 200 and at most 40 million pixels; not moving |
| Small | WebP, at most 320 wide and 480 high |
| Large | WebP, at most 960 wide and 1440 high. Neither is ever larger than the upload |
| Removed | EXIF with GPS and camera, IPTC, XMP, comments, colour profiles (converted to sRGB), attached data, what transparent pixels hold |
| **Not removed** | Whatever can be **seen**: a sign with the street, a face, a phone number in the picture |

- **Refused** (nothing is stored, the dish keeps its picture): 400 `image_required`, `image_unreadable` (damaged or incomplete), `image_dimensions`, `image_animated`; 413 `image_too_large`; 415 `image_type_unsupported`.
- **Exact form** (`ProcessedWebP`): a WebP file with one lossy picture and no other part. Metadata, profiles, movement and attachments would each need another part. Checked before storing and before sending.
- **Keys.** A dish holds `food-pictures/{dish}/{random}` for two files, `…-small.webp` and `…-large.webp`. Before step 3C it held `food-items/…`, the upload as it came. **Those can no longer be read, shown or
  copied, only deleted:** by a new picture for the dish or by removing it. No migration was needed.
- **Order:** process, store both new files, save the change, delete the old files. A failure removes the new files. If the database gives no clear answer, both pictures stay: a leftover file is possible, a dish
  that points to a deleted file is not.
- **Storage:** own interface `IFoodImageStorage` and setting `FoodImageStorage`: `None` (default) or `Local`. **`Local` is refused at start outside Development and Test.** With `None`, an upload answers 503
  `image_storage_unavailable` before anything is decoded, and customers get no picture address. There is no silent change to local files.
- **At most two uploads at once** are decoded per process, because a picture of the largest size needs about 160 MB. Others wait.

**Library: SkiaSharp** (MIT, Microsoft), used only in `Dharma.Infrastructure/Media/FoodImageProcessor.cs`. It decodes files from outside in native code, so:

- Keep `SkiaSharp` and `SkiaSharp.NativeAssets.Linux.NoDependencies` on the newest version, both the same. Never below 4.151.2 (CVE-2026-58641).
- **`dotnet list package --vulnerable` did not know that CVE on 2026-12-27.** Read the [releases](https://github.com/dotnet/SkiaSharp/releases) and Microsoft's advisories as well, monthly.

## 7. Copying

- Copied: categories, dishes, sizes, add-ons, prices, order, active or inactive, processed pictures (as files of their own). Everything gets new ids and is available.
- Not copied: publication, sold-out marks, deleted records, profile, hours, services, closures, status of the outlet.
- All or nothing. If the source changes meanwhile, the answer is 409 `menu_changed` and nothing is copied.
- A picture whose file is missing, or that was never processed, does not stop the copy; the dish is copied without it. If the storage fails, nothing is copied (503).

## 8. Portal (`admin/src/features/food/menu`)

| Page | For |
|---|---|
| `/partner/food/outlets/:outletId/menu` | Owners, managers, kitchen staff, each with their own actions |
| `/food/businesses/:businessId/outlets/:outletId/menu` | Administrators, without any action |

- Prices are typed in rupees and turned into paise digit by digit.
- The confirmation is empty each time the dish form opens. A form with typed text asks before it closes.
- After a 412, or a new dish, category or copy without an answer, a dialog does not send again; it leads to the latest data.
- Changing the outlet starts the page anew.

## 9. Before the launch, and later

| Topic | State |
|---|---|
| Storage for pictures in Production | **Missing.** Needs a decision and a paid service |
| GST and other tax duties | **A tax adviser must confirm them** |
| FSSAI rules ([29](29-restaurant-domain.md) §12) | **A food-law adviser must confirm them** |
| Rollout of the migration | Separate approval, together with the other pending ones |
| Resizing pictures, removing the location that a phone writes into a photo | Built in step 3C, awaits review (§6) |
| Cleaning up leftover picture files, also those of deleted dishes | Not built. They are processed pictures that nobody can fetch |
| Allergens, preparation time, dishes by time of day, counted portions | Not planned in Phase 2 |
| Restoring deleted records | Not offered |
