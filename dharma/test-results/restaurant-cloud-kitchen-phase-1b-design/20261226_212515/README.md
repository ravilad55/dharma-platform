# Restaurants and Cloud Kitchens: Phase 1B database design (revision 2)

26 December 2026. **Design only: nothing is implemented, and no database was contacted.** Revision 2 contains your ten approved decisions and seven corrections. It replaces the first version completely.

> **Update after this revision (26 December 2026):** the six decisions of §13 are approved. Items 1 and 7 are done: item 7 (migration protection) is accepted, item 1 (domain rules) awaits review. Item 8 is still not authorised. Step 1 needs three additions to the tables of §9.3 and §9.4; they are listed in `docs/architecture/29-restaurant-domain.md` §11 and await approval together with item 8. The text below is unchanged. **27 December 2026:** items 1 and 8 are built; step 2 awaits review: `docs/architecture/29-restaurant-domain.md` §12.

> **Update of 27 December 2026:** the role `RESTAURANT`, planned here for Phase 1C, was dropped. Partners sign in through an active membership and need no role.

**What changed**

| Correction | Result |
|---|---|
| 1. Status | Business approval exists only in `food_businesses`. An outlet is `Draft`, `Active` or `Deactivated` |
| 2. Rejection | `Rejected` is a status of its own with reason, time and administrator. Archiving is separate and leaves it untouched |
| 3. Licence | An outlet needs a verified, unexpired licence. After expiry it takes no new orders, by itself |
| 4. Pause | The pause has its own version and ETag. Every change now has a version check |
| 5. Hours | A period belongs to the local day on which it begins. Overlaps and closures are defined exactly |
| 6. Owners | Every change of members locks the organisation. The owner count is checked before the commit |
| 7. Migrations | APIs never migrate. One command with a named and verified target does |

**Phase 1A must be adapted for this** (§13, item 1). It is accepted code, so it needs your explicit approval. I did not touch it.

**Contents:** 1 Decisions · 2 Migration inventory · 3 Migration safety · 4 Rollout · 5 Lifecycles · 6 Rejection and archive · 7 Licence and order eligibility · 8 Opening hours and closures · 9 ER diagram and tables · 10 Concurrency and locks · 11 Members and tenant isolation · 12 Audit and risks · 13 Awaiting approval · 14 Verification

---

## 1. Final decision matrix

| # | Approved decision | Where in the design |
|---|---|---|
| 1 | Business approval only in `food_businesses`, outlet kind in `food_outlets` | §5, §9.3, §9.4 |
| 2 | One role per user and business | Unique `(OrganizationId, UserId)`, §9.2 |
| 3 | Several owners, always at least one active | §10.3 |
| 4 | Rejection and archive are distinguishable | §6 |
| 5 | Administrators add members in the MVP | §11.1 |
| 6 | Opening hours and closures are part of Phase 1B | §8, §9.6 |
| 7 | Role `RESTAURANT` comes in Phase 1C | §11.1. Phase 1B changes nothing in sign-in |
| 8 | A valid FSSAI licence is required for orders | §7 |
| 9 | Six pending migrations only by the staged rollout; **no access to Development now** | §4 |
| 10 | Migrations run only by an explicit command | §3 |

---

## 2. Migration inventory

Source: the files in `backend/src/Dharma.Infrastructure/Persistence/Migrations/` and the documents. **The real state of Development is unverified:** the last recorded check was on 16 December.

### 2.1 All 20 migrations, in order

EF applies them by their timestamp, one line without branches.

| # | Migration | Content | Development (records) | Going back |
|---|---|---|---|---|
| 1 | `20260910110046_InitialFoundation` | Outbox, inbox | Applied | Drops tables and data |
| 2 | `20260910150149_IdentityFoundation` | Users, OTP, sessions, tokens | Applied | Drops tables and data |
| 3 | `20260910200000_IdentityCustomerAndAudit` | Roles, profiles, sign-in audit | Applied | Drops tables and data. Hand-written, the only one without a designer file |
| 4 | `20260914060320_AddPoojaSamagriCatalog` | Shops, categories, products | Applied | Drops tables and data |
| 5 | `20260914083949_AddShoppingCart` | Carts | Applied | Drops tables and data |
| 6 | `20260914182002_AddOrderPersistence` | Orders and three child tables | Applied | Drops tables and data |
| 7 | `20260914184510_AddCustomerAddresses` | Addresses | Applied | Drops the table and data |
| 8 | `20260914192252_AddOrderIdempotency` | Checkout keys | Applied | Drops the table and data |
| 9 | `20260915085227_AddCustomerOrderHistoryIndex` | One index | Applied | Without loss |
| 10 | `20260924165458_AddPanditDiscovery` | Pandits, services | Applied | Drops tables and data |
| 11 | `20261016133614_AddBookingSlots` | Slots | Applied | Drops the table and data |
| 12 | `20261214085603_AddAdminAuditEvents` | Admin audit | Applied | Drops the audit trail |
| 13 | `20261214094716_AddProductApprovalStatus` | Product column | Applied | Loses the approval status |
| 14 | `20261214144613_AddShopOperatingModel` | Shop columns, seed shop, check | Applied | Refused while another shop has no owner; loses profile data |
| 15 | `20261216070847_AddInventoryItemsAndMovements` | Stock and its ledger | **Pending** | **No guard:** drops the ledger |
| 16 | `20261216144726_AddInventoryStockCounts` | Stock counts | **Pending** | **No guard:** drops the counts |
| 17 | `20261218195916_AddOrderActions` | `orders.Version`, recorded actions | **Pending** | Refused once an action is recorded |
| 18 | `20261219050736_AddInventoryReservations` | Reservations, deadline, computed column; the history's foreign key becomes `RESTRICT` | **Pending** | Refused once order stock history exists |
| 19 | `20261221114921_AddDeliverOrderAction` | One check constraint | **Pending** | Refused once a delivery is recorded |
| 20 | `20261222053057_AddAdminPasswordCredentials` | Administrator passwords | **Pending** | **No guard:** drops the credentials |

### 2.2 Dependencies of the pending ones

