# Offline session recovery fix

Date: 2026-12-21. App only. No backend, database, API contract or package change.

## Root cause

`bootstrap` (start of the app) and the token renewal in `client.ts` each had one `catch` for everything. No connection, a timeout or a 503 was handled like a refused session: the refresh token was deleted.

## States

| From | Event | To |
| --- | --- | --- |
| bootstrapping (restoring) | session renewed | authenticated |
| bootstrapping | nothing stored, or the server refuses the session | unauthenticated |
| bootstrapping | no usable answer | sessionPending, token kept |
| sessionPending | a retry gets no usable answer | sessionPending |
| sessionPending | session renewed | authenticated |
| sessionPending | the server refuses the session, or log out | unauthenticated |
| authenticated | a renewal gets no usable answer | authenticated; the request fails as "no connection" |
| authenticated | the server refuses the session, or log out | unauthenticated |

"Refuses" means status 401 or 422 with the problem code of the auth service (`refresh_invalid`, `session_revoked`, `refresh_reuse_detected`, `validation_error`); confirmed with the real API in `tests/real-api-refresh-answers.txt`. Everything else keeps the token: no answer, timeout (30 s), 409 `refresh_concurrent`, 429, 5xx, pages of Wi-Fi logins.

Automatic retries: after 3, 5, 10 and 20 s, then every 30 s, 24 in all (about ten minutes). None in the background. Returning to the app or Try Again starts again.

## Results

| Check | Result | Evidence |
| --- | --- | --- |
| New tests | 44 of 44 | `tests/jest.txt` |
| New tests against the old store and client | 35 fail, 9 pass (behaviour that did not change) | `tests/new-tests-against-old-code.txt` |
| Deliberate faults in the new code | 23 of 23 detected | `tests/mutations.txt` |
| All Jest tests | 469 of 469 | `tests/jest.txt` |
| ESLint, TypeScript (app code) | nothing new; 1 older warning, 1 older error | `tests/` |
| Browser checks, checkout and orders/profile | 59 and 59, no failure | `tests/browser-*.txt` |
| Android release build | successful | `android/build-and-device.txt` |
| Emulator, Android 16 | 39 of 39 | `android/1` to `4`, `android/screenshots/` |

## How the emulator was tested

Login, renewal, revocation and log out: the real Dharma.Api in environment Test with accounts in memory. Catalogue, cart, addresses and orders: a stand-in (`android/harness/server.mjs`), because a throwaway database was approved for Phase 6 only. Expired access tokens were simulated by that stand-in with the answer of the API (401 without a body).

Three old tests changed: they treated an error without any server answer as a revoked session, which was the defect. They now use the answer the server really gives.

## Limits

1. If the server renews the token and the answer is lost, the app still holds the used token. The next try is refused as reuse and the customer must log in. Only a backend change can solve this.
2. Log out while offline ends the session on the device only, as before. The server session stays until it expires.
3. The app has no connectivity library, so it retries instead of being told. Screens that failed while in use need Try Again.
4. Not tested: iOS, physical phones, https.
