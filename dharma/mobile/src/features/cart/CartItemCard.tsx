import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import type { CartItem } from "../../api/cart";
import { borderRadius, colors, LineIcon, spacing } from "../../design-system";
import { formatPrice } from "../../utils/money";
import { ProductImage } from "../samagri/ProductImage";
import { PriceChangeNotice } from "./PriceChangeNotice";
import type { CartChanges } from "./useCartChanges";

/** One product in the cart, at the price that the customer has accepted. */
export function CartItemCard({ item, currency, shortage, changes }: { item: CartItem; currency: string; shortage: string | null; changes: CartChanges }) {
  const { disabled } = changes;
  const lessDisabled = disabled || item.quantity <= 1;
  const problem = item.available ? shortage : "Currently unavailable";
  return (
    <View style={styles.card} testID={`cart-item-${item.id}`}>
      <View style={styles.row}>
        <View style={styles.image}><ProductImage imageReference={item.imageUrl} /></View>
        <View style={styles.content}>
          <View style={styles.titleRow}>
            <Text style={styles.name} numberOfLines={2}>{item.name}</Text>
            <Pressable accessibilityRole="button" accessibilityLabel={`Remove ${item.name}`} accessibilityState={{ disabled }} disabled={disabled} onPress={() => changes.remove(item)} style={[styles.remove, disabled && styles.dimmed]}>
              <LineIcon name="close" size={18} color={colors.textMuted} />
            </Pressable>
          </View>
          <Text style={styles.unitPrice}>{formatPrice(item.unitPrice, currency)} each</Text>
          {problem ? <Text style={styles.problem}>{problem}</Text> : null}
          <View style={styles.bottom}>
            <View style={styles.stepper}>
              <Pressable accessibilityRole="button" accessibilityLabel={`Decrease ${item.name}`} accessibilityState={{ disabled: lessDisabled }} disabled={lessDisabled} onPress={() => changes.changeQuantity(item, item.quantity - 1)} style={[styles.step, lessDisabled && styles.dimmed]}>
                <LineIcon name="minus" size={18} color={colors.primary} />
              </Pressable>
              <Text style={styles.quantity} testID={`cart-quantity-${item.id}`} accessibilityLabel={`Quantity ${item.quantity}`} accessibilityLiveRegion="polite">{item.quantity}</Text>
              <Pressable accessibilityRole="button" accessibilityLabel={`Increase ${item.name}`} accessibilityState={{ disabled }} disabled={disabled} onPress={() => changes.changeQuantity(item, item.quantity + 1)} style={[styles.step, disabled && styles.dimmed]}>
                <LineIcon name="plus" size={18} color={colors.primary} />
              </Pressable>
            </View>
            <Text style={styles.lineTotal} testID={`cart-line-total-${item.id}`}>{formatPrice(item.subtotal, currency)}</Text>
          </View>
        </View>
      </View>
      <PriceChangeNotice item={item} currency={currency} changes={changes} />
    </View>
  );
}

const styles = StyleSheet.create({
  card: { padding: 12, backgroundColor: colors.white, borderRadius: borderRadius.lg, borderWidth: 1, borderColor: colors.border },
  row: { flexDirection: "row" },
  image: { width: 88, height: 88, borderRadius: borderRadius.md, overflow: "hidden", backgroundColor: colors.warmCreamDark },
  content: { flex: 1, minWidth: 0, paddingLeft: 12 },
  titleRow: { flexDirection: "row", alignItems: "flex-start" },
  name: { flex: 1, fontFamily: "Inter", color: colors.text, fontSize: 16, lineHeight: 22, fontWeight: "700" },
  remove: { width: 44, height: 44, marginTop: -11, marginRight: -11, marginBottom: -11, alignItems: "center", justifyContent: "center" },
  unitPrice: { fontFamily: "Inter", color: colors.textMuted, fontSize: 14, marginTop: 2 },
  problem: { fontFamily: "Inter", color: colors.errorText, fontSize: 13, fontWeight: "700", marginTop: spacing.xs },
  bottom: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm, alignItems: "center", justifyContent: "space-between", marginTop: spacing.sm },
  stepper: { minWidth: 128, minHeight: 46, flexDirection: "row", alignItems: "center", justifyContent: "space-between", borderWidth: 1, borderColor: colors.border, borderRadius: borderRadius.md },
  step: { width: 44, height: 44, alignItems: "center", justifyContent: "center" },
  dimmed: { opacity: 0.35 },
  quantity: { minWidth: 28, textAlign: "center", fontFamily: "Inter", color: colors.text, fontSize: 16, fontWeight: "700" },
  lineTotal: { fontFamily: "Inter", color: colors.text, fontSize: 17, fontWeight: "800" },
});
