# Local Development

## Prerequisites

- .NET 8 SDK and runtime
- Node.js 20 or newer
- Docker with Docker Compose

## Infrastructure

Copy `.env.example` to `.env` if you need to override local defaults, then start the local services:

```bash
docker compose up -d

docker compose ps
```

Services:

- MySQL: `localhost:3306`
- Redis: `localhost:6379`
- OpenSearch: `http://localhost:9200`

Stop services with `docker compose down`. Persistent local volumes remain unless removed explicitly.

## Backend

Restore and build the .NET 8 solution:

```bash
dotnet restore backend/Dharma.sln
dotnet build backend/Dharma.sln --no-restore
```

Run the tests that need no database (unit, architecture and the in-memory API tests):

```bash
dotnet test backend/tests/Dharma.Unit.Tests
dotnet test backend/tests/Dharma.Architecture.Tests
```

### Database-backed tests (isolated stack)

MySQL/Redis integration tests never use the development services above. They run only against a
separate Compose project, `dharma-test` (`docker-compose.test.yml`): MySQL on `127.0.0.1:3307` and
Redis on `127.0.0.1:6380`, with their own containers and volumes.

```bash
docker compose -f docker-compose.test.yml up -d --wait

export DHARMA_TEST_MYSQL='Server=127.0.0.1;Port=3307;User=root;Password=dharma_test_root;'
export DHARMA_TEST_REDIS='127.0.0.1:6380'
dotnet test backend/Dharma.sln -m:1   # one test project at a time on the shared test stack

docker compose -f docker-compose.test.yml down      # add -v to delete the test volumes
```

Use `127.0.0.1`, not `localhost`. The containers publish IPv4 only, and on Windows `localhost` tries
`::1` first, which adds about 2 s to every MySQL connection open. Measured on 2026-12-14: an account
check went from 2.08 s to 56 ms at p50.

Guard rails (`backend/tests/Shared/IsolatedTestInfrastructure.cs`):

- A test fails if either variable is missing, if MySQL is not on port 3307, or if Redis is not on port 6380.
- Every test database is named `dharma_it_<suite>_<guid>`. It is created and migrated at fixture
  start and dropped at fixture end.
- The `dharma_test_root` password belongs only to this throwaway local stack. Never use it anywhere else.

Without the variables, the MySQL suites (`Dharma.Integration.Tests` Address/Cart/Order/Pandit/
ConcurrentRefresh and `Dharma.Admin.Api.Tests` `AdminAuthorizationMySqlTests`) fail fast instead of
connecting anywhere.

Migrations have their own page: [database-migrations.md](database-migrations.md). **No API applies them,** and Development is not
authorised at the moment: seven migrations are pending there. Until they are applied, both APIs refuse to start against that database.

Run the APIs. There are two hosts over the same modules, infrastructure and MySQL database:

```bash
# Customer API (mobile app), http://localhost:5000. It never runs migrations or seeders.
dotnet run --project backend/src/Dharma.Api/Dharma.Api.csproj

# Admin API (admin portal: ADMIN and POOJA_SHOP), http://localhost:5100. It never runs
# migrations or seeders either.
dotnet run --project backend/src/Dharma.Admin.Api/Dharma.Admin.Api.csproj
```

Admin OTP requests always take at least `Authentication:AdminOtpMinimumResponseTime` (default
`00:00:02`, allowed range above 0 up to 30 s), so response time does not reveal which phones are
administrators. Keep it above the SMS provider's worst-case latency.

Create the first administrator (only while no ADMIN exists; never promotes an existing account):

```bash
dotnet run --project backend/src/Dharma.Admin.Api/Dharma.Admin.Api.csproj -- bootstrap-admin --phone +91XXXXXXXXXX --name "Ops Admin"
```

Foundation endpoints:

- `GET /api/v1`
- `GET /health/live`
- `GET /health/ready`

### Product image storage (local, development only)

Product images are stored on disk and served through the APIs (with authorization), never as
static files. Both hosts read this from `appsettings.Development.json`:

```json
"ProductImageStorage": {
  "Provider": "Local",
  "Local": { "RootPath": "../../storage/product-images" }
}
```

- The relative `RootPath` resolves against each host's project folder, so both hosts use
  `backend/storage/product-images`. The folder is created on startup and is git-ignored
  (`backend/storage/`); never commit uploaded files. An absolute path also works, for example via
  an environment variable: `ProductImageStorage__Local__RootPath=D:/dharma-images`.
- Files are named `products/{productId}/{random id}.{jpg|png|webp}`. The database
  (`products.ImageUrl`) holds only this relative key, so the folder and the database must be kept
  together.
- `Local` is refused outside Development/Test. Without the section (`Provider=None`), uploads answer
  503 and image requests answer 404.
- Local storage is for development only. It lives on one machine and is **not shared** between API
  instances or containers. In production a different provider (S3, not implemented yet) replaces it
  without code or data changes beyond copying the files (doc 26 §6.3).

**Pictures of dishes** (`FoodImageStorage`) work the same way in `backend/storage/food-images`, also in both hosts, but only processed WebP files are stored there
([30](../architecture/30-restaurant-menus.md) §6).

**Back up** local images together with the database, so keys and files match. Stop the APIs (or
make sure no uploads are running), then copy the folder:

```powershell
Copy-Item -Recurse backend/storage/product-images D:/backups/dharma-product-images-$(Get-Date -Format yyyyMMdd)
```

```bash
tar -czf dharma-product-images-$(date +%Y%m%d).tar.gz -C backend/storage product-images
```

Restore by copying the folder back to the same `RootPath`. Images whose files are missing show a
placeholder (the API answers 404 `image_not_found`).

## Mobile

Install dependencies and run the Expo Router app:

```bash
cd mobile
npm ci
npm start
```

Quality checks:

```bash
npm run typecheck
npm run lint
npm test -- --runInBand
npm audit --audit-level=critical
```
