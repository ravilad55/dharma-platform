import React from "react";
import { StyleSheet, Text, View } from "react-native";

import { borderRadius, colors, spacing, typography } from "../../design-system";
import { formatPrice } from "../../utils/money";

type PriceSummaryProps = {
  subtotal: number;
  delivery: number;
  serviceCharge: number;
  total: number;
  currency: string;
  totalLabel?: string;
  /** The total at the new prices, while the customer has not accepted them. */
  newTotal?: number | null;
};

/** The amounts of a cart or an order, exactly as the server calculated them. Nothing is added up here. */
export function PriceSummary({ subtotal, delivery, serviceCharge, total, currency, totalLabel = "Total Payable", newTotal = null }: PriceSummaryProps) {
  return (
    <View style={styles.card}>
      <Row label="Subtotal" value={formatPrice(subtotal, currency)} />
      <Row label="Delivery Fee" value={formatPrice(delivery, currency)} />
      <Row label="Service Charge" value={formatPrice(serviceCharge, currency)} />
      <View style={styles.divider} />
      <Row label={totalLabel} value={formatPrice(total, currency)} strong />
      {newTotal === null ? null : <Row label="Total with new prices" value={formatPrice(newTotal, currency)} strong />}
    </View>
  );
}

function Row({ label, value, strong = false }: { label: string; value: string; strong?: boolean }) {
  return (
    <View style={styles.row} accessible accessibilityLabel={`${label}, ${value}`}>
      <Text style={[styles.label, strong && styles.strong]}>{label}</Text>
      <Text style={[styles.value, strong && styles.strong]}>{value}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  card: { backgroundColor: colors.cardBackground, borderRadius: borderRadius.lg, padding: spacing.md, borderWidth: 1, borderColor: colors.border },
  row: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", gap: spacing.sm, paddingVertical: spacing.xs },
  label: { ...typography.body, flexShrink: 1, color: colors.textMuted },
  value: { ...typography.label, color: colors.text },
  strong: { ...typography.price, color: colors.text },
  divider: { height: 1, backgroundColor: colors.border, marginVertical: spacing.sm },
});
