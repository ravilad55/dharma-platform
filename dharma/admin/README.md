# Dharma Admin Portal

Web administration console for the Dharma platform. It is the client of the admin API host,
`backend/src/Dharma.Admin.Api`, and shares no code with the customer mobile app (`mobile/`). The
customer API (`Dharma.Api`) does not accept admin tokens, and the admin API does not accept customer
tokens.

Where to read more:

- Endpoints of the admin API:
  [`docs/architecture/22-admin-api-host.md`](../docs/architecture/22-admin-api-host.md).
- Roles and permissions, categories and products, shops: documents
  [25](../docs/architecture/25-admin-audit-and-role-management.md),
  [26](../docs/architecture/26-catalog-administration.md) and
  [27](../docs/architecture/27-shop-management.md) in `docs/architecture`.
- What is finished and what is still open:
  [`docs/AI_PROJECT_STATUS.md`](../docs/AI_PROJECT_STATUS.md).
- The original plan of the portal, with dated updates:
  [`docs/development/admin-panel-phase-1.md`](../docs/development/admin-panel-phase-1.md).

## Stack

React 19, TypeScript (strict), Vite 8, Material UI 9, React Router 8, TanStack Query 5, Axios,
React Hook Form + Zod 4, Vitest + Testing Library, ESLint 9 (typescript-eslint, react-hooks,
jsx-a11y), Prettier.

## Getting started

```bash
cd admin
cp .env.example .env        # optional; the defaults work for local development
npm install
npm run dev                 # http://localhost:5173
```

The dev server proxies `/api` to `VITE_API_PROXY_TARGET` (default `http://localhost:5100`, the
admin API), so the browser calls the API same-origin and no CORS setup is needed. Start the admin API
with `dotnet run --project backend/src/Dharma.Admin.Api`.

| Variable                | Purpose                                                                               | Default                 |
| ----------------------- | ------------------------------------------------------------------------------------- | ----------------------- |
| `VITE_API_BASE_URL`     | API base including `/api/v1`. Relative when served behind the same origin as the API. | `/api/v1`               |
| `VITE_API_PROXY_TARGET` | Dev server only: where `/api` is forwarded.                                           | `http://localhost:5100` |

No credentials or tokens are configured anywhere; sign-in uses the admin API's phone OTP endpoints.

## Scripts

| Command                           | What it does                                       |
| --------------------------------- | -------------------------------------------------- |
| `npm run dev`                     | Vite dev server                                    |
| `npm run build`                   | Strict typecheck, then production build to `dist/` |
| `npm run typecheck`               | `tsc --noEmit` for app and config                  |
| `npm run lint`                    | ESLint, zero warnings allowed                      |
| `npm run format` / `format:check` | Prettier                                           |
| `npm test`                        | Vitest (jsdom)                                     |

## Structure

```
src/
  api/               Axios client (bearer token, single-flight refresh), error mapping, shared types
  app/               Providers, query client, route table
  components/        Reusable UI: data table, filter bar, dialogs, form fields, menu, state views
  config/            Validated environment configuration
  features/
    auth/            OTP login, session token store, AuthProvider, role checks, route guards
    dashboard/       Dashboard and its metric registry
    access-control/  Users: search, filter by role, grant and remove roles
    catalog/         Product categories and products
    shops/           Shop management: list, details, create, edit, ownership, activation
    orders/          Orders of both roles: list, counts, details and actions up to delivery
    planned/         Pages for modules that still need backend APIs
    errors/          Not found / access denied
  layout/            Responsive shell: sidebar, header, navigation config
  theme/             MUI theme from the Dharma design tokens
  test/              Test setup and render helpers
```

Each feature owns its repository (`api.ts`), query hooks (`hooks.ts`) and pages; pages do not call
Axios directly.

## Security model

- **The API is the authority.** Route guards and hidden navigation only shape the UI; every admin
  endpoint must authorize server-side.
- Portal access requires the server to report role `ADMIN` or `POOJA_SHOP` in `roles` from
  `GET /auth/me`. The admin API itself refuses other accounts at sign-in, except food
  partners, and re-checks account, session and roles in the database on every request.
- Food partners have no role. `GET /auth/me` answers them with 403, and
  `GET /partner/food/businesses` lists the businesses where they are active members. A list that is
  not empty opens the partner pages only (`src/features/food`).
- Menus of outlets (`src/features/food/menu`) are changed by partners only. Administrators see them
  without any action. Prices are typed in rupees and sent as whole paise.
- The delivery PIN codes, order terms and cash settings of an outlet are changed by owners and
  assigned managers. Administrators only see them: the admin API has no endpoint for it.
- Food orders (`src/features/food/orders`) are worked on by members only; administrators see them.
  The server says which steps the caller may take, and the page offers no others. The pages ask
  again every 15 seconds and count the time to accept from the clock of the server
  (`docs/architecture/38-food-order-management.md`).
- Access and refresh tokens are held **in memory only**, never in `localStorage`/`sessionStorage`.
  Reloading the page requires signing in again. An HttpOnly refresh cookie would remove that
  limitation but needs backend support.
- Server error details (5xx bodies, exception text) are never shown to users.
