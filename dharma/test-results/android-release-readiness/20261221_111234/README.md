# Android production release-readiness audit

Date: 2026-12-21. Read-only audit of commit `4669a8b` on `feature/admin-panel-project`. This report is the only file created in the repository.

Paths are relative to `dharma/`. "Build copy" means `C:\dharma-android\app`, the scratch copy in which the emulator builds were made. It is outside the repository.

## A. Executive summary

**Status: NOT READY. Blockers remain.** The app must not be published yet.

| Class | Count |
|---|---|
| P0 blockers | 11 |
| P1 high | 12 |
| P2 improvements | 14 |

- **The app code is in good shape.** All 469 Jest tests pass. The main shopping journey passed on an Android 16 emulator against the real API and MySQL. The offline session fix and the server address fix are both present.
- **No production build can be made.** There is no production key, signing configuration, build profile, production server address or approved application ID.
- **Customers could not log in to a production server.** The only code sender in the backend refuses to work outside Development and Test, so every request for a login code would answer 503.
- **Google Play prerequisites are missing**, above all account deletion and a privacy policy.
- **Several blockers need a business decision, not code:** application ID, payment method, largest order quantity and the legal texts.

## B. Environment inventory

### Repository

| Item | Value |
|---|---|
| Branch / HEAD | `feature/admin-panel-project` / `4669a8b81febe15848fead857a0367f1c79020ba`, level with the local record of its upstream branch (no fetch) |
| Difference from the brief | The brief names `71880a3`. One later commit, `4669a8b` "Offline androide change", is now on top |
| Working tree before the audit | Clean: nothing modified, staged or untracked |
| Stashes | `stash@{0}` on `developer`: "include file" (1 file). `stash@{1}` on `feature/slice-1-authentication`: "hardcoded otp" (changes `AuthService.cs`) |

`stash@{1}` must never be applied to a release branch. HEAD does not contain it: the code is generated randomly in `AuthService.cs`.

### Versions

| Item | Value | Source |
|---|---|---|
| Expo / React Native / React | 57.0.23 / 0.86.3 / 19.2.3 | Installed packages, `package.json` |
| Node on this computer / in CI | 24.21.0 / 20 | `node -v`, `ci.yml` |
| JDK | Temurin 17.0.21.1+2 in `C:\dharma-android\jdk-17` | `release` file |
| `JAVA_HOME`, `ANDROID_HOME` | Not set in the system; set per shell by `C:\dharma-android\env.sh` | Shell |
| Android platform / build-tools | 36 / 36.0.0 and 35.0.0 | SDK folder |
| NDK / CMake | 27.1.12297006 / 3.22.1 | SDK folder |
| Gradle | 9.3.1 | Gradle wrapper of the build copy |
| Android Gradle Plugin / Kotlin | 8.12.0 / 2.1.20 | React Native version catalogue |
| Compile / target / minimum SDK | 36 / 36 / 24 (Android 7.0) | APK |
| Version name / code | 0.1.0 / 1 | APK. The name comes from `package.json`; neither is set in `app.json` |

### Build configuration

- `mobile/app.json` contains only plugins. It has no name, icon, splash screen, version, `android` section or scheme.
- There is no `mobile/android` folder. The native project is generated with `expo prebuild`.
- There is no `eas.json` and no `app.config.*`, so **no development, preview or production profile exists**.

## C. Android package identity

| Item | Current value | Assessment |
|---|---|---|
| Application ID and namespace | `com.ravilad.dharmamobile`, set only in the build copy | A personal, test-style name. Needs a final decision by the business. **It cannot be changed after the first publication** |
| App name under the icon | `dharma-mobile` | Technical name, not a product name |
| Launcher icon | Identical to the Expo template (compared for two densities) | Must be replaced |
| Adaptive icon | None: no `mipmap-anydpi` resources | Missing |
| Splash screen | Identical to the Expo template | Must be replaced |
| Notification icon | None | Not needed now: the app has no notification library |
| Deep links | None: no scheme and no web links | Safe; a decision is needed only if links are wanted |
| Intent filters | Only the launcher | Good |
| Version | 0.1.0 (1) | Needs a versioning rule; the code must rise with every upload |

