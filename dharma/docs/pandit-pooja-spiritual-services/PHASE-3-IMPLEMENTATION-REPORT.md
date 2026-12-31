# Pooja catalogue and samagri (Phase 3): implementation report

**Date:** 2026-12-31. **Status:** implemented and tested, uncommitted, **accepted on 2026-12-31**. Nothing of Phases 4 to 8 was started.
Details: [API design](PHASE-3-API-DESIGN.md), [database design](PHASE-3-DATABASE-DESIGN.md), [test report](PHASE-3-TEST-REPORT.md), [plan for Phases 4 to 8](PHASE-4-8-TECHNICAL-DEPENDENCY-PLAN.md), [decision register](PHASE-0-DECISION-REGISTER.md).

## 1. Summary

Administrators can now write Poojas with price, optional charges, number of Pandits and a samagri checklist. A designated approver approves and publishes them. Customers can read only published versions, through three new endpoints. A change of a published Pooja is a new version that needs its own approval; until then customers keep the old one.

- The catalogue is **empty**. No category and no Pooja was inserted.
- The customer endpoints are **off** outside Development and Test.
- The mobile app was not changed. There is no booking, availability, choice of a Pandit or payment.
- No stop condition of the order occurred.

## 2. What was reused

| Existing part | Used for |
|---|---|
| Module `Pandit` with its transaction runner, locks, versions and refusals | Every change of the catalogue |
| Audit in the same transaction | All actions, also refused ones |
| Roles, page and endpoints for granting them | `CONTENT_APPROVER` |
| Check for contact data and numbers of identity documents | All texts of the catalogue |
| Portal: dialogs, tables, sections, account names, amounts in rupees, search of shop products | New pages |

Nothing of Food or of retail orders is used. The catalogue asks the shop through one small read-only interface, which returns name, shop and whether customers can see a product, but no price or stock. The code of the shop was not changed.

## 3. Pages for administrators

| Page | Content |
|---|---|
| `/poojas` | List, search, filters for category and status, pages. Filters are kept in the address |
| `/poojas/new`, `/poojas/{id}/edit` | Service, price with optional charges, samagri checklist with order and product search |
| `/poojas/{id}` | Working version and released version side by side, customer preview, steps, all versions, history |
| `/pooja-categories` | List; for approvers also create, edit, activate, deactivate |

- The preview shows exactly the fields that customers receive. Internal facts are outside of it.
- If there is a published version, the page names what differs in the new one.
- The page warns about an inactive category and about linked products that are not on sale.
- Every step needs a confirmation. An outdated change is not sent again; in the form, the typed text stays on the screen.
- Buttons for decisions appear only for approvers. The server checks this independently.

## 4. Approval

```text
draft ──submit──► pending approval ──approve──► approved ──publish──► released (never changes again)
  ▲                    │      │                    │
  │◄────withdraw───────┘      └──reject──► rejected ──edit──► draft
  │◄────withdraw (approval is lost)────────────────┘

published ⇄ unpublished ──► archived (final). A published Pooja must be unpublished before it is archived.
```

| Step | Who |
|---|---|
| Write, submit, withdraw, start a new version | Every administrator |
| Approve, reject (with internal reason), publish, unpublish, archive; change categories | Administrators with `CONTENT_APPROVER` |

**Permission (D20).** `CONTENT_APPROVER` is a role in addition to `ADMIN` and gives nothing alone. Nobody has it after the migration. **First step:** one administrator grants it to another on the page "Roles & permissions". Nobody can grant it to themselves, so at least two administrators are needed.

**Profiles of Pandits (D20).** Only administrators write them, as since Phase 2, and customers do not see them. Their approval is built in the phase that first shows Pandits. It must exist before a profile is shown.

## 5. Price and Pandits

- One base price per Pooja for all required Pandits together, in whole paise and INR.
- Additional charges are optional extras with name, description and amount. What every customer must pay belongs in the base price, so nobody finds a mandatory cost later.
- The server never takes an amount from a customer; there is no customer endpoint that accepts one.
- **Tax:** the catalogue says nothing about tax. Whether prices include GST, and whether GST applies at all, is a question for the tax adviser (A1). No assumption was built in.
- `requiredPandits` is at least 1. Nothing assigns or reserves a Pandit. The effects on Phases 4 and 5 are in the [plan](PHASE-4-8-TECHNICAL-DEPENDENCY-PLAN.md), sections 3 and 4.