- 16 needs the ledger of 15. 18 needs 15, 17, orders and order items. 19 changes the check that 18 created. 20 needs only `users`.
- None can be skipped or reordered.
- 17, 18 and 19 change `orders`, `order_items`, `order_status_history` or their own tables. **15, 16 and 20 create new tables**; 16 also adds a key to the ledger.
- 18 refuses to start if reserved stock exists that no reservation explains. In a database without 15 that cannot be the case.
- The Phase 1B migration comes after 20 and needs only `users`.

### 2.3 Findings

| # | Finding | Consequence |
|---|---|---|
| F1 | `Dharma.Api` applies **every** pending migration when it starts in Development, without a backup or question. The Admin API never migrates | One accidental start changes the database. **Design: §3.2, not built yet** |
| F2 | The design-time factory of EF uses the Development database when `CONNECTIONSTRINGS__DEFAULT` is not set | `dotnet ef database update`, typed without thinking, changes Development. **Design: §3.4, not built yet** |
| F3 | The current code reads columns and tables of the pending migrations, for example `orders.Version` and the administrator passwords | Against the recorded schema, order functions and the password sign-in would fail |
| F4 | MySQL commits every schema statement at once. EF 8 has no lock against two migrations at the same time | A failed migration cannot be rolled back, only restored. Exactly one process may migrate |
| F5 | The Development account comes from the MySQL container's settings, which normally give it all rights on its database | The grants procedure refuses such an account. Protection of the ledgers cannot be shown with it |
| F6 | Document 23 gives runtime users full data rights on all tables; the later grants script does not | Document 23 is outdated here and should be corrected before a deployment |
| F7 | The grants script limits its list of append-only tables to 255 characters; 171 are used | Phase 1B needs no entry. The food order phase will have to enlarge it, together with its tests |

### 2.4 Runtime grants

`scripts/db/runtime-user-grants.sql` gives the runtime account `SELECT` on the database and data rights table by table:

- **Append-only (no `UPDATE`, no `DELETE`):** eight tables, among them `admin_audit_events`, the stock ledger, reservations and checkout keys.
- **Read-only:** the migration history. **Everything else:** read and write, never `DROP` or `ALTER`.
- **After every migration the procedure must be called again.** Otherwise the application can read a new table but not write to it.
- By the records it has run only on the isolated test server.

---

## 3. Migration safety

> **Built on 2026-12-26** after a separate authorisation: `test-results/migration-safety-protection/`. Differences from this design are listed there.

### 3.1 Rules

1. **No API applies migrations,** in any environment, also not in Development.
2. **One command applies them:** `dharma-migrate`, a separate program. Document 23 already plans this name for deployments.
3. **The target must be named and proven.** Nothing is guessed and nothing is read from the settings of an API.
4. **The EF tools never reach Development or Production.**

### 3.2 The APIs

| Today | Proposed |
|---|---|
| `Dharma.Api` calls `MigrateAndSeedDevelopmentDatabaseAsync` at start | The call and the method are removed |
| Development data is seeded at start | Becomes `dharma-migrate seed`, allowed only for the targets `isolated-test` and `development` |
| Missing migrations show up as errors in single requests | Both APIs read the migration history once at start, read-only. If a migration is missing, `/health/ready` reports unhealthy and the log names the command. In Development the API stops with this message |

### 3.3 The command

```
dharma-migrate status --target <name> --database <name>
dharma-migrate script --from <migration> --to <migration> --output <file>
dharma-migrate apply  --target <name> --database <name> --server-uuid <uuid>
                      --from <migration> --to <migration> --script-sha256 <hash>
```

- **Targets:** `isolated-test`, `development`, `production`. There is no default.
- **The connection string** comes only from the variable `DHARMA_MIGRATION_CONNECTION`. `appsettings` files and `ConnectionStrings__Default` are deliberately ignored: the APIs use them, so an old value could still be set.
- **`script` needs no database.** Its output is what you review.

Before the first change, `apply` checks everything below. One failure ends it with an exit code other than 0 and **no change**:

| Check | Refuses |
|---|---|
| All arguments and the variable are present | A missing target |
| Host, port and database of the connection match the target's profile | `isolated-test` means exactly `127.0.0.1:3307` and a `dharma_it_*` database |
| The database name in the connection equals `--database` | Typing errors |
| The server's `@@server_uuid` equals `--server-uuid` | A different server at the same address. Stage B already checked this by hand |
| The last applied migration equals `--from` | An unexpected state, also a database that somebody migrated already |
| `--to` is named; "latest" does not exist | Migrations that were added in the meantime |
| The generated SQL has the reviewed hash | A build that differs from the reviewed one |
| A MySQL lock `GET_LOCK` for this database is free | Two migrations at the same time; EF 8 has no protection of its own |

- **Accounts:** the command uses the migration account. The runtime account has no right to change the schema, so an API could not migrate even by mistake.
- **Going back** is possible only for `isolated-test`. Elsewhere the way back is the backup or a new migration.
- **After `apply`** the command reminds the operator of the grants script. It does not run it, because that needs another account.

### 3.4 EF design-time tools

`DharmaDbContextFactory` loses its built-in connection string:

| Call | Behaviour |
|---|---|
| `dotnet ef migrations add … -- --offline` | Works without any connection string |
| `dotnet ef database update` without a target | Stops with an explanation |
| With `DHARMA_DESIGNTIME_CONNECTION` | Accepted only for `127.0.0.1:3307` and `dharma_it_*`. Anything else is refused |

The migration program becomes the startup project of the tools, so that no API settings are involved.

### 3.5 Proposed tests

| # | Test | Proves |
|---|---|---|
| M1 | Start each API in `Development`, `Test` and `Production` settings against an **empty** isolated database | No table exists afterwards |
| M2 | Start each API against a database that is **one migration behind** | History, table definitions and rows are identical before and after; the readiness check reports the missing migration |
| M3 | The same with an account that has no schema rights | The start does not even attempt a schema change |
| M4 | Architecture test: `Migrate`, `MigrateAsync`, `EnsureCreated` and `IMigrator` occur only in the migration program and in tests; no API refers to the program | Nobody adds it back later |
| M5 | Architecture test: no connection string in the design-time factory | No silent default |
| M6 | `apply` with each check of §3.3 violated, one at a time | Exit code not 0, database unchanged |
| M7 | Two `apply` calls at the same time | Exactly one runs |
| M8 | Factory without a target, with port 3306, with another database name | Refused; `--offline` works |
| M9 | Correct `apply` on an isolated database, then once more | The first succeeds, the second is refused because of `--from` |

