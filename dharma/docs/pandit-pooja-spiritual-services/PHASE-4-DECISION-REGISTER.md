# Pandit availability (Phase 4): decision register

**Date:** 2026-12-31. **Status:** the product owner decided D4 (part), D5, D16, D17, N1 to N4 and N7 to N10 on 2026-12-31. **Section 0 holds the approved text and wins over the recommendations below.** The details in section 7 and four questions for step 4B were answered on the same day. N5 and N6 are open; Phase 4 does not need them.
Base: [general register](PHASE-0-DECISION-REGISTER.md), [plan for Phases 4 to 8](PHASE-4-8-TECHNICAL-DEPENDENCY-PLAN.md). Effects in detail: [technical design](PHASE-4-TECHNICAL-DESIGN.md).

## 0. Approved on 2026-12-31

| # | Approved |
|---|---|
| **D5** | Free times are calculated from the working schedules and the reservations. MySQL is the source of truth |
| **D16** | No customer ratings in the pilot |
| **D17** | The published catalogue and the permitted availability can be read without sign-in, with suitable request limits. Booking and everything that belongs to one customer needs a sign-in |
| **N1** | The catalogue sets the price, whichever suitable Pandit performs the service |
| **N2** | An authorised administrator records which Poojas a Pandit can perform. Changes are auditable |
| **N3** | **Changed, differs from the recommendation in section 3.** In the pilot the customer does not choose a Pandit. The system assigns the lead from the suitable verified Pandits (option b). Reason: with N9 there is no public identity to choose from. To be looked at again when the approval of public profiles is designed and approved |
| **N4** | The system proposes suitable, verified further Pandits. An administrator can exchange an assignment. **Holding time and reservations belong to Phase 5** |
| **D4** (part) | Bookings from 24 hours to 90 days ahead |
| **N7** | Pandits manage their own working hours, days off, unavailable periods and special availability. **They cannot silently invalidate confirmed bookings** |
| **N8** | 60 minutes at the start, adjustable per Pandit. It is the smallest gap between two consecutive services at a customer's place. An assumption for the pilot, not a lasting rule |
| **N9** | No public profiles in the pilot. Customers see dates and times only |
| **N10** | No holidays for all. Pandits manage their own holidays and festivals |

**Effect on the plan:** the tables and the function for reservations move from step 4B to Phase 5. Step 4B is the calculation only.

**Accepted for step 4A, also on 2026-12-31:**

| Question | Accepted |
|---|---|
| The five details in section 7 | All five |
| Other changes than a day off that touch a confirmed ceremony | **One rule for every change of a schedule:** it is not saved while a confirmed ceremony would lie outside the working time, and the answer names the times |
| Scope of 4A | Hours, days off, unavailable periods, special availability, time zone and the travel pause (one number, 0 to 240 minutes, administrators only). Service area and Poojas of a Pandit follow in 4B |
| Before the verification | A Pandit with a linked account can already prepare the schedule |
| Help by administrators | Administrators can edit for the Pandit. It is recorded as such |
| Limits | At most 6 periods per day. Exceptions from today up to 400 days ahead |
| Time zone | `Asia/Kolkata`. Only administrators can change it |

**Decided for step 4B, also on 2026-12-31:**

| Question | Decided |
|---|---|
| How many exceptions one Pandit can have at the same time | 60 days off and holidays together, 200 unavailable periods, 200 special hours. Only those count that are neither over nor cancelled. A further one is refused with a clear message, for Pandits and administrators alike |
| How often a Pandit can change the own schedule | 200 times per calendar day. A further change is refused until the next day. Administrators are not limited |
| Taking away a PIN code or a Pooja while a confirmed booking exists | Allowed. The booking stays, and no new times are offered. **Phase 5 must show such bookings to administrators** |
| Size of the lists | At most 200 PIN codes and 200 Poojas per Pandit |
| Which Poojas can be assigned | Every one that is not archived. Times exist only while it is published |
| Booking window | The calculation already applies 24 hours to 90 days ahead |
| Before the verification | Area and Poojas can be entered |

