# Mobile UI modernisation: validation report

**Date:** 2026-12-21. **Phase:** 1 of the master roadmap (Gate 1). **Status: implemented and validated on an emulator, awaiting review by the product owner.** Nothing is committed or deployed. Phase 2 (SMS and sign-in security) has not been started.

## Result

- All eleven screens of the shopping journey use one design system: white background, burgundy, saffron and green, Inter.
- 490 of 490 automated tests pass. The Android release build succeeds.
- The whole journey was walked through on an Android emulator, also on a small screen with 130 % text. This found six layout faults, all corrected (listed below).
- **Not tested:** a physical phone, iOS, a screen reader (TalkBack), and the real server. The emulator talked to a stand-in server with invented data.
- **Ready for review, not for release.** The open release topics are SMS, payment, production hosting and store preparation (phases 2 to 4).

## Decisions needed from the product owner

| # | Question | What the app does now |
|---|---|---|
| 1 | Is this phase accepted? | Waiting |
| 2 | How should a delivery fee of zero be worded? | "₹0", without a claim such as "Free delivery" |
| 3 | What should the checkout say about payment? Cash on delivery and online payment are planned for phase 3 | It names no payment method |
| 4 | Product Details shows the price twice, under the name and beside "Add to Cart". The approved proposal said once. Keep it? | Shown twice, so that it stays visible while scrolling |
| 5 | Should each shop upload photos of its own products before the release? | The bundled product photos are typical pictures, not the goods that are sent |

## Screens

| Screen | What changed | After | Before |
|---|---|---|---|
| Home | Tab labels fit with large text. The new layout and banner came with the earlier part of this phase (commit `6c88062`) | [05](after/05-home.jpg), [06](after/06-home-products.jpg) | [01](before/01-home.jpg) |
| Categories | Two columns with larger photos | [07](after/07-categories.jpg) | [02](before/02-categories.jpg) |
| Product list | Unchanged in this part | [08](after/08-product-list.jpg) | – |
| Product details | Unchanged in this part | [09](after/09-product-details.jpg), [10](after/10-product-added.jpg) | – |
| Cart | Total beside the button; a question before clearing; clearer price change | [11](after/11-cart.jpg), [12](after/12-cart-clear-question.jpg), [13](after/13-cart-price-change.jpg), [20](after/20-cart-empty.jpg) | [05](before/05-cart.jpg) |
| Checkout | Address, products and total in clear sections; total beside "Place Order" | [14](after/14-checkout.jpg), [15](after/15-checkout-outcome-unknown.jpg) | [07](before/07-checkout.jpg) |
| Confirmation | Order number, status, total, address | [16](after/16-confirmation.jpg) | – |
| Orders and order details | "Step 1 of 6" progress; a question before cancelling; article number hidden | [21](after/21-orders.jpg), [17](after/17-order-details.jpg), [18](after/18-order-cancel-question.jpg), [19](after/19-order-cancelled.jpg), [22](after/22-order-delivered.jpg) | [09](before/09-orders.jpg), [10](before/10-order-details.jpg) |
| Profile | The section that only repeated the name is gone; a question before logging out | [23](after/23-profile.jpg), [24](after/24-logout-question.jpg) | [11](before/11-profile.jpg) |
| Addresses | One address format everywhere; grouped form; keyboard moves from field to field | [25](after/25-addresses.jpg), [26](after/26-address-delete-question.jpg), [27](after/27-address-form.jpg), [29](after/29-address-errors.jpg), [33](after/33-address-form-end.jpg) | – |
| Login, OTP, onboarding | Same message style; fits small screens | [01](after/01-onboarding-1.jpg), [02](after/02-onboarding-2.jpg), [03](after/03-login.jpg), [04](after/04-otp.jpg), [34](after/34-resend.jpg) | – |
| Loading and offline | Unchanged in this part | [30](after/30-home-loading.jpg), [31](after/31-orders-offline.jpg), [32](after/32-start-offline.jpg) | – |

"Before" is commit `6c88062`. Where it is missing, no picture was taken in this run. Earlier pictures of those screens are in [the report of the first part](../20261221_131001/implementation/README.md). Small screen with large text: [folder](small-screen-large-text/).

## Design system