"Production settings" in M1 means the environment name with test values on the isolated server, never a production system.

---

## 4. Rollout of the six pending migrations

**No access to Development is authorised now.** This is the order for later; every step marked **[approval]** needs a separate one.

| Step | Content | Stops if |
|---|---|---|
| 0 | Build and accept the migration safety of §3 **[approval]** | A test of §3.5 fails |
| A | Read-only check of Development **[approval]**: history, rows per table, orders by status, grants, `@@server_uuid`. Both APIs stay stopped until step E | The history is not exactly migrations 1 to 14 |
| B | Backup outside the repository with a SHA-256 file **[approval]**; password from an option file | The dump is incomplete |
| C | Rehearsal on the isolated server | Any difference, see below |
| D | Development **[approval]**: new backup, step A again, `apply` with the reviewed hash, same comparison as in C | Any check fails |
| E | Follow-up work, then start both APIs | An API reports a missing migration |

**Step C, rehearsal:**

1. Restore the dump into `dharma_it_devcopy_<time>`. This also proves that the backup can be restored. Leave the older copy of 16 December alone.
2. `dharma-migrate script` from migration 14 to 20. **You review the file;** its hash is recorded.
3. Apply it. Then compare: 20 migrations, no row lost, existing rows unchanged except new columns, no orphaned foreign keys, no pending model change.
4. Back to 14 and forward again, before new data exists.
5. Interrupt a run on a second copy and restore it.
6. Create a throwaway runtime account, load the current grants script and run its three checks (doc 28-C §9.4).
7. Start both APIs in the Test environment against the copy: catalogue, cart, orders, password sign-in.
8. Delete the copies after your acceptance, because they contain personal data.

**Step E, follow-up from the inventory design:** opening stock for every product to be sold; cancel old `Pending` orders without a reservation; `inventory-reconciliation.sql` must return nothing; set the administrator password with `admin-credentials`.

**If something fails**

| Situation | Way back |
|---|---|
| Error during the migration | Stop. Restore the backup into an empty database. Do not repair by hand or run it again |
| Wrong result, no new data yet | Restore the backup |
| Found after use | Correct with a new migration. Going back is refused by three of the six migrations and loses data in the other three |

---

## 5. Lifecycles

### 5.1 Business: the only source of the approval

```mermaid
stateDiagram-v2
    [*] --> PendingApproval : application created
    PendingApproval --> Approved : approve
    PendingApproval --> Rejected : reject, with reason
    Approved --> Suspended : suspend
    Suspended --> Approved : reinstate
    note right of Rejected
        Final. A new attempt is a new application.
    end note
```

| From | Action | To | Actor | Conditions |
|---|---|---|---|---|
| – | Create | `PendingApproval` | Administrator | First owner in the same transaction |
| `PendingApproval` | Approve | `Approved` | Administrator | At least one active owner |
| `PendingApproval` | Reject | `Rejected` | Administrator | Reason code required |
| `Approved` | Suspend | `Suspended` | Administrator | |
| `Suspended` | Reinstate | `Approved` | Administrator | |

Everything else is refused with `business_status_conflict`. An application that only needs corrections stays `PendingApproval`; it is not rejected.

### 5.2 Outlet: only its operation

```mermaid
stateDiagram-v2
    [*] --> Draft : outlet created
    Draft --> Active : activate
    Active --> Deactivated : deactivate
    Deactivated --> Active : activate again
```

| From | Action | To | Actor | Conditions |
|---|---|---|---|---|
| – | Create | `Draft` | Administrator | Business is `PendingApproval` or `Approved`, not archived |
| `Draft` | Activate | `Active` | Administrator | See below |
| `Active` | Deactivate | `Deactivated` | Administrator | None, always possible |
| `Deactivated` | Activate | `Active` | Administrator | See below |

**Conditions of every activation, also a repeated one:** business `Approved`; licence verified and not expired; at least one service; opening hours exist; not archived.

- `Draft` means "being set up, never open". It says nothing about an approval.
- **Two different questions, no duplicate:** "May this company trade here?" is answered by the business. "Is this outlet in operation?" is answered by the outlet. The review of the licence is a fact about the document (§7), not a second approval status.
- A suspension does not change outlets. After a reinstatement, active outlets continue.
- Owners, managers and kitchen staff change no status. They pause and resume.

### 5.3 Compared with Phase 1A

| Phase 1A today | New |
|---|---|
| Business without rejection | `Rejected` and the action `Reject` |
| Outlet `PendingApproval`, `Approved` | Both become `Draft` |
| Outlet action `Approve` | Removed; the check happens at `Activate` |
| Reason `outlet_not_approved` | Removed. `Draft` and `Deactivated` give `outlet_inactive` |
| No licence rule | New rule, and the reasons `licence_missing` and `licence_expired` |

No interface uses these codes yet, so the change breaks nothing.

---

## 6. Rejection and archive

**Two separate facts:** the status says how the application ended. The archive says that administrators have put the record away.

| | Rejected | Archived |
|---|---|---|
| Stored as | `Status = 'Rejected'` | `ArchivedAtUtc` is set; **the status stays as it is** |
| Additional data | Time, administrator, reason code, optional note | Time, administrator, reason code |
| Applies to | Applications that were refused | Rejected or withdrawn applications, closed businesses, unused outlets |
| Who | Administrator | Administrator |
| Reversible | No | No |

- A rejected and later archived business shows **both**: `Rejected` with its reason and time, and the time of the archive.
- A withdrawn application is archived from `PendingApproval` with the reason `withdrawn`. It never looks like a rejection.
- **Reason codes,** proposal. Rejection: `not_vegetarian`, `licence_invalid`, `documents_incomplete`, `duplicate_application`, `not_eligible`, `other` (then the note is required). Archive: `withdrawn`, `rejected`, `business_closed`, `other`.
- The note is internal and visible to administrators only. The partner sees the reason code.

**When is archiving allowed?**

| Record | Allowed | Refused |
|---|---|---|
| Business | `PendingApproval`, `Rejected`, `Suspended`, after all its outlets are archived | `Approved`: suspend it first |
| Outlet | `Draft`, `Deactivated` | `Active`: deactivate it first |

**How the rejection is protected**

