# Database migrations

**No API applies migrations, in any environment.** The only program that does is `dharma-migrate` (`backend/src/Dharma.Migrator`).
This replaces older notes in the documents 24 to 28 which say that `Dharma.Api` migrates when it starts in Development.

> **Development and Production are not authorised.** By the project's records, fourteen migrations are pending on Development, the newest is `AddFoodOrderProgress` (new columns in `food_orders`, `food_order_events` and `outbox_messages`; not looked up there). Run `runtime-user-grants.sql` again after `AddFoodOrders` and after `AddFoodPayments`, because both have append-only tables. They follow the approved, staged rollout:
> `test-results/restaurant-cloud-kitchen-phase-1b-design/20261226_212515/README.md` §4.

## What an API does with an outdated schema

| Environment | Behaviour |
|---|---|
| Development | The API stops at start and names the first missing migration |
| All others | The API starts, logs an error, and `/health/ready` answers 503 until the schema is complete |

It only reads the migration history. Development data is no longer written at start either; use `seed`.

## Add a migration

From the repository root (`dharma/`). This needs no database and cannot open a connection:

```bash
dotnet ef migrations add MigrationName \
  --project backend/src/Dharma.Infrastructure \
  --startup-project backend/src/Dharma.Migrator \
  --output-dir Persistence/Migrations -- --offline
```

- The tools print "The entry point exited without ever building an IHost". That is expected: they looked for a web host and found none.
- An API cannot be the startup project any more.
- A migration must not use the clock or random values. Otherwise its SQL differs each time and cannot be reviewed.
- For a throwaway database, set `DHARMA_DESIGNTIME_CONNECTION` and leave out `-- --offline`. Only `127.0.0.1:3307` and `dharma_it_*` are accepted.

## Apply migrations

```bash
dotnet build backend/src/Dharma.Migrator
migrate="dotnet backend/src/Dharma.Migrator/bin/Debug/net8.0/dharma-migrate.dll"

# 1. Without a database: write the SQL and review it. Record the hash that is printed.
$migrate script --from <last applied> --to <migration> --output review.sql

# 2. Read-only: server identity and history.
export DHARMA_MIGRATION_CONNECTION='Server=127.0.0.1;Port=3307;Database=dharma_it_example;User=...;Password=...;'
$migrate status --target isolated-test --database dharma_it_example

# 3. Apply exactly the reviewed file.
$migrate apply --target isolated-test --database dharma_it_example --server-uuid <uuid> \
  --from <last applied> --to <migration> --script review.sql --script-sha256 <hash>
```

- **Targets:** `isolated-test` and `development`. `production` is refused until its server is approved and described in `DatabaseTarget`.
- `--from empty` is for a new database. The command never creates the database itself.
- **Take `--server-uuid` from the approved record, not from step 2.** Otherwise the check only compares the server with itself.
- **Keep the reviewed file unchanged,** also its line endings. Do not send it through Git with line-ending conversion.
- The command only goes forward.

| Exit code | Meaning |
|---|---|
| 0 | Done |
| 1 | **Failed during the change.** The schema may be half migrated. Restore the backup; do not repeat |
| 2 | Refused, nothing changed |

Afterwards, run `dharma_grant_runtime_privileges` (`scripts/db/runtime-user-grants.sql`).

## Development data

`dharma-migrate seed --target ... --database ... --server-uuid ...` adds the development catalogue and pandits. It needs a complete schema and keeps existing data.

## Tests

`backend/tests/Dharma.MigrationSafety.Tests` (MySQL tests on the isolated server) and `MigrationSafetyTests` in the architecture tests.
The safety tests never apply a migration later than `20261214144613_AddShopOperatingModel`.
