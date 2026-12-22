import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import type { OrderSummary } from "../../api/orders";
import { borderRadius, colors, DharmaStatusBadge, LineIcon, spacing, typography } from "../../design-system";
import { formatPrice } from "../../utils/money";
import { formatOrderDate } from "./orderFormat";
import { getOrderStatusPresentation } from "./orderStatus";

/** One order in the list. The whole card opens it; the products are only in the order itself. */
export function OrderCard({ order, onPress }: { order: OrderSummary; onPress: () => void }) {
  const status = getOrderStatusPresentation(order.status);
  const date = formatOrderDate(order.createdAtUtc);
  const total = formatPrice(order.total, order.currency);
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
      <Text style={styles.date}>{date}</Text>
      <View style={styles.bottom}>
        <Text style={styles.total}>{total}</Text>
        <View style={styles.action}>
          <Text style={styles.actionText}>View Details</Text>
          <LineIcon name="chevron-right" size={16} color={colors.primary} />
        </View>
      </View>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  card: { backgroundColor: colors.white, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, paddingHorizontal: spacing.md, paddingTop: spacing.md },
  pressed: { backgroundColor: colors.warmCreamLight },
  row: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", columnGap: spacing.sm, rowGap: spacing.xs },
  number: { ...typography.bodyStrong, flexShrink: 1, color: colors.text },
  date: { ...typography.small, color: colors.textMuted, marginTop: 2 },
  total: { ...typography.price, color: colors.text },
  bottom: { minHeight: 48, flexDirection: "row", flexWrap: "wrap", alignItems: "center", alignContent: "center", justifyContent: "space-between", columnGap: spacing.sm, marginTop: 12, borderTopWidth: 1, borderTopColor: colors.border },
  action: { flexDirection: "row", alignItems: "center", gap: 2 },
  actionText: { ...typography.buttonSmall, color: colors.primary },
});