1. The rejection columns are written only by the transition to `Rejected`, and no transition leads away from it.
2. A check constraint demands: status `Rejected` exactly if time, administrator and reason are present. Archiving therefore cannot remove them.
3. The audit trail records `food.business.reject` and `food.business.archive` as two entries. It is append-only, also for the runtime account.

**Limit:** a constraint cannot stop somebody from replacing one valid reason with another by direct SQL. The audit trail would still show the original.

---

## 7. FSSAI licence and order eligibility

### 7.1 Data on the outlet

| Group | Columns | Meaning |
|---|---|---|
| **Verified licence** | Number, expiry date, verified at, verified by | The only licence that counts for orders |
| **Submitted licence** | Number, expiry date, submitted at, submitted by | Waits for review. Has no effect on orders |
| **Last refused review** | Time, reason code | Shown to the partner until the next submission |

A licence belongs to the outlet because it applies to a place. Several brands in one kitchen may enter the same number. **The history of all licences is in the audit trail**, not in a table of its own.

### 7.2 Review and renewal

```mermaid
stateDiagram-v2
    [*] --> None
    None --> Submitted : submit
    Submitted --> Verified : administrator accepts
    Submitted --> Refused : administrator refuses, with reason
    Refused --> Submitted : submit again
    Verified --> RenewalSubmitted : submit renewal
    RenewalSubmitted --> Verified : administrator accepts
    RenewalSubmitted --> RenewalRefused : administrator refuses
    RenewalRefused --> RenewalSubmitted : submit again
    note right of RenewalSubmitted
        The verified licence keeps its effect
        until its own expiry date.
    end note
```

1. **Submit:** number and expiry date. In Phase 1B an administrator enters them. Later the owner may do it (§13, item 3). A new submission replaces the waiting one.
2. **Review:** only an administrator. They compare number, name, address and date with the official register. This is manual; no interface to the register is planned.
3. **Accept:** refused with `licence_expired` if the date has already passed. Otherwise the submitted licence replaces the verified one in one transaction.
4. **Refuse:** the submission is cleared, and the reason is stored. A licence that is still valid is not affected.

### 7.3 Expiry

- **Rule:** the licence is valid through the whole expiry date, in the time zone of the outlet. Formally: *local date of the instant ≤ expiry date*.
- The check runs at every order decision. **No nightly job is needed,** so none can fail.
- An expired outlet stays `Active`, but every new order is refused with `licence_expired`. This applies whatever the status of business and outlet is.
- **Orders are possible again as soon as a valid renewal is accepted.** Nobody has to activate the outlet again. All other conditions still apply, for example a pause.
- Orders that were accepted before the expiry may be completed.
- Administrators get a list of licences that expire soon. Notifications come later.

### 7.4 The complete order decision

The first reason that applies is returned. Lasting obstacles come first:

| Order | Condition for "yes" | Reason otherwise |
|---|---|---|
| 1 | Business is `Approved` | `business_suspended`; for `PendingApproval` and `Rejected` `business_not_approved` |
| 2 | Outlet is `Active` | `outlet_inactive` |
| 3 | A verified licence exists | `licence_missing` |
| 4 | It has not expired | `licence_expired` |
| 5 | Services and hours are configured | `outlet_not_configured` |
| 6 | The fulfilment type is offered | `fulfilment_not_offered` |
| 7 | No closure | `temporarily_closed` |
| 8 | Within the opening hours | `outside_opening_hours` |
| 9 | Not paused | `outlet_paused` |

### 7.5 Domain and database agree

| Rule | Domain | Database |
|---|---|---|
| Number, date, time and administrator belong together | One value object | Check: all four or none |
| The number has 14 digits | The value object | Check with a regular expression |
| No activation without a verified licence | Transition rule | Check: every status except `Draft` needs the four values |
| **Not expired** | At activation, review and every order decision | **Not possible:** a MySQL check may not use the current date |

The last line is the only difference. It is harmless, because the domain never relies on the database for it. A test pins it: an `Active` outlet with an expired licence is a valid row, and the decision refuses the order.

---

## 8. Opening hours and closures

### 8.1 Weekly periods

- **`DayOfWeek` is the local day of the outlet on which the period begins.** 0 is Sunday and 6 is Saturday, as in .NET. MySQL's own `DAYOFWEEK()` counts differently and is not used.
- A period includes its opening time and excludes its closing time.
- **Overnight:** if the closing time is not later than the opening time, the period ends on the next day. "Friday 18:00–02:00" is one row with the day Friday. It is open on Saturday at 01:00 and closed on Friday at 01:00.
- `00:00–00:00` is the whole day. Other equal times are refused.
- Several periods per day are several rows.

### 8.2 Finding overlaps

1. Every period becomes an interval in the week, counted from Sunday 00:00. Overnight periods end one day later, and may end after the week.
2. The intervals are sorted by their start.
3. Each one must start no earlier than the previous one ends.
4. The last one, moved back by one week, must end no later than the first one starts. This finds "Saturday 18:00–02:00" against "Sunday 01:00–05:00".

Touching periods are allowed. The check always sees the **whole week**, because the week is saved as a whole.

### 8.3 Closures

- A closure is a period between two instants in UTC; the start is included, the end is not. It takes precedence over the weekly hours.
- **An instant is closed if at least one closure that was not cancelled contains it.** Closures may overlap or touch; the effect is their union. Overlaps are therefore no error, unlike with weekly periods.
- The end must be after the start. A closure whose end has passed can be neither added nor cancelled.
- Staff enter local times. A time that does not exist because of a clock change is refused. For a time that occurs twice, the earlier one is taken as start and the later one as end, so the closure is never too short.
- If the time zone of an outlet is corrected, weekly hours keep their clock times. Closures keep their instants, and the page points that out.

### 8.4 Evaluation and tests

The instant is always supplied by the caller, converted with the IANA zone of the outlet, and never taken from the server's clock zone. These parts exist in Phase 1A and stay. Tests with fixed instants:

| Area | Cases |
|---|---|
| Overnight | Before, at and after opening, midnight, closing; Saturday into Sunday |
| Several periods | In the gap; touching periods; input in any order |
| Overlap | Contained, partly, identical, across midnight, across the end of the week |
| Clock change | New York, March and November: skipped hour, repeated hour, period across the change |
| Zones | The same instant in Kolkata and New York; another zone on the test machine |
| Closures | Limits, overlapping closures, cancelled closure, during opening hours |
| **New in Phase 1B** | Storing and reading hours without change on MySQL; day 0 and day 6; the licence on the last second of its last day and the first of the next, in local time |