**Implemented in step 4D (2027-01-01), accepted:** D17 for catalogue and free times. The limits are accepted: per minute 120 catalogue and 60 availability requests, per hour 3,000 days and 30 different PIN codes. They are settings. Details: [report](PHASE-4D-IMPLEMENTATION-REPORT.md), section 3.

## 1. Overview

The recommendations as they were before the decision.

| # | In short | Recommendation | Blocks Phase 4? |
|---|---|---|---|
| **D5** | Where free times come from | Calculated, reserved in MySQL | **Yes** |
| **D16** | Ratings | None in the pilot | **Yes** (small) |
| **D17** | Looking without sign-in | Yes, with request limits | **Yes** |
| **N1** | Same price for every Pandit | Yes | **Yes** |
| **N2** | Who enters what a Pandit can perform | An administrator | **Yes** |
| **N3** | Customer chooses the Pandit or only the time | The lead Pandit | **Yes** |
| **N4** | Who finds further Pandits | Verified Pandits of Dharma, proposed by the system, exchanged by an administrator | **Yes.** The plan said Phase 5, see section 4 |
| **D4** (part) | Earliest and latest booking | 24 hours, 90 days | **Yes.** The register said Phase 5 |
| **N7** | What a Pandit may change alone | Hours and days off | **Yes**, new |
| **N8** | Pause for travel | 60 minutes, adjustable per Pandit | **Yes**, new |
| **N9** | Does Phase 4 show Pandits to customers? | No, only times | **Yes**, new |
| **N10** | Holidays for all Pandits | No | **Yes**, new |
| **N5** | Separate order for samagri | Yes | No, Phase 5 |
| **N6** | Which administrators see customer data | A separate right | No, Phase 6 |

**How to answer:** "All recommendations accepted" is sufficient. For exceptions, name the number and the option, for example "N8: 90 minutes".

## 2. D5, D16, D17

Questions and options are quoted from the general register, sections 1 and 5.

### D5. "Where do free times come from?"

| Option in the register | Assessment |
|---|---|
| **a) "Calculated from working hours; the time of the Pandit is reserved in MySQL."** (recommended) | Fits Poojas of any length and several Pandits. One system and one transaction. Tried out, see the design, section 6 |
| b) "Ready-made slots with a Redis lock (V1)" | The existing slots belong to a Pandit and one service, so one Pandit can be sold twice for the same hour. A lock in Redis can expire while the booking is still being saved |

- **Why it matters:** it is the base of every table in this phase. **It replaces the approved V1 rule**, so it needs your explicit yes.
- **Database:** new tables; `booking_slots` stays untouched. **API:** new endpoints; the old one keeps its answers. **Portal:** pages for hours and exceptions. **App:** later uses the new endpoints.
- **Later phases:** the booking of Phase 5 reserves through the same tables.

### D16. "Ratings?"

| Option in the register | Assessment |
|---|---|
| **a) "None in the pilot; the old invented numbers are never shown."** (recommended) | Honest and needs nobody to moderate |
| b) "From the first completed booking" | Needs reviews, moderation and an owner; not possible before Phase 5 |

- **Why it matters:** the table `pandits` still has columns for a rating, filled with invented numbers for the old test entries.
- **Database, portal:** nothing. **API:** no answer of the new endpoints has a rating, and a test enforces it. **App:** the stars disappear with the old screens in Phase 7.
- **Later phases:** ratings are extension E4 of the roadmap.

### D17. "May people look at Pandits without signing in?"

| Option in the register | Assessment |
|---|---|
| **a) "Yes, with request limits (approved for V1; Samagri and Food do it)."** (recommended) | People see whether Dharma serves their area before they register |
| b) "No (as the present Pandit endpoints)" | Simpler protection, but a hurdle at the first step |

- **Why it matters:** anybody on the internet could ask. With few Pandits in an area, times without a name still show when *somebody* is busy. The answers therefore never say how many Pandits are free or why a time is missing.
- **Database, portal:** nothing.
- **API:** a request limit for the new endpoints. **With a), the three catalogue endpoints of Phase 3 should open too;** they ask for a sign-in today. This only widens access, but it changes accepted behaviour, so it is part of this decision.
- **App:** the sign-in moves to the moment of the request.
- **Later phases:** booking itself always needs a sign-in.

