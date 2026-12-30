import React from "react";
import type { StyleProp, ViewStyle } from "react-native";
import Svg, { Path } from "react-native-svg";

import { decorative } from "./decorative";
import { colors } from "./tokens";

/** Outlines on a 24 x 24 grid, all with the same stroke. */
const paths = {
  home: "M3.5 10.8 12 3.8l8.5 7v8.4a1.3 1.3 0 0 1-1.3 1.3H4.8a1.3 1.3 0 0 1-1.3-1.3zM9.5 20.5v-6h5v6",
  grid: "M4 5.2A1.2 1.2 0 0 1 5.2 4h4.1v6.5H4zM13.7 4h5.1A1.2 1.2 0 0 1 20 5.2v5.3h-6.3zM4 14.5h5.3V20H5.2A1.2 1.2 0 0 1 4 18.8zM13.7 14.5H20v4.3a1.2 1.2 0 0 1-1.2 1.2h-5.1z",
  cart: "M2.5 4h2.3l2.4 11.2h10.6L20.5 7.2H5.5M9 20.2a1.2 1.2 0 1 0 0-2.4 1.2 1.2 0 0 0 0 2.4M16.5 20.2a1.2 1.2 0 1 0 0-2.4 1.2 1.2 0 0 0 0 2.4",
  orders: "M5.5 8h13l1 12.5h-15zM8.7 10.5V7a3.3 3.3 0 0 1 6.6 0v3.5",
  profile: "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8M4.5 20.5c.6-3.7 3.6-5.7 7.5-5.7s6.9 2 7.5 5.7z",
  bell: "M6 16.5V10.5a6 6 0 0 1 12 0v6l1.5 1.5h-15zM10 20.7a2.2 2.2 0 0 0 4 0",
  search: "M10.8 17.6a6.8 6.8 0 1 0 0-13.6 6.8 6.8 0 0 0 0 13.6M15.8 15.8l4.7 4.7",
  pin: "M12 21s7-6 7-11a7 7 0 0 0-14 0c0 5 7 11 7 11zM12 12.5a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5",
  "chevron-down": "M6 9.5l6 6 6-6",
  "chevron-left": "M14.5 5.5L8 12l6.5 6.5",
  "chevron-right": "M9.5 6l6 6-6 6",
  close: "M6 6l12 12M18 6L6 18",
  check: "M5 12.5l4.5 4.5L19 7.5",
  alert: "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18M12 7.8v5M12 16.2v.1",
  trash: "M4.5 7h15M9.5 7V4.5h5V7M6.5 7l.8 13h9.4l.8-13M10.3 10.5v6M13.7 10.5v6",
  shop: "M4.5 10.5v9h15v-9M3.5 9.2 5.3 4.5h13.4l1.8 4.7a2.8 2.8 0 0 1-5.6 0 2.9 2.9 0 0 1-5.8 0 2.8 2.8 0 0 1-5.6 0M9.8 19.5v-5h4.4v5",
  plus: "M12 5.5v13M5.5 12h13",
  minus: "M5.5 12h13",
  logout: "M14 4.5H5.5v15H14M10 12h10.5M17 8.5l3.5 3.5-3.5 3.5",
  bowl: "M3.5 11h17a8.5 8.5 0 0 1-5.5 8v1.5H9V19a8.5 8.5 0 0 1-5.5-8zM9.5 7.8c-1-1.2 1-2.1 0-3.5M13.5 7.8c-1-1.2 1-2.1 0-3.5",
  chef: "M7 13.3a3.7 3.7 0 0 1 .4-7.3 5 5 0 0 1 9.2 0 3.7 3.7 0 0 1 .4 7.3V20H7zM7 16.6h10",
  clock: "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18M12 7v5.2l3.3 2",
  filter: "M4 7h9M17 7h3M4 17h3M11 17h9M15 9.2a2.2 2.2 0 1 0 0-4.4 2.2 2.2 0 0 0 0 4.4M9 19.2a2.2 2.2 0 1 0 0-4.4 2.2 2.2 0 0 0 0 4.4",
  cash: "M3.5 6.5h17v11h-17zM12 14.5a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5M6.5 12h.01M17.5 12h.01",
  card: "M4.5 5.5h15a1.5 1.5 0 0 1 1.5 1.5v10a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17V7a1.5 1.5 0 0 1 1.5-1.5zM3 10h18M6.5 15h4",
  diya: "M3.5 13.5h17c-.6 3.8-4 6-8.5 6s-7.9-2.2-8.5-6zM12 3.5c2.6 3 2.6 5.6 0 7-2.6-1.4-2.6-4 0-7z",
} as const;

export type LineIconName = keyof typeof paths;

/** Decorative: the control around it carries the label. */
export function LineIcon({ name, size = 24, color = colors.text, filled = false, style }: { name: LineIconName; size?: number; color?: string; filled?: boolean; style?: StyleProp<ViewStyle> }) {
  return (
    <Svg width={size} height={size} viewBox="0 0 24 24" fill="none" style={style} {...decorative}>
      <Path d={paths[name]} stroke={color} strokeWidth={1.8} strokeLinecap="round" strokeLinejoin="round" fill={filled ? color : "none"} fillOpacity={filled ? 0.14 : 0} />
    </Svg>
  );
}
