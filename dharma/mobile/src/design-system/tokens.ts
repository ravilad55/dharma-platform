/**
 * Dharma Customer Design System Tokens
 * Source: docs/ux/design-system.md (white marketplace theme)
 */

export const colors = {
  primary: "#7A1F3D",
  primaryHover: "#661932",
  primaryActive: "#541328",
  primaryLight: "#FBF2F4",
  saffron: "#F59E0B",
  saffronLight: "#FEF3C7",
  /** Drawings only. As text it is too light, also on saffronLight. */
  saffronDark: "#D97706",
  /** Text on saffronLight or white. */
  saffronText: "#92400E",
  /** Background of every screen. The names are older than the white theme. */
  warmCream: "#FFFFFF",
  /** Soft background of chips and icon circles. */
  warmCreamLight: "#F5F3F1",
  /** Skeletons and image placeholders. */
  warmCreamDark: "#F5F3F1",
  green: "#3F8F4F",
  greenLight: "#EBF5EE",
  /** Text on greenLight or white; green itself is for outlines and fills. */
  greenText: "#2C6437",
  text: "#252525",
  /** Secondary text on white. Too light on a tinted background: use textOnSoft there. */
  textMuted: "#6B7280",
  textSubtle: "#6B7280",
  /** Secondary text on warmCreamLight, warmCreamDark and primaryLight. */
  textOnSoft: "#5F6673",
  /** Lines and card outlines. */
  border: "#E7E3DF",
  /** Outline of a control that nothing else marks, such as an input: 3:1 against white. */
  controlBorder: "#8C8580",
  borderHover: "#D4D4D4",
  borderFocus: "#7A1F3D",
  borderError: "#DC2626",
  error: "#DC2626",
  errorLight: "#FEF2F2",
  /** Error text on a tinted background. */
  errorText: "#B91C1C",
  white: "#FFFFFF",
  cardBackground: "#FFFFFF",
  transparent: "transparent",
} as const;

export const spacing = {
  xs: 4,
  sm: 8,
  md: 16,
  lg: 24,
  xl: 32,
  xxl: 40,
  xxxl: 48,
} as const;

export const borderRadius = {
  xs: 4,
  sm: 8,
  md: 12,
  lg: 16,
  xl: 24,
  full: 9999,
} as const;

export const shadows = {
  sm: {
    shadowColor: "#252525",
    shadowOffset: { width: 0, height: 1 },
    shadowOpacity: 0.05,
    shadowRadius: 3,
    elevation: 1,
  },
  md: {
    shadowColor: "#252525",
    shadowOffset: { width: 0, height: 4 },
    shadowOpacity: 0.08,
    shadowRadius: 8,
    elevation: 3,
  },
  lg: {
    shadowColor: "#7A1F3D",
    shadowOffset: { width: 0, height: 6 },
    shadowOpacity: 0.12,
    shadowRadius: 16,
    elevation: 6,
  },
} as const;
