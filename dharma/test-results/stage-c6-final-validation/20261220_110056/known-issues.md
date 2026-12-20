# Known issues

Blockers and open decisions: `release-decision-checklist.md`.

- The app has never run on a device or against a live API. Evidence is Jest with mocked answers, plus an Android bundle.
- `npm run typecheck` stops at the old `baseUrl` setting (TS5101). Past it, the only error in app code is `OnboardingComponents.tsx(272,19)`; test files lack the Jest types. All older than stage C5.
- `npm run lint` fails with 3 errors and 2 warnings, the same as before stage C5.
- The mobile project has no formatter configured, so no formatting check was run.
- Jest needs `--forceExit`.
- Left on the test server on purpose: database `dharma_it_devcopy_20261216_153521` and three `dharma_rt_*` accounts.
- Three runs at 11:49 failed at once because the test variables were not set. The tests refused to start and touched no database. They were repeated as `rep6` to `rep8`.
