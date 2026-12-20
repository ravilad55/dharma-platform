# Mobile UI, phases 4 and 5, and the part of phase 6 that was possible

Base: commit 71880a3 plus uncommitted changes, 2026-12-20.

| File | What it is | Real backend? |
|---|---|---|
| `screenshots/` | Web build in Chrome, 59 checks | No, simulated answers |
| `earlier-checks/` | Checks of phases 1.1, 2 and 3 repeated (42, 27, 59). The log out step of phase 1.1 now also confirms | No, simulated answers |
| `real-api-auth.txt`, `real-api-profile.png` | Web build against the real Dharma.Api process, environment Test, accounts in memory, no database, no Redis | Login, session and log out only. Catalogue, cart and addresses answer 500 there, because they need a database |
| `jest.txt`, `eslint.txt`, `typescript-app-code.txt`, `android-export.txt` | Regression | - |

Not tested: Android device or emulator, native Android build, iOS, and orders, cart, checkout and addresses against a real database.