---

## 9. ER diagram and tables

### 9.0 Diagram

```mermaid
erDiagram
    users ||--o{ partner_memberships : "is member through"
    partner_organizations ||--|{ partner_memberships : has
    partner_organizations ||--o| food_businesses : "trades as"
    food_businesses ||--o{ food_outlets : owns
    partner_memberships ||--o{ food_outlet_staff : "is assigned by"
    food_outlets ||--o{ food_outlet_staff : has
    food_outlets ||--o{ food_outlet_hours : "opens at"
    food_outlets ||--o{ food_outlet_closures : "is closed during"

    users {
        char36 Id PK "existing, unchanged"
    }
    partner_organizations {
        char36 Id PK
        varchar LegalName
        varchar DisplayName
        bigint Version
    }
    partner_memberships {
        char36 Id PK
        char36 OrganizationId FK
        char36 UserId FK
        varchar Role
        varchar Status
        datetime RevokedAtUtc
        bigint Version
    }
    food_businesses {
        char36 OrganizationId PK, FK
        varchar Status "only source of the approval"
        datetime RejectedAtUtc
        char36 RejectedByUserId FK
        varchar RejectionReasonCode
        varchar RejectionNote
        datetime ArchivedAtUtc
        char36 ArchivedByUserId FK
        varchar ArchiveReasonCode
        bigint Version
    }
    food_outlets {
        char36 Id PK
        char36 OrganizationId FK
        varchar Kind
        varchar Status "Draft, Active, Deactivated"
        bool OffersDineIn
        bool OffersTakeaway
        bool OffersDelivery
        varchar TimeZoneId
        varchar FssaiNumber
        date FssaiExpiresOn
        datetime FssaiVerifiedAtUtc
        varchar SubmittedFssaiNumber
        date SubmittedFssaiExpiresOn
        datetime PausedAtUtc
        datetime PausedUntilUtc
        bigint PauseVersion
        datetime ArchivedAtUtc
        bigint Version
    }
    food_outlet_staff {
        char36 MembershipId PK, FK
        char36 OutletId PK, FK
        char36 OrganizationId FK "in both foreign keys"
        datetime AssignedAtUtc
    }
    food_outlet_hours {
        char36 Id PK
        char36 OutletId FK
        tinyint DayOfWeek "local day of opening"
        time OpensAt
        time ClosesAt
    }
    food_outlet_closures {
        char36 Id PK
        char36 OutletId FK
        datetime StartsAtUtc
        datetime EndsAtUtc
        datetime CancelledAtUtc
    }
```

**Conventions, as in the existing schema:** identifiers are `char(36)` with `ascii_general_ci`; times are UTC in `datetime(6)`; statuses and codes are text, compared byte by byte in checks; columns are `NOT NULL` unless marked `NULL`; every foreign key is `RESTRICT`. The first four tables also have `CreatedAtUtc` and `UpdatedAtUtc`. **Seven new tables; no existing table changes.**

### 9.1 `partner_organizations` (module Identity)

| Column | Type | Notes |
|---|---|---|
| `Id` | `char(36)` | Primary key. **The row that is locked for changes of members** |
| `LegalName`, `DisplayName` | `varchar(200)` | Not unique |
| `Version` | `bigint`, default 1 | Check `>= 1` |

Index `(DisplayName)`. No status here.

### 9.2 `partner_memberships` (module Identity)

| Column | Type | Notes |
|---|---|---|
| `Id` | `char(36)` | Primary key |
| `OrganizationId` | `char(36)` | → `partner_organizations.Id` |
| `UserId` | `char(36)` | → `users.Id` |
| `Role` | `varchar(20)` | `Owner`, `Manager`, `KitchenStaff` |
| `Status` | `varchar(20)` | `Active`, `Revoked` |
| `RevokedAtUtc` | `datetime(6)` NULL | |
| `Version` | `bigint`, default 1 | Check `>= 1` |

| Constraint or index | Purpose |
|---|---|
| Unique `(OrganizationId, UserId)` | One role per person and business |
| Unique `(Id, OrganizationId)` | Target of the foreign key in §9.5 |
| Index `(UserId, Status)` | "My businesses", check on every request |
| Index `(OrganizationId, Role, Status)` | Counting active owners |
| Checks on `Role` and `Status` | Only the exact spellings |
| Check `(Status = 'Revoked') = (RevokedAtUtc IS NOT NULL)` | No contradiction |

### 9.3 `food_businesses` (module Restaurant)

| Column | Type | Notes |
|---|---|---|
| `OrganizationId` | `char(36)` | Primary key, → `partner_organizations.Id` |
| `Status` | `varchar(20)` | `PendingApproval`, `Approved`, `Suspended`, `Rejected` |
| `Gstin` | `varchar(15)` NULL | |
| `ContactPhone` | `varchar(32)` | |
| `ContactEmail` | `varchar(254)` NULL | |
| `RejectedAtUtc` | `datetime(6)` NULL | |
| `RejectedByUserId` | `char(36)` NULL | → `users.Id` |
| `RejectionReasonCode` | `varchar(50)` NULL | |
| `RejectionNote` | `varchar(500)` NULL | Internal |
| `ArchivedAtUtc` | `datetime(6)` NULL | |
| `ArchivedByUserId` | `char(36)` NULL | → `users.Id` |
| `ArchiveReasonCode` | `varchar(50)` NULL | |
| `Version` | `bigint`, default 1 | Check `>= 1` |

| Constraint or index | Purpose |
|---|---|
| Check on `Status` | Only the exact spellings |
| Check `(Status = 'Rejected') = (RejectedAtUtc IS NOT NULL)` | A rejection always has its time, and nothing else has one |
| Check: `RejectedAtUtc`, `RejectedByUserId`, `RejectionReasonCode` all set or all empty | A complete decision |
| Check `RejectionNote IS NULL OR RejectedAtUtc IS NOT NULL` | No note without a rejection |
| Check: the three archive columns all set or all empty | A complete archive entry |
| Check `ArchivedAtUtc IS NULL OR Status <> 'Approved'` | An archived business never takes orders |
| Index `(Status, CreatedAtUtc)` | Queue of applications |