Decisions for the business owner: application ID, product name, icon and splash artwork, first public version.

## D. Security findings

### Needs action

| # | Finding | Severity | Evidence |
|---|---|---|---|
| D1 | **A release build without a server address silently uses `http://localhost:5000`.** Nothing stops the build, and nothing requires https | P0-3 | `mobile/src/api/config.ts:11-33`; the string is in the APK bundle |
| D2 | **The per-address limit for login codes would be shared by all customers behind a proxy**, because the API does not read forwarded addresses | P0-6 | `AuthService.cs:110`; no `ForwardedHeaders` in the backend; `docs/architecture/23-api-hosts-deployment.md`, B2 |
| D3 | The existing APK allows plain http. The Expo template does not contain that setting; it was added in the build copy to reach the test server | P0-3 | `usesCleartextTraffic="true"` in the merged manifest; `phase6-real-validation` README |
| D4 | Unneeded permissions: draw over other apps, read and write storage | P1-4 | APK permissions; they come from the Expo template |
| D5 | No crash reporting and no error page of our own | P1-5 | No such library in `package.json`; no `ErrorBoundary` in `mobile/app` |
| D6 | Every installation sends the same device ID, `customer-mobile-device` | P2-9 | `mobile/src/auth/device.ts:1` |
| D7 | A failed write to secure storage is not handled at login, and a failed delete can interrupt log out | P2-12 | `mobile/src/auth/store.ts:42`, `:123` |

### Checked and found good

| Check | Result | Evidence |
|---|---|---|
| Refresh token storage | Expo SecureStore, encrypted with the Android Keystore. The plain `localStorage` path is for the web only | `mobile/src/auth/storage.ts` |
| Access token | Kept in memory only | `mobile/src/api/client.ts:15` |
| Logging | One log call in the app. It runs only in development and logs whether a token exists, never its value. Its text is not in the release bundle | `client.ts:109-111`; bundle search |
| Tokens in the device log | None found on the emulator | `offline-session-fix/.../android/4-logout-and-revocation.txt` |
| Offline recovery | The token stays in secure storage and protected screens stay closed | `mobile/app/(protected)/_layout.tsx`; 39 emulator checks |
| Log out | Clears tokens and cached customer data, and closes the server session when online | `store.ts:113-126`; emulator checks |
| Debug login shortcuts | None in the app or in HEAD of the backend | Code search |
| Test credentials in the bundle | None among the strings searched. The only test value found was the emulator address `10.0.2.2:5097` | Bundle search |
| Debuggable | The release APK is not marked debuggable | `aapt2 dump badging` |
| Backup | Secure storage is excluded from cloud backup and device transfer | Backup rule files of `expo-secure-store` |
| Exported components | The main activity, plus one AndroidX receiver protected by a system permission | Merged manifest |
| WebView, custom certificates | Not used | Code and manifest |

**Cleartext in a clean build.** Without the test setting, Android 9 and later block http for this app by default. Android 7 and 8 do not. This follows from Android's documented defaults and was not tested here.

**Phase 6 address defect.** The fix is still present. `config.ts:13` contains the exact expression that Expo replaces, a Jest test guards it, and the APK contains the configured address. The remaining weakness is the silent fallback (D1).

## E. Signing and build readiness

**A production-signed AAB cannot be generated today.**

| Question | Debug build that exists | Production |
|---|---|---|
| Artifact | `app-release.apk`, 66,430,881 bytes, 2026-12-21 | None |
| Certificate | `CN=Android Debug`, **not acceptable for release** | None |
| Signing configuration | `release` uses the debug key (Expo template default) | None |
| Keystore | `debug.keystore` in the build copy | None found in `C:\Data`, the build copy, or the user's Documents, Desktop and Downloads. No keystore was ever committed |
| Secrets from the environment | – | Not set up |
| Fingerprint, backup, recovery, Play App Signing | – | Not documented anywhere |