- **New:** `Notice` (error, warning, success), `ConfirmDialog`, `DefaultBadge`, `TabHeader`, `TotalBar`, `AddressTitle` and `AddressText`, `OrderProgress`, `useLowScreen`.
- **Changed:** checkbox (44 high, visible border, clear tick), status badge, OTP fields (fit narrow phones), four new icons, tab labels.
- **Amounts** are written the same way on all shopping screens: ₹899, and ₹899.50 with paise.
- Documentation: `docs/ux/design-system.md` and `docs/ux/screen-inventory.md`.

## Banner photo

"Lighting incense!.jpg" by Framedtwinkles, [Wikimedia Commons](https://commons.wikimedia.org/wiki/File:Lighting_incense!.jpg), licence CC0 1.0 (commercial use allowed, no attribution needed). Licence checked again on 2026-12-21. It is a real photograph, bundled at 1167 × 1024 pixels and 164 KB, without camera or location data.

All other photos are listed in `docs/ux/image-assets.md`. Missing or weak:

- no own photo of a home mandir;
- `sandalwood-incense.jpg` is only 683 × 683 pixels;
- the photographer of the flowers and incense photos is not recorded (both are CC0).

## Tests

| Check | Before the changes | After |
|---|---|---|
| Jest | 472 of 472, 41 suites | **490 of 490, 42 suites** ([log](logs/jest.txt)) |
| ESLint | 0 errors, 1 warning | **0 errors, 0 warnings** |
| TypeScript, `npx tsc --noEmit` | 1 error (TS5101) | **Still fails with the same error:** `baseUrl` in `tsconfig.json` is deprecated. With that message silenced, the app code has no errors. Test files still lack the Jest type definitions, as before |
| Formatting | – | Not run: the project has no formatter |
| Android release build with JS bundle | Successful | **Successful** (x86_64, debug signature) |

Existing tests were edited where wording or layout changed on purpose: no ".00", total shown twice, address format, article number hidden, new questions before final actions. The other 18 tests are new.

## Emulator

Pixel 7, Android 16, release build, synthetic server. [All checks](logs/emulator-checks.txt).

| Checked | Result |
|---|---|
| Login with a missing number, a wrong code, the right code, a resent code | Passed |
| Browse, open a product, add two, see them in the cart on the server | Passed |
| Price rises while the product is in the cart: no total is claimed until the new price is accepted | Passed |
| Answer to "Place Order" is lost, then tried again: same key, one order on the server | Passed |
| Cancel an order, and decide against it with the Back button | Passed |
| Address form: next field, first missing field, nothing saved while incomplete | Passed |
| Server not reachable: message and "Try Again"; the customer stays signed in | Passed |
| 360 × 640 with 130 % text, long product name, ₹2,52,898.50 | Passed, after the corrections below |

Pictures 05 to 32 and the small-screen pictures 00 to 07 come from the build before the final one. The two builds differ only in the "Resend code" section of the OTP screen.

**Found on the emulator and corrected:**

1. On a small phone the first onboarding photo pushed "Get Started" off the screen.
2. With large text "Continue" on the second page was off the screen, and "Verify" was behind the keyboard.
3. "Resend code" was not centred.
4. The bottom line of an order card was not centred.
5. The tick of the checkbox was cut off.
6. "Categories" in the tab bar was cut off with large text.

## Accessibility

| Topic | Result |
|---|---|
| Touch targets of 44 × 44 with a name | Measured on every main screen, in both sizes. None too small. Controls cut off by a scroll edge were not measured in that position |
| Contrast | Automated test of the text colours passes |
| Text at 130 % | No button text is lost. Long names and the city in the Home header are shortened with "…" |
| Focus | The keyboard moves through the address form, and Save goes to the first problem |
| Screen reader | Names, roles and announcements are set. **Not tried with TalkBack** |

## Known gaps

- With 130 % text on 360 × 640, "Verify" is partly covered by the keyboard. It can be seen and tapped.
- On that size the end of the onboarding page ("Already have an account? Login") needs scrolling.
- The API offers no order history with times, no products in the order list, no phone number for the profile, and no stock or sale data. The app shows none of these instead of inventing them.
- The question before giving up an order with an unknown outcome stays inside its notice and is not a dialog.

## Files and safety

All changes are in `mobile/`, `docs/ux/`, `docs/AI_PROJECT_STATUS.md` and this folder. [List of files](logs/files.txt).

- Unchanged, confirmed with `git diff`: API client, session handling, checkout and its repeat protection, cart and cancellation requests, `package.json`, `app.json`.
- Nothing staged or committed. Still on commit `6c88062`; both stashes are there.
- The Customer API was not started, no database was used, no migration was applied, no package was installed.