### 9.4 `food_outlets` (module Restaurant)

| Column | Type | Notes |
|---|---|---|
| `Id` | `char(36)` | Primary key |
| `OrganizationId` | `char(36)` | → `food_businesses.OrganizationId`. Never changes |
| `Kind` | `varchar(20)` | `Restaurant`, `CloudKitchen` |
| `Status` | `varchar(20)` | `Draft`, `Active`, `Deactivated` |
| `Name` | `varchar(200)` | For a cloud kitchen, the brand |
| `Description` | `varchar(500)` NULL | |
| `OffersDineIn`, `OffersTakeaway`, `OffersDelivery` | `tinyint(1)`, default 0 | |
| `ContactPhone` | `varchar(32)` | |
| `AddressLine1`, `AddressLine2` (NULL) | `varchar(300)` | |
| `City`, `State` | `varchar(100)` | |
| `PostalCode`, `Country` | `varchar(20)`, `varchar(2)` | |
| `Latitude`, `Longitude` | `decimal(9,6)` NULL | |
| `TimeZoneId` | `varchar(64)` | IANA name |
| `FssaiNumber` | `varchar(14)` NULL | Verified licence |
| `FssaiExpiresOn` | `date` NULL | |
| `FssaiVerifiedAtUtc` | `datetime(6)` NULL | |
| `FssaiVerifiedByUserId` | `char(36)` NULL | → `users.Id` |
| `SubmittedFssaiNumber` | `varchar(14)` NULL | Waits for review |
| `SubmittedFssaiExpiresOn` | `date` NULL | |
| `FssaiSubmittedAtUtc` | `datetime(6)` NULL | |
| `FssaiSubmittedByUserId` | `char(36)` NULL | → `users.Id` |
| `FssaiRefusedAtUtc` | `datetime(6)` NULL | Last refused review |
| `FssaiRefusalReasonCode` | `varchar(50)` NULL | |
| `PausedAtUtc`, `PausedUntilUtc` | `datetime(6)` NULL | Second one empty: until somebody resumes |
| `PauseVersion` | `bigint`, default 1 | Check `>= 1`; see §10.2 |
| `ArchivedAtUtc` | `datetime(6)` NULL | |
| `ArchivedByUserId` | `char(36)` NULL | → `users.Id` |
| `ArchiveReasonCode` | `varchar(50)` NULL | |
| `Version` | `bigint`, default 1 | Check `>= 1` |

| Constraint or index | Purpose |
|---|---|
| Unique `(Id, OrganizationId)` | Target of the foreign key in §9.5 |
| Checks on `Kind` and `Status` | Only the exact spellings |
| Check `Kind <> 'CloudKitchen' OR OffersDineIn = 0` | A cloud kitchen has no dine-in |
| Check `Status <> 'Active' OR OffersDineIn = 1 OR OffersTakeaway = 1 OR OffersDelivery = 1` | An active outlet offers something |
| Check: the four verified licence columns all set or all empty | A complete licence |
| Check: the four submitted licence columns all set or all empty | A complete submission |
| Check: both refusal columns set or both empty; not together with a submission | A new submission clears the old refusal |
| Check: both numbers empty or matching `^[0-9]{14}$` | Format |
| Check `Status = 'Draft' OR FssaiNumber IS NOT NULL` | Never in operation without a verified licence |
| Check `PausedUntilUtc IS NULL OR (PausedAtUtc IS NOT NULL AND PausedUntilUtc > PausedAtUtc)` | No contradictory pause |
| Check: the three archive columns all set or all empty | A complete archive entry |
| Check `ArchivedAtUtc IS NULL OR Status <> 'Active'` | An archived outlet never takes orders |
| Index `(OrganizationId, Status, Name)` | Outlets of a business |
| Index `(Status, PostalCode)` | Lists; basis for the customers' search |
| Index `(Status, FssaiExpiresOn)` | Licences that expire soon |
| Index `(FssaiSubmittedAtUtc)` | Licences waiting for review |

"All set or all empty" is written with `IS NULL` comparisons only. MySQL accepts a check whose result is `NULL`, so a comparison with an empty column would let wrong rows pass.

### 9.5 `food_outlet_staff` (module Restaurant)

| Column | Type | Notes |
|---|---|---|
| `MembershipId`, `OutletId` | `char(36)` | Primary key together |
| `OrganizationId` | `char(36)` | One column in both foreign keys |
| `AssignedAtUtc` | `datetime(6)` | |

- `(MembershipId, OrganizationId)` → `partner_memberships (Id, OrganizationId)`
- `(OutletId, OrganizationId)` → `food_outlets (Id, OrganizationId)`

**MySQL therefore refuses to assign a member of business A to an outlet of business B.**

### 9.6 `food_outlet_hours` and `food_outlet_closures` (module Restaurant)

| `food_outlet_hours` | Type | Notes |
|---|---|---|
| `Id`, `OutletId` | `char(36)` | Primary key; → `food_outlets.Id` |
| `DayOfWeek` | `tinyint` | Check 0 to 6. Local day on which the period begins |
| `OpensAt`, `ClosesAt` | `time(6)` | Check: different, or both 00:00 |

Unique `(OutletId, DayOfWeek, OpensAt)`. Other overlaps are found by §8.2; a constraint cannot compare rows.

| `food_outlet_closures` | Type | Notes |
|---|---|---|
| `Id`, `OutletId` | `char(36)` | Primary key; → `food_outlets.Id` |
| `StartsAtUtc`, `EndsAtUtc` | `datetime(6)` | Check: the end is after the start |
| `Reason` | `varchar(200)` NULL | Internal |
| `CreatedAtUtc`, `CancelledAtUtc` (NULL) | `datetime(6)` | |

Index `(OutletId, EndsAtUtc)`. Both tables use the outlet's `Version`.

---

## 10. Concurrency and locks

### 10.1 One pattern for every change

1. Lock the rows in the fixed order (§10.4), in a `READ COMMITTED` transaction.
2. Read the current state **after** the lock.
3. Compare the version sent in `If-Match`.
4. Check permission and domain rules.
5. Change, increase the version by one, write the audit record, commit.

