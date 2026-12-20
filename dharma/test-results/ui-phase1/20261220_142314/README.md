# Mobile UI, phase 1: Home and navigation

2026-12-20, on top of commit `0765fd6`. Uncommitted, nothing staged. Only `mobile/` and `docs/ux/` changed; no backend, database or dependency change.

| Check | Result | File |
|---|---|---|
| Jest | 29 suites, 274 tests passed (before: 253) | `jest.txt` |
| TypeScript | App code: only the old error in `OnboardingComponents.tsx(272,19)`. Test files lack the Jest types, as before | `types.txt` |
| `npm run typecheck` | Stops at the old `baseUrl` deprecation (TS5101) | `typecheck-script.txt` |
| Lint | 2 errors, 2 warnings, all old (before: 3 errors, 2 warnings) | `lint.txt` |
| Android bundle | Built | `android-bundle.txt` |
| Browser | 21 checks passed, no console error | `screenshots/browser-checks.txt` |

**Screenshots** show the web build in Chrome. The API answers were supplied by the test script, in the shape of the real contracts and with the products of the development seed data.
Nothing ran against a live API or on a phone. "Segoe UI" stands in for the phone's system font. `15-…` contains an invented festival product to show that section.
