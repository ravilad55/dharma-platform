# Pandits, Pooja Booking and Spiritual Services: Phase 0 discovery report

**Date:** 2026-12-30. **Code examined:** branch `feature/admin-panel-project`, commit `00a749a`. **Status:** proposal, awaits review. Nothing is implemented.

Decisions to take: [PHASE-0-DECISION-REGISTER.md](PHASE-0-DECISION-REGISTER.md). Order of work: [PHASE-0-IMPLEMENTATION-ROADMAP.md](PHASE-0-IMPLEMENTATION-ROADMAP.md).

**How to read this report.** Every important statement has one of these marks:

| Mark | Meaning |
|---|---|
| **[E]** | Existing. Verified in the code or in an accepted document of this repository |
| **[P]** | Proposal. New, and not approved |
| **[D1]**, **[D2]**, … | Business decision that needs approval; the number is the one in the decision register |
| **[T1]**, **[T2]**, … | Technical assumption that a later phase must check (§13.2) |

Method: reading of code, migrations, tests and documents. No test was run and no database was contacted.

---

## Summary

1. **This vertical does not start from zero.** Customers' discovery of Pandits, the choice of a service and the viewing of free times were built in autumn 2026: three tables, four read-only endpoints and six app screens. Nothing in the app links to them today. Booking, Pandit management, administration and payment do not exist. **[E]**
2. **The existing time slots cannot carry real bookings.** A slot belongs to a Pandit *and one service*. The same Pandit can therefore be free at 9:00 for one pooja and also at 9:00 for another one, and both could be sold. Even the slots of one long pooja overlap each other. **[E]** I propose to calculate free times from working hours and to reserve the time of the *Pandit*. **[P]**
3. **The approved V1 design conflicts with what was learned since.** It expects ready-made slots, a ten-minute hold, immediate payment with Stripe and confirmation without the Pandit's answer. Payment has no provider and refunds do not exist. I propose: the customer requests a time, the time is held, the Pandit accepts. **[D3] [D5]**
4. **The first version can work without online payment**, if the customer pays the Pandit directly after the ceremony. **[D7]** This also avoids refunds. A tax adviser must still confirm the duties of Dharma (§11.4).
5. **Proposed first version:** poojas at the customer's address, by Pandits that an administrator has entered and verified, in one pilot area. Online consultations come second, written reports third. **[D1]**
6. **It cannot go live before the open production topics are solved**, whatever is built here: nobody can sign in by OTP in Production, there is no message channel, no cloud storage and no hosting (§13.1).

---

## 1. Current architecture findings

### 1.1 Platform **[E]**

| Area | Finding |
|---|---|
| Structure | One modular monolith. Ten modules, each with Domain, Application and Infrastructure projects. Persistence of nearly all of them is in `Dharma.Infrastructure`, with one `DharmaDbContext` |
| Module rules | An application project may reference only its own domain and `Dharma.Shared`. An architecture test enforces this. Modules therefore talk through contracts in `Dharma.Shared`, for example `IOrderInventory` and `IPartnerMembers` |
| Hosts | `Dharma.Api` for customers; `Dharma.Admin.Api` for administrators and partners, with its own token audience. Both use the same modules and database |
| Migrations | 28, applied only by the command `dharma-migrate`. No host migrates or seeds at start |
| Roles | `CUSTOMER`, `POOJA_SHOP`, `ADMIN`. The role `PANDIT` of the requirements does not exist |
| Partners | `partner_organizations` and `partner_memberships` in Identity. Used by Food. An active membership admits to the sign-in of the portal without any role; every service checks the membership again |
| Audit | `admin_audit_events`, append-only, written in the same transaction as the change |
| Background work | Workers in `Dharma.Api` (reservation expiry, food orders, food payments) with health checks |
| Messages | Outbox with attempts and retries. **Nobody sends anything:** no channel is implemented |
| Payments | Provider-neutral contract `IPaymentGateway` in `Dharma.Shared`, without an implementation. The payment tables and rules belong to Food. The Payment module is empty |
| Pictures | Processing and local storage for Development and Test. In Production every upload is refused |
| Portal | React 19, MUI. Layout works on desktop and phone (drawer below the `md` width). "Pandits" and "Bookings" are placeholder pages for administrators |
| App | Five tabs: Home, Categories, Cart, Orders, Profile. A switch on Home and on Orders changes between Pooja Samagri and Food, if Food is turned on |

### 1.2 What exists for Pandits **[E]**