The version is also EF's concurrency token, as a second line of defence.

| Change | Version compared and increased |
|---|---|
| Names of the organisation | `partner_organizations.Version` |
| Role, revocation, restoration, outlet assignments | `partner_memberships.Version` |
| Business profile, approve, reject, suspend, reinstate, archive | `food_businesses.Version` |
| Outlet profile, services, status, licence, **hours, closures**, archive | `food_outlets.Version` |
| **Pause and resume** | `food_outlets.PauseVersion` |

New records have nothing to compare. A person added twice is stopped by the unique key.

### 10.2 Pause and resume

**Decision: a separate `PauseVersion`.** Every pause and every resume increases it by one.

| Alternative | Why not |
|---|---|
| Leave `Version` unchanged (first version of this report) | No protection against outdated requests: an old "resume" could cancel a newer pause |
| Increase the shared `Version` | Safe, but the kitchen could not pause while the owner edits the hours, and each pause would spoil the owner's open form |

**ETags**

| Resource | ETag | Example |
|---|---|---|
| Outlet | From `Version` | `"o1-17"` |
| Pause of the outlet, its own address `…/outlets/{id}/pause` | From `PauseVersion` | `"p1-5"` |

The prefixes differ, so the ETag of one resource is never accepted for the other. Outlet details contain both values, so a screen needs one request.

| Request | Answer |
|---|---|
| `If-Match` missing | `428 precondition_required`, as today |
| Wrong form, wrong prefix or `*` | `400` |
| **Outdated version** | `412`, nothing changed. The answer contains the current pause and its ETag |
| Current version | `200` with the new state and ETag |

**Typical situations**

| Situation | Result |
|---|---|
| A and B see "open". A pauses, B pauses for longer | B gets `412`, sees A's pause and decides again |
| A resumes with an outdated screen after B has paused again | `412`. B's pause stays |
| The answer to a pause is lost, and the app repeats it | `412` with the current state. If that is the desired state, the app shows success |
| The owner saves the hours during a pause | Both succeed: different versions, different columns |
| A timed pause ends by itself | No write and no new version. "Resume" is then still allowed and clears it |
| Pause while an order arrives | The order reads the outlet under a shared lock: it is either before or after the pause |

**Rule for the code:** the pause command writes only the pause columns, `PauseVersion` and `UpdatedAtUtc`. No other command writes the pause. A test checks both.

### 10.3 The last owner

**Invariant:** every organisation that is not archived has at least one membership with the role `Owner` and the status `Active`, from its creation on.

Every change that adds, promotes, demotes, transfers, revokes or restores:

1. `SELECT … FROM partner_organizations WHERE Id = @org FOR UPDATE`. **All changes of members of one organisation wait for each other here.**
2. Lock the affected memberships; compare the version.
3. Make all changes of the operation.
4. Count the active owners **after** the changes, with a locking read in the same transaction. The accounts of the counted owners must also be active.
5. If the result is 0: roll back everything, answer `409 last_owner`, and record a `Denied` audit entry separately.

- **Transfer** is one operation: the new owner is promoted and the old one demoted or revoked before the count. There is no moment without an owner and no intermediate state that others can see.
- Locking only the memberships would not be enough: two owners who revoke each other lock different rows, and both would still see an owner.
- **Account deactivation:** there is no such function in the APIs today. Once it exists, it stays possible for security reasons, even for the last owner. Administrators then see "no reachable owner" and add one (§13, item 6).

**Proposed MySQL tests,** two real connections on the isolated server, controlled by locks instead of waiting times:

| # | Situation | Expected |
|---|---|---|
| O1 | Owners A and B; A revokes B while B revokes A | One succeeds, the other gets `last_owner`; exactly one active owner |
| O2 | A is revoked while B is demoted | The same |
| O3 | Transfer A → C while B is revoked | Both succeed; C remains |
| O4 | Transfer A → C while C is revoked, A is the only owner | Never 0 owners, whichever comes first |
| O5 | Two transfers from A, to C and to D | One succeeds; the second fails on A's outdated version |
| O6 | Demote the only owner; revoke the only owner | `last_owner`, nothing changed, one `Denied` entry |
| O7 | Transfer fails after the promotion, for example on the audit record | Everything is rolled back; A is still owner |
| O8 | The second owner has a deactivated account; revoke the first | `last_owner` |
| O9 | Changes in two organisations at the same time | Neither waits for the other |
| O10 | Session 1 holds the lock longer than the wait limit | Session 2 gets a conflict, nothing changed |
| O11 | O1 repeated 100 times with random order | Never 0 owners, no deadlock |

### 10.4 Lock order

**Organisation → business → membership → user → outlet.** A command skips what it does not need but never goes backwards.

| Command | Locks |
|---|---|
| Change members | Organisation (exclusive), memberships (exclusive), users (shared) |
| Assign outlets | Organisation (exclusive), membership (exclusive), outlets (shared) |
| Approve, reject, suspend, reinstate, archive a business | Business (exclusive) |
| Create an outlet | Business (shared) |
| Activate, archive or change an outlet as administrator | Business (shared), outlet (exclusive) |
| Partner command: hours, closures, pause | Business (shared), own membership (shared), outlet (exclusive) |
| Later: accept an order | Business (shared), outlet (shared) |

- Archiving a business checks its outlets after the exclusive lock; no outlet can be added meanwhile.
- A revocation waits for a running partner command, or the command sees the revocation and is refused.
- No food command locks shops, carts, stock or retail orders. The two areas cannot block each other.

---

## 11. Members and tenant isolation

### 11.1 From account to member

- **The account stays the same.** A membership is an additional row that gives rights in exactly one business. The phone number, the sign-in and an existing customer account do not change.
- **MVP:** administrators add people who already have an account. Phase 1B provides the service; endpoints and the role `RESTAURANT` follow in 1C.
- From 1C on, **both** are needed: the role opens the partner area, the membership decides on business, outlet and action. Neither gives administrator rights.

| Requirement | Solution |
|---|---|
| One owner, several outlets | One membership reaches all outlets, also future ones |
| Managers and kitchen staff at selected outlets | One row per outlet in `food_outlet_staff`; no row, no outlet |
| Several businesses for one user | One membership each, with separate roles |
| Immediate revocation | Read from the database on every request; nothing in the token or a cache. Assignments are deleted with the revocation and never return by themselves |
| Pooja shops | Unchanged. No connection between shop ownership and membership |

