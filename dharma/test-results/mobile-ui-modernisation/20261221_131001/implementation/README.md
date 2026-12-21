# Implementation, part 1 (21 December 2026)

Implemented after approval of the recommendations in [../README.md](../README.md). Uncommitted, awaiting review. The screenshots here come from a web export with **invented test data**. `24-onboarding-1-360` was not saved because the page was adjusted afterwards.

| Area | Done |
| --- | --- |
| Text and colours | `typography.ts` with fixed text styles; approved colours. Used on all customer screens except the deferred Pandit screens |
| Components | Shared `Chip`, `Stepper` and `ProductGrid`; one icon for "back"; buttons and the phone field grow with large text |
| Home | New header, one banner, four categories in view, product grid. Bell and greeting removed |
| Product list | Two columns, "All" chip, placeholders, search waits 300 ms (7 requests for "incense" became 2 in the test) |
| Login | OTP only |
| Onboarding | Two pages instead of three, without deferred services and unapproved claims |

**Differences from the proposal**

- The banner photo is 1167 × 1024 instead of 16:9, because only the right 58 % of the banner shows it.
- `Text`, `Price`, `TextField`, `Notice`, `ConfirmDialog`, `Toast` and `CartBar` were not created. Nothing on these screens needs them yet; they belong to the purchase and account phases.
- Product cards on the list no longer show the short description. It is on the product page.

**Not done:** new layouts for Cart, Checkout, addresses, orders and Profile, and the check on a real Android device. `PasswordInput`, `DharmaCheckbox` and unused drawings remain in the code; removing them needs separate approval.
