import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import { borderRadius, colors, LineIcon } from "../../design-system";

/** How many units to add, at least one. There is no upper limit here: the server decides what it accepts. */
export function QuantityStepper({ quantity, disabled, onChange }: { quantity: number; disabled: boolean; onChange: (quantity: number) => void }) {
  const lessDisabled = disabled || quantity <= 1;
  return (
    <View style={styles.stepper}>
      <Pressable accessibilityRole="button" accessibilityLabel="Decrease quantity" accessibilityState={{ disabled: lessDisabled }} disabled={lessDisabled} onPress={() => onChange(Math.max(1, quantity - 1))} style={[styles.step, lessDisabled && styles.dimmed]}>
        <LineIcon name="minus" size={20} color={colors.primary} />
      </Pressable>
      <Text testID="quantity" style={styles.quantity} accessibilityLabel={`Quantity ${quantity}`} accessibilityLiveRegion="polite">{quantity}</Text>
      <Pressable accessibilityRole="button" accessibilityLabel="Increase quantity" accessibilityState={{ disabled }} disabled={disabled} onPress={() => onChange(quantity + 1)} style={[styles.step, disabled && styles.dimmed]}>
        <LineIcon name="plus" size={20} color={colors.primary} />
      </Pressable>
    </View>
  );
}

const styles = StyleSheet.create({
  stepper: { minWidth: 144, minHeight: 48, flexDirection: "row", alignItems: "center", justifyContent: "space-between", borderRadius: borderRadius.md, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  step: { width: 46, height: 46, alignItems: "center", justifyContent: "center" },
  dimmed: { opacity: 0.35 },
  quantity: { minWidth: 32, textAlign: "center", fontFamily: "Inter", fontSize: 17, fontWeight: "700", color: colors.text },
});