### 11.2 Five layers

1. **Policy:** partner endpoints get their own; a test already fails for every endpoint without one.
2. **Route:** the organisation of an outlet is read from the outlet, never from the request.
3. **Query:** an outlet is loaded only together with the caller's active membership and, except for owners, the assignment.
4. **Domain:** `FoodAccess.Check` decides again. The default is no.
5. **Database:** composite foreign keys (§9.5). Menus and orders will carry the outlet in the same way.

```sql
SELECT o.*, b.Status AS BusinessStatus, m.Id AS MembershipId, m.Role
FROM food_outlets o
JOIN food_businesses b     ON b.OrganizationId = o.OrganizationId
JOIN partner_memberships m ON m.OrganizationId = o.OrganizationId AND m.UserId = @caller AND m.Status = 'Active'
LEFT JOIN food_outlet_staff s ON s.MembershipId = m.Id AND s.OutletId = o.Id
WHERE o.Id = @outlet AND o.ArchivedAtUtc IS NULL AND b.ArchivedAtUtc IS NULL
  AND (m.Role = 'Owner' OR s.OutletId IS NOT NULL);
```

- No row means `404`, the same for foreign and unknown outlets. A missing permission on one's own outlet is `403`.
- EF records never leave the infrastructure layer. Administrators, partners and customers get separate response types. Customers never see GSTIN, members, rejection data, notes or versions.
- MySQL has no row-level security. Layers 3 and 4 remain essential and need a test per endpoint: foreign owner, foreign manager, unassigned manager, revoked member.

### 11.3 Effect of status on partners

| Event | New orders | Partner access |
|---|---|---|
| Business suspended | None | Unchanged, so that open orders and corrections can be finished |
| Business rejected | None | Read-only: status and reason code |
| Outlet `Draft` or `Deactivated` | None at this outlet | Unchanged |
| Licence expired | None at this outlet | Unchanged |
| Archived | None | None |

---

## 12. Audit and risks

### 12.1 Audit

The append-only table `admin_audit_events` is used. No new audit table and no change to the grants script.

| Action | Target |
|---|---|
| `food.business.create`, `.update`, `.approve`, `.reject`, `.suspend`, `.reinstate`, `.archive` | `food_business` |
| `food.outlet.create`, `.update`, `.activate`, `.deactivate`, `.archive`, `.hours`, `.closure_add`, `.closure_cancel`, `.pause`, `.resume` | `food_outlet` |
| `food.licence.submit`, `.accept`, `.refuse` | `food_outlet` |
| `food.member.add`, `.role`, `.transfer`, `.revoke`, `.restore`, `.outlets` | `partner_membership` |

- A change and its record are one transaction. Refused changes are recorded separately as `Denied` with their code.
- Each record names the organisation, the acting user, the time, the correlation id, and old and new values. For licences: both numbers and dates.
- Phone numbers are masked. The rejection note is stored only on the business; the audit record contains the reason code.

### 12.2 Risks

| Risk | Severity | Counter-measure |
|---|---|---|
| Development is migrated by accident before §3 exists | High | Do not start `Dharma.Api` in Development and do not use `dotnet ef database update` |
| Development differs from the records | High | Step A of §4 decides |
| A partner endpoint forgets a check | High | Five layers, tests per endpoint |
| **Tables and checks have not been run on MySQL,** among them the regular expression in a check | Medium | First task of Phase 1B, on the isolated server |
| An expired licence stops an outlet without warning | Medium | List for administrators now, notifications later |
| Licence history only in the audit trail | Low | Enough for evidence; a table of its own if you want to search it |
| Licence and tax rules are not legally confirmed | Medium | Adviser before launch |

---

## 13. Still awaiting your approval

**Decisions**

| # | Subject | Recommendation |
|---|---|---|
| 1 | **Change of the accepted Phase 1A code and tests** as in §5.3: new business and outlet statuses, archive rules, licence rule, two new reasons | Approve as the first step of Phase 1B |
| 2 | **`Rejected` is final;** a new attempt is a new application | Approve. Otherwise a second decision would overwrite the first |
| 3 | **Who may submit a licence later?** This would add a permission to the matrix | Owners and administrators, not managers. In Phase 1B only administrators |
| 4 | **Last day of a licence** still counts, in the outlet's time zone | Approve; to be confirmed by the food-law adviser |
| 5 | **Reason codes** for rejection and archive in §6 | Approve as a starting list |
| 6 | **Account deactivation of the last owner** stays possible and is shown to administrators | Approve |

**Authorisations, each one separately**

| # | Work | State |
|---|---|---|
| 7 | Migration safety of §3: changes in `Dharma.Api`, the EF factory, a new program and tests | Design approved in principle; **implementation not authorised** |
| 8 | Phase 1B itself: one migration with seven tables, stores, services, MySQL tests | **Not authorised** |
| 9 | Rollout step A, read-only access to Development | **Not authorised** |
| 10 | Rollout step B (backup) and step D (migration of Development) | **Not authorised** |
| 11 | Commit of the accepted work so far | Not requested |

**Recommended order:** 7 → 1 and 8 on the isolated server → 9 and 10 whenever you want Development to follow.

**Content of Phase 1B, once authorised:** the domain changes of item 1; the migration `AddFoodPartnerFoundation`, which only creates tables and whose way back is refused as soon as an organisation exists; mapping, stores and services; tests for every constraint with an allowed and a refused row, O1–O11, the pause situations of §10.2, isolation, and up–down–up without a change to existing tables. **Not included:** endpoints, role, portal, app, menus, orders.

---

## 14. Verification of this revision

- No database connection, migration, entity or application code. No tests were run, because no code changed.
- Branch `feature/admin-panel-project`, HEAD `58c45609b7ac9c951cea67be7baaa284d7034913`, nothing staged. Stashes intact: `ee619f5f9d011aad6e6dbaef58c044efc3f2255a`, `372a026e41298cbb8ab434efbcf2f675ccf40f70`.
- The Phase 1A code and tests and the two repaired Admin API tests have unchanged checksums.
- Changed: this report, and the documents 03, 04, 13, 22, 23, 29, `AI_PROJECT_STATUS.md` and `local-development.md`.
