# Phase 6: real backend and Android emulator validation

Run: 2026-12-20 21:44 to 2026-12-21 00:30. Start commit `71880a3` plus uncommitted work of phases 4, 5 and 6.

| Area | Result | Evidence |
| --- | --- | --- |
| Isolated database, 18 existing migrations, restricted account | passed | `database/` |
| Real customer and admin API, MySQL and Redis | 70 of 70 | `real-api-journey.txt` |
| Android release build | passed | `android/native-build-final.txt`, `android/apk.txt` |
| Emulator, Pixel 7 profile, Android 16 | 55 of 55 on the final build | `android/1`, `2-discovery-cart`, `3`, `4`, `5`, `android/screenshots/` |
| Jest | 425 of 425 | `regression/jest.txt` |
| ESLint | 0 errors, 1 older warning | `regression/eslint.txt` |
| TypeScript, app code | 1 older error, none new | `regression/typescript-app-code.txt` |
| Browser checks of phases 1.1, 2, 3, 4-5 | 42, 27, 59, 59; no failure | `regression/browser-*.txt` |
| Cleanup | database and account removed, protected state identical | `database/cleanup.txt`, `protected-before.txt`, `protected-after.txt` |

## Failed or stopped runs that were kept

- `android/2-checkout-orders-before-keyboard-fix.txt`: 17 passed, 1 failed. The keyboard covered form fields. Fixed, then rerun as `3-checkout-orders.txt`.
- `regression/browser-phase1-1-old-search-hint.txt`: the script stopped after 25 checks because it looked for the old search hint. Rerun with the new hint: 42 of 42.

## Open

- Offline start signs the customer out. Reproduced, not changed; see `offline-session.md`.
- Not tested: iOS, physical phones, release signing, an https server.
- The emulator build allowed plain http, only in the build copy outside the repository, to reach the test server.
- The limit for login codes per network address was raised by configuration for the test servers only.
