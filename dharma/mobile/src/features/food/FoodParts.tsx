import React from "react";
import { Pressable, type StyleProp, StyleSheet, Text, View, type ViewStyle } from "react-native";

import { borderRadius, colors, decorative, LineIcon, type LineIconName, spacing, typography } from "../../design-system";
import type { StateText, Tone } from "./foodText";

const toneColors: Record<Tone, string> = { yes: colors.greenText, no: colors.errorText, ask: colors.textMuted };
const toneIcons: Record<Tone, LineIconName> = { yes: "check", no: "close", ask: "alert" };

/** One state in words. The icon and the colour only repeat it. */
export function StateLine({ state, icon, testID, style }: { state: StateText; icon?: LineIconName; testID?: string; style?: StyleProp<ViewStyle> }) {
  return (
    <View style={[styles.line, style]} testID={testID}>
      <LineIcon name={icon ?? toneIcons[state.tone]} size={16} color={toneColors[state.tone]} style={styles.lineIcon} />
      <Text style={[styles.lineText, { color: toneColors[state.tone] }]}>{state.text}</Text>
    </View>
  );
}

/** The green mark of India, for the partner's own statement. An unknown mark is not shown. */
export function VegetarianMark({ mark, withText = false }: { mark: string; withText?: boolean }) {
  if (mark !== "vegetarian") return null;
  return (
    <View style={styles.veg} accessible accessibilityRole="image" accessibilityLabel="Vegetarian, according to the restaurant">
      <View style={styles.vegBox} {...decorative}>
        <View style={styles.vegDot} />
      </View>
      {withText ? <Text style={styles.vegText}>Vegetarian</Text> : null}
    </View>
  );
}

export function SoldOutLabel() {
  return <Text style={styles.soldOut}>Sold out</Text>;
}

export function PartnerStatement() {
  return <Text style={styles.statement}>Vegetarian marks are the restaurant&apos;s own statement. Dharma does not certify them. Prices are set by the restaurant and include taxes.</Text>;
}

/** Earlier data stay on the screen if they cannot be renewed. */
export function NotUpToDate({ message, onRetry }: { message: string; onRetry: () => void }) {
  return (
    <View style={styles.stale} testID="food-stale">
      <Text style={styles.staleText} accessibilityRole="alert">Not up to date. {message}</Text>
      <Pressable accessibilityRole="button" accessibilityLabel="Load again" onPress={onRetry} style={styles.staleButton}>
        <Text style={styles.staleAction}>Try Again</Text>
      </Pressable>
    </View>
  );
}

const styles = StyleSheet.create({
  line: { flexDirection: "row", alignItems: "flex-start", gap: 6 },
  lineIcon: { marginTop: 1 },
  lineText: { ...typography.small, flex: 1 },
  veg: { flexDirection: "row", alignItems: "center", gap: 6 },
  vegBox: { width: 16, height: 16, alignItems: "center", justifyContent: "center", borderWidth: 1.5, borderColor: colors.green, borderRadius: 3, backgroundColor: colors.white },
  vegDot: { width: 8, height: 8, borderRadius: 4, backgroundColor: colors.green },
  vegText: { ...typography.label, color: colors.greenText },
  soldOut: { ...typography.caption, alignSelf: "flex-start", overflow: "hidden", paddingHorizontal: spacing.sm, paddingVertical: 2, borderRadius: borderRadius.full, color: colors.errorText, backgroundColor: colors.errorLight },
  statement: { ...typography.small, color: colors.textMuted },
  stale: { flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingLeft: 12, borderRadius: borderRadius.md, backgroundColor: colors.saffronLight },
  staleText: { ...typography.small, flex: 1, paddingVertical: 12, color: colors.saffronText },
  staleButton: { minHeight: 44, justifyContent: "center", paddingHorizontal: 12 },
  staleAction: { ...typography.buttonSmall, color: colors.primary },
});
