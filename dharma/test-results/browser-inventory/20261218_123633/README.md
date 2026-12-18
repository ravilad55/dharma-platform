# Part 5.1.1: real-browser smoke verification of the read-only inventory UI (2026-12-18)

- Browser: Chromium 1255 via Playwright 1.65.1 (temporary install outside the project), headless, time zone Asia/Kolkata, locale en-IN.
- Portal: Vite dev server http://localhost:5173, proxy target http://127.0.0.1:5100 (VITE_API_PROXY_TARGET).
- API: Dharma.Admin.Api, environment Test, http://127.0.0.1:5100, no launch profile.
- Database: `dharma_browser_20261218_122907` on the isolated test MySQL 127.0.0.1:3307 (server UUID d6dc0ba2-f774-11f1-8877-26da3485ed0e, MySQL 8.4.11),
  16 migrations; dropped after this run. Redis: isolated test Redis 127.0.0.1:6380.
- Data: synthetic. Shops, products and every stock movement were created through the real Admin API. One test fixture was written
  directly: `BT Sandal Incense` got ReservedQuantity = OnHandQuantity = 6, because no reservation workflow exists yet (M4).
  No movement was written for it and its version was left unchanged.
- Result: 69/69 checks passed (results.json). network.json lists every API request path and status; it holds no tokens or codes.
- Deliberate failures in the evidence: three synthetic 500s (error and retry), two rewritten other-shop requests (backend 404), and
  the 401s after the owner's session was revoked in the test database.
