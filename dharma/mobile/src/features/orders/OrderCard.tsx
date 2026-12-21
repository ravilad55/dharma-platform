import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import type { OrderSummary } from "../../api/orders";
import { borderRadius, colors, DharmaStatusBadge, LineIcon, spacing, typography } from "../../design-system";
import { formatMoney } from "../../utils/money";
import { formatOrderDate } from "./orderFormat";
import { getOrderStatusPresentation } from "./orderStatus";

/** One order in the list. The whole card opens it; the products are only in the order itself. */
export function OrderCard({ order, onPress }: { order: OrderSummary; onPress: () => void }) {
  const status = getOrderStatusPresentation(order.status);
  const date = formatOrderDate(order.createdAtUtc);
  const total = formatMoney(order.total, order.currency);
  return (
    <Pressable
      testID={`order-card-${order.id}`}
      accessibilityRole="button"
      accessibilityLabel={`Order ${order.orderNumber}, ${status.label}, ${date}, total ${total}. View details`}
      onPress={onPress}
      style={({ pressed }) => [styles.card, pressed && styles.pressed]}
    >
      <View style={styles.row}>
        <Text style={styles.number}>Order #{order.orderNumber}</Text>
        <DharmaStatusBadge label={status.label} tone={status.tone} />
      </View>
      <View style={styles.row}>
        <Text style={styles.date}>{date}</Text>
        <Text style={styles.total}>{total}</Text>
      </View>
      <View style={styles.action}>
        <Text style={styles.actionText}>View Details</Text>
        <LineIcon name="chevron-right" size={18} color={colors.primary} />
      </View>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  card: { backgroundColor: colors.white, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, paddingHorizontal: spacing.md, paddingTop: spacing.md, gap: spacing.sm },
  pressed: { backgroundColor: colors.warmCreamLight },
  row: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", columnGap: spacing.sm, rowGap: spacing.xs },
  number: { ...typography.bodyStrong, flexShrink: 1, color: colors.text },
  date: { ...typography.body, color: colors.textMuted },
  total: { ...typography.price, color: colors.text },
  action: { minHeight: 44, flexDirection: "row", alignItems: "center", justifyContent: "space-between", borderTopWidth: 1, borderTopColor: colors.border },
  actionText: { ...typography.button, color: colors.primary },
});
