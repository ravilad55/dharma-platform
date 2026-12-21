import React from "react";
import { Pressable, type StyleProp, StyleSheet, Text, View, type ViewStyle } from "react-native";

import { LineIcon } from "./LineIcon";
import { borderRadius, colors } from "./tokens";
import { typography } from "./typography";

type StepperProps = {
  quantity: number;
  onLess: () => void;
  onMore: () => void;
  lessLabel: string;
  moreLabel: string;
  lessDisabled: boolean;
  moreDisabled: boolean;
  quantityLabel: string;
  quantityTestID?: string;
  /** Burgundy and narrow, for the small space of a product card. */
  compact?: boolean;
  style?: StyleProp<ViewStyle>;
};

/** Minus, quantity and plus: the same control on cards, on a product and in the cart. What a press does is up to the screen. */
export function Stepper({ quantity, onLess, onMore, lessLabel, moreLabel, lessDisabled, moreDisabled, quantityLabel, quantityTestID, compact = false, style }: StepperProps) {
  const iconColor = compact ? colors.white : colors.primary;
  // The narrow buttons reach over the number: Android ignores touches outside the parent.
  return (
    <View style={[styles.stepper, compact && styles.compact, style]}>
      <Pressable accessibilityRole="button" accessibilityLabel={lessLabel} accessibilityState={{ disabled: lessDisabled }} disabled={lessDisabled} onPress={onLess} hitSlop={compact ? { right: 8 } : undefined} style={({ pressed }) => [styles.step, compact && styles.compactStep, (lessDisabled || pressed) && styles.dimmed]}>
        <LineIcon name="minus" size={18} color={iconColor} />
      </Pressable>
      <Text testID={quantityTestID} style={[styles.quantity, compact && styles.compactQuantity]} accessibilityLabel={quantityLabel} accessibilityLiveRegion="polite" maxFontSizeMultiplier={compact ? 1.4 : undefined}>{quantity}</Text>
      <Pressable accessibilityRole="button" accessibilityLabel={moreLabel} accessibilityState={{ disabled: moreDisabled }} disabled={moreDisabled} onPress={onMore} hitSlop={compact ? { left: 8 } : undefined} style={({ pressed }) => [styles.step, compact && styles.compactStep, (moreDisabled || pressed) && styles.dimmed]}>
        <LineIcon name="plus" size={18} color={iconColor} />
      </Pressable>
    </View>
  );
}

const styles = StyleSheet.create({
  stepper: { minWidth: 128, minHeight: 46, flexDirection: "row", alignItems: "center", justifyContent: "space-between", borderRadius: borderRadius.md, borderWidth: 1, borderColor: colors.controlBorder, backgroundColor: colors.white },
  compact: { minWidth: 108, minHeight: 44, borderWidth: 0, backgroundColor: colors.primary },
  step: { width: 44, height: 44, alignItems: "center", justifyContent: "center" },
  compactStep: { width: 36 },
  dimmed: { opacity: 0.4 },
  quantity: { ...typography.bodyStrong, minWidth: 28, textAlign: "center", color: colors.text },
  compactQuantity: { color: colors.white },
});