## 3. N1 to N3

Questions quoted from the plan, section 9.

### N1. "Does the price of the catalogue hold for every Pandit?"

| Option | Assessment |
|---|---|
| **a) Yes** (recommended) | It is what the approved D6 says: "one base price per pooja, set in the catalogue" |
| b) A price per Pandit | Reflects experience, but contradicts D6 as approved, needs an approval of prices and a "from" price in every list |

- **Why it matters:** the link between Pandit and Pooja either says only "can perform" or also carries a price.
- **Database:** a) no price in the link; b) price with versions. **API and app:** a) unchanged. **Portal:** b) needs a page for prices.
- **Later phases:** Phase 5 copies the price into the booking. Changing from a) to b) later is possible without loss.

### N2. "Who enters which Poojas a Pandit can perform?"

| Option | Assessment |
|---|---|
| **a) An administrator, after the conversation of the verification** (recommended) | Fits D2 and D13. Dharma stands behind the statement |
| b) The Pandit proposes, an administrator confirms | Better with many Pandits; needs a second approval step |
| c) The Pandit alone | Nobody has checked the claim |

- **Why it matters:** nothing connects a Pandit with a Pooja today.
- **Database:** one table, with room for b). **API and portal:** administrators change it, the Pandit reads it. **App:** nothing.
- **Later phases:** Phase 5 refuses a Pandit without this link.

### N3. "Does the customer choose the Pandit, or only the time?"

| Option | Assessment |
|---|---|
| **a) The customer chooses the lead Pandit** (recommended) | Creates trust; families often want the same Pandit again. Times are those of this Pandit |
| b) Only the time; Dharma assigns somebody | More free times, simple for the customer; the person stays unknown until later |
| c) Both ways | Most comfortable, but two journeys to build and test |

- **Why it matters:** it decides whether times are calculated for one Pandit or for all.
- **Database:** nothing. **API:** the calculation supports both, so the choice stays open technically. **Portal:** nothing. **App:** a) needs a list of Pandits with approved profiles (N9).
- **Later phases:** decides what a booking request of Phase 5 contains.

## 4. N4. "Who finds the other Pandits of a larger Pooja?"

The plan put this before Phase 5. **It is needed now:** a time may be offered only if enough Pandits are free, and that depends on who counts.

| Option | Assessment |
|---|---|
| **a) Verified Pandits of Dharma. The system proposes free ones and holds their time with the request; an administrator may exchange them; each one accepts** (recommended) | What is offered can be kept |
| b) As a), but an administrator looks for them after the request | The text of the plan. Between request and assignment the others may be taken, so an offered time could fail |
| c) The lead brings people from outside | No verification, no reservation and nobody who accepts for them. **Does not fit the approved D10:** "One Pandit cannot confirm for several" |

- **Database:** a) one reservation per Pandit, all in one transaction. **API:** a time needs as many free Pandits as the Pooja requires. **Portal:** exchange of a Pandit, in Phase 6. **App:** the customer sees "performed by 3 Pandits".
- **For the pilot:** publish mainly Poojas for one Pandit until enough Pandits exist. With fewer Pandits than required, no time is ever offered.
- **Later phases:** states of the assignments are built in Phase 5.

## 5. Further prerequisites found in the preflight

### D4, part. "Earliest booking same day, 24 or 48 hours ahead; latest 30, 90 or 180 days"

| Option | Assessment |
|---|---|
| **a) 24 hours and 90 days** (recommendation of the register) | Leaves time to answer; covers most ceremonies |
| b) 48 hours | Calmer for Pandits, loses short-notice requests |
| c) 180 days | Better for weddings, but plans of Pandits that far ahead are uncertain |

- Both are **settings of the server for all Pandits**, not columns. Changing them needs no migration.
- The third part of D4, the time to answer (12 hours), stays with Phase 5.

