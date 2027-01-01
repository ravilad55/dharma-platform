# Pandits, Pooja Booking and Spiritual Services: decision register

**Date:** 2026-12-30. **Updated:** 2026-12-31. **D1, D2, D6, D10, D11, D13, D14, D20 and D22 are approved (section 9). All others are open.** For the open ones, the column "Recommendation" is a proposal, not an approved rule. Reasons: [discovery report](PHASE-0-DISCOVERY-REPORT.md). Phases: [roadmap](PHASE-0-IMPLEMENTATION-ROADMAP.md).

"Before phase" names the phase that must not start without the decision.

## 1. Decisions that shape everything

| # | Question | Alternatives | Recommendation and reason | Before phase |
|---|---|---|---|---|
| **D1** | What is in the first version? | a) Poojas at the customer's address only. b) Also online consultations. c) Everything, including written reports | **a.** The other two have other providers, steps and tax questions. The design keeps room for them; consultations follow as a separate step | 1 |
| **D3** | How does a booking become valid? | a) Request; the time is held; the Pandit accepts. b) Instant confirmation. c) Payment confirms (V1 design) | **a.** Pandits also have commitments outside Dharma, and a wrong confirmation is worse than a wait. b) can follow for reliable Pandits. **Replaces the approved V1 rule** | 5 |
| **D5** | Where do free times come from? | a) Calculated from working hours; the time of the Pandit is reserved in MySQL. b) Ready-made slots with a Redis lock (V1) | **a.** The existing slots allow double booking across services. **Replaces the approved V1 rule** | 4 |
| **D7** | How is the pilot paid? | a) Customer pays the Pandit directly after the ceremony; Dharma takes no commission and no fee. b) Advance online. c) Full payment online | **a** for the pilot, then **b.** Neither a payment provider nor refunds exist. Needs answers A1 and A2 | 5 |
| **D14** | How is a Pandit represented? | a) Each Pandit belongs to a provider, which is an organisation with members; an individual is an organisation with one member. b) A Pandit is linked directly to an account; organisations later. c) A role `PANDIT` | **a.** Same model as approved for V1 and used by Food. Organisations with several Pandits can follow without a rebuild. The owner of the membership is the only role for now | 1 |

## 2. Pandits

| # | Question | Alternatives | Recommendation and reason | Before phase |
|---|---|---|---|---|
| **D2** | Who creates Pandits? | a) Only administrators. b) Self-registration with approval | **a.** Few Pandits in the pilot, and each one must be spoken to anyway | 1 |
| **D13** | What does "Verified by Dharma" mean? | a) Identity seen, phone number confirmed, personal conversation, one reference; the result is recorded, **no copies and no Aadhaar number**. b) Copies are stored. c) Also a police verification | **a** for the pilot. No safe storage for documents exists. c) is a question of trust and cost; I recommend to discuss it before a public launch. Needs answer A4 | 1 |
| **D15** | Which tool do Pandits use? | a) Pages for phones in the portal. b) An area in the customer app. c) An own app | **a.** Sign-in and permissions exist. c) later | 6 |
| **D20** | Who writes the catalogue and the profiles? | a) Dharma owns pooja entries and approves profile texts; experience is marked as stated by the Pandit; no promises of results; caste is never asked. b) Pandits write freely | **a.** Comparable entries, and fewer legal and reputational risks. The texts need somebody with ritual knowledge: **please name a person** | 2 (profiles), 3 (catalogue) |
| **D22** | What happens to the existing Pandit tables, endpoints and invented data? | a) `pandits` is extended; services and slots are replaced by new tables; the old endpoints stay until the new app screens exist and are then removed. b) Everything new beside the old. c) Continue with the old tables | **a.** The old parts were never in Production. Removal needs a separate approval | 1 |

## 3. Booking rules

| # | Question | Alternatives | Recommendation and reason | Before phase |
|---|---|---|---|---|
| **D4** | Time limits? | Answer in 4, 12 or 24 hours; earliest booking same day, 24 or 48 hours ahead; latest 30, 90 or 180 days | **12 hours, 24 hours, 90 days.** Weddings may need more than 90 days; the value is a setting | 5 |
| **D8** | Cancelling and rescheduling? | a) Free for both sides until the start, always with a reason; at most two reschedules, which the other side must accept. b) Charges by notice period | **a** for the pilot: charges cannot be collected without online payment. b) together with online payment | 5 |
| **D9** | A Pandit cancels after acceptance. Who helps? | a) An administrator offers a replacement; it counts only with the customer's consent and never costs more. b) The customer must start again | **a.** The ceremony often cannot be moved | 5 |
| **D10** | Poojas with several Pandits? | a) The booked Pandit leads and brings the others; price included. b) Dharma assigns each one | **a.** The tables allow b) later | 3 |
| **D12** | Which places? | a) Customer's address: home, office or hall. b) Also temples | **a.** A temple must agree to it, which needs contracts | 5 |
| **D21** | Who says how it ended? | a) The Pandit or an administrator records "completed" or "not held, X was absent"; the customer can object for 7 days, which opens a case. b) Both must confirm. c) Automatic completion | **a.** b) leaves many bookings open; c) claims something nobody has seen | 5 |

