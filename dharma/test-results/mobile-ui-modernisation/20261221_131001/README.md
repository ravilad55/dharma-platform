# Dharma Mobile: UI/UX modernisation (design audit and proposal)

**Date:** 21 December 2026
**Branch / commit:** `feature/admin-panel-project`, `4669a8b`, plus the uncommitted photo change already in the working tree
**Status:** proposal only. No application file was changed. Nothing here is implemented, and nothing starts without approval.

## Summary

The app works and its structure is sound. It looks unfinished mainly because the same thing is drawn in several ways, and because almost all text is bold.

| | Finding | Proposal |
| --- | --- | --- |
| Font | Inter is a good choice, but 19 sizes are in use and most text is weight 700 or 800 | Keep Inter. Use 9 text styles and 4 weights |
| Components | 3 quantity steppers, 3 input styles, 2 icon systems, 4 title styles | One shared version of each |
| Home | No product is visible on a 360 × 640 screen without scrolling | Shorter header, so products start on the first screen |
| Banner | One banner, whose subtitle repeats the header | Three concepts with real photos and text on solid burgundy |
| Trust | Login and onboarding show features that do not exist | Remove those controls and claims |
| Search | One server request per typed letter (7 for "incense") | Wait about 300 ms after typing stops |

**Six decisions are needed from you.** They are listed at the end, in [Decisions needed](#decisions-needed).

### How this was checked

- All customer screens and shared components were read in code.
- The [24 screenshots](screenshots/) are the current app, exported for web and opened at phone size (412 × 915 or 360 × 640) with Inter loaded. **Shop, customer, address and order data in them is invented test data** from a local stub. No request reached the real API.
- Contrast was calculated with the WCAG formula.
- The [mock-ups](mockups/) are drawings for review, not app screens.
- **Not checked:** an Android device or emulator, real font scaling, a screen reader, or the real backend. These belong in the implementation phases.

---

## 1. Current screen inventory

| Screen | File (under `mobile/app`) | Evidence |
| --- | --- | --- |
| Start-up | `index.tsx` | code only |
| Onboarding 1–3 | `(onboarding)/onboarding-1.tsx` to `-3.tsx` | [1](screenshots/22-onboarding-1.jpg) [2](screenshots/23-onboarding-2.jpg) [3](screenshots/24-onboarding-3.jpg) |
| Login | `(public)/login.tsx` | [view](screenshots/21-login.jpg) |
| OTP | `(public)/verify-otp.tsx` | code only |
| Home | `(protected)/home.tsx` | [412](screenshots/01-home.jpg) [360](screenshots/02-home-360.jpg) [server failing](screenshots/20-home-error.jpg) |
| Categories | `(protected)/categories.tsx` | [view](screenshots/03-categories.jpg) |
| Product list | `(protected)/samagri.tsx` | [412](screenshots/04-list.jpg) [360](screenshots/05-list-360.jpg) |
| Product details | `(protected)/samagri/[productId].tsx` | [412](screenshots/06-product.jpg) [360](screenshots/07-product-360.jpg) |
| Cart | `(protected)/cart.tsx` | [items](screenshots/08-cart.jpg) [price change](screenshots/09-cart-price-change.jpg) [empty](screenshots/10-cart-empty.jpg) |
| Checkout | `(protected)/order-review.tsx` | [view](screenshots/11-checkout.jpg) |
| Choose address | `(protected)/address-select.tsx` | [view](screenshots/12-address-select.jpg) |
| Add address (from Checkout) | `(protected)/address-create.tsx` | shares the address form |
| Saved addresses | `(protected)/addresses/index.tsx` | [view](screenshots/13-addresses.jpg) |
| Add/edit address | `(protected)/addresses/[addressId].tsx` | [view](screenshots/14-address-form.jpg) |
| Orders | `(protected)/orders/index.tsx` | [view](screenshots/15-orders.jpg) |
| Order details | `(protected)/orders/[orderId].tsx` | [view](screenshots/16-order-details.jpg) |
| Order confirmation | `(protected)/orders/confirmation/[orderId].tsx` | [view](screenshots/17-confirmation.jpg) |
| Profile | `(protected)/profile.tsx` | [view](screenshots/18-profile.jpg) |
| Session recovery | `src/features/session/SessionPending.tsx` | [view](screenshots/19-session-pending.jpg) |

Six Pandit screens also exist under `(protected)/pandits/`. They are deferred: keep them, do not redesign them, and keep them out of the primary navigation. There are no restaurant or cloud-kitchen screens.

---

## 2. Current font assessment

**Recommendation: keep Inter and add no new font.** It is clear at small sizes, supports ₹ and is already bundled. The problem is how it is used.

| Item | Today |
| --- | --- |
| Family | Inter everywhere. No duplicate font files |
| Files | 5 weights (400–800), about 1.7 MB in total |
| Sizes | 19 different sizes, from 9 to 40 |
| Weights in code | 800 × 73, 700 × 72, 600 × 41, 500 × 1, 400 × 1 |
| Weights that are not bundled | 300 × 8 and 900 × 5, so the phone substitutes another weight |
| Line height | About 173 styles set none |
| Letter spacing | Only in the logo and wordmark, which is fine |
| Shared text styles | None. Every screen sets its own |

| Text | Today | Problem |
| --- | --- | --- |
| Screen title | 22 left-aligned or 20 centred | Changes from screen to screen |
| Section heading | 18 | Same weight as nearby text, so it does not stand out |
| Product name | 13–16, bold | Competes with the price |
| Price | 16, 17, 18, 20 or 28 | No rule for when each is used |
| Button | 14–16, weight 700 or 800 | Heavy |
| Body and labels | 13–15 | Often bold |
| Small text | 9–11 in places | Too small to read comfortably |
| Back arrow | The character "‹" as 40 pt text | Alignment depends on the font; it should be an icon |

**Font scaling:** text can grow, but some containers cannot. `DharmaButton` is fixed at 44 or 52, and the phone and password fields at 52. Large text can be cut off there.

**Native builds only:** Inter is linked in `app.json`, so it appears in a native build and not in Expo Go. Judge typography on a development or release build.

---

## 3. Existing component inventory

| Need | What exists | Action |
| --- | --- | --- |
| Buttons | `DharmaButton` (5 variants), a separate pill button in `StateViews`, several private buttons | Keep `DharmaButton`, move the others onto it |
| Search | `DharmaSearchBar`, used with two placeholders | Keep, one text |
| Inputs | `PhoneInput`, `PasswordInput`, a private `FormField` in `AddressForm`, `OtpInput` | New `TextField`. Keep `OtpInput` |
| Product card | `ProductCard`, plus a separate row on the list | One card |
| Category card | `CategoryCard` | Restyle |
| Banner | `PromotionalBanner` | Rebuild |
| Section heading | `SectionHeader` | Restyle |
| Price | None; formatted on each screen | New `Price` |
| Badge | `DharmaStatusBadge`, plus 3 separate "Default" badges | One badge |
| Quantity | `QuantityControl`, `QuantityStepper`, and a third in `CartItemCard` | One stepper |
| Chips | 3 versions | One chip |
| Bottom navigation | `BottomTabBar` through `MarketplaceTabBar` | Restyle |
| Header | `ScreenHeader`, `ShopHeader`, `MarketplaceHeader`, plus titles written on screens | One screen header and one Home header |
| Address display | 4 versions | One `AddressCard` |
| Message box | Several private versions | One `Notice` |
| Confirmation | 4 inline panels (log out, cancel order, delete address, give up order) | One `ConfirmDialog` |
| Modal, toast | None | New `ConfirmDialog` and `Toast` |
| Skeleton | `Skeleton`, static | Keep, add shapes for the list and details |
| Empty and error | `EmptyState`, `ErrorState`, separate `EmptyCart` | One layout |
| Icons | `LineIcon` (15 icons) and `icons.tsx` (821 lines, another style) | Keep `LineIcon`, extend it |

`HomeHeader`, `HomeGreeting`, `ExploreServices` and `UpcomingBooking` are used only by tests. Seven icons in `icons.tsx` are not used. Removing them is optional and should be a separate change.

---

## 4. Screen-by-screen issues

**High** = misleads or blocks a customer. **Medium** = slows them down. **Low** = polish.

| Screen | Issue | Level |
| --- | --- | --- |
| Login | Login is by OTP only, but the screen offers a password, "Login", "Remember me", "Forgot Password?" and "Sign Up". None of them works, and the main button leads to a refusal | **High** |
| Onboarding | Promotes Pandits and vegetarian restaurants, which are deferred | **High** |
| Onboarding | Claims nobody has approved: "Verified & experienced", "Fast & reliable delivery", "Secure Payments", "Live Tracking", "24/7 Support" | **High** |
| Onboarding | Emoji and drawings do not match the photo style. `OnboardingComponents.tsx:272` uses `absoluteFillObject`, which React Native no longer has, so decorative rings are misplaced on Android and the type check fails | Medium |
| Home | The bell only opens "Notifications are not available yet" | **High** |
| Home | The greeting pushes products off the first screen at 360 × 640, and the banner repeats its subtitle | Medium |
| Home | The location is cut off at 360 ("Hyderaba…") | Medium |
| Home | With a small catalogue, the carousel, grid and festival sections repeat the same products | Medium |
| Home | When the server fails, placeholders were still showing after 7.5 seconds because of automatic retries | Medium |
| Categories | Different title position from Cart and Checkout | Low |
| Product list | One request per typed letter: 7 for "incense" | **High** |
| Product list | No "All" chip. A spinner is shown where other screens use placeholders | Medium |
| Product list | Under two products fit at 360 × 640, and the stepper wraps below the price | Medium |
| Product details | The header says "Product Details", not the product name | Low |
| Product details | The quantity selector shows 1 beside "2 in your cart", and the price appears twice | Medium |
| Cart | A back arrow on a main tab. "Clear" empties the cart without asking | Medium |
| Cart | "₹899" in one place and "₹899.00" in another | Medium |
| Checkout | One address takes 8 lines. The total is not beside "Place Order" | Medium |
| Checkout | No payment method is shown | Decision, see below |
| Addresses | "Add New Address" is a secondary button on one screen and primary on another | Low |
| Address form | 9 fields. Country is typed as the code "IN", and the keyboard's next key does not move to the next field | Medium |
| Orders | "Out for Delivery" is neutral grey, like an inactive status | Medium |
| Order details | Shows the internal SKU. No progress view | Low |
| Confirmation | Address format differs from Checkout | Low |
| Profile | "Name: Not provided" on an almost empty screen | Low |
| Session recovery | Different logo from the header. "Log Out" is close to "Try Again" | Low |
| All | "Out of stock" and "Out of Stock" are both used | Low |
| All | Server error titles are shown as they arrive. Every 401 says the verification code is invalid, even when that is not the cause | Medium |

### Text review

| Today | Proposed |
| --- | --- |
| "Search pooja samagri..." and "Search items..." | "Search pooja samagri" |
| "Search Dharma services and products" (screen reader) | "Search pooja samagri" |
| "Out of stock" / "Out of Stock" | "Out of stock" |
| "Clear" | "Clear cart", followed by "Remove all items from your cart?" |
| "₹0" for delivery | **Unchanged until you decide.** "Free delivery" would be a promise |
| "Name: Not provided" | Hide the row when there is no name |

Labels already covered by tests, such as "View All", "My Cart" and "Proceed to Checkout", can stay.

---

## 5. Proposed typography scale

All Inter. Weights are 400, 500, 600 and 700 only.

| Style | Size / line | Weight | Used for |
| --- | --- | --- | --- |
| `display` | 24 / 32 | 700 | Onboarding, login, confirmation |
| `title` | 20 / 26 | 700 | Screen titles, banner title |
| `heading` | 18 / 24 | 700 | Section headings, dialog titles |
| `bodyStrong` | 15 / 22 | 600 | Order number, address name, totals |
| `body` | 15 / 22 | 400 | Descriptions, input text, placeholders |
| `label` | 14 / 20 | 500 | Product names, field labels, chips |
| `button` | 15 / 20 | 600 | Buttons. 14 / 20 for the small size |
| `small` | 13 / 18 | 400 | Banner subtitle, helper and error text |
| `caption` | 12 / 16 | 500 | Tab labels, badges, dates. **Smallest size allowed** |

**Price:** 16 / 22 at 700 on cards and in the cart, 22 / 28 at 700 on product details, 18 / 24 at 700 for the order total. One rule for paise: hide them when they are zero (₹899), show both digits otherwise (₹899.50).

**Letter spacing:** 0, except the logo. **Scaling:** stay on, with no global limit. Tab labels may be limited to 1.3× because five must fit in one row; screen readers still read them in full.

Dropping the 800 file saves about 0.3 MB, but only after nothing uses it.

---

## 6. Proposed design tokens

### Colour

| Token | Now | Proposed |
| --- | --- | --- |
| Primary | `#7A1F3D` | unchanged |
| Saffron | `#F59E0B` | unchanged. Decoration only, never text on white |
| Green | `#3F8F4F` | unchanged. Icons and fills; use `#2C6437` for text |
| Background | `#FFFFFF` | unchanged |
| Soft background | `#F8F8F8`, `#F1F1F1` | `#F5F3F1` |
| Main text | `#222222` | `#252525` |
| Secondary text, on white | `#666666`, `#707070` | `#6B7280` |
| Secondary text, on soft background | same | **`#5F6673`** |
| Divider | `#EAEAEA` | `#E7E3DF` |
| Control border | `#EAEAEA` | `#8C8580` for inputs |
| Error text | `#B91C1C` | unchanged |
| Warning text | `#92400E` | unchanged |

The approved `#6B7280` is readable on white but just misses the accessibility minimum of 4.5 on the approved soft background:

| Pair | Contrast | Result |
| --- | --- | --- |
| `#252525` on white / `#F5F3F1` | 15.33 / 13.85 | Pass |
| `#6B7280` on white | 4.83 | Pass |
| `#6B7280` on `#F5F3F1` | **4.37** | **Fail** |
| `#5F6673` on white / `#F5F3F1` | 5.78 / 5.22 | Pass |
| Primary on white / `#F5F3F1` | 10.04 / 9.07 | Pass |
| Saffron on white | 2.15 | Fail for text |
| Saffron on burgundy | 4.68 | Pass |
| Green `#3F8F4F` on white | 4.0 | Fail for small text |
| `#8C8580` on white | 3.63 | Pass for borders (minimum 3) |

### Size and shape

| Token | Value |
| --- | --- |
| Spacing | 4, 8, **12 (new)**, 16, 24, 32, 40, 48 |
| Screen side margin | 16 |
| Radius | 8 badges · 12 buttons, inputs, chips, cards · 16 banner, dialog · full for dots only |
| Shadow | None on cards (use a divider) · small on sticky bars · medium on dialogs and toasts |
| Icon | 20 inside controls, 24 in navigation and headers |
| Button minimum height | 52 main, 44 small. **Minimum, not fixed**, so text can grow |
| Input minimum height | 52. Search 48 |
| Touch target | At least 44 × 44, with 48 preferred on Android |
| Motion | 150 ms for press, 200 ms for dialogs and toasts. None when the phone asks for reduced motion |

---

## 7. Proposed component architecture

```
src/design-system/
  tokens.ts            colours, spacing, radius, shadow, sizes
  typography.ts        the text styles from section 5
  Text.tsx             <Text variant="title">
  Button.tsx           the current DharmaButton, restyled, same props
  TextField.tsx        label, helper, error; used by phone and address
  SearchField.tsx      Chip.tsx         Badge.tsx
  QuantityStepper.tsx  Price.tsx        Icon.tsx (extended LineIcon)
  ScreenHeader.tsx     BottomTabBar.tsx SectionHeader.tsx
  Notice.tsx           ConfirmDialog.tsx Toast.tsx
  Skeleton.tsx         StateViews.tsx
src/features/marketplace/
  HomeHeader  PromoBanner  CategoryCard  ProductCard  ProductGrid  CartBar
src/features/addresses/  AddressCard  AddressForm
src/features/orders/     OrderCard  OrderProgress
```

**Rules**

1. Design-system components know nothing about products, orders or the API.
2. Screens use tokens and text styles, with no colour codes or font sizes of their own. A lint rule can enforce this later.
3. Hooks, stores and API files stay as they are. This is a visual layer on top.
4. No new package. React Native's `Modal`, `Animated` and `AccessibilityInfo`, plus the installed `react-native-svg`, cover everything here.

| Component | States and behaviour |
| --- | --- |
| Button | Main: burgundy with white text. Secondary: white with burgundy border. Text only: for minor actions. Each has pressed, disabled and loading states; loading keeps the width |
| Stepper | "Add" becomes − 1 +. At 1, minus removes the item, as it does today. The number is announced when it changes |
| Dialog | Title, one sentence, two buttons. Android Back means cancel. For destructive actions the safe choice comes first |
| Toast | Short confirmations such as "Address saved". Never for errors that need action, and never the only sign of a result |
| Notice | Info, warning and error, each with an icon and text, not colour alone |

---

## 8. Home banner design concepts

![Banner concepts](mockups/banners.jpg)

| | Concept 1 | Concept 2 | Concept 3 |
| --- | --- | --- | --- |
| Title | Bring Divinity to Your Home | Make Every Pooja Special | Celebrate Every Occasion |
| Subtitle | Everything you need for your daily pooja. | Discover your daily pooja essentials. | Find everything for your special celebrations. |
| Button | Shop Now | Explore Collection | Explore Now |
| Opens | Full product list | Product list for a category you choose | Product list for a category you choose |
| Photo | Diya being lit beside flowers | Kumkum in a brass bowl, with flowers | Clay diyas on a brass plate |

**Layout:** the text always sits on solid burgundy. The photo fills the right side and fades into the burgundy only after the text ends, so text never covers a product or a religious object. White on burgundy is 10.04:1.

**Links:** the catalogue has no "daily" or "festival" collection. A banner can only open the full list, a category or a search. If the chosen category is missing or empty, the banner should open the full list.

**Recommendation:** start with **one banner, concept 1**. It matches the brand message and needs no new collection. Add the others when their final photos and links are approved.

**If several are used:** swipe by hand, no automatic movement, and dots below the banner. The next banner's photo loads after the first is shown. Banners stay inside the app, because there is no promotions API; changing one needs an app update.

---

## 9. Banner image specifications and asset requirements

### Specification

| Item | Requirement |
| --- | --- |
| Original supplied | 16:9, at least 2400 × 1350, JPEG or PNG, sRGB |
| File in the app | 1600 × 900 JPEG, 300 KB or less |
| Subject position | Right 45 % of the picture |
| Left half | Calm and without important detail, because burgundy covers it |
| Vertical safe area | Keep the subject in the middle 70 % |
| Display size | About 380 × 193 on a 412 screen and 328 × 193 on a 360 screen. The height grows with large text |
| Crop | Fills the frame, with a focus point stored for each photo |
| Must not contain | Text, logos, watermarks, prices, visible brands, AI-made or 3D content |
| Records | Source, photographer, licence and date, in `docs/ux/image-assets.md` |

### Candidate photos (for approval; not added to the app)

| Concept | Source | Licence | Limits |
| --- | --- | --- | --- |
| 1 | ["Lighting incense!" by Framedtwinkles](https://commons.wikimedia.org/wiki/File:Lighting_incense!.jpg), 5760 × 3840 | CC0 | Shows a Ganesha tealight, not a home mandir. Check you are comfortable with a deity beside a sales button |
| 2 | [WordPress photo by romankhadka](https://wordpress.org/photos/photo/2136a0b3d1/), 4284 × 5712 | CC0 | Portrait shape. No diya or incense visible |
| 3 | [WordPress photo by chhapoliya](https://wordpress.org/photos/photo/65465bf4ba/), 6000 × 4000 | CC0 | Also used for the Diyas category, so it would repeat on Home |

CC0 covers copyright, not trademarks or the rights of people shown. The photos above show at most a hand.

### Still missing

| Asset | Why | How to get it |
| --- | --- | --- |
| Home mandir with thali, brass diya and flowers in warm natural light | Exactly what concept 1 asks for. No suitable free photo was found | A Dharma photo shoot, or a licensed stock photo |
| Brass diya, incense, kumkum and flowers together | Exactly what concept 2 asks for | Same |
| Family or festive celebration at home | Exactly what concept 3 asks for | Same. People shown must have signed a release |
| Photos of the **actual products sold** | The current product photos are illustrative, not the real items | Dharma shoot, square, at least 1200 × 1200, plain background |

The last row matters most. A customer who receives something different from the photo may have a fair complaint.

---

## 10. Screen redesign recommendations

![Home and product list](mockups/screens.jpg)

**Home.** Header with delivery location and the Dharma wordmark; search; banner; four categories in a row; two-column products. Remove the greeting and bell. Show a second product section only when it contains different products. On 360 × 640 the first products become visible.

**Categories.** Two-column photo cards with the same header as other main tabs.

**Product list.** Two-column grid, "All" as the first chip, the number of products, placeholders while loading, and a cart bar when the cart has items. Search waits about 300 ms.

> **Not possible today:** sorting, price filters, ratings, discounts, pack sizes and stock counts. The products API accepts only category, search and page. Sorting in the app would order only the pages already loaded and give wrong results, so none of these is in the design.

**Product details.** Large photo, name, price, availability, description and shop. One bottom bar: "Add to Cart", or the stepper with "View Cart" if it is already in the cart. The price appears once.

**Cart.** No back arrow, left-aligned title, "Clear cart" with confirmation, smaller item rows, and a bottom bar with the total and "Proceed to Checkout". The price-change approval step keeps its behaviour exactly.

**Checkout.** Address in 3 or 4 lines with "Change"; items; price summary; bottom bar with the total and "Place Order". The confirmation of uncertain orders is unchanged.

**Addresses.** One address card everywhere. In the form, group the fields (contact, address, area), join city and PIN in one row, show "India" while still sending `IN`, move to the next field from the keyboard, and scroll to the first error. Validation rules do not change.

**Orders and order details.** Clear status colours with text, date and total. A step view made from the current status only. It shows no times, because the API does not provide them. The list cannot show product names or photos for the same reason. Hide the SKU.

**Order confirmation.** Success icon, order number, address, total, then "View Order" and "Continue Shopping".

**Profile.** A simple menu: Orders, Saved Addresses, Log Out with a dialog. No rows for features that do not exist.

**Session recovery.** Same wordmark as Home, "Try Again" as the main button, and "Log Out" as a text button set apart. Behaviour unchanged.

**Login and OTP.** Phone number and one button, "Continue with OTP". Remove the password area and the links that do not work.

**Onboarding.** Cut to one or two Pooja Samagri screens with real photos and only true statements, for example "Order pooja samagri online" and "Track your order status".

---

## 11. Accessibility improvements

| Area | Change |
| --- | --- |
| Contrast | Use the pairs from section 6 and extend `contrast.test.ts` to cover each one |
| Large text | Replace fixed heights with minimum heights. Check at 1.0, 1.3 and 2.0 |
| Touch | 44 × 44 minimum. In a 108-wide stepper each button is 36 wide, so extend its touch area outwards and check it on a device |
| Labels | Every icon button has a name. Steppers include the product name, as "Add … to cart" does now |
| Headings | Mark screen titles and section headings as headings |
| Changes | Announce quantity, errors and toasts |
| Errors | Icon and text beside the field, not only a red border. Move focus to the first error |
| Android Back | Closes a dialog first, then goes back. No screen should trap the user |
| Keyboard | Fields and the main button stay visible. The correct keyboard for each field |
| Safe areas | Bottom bars stay above the gesture bar |
| Motion | Respect the reduced-motion setting |
| Loading | Limit retries when loading lists, so an error with "Try Again" appears sooner. Keep all retry rules for placing orders unchanged |

---

## 12. Exact files expected to change

Paths are under `dharma/mobile`. The backend, admin portal, database and API contracts are not touched.

**New**

- `src/design-system/`: `typography.ts`, `Text.tsx`, `TextField.tsx`, `Chip.tsx`, `Price.tsx`, `Notice.tsx`, `ConfirmDialog.tsx`, `Toast.tsx`
- `src/features/marketplace/`: `ProductGrid.tsx`, `CartBar.tsx`, `banners.ts`
- `src/features/addresses/AddressCard.tsx`, `src/features/orders/OrderProgress.tsx`, `src/hooks/useDebouncedValue.ts`
- `assets/marketplace/banner/`: approved photos only
- Tests for each new component

**Changed: design system**

- `src/design-system/`: `tokens.ts`, `index.ts`, `DharmaButton.tsx`, `DharmaStatusBadge.tsx`, `HomeComponents.tsx`, `LineIcon.tsx`, `PhoneInput.tsx`, `OtpInput.tsx`, `Skeleton.tsx`, `StateViews.tsx`, `DharmaLogo.tsx`, `OnboardingComponents.tsx`

**Changed: features**

- `src/features/marketplace/`: `MarketplaceHeader.tsx`, `MarketplaceTabBar.tsx`, `ProductCard.tsx`, `ProductCarousel.tsx`, `ProductGallery.tsx`, `QuantityControl.tsx`, `QuantityStepper.tsx`, `ScreenHeader.tsx`, `ShopHeader.tsx`, `SectionHeader.tsx`, `CategoryCard.tsx`, `PromotionalBanner.tsx`, `marketplaceImages.ts`, `homeSections.ts`
- `src/features/cart/`: `CartItemCard.tsx`, `PriceSummary.tsx`, `PriceChangeNotice.tsx`, `EmptyCart.tsx`
- `src/features/orders/`: `OrderCard.tsx`, `OrderStatusFilter.tsx`, `PendingOrderNotice.tsx`, `addressFormat.ts`
- `src/features/addresses/AddressForm.tsx`, `src/features/session/LogOut.tsx`, `src/features/session/SessionPending.tsx`
- `src/utils/money.ts` (display format only), `src/api/errors.ts` (message text only)

**Changed: screens**

- `app/(onboarding)/`: `onboarding-1.tsx`, `onboarding-2.tsx`, `onboarding-3.tsx`
- `app/(public)/`: `login.tsx`, `verify-otp.tsx`
- `app/index.tsx`
- `app/(protected)/`: `home.tsx`, `categories.tsx`, `samagri.tsx`, `samagri/[productId].tsx`, `cart.tsx`, `order-review.tsx`, `address-select.tsx`, `address-create.tsx`, `addresses/index.tsx`, `addresses/[addressId].tsx`, `orders/index.tsx`, `orders/[orderId].tsx`, `orders/confirmation/[orderId].tsx`, `profile.tsx`

**Documentation:** `docs/ux/image-assets.md`

**Possible removals, each needing separate approval:** `PasswordInput.tsx`, unused parts of `HomeComponents.tsx` and `icons.tsx`, old product SVG files, the Inter 800 file.

**Must not change**

- `src/api/client.ts`, `config.ts`, `cart.ts`, `orders.ts`, `addresses.ts`, `catalog.ts`
- `src/auth/*`, `src/utils/idempotencyKey.ts`
- `src/features/orders/checkoutStore.ts`, `checkoutAttemptStorage.ts`, `orderReview.ts`, `useCancelOrder.ts`
- `src/features/cart/useCart*.ts`, `src/features/addresses/useAddressChanges.ts`
- `app/(protected)/_layout.tsx`, `package.json`, `app.json`, `android/`, the Pandit screens

---

## 13. Existing tests that must remain green

The last full run, after the photo change and before this audit, passed **471 of 471**. ESLint had 0 errors and 1 older warning. Tests were not rerun for this report because no code changed.

The type check already fails for two older reasons: a TypeScript 6 deprecation of `baseUrl`, and `absoluteFillObject` at `OnboardingComponents.tsx:272`. The second is fixed in phase 5 below. The first is a configuration change that needs its own approval.

**Protect behaviour: these should pass without editing**

- `tests/api/*` (5 files), `src/auth/__tests__/store.test.ts`, `tests/auth/offline-session.test.tsx`
- `tests/app/`: `checkout-flow`, `checkout-store`, `price-change`, `cart-changes`, `order-review`, `order-review-helpers`, `orders-flow`, `orders-helpers`, `addresses-flow`, `protected-layout`, `index`, `verify-otp`, `remote-product-image`
- All Pandit tests: `pandits`, `pandit-detail`, `pandit-images`, `home-pandits-nav`, `available-times`, `availability`, `service-selection`

If one of these fails, treat it as a bug in the redesign first. Some find controls by label or role, so a new confirmation step can legitimately need one extra press; each such edit must be listed for review.

**Tied to text or layout: a deliberate change needs a reviewed test edit**

| Test | Depends on |
| --- | --- |
| `home.test.tsx`, `components.test.tsx` | "Namaste", "Notifications" |
| `home`, `product-details`, `samagri` | "View All" |
| `home`, `samagri`, `checkout-screens` | "Add … to cart" |
| `cart.test.tsx` | "My Cart", "Proceed to Checkout" |
| `cart-changes.test.tsx` | "Shop Now", "Proceed to Checkout" |
| `price-change.test.tsx` | "Proceed to Checkout" |
| `login.test.tsx` | "Continue with OTP", password controls |
| `onboarding.test.tsx` | "Trusted Pandits", "24/7 Support" |
| `samagri.test.tsx` | Search, once the 300 ms wait is added |
| `marketplace-images.test.tsx`, `product-gallery.test.tsx` | Banner image, 300 × 300 photo frame |
| `contrast.test.ts` | Token names; must be extended |
| `orders-screens`, `order-confirmation` | Status and address text |

**New tests needed:** text styles, stepper, dialog with Android Back, toast, one request per search, banner link and fallback, price format, large-text layout.

---

## 14. Recommended implementation phases

Each phase ends with the full tests, screenshots at 360 and 412, a short report and your approval before the next.

| Phase | Work | Customer sees | Risk |
| --- | --- | --- | --- |
| **1. Foundation** | Tokens, text styles, icons, buttons, fields, chips, badges, notices, stepper, dialog, toast | Small colour and text changes | Medium: touches every screen |
| **2. Home and banner** | Header, search, banner, categories, product card, tab bar | New Home | Low |
| **3. Browse** | Categories, product list with search delay, product details | New shopping screens | Low |
| **4. Buy** | Cart, Checkout, addresses, confirmation | New purchase flow, same rules | **High**: do alone, with no logic change |
| **5. Account and first use** | Orders, Profile, login, OTP, onboarding, session recovery | Honest first use | Medium |
| **6. Device check** | Real Android phone or emulator: small screen, large text, TalkBack, Back, keyboard, slow network | Fixes only | Low |

The misleading login and onboarding content could be corrected before phase 1 as a small separate change. It should be fixed before any public release.

---

## Decisions needed

| # | Decision | Recommendation |
| --- | --- | --- |
| 1 | Approve the design system in sections 5–7? | Yes, including `#5F6673` for secondary text on soft backgrounds |
| 2 | One banner or three? | One, concept 1 |
| 3 | Use the candidate photo, or wait for a real home mandir photo? | Use the candidate for now, if the Ganesha image is acceptable to you, and plan a shoot |
| 4 | Remove the notification bell until notifications exist? | Yes |
| 5 | Remove the password controls from login, and the deferred services and unapproved claims from onboarding? | Yes |
| 6 | Should Checkout name a payment method? | Only after the open payment question from the Android release Stage 1 report is answered |

Sorting, filters, ratings and pack sizes would need backend work and are outside this proposal.

**No implementation will start until you approve it.**
