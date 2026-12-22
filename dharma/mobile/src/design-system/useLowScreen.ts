import { useWindowDimensions } from "react-native";

/** True on a phone with little height (for example 360 × 640). The pages before Home then use less room for the logo and photos, so their button stays in sight. */
export function useLowScreen(): boolean {
  return useWindowDimensions().height < 720;
}