| Part | Content |
|---|---|
| Domain | `Pandit`, `PanditService`, `BookingSlot` in the module Pandit. The module **Booking is empty** (project files only) |
| Tables | `pandits`, `pandit_services`, `booking_slots` (migrations `AddPanditDiscovery`, `AddBookingSlots`) |
| Endpoints | `GET /api/v1/pandits`, `/pandits/{id}`, `/pandits/{id}/services`, `/pandits/{id}/availability`; all require a signed-in customer |
| App | Six screens in `mobile/app/(protected)/pandits`: list, profile, chosen service, date, times, chosen time. The last one says that booking comes later |
| Data | Eight invented Pandits with invented ratings, from the development seeder only. No code can create or change a Pandit |
| Tests | Integration tests for discovery and availability; app tests for the screens |
| Documents | `19-pandit-discovery.md`, `20-pandit-service-selection.md`, `21-pandit-availability.md` in `docs/architecture` |

### 1.3 Earlier decisions that apply

`docs/architecture/17-approved-v1-decisions.md` (V1) is the approved starting point. Later practice or accepted decisions differ in several points. **None of these conflicts is settled by this report.**

| Topic | V1 | Today | Proposal |
|---|---|---|---|
| Times | Ready-made fixed slots | Slots per service, from the seeder | Calculated from working hours **[D5]** |
| Protection against double booking | Redis lock and MySQL | Stock and food orders use MySQL row locks and constraints only | MySQL only **[D5]** |
| Confirmation | Payment confirms the booking, ten-minute hold | Food: payment and progress are two separate states | The Pandit confirms; payment is separate **[D3]** |
| Payment provider | Stripe | Left open by the product owner for Food | Stay open **[D7]** |
| Browsing without sign-in | Allowed for Pandits | Products and Food allow it, Pandit endpoints do not | Follow V1 **[D17]** |
| Navigation | A tab "Bookings" | Five other tabs, approved on 2026-12-20 | No sixth tab **[D18]** |
| Pandit role | `PANDIT` | Food uses memberships, no role | Memberships **[D14]** |
| Reviews | Part of V1 | Not built anywhere | Later phase **[D16]** |
| Convenience fee | ₹50 in the wireframe | Not built | None in the pilot **[D7]** |

---

## 2. What can be reused

| Building block | Use | How |
|---|---|---|
| `partner_organizations`, `partner_memberships`, `IPartnerMembers` | Pandits and later their organisations | As they are. The food services only look at organisations that have a food business, so a Pandit's membership gives no access to Food **[E]** |
| Sign-in of partners | Pandits | As it is |
| `IAdminAuditTrail`, `ITransactionBoundary`, `Paging`, `ContactDetails` | Everywhere | As they are |
| Outbox table | Messages about bookings | The table is general; the present dispatcher handles only `food.order.*` and drops messages after two hours. Bookings need a dispatcher of their own, also for reminders |
| `IPaymentGateway` | Online payment, later | The contract is general. Attempts, states and tables are food-specific and stay there |
| Customer addresses | Place of the ceremony | Copied into the booking, as in orders. **Note:** an address may hold a postal code of 4 to 20 characters, so the booking must check for a six-digit PIN code itself |
| Patterns of Food | Order lifecycle, versions with `If-Match`, idempotency key, price acceptance, stored event history, worker, hiding of contact data | Copy the pattern, not the code |
| Portal components, food pages for opening hours, PIN codes and orders | Administration and Pandit pages | Shared components as they are; pages are new |
| App design system, `TabHeader`, `ScreenHeader`, sheets, address forms, state views | Booking journey | As they are |

**Where reuse would create unwanted coupling [P]:**

- **Not** the `Order` module or the food order tables. A booking has a time, a person and a place, but no stock, kitchen or delivery.
- **Not** the food types `FoodMoney`, `DeliveryArea` and `OpeningHours`: they belong to Restaurant, and module rules forbid the reference. Small equivalents in the new modules are cheaper than moving accepted food code.
- **Not** the food cart or the retail cart. A pooja is booked one at a time.
- **Not** `booking_slots` (§3).

---

## 3. Limitations and gaps

**In the existing Pandit code [E]:**

