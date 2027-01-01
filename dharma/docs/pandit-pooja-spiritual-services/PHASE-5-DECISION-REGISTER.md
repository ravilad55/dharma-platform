# Booking of Poojas (Phase 5): decision register

**Date:** 2027-01-01. **Status: decided.** The product owner approved the recommended option of all 13 questions on 2027-01-01. 4D was green and committed first (`9daa278`). The decisions are implemented and await review, see the [report](PHASE-5-IMPLEMENTATION-REPORT.md).
Base: [general register](PHASE-0-DECISION-REGISTER.md) (D numbers), [Phase 4](PHASE-4-DECISION-REGISTER.md) (N numbers). Effects: [technical design](PHASE-5-BOOKING-TECHNICAL-DESIGN.md).

**In section 2, the option marked "recommended" is the decision.** Section 3 makes the decisions exact where the code needs it. The other options are kept as a record.

## 1. Already decided

| Topic | Decided | Source |
|---|---|---|
| Place | Address of the customer | D1 |
| Price | Catalogue: base price and chosen charges, copied into the booking | D6, N1 |
| Payment | Customer pays the Pandit directly after the ceremony. Nothing about money is recorded except the agreed price | Order for 4D and 5 |
| Who performs | The system names the lead and the others. Administrators can exchange them | N3, N4 |
| Several Pandits | One cannot confirm for the others | D10 |
| Time window | 24 hours to 90 days ahead | D4 |
| Schedule against booking | A confirmed ceremony is never invalidated. Taking away a PIN code or Pooja leaves the booking, and administrators must see it | N7, 4A, 4B |
| Identity of Pandits | Customers do not see it in the pilot | N9, order for 4D and 5 |

## 2. Decisions

### B1. How does a booking become valid? (D3, D4)

| Option | Effect |
|---|---|
| **a) The customer sends a request. The time of all Pandits is held at once. Each has 12 hours to accept; the last acceptance confirms** (recommended) | Pandits also have commitments outside Dharma. Recommended since Phase 0, but never approved |
| b) As a), with 4 or 24 hours | 4: many requests expire at night. 24: customers wait long, and time is blocked |
| c) Confirmed at once | Simple for customers, but Pandits cannot refuse |

### B2. What happens if a Pandit declines?

| Option | Effect |
|---|---|
| **a) The system asks another suitable free Pandit. The deadline of the request stays the same. If nobody is left, the request ends** (recommended) | The customer chose no person, so nothing changes for them |
| b) The request ends | Customers must start again because of one refusal |

Without any answer, the whole request expires at the deadline, and all time is released.

### B3. May an administrator exchange a Pandit of a confirmed booking without asking the customer?

**Conflict:** D9 recommends the customer's consent. Your order allows the exchange and hides the Pandits from customers.

| Option | Effect |
|---|---|
| **a) Yes, if time, place and price stay the same. The new Pandit must have agreed by phone, which the administrator confirms and the history records. The booking stays confirmed** (recommended) | Nobody can consent to a person they do not know |
| b) Only with recorded consent | One more call each time |

### B4. A Pandit cannot come after accepting. What can they do? (D8, D9)

| Option | Effect |
|---|---|
| **a) Report it with a reason. The booking stays confirmed and appears in a list for administrators, who exchange the Pandit or cancel** (recommended) | No ceremony is lost because of one click |
| b) Cancel the booking directly | As D8 is worded: free for both sides |

### B5. Until when can customers cancel? (D8)

| Option | Effect |
|---|---|
| **a) Until the start, with a reason, free of charge** (recommended) | Charges cannot be collected without online payment |
| b) Only until 24 hours before | Protects Pandits, but people who cannot hold the ceremony simply will not cancel |

### B6. How does moving a booking work? (D8)

| Option | Effect |
|---|---|
| **a) The customer asks for a new free time, at most twice per booking. The new time is held in addition, and each Pandit has 12 hours. Until all accept, the old time stays valid; otherwise it remains** (recommended) | Nobody loses a confirmed time by asking |
| b) No moving in the pilot: cancel and book again | Less to build, but the old time is lost first |

Same Pandits only: if one of them is not free, that time is not offered for moving.

### B7. Which contact data does each side see, and when? (D19)

**Conflict:** D19 recommends that customers get the phone number of the Pandit. Your order hides their identity.

| Option | Effect |
|---|---|
| **a) Pandit: PIN code and city with the request; name, phone number, address and instructions from confirmation until 24 hours after the end. Customer: nothing about the Pandit** (recommended for Phase 5, as ordered) | **Consequence: customers do not know who stands at the door.** Must be decided again before real customers book (section 4) |
| b) As a), and the customer sees name and phone number of the lead from confirmation on | Practical and safer at the door. Changes N9 |