| Build topic | State |
|---|---|
| AAB | Supported by the Android Gradle Plugin (`bundleRelease`), but **never built for this app** |
| APK | Only for internal testing; contains `arm64-v8a` and `x86_64`, not the 32-bit `armeabi-v7a` |
| Production optimisation | Hermes on. R8 code and resource shrinking are off (template default) |
| Debug symbols and source maps | Produced in the build copy. No process keeps or uploads them |
| 16 KB memory pages | Good: the zip alignment and all 46 native libraries pass |
| Target SDK | 36, which meets the current Google Play rule for new apps [1] |
| Reproducible build | **No.** The build depends on a hand-made copy with a different `app.json` and a hand-edited manifest. A lock file exists, but CI does not run |
| Play submission configuration | None |

CI never runs: GitHub reads workflows only from the root of the repository, and `ci.yml` is in `dharma/.github/workflows`. Once moved, its type check step would fail with TS5101.

## F. Functional validation matrix

### Run during this audit

| Check | Result |
|---|---|
| Jest, on the current commit | 469 of 469, 40 suites |
| ESLint | 0 errors, 1 warning |
| `npm run typecheck` | Fails: TS5101, `baseUrl` is deprecated. With that message silenced, the app code has 1 error (`OnboardingComponents.tsx:272`); the test files lack the Jest types |

### Evidence from earlier runs

Sources: **R** = script against the real API, MySQL and Redis (`phase6-real-validation/.../real-api-journey.txt`, 70 of 70). **E** = Android 16 emulator with the real API and MySQL (same folder, `android/`, 55 of 55). **O** = emulator with real login service, accounts in memory and simulated shop data (`offline-session-fix`, 39 of 39). **B** = web build in Chrome with simulated answers. **J** = Jest.

| Scenario | Jest | Browser | Emulator | Real API and MySQL | Phone | Result |
|---|---|---|---|---|---|---|
| Fresh install, registration, OTP login | J | B | E | Yes (R, E) | No | Passed, but codes came from the test sender. **Real SMS never tested** |
| Session restored after restart | J | B | E, O | Yes (R, E) | No | Passed |
| Offline start and reconnection | J | – | O | Login service only, no MySQL | No | Passed. Replaces the known failure of Phase 6 |
| Token renewal | J | – | O | Yes for the API (R); app checks used O | No | Passed. A lost answer still ends the session (P1-10) |
| Log out and revocation | J | B | E, O | Yes (R, E) | No | Passed. Offline log out ends the session on the device only |
| Browse and product details | J | B | E | Yes | No | Passed |
| Cart | J | B | E | Yes | No | Passed |
| Accept a changed price | J | B | E | Yes | No | Passed |
| Checkout, one order per key | J | B | E | Yes | No | Passed, also with 6 requests at once (R) |
| Order list and details | J | B | E | Yes | No | Passed |
| Cancel an order | J | B | E | Yes | No | Passed, also in races with confirmation (R) |
| Addresses | J | B | E | Yes | No | Passed |
| Restart during an open checkout | J | B | E, O | Yes (E) | No | Passed: one order |
| Connection lost during checkout | J | B | E, O | Yes (E) | No | Passed: one order |
| Errors and recovery | J | B | E, O | Yes (E) | No | Passed. Some screens need Try Again |

The emulator APK of the offline fix has the same `src` and `app` files as the current commit, so its results apply to the current code.

**Never tested:** a physical phone, an https server, a production-signed build, installation from Google Play, an update from an older version, Android 7 to 15, 32-bit phones.

### Device compatibility and user experience

| Area | State |
|---|---|
| Android versions | Installs from Android 7.0. Only Android 16 was tested |
| Screen sizes | One emulator size (1080 × 2400). Other sizes and large text only in the browser; large text also on the waiting page in the emulator |
| Keyboard | Fields stay visible in the emulator after the Phase 6 fix |
| System bars and safe areas | Good with gesture navigation. Three-button navigation and dark mode untested; the generated theme follows dark mode while the screens are always light |
| Back button | Tested after checkout and log out. Predictive back is switched off |
| Background and foreground | Tested in the emulator |
| Network changes | No connectivity library. The app recovers at the start; screens in use need Try Again |
| Startup time | Never measured |
| Images | Standard React Native loading, no own cache. Production has no store for uploaded photos (P1-7) |
| Accessibility | Labels, roles, contrast tests and 44-point targets exist. TalkBack was never tried |
| Login page | The main **Login** button and the password field can never work (P1-1) |