| # | Finding | Consequence |
|---|---|---|
| L1 | A slot belongs to a Pandit and one service. Nothing prevents overlapping slots | Double booking would be possible. The seeder itself creates such overlaps: a wedding of 300 minutes has slots at 9, 11, 14, 16 and 18 |
| L2 | No working hours, days off or travel time | Times can only be created row by row |
| L3 | Each Pandit has services of their own as free text | "Griha Pravesh" cannot be compared, filtered or described once for all |
| L4 | The availability query does not look at the present time | Times of today that are already over are offered |
| L5 | `IsAvailable = false` changes only a label; the times are still offered | A Pandit who is away can be chosen |
| L6 | Rating and number of reviews are plain columns without reviews behind them | Invented numbers. They must never be shown to real customers |
| L7 | Only `IsActive`; no verification, suspension or history | No basis for "Verified by Dharma" |
| L8 | Prices are `decimal(18,2)` | New amounts must be whole paise |
| L9 | City is compared exactly; no PIN code or service area | A customer cannot know whether the Pandit comes |
| L10 | The customer sees why a time is not free (`Held`, `Booked`, `Blocked`) | More than a customer needs to know about a Pandit |
| L11 | The app builds the calendar from the clock of the phone | Wrong days for a phone outside India |
| L12 | The screens use the older layout (own header, "Continue" steps) | They must be rebuilt in the present design |

**On the platform [E]:** no production OTP provider, no message channel, no payment provider, no refunds, no cloud picture storage, no document storage, no customer profile beyond a name, no customer pages for staff.

---

## 4. Proposed product scope

### 4.1 Not every service needs a Pandit **[P] [D1]**

What matters is *how* a service is delivered. Three ways cover the whole list:

| Way | Meaning | Examples | Who | Needs |
|---|---|---|---|---|
| **A. Visit** | Somebody comes to a place at a time | Satyanarayan Pooja, Griha Pravesh, Havan, wedding; Vastu visit | Pandit; Vastu consultant | Time, address, service area, travel time |
| **B. Remote session** | Call or video at a time | Astrology, muhurat, Vastu advice; pooja over video | Astrologer, Vastu consultant, Pandit | Time, no address, a way to call, cancellation close to the start |
| **C. Written result** | A document by a due date, no appointment | Horoscope, kundli matching, written muhurat | Astrologer | Birth details, due date, delivery of a file |

| Service | Pandit needed? | Way | Proposed time |
|---|---|---|---|
| Poojas, havan, sanskars at home, office or hall | Yes | A | **First version** |
| Muhurat consultation | Pandit or astrologer | B or C | Second step |
| Astrology consultation | No, an astrologer | B | Second step |
| Vastu consultation | No, a consultant | B, later A | Second step |
| Horoscope, kundli matching | No | C | Third step |
| Online pooja, also with a sankalp for absent people | Yes | B | Third step |
| Pooja in a named temple, pilgrimage rites | Yes, and consent of the place | A | Later, needs contracts with the place |
| Katha, bhajan, pravachan | Groups or speakers | A | Later, needs organisations |

Ways B and C use the same catalogue, providers and booking record, but other steps. The design keeps room for them; the first version builds only way A.

### 4.2 Pandit management **[P]**

| Topic | Proposal |
|---|---|
| Onboarding | An administrator creates the Pandit after a conversation **[D2]**. Self-registration later, as an application that an administrator decides |
| Profile | Display name, photograph, introduction, languages, traditions followed, years of experience, base city. Wording is approved by an administrator |
| Claims | Experience and qualifications are shown as **stated by the Pandit**, unless Dharma has checked them. No claims about results, healing or guaranteed effects. Caste is never asked **[D20]** |
| Verification | What was checked, by whom, when. **No copies of identity documents and no Aadhaar number are stored** in the first version **[D13]** |
| States | See §8.2 |
| Service area | PIN codes, as in Food. A Pandit without a service area is not offered |
| Working hours | Weekly hours, days off, and a pause between two bookings for travel |
| Price | One fixed price per pooja and Pandit **[D6]** |
| Several Pandits in one organisation | The data model allows it; no page in the first version **[D14]** |

### 4.3 Pooja catalogue **[P]**

- **Dharma owns the catalogue [D20].** An entry exists once: name, category, description, usual duration, usual number of Pandits, preparation, checklist of samagri. A Pandit *offers* an entry with an own price, duration and languages.
- **Categories** have one level in the first version (for example: new home, prosperity, festivals, life events, shanti). A second level can follow when there are enough entries; a column for it now would be unused.
- **Add-ons** (for example havan in addition, a longer katha) belong to the Pandit's offer and have a fixed price.
- **Several Pandits:** the entry states how many come. The booked Pandit leads and brings the others; the price includes them **[D10]**.
- **Changes** never alter existing bookings: a booking keeps copies of name, price, duration, add-ons and checklist.

**Samagri [D11].** Each offer says who brings it: the *customer* (with a checklist) or the *Pandit* (included, or as an add-on with a fixed price).

*Can the marketplace products be referenced?* Yes, as a **link** and not as part of the booking: a line of the checklist may name a product id, and the app opens the existing product page. The product is read through a small read-only contract in `Dharma.Shared`; a missing or hidden product simply shows no link. A combined purchase is not advisable now:

