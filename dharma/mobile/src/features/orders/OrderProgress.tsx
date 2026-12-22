import React from "react";
import { StyleSheet, Text, View } from "react-native";

import { colors, spacing, typography } from "../../design-system";
import { getOrderStep, orderStepCount } from "./orderStatus";

/** How far an order is, from its present status alone. There are no times: the API does not give any. Nothing for a cancelled or unknown status. */
export function OrderProgress({ status }: { status: number }) {
  const step = getOrderStep(status);
  if (step === null) return null;
  return (
    <View testID="order-progress" style={styles.progress} accessible accessibilityRole="progressbar" accessibilityLabel={`Step ${step} of ${orderStepCount}`} accessibilityValue={{ min: 0, max: orderStepCount, now: step }}>
      <View style={styles.bar}>
        {Array.from({ length: orderStepCount }, (_, index) => <View key={index} testID={index < step ? "step-done" : "step-open"} style={[styles.segment, index < step && styles.done]} />)}
      </View>
      <Text style={styles.text}>Step {step} of {orderStepCount}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  progress: { gap: spacing.xs + 2 },
  bar: { flexDirection: "row", gap: spacing.xs },
  segment: { flex: 1, height: 6, borderRadius: 3, backgroundColor: colors.border },
  done: { backgroundColor: colors.green },
  text: { ...typography.caption, color: colors.textMuted },
});
