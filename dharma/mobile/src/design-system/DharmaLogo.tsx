import React from "react";
import { StyleSheet, View, ViewStyle } from "react-native";
import Svg, { Defs, LinearGradient, Path, Stop } from "react-native-svg";

import { decorative } from "./decorative";
import { symbolPaths, wordPath, wordWidth } from "./logoPaths";
import { colors, spacing } from "./tokens";

type LogoVariant = "default" | "light";

interface DharmaLogoProps {
  size?: "small" | "medium" | "large";
  /** "light" is for a burgundy background. */
  variant?: LogoVariant;
  /** Symbol above the name, or beside it for a header. */
  layout?: "stacked" | "row";
  style?: ViewStyle;
}

const stacked = { small: { symbol: 64, word: 16 }, medium: { symbol: 92, word: 22 }, large: { symbol: 124, word: 28 } } as const;
const row = { small: { symbol: 30, word: 11 }, medium: { symbol: 40, word: 15 }, large: { symbol: 52, word: 20 } } as const;

const mainColor = (variant: LogoVariant) => (variant === "light" ? colors.white : colors.primary);

/** A flame in a lotus over a diya. `size` is the width. */
export function DharmaSymbol({ size, variant = "default" }: { size: number; variant?: LogoVariant }) {
  return (
    <Svg width={size} height={(size * 272) / 360} viewBox="0 0 360 272" {...decorative}>
      <Defs>
        <LinearGradient id="dharma-lotus" x1="0" y1="0" x2="0" y2="1">
          <Stop offset="0" stopColor="#F2700C" />
          <Stop offset="1" stopColor={colors.saffron} />
        </LinearGradient>
        <LinearGradient id="dharma-flame" x1="0" y1="0" x2="0" y2="1">
          <Stop offset="0" stopColor="#F9A60F" />
          <Stop offset="1" stopColor="#E9650A" />
        </LinearGradient>
      </Defs>
      <Path d={symbolPaths.lotus} fill="url(#dharma-lotus)" />
      <Path d={symbolPaths.flame} fill="url(#dharma-flame)" />
      <Path d={symbolPaths.core} fill="#FDE68A" />
      <Path d={symbolPaths.leaf} fill={mainColor(variant)} />
      <Path d={symbolPaths.body} fill={mainColor(variant)} />
      <Path d={symbolPaths.swoosh} fill={colors.saffron} />
    </Svg>
  );
}

/** The logo of the app. Screen readers read the name once. */
export function DharmaLogo({ size = "medium", variant = "default", layout = "stacked", style }: DharmaLogoProps) {
  const inRow = layout === "row";
  const { symbol, word } = (inRow ? row : stacked)[size];
  return (
    <View style={[inRow ? styles.row : styles.stacked, style]} accessible accessibilityRole="header" accessibilityLabel="Dharma">
      <DharmaSymbol size={symbol} variant={variant} />
      <Svg width={(word * wordWidth) / 100} height={word * 1.06} viewBox={`0 -3 ${wordWidth} 106`} {...decorative}>
        <Path d={wordPath} fill={mainColor(variant)} />
      </Svg>
    </View>
  );
}

const styles = StyleSheet.create({
  stacked: { alignItems: "center", gap: spacing.sm + 2 },
  row: { flexDirection: "row", alignItems: "center", gap: 6 },
});