## 4. Catalogue, price and samagri

| # | Question | Alternatives | Recommendation and reason | Before phase |
|---|---|---|---|---|
| **D6** | Who sets the price? | a) The Pandit, one fixed price per pooja, including dakshina, travel and other Pandits; add-ons with fixed prices. b) Dharma sets one price for all. c) "From" price, agreed later | **a.** c) leads to disputes. b) is simple for customers, but ignores differences between Pandits | 3 |
| **D11** | Who provides the samagri? | a) Customer with a checklist, or the Pandit; the checklist may link to products of the shop. b) Dharma sells it together with the booking | **a.** A retail cart holds one shop only, has no delivery date and no payment yet | 3 |

## 5. What customers see

| # | Question | Alternatives | Recommendation and reason | Before phase |
|---|---|---|---|---|
| **D16** | Ratings? | a) None in the pilot; the old invented numbers are never shown. b) From the first completed booking | **a.** Reviews need moderation and an owner. "New on Dharma" is honest | 4 |
| **D17** | May people look at Pandits without signing in? | a) Yes, with request limits (approved for V1; Samagri and Food do it). b) No (as the present Pandit endpoints) | **a.** Sign-in only for the booking | 4 |
| **D18** | Where in the app? | a) Third entry in the switch on Home, and "Bookings" in the switch on Orders. b) A sixth tab. c) A card on Home | **a.** The five tabs were approved. The layout with three entries must be tested on small phones | 7 |
| **D19** | When are contact data visible? | a) Pandit: area first; name, phone number and address from acceptance until 24 hours after the end. Customer: phone number of the Pandit in the same period. b) Never, calls only through Dharma | **a.** b) needs a paid telephone service. Same period as approved for Food | 5 |

## 6. Pilot

| # | Question | Recommendation | Before phase |
|---|---|---|---|
| **D23** | Which area, how many Pandits, which poojas? | One city or a part of it, 5 to 10 Pandits, 8 to 12 poojas. **I have no market data; please decide** | 8; useful before 3 |
| **D24** | How do Pandits learn of requests until a message channel exists? | An administrator calls about each request, with a work list in the portal. **Not sufficient for a public launch.** Please name who does this, also on weekends | 8 |

## 7. Questions for professional advice

None of these can be decided from the code. Please ask a qualified person and record the answer in writing.

| # | Question | Adviser | Needed for |
|---|---|---|---|
| **A1** | GST: is the Pandit's service exempt? Which duties does Dharma have without a commission, and which with one? Registration, rate, collection at source? | Tax adviser | Go-live of the pilot |
| **A2** | Income tax: must Dharma deduct tax if the customer pays the Pandit directly? Is the PAN needed? | Tax adviser | Go-live of the pilot; may add a field in phase 1 |
| **A3** | Contract with Pandits, terms for customers, liability in private homes, cancellation, complaints and the duties of marketplaces | Lawyer | Go-live of the pilot |
| **A4** | Verification of identity: which documents, what may be recorded, rules for Aadhaar | Lawyer for data protection | Phase 2 |
| **A5** | Data protection: consent, deletion, birth details, children, data about religion | Lawyer for data protection | Go-live; birth details before consultations |
| **A6** | Astrology and Vastu: tax treatment and permitted advertising | Tax adviser, lawyer | Consultations |
| **A7** | Money of others: advance, commission and payout | Payment provider, lawyer | Online payment |

## 8. How to answer

"All recommendations accepted" is sufficient for D1 to D22. For exceptions, name the number and the alternative, for example "D4: 24 hours to answer". D20, D23 and D24 also need a name or a number from you.

For Phase 1 alone, these are sufficient: **D1, D2, D13, D14, D22.**

| Decision | Date | Result |
|---|---|---|
| D1, D2, D13, D14, D22 | 2026-12-30 | Approved with the order for Phase 1, as in section 9 |
| D6, D10, D11, D20 | 2026-12-31 | Approved with the order for Phase 3, as in section 9. **The approved text differs from the recommendation in sections 2 to 4** |
| All other D decisions | – | Open |
| A1 to A7 | – | Open |