- A retail cart holds the products of **one shop** **[E]**; a checklist may need several shops.
- Retail orders have neither online payment nor cash on delivery yet **[E]**.
- Delivery before the ceremony cannot be promised: retail has no delivery date **[E]**.

### 4.4 Spiritual services

The second step needs: provider types besides Pandit, a way to call without publishing private numbers, and rules for the storage of birth details. Birth date, time and place are personal data, and those of children need special care (§12). Texts must not promise results; this is a legal and a reputational risk **[D20]**.

---

## 5. Customer journey **[P]**

1. **Home** → "Pooja & Pandit" in the switch, next to Pooja Samagri and Food **[D18]**. Browsing needs no sign-in **[D17]**.
2. **Find.** Two ways lead to the same result: choose a pooja and see Pandits who offer it, or look through Pandits. Filters: PIN code, language, date.
3. **Pooja page:** what happens, duration, who brings the samagri, preparation, "from ₹ …".
4. **Pandit page:** photograph, languages, tradition, experience, "Verified by Dharma" with an explanation of what was verified, offers with prices. No rating until real ones exist **[D16]**.
5. **Date and time.** The next 90 days; only free times are shown.
6. **Address,** add-ons and a short note. If the Pandit does not serve the PIN code, the app says so *before* a time is chosen; the PIN code from step 2 is used for this.
7. **Review:** date and time, place, price in full, how it is paid, cancellation rule, "The Pandit must accept your request by …".
8. **Send request.** The time is held. The result is "Request sent", not "Booking confirmed".
9. **Follow:** Orders → "Bookings". States in simple words, the history, the preparation list.
10. **After acceptance:** name and phone number of the Pandit **[D19]**; reschedule or cancel **[D8]**.
11. **After the ceremony:** completed, with a simple statement of the booking. A tax invoice is a separate question (§11.4).

Unhappy paths that need a designed screen: time taken by somebody else in the meantime, price changed, no answer from the Pandit, declined, cancelled by the Pandit (with help to find another one), no connection while sending. A repeated request with the same key must never create a second booking.

---

## 6. Pandit journey **[P]**

1. Dharma talks to the Pandit, verifies and creates the profile.
2. The Pandit signs in with the own phone number and a code. No password and no new role is needed **[E for the mechanism]**.
3. Home shows **requests to answer**, with the time left, and **today**.
4. A request shows: pooja, date, time, duration, area with PIN code, add-ons, note, amount. Name, phone number and exact address appear after acceptance **[D19]**.
5. Accept or decline with a reason.
6. Calendar with bookings; days off can be added. A day off that hits an accepted booking is refused with a list of the bookings.
7. After the ceremony: "Completed" and "Payment received".
8. Own profile, prices and hours: **prices, hours and days off** can be changed by the Pandit; name, photograph, languages, introduction and the list of offered poojas need an administrator.

### Where: app, portal or own app? **[D15]**

| Option | For | Against |
|---|---|---|
| **A. Pages for phones in the existing portal** | Sign-in, permissions, host and tests exist. No app store. Changes are available at once | Needs a browser. Messages by push are not possible there without extra work |
| B. Separate area in the customer app | Everybody has one app; push later | The app uses the customer host and its tokens; partner endpoints are on the other host with another audience. Partner code would be delivered to all customers, against the separation of hosts |
| C. Own app | Best experience, push | A second app to build, sign, publish and support |

**Recommendation: A for the first version.** An administrator can also enter an answer that a Pandit gives by phone, recorded as such. C becomes sensible when there are enough Pandits and a push channel; the endpoints would be the same.

---

## 7. Administration journey **[P]**

| Module | Content |
|---|---|
| **Pandits** (replaces the placeholder) | List with filters by state, city and missing items; create; profile; verification with checklist; activate, suspend, archive |
| **Pooja catalogue** | Categories and entries; draft, published, retired; preparation; checklist with optional product links |
| **Offers and prices** | Per Pandit. An administrator approves a new offer; price changes are visible in the audit history |
| **Bookings** (replaces the placeholder) | List and details. Work lists: *request about to expire*, *no outcome recorded*, *Pandit cancelled*, *open case* |
| **Assignment** | Replace the Pandit of a booking, only with the consent of the customer **[D9]** |
| **Cases** | A complaint or dispute with notes and result, attached to a booking. It does not change the state of the booking |
| **Reports** | Requests, acceptance rate, time to answer, cancellations by side, completed bookings, by period and area. Simple numbers from the tables, no analytics system |
| **History** | Events of the booking and the existing audit records |

---

## 8. Domain and database design **[P]**

