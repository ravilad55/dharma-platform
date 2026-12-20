# Dharma Customer Design System

## Source tokens

Use the requirements tokens as the visual baseline:

| Token | Value | Usage |
|---|---|---|
| Primary | `#7A1F3D` | Primary CTA, active navigation, important headings |
| Saffron | `#F59E0B` | Spiritual accents, highlights, ratings |
| White | `#FFFFFF` | Main app background of the customer app (since 2026-12-20; before: warm cream `#FFF9F0`) |
| Soft background | `#F8F8F8` | Chips, icon circles, image placeholders |
| Green | `#3F8F4F` | Success, pure-veg, verified states |
| Text | `#222222` | Primary text |
| Secondary text | `#666666` | Captions, inactive tabs. 5.74:1 on white (before 2026-12-20: `#777777`, 4.48:1) |
| Placeholder text | `#707070` | Hints in input fields. 4.95:1 on white (before: `#9E9E9E`, 2.68:1) |
| Green text | `#2C6437` | Text of positive states. 6.31:1 on its light green |
| Saffron text | `#92400E` | Text on light saffron, 6.37:1 |
| Error text | `#B91C1C` | Error text on a tinted background, 5.91:1 on light red |
| Border | `#EAEAEA` | Inputs, cards, separators |

**Green as text (2026-12-15).** On white, `#3F8F4F` has a contrast of 3.99:1, and small text needs 4.5:1 (WCAG 2.2, criterion 1.4.3). The admin portal keeps the token for outlines and fills, but writes the text of status chips and outlined buttons in a darker shade of it, `#2C6437` (7.03:1). The token itself is unchanged. Since 2026-12-20 the customer app does the same, for green and for saffron (`mobile/tests/design-system/contrast.test.ts` checks the text colours against their backgrounds).

The table describes the customer app (`mobile/src/design-system/tokens.ts`). The names `warmCream…` in the code are older than the white theme.

Typography is Inter per the requirements. The weights 400, 500, 600, 700 and 800 are in `mobile/assets/fonts/` (SIL Open Font License, `OFL.txt`) and are linked by the `expo-font` plugin in `mobile/app.json`, for Android as one family with weights and for iOS by the family name in the files. Styles therefore keep `fontFamily: "Inter"` and `fontWeight`. The font is part of a native build (`expo prebuild` or EAS); Expo Go shows the system font. Images: [image-assets.md](image-assets.md). Use an 8-point spacing scale, 12-16px card radius, restrained shadows, and large thumb-friendly CTAs.

## Component inventory

Create one shared component contract for Buttons, Inputs, App Bars, Bottom Navigation, Bottom Sheets, Dialogs, Loaders, Skeletons, Empty/Error states, Confirmation views, Lists, Avatars, Badges, Ratings, Cards, address pickers, money summaries, status timelines, and accessible map overlays. Features compose these components; screens do not contain business logic.

## Interaction states

Every actionable component has default, pressed, disabled, loading, validation-error, and success/confirmation behavior. Async mutations prevent duplicate taps and surface a retry path. Use bottom sheets for filters and secondary actions as specified.

## Content and errors

Use plain customer language and localize all user-visible strings. Map API ProblemDetails error codes to safe messages. Never render stack traces, provider errors, tokens, or internal identifiers. Display public booking/order references only where appropriate.

## Accessibility

- Touch targets are at least 44 x 44 points, text has at least 4.5:1 contrast (WCAG 2.2, 1.4.3).
- Text grows with the system font size. Only the tab names (up to 120 %) and the numbers in badges (fixed) are limited, because their space is.
- Every icon-only action has a semantic label and tooltip/help where needed.
- Do not communicate status by color alone; combine label/icon/state.
- Support dynamic text sizing without clipping or changing control meaning.
- Ensure screen-reader order follows the visual task order.
- Provide reduced-motion behavior for countdowns, map updates, and transitions.

## Feature architecture mapping

```text
Screen -> feature view/hook -> TanStack Query or Zustand state
       -> repository -> Axios API client -> /api/v1 API
```

TanStack Query owns server state, caching, invalidation, pagination, and mutation status. Zustand owns small client-only state such as onboarding completion, transient navigation/filters, and cart UI state only where it is not duplicating server truth. React Hook Form plus Zod owns form interaction and client schema checks; the API remains authoritative.

## Testing expectations

Design-system components require unit/component tests for state and accessibility semantics. Critical journeys require integration/E2E coverage for authentication, booking/payment confirmation, ordering, and delivery tracking. Visual regression is recommended for tokens and core screens after a design system implementation exists.