### B8. Who records how it ended? (D21)

| Option | Effect |
|---|---|
| **a) The lead or an administrator, after the planned end: "completed", or "not held" with who was absent. Objections of customers follow in Phase 6** (recommended) | As D21, without the cases |
| b) Automatically "completed" | Claims something nobody has seen |

### B9. How many requests can a customer have open? (new)

Each request blocks the time of real people, and it costs nothing.

| Option | Effect |
|---|---|
| **a) At most 3 waiting requests and 10 future bookings per customer** (recommended) | Enough for a family. **The numbers are my proposals** |
| b) No limit | One account could block all Pandits of an area |

### B10. Can a Pandit take a day off over a request that is still waiting? (new)

| Option | Effect |
|---|---|
| **a) No. The Pandit declines the request first; it is named in the answer** (recommended) | One rule for all held time, and no side effects |
| b) Yes, and the request is declined automatically | One step less, but a change of the calendar silently affects customers |

### B11. How does the system choose? (new)

| Option | Effect |
|---|---|
| **a) Whoever has the fewest ceremonies within 30 days around the date; if equal, whoever was asked longest ago. The first one leads** (recommended) | Fair and explainable |
| b) The most experienced first | The years are their own statement, and the same few would get everything |

### B12. Which administrators see names, phone numbers and addresses? (N6)

| Option | Effect |
|---|---|
| **a) Every administrator sees bookings without contact data. Contact data needs an additional right, and each access is recorded** (recommended) | Same pattern as the content approver; somebody must grant it |
| b) Every administrator, each access recorded | No new right |

### B13. Who orders what "Dharma supplies"? (N5)

**Recommended: a)** the customer orders separately in the shop, as today. The booking only copies the checklist.

## 3. Exact rules

From the approval, unless marked **(detail)**. Details are my reading and can be corrected in the review.

| No. | Rule |
|---|---|
| B1, B2 | One deadline per request: 12 hours after it was sent. It never starts again, whoever declines or is replaced |
| B2 (detail) | Somebody who declined or was replaced is not asked again for the same booking. The replacement takes over the role, also that of the lead |
| B3 | Stored with the exchange: old and new Pandit, reason, who confirmed the agreement of the new one, and when |
| B3 (detail) | An exchange ends an open move. The confirmed time stays, because only the same Pandits can move |
| B5 | Possible while the time of the server is before the start. At the exact moment of the start it is refused |
| B6 | Two requests to move per booking. Those that failed count as well |
| B6 (detail) | The deadline is 12 hours, but never later than the start of the confirmed ceremony. The new time needs 24 hours of notice, like a new booking |
| B7 | Contact data from confirmation until 24 hours after the planned end. They end at once for a Pandit who is replaced, and with a cancellation |
| B8 | Not before the planned end. Nothing is completed automatically |
| B9 | **Waiting:** state `requested` and deadline not passed. **Future:** waiting, or `confirmed` with a start that is still to come. At most 3 waiting and 10 future in total, so that a confirmation never exceeds the limit (detail) |
| B11 (detail) | Window: from 15 days before the start to 15 days after it, 30 days in all; the first moment counts, the last does not. Counted by the start of the ceremony |
| B11 (detail) | Counted: assignments that are `asked` or `accepted`, also of completed and not held ceremonies. Not counted: declined, replaced, released. After an exchange the ceremony counts for the new Pandit only |
| B11 (detail) | If equal: who was never asked, then who was asked longest ago, whatever the answer was, then the smaller id |
| B12 | A role of its own in the existing role model. Nobody receives it automatically. Each access is recorded, also a refused one |
| Confirmation (detail) | The last acceptance checks every Pandit again. One who no longer fits is replaced like one who declined, and the request keeps waiting. If the Pooja is no longer published, the request ends. A newer revision changes nothing: what the customer agreed to applies |

## 4. Gates before the pilot

None of these is resolved. **No real Pandits or customers before that.**

| Topic | Needed before |
|---|---|
| **B7:** identity of the Pandit towards customers, and safety at the door | Real bookings at home |
| How long contact data of finished bookings are kept (legal question A5). They get a table of their own, so that they can be deleted without the booking | Real customers |
| Identity check (A4), taxes (A1, A2), contracts (A3) | Real Pandits and customers |
| Who calls Pandits about new requests, also on weekends (D24). Phase 5 sends no messages | Pilot |