### 8.1 Boundaries

| Module | Owns |
|---|---|
| Identity (exists) | Organisation, membership, account |
| **Pandit** (extended) | Provider, Pandit, verification, catalogue, offers, working hours, days off, service area |
| **Booking** (empty today) | Booking, reserved time, assignment, history, reschedule request, case |
| PoojaSamagri (unchanged) | Products. Read only through a contract, for the link |
| Payment, Notification | Later: adapters |

Booking gets what it needs from Pandit through a contract in `Dharma.Shared` (offer with price and duration, working hours, area, state), called **inside** the booking transaction. Pandit never reads bookings directly; the archive rule asks Booking through a second contract, as Food does it within its own module.

### 8.2 States of a Pandit

| From | Action | To | Condition |
|---|---|---|---|
| Draft | Submit for verification | PendingVerification | Profile, area, hours and one offer are complete |
| PendingVerification | Verify | Active | All required checks are recorded |
| PendingVerification | Send back | Draft | Reason |
| Active | Set inactive (Pandit or administrator) | Inactive | Accepted bookings stay valid |
| Inactive | Set active | Active | Verification still valid |
| Active, Inactive | Suspend (administrator) | Suspended | Reason. Open bookings appear in a work list |
| Suspended | Reinstate | Active | |
| all except Active | Archive | final | **Refused while any booking has not ended**, the same rule as accepted for Food |

Only `Active` is visible and can be booked.

### 8.3 Tables

All ids are UUIDs, all instants are UTC, all new amounts are `bigint` paise with `INR`. Changeable rows have a version. States are text with a `CHECK`.

| Table | Purpose and important rules |
|---|---|
| `service_providers` | One per organisation (`OrganizationId` is the key). Kind: `Individual` or `Organisation` |
| `pandits` (extended) | New columns: provider, state, tradition, base city and PIN code, time zone, pause between bookings, version, archive entry. Old rows have no provider and count as Draft **[D22]** |
| `pandit_languages` | Replaces the text column with separators, so that a filter can use an index |
| `pandit_service_areas` | Pandit and PIN code, unique; the check allows six digits, the first not 0 |
| `pandit_weekly_hours` | Day, from, until; local time of the Pandit |
| `pandit_time_off` | From, until (UTC); cancelled entries stay |
| `pandit_verifications` | Append-only: kind of check, result, administrator, time, expiry date if any. **No document number, no file** |
| `pooja_categories`, `poojas` | Catalogue with code, state, usual duration, way of delivery (`Visit`; later `Remote`, `Written`) |
| `pooja_samagri_items` | Name, amount, unit, required or not, optional product id without a foreign key across modules |
| `pandit_offers` | Pandit and pooja, unique; price, duration in steps of 15 minutes, samagri mode, number of Pandits, state |
| `pandit_offer_addons` | Name, price, extra minutes |
| `bookings` | Reference such as `POOJA-7K3MQ9XT2B`, customer, Pandit, offer, start, end, time zone, state, `AnswerBefore`, amounts, payment method and payment state, version, request key and fingerprint, unique per customer and key |
| `booking_details` | Append-only copy: names, duration, price, add-ons, checklist, terms that the customer accepted |
| `booking_places` | Append-only copy of address and contact. A new address is not possible by reschedule |
| `booking_assignments` | Append-only: which Pandit, from when, by whom, with whose consent. Allows several Pandits later |
| `booking_events` | Append-only history: from, to, who, when, reason, note |
| `booking_reschedules` | Proposed time, by whom, state; at most one open per booking |
| `booking_cases` | Complaint or dispute with state and result |
| **`pandit_reserved_quarters`** | **Primary key (`PanditId`, `StartsAtUtc`)**, booking id. One row for each quarter of an hour that is reserved, including the pause for travel |

New append-only tables must be added to `scripts/db/runtime-user-grants.sql` and to the guard in `DharmaDbContext`, as for Food.

### 8.4 No double booking

MySQL has no constraint against overlapping periods. Therefore two protections:

1. **Lock.** Every change of reserved time locks the row of the Pandit (`SELECT … FOR UPDATE`, `READ COMMITTED`), then checks working hours, days off and existing bookings.
2. **Database rule.** The reserved quarters are inserted in the same transaction. Two bookings for the same quarter violate the primary key. So the database refuses a double booking **even if the code has an error**.

A wedding of five hours with an hour of travel time needs 24 rows. When a request expires, is declined or cancelled, its rows are deleted in the same transaction as the change of state. An overdue request is ended by the next request for the same time as well, so the result does not depend on the worker.