## G. Google Play readiness

| Item | State | Who decides |
|---|---|---|
| Developer account | NOT VERIFIED: needs access to the Play Console | Business owner |
| Closed test | A personal account created after 13 November 2023 needs 12 testers for 14 days in a row before production [2]. Account type unknown | Business owner |
| Privacy policy URL | **Missing**; no link in the app either | Business owner |
| Terms and conditions URL | Missing | Business owner |
| Account deletion in the app and through a web link | **Missing in app and API.** Google requires both for apps with accounts [3] | Business owner, developer |
| Data Safety form | Missing. Facts for it: see below | Business owner |
| App content declarations, content rating | Missing | Business owner |
| Login for Google's reviewers | Missing. The app needs a code by SMS, so reviewers need a working way in | Business owner, developer |
| Support contact | Missing in app and documents | Business owner |
| Store description | Missing | Business owner |
| Screenshots, 512 px icon, feature graphic | Missing. Existing test screenshots show test data and are not suitable | Business owner |
| Permission justification | Not needed if P1-4 is done | Developer |

**Data the code handles, as input for the declaration** (not a declaration): phone number, optional display name, delivery addresses with contact name and phone, cart and orders, session identifiers, and the network address on the server for rate limits. The app has no advertising, analytics or location library. Data passed to an SMS provider, hosting provider or payment provider depends on choices still open.

## Known issues from earlier phases

| Issue | State today | Class |
|---|---|---|
| 5 login codes per network address in 15 minutes | Open, `appsettings.json` | P0-6 |
| Lockout on shared mobile networks | Open, same cause; mobile operators often share one address among many customers | P0-6 |
| Lost answer to a token renewal | Open; needs a backend decision | P1-10 |
| Long order number | Open: `DRM-` plus 28 characters, `OrderCheckout.cs:246` | P2-1 |
| Prices with and without `.00` | Open: cart uses `formatPrice`, checkout `formatMoney` | P2-2 |
| Customer name never asked | Open: the API accepts a name, the app never sends one and shows "Devotee" | P2-3 |
| Offline log out leaves the server session active | Open; documented limit | P2-4 |
| Screens need a manual Try Again | Open | P2-5 |

## H. Prioritised action plan

### P0 blockers

| ID | Issue and evidence | Required action | Responsible | Depends on | Accepted when |
|---|---|---|---|---|---|
| **P0-1** | No production signing key or configuration (section E) | Decide on Play App Signing, create the upload key, supply it from a secret store, document fingerprint, backup and recovery | Operator; developer for the configuration | P0-2 | An AAB signed with the upload key exists, its certificate is not "Android Debug", and a second person can restore the key |
| **P0-2** | Application ID is a personal test name and is not in the repository (section C) | Approve the final ID and record it in `app.json` | Business owner, then developer | – | A clean build shows the approved ID |
| **P0-3** | No build profiles; a missing address leads to localhost; the existing APK allows http (D1, D3) | Add separate development, preview and production settings. A production build must stop unless the address is https and not a local or test address. Generate the native project cleanly, without the http setting | Developer | P0-4 for the address | A build without a valid address fails; the release manifest does not allow http; the bundle contains only the production address |
| **P0-4** | No production server. Doc 23 says nothing is deployed, there is no migration procedure for production, and the readiness check tests nothing. Rights of the permanent database accounts are not applied (doc 28-C §9.4) | Deploy the API over https, apply migrations by an approved procedure, correct the account rights, add backups and monitoring | Operator, developer | Hosting decision | The smoke checks of doc 23 §7 pass over https |
| **P0-5** | No SMS provider. `DevelopmentOtpProvider` refuses outside Development and Test (`AuthInfrastructure.cs:17-26, 112`), so login answers 503 | Choose and integrate a provider, with the message registration that the target country requires | Business owner, developer | Provider contract | A real phone receives a code and logs in on the production-like server |
| **P0-6** | Behind a proxy, 5 login codes per 15 minutes would apply to **all customers together**; shared mobile networks have the same problem on a smaller scale (D2) | Read the client address only from trusted proxies, and choose a limit that suits shared addresses while keeping the limit per phone number | Developer; business owner for the limit | P0-4 | Customers with different addresses do not share a limit; forged headers are ignored; a load test with a shared address passes |
| **P0-7** | No account deletion in the app or the API; Google Play requires it [3] | Decide what is deleted and what must be kept, then build the in-app path and a web page | Business owner, developer | P0-8 | A customer can delete the account in the app and request it on the web; the data is handled as published |
| **P0-8** | No privacy policy, Data Safety answers or other declarations (section G) | Write and publish the policy, link it in the app, complete the forms, provide access for reviewers | Business owner; developer for the link | P0-5, P0-11 | The public URL works and all Play Console declarations are complete |
| **P0-9** | Expo's default icon and splash screen, name "dharma-mobile" (section C) | Supply the artwork and name, then configure them | Business owner, developer | – | Icon, adaptive icon, splash screen and name are correct on a phone |
| **P0-10** | Largest order quantity (decision C9) not confirmed: one customer can reserve all stock for 24 hours without payment. Doc 28-C §9.5 already calls it a release blocker. That document also requires formal acceptance of C5, C6 and C7 | Confirm the limit, implement and test it; record the acceptances | Business owner, developer | – | Orders above the limit are refused with a clear message; acceptances are recorded |
| **P0-11** | Checkout shows "Total Payable" and places the order but **never says how to pay**. The approved design names Stripe; the Payment module is empty | Decide the payment method for launch, for example cash on delivery, and show it before the order is placed | Business owner, then developer | – | The customer sees the payment method in checkout, confirmation and order details, and it matches real operations |