## 9. Approved decisions

| Decision | Approved |
|---|---|
| **D1** | V1 is pooja services at the customer's address. Astrology, Vastu, horoscopes and online or other consultations come later |
| **D2** | Only administrators create Pandit profiles. No public registration. Accounts and memberships only through authorised administrator actions |
| **D13** | A verification records status, administrator, time, checks performed and the audit history. No Aadhaar numbers and no copies of identity documents. It is not presented as a government certificate or legal accreditation |
| **D14** | Provider with membership, as in Food. V1 has individual Pandits; organisations stay possible, but are not managed yet |
| **D6** | Fixed prices: one base price per pooja, set in the catalogue, and optional charges that are configured and shown. The customer sees the whole price before booking. The server decides; whole paise, INR. Tax is for the adviser (A1) |
| **D10** | Each pooja has a required number of Pandits, at least 1. One Pandit cannot confirm for several. Assignment and availability come later |
| **D11** | Three arrangements: the customer brings everything, Dharma supplies through the existing shop, or the Pandit brings it. A checklist with quantity, supplier, required or optional, and an optional link to a product. Shop and catalogue stay separate; availability is checked later |
| **D20** | A designated Dharma administrator owns, writes and approves the content of profiles and catalogue. Pandits cannot publish. Not every administrator is an approver. Every step is recorded; drafts and rejected content never reach customers |
| **D22** | Existing parts are extended or replaced step by step. Nothing is deleted destructively and no existing API contract changes silently. Removing old tables or endpoints needs a separate approval. Test data is not taken for real Pandits |

Details that Phase 1 had to fill in. The order for Phase 2 (2026-12-31) approved them, the fourth in a changed form:

1. All four checks named in D13 a) are required for "verified".
2. An administrator whose account is or was linked to a Pandit cannot decide about its verification.
3. A Pandit has at most one active account, and an account at most one Pandit.
4. **Changed:** an active account can be replaced in one step, and the verification stays. Linking an account to a verified Pandit without one still needs a revoked verification.
5. The reason codes for rejecting, revoking and deactivating ([API design](PHASE-1-API-DESIGN.md), section 4). "Other" always needs a note.

The same order also approved the protection against creating a Pandit twice.

Phase 2 was accepted with the order for Phase 3 (2026-12-31).

Phase 3 was accepted on 2026-12-31. Its details were confirmed as they work now. Reasons: [report on Phase 3](PHASE-3-IMPLEMENTATION-REPORT.md), section 9.

1. The approver is an administrator with the additional role `CONTENT_APPROVER`. An approver may approve own content; the history names both people.
2. All additional charges are optional. What every customer pays belongs in the base price.
3. Categories have no approval step; only an approver can change them.
4. A single checklist item may have another supplier than the general arrangement.
5. A linked product that is not on sale does not prevent publishing. Customers see the item without the link.

**Phase 4:** D5, D16, D17, the booking window of D4, N1 to N4 and N7 to N10 were decided on 2026-12-31. The approved texts, with a changed N3, are in section 0 of the [decision register for Phase 4](PHASE-4-DECISION-REGISTER.md). N1 to N6 come from the [plan for Phases 4 to 8](PHASE-4-8-TECHNICAL-DEPENDENCY-PLAN.md), section 9.

**Phase 4A** (schedules, backend only) was accepted on 2026-12-31, see the [report](PHASE-4A-IMPLEMENTATION-REPORT.md). **Phase 4B** (area, Poojas and calculation of free times, backend only) is functionally accepted and committed (`b900716`), see the [report](PHASE-4B-IMPLEMENTATION-REPORT.md). **Phase 4C** (pages in the portal) is accepted and committed (`3aba762`, local), see the [report](PHASE-4C-IMPLEMENTATION-REPORT.md). **Phase 4D** (catalogue and free times for everybody) is accepted and committed (local), see the [report](PHASE-4D-IMPLEMENTATION-REPORT.md).

**Phase 5** is decided; its code is not part of Phase 4. D3, D8, D9, D19 and D21 among others were answered with the questions B1 to B13 in the [decision register for Phase 5](PHASE-5-DECISION-REGISTER.md).

**Content approver (D20):** the product owner is the designated approver, confirmed on 2026-12-31. The role is not granted yet, see the [preflight report](PHASE-4-PREFLIGHT-REPORT.md), section 5.

**Still open:** A4 (legal advice on recording an identity check). No real Pandit should be entered before A4 is answered. The approval of profile texts is built in the phase that first shows Pandits to customers.
