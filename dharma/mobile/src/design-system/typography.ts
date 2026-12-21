/**
 * The text styles of the app. Screens use these instead of their own sizes. Only the weights 400 to 700 are used; the smallest size is 12.
 * Every style has a line height, so text does not jump between phones, and all of them grow with the system font size.
 */
const inter = (fontSize: number, lineHeight: number, fontWeight: "400" | "500" | "600" | "700") => ({ fontFamily: "Inter", fontSize, lineHeight, fontWeight }) as const;

export const typography = {
  /** Onboarding, login, confirmation. */
  display: inter(24, 32, "700"),
  /** Screen titles and the banner. */
  title: inter(20, 26, "700"),
  /** Section headings. */
  heading: inter(18, 24, "700"),
  bodyStrong: inter(15, 22, "600"),
  body: inter(15, 22, "400"),
  /** Product names, field labels, chips. */
  label: inter(14, 20, "500"),
  button: inter(15, 20, "600"),
  buttonSmall: inter(14, 20, "600"),
  small: inter(13, 18, "400"),
  /** Tab labels, badges, dates. */
  caption: inter(12, 16, "500"),
  price: inter(16, 22, "700"),
  priceTotal: inter(18, 24, "700"),
  priceLarge: inter(22, 28, "700"),
  /** Without a line height: Android moves the text of an input that has one. */
  input: { fontFamily: "Inter", fontSize: 15, fontWeight: "400" },
} as const;
