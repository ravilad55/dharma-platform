# 31 Public Food Catalogue (Phase 3)

**Status on 2026-12-27:** the design is approved. Steps 3A, the read-only customer API, and 3B, delivery by PIN code (§4), are accepted. Step 3C, pictures ([30](30-restaurant-menus.md) §6), is built and tested and
awaits review. All are uncommitted. Steps 3D (app) and 3E (final regression) are not authorised yet. Step 3B has one migration, `AddFoodOutletServiceAreas`, which is on no Development or Production database.

Outlets and businesses: [29](29-restaurant-domain.md). Menus: [30](30-restaurant-menus.md). Design with all decisions: `test-results/restaurant-cloud-kitchen-phase-3/DESIGN.md`. Report:
`test-results/restaurant-cloud-kitchen-phase-3a/README.md`, `…-phase-3b/README.md` and `…-phase-3c/README.md`.

## 1. Endpoints of `Dharma.Api`

All are `GET`, need no sign-in and change nothing.

| Route | Answer | `Cache-Control` |
|---|---|---|
| `/api/v1/food/outlets` | Page of outlets: `items, page, pageSize, totalCount` | `private, max-age=30` |
| `/api/v1/food/outlets/{outletId}` | One outlet; `pin` is optional | `private, max-age=30` |
| `/api/v1/food/outlets/{outletId}/serviceability` | `{ pin, takeaway, delivery }` for the required `pin`, without loading the outlet again | `private, max-age=30` |
| `/api/v1/food/outlets/{outletId}/menu` | Published menu with sizes, without add-ons | `public, no-cache`, `ETag` |
| `/api/v1/food/outlets/{outletId}/menu/items/{itemId}` | One dish with sizes and add-ons | `public, no-cache`, `ETag` |
| `/api/v1/food/outlets/{outletId}/menu/items/{itemId}/image` | Picture as WebP; `size` is `small` or `large` (default) | `public, max-age=300` |

| Parameter of the list | Rule |
|---|---|
| `search` | Part of the outlet's name, 2 to 100 characters. Case and accents do not count |
| `kind` | `restaurant` or `cloud_kitchen` |
| `service` | `dine_in`, `takeaway`, `delivery`. May be repeated; one match is enough |
| `openNow` | `true`: only outlets that are open by hours and closures |
| `pin` | Six digits, the first not 0. Delivery is then told for this PIN code |
| `deliversToPin` | `true`: only outlets that offer delivery and serve `pin`, open or not. 400 without `pin` |
| `page`, `pageSize` | From 1; 1 to 50, default 20 |

- **Order:** outlets that take orders now (with `pin`: takeaway, or delivery to this PIN code), then other open ones, then the rest; each group by name, then id.
- **Errors:** 400 names the wrong field. 404 `outlet_not_found` or `menu_item_not_found`, the same for hidden and unknown. 429 `too_many_requests` with `Retry-After`.
- The path replaces `/restaurants` of the original contract, because cloud kitchens are included.

## 2. Who is listed

An outlet is public only if **all** of these are true:

1. The business is approved and the outlet is active; neither is archived.
2. The licence is **verified and not expired**, by the calendar of the outlet.
3. The menu is published and shows at least one active dish in an active category.

Everything else answers 404 on every path. Closed, paused and dine-in only outlets stay visible.

**Licence rule, product owner, 2026-12-27:** stricter than `OrderAcceptance.IsDiscoverable`, which also admits an expired licence. It applies until a food-law adviser has confirmed the rule. The accepted
rule itself is unchanged; the addition is `PublicListing` in the domain.

## 3. What customers are told

| `takeaway`, `delivery` | Meaning |
|---|---|
| `available` | Could be ordered now; for delivery, to the PIN code of the request |
| `pin_required` | Delivery only: the outlet would deliver now, but the request has no PIN code. Apps must not say "delivers to you" |
| `pin_not_served` | Delivery only: the outlet would deliver now, but not to this PIN code |
| `not_offered` | The outlet does not have this service |
| `closed` | Outside the hours, or a closure |
| `not_taking_orders` | Paused, or its setup is incomplete. The answer does not say which |
| `sold_out` | No dish can be ordered |

- The PIN code counts last: a closed outlet is `closed`, whether it serves the PIN code or not. Takeaway never depends on it.
- Ordering does not exist yet. These codes are information, not a promise.
- `opening` gives `isOpen` and the next change in local time. A closure is shown without the partner's reason, if it applies now or begins within seven days.
- A dish is `isSoldOut` also if all its sizes are, or if a group has fewer add-ons left than its minimum.
- Prices are whole paise in `priceMinor`. `dietaryMark` is the statement of the partner, not a certificate by Dharma.

**Never sent:** the list of PIN codes that an outlet serves, phone, e-mail, coordinates, legal name, GSTIN, licence dates and reviews, notes, reasons, members, versions, ids of businesses or users, keys of the picture storage, uploads as they came. A **cloud kitchen** shows only city
and state; its street and PIN code are not even read from the database. Name and descriptions are free text of the partner and are passed on as written.

**Pictures.** `imageUrl` of a dish is a path in this API, or null without a processed picture or without a storage. A new picture has a new address.

- A picture is sent only if the dish is on the public menu at that moment: the same rules as in §2, applied by the same code. The dish must belong to the outlet in the path.
- Every other case is 404 `image_not_found` with `no-store`: hidden, unknown, no picture, file missing, storage not answering, or a file that is not exactly in the form that the server writes. The
  last two are logged as error 3102.