### P1 high

| ID | Issue and evidence | Required action | Responsible | Depends on | Accepted when |
|---|---|---|---|---|---|
| **P1-1** | The most prominent login button always ends in "not enabled"; password, Remember me and Forgot Password have no function (`login.tsx:108-138`) | Offer only the login by code | Developer | – | Every control on the page works |
| **P1-2** | The introduction promises pandits, restaurants, live tracking, secure payments and 24/7 support, which the app does not offer (`onboarding-2.tsx:44-60`, `onboarding-3.tsx:52-55`). Risk of misleading customers and of a rejection by Google | Describe only what exists at launch | Business owner, developer | P0-11 | Every claim is true at launch |
| **P1-3** | Never run on a physical phone, over https, signed for production, or on Android 7 to 15 | Test the final build on several phones, including an older 32-bit one, or raise the minimum version | Developer, operator | P0-1 to P0-5 | The journeys of section F pass on the agreed phones |
| **P1-4** | Unneeded permissions (D4). Biometric permissions come from the secure storage library, though the app never asks for biometrics | Block unneeded permissions in `app.json` | Developer | – | The release APK lists only needed permissions |
| **P1-5** | No crash reports or error page (D5) | Choose a service without personal data, add an error page, keep source maps and symbols | Developer; business owner for the service | P0-8 | A test crash arrives with readable line numbers |
| **P1-6** | Only token renewal and order requests have a time limit. Other requests, including log out, can wait without end on a bad connection (`client.ts:10-13`) | Set a default limit | Developer | – | A silent server leads to an error page or a completed log out |
| **P1-7** | Uploaded product photos cannot be stored in production: only `None` and `Local` exist, and `Local` is refused there (`ProductImageStorage.cs`) | Add cloud storage | Developer, operator | P0-4 | A photo uploaded in the portal appears in the app |
| **P1-8** | CI never runs, the type check fails, and the build depends on manual steps (section E) | Move and repair CI; script the release build from a clean checkout | Developer | P0-1, P0-3 | A tagged commit produces the AAB without manual changes |
| **P1-9** | No support contact, help or terms in the app | Supply and show them | Business owner, developer | P0-8 | Reachable from the profile page |
| **P1-10** | If the answer to a token renewal is lost, the customer must log in again, which costs an SMS | Approve or reject a short grace period in the backend | Business owner, developer | Security review | The lost-answer test keeps the session, or the limit is formally accepted |
| **P1-11** | The last dependency review covers Expo 52 (`docs/development/dependency-security-review.md`); the app now uses Expo 57 | Repeat the review | Developer | – | No open critical or high finding that reaches the app |
| **P1-12** | Play Console account, account type and test track unknown | Confirm the account and plan the closed test if it applies | Business owner | P0-2 | Account verified; internal test installed from Google Play |

