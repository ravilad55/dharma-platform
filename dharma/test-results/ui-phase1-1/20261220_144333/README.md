# UI phase 1.1: evidence

- `screenshots/`: web build of the app in Chrome, with API answers from the test script (shapes of the API contracts, products of the development seeder). No real backend and no phone was involved. `browser-checks.txt` lists the 42 checks.
- `17-…invented-data` and `21-…invented-data` contain products made up for the check only. `19-…` simulates a system font size of 130 %.
- The screenshots use the Inter files of `mobile/assets/fonts`. Expo Go shows the system font instead.
- In some screenshots the drawings lack their brown background. This happens only in the browser: several open screens contain the same SVG gradient name.
- `jest.txt`, `eslint.txt`, `typecheck.txt`, `android-export.txt`: complete output. `font-check/`: font file that `expo prebuild` generated for Android in a scratch copy; no APK and no iOS app was built.
- Errors that are older than this phase: TS5101 in `tsconfig.json`, `OnboardingComponents.tsx(272,19)`, missing Jest types in the test files, two lint warnings.