- Apps show a neutral drawing then. After a picture was replaced, a menu that is still in memory can lead to a 404 for up to 30 seconds. A picture that was taken away can stay on a phone or proxy for 5 minutes.

## 4. Delivery area

**Decision 1b, approved 2026-12-27:** a list of PIN codes for each outlet, at most 200. No fee, minimum order, delivery time, map or distance.

- **The PIN code of the address is not a delivery area.** It counts only if it is in the list. The migration fills in nothing.
- **Delivery offered, but no PIN codes:** the outlet delivers nowhere. The portal warns; activation is not blocked.
- The list may be set before delivery is offered, and stays when delivery is switched off.

| | Owner | Assigned manager | Kitchen staff | Administrator |
|---|---|---|---|---|
| See the list | Yes | Yes | Yes | Yes |
| Change it | Yes | Yes | No (403) | **No, there is no endpoint** |

`PUT /api/v1/partner/food/outlets/{outletId}/delivery-area` with `{ "postalCodes": ["411001", …] }` replaces the whole list. `If-Match` is the version of the outlet (`o1-`). The answer is the outlet with
`outlet.deliveryPostalCodes`, in ascending order; administrators read the same field.

| 400 | Reason |
|---|---|
| `pin_code_invalid` | Not six digits, or the first is 0. The text names the position |
| `pin_code_repeated` | A PIN code is in the list twice |
| `delivery_area_too_large` | More than 200 |

**Table `food_outlet_service_areas`**, migration `20261227151044_AddFoodOutletServiceAreas`, no change to another table:

| Column or rule | |
|---|---|
| `OutletId`, `PostalCode varchar(6)` | Primary key together |
| `CreatedAtUtc`, `CreatedByUserId` | When and by whom it was added. A PIN code that stays keeps both |
| Foreign keys to `food_outlets` and `users` | `RESTRICT` |
| Check | Six digits, the first not 0. The limit of 200 is checked by the service, under the lock on the outlet |
| Index `(PostalCode, OutletId)` | Which outlets serve one PIN code |

- Removed PIN codes are deleted from the table. The audit record `food.outlet.delivery_area` holds the complete list before and after.
- The way back is refused as soon as one PIN code is stored.
- **The accepted order rules do not know the area.** `orders.delivery` in the portal API can be `accepted` for an outlet that delivers nowhere. **Phase 4 must check the PIN code itself** when an order is placed.

## 5. Structure

| Part | Place |
|---|---|
| Rules: listing, opening times, PIN codes | `Restaurant/Domain/PublicListing.cs`, `OutletSchedule.cs`, `DeliveryArea.cs` |
| Contract and answers | `Restaurant/Application/FoodCatalogueContracts.cs` |
| Selection for each request | `Restaurant/Application/FoodCatalogue.cs` |
| Change of the delivery area | `Restaurant/Application/FoodOutletService.cs`, `EfFoodStore.cs`; portal: `admin/src/features/food/outlet/DeliveryAreaDialog.tsx` |
| Pictures: storage access, exact form of a file | `Restaurant/Application/FoodPictures.cs` |
| Database, reading only | `Dharma.Infrastructure/Persistence/EfFoodCatalogueReader.cs` |
| Copies in memory | `CachedFoodCatalogueSource.cs`, `ShortLivedCopies.cs` |
| Endpoints, limits, compression | `Dharma.Api/Controllers/FoodOutletsController.cs`, `Dharma.Api/Food/FoodCatalogueHttp.cs` |

An architecture test keeps partner services, writing and private columns out of this path.

## 6. Freshness, speed and limits

- Outlets, menus and the outlets of one PIN code are kept in the memory of the process for **at most 30 seconds**. `Dharma.Admin.Api` is another process and cannot clear them. A phone may reuse a list or an outlet for another 30 seconds.
- Time-dependent rules (open, licence, pause) are applied to every request, not only when the data are read.
- The list needs three queries, whatever the number of outlets, and one more for a PIN code. A menu is read in one snapshot.
- The `ETag` is calculated from the whole answer, because the version of a menu does not change with a price.
- **Nothing here may decide about an order.** Phase 4 must read from the database again.
- At most 100 requests at once and 200 waiting per process: `FoodCatalogue:ConcurrentRequests` and `FoodCatalogue:WaitingRequests`. **There is no limit per address** until the trusted proxy is configured.
- PIN codes and search texts are not written to the application log with the settings in `appsettings.json`. `Microsoft.AspNetCore` must stay at `Warning`: at `Information` it logs every address with its
  parameters. The log of a proxy must be set up in the same way.
- An outlet whose stored data are broken is left out and logged as error 3101.

## 7. Before the launch

**Required by the product owner (2026-12-27).** They do not reopen step 3B. None is done yet.

| # | Requirement | Depends on |
|---|---|---|
| L1 | Configure the trusted proxies, before any rule uses a forwarded client address | Hosting |
| L2 | Limit requests for each client address: PIN code questions, the list and the other discovery endpoints. Otherwise anybody can find out the PIN codes of an outlet by asking for many | L1 |
| L3 | Logs of the application, the proxy and the hosting keep no customer PIN codes and no complete query strings | Hosting |
| L4 | Phase 4 checks the delivery PIN code itself, against the database at that moment, in the checkout and again when the order is created. Never with the copies of §6 | Phase 4 |

| Also open | Needed |
|---|---|
| Storage for pictures in Production | Decision and costs ([30](30-restaurant-menus.md) §6) |
| Licence display, allergens, calories, name of the seller | Food-law adviser, before the launch |
