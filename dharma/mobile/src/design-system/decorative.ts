import { Platform } from "react-native";

const nativeProps = { accessibilityElementsHidden: true, importantForAccessibility: "no-hide-descendants" } as const;

/**
 * Hides a drawing from screen readers: `<Svg {...decorative}>`. On the web react-native-svg hands its props to the DOM element, which does
 * not know the names of Android and iOS.
 */
export const decorative: Partial<typeof nativeProps> = Platform.OS === "web" ? ({ "aria-hidden": true } as object) : nativeProps;
