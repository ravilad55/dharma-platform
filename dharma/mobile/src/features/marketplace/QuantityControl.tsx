import React from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";

import type { Product } from "../../api/catalog";
import { borderRadius, colors, LineIcon } from "../../design-system";

/** "Add to Cart", or the quantity in the cart with minus and plus. A product that cannot be bought says so. */
export function QuantityControl({ product, quantity, disabled, onChangeQuantity }: { product: Product; quantity: number; disabled: boolean; onChangeQuantity: (change: number) => void }) {
  const addDisabled = disabled || !product.isAvailable;
  if (quantity > 0) {
    return (
      <View style={styles.stepper}>
        <Pressable accessibilityRole="button" accessibilityLabel={`Remove one ${product.name}`} accessibilityState={{ disabled }} disabled={disabled} onPress={() => onChangeQuantity(-1)} style={styles.step}>
          <LineIcon name="minus" size={18} color={colors.primary} />
        </Pressable>
        <Text style={styles.quantity} accessibilityLabel={`${quantity} in cart`}>{quantity}</Text>
        <Pressable accessibilityRole="button" accessibilityLabel={`Add one ${product.name}`} accessibilityState={{ disabled: addDisabled }} disabled={addDisabled} onPress={() => onChangeQuantity(1)} style={styles.step}>
          <LineIcon name="plus" size={18} color={colors.primary} />
        </Pressable>
      </View>
    );
  }
  if (!product.isAvailable) {
    return (
      <View style={styles.unavailable}>
        <Text style={styles.unavailableText}>Out of stock</Text>
      </View>
    );
  }
  return (
    <Pressable accessibilityRole="button" accessibilityLabel={`Add ${product.name} to cart`} accessibilityState={{ disabled }} disabled={disabled} onPress={() => onChangeQuantity(1)} style={({ pressed }) => [styles.add, (pressed || disabled) && styles.dimmed]}>
      <Text style={styles.addText}>Add to Cart</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  add: { minHeight: 44, alignItems: "center", justifyContent: "center", paddingHorizontal: 12, borderRadius: borderRadius.md, backgroundColor: colors.primary },
  addText: { fontFamily: "Inter", fontSize: 14, fontWeight: "700", color: colors.white, textAlign: "center" },
  dimmed: { opacity: 0.6 },
  stepper: { minHeight: 46, flexDirection: "row", alignItems: "center", justifyContent: "space-between", borderRadius: borderRadius.md, borderWidth: 1, borderColor: colors.primary, backgroundColor: colors.primaryLight },
  step: { width: 44, height: 44, alignItems: "center", justifyContent: "center" },
  quantity: { fontFamily: "Inter", fontSize: 16, fontWeight: "700", color: colors.primary },
  unavailable: { minHeight: 44, alignItems: "center", justifyContent: "center", paddingHorizontal: 12, borderRadius: borderRadius.md, backgroundColor: colors.warmCreamLight },
  unavailableText: { fontFamily: "Inter", fontSize: 14, fontWeight: "600", color: colors.errorText },
});
