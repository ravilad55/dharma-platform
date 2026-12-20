# Why starting the app without a connection signs the customer out

Nothing was changed for this. Code as of 2026-12-20.

## Answers

| Question | Answer |
|---|---|
| Does session restoration treat a network failure as invalid authentication? | **Yes.** `bootstrap` in `mobile/src/auth/store.ts` has one `catch` for everything. No connection, a timeout, 429 or 500 end there exactly like a 401. |
| Is a failed refresh handled incorrectly? | **Yes, the same way.** `performRefreshAccessToken` in `mobile/src/api/client.ts` also treats every error as "session over" and calls `notifySessionExpired`. So a short outage in the moment when the access token (10 minutes) is renewed signs the customer out while the app is in use. |
| Is the stored state cleared too early? | **Yes.** Both places delete the refresh token from the secure storage. The session on the server stays active, but the phone can never use it again, also after the connection is back. |

Two more findings in the same code:

1. `bootstrap` also clears everything when the refresh succeeds and only the following `GET /auth/me` fails, although the new token is valid and the refresh answer already contains the user.
2. A refresh token works once (`refresh_reuse_detected`). If the server renews the token and the answer is lost, the phone keeps the old one and the next try ends the session. The app cannot solve this alone.

## Recommended fix (app only, not implemented)

1. One helper decides whether an error ends the session: only an **answer** from `/auth/refresh` with status 401, 403 or 422. Everything else (no answer, 409 `refresh_concurrent`, 429, 5xx) leaves the stored token alone.
2. `performRefreshAccessToken`: clear and `notifySessionExpired` only then. Otherwise pass the error on, so the screen shows its normal "no connection" state with Try Again.
3. `bootstrap`: in the other cases go to a new state `offline` instead of `unauthenticated`, with a full page "No connection" and Try Again that runs `bootstrap` again. The protected screens stay closed. The customer is not shown as signed in from old data.
4. A failed `/auth/me` after a successful refresh: use the user of the refresh answer.

Tests it needs: each kind of error in both places; token still stored after a network error; token cleared after 401; offline start, connection back, Try Again, Home; two requests at once while offline; log out while offline.

Risk: low for points 1, 2 and 4. Point 3 adds a state, so every place that reads `status` must be checked (`app/index.tsx`, `app/(protected)/_layout.tsx`).

Backend, separately and only if wanted: accept the previous refresh token for some seconds after a renewal if it comes from the same device, and answer with the same new session. That would cover finding 2. It changes a security rule and needs its own decision.
