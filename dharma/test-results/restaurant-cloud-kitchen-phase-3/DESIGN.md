# Phase 3 design: finding restaurants and cloud kitchens, and reading their menus

**Date:** 2026-12-27. **Status:** approved by the product owner on 2026-12-27, with one change: until the food-law adviser has confirmed the rule, **only outlets with a valid, verified FSSAI licence are public**. This replaces
the default of decision 11 and the row "Licence missing or expired" in section 5. Steps 3A, 3B and 3C are built: `docs/architecture/31-food-catalogue.md`. The rest of this document is unchanged.

**Contents:** 1 Summary · 2 What exists and what is missing · 3 Customer journey · 4 Architecture · 5 Who is shown and who can take orders · 6 PIN code ·
7 Search, filters, sorting · 8 Outlet details · 9 Menu · 10 Pictures and privacy · 11 Customer API · 12 What customers may see · 13 Mobile screens ·
14 Speed, freshness, security · 15 Test strategy · 16 Decisions · 17 Dependencies and release risks · 18 Proposed steps · 19 Out of scope

Words used here: an **outlet** is one restaurant or one cloud kitchen. **Discoverable** means customers can find it. **Orderable** means that it could take an
order at this moment.

---

## 1. Summary

Customers switch Home from Pooja Samagri to Food, see a list of outlets, open one, and read its published menu. They cannot order: cart, checkout and payment for
food belong to later phases, and the app says so.

Five points matter most for the review:

1. **Delivery areas do not exist yet.** No table or partner screen says which PIN codes an outlet delivers to. Without them, "delivers to you" cannot be answered.
   The design proposes one new table and its maintenance (decision 1b).
2. **Uploaded pictures may contain the GPS position of the phone.** They are stored as uploaded. No existing picture may reach a customer before it is cleaned (decision 9).
3. **There is no place for pictures in Production** (decision 8). Everything else works without pictures.
4. **A possible legal conflict with an accepted rule.** Outlets with an expired FSSAI licence stay visible under the accepted rule. A public FSSAI advisory of
   December 2024 says that platforms must not list a food seller without showing its valid licence. This design keeps the accepted rule; the food-law adviser must
   answer before launch (decision 11).
5. **The app shows Home only after sign-in**, although the approved documents allow anonymous browsing. The new API is anonymous; the app stays as it is unless
   decided otherwise (decision 12).

## 2. What exists and what is missing

| Topic | Exists today | Missing for Phase 3 |
|---|---|---|
| Outlets | Name, description, kind, address, services, hours, closures, pause, licence, status | Outlet picture; delivery areas |
| Rules | `OrderAcceptance.Decide` and `IsDiscoverable` (accepted) | A function for "opens next at" |
| Menus | Published and draft menus, prices in paise, sizes, add-ons, sold out | A reader and response types for customers |
| Pictures | Upload with check of type and size (5 MB); local storage or none | Cleaning, small versions, Production storage |
| `Dharma.Api` | Anonymous product endpoints, page-wise lists, common error format | Every food endpoint; request limits; response compression |
| App | Home, product list, search field, chips, loading, empty and error views | Food screens, PIN entry, a price formatter for paise |

## 3. Customer journey

```mermaid
flowchart TD
    A[Home, Pooja Samagri selected] -->|taps Food| B[Food home]
    B --> C{PIN code known?}
    C -->|from selected address or typed earlier| E[List for this PIN code]
    C -->|no| D[List of all outlets with a prompt: Add your PIN code]
    D -->|enters PIN code| E
    D --> F
    E -->|search, filter| E
    E -->|nothing delivers here| G[Message, takeaway outlets, change PIN code]
    E --> F[Outlet details]
    G --> F
    F --> H[Menu by category]
    H --> I[Dish with sizes and add-ons]
    I --> J[End of Phase 3: Ordering is coming soon]
    B -->|taps Pooja Samagri| A
```

## 4. Architecture

```mermaid
flowchart LR
    subgraph App[Mobile app, Expo]
        S[Food screens] --> Q[TanStack Query] --> X[Existing API client]
    end
    subgraph Host[Dharma.Api, customer host]
        L[Request limits, new] --> K[FoodOutletsController, new]
        K --> R[IFoodCatalogue in Restaurant.Application, new]
        R --> O[OrderAcceptance, existing rules]
        R --> M[Short in-memory copy, new]
    end
    subgraph Infra[Dharma.Infrastructure]
        E[EfFoodCatalogueReader, new, read only]
        P[IFoodImageStorage, existing]
    end
    X --> L
    M --> E --> DB[(MySQL)]
    R --> P
    Admin[Dharma.Admin.Api, partners and administrators] --> DB
    Admin --> P
```

**Backend**
- No new service or framework. The Restaurant module gets one read-only contract for customers. It has no method that changes anything.
- Customer responses are new types. Entities and the types for partners and administrators are never returned.
- `Dharma.Api` must not expose any partner service. An architecture test enforces this.

