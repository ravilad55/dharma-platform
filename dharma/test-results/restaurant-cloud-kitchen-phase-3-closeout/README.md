# Close-out of Phase 3: food setting, type check, Git audit

28 December 2026. Branch `feature/admin-panel-project`. Status: **finished, awaits your review.** Nothing staged or committed. Phases 4 and 5 have not been started.

## Summary

| Task | Result |
|---|---|
| 1. `FOOD_MARKETPLACE_ENABLED` | Done. Production builds show no food; Development and Test do |
| 2. `npm run typecheck` | Repaired. It checks all 198 files of the app: 0 errors |
| 3. Git audit | No contradiction: `576b32d` holds phases 1A to 3C and **no file of 3D or 3E**. It is on both remotes and contains 76 MB of test logs |

**Needs your attention:** the large logs are already pushed, to `origin` and `upstream`. Removing them would mean rewriting shared history, so I recommend leaving the commit as it is and keeping such files out in future.

## 1. The food setting

| Build | Food |
|---|---|
| Development | On |
| Test | On |
| **Every release build** without an explicit setting | **Off** |
| Release build for QA, with the setting given for that one build | On |
| Missing, empty, `yes`, `1`, `TRUE` … | Off. Only exactly `true` counts |

- **Name:** in the app it is `EXPO_PUBLIC_FOOD_MARKETPLACE_ENABLED`. Expo passes on only settings with this prefix.
- **Off** hides the switch on Home. An address of food opened directly leads to Home. The five tabs and Pooja Samagri stay the same. Screens and API are still there.
- **It is no protection.** The food API stays public.
- **It is fixed at build time.** Turning food on later needs a new release of the app, and your approval.

**A real danger found and removed.** Expo's build cache kept the value of the previous build. A Production build made after a QA build on the same computer would have shown food. The settings are now part of the cache key. Six builds in a row without clearing the cache all had the right value ([`builds.txt`](evidence/builds.txt)).

**What remains to watch:** a value in the environment or in a file `.env.local` wins over the Production file. Whoever builds for Production must have neither. Look at the finished app: Home must show no switch.

| ![Production on Android](evidence/android-production.png) | ![QA build](evidence/browser-qa-release.png) |
|---|---|
| Production build, Android | QA build, browser |

## 2. The type check

- **Cause:** TypeScript 6 stopped at the outdated line `baseUrl` and checked nothing. Behind it, 2,539 errors appeared. All came from one cause: TypeScript 6 no longer loads the definitions of the test tools by itself.
- **Repair in `tsconfig.json`:** `baseUrl` removed, the path written as `./src/*`, and the test definitions named (`jest`, `node`).
- **Not weakened:** still based on Expo's own configuration, `strict` stays on, nothing is excluded or suppressed. No real error was hidden behind it, so no code had to change.
- **Proof that it works:** errors planted in a food screen and in Home are both reported.

```text
> dharma-mobile@0.1.0 typecheck
> tsc --noEmit

exit code 0
```

## 3. Git audit

**Why the report looked contradictory:** it spoke of two different things. "Nothing committed" meant the work of 3D and 3E. The commit was made before that work was finished and contains the earlier phases. The sentence should have said so.

| | |
|---|---|
| Commit | `576b32d1d811d4ea23fd11671f72316782a6a451` |
| Time | 27 December 2026, 22:47:54 (+05:30); author and commit time are the same |
| Parent | `58c45609b7ac9c951cea67be7baaa284d7034913`, 22 December |
| Files | 420: 372 new, 47 changed, 1 deleted (`DevelopmentDatabase.cs`) |
| Lines | 816,826 added, 116 removed |
| Size of its files | 83.0 MB; 7.2 MB stored in Git, because it compresses |
| Work of 3D and 3E in it | **None.** No file under `mobile/` |
| Where | Local branch, `origin` and `upstream`: all three point to it |

Complete list: [`commit-576b32d-files.txt`](evidence/commit-576b32d-files.txt). Sizes: [`commit-576b32d-sizes.txt`](evidence/commit-576b32d-sizes.txt).

**Large test logs, all from phase 1C:**

| File | Size | Lines |
|---|---|---|
| `Admin.Api.trx` | 33.6 MB | 344,737 |
| `Admin.Api-shared-server-not-counted.trx` | 32.8 MB | 336,185 |
| `Integration.trx` | 7.6 MB | 75,368 |
| `Unit.trx` | 1.6 MB | 6,863 |

- The 177 files under `test-results/` are 97 % of the commit; six `.trx` files alone are 91 %. No compiled programs or packages are in it.
- **Sensitive content:** a search for keys, passwords and tokens in the test results found nothing real. Two token-like texts in `Unit.trx` are invented inputs of a test. Local paths with the Windows user name are in some logs. The search used patterns and is no complete security review.
- **For later:** one line in `.gitignore` for `*.trx` would keep new ones out. Not done, because it was not asked for.
- **Stashes, both unchanged:** `ee619f5f9d011aad6e6dbaef58c044efc3f2255a` and `372a026e41298cbb8ab434efbcf2f675ccf40f70`.

## 4. Tests

| Check | Result |
|---|---|
| All app tests: 582 from before, 19 new | **601 passed**, 0 failed |
| `npm run typecheck` | 0 errors |
| `npm run lint` | 0 errors, 2 warnings, both older |
| Browser, four real builds | 43 passed |
| Android emulator, release build with Production settings | 9 passed |
| Planted faults: 5 in the setting, 2 type errors | All 7 noticed |

Covered: on, off, missing and invalid values; the switch in both directions; the five tabs; food addresses opened directly; no request about food when off; a Pooja Samagri product put into the cart.

**Failures on the way:** the first complete run had 3 failures in older tests (Samagri, orders, cart). Each was the first test of its file and passed its 5-second limit, just after the settings had changed and while the Android build was running. On their own all 55 tests of these files passed, and the complete repetition passed 601 of 601. These tests were not changed.

**Not run:**

- **The real API.** Docker was not running, so there was no isolated Test database. I did not start it, because that could also have started the Development database. The browser and Android checks used a small stand-in server with invented answers, outside the project. The complete purchase against the real API (20 of 20) is from step 3E, before this change.
- Backend and portal tests: no file there changed. iOS and real phones: not available.

## 5. Files

**Changed for this close-out:** `mobile/tsconfig.json`, `mobile/metro.config.js`, `mobile/app/(protected)/home.tsx`, `mobile/app/(protected)/_layout.tsx`, `mobile/tests/food/food-navigation.test.tsx`, `docs/AI_PROJECT_STATUS.md`, `docs/architecture/31-food-catalogue.md`, `docs/ux/navigation.md`.

**New:** `mobile/.env.development`, `mobile/.env.test`, `mobile/.env.production` (no secrets), `mobile/src/features/food/foodEnabled.ts`, `mobile/tests/food/food-enabled.test.tsx`, this folder.

## 6. Safety

No Development or Production database, no migration, no Azure resource, no cost. No change to the business logic of Pooja Samagri, to backend or portal. No new package. HEAD is still `576b32d`, 0 files staged.