*Alternatives:* fixed slots with one row per time (V1) are simple, but poojas have different lengths and the number of rows grows with each Pandit, service and day. Redis alone is no protection when it restarts. A lock without the database rule works, but has no second protection.

**Lock order:** organisation, provider, membership, user, Pandit, booking. The class of Food that checks the order knows only the food levels; Booking gets its own.

### 8.5 One request, one transaction

Read the key → lock the Pandit → end overdue requests → check state, offer, price that the customer saw, PIN code, notice period, hours, days off → insert booking, copies, quarters, event and message → commit. If the price changed, the answer is `409 booking_price_changed` with the new price; the customer decides. The client sends the *expected* amount only for this comparison; it is never used for calculation.

---

## 9. APIs and authorisation **[P]**

| Group | Host | Routes (examples) | Who |
|---|---|---|---|
| Catalogue | `Dharma.Api` | `GET /poojas`, `/poojas/{id}`, `/poojas/{id}/pandits?pin=&date=`, `/pandit-profiles/{id}`, `/pandit-profiles/{id}/offers/{offerId}/times?from=&to=` | Everybody **[D17]**, with request limits |
| Bookings | `Dharma.Api` | `POST /bookings/quote`, `POST /bookings`, `GET /bookings`, `/bookings/{id}`, `POST /bookings/{id}/cancel`, `/reschedule`, `/reschedule/answer` | `CustomerOnly`; only own bookings |
| Pandits' work | `Dharma.Admin.Api` | `/partner/pandit/requests`, `/bookings/{id}/accept`, `/decline`, `/cancel`, `/complete`, `/time-off`, `/hours`, `/offers/{id}/price` | New policy `PanditPartner`: active account and session. The service checks the membership on every call |
| Administration | `Dharma.Admin.Api` | `/admin/pandits/**`, `/admin/poojas/**`, `/admin/bookings/**` | `AdminOnly` |

Rules, all as in Food: one endpoint per step and none that sets a state; `If-Match` for changes and `Idempotency-Key` for a new booking; ProblemDetails with `code`; records of others answer `404`; lists have pages; identity comes only from the token.

**The existing endpoints under `/pandits` stay unchanged** until the new app screens replace them. Then they are removed with a separate approval **[D22]**. The new routes use another name, so the two never mix.

---

## 10. Booking lifecycle **[P] [D3]**

```text
requested ──accept──> confirmed ──complete──> completed
    │                     │
    ├─decline──> declined ├─cancel──────────> cancelled
    ├─too late─> expired  └─somebody absent─> not_held
    └─cancel───> cancelled
```

| From | Step | To | Who | Condition |
|---|---|---|---|---|
| – | Request | requested | Customer | §8.5 |
| requested | Accept | confirmed | Pandit; administrator on behalf of the Pandit | Before `AnswerBefore`; Pandit active |
| requested | Decline | declined | Pandit, administrator | Reason |
| requested | No answer | expired | System | `AnswerBefore` reached |
| requested | Cancel | cancelled | Customer, administrator | |
| confirmed | Cancel | cancelled | Customer, Pandit, administrator | Before the start; reason **[D8]** |
| confirmed | Complete | completed | Pandit, administrator | After the start |
| confirmed | Not held | not_held | Pandit, administrator | After the start; reason says who was absent **[D21]** |

- `completed`, `declined`, `expired`, `cancelled` and `not_held` are final. There is no way back.
- **"No outcome recorded"** is a work list, not a state: confirmed, and the planned end was more than 24 hours ago. The system never completes a booking by itself, because that would claim something nobody has seen.
- **Rescheduling** is a request beside the booking. The booking stays confirmed with its old time until the other side accepts; the new time is held meanwhile, and both are exchanged in one transaction. At most two per booking.
- **Replacing the Pandit [D9]** keeps the booking and its reference. The consent of the customer is recorded.
- **Online payment later:** a state `awaiting_payment` *between* acceptance and confirmation. The customer pays only for an accepted time, so a declined request needs no refund. This is a deliberate difference from Food, where payment comes first.

**Times [D4]:** answer within 12 hours; earliest booking 24 hours ahead; latest 90 days ahead. The 12 hours allow a request in the evening to be answered in the morning, and leave 12 hours if nobody answers.

---

## 11. Commercial and payment aspects

### 11.1 Price **[D6]**

A fixed price per Pandit and pooja, which includes dakshina, travel in the service area and the other Pandits. "From" prices that are negotiated later are the most frequent source of disputes and cannot be verified by the server. Prices per hour suit consultations, not poojas.

### 11.2 Payment **[D7]**

