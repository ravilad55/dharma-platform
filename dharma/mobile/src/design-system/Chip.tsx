import React from "react";
import { Pressable, StyleSheet, Text } from "react-native";

import { borderRadius, colors, spacing } from "./tokens";
import { typography } from "./typography";

/** One choice of a filter row. */
export function Chip({ label, selected, onPress, accessibilityLabel, testID }: { label: string; selected: boolean; onPress: () => void; accessibilityLabel?: string; testID?: string }) {
  return (
    <Pressable testID={testID} accessibilityRole="button" accessibilityLabel={accessibilityLabel ?? label} accessibilityState={{ selected }} aria-selected={selected} onPress={onPress} style={({ pressed }) => [styles.chip, selected && styles.selected, pressed && styles.pressed]}>
      <Text style={[styles.text, selected && styles.selectedText]}>{label}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  chip: { minHeight: 44, minWidth: 44, alignItems: "center", justifyContent: "center", paddingHorizontal: spacing.md, borderRadius: borderRadius.md, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  selected: { backgroundColor: colors.primary, borderColor: colors.primary },
  pressed: { opacity: 0.8 },
  text: { ...typography.label, color: colors.text },
  selectedText: { color: colors.white },
});