**Mobile**
- The five bottom tabs stay: Home, Categories, Cart, Orders, Profile. Food is reached through the switch at the top of Home, below the location.
- Pooja Samagri is selected at each start, and its content does not change. Categories, Cart and Orders remain Pooja Samagri only.
- New code lives in `mobile/src/api/food.ts`, `mobile/src/features/food/` and `mobile/app/(protected)/food/`.
- Reused: design tokens, `Chip`, `DharmaSearchBar`, `Skeleton`, `EmptyState`, `ErrorState`, `useDebouncedValue`, `MarketplaceTabBar`, the API client with sign-in renewal.
- Food queries have their own keys, starting with `food`. The Pooja Samagri cart, its locked address and its checkout store are neither read nor changed, except that
  the PIN code of the selected address is read as a default.
- Existing `formatPrice` expects rupees. Food gets `formatMinor(priceMinor)`, which works with whole numbers: `24950` becomes `₹249.50`, `10000000` becomes `₹1,00,000`.
- One detail to handle: `useTabNavigation("home")` ignores a tap on Home when Home is the current tab. On the food screens, that tap must lead back to Home.
- No new package is needed in the app.

## 5. Who is shown and who can take orders

The accepted rules stay unchanged: `IsDiscoverable` decides about visibility, `OrderAcceptance.Decide` about orders. Two facts are added by the customer reader, without changing
these rules: whether a published menu exists, and whether the outlet delivers to the PIN code.

