import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";
import { router } from "expo-router";

import type { FoodOrderSummary } from "../../../api/foodOrders";
import { borderRadius, colors, DharmaStatusBadge, LineIcon, spacing, typography } from "../../../design-system";
import { formatMinor } from "../../../utils/money";
import { itemsText } from "../cartText";
import { foodOrderRoute } from "../foodRoutes";
import { fulfilmentText, momentText, paymentText, statusText } from "./orderText";

export function FoodOrderCard({ order }: { order: FoodOrderSummary }) {
  const status = statusText(order);
  const total = formatMinor(order.totalMinor, order.currency);
  const facts = [fulfilmentText(order.fulfilment), itemsText(order.itemCount), momentText(order.createdAt)].join(" · ");
  const payment = paymentText(order);
  return (
    <Pressable testID={`food-order-${order.id}`} accessibilityRole="button" accessibilityLabel={`${order.outletName}, order ${order.reference}, ${status.label}, ${facts}, total ${total}, ${payment}. View details`} onPress={() => router.push(foodOrderRoute(order.id))} style={({ pressed }) => [styles.card, pressed && styles.pressed]}>
      <View style={styles.row}>
        <Text style={styles.name}>{order.outletName}</Text>
        <DharmaStatusBadge label={status.label} tone={status.tone} />
      </View>
      <Text style={styles.small}>{order.reference}</Text>
      <Text style={styles.small}>{facts}</Text>
      <Text style={styles.small}>{payment}</Text>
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
  card: { paddingHorizontal: spacing.md, paddingTop: spacing.md, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.white },
  pressed: { backgroundColor: colors.warmCreamLight },
  row: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", columnGap: spacing.sm, rowGap: spacing.xs },
  name: { ...typography.bodyStrong, flexShrink: 1, color: colors.text },
  small: { ...typography.small, marginTop: 2, color: colors.textMuted },
  bottom: { minHeight: 48, flexDirection: "row", flexWrap: "wrap", alignItems: "center", alignContent: "center", justifyContent: "space-between", columnGap: spacing.sm, marginTop: 12, borderTopWidth: 1, borderTopColor: colors.border },
  total: { ...typography.price, color: colors.text },
  action: { flexDirection: "row", alignItems: "center", gap: 2 },
  actionText: { ...typography.buttonSmall, color: colors.primary },
});