| Option | Assessment |
|---|---|
| **A. Customer pays the Pandit directly after the ceremony** (cash or UPI between them) | No provider, no refunds, no payout. Dharma cannot collect a commission from it and has no hold against late cancellations. **Recommended for the pilot** |
| B. Advance online, rest to the Pandit | Best protection against cancellations. Needs provider, refunds and payout. Recommended target after the pilot |
| C. Full payment online | Simple for the customer. Highest refund and payout volume |

In the pilot Dharma stores only *that* the Pandit reported the payment. No bank or UPI data is stored.

### 11.3 Commission, payout, cancellation, receipts

- **Commission:** none in the pilot; the pilot shows whether bookings work. Later a percentage with its own rule and date of validity, copied into each booking.
- **Payout:** only with online payment. Holding money for others is regulated; the comparison of providers for Food (`docs/architecture/36-payment-provider-comparison.md`) already asks who receives the money.
- **Cancellation charges:** none in the pilot, because they could not be collected. Repeated late cancellations are visible to administrators **[D8]**.
- **Refunds:** not needed for option A. The app must not promise any.
- **Receipt:** a booking statement without tax wording. The Pandit supplies the service.

### 11.4 Questions for a tax adviser

These are pointers from public sources, **not advice**:

- **GST of the Pandit:** services "by way of conduct of any religious ceremony" are exempt under entry 13 of Notification 12/2017. An advance ruling from Maharashtra of 2018 held that the exemption does **not** cover a booking platform, that such a platform is an e-commerce operator, and that GST is due on its commission ([ruling](https://www.patronaccounting.com/case-laws/aar/sadashiv-anajee-shete-no-gst-ara-32-2018-19-b-131-mumbai-dated-30-10-2018)). A ruling binds only the applicant. To confirm: rate, registration duty without a commission, and pooja over video.
- **Astrology and Vastu** are not obviously religious ceremonies, so the exemption may not apply. This is one more reason to separate them.
- **GST collected at source** (section 52) and the list of section 9(5): does either apply?
- **Income tax:** e-commerce operators deduct 0.1 % of the gross amount, since April 2026 under section 393 of the new Act ([overview of the department](https://www.incometaxindia.gov.in/documents/d/guest/tds-tcs-recent-reforms-provisions-pdf)). Secondary sources name an exemption for individuals up to ₹5 lakh a year with PAN. **To confirm: does the duty also apply when the customer pays the Pandit directly?** If yes, the pilot needs the PAN of each Pandit.

---

## 12. Security, privacy and operation **[P]**

| Topic | Rule |
|---|---|
| Contact data | The Pandit sees the area before acceptance; name, phone number and address from acceptance until 24 hours after the end **[D19]**. Food uses the same period |
| Meeting in private homes | The most serious operational risk. Verification, a visible name and photograph, a phone number of Dharma for problems, and a suspension that has effect at once |
| Identity documents | Checked by an administrator, **not stored**. UIDAI expects entities that check Aadhaar offline to register and follow rules ([FAQ](https://www.uidai.gov.in/ovse-faq)); without a registration Dharma should ask for another document. A later storage needs a private container, short links, an access log and a deletion period |
| Religious data | Which pooja somebody books tells something about their belief. It never appears in messages, logs or statistics together with a person |
| Gotra, names for the sankalp, birth details | Not asked in the first version; told to the Pandit in person |
| Notes | At most 300 characters. The app asks not to enter health or family matters |
| Data protection law | The main duties of the DPDP Act and Rules start in **May 2027**; sources name 12, 13 or 14 May ([overview](https://www.azbpartners.com/bank/indias-digital-personal-data-protection-act-phased-rollout-and-key-compliance-milestones/)). Consent, purpose, deletion and access must be part of the design from the start |
| Logs | No names, numbers, addresses, notes or PIN codes |
| Abuse | Limits per customer: at most 5 open requests, and 2 for one Pandit. Without them, one account could block a calendar with free requests |
| Retention | Undecided for all verticals. To be settled before go-live |

**Operation:** one worker in `Dharma.Api` that ends overdue requests; a health check; counts of overdue requests, missing outcomes and messages not sent. Until a message channel exists, **an administrator must call the Pandit about each request [D24]**. This is acceptable for a pilot with few Pandits, not for a public launch.

---

## 13. Risks and dependencies

### 13.1 Dependencies outside this vertical **[E]**

| Blocker | Effect here |
|---|---|
| No OTP provider outside Development and Test | Neither customers nor Pandits can sign in in Production |
| No message channel | Pandits do not learn of requests, customers do not learn of answers |
| No picture storage in Production | No photographs of Pandits |
| No hosting, backups, monitoring; pending migrations on Development | No operation |
| Legal texts, account deletion, app store entries | No public app |

The plan for these topics (Production Readiness) is paused in favour of this vertical. It has not been written yet.

### 13.2 Technical assumptions to check

| # | Assumption | Checked in |
|---|---|---|
| T1 | Rows per quarter of an hour stay fast with 90 days and hundreds of Pandits | Phase 5, measured with test data |
| T2 | Free times for a list of Pandits on one day can be read in one query | Phase 4 |
| T3 | The switch on Home has room for three entries on small phones and with large text | Phase 7 |
| T4 | Portal pages work well on the phones that Pandits use | Phase 6 |
| T5 | A Pandit's membership has no effect on food pages and food endpoints. The services were read and look safe; tests must prove it | Phase 1 |
| T6 | The columns added to `pandits` do not change the present endpoints | Phase 1 |

### 13.3 Risks

| Risk | Counter-measure |
|---|---|
| Pandits do not answer in time | Long answer period, calls, work list, measured acceptance rate |
| Customer and Pandit continue without Dharma | Accepted in the pilot; later value through reminders, support and protection |
| Quality or behaviour at the customer's home | Verification, cases, immediate suspension |
| High demand on a few festival days | Free times are exact; no promise of availability; measure |
| Different traditions and languages, wrong expectations | Tradition and language are visible before booking; checklist and duration are part of the booking |
| Damage to Food or Samagri | New modules, tables and routes; full regression in every phase |
| Scope grows with consultations and reports | Separate steps with separate approval **[D1]** |

---

## 14. Open business decisions

24 decisions with alternatives and recommendations are in the [decision register](PHASE-0-DECISION-REGISTER.md), with the phase that each one blocks. The five that shape everything else: **D1** scope, **D3** request or instant booking, **D5** calculated times, **D7** payment in the pilot, **D14** provider model.

---

## 15. First version and later

| First version (pilot) | Later |
|---|---|
| Poojas at the customer's address | Online consultations, written reports, online pooja, temples |
| Pandits entered and verified by administrators | Self-registration, document storage |
| Individual Pandits | Organisations with several Pandits and roles |
| Dharma's catalogue, one level of categories | Subcategories, packages, seasonal entries |
| Fixed price with add-ons | Offers, discounts, prices by area |
| Request and acceptance | Instant confirmation for reliable Pandits |
| Payment directly to the Pandit | Advance or full online payment, commission, payout, refunds |
| Checklist with product links | Ordering the samagri together with the booking |
| Cancel and reschedule without charges | Charges by notice period |
| Cases handled by administrators | Ratings and reviews with moderation |
| Portal pages for phones | App for Pandits, push messages, calendar export |
| Search by PIN code, language, date | Map, distance, recommendations |

---

## 16. Implementation phases

Eight phases to the pilot, each with its own approval, then separate extensions: [roadmap](PHASE-0-IMPLEMENTATION-ROADMAP.md).

---

## 17. Tests and acceptance criteria **[P]**

The existing conventions apply: rules as unit tests; database behaviour only on the isolated MySQL; architecture tests for boundaries; every new test must fail when the rule is removed.

| Level | Content |
|---|---|
| Rules | Every allowed step, **and every other combination of state, step and person is refused**; free times at midnight, day off, travel time, notice period |
| Database | Checks, unique keys and foreign keys; the second booking of a quarter is refused without any help of the code; append-only tables with the rights of the runtime user |
| Races | 20 customers request the same time: one succeeds. Accept against expiry, cancel against accept, two reschedules, day off against request, suspension against request |
| Repetition | The same key gives the same booking; the same key with other content is refused; connection lost after the commit |
| Access | Each endpoint for each kind of account; other people's records answer 404; a Pandit has no access to Food and the reverse |
| Privacy | Contact data before acceptance and 24 hours after the end; logs without personal data |
| App and portal | Each state, each error, small phones, large text, screen reader names |
| End to end | Browser, HTTP and Android emulator against the test servers: request → accept → complete, and all other ends |
| Regression | All suites for Samagri and Food in each phase |

**The pilot version is accepted when:**

1. An administrator can bring a Pandit from the first entry to "Active", and no unverified Pandit is visible anywhere.
2. A customer finds a Pandit for the own PIN code, requests a time and sees each change.
3. Two customers never get the same time, proven by a race test and by the database rule alone.
4. A request without answer ends in time and frees the time.
5. Price, duration and terms of a booking never change after the request.
6. Contact data is visible only in the approved period.
7. All suites for Samagri and Food are green, with unchanged assertions.
8. The vertical is hidden in Production until the product owner turns it on, in the app **and** on the server.