### N7. What may a Pandit change without an administrator?

| Option | Assessment |
|---|---|
| **a) Working hours, days off, unavailable and special times. Everything else only administrators** (recommended) | The Pandit knows the own calendar best. As proposed in the discovery report, section 6 |
| b) Nothing | Every day off needs a call to Dharma |
| c) Also service area and travel pause | More freedom, but a wrong area directly changes where Dharma promises to come |

- **API and portal:** a) gives the first page on which a Pandit can change something. It takes effect at once and is recorded. Administrators can do the same on behalf of the Pandit.
- **Later phases:** a day off on a reserved time is refused.

### N8. How long is the pause for travel between two ceremonies?

| Option | Assessment |
|---|---|
| **a) 60 minutes for everybody at the start, adjustable per Pandit from 0 to 240** (recommended) | Simple, and corrected where needed. **60 is my proposal; I have no data about distances** |
| b) One fixed value for all | Wrong for large cities or villages |
| c) Calculated from the distance | Needs a map service, which costs money |

- **Database:** one number per Pandit. Existing reservations keep the pause that they were made with.

### N9. Does Phase 4 already show Pandits to customers?

Your order asks for availability, not for profiles. The approved D20 demands that no profile text reaches customers without approval, and profiles have no approval step yet.

| Option | Assessment |
|---|---|
| **a) No. Customers get dates and times only. The approval of profiles and the list of Pandits become a small separate step before Phase 7** (recommended) | Phase 4 stays as ordered. Nothing unapproved can appear |
| b) Yes, with approval of profiles inside Phase 4 | Phase 4 grows by tables, pages and a second approval |

- **In both cases** the profiles use the right `CONTENT_APPROVER` and the pattern of Phase 3. No second approval system and no new role.
- **Later phases:** with N3 a), the step must be finished before customers can choose a Pandit, so before Phase 7.

### N10. Are there holidays that apply to all Pandits?

| Option | Assessment |
|---|---|
| **a) No. Each Pandit enters the own holidays** (recommended) | Festivals are when many Poojas are wanted. A general list would close the best days |
| b) A list by Dharma that blocks all Pandits | Only useful if Dharma itself does not work on some days |

- **Database:** a) no table. b) can be added later.

## 6. N5 and N6, not needed for Phase 4

| # | Question in the plan | Options | Recommendation | Effect |
|---|---|---|---|---|
| **N5** | "'Dharma supplies': does the customer order separately in the shop?" | a) Yes, with links from the checklist. b) One combined order | **a** for the pilot: a retail cart holds one shop and has no delivery date | None on Phase 4. Phase 5 and 7: texts and links only |
| **N6** | "Which administrators see customer data of bookings?" | a) A separate right. b) Every administrator | **a**, as for content approval: names, addresses and phone numbers need few readers | None on Phase 4: reservations contain no customer data. Phase 6: one more role and policy |

## 7. Technical details, accepted on 2026-12-31

The first half of point 1 and point 5 concern the calculation and were built in 4B.

1. Start times are offered every 30 minutes. Hours are entered in steps of 15.
2. Special hours are added to the weekly hours. Unavailable time always wins.
3. A day off that touches a reserved ceremony is refused and names the time; nothing is cancelled automatically.
4. Pandits and administrators choose a kind of absence, but there is no text field. Reasons can be private, for example an illness.
5. When a Pandit is no longer verified or active, no new times are offered. Existing reservations stay.

## 8. Already decided

| Decision | State |
|---|---|
| Content approver (D20) | **The product owner is the designated approver.** Confirmed with the order for Phase 4. How the right is given: [preflight report](PHASE-4-PREFLIGHT-REPORT.md), section 5 |
| Phase 3 with its five details | Accepted on 2026-12-31 as they work now |
| D10, D13, D14, D22 | Approved earlier; the design follows them |

**Still open outside Phase 4:** A4 (legal advice on recording an identity check). No real Pandit should be entered before it is answered. D23 (area, number of Pandits and Poojas) would help to choose sensible test sizes.
