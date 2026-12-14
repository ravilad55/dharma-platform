# Dharma Admin Portal

Web administration console for the Dharma platform. It is the client of the admin API host,
`backend/src/Dharma.Admin.Api`, and shares no code with the customer mobile app (`mobile/`). The
customer API (`Dharma.Api`) does not accept admin tokens, and the admin API does not accept customer
tokens.

Status and API mapping:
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
  api/            Axios client (bearer token, single-flight refresh), error mapping, shared types
  app/            Providers, query client, route table
  components/     Reusable UI: FormTextField, PageHeader, StatCard, InfoNotice, state views
  config/         Validated environment configuration
  features/
    auth/         OTP login, session token store, AuthProvider, role checks, route guards
    dashboard/    Dashboard and its metric registry
    catalog/      Read-only product categories and products
    planned/      Pages for modules that still need backend APIs
    errors/       Not found / access denied
  layout/         Responsive shell: sidebar, header, navigation config
  theme/          MUI theme from the Dharma design tokens
  test/           Test setup and render helpers
```

Each feature owns its repository (`api.ts`), query hooks (`hooks.ts`) and pages; pages do not call
Axios directly.

## Security model

- **The API is the authority.** Route guards and hidden navigation only shape the UI; every admin
  endpoint must authorize server-side.
- Portal access requires the server to report role `ADMIN` or `POOJA_SHOP` in `roles` from
  `GET /auth/me`. The admin API itself refuses other accounts at sign-in, and re-checks account,
  session and roles in the database on every request.
- Access and refresh tokens are held **in memory only**, never in `localStorage`/`sessionStorage`.
  Reloading the page requires signing in again. An HttpOnly refresh cookie would remove that
  limitation but needs backend support.
- Server error details (5xx bodies, exception text) are never shown to users.