## 6. Samagri

- Each Pooja has one of the three arrangements of D11, and each item says who supplies it.
- An item can link to a product of the shop. Only the reference is stored. Name, price and stock stay in the shop.
- Customers get the link only while the shop shows the product. Otherwise they see the item without it.
- Nothing is ordered or reserved, and no cart is touched. Availability must be checked again when a customer orders.

## 7. Security and audit

| Area | Result |
|---|---|
| Access | Policy on each endpoint. Tests call them as every kind of account and without sign-in |
| Audit actions | `pooja.*` and `pooja.category.*` for each change. Edits record the names of the changed fields, the states and the prices, but no texts and no notes |
| History | `pooja_events` with administrator, time and note. Can only be added to |
| Customers | Separate types for their answers. No drafts, notes, administrators or versions |
| Released content | The program refuses every later change |
| Publishing | Names the version that was looked at. An outdated approval is refused |

## 8. Limitations

1. **No pictures.** The only storage for pictures is on the disk of a server and not suitable for Production.
2. A draft can only be saved when all required fields are filled in. Leaving the form without saving loses the text.
3. Two Poojas may have the same name.
4. After a lost answer while creating, the administrator must look in the list. A second attempt would create a second draft.
5. Audit records are still not shown in the portal; the history of the Pooja is.
6. The rule when customers see a product exists twice, in the shop and in the new interface, because the shop was not to be changed. A test compares both.
7. An administrator who loses `ADMIN` keeps `CONTENT_APPROVER` without effect. If `ADMIN` is granted again, the approval right is back.
8. Whether samagri brought by the Pandit is included in the price is not a field; it must be written in the description.
9. The customer catalogue needs a sign-in, as the old Pandit catalogue. D17 is open.

## 9. Confirmed decisions

The order left these open. The product owner confirmed the present behaviour on 2026-12-31. It is the first column; each can be changed later.

| # | Present behaviour | Alternative |
|---|---|---|
| 1 | An approver may approve own content ("owns, writes and approves"). The history names both people | Require a second person. Then at least two approvers are needed |
| 2 | All charges are optional | Also mandatory charges, which then must be shown in every price |
| 3 | Categories have no approval step; only approvers change them | Drafts for categories too |
| 4 | An item may have another supplier than the general arrangement | Force the same supplier |
| 5 | A linked product that is not on sale does not prevent publishing | Refuse to publish |

Questions N1 to N6 for the next phases are in the [plan](PHASE-4-8-TECHNICAL-DEPENDENCY-PLAN.md), section 9.

## 10. Before Phase 4

| Needed | Why |
|---|---|
| Acceptance of Phase 3 and section 9 | Base of availability |
| **D5, D16, D17** and **N1 to N3** | Calculated times, ratings, sign-in, price per Pandit, who performs what |
| Name of the content approver | Real entries |

## 11. Files

| Area | New | Changed |
|---|---|---|
| Domain, application | `PoojaCatalogue`, `PoojaContracts`, `PoojaSearch`, `PoojaInput`, `PoojaStore`, `PoojaAdministrationService`; `RetailProducts` in `Dharma.Shared` | `PanditProviderStore`, `PanditProviderContracts`, `PanditInput` (shared parts only) |
| Infrastructure | `PoojaCatalogueModel`, `EfPoojaStore`, `EfPoojaCatalogue`, `EfRetailProductReferences`, migration `AddPoojaCatalogue` | `EfPanditTransactions`, `DharmaDbContext`, `DependencyInjection`, snapshot |
| Identity | – | `IdentityExtensions`, `RoleManagement` (one more role) |
| Admin API | `AdminPoojasController`, `AdminPoojaCategoriesController`, `PoojaModels` | `AdminAuthorization`, `PanditEndpoint` |
| Customer API | `PoojasController` | – |
| Scripts | – | `runtime-user-grants.sql` |
| Portal | `src/features/poojas` | Routes, navigation, roles, page for roles, error texts |
| Tests | See the [test report](PHASE-3-TEST-REPORT.md) | |

The Pandit pages of Phase 2 were not changed. No package was added.