### P2 improvements

| ID | Issue and evidence | Required action | Responsible | Depends on | Accepted when |
|---|---|---|---|---|---|
| P2-1 | 32-character order number | Shorter unique number | Developer | Backend change | Easy to read out on the phone |
| P2-2 | Prices with and without `.00` | One rule | Developer | – | Cart and checkout match |
| P2-3 | Name never asked | Ask for it, or remove the empty field | Business owner, developer | Possibly API | No "Not provided" for new customers |
| P2-4 | Offline log out leaves the server session active until it expires | Send it later, or accept the limit | Developer | – | Closed after reconnection, or accepted |
| P2-5 | Manual Try Again after reconnection | Reload automatically | Developer | New library | Screens recover without a touch |
| P2-6 | R8 off, 66 MB APK | Try shrinking with a full retest | Developer | P1-3 | Smaller download, all tests pass |
| P2-7 | Dark mode, three-button navigation, tablets and rotation untested | Test, or restrict to light and portrait | Developer | P1-3 | System buttons are readable in each supported mode |
| P2-8 | TalkBack never tried | Test the purchase with TalkBack | Developer | P1-3 | Purchase possible without sight |
| P2-9 | Shared device ID (D6) | Random ID per installation | Developer | P0-8 | IDs differ between phones |
| P2-10 | `StyleSheet.absoluteFillObject` no longer exists in the installed React Native types (`OnboardingComponents.tsx:272`) | Use the current name, check the page | Developer | – | Type check passes |
| P2-11 | The bell on Home only says that notifications are not available | Remove until built | Developer | – | No dead control |
| P2-12 | Storage failures at login and log out (D7) | Handle both | Developer | – | Tests cover both failures |
| P2-13 | Startup time and image caching never measured | Measure on a slow phone | Developer | P1-3 | Agreed limits met |
| P2-14 | No deep links | Decide if needed, for example for order links | Business owner | P0-2 | Decision recorded |

### Suggested order

1. **Decisions first:** P0-2, P0-5, P0-10, P0-11 and the texts of P0-7 and P0-8. They take longest and hold up the rest.
2. **App work that can start now:** P0-3 (without the final address), P1-1, P1-2, P1-4, P1-6.
3. **Backend and operations:** P0-4, P0-5, P0-6, P1-7.
4. **Signing, first AAB, internal test, phones:** P0-1, P1-3, P1-8, P1-12.

## Checks not performed

| Check | State | Reason |
|---|---|---|
| Production-signed build | BLOCKED | No key, and creating one was not allowed |
| AAB build | NOT VERIFIED | New release artifacts were not allowed |
| Clean native project from the current commit | NOT VERIFIED | It would create files. Statements about it come from the build copy and the Expo template |
| Production server, https certificate, real SMS | BLOCKED | None exists or was provided |
| Physical phone, older Android versions, TalkBack, performance | NOT VERIFIED | No device or older system image available |
| Google Play Console | BLOCKED | External account |
| Known vulnerabilities in npm packages | NOT VERIFIED | `npm audit` sends the dependency list to an outside service; it was not run |
| Database-backed tests | Not repeated | Excluded by the brief; earlier evidence used |
| Search for a keystore on the whole computer | Partial | Only the folders named in section E were searched completely |

## Sources for Google Play rules

Read as search results on 2026-12-21. Check the current text in the Play Console before submission.

1. [Target API level requirements](https://support.google.com/googleplay/android-developer/answer/11926878?hl=en): new apps must target API 36 from 31 August 2026.
2. [Testing requirements for new personal developer accounts](https://support.google.com/googleplay/android-developer/answer/14151465?hl=en)
3. [Account deletion requirements](https://support.google.com/googleplay/android-developer/answer/13327111?hl=en)

## I. Final release decision

**NOT READY — BLOCKERS REMAIN.**