| Case | In the list | Details and menu | Open shown as | Orderable | Public message |
|---|---|---|---|---|---|
| Open, everything in order | Yes | Yes | Open | Yes | "Open until 10:30 pm" |
| Outside opening hours | Yes | Yes | Closed | No | "Closed. Opens today at 6:00 pm" |
| Temporary closure | Yes | Yes | Closed | No | "Closed until 2 January" (never the partner's reason) |
| Paused | Yes | Yes | Open | No | "Not taking orders at the moment" |
| Licence missing or expired | Yes | Yes | By hours | No | "Not taking orders at the moment" |
| Hours or services not set | Yes | Yes | Not shown | No | "Not taking orders at the moment" |
| Dine-in only | Yes | Yes | By hours | No | "Dine-in only. No orders through Dharma" |
| PIN code not served | Yes, further down | Yes | By hours | Takeaway only, if offered | "Does not deliver to 560001" |
| All dishes sold out | Yes | Yes | By hours | No | "Everything is sold out for now" |
| No published menu | **No** (decision 3) | 404 | – | No | – |
| Outlet deactivated, draft or archived | No | 404 | – | No | – |
| Business suspended, rejected, archived or not approved | No | 404 | – | No | – |
| Business lost its last reachable owner | Yes, unchanged | Yes | By hours | As for any other | None. Trading continues unless an administrator suspends it |

- **404 is always the same answer**, so nobody can tell a suspended outlet from one that never existed.
- **Internal reasons are merged.** `licence_missing`, `licence_expired` and `outlet_not_configured` all become the public code `not_taking_orders`. A pause uses the same text.
- "Orderable" in Phase 3 is information only. Phase 4 must decide again on the server when an order is placed.

**Public codes per service** (`takeaway`, `delivery`):

| Public code | Comes from |
|---|---|
| `available` | `accepted`, a dish can be ordered, and for delivery the PIN code is served |
| `not_offered` | `fulfilment_not_offered` |
| `closed` | `temporarily_closed`, `outside_opening_hours` |
| `not_taking_orders` | `outlet_paused`, `licence_missing`, `licence_expired`, `outlet_not_configured` |
| `sold_out` | No dish of the menu can be ordered |
| `pin_not_served` | Delivery only: PIN code known, not in the delivery area |
| `pin_required` | Delivery only: no PIN code given |

The first matching row in this order applies: `not_taking_orders` for licence or setup, `not_offered`, `closed`, `not_taking_orders` for a pause, `sold_out`,
`pin_required`, `pin_not_served`, `available`. This follows the order of the accepted rules.

## 6. PIN code

**Choosing it.** Food uses the PIN code of the address selected on Home, if it has six digits and does not start with 0. The customer can type another one.
A typed PIN code applies to food only; it never changes the selected address or a running Pooja Samagri checkout.

**Remembering it.** A typed PIN code is kept on the device in the storage the app already uses, and removed at sign-out. It is not saved to the account.

**Without it.** All outlets can be browsed. Delivery shows "Add your PIN code to check delivery" instead of a promise.

**No GPS, no map, no distance, no location permission.** The app never says "nearby".

**Delivery and takeaway**

| | Delivery | Takeaway |
|---|---|---|
| Depends on the PIN code | Yes | No |
| Shown as available if | Offered, orderable now, PIN code in the outlet's area | Offered and orderable now |
| Otherwise | Reason from section 5 | Reason from section 5 |

**How a served PIN code is known.** The outlet's own PIN code is its address, not its delivery area, and must not be used as a substitute. Proposed table (decision 1b):

| `food_outlet_service_areas` | |
|---|---|
| `OutletId char(36)`, `PostalCode varchar(6)` | Combined primary key |
| Foreign key to `food_outlets`, `RESTRICT` | |
| Check: six digits, first not 0 | |
| `CreatedAtUtc`, `CreatedByUserId` | Changes are also written to the audit log |

- Reading "which outlets serve this PIN code" needs an index on `(PostalCode, OutletId)`.
- Proposed limit: 200 PIN codes per outlet. Owners and assigned managers edit the list; administrators see it.
- An outlet that offers delivery but has no PIN codes delivers nowhere. The portal warns about this.
- **No fee, minimum order or delivery time.** No such rule has been decided. Once decided, they can become columns of this table, and the response can get new
  optional fields. Until then the app shows nothing about them.

**Without decision 1b**, PIN code entry is left out completely. The app then only shows "Offers delivery", and the text "Delivery areas will follow".

## 7. Search, filters, sorting

| | In the first version | Not in it, and why |
|---|---|---|
| Search | Outlet name, 2 to 100 characters, any part of the name, ignoring case and accents | Dishes: needs another index and other result rows |
| Kind | All, Restaurants, Cloud kitchens | |
| Service | Delivery, Takeaway, Dine-in (one or more; an outlet matches if it offers any) | |
| Open now | Yes or no | |
| Delivers to my PIN code | Only when a PIN code is known | |
| City | Only if launch covers more than one city (decision 13) | |
| Vegetarian only | – | Every dish on Dharma carries the vegetarian mark, so the filter would never change anything (decision 14) |
| Rating, price, popularity, offers, distance | – | No data, or excluded |

**Default order:** first outlets with a service available now (for the PIN code, if known), then open ones, then the others; within each group by name. Nothing is
hidden by default. Outlets at the end of the list are not described as worse, only with their state.

The app never uses "best", "popular", "recommended" or "nearby".

## 8. Outlet details

| Shown | Rule |
|---|---|
| Name, kind, description | As entered by the partner |
| Picture | Neutral drawing until outlet pictures exist (decision 15) |
| Address of a **restaurant** | Street, area, city and PIN code: guests go there |
| Address of a **cloud kitchen** | **City and state only.** The server does not send more. With takeaway on: decision 4 |
| Opening hours | The whole week in the outlet's local time; periods after midnight belong to the day on which they start |
| Closures | Only one that is running or starts within 7 days; dates only, never the reason |
| Services | Delivery, Takeaway, Dine-in, each with its public state |
| FSSAI | "FSSAI licence no. …" only while the verified licence is valid. No expiry date, no review data (decision 11) |
| Phone | Not shown (decision 16) |
| Menu | Published menu, on the same screen |

Coordinates are never sent, for any outlet.

## 9. Menu

Phase 2 remains the only source.

| Part | Shown to customers |
|---|---|
| Draft menu, or taken back | 404; the outlet disappears from the list |
| Inactive or deleted category, dish, size, group or add-on | Never sent |
| Category without visible dishes | Not sent |
| Dish sold out | Visible, greyed, with the words "Sold out" |
| All sizes sold out, or a group cannot reach its minimum | Shown as "Sold out"; reason not given |
| One size or add-on sold out | Visible in its list, marked "Sold out" |
| One price | "₹120" |
| Several sizes | "From ₹120", using the cheapest size not sold out (if all are, the cheapest); every size with its full price |
| Add-on group | Name, then "Choose 1", "Choose 1 to 3" or "Optional, up to 3"; each add-on with "+ ₹20" or "Free" |
| Vegetarian mark | The green mark and the word "Vegetarian" |

- **Order:** as the partner arranged it. Categories appear as chips that scroll to their section.
- **Prices** travel as whole paise in `priceMinor` with `currency: "INR"`. The app adds nothing up in Phase 3. Text: "Prices include taxes", as decided in D9.
- **Declaration, not certification.** The outlet page says once: "Vegetarian according to the restaurant. Dharma does not certify dishes." The app does not call the outlet "pure veg",
  because the partner's confirmation covers only the dishes listed on Dharma.
- **Allergens and calories** are not recorded anywhere. A public FSSAI order of 2026 names such information for platforms; the adviser must say whether it applies (section 17).

## 10. Pictures and privacy

**Today.** The server checks the real file type (JPEG, PNG, WebP) and the size of 5 MB, then stores the file as it came. EXIF data, including a GPS position, stays inside.
Showing such a picture could disclose exactly the cloud kitchen address that section 8 withholds.

**Proposed handling at upload**

```mermaid
flowchart LR
    U[Upload by partner] --> V[Check type and size, existing]
    V --> D[Check width and height before decoding]
    D --> R[Decode, turn upright, encode again without metadata]
    R --> W1[Small: 320 px wide]
    R --> W2[Large: 960 px wide]
    W1 --> S[(Private storage)]
    W2 --> S
    V -. original is not kept .-> Z[Discarded]
    S --> A[Dharma.Api checks visibility, then sends]
```

- Encoding again removes EXIF, GPS, comments and hidden attachments. Output WebP, no enlargement. Proposed limit 40 million pixels, against files that become huge when decoded.
- **The file name records the cleaning.** Cleaned pictures get a new form of key. The customer reader accepts only that form, so an old picture can never slip through. No table
  change is needed, because `ImageKey` already has room.
- Pictures uploaded in Phase 2 are not shown to customers until they are cleaned by a separate command or uploaded again.
- A picture that cannot be processed is refused, with a message for the partner.

**Delivery.** The storage is private. Only `Dharma.Api` sends pictures, after checking the same conditions as for the menu: outlet discoverable, menu published, category and dish active,
dish belongs to this outlet. Storage keys and storage addresses never leave the server. Upload stays with owners and managers, as accepted in Phase 2.

**Missing picture.** `imageUrl` is null, or the file is missing: the app shows a neutral drawing. The menu stays usable.

**Library for cleaning** (a new package, needs approval; decision 9)

| Option | Licence according to public sources | Note |
|---|---|---|
| SkiaSharp (recommended) | Permissive; sources name MIT or BSD, check the file in the repository | Brings native files for each operating system |
| Magick.NET | Apache 2.0 | Reads many formats; allow only the three needed |
| ImageSharp | Own split licence; commercial use may cost money | Pure .NET; clarify licence first |

**Production storage** (decision 8). No provider is selected or set up. `IFoodImageStorage` already separates the menu from the storage, so each option needs only one new implementation.

| Option | Operation | Cost |
|---|---|---|
| A. Object storage of the cloud that will host Dharma (recommended) | One provider, managed access without stored passwords, backups and deletion rules | Storage, requests and outgoing data are billed. One orientation value for S3 in Mumbai: about 0.025 US$ per GB and month (source from February 2024) |
| B. Object storage of another provider | Second contract, second set of secrets, data leaves the hosting cloud | Depends on provider; compare outgoing data |
| C. Disk of the server | Backups by hand; does not work with several servers | No separate bill, but higher risk. Not recommended |
| D. No pictures at launch | Nothing to run | None |

Example for the amount: 100 outlets with 100 dishes each and about 200 KB per dish for both sizes are about 2 GB. Storage itself then costs well under one US$ per month at the value above.
Outgoing data is the larger part and depends on use: 10,000 menu visits a month with 30 small pictures of 30 KB are about 9 GB. The sizes are assumptions. Current prices must be read
from the provider before deciding; I could not confirm a current price for Azure in India.

## 11. Customer API

All endpoints are `GET`, anonymous, read-only and in `Dharma.Api`. A sent sign-in token changes nothing in the answer.

**Name of the path.** The contract document names `/restaurants`. The design proposes `/food/outlets`, because cloud kitchens are included and partners already use `/partner/food/outlets`
(decision 17).

### 11.1 Endpoint matrix

| # | Route under `/api/v1` | Purpose | Parameters | Answer | Errors | `Cache-Control` |
|---|---|---|---|---|---|---|
| E1 | `/food/outlets` | List, search, filter | `pin`, `search`, `kind`, `service` (repeatable), `openNow`, `deliversToPin`, `page` (1), `pageSize` (20, at most 50) | Page of outlet cards | 400, 429 | `private, max-age=30` |
| E2 | `/food/outlets/{outletId}` | Details | `pin` | Outlet details | 400, 404, 429 | `private, max-age=30` |
| E3 | `/food/outlets/{outletId}/serviceability` | Check another PIN code | `pin` (required) | State of delivery and takeaway | 400, 404, 429 | `private, max-age=30` |
| E4 | `/food/outlets/{outletId}/menu` | Published menu without add-ons | – | Categories and dishes with sizes | 404, 429 | `public, no-cache` with `ETag` |
| E5 | `/food/outlets/{outletId}/menu/items/{itemId}` | Dish with sizes and add-on groups | – | Dish details | 404, 429 | `public, no-cache` with `ETag` |
| E6 | `/food/outlets/{outletId}/menu/items/{itemId}/image` | Cleaned picture | `size` = `small` or `large`, `v` | WebP | 400, 404, 429 | `public, max-age=300` |

E3 returns nothing that E2 does not contain. It exists so that a change of the PIN code does not load the details again. It can be dropped if fewer endpoints are preferred.

**Validation.** Unknown values for `kind`, `service` or `size`, a wrong `pin`, a too short search or a page outside its limits give 400 with the field name. `deliversToPin=true` without
`pin` is 400. Ids that are not GUIDs give 404.

**Error codes:** `outlet_not_found`, `menu_item_not_found`, `image_not_found`, `too_many_requests`, and the existing validation format for 400. A menu that is not published
gives `outlet_not_found`.

**Sorting** is fixed (section 7), with the id as last criterion. While outlets open and close between two pages, one can move; the app removes duplicates by id.

### 11.2 Queries and indexes

| Endpoint | Reads | Index |
|---|---|---|
| E1 | Active outlets of approved businesses with published menu, hours, future closures; delivery areas of one PIN code | Existing `(Status, PostalCode)` by its first column, hours and closures by outlet; new `(PostalCode, OutletId)` |
| E2, E3 | One outlet | Primary keys; new primary key of the areas |
| E4, E5 | One menu, or one dish | Existing `OutletId`, `(ItemId, SortOrder)`, `(GroupId, SortOrder)` |
| E6 | One dish with its outlet, no picture data from the database | Primary keys |

"Open now" depends on local time, weekly hours and closures, so it cannot be paged well in SQL. E1 therefore loads all discoverable outlets with **four queries whatever their number**, keeps them for
30 seconds in memory, and evaluates each request against the current time. This fits up to roughly 1,000 outlets, which is an assumption to be measured in step 3A. Above that, the next opening
times should be stored.

### 11.3 Examples (invented data)

**E1**
```json
{
  "items": [
    {
      "id": "5b0f8f2e-1c1a-4c55-9a53-0d6f3a1c9e10",
      "name": "Example Kitchen",
      "kind": "cloud_kitchen",
      "description": "Home-style thalis.",
      "imageUrl": null,
      "area": { "city": "Bengaluru", "state": "Karnataka" },
      "services": { "dineIn": false, "takeaway": false, "delivery": true },
      "opening": { "isOpen": true, "closesAt": "2026-12-27T22:30:00+05:30", "opensAt": null },
      "takeaway": "not_offered",
      "delivery": "available"
    }
  ],
  "page": 1, "pageSize": 20, "totalCount": 1
}
```

**E2** (restaurant; a cloud kitchen has `"address": null`)
```json
{
  "id": "0c0f7d0a-6a0e-4d0c-8a3e-2f1b7c9d4e21",
  "name": "Example Restaurant",
  "kind": "restaurant",
  "description": null,
  "imageUrl": null,
  "area": { "city": "Bengaluru", "state": "Karnataka" },
  "address": { "line1": "1 Example Road", "line2": null, "postalCode": "560001" },
  "services": { "dineIn": true, "takeaway": true, "delivery": false },
  "opening": { "isOpen": false, "closesAt": null, "opensAt": "2026-12-27T18:00:00+05:30" },
  "hours": [{ "day": "sunday", "opensAt": "18:00", "closesAt": "23:00" }],
  "timeZone": "Asia/Kolkata",
  "closure": { "from": "2027-01-01T00:00:00+05:30", "until": "2027-01-02T00:00:00+05:30" },
  "takeaway": "closed",
  "delivery": "not_offered",
  "fssaiNumber": "00000000000000"
}
```

**E3**
```json
{ "pin": "560001", "takeaway": "not_offered", "delivery": "pin_not_served" }
```

**E4**
```json
{
  "outletId": "0c0f7d0a-6a0e-4d0c-8a3e-2f1b7c9d4e21",
  "currency": "INR",
  "categories": [
    {
      "id": "a1d4c3b2-0f0e-4d5c-8b7a-1234567890ab",
      "name": "Thalis",
      "description": null,
      "items": [
        {
          "id": "b2e5d4c3-1a1f-4e6d-9c8b-2345678901bc",
          "name": "Example Thali",
          "description": "Rice, dal and two vegetables.",
          "dietaryMark": "vegetarian",
          "imageUrl": "/api/v1/food/outlets/0c0f7d0a-6a0e-4d0c-8a3e-2f1b7c9d4e21/menu/items/b2e5d4c3-1a1f-4e6d-9c8b-2345678901bc/image?v=7f3a",
          "isSoldOut": false,
          "priceMinor": null,
          "sizes": [
            { "id": "c3f6e5d4-2b2a-4f7e-8d9c-3456789012cd", "name": "Regular", "priceMinor": 12000, "isSoldOut": false },
            { "id": "d4a7f6e5-3c3b-4a8f-9e0d-4567890123de", "name": "Large", "priceMinor": 18000, "isSoldOut": true }
          ],
          "hasAddOns": true
        }
      ]
    }
  ]
}
```

**E5** contains the same dish and additionally:
```json
{
  "addOnGroups": [
    {
      "id": "e5b8a7f6-4d4c-4b9a-8f1e-5678901234ef",
      "name": "Extras",
      "minChoices": 0,
      "maxChoices": 2,
      "addOns": [
        { "id": "f6c9b8a7-5e5d-4c0b-9a2f-6789012345fa", "name": "Papad", "priceMinor": 0, "dietaryMark": "vegetarian", "isSoldOut": false },
        { "id": "a7d0c9b8-6f6e-4d1c-8b3a-7890123456ab", "name": "Extra roti", "priceMinor": 2000, "dietaryMark": "vegetarian", "isSoldOut": false }
      ]
    }
  ]
}
```

**Error**
```json
{ "status": 404, "code": "outlet_not_found", "title": "Outlet not found", "detail": "This restaurant or kitchen is not available." }
```

### 11.4 Screens and endpoints

| Screen (section 13) | E1 | E2 | E3 | E4 | E5 | E6 |
|---|---|---|---|---|---|---|
| 1 Home with switch | | | | | | |
| 2 Food home, 5 list | ✔ | | | | | |
| 3 Search | ✔ | | | | | |
| 4 Filters and PIN code | ✔ | | | | | |
| 6 Outlet details | | ✔ | ✔ | ✔ | | |
| 7 Menu and categories | | | | ✔ | | ✔ small |
| 8, 9 Dish, sizes, add-ons | | | | | ✔ | ✔ large |
| 10, 11, 12 Empty, closed, error | States of the screens above | | | | | |

Home also uses the existing address endpoint for the default PIN code.

## 12. What customers may see

| Data | Customer | Remark |
|---|---|---|
| Outlet name, kind, description, services, hours | Yes | |
| City, state | Yes | |
| Street, PIN code of a restaurant | Yes | |
| Street, PIN code of a cloud kitchen | **No** | Decision 4 |
| Coordinates, time of last change, versions | No | |
| Contact phone or e-mail of outlet or business | No | Decision 16 |
| Verified FSSAI number while valid | Yes | Decision 11 |
| Expired or refused licence, submission, reason, reviewer | No | Only `not_taking_orders` |
| Legal name, GSTIN | No | The adviser must say whether the seller's legal name is needed |
| Closure dates | Yes | |
| Reason of a closure, pause times | No | |
| Suspension, rejection, archive, notes | No | 404 |
| Members, roles, administrators, audit | No | |
| Delivery area | Answer for one PIN code | Never the whole list |
| Published menu, active parts | Yes | |
| Draft, inactive or deleted parts | No | |
| Who confirmed "vegetarian", and when | No | |
| Cleaned picture | Yes | |
| Original picture, storage key | No | |

## 13. Mobile screens

White background, burgundy for actions and selection, saffron and green as accents, as in the existing design. Works from 320 px width, with large system fonts, on Android and iOS.

| # | Screen | Route | Main content |
|---|---|---|---|
| 1 | Home with switch | `home` (existing) | Switch "Pooja Samagri / Food" below the location |
| 2 | Food home | `food/index` | PIN code line, search, filter chips, list |
| 3 | Search | `food/index` | Search in place, 400 ms after the last key |
| 4 | Filters and PIN code | Sheets on `food/index` | Kind, services, open now; PIN code entry |
| 5 | Restaurants and cloud kitchens | `food/index` | Cards, loads more at the end |
| 6 | Outlet details | `food/[outletId]` | Head, state, services, hours, address, FSSAI |
| 7 | Menu | Same screen | Fixed category chips, sections with dishes |
| 8 | Dish | `food/[outletId]/items/[itemId]` | Picture, description, vegetarian mark |
| 9 | Sizes and add-ons | Same screen | Prices and rules, for reading only |
| 10 | Empty | In 2, 5, 7 | Nothing found, nothing here yet |
| 11 | Closed or unavailable | In 5, 6 | State line, still browsable |
| 12 | Loading, offline, error | All | Skeletons; message with "Try Again" |

```text
2 / 5  FOOD HOME                       6 / 7  OUTLET AND MENU
+----------------------------------+   +----------------------------------+
| Deliver to: Home · Bengaluru   v |   | <  Example Restaurant            |
| [ Pooja Samagri ] [*   Food    *]|   | [ neutral drawing or picture   ] |
| PIN code 560001          Change  |   | Restaurant · Bengaluru           |
| ( Search restaurants, kitchens ) |   | Closed. Opens today at 6:00 pm   |
| [Filters] [Open now] [Delivery]  |   | Takeaway  Dine-in                |
|                                  |   | 1 Example Road, 560001           |
| 12 restaurants and kitchens      |   | Hours  >       FSSAI 0000...     |
| +------------------------------+ |   | (i) Ordering is coming soon      |
| | [pic] Example Kitchen        | |   |----------------------------------|
| |       Cloud kitchen          | |   | [*Thalis*] [Snacks] [Sweets]     |
| |       Bengaluru              | |   | Thalis                           |
| |       Open until 10:30 pm    | |   | [veg] Example Thali       [pic]  |
| |       Delivers to 560001     | |   |       From Rs 120                |
| +------------------------------+ |   | [veg] Example Curd Rice   [pic]  |
| | [pic] Example Restaurant     | |   |       Rs 90        SOLD OUT      |
| |       Closed. Opens 6:00 pm  | |   |----------------------------------|
| +------------------------------+ |   | Vegetarian according to the      |
| Home  Categ.  Cart  Orders  Prof |   | restaurant. Not certified.       |
+----------------------------------+   +----------------------------------+

4  PIN CODE AND FILTERS                8 / 9  DISH
+----------------------------------+   +----------------------------------+
| Where should food be delivered?  |   | <                                |
| PIN code  [ 5 6 0 0 0 1 ]        |   | [        large picture         ] |
| Please enter 6 digits.           |   | [veg] Vegetarian                 |
| [ Use PIN code of my address ]   |   | Example Thali                    |
| [          Save          ]       |   | Rice, dal and two vegetables.    |
|----------------------------------|   | Sizes                            |
| Kind    (All) (Restaurant)       |   |  Regular                 Rs 120  |
|         (Cloud kitchen)          |   |  Large        Sold out   Rs 180  |
| Service (Delivery) (Takeaway)    |   | Extras · Optional, up to 2       |
|         (Dine-in)                |   |  Papad                     Free  |
| [ ] Open now                     |   |  Extra roti             + Rs 20  |
| [ Clear ]            [ Show 12 ] |   | Prices include taxes             |
+----------------------------------+   +----------------------------------+
The app shows the rupee sign; "Rs" is used only in these drawings.
```

**Texts for empty and error states**

| State | Text | Action |
|---|---|---|
| Nothing delivers to the PIN code | "No delivery to 560001 yet. You can still look at menus." | Change PIN code |
| Search without result | "No restaurant or kitchen matches your search." | Clear search |
| Filters without result | "Nothing matches these filters." | Clear filters |
| No outlets at all | "Restaurants and kitchens will appear here soon." | – |
| Outlet disappeared | "This restaurant or kitchen is not available any more." | Back to the list |
| No connection, nothing loaded | "Could not be loaded. Please check your connection." | Try Again |
| No connection, data on screen | Data stays, with the line "Not up to date" | Try Again |
| 429 | "Too many requests. Please try again shortly." | Try Again |

**Accessibility:** every state is written in words, not only shown by colour. Touch areas are at least 44 px high. A card is read as one sentence: name, kind, state, delivery. The switch
and chips announce whether they are selected. Greyed dishes keep readable contrast.

## 14. Speed, freshness, security

**Freshness**

| Data | Kept on the server | In the app | Longest delay after a change |
|---|---|---|---|
| Outlets, hours, pause, suspension | 30 s | 30 s; loaded again when the app returns to the front | About 60 s, plus the time a screen stays open |
| "Open now" | Calculated for each request | As above | As above |
| Menu, prices, sold out | 30 s per outlet | Asks each time with `ETag`; 304 if unchanged | About 30 s, plus the time a screen stays open |
| Pictures | Storage | 300 s; a new picture has a new address | 5 min for a picture taken away |

- Partners write through `Dharma.Admin.Api`, a separate process. It cannot clear the memory of `Dharma.Api`; that is why a short lifetime is used instead of clearing on publish.
  Redis could do this later if 30 seconds are too long.
- The version of the menu does not change when only a price or a sold-out mark changes. The `ETag` must therefore be calculated from the whole answer.
- The memory copy has an upper limit, and only one request at a time loads it again.
- Cached data never decides about an order. Phase 4 must read again from the database.

**Speed**
- Fixed number of queries per request, whatever the number of outlets or dishes. Tests count them.
- The largest menu has 500 dishes. E4 leaves out add-ons, and response compression is proposed for these endpoints. Target: under 100 KB compressed; to be measured.
- The app shows long menus in a virtualised list and loads small pictures only when needed.

**Security**
- Only discoverable outlets, only published menus. Dish and outlet must belong together, otherwise 404; this also holds for pictures.
- Request limits with the built-in ASP.NET function. **Limits per IP address are unsafe until the trusted proxy is configured**, because all customers could look like one address, or a caller
  could invent one. Before that, only an overall limit on simultaneous requests is used. Proposed later values: 120 requests per minute and address, 600 for pictures.
- Search text is passed as a parameter and compared in memory; it is never part of SQL. PIN code and search text are not written to application logs. Proxy logs must be set up in the same way.
- The answers are in JSON and shown as plain text. Partner texts cannot contain active content in the app.

## 15. Test strategy

| Area | Checks |
|---|---|
| Domain, unit | Next opening: after midnight, overlapping closures, a week without hours; mapping of every order reason to a public code |
| Real MySQL, isolated server | Every row of section 5; no foreign dish through another outlet; number of queries constant for 1 and 100 outlets; execution plan |
| API | Validation, pages, 404 the same for all hidden cases, `ETag` and 304, limits, headers, no sign-in needed |
| Disclosure | The exact list of JSON fields for each answer. A cloud kitchen address, phone, note or key in any answer fails the test |
| Architecture | `Dharma.Api` has no food endpoint other than `GET` and uses no partner service |
| Pictures | A test file with GPS data has none afterwards; rotation; too many pixels; damaged file; an old key is not delivered |
| Service areas (if approved) | Rights per role, limits, simultaneous changes, migration up and refused way back |
| Mobile | All states of section 13, `formatMinor`, PIN code from address and typed, sign-out clears it, Home tab on food screens |
| Regression | All existing Pooja Samagri tests unchanged, except those that must know about the new switch |
| On a device | Android and iOS, 320 px, large font, screen reader, without connection |

Test data is invented. Only the isolated test server is used, never Development or Production.

## 16. Decisions

"Can start without it" means that the implementation can begin with the recommended default without redoing much later.

| # | Question | Recommended default | If not decided | Can start without it |
|---|---|---|---|---|
| 1a | How is the PIN code chosen and remembered? | From the selected address, or typed. Kept on the device, deleted at sign-out | Screens 2 and 4 stay open | Yes |
| **1b** | **May Phase 3 add delivery areas per outlet (new table, partner screen, administrator view)?** | **Yes, as a list of PIN codes, at most 200 per outlet, edited by owners and assigned managers. No fee, no minimum order** | No PIN code function. The app shows only "Offers delivery" | API and menu yes, PIN code no |
| 2 | Can customers browse without a PIN code? | Yes | Unclear first screen | Yes |
| 3 | Which outlets that cannot take orders are visible? | All discoverable ones, as accepted. **New:** outlets without a published menu are hidden | Empty outlet pages possible | Yes |
| 4 | What is shown of a cloud kitchen's location? | City and state only. If takeaway is on: street too, but only after the partner has agreed to this in the portal; until that exists, city and state plus "Pickup address follows with your order" | City and state only for all | Yes |
| 5 | How are delivery and takeaway shown? | Two separate states with the texts of section 5. "Ordering is coming soon" on every outlet | Customers may expect ordering | Yes |
| 6 | Default order and filters? | Available now, then open, then others, each by name. No filter active | List cannot be finished | Yes |
| 7 | How are sold-out dishes and sizes shown? | Visible, greyed, "Sold out", at their normal place | Menu cannot be finished | Yes |
| 8 | Where are pictures stored in Production? | Object storage of the cloud that will host Dharma, once hosting is decided. Until then no pictures in Production | Launch without pictures | Yes |
| **9** | **How are pictures cleaned and made smaller, and which package may be added?** | **Encode again at upload, two sizes, original not kept. SkiaSharp after a licence check** | No pictures for customers at all | Yes, without pictures |
| 10 | How old may anonymous data be? | 30 seconds on the server, pictures 5 minutes | No caching, more load | Yes |
| **11** | **Do outlets with a missing or expired licence stay visible, and which FSSAI data is shown?** | **Keep the accepted rule during development; show the number only while valid. The adviser must confirm before launch. If not allowed, such outlets are hidden** | Legal risk at launch | Yes, but no launch |
| 12 | Can people browse food without signing in? | API anonymous; the app keeps its sign-in for now. Opening Home to guests is a separate change that also affects Pooja Samagri | Stays behind sign-in | Yes |
| 13 | In which cities and PIN codes does food start? | One city; then no city filter | No launch plan; a city filter may be needed | Yes |
| 14 | Is a "vegetarian only" filter needed? | No, because every dish carries the mark. A line on the page says so instead | – | Yes |
| 15 | Do outlets get their own picture? | Later, as an own step (new column, upload in the portal). Until then a neutral drawing, not a dish picture | Cards with drawings | Yes |
| 16 | Is the outlet's phone number public? | No, until support and order questions are designed | Not shown | Yes |
| 17 | Path of the API? | `/api/v1/food/outlets` instead of the documented `/restaurants` | Rework if changed later | **No**, needed first |
| 18 | May food be visible in a released app before ordering works? | No. Build and test it, but release it with ordering, or keep the switch hidden | Customers find a function without use | Yes |

**Decided earlier and not reopened:** five tabs and the switch on Home; Phase 1 rules for visibility and orders; trading without a reachable owner; Phase 2 decisions D1 to D9 and limits.

**Differences from older documents:** the roadmap once said that customers see only outlets that can take orders. The accepted rule in document 29 replaced it. The old screen list mentions nearby outlets,
ratings, delivery times and offers; all of these are excluded here.

## 17. Dependencies and release risks

| Risk or dependency | Effect | Needed |
|---|---|---|
| Food-law adviser has not confirmed the FSSAI rules, vegetarian text, allergens, calories, seller's name | No launch | Answers to decision 11 and sections 8 and 9 |
| Delivery areas missing | No answer to "delivers to me" | Decision 1b, migration |
| Pictures contain metadata | Private addresses could become public | Decision 9 before any picture is shown |
| No picture storage in Production | Launch without pictures | Decision 8, later costs |
| Trusted proxy not configured | No safe limit per address | Before a public launch |
| Sign-in messages (SMS) for Production missing | Customers cannot sign in, so they cannot see food either | Separate, already known work |
| Migrations waiting for Development, including the food tables | The food API cannot run there | Separate authorisation; not part of this design |
| Earlier phases are not committed | Work could be lost; a review is harder | Decision of the product owner |
| Runtime rights of the database user | New tables can be read but not changed until the grants procedure is run after the migration | Part of the rollout |
| No outlets with a published menu at the start | Empty list | Partners and menus before release |

**About the legal sources.** They come from a web search; I saw excerpts, not the complete texts, and this is not legal advice:
- [FSSAI advisory, December 2024](https://fssai.gov.in/upload/advisories/2024/12/674efa161d756Adobe%20Scan%203%20Dec%202024.pdf): licence display by platforms
- [TaxGuru on an FSSAI order for ONDC platforms, 2026](https://taxguru.in/corporate-law/fssai-clarifies-ondc-compliance-rules-due-multi-entity-e-commerce-model.html): calories, allergens, vegetarian logo

Other sources: [S3 prices for Mumbai, 2024](https://www.enterprisestorageforum.com/cloud/aws-s3-pricing/) · [Magick.NET licence and comparison](https://granit-docs.pages.dev/architecture/adr/013-magicknet-image-processing) ·
[ImageSharp licence](https://packages.nuget.org/packages/SixLabors.ImageSharp/2.1.7) · [Comparison of .NET image libraries](https://www.pistack.xyz/posts/2026-09-09-csharp-image-processing-imagesharp-skiasharp-magicknet-comparison/)

## 18. Proposed steps

Each step is authorised, reviewed and accepted separately.

| Step | Content | Needs decisions | Migration |
|---|---|---|---|
| 3A | Customer API for list, details and menu, without PIN code and pictures; limits, caching, disclosure tests | 3, 4, 6, 7, 10, 11, 16, 17 | None expected |
| 3B | Delivery areas: table, partner and administrator screens, PIN code in the API | 1b | One |
| 3C | Clean and shrink pictures at upload; picture endpoint | 9 | None expected |
| 3D | Mobile: switch, list, details, menu, dish, all states | 1a, 2, 5, 12, 14, 15 | None |
| 3E | Full regression, devices, documentation | – | None |

3B and 3C do not depend on each other. 3D can start after 3A and add the PIN code and pictures when they are ready. Production storage (8) and release (13, 18) come after Phase 3.

## 19. Out of scope

Food cart and its storage, checkout, orders, payment, delivery providers, tracking, ratings and reviews, offers and coupons, recommendations, kitchen screen, staff onboarding, public registration of partners,
GPS, maps and distance, fees and minimum orders, commission and settlement.
