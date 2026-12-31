# Pooja catalogue and samagri (Phase 3): database design

**Date:** 2026-12-31. **Migration:** `20261231082716_AddPoojaCatalogue`, the 31st. Applied only to disposable databases on the isolated test server.
Related: [implementation report](PHASE-3-IMPLEMENTATION-REPORT.md), [API design](PHASE-3-API-DESIGN.md).

## 1. Tables

```text
pooja_categories ◄── pooja_revisions ──► poojas ◄── pooja_events
                        ▲        ▲
              pooja_charges   pooja_samagri_items ──► products (existing, reference only)
```

| Table | Content | Important columns |
|---|---|---|
| `pooja_categories` | Categories | `Name` (unique), `Description`, `DisplayOrder`, `IsActive`, `Version` |
| `poojas` | What stays the same for all versions of the content | `Publication`, `LiveRevisionNumber`, `LastRevisionNumber`, `Version` |
| `pooja_revisions` | One version of the content | `PoojaId`, `Number`, `Status`, `CategoryId`, texts, `DurationMinutes`, `RequiredPandits`, `Languages`, `BasePriceMinor`, `Currency`, `SamagriArrangement`, `DisplayOrder` |
| `pooja_charges` | Optional charges of a revision | `Position`, `Name`, `Description`, `AmountMinor` |
| `pooja_samagri_items` | Checklist of a revision | `Position`, `Name`, `Description`, `Quantity` decimal(10,3), `Unit`, `IsMandatory`, `SuppliedBy`, `ProductId` |
| `pooja_events` | Every step, append-only | `PoojaVersion`, `RevisionNumber`, `Step`, `Note`, `ActorUserId`, `AtUtc` |

Identifiers are UUIDs, times are UTC, amounts are whole paise in `bigint`. There is no floating-point column.

## 2. Why revisions

The order asked whether changes to published content need versions. They do, for two reasons:

1. A change of a published Pooja must wait for approval while customers still see the approved content. Both have to exist at the same time.
2. A later booking must refer to exactly what the customer saw.

Rules:

- Revisions are numbered from 1. At most one revision after the released one is being worked on.
- **A released revision never changes.** The program refuses it before saving, and no revision is ever deleted.
- Publishing moves `LiveRevisionNumber` forward in one transaction, so customers never see a mixture.

**For Phase 5:** a booking stores the id of the released revision and its own copy of name, price, chosen charges and checklist. Details are in the [plan for Phases 4 to 8](PHASE-4-8-TECHNICAL-DEPENDENCY-PLAN.md).

## 3. What the database itself guarantees

| Rule | Means |
|---|---|
| Category name unique; one revision per number; one position per revision; one step per version | Unique indexes |
| Known states only; price, charge, duration, Pandits and display order within their limits; currency INR | Check constraints |
| Live and last number at most one apart; "never published" exactly if there is no live revision, except when archived | Check constraints |
| A unit needs a quantity; a rejection needs a note | Check constraints |
| A category with a Pooja, a Pooja with revisions and a linked product cannot be deleted | Foreign keys with RESTRICT |

The database does not check whether a released revision is unchanged; a trigger would be needed. The guard is in the program, and tests cover it.

## 4. Reference to the shop

`pooja_samagri_items.ProductId` points to `products`. Nothing else connects the two:

- No price, stock or product name is copied.
- The code of the shop does not know this table, and no retail table was changed.
- One effect reaches the shop: a product that a checklist names cannot be deleted from the database. The shop deactivates products and has no function to delete them, so nothing changes in practice.

## 5. Indexes

| Index | Used for |
|---|---|
| `pooja_categories (IsActive, DisplayOrder)` | List of categories |
| `poojas (Publication, UpdatedAtUtc)` | Published Poojas; list of administrators |
| `pooja_revisions (PoojaId, Number)` unique | The visible revision; history |
| `pooja_revisions (CategoryId, DisplayOrder)` | Filter by category |
| `(RevisionId, Position)` unique, for charges and items | Lists in order |

The search looks for text inside names and short descriptions, which no index supports. This is sufficient for a catalogue with some hundred entries.

## 6. Migration

- Only `CREATE TABLE` and `CREATE INDEX`. A test checks that no existing table is touched. The 30 earlier migrations are unchanged.
- Inserts no data: no categories and no Poojas.
- Taking it back is refused as soon as there is a category or a Pooja.
- `pooja_events` is append-only: guard in the program, and only INSERT and SELECT for the runtime user in `scripts/db/runtime-user-grants.sql`.
- **Order for each environment:** migration, then the grants script, then the program. None of this was done in Development or Production; it needs a separate order.
